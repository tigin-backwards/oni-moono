#!/usr/bin/env python3
"""The Mac crash window through Accessibility (docs/research/macos-metal.md §26), as VoiceOver
reads and drives it: the player crashes on purpose (`--test-native-crash main`), the watcher shows
the crash window, and tools/MacInput's axtree, axpress and axset (AXUIElement, no mouse or keys)
check its elements: the headline and the error line as static texts; Show details, Close, Report
on GitHub and "Send without a GitHub account" as buttons; the dump's check box with its value; the
note as a text area with its placeholder; the frames inside the window; the focus. Then Show
details (the details' text appears, the button reads Hide details), the check box twice, the note
set and read back with its caret and a selection, the focus moved to Close, and Close, which ends
the watcher.

  mac-crash-a11y.py --helper MACINPUT --player OniMoono --game DIR --out DIR [--version vYYYY.MM.DD.NN] [-- PLAYER ARGS]

The upload is pointed at onimaxxing's staging deployment with a release's version, so that "Send
without a GitHub account" shows; nothing is sent (no Send or Report is pressed). Writes each tree
(ax-*.json) and captures of the window to DIR. Exits 1 on any failed check. Not part of the
product."""

import argparse
import importlib.util
import json
import os
import subprocess
import sys
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
STAGING = 'https://staging.onimaxxing.pages.dev/api/moono'
NOTE = 'Typed through Accessibility'


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, os.path.join(ROOT, 'scripts', file))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def shown(pid):
    out = subprocess.run(['ps', '-o', 'args=', '-p', str(pid)], capture_output=True, text=True).stdout
    return '--crash-window' in out


class Check:
    def __init__(self):
        self.failed = []

    def __call__(self, ok, what):
        print(('pass ' if ok else 'FAIL ') + what, flush=True)
        if not ok:
            self.failed.append(what)
        return ok


def tree(mi, pid, out, name):
    """The window's elements (the first window's children), with the whole answer kept in OUT."""
    answer = mi.call('axtree', pid, 3, check=False)
    with open(os.path.join(out, f'ax-{name}.json'), 'w') as f:
        json.dump(answer, f, indent=1, ensure_ascii=False)
    elements = answer.get('elements', [])
    window = next((e for e in elements if e['path'] == '0'), {})
    children = [e for e in elements if e['path'].count('.') == 1 and e['path'].startswith('0.')]
    print(f'-- {name}: {len(children)} elements, focused {answer.get("focused", {}) and answer["focused"].get("path")}')
    for e in children:
        label = e.get('title') or e.get('description') or ''
        value = e.get('value', '')
        value = (value[:60] + '…') if isinstance(value, str) and len(value) > 60 else value
        print(
            f'   {e["path"]:6} {e.get("role", "?"):13} {label!r:48} value={value!r} enabled={e.get("enabled")} focused={e.get("focused")} '
            f'frame={e.get("frame")} actions={e.get("actions", [])} settable={e.get("settable", [])}'
        )
    return window, children, answer.get('focused')


def find(children, role, title=None, prefix=None):
    for e in children:
        if e.get('role') != role:
            continue
        label = e.get('title') or e.get('description') or ''
        if title is not None and label != title:
            continue
        if prefix is not None and not label.startswith(prefix):
            continue
        return e
    return None


def inside(e, window):
    f, w = e.get('frame'), window.get('frame')
    if not f or not w:
        return False
    return (
        f['w'] > 0
        and f['h'] > 0
        and f['x'] >= w['x'] - 1
        and f['y'] >= w['y'] - 1
        and f['x'] + f['w'] <= w['x'] + w['w'] + 1
        and f['y'] + f['h'] <= w['y'] + w['h'] + 1
    )


def capture(window, path):
    f = window.get('frame')
    if not f:
        return
    region = '%d,%d,%d,%d' % (f['x'], f['y'], f['w'], f['h'])
    subprocess.run(['screencapture', '-x', '-R', region, path], capture_output=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('--helper', required=True)
    parser.add_argument('--player', required=True)
    parser.add_argument('--game', required=True)
    parser.add_argument('--out', required=True)
    parser.add_argument('--version', default='v2026.12.01.99', help='the release the upload names, so that Send shows (a commit build has none)')
    parser.add_argument('extra', nargs='*', help='more player arguments (after --)')
    args = parser.parse_args()
    if sys.platform != 'darwin':
        sys.exit('mac-crash-a11y: macOS only')
    mi_module = load('macos_input', 'macos-input.py')
    out = os.path.abspath(args.out)
    live, home = os.path.join(out, 'live'), os.path.join(out, 'home')
    os.makedirs(live, exist_ok=True)
    os.makedirs(os.path.join(home, 'Downloads'), exist_ok=True)
    env = dict(
        os.environ,
        HOME=home,
        ONI_UPDATE_RELEASES_URL='none',
        ONI_MOONO_CRASH_DIALOG='on',
        ONI_MOONO_CRASH_THEME='dark',
        ONI_MOONO_CRASH_WINDOW_AT='120,120',
        ONI_MOONO_CRASH_OPEN=os.path.join(out, 'opened.txt'),
        ONI_MOONO_CRASH_UPLOAD='on',
        ONI_MOONO_CRASH_UPLOAD_URL=STAGING,
        ONI_MOONO_CRASH_UPLOAD_VERSION=args.version,
        ONI_MOONO_CRASH_WINDOW_SECONDS='300',
    )
    err = open(os.path.join(out, 'player.err'), 'w')
    game = subprocess.Popen(
        [args.player, '--game', args.game, '--run-home', live, '--log', os.path.join(live, 'Player.log'), '--headless', '--frames', '300',
         '--game-tweak', 'none', '--splash', 'none', '--test-native-crash', 'main'] + args.extra,
        stdout=subprocess.DEVNULL, stderr=err, stdin=subprocess.DEVNULL, env=env,
    )  # fmt: skip
    deadline = time.monotonic() + 120
    while time.monotonic() < deadline and game.poll() is None and not shown(game.pid):
        time.sleep(0.2)
    check = Check()
    if not check(shown(game.pid), f'the crash window shown (pid {game.pid})'):
        game.kill()
        return 1
    time.sleep(3)
    mi = mi_module.MacInput(args.helper, open(os.path.join(out, 'macinput.log'), 'w'))
    try:
        access = mi.call('access', check=False)
        print('access: ' + json.dumps(access))
        window, children, focused = tree(mi, game.pid, out, '1-initial')
        capture(window, os.path.join(out, 'window-1-initial.png'))
        check(window.get('role') == 'AXWindow', f'the window: {window.get("role")} {window.get("title")!r}')
        texts = [e for e in children if e.get('role') == 'AXStaticText']
        check(
            len(texts) >= 2 and all(isinstance(e.get('value'), str) and e['value'] for e in texts[:2]),
            f'the headline and the error line as static texts ({len(texts)})',
        )
        check(bool(texts) and texts[0].get('value') == 'The game closed unexpectedly', 'the headline reads "The game closed unexpectedly"')
        toggle = find(children, 'AXButton', 'Show details')
        close = find(children, 'AXButton', 'Close')
        report = find(children, 'AXButton', 'Report on GitHub')
        send = find(children, 'AXButton', 'Send without a GitHub account')
        box = find(children, 'AXCheckBox', prefix='Include the crash dump')
        note = find(children, 'AXTextArea')
        for name, e in (('Show details', toggle), ('Close', close), ('Report on GitHub', report), ('Send without a GitHub account', send)):
            check(e is not None and 'AXPress' in e.get('actions', []) and e.get('enabled') is True, f'button "{name}" with AXPress, enabled')
        check(
            box is not None and box.get('value') in (0, 1) and 'AXPress' in box.get('actions', []),
            f'the check box {box and box.get("title")!r} with value {box and box.get("value")}',
        )
        check(note is not None and note.get('description') == 'What were you doing? (optional)' and note.get('value') == '' and 'AXValue' in note.get('settable', []),
              'the note: a text area, its placeholder as description, empty, value settable')  # fmt: skip
        check(bool(children) and all(inside(e, window) for e in children), 'every frame inside the window')
        check(
            note is not None and note.get('focused') is True and bool(focused) and focused.get('role') == 'AXTextArea',
            'the note has the focus (AXFocused, AXFocusedUIElement)',
        )
        count_closed = len(children)

        if toggle:
            r = mi.call('axpress', game.pid, 'Show details', check=False)
            check(r.get('ok') is True, f'AXPress Show details: {r.get("result")}')
            time.sleep(1)
            window, children, focused = tree(mi, game.pid, out, '2-details')
            capture(window, os.path.join(out, 'window-2-details.png'))
            check(find(children, 'AXButton', 'Hide details') is not None, 'the button now reads "Hide details"')
            check(
                len(children) == count_closed + 1 and sum(e.get('role') == 'AXStaticText' for e in children) == len(texts) + 1,
                'the details appear as one more static text',
            )
            check(all(inside(e, window) for e in children), 'every frame inside the grown window')

        if box:
            before = box.get('value')
            r = mi.call('axpress', game.pid, box['title'], check=False)
            _, children, _ = tree(mi, game.pid, out, '3-box')
            after = (find(children, 'AXCheckBox', prefix='Include the crash dump') or {}).get('value')
            check(r.get('ok') is True and after == 1 - before, f'AXPress on the check box: {before} -> {after}')
            mi.call('axpress', game.pid, box['title'], check=False)
            _, children, _ = tree(mi, game.pid, out, '4-box-again')
            again = (find(children, 'AXCheckBox', prefix='Include the crash dump') or {}).get('value')
            check(again == before, f'and back: {again}')

        note = find(children, 'AXTextArea')
        if note:
            r = mi.call('axset', game.pid, note['path'], 'AXValue', NOTE, check=False)
            window, children, _ = tree(mi, game.pid, out, '5-note')
            capture(window, os.path.join(out, 'window-5-note.png'))
            check(r.get('ok') is True and (find(children, 'AXTextArea') or {}).get('value') == NOTE, f'the note set and read back: {r.get("result")}')
            area = find(children, 'AXTextArea') or {}
            n = len(NOTE)
            check(
                area.get('characters') == n and area.get('selectedRange') == [n, 0] and area.get('selectedText') == '' and area.get('line') == 0,
                f'the caret after the set text: characters {area.get("characters")}, range {area.get("selectedRange")}, line {area.get("line")}',
            )
            check('AXSelectedTextRange' in area.get('settable', []), 'the note\'s selection settable')
            r = mi.call('axset', game.pid, area.get('path', '?'), 'AXSelectedTextRange', 0, 5, check=False)
            window, children, _ = tree(mi, game.pid, out, '5b-selection')
            capture(window, os.path.join(out, 'window-5b-selection.png'))
            area = find(children, 'AXTextArea') or {}
            check(
                r.get('ok') is True and area.get('selectedRange') == [0, 5] and area.get('selectedText') == NOTE[:5],
                f'the selection set to 0, 5: {area.get("selectedRange")} {area.get("selectedText")!r}',
            )

        close = find(children, 'AXButton', 'Close')
        if close:
            r = mi.call('axset', game.pid, close['path'], 'AXFocused', 'true', check=False)
            window, children, focused = tree(mi, game.pid, out, '6-focus-close')
            capture(window, os.path.join(out, 'window-6-focus-close.png'))
            check(
                r.get('ok') is True and bool(focused) and focused.get('title') == 'Close',
                f'AXFocused on Close moves the focus there: {focused and focused.get("title")}',
            )
            r = mi.call('axpress', game.pid, 'Close', check=False)
            check(r.get('ok') is True, f'AXPress Close: {r.get("result")}')
    finally:
        mi.close()
    try:
        game.wait(15)
        check(game.returncode >= 0, f'the watcher ended after Close with the game status, no signal of its own (exit {game.returncode})')
    except subprocess.TimeoutExpired:
        check(False, 'the watcher still runs 15 s after Close')
        game.terminate()
        game.wait(30)
    err.close()
    for what in check.failed:
        print(f'PROBLEM {what}')
    return 1 if check.failed else 0


if __name__ == '__main__':
    sys.exit(main())
