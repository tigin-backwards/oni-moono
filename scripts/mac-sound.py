#!/usr/bin/env python3
"""Sound on a macOS runner (docs/PLAN.md M12 item 5, docs/research/macos-metal.md §14): Klei's own
Mac player and ours at the main menu, with the Mac build's FMOD banks and their samples (the
stripped bundles drop them; scripts/fetch-game-content.py banks), each driven through E2eDriver as
scripts/mac-original.py drives them.

  mac-sound.py devices --out DIR
      the audio devices CoreAudio has (system_profiler; SwitchAudioSource when it is installed)
      and the default output, as DIR/devices-LABEL.json (--label)
  mac-sound.py control --out DIR --device NAME
      a 440 Hz tone played by afplay to the default output while NAME's input is recorded: the
      capture works when the recording isn't silent
  mac-sound.py run --app APP --steam LIB --driver DIR --player OURS --out DIR --case CASE
                   [--device NAME]
      CASE: runner (the devices the runner has), noserver (the workflow stopped coreaudiod: no
      device at all) or device (BlackHole the default output); each player to the main menu, the game's volumes at their defaults (1), FMOD's state
      read there (KFMOD.didFmodInitializeSuccessfully, RuntimeManager.IsInitialized) and the
      lines of its log about FMOD and audio; with --device, NAME's input recorded for
      RECORD_SECONDS while the menu's music plays (the device is the default output, as the
      workflow sets it), its RMS level per second and in all.

The findings go to OUT/report.json under the case's name (the runner's values; no game content).
The recordings stay in OUT. As mac-original.py, it refuses to run outside CI without
--scratch-mac (it deletes the game's folders in this home). Not part of the product."""

import argparse
import importlib.util
import json
import math
import os
import re
import shutil
import struct
import subprocess
import sys
import time
import wave

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def load(name):
    spec = importlib.util.spec_from_file_location(name.replace('-', '_'), os.path.join(ROOT, 'scripts', name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


mo = load('mac-original')
hs = mo.hs

RATE = 48000
RECORD_SECONDS = 20
SETTLE_SECONDS = 8  # the menu's music after the menu's buttons: its event starts, banks stream in
SILENT_DBFS = -60.0  # quieter than this in all is silence (a 16-bit capture's dither floor is ~-90)
FMOD_VALUES = [
    'KFMOD.didFmodInitializeSuccessfully',
    'FMODUnity.RuntimeManager.IsInitialized',
    'FMODUnity.RuntimeManager.HaveAllBanksLoaded',
]
CASES = {
    'runner': 'the runner as it comes (its own devices)',
    'noserver': 'no audio server (coreaudiod stopped): no device at all',
    'device': 'BlackHole the default output, its input recorded',
}
AUDIO_LINE = re.compile(r'fmod|audio|\bsound|output device|\.bank\b', re.I)


# ---------------------------------------------------------------- devices


def run(command, timeout=60):
    try:
        got = subprocess.run(command, capture_output=True, text=True, timeout=timeout)
        return got.returncode, (got.stdout + got.stderr).strip()
    except (OSError, subprocess.TimeoutExpired) as e:
        return None, str(e)


def devices():
    """What CoreAudio offers: system_profiler's audio section, and SwitchAudioSource's lists."""
    found = {}
    code, text = run(['system_profiler', 'SPAudioDataType', '-json'])
    try:
        found['system_profiler'] = json.loads(text) if code == 0 else {'exit': code, 'text': text[-400:]}
    except ValueError:
        found['system_profiler'] = {'text': text[-400:]}
    switch = shutil.which('SwitchAudioSource')
    if switch:
        for kind in ('output', 'input'):
            code, text = run([switch, '-a', '-t', kind])
            found[f'{kind}_devices'] = text.splitlines() if code == 0 else {'exit': code, 'text': text[-400:]}
            code, text = run([switch, '-c', '-t', kind])
            found[f'default_{kind}'] = text if code == 0 else {'exit': code, 'text': text[-400:]}
    else:
        found['switchaudiosource'] = 'not installed'
    code, text = run(['ls', '/Library/Audio/Plug-Ins/HAL'])
    found['hal_plugins'] = text.splitlines() if code == 0 else []
    return found


# ---------------------------------------------------------------- recording


def recorder(device, path, seconds):
    """Records DEVICE's input to PATH (16-bit, 48 kHz, stereo) for SECONDS, in the background:
    sox's CoreAudio input."""
    sox = shutil.which('sox') or 'sox'
    command = [sox, '-q', '-t', 'coreaudio', device, '-b', '16', '-r', str(RATE), '-c', '2', path, 'trim', '0', str(seconds)]
    log = open(path + '.log', 'w')
    return subprocess.Popen(command, stdout=log, stderr=subprocess.STDOUT)


def finish(process, path, seconds):
    try:
        process.wait(seconds + 30)
    except subprocess.TimeoutExpired:
        process.kill()
        process.wait()
    text = open(path + '.log', encoding='utf-8', errors='replace').read().strip() if os.path.exists(path + '.log') else ''
    return process.returncode, text[-400:]


def dbfs(value):
    return round(20 * math.log10(value), 1) if value > 0 else None


def levels(path):
    """The recording's RMS and peak in dBFS, in all and per second, and how many seconds are
    louder than SILENT_DBFS."""
    with wave.open(path, 'rb') as w:
        channels, width, rate, n = w.getnchannels(), w.getsampwidth(), w.getframerate(), w.getnframes()
        data = w.readframes(n)
    if width != 2:
        return {'error': f'{width * 8}-bit samples'}
    samples = struct.unpack(f'<{len(data) // 2}h', data[: len(data) // 2 * 2])
    per = rate * channels
    seconds = []
    total, peak = 0.0, 0
    for at in range(0, len(samples), per):
        chunk = samples[at : at + per]
        if not chunk:
            break
        s = sum(x * x for x in chunk)
        total += s
        p = max(abs(x) for x in chunk)
        peak = max(peak, p)
        seconds.append(dbfs(math.sqrt(s / len(chunk)) / 32768))
    rms = math.sqrt(total / len(samples)) / 32768 if samples else 0.0
    loud = sum(1 for d in seconds if d is not None and d > SILENT_DBFS)
    return {
        'seconds': round(n / rate, 2),
        'rms_dbfs': dbfs(rms),
        'peak_dbfs': dbfs(peak / 32768),
        'per_second_rms_dbfs': seconds,
        'seconds_above_silence': loud,
        'silent': rms == 0 or dbfs(rms) <= SILENT_DBFS,
    }


def tone(path, seconds=3, freq=440.0, amplitude=0.25):
    with wave.open(path, 'wb') as w:
        w.setnchannels(2)
        w.setsampwidth(2)
        w.setframerate(RATE)
        frames = bytearray()
        for i in range(int(RATE * seconds)):
            v = int(amplitude * 32767 * math.sin(2 * math.pi * freq * i / RATE))
            frames += struct.pack('<hh', v, v)
        w.writeframes(bytes(frames))


def control(args):
    """The capture chain alone: afplay's tone to the default output while DEVICE is recorded."""
    os.makedirs(args.out, exist_ok=True)
    wav = os.path.join(args.out, 'control-tone.wav')
    rec = os.path.join(args.out, f'control-{args.label}.wav')
    tone(wav)
    process = recorder(args.device, rec, 6)
    time.sleep(1.5)
    played = run(['afplay', wav], timeout=30)
    code, text = finish(process, rec, 6)
    got = {'device': args.device, 'afplay': played[0], 'sox_exit': code, 'sox_log': text}
    if os.path.exists(rec):
        got['levels'] = levels(rec)
    return got


# ---------------------------------------------------------------- the players


def audio_lines(path, limit=60):
    if not os.path.exists(path):
        return ['(no log)']
    lines = []
    with open(path, encoding='utf-8', errors='replace') as f:
        for line in f:
            if AUDIO_LINE.search(line):
                lines.append(mo.tilde(line.rstrip()[:300]))
                if len(lines) >= limit:
                    break
    return lines


def menu_profile():
    """mac-original's profile (no data collection, E2eDriver) with the game's volumes left at
    their defaults: no Volume_ key is 1 (AudioMixer.StartUserVolumesSnapshot)."""
    root = mo.profile_root({})
    mo.reset()
    mo.profile(root, 'strings: {}\n' + mo.WINDOW, DRIVER[0])
    with open(os.path.join(root, 'kplayerprefs.yaml'), 'w') as f:
        f.write('strings: {}\n' + mo.WINDOW)


DRIVER = [None]


def stage(args, report):
    case = report.setdefault(args.case, {})
    for kind in ('original', 'ours'):
        menu_profile()
        rec = os.path.join(args.out, f'{args.case}-{kind}.wav')

        def body(driver, player, rec=rec):
            mo.main_menu(driver)
            got = {'main_menu_s': round(player.seconds())}
            time.sleep(SETTLE_SECONDS)
            got['fmod'] = {e: mo.value(driver, e) for e in FMOD_VALUES}
            if args.device:
                process = recorder(args.device, rec, RECORD_SECONDS)
                code, text = finish(process, rec, RECORD_SECONDS)
                got['sox_exit'], got['sox_log'] = code, text
                if os.path.exists(rec):
                    got['levels'] = levels(rec)
            got['still_running'] = player.process.poll() is None
            return got

        env = {'ONI_NO_CONTENT': '1'} if kind == 'ours' else {}
        got = mo.run_player(args, kind, f'sound-{args.case}', body, extra_env=env, rendered=True)
        log = os.path.join(args.out, kind, f'sound-{args.case}.log')
        got['log'] = audio_lines(log)
        case[kind] = got
        summary = {k: v for k, v in got.items() if k not in ('log', 'levels')}
        if 'levels' in got:
            summary['levels'] = {k: v for k, v in got['levels'].items() if k != 'per_second_rms_dbfs'}
        print(f'  {kind} {args.case}: {json.dumps(summary)[:700]}', flush=True)
        for line in got['log']:
            print(f'    log: {line}', flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    sub = parser.add_subparsers(dest='command', required=True)
    d = sub.add_parser('devices')
    d.add_argument('--out', required=True)
    d.add_argument('--label', default='before')
    c = sub.add_parser('control')
    c.add_argument('--out', required=True)
    c.add_argument('--device', required=True)
    c.add_argument('--label', default='device')
    r = sub.add_parser('run')
    r.add_argument('--app', required=True)
    r.add_argument('--steam', required=True)
    r.add_argument('--driver', required=True)
    r.add_argument('--player', required=True)
    r.add_argument('--out', required=True)
    r.add_argument('--case', required=True, choices=list(CASES))
    r.add_argument('--device')
    r.add_argument('--timeout', type=int, default=600)
    r.add_argument('--scratch-mac', action='store_true')
    args = parser.parse_args()
    if sys.platform != 'darwin':
        sys.exit('mac-sound: macOS only')
    args.out = os.path.abspath(args.out)
    os.makedirs(args.out, exist_ok=True)
    report_path = os.path.join(args.out, 'report.json')
    report = {}
    if os.path.exists(report_path):
        with open(report_path, encoding='utf-8') as f:
            report = json.load(f)
    if args.command == 'devices':
        report.setdefault('devices', {})[args.label] = got = devices()
        print(json.dumps({k: v for k, v in got.items() if k != 'system_profiler'}, indent=1))
        print('system_profiler: ' + json.dumps(got['system_profiler'])[:1500])
    elif args.command == 'control':
        report.setdefault('control', {})[args.label] = got = control(args)
        print(json.dumps(got, indent=1))
    else:
        if os.environ.get('GITHUB_ACTIONS') != 'true' and not args.scratch_mac:
            sys.exit("mac-sound: this deletes the game's folders and user defaults in this home; outside CI, pass --scratch-mac")
        for name in ('app', 'steam', 'driver', 'player'):
            setattr(args, name, os.path.abspath(getattr(args, name)))
        DRIVER[0] = args.driver
        try:
            stage(args, report)
        finally:
            mo.reset()
            with open(report_path, 'w', encoding='utf-8') as f:
                json.dump(report, f, indent=1, ensure_ascii=False)
        return verdict(report, args.case)
    with open(report_path, 'w', encoding='utf-8') as f:
        json.dump(report, f, indent=1, ensure_ascii=False)
    return 0


def verdict(report, case):
    """Each player reached the menu; with a device, neither recording is silent."""
    bad = []
    for kind in ('original', 'ours'):
        got = report.get(case, {}).get(kind, {})
        if 'failed' in got:
            bad.append(f'{kind}: {got["failed"][:300]}')
        elif case == 'device' and got.get('levels', {}).get('silent', True):
            bad.append(f'{kind}: silent ({json.dumps(got.get("levels", {}).get("rms_dbfs"))} dBFS)')
    for line in bad:
        print(f'SOUND {case} {line}', flush=True)
    return 1 if bad else 0


if __name__ == '__main__':
    sys.exit(main())
