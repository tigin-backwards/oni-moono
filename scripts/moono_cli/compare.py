"""moono compare: one save played in the original (the frozen build of its game update) and in
ours (this checkout's Release build), with the same mods, through scripts/e2e.py (Linux) or
scripts/e2e-windows/run.py (Windows) and so through runq; then a side-by-side table.

The save becomes a gitignored e2e fixture (tests/e2e/fixtures/moono-compare-HASH.sav) and the
run's spec a file under out/moono-compare/; each run's folders stay in out/e2e/SPEC/RUN_ID/."""

import argparse, glob, hashlib, importlib.util, json, os, re, shutil, subprocess, sys, time

from . import crashzip, logsummary, memory
from .common import OUT, ROOT, SCRIPTS, Failure, say

FIXTURES = os.path.join(ROOT, 'tests', 'e2e', 'fixtures')
TOOLS = os.path.join(OUT, 'local-tools')
WIN_BUILDS = '/mnt/e/oni-builds'
SPEED = 3
# What each player records, before and after each stretch of play (E2eDriver's state.get).
STATE = {
    'cycle': 'GameClock.Instance.GetCycle()',
    'game_seconds': 'GameClock.Instance.GetTime()',
    'frames': 'UnityEngine.Time.frameCount',
    'duplicants': 'Components.LiveMinionIdentities.Count',
    'pickupables': 'Components.Pickupables.Count',
    'buildings': 'Components.BuildingCompletes.Count',
}


def load_script(name):
    path = os.path.join(SCRIPTS, name)
    spec = importlib.util.spec_from_file_location(name.replace('-', '_').removesuffix('.py'), path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def save_build(path):
    """The game build that wrote the save at PATH (its header's first int32)."""
    with open(path, 'rb') as f:
        head = f.read(4)
    return int.from_bytes(head, 'little', signed=True)


def default_build():
    """The build of this checkout's e2e setup (qa.env's E2E_ORIGINAL), else scripts/env.sh's game."""
    for path, pattern in ((os.path.join(TOOLS, 'qa.env'), r'E2E_ORIGINAL=.*?-(\d{6})\b'), (os.path.join(SCRIPTS, 'env.sh'), r'^game=.*?-(\d{6})\b')):
        try:
            with open(path, encoding='utf-8') as f:
                m = re.search(pattern, f.read(), re.M)
        except OSError:
            continue
        if m:
            return int(m.group(1))
    return None


def builds_available(platform):
    """{build: why it is complete} for the frozen builds both players and OniMcp have here."""
    found = {}
    for onimcp in glob.glob(os.path.join(TOOLS, 'onimcp-u60-*')):
        m = re.fullmatch(r'onimcp-u60-(\d+)', os.path.basename(onimcp))
        if not m:
            continue
        b = int(m.group(1))
        if platform == 'linux' and os.path.exists(os.path.join(TOOLS, f'u60orig-{b}', 'OxygenNotIncluded')):
            found[b] = onimcp
        if (
            platform == 'windows'
            and os.path.isdir(os.path.join(WIN_BUILDS, f'oni-win-{b}'))
            and os.path.isdir(os.path.join(WIN_BUILDS, f'BrutalNotIncluded-{b}'))
        ):
            found[b] = onimcp
    return found


def pick_build(saved, platform, wanted=None):
    """(build, note): WANTED, else the save's own build when it is here, else the checkout's
    default build (a save loads on its own update and later ones)."""
    have = builds_available(platform)
    if wanted:
        if wanted not in have:
            raise Failure(f'no frozen build {wanted} with OniMcp for {platform} (have {sorted(have)})')
        return wanted, f'build {wanted} (asked for)'
    if saved in have:
        return saved, f'build {saved}, the save\'s own'
    fallback = default_build()
    if fallback not in have:
        raise Failure(f'no frozen build for the save\'s {saved} and none for the default {fallback} (have {sorted(have)})')
    if saved > fallback:
        raise Failure(f'the save is from build {saved}, newer than any frozen build here ({sorted(have)})')
    return fallback, f'build {fallback}: the save\'s own {saved} has no frozen copy with OniMcp here'


def environment(build, platform):
    """The settings e2e.py (or e2e-windows/run.py) reads for BUILD."""
    env = {'ONI_GAME_BUILD': str(build), 'E2E_ONIMCP': os.path.join(TOOLS, f'onimcp-u60-{build}')}
    if platform == 'linux':
        game = os.path.join(TOOLS, f'u60orig-{build}')
        env.update(QA_U57_GAME=game, E2E_ORIGINAL=os.path.join(game, 'OxygenNotIncluded'))
    else:
        env.update(WIN_GAME=f'E:\\oni-builds\\oni-win-{build}', WIN_ORIG=f'E:\\oni-builds\\BrutalNotIncluded-{build}')
    return env


def mods_from_zip(target):
    """(Workshop IDs, game tweaks or None) from a crash zip's Player.log (a path, crash ID or
    issue, as moono crash takes)."""
    source = crashzip.resolve(target)
    zip_path = crashzip.fetch(source)
    files, _ = crashzip.unpack(zip_path, os.path.join(os.path.dirname(zip_path), 'unpacked'))
    logs = [f for f in files if os.path.basename(f).lower() == 'player.log']
    if not logs:
        raise Failure(f'{zip_path} holds no Player.log')
    with open(logs[0], encoding='utf-8', errors='replace') as f:
        text = f.read()
    ids = [mid for mid, _ in logsummary.mods(text.splitlines())['workshop']]
    m = re.search(r'^\[engine\] option game tweaks on \([^)]*\): (.*)$', text, re.M)
    tweaks = [t.strip() for t in m.group(1).split(',') if t.strip()] if m else None
    if tweaks:
        # Only the tweaks this checkout still has (a renamed or removed one would be refused).
        known = known_tweaks()
        dropped = [t for t in tweaks if known and t not in known]
        if dropped:
            say(f'tweaks the checkout no longer has, left out: {", ".join(dropped)}')
        tweaks = [t for t in tweaks if not known or t in known]
    return ids, tweaks


def known_tweaks():
    """The game tweak names this checkout knows (GameTweakNames.cs), or an empty set."""
    try:
        with open(os.path.join(ROOT, 'src', 'OniMoono.Host', 'GameTweaks', 'GameTweakNames.cs'), encoding='utf-8') as f:
            return set(re.findall(r'"([a-z0-9]+(?:-[a-z0-9]+)+)"', f.read()))
    except OSError:
        return set()


def gate_mods(ids, build):
    """(passed, {id: why skipped}): the mods downloaded where needed (SteamCMD) and put through
    the mod gate (scripts/mod-gate.py, its fallback included) for BUILD."""
    if not ids:
        return [], {}
    os.environ['ONI_GAME_BUILD'] = str(build)
    wsm = load_script('ws-mods.py')
    missing = [i for i in ids if not wsm.unpack(i)]
    if missing:
        say(f'mods: downloading {len(missing)} with SteamCMD: {" ".join(missing)}')
        wsm.download(missing)
        for i in missing:
            wsm.unpack(i)
    verdicts = wsm.gate(list(ids))
    passed = [i for i in ids if verdicts[i]['verdict'] == 'pass']
    return passed, {i: verdicts[i]['reason'] for i in ids if i not in passed}


def place_fixture(save):
    """The save as a gitignored e2e fixture, named by its hash: (fixture name, path)."""
    with open(save, 'rb') as f:
        digest = hashlib.sha256(f.read()).hexdigest()[:12]
    name = f'moono-compare-{digest}'
    path = os.path.join(FIXTURES, name + '.sav')
    if not os.path.exists(path):
        os.makedirs(FIXTURES, exist_ok=True)
        shutil.copyfile(save, path)
    return name, path


def state_step(tag):
    return {'expect_state': {expr: {'save_as': f'{key}_{tag}'} for key, expr in STATE.items()}}


def make_spec(fixture, mods, seconds, loads, sample, memory_gb):
    """The e2e spec: the state, a stretch of play, the state again; then per reload a save, its
    load, play and the state."""
    steps = [state_step('start'), {'run': {'seconds': seconds}}, state_step('end')]
    if loads:
        steps.append({'save': 'moono-reload'})
        for n in range(1, loads + 1):
            steps += [{'load': 'moono-reload'}, state_step(f'load{n}'), {'run': {'seconds': seconds}}, state_step(f'load{n}_end')]
    spec = {'from': fixture, 'mods': mods, 'memory_gb': memory_gb, 'steps': steps}
    if sample:
        spec['env'] = {'ONI_MEMORY_LINE_EVERY': str(sample)}
    return spec


def fixture_gb(path):
    size = os.path.getsize(path)
    return 6 if size < 5e6 else 11 if size < 15e6 else 15


def run_e2e(spec_path, run_id, platform, player, env, level):
    """Runs the spec in one player through runq (e2e.py and run.py queue themselves); returns
    e2e's exit code. The players run one invocation each, under one run id: under --player both
    e2e skips ours when the original fails, and a crash in the original is a finding here."""
    script = os.path.join(SCRIPTS, 'e2e.py') if platform == 'linux' else os.path.join(SCRIPTS, 'e2e-windows', 'run.py')
    cmd = [sys.executable, script, '--player', player, '--run-id', run_id, spec_path]
    full = dict(os.environ, **env, RUNQ_LEVEL=level)
    say(f'running {player}: ' + ' '.join(f'{k}={v}' for k, v in sorted(env.items())) + ' ' + ' '.join(cmd[1:]))
    return subprocess.run(cmd, env=full).returncode


# ---------------------------------------------------------------- the results


def read_json(path, default=None):
    try:
        with open(path, encoding='utf-8-sig') as f:
            return json.load(f)
    except (OSError, ValueError):
        return default


def player_log(folder, kind):
    for name in ('win-player.log', 'win-Player.log', 'stdout.txt', 'player.log', 'Player.log'):
        p = os.path.join(folder, name)
        if os.path.exists(p):
            return p
    return None


ORIGINAL_CRASH = re.compile(r'Crash!!!|Received signal SIG|Native Crash Reporting|Segmentation fault|=+ OUTPUTTING STACK TRACE')


def player_record(folder, kind):
    """What one player's run folder says: verdict and reasons, the recorded state, the memory
    samples and (ours) the memory lines, and how it ended."""
    result = read_json(os.path.join(folder, 'result.json'), {}) or {}
    values = read_json(os.path.join(folder, 'values.json'), []) or []
    state = {}
    for v in values:
        wanted = v.get('wanted')
        if isinstance(wanted, dict) and 'save_as' in wanted:
            state[wanted['save_as']] = v.get('value')
    rec = {'folder': folder, 'verdict': result.get('verdict'), 'reasons': result.get('reasons') or [], 'state': state}
    for name in ('memory-samples.jsonl', 'win-memory-samples.jsonl'):
        p = os.path.join(folder, name)
        if os.path.exists(p):
            rec['samples'] = memory.sample_summary(memory.read_samples(p))
            break
    log = player_log(folder, kind)
    rec['log'] = log
    if log:
        with open(log, encoding='utf-8', errors='replace') as f:
            lines = f.read().splitlines()
        if kind == 'ours':
            rec['memory_lines'] = memory.trend(memory.memory_lines(lines))
            rec['crash'] = runner_stop(ln for ln in lines if logsummary.CRASH_LINE.match(ln))
        else:
            rec['crash'] = [ln for ln in lines if ORIGINAL_CRASH.search(ln)][:12]
    steps = []
    p = os.path.join(folder, 'results.jsonl')
    if os.path.exists(p):
        with open(p, encoding='utf-8') as f:
            steps = [json.loads(ln) for ln in f if ln.strip()]
    rec['run_wall'] = sum(s.get('wall', 0) for s in steps if 'run' in s)
    return rec


# The record of a player the runner stopped at the end (Windows: killed by its run home), not a
# crash: an end "from outside", and the system's state line that goes with it.
RUNNER_STOP = re.compile(r'ended with 0xFFFFFFFF \(ended from outside|native crash: system commit ')


def runner_stop(record):
    """RECORD, or [] when all it says is that the runner stopped the player."""
    record = list(record)
    return [] if record and all(RUNNER_STOP.search(ln) for ln in record) else record


def as_number(v):
    """A recorded value as a number (E2eDriver may give numbers as text), else None."""
    if isinstance(v, bool):
        return None
    if isinstance(v, (int, float)):
        return v
    try:
        f = float(str(v).replace(',', ''))
    except ValueError:
        return None
    return int(f) if f.is_integer() else f


def delta(state, key, tags):
    """The sum of KEY's change over the stretches TAGS ([(start tag, end tag)]), or None."""
    total = None
    for a, b in tags:
        x, y = as_number(state.get(f'{key}_{a}')), as_number(state.get(f'{key}_{b}'))
        if x is not None and y is not None:
            total = (total or 0) + (y - x)
    return total


def stretches(loads):
    return [('start', 'end')] + [(f'load{n}', f'load{n}_end') for n in range(1, loads + 1)]


def table(records, loads):
    """The side-by-side table's lines."""
    kinds = [k for k in ('original', 'ours') if k in records]
    rows = []

    def row(name, fn):
        rows.append((name, [fn(records[k], k) for k in kinds]))

    tags = stretches(loads)
    row('loaded', lambda r, k: 'yes' if r['state'].get('cycle_start') is not None else 'no')
    if loads:
        row('reloads done', lambda r, k: f'{sum(1 for n in range(1, loads + 1) if r["state"].get(f"cycle_load{n}") is not None)}/{loads}')
    row('verdict', lambda r, k: r['verdict'] or 'none (did not run)')
    row('crashed', lambda r, k: ('yes: ' + r['crash'][0][:60]) if r.get('crash') else 'no')
    row('frames advanced', lambda r, k: num(delta(r['state'], 'frames', tags)))
    row('game seconds advanced', lambda r, k: num(delta(r['state'], 'game_seconds', tags), 0))
    row('cycles advanced', lambda r, k: num(delta(r['state'], 'cycle', tags)))
    row('wall time in run steps', lambda r, k: f'{r["run_wall"]:.0f} s')
    row('fps in run steps', lambda r, k: num((delta(r['state'], 'frames', tags) or 0) / r['run_wall'], 1) if r['run_wall'] else '?')
    last = tags[-1][1]
    for key in ('duplicants', 'pickupables', 'buildings'):
        row(f'{key} (start -> end)', lambda r, k, key=key: f'{num(r["state"].get(key + "_start"))} -> {num(r["state"].get(key + "_" + last))}')
    row('private steady / peak', lambda r, k: samples(r, 'private'))
    row('working set steady / peak', lambda r, k: samples(r, 'ws'))
    row('handles steady / peak', lambda r, k: samples(r, 'handles', raw=True))
    row(
        'private growth', lambda r, k: f'{r["samples"]["rate_mb_min"]:+.1f} MB/min' if r.get('samples') and r['samples'].get('rate_mb_min') is not None else '?'
    )
    row('memory lines (ours)', lambda r, k: mem_lines(r) if k == 'ours' else '-')
    row('engine / game objects (ours)', lambda r, k: objects(r) if k == 'ours' else '-')
    width = max(len(n) for n, _ in rows)
    cols = [max(len(k), *(len(str(v[i])) for _, v in rows)) for i, k in enumerate(kinds)]
    out = ['  '.join([' ' * width, *(k.ljust(c) for k, c in zip(kinds, cols))])]
    for name, values in rows:
        out.append('  '.join([name.ljust(width), *(str(v).ljust(c) for v, c in zip(values, cols))]))
    return out


def num(v, digits=None):
    if v is None:
        return '?'
    if isinstance(v, float) and digits is not None:
        return f'{v:,.{digits}f}'
    return f'{v:,}' if isinstance(v, int) else f'{v:,.0f}' if isinstance(v, float) else str(v)


def samples(r, key, raw=False):
    s = (r.get('samples') or {}).get(key)
    if not s:
        return '?'
    f = (lambda v: f'{v:,}') if raw else memory.fmt
    return f'{f(s["steady"])} / {f(s["peak"])}'


def mem_lines(r):
    t = r.get('memory_lines')
    if not t or 'private' not in t:
        return 'none'
    return f'{t["count"]} lines, private {memory.fmt(t["private"]["first"])} -> {memory.fmt(t["private"]["last"])}, managed {memory.fmt(t.get("managed", {}).get("last"))}'


def objects(r):
    c = ((r.get('memory_lines') or {}).get('counts') or {}).get('last') or {}
    if 'engine_objects' not in c:
        return '?'
    return f'{c["engine_objects"]:,} / {c.get("game_objects", 0):,}'


# ---------------------------------------------------------------- main


def main(argv):
    p = argparse.ArgumentParser(
        prog='moono compare',
        description='Play one save in the original (the frozen build of its update) and in ours (this checkout\'s Release build), with the same mods, through runq; print a side-by-side table.',
    )
    p.add_argument('--save', required=True, help='the save (.sav) to load; copied into a gitignored e2e fixture')
    g = p.add_mutually_exclusive_group()
    g.add_argument('--mods', help='Workshop IDs, comma-separated')
    g.add_argument(
        '--mods-from-zip', metavar='ZIP', help="a crash zip's mods (a path, crash ID or issue, as moono crash takes); its game tweaks too unless --tweaks"
    )
    p.add_argument('--minutes', type=float, default=5, help=f'game time per stretch of play, in minutes at speed {SPEED} (default 5: 15 game minutes)')
    p.add_argument('--platform', choices=('linux', 'windows'), default='linux')
    p.add_argument('--renderer', help='ours\' --renderer (Linux: any host value; Windows: WIN_RENDERER, default vulkan)')
    p.add_argument('--sample', choices=('memory',), help='sample both processes\' memory every --interval seconds, and ours\' memory line as often')
    p.add_argument('--interval', type=int, default=15, help='seconds between memory samples (default 15)')
    p.add_argument('--loads', type=int, default=0, help='then save, and load that save N times, playing --minutes after each load')
    p.add_argument('--player', choices=('both', 'ours', 'original'), default='both')
    p.add_argument('--build', type=int, help='the frozen game build to play on (default: the save\'s own when here, else the checkout\'s)')
    p.add_argument('--tweaks', help="ours' game tweaks, space- or comma-separated (E2E_GAME_TWEAKS; default e2e's: exact path-probe-repair)")
    p.add_argument('--memory-gb', type=float, help='the players\' memory budget each (default by the save\'s size: 6, 11 or 15)')
    p.add_argument('--level', default='user', help='runq level (default user)')
    p.add_argument('--name', help='a label for the run (default the save\'s file name)')
    p.add_argument('--json', action='store_true', help='print the records as JSON after the table')
    opts = p.parse_args(argv)

    save = os.path.abspath(opts.save)
    if not os.path.isfile(save):
        raise Failure(f'no such save: {opts.save}')
    saved = save_build(save)
    build, note = pick_build(saved, opts.platform, opts.build)
    say(f'compare: {os.path.basename(save)} (saved on build {saved}) on {note}, {opts.platform}')

    tweaks = None
    ids = []
    if opts.mods:
        ids = [m.strip() for m in re.split(r'[,\s]+', opts.mods) if m.strip()]
    elif opts.mods_from_zip:
        ids, tweaks = mods_from_zip(opts.mods_from_zip)
        say(f'mods from the zip: {len(ids)}' + (f'; its game tweaks: {len(tweaks)}' if tweaks else ''))
    bad = [i for i in ids if not re.fullmatch(r'\d+', i)]
    if bad:
        raise Failure(f'not Workshop IDs: {", ".join(bad)}')
    passed, skipped = gate_mods(ids, build)
    if ids:
        say(f'mods: {len(passed)} of {len(ids)} pass the mod gate')
    for i, why in skipped.items():
        say(f'  left out {i}: {why}')

    env = environment(build, opts.platform)
    if opts.tweaks:
        tweaks = [t for t in re.split(r'[,\s]+', opts.tweaks) if t]
    if tweaks is not None:
        env['E2E_GAME_TWEAKS'] = ' '.join(['none', *tweaks]) if tweaks else 'none'
    if opts.sample:
        env['E2E_SAMPLE_MEMORY'] = str(opts.interval)
    if opts.renderer:
        if opts.platform == 'windows':
            env['WIN_RENDERER'] = opts.renderer
        else:
            env['E2E_PLAYER_ARGS'] = (os.environ.get('E2E_PLAYER_ARGS', '') + f' --renderer {opts.renderer}').strip()

    fixture, fixture_path = place_fixture(save)
    label = re.sub(r'[^\w-]+', '-', opts.name or os.path.splitext(os.path.basename(save))[0]).strip('-').lower()[:40] or 'save'
    spec = make_spec(fixture, passed, round(opts.minutes * 60 * SPEED), opts.loads, opts.interval if opts.sample else None, opts.memory_gb or fixture_gb(save))
    spec_dir = os.path.join(OUT, 'moono-compare')
    os.makedirs(spec_dir, exist_ok=True)
    spec_name = f'moono-compare-{label}'
    spec_path = os.path.join(spec_dir, spec_name + '.yaml')
    with open(spec_path, 'w', encoding='utf-8') as f:
        f.write(f'# moono compare: {os.path.basename(save)} (saved on {saved}) on {note}; written {time.strftime("%Y-%m-%d %H:%M")}\n')
        f.write(json.dumps(spec, indent=1) + '\n')
    run_id = time.strftime('%Y%m%d-%H%M%S') + f'-{opts.platform}'
    codes = {}
    for player in ('original', 'ours') if opts.player == 'both' else (opts.player,):
        codes[player] = run_e2e(spec_path, run_id, opts.platform, player, env, opts.level)
    code = max(codes.values())

    folder = os.path.join(OUT, 'e2e', spec_name, run_id)
    records = {}
    for kind in ('original', 'ours'):
        runs = sorted(glob.glob(os.path.join(folder, f'{kind}-*')))
        if runs:
            records[kind] = player_record(runs[0], kind)
    print()
    print(
        f'moono compare: {os.path.basename(save)} on {note}, {opts.platform}; mods {len(passed)}'
        + (f' ({len(skipped)} left out)' if skipped else '')
        + '; e2e exit '
        + ', '.join(f'{k} {v}' for k, v in codes.items())
    )
    for i, why in skipped.items():
        print(f'  left out {i}: {why}')
    if not records:
        raise Failure(f'no run folders in {folder} (e2e exited {code})')
    print('\n'.join(table(records, opts.loads)))
    for kind, r in records.items():
        for reason in r['reasons'][:3]:
            print(f'  {kind}: {reason[:300]}')
        for line in (r.get('crash') or [])[:6]:
            print(f'  {kind} crash: {line[:300]}')
    print('run folders:')
    for kind, r in records.items():
        print(f'  {kind}: {r["folder"]}')
    print(f'spec: {spec_path}; fixture: {fixture_path} (gitignored; never commit it)')
    if opts.json:
        print(json.dumps({'build': build, 'note': note, 'mods': passed, 'skipped': skipped, 'records': records}, indent=1, default=str))
    return 0 if code == 0 else 1
