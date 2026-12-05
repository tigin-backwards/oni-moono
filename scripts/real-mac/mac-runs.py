#!/usr/bin/env python3
"""The measurements on the rented Mac (docs/research/macos-metal.md §19), run there by
scripts/real-mac/real-mac.sh inside the logged-in user's GUI session. Klei's own Mac player (the
bundle with every texture, prepared by scripts/mac-original.py) and ours on Metal drawing that
bundle's textures, each driven through E2eDriver and measured with PerfProbe, as on Windows.

  mac-runs.py machine --out DIR
  mac-runs.py perf      COMMON --save SAVE... [--players ours,original] [--size 1920x1080] [--windowed]
                               [--windows 12] [--skip 3] [--startup-launches 3]
  mac-runs.py memory    COMMON --save SAVE [--minutes 20] [--size 1920x1080]
  mac-runs.py retina    COMMON [--modes windowed:960x540,windowed:1600x900,fullscreen:1920x1080]
  mac-runs.py fullscreen COMMON [--size 1920x1080]
  mac-runs.py placement COMMON
  mac-runs.py appnap    COMMON [--covered 120]
  mac-runs.py dumps     COMMON --save SAVE --label LABEL
  mac-runs.py qos       COMMON --save SAVE [--minutes 10] [--variants default,off]
  mac-runs.py profile   COMMON --save SAVE [--minutes 6] [--trace-tool PATH] [--xctrace]

COMMON: --app APP (the original's prepared OxygenNotIncluded.app, whose textures both draw),
--steam LIB (tools/SteamStub/build.sh --dlc), --player EXE (our OniMoono, the native host over the
publish), --driver DIR (E2eDriver's build), --probe DIR (PerfProbe's build), --helper EXE
(tools/MacInput), --out DIR.

- machine: the Mac's model, CPU, memory, macOS, displays and their modes, Xcode, as JSON.
- perf: per save, for each player in turn (back to back): a fresh profile in this home; one
  warm-up launch to the main menu, then --startup-launches launches timed from the process start
  to E2eDriver finding the main menu's buttons (second launches, as PERFORMANCE.md's start-up);
  then a launch with PerfProbe alone (no E2eDriver) that loads the save from the main menu as the
  load screen does, closes the load's dialogs (MOD DIFFERENCES) and holds speed 3 with vsync off
  and no autosaves, --windows windows of 600 frames, at --size fullscreen (FullScreenWindow;
  --windowed for a window). Each log line PerfProbe writes is stamped with the time since the
  launch (log-times.txt): the load is `PERF loading` to `PERF colony`, the frame rate the mean of
  the windows after the first --skip, p50/p99 and the 1% low over their frames (frametimes.csv).
  The footprint is sampled every second.
- memory: the save resumed in each player at --size fullscreen, at speed 3 for --minutes, the
  footprint (phys_footprint), resident size and managed heap every 15 s (memory.csv per player).
- retina: per player and mode, the main menu's Screen.width/height, currentResolution, dpi,
  fullScreenMode and resolutions, the window's frame in points (tools/MacInput `windows`), the
  capture's pixel size, Input.mousePosition with the pointer at two points of the window, and a
  capture of the window with Metal's HUD (its drawable size); the screens and their backing scale
  first. Run with a 2x display as the main one (real-mac.sh retina --display 1x for the 1x one).
- fullscreen: per player, launched windowed at 1280x720, then each window mode the game can ask
  for (Screen.SetResolution: FullScreenWindow, MaximizedWindow, ExclusiveFullScreen, each at
  --size, back to Windowed between them), another application brought to the front and the
  game back while full screen, the green button (Accessibility's AXFullScreenButton),
  Cmd+Ctrl+F and Cmd+F twice each from windowed; then a launch that starts full screen. At each step: the
  game's Screen values, its NSWindows from inside (E2eDriver `mac.window`: style mask, collection
  behavior, level, title bar height), the window server's view (layer, frame), Accessibility's
  (AXFullScreen, the title-bar buttons), whether the menu bar and Dock are on screen, the front
  application, frames a second over 5 s and a capture of the screen with Metal's HUD (its Game
  Mode line). gamepolicyd's and GamePolicyAgent's log is streamed through the part
  (gamepolicy.log), each step's start time in the report to line it up.
- placement: per player, where a window opens: a fresh profile windowed at 960x540, 1280x720 and
  1600x900, each quit through Application.Quit; then the 960x540 window moved (Accessibility's
  AXPosition) to 200,300, quit, and opened again, and opened once more at 1280x720. The window's
  frame (points, from the top left of the main display) and the Screenmanager Window Position
  prefs the player saved.
- appnap: per player at the main menu, windowed: frames a second visible, covered by an opaque
  window (tools/MacInput `cover`) for --covered seconds, sampled every 10 s, and uncovered; `pmset
  -g assertions` while covered (an activity held against App Nap shows there).
- dumps: ours resumes the save on Metal, plays 30 s, then crashes on purpose (NativeCrashTest.Test
  "main" through E2eDriver, else SIGSEGV from outside); the crash watcher's dump (createdump
  --normal when the system lets it read the game, else the game's own core), its size and
  createdump's time (ONI_MOONO_CRASH_DEBUG), and the wall time from the crash to the watcher's end.
- qos: scripts/soak.py on the save per variant (`default`; `off` sets ONI_THREAD_QOS=0, which only
  a build with the QoS work reads), with `powermetrics --samplers tasks,cpu_power` (sudo, plist)
  through the play and `ps -M` of the game's threads.
- profile: scripts/soak.py --frame-stats (frame-split.py's table, the pass-traffic counters), then
  --profile-at (sample and dotnet-trace), then with --xctrace a Metal System Trace of 15 s.

These runs use the user's own home for the players' folders (Unity's Mac player takes them from
the home, not $HOME), deleting the game's folders and user defaults there as mac-original.py does,
so they refuse to run while Steam is running or has signed in on this Mac (its cloud saves live in
the same folder): run them before the hands-on Steam part, or pass --allow-steam-data after
signing out with Steam Cloud off. Results go to OUT/report.json; captures, logs and dumps stay in
OUT on the Mac (real-mac.sh's fetch leaves saves and dumps there). Not part of the product."""

import argparse
import importlib.util
import json
import os
import shutil
import signal
import struct
import subprocess
import sys
import threading
import time

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))


def load(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


results = load('real_mac_results', os.path.join(HERE, 'results.py'))
PERFPROBE_VERSION = -2037174645  # Mono's string hash of "PerfProbe" (scripts/perf-spread.py)
STEAM_FOLDER = os.path.expanduser('~/Library/Application Support/Steam')


def mac_modules():
    """mac-original.py, soak.py and headless-smoke.py, loaded on the Mac only (they read macOS's
    folders at import)."""
    mo = load('mac_original', os.path.join(ROOT, 'scripts', 'mac-original.py'))
    return mo, mo.soak, mo.hs


# ---------------------------------------------------------------- the machine


def run_text(command, timeout=60):
    try:
        return subprocess.run(command, capture_output=True, text=True, timeout=timeout).stdout.strip()
    except (OSError, subprocess.TimeoutExpired):
        return ''


def machine():
    """What this Mac is: CPU, cores by kind, memory, macOS, displays, Xcode."""
    info = {
        'model': run_text(['sysctl', '-n', 'hw.model']),
        'cpu': run_text(['sysctl', '-n', 'machdep.cpu.brand_string']),
        'cores': run_text(['sysctl', '-n', 'hw.ncpu']),
        'p_cores': run_text(['sysctl', '-n', 'hw.perflevel0.physicalcpu']),
        'e_cores': run_text(['sysctl', '-n', 'hw.perflevel1.physicalcpu']),
        'memory_gb': round(int(run_text(['sysctl', '-n', 'hw.memsize']) or 0) / 1e9, 1),
        'macos': run_text(['sw_vers', '-productVersion']) + ' (' + run_text(['sw_vers', '-buildVersion']) + ')',
        'xcode': run_text(['xcodebuild', '-version']).replace('\n', ' ') or None,
        'xctrace': bool(run_text(['xcrun', '--find', 'xctrace'])),
    }
    try:
        displays = json.loads(run_text(['system_profiler', 'SPDisplaysDataType', '-json'], 120) or '{}')
        info['displays'] = [
            {k: d.get(k) for k in ('_name', '_spdisplays_resolution', '_spdisplays_pixels', 'spdisplays_main', 'spdisplays_virtualdevice')}
            for gpu in displays.get('SPDisplaysDataType', [])
            for d in gpu.get('spdisplays_ndrvs', [])
        ]
        info['gpu'] = [gpu.get('sppci_model') for gpu in displays.get('SPDisplaysDataType', [])]
    except ValueError:
        pass
    return info


def steam_guard(args):
    """No run while Steam is running or holds a signed-in user's data on this Mac: the players'
    folders here are the ones Steam Cloud syncs."""
    if getattr(args, 'allow_steam_data', False):
        return
    running = subprocess.run(['pgrep', '-x', 'steam_osx'], capture_output=True).returncode == 0
    users = os.path.join(STEAM_FOLDER, 'userdata')
    signed = os.path.isdir(users) and any(name.isdigit() for name in os.listdir(users))
    if running or signed:
        sys.exit('mac-runs: Steam is running or a Steam user has signed in on this Mac; these runs delete the game folders Steam Cloud '
                 'syncs. Quit Steam and sign out (Steam Cloud off), then pass --allow-steam-data.')  # fmt: skip


# ---------------------------------------------------------------- players


class Launch:
    """One launch of either player on this home, drawn on Metal with the bundle's textures, with
    its log's PERF lines stamped and its footprint sampled every second."""

    def __init__(self, args, kind, name, size, fullscreen, env=None, extra=()):
        self.kind, self.name = kind, name
        self.out = os.path.join(args.out, kind)
        os.makedirs(self.out, exist_ok=True)
        self.log = os.path.join(self.out, name + '.log')
        for path in (self.log, self.log + '.times'):
            if os.path.exists(path):
                os.remove(path)
        w, h = size
        window = ['-screen-width', str(w), '-screen-height', str(h), '-screen-fullscreen', '1' if fullscreen else '0']
        environment = dict(os.environ, E2E_DRIVER_PORT=str(args.hs.DRIVER_PORT))
        if kind == 'original':
            command = [args.mo.bundle_executable(args.app), *window, '-logFile', self.log, *extra]
        else:
            command = [
                args.player, '--game', args.app, '--renderer', 'metal', '--native-override', 'steam_api=' + args.steam,
                '--splash', 'none', '--log-paths', 'full', '--no-tweaks-menu', *window, '--log', self.log, *extra,
            ]  # fmt: skip
            environment.update(ONI_HOST_NO_DIALOG='1', ONI_MOONO_CRASH_DIALOG='off', ONI_UPDATE_RELEASES_URL='none')
            environment.pop('ONI_NO_CONTENT', None)
        environment.update(env or {})
        self.start = time.monotonic()
        self.stdout = os.path.join(self.out, name + '.stdout.txt')
        with open(self.stdout, 'w') as f:
            self.process = subprocess.Popen(command, stdout=f, stderr=subprocess.STDOUT, env=environment)
        self.footprints = []
        self.lines = []
        self.done = False
        threading.Thread(target=self._watch, daemon=True).start()

    def seconds(self):
        return time.monotonic() - self.start

    def game_pid(self):
        """Ours runs under its crash watcher: the game is the watcher's child."""
        pid = self.process.pid
        while True:
            children = run_text(['pgrep', '-P', str(pid)]).split()
            if not children:
                return pid
            pid = int(children[-1])

    def _watch(self):
        offset, last = 0, 0.0
        with open(os.path.join(self.out, self.name + '.log-times.txt'), 'w') as stamps:
            while not self.done:
                try:
                    with open(self.log, 'rb') as f:
                        f.seek(offset)
                        chunk = f.read()
                    cut = chunk.rfind(b'\n') + 1
                    offset += cut
                    for raw in chunk[:cut].splitlines():
                        text = raw.decode('utf-8', 'replace')
                        if 'PERF ' in text:
                            at = round(self.seconds(), 3)
                            self.lines.append((at, text))
                            stamps.write(f'{at} {text}\n')
                            stamps.flush()
                except OSError:
                    pass
                if time.monotonic() - last >= 1.0 and self.process.poll() is None:
                    last = time.monotonic()
                    _, footprint = self.args_memory(self.game_pid())
                    if footprint is not None:
                        self.footprints.append((round(self.seconds(), 1), footprint))
                time.sleep(0.1)

    args_memory = None  # set to soak.memory_mb by main

    def windows(self):
        return sum(1 for _, text in self.lines if results.WINDOW.search(text))

    def stop(self):
        self.done = True
        if self.process.poll() is None:
            self.process.terminate()
            try:
                self.process.wait(30)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait()
        return self.process.returncode

    def peak_footprint(self):
        return max((f for _, f in self.footprints), default=None)


def fresh_profile(args, prefs, driver=True, probe_files=None, save=None):
    """This home's game folders reset, then a profile with PREFS (kplayerprefs ints), E2eDriver
    and/or PerfProbe (with PROBE_FILES beside it), and SAVE copied in; the save's path there."""
    mo = args.mo
    mo.reset()
    root = mo.LEGACY
    mo.profile(root, prefs, args.driver if driver else None)
    placed = None
    if save:
        name = os.path.splitext(os.path.basename(save))[0]
        folder = os.path.join(root, 'cloud_save_files', args.hs.STEAM_USER, name)
        os.makedirs(folder, exist_ok=True)
        placed = os.path.join(folder, name + '.sav')
        shutil.copy(save, placed)
    if probe_files is not None:
        set_mods(args, root, driver=driver, probe_files=probe_files)
    return root, placed


def set_mods(args, root, driver, probe_files=None):
    """mods.json with E2eDriver and/or PerfProbe enabled; PerfProbe's files (PROBE_FILES) fresh."""
    mods = []
    if driver:
        mods.append({'id': 'E2eDriver', 'version': args.hs.DRIVER_VERSION})
    probe = os.path.join(root, 'mods', 'Local', 'PerfProbe')
    shutil.rmtree(probe, ignore_errors=True)
    if probe_files is not None:
        os.makedirs(probe)
        shutil.copy(os.path.join(args.probe, 'PerfProbe.dll'), probe)
        for name in ('mod.yaml', 'mod_info.yaml'):
            shutil.copy(os.path.join(ROOT, 'tools', 'PerfProbe', name), probe)
        for name, text in probe_files.items():
            with open(os.path.join(probe, name), 'w') as f:
                f.write(text)
        mods.append({'id': 'PerfProbe', 'version': PERFPROBE_VERSION})
    entries = [
        {
            'label': {'distribution_platform': 0, 'id': m['id'], 'title': m['id'], 'version': m['version']},
            'status': 1,
            'enabled': True,
            'enabledForDlc': ['', 'EXPANSION1_ID'],
            'crash_count': 0,
            'reinstall_path': None,
            'staticID': m['id'],
        }
        for m in mods
    ]
    os.makedirs(os.path.join(root, 'mods'), exist_ok=True)
    with open(os.path.join(root, 'mods', 'mods.json'), 'w') as f:
        json.dump({'version': 1, 'mod_load_in_progress': False, 'mods': entries}, f)
    return probe


def window_prefs(size, fullscreen, strings='strings: {}\n'):
    return strings + f'ints:\n  ResolutionWidth: {size[0]}\n  ResolutionHeight: {size[1]}\n  FullScreen: {1 if fullscreen else 0}\n'


def menu_seconds(args, launch, timeout=600):
    """Seconds from the launch to E2eDriver finding the main menu's buttons (or the intro video
    over them, closed as its button does)."""
    driver = args.hs.Driver(launch, time.monotonic() + timeout)
    try:
        while True:
            if driver.find(path='**/MainMenuButtons'):
                return round(launch.seconds(), 2), driver
            if driver.find(path='**/VideoScreen'):
                driver.request('setup.call', target='type:VideoScreen::Instance', method='Stop', args=[])
            if launch.seconds() > timeout:
                raise args.hs.StageFailure('no main menu in time')
            time.sleep(0.2)
    except BaseException:
        driver.close()
        raise


def report_path(args):
    return os.path.join(args.out, 'report.json')


def read_report(args, part):
    try:
        with open(report_path(args), encoding='utf-8') as f:
            report = json.load(f)
    except (OSError, ValueError):
        report = {}
    report['part'] = part
    report.setdefault('machine', machine())
    return report


def write_report(args, report):
    temp = report_path(args) + '.tmp'
    with open(temp, 'w', encoding='utf-8') as f:
        json.dump(report, f, indent=1, ensure_ascii=False)
    os.replace(temp, report_path(args))


# ---------------------------------------------------------------- parts


def perf(args):
    report = read_report(args, 'perf')
    saves = report.setdefault('saves', {})
    fullscreen = not args.windowed
    for save in args.save:
        name = os.path.splitext(os.path.basename(save))[0]
        for kind in args.players:
            got = saves.setdefault(name, {})[kind] = {'size': args.size, 'fullscreen': fullscreen}
            print(f'== perf {name} {kind}', flush=True)
            try:
                root, placed = fresh_profile(args, window_prefs(args.size, fullscreen), save=save)
                times = []
                for i in range(args.startup_launches + 1):
                    launch = Launch(args, kind, f'{name}-startup-{i}', args.size, fullscreen)
                    try:
                        seconds, driver = menu_seconds(args, launch)
                        driver.close()
                        if i:
                            times.append(seconds)
                        print(f'  {kind} start-up {"(warm-up) " if not i else ""}{seconds} s', flush=True)
                    finally:
                        launch.stop()
                got['startup'] = dict(results.startup(times), seconds=times)
                files = {
                    'window.txt': '600\n',
                    'load.txt': placed + '\n',
                    'noautosave.txt': '',
                    'novictory.txt': '',
                    'frametimes.txt': '',
                    'awake.txt': '',
                    'speed.txt': '2\n',
                }
                probe = set_mods(args, root, driver=False, probe_files=files)
                stats = args.frame_stats and kind == 'ours'
                env = dict(e.split('=', 1) for e in args.ours_env) if kind == 'ours' else {}
                if stats:
                    env['ONI_RENDER_TIMING'] = '1'
                launch = Launch(args, kind, f'{name}-perf', args.size, fullscreen, env=env,
                                extra=('--frame-stats',) if stats else ())  # fmt: skip
                try:
                    deadline = time.monotonic() + args.timeout
                    while launch.windows() < args.windows and launch.process.poll() is None and time.monotonic() < deadline:
                        time.sleep(2)
                    got['ended'] = 'windows' if launch.windows() >= args.windows else ('exited' if launch.process.poll() is not None else 'timeout')
                finally:
                    code = launch.stop()
                csv_path = os.path.join(probe, 'frametimes.csv')
                if os.path.exists(csv_path):
                    shutil.copy(csv_path, os.path.join(args.out, kind, f'{name}-frametimes.csv'))
                got['perf'] = results.perf_launch(launch.lines, results.frame_times(csv_path), args.skip)
                # What PerfProbe closed over the colony before the windows it measures.
                got['dialogs_closed'] = [text.split('PERF dialogs closed ', 1)[1] for _, text in launch.lines if 'PERF dialogs closed ' in text]
                got['exit_code'] = code
                got['peak_footprint_mb'] = launch.peak_footprint()
                if stats:
                    # The frame split of the measured launch: the GPU's time a frame among it.
                    split = subprocess.run([sys.executable, '-I', os.path.join(ROOT, 'scripts', 'frame-split.py'), '--label', f'{kind} {name}', '--json',
                                            os.path.join(args.out, kind, f'{name}-frame-split.json'), launch.log], capture_output=True, text=True)  # fmt: skip
                    got['frame_split'] = split.stdout
                    print(split.stdout, flush=True)
                print(f'  {kind} {name}: {json.dumps(got["perf"])}', flush=True)
            except (args.hs.StageFailure, OSError, ValueError, KeyError) as e:
                got['failed'] = f'{type(e).__name__}: {e}'
                print(f'  {kind} {name}: failed: {got["failed"]}', flush=True)
            write_report(args, report)
    args.mo.reset()
    print(results.summarize_perf(report))


def memory(args):
    report = read_report(args, 'memory')
    players = report.setdefault('players', {})
    save = args.save[0]
    for kind in args.players:
        print(f'== memory {kind}', flush=True)
        got = players[kind] = {'save': os.path.basename(save), 'minutes': args.minutes, 'size': args.size}
        mo, soak, hs = args.mo, args.soak, args.hs
        mo.reset()
        root, placed = fresh_profile(args, window_prefs(args.size, True), save=save)
        # Resumed by the main menu (AutoResumeSaveFile), as mac-original.py's colonies.
        with open(os.path.join(root, 'kplayerprefs.yaml'), 'w') as f:
            f.write(window_prefs(args.size, True, f'strings:\n  AutoResumeSaveFile: {hs.quote(placed)}\n') + 'floats:\n  Volume_Master: 0\n')
        launch = Launch(args, kind, 'memory', args.size, True)
        rows = []
        try:
            driver = hs.Driver(launch, time.monotonic() + args.timeout)
            soak.wait_colony(driver, time.monotonic() + args.timeout)
            got['load_s'] = round(launch.seconds())
            soak.start_playing(driver)
            started = time.monotonic()
            first_cycle = soak.state(driver, 'GameClock.Instance.GetTimeInCycles()')
            while time.monotonic() - started < args.minutes * 60:
                if launch.process.poll() is not None:
                    raise hs.StageFailure(f'the player ended (exit code {launch.process.returncode})')
                rss, footprint = soak.memory_mb(launch.game_pid())
                row = {
                    'seconds': round(time.monotonic() - started),
                    'rss_mb': rss,
                    'footprint_mb': footprint,
                    'heap_mb': soak.mb(soak.state(driver, 'type:System.GC::GetTotalMemory(false)')),
                    'cycle': soak.state(driver, 'GameClock.Instance.GetTimeInCycles()'),
                    'paused': soak.state(driver, 'SpeedControlScreen.Instance.IsPaused'),
                    'available_mb': soak.available_mb(),
                }
                rows.append(row)
                print(' '.join(f'{k}={v}' for k, v in row.items()), flush=True)
                if row['paused']:
                    soak.play(driver)
                time.sleep(15)
            values = [r['footprint_mb'] for r in rows if r['footprint_mb'] is not None]
            got['footprint_mb'] = {'start': values[0], 'end': values[-1], 'peak': max(values)} if values else None
            heap = [r['heap_mb'] for r in rows if r['heap_mb'] is not None]
            got['heap_mb'] = {'start': heap[0], 'end': heap[-1], 'peak': max(heap)} if heap else None
            if isinstance(first_cycle, (int, float)) and isinstance(rows[-1]['cycle'], (int, float)):
                got['cycles'] = round(rows[-1]['cycle'] - first_cycle, 2)
            driver.close()
        except (hs.StageFailure, OSError, ValueError, KeyError) as e:
            got['failed'] = f'{type(e).__name__}: {e}'
        finally:
            launch.stop()
        with open(os.path.join(args.out, kind, 'memory.csv'), 'w') as f:
            f.write('seconds,rss_mb,footprint_mb,heap_mb,cycle,paused,available_mb\n')
            for r in rows:
                f.write(
                    ','.join('' if r[k] is None else str(r[k]) for k in ('seconds', 'rss_mb', 'footprint_mb', 'heap_mb', 'cycle', 'paused', 'available_mb'))
                    + '\n'
                )
        write_report(args, report)
    args.mo.reset()
    print(results.summarize_memory(report))


def png_size(path):
    try:
        with open(path, 'rb') as f:
            head = f.read(24)
        if head[:8] == b'\x89PNG\r\n\x1a\n':
            return struct.unpack('>II', head[16:24])
    except OSError:
        pass
    return None


class Helper:
    """tools/MacInput: one command a line in, one JSON object a line out."""

    def __init__(self, path):
        self.process = subprocess.Popen([path], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)

    def call(self, *words):
        self.process.stdin.write(' '.join(str(w) for w in words) + '\n')
        self.process.stdin.flush()
        line = self.process.stdout.readline()
        return json.loads(line) if line else {'ok': False, 'error': 'the helper ended'}

    def close(self):
        self.process.stdin.close()
        self.process.wait(10)


SCREEN_VALUES = [
    'UnityEngine.Screen.width',
    'UnityEngine.Screen.height',
    'UnityEngine.Screen.currentResolution',
    'UnityEngine.Screen.dpi',
    'UnityEngine.Screen.fullScreen',
    'UnityEngine.Screen.fullScreenMode',
    'UnityEngine.Display.main.systemWidth',
    'UnityEngine.Display.main.systemHeight',
    'UnityEngine.Display.main.renderingWidth',
    'UnityEngine.Display.main.renderingHeight',
]


def resolutions(driver):
    """Screen.resolutions as WxH@Hz strings (the options menu's list)."""
    try:
        got = driver.request('state.get', expr='UnityEngine.Screen.resolutions', depth=2)['value']
    except Exception as e:  # noqa: BLE001 - recorded, the run goes on
        return {'error': str(e)[:200]}
    if not isinstance(got, list):
        return got
    out = []
    for r in got:
        if isinstance(r, dict):
            rate = r.get('refreshRate') or (r.get('refreshRateRatio') or {}).get('$str')
            out.append(f"{r.get('width')}x{r.get('height')}@{rate}")
        else:
            out.append(r)
    return out


def pointer_mapping(args, helper, driver, launch, window):
    """The pointer put at two points of the window's content (from its bottom left, in points),
    and Input.mousePosition read at each: how the game maps the window's points to its pixels."""
    helper.call('activate', launch.game_pid())
    time.sleep(1)
    got = []
    x0, bottom = window['x'], window['y'] + window['h']
    for fx, up in ((0.25, 40), (0.75, 120)):
        at = (round(x0 + window['w'] * fx), round(bottom - up))
        helper.call('move', *at)
        time.sleep(0.3)
        helper.call('move', *at)
        driver.frames(10)
        got.append({'points_from_bottom_left': [round(window['w'] * fx), up], 'mousePosition': args.mo.value(driver, 'UnityEngine.Input.mousePosition')})
    return got


def window_capture(window, path):
    """The window as the screen shows it (Metal's HUD included), in the screen's pixels."""
    result = subprocess.run(['screencapture', '-x', '-o', f'-l{window["id"]}', path], capture_output=True, text=True, timeout=60)
    if result.returncode != 0 or not os.path.exists(path):
        return {'error': (result.stderr or f'exit {result.returncode}').strip()[:200]}
    return {'pixels': png_size(path), 'path': os.path.basename(path)}


def retina(args):
    report = read_report(args, 'retina')
    helper = Helper(args.helper)
    try:
        report['screens'] = helper.call('screens')
        report['modes'] = helper.call('modes').get('current')
        runs = report.setdefault('runs', {})
        for kind in args.players:
            for mode in args.modes:
                label, _, size = mode.partition(':')
                w, h = (int(x) for x in size.split('x'))
                fullscreen = label == 'fullscreen'
                key = f'{kind} {label} {w}x{h}'
                print(f'== retina {key}', flush=True)
                fresh_profile(args, window_prefs((w, h), fullscreen))
                name = f'retina-{label}-{w}x{h}'
                # Metal's HUD shows the layer's drawable size, read from the window's capture.
                launch = Launch(args, kind, name, (w, h), fullscreen, env={'MTL_HUD_ENABLED': '1'})
                got = runs[key] = {}
                try:
                    _, driver = menu_seconds(args, launch)
                    driver.frames(60)
                    got['values'] = {e.removeprefix('UnityEngine.'): args.mo.value(driver, e) for e in SCREEN_VALUES}
                    got['resolutions'] = resolutions(driver)
                    shot = driver.request('screen.capture', name=name)
                    got['capture_pixels'] = png_size(shot['path'])
                    shutil.copy(shot['path'], os.path.join(launch.out, f'{name}.png'))
                    windows = helper.call('windows', launch.game_pid()).get('windows') or []
                    window = got['window_points'] = max(windows, key=lambda w_: w_.get('w', 0) * w_.get('h', 0)) if windows else None
                    if window:
                        got['pointer'] = pointer_mapping(args, helper, driver, launch, window)
                        got['window_capture'] = window_capture(window, os.path.join(launch.out, f'{name}-window.png'))
                    driver.close()
                except (args.hs.StageFailure, OSError, ValueError, KeyError) as e:
                    got['failed'] = f'{type(e).__name__}: {e}'
                finally:
                    launch.stop()
                print(f'  {json.dumps(got)}', flush=True)
                write_report(args, report)
    finally:
        helper.close()
    args.mo.reset()


KEY_F, KEY_TAB = 3, 48
FLAG_CTRL, FLAG_CMD = 0x40000, 0x100000


def window_state(args, helper, driver, launch, label, out):
    """What one fullscreen step leaves: the game's view, AppKit's from inside, the window server's,
    Accessibility's, the system's menu bar and Dock, the front application, the frame rate and a
    capture of the screen (Metal's HUD shows Game Mode)."""
    pid = launch.game_pid()
    got = {'at': time.strftime('%H:%M:%S'), 'label': label}
    got['values'] = {e.removeprefix('UnityEngine.'): args.mo.value(driver, e) for e in SCREEN_VALUES[:6]}
    try:
        got['appkit'] = driver.request('mac.window')
    except Exception as e:  # noqa: BLE001 - recorded, the run goes on
        got['appkit'] = {'error': str(e)[:200]}
    got['windows'] = helper.call('windows', pid).get('windows')
    got['ax'] = helper.call('ax', pid).get('windows')
    got['chrome'] = helper.call('chrome').get('windows')
    got['front'] = helper.call('front')
    if got['values'].get('Screen.fullScreen') is True and got['front'].get('pid') == pid:
        # The pointer at the top of the screen: the menu bar comes down unless it is hidden for
        # good (presentation option HideMenuBar). Then back in the corner.
        frame = (helper.call('screens').get('screens') or [{}])[0].get('frame') or {'x': 0, 'y': 0, 'w': 1920, 'h': 1080}
        helper.call('move', round(frame['x'] + frame['w'] / 2), round(frame['y']))
        time.sleep(2)
        got['chrome_pointer_at_top'] = helper.call('chrome').get('windows')
        helper.call('move', round(frame['x'] + frame['w'] - 1), round(frame['y'] + frame['h'] - 1))
        time.sleep(1)
    a = (time.monotonic(), args.mo.value(driver, 'UnityEngine.Time.frameCount'))
    time.sleep(5)
    b = (time.monotonic(), args.mo.value(driver, 'UnityEngine.Time.frameCount'))
    if all(isinstance(x[1], int) for x in (a, b)):
        got['fps'] = round((b[1] - a[1]) / (b[0] - a[0]), 1)
    shot = os.path.join(out, f'fullscreen-{label}.png')
    # Banners left on screen would cover the HUD's corner (on-mac.sh quiet does the same).
    run_text(['killall', 'NotificationCenter'])
    time.sleep(1)
    result = subprocess.run(['screencapture', '-x', '-D', '1', shot], capture_output=True, text=True, timeout=60)
    got['capture'] = os.path.basename(shot) if result.returncode == 0 else (result.stderr or '').strip()[:200]
    print(f'  {label}: {json.dumps({k: got.get(k) for k in ("values", "windows", "fps")})}', flush=True)
    return got


def fullscreen(args):
    report = read_report(args, 'fullscreen')
    helper = Helper(args.helper)
    log = open(os.path.join(args.out, 'gamepolicy.log'), 'w')
    stream = subprocess.Popen(
        ['log', 'stream', '--style', 'compact', '--level', 'debug', '--predicate', 'process == "gamepolicyd" OR process == "GamePolicyAgent"'],
        stdout=log, stderr=subprocess.STDOUT,
    )  # fmt: skip
    w, h = args.size
    try:
        report['screens'] = helper.call('screens')
        for kind in args.players:
            got = report.setdefault('players', {})[kind] = {}
            for start in ('windowed', 'fullscreen'):
                print(f'== fullscreen {kind}, started {start}', flush=True)
                steps = got[f'started-{start}'] = []
                size = (w, h) if start == 'fullscreen' else (1280, 720)
                fresh_profile(args, window_prefs(size, start == 'fullscreen'))
                launch = Launch(args, kind, f'fullscreen-{start}', size, start == 'fullscreen', env={'MTL_HUD_ENABLED': '1'})
                try:
                    _, driver = menu_seconds(args, launch)
                    helper.call('activate', launch.game_pid())
                    time.sleep(3)

                    def step(label, settle=4.0, launch=launch, driver=driver, steps=steps, kind=kind):
                        time.sleep(settle)
                        steps.append(window_state(args, helper, driver, launch, f'{kind}-{label}', launch.out))
                        write_report(args, report)

                    def mode(name, size=(w, h), driver=driver):
                        driver.request('setup.call', type='UnityEngine.Screen', method='SetResolution', args=[size[0], size[1], name])

                    def keys(vk, flags):
                        helper.call('key', vk, 1, flags)
                        helper.call('key', vk, 0, flags)

                    step(f'{start}-start', settle=0)
                    if start == 'fullscreen':
                        # Away and back while full screen, then the green button out of it.
                        run_text(['osascript', '-e', 'tell application "Finder" to activate'])
                        step('fullscreen-away')
                        helper.call('activate', launch.game_pid())
                        step('fullscreen-back')
                        driver.close()
                        continue
                    for name in ('FullScreenWindow', 'MaximizedWindow', 'ExclusiveFullScreen'):
                        mode(name)
                        step(name)
                        if name == 'FullScreenWindow':
                            run_text(['osascript', '-e', 'tell application "Finder" to activate'])
                            step('FullScreenWindow-away')
                            helper.call('activate', launch.game_pid())
                            step('FullScreenWindow-back')
                        mode('Windowed', (1280, 720))
                        step(f'{name}-then-Windowed')
                    helper.call('activate', launch.game_pid())
                    got.setdefault('press', []).append(helper.call('press', launch.game_pid(), 'fullscreen'))
                    step('green-button')
                    got['press'].append(helper.call('press', launch.game_pid(), 'fullscreen'))
                    step('green-button-again')
                    keys(KEY_F, FLAG_CMD | FLAG_CTRL)
                    step('cmd-ctrl-f')
                    keys(KEY_F, FLAG_CMD | FLAG_CTRL)
                    step('cmd-ctrl-f-again')
                    # The original's Window > Fullscreen item.
                    keys(KEY_F, FLAG_CMD)
                    step('cmd-f')
                    keys(KEY_F, FLAG_CMD)
                    step('cmd-f-again')
                    driver.close()
                except (args.hs.StageFailure, OSError, ValueError, KeyError) as e:
                    got[f'failed-{start}'] = f'{type(e).__name__}: {e}'
                    print(f'  failed: {got[f"failed-{start}"]}', flush=True)
                finally:
                    launch.stop()
                write_report(args, report)
    finally:
        stream.terminate()
        log.close()
        helper.close()
    args.mo.reset()


def saved_position():
    """The Screenmanager prefs the players save in the user defaults (Unity's Mac PlayerPrefs)."""
    text = run_text(['defaults', 'read', 'unity.Klei.Oxygen Not Included'])
    return {
        line.split('=')[0].strip().strip('"'): line.split('=', 1)[1].strip().rstrip(';')
        for line in text.splitlines()
        if 'Screenmanager' in line and '=' in line
    }


def placement(args):
    report = read_report(args, 'placement')
    helper = Helper(args.helper)
    try:
        for kind in args.players:
            got = report.setdefault('players', {})[kind] = []

            def opened(label, size, fresh, move=None, kind=kind, got=got):
                print(f'== placement {kind} {label}', flush=True)
                if fresh:
                    fresh_profile(args, window_prefs(size, False))
                launch = Launch(args, kind, f'placement-{label}', size, False)
                step = {'label': label, 'size': size}
                try:
                    _, driver = menu_seconds(args, launch)
                    driver.frames(30)
                    windows = helper.call('windows', launch.game_pid()).get('windows') or []
                    step['window'] = max(windows, key=lambda w: w['w'] * w['h']) if windows else None
                    step['screens'] = helper.call('screens').get('screens')
                    if move:
                        step['moved'] = helper.call('place', launch.game_pid(), *move)
                        time.sleep(1)
                        windows = helper.call('windows', launch.game_pid()).get('windows') or []
                        step['window_moved'] = max(windows, key=lambda w: w['w'] * w['h']) if windows else None
                    try:
                        driver.request('setup.call', type='UnityEngine.Application', method='Quit', args=[])
                    except Exception as e:  # noqa: BLE001 - the game may close the connection as it quits
                        step['quit'] = str(e)[:100]
                    driver.close()
                    launch.process.wait(60)
                except (args.hs.StageFailure, OSError, ValueError, KeyError, subprocess.TimeoutExpired) as e:
                    step['failed'] = f'{type(e).__name__}: {e}'
                finally:
                    launch.stop()
                time.sleep(2)
                step['saved'] = saved_position()
                print(f'  {json.dumps(step)}', flush=True)
                got.append(step)
                write_report(args, report)

            opened('960x540', (960, 540), fresh=True)
            opened('1600x900', (1600, 900), fresh=True)
            opened('1280x720', (1280, 720), fresh=True)
            opened('960x540-moved', (960, 540), fresh=True, move=(200, 300))
            opened('960x540-again', (960, 540), fresh=False)
            opened('1280x720-after-move', (1280, 720), fresh=False)
    finally:
        helper.close()
    args.mo.reset()


def appnap(args):
    report = read_report(args, 'appnap')
    helper = Helper(args.helper)
    try:
        for kind in args.players:
            print(f'== appnap {kind}', flush=True)
            got = report.setdefault('players', {})[kind] = {}
            fresh_profile(args, window_prefs((960, 540), False))
            launch = Launch(args, kind, 'appnap', (960, 540), False)
            try:
                _, driver = menu_seconds(args, launch)

                def span(seconds, driver=driver):
                    a = (time.monotonic(), args.mo.value(driver, 'UnityEngine.Time.frameCount'))
                    time.sleep(seconds)
                    b = (time.monotonic(), args.mo.value(driver, 'UnityEngine.Time.frameCount'))
                    return round((b[1] - a[1]) / (b[0] - a[0]), 1) if all(isinstance(x[1], int) for x in (a, b)) else None

                got['visible_fps'] = span(10)
                helper.call('cover')
                time.sleep(3)
                got['covered_fps'] = [span(10) for _ in range(max(1, int(args.covered // 10)))]
                got['assertions_covered'] = [
                    line.strip()
                    for line in run_text(['pmset', '-g', 'assertions']).splitlines()
                    if str(launch.game_pid()) in line or 'OniMoono' in line or 'Oxygen' in line
                ]
                helper.call('uncover')
                time.sleep(3)
                got['uncovered_fps'] = span(10)
                driver.close()
            except (args.hs.StageFailure, OSError, ValueError, KeyError) as e:
                got['failed'] = f'{type(e).__name__}: {e}'
            finally:
                helper.call('uncover')
                launch.stop()
            print(f'  {json.dumps(got)}', flush=True)
            write_report(args, report)
    finally:
        helper.close()
    args.mo.reset()


def dumps(args):
    """Ours only, in a run home of its own (the crash leaves our home's folders as they were)."""
    report = read_report(args, 'dumps')
    hs, soak = args.hs, args.soak
    save = args.save[0]
    got = report.setdefault('runs', {})[args.label] = {'save': os.path.basename(save)}
    home = os.path.join(args.out, f'dumps-{args.label}-home')
    name = os.path.splitext(os.path.basename(save))[0]
    folder = os.path.join(hs.profile(home), 'cloud_save_files', hs.STEAM_USER, name)
    target = os.path.join(folder, name + '.sav')
    hs.prepare(home, window_prefs((1920, 1080), True, f'strings:\n  AutoResumeSaveFile: {hs.quote(target)}\n'), driver=args.driver)
    os.makedirs(folder)
    shutil.copy(save, target)
    logdir = os.path.join(args.out, f'dumps-{args.label}')
    os.makedirs(logdir, exist_ok=True)
    log = os.path.join(logdir, 'Player.log')
    env = dict(os.environ, ONI_HOST_NO_DIALOG='1', ONI_MOONO_CRASH_DIALOG='off', ONI_UPDATE_RELEASES_URL='none', ONI_MOONO_CRASH_DEBUG='1',
               E2E_DRIVER_PORT=str(hs.DRIVER_PORT))  # fmt: skip
    command = [args.player, '--game', args.app, '--run-home', home, '--renderer', 'metal', '--native-override', 'steam_api=' + args.steam,
               '--splash', 'none', '--log-paths', 'full', '--no-tweaks-menu', '--crash-dumps', 'on', '--log', log,
               '-screen-width', '1920', '-screen-height', '1080', '-screen-fullscreen', '1']  # fmt: skip
    stdout = os.path.join(logdir, 'stdout.txt')
    with open(stdout, 'w') as out:
        process = subprocess.Popen(command, stdout=out, stderr=subprocess.STDOUT, env=env)

    class P:
        pass

    player = P()
    player.process = process
    try:
        driver = hs.Driver(player, time.monotonic() + args.timeout)
        soak.wait_colony(driver, time.monotonic() + args.timeout)
        soak.play(driver)
        time.sleep(30)
        game = soak.game_pid(process.pid)
        got['footprint_before_mb'] = soak.memory_mb(game)[1]
        crashed_at = time.monotonic()
        try:
            driver.sock.settimeout(15)
            driver.request('setup.call', target='type:OniMoono.Host.NativeCrashes', method='Test', args=['main'])
            got['crash'] = 'NativeCrashTest.Test answered (no crash)'
        except (hs.StageFailure, OSError, ValueError) as e:
            got['crash'] = f'through E2eDriver ({type(e).__name__})'
        time.sleep(5)
        if process.poll() is None and run_text(['ps', '-o', 'pid=', '-p', str(game)]):
            got['crash'] = 'SIGSEGV from outside'
            crashed_at = time.monotonic()
            os.kill(game, signal.SIGSEGV)
        process.wait(900)
        got['crash_to_exit_s'] = round(time.monotonic() - crashed_at, 1)
        got['exit_code'] = process.returncode
    except (hs.StageFailure, OSError, ValueError, KeyError, subprocess.TimeoutExpired) as e:
        got['failed'] = f'{type(e).__name__}: {e}'
        if process.poll() is None:
            process.kill()
    lines = []
    for path in (log, stdout):
        try:
            with open(path, encoding='utf-8', errors='replace') as f:
                lines += [line for line in f if 'crash' in line or 'dump' in line]
        except OSError:
            pass
    got.update(results.dump_record(lines))
    dump = os.path.join(logdir, got['dump']) if got.get('dump') else None
    if dump and os.path.exists(dump):
        st = os.stat(dump)
        got['dump_mb'] = round(st.st_size / 1e6, 1)
        birth = getattr(st, 'st_birthtime', None)
        got['dump_written_s'] = round(st.st_mtime - birth, 1) if birth else None
    got['devtools_security'] = run_text(['DevToolsSecurity', '-status'])
    print(json.dumps(got, indent=1), flush=True)
    write_report(args, report)


def soak_command(args, out, minutes, extra=()):
    return [
        sys.executable, '-I', '-u', os.path.join(ROOT, 'scripts', 'soak.py'), '--player', args.player, '--game', args.app, '--steam', args.steam,
        '--driver', args.driver, '--save', args.save[0], '--out', out, '--renderer', 'metal', '--minutes', str(minutes),
        '--content', '--size', f'{args.size[0]}x{args.size[1]}', '--fullscreen', *extra,
    ]  # fmt: skip


def game_under(home):
    """The deepest process whose command line names HOME: our game under its watcher."""
    found = []
    for line in run_text(['ps', '-axo', 'pid=,ppid=,command=']).splitlines():
        parts = line.split(None, 2)
        if len(parts) == 3 and home in parts[2] and 'soak.py' not in parts[2]:
            found.append((int(parts[0]), int(parts[1])))
    pids = {p for p, _ in found}
    leaves = [p for p, parent in found if not any(q == p for _, q in found)]
    return (leaves or sorted(pids) or [None])[-1]


def soak_with(args, out, minutes, env, during=None, extra=()):
    """soak.py in the background; DURING(pid) once it prints its first sample (the colony playing)."""
    os.makedirs(out, exist_ok=True)
    with open(os.path.join(out, 'soak.stdout.txt'), 'w') as log:
        process = subprocess.Popen(
            soak_command(args, out, minutes, extra), stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, env=dict(os.environ, **env)
        )
        fired = False
        for line in process.stdout:
            log.write(line)
            log.flush()
            if not fired and line.startswith('seconds=') and during:
                fired = True
                pid = game_under(os.path.join(out, 'soak-home'))
                threading.Thread(target=during, args=(pid,), daemon=True).start()
        process.wait()
    try:
        with open(os.path.join(out, 'soak.json'), encoding='utf-8') as f:
            return json.load(f)
    except (OSError, ValueError):
        return {'failed': f'soak.py exit code {process.returncode}'}


def qos(args):
    report = read_report(args, 'qos')
    source = os.path.join(ROOT, 'src')
    switch = subprocess.run(['grep', '-rqs', 'ONI_THREAD_QOS', source]).returncode == 0
    report['qos_in_build'] = switch
    variants = args.variants if switch else ['default']
    if not switch:
        print('qos: this build has no ONI_THREAD_QOS (the QoS work has not landed): recording the default only', flush=True)
    for variant in variants:
        out = os.path.join(args.out, f'qos-{variant}')
        env = {'ONI_THREAD_QOS': '0'} if variant == 'off' else {}
        got = report.setdefault('variants', {})[variant] = {}

        def during(pid, out=out, got=got):
            time.sleep(30)
            got['game_pid'] = pid
            with open(os.path.join(out, 'threads.txt'), 'w') as f:
                f.write(run_text(['ps', '-M', '-p', str(pid)]))
            samples = max(10, int(args.minutes * 60 - 90) // 2)
            path = os.path.join(out, 'powermetrics.plist')
            command = ['sudo', '-n', 'powermetrics', '--samplers', 'tasks,cpu_power', '--show-process-qos', '--show-process-energy',
                       '-i', '2000', '-n', str(samples), '-f', 'plist', '-o', path]  # fmt: skip
            result = subprocess.run(command, capture_output=True, text=True)
            if result.returncode:
                # An older powermetrics without the QoS columns.
                command.remove('--show-process-qos')
                result = subprocess.run(command, capture_output=True, text=True)
            got['powermetrics_exit'] = result.returncode
            got['powermetrics_error'] = result.stderr[-300:]

        summary = soak_with(args, out, args.minutes, env, during, extra=('--frame-stats',))
        got['soak'] = {k: summary.get(k) for k in ('ok', 'detail', 'frames', 'played_seconds', 'cycles', 'footprint_mb', 'stalls_over_ms')}
        frame_stats = os.path.join(out, 'frame-stats.txt')
        if os.path.exists(frame_stats):
            split = subprocess.run([sys.executable, '-I', os.path.join(ROOT, 'scripts', 'frame-split.py'), '--label', variant, '--json',
                                    os.path.join(out, 'frame-split.json'), frame_stats], capture_output=True, text=True)  # fmt: skip
            got['frame_split'] = split.stdout
        try:
            with open(os.path.join(out, 'powermetrics.plist'), 'rb') as f:
                samples = results.powermetrics_samples(f.read())
            got['powermetrics'] = results.powermetrics_summary(samples, pids=(got.get('game_pid'),), names=('OniMoono',))
        except OSError:
            got['powermetrics'] = None
        write_report(args, report)
        print(json.dumps(got.get('powermetrics'), indent=1)[:4000], flush=True)


def profile(args):
    report = read_report(args, 'profile')
    stats = os.path.join(args.out, 'stats')
    report['stats'] = {
        k: v
        for k, v in soak_with(args, stats, args.minutes, {}, extra=('--frame-stats',)).items()
        if k in ('ok', 'detail', 'frames', 'played_seconds', 'cycles')
    }
    frame_stats = os.path.join(stats, 'frame-stats.txt')
    if os.path.exists(frame_stats):
        split = subprocess.run([sys.executable, '-I', os.path.join(ROOT, 'scripts', 'frame-split.py'), '--label', 'metal (real Mac)', '--json',
                                os.path.join(stats, 'frame-split.json'), frame_stats], capture_output=True, text=True)  # fmt: skip
        report['frame_split'] = split.stdout
        print(split.stdout, flush=True)
        with open(frame_stats, encoding='utf-8', errors='replace') as f:
            report['pass_traffic'] = results.pass_traffic(f.readlines())
    if not args.no_sampled:
        extra = ['--profile-at', '120', '--sample-seconds', '30', '--trace-seconds', '45']
        if args.trace_tool:
            extra += ['--trace-tool', args.trace_tool]
        sampled = soak_with(args, os.path.join(args.out, 'sampled'), max(args.minutes, 4), {'DOTNET_ROLL_FORWARD': 'Major'}, extra=extra)
        report['sampled'] = sampled.get('profile')
    if args.xctrace:
        if not run_text(['xcrun', '--find', 'xctrace']):
            report['xctrace'] = 'skipped: no Xcode (xctrace ships with the full Xcode, about 10 GB; an hour to download and install)'
        else:
            out = os.path.join(args.out, 'xctrace')
            got = report['xctrace'] = {}

            def during(pid):
                time.sleep(60)
                trace = os.path.join(out, 'metal-system.trace')
                result = subprocess.run(['xcrun', 'xctrace', 'record', '--template', 'Metal System Trace', '--attach', str(pid), '--time-limit', '15s',
                                         '--output', trace], capture_output=True, text=True)  # fmt: skip
                got.update(exit_code=result.returncode, output=(result.stdout + result.stderr)[-600:], trace=os.path.exists(trace))

            # Encoders labeled with their pass's index and target, and every 600th frame's passes
            # logged (MetalPassLog), so the trace's GPU time per encoder names its pass.
            soak_with(args, out, 4, {'ONI_METAL_PASS_LOG': '1'}, during, extra=('--frame-stats',))
            if args.xctrace_original:
                report['xctrace_original'] = xctrace_original(args)
    write_report(args, report)


def xctrace_original(args):
    """Klei's player on the same colony (as memory's launch), a Metal System Trace of 15 s a minute
    into play: the GPU's time per pass of Unity's own Metal renderer, to set against ours."""
    mo, soak, hs = args.mo, args.soak, args.hs
    got = {}
    mo.reset()
    root, placed = fresh_profile(args, window_prefs(args.size, True), save=args.save[0])
    with open(os.path.join(root, 'kplayerprefs.yaml'), 'w') as f:
        f.write(window_prefs(args.size, True, f'strings:\n  AutoResumeSaveFile: {hs.quote(placed)}\n') + 'floats:\n  Volume_Master: 0\n')
    launch = Launch(args, 'original', 'xctrace', args.size, True)
    trace = os.path.join(args.out, 'original', 'metal-system.trace')
    try:
        driver = hs.Driver(launch, time.monotonic() + args.timeout)
        soak.wait_colony(driver, time.monotonic() + args.timeout)
        soak.start_playing(driver)
        time.sleep(60)
        if soak.state(driver, 'SpeedControlScreen.Instance.IsPaused'):
            soak.play(driver)
        result = subprocess.run(['xcrun', 'xctrace', 'record', '--template', 'Metal System Trace', '--attach', str(launch.game_pid()), '--time-limit', '15s',
                                 '--output', trace], capture_output=True, text=True)  # fmt: skip
        got.update(exit_code=result.returncode, output=(result.stdout + result.stderr)[-600:], trace=os.path.exists(trace))
        driver.close()
    except (hs.StageFailure, OSError, ValueError, KeyError) as e:
        got['failed'] = f'{type(e).__name__}: {e}'
    finally:
        launch.stop()
        mo.reset()
    return got


# ---------------------------------------------------------------- main


def size(text):
    w, _, h = text.partition('x')
    return int(w), int(h)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('part', choices=['machine', 'perf', 'memory', 'retina', 'fullscreen', 'placement', 'appnap', 'dumps', 'qos', 'profile'])
    parser.add_argument('--out', required=True)
    parser.add_argument('--app')
    parser.add_argument('--steam')
    parser.add_argument('--player')
    parser.add_argument('--driver')
    parser.add_argument('--probe')
    parser.add_argument('--helper')
    parser.add_argument('--save', action='append', default=[])
    parser.add_argument('--players', default='ours,original')
    parser.add_argument('--size', type=size, default=(1920, 1080))
    parser.add_argument('--windowed', action='store_true')
    parser.add_argument('--windows', type=int, default=12)
    parser.add_argument('--skip', type=int, default=3)
    parser.add_argument('--startup-launches', type=int, default=3)
    parser.add_argument('--minutes', type=float, default=20)
    parser.add_argument('--modes', default='windowed:960x540,windowed:1600x900,fullscreen:1920x1080')
    parser.add_argument('--covered', type=float, default=120)
    parser.add_argument('--label', default='run')
    parser.add_argument('--variants', default='default,off')
    parser.add_argument('--trace-tool')
    parser.add_argument('--xctrace', action='store_true')
    parser.add_argument('--ours-env', action='append', default=[], metavar='NAME=VALUE', help='perf: an environment variable for ours\' launches')
    parser.add_argument('--frame-stats', action='store_true', help='perf: ours with frame stats (ONI_RENDER_TIMING), its frame split in the report')
    parser.add_argument('--xctrace-original', action='store_true', help='profile: also a Metal System Trace of Klei\'s player on the colony')
    parser.add_argument('--no-sampled', action='store_true', help='profile: no sample and dotnet-trace launch')
    parser.add_argument('--timeout', type=int, default=1800, help='seconds a launch may take to its menu or colony, or its windows')
    parser.add_argument('--allow-steam-data', action='store_true')
    args = parser.parse_args()
    if sys.platform != 'darwin':
        sys.exit('mac-runs: macOS only')
    args.out = os.path.abspath(args.out)
    os.makedirs(args.out, exist_ok=True)
    if args.part == 'machine':
        print(json.dumps(machine(), indent=1))
        return
    for name in ('app', 'steam', 'player', 'driver', 'probe', 'helper'):
        if getattr(args, name):
            setattr(args, name, os.path.abspath(getattr(args, name)))
    args.save = [os.path.abspath(s) for s in args.save]
    args.players = [p for p in args.players.split(',') if p]
    args.modes = [m for m in args.modes.split(',') if m]
    args.variants = [v for v in args.variants.split(',') if v]
    if args.part in ('perf', 'memory', 'dumps', 'qos', 'profile') and not args.save:
        sys.exit(f'mac-runs: {args.part} needs --save')
    if args.part not in ('dumps', 'qos', 'profile') or args.xctrace_original:
        steam_guard(args)
    args.mo, args.soak, args.hs = mac_modules()
    Launch.args_memory = staticmethod(args.soak.memory_mb)
    {
        'perf': perf,
        'memory': memory,
        'retina': retina,
        'fullscreen': fullscreen,
        'placement': placement,
        'appnap': appnap,
        'dumps': dumps,
        'qos': qos,
        'profile': profile,
    }[args.part](args)


if __name__ == '__main__':
    main()
