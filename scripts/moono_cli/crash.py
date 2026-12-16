"""moono crash: a crash report summed up in one command. Finds the crash zip (a private upload by
crash ID, a GitHub issue's attachment or upload, or a local file), unpacks it safely under
out/crash-zips/KEY/, reads its Player.log, runs the standard debugger pass on its dumps and lists
likely duplicate issues."""

import argparse, glob, json, os, re, struct, subprocess

from . import clrmeta, crashzip, dumps, dupes, logsummary, memory, sdbm
from .common import CACHE, OUT, Failure, say

SDBM_CACHE = os.path.join(CACHE, 'sdbm')
SIG = re.compile(r'\*\*Signature\*\*\s*```text\n(.*?)```', re.S)


def reported_details(issue):
    """What the issue's Details block says (the crash window's lines): version, system line,
    played, mods, files; {} without one."""
    if not issue:
        return {}
    body = issue.get('body') or ''
    m = re.search(r'Details\**\s*```text\n(.*?)```', body, re.S)
    if not m:
        return {}
    out = {}
    for line in m.group(1).splitlines():
        line = line.strip()
        if re.match(r'^OniMoono v', line):
            out['version_line'] = line
        elif ' · ' in line and re.search(r'\b\d+ GB\b', line) and 'system' not in out:
            out['system'] = line
        elif line.startswith('Played '):
            out['played'] = line
        elif line.startswith('Files: '):
            out['files'] = line[len('Files: ') :]
    m = SIG.search(body)
    if m:
        out['signature'] = m.group(1).strip()
    return out


def release_of(commit):
    """The release version (2026.12.05.01) whose tag points at COMMIT, else None."""
    if not commit:
        return None
    try:
        tags = subprocess.run(
            ['git', 'tag', '--points-at', commit], cwd=os.path.dirname(os.path.abspath(__file__)), capture_output=True, text=True, check=True
        ).stdout.split()
    except (OSError, subprocess.CalledProcessError):
        return None
    found = sorted(t[1:] for t in tags if re.fullmatch(r'v\d{4}\.\d\d\.\d\d\.\d\d', t))
    return found[-1] if found else None


def game_folder(build):
    """A frozen game folder of BUILD (else the newest) for the SDBM index."""
    tools = os.path.join(OUT, 'local-tools')
    exact = os.path.join(tools, f'u60orig-{build}') if build else None
    if exact and os.path.isdir(exact):
        return exact
    found = sorted(glob.glob(os.path.join(tools, 'u60orig-*')))
    return found[-1] if found else None


def method_namer(build, log_text):
    """name_method(module, token) for windows_pass: a method token of the game's assemblies
    named from the frozen game folder of BUILD (that build only: another's tokens differ), in
    the order the host's load-time rewrite (MonoConversions) writes them; the game's assemblies
    always have conversions to rewrite, and a rewrite read from the host's cache logs nothing,
    so only the log's "not rewritten" keeps the file's order. None without that folder."""
    folder = os.path.join(OUT, 'local-tools', f'u60orig-{build}') if build else None
    managed = next(iter(glob.glob(os.path.join(folder, '*_Data', 'Managed'))), None) if folder else None
    if not managed:
        return None
    files = {re.sub(r'[-.]', '_', name[:-4]): os.path.join(managed, name) for name in os.listdir(managed) if name.endswith('.dll')}

    def name_method(module, token):
        path = files.get(module)
        if not path:
            return None
        rewritten = f'{os.path.basename(path)} not rewritten' not in log_text
        try:
            return clrmeta.method_names(path, [token], rewritten).get(token)
        except (OSError, ValueError, struct.error, IndexError):
            return None

    return name_method


def find_files(files):
    logs = sorted((f for f in files if os.path.basename(f).lower() == 'player.log'), key=lambda f: f.count(os.sep))
    dumpfiles = [f for f in files if f.lower().endswith(('.dmp', '.core')) or os.path.basename(f).startswith('core')]
    reports = [f for f in files if f.endswith('crashreport.json')]
    saves = [f for f in files if f.lower().endswith('.sav')]
    return logs, dumpfiles, reports, saves


def analyze(target, run_debugger=True, find_dupes=True, symbols=None):
    """The crash report's record, as a dict (what --json prints)."""
    source = crashzip.resolve(target)
    issue = source.issue
    if source.kind == 'crash-id' and not issue and find_dupes:
        try:
            issue = dupes.issue_naming(source.value)
        except Failure as e:
            say(f'issues: {e}')
    zip_path = crashzip.fetch(source)
    folder = os.path.dirname(zip_path)
    files, refused = crashzip.unpack(zip_path, os.path.join(folder, 'unpacked'))
    logs, dumpfiles, reports, saves = find_files(files)
    record = {
        'key': source.key,
        'zip': zip_path,
        'folder': folder,
        'source': {'kind': source.kind, 'value': source.value, 'other_zips': [v for _, v in source.others]},
        'issue': {k: issue.get(k) for k in ('repo', 'number', 'title', 'url', 'state')} if issue else None,
        'files': [{'name': os.path.relpath(f, os.path.join(folder, 'unpacked')), 'bytes': os.path.getsize(f)} for f in files],
        'refused': [{'name': n, 'why': w} for n, w in refused],
        'saves': [os.path.relpath(f, folder) for f in saves],
        'reported': reported_details(issue),
    }
    summary, log_text = {}, ''
    if logs:
        with open(logs[0], encoding='utf-8', errors='replace') as f:
            log_text = f.read()
        summary = logsummary.summarize(log_text)
    if summary and not summary.get('version'):
        m = re.match(r'OniMoono v([\d.]+)', record['reported'].get('version_line') or '')
        summary['version'] = m.group(1) if m else release_of(summary.get('commit'))
    record['log'] = summary
    # SDBM hashes in the crash record and the last lines, named from the game's own files.
    numbers = sdbm.candidate_numbers('\n'.join(summary.get('crash_record', []) + summary.get('last_lines', [])))
    record['hashes'] = {}
    if numbers:
        game = game_folder(summary.get('game_build_number'))
        if game:
            record['hashes'] = {str(k): v for k, v in sdbm.lookup(numbers, sdbm.cached_index(game, SDBM_CACHE)).items()}
    record['dumps'] = []
    for path in dumpfiles:
        kind = dumps.kind_of(path)
        entry = {'name': os.path.basename(path), 'kind': kind}
        if kind == 'minidump':
            info = dumps.minidump_info(path)
            entry['info'] = info
            hang = os.path.basename(path).startswith('hang-') or (info.get('comment') or '').startswith('hang')
            entry['hang'] = hang
            m = re.search(r'main thread (\d+)', info.get('comment') or '')
            if run_debugger:
                try:
                    raw, highlights = dumps.windows_pass(
                        path,
                        summary.get('version'),
                        folder,
                        hang,
                        int(m.group(1)) if m else None,
                        source.key,
                        method_namer(summary.get('game_build_number'), log_text),
                        symbols,
                    )
                    entry['cdb_output'], entry['cdb'] = raw, highlights
                except Failure as e:
                    entry['cdb_skipped'] = str(e)
            else:
                entry['cdb_skipped'] = '--no-debugger'
        elif kind == 'macho-core':
            try:
                info = dumps.macho_core_info(path)
                entry['info'] = {'arch': info['arch'], 'threads': len(info['threads']), 'images': len(info['images'])}
                entry['macho'] = dumps.macho_lines(info)
                entry['images'] = [{'load': f'0x{a:x}', 'uuid': u, 'path': n} for a, u, n in info['images']]
            except (OSError, ValueError, struct.error) as e:
                entry['debugger_skipped'] = f'the Mach-O core could not be read: {e}'
        elif kind == 'elf-core':
            info = dumps.linux_pass(path)
            entry['info'] = {k: v for k, v in info.items() if k != 'gdb'}
            if info.get('gdb'):
                raw = os.path.join(folder, f'gdb-{os.path.splitext(os.path.basename(path))[0]}.txt')
                with open(raw, 'w', encoding='utf-8') as f:
                    f.write(info['gdb'])
                entry['gdb_output'] = raw
            elif not info.get('debugger'):
                entry['debugger_skipped'] = 'no gdb or lldb here: the notes above, and the crash record'
        record['dumps'].append(entry)
    record['crashreports'] = [dict(name=os.path.basename(r), **(dumps.crashreport(r) or {})) for r in reports]
    record['duplicates'] = []
    if find_dupes:
        mine = dupes.features('\n'.join(summary.get('crash_record', [])), record['reported'].get('signature'), issue.get('title') if issue else None)
        exclude = {(issue['repo'], issue['number'])} if issue else set()
        try:
            record['duplicates'] = dupes.find(mine, exclude)
        except Failure as e:
            record['duplicates_skipped'] = str(e)
    return record


def kb(n):
    return f'{n / 1e6:,.1f} MB' if n >= 1e6 else f'{n / 1e3:,.0f} KB'


def text(record):
    """The record as the summary's lines of text."""
    out = []
    log = record['log'] or {}
    rep = record['reported']
    head = f'Crash {record["key"]}'
    if record['issue']:
        i = record['issue']
        head += f'  ({i["repo"].split("/")[-1]}#{i["number"]}, {i.get("state", "").lower()}: {i["title"]})'
    out.append(head)
    out.append(f'  zip       {record["zip"]}')
    out.append('  files     ' + ', '.join(f'{f["name"]} ({kb(f["bytes"])})' for f in record['files']))
    for r in record['refused']:
        out.append(f'  refused   {r["name"]!r}: {r["why"]}')
    if record['source']['other_zips']:
        out.append('  also named: ' + ', '.join(record['source']['other_zips']))
    if not log:
        out.append('  (no Player.log in the zip)')
    out.append('')
    out.append('Build')
    out.append(f'  Moono     {log.get("version") or "?"} (commit {(log.get("commit") or "?")[:12]}), .NET {log.get("dotnet") or "?"}')
    out.append(f'  game      {log.get("game_build") or "?"}')
    out.append('Machine')
    os_line = log.get('os') or '?'
    if rep.get('system'):
        os_line += f'   [the report: {rep["system"]}]'
    out.append(f'  OS        {os_line}')
    cpu = log.get('cpu') or '?'
    vendor = log.get('cpu_vendor') or next((d['info'].get('cpu_vendor') for d in record['dumps'] if d.get('info', {}).get('cpu_vendor')), None)
    out.append(f'  CPU       {cpu} ({vendor or "vendor ?"}, {log.get("cpu_count") or "?"} logical)')
    out.append(f'  machine   {log.get("machine") or "?"}')
    out.append(f'  GPU       {log.get("gpu") or "?"}, driver {log.get("gpu_driver") or "?"}')
    out.append(f'  RAM       {round(log["ram_mb"] / 1024)} GB ({log["ram_mb"]:,} MB)' if log.get('ram_mb') else '  RAM       ?')
    out.append(f'  sticks    {log.get("ram_sticks") or "? (no ram line: a build before it, or it was not read)"}')
    out.append('Session')
    why = f' - {log["renderer_why"]}' if log.get('renderer_why') else ''
    out.append(f'  renderer  {log.get("renderer") or "?"}{why}')
    out.append(f'  sandbox   {log.get("sandbox") or "?"}')
    out.append(f'  GC        {log.get("gc") or "?"}')
    out.append(f'  language  {log.get("language") or "?"}')
    played = logsummary.duration(log.get('session_seconds')) + ' between the log\'s first and last timestamps'
    if rep.get('played'):
        played += f'; the report: {rep["played"]}'
    out.append(f'  played    {played}')
    out.append(f'  loads     {log.get("colony_loads", "?")} colony load(s)')
    mods = log.get('mods') or {}
    out.append(f'  mods      {mods.get("count", 0)} loaded, {len(mods.get("workshop", []))} with a Workshop ID')
    for mid, title in mods.get('workshop', []):
        out.append(f'            {mid:>10}  {title}')
    if record['saves']:
        out.append('  saves     ' + ', '.join(record['saves']) + ' (never commit these)')
    out.append('')
    out.append('Memory')
    out += ['  ' + line for line in memory.trend_text(log.get('memory'))]
    out.append('')
    out.append('Last lines before the end')
    out += ['  ' + line[:300] for line in log.get('last_lines', [])]
    out.append('')
    out.append('Crash record')
    out += ['  ' + line[:400] for line in log.get('crash_record', [])] or ['  (none in the log)']
    if rep.get('signature'):
        out.append(f'  signature (the report): {rep["signature"]}')
    if record['hashes']:
        out.append('  SDBM hashes: ' + '; '.join(f'{k} = {", ".join(v)}' for k, v in record['hashes'].items()))
    for d in record['dumps']:
        out.append('')
        out.append(f'Dump {d["name"]} ({d["kind"] or "unknown kind"})')
        info = d.get('info') or {}
        if d['kind'] == 'minidump':
            bits = [f'{k} {info[k]}' for k in ('windows_build', 'arch', 'cpus', 'threads', 'modules', 'cpu_vendor') if info.get(k) is not None]
            out.append('  ' + ', '.join(bits))
            if info.get('comment'):
                out.append(f'  comment: {info["comment"]}')
            if info.get('exception_code'):
                out.append(
                    f'  exception {info["exception_code"]} at {info.get("exception_module") or info.get("exception_address")} on thread {info.get("exception_thread")}'
                )
            for i, fault in enumerate(info.get('dispatched') or []):
                head = 'no fault in the dump\'s exception; on a stack:' if not i else 'also on a stack:'
                out.append(f'  {head} {dumps.fault_line(fault)}')
        elif d['kind'] == 'elf-core':
            out.append(f'  {info.get("threads")} threads, signal {info.get("signal")}, {len(info.get("mapped", []))} mapped files')
            if info.get('graphics'):
                out.append('  graphics drivers mapped: ' + ', '.join(info['graphics']))
            libs = [m for m in info.get('mapped', []) if '.so' in m][:30]
            if libs:
                out.append('  libraries: ' + ', '.join(libs))
        for line in d.get('macho') or []:
            out.append('  ' + line)
        for line in d.get('cdb') or []:
            out.append('  ' + line)
        for key in ('cdb_output', 'gdb_output'):
            if d.get(key):
                out.append(f'  raw output: {d[key]}')
        for key in ('cdb_skipped', 'debugger_skipped'):
            if d.get(key):
                out.append(f'  debugger skipped: {d[key]}')
    for r in record['crashreports']:
        out.append(f'crashreport {r["name"]}: {r.get("threads")} threads, {r.get("exception") or "no exception named"}')
        out += ['  ' + f for f in r.get('frames', [])]
    out.append('')
    out.append('Likely duplicates')
    if record.get('duplicates_skipped'):
        out.append(f'  skipped: {record["duplicates_skipped"]}')
    elif not record['duplicates']:
        out.append('  none found')
    for d in record['duplicates']:
        out.append(f'  {d["repo"].split("/")[-1]}#{d["number"]} ({d["state"].lower()}, {d["points"]} points: {"; ".join(d["reasons"])}): {d["title"]}')
    return out


def main(argv):
    p = argparse.ArgumentParser(
        prog='moono crash',
        description='Sum up a crash report: fetch and unpack its zip under out/crash-zips/, read its Player.log, run the debugger on its dumps, list likely duplicates.',
    )
    p.add_argument('target', help='a crash ID (2026-12-05-612f4a81), an oni-moono issue (177, #177), a crashes issue (crashes#23), an issue URL, or a .zip')
    p.add_argument('--json', action='store_true', help='print the record as JSON')
    p.add_argument('--no-debugger', action='store_true', help='skip cdb, gdb and lldb')
    p.add_argument('--no-duplicates', action='store_true', help='skip the issue search')
    p.add_argument('--symbols', metavar='DIR', help="a local player folder (a build of our own: out/win/host) in place of the release's for cdb")
    opts = p.parse_args(argv)
    record = analyze(opts.target, run_debugger=not opts.no_debugger, find_dupes=not opts.no_duplicates, symbols=opts.symbols)
    if opts.json:
        print(json.dumps(record, indent=1, ensure_ascii=False))
    else:
        print('\n'.join(text(record)))
    return 0
