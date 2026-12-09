#!/usr/bin/env python3
"""The Moono launcher read and driven through Accessibility on macOS, as VoiceOver does
(docs/LAUNCHER.md, "Screen readers"; .github/workflows/macos-launcher.yml): the launcher started
in a run home with mods and saves made here, then tools/MacInput's axtree, axpress and axset
(AXUIElement, no mouse or keys) check the Play page's buttons and the pages' tabs, a mod's row and
its check box (pressed: mods.json changes), the Sandbox site field (its value set, a selection
set and read back, Add pressed: policy.json), and the Load picker's colonies, one opened and a
save pressed (ONI_LAUNCHER_NO_GAME: the launcher logs what it would start).

  mac-launcher-a11y.py --helper MACINPUT --player OniMoono --game DIR --out DIR

Writes each tree as read (ax-*.json). Exits 1 on any failed check. Not part of the product."""

import argparse
import importlib.util
import json
import os
import signal
import struct
import subprocess
import sys
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
failed = []


def check(ok, what, detail=''):
    print(('ok   ' if ok else 'FAIL ') + what + ('' if ok or not detail else f' ({detail})'), flush=True)
    if not ok:
        failed.append(what)
    return ok


def label(e):
    return e.get('title') or e.get('description') or (e.get('value') if isinstance(e.get('value'), str) else '') or ''


class Tree:
    def __init__(self, mi, pid, out):
        self.mi, self.pid, self.out, self.n = mi, pid, out, 0

    def read(self, name=None):
        answer = self.mi.call('axtree', self.pid, 14, check=False)
        if name:
            self.n += 1
            with open(os.path.join(self.out, f'ax-{self.n}-{name}.json'), 'w') as f:
                json.dump(answer, f, indent=1, ensure_ascii=False)
        return answer.get('elements', [])

    def find(self, roles, name=None, timeout=10, where=None):
        end = time.monotonic() + timeout
        while True:
            for e in self.read():
                if e.get('role') in roles and (name is None or label(e) == name) and (where is None or where(e)):
                    return e
            if time.monotonic() >= end:
                return None
            time.sleep(0.3)

    def press(self, e):
        return e is not None and self.mi.call('axpress', self.pid, e['path'], check=False).get('ok') is True

    def set(self, e, attribute, value):
        return e is not None and self.mi.call('axset', self.pid, e['path'], attribute, value, check=False).get('ok') is True


def wait(cond, timeout=10):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        try:
            if cond():
                return True
        except (OSError, ValueError, KeyError):
            pass
        time.sleep(0.3)
    return False


def seed(gs):
    os.makedirs(os.path.join(gs, 'mods', 'Local', 'MyLocalMod'), exist_ok=True)
    mods = {'version': 1, 'mods': [
        {'label': {'distribution_platform': 0, 'id': 'MyLocalMod', 'title': 'My Local Mod', 'version': 1}, 'status': 1, 'enabled': False,
         'enabledForDlc': ['', 'EXPANSION1_ID'], 'crash_count': 0, 'reinstall_path': None, 'staticID': 'me.local'},
        {'label': {'distribution_platform': 1, 'id': '3468585385', 'title': 'Blueprints Expanded', 'version': 1}, 'status': 1, 'enabled': False,
         'enabledForDlc': [''], 'crash_count': 0, 'reinstall_path': None, 'staticID': 'be'}]}  # fmt: skip
    json.dump(mods, open(os.path.join(gs, 'mods', 'mods.json'), 'w'))
    open(os.path.join(gs, 'mods', 'Local', 'MyLocalMod', 'mod.yaml'), 'w').write('title: My Local Mod\ndescription: A mod of its own.\n')
    now = time.time()
    for n, (name, files) in enumerate([('Alpha Base', ['Alpha Base.sav', 'auto_save/Alpha Base Cycle 5.sav']), ('Beta Colony', ['Beta Colony.sav'])]):
        for k, f in enumerate(files):
            path = os.path.join(gs, 'save_files', name, f)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            j = json.dumps({'numberOfCycles': 9 - k, 'numberOfDuplicants': 3, 'baseName': name, 'isAutoSave': k > 0, 'saveMajorVersion': 7,
                            'saveMinorVersion': 38, 'dlcId': None, 'dlcIds': ['EXPANSION1_ID']}).encode()  # fmt: skip
            open(path, 'wb').write(struct.pack('<IiIi', 1, len(j), 1, 1) + j)
            os.utime(path, (now - 3600 * (10 * n + k),) * 2)


def family(pid):
    """PID and its descendants (the player's native host runs the launcher in a child of its own)."""
    found = [pid]
    for p in found:
        r = subprocess.run(['pgrep', '-P', str(p)], capture_output=True, text=True, check=False)
        found += [int(c) for c in r.stdout.split()]
    return found


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    for a in ('--helper', '--player', '--game', '--out'):
        parser.add_argument(a, required=True)
    args = parser.parse_args()
    if sys.platform != 'darwin':
        sys.exit('mac-launcher-a11y: macOS only')
    spec = importlib.util.spec_from_file_location('macos_input', os.path.join(ROOT, 'scripts', 'macos-input.py'))
    mi_module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mi_module)
    out = os.path.abspath(args.out)
    home = os.path.join(out, 'home')
    support = os.path.join(home, 'Library', 'Application Support')
    gs = os.path.join(support, 'unity.Klei.Oxygen Not Included')
    policy = os.path.join(support, 'oni-moono', 'sandbox', 'policy.json')
    seed(gs)
    env = dict(os.environ, ONI_LAUNCHER_STEAM='off', ONI_ONIMAXXING='off', ONI_LAUNCHER_OFFLINE='1', ONI_UPDATE_RELEASES_URL='none',
               ONI_MOONO_ALLOW_MULTIPLE='1', ONI_LAUNCHER_NO_GAME='1')  # fmt: skip
    launcher = subprocess.Popen([args.player, '--game', args.game, '--run-home', home, '--launcher', 'on'],
                                stdout=open(os.path.join(out, 'stdout.txt'), 'w'), stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, env=env)  # fmt: skip
    mi = mi_module.MacInput(args.helper, open(os.path.join(out, 'macinput.log'), 'w'))
    t = Tree(mi, launcher.pid, out)
    try:
        # The window's process: the launcher's or a child's.
        window = None
        end = time.monotonic() + 60
        while time.monotonic() < end and window is None:
            for pid in family(launcher.pid):
                t.pid = pid
                window = next((e for e in t.read() if e.get('role') == 'AXWindow'), None)
                if window is not None:
                    break
            time.sleep(0.5)
        if not check(window is not None, 'the launcher window through Accessibility', f'Accessibility trusted: {mi.call("access", check=False).get("ax")}'):
            return 1
        play = t.find(('AXButton',), 'Play', timeout=20)
        t.read('play')
        check(play is not None and 'AXPress' in play.get('actions', []), 'the Play button: AXButton with AXPress')
        check(t.find(('AXButton',), 'Load…') is not None, 'Load… is a button')
        tab = t.find(('AXRadioButton',), 'Play')
        check(tab is not None, 'the pages are tabs (AXRadioButton)', str(tab))

        check(t.press(t.find(('AXRadioButton',), 'Mods')), 'the Mods tab pressed')
        box = t.find(('AXCheckBox',), 'My Local Mod', timeout=15)
        t.read('mods')
        if check(box is not None, "a mod's check box, named by the mod"):
            mods = os.path.join(gs, 'mods', 'mods.json')
            before = open(mods).read()
            check(t.press(box), 'the check box pressed')
            check(wait(lambda: open(mods).read() != before), 'the press acts (mods.json)')
        check(t.find(('AXTextField',), where=lambda e: label(e).startswith('Search ') or e.get('placeholder', '').startswith('Search ')) is not None,
              'the Mods search is a text field')  # fmt: skip

        t.press(t.find(('AXRadioButton',), 'Sandbox'))
        site = t.find(('AXTextField',), timeout=15, where=lambda e: 'example.com' in (e.get('description', '') + e.get('placeholder', '') + e.get('title', '')))
        t.read('sandbox')
        if check(site is not None, 'the Sandbox site field is a text field'):
            check(t.set(site, 'AXValue', 'mac.example.net'), 'its value set')
            check(wait(lambda: (t.find(('AXTextField',), timeout=0, where=lambda e: e.get('value') == 'mac.example.net')) is not None), 'the value reads back')
            site = t.find(('AXTextField',), timeout=2, where=lambda e: e.get('value') == 'mac.example.net') or site
            check(t.set(site, 'AXSelectedTextRange', '4 7'), 'a selection set')
            check(wait(lambda: t.find(('AXTextField',), timeout=0, where=lambda e: e.get('selectedText') == 'example') is not None), 'the selection reads back')
            check(t.press(t.find(('AXButton',), 'Add')), 'Add pressed')
            check(wait(lambda: 'mac.example.net' in open(policy).read()), 'the website is allowed (policy.json)')

        t.press(t.find(('AXRadioButton',), 'Play'))
        check(t.press(t.find(('AXButton',), 'Load…', timeout=15)), 'Load… pressed')
        alpha = t.find(('AXRow', 'AXOutlineRow', 'AXCell', 'AXGroup'), 'Alpha Base', timeout=15)
        t.read('load')
        check(t.find(('AXButton',), 'Play', timeout=1) is None, 'the page under the dialog is left out')
        if check(alpha is not None, 'a colony is a row of the tree'):
            check(t.press(alpha), 'the colony pressed (opens it)')
            save = t.find(('AXRow', 'AXOutlineRow', 'AXCell', 'AXGroup'), timeout=10, where=lambda e: label(e).startswith('Autosave'))
            t.read('load-open')
            check(t.press(save), 'a save pressed')
            log = os.path.join(gs, 'oni-moono', 'launcher.log')
            check(wait(lambda: 'Alpha Base Cycle 5.sav' in open(log).read()), 'the save loads (the launcher log)')
    finally:
        for pid in reversed(family(launcher.pid)):
            try:
                os.kill(pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
        launcher.wait()
    return 1 if failed else 0


if __name__ == '__main__':
    sys.exit(main())
