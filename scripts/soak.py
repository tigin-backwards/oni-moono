#!/usr/bin/env python3
"""A soak run of the player, drawn: a colony resumed and left playing at speed 3 for a while,
with its memory, GC pauses and stalls sampled, for the macOS workflows (docs/PLAN.md M11 and
M12) and any machine without the e2e harness. scripts/headless-smoke.py's run homes, E2eDriver
protocol and signature checks.

  soak.py --player EXE --game DIR --steam LIB --driver DIR --save SAVE --out DIR [--renderer NAME] [--minutes 20]
          [--segments N --save-load]
          [--frame-stats] [--profile-at SECONDS [--sample-seconds N] [--trace-seconds N --trace-tool PATH]]
  soak.py wait --out DIR --segment K [--timeout S]

SAVE is the profile's only colony, resumed by the main menu (KPlayerPrefs' AutoResumeSaveFile).
Once it has loaded, the game runs at speed 3 (unpaused again if anything pauses it) with the
users' default game tweaks, at 960x540 (the macOS runner's display is 1024x768; --size and
--fullscreen for another window, --content to draw the game's textures, as a real Mac can). Every
--every seconds of real time a sample: the process's resident memory (ps) and, on macOS, its
footprint (resident plus compressed: macOS compresses a large idle heap), the managed heap
(GC.GetTotalMemory, GC.GetGCMemoryInfo's heap size and committed bytes), the collections of each
generation and the runtime's total GC pause (GC.GetTotalPauseDuration), the most one frame was
paused for collections since the start (E2eDriver gc.watch), the frame count and the game's
cycle. At the end, every frame over --stall-ms (1000) since the colony started playing (E2eDriver
stopwatch, each with the driver's own work in it), and the game's saves' count and time
(autosaves, at each new cycle, make some of them).

The long soak (M12 item 8) plays --segments segments of --minutes each. With --save-load, each
segment ends as a player's session would go on: the colony saved as a new file in its folder
(SaveLoader.Save, as the pause menu's Save As does), timed until the file is whole on disk, then
that file loaded as the Load screen loads it (E2eDriver game.load), timed until the new
colony answers; --settle seconds of play later a baseline sample, and once more after a full
blocking collection (GC.GetTotalMemory(true)) for the managed heap's live size. The leak
verdict compares those baselines: the footprint and the live heap after each load against the
first load's. After each segment DIR/segment-K.json holds the summary so far, so a workflow can
upload it while the run goes on (`soak.py wait` waits for it, or for the run's end); a
runner lost later keeps what was uploaded. While the machine's available memory (vm_stat) is
under --memory-floor MB the player is stopped and the run fails with that reason, as a VM that
runs out of memory loses its runner with no log.

A frame profile (docs/research/macos-metal.md §15) adds:
- --frame-stats: the player's `--frame-stats` with ONI_RENDER_TIMING=1; the log's frame stats
  lines (phases, counts, waits and the timed systems' names, no game data) go to
  DIR/frame-stats.txt.
- --profile-at SECONDS: that long into the play, a CPU profile of the player: macOS's `sample`
  for --sample-seconds (DIR/sample.txt, native stacks of every thread), then dotnet-trace
  (--trace-tool) for --trace-seconds with the runtime's sample profiler (DIR/trace.nettrace).
  The soak's samples pause meanwhile.

Writes DIR/soak.csv (the samples) and DIR/soak.json (the summary); prints the summary only (CI
logs are public, the game's data is not). Fails when the player dies, the game does not advance,
or its log has an exception or error signature outside the build's budget
(ci/game-tests/budget/BUILD.txt). Not part of the product."""

import argparse
import csv
import importlib.util
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import threading
import time
import zlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SAVE = 'SaveLoader:Save(System.String,System.Boolean,System.Boolean)'
# Ours with background-save writes this line, then the save's path, once the file is whole.
BACKGROUND_SAVE_WRITTEN = '[engine] background save written: '
FIELDS = (
    'seconds',
    'segment',
    'rss_mb',
    'footprint_mb',
    'heap_mb',
    'gc_heap_mb',
    'gc_committed_mb',
    'gen0',
    'gen1',
    'gen2',
    'gc_pause_ms',
    'most_in_frame_ms',
    'frame',
    'cycle',
    'paused',
    'available_mb',
    'late_drawables',
    'drawable_wait_max_ms',
    'note',
)
# The Metal device's drawable counters (MetalWindow.cs), since the start; None on other renderers.
OCCLUSION = 'type:OniMoono.Desktop.Metal.MetalOcclusion::'


def headless_smoke():
    spec = importlib.util.spec_from_file_location('headless_smoke', os.path.join(ROOT, 'scripts', 'headless-smoke.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


hs = headless_smoke()


class Player(hs.Player):
    """headless-smoke's player, drawn, with a window on the renderer asked for, at real time."""

    def __init__(self, args, home):
        self.log = os.path.join(args.out, 'soak.log')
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
            '--no-focus',
            '-screen-width',
            str(args.size[0]),
            '-screen-height',
            str(args.size[1]),
            '-screen-fullscreen',
            '1' if args.fullscreen else '0',
        ]
        if args.frame_stats:
            command.append('--frame-stats')
        env = dict(
            os.environ,
            ONI_NO_CONTENT='0' if args.content else '1',
            ONI_HOST_NO_DIALOG='1',
            ONI_MOONO_CRASH_DIALOG='off',
            ONI_UPDATE_RELEASES_URL='none',
            E2E_DRIVER_PORT=str(hs.DRIVER_PORT),
        )
        if args.frame_stats:
            env['ONI_RENDER_TIMING'] = '1'
        self.start = time.monotonic()
        self.killed = None
        self.stdout = os.path.join(args.out, 'soak.stdout.txt')
        with open(self.stdout, 'w') as out:
            self.process = subprocess.Popen(command, stdout=out, stderr=subprocess.STDOUT, env=env)

    def watch(self, floor_mb, ceiling_mb):
        """Stops the player while the machine has less than FLOOR_MB available (a VM out of
        memory loses its runner, and every log with it), or once its log or stdout passes
        CEILING_MB (a player logging an exception every frame fills the runner's disk)."""
        while self.process.poll() is None:
            free = available_mb()
            logs = sum(os.path.getsize(p) for p in (self.log, self.stdout) if os.path.exists(p)) / 1e6
            reason = None
            if free is not None and free < floor_mb:
                reason = f'{free:.0f} MB available, under the floor of {floor_mb:.0f} MB'
            elif logs > ceiling_mb:
                reason = f'its log and stdout at {logs:.0f} MB'
            if reason and self.killed is None:
                self.killed = f'stopped at {self.seconds():.0f} s: {reason}'
                print(f'soak: {self.killed}', flush=True)
                self.process.kill()
            time.sleep(0.5)


def memory_mb(pid):
    """(resident, footprint) in MB. The footprint is macOS's phys_footprint (proc_pid_rusage),
    what Activity Monitor shows as Memory: the resident pages plus those the memory compressor
    holds, which resident memory leaves out. Elsewhere the footprint is the resident size."""
    out = subprocess.run(['ps', '-o', 'rss=', '-p', str(pid)], capture_output=True, text=True).stdout.strip()
    rss = round(int(out) / 1024, 1) if out.isdigit() else None
    if sys.platform != 'darwin':
        return rss, rss
    import ctypes

    info = (ctypes.c_uint64 * 32)()  # rusage_info_v2: uuid (2 words), then 64-bit fields
    libc = ctypes.CDLL('/usr/lib/libSystem.B.dylib')
    if libc.proc_pid_rusage(int(pid), 2, ctypes.byref(info)) != 0:
        return rss, None
    return rss, round(info[9] / 2**20, 1)  # ri_phys_footprint, after ri_resident_size


def available_mb():
    """What the system can hand out without swapping, in MB: on macOS the free, inactive,
    speculative and purgeable pages (vm_stat), elsewhere MemAvailable."""
    try:
        if sys.platform == 'darwin':
            text = subprocess.run(['vm_stat'], capture_output=True, text=True, timeout=10).stdout
            page = re.search(r'page size of (\d+) bytes', text)
            counts = dict(re.findall(r'^Pages (free|inactive|speculative|purgeable):\s+(\d+)\.', text, re.M))
            if not page or not counts:
                return None
            return round(int(page.group(1)) * sum(int(v) for v in counts.values()) / 2**20)
        with open('/proc/meminfo') as f:
            found = re.search(r'^MemAvailable:\s+(\d+) kB', f.read(), re.M)
        return round(int(found.group(1)) / 1024) if found else None
    except (OSError, subprocess.TimeoutExpired):
        return None


def save_written(path):
    """Whether the save at PATH is whole: after its 16-byte prefix and JSON header, a compressed
    save ends with one zlib stream, checksum and all (scripts/e2e.py's save_written, which says
    why each place a zlib header may start is tried)."""
    try:
        with open(path, 'rb') as f:
            data = f.read()
    except OSError:
        return False
    if len(data) < 16:
        return False
    _, header_size, _, compression = struct.unpack_from('<IiIi', data)
    start = 16 + header_size
    if header_size < 0 or start > len(data):
        return False
    if not compression:
        return True
    for i in range(start, len(data) - 1):
        if data[i] & 0x0F != 8 or ((data[i] << 8) | data[i + 1]) % 31:
            continue
        stream = zlib.decompressobj()
        try:
            stream.decompress(data[i:], 0)
        except zlib.error:
            continue
        if stream.eof and not stream.unused_data:
            return True
    return False


def wait_save_written(path, log, offset, timeout=300.0):
    """Seconds until the save at PATH is whole on disk (ours' background-save log line, or the
    file itself), or None after TIMEOUT."""
    start = time.monotonic()
    line = BACKGROUND_SAVE_WRITTEN + path
    while time.monotonic() - start < timeout:
        try:
            with open(log, 'rb') as f:
                f.seek(offset)
                if any(entry.decode('utf-8', 'replace').rstrip('\r\n') == line for entry in f):
                    return time.monotonic() - start
        except OSError:
            pass
        if save_written(path):
            return time.monotonic() - start
        time.sleep(0.2)
    return None


def state(driver, expr):
    try:
        return driver.request('state.get', expr=expr)['value']
    except hs.StageFailure:
        return None


def mb(value):
    return round(value / 1e6, 1) if isinstance(value, (int, float)) else None


def close_load_dialogs(driver):
    """Closes the dialogs a load opened over the colony (MOD DIFFERENCES: the save's mods are not
    the run's, as E2eDriver itself or a missing mod makes them) with their OK, as a player and
    e2e.py's dismiss_load_dialogs do: ConfirmDialogScreen.OnSelect_OK only deactivates the dialog,
    which gives back the pause it took (KModalScreen.OnShow). Their header texts."""
    closed = []
    for _ in range(5):
        if not [e for e in driver.find(path='**/ConfirmDialog/**/OKButton') if e.get('active') is not False]:
            break
        headers = [e.get('text') for e in driver.find(path='**/ConfirmDialog/**/Header/Label') if e.get('text') and e.get('active') is not False]
        driver.request('setup.call', target='all:ConfirmDialogScreen::[0]', method='OnSelect_OK', args=[])
        driver.frames(10)
        closed.append(headers[0] if headers else 'a dialog')
    if closed:
        print(f'soak: closed the dialogs over the colony: {closed}', flush=True)
    return closed


def play(driver):
    """Speed 3 (the game's speed 2, counted from 0), unpaused, with no dialog over the colony.
    True when the game then runs at that speed."""
    close_load_dialogs(driver)
    driver.request('setup.call', target='type:SpeedControlScreen::Instance', method='SetSpeed', args=[2])
    for _ in range(4):
        if not state(driver, 'SpeedControlScreen.Instance.IsPaused'):
            break
        driver.request('setup.call', target='type:SpeedControlScreen::Instance', method='Unpause', args=[False])
        driver.frames(2)
    return state(driver, 'SpeedControlScreen.Instance.IsPaused') is False and state(driver, 'SpeedControlScreen.Instance.GetSpeed()') == 2


def start_playing(driver):
    """play() right after a load, before anything is measured: fails the run when the colony
    is not running at speed 3, or a dialog still covers it."""
    if not play(driver):
        raise hs.StageFailure(
            f'the colony does not run at speed 3 after its load (paused {state(driver, "SpeedControlScreen.Instance.IsPaused")}, '
            f'speed {state(driver, "SpeedControlScreen.Instance.GetSpeed()")})'
        )
    driver.frames(2)
    if [e for e in driver.find(path='**/ConfirmDialog/**/OKButton') if e.get('active') is not False]:
        raise hs.StageFailure('a dialog is still open over the colony after its load')


def sample(driver, pid, started, segment, note=''):
    info = state(driver, 'type:System.GC::GetGCMemoryInfo()') or {}
    pause = state(driver, 'type:System.GC::GetTotalPauseDuration().TotalMilliseconds')
    rss, footprint = memory_mb(pid)
    return {
        'seconds': round(time.monotonic() - started),
        'segment': segment,
        'rss_mb': rss,
        'footprint_mb': footprint,
        'heap_mb': mb(state(driver, 'type:System.GC::GetTotalMemory(false)')),
        'gc_heap_mb': mb(info.get('HeapSizeBytes')),
        'gc_committed_mb': mb(info.get('TotalCommittedBytes')),
        'gen0': state(driver, 'type:System.GC::CollectionCount(0)'),
        'gen1': state(driver, 'type:System.GC::CollectionCount(1)'),
        'gen2': state(driver, 'type:System.GC::CollectionCount(2)'),
        'gc_pause_ms': round(pause, 1) if isinstance(pause, (int, float)) else None,
        'most_in_frame_ms': state(driver, 'type:E2eDriver.GcWatch::MostInFrameMs'),
        'frame': state(driver, 'UnityEngine.Time.frameCount'),
        'cycle': state(driver, 'GameClock.Instance.GetTimeInCycles()'),
        'paused': state(driver, 'SpeedControlScreen.Instance.IsPaused'),
        'available_mb': available_mb(),
        'late_drawables': state(driver, OCCLUSION + 'LateDrawables') if sys.platform == 'darwin' else None,
        'drawable_wait_max_ms': state(driver, OCCLUSION + 'LongestDrawableWaitMs') if sys.platform == 'darwin' else None,
        'note': note,
    }


def wait_colony(driver, deadline, game=None):
    """Until a colony is loaded and answers (and, given GAME, Game.Instance is another object)."""
    while True:
        ping = driver.request('ping')
        if ping.get('world') and ping.get('paused') is not None:
            now = state(driver, 'Game.Instance.GetInstanceID()')
            if game is None or (now is not None and now != game):
                return now
        if time.monotonic() > deadline:
            raise hs.StageFailure('the colony did not load in time')
        time.sleep(1)


def save_and_load(driver, player, args, segment):
    """The colony saved as a new file in its folder, then that file loaded; the times, as a
    player sees them (the save until the file is whole, the load until the colony answers).
    Paused first, as the pause menu's Save and Load are: a load started while the game runs
    never finishes, in the original as in ours (the scheduler and the old Game's StopBE throw
    every frame)."""
    driver.request('setup.call', target='type:SpeedControlScreen::Instance', method='Pause', args=[False, False])
    driver.frames(2)
    folder = state(driver, 'type:SaveLoader::GetActiveSaveColonyFolder()')
    if not folder:
        raise hs.StageFailure('no active colony folder to save in')
    path = os.path.join(folder, f'soak-{segment}.sav')
    offset = os.path.getsize(player.log) if os.path.exists(player.log) else 0
    driver.request('stopwatch', methods=[SAVE], over_ms=args.stall_ms)
    started = time.monotonic()
    driver.request('setup.call', target='SaveLoader.Instance', method='Save', args=[path, False, True])
    returned = time.monotonic() - started
    written = wait_save_written(path, player.log, offset)
    if written is None:
        raise hs.StageFailure(f'segment {segment}: the save was not whole on disk after 300 s')
    timed = driver.request('stopwatch').get(SAVE) or {}
    result = {
        'save_s': round(returned, 2),
        'save_written_s': round(written, 2),
        'save_method_ms': timed.get('ms'),
        'save_mb': round(os.path.getsize(path) / 1e6, 1),
    }
    # The colony preview's capture ends before a load (e2e.py's wait_preview_written says why).
    preview = os.path.splitext(path)[0] + '.png'
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline and not os.path.exists(preview):
        time.sleep(0.5)
    time.sleep(2)
    game = state(driver, 'Game.Instance.GetInstanceID()')
    started = time.monotonic()
    driver.request('game.load', path=path)
    wait_colony(driver, time.monotonic() + args.reload_timeout, game)
    result['load_s'] = round(time.monotonic() - started, 1)
    # The save before last is no longer needed: the disk is small.
    if segment > 1:
        for ext in ('.sav', '.png'):
            try:
                os.remove(os.path.join(folder, f'soak-{segment - 1}{ext}'))
            except OSError:
                pass
    return result


def summarize(args, samples, segments, long_frames, saves, pauses):
    first, last = samples[0], samples[-1]
    rss = [s['rss_mb'] for s in samples if s['rss_mb'] is not None]
    footprint = [s['footprint_mb'] for s in samples if s['footprint_mb'] is not None]
    summary = dict(
        played_seconds=last['seconds'],
        frames=(last['frame'] or 0) - (first['frame'] or 0),
        cycles=round((last['cycle'] or 0) - (first['cycle'] or 0), 2),
        rss_mb={'start': rss[0] if rss else None, 'end': rss[-1] if rss else None, 'peak': max(rss) if rss else None},
        footprint_mb={
            'start': footprint[0] if footprint else None,
            'end': footprint[-1] if footprint else None,
            'peak': max(footprint) if footprint else None,
        },
        heap_mb={'start': first['heap_mb'], 'end': last['heap_mb'], 'peak': max((s['heap_mb'] or 0) for s in samples)},
        gc={
            'gen0': (last['gen0'] or 0) - (first['gen0'] or 0),
            'gen1': (last['gen1'] or 0) - (first['gen1'] or 0),
            'gen2': (last['gen2'] or 0) - (first['gen2'] or 0),
            'pause_ms': round((last['gc_pause_ms'] or 0) - (first['gc_pause_ms'] or 0), 1),
            'most_in_one_frame_ms': last['most_in_frame_ms'],
        },
        saves={'count': saves['calls'], 'ms': round(saves['ms'], 1)},
        stalls_over_ms=args.stall_ms,
        stalls=long_frames,
        repaused=pauses,
        lowest_available_mb=min((s['available_mb'] for s in samples if s['available_mb'] is not None), default=None),
    )
    if segments:
        summary['segments'] = segments
        summary['leak'] = leak_verdict(segments)
    return summary


def leak_verdict(segments):
    """The baselines after each load (footprint, live managed heap after a full collection)
    against the first load's: growth of more than 10% (or 300 MB of live heap) from the first
    load to the last, rising at every load, is a leak; otherwise none seen."""
    loads = [s['after_load'] for s in segments if s.get('after_load')]
    if len(loads) < 2:
        return {'verdict': 'too few loads', 'loads': len(loads)}
    out = {'loads': len(loads)}
    rising = False
    for key in ('footprint_mb', 'live_heap_mb', 'gc_committed_mb'):
        values = [b.get(key) for b in loads if b.get(key) is not None]
        if len(values) < 2:
            continue
        growth = values[-1] - values[0]
        monotonic = all(b > a for a, b in zip(values, values[1:]))
        out[key] = {
            'first': values[0],
            'last': values[-1],
            'min': min(values),
            'max': max(values),
            'growth': round(growth, 1),
            'rising_at_every_load': monotonic,
        }
        limit = 300 if key == 'live_heap_mb' else 0.10 * values[0]
        if monotonic and growth > limit:
            rising = True
    out['verdict'] = 'leak: the baseline rises at every load' if rising else 'no leak seen: the baselines return'
    return out


def write_outputs(args, samples, summary, name):
    with open(os.path.join(args.out, 'soak.csv'), 'w', newline='') as f:
        writer = csv.DictWriter(f, fieldnames=FIELDS)
        writer.writeheader()
        writer.writerows(samples)
    temp = os.path.join(args.out, name + '.tmp')
    with open(temp, 'w') as f:
        json.dump(summary, f, indent=1)
    os.replace(temp, os.path.join(args.out, name))


# The log's frame stats lines (PERFORMANCE.md "Frame stats in a player's log"), by their start
# after the log's prefix.
STATS_LINES = (
    'frame stats',
    'frame counts',
    'slow frame',
    'script time',
    'memory:',
    'main thread waits',
    'machine',
    'game speed',
    'game update',
    'sim ',
    'render timing',
    'render split',
    'metal thread busy',
    'vulkan thread busy',
    'gl thread busy',
    'd3d11 thread busy',
)


def frame_stats_lines(log, path):
    """The log's frame stats lines into PATH; their count."""
    if not os.path.exists(log):
        return 0
    kept = []
    with open(log, encoding='utf-8', errors='replace') as f:
        for line in f:
            text = line.split('] ', 1)[1] if line.startswith('[') and '] ' in line else line
            if text.startswith(STATS_LINES):
                kept.append(line.rstrip('\n'))
    with open(path, 'w') as f:
        f.write('\n'.join(kept) + ('\n' if kept else ''))
    return len(kept)


def game_pid(pid):
    """The game's process: the player's started again under its crash watcher (macos-metal.md
    §4.5) is the watcher's child; without a watcher, the player itself."""
    while True:
        out = subprocess.run(['pgrep', '-P', str(pid)], capture_output=True, text=True).stdout.split()
        if not out:
            return pid
        pid = int(out[-1])


def thread_priorities(pid, path):
    """macOS's `ps -M` of the game's threads into PATH, and how many threads run at each
    scheduling priority: the QoS classes' base priorities are 47 (user-interactive), 37
    (user-initiated), 31 (default), 20 (utility) and 4 (background), macos-metal.md §22."""
    if not shutil.which('ps') or sys.platform != 'darwin':
        return None
    try:
        out = subprocess.run(['ps', '-M', '-p', str(pid)], capture_output=True, text=True, timeout=30).stdout
    except subprocess.TimeoutExpired:
        return None
    with open(path, 'w') as f:
        f.write(out)
    counts = {}
    # A row's PRI (a number, with a letter for some policies) comes before its system and user
    # times; the threads' rows leave the user, pid and terminal columns blank.
    for line in out.splitlines()[1:]:
        m = re.search(r'\s(\d+)[A-Za-z]?\s+\d+:\d\d\.\d\d\s+\d+:\d\d\.\d\d', line)
        if m:
            counts[m.group(1)] = counts.get(m.group(1), 0) + 1
    return dict(sorted(counts.items(), key=lambda kv: -int(kv[0])))


def profile(args, pid):
    """macOS's `sample` of every thread, then a dotnet-trace CPU sample trace: what ran. `sample`
    needs the game's task port, which the runner's user is not given without a prompt: as root
    (sudo without a password, as on GitHub's runners) when it can."""
    pid = game_pid(pid)
    done = {'pid': pid}
    threads = thread_priorities(pid, os.path.join(args.out, 'threads.txt'))
    if threads:
        done['thread_priorities'] = threads
    if args.sample_seconds > 0 and shutil.which('sample'):
        path = os.path.join(args.out, 'sample.txt')
        seconds = int(args.sample_seconds)
        command = ['sample', str(pid), str(seconds), '1', '-mayDie', '-file', path]
        if os.geteuid() != 0 and shutil.which('sudo'):
            command = ['sudo', '-n'] + command
        try:
            result = subprocess.run(command, capture_output=True, text=True, timeout=seconds + 180)
            done['sample'] = {'exit_code': result.returncode, 'seconds': seconds, 'ok': os.path.exists(path), 'output': result.stderr[-400:]}
        except subprocess.TimeoutExpired:
            done['sample'] = {'ok': False, 'output': 'timed out'}
    if args.trace_seconds > 0 and args.trace_tool:
        path = os.path.join(args.out, 'trace.nettrace')
        seconds = int(args.trace_seconds)
        duration = f'00:00:{seconds // 60:02d}:{seconds % 60:02d}'
        # The cpu-sampling profile's providers, named so any dotnet-trace version takes them.
        providers = 'Microsoft-DotNETCore-SampleProfiler,Microsoft-Windows-DotNETRuntime:0x14C14FCCBD:4'
        command = [args.trace_tool, 'collect', '-p', str(pid), '--providers', providers, '--duration', duration, '-o', path]
        try:
            result = subprocess.run(command, capture_output=True, text=True, timeout=seconds + 300, stdin=subprocess.DEVNULL)
            done['trace'] = {
                'exit_code': result.returncode,
                'seconds': seconds,
                'ok': os.path.exists(path),
                'output': (result.stdout[-300:] + result.stderr[-300:]),
            }
        except subprocess.TimeoutExpired:
            done['trace'] = {'ok': False, 'output': 'timed out'}
    return done


def soak(args, budget):
    home = os.path.join(args.out, 'soak-home')
    name = os.path.splitext(os.path.basename(args.save))[0]
    folder = os.path.join(hs.profile(home), 'cloud_save_files', hs.STEAM_USER, name)
    target = os.path.join(folder, name + '.sav')
    window = f'ints:\n  ResolutionWidth: {args.size[0]}\n  ResolutionHeight: {args.size[1]}\n  FullScreen: {1 if args.fullscreen else 0}\n'
    hs.prepare(home, f'strings:\n  AutoResumeSaveFile: {hs.quote(target)}\n' + window, driver=args.driver)
    os.makedirs(folder)
    shutil.copy(args.save, target)
    player = Player(args, home)
    threading.Thread(target=player.watch, args=(args.memory_floor, args.log_ceiling), daemon=True).start()
    deadline = time.monotonic() + args.load_timeout
    summary = {'save': os.path.basename(args.save), 'renderer': args.renderer, 'minutes': args.minutes, 'segments_planned': args.segments}
    samples, segments, long_frames, ok, detail = [], [], [], False, ''
    saves = {'calls': 0, 'ms': 0.0}
    pauses = 0
    try:
        driver = hs.Driver(player, deadline)
        wait_colony(driver, deadline)
        summary['load_seconds'] = round(player.seconds())
        summary['duplicants'] = state(driver, 'Components.LiveMinionIdentities.Count')
        driver.request('gc.watch')
        start_playing(driver)
        started = time.monotonic()
        profiled = args.profile_at is None
        for segment in range(1, args.segments + 1):
            # The long frames, and the game's saves (autosaves at each new cycle) that make some.
            driver.request('stopwatch', methods=[SAVE], over_ms=args.stall_ms)
            seg = {'segment': segment, 'start_s': round(time.monotonic() - started)}
            end = time.monotonic() + args.minutes * 60
            while time.monotonic() < end:
                if player.process.poll() is not None:
                    raise hs.StageFailure(player.killed or f'the player ended (exit code {player.process.returncode})')
                if not profiled and time.monotonic() - started >= args.profile_at:
                    profiled = True
                    summary['profile'] = profile(args, player.process.pid)
                row = sample(driver, player.process.pid, started, segment)
                samples.append(row)
                print(' '.join(f'{k}={row[k]}' for k in FIELDS if k != 'note'), flush=True)
                if row['paused']:
                    pauses += 1
                    play(driver)
                time.sleep(max(0.0, min(args.every, end - time.monotonic())))
            row = sample(driver, player.process.pid, started, segment, 'segment end')
            samples.append(row)
            watched = driver.request('stopwatch')
            frames = [dict(f, segment=segment) if isinstance(f, dict) else {'frame': f, 'segment': segment} for f in watched.get('long_frames', [])]
            long_frames += frames
            autosaves = watched.get(SAVE) or {}
            saves['calls'] += autosaves.get('calls') or 0
            saves['ms'] += autosaves.get('ms') or 0
            seg.update(stalls=len(frames), autosaves=autosaves.get('calls') or 0, autosave_ms=autosaves.get('ms'), end=row)
            if args.save_load:
                seg.update(save_and_load(driver, player, args, segment))
                driver.request('stopwatch', methods=[SAVE], over_ms=args.stall_ms)
                start_playing(driver)
                time.sleep(args.settle)
                base = sample(driver, player.process.pid, started, segment, 'after load')
                samples.append(base)
                live = state(driver, 'type:System.GC::GetTotalMemory(true)')
                after = sample(driver, player.process.pid, started, segment, 'after a full collection')
                samples.append(after)
                seg['after_load'] = {
                    'footprint_mb': base['footprint_mb'],
                    'rss_mb': base['rss_mb'],
                    'heap_mb': base['heap_mb'],
                    'gc_committed_mb': base['gc_committed_mb'],
                    'live_heap_mb': mb(live),
                    'footprint_after_collection_mb': after['footprint_mb'],
                }
                settle = driver.request('stopwatch')
                seg['stalls_after_load'] = len(settle.get('long_frames', []))
                long_frames += [
                    dict(f, segment=segment, after_load=True) if isinstance(f, dict) else {'frame': f, 'segment': segment, 'after_load': True}
                    for f in settle.get('long_frames', [])
                ]
                print(f'soak: segment {segment}: ' + json.dumps({k: v for k, v in seg.items() if k != 'end'}), flush=True)
            segments.append(seg)
            interim = dict(summary, **summarize(args, samples, segments if args.save_load or args.segments > 1 else None, long_frames, saves, pauses))
            interim.update(ok=None, detail=f'{segment} of {args.segments} segments played')
            write_outputs(args, samples, interim, f'segment-{segment}.json')
        summary.update(summarize(args, samples, segments if args.save_load or args.segments > 1 else None, long_frames, saves, pauses))
        if summary['frames'] <= 0 or summary['cycles'] <= 0:
            raise hs.StageFailure(f'the game did not advance ({summary["frames"]} frames, {summary["cycles"]} cycles)')
        ok = True
        detail = f'{summary["played_seconds"]} s played, {summary["cycles"]} cycles, {summary["frames"]} frames'
        driver.close()
    except hs.StageFailure as e:
        detail = player.killed or str(e)
    except (OSError, ValueError, KeyError) as e:
        detail = player.killed or f'E2eDriver: {e}'
    finally:
        code = player.stop()
    if samples and 'played_seconds' not in summary:
        summary.update(summarize(args, samples, segments or None, long_frames, saves, pauses))
    if args.frame_stats:
        summary['frame_stats_lines'] = frame_stats_lines(player.log, os.path.join(args.out, 'frame-stats.txt'))
    signatures = hs.new_signatures(player.log, budget)
    summary.update(ok=ok and not signatures, detail=detail, exit_code=code, new_signatures=signatures[:20])
    if signatures:
        summary['first_exceptions'] = first_exceptions(player.log)
        for trace in summary['first_exceptions']:
            print('soak: an exception the budget lacks, as first logged:\n  ' + '\n  '.join(trace), flush=True)
    write_outputs(args, samples, summary, 'soak.json')
    with open(os.path.join(args.out, 'soak.done'), 'w') as f:
        f.write('ok\n' if summary['ok'] else 'failed\n')
    print(json.dumps({k: v for k, v in summary.items() if k not in ('new_signatures', 'segments')}, indent=1))
    passed = hs.verdict('soak', ok, signatures, f'{detail} (exit code {code} after {player.seconds():.0f} s)', args.out)
    # The run's exit code as a file: a workflow running the soak in the background waits for it.
    with open(os.path.join(args.out, 'exit-code'), 'w') as f:
        f.write('0\n' if passed else '1\n')
    return passed


def first_exceptions(log, count=3, frames=14):
    """The first COUNT distinct exceptions in LOG with the stack frames after each (the
    runtime's and the game's method names, no game data), read line by line: the log of a
    player that threw every frame is large."""
    found, seen, current = [], set(), None
    try:
        with open(log, encoding='utf-8', errors='replace') as f:
            for line in f:
                line = line.rstrip()
                if current is not None:
                    if re.match(r'\s*(at |[\w.`<>]+[:.][\w<>`]+ ?\()', line) and len(current) <= frames:
                        current.append(line.strip()[:200])
                        continue
                    found.append(current)
                    current = None
                    if len(found) >= count:
                        break
                match = re.search(r'\b(\w+(Exception|Error)\b:.*)', line)
                if match and match.group(1)[:80] not in seen:
                    seen.add(match.group(1)[:80])
                    current = [re.sub(r'/(Users|home)/[^ ]*', '~', match.group(1))[:200]]
    except OSError:
        return []
    if current is not None and len(found) < count:
        found.append(current)
    return found


def wait(args):
    """Until DIR/segment-K.json exists or the run has ended (soak.done); prints that segment's
    numbers. Exit code 0 when the segment was written, 1 when the run ended without it."""
    target = os.path.join(args.out, f'segment-{args.segment}.json')
    done = os.path.join(args.out, 'soak.done')
    deadline = time.monotonic() + args.timeout
    while not os.path.exists(target) and not os.path.exists(done) and time.monotonic() < deadline:
        time.sleep(10)
    if not os.path.exists(target):
        print(f'soak: no segment {args.segment} ({"the run ended" if os.path.exists(done) else "timed out"})')
        return 1
    with open(target) as f:
        summary = json.load(f)
    seg = next((s for s in summary.get('segments', []) if s.get('segment') == args.segment), {})
    print(json.dumps({k: v for k, v in seg.items() if k != 'end'}, indent=1))
    print(json.dumps({k: summary.get(k) for k in ('played_seconds', 'cycles', 'footprint_mb', 'heap_mb', 'gc', 'lowest_available_mb', 'leak')}, indent=1))
    return 0


def main():
    if len(sys.argv) > 1 and sys.argv[1] == 'wait':
        parser = argparse.ArgumentParser(description='Waits for a soak segment\'s summary.')
        parser.add_argument('command')
        parser.add_argument('--out', required=True)
        parser.add_argument('--segment', type=int, required=True)
        parser.add_argument('--timeout', type=int, default=3600)
        sys.exit(wait(parser.parse_args()))
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('--player', required=True, help="the host's executable (OniMoono)")
    parser.add_argument('--game', required=True)
    parser.add_argument('--steam', required=True, help='the DLC-owning Steam double (tools/SteamStub/build.sh --dlc)')
    parser.add_argument('--driver', required=True, help='the folder of the E2eDriver.dll build')
    parser.add_argument('--save', required=True)
    parser.add_argument('--out', required=True)
    parser.add_argument('--renderer', default='auto')
    parser.add_argument('--content', action='store_true', help="the game's textures drawn (no ONI_NO_CONTENT), as on a real Mac")
    parser.add_argument('--size', default='960x540', help='the window, WxH (the macOS runner\'s display is 1024x768)')
    parser.add_argument('--fullscreen', action='store_true', help='fullscreen at --size')
    parser.add_argument('--minutes', type=float, default=20, help='minutes of play per segment')
    parser.add_argument('--segments', type=int, default=1)
    parser.add_argument('--save-load', action='store_true', help='save and load again after each segment')
    parser.add_argument('--settle', type=float, default=60, help='seconds of play after a load before its baseline')
    parser.add_argument('--every', type=float, default=15, help='seconds between samples')
    parser.add_argument('--stall-ms', type=float, default=1000)
    parser.add_argument('--load-timeout', type=int, default=1800, help='seconds for the colony to load')
    parser.add_argument('--reload-timeout', type=int, default=900, help='seconds for a load after a segment (--save-load)')
    parser.add_argument('--memory-floor', type=float, default=700, help='MB available under which the player is stopped')
    parser.add_argument('--log-ceiling', type=float, default=500, help='MB of log and stdout past which the player is stopped')
    parser.add_argument('--build', default='764961', help='the budget of allowed signatures (ci/game-tests/budget/BUILD.txt)')
    parser.add_argument('--frame-stats', action='store_true', help='frame stats in the log, its lines in OUT/frame-stats.txt')
    parser.add_argument('--profile-at', type=float, help='seconds into the play to profile the player')
    parser.add_argument('--sample-seconds', type=float, default=30, help="macOS's sample, OUT/sample.txt (0: none)")
    parser.add_argument('--trace-seconds', type=float, default=45, help='dotnet-trace, OUT/trace.nettrace (0: none)')
    parser.add_argument('--trace-tool', help='the dotnet-trace executable')
    args = parser.parse_args()
    args.size = tuple(int(x) for x in args.size.split('x'))
    for name in ('out', 'game', 'player', 'steam', 'save', 'driver'):
        setattr(args, name, os.path.abspath(getattr(args, name)))
    os.makedirs(args.out, exist_ok=True)
    budget = os.path.join(ROOT, 'ci', 'game-tests', 'budget', args.build + '.txt')
    sys.exit(0 if soak(args, budget) else 1)


if __name__ == '__main__':
    main()
