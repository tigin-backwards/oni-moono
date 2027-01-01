#!/usr/bin/env python3
"""Real macOS input and the window's modes, on a Mac (docs/PLAN.md M11 items 4 and 5,
.github/workflows/macos-input.yml): the player is driven with events posted as a mouse's and a
keyboard's are (tools/MacInput, CGEvent at the HID event tap), never with the player's scripted
or E2eDriver's synthetic input, and what they did is read back through E2eDriver (ui.find,
state.get, keys.log, screen.capture).

  macos-input.py --helper BIN probe --out DIR
  macos-input.py --helper BIN menu|colony --player EXE --game DIR --steam LIB --driver DIR [--save SAVE] --out DIR
  macos-input.py --helper BIN original --original APP --driver DIR --out DIR
  macos-input.py --helper BIN occlusion --player EXE --game DIR --steam LIB --driver DIR --out DIR
  macos-input.py --helper BIN scroll|ime --player EXE --game DIR --steam LIB --driver DIR --save SAVE [--original APP] --out DIR
      [--players ours-glfw,ours,original] [--windowed WxH] [--target hid|session] [--scratch-mac]

- probe (no game): event posting allowed or not (AXIsProcessTrusted, CGPreflightPostEventAccess),
  the screens and the display's modes, and text typed into TextEdit with key events and saved
  with Cmd+S, read back from the file.
- menu: the main menu windowed, at 960x540 for the input and 1024x640 for the window modes. The
  pointer's position as Input.mousePosition, real clicks on the video's close button and the menus,
  the key codes and characters of the number row, letters, function keys, the editing keys, the
  keypad and each modifier (keys.log), the wheel, text typed into the coordinate field with Cmd+A,
  Cmd+C and Cmd+V. Then the window's modes through the Graphics options, clicked: fullscreen and
  back, the window resized by dragging its edges, each with captures, the game's prefs and Unity's
  Screenmanager prefs; Cmd+Q quits. A second run starts from those prefs (fullscreen), goes
  windowed, and quits; a third starts windowed from them. Each key's code and character must be
  Unity's, or the original's once ci/macos/keys-original.json holds them.
- original (CI only: the runner's own home, as scripts/mac-original.py runs it): Klei's own Mac
  player through the menu's three runs, as measurements, never a failure; its keys go to
  OUT/keys-original.json, the source of ci/macos/keys-original.json.
- colony: SAVE resumed fullscreen at the display's 1024x768: Space pauses, F1 opens the oxygen overlay, the wheel zooms,
  Ctrl+1 and Shift+1 keep and return to a camera place, H goes home, a building selected with a
  click and renamed by typing (an Option dead key included) and Return, a right click
  deselects; then windowed and fullscreen again through the pause menu's Graphics options, the
  colony captured in each mode.
- occlusion: the main menu windowed at 960x540, then covered by an opaque window of the helper's
  (tools/MacInput `cover`) and uncovered (docs/research/macos-metal.md §16.4). While covered the
  Metal device must skip its drawables (MetalOcclusion), frames going on at a sane rate with no
  `nextDrawable` call; uncovered, drawables again. Also what Launch Services reports for the
  player's process (its embedded Info.plist: bundle identifier, application category). A second
  run with the skipping off (ONI_METAL_NO_OCCLUSION=1) measures what a covered window cost
  before, never a failure.
- scroll (docs/research/macos-metal.md §25): SAVE's colony, the same scroll events in ours and,
  with --original, in the original: line wheels, trackpad swipes (pixel deltas with scroll phases)
  and a fling (momentum phases), precise deltas without phases, one event a game frame; per
  gesture, each frame's Input.mouseScrollDelta and scroll axis, IMGUI's ScrollWheel deltas and
  the camera's zoom steps. Fails where ours differs from the original.
- ime: SAVE's colony, a building's rename field typed into with Korean 2-Set, Pinyin and
  Japanese Romaji, each selected (TISSelectInputSource) and the game activated again so the
  switch reaches it: after each key the field's text, what it shows and
  Input.compositionString, the keys the game saw, the candidate window (the game's own window
  above its main one), and Korean and a dead key outside the field; for the record also ours
  on GLFW's own text input (ONI_MAC_GLFW_TEXT_INPUT=1). Fails where ours differs from the
  original. On a rented Mac: --windowed 1440x900, --scratch-mac, --players.
- probe also posts the scroll stage's events into a window of the helper's and prints what
  AppKit's NSEvent makes of them.

Each stage passes when every check holds and the log has no exception or error signature outside
the build's budget (scripts/headless-smoke.py's). Captures and logs stay in --out; only verdicts
are printed. Not part of the product."""

import argparse
import importlib.util
import json
import math
import os
import shutil
import subprocess
import sys
import time
import traceback

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, os.path.join(ROOT, 'scripts', file))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


rs = load('render_smoke', 'render-smoke.py')
hs = rs.hs
dsc = load('device_scenes_compare', 'device-scenes-compare.py')
mo = load('mac_original', 'mac-original.py')
Failure = hs.StageFailure

# Carbon's virtual key codes (kVK_*, HIToolbox Events.h): the key's place on an ANSI keyboard.
VK = {
    'a': 0x00,
    's': 0x01,
    'd': 0x02,
    'f': 0x03,
    'h': 0x04,
    'g': 0x05,
    'z': 0x06,
    'x': 0x07,
    'c': 0x08,
    'v': 0x09,
    'b': 0x0B,
    'q': 0x0C,
    'w': 0x0D,
    'e': 0x0E,
    'r': 0x0F,
    'y': 0x10,
    't': 0x11,
    '1': 0x12,
    '2': 0x13,
    '3': 0x14,
    '4': 0x15,
    '6': 0x16,
    '5': 0x17,
    '=': 0x18,
    '9': 0x19,
    '7': 0x1A,
    '-': 0x1B,
    '8': 0x1C,
    '0': 0x1D,
    ']': 0x1E,
    'o': 0x1F,
    'u': 0x20,
    '[': 0x21,
    'i': 0x22,
    'p': 0x23,
    'return': 0x24,
    'l': 0x25,
    'j': 0x26,
    "'": 0x27,
    'k': 0x28,
    ';': 0x29,
    '\\': 0x2A,
    ',': 0x2B,
    '/': 0x2C,
    'n': 0x2D,
    'm': 0x2E,
    '.': 0x2F,
    'tab': 0x30,
    'space': 0x31,
    '`': 0x32,
    'backspace': 0x33,
    'escape': 0x35,
    'kpdot': 0x41,
    'kpstar': 0x43,
    'kpplus': 0x45,
    'kpslash': 0x4B,
    'kpenter': 0x4C,
    'kpminus': 0x4E,
    'kpequal': 0x51,
    'kp0': 0x52,
    'kp1': 0x53,
    'kp2': 0x54,
    'kp3': 0x55,
    'kp4': 0x56,
    'kp5': 0x57,
    'kp6': 0x58,
    'kp7': 0x59,
    'kp8': 0x5B,
    'kp9': 0x5C,
    'f1': 0x7A,
    'f2': 0x78,
    'f3': 0x63,
    'f4': 0x76,
    'f5': 0x60,
    'f6': 0x61,
    'f7': 0x62,
    'f8': 0x64,
    'f9': 0x65,
    'f10': 0x6D,
    'f11': 0x67,
    'f12': 0x6F,
    'f13': 0x69,
    'f14': 0x6B,
    'f15': 0x71,
    'home': 0x73,
    'pageup': 0x74,
    'delete': 0x75,
    'end': 0x77,
    'pagedown': 0x79,
    'left': 0x7B,
    'right': 0x7C,
    'down': 0x7D,
    'up': 0x7E,
}
# Modifiers: virtual key, CGEventFlags mask, and the device-dependent bit (IOLLEvent.h's
# NX_DEVICE*KEYMASK) that tells left from right.
MODS = {
    'shift': (0x38, 0x20000, 0x2),
    'rshift': (0x3C, 0x20000, 0x4),
    'ctrl': (0x3B, 0x40000, 0x1),
    'rctrl': (0x3E, 0x40000, 0x2000),
    'alt': (0x3A, 0x80000, 0x20),
    'ralt': (0x3D, 0x80000, 0x40),
    'cmd': (0x37, 0x100000, 0x8),
    'rcmd': (0x36, 0x100000, 0x10),
}
KEYPAD_FLAG = 0x200000  # kCGEventFlagMaskNumericPad
FN_FLAG = 0x800000  # kCGEventFlagMaskSecondaryFn: function keys, arrows and the editing keys
SHIFTED = dict(zip('~!@#$%^&*()_+{}|:"<>?', '`1234567890-=[]\\;\',./'))


class MacInput:
    """tools/MacInput's process: a command a line, a JSON reply a line. Points are the global
    display's (top left of the main display); the game's pixels go through `geometry`."""

    def __init__(self, helper, log=None):
        self.process = subprocess.Popen([helper], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, bufsize=1)
        self.held = []
        self.driver = None
        self.log = log
        self.origin, self.scale = (0.0, 0.0), (1.0, 1.0)

    def call(self, *words, check=True):
        line = ' '.join(str(w) for w in words)
        self.process.stdin.write(line + '\n')
        self.process.stdin.flush()
        answer = self.process.stdout.readline()
        if not answer:
            raise Failure(f'MacInput ended at {line!r}')
        result = json.loads(answer)
        if self.log:
            self.log.write(f'{line} -> {answer}')
        if check and not result.get('ok'):
            raise Failure(f'MacInput {line!r}: {result}')
        return result

    def close(self):
        self.process.stdin.close()
        self.process.wait(10)

    def frames(self, n):
        if self.driver:
            self.driver.frames(n)
        else:
            time.sleep(n / 30)

    # ---- where the game's pixels are on the display

    def window(self, pid):
        """The process's main window: its largest on-screen one, in points."""
        windows = [w for w in self.call('windows', pid)['windows'] if w['alpha'] > 0]
        if not windows:
            raise Failure(f'no on-screen window of pid {pid}')
        return max(windows, key=lambda w: w['w'] * w['h'])

    def geometry(self, pid, width, height, fullscreen):
        """The game's screen (WIDTH x HEIGHT pixels, Screen.width/height) on the display: a
        decorated window's content is its frame below the title bar, at the frame's width; a
        fullscreen window's content is its whole frame, the rendered frame stretched over it."""
        w = self.window(pid)
        sx = w['w'] / width
        if fullscreen:
            sy, top = w['h'] / height, w['y']
        else:
            sy, top = sx, w['y'] + w['h'] - height * sx
        self.origin, self.scale = (w['x'], top), (sx, sy)
        return {'frame': w, 'origin': self.origin, 'scale': self.scale, 'titlebar': top - w['y']}

    def point(self, x, y):
        return round(self.origin[0] + x * self.scale[0], 2), round(self.origin[1] + y * self.scale[1], 2)

    # ---- mouse

    def move(self, x, y, game=True):
        px, py = self.point(x, y) if game else (x, y)
        self.call('move', px, py)

    def click(self, x, y, button=0, mods=(), clicks=1):
        with self.modifiers(mods):
            self.move(x, y)
            self.frames(2)
            for n in range(1, clicks + 1):
                self.call('down', button, n)
                self.frames(2 if clicks == 1 else 1)
                self.call('up', button, n)
                self.frames(1)
            self.frames(2)

    def drag(self, start, end, steps=10, game=True):
        self.move(*start, game=game)
        self.frames(2)
        self.call('down', 0, 1)
        self.frames(2)
        for i in range(1, steps + 1):
            self.move(start[0] + (end[0] - start[0]) * i / steps, start[1] + (end[1] - start[1]) * i / steps, game=game)
            self.frames(1)
        self.call('up', 0, 1)
        self.frames(3)

    def scroll(self, x, y, lines):
        self.move(x, y)
        self.frames(2)
        for _ in range(abs(lines)):
            self.call('scroll', 1 if lines > 0 else -1)
            self.frames(1)
        self.frames(2)

    # ---- keyboard

    def flags(self, extra=0):
        value = extra
        for name in self.held:
            value |= MODS[name][1] | MODS[name][2]
        return value

    def modifier(self, name, down):
        if down:
            self.held.append(name)
        else:
            self.held.remove(name)
        self.call('flags', MODS[name][0], self.flags())

    class _Held:
        def __init__(self, keys, names):
            self.keys, self.names = keys, list(names)

        def __enter__(self):
            for n in self.names:
                self.keys.modifier(n, True)
            if self.names:
                self.keys.frames(2)

        def __exit__(self, *exc):
            for n in reversed(self.names):
                self.keys.modifier(n, False)
            if self.names:
                self.keys.frames(2)

    def modifiers(self, names):
        return self._Held(self, names)

    def key(self, combo, hold=2):
        """A combination such as 'ctrl+1', 'cmd+a', 'f1', 'kp5' or a modifier alone ('rshift')."""
        *mods, key = combo.split('+')
        if key in MODS and not mods:
            self.modifier(key, True)
            self.frames(hold)
            self.modifier(key, False)
            self.frames(2)
            return
        vk = VK[key]
        extra = KEYPAD_FLAG if key.startswith('kp') else FN_FLAG if key in FN_KEYS else 0
        with self.modifiers(mods):
            self.call('key', vk, 1, self.flags(extra))
            self.frames(hold)
            self.call('key', vk, 0, self.flags(extra))
            self.frames(2)

    def type_text(self, text):
        """Types TEXT with the US layout's keys (Shift for its shifted characters), as a person
        does: each character's key down and up."""
        for ch in text:
            if ch == ' ':
                self.key('space', 1)
            elif ch in SHIFTED or ch.isupper():
                self.key('shift+' + SHIFTED.get(ch, ch.lower()), 1)
            elif ch in VK:
                self.key(ch, 1)
            else:
                raise Failure(f'no US key types {ch!r}')


FN_KEYS = {k for k in VK if k.startswith('f') and k[1:].isdigit()} | {'home', 'end', 'pageup', 'pagedown', 'delete', 'left', 'right', 'up', 'down'}


# ---------------------------------------------------------------- the probe (no game)


def probe(args):
    """What the runner allows, and the helper's events into a real application's window."""
    os.makedirs(args.out, exist_ok=True)
    keys = MacInput(args.helper, open(os.path.join(args.out, 'probe-events.txt'), 'w'))
    access = keys.call('access')
    print(f'access: Accessibility {access["ax"]}, post events {access["post"]}, listen {access["listen"]}')
    if not access['post']:
        print(f'request post access: {keys.call("request")}')
    for s in keys.call('screens')['screens']:
        print(f'screen {s["name"]}: frame {s["frame"]}, visible {s["visible"]}, backing scale {s["scale"]}')
    modes = keys.call('modes')
    print(f'display: {modes["bounds"]} points, {modes["pixels"]} pixels, current mode {modes["current"]}')
    for i, m in enumerate(modes['modes']):
        print(f'  mode {i}: {m["w"]}x{m["h"]} points, {m["pw"]}x{m["ph"]} pixels, {m["hz"]} Hz, desktop {m["gui"]}')
    ok = True
    for target in ('hid', 'session'):
        keys.call('target', target)
        ok &= textedit(keys, args.out, target)
    keys.call('target', 'hid')
    ok &= scroll_probe(keys, args.out)
    keys.close()
    print(f'{"PASS" if ok else "FAIL"} probe')
    return ok


def textedit(keys, out, target):
    """TextEdit opened on an empty file, clicked into, typed into and saved with Cmd+S."""
    path = os.path.join(out, f'typed-{target}.txt')
    open(path, 'w').close()
    subprocess.run(['open', '-a', 'TextEdit', path], check=True)
    pid = None
    for _ in range(60):
        found = subprocess.run(['pgrep', '-x', 'TextEdit'], capture_output=True, text=True).stdout.split()
        if found:
            pid = int(found[0])
            try:
                keys.window(pid)
                break
            except Failure:
                pass
        time.sleep(0.5)
    if not pid:
        print(f'textedit ({target}): TextEdit did not open')
        return False
    keys.call('activate', pid, check=False)
    time.sleep(1)
    w = keys.window(pid)
    keys.move(w['x'] + w['w'] / 2, w['y'] + w['h'] / 2, game=False)
    time.sleep(0.3)
    cursor = keys.call('cursor')
    keys.call('down', 0, 1)
    keys.call('up', 0, 1)
    time.sleep(0.5)
    front = keys.call('front')['pid']
    text = 'Hello, Moono! 123'
    keys.type_text(text)
    keys.key('cmd+s')
    time.sleep(2)
    typed = open(path, encoding='utf-8', errors='replace').read()
    subprocess.run(['osascript', '-e', 'tell application "TextEdit" to quit saving no'], capture_output=True)
    time.sleep(1)
    ok = typed == text
    print(
        f'textedit ({target}): window {w["w"]:.0f}x{w["h"]:.0f} at {w["x"]:.0f},{w["y"]:.0f}; pointer moved to '
        f'{cursor["x"]:.0f},{cursor["y"]:.0f}; frontmost {"TextEdit" if front == pid else front}; file {typed!r} '
        f'({"typed and saved" if ok else "not as typed"})'
    )
    return ok


def scroll_probe(keys, out):
    """GESTURES' events into a window of the helper's: what AppKit's NSEvent makes of them
    (deltaY, scrollingDeltaY, hasPreciseScrollingDeltas, the phases), the ground truth for what
    each player reads (docs/research/macos-metal.md §25)."""
    keys.call('listen', 200, 200, 400, 300)
    keys.move(400, 350, game=False)
    time.sleep(0.3)
    keys.call('drain', 0.2)
    table = {}
    for name, events in GESTURES:
        for dy, dx, phase, momentum, units in events:
            keys.call('gesture', dy, dx, phase, momentum, units)
            time.sleep(0.016)
        got = keys.call('drain', 0.4)['events']
        table[name] = got
        print(f'nsevent {name}: {len(got)} events of {len(events)} posted')
        for e in got:
            print(
                f'    deltaY {e["deltaY"]:g} deltaX {e["deltaX"]:g} scrollingDeltaY {e["scrollingDeltaY"]:g} scrollingDeltaX {e["scrollingDeltaX"]:g} '
                f'precise {e["precise"]} phase {e["phase"]} momentum {e["momentumPhase"]} inverted {e["inverted"]}; '
                f'CGEvent lines {e.get("cg.line1", 0):g},{e.get("cg.line2", 0):g} fixed {e.get("cg.fixed1", 0):g},{e.get("cg.fixed2", 0):g} '
                f'points {e.get("cg.point1", 0):g},{e.get("cg.point2", 0):g} continuous {e.get("cg.continuous", 0):g}'
            )
    keys.call('unlisten')
    with open(os.path.join(out, 'nsevent-scroll.json'), 'w') as f:
        json.dump(table, f, indent=1)
    natural = subprocess.run(['defaults', 'read', '-g', 'com.apple.swipescrolldirection'], capture_output=True, text=True).stdout.strip()
    print(f'nsevent: natural scrolling (com.apple.swipescrolldirection) {natural or "unset"}')
    ok = all(table[name] for name, _ in GESTURES)
    print(f'{"PASS" if ok else "FAIL"} nsevent scroll: every gesture reached the window')
    return ok


# ---------------------------------------------------------------- the player


class Run:
    """One player run with the helper aimed at its window and E2eDriver reading it back."""

    def __init__(self, args, stage, home, extra=(), window_args=True, original=False):
        self.args, self.stage, self.original = args, stage, original
        self.player = OriginalPlayer(args, stage, window_args, extra) if original else Player(args, stage, home, extra, window_args)
        self.deadline = time.monotonic() + args.timeout
        self.keys = MacInput(args.helper, open(os.path.join(args.out, stage + '-events.txt'), 'w'))
        self.driver = None
        self.checks = []
        self.diagnosed = False
        self.game_pid = None

    @property
    def pid(self):
        """The game's process: the player's, or with our own executable over the apphost (the
        occlusion stage) its child, the crash watcher being the process started."""
        if self.game_pid is None and self.driver:
            try:
                self.game_pid = self.state('type:System.Diagnostics.Process::GetCurrentProcess().Id')
            except Failure:
                self.game_pid = 0
        return self.game_pid or self.player.process.pid

    def connect(self):
        self.driver = hs.Driver(self.player, self.deadline)
        # A game that stops answering fails the run instead of holding the job to its timeout.
        self.driver.sock.settimeout(180)
        self.keys.driver = self.driver

    def state(self, expr):
        return self.driver.request('state.get', expr=expr)['value']

    def check(self, name, ok, detail=''):
        self.checks.append((name, bool(ok)))
        print(f'  {"ok  " if ok else "FAIL"} {self.stage} ({self.player.seconds():.0f} s): {name}{": " + detail if detail else ""}')
        if not ok and self.driver and (not self.diagnosed or name == 'the run'):
            diagnose(self, 'the-run' if self.diagnosed else 'first-failure')
            self.diagnosed = True
        return ok

    def screen(self):
        return self.state('UnityEngine.Screen.width'), self.state('UnityEngine.Screen.height'), self.state('UnityEngine.Screen.fullScreen')

    def aim(self):
        """The helper's geometry from the window's frame and Screen.width/height."""
        width, height, fullscreen = self.screen()
        g = self.keys.geometry(self.pid, width, height, fullscreen)
        f = g['frame']
        return (
            f'{width}x{height} {"fullscreen" if fullscreen else "windowed"}, window {f["w"]:.0f}x{f["h"]:.0f} at {f["x"]:.0f},{f["y"]:.0f} '
            f'(layer {f["layer"]}), title bar {g["titlebar"]:.0f}, {g["scale"][0]:.3f} points a pixel'
        )

    def find(self, path=None, text=None, under=None):
        """The first element QUERY finds with its center on screen, else the first with a part on
        screen (a button the layout cuts at the window's edge, as the main menu's lower buttons
        at 960x540), its center moved into that part, where a person would click it."""
        query = {k: v for k, v in (('path', path), ('text', text), ('under', under)) if v}
        found = self.driver.find(**query)
        for e in found:
            if e.get('onscreen'):
                return e
        width, height, _ = self.screen()
        for e in found:
            r = e.get('rect') or {}
            x0, y0 = max(r.get('x', 0), 0), max(r.get('y', 0), 0)
            x1, y1 = min(r.get('x', 0) + r.get('w', 0), width), min(r.get('y', 0) + r.get('h', 0), height)
            if x1 - x0 >= 4 and y1 - y0 >= 4:
                return dict(e, center={'x': (x0 + x1) / 2, 'y': (y0 + y1) / 2})
        raise Failure(f'nothing on screen for {query}: {[e.get("rect") for e in found][:3]}')

    def click(self, path=None, text=None, under=None, button=0, wait=True):
        element = self.driver.wait(path, 'stable') if path and wait else None
        if not element or not element.get('onscreen'):
            element = self.find(path, text, under)
        hit = element.get('hit') or {}
        if hit.get('relation') in ('other', 'ancestor'):
            raise Failure(f'{element["path"]} is covered by {hit.get("path")}')
        c = element['center']
        self.keys.click(c['x'], c['y'], button)
        return element

    def mouse_at(self, x, y):
        """Input.mousePosition after a real move to x, y (top-left pixels)."""
        self.keys.move(x, y)
        self.keys.frames(3)
        p = self.state('UnityEngine.Input.mousePosition')
        height = self.state('UnityEngine.Screen.height')
        return p['x'], height - p['y']

    def capture(self, name):
        result = self.driver.request('screen.capture', name=name)
        shutil.copy(result['path'], os.path.join(self.args.out, f'{self.stage}-{name}.png'))
        # What the display shows (the window server's picture): the window's place and mode.
        subprocess.run(['screencapture', '-x', os.path.join(self.args.out, f'{self.stage}-{name}-display.png')], capture_output=True)
        return f'{result["w"]}x{result["h"]}'

    def finish(self, extra_ok=True, quit_by_cmd_q=False):
        code = None
        if quit_by_cmd_q and self.player.process.poll() is None:
            # Timed, not by the game's frames: the game quits while the keys are down.
            if self.driver:
                self.driver.close()
                self.driver = None
            self.keys.driver = None
            held = keyboard(self)
            self.keys.key('cmd+q')
            code = self.player.wait(120)
            self.check('Cmd+Q quits the game', code is not None, f'exit code {code}' + ('' if code is not None else f'; before the keys, {held}'))
        if self.driver:
            self.driver.close()
        code = self.player.stop()
        self.keys.close()
        failed = [n for n, ok in self.checks if not ok]
        ok = extra_ok and not failed and bool(self.checks)
        detail = f'{len(self.checks) - len(failed)} of {len(self.checks)} checks' + (f' (failed: {", ".join(failed)})' if failed else '')
        if self.original:
            # The original's runs are measurements: what ours is compared with, never a failure.
            print(f'MEASURED {self.stage}: {detail} (exit code {code} after {self.player.seconds():.0f} s)')
            return True
        return hs.verdict(
            self.stage,
            ok,
            hs.new_signatures(self.player.log, self.args.budget),
            f'{detail} (exit code {code} after {self.player.seconds():.0f} s)',
            self.args.out,
        )


class OriginalPlayer(rs.Player):
    """Klei's own Mac player (scripts/mac-original.py: the bundle prepared, the runner's home), at
    ARGS.window, windowed, when WINDOW_ARGS, and EXTRA after them."""

    def __init__(self, args, stage, window_args, extra=()):
        self.log = os.path.join(args.out, stage + '.log')
        command = [mo.bundle_executable(args.original), '-logFile', self.log]
        if window_args:
            command += ['-screen-width', str(args.window[0]), '-screen-height', str(args.window[1]), '-screen-fullscreen', '0']
        command += list(extra)
        env = dict(os.environ, E2E_DRIVER_PORT=str(hs.DRIVER_PORT))
        self.start = time.monotonic()
        with open(os.path.join(args.out, stage + '.stdout.txt'), 'w') as out:
            self.process = subprocess.Popen(command, stdout=out, stderr=subprocess.STDOUT, env=env)


class Player(rs.Player):
    """render-smoke's player, focused (real input goes to the key window), with Unity's window
    arguments when WINDOW_ARGS (else the window comes from the prefs) and EXTRA after them."""

    def __init__(self, args, stage, home, extra, window_args):
        self.log = os.path.join(args.out, stage + '.log')
        command = [
            args.player,
            '--game',
            args.game,
            '--run-home',
            home,
            '--renderer',
            args.renderer,
            '--log',
            self.log,
            '--native-override',
            'steam_api=' + args.steam,
            '--splash',
            'none',
            '--log-paths',
            'full',
            '--no-tweaks-menu',
        ]
        if window_args:
            command += ['-screen-width', str(args.window[0]), '-screen-height', str(args.window[1]), '-screen-fullscreen', '0']
        command += list(extra)
        env = dict(
            os.environ,
            ONI_NO_CONTENT='1',
            ONI_HOST_NO_DIALOG='1',
            ONI_MOONO_CRASH_DIALOG='off',
            ONI_UPDATE_RELEASES_URL='none',
            ONI_FIXED_FRAME_SECONDS='0.016666668',
            E2E_DRIVER_PORT=str(hs.DRIVER_PORT),
        )
        self.start = time.monotonic()
        with open(os.path.join(args.out, stage + '.stdout.txt'), 'w') as out:
            self.process = subprocess.Popen(command, stdout=out, stderr=subprocess.STDOUT, env=env)


def focus(run):
    """The player's application active and its window key: activated, then clicked on the
    window's title bar (or, without one, the content's top left corner), as a person does."""
    run.keys.call('activate', run.pid, check=False)
    run.keys.frames(10)
    width, height, fullscreen = run.screen()
    g = run.keys.geometry(run.pid, width, height, fullscreen)
    if g['titlebar'] > 4:
        f = g['frame']
        run.keys.move(f['x'] + f['w'] / 2, f['y'] + g['titlebar'] / 2, game=False)
        run.keys.frames(2)
        run.keys.call('down', 0, 1)
        run.keys.frames(2)
        run.keys.call('up', 0, 1)
        run.keys.frames(5)
    else:
        run.keys.click(2, 2)
    front = run.keys.call('front')['pid']
    focused = run.state('KInputManager.isFocused')
    holder = run.keys.call('focus', run.pid, check=False).get('axFocusedPid')
    run.check(
        'the window has the focus',
        # holder None: a helper built before its focus command, which leaves it unchecked.
        front == run.pid and holder in (run.pid, None) and focused is not False,
        f'frontmost pid {front} (player {run.pid}), KInputManager.isFocused {focused}; {keyboard(run)}',
    )


def keyboard(run):
    """Who has the keyboard: Accessibility's focused application, which a system dialog left on
    screen (a crash alert, an authorization prompt) holds while the menu bar shows the game as
    frontmost (docs/research/macos-metal.md §19.8)."""
    f = run.keys.call('focus', run.pid, check=False)
    if not f.get('ok'):
        return f'keyboard unknown ({f.get("error")})'
    return f'keyboard at {f["axFocusedName"]!r} (pid {f["axFocusedPid"]}), focused window {f["focusedWindow"]!r}'


def diagnose(run, label):
    """What holds the input where a check failed: the frontmost application, the modifiers the
    system has down, the game's screen stack, and the display."""
    try:
        front = run.keys.call('front')
        held = run.keys.call('held')
        print(f'    {label}: frontmost {front["name"]!r} (pid {front["pid"]}), flags {held["flags"]:#x}, modifier keys down {held["down"]}')
        print(f'    {label}: {keyboard(run)}')
        stack = run.driver.request('state.each', expr='KScreenManager.Instance.screenStack', members=['.name', '.isActiveAndEnabled'])
        print(f'    {label}: screen stack {stack["items"]}')
        subprocess.run(['screencapture', '-x', os.path.join(run.args.out, f'{run.stage}-diagnose-{label}.png')], capture_output=True)
    except (Failure, OSError, ValueError, KeyError) as e:
        print(f'    {label}: no diagnosis ({e})')


def selected(run):
    try:
        return run.state('selected:name')
    except Failure:
        return None


def pointer(run):
    """Input.mousePosition where the pointer was moved, at three places."""
    width, height, _ = run.screen()
    worst = 0.0
    for x, y in ((40, 30), (width / 2, height / 2), (width - 50, height - 20)):
        got = run.mouse_at(x, y)
        worst = max(worst, abs(got[0] - x), abs(got[1] - y))
    return run.check('Input.mousePosition follows the pointer', worst <= 1.01, f'largest difference {worst:.2f} pixels')


def key_log(run):
    run.driver.request('keys.log', on=True)


def key_read(run):
    s = lambda name: run.state(f'type:E2eDriver.KeyLog::{name}') or ''
    return {'down': s('Down'), 'events': s('Events'), 'chars': s('Chars'), 'wheel': s('Wheel'), 'wheelEvents': s('WheelEvents'), 'mouse': s('MouseDown')}


# The key code names Unity gives each key (KeyCode), as KeyLog writes them; '|' between names
# of one value (KeyCode's aliases, of which ToString gives one).
KEYS = [
    ('shift', 'LeftShift', ''),
    ('ctrl', 'LeftControl', ''),
    ('alt', 'LeftAlt', ''),
    ('cmd', 'LeftCommand|LeftApple|LeftMeta', ''),
    ('a', 'A', 'a'),
    ('z', 'Z', 'z'),
    ('q', 'Q', 'q'),
    ('m', 'M', 'm'),
    *[(d, 'Alpha' + d, d) for d in '1234567890'],
    ('-', 'Minus', '-'),
    ('=', 'Equals', '='),
    ('[', 'LeftBracket', '['),
    (']', 'RightBracket', ']'),
    ('\\', 'Backslash', '\\'),
    (';', 'Semicolon', ';'),
    ("'", 'Quote', "'"),
    (',', 'Comma', ','),
    ('.', 'Period', '.'),
    ('/', 'Slash', '/'),
    ('`', 'BackQuote', '`'),
    ('space', 'Space', ' '),
    ('return', 'Return', '\n'),
    ('tab', 'Tab', '\t'),
    ('backspace', 'Backspace', ''),
    ('delete', 'Delete', ''),
    ('home', 'Home', ''),
    ('end', 'End', ''),
    ('pageup', 'PageUp', ''),
    ('pagedown', 'PageDown', ''),
    ('left', 'LeftArrow', ''),
    ('right', 'RightArrow', ''),
    ('up', 'UpArrow', ''),
    ('down', 'DownArrow', ''),
    *[(f'f{n}', f'F{n}', '') for n in (1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 13)],
    # The system's: the display's brightness by default (F11, Show Desktop, is not pressed).
    ('f14', '', ''),
    ('f15', '', ''),
    *[(f'kp{d}', f'Keypad{d}', '') for d in '0123456789'],
    ('kpdot', 'KeypadPeriod', ''),
    ('kpslash', 'KeypadDivide', ''),
    ('kpstar', 'KeypadMultiply', ''),
    ('kpminus', 'KeypadMinus', ''),
    ('kpplus', 'KeypadPlus', ''),
    ('kpenter', 'KeypadEnter', '\n'),
    ('kpequal', 'KeypadEquals', ''),
    # The right-hand modifiers far from the left ones: a modifier pressed twice in a row is a
    # system shortcut (Control twice starts dictation where there is no Globe key).
    ('rshift', 'RightShift', ''),
    ('rctrl', 'RightControl', ''),
    ('ralt', 'RightAlt', ''),
    ('rcmd', 'RightCommand|RightApple|RightMeta', ''),
]


# The original Mac player's answers to KEYS (the `original` stage's keys-original.json, from a
# run on macos-latest), which ours must give key for key.
KEYS_REFERENCE = os.path.join(ROOT, 'ci', 'macos', 'keys-original.json')


def keys_stage(run):
    """Each key of KEYS alone: the key code Input.GetKeyDown gives, the IMGUI KeyDown event's,
    and the character typed (letters, digits and punctuation type themselves; the keypad's
    digits are not checked as characters)."""
    wrong, table = [], {}
    reference = os.path.join(run.args.out, 'keys-original.json')
    original = None
    if not run.original and os.path.exists(KEYS_REFERENCE):
        with open(KEYS_REFERENCE) as f:
            original = json.load(f)
    for key, codes, char in KEYS:
        key_log(run)
        run.keys.key(key)
        got = key_read(run)
        table[key] = [got['down'], got['events'], got['chars']]
        names = codes.split('|')
        if original is not None:
            if table[key] != original.get(key):
                wrong.append(f'{key}: down {got["down"]!r}, events {got["events"]!r}, typed {got["chars"]!r}; the original {original.get(key)}')
        elif got['down'] not in names:
            wrong.append(f'{key}: GetKeyDown {got["down"]!r}, wanted {codes}')
        elif key in MODS and got['events']:
            # Klei's Mac player sends no IMGUI KeyDown event for a modifier key (§25.3).
            wrong.append(f'{key}: KeyDown event {got["events"]!r}, wanted none')
        elif key not in MODS and got['events'].split(' ')[0] not in names:
            wrong.append(f'{key}: KeyDown event {got["events"]!r}, wanted {codes}')
        elif char and got['chars'] != char:
            wrong.append(f'{key}: typed {got["chars"]!r}, wanted {char!r}')
    for line in wrong:
        print(f'    {line}')
    if run.original:
        with open(reference, 'w') as f:
            json.dump(table, f, indent=1)
        for key, (down, events, chars) in table.items():
            print(f'    original {key}: down {down!r}, events {events!r}, typed {chars!r}')
    diagnose(run, 'keys')
    against = "the original's" if original is not None else 'Unity\'s'
    run.check(f'{len(KEYS)} keys give {against} key codes and characters', not wrong, f'{len(wrong)} differ')
    # Shift's characters, and the modifiers on an event.
    key_log(run)
    run.keys.type_text('A!@')
    got = key_read(run)
    run.check('Shift types the shifted characters', got['chars'] == 'A!@', f'typed {got["chars"]!r}')
    # Cmd held: no character (as on a Mac, a command key equivalent), the key's code still.
    key_log(run)
    run.keys.key('cmd+k')
    got = key_read(run)
    run.check(
        'Cmd+K: Cmd and K down', 'K' in got['down'].replace('+', ' ').split(' '), f'down {got["down"]!r}, events {got["events"]!r}, typed {got["chars"]!r}'
    )


def wheel_stage(run):
    width, height, _ = run.screen()
    key_log(run)
    run.keys.scroll(width / 2, height / 2, 1)
    run.keys.scroll(width / 2, height / 2, -2)
    got = key_read(run)
    run.check(
        'the wheel reaches Input.mouseScrollDelta and IMGUI',
        got['wheel'] and got['wheelEvents'],
        f'mouseScrollDelta/axis {got["wheel"]!r}, ScrollWheel events {got["wheelEvents"]!r}',
    )


def window_state(run):
    w, h, fs = run.screen()
    mode = run.state('UnityEngine.Screen.fullScreenMode')
    prefs = {k: run.state(f'KPlayerPrefs.GetInt("{k}")') for k in ('ResolutionWidth', 'ResolutionHeight', 'FullScreen')}
    unity = {k: run.state(f'UnityEngine.PlayerPrefs.GetInt("Screenmanager {k}")') for k in ('Fullscreen mode', 'Resolution Width', 'Resolution Height')}
    return w, h, fs, mode, prefs, unity


def screen_frame(run):
    s = run.keys.call('screens')['screens'][0]
    return s['frame'], s['scale']


def graphics(run, fullscreen, in_game=False):
    """The Graphics options clicked to FULLSCREEN (the toggle when it differs), Apply, and the
    confirmation's OK; the options closed again."""
    if in_game:
        run.keys.key('escape')
        run.driver.wait('**/PauseScreen', 'stable')
        run.click(text='Options', under='**/PauseScreen/LayoutContent')
    else:
        run.click(text='OPTIONS', under='**/MainMenuButtons', wait=False)
    run.click('**/OptionsMenu/**/GraphicsButton')
    run.driver.wait('**/GraphicsOptionsScreen', 'stable')
    if bool(run.state('UnityEngine.Screen.fullScreen')) != fullscreen:
        run.click('**/GraphicsOptionsScreen/**/FullscreenToggle')
    run.click('**/GraphicsOptionsScreen/**/Buttons/Apply')
    applied = time.monotonic()
    run.keys.frames(30)
    settle_space(run, fullscreen)
    # The window changed: aimed again before the next click, once its frame and the game's
    # screen hold still (AppKit may still be animating the frame after the Space change).
    aimed = settle_geometry(run)
    since = time.monotonic() - applied
    # The game reverts the change when its confirmation is not answered within 15 s
    # (GraphicsOptionsScreen.Timer): the OK click then misses, and so does the close below.
    if not [e for e in run.driver.find(path='**/ConfirmDialog/**/OKButton') if e.get('onscreen')]:
        raise Failure(f'the confirmation was gone {since:.1f} s after Apply (aimed at {aimed}), before its OK was clicked')
    run.click('**/ConfirmDialog/**/OKButton')
    run.driver.wait('**/ConfirmDialog', 'gone')
    kept = bool(run.state('UnityEngine.Screen.fullScreen')) == fullscreen
    print(f'    graphics: OK clicked {since:.1f} s after Apply, aimed at {aimed}; the change {"kept" if kept else "reverted"}')
    if not kept:
        raise Failure(f'the confirmation reverted the change: OK clicked {since:.1f} s after Apply, aimed at {aimed}')
    run.click('**/GraphicsOptionsScreen/Content/TitleBar/CloseButton')
    run.driver.wait('**/GraphicsOptionsScreen', 'gone')
    # The options menu's own close.
    found = [e for e in run.driver.find(path='**/OptionsMenu/**/CloseButton') if e.get('onscreen')]
    if found:
        run.click('**/OptionsMenu/**/CloseButton', wait=False)
    if in_game:
        run.keys.frames(10)
        if [e for e in run.driver.find(path='**/PauseScreen') if e.get('onscreen')]:
            run.keys.key('escape')
    run.keys.frames(30)
    return run.aim()


def appkit_window(run):
    """The game's main NSWindow as AppKit has it (E2eDriver mac.window): the largest visible one."""
    try:
        windows = [w for w in run.driver.request('mac.window')['windows'] if w['visible']]
    except Failure:
        return None
    return max(windows, key=lambda w: w['frame']['w'] * w['frame']['h'], default=None)


def settle_geometry(run, seconds=4):
    """Until the window's frame and Screen.width/height read the same twice, 5 frames apart (or
    SECONDS pass); then aimed. What run.aim says."""
    end = time.monotonic() + seconds
    last = None
    while True:
        now = (run.screen(), tuple(sorted(run.keys.window(run.pid).items())))
        if now == last or time.monotonic() > end:
            return run.aim()
        last = now
        run.keys.frames(5)


def settle_space(run, fullscreen, seconds=8):
    """Until the window is in a full-screen Space when FULLSCREEN, out of one when not, as in
    Klei's Mac player (macos-metal.md §19.9): AppKit animates the change over the next frames.
    The window's AppKit state, or None."""
    end = time.monotonic() + seconds
    while True:
        win = appkit_window(run)
        if win is None or win['fullScreen'] == fullscreen or time.monotonic() > end:
            run.keys.frames(10)
            return win
        time.sleep(0.25)


def check_mode(run, name, fullscreen):
    space = settle_space(run, fullscreen)
    w, h, fs, mode, prefs, unity = window_state(run)
    frame, scale = screen_frame(run)
    win = run.keys.window(run.pid)
    covers = abs(win['w'] - frame['w']) < 1 and abs(win['h'] - frame['h']) < 1 and abs(win['x'] - frame['x']) < 1 and abs(win['y'] - frame['y']) < 1
    in_space = space is not None and space['fullScreen']
    level = space['level'] if space else None
    detail = (
        f'Screen {w}x{h} fullScreen {fs} ({mode}), window {win["w"]:.0f}x{win["h"]:.0f} at {win["x"]:.0f},{win["y"]:.0f} layer {win["layer"]}, '
        f'full-screen Space {in_space} (level {level}), display {frame["w"]:.0f}x{frame["h"]:.0f} @{scale}x; prefs {prefs}, Screenmanager {unity}'
    )
    # A fullscreen window is a full-screen Space at the normal window level, as the original's.
    ok = bool(fs) == fullscreen and covers == fullscreen and prefs['FullScreen'] == (1 if fullscreen else 0)
    ok &= in_space == fullscreen and win['layer'] == 0
    run.check(f'{name}: {"fullscreen" if fullscreen else "windowed"}', ok, detail)
    return w, h


def rendered(run, name, reference=None):
    """A capture of the frame: drawn (its pixels not one color) and, against REFERENCE (a capture
    of the same size), within the dogfood tolerance at the e2e shot level (scripts/device-scenes-compare.py)."""
    size = run.capture(name)
    path = os.path.join(run.args.out, f'{run.stage}-{name}.png')
    w, h, rows = dsc.read_png(path)
    values = [row[x] for row in rows[::8] for x in range(0, w * 4, 32)]
    mean = sum(values) / len(values)
    spread = (sum((v - mean) ** 2 for v in values) / len(values)) ** 0.5
    ok, detail = spread > 8, f'{size}, channel spread {spread:.1f}'
    if reference:
        rw, rh, ref = dsc.read_png(os.path.join(run.args.out, f'{run.stage}-{reference}.png'))
        if (rw, rh) != (w, h):
            ok, detail = False, detail + f', {reference} is {rw}x{rh}'
        else:
            differing = sum(1 for y in range(h) for x in range(w) if max(abs(rows[y][x * 4 + c] - ref[y][x * 4 + c]) for c in range(3)) > 40)
            share = differing / (w * h)
            ok &= share <= 0.06
            detail += f', {share:.2%} of pixels past 40 against {reference}'
    return run.check(f'{name} drawn', ok, detail)


def text_stage(run):
    """The coordinate field of a new game's destination screen: clicked, typed into, Cmd+A,
    Cmd+C and Cmd+V; Escape back."""
    run.click(text='NEW GAME', under='**/MainMenuButtons', wait=False)
    run.click('**/ModeSelectScreen/Panel/Content/RootToggles/StandardGame')
    run.click('**/ClusterCategorySelectionScreen/Panel/Content/RootToggles/ClassicStyleGame')
    run.driver.wait('**/ColonyDestinationScreen2/Layout/Buttons/LaunchButton', 'stable')
    field = '**/CoordinateContainer/SeedInput'
    text = '**/CoordinateContainer/SeedInput/Text Area/Text'
    run.click(field)
    run.keys.frames(5)
    run.keys.key('cmd+a')
    seed = 'V-SNDST-C-424242-0-0-0'
    run.keys.type_text(seed)
    run.keys.frames(5)
    got = run.state(f'ui:{field}::GetComponent<TMPro.TMP_InputField>.text')
    run.check('text typed into the coordinate field', got == seed, f'{got!r}')
    # Cmd+A then Cmd+C, End, Cmd+V: the text twice (the system's clipboard, GLFW's).
    run.keys.key('cmd+a')
    run.keys.key('cmd+c')
    run.keys.key('right')
    run.keys.key('cmd+v')
    run.keys.frames(5)
    got = run.state(f'ui:{field}::GetComponent<TMPro.TMP_InputField>.text')
    board = subprocess.run(['pbpaste'], capture_output=True, text=True).stdout
    run.check('Cmd+A, Cmd+C, Cmd+V in the field', got == seed + seed, f'field {got!r}, clipboard {board!r}')
    # Ctrl+A is not select-all on a Mac (TMP_InputField takes Cmd there): typing replaces nothing.
    run.keys.key('ctrl+a')
    run.keys.type_text('9')
    run.keys.frames(5)
    got = run.state(f'ui:{field}::GetComponent<TMPro.TMP_InputField>.text')
    run.check('Ctrl+A does not select all on a Mac', got != '9' and got.endswith('9'), f'{got!r}')
    # Backspace removes the 9; Return submits.
    run.keys.key('backspace')
    run.keys.key('return')
    run.keys.frames(10)
    shown = run.state(f'ui:{text}::GetComponent<TMPro.TMP_Text>.text')
    run.check('Backspace and Return', shown is not None, f'shown {shown!r}')
    # Back to the main menu: Escape on each screen.
    for _ in range(4):
        if [e for e in run.driver.find(path='**/MainMenuButtons') if e.get('onscreen')] and not [
            e for e in run.driver.find(path='**/ColonyDestinationScreen2') if e.get('onscreen')
        ]:
            break
        run.keys.key('escape')
        run.keys.frames(20)
    run.driver.wait('**/MainMenuButtons', 'stable')


def menu_run(args, home, stage, window_args, expect_fullscreen, steps, original=False):
    run = Run(args, stage, home, window_args=window_args, original=original)
    ok = False
    try:
        run.connect()
        if run.driver.find(path='**/VideoScreen/CloseButton'):
            run.driver.wait('**/VideoScreen/CloseButton', 'stable')
        else:
            run.driver.wait('**/MainMenuButtons', 'stable')
        print(f'  {stage}: {run.aim()}')
        print(f'  {stage}: screens {run.keys.call("screens")["screens"]}')
        if expect_fullscreen is not None:
            check_mode(run, 'start from the prefs' if not window_args else 'start', expect_fullscreen)
        focus(run)
        if run.driver.find(path='**/VideoScreen/CloseButton'):
            run.click('**/VideoScreen/CloseButton')
            run.driver.wait('**/VideoScreen', 'gone', 600)
            run.check('a click closes the intro video', True)
        run.driver.wait('**/MainMenuButtons', 'stable')
        run.keys.frames(60)
        steps(run)
        ok = True
    except Failure as e:
        run.check('the run', False, str(e))
    except (OSError, ValueError, KeyError) as e:
        run.check('the run', False, f'E2eDriver: {raised(e)}')
    return run.finish(ok, quit_by_cmd_q=ok)


def fresh_home(args, original, prefix):
    """A new profile with ARGS.window's prefs (windowed): ours in OUT, the original's in the
    runner's own home (as scripts/mac-original.py runs it). Ours' run home, or None."""
    window = f'ints:\n  ResolutionWidth: {args.window[0]}\n  ResolutionHeight: {args.window[1]}\n  FullScreen: 0\n'
    if original:
        mo.reset()
        mo.profile(mo.NEW, 'strings: {}\n' + window, driver=args.driver)
        return None
    home = os.path.join(args.out, prefix + '-home')
    hs.prepare(home, 'strings: {}\n' + window, driver=args.driver)
    return home


def menu(args, original=False):
    """The main menu with ours, or the original (ORIGINAL), in two parts (--part): input, one
    run; modes, three runs, each from the last one's prefs."""
    prefix = 'original' if original else 'menu'
    ok = True

    def inputs(run):
        pointer(run)
        rendered(run, 'menu-windowed')
        keys_stage(run)
        wheel_stage(run)
        text_stage(run)

    if args.part in ('all', 'input'):
        args.window = (960, 540)
        home = fresh_home(args, original, prefix + '-input')
        ok &= menu_run(args, home, prefix + '-input', True, False, inputs, original)
    if args.part == 'input':
        if original:
            mo.reset()
        return ok
    # The window modes at 1024x640, the largest window the display's visible frame holds: at
    # 960x540 the main menu's OPTIONS, the way to the Graphics options, is mostly below the
    # window, and what shows of it is not always the button's.
    args.window = (1024, 640)
    home = fresh_home(args, original, prefix)

    def first(run):
        pointer(run)
        rendered(run, 'menu-windowed')
        # Fullscreen through the Graphics options, and back.
        graphics(run, True)
        check_mode(run, 'Graphics options', True)
        pointer(run)
        rendered(run, 'menu-fullscreen')
        graphics(run, False)
        w, h = check_mode(run, 'Graphics options', False)
        pointer(run)
        if (w, h) == args.window:
            rendered(run, 'menu-windowed-again', 'menu-windowed')
        else:
            rendered(run, 'menu-windowed-again')

        # Resized by its edges: the right edge dragged 64 points left, then the top edge 60 down
        # (the bottom one is behind the Dock at 1024x640), each grabbed at the first of a few
        # offsets from the frame that moves it (where macOS puts a window's resize margin is not
        # documented; its rounded corner itself lets a click through to the desktop: measured).
        # The focus is taken back after a miss.
        def edge_drag(grab, delta, axis):
            for offset in (3, 1, -1, -3):
                win = run.keys.window(run.pid)
                start = grab(win, offset)
                # By the clock: while macOS tracks a window's live resize the player's main thread
                # is in AppKit's tracking loop and draws no frame until the button is up.
                driver, run.keys.driver = run.keys.driver, None
                try:
                    run.keys.drag(start, (start[0] + delta[0], start[1] + delta[1]), game=False)
                finally:
                    run.keys.driver = driver
                run.keys.frames(10)
                after = run.keys.window(run.pid)
                if abs(after[axis] - win[axis]) >= 1:
                    return offset
                focus(run)
            return None

        right = edge_drag(lambda w, o: (w['x'] + w['w'] + o, w['y'] + w['h'] / 2), (-64, 0), 'w')
        top = edge_drag(lambda w, o: (w['x'] + w['w'] / 2, w['y'] - o), (0, 60), 'h')
        print(f'  {run.stage}: the right edge moved from {right} points past the frame, the top from {top}')
        # The press that started each resize reached the game; its release went to AppKit's
        # tracking loop (GlfwPlatform.ReleaseMissedButtons).
        run.keys.frames(5)
        held = run.state('UnityEngine.Input.GetMouseButton(0)')
        released = [line.strip() for line in open(run.player.log, errors='replace') if 'released by the system' in line]
        run.check('no mouse button left down by the resizes', held is False, f'Input.GetMouseButton(0) {held}; {len(released)} missed release(s) logged')
        run.keys.frames(30)
        front = run.keys.call('front')
        run.check('the player keeps the focus through the drags', front['pid'] == run.pid, f'frontmost {front["name"]!r}')
        w2, h2, fs, *_ = window_state(run)
        print(f'  {run.stage}: after the drag: {run.aim()}')
        run.check('the window resized by its edges', (w2, h2) == (w - 64, h - 60) and not fs, f'{w}x{h} -> {w2}x{h2}')
        pointer(run)
        rendered(run, 'menu-resized')
        # The game keeps the size it was dragged to as its resolution (ScreenResize).
        prefs = window_state(run)[4]
        run.check('the game keeps the dragged size', (prefs['ResolutionWidth'], prefs['ResolutionHeight']) == (w2, h2), f'prefs {prefs}')
        # Back to its size the same way (smaller, the main menu's OPTIONS is below the window).
        edge_drag(lambda w, o: (w['x'] + w['w'] + o, w['y'] + w['h'] / 2), (64, 0), 'w')
        edge_drag(lambda w, o: (w['x'] + w['w'] / 2, w['y'] - o), (0, -60), 'h')
        run.keys.frames(30)
        w3, h3, *_ = window_state(run)
        print(f'  {run.stage}: dragged back: {run.aim()}')
        run.check('the window dragged back to its size', (w3, h3) == (w, h), f'{w2}x{h2} -> {w3}x{h3}')
        pointer(run)
        # Fullscreen again, for the next run to start from.
        graphics(run, True)
        check_mode(run, 'Graphics options', True)

    ok &= menu_run(args, home, prefix, True, False, first, original)

    def second(run):
        pointer(run)
        rendered(run, 'menu-from-prefs')
        graphics(run, False)
        check_mode(run, 'Graphics options', False)
        pointer(run)
        rendered(run, 'menu-windowed')

    ok &= menu_run(args, home, prefix + '-prefs', False, True, second, original)

    def third(run):
        pointer(run)
        rendered(run, 'menu-windowed')

    ok &= menu_run(args, home, prefix + '-prefs-windowed', False, False, third, original)
    if original:
        mo.reset()
    return ok


OCCLUSION = 'type:OniMoono.Desktop.Metal.MetalOcclusion::'


def raised(e):
    """An exception's type and message, and the line of this script it came through last (a
    socket's TimeoutError names no request)."""
    here = [f for f in traceback.extract_tb(e.__traceback__) if os.path.basename(f.filename) == os.path.basename(__file__)]
    where = f' (at line {here[-1].lineno}: {here[-1].line}; called from lines {", ".join(str(f.lineno) for f in here[-4:-1])})' if here else ''
    return f'{type(e).__name__}: {e}{where}'


def occlusion_counters(run):
    """The counters, read one request each while frames go on: the frame count before and after
    them brackets the frame each was read at."""
    first = run.state('UnityEngine.Time.frameCount')
    c = {k: run.state(OCCLUSION + k) for k in ('Skipped', 'Drawables', 'LateDrawables', 'LongestDrawableWaitMs', 'LongestFetchMs', 'Covered', 'ActivityHeld')}
    c['frame'] = run.state('UnityEngine.Time.frameCount')
    c['first'] = first
    c['time'] = time.monotonic()
    return c


def occlusion_span(run, seconds):
    """Counters over SECONDS of wall time: frames a second, drawables skipped and asked for."""
    a = occlusion_counters(run)
    time.sleep(seconds)
    b = occlusion_counters(run)
    wall = b['time'] - a['time']
    frames = b['frame'] - a['frame']
    return {
        'fps': frames / wall,
        'frames': frames,
        # The frames surely between the two reads of a counter: from the first snapshot's last
        # read to the second's first (a few frames pass while the counters are read).
        'inner': b['first'] - a['frame'],
        'skipped': b['Skipped'] - a['Skipped'],
        'drawables': b['Drawables'] - a['Drawables'],
        'longest': b['LongestDrawableWaitMs'],
        'late': b['LateDrawables'] - a['LateDrawables'],
        'fetch': b['LongestFetchMs'],
        'covered': b['Covered'],
        'activity': b['ActivityHeld'],
    }


def describe_span(s):
    return f'{s["fps"]:.1f} fps ({s["frames"]} frames), {s["drawables"]} drawables asked for, {s["skipped"]} skipped, longest nextDrawable so far {s["longest"]:.0f} ms (the fetch {s["fetch"]:.0f} ms, {s["late"]} late)'


def launch_services(run):
    """What Launch Services and AppKit say of the player's process: the embedded Info.plist's keys."""
    pid = run.pid
    app = run.keys.call('app', pid, check=False)
    print(f'  {run.stage}: NSRunningApplication: {app}')
    asn = subprocess.run(['lsappinfo', 'find', f'pid={pid}'], capture_output=True, text=True).stdout.strip()
    info = subprocess.run(['lsappinfo', 'info', '-long', asn], capture_output=True, text=True).stdout if asn else ''
    for line in info.splitlines():
        print(f'  {run.stage}: lsappinfo: {line.strip()}')
    return app, info


def occlusion(args):
    """The window covered and uncovered at the main menu; then, measured, the same with the
    skipping off."""
    args.window = (960, 540)

    def steps(run):
        app, info = launch_services(run)
        # CFBundle reads the embedded Info.plist in the player itself (its log line); whether
        # Launch Services does is what Game Mode would need, measured.
        main = [line.split('main bundle identifier ')[-1].strip() for line in open(run.player.log, errors='replace') if 'main bundle identifier' in line]
        run.check('the player carries its Info.plist (NSBundle.mainBundle)', main[-1:] == [BUNDLE_ID], f'main bundle identifier {main[-1:]}')
        print(
            f'MEASURED {run.stage}: Launch Services: bundle identifier {app.get("bundleIdentifier")!r}, '
            f'LSApplicationCategoryType in lsappinfo: {"public.app-category.games" in info}'
        )
        # Our executable hands over to its app bundle (ARCHITECTURE §2, "The macOS app bundle"),
        # which Launch Services records as an application of the games category (Game Mode).
        if os.path.isdir(os.path.join(os.path.dirname(os.path.abspath(args.player)), 'OniMoono.app')):
            run.check(
                'Launch Services: a foreground application of the games category (the app bundle)',
                '"ApplicationType"="Foreground"' in info and 'public.app-category.games' in info,
                ' '.join(info.split())[:300],
            )
        visible = occlusion_span(run, 6)
        print(f'  {run.stage}: visible: {describe_span(visible)}')
        sync = run.state('UnityEngine.QualitySettings.vSyncCount')
        run.check('an App Nap activity is held', visible['activity'] is True)
        # The longest wait from here on: the start's own stalls (a hang at frame 0 on the
        # runner) are not the covered window's.
        run.driver.request('setup.set', target='type:OniMoono.Desktop.Metal.MetalOcclusion', member='LongestDrawableWaitMs', value=0.0)
        run.keys.call('cover')
        time.sleep(3)
        covered = occlusion_span(run, 10)
        print(f'  {run.stage}: covered: {describe_span(covered)} (vSyncCount {sync})')
        subprocess.run(['screencapture', '-x', os.path.join(args.out, f'{run.stage}-covered-display.png')], capture_output=True)
        run.check('covered: the device skips its drawables', covered['covered'] is True and covered['skipped'] >= covered['inner'] - 2, describe_span(covered))
        run.check('covered: no nextDrawable call', covered['drawables'] <= 2, describe_span(covered))
        # A sane rate: at least half the visible one (or 20 fps), and paced to 60 Hz with vsync.
        floor = min(visible['fps'] * 0.5, 20)
        ceiling = 66 if sync else 1e9
        run.check('covered: frames go on at a sane rate', floor <= covered['fps'] <= ceiling, f'{covered["fps"]:.1f} fps, visible {visible["fps"]:.1f}')
        run.keys.call('uncover')
        time.sleep(3)
        again = occlusion_span(run, 6)
        print(f'  {run.stage}: uncovered: {describe_span(again)}')
        run.check(
            'uncovered: drawables again',
            again['covered'] is False and again['skipped'] == 0 and again['drawables'] >= again['inner'] - 2,
            describe_span(again),
        )
        subprocess.run(['screencapture', '-x', os.path.join(args.out, f'{run.stage}-uncovered-display.png')], capture_output=True)
        rendered(run, 'uncovered')
        # The device thread waits for a drawable at most 100 ms (MetalDrawableFetch), however long
        # the layer takes (a real Mac's covering frame: a second, docs/research/macos-metal.md §19.8);
        # from the cover on, a garbage collection's pause left out (MetalDevice.TakeDrawable). A
        # busy runner wakes the thread up to 150 ms late; without the limit it's the whole second.
        run.check('the device never waits long for a drawable', again['longest'] <= 500, describe_span(again))
        logged = [
            line.strip()
            for line in open(run.player.log, errors='replace')
            if 'metal: the window is' in line or 'metal: layer' in line or 'metal: no drawable within' in line
        ]
        for line in logged:
            print(f'  {run.stage}: log: {line}')

    home = fresh_home(args, False, 'occlusion')
    ok = menu_run(args, home, 'occlusion', True, None, steps)

    # Before the fix, measured: nextDrawable asked for while covered.
    def measure(run):
        run.keys.call('cover')
        time.sleep(3)
        covered = occlusion_span(run, 15)
        print(f'MEASURED {run.stage}: covered without skipping: {describe_span(covered)}')
        run.keys.call('uncover')
        time.sleep(2)
        again = occlusion_span(run, 5)
        print(f'MEASURED {run.stage}: uncovered: {describe_span(again)}')
        run.check('measured', True)

    os.environ['ONI_METAL_NO_OCCLUSION'] = '1'
    try:
        menu_run(args, fresh_home(args, False, 'occlusion-off'), 'occlusion-off', True, None, measure)
    finally:
        del os.environ['ONI_METAL_NO_OCCLUSION']
    return ok


# The player's CFBundleIdentifier, from the Info.plist linked into it (src/OniMoono.NativeHost/Info-mac.plist).
BUNDLE_ID = 'io.github.tigin-backwards.OniMoono'


def colony(args):
    if not args.save:
        sys.exit('macos-input: the colony stage needs --save')
    home = os.path.join(args.out, 'colony-home')
    name = os.path.splitext(os.path.basename(args.save))[0]
    folder = os.path.join(hs.profile(home), 'cloud_save_files', hs.STEAM_USER, name)
    target = os.path.join(folder, name + '.sav')
    # Fullscreen at the display's 1024x768: at 960x540 the details screen's title bar (the rename
    # button) is laid out above the window's top.
    window = 'ints:\n  ResolutionWidth: 1024\n  ResolutionHeight: 768\n  FullScreen: 1\n'
    hs.prepare(home, f'strings:\n  AutoResumeSaveFile: {hs.quote(target)}\n' + window, driver=args.driver)
    os.makedirs(folder)
    shutil.copy(args.save, target)
    run = Run(args, 'colony', home, extra=['-screen-width', '1024', '-screen-height', '768', '-screen-fullscreen', '1'], window_args=False)
    ok = False
    try:
        run.connect()
        while True:
            state = run.driver.request('ping')
            if state.get('world') and state.get('paused') is not None:
                break
            if time.monotonic() > run.deadline:
                raise Failure('the colony did not load in time')
            time.sleep(1)
        run.keys.frames(30)
        print(f'  colony: {run.aim()}')
        focus(run)
        diagnose(run, 'loaded')
        # A dialog the load put up (its text printed), confirmed with a click.
        dialog = [e for e in run.driver.find(path='**/ConfirmDialog/**/OKButton') if e.get('onscreen')]
        if dialog:
            texts = [e.get('text') for e in run.driver.find(path='**/ConfirmDialog/**/*Text*') if e.get('onscreen') and e.get('text')]
            print(f'  colony: a dialog on load: {texts[:4]}')
            run.click('**/ConfirmDialog/**/OKButton')
            run.driver.wait('**/ConfirmDialog', 'inactive')
            run.check('a click confirms the dialog on load', True)
        pointer(run)
        paused = lambda: run.state('SpeedControlScreen.Instance.IsPaused')
        before = paused()
        run.keys.key('space')
        run.keys.frames(5)
        after = paused()
        run.check('Space toggles the pause', after != before, f'paused {before} -> {after}')
        if not after:
            run.keys.key('space')
            run.keys.frames(5)
        # Speed: the keypad's minus and plus (the load's speed is the fastest, 2).
        speed = run.state('SpeedControlScreen.Instance.GetSpeed()')
        run.keys.key('kpminus')
        run.keys.frames(5)
        slower = run.state('SpeedControlScreen.Instance.GetSpeed()')
        run.keys.key('kpplus')
        run.keys.frames(5)
        again = run.state('SpeedControlScreen.Instance.GetSpeed()')
        run.check('Keypad - and + change the speed', slower < speed and again == speed, f'speed {speed} -> {slower} -> {again}')
        # F1: the oxygen overlay, and F1 again back.
        run.keys.key('f1')
        run.keys.frames(10)
        mode = run.state('OverlayScreen.Instance.mode.HashValue')
        oxygen = run.state('OverlayModes.Oxygen.ID.HashValue')
        run.check('F1 opens the oxygen overlay', mode == oxygen, f'mode {mode}, oxygen {oxygen}')
        run.keys.key('f1')
        run.keys.frames(10)
        # The camera: H home, the wheel zooms, Ctrl+1 and Shift+1.
        run.driver.request('camera.set', pos=[118.5, 209.5], ortho=10)
        run.keys.frames(10)
        cam = run.driver.request('camera.get')
        width, height, _ = run.screen()
        run.keys.scroll(width / 2, height / 2, -3)
        run.keys.frames(30)
        zoomed = run.driver.request('camera.get')
        run.check('the wheel zooms the camera', zoomed['ortho'] > cam['ortho'] + 0.5, f'orthographic size {cam["ortho"]:.2f} -> {zoomed["ortho"]:.2f}')
        run.keys.key('ctrl+1')
        run.keys.key('h')
        run.keys.frames(30)
        home_cam = run.driver.request('camera.get')
        run.check(
            'H moves the camera home',
            abs(home_cam['pos']['x'] - zoomed['pos']['x']) + abs(home_cam['pos']['y'] - zoomed['pos']['y']) > 1,
            f'{zoomed["pos"]} -> {home_cam["pos"]}',
        )
        run.keys.key('shift+1')
        run.keys.frames(60)
        back = run.driver.request('camera.get')
        run.check(
            'Ctrl+1 keeps the place, Shift+1 returns to it',
            abs(back['pos']['x'] - zoomed['pos']['x']) + abs(back['pos']['y'] - zoomed['pos']['y']) < 1,
            f'kept {zoomed["pos"]}, returned to {back["pos"]}',
        )
        # A building clicked, renamed by typing, a right click deselects.
        run.driver.request('camera.set', pos=[118.5, 209.5], ortho=10)
        run.keys.frames(10)
        cell = run.driver.request('world.to_screen', cell=[121, 207])
        run.keys.click(cell['x'], cell['y'])
        run.keys.frames(10)
        chosen = selected(run)
        run.check('a click selects the Ration Box', chosen and 'Ration Box' in str(chosen), f'selected {chosen}')
        run.click('**/DetailsScreen/TitleBar/Border/LabelGroup/RenameButton')
        run.driver.wait('**/DetailsScreen/TitleBar/**/*Input*', 'stable')
        run.keys.key('cmd+a')
        run.keys.type_text('Mac Box ')
        # Option+U then U: the dead key's umlaut, u with diaeresis.
        run.keys.key('alt+u')
        run.keys.key('u')
        run.keys.key('return')
        run.keys.frames(15)
        saved = run.state('all:RationBox::[0].GetComponent<UserNameable>.savedName')
        run.check('the building renamed by typing, Option+U U types ü', saved == 'Mac Box ü', f'{saved!r}')
        width, height, _ = run.screen()
        run.keys.click(width / 2, height / 2 + 120, button=1)
        run.keys.frames(10)
        after = selected(run)
        run.check('a right click deselects', not after, f'selected {after}')
        run.driver.request('setup.call', target='type:SpeedControlScreen::Instance', method='Pause', args=[False, False])
        run.keys.frames(30)
        check_mode(run, 'start', True)
        rendered(run, 'fullscreen')
        graphics(run, False, in_game=True)
        check_mode(run, 'pause menu Graphics options', False)
        pointer(run)
        rendered(run, 'windowed')
        graphics(run, True, in_game=True)
        w, h = check_mode(run, 'pause menu Graphics options', True)
        pointer(run)
        rendered(run, 'fullscreen-again', 'fullscreen' if (w, h) == (1024, 768) else None)
        ok = True
    except Failure as e:
        run.check('the run', False, str(e))
    except (OSError, ValueError, KeyError, TypeError) as e:
        run.check('the run', False, raised(e))
    return run.finish(ok, quit_by_cmd_q=ok)


# ---------------------------------------------------------------- trackpad and input methods, against the original
#
# The `scroll` and `ime` stages run the early-base colony fullscreen at the display's 1024x768 in
# ours and, with --original, in Klei's own player (the bundle with the stripped data, as
# macos-original.yml draws it), send both the same events, and compare what each reports
# (docs/research/macos-metal.md §25).

# kCGScrollWheelEventScrollPhase and kCGScrollWheelEventMomentumPhase values.
BEGAN, CHANGED, ENDED = 1, 2, 4
M_BEGIN, M_CONTINUE, M_END = 1, 2, 3

# Each gesture: events (DY, DX, phase, momentum, units), one a frame. DY up positive, DX left
# positive, as CGEvent's wheel 1 and 2. A trackpad's swipe has a began event, changed ones and
# an ended one with no delta; a fling's momentum events follow it with their own phase.
GESTURES = [
    ('wheel: 1 line up', [(1, 0, 0, 0, 'line')]),
    ('wheel: 3 lines down', [(-1, 0, 0, 0, 'line')] * 3),
    ('wheel: 1 line left', [(0, 1, 0, 0, 'line')]),
    ('wheel: 2 lines right', [(0, -1, 0, 0, 'line')] * 2),
    (
        'trackpad: swipe up',
        [
            (3, 0, BEGAN, 0, 'pixel'),
            (6, 0, CHANGED, 0, 'pixel'),
            (10, 0, CHANGED, 0, 'pixel'),
            (12, 0, CHANGED, 0, 'pixel'),
            (8, 0, CHANGED, 0, 'pixel'),
            (4, 0, CHANGED, 0, 'pixel'),
            (0, 0, ENDED, 0, 'pixel'),
        ],
    ),
    (
        'trackpad: swipe down and fling',
        [(-3, 0, BEGAN, 0, 'pixel'), (-8, 0, CHANGED, 0, 'pixel'), (-14, 0, CHANGED, 0, 'pixel'), (-16, 0, CHANGED, 0, 'pixel'), (0, 0, ENDED, 0, 'pixel')]
        + [(-18, 0, 0, M_BEGIN, 'pixel')]
        + [(-d, 0, 0, M_CONTINUE, 'pixel') for d in (14, 10, 7, 5, 3, 2, 1)]
        + [(0, 0, 0, M_END, 'pixel')],
    ),
    (
        'trackpad: swipe left',
        [(0, 4, BEGAN, 0, 'pixel'), (0, 9, CHANGED, 0, 'pixel'), (0, 12, CHANGED, 0, 'pixel'), (0, 6, CHANGED, 0, 'pixel'), (0, 0, ENDED, 0, 'pixel')],
    ),
    ('trackpad: slow swipe up, 1 pixel an event', [(1, 0, BEGAN, 0, 'pixel')] + [(1, 0, CHANGED, 0, 'pixel')] * 6 + [(0, 0, ENDED, 0, 'pixel')]),
    ('precise: 4 events of 5 pixels down, no phase', [(-5, 0, 0, 0, 'pixel')] * 4),
    ('precise: 4 events of 5 pixels right, no phase', [(0, -5, 0, 0, 'pixel')] * 4),
]


def colony_run(args, stage, original):
    """A run of the early-base colony, fullscreen at 1024x768 (the details screen's rename button
    is above the window's top at 960x540), loaded, focused, any load dialog confirmed."""
    name = os.path.splitext(os.path.basename(args.save))[0]
    # --windowed WxH (a rented Mac's 1920x1080 display, where a 4:3 fullscreen game is drawn
    # pillarboxed and the notification banners cover the screen's top right): a window of that
    # size at the screen's top left instead.
    w, h, full = (*args.windowed, 0) if args.windowed else (1024, 768, 1)
    window = f'ints:\n  ResolutionWidth: {w}\n  ResolutionHeight: {h}\n  FullScreen: {full}\n'
    size = ['-screen-width', str(w), '-screen-height', str(h), '-screen-fullscreen', str(full)]
    if original:
        mo.reset()
        root = mo.NEW
        home = None
    else:
        home = os.path.join(args.out, stage + '-home')
        shutil.rmtree(home, ignore_errors=True)
        root = hs.profile(home)
    folder = os.path.join(root, 'cloud_save_files', hs.STEAM_USER, name)
    target = os.path.join(folder, name + '.sav')
    prefs = f'strings:\n  AutoResumeSaveFile: {hs.quote(target)}\n' + window
    if original:
        mo.profile(root, prefs, driver=args.driver)
    else:
        hs.prepare(home, prefs, driver=args.driver)
    os.makedirs(folder, exist_ok=True)
    shutil.copy(args.save, target)
    run = Run(args, stage, home, extra=size, window_args=False, original=original)
    run.connect()
    while True:
        state = run.driver.request('ping')
        if state.get('world') and state.get('paused') is not None:
            break
        if time.monotonic() > run.deadline:
            raise Failure('the colony did not load in time')
        time.sleep(1)
    run.keys.frames(30)
    if args.windowed:
        run.keys.call('place', run.pid, 0, 40, check=False)
        run.keys.frames(30)
    print(f'  {stage}: {run.aim()}')
    focus(run)
    dialog = [e for e in run.driver.find(path='**/ConfirmDialog/**/OKButton') if e.get('onscreen')]
    if dialog:
        run.click('**/ConfirmDialog/**/OKButton')
        run.driver.wait('**/ConfirmDialog', 'inactive')
    run.driver.request('setup.call', target='type:SpeedControlScreen::Instance', method='Pause', args=[True, False])
    run.keys.frames(10)
    return run


def gesture(run, events):
    """EVENTS posted one a game frame at the screen's middle (over the world)."""
    width, height, _ = run.screen()
    run.keys.move(width / 2, height / 2)
    run.keys.frames(3)
    for dy, dx, phase, momentum, units in events:
        run.keys.call('gesture', dy, dx, phase, momentum, units)
        run.keys.frames(1)
    run.keys.frames(8)


def scroll_body(run):
    """Each of GESTURES from the same camera: what Input.mouseScrollDelta, the scroll axis and
    IMGUI's ScrollWheel events report, and how many zoom steps the colony's camera takes."""
    factor = run.state('CameraController.Instance.zoomFactor')
    result = {'zoomFactor': factor, 'gestures': {}}
    for name, events in GESTURES:
        run.driver.request('camera.set', pos=[118.5, 209.5], ortho=20)
        run.keys.frames(20)
        before = run.state('CameraController.Instance.targetOrthographicSize')
        key_log(run)
        gesture(run, events)
        got = key_read(run)
        after = run.state('CameraController.Instance.targetOrthographicSize')
        steps = round(math.log(after / before) / math.log(factor)) if before and after else None
        frames = got['wheel'].split()
        result['gestures'][name] = {
            'mouseScrollDelta/axis': got['wheel'],
            'frames': len(frames),
            'sum': [round(sum(float(f.split('/')[0].split(',')[i]) for f in frames), 4) for i in (0, 1)],
            'imgui': got['wheelEvents'],
            'zoom steps out': steps,
        }
        print(f'  {run.stage}: {name}: {len(frames)} frames, mouseScrollDelta/axis {got["wheel"]!r}; IMGUI {got["wheelEvents"]!r}; zoom steps out {steps}')
    return result


# Input sources and what is typed in each: (input source, label, keys, the key after which the
# composition and its candidate window are captured, what the field holds after). Each also
# measures what the editing keys do while the input method composes: Backspace (Pinyin),
# Return (Japanese: it commits the conversion) and Escape (Japanese: it drops the composition);
# Korean types its word twice, the second time without switching first.
IMES = [
    ('com.apple.inputmethod.Korean.2SetKorean', 'Korean 2-Set', list('gksrmf') + ['space'] + list('gksrmf') + ['space'], 5, '한글 한글 '),
    ('com.apple.inputmethod.SCIM.ITABC', 'Pinyin - Simplified', list('nihao') + ['backspace', 'o', 'space'], 4, '你好'),
    ('com.apple.inputmethod.Kotoeri.RomajiTyping.Japanese', 'Japanese Romaji', list('nihongo') + ['space', 'return'] + list('ka') + ['escape'], 7, '日本語'),
]
US = 'com.apple.keylayout.US'


def ime_sources(keys):
    """The CJK input sources enabled (TISEnableInputSource); what the runner has of them."""
    found = {}
    for source, label, *_ in IMES:
        prefix = source.rsplit('.', 1)[0]
        listed = keys.call('sources', prefix)['sources']
        print(f'  input sources under {prefix}: {[(x["id"], x["enabled"], x["selectCapable"]) for x in listed]}')
        enabled = keys.call('enable', source, check=False)
        print(f'  enable {source}: {enabled.get("ok")} {[(x["id"], x["status"]) for x in enabled.get("results", [])]}')
        found[source] = bool(enabled.get('ok'))
    keys.call('enable', US, check=False)
    return found


def switch(run, source):
    """SOURCE selected as a person's switch reaches the game: TISSelectInputSource, then the game
    deactivated and activated again (Finder in front for a moment). A selection made from
    another process while the game is active often never reaches the game's text input context
    (measured in TextEdit on the M2: Pinyin and Japanese Romaji typed their letters after one
    selection, and composed after the application was activated again or the source selected a
    second time). The input source the system then has, read back."""
    picked = run.keys.call('select', source, check=False)
    time.sleep(1.5)
    # macOS's Tips application opens on a first input source switch and takes the keyboard.
    subprocess.run(['pkill', '-x', 'Tips'], capture_output=True)
    subprocess.run(['pkill', '-9', '-x', 'DictationIM'], capture_output=True)
    finder = subprocess.run(['pgrep', '-x', 'Finder'], capture_output=True, text=True).stdout.split()
    if finder:
        run.keys.call('activate', finder[0], check=False)
        time.sleep(1)
    run.keys.call('activate', run.pid, check=False)
    time.sleep(1)
    # The banners the activation brings (Game Mode's, for a fullscreen game) cover the details
    # screen's title bar, and a click on one opens its application.
    subprocess.run(['killall', 'NotificationCenter'], capture_output=True)
    time.sleep(1)
    run.keys.frames(10)
    current = run.keys.call('source')['keyboard']['id']
    return bool(picked.get('ok')) and current == source, current


def over_game(run):
    """The windows over the game's: another process's (not the system's own), or the game's own
    above its main window's layer (an input method's candidate window belongs to the
    application it types into: IMKCandidates draws in the client's process)."""
    game = run.keys.window(run.pid)
    got = []
    for w in run.keys.call('allwindows', 0)['windows']:
        if w['owner'] in ('Window Server', 'Dock', 'Control Center', 'SystemUIServer', 'Notification Centre', 'Notification Center', 'Wallpaper'):
            continue
        if w['pid'] == run.keys.process.pid:
            continue
        if w['pid'] == run.pid and (w['layer'] <= game['layer'] or w['w'] * w['h'] >= game['w'] * game['h']):
            continue
        if w['pid'] != run.pid and w['layer'] < 1:
            continue
        got.append({k: w[k] for k in ('owner', 'pid', 'name', 'layer', 'x', 'y', 'w', 'h')})
    return got


# Japanese Romaji's conversion learns: what Space converts "nihongo" to depends on what was
# committed before (日本語版 after earlier runs on a runner). Each player starts from Kotoeri
# without its learned words, live conversion or predictions.
KOTOERI = 'com.apple.inputmethod.Kotoeri'
KOTOERI_OFF = ('JIMPrefLiveConversionKey', 'JIMPrefPredictiveCandidateKey')


def reset_japanese(out, label):
    """Kotoeri's learning removed and its live conversion and predictions off, its processes
    restarted; what was found goes to OUT/kotoeri-LABEL.txt."""
    home = os.path.expanduser('~/Library')
    lines = []
    for key in KOTOERI_OFF:
        subprocess.run(['defaults', 'write', KOTOERI, key, '-bool', 'false'], capture_output=True)
    lines.append(subprocess.run(['defaults', 'read', KOTOERI], capture_output=True, text=True).stdout)
    for root, dirs, files in os.walk(home):
        if root.count(os.sep) - home.count(os.sep) > 6:
            dirs[:] = []
            continue
        for name in dirs + files:
            path = os.path.join(root, name)
            low = path.lower()
            if ('japaneseim' in low or 'kotoeri' in low) and any(w in low for w in ('learn', 'userdict', 'history', 'conversion')):
                lines.append(f'removed {path}')
                shutil.rmtree(path, ignore_errors=True) if os.path.isdir(path) else os.remove(path)
    procs = subprocess.run(['ps', '-axo', 'pid=,comm='], capture_output=True, text=True).stdout.splitlines()
    for line in procs:
        pid, _, comm = line.strip().partition(' ')
        if 'JapaneseIM' in comm or 'Kotoeri' in comm:
            lines.append(f'killed {pid} {comm.strip()}')
            subprocess.run(['kill', '-9', pid], capture_output=True)
    with open(os.path.join(out, f'kotoeri-{label}.txt'), 'w') as f:
        f.write('\n'.join(lines) + '\n')
    print(
        f'  Kotoeri reset before {label}: {sum(l.startswith("removed") for l in lines)} learned files removed, {sum(l.startswith("killed") for l in lines)} processes restarted'
    )


def field_state(run, field):
    """The field's text, what its label shows and Input.compositionString; the texts None once
    the field has closed (Return ends the rename)."""
    expr = f'ui:{field}::GetComponent<TMPro.TMP_InputField>'
    if not [e for e in run.driver.find(path=field) if e.get('onscreen')]:
        return {'text': None, 'shown': None, 'composition': run.state('UnityEngine.Input.compositionString')}
    return {
        'text': run.state(expr + '.text'),
        'shown': run.state(expr + '.textComponent.text'),
        'composition': run.state('UnityEngine.Input.compositionString'),
    }


def ime_body(run):
    """The Ration Box's rename field, typed into with each input source of IMES: after each key,
    the field's text, what its label shows and Input.compositionString; the key codes and
    characters the game saw; the windows over the game's (the IME's candidate list) and where
    they are against Input.compositionCursorPos."""
    run.driver.request('camera.set', pos=[118.5, 209.5], ortho=10)
    run.keys.frames(10)
    # Where the helper posts its events: the HID event tap (as the hardware's), or with
    # --target session the session's (after the window server's own handling).
    run.keys.call('target', run.args.target)
    result = {}
    # Outside a text field (Input.imeCompositionMode Auto), Korean selected: what the game's keys
    # give (G and K are Hangul jamo there, Space would commit).
    korean = IMES[0][0]
    ok, current = switch(run, korean)
    print(f'  {run.stage}: Korean selected outside a field: {ok} (input source {current})')
    key_log(run)
    for k in ('g', 'k'):
        run.keys.key(k, 2)
        run.keys.frames(4)
    got = key_read(run)
    result['outside a field'] = {
        'source': current,
        'mode': run.state('UnityEngine.Input.imeCompositionMode'),
        'down': got['down'],
        'events': got['events'],
        'chars': got['chars'],
        'compositions': run.state('type:E2eDriver.KeyLog::Compositions') or '',
        'composition now': run.state('UnityEngine.Input.compositionString'),
    }
    print(f'  {run.stage}: Korean outside a field: {result["outside a field"]}')
    run.keys.call('select', US, check=False)
    time.sleep(0.5)
    # G and K are the dig and sweep tools: Escape puts the tool away (and closes a pause menu
    # a second Escape would have opened).
    run.keys.key('escape')
    run.keys.frames(10)
    if [e for e in run.driver.find(path='**/PauseScreen') if e.get('onscreen')]:
        run.keys.key('escape')
        run.keys.frames(10)
    cell = run.driver.request('world.to_screen', cell=[121, 207])
    run.keys.click(cell['x'], cell['y'])
    run.keys.frames(10)
    chosen = selected(run)
    if not (chosen and 'Ration Box' in str(chosen)):
        raise Failure(f'the Ration Box was not selected: {chosen}')
    run.click('**/DetailsScreen/TitleBar/Border/LabelGroup/RenameButton')
    run.driver.wait('**/DetailsScreen/TitleBar/**/*Input*', 'stable')
    found = [e for e in run.driver.find(path='**/DetailsScreen/TitleBar/**/*Input*') if e.get('onscreen')]
    if not found:
        raise Failure('no rename field on screen')
    field = found[0]['path']
    print(f'  {run.stage}: the rename field {field}, mode {run.state("UnityEngine.Input.imeCompositionMode")}')
    result.update(field=field, ime={})

    def editing():
        return [e for e in run.driver.find(path=field) if e.get('onscreen')]

    def open_field(why):
        if editing():
            return
        print(f'  {run.stage}: the rename field closed {why}; opened again')
        run.click('**/DetailsScreen/TitleBar/Border/LabelGroup/RenameButton')
        run.driver.wait(field, 'stable')

    for source, label, typed, shot, wanted in IMES:
        run.keys.call('select', US, check=False)
        run.keys.frames(5)
        open_field(f'before {label}')
        run.keys.key('cmd+a')
        run.keys.key('backspace')
        run.keys.frames(3)
        picked, current = switch(run, source)
        open_field(f'as {label} was selected')
        # The field clicked, as a person goes back to typing after switching.
        run.click(field)
        run.keys.frames(5)
        run.keys.key('end')
        run.keys.frames(3)
        game = run.keys.window(run.pid)
        steps, candidates, caret = [], [], None
        key_log(run)
        for i, k in enumerate(typed):
            run.keys.key(k, 2)
            run.keys.frames(4)
            state = field_state(run, field)
            steps.append([k, state['composition'], state['text'], state['shown']])
            if i == shot:
                # Mid-composition: what the display shows, and the windows over the game's.
                time.sleep(0.5)
                run.keys.frames(3)
                tag = label.split()[0].lower()
                subprocess.run(['screencapture', '-x', os.path.join(run.args.out, f'{run.stage}-{tag}-composing-display.png')], capture_output=True)
                run.capture(f'{tag}-composing')
                candidates = over_game(run)
                caret = run.state('UnityEngine.Input.compositionCursorPos')
        # What the field holds once the input method's last answers are in.
        run.keys.frames(30)
        state = field_state(run, field)
        steps.append(['(30 frames)', state['composition'], state['text'], state['shown']])
        got = key_read(run)
        log = {'down': got['down'], 'events': got['events'], 'chars': got['chars'], 'compositions': run.state('type:E2eDriver.KeyLog::Compositions') or ''}
        final = field_state(run, field)
        tag = label.split()[0].lower()
        subprocess.run(['screencapture', '-x', os.path.join(run.args.out, f'{run.stage}-{tag}-committed-display.png')], capture_output=True)
        result['ime'][label] = {
            'source': current,
            'selected': picked,
            'steps': steps,
            'keys': log,
            'text': final['text'],
            'windows': candidates,
            'compositionCursorPos': caret,
            'game window': {k2: game[k2] for k2 in ('x', 'y', 'w', 'h')},
            'screen': list(run.screen()[:2]),
        }
        print(f'  {run.stage}: {label} (input source {current}, switched {picked}): field {final["text"]!r}, wanted {wanted!r}')
        for k, comp, text, shown in steps:
            print(f'    {k:>6}: compositionString {comp!r}, text {text!r}, shown {shown!r}')
        print(f'    keys: GetKeyDown {log["down"]!r}; KeyDown events {log["events"]!r}; characters {log["chars"]!r}; compositions {log["compositions"]!r}')
        print(f'    windows over the game while composing: {candidates}; compositionCursorPos {caret}; game window {result["ime"][label]["game window"]}')
    run.keys.call('select', US, check=False)
    run.keys.frames(5)
    open_field('at the end')
    run.keys.key('return')
    run.keys.frames(15)
    result['saved'] = run.state('all:RationBox::[0].GetComponent<UserNameable>.savedName')
    print(f'  {run.stage}: saved name {result["saved"]!r}')
    # A dead key outside a field (U.S.: Option+U, then U), the rename over.
    key_log(run)
    run.keys.key('alt+u', 2)
    run.keys.frames(4)
    run.keys.key('u', 2)
    run.keys.frames(4)
    got = key_read(run)
    result['dead key outside a field'] = {
        'down': got['down'],
        'events': got['events'],
        'chars': got['chars'],
        'compositions': run.state('type:E2eDriver.KeyLog::Compositions') or '',
    }
    print(f'  {run.stage}: Option+U, U outside a field: {result["dead key outside a field"]}')
    # Each modifier alone, outside a field: its key down and IMGUI events (Caps Lock as the
    # flagsChanged event that turns it on, then off).
    result['modifiers'] = {}
    # Control's two presses are apart: Control pressed twice starts Dictation.
    for name in ('shift', 'ctrl', 'alt', 'cmd', 'capslock', 'rshift', 'rctrl', 'ralt', 'rcmd'):
        key_log(run)
        if name == 'capslock':
            run.keys.call('flags', 0x39, 0x10000)
            run.keys.frames(4)
            run.keys.call('flags', 0x39, 0)
            run.keys.frames(4)
        else:
            run.keys.key(name, 2)
        run.keys.frames(4)
        got = key_read(run)
        result['modifiers'][name] = {'down': got['down'], 'events': got['events'], 'chars': got['chars']}
    print(f'  {run.stage}: modifiers alone: {result["modifiers"]}')
    subprocess.run(['pkill', '-9', '-x', 'DictationIM'], capture_output=True)
    return result


def parity_one(args, stage, body, original):
    kind = 'original' if original else 'ours'
    run = None
    try:
        run = colony_run(args, f'{stage}-{kind}', original)
        got = body(run)
        run.check(f'{stage} measured', True)
    except Failure as e:
        got = {'failed': str(e)}
        if run:
            run.check('the run', False, str(e))
        else:
            print(f'  {stage}-{kind}: {e}')
    except (OSError, ValueError, KeyError, TypeError) as e:
        got = {'failed': raised(e)}
        if run:
            run.check('the run', False, got['failed'])
    if run:
        try:
            run.keys.call('select', US, check=False)
        except Failure:
            pass
        run.finish(True, quit_by_cmd_q=False)
    if original:
        mo.reset()
    with open(os.path.join(args.out, f'{stage}-{kind}.json'), 'w') as f:
        json.dump(got, f, indent=1, ensure_ascii=False)
    return got


def same_numbers(a, b, tolerance=1e-4):
    """Whether A and B are equal, the numbers in two strings within TOLERANCE (KeyLog writes
    seven decimals: a precise scroll's value from a 16.16 fixed-point delta differs from one from
    whole pixels in the fifth)."""
    if not (isinstance(a, str) and isinstance(b, str)):
        return a == b
    split = lambda s: s.replace('/', ' ').replace(',', ' ').split()
    x, y = split(a), split(b)
    return len(x) == len(y) and all(abs(float(p) - float(q)) <= tolerance for p, q in zip(x, y))


def totals(report):
    """The sums of a per-frame report's 'x,y[/axis]' entries, as the same form."""
    if not isinstance(report, str):
        return report
    sums = None
    for entry in report.split():
        values = [float(v) for v in entry.replace('/', ',').split(',')]
        sums = values if sums is None else [p + q for p, q in zip(sums, values)]
    return ','.join(f'{v:.6f}' for v in sums or [])


# Points the candidate window may sit apart in the two players (the caret's place in the field
# can differ by a fraction of a glyph).
CANDIDATE_SLACK = 12


def candidate(measured):
    """The candidate window's top left from the game window's, in points; None without one."""
    windows, game = measured.get('windows') or [], measured.get('game window')
    if not windows or not game:
        return None
    w = windows[0]
    return (round(w['x'] - game['x']), round(w['y'] - game['y']))


def parity(args, stage):
    """STAGE (scroll or ime) in ours and, with --original, in the original; differences listed
    as DIFFERS lines. Passes when ours ran and equals the original where both measured."""
    body = scroll_body if stage == 'scroll' else ime_body
    if stage == 'ime':
        keys = MacInput(args.helper, open(os.path.join(args.out, 'ime-sources.txt'), 'w'))
        ime_sources(keys)
        keys.close()
    results = {}
    players = args.players.split(',') if args.players else (['ours-glfw'] if stage == 'ime' else []) + ['ours'] + (['original'] if args.original else [])
    for player in players:
        if stage == 'ime' and (os.environ.get('GITHUB_ACTIONS') or args.scratch_mac):
            reset_japanese(args.out, player)
        if player == 'ours-glfw':
            # Ours with GLFW's own text input (MacContentView's key hooks off), for the record.
            os.environ['ONI_MAC_GLFW_TEXT_INPUT'] = '1'
            try:
                results['ours-glfw'] = parity_one(args, stage + '-glfw', body, False)
            finally:
                del os.environ['ONI_MAC_GLFW_TEXT_INPUT']
        elif player == 'ours':
            results['ours'] = parity_one(args, stage, body, False)
        elif player == 'original' and args.original:
            results['original'] = parity_one(args, stage, body, True)
    if 'ours' not in results:
        print(f'PASS {stage}: measured {", ".join(results)}; ours not run, nothing compared')
        return True
    ours, theirs = results['ours'], results.get('original')
    if 'failed' in ours:
        print(f'FAIL {stage}: ours: {ours["failed"]}')
        return False
    if theirs is None or 'failed' in theirs:
        print(f'PASS {stage}: ours measured; no original to compare with ({(theirs or {}).get("failed", "not run")})')
        return True
    differs = []
    if stage == 'scroll':
        for name in ours['gestures']:
            a, b = ours['gestures'][name], theirs['gestures'].get(name, {})
            for key in ('mouseScrollDelta/axis', 'imgui', 'zoom steps out'):
                if same_numbers(a.get(key), b.get(key)):
                    continue
                # Two events can reach one frame (one a frame is the aim, not a guarantee): the
                # same totals are the same report, coalesced.
                if key != 'zoom steps out' and same_numbers(totals(a.get(key)), totals(b.get(key))):
                    print(f'  coalesced: {name}: {key}: ours {a.get(key)!r}, the original {b.get(key)!r}')
                    continue
                if key == 'zoom steps out' and a['frames'] != b.get('frames'):
                    print(f'  coalesced: {name}: zoom steps ours {a.get(key)}, the original {b.get(key)}, over {a["frames"]} and {b.get("frames")} frames')
                    continue
                differs.append(f'{name}: {key}: ours {a.get(key)!r}, the original {b.get(key)!r}')
    else:
        for label in ours['ime']:
            a, b = ours['ime'][label], theirs['ime'].get(label, {})
            for key in ('steps', 'text'):
                if a.get(key) != b.get(key):
                    differs.append(f'{label}: {key}: ours {a.get(key)!r}, the original {b.get(key)!r}')
            for key in ('down', 'events', 'chars', 'compositions'):
                mine, theirs_ = a['keys'].get(key), b.get('keys', {}).get(key)
                if key == 'events' and label.startswith('Japanese') and isinstance(mine, str) and isinstance(theirs_, str):
                    # Where Kotoeri commits on Return (the runner), the original logs Return's
                    # IMGUI KeyDown, which its field does not act on (no '\n', the field stays);
                    # ours sends none. Compared without Return (macos-metal.md §25.3).
                    if mine != theirs_:
                        print(f'  not compared: Japanese Return\'s IMGUI event: ours {mine!r}, the original {theirs_!r}')
                    mine, theirs_ = [' '.join(w for w in v.split() if w != 'Return') for v in (mine, theirs_)]
                if mine != theirs_:
                    differs.append(f'{label}: keys {key}: ours {a["keys"].get(key)!r}, the original {b.get("keys", {}).get(key)!r}')
            # The candidate window: there in both or in neither, at the same place in the game's
            # window (its size is the input method's).
            wa, wb = candidate(a), candidate(b)
            if (wa is None) != (wb is None) or (wa and (abs(wa[0] - wb[0]) > CANDIDATE_SLACK or abs(wa[1] - wb[1]) > CANDIDATE_SLACK)):
                differs.append(f'{label}: candidate window (from the game window\'s top left): ours {wa}, the original {wb}')
        if ours.get('outside a field') != theirs.get('outside a field'):
            differs.append(f'Korean outside a field: ours {ours.get("outside a field")}, the original {theirs.get("outside a field")}')
        # The dead key's key downs, IMGUI events and characters.
        a, b = ours.get('dead key outside a field') or {}, theirs.get('dead key outside a field') or {}
        for key in ('down', 'chars', 'compositions'):
            if a.get(key) != b.get(key):
                differs.append(f'dead key outside a field: {key}: ours {a.get(key)!r}, the original {b.get(key)!r}')
        if a.get('events') != b.get('events'):
            differs.append(f'dead key outside a field: events: ours {a.get("events")!r}, the original {b.get("events")!r}')
        for name, got in (ours.get('modifiers') or {}).items():
            if got != (theirs.get('modifiers') or {}).get(name):
                differs.append(f'{name} alone: ours {got}, the original {(theirs.get("modifiers") or {}).get(name)}')
        if ours.get('saved') != theirs.get('saved'):
            differs.append(f'saved name: ours {ours.get("saved")!r}, the original {theirs.get("saved")!r}')
    for line in differs:
        print(f'DIFFERS {line}')
    print(f'{"PASS" if not differs else "FAIL"} {stage}: {len(differs)} differences from the original')
    return not differs


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('stage', choices=['probe', 'original', 'menu', 'colony', 'occlusion', 'scroll', 'ime'])
    parser.add_argument('--helper', required=True, help="tools/MacInput's executable")
    parser.add_argument('--out', required=True)
    parser.add_argument('--player')
    parser.add_argument('--game')
    parser.add_argument('--steam')
    parser.add_argument('--driver')
    parser.add_argument('--save')
    parser.add_argument('--renderer', default='metal')
    parser.add_argument('--part', choices=['all', 'input', 'modes'], default='all', help='the menu stages: input, window modes, or both')
    parser.add_argument('--original', help="the original's bundle, prepared by scripts/mac-original.py (the original stage)")
    parser.add_argument('--timeout', type=int, default=1500, help='seconds per run')
    parser.add_argument(
        '--windowed', type=lambda v: tuple(int(x) for x in v.split('x')), help='scroll and ime: a WxH window at the top left, not fullscreen at 1024x768'
    )
    parser.add_argument('--target', choices=['hid', 'session'], default='hid', help="ime: where the helper posts the keys (CGEventPost's tap)")
    parser.add_argument('--players', help='scroll and ime: the players to run, in order (ours-glfw, ours, original)')
    parser.add_argument(
        '--scratch-mac', action='store_true', help="scroll and ime with --original outside CI (a rented Mac): the game's folders in this home are deleted"
    )
    parser.add_argument('--build', default='764961')
    args = parser.parse_args()
    for name in ('out', 'game', 'player', 'steam', 'save', 'driver', 'helper', 'original'):
        if getattr(args, name):
            setattr(args, name, os.path.abspath(getattr(args, name)))
    os.makedirs(args.out, exist_ok=True)
    args.budget = os.path.join(ROOT, 'ci', 'game-tests', 'budget', args.build + '.txt')
    if args.stage == 'probe':
        ok = probe(args)
    else:
        for name in ('original', 'driver') if args.stage == 'original' else ('player', 'game', 'steam', 'driver'):
            if not getattr(args, name):
                sys.exit(f'macos-input: {args.stage} needs --{name}')
        if args.stage in ('scroll', 'ime'):
            if not args.save:
                sys.exit(f'macos-input: {args.stage} needs --save')
            if args.original and not os.environ.get('GITHUB_ACTIONS') and not args.scratch_mac:
                sys.exit(
                    "macos-input: the original runs in this home (scripts/mac-original.py), deleting the game's folders there: on CI, or pass --scratch-mac"
                )
            ok = parity(args, args.stage)
        elif args.stage == 'original':
            if not os.environ.get('GITHUB_ACTIONS'):
                sys.exit("macos-input: the original runs in the runner's own home (scripts/mac-original.py), on CI only")
            ok = menu(args, original=True)
        else:
            ok = menu(args) if args.stage == 'menu' else occlusion(args) if args.stage == 'occlusion' else colony(args)
    sys.exit(0 if ok else 1)


if __name__ == '__main__':
    main()
