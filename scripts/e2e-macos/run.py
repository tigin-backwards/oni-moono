#!/usr/bin/env python3
"""scripts/e2e-macos/run.py [e2e.py options] [--shard K/N] SPEC... | --list FILE: scripts/e2e.py
with our player on macOS (Apple Silicon), as .github/workflows/macos-e2e.yml runs it on the
macos-latest runner. Not part of the product.

Ours only: the published osx-arm64 host (E2E_MAC_HOST, its OniMoono executable) on the Mac
bundle's folder (QA_U57_GAME, the folder holding OxygenNotIncluded.app), drawn with Metal
(`--renderer metal`, plus E2E_PLAYER_ARGS), against the references in $E2E_OUT-refs as
scripts/ci-game-tests.sh writes them (the build's signature budget, no UI dumps or shots). The
run home's profile is the Mac player's (Library/Application Support/unity.Klei.Oxygen Not
Included under it), and its PlayerPrefs stay in the run home (the host's PlistPrefsStore).

One player at a time, on lane 1 (OniMcp :8810, E2eDriver :8811), in the runner's one window
session: no Xvfb, no systemd scope, no runq, no memory budget. The display must hold the
1280x720 window (scripts/e2e-macos/display.py takes such a mode; the runner starts at 1024x768,
where the window is maximized to the work area). Input is real with E2E_MAC_INPUT_HELPER
(tools/MacInput: CGEvents posted at the HID event tap, aimed at the window; RealInput below),
else E2eDriver's synthetic input (input.*, tools/E2eDriver/README.md), as
scripts/e2e-windows/run.py drives Windows, where `type` sets the field's text whole. Steps that
need an X server (keyboard layouts, X keycodes, grabs of the display) fail with "needs real
input".

MAC_SKIPS below are the release list's specs that cannot run here, each with its reason; they
are reported as skipped (docs/research/macos-metal.md, §12, has the evidence).
--shard K/N runs every Nth spec of the list from the Kth, so N runners share it.
"""

import contextlib, importlib.util, json, os, plistlib, re, shutil, signal, subprocess, sys, tempfile, threading, time

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, os.path.join(ROOT, 'scripts'))

spec_ = importlib.util.spec_from_file_location('e2e', os.path.join(ROOT, 'scripts', 'e2e.py'))
e2e = importlib.util.module_from_spec(spec_)
sys.modules['e2e'] = e2e
spec_.loader.exec_module(e2e)

log = e2e.say
LANE = 1
STEAM_USER = '76561197960265729'

# The release list's specs that cannot run on the runner, and why (with evidence in the research
# note). A spec named here is reported as skipped, its reason in the report.
MAC_SKIPS = {
    'vk-gate': 'the Vulkan gate: no Vulkan device on macOS (Metal draws; the Metal gate is macos/metal-gate)',
    'keyboard-layout-text': 'switches the X server\'s keyboard layout to AZERTY and presses keys by their X keycodes: an X server\'s keymap (real input here types with the US layout)',
    'path-probe-repair': 'memory: the late-game base-game colony\'s player needs about 15 GB (memory_gb 15); on the 7.5 GB runner it loaded in 716 s and an OniMcp request timed out at 120 s after under 30 game seconds of its 180 (run 46572814997)',
    'screen-dpi': 'the DPI is the lane\'s Xvfb option (display_dpi 144); the runner\'s display has its own',
    'fullscreen-window-resolution': 'picks 960x720 from the resolution dropdown, a mode of the lane\'s 1280x720 Xvfb; the dropdown lists the display\'s modes, and the runner\'s display has none at 960x720 (640x480 to 1920x1080)',
    'issue-108-fullscreen-over-panel': 'a model X11 window manager\'s panel (window_manager): X11 only',
    'issue-52-fast-track-no-tiering': 'Fast Track\'s GitHub build runs on U59 only (scripts/mod-gate.py NOT_ON_THIS_UPDATE), as on Linux',
}


def mac_profile():
    return ('Library', 'Application Support', 'unity.Klei.Oxygen Not Included')


e2e.PROFILE = mac_profile()


# ------------------------------------------------------------ processes (no /proc on macOS)


def descendants(pid):
    """Every process under PID, from ps."""
    out = subprocess.run(['ps', '-A', '-o', 'pid=,ppid='], capture_output=True, text=True).stdout
    children = {}
    for line in out.splitlines():
        parts = line.split()
        if len(parts) == 2:
            children.setdefault(int(parts[1]), []).append(int(parts[0]))
    found, todo = [], [pid]
    while todo:
        for c in children.get(todo.pop(), []):
            found.append(c)
            todo.append(c)
    return found


e2e.descendants = descendants
e2e.process_environ = lambda pid: {}
_players = set()
_players_lock = threading.Lock()


def teardown_all(log=None):
    """Every player this runner started, SIGTERM then SIGKILL (the runner ends with the job)."""
    with _players_lock:
        players = list(_players)
    for player in players:
        with contextlib.suppress(Exception):
            player.stop()


e2e.teardown_all = teardown_all
e2e.start_reaper = lambda *a, **k: None


# ------------------------------------------------------------ synthetic input

KEY_NAMES = {'enter': 'Return', 'esc': 'Escape', 'del': 'Delete', 'space': 'Space', 'backspace': 'Backspace', 'tab': 'Tab'}
MOD_NAMES = {'shift': 'Shift', 'ctrl': 'Ctrl', 'control': 'Ctrl', 'alt': 'Alt'}


def driver_key(code):
    """A spec's key code (`Ctrl+A`, `F1`, `1`) as E2eDriver's KKeyCode name and modifiers."""
    parts = [p for p in re.split(r'\s*\+\s*', str(code).strip()) if p]
    mods = [MOD_NAMES[p.lower()] for p in parts[:-1]]
    key = parts[-1]
    if re.fullmatch(r'\d', key):
        key = 'Alpha' + key
    key = KEY_NAMES.get(key.lower(), key)
    return mods, key


class NeedsRealInput(e2e.SpecFailure):
    pass


class MacInput:
    """E2eDriver's synthetic input (input.*) in the place of XTEST."""

    def __init__(self, driver):
        self.driver = driver
        self.scale = (1.0, 1.0)
        self.held = []
        self.mods = []
        self.typed = False

    def frames(self, n):
        self.driver.frames(n)

    def focus(self):
        pass

    def close(self):
        for code in list(self.held):
            with contextlib.suppress(Exception):
                self.key_event(code, False)

    def grab(self, path):
        raise NeedsRealInput('a grab of the display')

    def move(self, x, y):
        self.driver.request('input.move', x=float(x), y=float(y))

    def button(self, button, down):
        if button not in ('left', 'right', 'middle'):
            raise NeedsRealInput(f'mouse button {button}')
        self.driver.request('input.button', button=button, down=bool(down))

    def key_event(self, name, down):
        mods, key = driver_key(name)
        r = self.driver.request('input.key', code=key, mods=mods or self.mods, down=bool(down))
        if down:
            self.held.append(name)
        elif name in self.held:
            self.held.remove(name)
        return r

    @contextlib.contextmanager
    def modifiers(self, names):
        old = self.mods
        self.mods = [MOD_NAMES.get(str(n).lower(), n) for n in names or []]
        try:
            yield
        finally:
            self.mods = old

    def click(self, x, y, button='left', mods=(), double=False):
        if mods:
            log(f'  (synthetic input: {"+".join(mods)} held for KInput only; the UI reads no modifier)')
        with self.modifiers(mods):
            self.move(x, y)
            self.frames(2)
            for press in range(2 if double else 1):
                if press:
                    self.frames(1)
                self.button(button, True)
                self.frames(1 if double else 2)
                self.button(button, False)
            self.frames(2)

    def key(self, code):
        mods, key = driver_key(code)
        if key == 'Return' and self.typed:
            # Enter after text: the field's submit, as the field hears Enter; KInput hears it too.
            self.typed = False
            self.driver.request('input.submit')
        r = self.driver.request('input.key', code=key, mods=mods, down=True)
        if not (r or {}).get('queued'):
            log(f'  (synthetic input: no binding for {code}; nothing queued)')
        self.frames(2)
        self.driver.request('input.key', code=key, mods=mods, down=False)
        self.frames(2)

    def physical_key(self, keycode, mods=()):
        raise NeedsRealInput(f'a physical key ({keycode})')

    def type_text(self, text):
        # Typing needs real keys (TMP reads IMGUI events): the field's text is set whole.
        log(f'  (synthetic input: the field text set to {text!r}, not typed)')
        self.driver.request('input.text', text=text)
        self.typed = True
        self.frames(2)

    def drag(self, start, end, button='left', mods=(), steps=8, hold=0, via=()):
        with self.modifiers(mods):
            self.move(*start)
            self.frames(2)
            self.button(button, True)
            self.frames(2)
            prev = start
            for point in [*via, end]:
                for i in range(1, steps + 1):
                    self.move(prev[0] + (point[0] - prev[0]) * i / steps, prev[1] + (point[1] - prev[1]) * i / steps)
                    self.frames(1)
                prev = point
            self.frames(1 + hold)
            self.button(button, False)
            self.frames(2)

    def scroll(self, x, y, notches):
        self.move(x, y)
        self.frames(2)
        step = 1 if notches > 0 else -1
        for _ in range(abs(notches)):
            self.driver.request('input.scroll', notches=step)
            self.frames(1)


class RealInput:
    """Real input with E2E_MAC_INPUT_HELPER (tools/MacInput, built with swiftc): mouse, wheel and
    key events posted at the HID event tap as the hardware's are, aimed at the player's window
    from its frame and Screen.width/height (scripts/macos-input.py's MacInput), so the game reads
    them through Cocoa and GLFW as a player's. Text-editing shortcuts written with Ctrl in the
    specs (Ctrl+A in a cleared `type`) take Cmd, as on a Mac; keys are the US layout's."""

    def __init__(self, run, helper):
        self.run, self.driver = run, run.need_driver()
        self.keys = macos_input().MacInput(helper)
        self.keys.driver = self.driver
        self.scale = (1.0, 1.0)  # e2e.py's `scaled_screen` factor, applied before the window's
        self.focused = False

    def frames(self, n):
        self.driver.frames(n)

    def pid(self):
        """The game's process: the player's own, or with the launcher (ONI_LAUNCHER=on), the
        player it started on Play (LauncherStart.RunGame: the same executable again, a child),
        which owns the window."""
        own = self.run.player.process.pid
        out = subprocess.run(['ps', '-A', '-o', 'pid=,comm='], capture_output=True, text=True).stdout
        names = dict((int(p), c.strip()) for p, c in (line.strip().split(None, 1) for line in out.splitlines() if len(line.split()) >= 2))
        same = [p for p in descendants(own) if os.path.basename(names.get(p, '')) == os.path.basename(names.get(own, '?'))]
        return same[-1] if same else own

    def aim(self):
        """The window's place on the display, read again (it moves with a mode change)."""
        state = lambda n: self.driver.state(f'UnityEngine.Screen.{n}')
        self.keys.geometry(self.pid(), state('width'), state('height'), state('fullScreen'))

    def focus(self):
        """The player active and its window key, as a person makes it: activated, then a click on
        its title bar."""
        if self.focused:
            return
        self.focused = True
        self.keys.call('activate', self.pid(), check=False)
        self.frames(10)
        self.aim()
        frame = self.keys.window(self.pid())
        bar = self.keys.origin[1] - frame['y']
        if bar > 4:
            self.keys.move(frame['x'] + frame['w'] / 2, frame['y'] + bar / 2, game=False)
            self.frames(2)
            self.keys.call('down', 0, 1)
            self.frames(2)
            self.keys.call('up', 0, 1)
            self.frames(5)

    def close(self):
        for name in list(self.keys.held):
            with contextlib.suppress(Exception):
                self.keys.modifier(name, False)
        with contextlib.suppress(Exception):
            self.keys.close()

    def grab(self, path):
        raise NeedsRealInput('a grab of the display')

    def game(self, x, y):
        return x * self.scale[0], y * self.scale[1]

    def move(self, x, y):
        self.focus()
        self.aim()
        self.keys.move(*self.game(x, y))

    BUTTONS = {'left': 0, 'right': 1, 'middle': 2, 'back': 3, 'forward': 4, 8: 3, 9: 4}

    def button(self, button, down):
        self.focus()
        self.keys.call('down' if down else 'up', self.BUTTONS.get(button, button), 1)

    @staticmethod
    def combo(code):
        """A spec's key code as MacInput's combination: `Shift+F2` shift+f2, `Alpha1` 1."""
        mods, key = driver_key(code)
        key = {'Return': 'return', 'Escape': 'escape', 'Backspace': 'backspace', 'Tab': 'tab', 'Space': 'space', 'Delete': 'delete'}.get(key, key)
        key = key[len('Alpha') :] if key.startswith('Alpha') else key.lower()
        names = [m.lower() for m in mods]
        if names == ['ctrl'] and key in ('a', 'c', 'v', 'x', 'z'):
            names = ['cmd']
        return '+'.join([*names, key])

    def key_event(self, name, down):
        self.focus()
        *mods, key = self.combo(name).split('+')
        vk = macos_input().VK[key]
        self.keys.call('key', vk, 1 if down else 0, self.keys.flags())

    @contextlib.contextmanager
    def modifiers(self, names):
        with self.keys.modifiers([MOD_NAMES.get(str(n).lower(), str(n)).lower() for n in names or []]):
            yield

    def click(self, x, y, button='left', mods=(), double=False):
        self.focus()
        self.aim()
        with self.modifiers(mods):
            self.keys.click(*self.game(x, y), button=self.BUTTONS.get(button, button), clicks=2 if double else 1)

    def key(self, code):
        self.focus()
        self.keys.key(self.combo(code))

    def physical_key(self, keycode, mods=()):
        raise NeedsRealInput(f'an X keycode ({keycode})')

    def type_text(self, text):
        """Each character with its US key; one no US key types (Chinese, say) as a key event
        carrying it (CGEventKeyboardSetUnicodeString), as an input method hands text over."""
        self.focus()
        mi = macos_input()
        for ch in text:
            if ch == ' ' or ch in mi.SHIFTED or ch.lower() in mi.VK:
                self.keys.type_text(ch)
            else:
                self.keys.call('text', ch)
                self.frames(1)

    def drag(self, start, end, button='left', mods=(), steps=8, hold=0, via=()):
        self.focus()
        self.aim()
        number = self.BUTTONS.get(button, button)
        with self.modifiers(mods):
            self.keys.move(*self.game(*start))
            self.frames(2)
            self.keys.call('down', number, 1)
            self.frames(2)
            prev = start
            for point in [*via, end]:
                for i in range(1, steps + 1):
                    self.keys.move(*self.game(prev[0] + (point[0] - prev[0]) * i / steps, prev[1] + (point[1] - prev[1]) * i / steps))
                    self.frames(1)
                prev = point
            self.frames(1 + hold)
            self.keys.call('up', number, 1)
            self.frames(2)

    def scroll(self, x, y, notches):
        self.focus()
        self.aim()
        self.keys.scroll(*self.game(x, y), notches)


_macos_input = None


def macos_input():
    global _macos_input
    if _macos_input is None:
        spec = importlib.util.spec_from_file_location('macos_input', os.path.join(ROOT, 'scripts', 'macos-input.py'))
        _macos_input = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(_macos_input)
    return _macos_input


def need_input(self):
    if not self.input:
        helper = os.environ.get('E2E_MAC_INPUT_HELPER')
        self.input = RealInput(self, helper) if helper else MacInput(self.need_driver())
    return self.input


e2e.Run.need_input = need_input


def pointer_away(self):
    if self.driver:
        self.need_input().move(e2e.WIDTH - 1, e2e.HEIGHT - 1)
        self.frames(2)


e2e.Run.pointer_away = pointer_away
_dismiss_load_dialogs = e2e.Run.dismiss_load_dialogs


def dismiss_load_dialogs(self):
    """The pointer at the window's center before the load's dialogs and the first step, where a
    fresh lane display's pointer is on Linux; until the first input.* request the game reads the
    desktop's pointer."""
    size = [self.driver.state(f'UnityEngine.Screen.{n}') for n in ('width', 'height')]
    modes = self.driver.state('UnityEngine.Screen.resolutions') or []
    modes = ' '.join(f'{m.get("width")}x{m.get("height")}' for m in modes if isinstance(m, dict))
    self.log(f'  the game\'s screen is {size[0]}x{size[1]} (asked {e2e.WIDTH}x{e2e.HEIGHT}); the display\'s modes: {modes or "none"}')
    self.need_input().move(e2e.WIDTH // 2, e2e.HEIGHT // 2)
    self.frames(2)
    return _dismiss_load_dialogs(self)


e2e.Run.dismiss_load_dialogs = dismiss_load_dialogs


def menu_grab(self, name):
    self.frames(5)
    result = self.need_driver().request('screen.capture', name=name)
    dest = os.path.join(self.out, name + '.png')
    shutil.copy(result['path'], dest)
    return dest


e2e.Run.menu_grab = menu_grab
_step = e2e.Run.step


def step(self, kind, value, number):
    if kind == 'keyboard':
        raise NeedsRealInput('a keyboard layout switch')
    return _step(self, kind, value, number)


e2e.Run.step = step


# ------------------------------------------------------------ the player


class MacPlayer(e2e.Player):
    def __init__(self, kind, out, env, fixture, lane, *args, **kw):
        if kind != 'ours':
            raise e2e.SpecFailure('the original Mac player does not run here (ours only)')
        super().__init__(kind, out, env, fixture, lane, *args, **kw)
        if self.display_dpi or self.window_manager or self.keyboard or self.blocked_plugins or self.stray_plugins:
            raise NeedsRealInput('an X server option (display_dpi, window_manager, keyboard) or an altered install')
        # The game's volume at 0: the runner has no one to hear it.
        prefs = os.path.join(self.profile, 'kplayerprefs.yaml')
        with open(prefs) as f:
            text = f.read()
        with open(prefs, 'w') as f:
            f.write(text.replace('floats: {}', 'floats:\n  Volume_Master: 0\n'))

    def start(self):
        for port in (self.lane.mcp_port, self.lane.driver_port):
            if e2e.port_open(port):
                raise e2e.SpecFailure(f'port {port} is already in use')
        host = os.environ.get('E2E_MAC_HOST') or os.path.join(ROOT, 'out', 'publish', 'osx-arm64', 'OniMoono')
        game = self.env['QA_U57_GAME']
        size = ['-screen-width', str(e2e.WIDTH), '-screen-height', str(e2e.HEIGHT), '-screen-fullscreen', '0']
        env = dict(os.environ, E2E_DRIVER_PORT=str(self.lane.driver_port), E2E_DRIVER_TOKEN=self.lane.driver_token, **e2e.child_marks(self.lane))
        env.update(self.workshop_env)
        for name in ('ONI_UPDATE_RELEASES_URL', 'ONI_UPDATE_TAG', 'ONI_UPDATE_NOTES', 'ONI_UPDATE_PREVIOUS'):
            env.pop(name, None)
        env['ONI_UPDATE_RELEASES_URL'] = 'none'
        if self.update_check:
            releases = self.update_check['releases']
            env.update(
                ONI_UPDATE_RELEASES_URL='none' if releases == 'none' else 'file://' + os.path.join(e2e.FIXTURES, releases),
                ONI_UPDATE_TAG=str(self.update_check['tag']),
            )
            if 'notes' in self.update_check:
                env['ONI_UPDATE_NOTES'] = os.path.join(e2e.FIXTURES, self.update_check['notes'])
            if 'previous' in self.update_check:
                env['ONI_UPDATE_PREVIOUS'] = str(self.update_check['previous'])
        # As e2e.py's Linux player: OniMcp and Jlib out of the mod overlaps, no desktop dialog,
        # no crash window, the stripped game's no-content mode.
        env.update(ONI_MOD_OVERLAPS_IGNORE='LIghtJUNction.OniMcp,LIghtJUNction.Jlib', ONI_HOST_NO_DIALOG='1', ONI_MOONO_CRASH_DIALOG='off', ONI_NO_CONTENT='1')
        env.update(self.extra_env)
        # Links and folders the game opens go to a stand-in `open` that writes them down.
        opener = os.path.join(self.home, 'opener')
        os.makedirs(opener, exist_ok=True)
        for name in ('open', 'xdg-open'):
            with open(os.path.join(opener, name), 'w') as f:
                f.write('#!/bin/sh\nfor a; do last="$a"; done\nprintf \'%s\\n\' "$last" >> "$E2E_OPENED_URLS"\n')
            os.chmod(os.path.join(opener, name), 0o755)
        env['PATH'] = opener + os.pathsep + env.get('PATH', '/usr/bin:/bin')
        env['E2E_OPENED_URLS'] = os.path.join(self.profile, 'opened-urls.txt')
        settings = self.extra_env.get('ONI_TWEAK_SETTINGS') == '1'
        tweaks = [] if settings else os.environ.get('E2E_GAME_TWEAKS', 'exact path-probe-repair').split() + self.game_tweaks
        app = os.path.join(game, next((a for a in os.listdir(game) if a.endswith('.app')), 'OxygenNotIncluded.app'))
        with open(os.path.join(app, 'Contents', 'Info.plist'), 'rb') as f:
            executable = os.path.join(app, 'Contents', 'MacOS', plistlib.load(f)['CFBundleExecutable'])
        command = [
            host,
            '--game',
            game,
            '--run-home',
            self.home,
            '--native-override',
            'steam_api=' + self.env['QA_U57_STEAM'],
            *([] if settings else ['--game-tweak', 'none']),
            '--splash',
            'none',
            '--log-paths',
            'full',
            *size,
            *(a for t in tweaks for a in ('--game-tweak', t)),
            *([] if self.tweaks_menu else ['--no-tweaks-menu']),
            *os.environ.get('E2E_PLAYER_ARGS', '--renderer metal').split(),
            *self.player_args,
            *(['--', executable, *self.game_args] if self.game_args else []),
        ]
        with open(os.path.join(self.out, 'command.txt'), 'w') as f:
            f.write(' '.join(command) + '\n')
        self.process = subprocess.Popen(command, env=env, stdout=open(self.log, 'w'), stderr=subprocess.STDOUT, start_new_session=True)
        with _players_lock:
            _players.add(self)
        with open(os.path.join(self.out, 'lane.json'), 'w') as f:
            json.dump(self.lane_record(), f)
        self.watchdog.start()
        deadline = time.time() + 900
        while not e2e.port_open(self.lane.mcp_port):
            if self.process.poll() is not None:
                raise e2e.SpecFailure(f'the player exited ({self.process.returncode}) before OniMcp started')
            if time.time() > deadline:
                raise e2e.SpecFailure('OniMcp did not start within 15 minutes')
            time.sleep(3)

    def game_pid(self):
        return self.process.pid if self.alive() else None

    def quit(self):
        if self.alive():
            with contextlib.suppress(OSError):
                self.process.send_signal(signal.SIGTERM)

    def kill(self):
        with contextlib.suppress(OSError):
            os.killpg(self.process.pid, signal.SIGKILL)

    def stop(self):
        """SIGTERM, which the player takes as a quit at the next frame (src/OniMoono.Host/
        QuitSignals.cs), then SIGKILL after E2E_QUIT_GRACE seconds; then the lane's ports free."""
        self.watchdog.stop()
        if self.process and self.process.poll() is None:
            self.quit()
            try:
                self.process.wait(e2e.quit_grace() + 8)
            except subprocess.TimeoutExpired:
                self.kill()
                self.process.wait()
        if self.process:
            with contextlib.suppress(OSError):
                os.killpg(self.process.pid, signal.SIGKILL)
        with _players_lock:
            _players.discard(self)
        deadline = time.time() + 30
        while (e2e.port_open(self.lane.mcp_port) or e2e.port_open(self.lane.driver_port)) and time.time() < deadline:
            time.sleep(1)

    def signatures(self):
        """The log's signatures, but OniMcp's own line for a reply whose request the runner had
        given up on (`Broken pipe`): e2e.py's colony status reads time out at 120 s while a
        late-game colony loads (several minutes here, with the heap partly compressed), and are
        asked again. Test infrastructure, not the game's."""
        return {s for s in super().signatures() if not (s.startswith('[OniMcp] Failed to send MCP response:') and 'Broken pipe' in s)}


def hang_dump(self, pid, folder):
    """macOS's `sample` of the hung player: every thread's native stack for 3 seconds."""
    os.makedirs(folder, exist_ok=True)
    path = os.path.join(folder, 'sample.txt')
    done = subprocess.run(['sample', str(pid), '3', '-file', path], capture_output=True, text=True)
    if done.returncode or not os.path.exists(path):
        return f'sample failed ({done.returncode}): {(done.stderr or done.stdout).strip()[:200]}'
    with open(path, errors='replace') as f:
        main = next((line.strip() for line in f if 'Thread_' in line and 'main-thread' in line), '')
    return f'native stacks in {path}' + (f' ({main})' if main else '')


e2e.Watchdog.hang_dump = hang_dump
e2e.Player = MacPlayer


# ------------------------------------------------------------ the lane, the queue, the skips


def allocate_lane(first, **kw):
    return e2e.Lane(LANE, None)


e2e.allocate_lane = allocate_lane


@contextlib.contextmanager
def no_budget(self, *a, **k):
    yield


e2e.Budget.hold = no_budget
e2e.runq_self_submit = lambda *a, **k: None
e2e.machine_lock = lambda *a, **k: contextlib.nullcontext()
_ours_missing = e2e.ours_missing


def ours_missing(spec, host_dir=None):
    if spec['name'] in MAC_SKIPS:
        return f'macOS: {MAC_SKIPS[spec["name"]]}'
    host = os.environ.get('E2E_MAC_HOST')
    return _ours_missing(spec, os.path.dirname(host) if host else host_dir)


e2e.ours_missing = ours_missing


def shard(argv):
    """--shard K/N: the list file's specs K, K+N, K+2N, ... (from 1) in a list file of their own."""
    if '--shard' not in argv:
        return argv
    i = argv.index('--shard')
    k, n = map(int, argv[i + 1].split('/'))
    argv = argv[:i] + argv[i + 2 :]
    j = argv.index('--list')
    with open(argv[j + 1]) as f:
        lines = [line for line in f if line.strip() and not line.lstrip().startswith('#')]
    mine = lines[k - 1 :: n]
    fd, path = tempfile.mkstemp(prefix=f'e2e-macos-{k}-of-{n}-', suffix='.txt')
    with os.fdopen(fd, 'w') as f:
        f.writelines(mine)
    log(f'shard {k}/{n}: ' + ', '.join(line.split()[0] for line in mine))
    return argv[: j + 1] + [path] + argv[j + 2 :]


def download_mods(argv):
    """--download-mods: the Workshop mods the specs name, fetched with SteamCMD (ws-mods.py
    download, anonymous), then unpacked; the mod gate checks them when a spec installs them."""
    names = []
    if '--list' in argv:
        names = e2e.read_list(argv[argv.index('--list') + 1])[0]
    names += [a for a in argv if not a.startswith('-') and a not in names and os.path.exists(os.path.join(e2e.SPECS, a + '.yaml'))]
    ids = sorted({str(m) for n in names for m in e2e.load_spec(n)['mods'] if str(m) not in ('9000000001',)})
    if not ids:
        log('no Workshop mods to download')
        return 0
    ws = e2e.ws_mods()
    log('downloading ' + ' '.join(ids))
    # SteamCMD updates itself on its first start, and a download in that start can fail: once
    # more when one is missing.
    for attempt in (1, 2):
        command = ['bash', os.path.join(ws.STEAMCMD, 'steamcmd.sh'), '+force_install_dir', os.path.join(ws.STEAMCMD, 'dl'), '+login', 'anonymous']
        command += [a for i in ids for a in ('+workshop_download_item', '457140', i)] + ['+quit']
        done = subprocess.run(command, capture_output=True, text=True, cwd=ws.STEAMCMD)
        lines = [re.sub(r'\x1b\[[0-9;]*m', '', line) for line in (done.stdout + done.stderr).splitlines()]
        missing = [i for i in ids if not os.path.isdir(os.path.join(ws.CONTENT, i))]
        log(f'SteamCMD (start {attempt}): exit code {done.returncode}, {len(ids) - len(missing)} of {len(ids)} downloaded')
        if not missing:
            break
        for line in lines[-25:]:
            log('  ' + line[:200])
    for i in ids:
        ws.unpack(i)
    failed = 0
    for i, v in ws.gate(ids).items():
        log(f'  mod gate {i}: {v["verdict"]} ({v.get("reason", "")})')
        failed += 'not downloaded' in v.get('reason', '')
    return 1 if failed else 0


def budget_refs(argv):
    """--budget-refs BUILD: each listed spec's reference is the build's signature budget
    (ci/game-tests/budget/BUILD.txt), with no UI dump, shot or value, as scripts/ci-game-tests.sh
    writes them: a run of ours fails on an error or exception signature the budget lacks."""
    if '--budget-refs' not in argv:
        return argv
    i = argv.index('--budget-refs')
    build = argv[i + 1]
    argv = argv[:i] + argv[i + 2 :]
    with open(os.path.join(ROOT, 'ci', 'game-tests', 'budget', build + '.txt')) as f:
        lines = [line.rstrip('\n') for line in f if line.strip() and not line.startswith('#')]
    names = e2e.read_list(argv[argv.index('--list') + 1])[0] if '--list' in argv else [a for a in argv if not a.startswith('-')]
    for name in names:
        folder = os.path.join(e2e.REFS, e2e.load_spec(name)['name'])
        shutil.rmtree(folder, ignore_errors=True)
        os.makedirs(folder)
        with open(os.path.join(folder, 'signatures.json'), 'w') as f:
            json.dump(lines, f, indent=1)
    return argv


def unexpected_skips():
    """1 when a spec was skipped for a reason other than its MAC_SKIPS entry (a mod the gate
    did not pass, a missing fixture): every spec of the list passes or has its Mac reason."""
    latest = os.path.join(e2e.OUT, 'runs', 'latest')
    if not os.path.exists(latest):
        return 0
    with open(latest) as f:
        records = json.load(f)
    unexpected = [r for r in records if r.get('verdict') == 'skipped' and not str((r.get('reasons') or [''])[0]).startswith('macOS: ')]
    for r in unexpected:
        log(f'FAIL {r["spec"]}: skipped, not one of the Mac skips: {"; ".join(r.get("reasons") or [])}')
    return 1 if unexpected else 0


if __name__ == '__main__':
    args = sys.argv[1:]
    if '--download-mods' in args:
        args.remove('--download-mods')
        sys.exit(download_mods(args))
    status = e2e.main(['--no-perf-wait', *budget_refs(shard(args))])
    sys.exit(status or unexpected_skips())
