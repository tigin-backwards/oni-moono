#!/usr/bin/env python3
"""A soak run of the player, drawn: a colony resumed and left playing at speed 3 for a while,
with its memory, GC pauses and stalls sampled, for the macOS workflow (docs/PLAN.md M11) and any
machine without the e2e harness. scripts/headless-smoke.py's run homes, E2eDriver protocol and
signature checks.

  soak.py --player EXE --game DIR --steam LIB --driver DIR --save SAVE --out DIR [--renderer NAME] [--minutes 20]

SAVE is the profile's only colony, resumed by the main menu (KPlayerPrefs' AutoResumeSaveFile).
Once it has loaded, the game runs at speed 3 (unpaused again if anything pauses it) with the
users' default game tweaks, at 960x540 (the macOS runner's display is 1024x768). Every
--every seconds of real time a sample: the process's resident memory (ps) and, on macOS, its
footprint (resident plus compressed: macOS compresses a large idle heap), the managed heap
(GC.GetTotalMemory, GC.GetGCMemoryInfo's heap size and committed bytes), the collections of each
generation and the runtime's total GC pause (GC.GetTotalPauseDuration), the most one frame was
paused for collections since the start (E2eDriver gc.watch), the frame count and the game's
cycle. At the end, every frame over --stall-ms (1000) since the colony started playing (E2eDriver
stopwatch, each with the driver's own work in it), and the game's saves' count and time
(autosaves, at each new cycle, make some of them).

Writes DIR/soak.csv (the samples) and DIR/soak.json (the summary); prints the summary only (CI
logs are public, the game's data is not). Fails when the player dies, the game does not advance,
or its log has an exception or error signature outside the build's budget
(ci/game-tests/budget/BUILD.txt). Not part of the product."""

import argparse
import csv
import importlib.util
import json
import os
import shutil
import subprocess
import sys
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
WINDOW = 'ints:\n  ResolutionWidth: 960\n  ResolutionHeight: 540\n  FullScreen: 0\n'
SAVE = 'SaveLoader:Save(System.String,System.Boolean,System.Boolean)'
FIELDS = (
    'seconds',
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
)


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
            '960',
            '-screen-height',
            '540',
            '-screen-fullscreen',
            '0',
        ]
        env = dict(
            os.environ,
            ONI_NO_CONTENT='1',
            ONI_HOST_NO_DIALOG='1',
            ONI_MOONO_CRASH_DIALOG='off',
            ONI_UPDATE_RELEASES_URL='none',
            E2E_DRIVER_PORT=str(hs.DRIVER_PORT),
        )
        self.start = time.monotonic()
        with open(os.path.join(args.out, 'soak.stdout.txt'), 'w') as out:
            self.process = subprocess.Popen(command, stdout=out, stderr=subprocess.STDOUT, env=env)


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


def state(driver, expr):
    try:
        return driver.request('state.get', expr=expr)['value']
    except hs.StageFailure:
        return None


def mb(value):
    return round(value / 1e6, 1) if isinstance(value, (int, float)) else None


def play(driver):
    """Speed 3 (the game's speed 2, counted from 0), unpaused."""
    driver.request('setup.call', target='type:SpeedControlScreen::Instance', method='SetSpeed', args=[2])
    for _ in range(4):
        if not state(driver, 'SpeedControlScreen.Instance.IsPaused'):
            return
        driver.request('setup.call', target='type:SpeedControlScreen::Instance', method='Unpause', args=[False])
        driver.frames(2)


def sample(driver, pid, started):
    info = state(driver, 'type:System.GC::GetGCMemoryInfo()') or {}
    pause = state(driver, 'type:System.GC::GetTotalPauseDuration().TotalMilliseconds')
    rss, footprint = memory_mb(pid)
    return {
        'seconds': round(time.monotonic() - started),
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
    }


def soak(args, budget):
    home = os.path.join(args.out, 'soak-home')
    name = os.path.splitext(os.path.basename(args.save))[0]
    folder = os.path.join(hs.profile(home), 'cloud_save_files', hs.STEAM_USER, name)
    target = os.path.join(folder, name + '.sav')
    hs.prepare(home, f'strings:\n  AutoResumeSaveFile: {hs.quote(target)}\n' + WINDOW, driver=args.driver)
    os.makedirs(folder)
    shutil.copy(args.save, target)
    player = Player(args, home)
    deadline = time.monotonic() + args.load_timeout
    samples, summary, ok, detail = [], {'save': os.path.basename(args.save), 'renderer': args.renderer, 'minutes': args.minutes}, False, ''
    try:
        driver = hs.Driver(player, deadline)
        while True:
            ping = driver.request('ping')
            if ping.get('world') and ping.get('paused') is not None:
                break
            if time.monotonic() > deadline:
                raise hs.StageFailure('the colony did not load in time')
            time.sleep(2)
        summary['load_seconds'] = round(player.seconds())
        summary['duplicants'] = state(driver, 'Components.LiveMinionIdentities.Count')
        driver.request('gc.watch')
        # The long frames, and the game's saves (autosaves at each new cycle) that make some.
        driver.request('stopwatch', methods=[SAVE], over_ms=args.stall_ms)
        play(driver)
        started = time.monotonic()
        end = started + args.minutes * 60
        pauses = 0
        while time.monotonic() < end:
            if player.process.poll() is not None:
                raise hs.StageFailure(f'the player ended (exit code {player.process.returncode})')
            row = sample(driver, player.process.pid, started)
            samples.append(row)
            print(' '.join(f'{k}={row[k]}' for k in FIELDS), flush=True)
            if row['paused']:
                pauses += 1
                play(driver)
            time.sleep(max(0.0, min(args.every, end - time.monotonic())))
        row = sample(driver, player.process.pid, started)
        samples.append(row)
        watched = driver.request('stopwatch')
        long_frames = watched.get('long_frames', [])
        saves = watched.get(SAVE) or {}
        first, last = samples[0], samples[-1]
        rss = [s['rss_mb'] for s in samples if s['rss_mb'] is not None]
        footprint = [s['footprint_mb'] for s in samples if s['footprint_mb'] is not None]
        summary.update(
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
            saves={'count': saves.get('calls'), 'ms': saves.get('ms')},
            stalls_over_ms=args.stall_ms,
            stalls=long_frames,
            repaused=pauses,
        )
        if summary['frames'] <= 0 or summary['cycles'] <= 0:
            raise hs.StageFailure(f'the game did not advance ({summary["frames"]} frames, {summary["cycles"]} cycles)')
        ok = True
        detail = f'{summary["played_seconds"]} s played, {summary["cycles"]} cycles, {summary["frames"]} frames'
        driver.close()
    except hs.StageFailure as e:
        detail = str(e)
    except (OSError, ValueError, KeyError) as e:
        detail = f'E2eDriver: {e}'
    finally:
        code = player.stop()
    with open(os.path.join(args.out, 'soak.csv'), 'w', newline='') as f:
        writer = csv.DictWriter(f, fieldnames=FIELDS)
        writer.writeheader()
        writer.writerows(samples)
    signatures = hs.new_signatures(player.log, budget)
    summary.update(ok=ok and not signatures, detail=detail, exit_code=code, new_signatures=signatures[:20])
    with open(os.path.join(args.out, 'soak.json'), 'w') as f:
        json.dump(summary, f, indent=1)
    print(json.dumps({k: v for k, v in summary.items() if k != 'new_signatures'}, indent=1))
    return hs.verdict('soak', ok, signatures, f'{detail} (exit code {code} after {player.seconds():.0f} s)', args.out)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('--player', required=True, help="the host's executable (OniMoono)")
    parser.add_argument('--game', required=True)
    parser.add_argument('--steam', required=True, help='the DLC-owning Steam double (tools/SteamStub/build.sh --dlc)')
    parser.add_argument('--driver', required=True, help='the folder of the E2eDriver.dll build')
    parser.add_argument('--save', required=True)
    parser.add_argument('--out', required=True)
    parser.add_argument('--renderer', default='auto')
    parser.add_argument('--minutes', type=float, default=20)
    parser.add_argument('--every', type=float, default=15, help='seconds between samples')
    parser.add_argument('--stall-ms', type=float, default=1000)
    parser.add_argument('--load-timeout', type=int, default=1800, help='seconds for the colony to load')
    parser.add_argument('--build', default='764961', help='the budget of allowed signatures (ci/game-tests/budget/BUILD.txt)')
    args = parser.parse_args()
    for name in ('out', 'game', 'player', 'steam', 'save', 'driver'):
        setattr(args, name, os.path.abspath(getattr(args, name)))
    os.makedirs(args.out, exist_ok=True)
    budget = os.path.join(ROOT, 'ci', 'game-tests', 'budget', args.build + '.txt')
    sys.exit(0 if soak(args, budget) else 1)


if __name__ == '__main__':
    main()
