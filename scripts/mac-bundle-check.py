#!/usr/bin/env python3
"""Checks Moono's macOS app bundle (ARCHITECTURE §2, "The macOS app bundle"; docs/research/
macos-metal.md §19.9) on a Mac: the runners (.github/workflows/macos-package.yml) and the rented
Mac (§19).

    mac-bundle-check.py structure PLAYER_DIR
    mac-bundle-check.py launch --player EXE --game DIR --steam LIB --out DIR [--name NAME]
                        [--launch-option] [--via-shell] [--fullscreen] [--expect-game-mode] [--seconds N]

structure: PLAYER_DIR/OniMoono.app as scripts/check-macos-archive.py checks it in the archive
(the same files as the player's OniMoono and Restarter, executable; Info.plist an application of
the games category with LSSupportsGameMode; nothing else in the bundle), and what macOS says of
it: plutil's lint, codesign's reading of the executable, and Launch Services' record once the
bundle is registered (lsregister -dump): an application, not BackgroundOnly, of the games
category, with the bundle identifier.

launch: the player started as a person or Steam starts it, through EXE (player/OniMoono, the
versioned install's entry point, the Workshop item's OniMoono.sh, or the bundle's own executable;
with --via-shell its command line run by /bin/sh -c, as Steam runs a launch option),
with a window (960x540, or with --fullscreen 1920x1080 in a full-screen Space), without the game's
textures (ONI_NO_CONTENT). Within --seconds the game's process (the crash watcher's child, else
the process started) must run from OniMoono.app/Contents/MacOS (proc_pidpath) and Launch Services
must know it as a foreground application with Moono's bundle identifier (lsappinfo). gamepolicyd's
log is streamed through the run: "Found game ... pid=PID" says macOS takes it for a game, "Game mode
status is now on" that Game Mode is on (in a full-screen Space only). Both are printed; with
--expect-game-mode they are checks too (a runner's virtual machine may run no gamepolicyd). The
player is quit with SIGTERM. The game's log and the stream stay in --out.

Prints PASS or FAIL lines; exits 1 on a failed check. Not part of the product.
"""

import argparse
import ctypes
import os
import re
import shlex
import signal
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
BUNDLE_ID = 'io.github.tigin-backwards.OniMoono'
BUNDLE_EXE = '/OniMoono.app/Contents/MacOS/OniMoono'
LSREGISTER = '/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister'


def load(name, file):
    import importlib.util

    spec = importlib.util.spec_from_file_location(name, os.path.join(HERE, file))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


archive = load('check_macos_archive', 'check-macos-archive.py')
failures = []


def check(name, ok, detail=''):
    print(f'{"PASS" if ok else "FAIL"} {name}{": " + detail if detail else ""}', flush=True)
    if not ok:
        failures.append(name)


def run(*command):
    result = subprocess.run(command, capture_output=True, text=True)
    return (result.stdout + result.stderr).strip()


# ---------------------------------------------------------------- structure


def lsregister_record(bundle):
    """Launch Services' record of the bundle at `bundle` (lsregister -dump's block for it), as
    {key: value}; {} when it has none."""
    dump = run(LSREGISTER, '-dump')
    for block in re.split(r'\n-{20,}\n', dump):
        fields = {}
        for line in block.splitlines():
            m = re.match(r'([A-Za-z][A-Za-z ]*?):\s+(.*)', line)
            if m and m.group(1) not in fields:
                fields[m.group(1)] = m.group(2).strip()
        path = fields.get('path', '')
        if path.split(' (0x')[0].rstrip('/') == bundle.rstrip('/') and 'identifier' in fields:
            return fields
    return {}


def structure(args):
    player = os.path.abspath(args.player_dir)
    bundle = os.path.join(player, 'OniMoono.app')
    contents = os.path.join(bundle, 'Contents')
    for name in ('OniMoono', 'Restarter'):
        path = os.path.join(contents, 'MacOS', name)
        own = os.path.isfile(path) and b'_moono_crash_install\0' in open(path, 'rb').read()
        check(f"Contents/MacOS/{name} is Moono's own executable", own)
        check(f'Contents/MacOS/{name} is executable', os.access(path, os.X_OK))
    info_path = os.path.join(contents, 'Info.plist')
    problems = archive.info_problems(open(info_path, 'rb').read()) if os.path.isfile(info_path) else ['missing']
    check('Info.plist: an application of the games category with LSSupportsGameMode', not problems, '; '.join(problems))
    files = sorted(os.path.relpath(os.path.join(d, f), bundle) for d, _, names in os.walk(bundle) for f in names)
    want = ['Contents/Info.plist', 'Contents/MacOS/OniMoono', 'Contents/MacOS/Restarter', 'Contents/_CodeSignature/CodeResources']
    check('the bundle holds its executable, Restarter, Info.plist and seal only', files == want, ', '.join(files))
    links = [os.path.join(d, n) for d, dirs, names in os.walk(player) for n in dirs + names if os.path.islink(os.path.join(d, n))]
    check('no symbolic link in the player', not links, ', '.join(links[:5]))
    attributes = run('xattr', '-r', bundle)
    print(f'  extended attributes in the bundle: {attributes.replace(chr(10), "; ")[:300] or "none"}')
    check('plutil -lint', run('plutil', '-lint', info_path).endswith(': OK'))
    verify = run('codesign', '--verify', '--strict', '--deep', '-v', bundle)
    check(
        'codesign: the sealed bundle verifies', 'valid on disk' in verify and 'satisfies its Designated Requirement' in verify, verify.replace('\n', '; ')[:300]
    )
    print(f'  codesign: {run("codesign", "-dv", bundle).replace(chr(10), "; ")[:400]}')
    run(LSREGISTER, '-f', bundle)
    record = lsregister_record(bundle)
    shown = ('identifier', 'class', 'category', 'item flags', 'more flags', 'Game Mode', 'Identified Game')
    print(f'  lsregister: {"; ".join(f"{k}: {record[k]}" for k in shown if k in record)}')
    check('Launch Services: the bundle identifier', record.get('identifier') == BUNDLE_ID, record.get('identifier', 'no record'))
    category = record.get('category', '').split(' (')[0]
    check('Launch Services: the games category', category == 'public.app-category.games', category or 'none')
    flags = record.get('item flags', '')
    check('Launch Services: an application, not BackgroundOnly', 'application' in flags.split() and 'bg-only' not in flags, flags or 'no flags')
    check('Launch Services: supports Game Mode', 'supports-game-mode' in record.get('more flags', '').split(), record.get('more flags', 'none'))


# ---------------------------------------------------------------- launch


libproc = ctypes.CDLL('/usr/lib/libproc.dylib') if sys.platform == 'darwin' else None


def executable_of(pid):
    """The process's executable as the kernel has it (proc_pidpath: a link's target)."""
    buf = ctypes.create_string_buffer(4096)
    return buf.value.decode() if libproc and libproc.proc_pidpath(pid, buf, 4096) > 0 else ''


def descendants(pid):
    """`pid` and every process below it."""
    table = {}
    for line in run('ps', '-axo', 'pid=,ppid=').splitlines():
        parts = line.split()
        if len(parts) == 2:
            table.setdefault(int(parts[1]), []).append(int(parts[0]))
    found, todo = [], [pid]
    while todo:
        p = todo.pop()
        found.append(p)
        todo += table.get(p, [])
    return found


def launch_services(pid):
    """lsappinfo's record of the process, as {key: value}; {} when it has none."""
    asn = run('lsappinfo', 'find', f'pid={pid}').split('\n')[0].strip()
    if not asn or not asn.startswith('ASN'):
        return {}
    text = run('lsappinfo', 'info', '-long', asn)
    fields = {}
    for m in re.finditer(r'"?([A-Za-z][A-Za-z ]*?)"?\s*=\s*("([^"]*)"|[^\s,]+)', text):
        fields.setdefault(m.group(1).strip(), m.group(3) if m.group(3) is not None else m.group(2))
    fields['_text'] = text
    return fields


def launch(args):
    out = os.path.abspath(args.out)
    os.makedirs(out, exist_ok=True)
    name = args.name
    home = os.path.join(out, f'{name}-home')
    os.makedirs(home, exist_ok=True)
    log = os.path.join(out, f'{name}.log')
    w, h = (1920, 1080) if args.fullscreen else (960, 540)
    player = os.path.abspath(args.player)
    command = [player] if os.access(player, os.X_OK) else ['sh', player]
    if not args.launch_option:
        command += ['--game', args.game]
    command += ['--run-home', home, '--log', log, '--native-override', 'steam_api=' + args.steam, '--splash', 'none', '--log-paths', 'full', '--no-tweaks-menu']
    command += ['-screen-width', str(w), '-screen-height', str(h), '-screen-fullscreen', '1' if args.fullscreen else '0']
    if args.launch_option:
        app = args.game if args.game.endswith('.app') else os.path.join(args.game, 'OxygenNotIncluded.app')
        exe = os.path.join(app, 'Contents', 'MacOS', 'Oxygen Not Included')
        # The executable, as Steam's %command% names it, whether or not the (stripped) bundle
        # holds it: the player resolves the game from the path.
        command += ['--', exe]
    if args.via_shell:
        # As Steam runs a launch option: one shell command line, %command% replaced.
        command = ['/bin/sh', '-c', ' '.join(shlex.quote(c) for c in command)]
    env = dict(os.environ, ONI_NO_CONTENT='1', ONI_HOST_NO_DIALOG='1', ONI_MOONO_CRASH_DIALOG='off', ONI_UPDATE_RELEASES_URL='none')
    stream_file = open(os.path.join(out, f'{name}-gamepolicy.log'), 'w')
    stream = subprocess.Popen(
        ['log', 'stream', '--style', 'compact', '--level', 'debug', '--predicate', 'process == "gamepolicyd" OR process == "GamePolicyAgent"'],
        stdout=stream_file, stderr=subprocess.STDOUT,
    )  # fmt: skip
    time.sleep(2)
    print(f'== {name}: {" ".join(command[:1])} ...{" -- (the game)" if args.launch_option else ""}', flush=True)
    with open(os.path.join(out, f'{name}.stdout.txt'), 'w') as stdout:
        process = subprocess.Popen(command, stdout=stdout, stderr=subprocess.STDOUT, env=env, start_new_session=True)
    game, record, found, on, path = None, {}, '', '', ''
    deadline = time.monotonic() + args.seconds
    try:
        while time.monotonic() < deadline and process.poll() is None:
            time.sleep(2)
            if game is None:
                bundled = [p for p in descendants(process.pid) if executable_of(p).endswith(BUNDLE_EXE)]
                # The game is the youngest process from the bundle: the watcher's child.
                game = max(bundled) if bundled else None
            if game is None:
                continue
            path = path or executable_of(game)
            if not record.get('bundleID') and not record.get('CFBundleIdentifier'):
                record = launch_services(game)
            with open(stream_file.name, errors='replace') as f:
                policy = f.read()
            found = next((line for line in policy.splitlines() if 'Found game' in line and f'pid={game},' in line), found)
            if found and 'Game mode status is now on' in policy.split(found, 1)[-1]:
                on = 'Game mode status is now on'
            if record and (found or not args.expect_game_mode) and (on or not args.fullscreen):
                time.sleep(3)
                break
    finally:
        ended = process.poll()
        if ended is None:
            os.kill(process.pid, signal.SIGTERM)
            try:
                process.wait(60)
            except subprocess.TimeoutExpired:
                os.killpg(process.pid, signal.SIGKILL)
                process.wait()
        stream.terminate()
        stream.wait()
        stream_file.close()
    check(
        f'{name}: the game runs from the app bundle', game is not None, f'pid {game}' if game else f'no process from {BUNDLE_EXE} (the player ended: {ended})'
    )
    started = [line for line in open(log, errors='replace') if 'Moono starting:' in line][-1:] if os.path.exists(log) else []
    exe = re.search(r'exe=(\S.*?) game=', started[0]).group(1) if started else ''
    check(f'{name}: Environment.ProcessPath is the bundle\'s executable', exe.endswith(BUNDLE_EXE), exe or 'no "Moono starting" line in the log')
    ident = record.get('bundleID') or record.get('CFBundleIdentifier') or ''
    kind = record.get('type') or record.get('ApplicationType') or ''
    print(f'  {name}: lsappinfo: {" ".join(record.get("_text", "no record").split())[:600]}')
    check(f'{name}: Launch Services knows it with the bundle identifier', ident == BUNDLE_ID, ident or 'no record')
    check(f'{name}: Launch Services: a foreground application', kind.lower() == 'foreground', kind or 'no type')
    category = record.get('LSApplicationCategoryType', '')
    check(f'{name}: Launch Services: the games category', category == 'public.app-category.games', category or 'none')
    reason = re.search(r'labelReason=([^)]*\))', found)
    print(
        f'MEASURED {name}: gamepolicyd {"found a game, " + reason.group(1) if reason else "found no game"}; Game Mode {"on" if on else "not on"}; path {path}'
    )
    if args.expect_game_mode:
        check(f'{name}: gamepolicyd takes it for a game', bool(found), reason.group(1) if reason else 'no "Found game" for the pid')
        if args.fullscreen:
            check(f'{name}: Game Mode on in the full-screen Space', bool(on))


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    sub = parser.add_subparsers(dest='command', required=True)
    s = sub.add_parser('structure')
    s.add_argument('player_dir')
    a = sub.add_parser('launch')
    a.add_argument('--player', required=True, help='what starts Moono: player/OniMoono, an entry point, OniMoono.sh')
    a.add_argument('--game', required=True, help='OxygenNotIncluded.app, or the folder holding it')
    a.add_argument('--steam', required=True, help='the Steam double (tools/SteamStub/build.sh --dlc)')
    a.add_argument('--out', required=True)
    a.add_argument('--name', default='launch')
    a.add_argument('--launch-option', action='store_true', help="the game after --, as Steam's launch option gives it")
    a.add_argument('--via-shell', action='store_true', help='the command line run by /bin/sh -c, as Steam runs a launch option')
    a.add_argument('--fullscreen', action='store_true')
    a.add_argument('--expect-game-mode', action='store_true', help="gamepolicyd's verdicts are checks, not records")
    a.add_argument('--seconds', type=int, default=150)
    args = parser.parse_args()
    if sys.platform != 'darwin':
        sys.exit('mac-bundle-check: macOS only')
    if args.command == 'structure':
        structure(args)
    else:
        args.game, args.steam = os.path.abspath(args.game), os.path.abspath(args.steam)
        launch(args)
    print(f'mac-bundle-check: {len(failures)} failed' + (': ' + ', '.join(failures) if failures else ''))
    sys.exit(1 if failures else 0)


if __name__ == '__main__':
    main()
