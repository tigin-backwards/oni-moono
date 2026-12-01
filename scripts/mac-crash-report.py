#!/usr/bin/env python3
"""A Mac crash reported to the staging endpoints by the crash window's own buttons (docs/PLAN.md
M12 item 7, docs/research/macos-metal.md §14), on a macOS runner: the player crashes on purpose
(`--test-native-crash main`), the watcher shows the crash window, and real key presses (tools/
MacInput, CGEvent at the HID event tap) type a note, press "Send without a GitHub account" (the
zip's private upload, then crash-report, which files the anonymous issue) and then "Report on
GitHub" (the issue form's link with the crash ID, recorded through ONI_MOONO_CRASH_OPEN). The
upload goes to onimaxxing's staging deployment (ONI_MOONO_CRASH_UPLOAD_URL, the one remote root
the test override takes), which files into the staging crash repository, never production.

  mac-crash-report.py --helper MACINPUT --player OniMoono --game DIR --out DIR [--dump on|off] [--version vYYYY.MM.DD.NN]

With --dump off the dump's box is cleared before Send, so the zip holds the log alone: the
endpoints took only Windows minidumps and Linux ELF cores until onimaxxing's fix for Mach-O
cores (docs/research/macos-metal.md §14), and refused a Mac zip with its core.

Prints the record, the link Report opened and the window's state, with captures of the window
before and after; the issue it filed is read from the staging repository afterwards (the job has
no token for it). Exits 1 when the window did not show, the link has no crash ID, or the watcher
logged a failed upload or report. Not part of the product."""

import argparse
import importlib.util
import os
import re
import subprocess
import sys
import time
import urllib.parse

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
STAGING = 'https://staging.onimaxxing.pages.dev/api/moono'
NOTE = 'M12 staging check of the Mac crash window'


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, os.path.join(ROOT, 'scripts', file))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def shown(pid):
    out = subprocess.run(['ps', '-o', 'args=', '-p', str(pid)], capture_output=True, text=True).stdout
    return '--crash-window' in out


def capture(path):
    subprocess.run(['screencapture', '-x', '-R', '120,120,660,520', path], capture_output=True)
    return os.path.exists(path) and os.path.getsize(path) > 0


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('--helper', required=True)
    parser.add_argument('--player', required=True)
    parser.add_argument('--game', required=True)
    parser.add_argument('--out', required=True)
    parser.add_argument('--dump', choices=['on', 'off'], default='on', help="the dump's box as the window has it (on), or cleared")
    parser.add_argument('--version', default='v2026.12.01.99', help='the release the upload names (a commit build has none)')
    args = parser.parse_args()
    args.dump = args.dump == 'on'
    if sys.platform != 'darwin':
        sys.exit('mac-crash-report: macOS only')
    mi = load('macos_input', 'macos-input.py')
    out = os.path.abspath(args.out)
    live, home = os.path.join(out, 'live'), os.path.join(out, 'home')
    os.makedirs(live, exist_ok=True)
    os.makedirs(os.path.join(home, 'Downloads'), exist_ok=True)
    opened = os.path.join(out, 'opened.txt')
    env = dict(
        os.environ,
        HOME=home,
        ONI_UPDATE_RELEASES_URL='none',
        ONI_MOONO_CRASH_DIALOG='on',
        ONI_MOONO_CRASH_THEME='dark',
        ONI_MOONO_CRASH_WINDOW_AT='120,120',
        ONI_MOONO_CRASH_OPEN=opened,
        ONI_MOONO_CRASH_UPLOAD='on',
        ONI_MOONO_CRASH_UPLOAD_URL=STAGING,
        ONI_MOONO_CRASH_UPLOAD_VERSION=args.version,
    )
    err = open(os.path.join(out, 'player.err'), 'w')
    game = subprocess.Popen(
        [args.player, '--game', args.game, '--run-home', live, '--log', os.path.join(live, 'Player.log'), '--headless', '--frames', '300',
         '--game-tweak', 'none', '--splash', 'none', '--test-native-crash', 'main'],
        stdout=subprocess.DEVNULL, stderr=err, stdin=subprocess.DEVNULL, env=env,
    )  # fmt: skip
    problems = []
    deadline = time.monotonic() + 120
    while time.monotonic() < deadline and game.poll() is None and not shown(game.pid):
        time.sleep(0.2)
    if not shown(game.pid):
        print(f'mac-crash-report: no crash window (exit {game.poll()})')
        game.kill()
        return 1
    print(f'crash window shown, pid {game.pid}')
    time.sleep(2)
    keys = mi.MacInput(args.helper, open(os.path.join(out, 'macinput.log'), 'w'))
    try:
        print('event access: ' + str(keys.call('access', check=False)))
        keys.call('activate', game.pid, check=False)
        time.sleep(1)
        print('front: ' + str(keys.call('front', check=False)))
        capture(os.path.join(out, 'window-shown.png'))
        # The focus starts in the note: the note, then (as Linux's live check) the dump's box,
        # Close, Report, the link "Send without a GitHub account".
        keys.type_text(NOTE)
        keys.key('tab', 1)
        if not args.dump:
            keys.key('space', 1)  # the dump's box cleared: the zip holds the log alone
        for _ in range(3):
            keys.key('tab', 1)
        keys.key('space', 1)
        # The upload (the log and the Mach-O core, a few MB) and crash-report.
        time.sleep(30)
        capture(os.path.join(out, 'window-sent.png'))
        # Sending moved the focus to Close: Tab to Report, Return.
        keys.key('tab', 1)
        keys.key('return', 1)
        time.sleep(5)
        capture(os.path.join(out, 'window-reported.png'))
        keys.key('escape', 1)
    finally:
        keys.close()
    try:
        game.wait(30)
    except subprocess.TimeoutExpired:
        game.terminate()
        game.wait(30)
    print(f'watcher exit {game.returncode}')
    err.close()
    log = os.path.join(live, 'Player.log')
    record = []
    if os.path.exists(log):
        with open(log, encoding='utf-8', errors='replace') as f:
            record = [line.rstrip()[:400] for line in f if re.search(r'\[engine\] native crash', line)]
    for line in record[:12]:
        print(f'  record: {line}')
    stderr = open(os.path.join(out, 'player.err'), encoding='utf-8', errors='replace').read()
    for line in stderr.splitlines():
        if "didn't work" in line or "didn't go through" in line:
            problems.append(line.strip())
    link = open(opened, encoding='utf-8').read().strip() if os.path.exists(opened) else ''
    print(f'link: {link[:600]}')
    query = urllib.parse.parse_qs(urllib.parse.urlsplit(link[4:] if link.startswith('url ') else link).query)
    zip_field = query.get('zip', [''])[0]
    crash_id = re.search(r'\d{4}-\d{2}-\d{2}-[0-9a-f]{8}', zip_field)
    print(f'zip field: {zip_field}')
    print(f'title: {query.get("title", [""])[0]}')
    if not crash_id:
        problems.append('the link names no crash ID (no upload)')
    else:
        print(f'crash ID: {crash_id.group(0)}')
    zips = [n for n in os.listdir(live) if n.startswith('OniMoono-crash-') and n.endswith('.zip')]
    print(f'zip: {zips}')
    for line in problems:
        print(f'PROBLEM {line}')
    return 1 if problems else 0


if __name__ == '__main__':
    sys.exit(main())
