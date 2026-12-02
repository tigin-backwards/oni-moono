#!/usr/bin/env python3
"""CPU and energy at rest on macOS, ours against Klei's own Mac player (docs/research/macos-metal.md
§20), on a macOS runner or a scratch Mac. Each player in turn, windowed at 960x540 on Metal,
through these states, --seconds each:

- menu: the main menu, the window in front;
- paused: the colony (--save, resumed by the main menu) paused, in front;
- running: the colony at speed 1, in front;
- background: running, Finder made the frontmost application (the window still visible);
- minimized: running, the window minimized to the Dock (Accessibility's AXMinimized);
- covered: running, the window in front and focused but covered by an opaque window of
  tools/MacInput's (`cover`).

--states picks them in the order given (menu first, in a launch of its own); a state given
again is measured again (`paused-2`). The colony's first state starts --warmup seconds after its
load, past the load's own work.

Fails when a player measured a state without the power assertion Klei's player holds while it
runs (`pmset -g assertions`: PreventUserIdleDisplaySleep named "disable screen saver").

Per state: the player's CPU (its processes' CPU time over the wall time, `ps`), frames a second
and their pacing (E2eDriver's frame watch: each frame's interval, p50/p95/p99, the largest),
`powermetrics`' task sampler for the game's process (CPU ms a second, interrupt and package idle
wakeups a second, energy impact), the busiest threads (`ps -M`), and `pmset -g assertions`' lines
naming the player. Before the states, whether `powermetrics` gives package power on this machine
(cpu_power, gpu_power samplers). For ours, the Metal device's occlusion counters and a 3-second
`sample` of every thread per state (OUT/ours/STATE.sample.txt). Also what each player reads of
its own settings: QualitySettings.vSyncCount, Application.targetFrameRate and runInBackground,
GenericGameSettings.sleepWhenOutOfFocus, Application.isFocused per state.

  mac-idle.py --app APP --steam LIB --driver DIR --player OURS --helper MACINPUT --save SAVE --out DIR
              [--players original,ours] [--seconds 120] [--settle 10]

APP is the original's bundle as mac-original.py prepares it (the stripped bundle's data on the
runner: drawing every texture there loses the runner). Ours runs in no-content mode. Like
mac-original.py, it uses this home's game folders and refuses to run outside CI without
--scratch-mac. Writes OUT/report.json and prints a table per state. Not part of the product."""

import argparse
import collections
import importlib.util
import json
import os
import plistlib
import re
import shutil
import statistics
import subprocess
import sys
import threading
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
STATES = ['menu', 'paused', 'running', 'background', 'minimized', 'covered']


def load(name):
    spec = importlib.util.spec_from_file_location(name.replace('-', '_'), os.path.join(ROOT, 'scripts', name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def run_text(command, timeout=60):
    try:
        return subprocess.run(command, capture_output=True, text=True, timeout=timeout).stdout
    except (OSError, subprocess.TimeoutExpired):
        return ''


def sudo(command):
    return command if os.geteuid() == 0 else ['sudo', '-n', *command]


# ---------------------------------------------------------------- measurements


def cpu_seconds(time_text):
    """`ps -o time=`'s [[dd-]hh:]mm:ss.cc as seconds."""
    text = time_text.strip()
    days = 0
    if '-' in text:
        d, text = text.split('-', 1)
        days = int(d)
    parts = [float(p) for p in text.split(':')]
    seconds = 0.0
    for p in parts:
        seconds = seconds * 60 + p
    return days * 86400 + seconds


def tree_cpu(pids):
    """CPU seconds of each of PIDS (gone ones left out)."""
    out = run_text(['ps', '-o', 'pid=,time=', '-p', ','.join(str(p) for p in pids)])
    got = {}
    for line in out.splitlines():
        parts = line.split()
        if len(parts) == 2 and parts[0].isdigit():
            got[int(parts[0])] = cpu_seconds(parts[1])
    return got


def busiest_threads(pid, top=8):
    """`ps -M`'s threads of PID with their %CPU (the kernel's decaying average), busiest first."""
    rows = []
    for line in run_text(['ps', '-M', '-p', str(pid)]).splitlines()[1:]:
        parts = line.split()
        # USER PID TT %CPU STAT PRI STIME UTIME COMMAND on the process's first row; its other
        # threads' rows start at PID's column (no user), %CPU after it.
        try:
            cpu = float(parts[1] if parts[0].isdigit() else parts[3])
        except (IndexError, ValueError):
            continue
        rows.append(cpu)
    rows.sort(reverse=True)
    return {'threads': len(rows), 'busiest_pct': rows[:top], 'above_1pct': sum(1 for r in rows if r >= 1.0)}


def assertions(pids, names=('OniMoono', 'Oxygen')):
    """`pmset -g assertions`' lines naming one of PIDS or the players."""
    lines = []
    for line in run_text(['pmset', '-g', 'assertions']).splitlines():
        if any(re.search(rf'\bpid {p}\b|\({p}\)|\b{p}\(', line) for p in pids) or any(n in line for n in names):
            lines.append(line.strip())
    return lines


# The assertion Klei's player holds while it runs (src/OniMoono.Desktop/Metal/MetalWindow.cs).
DISPLAY_ASSERTION = ('PreventUserIdleDisplaySleep', 'named: "disable screen saver"')


def display_awake(lines):
    """Whether one of a player's assertion lines keeps the display awake as Klei's player does."""
    return any(all(part in line for part in DISPLAY_ASSERTION) for line in lines)


def checks(report):
    """Failures: a state measured with no display assertion held by the player."""
    failed = []
    for kind, got in report.get('players', {}).items():
        for state, g in got.items():
            if isinstance(g, dict) and 'cpu_pct' in g and not g.get('display_awake'):
                failed.append(f'{kind} {state}: no {DISPLAY_ASSERTION[0]} {DISPLAY_ASSERTION[1]} in pmset -g assertions')
    return failed


class PowerMetrics:
    """`powermetrics --samplers tasks` (sudo) in the background, every 5 s, as plists."""

    def __init__(self, path, seconds):
        self.path = path
        n = max(1, int(seconds // 5))
        self.process = None
        if not shutil.which('powermetrics'):
            return
        command = sudo(['powermetrics', '--samplers', 'tasks', '--show-process-energy', '-i', '5000', '-n', str(n), '-f', 'plist', '-o', path])
        self.process = subprocess.Popen(command, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)

    def finish(self, pids):
        if self.process is None:
            return {'error': 'no powermetrics'}
        try:
            _, err = self.process.communicate(timeout=60)
        except subprocess.TimeoutExpired:
            self.process.kill()
            _, err = self.process.communicate()
        try:
            with open(self.path, 'rb') as f:
                chunks = [c for c in f.read().split(b'\0') if c.strip()]
        except OSError:
            return {'error': (err or b'').decode('utf-8', 'replace')[-300:] or 'no output'}
        sums, samples = {}, 0
        for chunk in chunks:
            try:
                sample = plistlib.loads(chunk.strip())
            except Exception:  # noqa: BLE001 - a truncated last sample
                continue
            tasks = [t for t in sample.get('tasks', []) if t.get('pid') in pids]
            if not tasks:
                continue
            samples += 1
            for t in tasks:
                for key, v in t.items():
                    if isinstance(v, (int, float)) and not isinstance(v, bool) and (key.endswith('_per_s') or key.startswith('energy_impact')):
                        sums[key] = sums.get(key, 0) + v
        if not samples:
            return {'error': 'no sample named the player', 'stderr': (err or b'').decode('utf-8', 'replace')[-300:]}
        return {'samples': samples, **{k: round(v / samples, 2) for k, v in sorted(sums.items())}}


def package_power():
    """Whether powermetrics gives CPU and GPU power on this machine: one 1-s sample of each."""
    got = {}
    for sampler in ('cpu_power', 'gpu_power'):
        r = subprocess.run(sudo(['powermetrics', '--samplers', sampler, '-i', '1000', '-n', '1']), capture_output=True, text=True, timeout=60)
        text = (r.stdout + r.stderr).strip()
        power = re.findall(r'^.*Power: .*$', text, re.M)
        got[sampler] = {'exit_code': r.returncode, 'power_lines': power[:6], 'tail': text[-400:] if not power else None}
    return got


def pacing(text):
    """Frame intervals (ms, comma-separated) as frames a second and percentiles."""
    values = [float(v) for v in text.split(',') if v] if isinstance(text, str) else []
    if not values:
        return {'frames': 0}
    s = sorted(values)

    def pct(p):
        return round(s[min(len(s) - 1, int(p / 100 * len(s)))], 2)

    total = sum(values)
    return {
        'frames': len(values),
        'fps': round(len(values) * 1000 / total, 1) if total else None,
        'p50_ms': pct(50),
        'p95_ms': pct(95),
        'p99_ms': pct(99),
        'max_ms': round(s[-1], 1),
        'stdev_ms': round(statistics.pstdev(values), 2),
        'over_50ms': sum(1 for v in values if v > 50),
    }


# ---------------------------------------------------------------- the runs


class Helper:
    """tools/MacInput: one command a line in, one JSON object a line out."""

    def __init__(self, path):
        self.process = subprocess.Popen([path], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        self.lock = threading.Lock()

    def call(self, *words):
        with self.lock:
            self.process.stdin.write(' '.join(str(w) for w in words) + '\n')
            self.process.stdin.flush()
            line = self.process.stdout.readline()
        return json.loads(line) if line else {'ok': False, 'error': 'the helper ended'}

    def close(self):
        try:
            self.process.stdin.close()
            self.process.wait(10)
        except (OSError, subprocess.TimeoutExpired):
            self.process.kill()


def finder_pid():
    out = run_text(['pgrep', '-x', 'Finder']).split()
    return int(out[0]) if out else None


def value(mo, driver, expr):
    v = mo.value(driver, expr)
    return None if isinstance(v, dict) and 'error' in v else v


SETTINGS = {
    'vSyncCount': 'UnityEngine.QualitySettings.vSyncCount',
    'targetFrameRate': 'UnityEngine.Application.targetFrameRate',
    'runInBackground': 'UnityEngine.Application.runInBackground',
    'sleepWhenOutOfFocus': 'Klei.GenericGameSettings.instance.sleepWhenOutOfFocus',
    'qualityLevel': 'UnityEngine.QualitySettings.GetQualityLevel()',
}
OCCLUSION = 'type:OniMoono.Desktop.Metal.MetalOcclusion::'


def measure(ctx, state):
    """One state, --seconds long, after --settle seconds."""
    args, mo, driver, kind, helper = ctx['args'], ctx['mo'], ctx['driver'], ctx['kind'], ctx['helper']
    pids = ctx['pids']
    time.sleep(args.settle)
    got = {'focused': value(mo, driver, 'UnityEngine.Application.isFocused'), 'front': helper.call('front').get('name')}
    if kind == 'ours':
        got['occlusion_before'] = {k: value(mo, driver, OCCLUSION + k) for k in ('Skipped', 'Drawables', 'Covered')}
    value(mo, driver, 'type:E2eDriver.FrameWatch::Take()')
    pm = PowerMetrics(os.path.join(args.out, kind, f'{state}.powermetrics.plist'), args.seconds)
    a, ta = tree_cpu(pids), time.monotonic()
    time.sleep(args.seconds / 2)
    got['assertions'] = assertions(pids)
    got['display_awake'] = display_awake(got['assertions'])
    time.sleep(args.seconds / 2)
    b, tb = tree_cpu(pids), time.monotonic()
    frames = value(mo, driver, 'type:E2eDriver.FrameWatch::Take()')
    wall = tb - ta
    got['cpu_pct'] = round(sum(b.get(p, 0) - a.get(p, 0) for p in pids) / wall * 100, 1)
    got['cpu_pct_by_process'] = {str(p): round((b.get(p, 0) - a.get(p, 0)) / wall * 100, 1) for p in pids}
    got['frames'] = pacing(frames)
    got['powermetrics'] = pm.finish(set(pids))
    got['threads'] = busiest_threads(ctx['game'])
    if kind == 'ours':
        got['occlusion_after'] = {k: value(mo, driver, OCCLUSION + k) for k in ('Skipped', 'Drawables', 'Covered', 'ActivityHeld')}
        if args.sample_seconds > 0:
            path = os.path.join(args.out, kind, f'{state}.sample.txt')
            run_text(sudo(['sample', str(ctx['game']), str(args.sample_seconds), '1', '-mayDie', '-file', path]), timeout=args.sample_seconds + 60)
    got['focused_after'] = value(mo, driver, 'UnityEngine.Application.isFocused')
    print(f'  {kind} {state}: {summary_line(got)}', flush=True)
    return got


def summary_line(got):
    f = got.get('frames', {})
    pm = got.get('powermetrics', {})
    return (f'CPU {got.get("cpu_pct")}%, {f.get("fps")} fps (p50 {f.get("p50_ms")} ms, p99 {f.get("p99_ms")} ms, max {f.get("max_ms")} ms), '
            f'wakeups {pm.get("intr_wakeups_per_s")}/s intr {pm.get("idle_wakeups_per_s")}/s idle, energy {pm.get("energy_impact_per_s")}, '
            f'focused {got.get("focused")}, front {got.get("front")}, threads {got.get("threads", {}).get("busiest_pct", [])[:4]}')  # fmt: skip


def run_kind(args, mo, soak, kind, report, helper):
    result = report.setdefault('players', {}).setdefault(kind, {})
    env = {'E2E_FRAME_WATCH': '1'}
    if kind == 'ours':
        env['ONI_NO_CONTENT'] = '1'

    def start(stage, prefs_root_save):
        mo.reset()
        if prefs_root_save:
            mo.colony_profile(report, args.save, '', args.driver)
        else:
            mo.profile(mo.profile_root(report), 'strings: {}\n' + mo.WINDOW, args.driver)
        player = mo.Player(args, kind, stage, extra_env=env, rendered=True)
        driver = mo.connect(player, args.timeout)
        return player, driver

    def context(player, driver):
        game = soak.game_pid(player.process.pid) if kind == 'ours' else player.process.pid
        pids = sorted({player.process.pid, game})
        return {'args': args, 'mo': mo, 'driver': driver, 'kind': kind, 'helper': helper, 'game': game, 'pids': pids}

    def front(ctx):
        helper.call('uncover')
        helper.call('unminimize', ctx['game'])
        r = helper.call('activate', ctx['game'])
        time.sleep(1)
        return r

    # The main menu.
    if 'menu' in args.states:
        player, driver = start('idle-menu', False)
        try:
            mo.main_menu(driver)
            ctx = context(player, driver)
            result['settings'] = {k: value(mo, driver, e) for k, e in SETTINGS.items()}
            front(ctx)
            result['menu'] = measure(ctx, 'menu')
        except (mo.hs.StageFailure, mo.Failure, OSError, ValueError, KeyError) as e:
            result['menu'] = {'failed': f'{type(e).__name__}: {e}'}
        finally:
            driver.close()
            player.stop()
        write(args, report)
    colony_states = [s for s in args.states if s != 'menu']
    if not colony_states:
        return
    player, driver = start('idle-colony', True)
    try:
        mo.colony_loaded(driver, args.timeout)
        ctx = context(player, driver)
        # The load's own aftermath (uploads, compiles) out of the first state.
        time.sleep(args.warmup)
        result.setdefault('settings_colony', {k: value(mo, driver, e) for k, e in SETTINGS.items()})
        speed = 'type:SpeedControlScreen::Instance'
        seen = collections.Counter()
        for state in colony_states:
            # A state given again is measured again, as STATE-2 and so on.
            seen[state] += 1
            key = state if seen[state] == 1 else f'{state}-{seen[state]}'
            try:
                front(ctx)
                paused = value(mo, driver, 'SpeedControlScreen.Instance.IsPaused')
                if state == 'paused':
                    if not paused:
                        driver.request('setup.call', target=speed, method='Pause', args=[False, False])
                else:
                    driver.request('setup.call', target=speed, method='SetSpeed', args=[0])
                    # Pauses nest (SpeedControlScreen counts them): unpaused until it is not.
                    for _ in range(6):
                        if not value(mo, driver, 'SpeedControlScreen.Instance.IsPaused'):
                            break
                        driver.request('setup.call', target=speed, method='Unpause', args=[False])
                        driver.frames(2)
                driver.frames(2)
                if state == 'background':
                    finder = finder_pid()
                    r = helper.call('activate', finder) if finder else {'ok': False, 'error': 'no Finder'}
                    if not r.get('ok'):
                        raise mo.Failure(f'Finder not activated: {r}')
                elif state == 'minimized':
                    r = helper.call('minimize', ctx['game'])
                    if not r.get('ok'):
                        raise mo.Failure(f'not minimized: {r}')
                elif state == 'covered':
                    helper.call('cover')
                got = measure(ctx, key)
                got['paused'] = value(mo, driver, 'SpeedControlScreen.Instance.IsPaused')
                result[key] = got
            except (mo.hs.StageFailure, mo.Failure, OSError, ValueError, KeyError) as e:
                result[key] = {'failed': f'{type(e).__name__}: {e}'}
                print(f'  {kind} {key}: failed: {result[key]["failed"]}', flush=True)
            finally:
                helper.call('uncover')
            write(args, report)
    except (mo.hs.StageFailure, mo.Failure, OSError, ValueError, KeyError) as e:
        result['colony_failed'] = f'{type(e).__name__}: {e}'
        print(f'  {kind} colony: failed: {result["colony_failed"]}', flush=True)
    finally:
        try:
            helper.call('unminimize', ctx['game'])
        except (NameError, KeyError):
            pass
        driver.close()
        code = player.stop()
        result['exit_code'] = code
        result['memory'] = player.memory()
    write(args, report)


def write(args, report):
    path = os.path.join(args.out, 'report.json')
    with open(path + '.tmp', 'w', encoding='utf-8') as f:
        json.dump(report, f, indent=1, ensure_ascii=False)
    os.replace(path + '.tmp', path)


def table(report):
    players = report.get('players', {})
    lines = []
    keys = []
    for got in players.values():
        keys += [k for k, v in got.items() if isinstance(v, dict) and ('cpu_pct' in v or 'failed' in v) and k not in keys]
    for state in keys:
        lines.append(f'\n{state}:')
        lines.append(f'  {"":10} {"CPU %":>7} {"fps":>6} {"p50":>6} {"p99":>7} {"max":>7} {"intr/s":>7} {"idle/s":>7} {"energy":>7}  focused')
        for kind in ('original', 'ours'):
            got = players.get(kind, {}).get(state)
            if not got:
                continue
            if 'failed' in got:
                lines.append(f'  {kind:10} failed: {got["failed"][:120]}')
                continue
            f, pm = got.get('frames', {}), got.get('powermetrics', {})
            lines.append(
                f'  {kind:10} {got.get("cpu_pct", "-"):>7} {f.get("fps", "-")!s:>6} {f.get("p50_ms", "-")!s:>6} {f.get("p99_ms", "-")!s:>7} '
                f'{f.get("max_ms", "-")!s:>7} {pm.get("intr_wakeups_per_s", "-")!s:>7} {pm.get("idle_wakeups_per_s", "-")!s:>7} '
                f'{pm.get("energy_impact_per_s", "-")!s:>7}  {got.get("focused")}'
            )  # fmt: skip
    return '\n'.join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('--app', required=True)
    parser.add_argument('--steam', required=True)
    parser.add_argument('--driver', required=True)
    parser.add_argument('--player', required=True)
    parser.add_argument('--helper', required=True, help='tools/MacInput built')
    parser.add_argument('--save', required=True)
    parser.add_argument('--out', required=True)
    parser.add_argument('--players', default='original,ours')
    parser.add_argument('--states', default=','.join(STATES))
    parser.add_argument('--seconds', type=float, default=120)
    parser.add_argument('--settle', type=float, default=10, help='seconds in a state before it is measured')
    parser.add_argument('--warmup', type=float, default=60, help='seconds after the colony loads before its first state')
    parser.add_argument('--sample-seconds', type=int, default=3)
    parser.add_argument('--timeout', type=int, default=900)
    parser.add_argument('--scratch-mac', action='store_true')
    args = parser.parse_args()
    if sys.platform != 'darwin':
        sys.exit('mac-idle: macOS only')
    if os.environ.get('GITHUB_ACTIONS') != 'true' and not args.scratch_mac:
        sys.exit("mac-idle: this deletes the game's folders and user defaults in this home; outside CI, pass --scratch-mac")
    for name in ('app', 'steam', 'driver', 'player', 'helper', 'save', 'out'):
        setattr(args, name, os.path.abspath(getattr(args, name)))
    args.states = args.states.split(',')
    unknown = set(args.states) - set(STATES)
    if 'menu' in args.states[1:]:
        sys.exit('mac-idle: menu comes first (its own launch)')
    if unknown:
        sys.exit(f'mac-idle: unknown states {sorted(unknown)}')
    os.makedirs(args.out, exist_ok=True)
    mo = load('mac-original')
    soak = mo.soak
    report = {'seconds': args.seconds, 'settle': args.settle, 'package_power': package_power()}
    print(f'package power: {json.dumps(report["package_power"])[:600]}', flush=True)
    helper = Helper(args.helper)
    report['access'] = helper.call('access')
    try:
        for kind in args.players.split(','):
            os.makedirs(os.path.join(args.out, kind), exist_ok=True)
            print(f'== {kind}', flush=True)
            run_kind(args, mo, soak, kind, report, helper)
    finally:
        helper.close()
        mo.reset()
        write(args, report)
    print(table(report))
    failed = checks(report)
    for line in failed:
        print(f'FAILED {line}', flush=True)
    if failed:
        sys.exit(1)
    print('every state held the display assertion, as Klei\'s player does')


if __name__ == '__main__':
    main()
