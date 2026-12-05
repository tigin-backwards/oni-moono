#!/usr/bin/env python3
"""Klei's own Mac player on a macOS runner, against ours (docs/research/macos-metal.md §11): the
original Unity player of the Mac build (scripts/fetch-game-content.py player: the bundle with its
Unity player, Mono and every texture) and our osx-arm64 player, each driven through E2eDriver.

  mac-original.py prepare --app APP --steam LIB
      puts the offline Steam double (tools/SteamStub/build.sh --dlc) in place of the bundle's
      libsteam_api.dylib and signs the bundle again, ad hoc (the copy no longer matches Klei's
      signature, and the hardened runtime's library validation would refuse the double)
  mac-original.py run --app APP --steam LIB --driver DIR --player OURS --out DIR
                      [--save SAVE] [--late-save SAVE] [--stage NAME ...]

Stages (all by default, in this order):
- paths: which persistent-data folder each player takes in a home with neither, either or both of
  ~/Library/Application Support/Klei/Oxygen Not Included and …/unity.Klei.Oxygen Not Included,
  and where the original writes its log and caches (Application.persistentDataPath,
  temporaryCachePath, consoleLogPath as each player reports them);
- prefs: PlayerPrefs of each type written by the original (ints, floats, strings, non-ASCII
  among them), read back by ours, and the reverse; each time the property list's storage types
  as the user defaults daemon wrote them (the binary plist's markers: integer size, 4- or 8-byte
  real, ASCII or UTF-16 string, data);
- systeminfo: SystemInfo's values (tests/e2e/d3d11-systeminfo.yaml's expressions, the CPU, OS
  and machine ones, Application's) read by each player in the main menu;
- worldgen: the original from the main menu through worldgen of exact-worldgen's coordinate, its
  worlds' hashes against the spec's (headless-smoke.py's worldgen stage, the original's player);
- captures: the main menu and the colonies (SAVE, LATE-SAVE) by each player on Metal, the game's
  clocks at a fixed 1/60 s a frame in both (Time.captureFramerate in the original,
  ONI_FIXED_FRAME_SECONDS in ours), as menu.png, colony.png, late.png under OUT/original and
  OUT/ours;
- text: per --language (zh, ko, ru: the game's own translations; ja: the Japanese Language Pack,
  a translation mod installed as a Local mod from --ws), the main menu, then a colony (SAVE) with
  its HUD, the priorities screen and the research screen, by each player on Metal, as
  LANG-menu.png, LANG-colony.png, LANG-priorities.png, LANG-research.png, with each player's
  locale and the characters TextMeshPro logged as missing from every font and fallback;
- saves-make (not in the default list): by each player on Metal, a new colony of
  exact-worldgen's coordinate embarked, with SaveLoader's folders and the files its initial save
  and an autosave write (the Steam Cloud layout, cloud_save_files/USER/COLONY/...), then SAVE
  played for --play-seconds game seconds at speed 3 and saved as OUT/saves/xplat-mac-KIND.sav,
  its facts (cycle, time, Duplicants, buildings, the colony's name and id) read first;
- saves-load (not in the default list): each --load save (the Linux players') and this run's
  xplat-mac saves loaded by each player, its facts read, and saved again at once as
  OUT/saves/NAME-resaved-KIND.sav, for a diff against the input with the oni-save tools;
- names (not in the default list; names-new-KIND and names-xplat-KIND run a part): non-ASCII
  colony names (accented Latin, Vietnamese, Korean, Chinese, Japanese), by each player on Metal:
  a new colony per name typed on the Duplicant selection, saved and autosaved, then listed and
  loaded back; and the Linux players' saves (--load's xplat-name-LANG-MAKER.sav) copied in under
  the colony's name in NFC and in NFD, then listed, loaded, saved again and autosaved. Each step
  records the names on disk as stored (bytes and normalization form);
- loader, loader-errors, loader-no-player (not in the default list): Moono's Workshop item
  (--item, laid out from the Mac archive by scripts/workshop-item.py --platforms osx-arm64) as a
  Local mod in the original on Metal, the path a Mac subscriber takes (docs/INSTALL-MODES.md,
  "The loader mod"). loader: the dialog at the main menu, the platform it took (osx-arm64),
  Install & copy launch option pressed, then the versioned install in ~/Library/Application
  Support/oni-moono/versioned (the entry point and the version's player executable, the state,
  no quarantined file) and the line it copied, read back with pbpaste; the install is left for
  a start of its entry point. loader-errors: the loader's test hook failing a permission error
  (Try again) and a version without osx-arm64 files (OK), then the Mods screen's button and an
  install. loader-no-player: the item without osx-arm64/: no dialog, nothing installed.

--quality N starts both players at Unity quality level N (the UnityGraphicsQuality user default,
which Unity's player and ours restore before loading anything) with the game's Low Res Textures
pref (LowResTextures) at N, so this game's level 1 draws every loaded texture from its second
mip level (global mipmap limit 1). --content draws ours with the bundle's textures (no
ONI_NO_CONTENT), as the original draws them.

The players use the runner's own home (Unity's Mac player takes its folders from the user's
home, not from $HOME), so the script refuses to run outside CI (GITHUB_ACTIONS) unless given
--scratch-mac: it deletes the game's folders and user defaults there. The findings go to
OUT/report.json, the runner's own values, which hold no game content; the captures, logs and
saves stay in OUT. Not part of the product."""

import argparse
import importlib.util
import json
import os
import plistlib
import re
import shutil
import struct
import subprocess
import sys
import threading
import time
import unicodedata

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def load(name):
    spec = importlib.util.spec_from_file_location(name.replace('-', '_'), os.path.join(ROOT, 'scripts', name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


hs = load('headless-smoke')
soak = load('soak')

HOME = os.path.expanduser('~')
SUPPORT = os.path.join(HOME, 'Library', 'Application Support')
NEW = os.path.join(SUPPORT, 'Klei', 'Oxygen Not Included')
LEGACY = os.path.join(SUPPORT, 'unity.Klei.Oxygen Not Included')
DOMAIN = 'unity.Klei.Oxygen Not Included'
PLIST = os.path.join(HOME, 'Library', 'Preferences', DOMAIN + '.plist')
CACHES = os.path.join(HOME, 'Library', 'Caches', DOMAIN)
LOGS = os.path.join(HOME, 'Library', 'Logs', 'Klei', 'Oxygen Not Included')
FOLDERS = {'new': NEW, 'legacy': LEGACY}
WIDTH, HEIGHT = 960, 540
# --quality: the quality level both players start at, None for the defaults' (research note §18).
QUALITY = None
# --language: the kplayerprefs strings that pick it, and the locale code the game then reports.
# Japanese is a translation mod's (the Japanese Language Pack, Local, left disabled as a
# subscription leaves it: the game loads any installed mod's strings.po it is told to).
JAPANESE_PACK = '928606476'
LANGUAGES = {
    'en': ('strings: {}\n', None),
    'zh': ('strings:\n  SelectedLanguageType: Preinstalled\n  SelectedLanguageCode: zh_klei\n', 'zh'),
    'ko': ('strings:\n  SelectedLanguageType: Preinstalled\n  SelectedLanguageCode: ko_klei\n', 'ko'),
    'ru': ('strings:\n  SelectedLanguageType: Preinstalled\n  SelectedLanguageCode: ru_klei\n', 'ru'),
    'ja': (f"strings:\n  SelectedLanguageType: UGC\n  InstalledLanguage: '{JAPANESE_PACK}'\n", 'ja'),
}
# TextMeshPro's warning for a character no font or fallback has (ours logs Unity's text).
MISSING_GLYPH = re.compile(r'The character with Unicode value (\\[uU][0-9A-Fa-f]+) was not found in the \[([^\]]*)\] font asset')
WINDOW = f'ints:\n  ResolutionWidth: {WIDTH}\n  ResolutionHeight: {HEIGHT}\n  FullScreen: 0\n'
MENU_FRAMES, COLONY_FRAMES = 120, 60

# The PlayerPrefs each player writes for the other (prefs): name, kind, value.
PREFS = [
    ('Int', 'Int', 42),
    ('IntNegative', 'Int', -7),
    ('IntMax', 'Int', 2147483647),
    ('Float', 'Float', 0.1),
    ('FloatWhole', 'Float', 1.5),
    ('FloatLarge', 'Float', 123456.789),
    ('String', 'String', 'plain text'),
    ('StringEmpty', 'String', ''),
    ('StringLatin', 'String', 'Grüße, déjà vu'),
    ('StringWide', 'String', '氧气不足 – 🚀'),
]

# SystemInfo and Application values beyond the d3d11-systeminfo spec's graphics ones.
EXTRA_VALUES = [
    'UnityEngine.SystemInfo.operatingSystem',
    'UnityEngine.SystemInfo.operatingSystemFamily',
    'UnityEngine.SystemInfo.processorType',
    'UnityEngine.SystemInfo.processorCount',
    'UnityEngine.SystemInfo.processorFrequency',
    'UnityEngine.SystemInfo.systemMemorySize',
    'UnityEngine.SystemInfo.deviceModel',
    'UnityEngine.SystemInfo.deviceType',
    'UnityEngine.SystemInfo.graphicsDeviceType',
    'UnityEngine.SystemInfo.graphicsUVStartsAtTop',
    'UnityEngine.SystemInfo.usesReversedZBuffer',
    'UnityEngine.SystemInfo.supportsComputeShaders',
    'UnityEngine.SystemInfo.supportsSparseTextures',
    'UnityEngine.SystemInfo.supportsMotionVectors',
    'UnityEngine.SystemInfo.maxCubemapSize',
    'UnityEngine.SystemInfo.supportsMultisampledTextures',
    'UnityEngine.SystemInfo.supportedRandomWriteTargetCount',
    'UnityEngine.Application.platform',
    'UnityEngine.Application.unityVersion',
    'UnityEngine.Application.identifier',
    'UnityEngine.Application.companyName',
    'UnityEngine.Application.productName',
    'UnityEngine.Application.systemLanguage',
    'UnityEngine.Application.isEditor',
    'UnityEngine.Screen.dpi',
    'UnityEngine.Screen.width',
    'UnityEngine.Screen.height',
    'UnityEngine.Screen.currentResolution',
    'UnityEngine.QualitySettings.activeColorSpace',
    'UnityEngine.QualitySettings.vSyncCount',
]

# Paths each player reports (paths stage), with the home folder written as ~.
PATH_VALUES = [
    'UnityEngine.Application.persistentDataPath',
    'UnityEngine.Application.temporaryCachePath',
    'UnityEngine.Application.consoleLogPath',
    'UnityEngine.Application.dataPath',
    'UnityEngine.Application.streamingAssetsPath',
    'Util.RootFolder()',
]

# Klei's hosts a test run must not reach (a fresh profile has data collection on until the
# privacy file says otherwise): the stage without a profile runs with them blocked in /etc/hosts
# by the workflow.
KLEI_HOSTS = [
    'oni.metrics.klei.com',
    'games-feedback.klei.com',
    'motd.klei.com',
    'accounts.klei.com',
    'login.kleientertainment.com',
    'items.kleientertainment.com',
]


class Failure(Exception):
    pass


def bundle_executable(app):
    with open(os.path.join(app, 'Contents', 'Info.plist'), 'rb') as f:
        return os.path.join(app, 'Contents', 'MacOS', plistlib.load(f)['CFBundleExecutable'])


def prepare(app, steam):
    """The Steam double in place of the bundle's library, then the bundle signed ad hoc."""
    bundle = os.path.join(app, 'Contents', 'PlugIns', 'steam_api.bundle', 'Contents')
    with open(os.path.join(bundle, 'Info.plist'), 'rb') as f:
        name = plistlib.load(f)['CFBundleExecutable']
    target = os.path.join(bundle, 'MacOS', name)
    shutil.copy(steam, target)
    subprocess.run(['xattr', '-cr', app], check=True)
    subprocess.run(['codesign', '--force', '--deep', '--sign', '-', app], check=True, capture_output=True)
    subprocess.run(['codesign', '--verify', '--deep', app], check=True)
    print(f'prepare: the Steam double in place of {os.path.relpath(target, app)}, the bundle signed ad hoc')


def tilde(value):
    if isinstance(value, str):
        return value.replace(HOME, '~')
    return value


# ---------------------------------------------------------------- the user's folders


def reset():
    """No game folder, user defaults, caches or default log: a fresh Mac account's state."""
    for path in (NEW, LEGACY, CACHES, LOGS):
        shutil.rmtree(path, ignore_errors=True)
    for parent in (os.path.join(SUPPORT, 'Klei'), os.path.join(HOME, 'Library', 'Logs', 'Klei')):
        if os.path.isdir(parent) and not os.listdir(parent):
            os.rmdir(parent)
    subprocess.run(['defaults', 'delete', DOMAIN], capture_output=True)
    if QUALITY is not None:
        subprocess.run(['defaults', 'write', DOMAIN, 'UnityGraphicsQuality', '-int', str(QUALITY)], check=True)


def profile(root, prefs, driver=None):
    """The game's profile at ROOT, as headless-smoke.py's prepare makes it (no data collection,
    PREFS as kplayerprefs.yaml with the volume at 0, E2eDriver enabled)."""
    agreements = os.path.join(root, 'Agreements', 'OxygenNotIncluded')
    os.makedirs(agreements, exist_ok=True)
    with open(os.path.join(agreements, 'kprivacyprefs.yaml'), 'w') as f:
        f.write('disableDataCollection: true\n')
    with open(os.path.join(root, 'kplayerprefs.yaml'), 'w') as f:
        f.write(prefs + 'floats:\n  Volume_Master: 0\n')
    if driver:
        dest = os.path.join(root, 'mods', 'Local', 'E2eDriver')
        os.makedirs(dest, exist_ok=True)
        shutil.copy(os.path.join(driver, 'E2eDriver.dll'), dest)
        for name in ('mod.yaml', 'mod_info.yaml'):
            shutil.copy(os.path.join(ROOT, 'tools', 'E2eDriver', name), dest)
        entry = {
            'label': {'distribution_platform': 0, 'id': 'E2eDriver', 'title': 'E2eDriver', 'version': hs.DRIVER_VERSION},
            'status': 1,
            'enabled': True,
            'enabledForDlc': ['', 'EXPANSION1_ID'],
            'crash_count': 0,
            'reinstall_path': None,
            'staticID': 'E2eDriver',
        }
        with open(os.path.join(root, 'mods', 'mods.json'), 'w') as f:
            json.dump({'version': 1, 'mod_load_in_progress': False, 'mods': [entry]}, f)


def folders_present():
    """What of the game's user folders exists, home-relative."""
    found = {}
    for name, path in (('new', NEW), ('legacy', LEGACY), ('caches', CACHES), ('logs', LOGS)):
        if os.path.isdir(path):
            found[name] = sorted(os.listdir(path))
    found['preferences'] = os.path.exists(PLIST)
    return found


# ---------------------------------------------------------------- the players


class Player:
    """One run of either player, on the runner's home, with E2eDriver's port."""

    def __init__(self, args, kind, stage, logfile=True, extra_env=None, extra_args=(), rendered=False):
        self.kind, self.stage, self.out = kind, stage, args.out
        self.limit = args.timeout + 300
        out = os.path.join(args.out, kind)
        os.makedirs(out, exist_ok=True)
        self.log = os.path.join(out, stage + '.log')
        size = ['-screen-width', str(WIDTH), '-screen-height', str(HEIGHT), '-screen-fullscreen', '0']
        env = dict(os.environ, E2E_DRIVER_PORT=str(hs.DRIVER_PORT))
        if kind == 'original':
            # Batch mode without graphics unless the run draws: the original drawn on the
            # runner's Metal device loses the runner (research note §11).
            command = [bundle_executable(args.app), *size, *(() if rendered else BATCH), *extra_args]
            if logfile:
                command += ['-logFile', self.log]
        else:
            # Ours headless and without the textures unless the run draws, as the original
            # is in batch mode.
            device = ['--renderer', 'metal'] if rendered else ['--headless']
            command = [
                args.player, '--game', args.app, *device, '--native-override', 'steam_api=' + args.steam,
                '--splash', 'none', '--log-paths', 'full', '--no-tweaks-menu', '--no-focus', *size,
            ]  # fmt: skip
            if logfile:
                command += ['--log', self.log]
            env.update(ONI_HOST_NO_DIALOG='1', ONI_MOONO_CRASH_DIALOG='off', ONI_UPDATE_RELEASES_URL='none')
            if not rendered:
                env['ONI_NO_CONTENT'] = '1'
        env.update(extra_env or {})
        self.start, self.wall_start = time.monotonic(), time.time()
        with open(os.path.join(out, stage + '.stdout.txt'), 'w') as f:
            # Below the runner's own agent, which a starved machine otherwise loses (nice execs
            # the player, so the pid is the player's).
            self.process = subprocess.Popen(['nice', '-n', '10', *command], stdout=f, stderr=subprocess.STDOUT, env=env)
        self.peak_rss, self.low_available, self.killed = 0, None, None
        threading.Thread(target=self.watch, daemon=True).start()

    def watch(self):
        """The runner has 7.5 GB, a small disk, and a VM that runs out of either loses its runner
        (the job ends with no log), so the player is killed when the machine's available memory
        falls under MEMORY_FLOOR while the kernel's memory pressure is past normal (or under
        HARD_MEMORY_FLOOR), its free disk under DISK_FLOOR, or its log grows past LOG_CEILING;
        its peak resident size and the lowest available memory are kept for the report. A line
        every 30 s (and in OUT/heartbeat.txt) shows the run is alive."""
        last = 0.0
        while self.process.poll() is None:
            rss = resident(self.process.pid)
            free = available()
            disk = shutil.disk_usage(HOME).free
            log = os.path.getsize(self.log) if os.path.exists(self.log) else 0
            self.peak_rss = max(self.peak_rss, rss)
            if free is not None:
                self.low_available = free if self.low_available is None else min(self.low_available, free)
            reason = None
            level = pressure() if free is not None and free < MEMORY_FLOOR else None
            if free is not None and (free < HARD_MEMORY_FLOOR or (free < MEMORY_FLOOR and level != 1)):
                reason = f'{free / 1e6:.0f} MB available, the player {rss / 1e6:.0f} MB, memory pressure {PRESSURE.get(level, level)}'
            elif disk < DISK_FLOOR:
                reason = f'{disk / 1e9:.1f} GB of disk left'
            elif log > LOG_CEILING:
                reason = f'its log at {log / 1e6:.0f} MB'
            elif self.seconds() > self.limit:
                reason = f'no end after {self.limit} s'
            if reason and self.killed is None:
                self.killed = f'killed at {self.seconds():.0f} s: {reason}'
                print(f'  {self.kind} {self.stage}: {self.killed}', flush=True)
                self.process.kill()
            if time.monotonic() - last > 30:
                last = time.monotonic()
                mem = '?' if free is None else f'{free / 1e6:.0f} MB (pressure {PRESSURE.get(pressure(), "?")})'
                line = f'{self.kind} {self.stage}: {self.seconds():.0f} s, player {rss / 1e6:.0f} MB, available {mem}, disk {disk / 1e9:.1f} GB, log {log / 1e6:.1f} MB'
                print('  ' + line, flush=True)
                with open(os.path.join(self.out, 'heartbeat.txt'), 'a') as f:
                    f.write(time.strftime('%H:%M:%S ') + line + '\n')
            time.sleep(0.5)

    def memory(self):
        return {
            'peak_rss_mb': round(self.peak_rss / 1e6),
            'low_available_mb': None if self.low_available is None else round(self.low_available / 1e6),
            'killed': self.killed,
        }

    def seconds(self):
        return time.monotonic() - self.start

    def stop(self):
        if self.process.poll() is None:
            self.process.terminate()
            try:
                self.process.wait(30)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait()
        return self.process.returncode


BATCH = ('-batchmode', '-nographics')
MEMORY_FLOOR = 1500e6
# Under MEMORY_FLOOR at normal pressure the system still has its compressor: the late colony's
# stage ended at 1.4 to 1.9 GB available on runners whose baseline differs by a gigabyte, with
# the players well under their usual peaks (runs 47481163700, 47482891674).
HARD_MEMORY_FLOOR = 700e6
PRESSURE = {1: 'normal', 2: 'warning', 4: 'critical', None: 'unknown'}
DISK_FLOOR = 3e9
LOG_CEILING = 300e6


def resident(pid):
    """A process's resident size in bytes (ps), 0 once it is gone."""
    out = subprocess.run(['ps', '-o', 'rss=', '-p', str(pid)], capture_output=True, text=True).stdout.strip()
    return int(out) * 1024 if out.isdigit() else 0


def pressure():
    """The kernel's memory pressure level (kern.memorystatus_vm_pressure_level: 1 normal,
    2 warning, 4 critical), None when it can't be read."""
    try:
        out = subprocess.run(['sysctl', '-n', 'kern.memorystatus_vm_pressure_level'], capture_output=True, text=True, timeout=10).stdout.strip()
    except (OSError, subprocess.TimeoutExpired):
        return None
    return int(out) if out.isdigit() else None


def available():
    """Free, inactive, speculative and purgeable pages (vm_stat), in bytes: what the system can
    hand out without swapping."""
    try:
        text = subprocess.run(['vm_stat'], capture_output=True, text=True, timeout=10).stdout
    except (OSError, subprocess.TimeoutExpired):
        return None
    page = re.search(r'page size of (\d+) bytes', text)
    counts = dict(re.findall(r'^Pages (free|inactive|speculative|purgeable):\s+(\d+)\.', text, re.M))
    if not page or not counts:
        return None
    return int(page.group(1)) * sum(int(v) for v in counts.values())


def connect(player, timeout):
    return hs.Driver(player, time.monotonic() + timeout)


def main_menu(driver):
    """Past the intro video of a first start, to the main menu's buttons. The video ends through
    VideoScreen.Stop, as its close button's click does: in batch mode the video never plays
    (no video shaders without a graphics device) and its screen stays."""
    if driver.find(path='**/VideoScreen'):
        driver.request('setup.call', target='type:VideoScreen::Instance', method='Stop', args=[])
        driver.wait('**/VideoScreen', 'gone', 600)
    dismiss_errors(driver)
    driver.wait('**/MainMenuButtons', 'stable', 6000)


ERRORS_SEEN = []


def dismiss_errors(driver):
    """The game's error dialog (KCrashReporter's ReportErrorDialog over the menu), continued past
    as its Continue button does, its stack trace's first lines kept in ERRORS_SEEN."""
    for _ in range(5):
        if not driver.find(path='**/ErrorCanvas/**'):
            return
        trace = value(driver, 'all:ReportErrorDialog::[0].m_stackTrace')
        ERRORS_SEEN.append(tilde(trace)[:600] if isinstance(trace, str) else trace)
        driver.request('setup.call', target='all:ReportErrorDialog::[0]', method='OnSelect_CONTINUE', args=[])
        driver.frames(5)
    # Still there (in batch mode each new error opens it again): the canvas set aside.
    if driver.find(path='**/ErrorCanvas'):
        driver.request('setup.call', target='ui:**/ErrorCanvas', method='SetActive', args=[False])
        driver.frames(2)


def value(driver, expr):
    try:
        return driver.request('state.get', expr=expr, depth=1)['value']
    except hs.StageFailure as e:
        return {'error': str(e).split(': ', 1)[-1][:200]}


def run_player(args, kind, stage, body, timeout=None, **more):
    """Starts KIND, connects to its driver, runs BODY(driver, player); the result, or the failure's text."""
    player = Player(args, kind, stage, **more)
    try:
        driver = connect(player, timeout or args.timeout)
        try:
            if getattr(args, 'mipmap_limit', None) is not None:
                # As soon as the driver answers: the textures loaded after this at the limit,
                # those loaded before uploaded again at it.
                driver.request('setup.set', target='type:UnityEngine.QualitySettings', member='globalTextureMipmapLimit', value=args.mipmap_limit)
            got = body(driver, player)
            if isinstance(got, dict):
                got.setdefault('memory', player.memory())
            return got
        finally:
            driver.close()
    except (hs.StageFailure, Failure, OSError, ValueError, KeyError) as e:
        failed = {'failed': f'{type(e).__name__}: {e}', 'memory': player.memory()}
        # The player's end: its exit code, the last lines of its log and the crash report macOS
        # wrote for it (the crashed thread's frames), once it has exited.
        try:
            failed['exit_code'] = player.process.wait(30)
        except subprocess.TimeoutExpired:
            pass
        if kind == 'original':
            failed['log'] = log_digest(player.log, 40, errors_only=True)
        failed['log_tail'] = log_tail(player.log, 60)
        crash = crash_report(player.wall_start)
        if crash:
            failed['crash'] = crash
        return failed
    finally:
        code = player.stop()
        print(f'  {kind} {stage}: exit code {code} after {player.seconds():.0f} s, {json.dumps(player.memory())}', flush=True)


# ---------------------------------------------------------------- stages


def stage_paths(args, report, kinds=('original', 'ours')):
    """Which folder each player takes, by what exists before it starts."""
    result = report.setdefault('paths', {})
    for kind in kinds:
        result[kind] = runs = {}
        # 1. A fresh home: no driver (it would make the folder), so what the player made, and
        # where the original put its log without -logFile.
        reset()
        player = Player(args, kind, 'paths-fresh', logfile=False)
        deadline = time.monotonic() + 120
        while time.monotonic() < deadline and player.process.poll() is None and not (os.path.isdir(NEW) or os.path.isdir(LEGACY)):
            time.sleep(2)
        time.sleep(20)  # the menu's own files (mods, kplayerprefs) after the folder
        code = player.stop()
        runs['fresh'] = {'made': folders_present(), 'exit': code}
        print(f'  {kind} paths fresh: {json.dumps(runs["fresh"]["made"])}')
        if os.path.isdir(LOGS):
            shutil.copytree(LOGS, os.path.join(args.out, kind, 'paths-fresh-logs'), dirs_exist_ok=True)
        # 2. Either folder alone, then both, each with the driver: the folder it reports.
        for case, present in (('legacy', ['legacy']), ('new', ['new']), ('both', ['new', 'legacy'])):
            reset()
            for name in present:
                profile(FOLDERS[name], 'strings: {}\nints: {}\n', args.driver)
            got = run_player(args, kind, f'paths-{case}', lambda d, p: {e: tilde(value(d, e)) for e in PATH_VALUES}, timeout=240)
            got['folders_after'] = folders_present()
            runs[case] = got
            print(f'  {kind} paths {case}: persistentDataPath {got.get("UnityEngine.Application.persistentDataPath", got.get("failed"))}')
    # The folder a fresh home gets, where the later stages put the profile.
    if 'original' in result:
        made = result['original']['fresh']['made']
        report['profile'] = 'legacy' if 'legacy' in made else 'new'


def profile_root(report):
    return FOLDERS[report.get('profile', 'legacy')]


def bplist_types(path):
    """The storage type of each top-level value of a binary property list, by its object marker:
    int8/16/32/64, real32/real64, ascii/utf16 string, data, bool."""
    with open(path, 'rb') as f:
        data = f.read()
    if not data.startswith(b'bplist00'):
        return {'format': 'not a binary plist (' + data[:8].decode('latin-1') + ')'}
    offset_size, ref_size, count, top, table = struct.unpack('>6xBBQQQ', data[-32:])

    def offset(i):
        at = table + i * offset_size
        return int.from_bytes(data[at : at + offset_size], 'big')

    def length(at, low):
        if low != 0xF:
            return low, at + 1
        marker = data[at + 1]
        n = 1 << (marker & 0xF)
        return int.from_bytes(data[at + 2 : at + 2 + n], 'big'), at + 2 + n

    def describe(i):
        at = offset(i)
        marker = data[at]
        high, low = marker >> 4, marker & 0xF
        if marker in (0x08, 0x09):
            return 'bool'
        if high == 0x1:
            return f'int{8 << low}'
        if high == 0x2:
            return 'real32' if low == 2 else 'real64'
        if high == 0x4:
            return 'data'
        if high == 0x5:
            return 'ascii string'
        if high == 0x6:
            return 'utf16 string'
        return f'marker {marker:#x}'

    def text(i):
        at = offset(i)
        marker = data[at]
        n, start = length(at, marker & 0xF)
        if marker >> 4 == 0x5:
            return data[start : start + n].decode('ascii')
        return data[start : start + 2 * n].decode('utf-16-be')

    at = offset(top)
    if data[at] >> 4 != 0xD:
        return {'format': 'top object is not a dictionary'}
    n, start = length(at, data[at] & 0xF)
    refs = [int.from_bytes(data[start + k * ref_size : start + (k + 1) * ref_size], 'big') for k in range(2 * n)]
    return {text(refs[k]): describe(refs[n + k]) for k in range(n)}


def defaults_snapshot(label, out):
    """The domain's values as the defaults daemon has them (XML), and the file's storage types
    once the daemon has written it (it writes binary property lists)."""
    exported = subprocess.run(['defaults', 'export', DOMAIN, '-'], capture_output=True)
    values = {}
    if exported.returncode == 0:
        with open(os.path.join(out, f'defaults-{label}.plist'), 'wb') as f:
            f.write(exported.stdout)
        values = {k: v for k, v in plistlib.loads(exported.stdout).items() if k.startswith('MoonoProbe')}
    # The daemon writes the file lazily: a read through it, then a short wait.
    for _ in range(20):
        if os.path.exists(PLIST):
            break
        time.sleep(0.5)
    types = {}
    if os.path.exists(PLIST):
        shutil.copy(PLIST, os.path.join(out, f'preferences-{label}.plist'))
        types = {k: v for k, v in bplist_types(PLIST).items() if k.startswith('MoonoProbe') or k == 'format'}
    return {'values': {k: (v.hex() if isinstance(v, bytes) else v) for k, v in values.items()}, 'types': types}


def write_prefs(driver, prefix):
    for name, kind, v in PREFS:
        driver.request('setup.call', type='UnityEngine.PlayerPrefs', method='Set' + kind, args=[prefix + name, v])
    driver.request('setup.call', type='UnityEngine.PlayerPrefs', method='Save', args=[])


def read_prefs(driver, prefix):
    got = {}
    for name, kind, _ in PREFS:
        got[prefix + name] = driver.request('setup.call', type='UnityEngine.PlayerPrefs', method='Get' + kind, args=[prefix + name])['value']
    return got


def expected(prefix):
    return {prefix + name: v for name, _, v in PREFS}


def compare_prefs(got, prefix):
    """Keys whose value read back differs from what was written (floats as floats)."""
    bad = {}
    for name, kind, want in PREFS:
        have = got.get(prefix + name)
        if kind == 'Float' and isinstance(have, (int, float)):
            ok = struct.pack('<f', have) == struct.pack('<f', want)
        else:
            ok = have == want
        if not ok:
            bad[prefix + name] = {'wrote': want, 'read': have}
    return bad


def stage_prefs(args, report):
    out = os.path.join(args.out, 'prefs')
    os.makedirs(out, exist_ok=True)
    reset()
    profile(profile_root(report), 'strings: {}\nints: {}\n', args.driver)
    result = {}

    def original_writes(driver, player):
        main_menu(driver)
        write_prefs(driver, 'MoonoProbe.Original.')
        return {'read_back': read_prefs(driver, 'MoonoProbe.Original.')}

    result['original_writes'] = run_player(args, 'original', 'prefs-write', original_writes)
    time.sleep(2)
    result['after_original'] = defaults_snapshot('original', out)

    def ours_reads(driver, player):
        main_menu(driver)
        got = read_prefs(driver, 'MoonoProbe.Original.')
        write_prefs(driver, 'MoonoProbe.Ours.')
        return {'read': got, 'read_back': read_prefs(driver, 'MoonoProbe.Ours.')}

    result['ours_reads_and_writes'] = run_player(args, 'ours', 'prefs', ours_reads)
    time.sleep(2)
    result['after_ours'] = defaults_snapshot('ours', out)

    def original_reads(driver, player):
        main_menu(driver)
        return {'read': read_prefs(driver, 'MoonoProbe.Ours.')}

    result['original_reads'] = run_player(args, 'original', 'prefs-read', original_reads)
    checks = {
        'original reads its own': compare_prefs(result['original_writes'].get('read_back', {}), 'MoonoProbe.Original.'),
        'ours reads the original\'s': compare_prefs(result['ours_reads_and_writes'].get('read', {}), 'MoonoProbe.Original.'),
        'ours reads its own': compare_prefs(result['ours_reads_and_writes'].get('read_back', {}), 'MoonoProbe.Ours.'),
        'the original reads ours': compare_prefs(result['original_reads'].get('read', {}), 'MoonoProbe.Ours.'),
    }
    # Storage: each key's type as the original wrote it against ours for the same value.
    a, b = result['after_original']['types'], result['after_ours']['types']
    storage = {}
    for name, _, _ in PREFS:
        mine, theirs = b.get('MoonoProbe.Ours.' + name), a.get('MoonoProbe.Original.' + name)
        storage[name] = {'original': theirs, 'ours': mine}
    result['storage'] = storage
    result['checks'] = checks
    report['prefs'] = result
    for what, bad in checks.items():
        print(f'  prefs: {what}: {"all " + str(len(PREFS)) if not bad else json.dumps(bad, ensure_ascii=False)}')
    for name, s in storage.items():
        print(f'  prefs storage {name}: original {s["original"]}, ours {s["ours"]}{"" if s["original"] == s["ours"] else "  DIFFERS"}')


def systeminfo_expressions():
    text = open(os.path.join(ROOT, 'tests', 'e2e', 'd3d11-systeminfo.yaml'), encoding='utf-8').read()
    found = [m.group(1).replace('\\"', '"') for m in re.finditer(r'^\s+"((?:[^"\\]|\\.)*)": "== original"\s*$', text, re.M)]
    return list(dict.fromkeys(found + EXTRA_VALUES))


def stage_systeminfo(args, report):
    exprs = systeminfo_expressions()
    result = {}
    for kind in ('original', 'ours'):
        reset()
        profile(profile_root(report), 'strings: {}\n' + WINDOW, args.driver)

        def read(driver, player):
            main_menu(driver)
            return {e: value(driver, e) for e in exprs}

        result[kind] = run_player(args, kind, 'systeminfo', read)
    differs = {e: {'original': result['original'].get(e), 'ours': result['ours'].get(e)} for e in exprs if result['original'].get(e) != result['ours'].get(e)}
    report['systeminfo'] = {'values': result, 'differs': differs}
    print(f'  systeminfo: {len(exprs) - len(differs)} of {len(exprs)} values equal')
    for e, d in differs.items():
        print(f'    {e}: original {json.dumps(d["original"])[:160]}, ours {json.dumps(d["ours"])[:160]}')


def new_game(driver, player, args):
    """From the main menu through New Game, Standard, Classic and exact-worldgen's coordinate to
    the Duplicant selection, the colony generated behind it; the seconds from Launch."""
    main_menu(driver)
    driver.frames(60)
    dismiss_errors(driver)
    new_game = driver.find(text='NEW GAME', under='**/MainMenuButtons')
    if not new_game:
        raise Failure('no NEW GAME button')
    driver.click(new_game[0])
    driver.click(driver.wait('**/ModeSelectScreen/Panel/Content/RootToggles/StandardGame', 'stable'))
    driver.click(driver.wait('**/ClusterCategorySelectionScreen/Panel/Content/RootToggles/ClassicStyleGame', 'stable'))
    driver.wait('**/ColonyDestinationScreen2/Layout/Buttons/LaunchButton', 'stable')
    driver.click(driver.wait('**/CoordinateContainer/SeedInput', 'stable'))
    driver.request('input.text', text=hs.SEED)
    driver.request('input.submit')
    driver.wait('**/CoordinateContainer/SeedInput/Text Area/Text', 'text', 600, value='~' + hs.SEED)
    driver.click(driver.wait('**/ColonyDestinationScreen2/Layout/Buttons/LaunchButton', 'stable'))
    started = player.seconds()
    # By the clock, not by frames: in batch mode the frames run unthrottled, thousands a
    # second, and worldgen outlasts any frame count.
    deadline = time.monotonic() + args.timeout
    while True:
        try:
            driver.wait('**/MinionSelectScreen/Content/BottomContent/Buttons/ProceedButton', 'stable', 3000)
            break
        except hs.StageFailure as e:
            if 'timeout' not in str(e) or time.monotonic() > deadline:
                raise
        dismiss_errors(driver)
    return round(player.seconds() - started)


def stage_worldgen(args, report):
    reset()
    profile(profile_root(report), 'strings: {}\nints: {}\n', args.driver)

    def worldgen(driver, player):
        seconds = new_game(driver, player, args)
        lines = (driver.request('state.get', expr='type:E2eDriver.Worldgen::Lines')['value'] or '').splitlines()
        return {'seconds': seconds, 'lines': lines}

    # Drawn (on the bundle with the stripped data, which the runner survives): in batch mode the
    # original's worldgen never got past the launch (15 minutes at a flat 1.5 GB).
    got = run_player(args, 'original', 'worldgen', worldgen, timeout=args.timeout, rendered=True)
    want = hs.expected_worlds()
    lines = got.get('lines', [])
    equal = sum(a == b for a, b in zip(sorted(lines), sorted(want)))
    report['worldgen'] = {
        'seed': hs.SEED,
        'equal': equal,
        'worlds': len(want),
        'captured': len(lines),
        'differs': sorted(set(lines) - set(want)),
        **{k: v for k, v in got.items() if k != 'lines'},
    }
    print(
        f'  worldgen: {equal} of {len(want)} worlds of the original equal exact-worldgen\'s ({len(lines)} captured){" " + got["failed"] if "failed" in got else ""}'
    )
    for line in sorted(set(lines) - set(want)):
        print(f'    {line}')


def capture(driver, name, out):
    result = driver.request('screen.capture', name=name)
    shutil.copy(result['path'], os.path.join(out, name + '.png'))
    return f'{result["w"]}x{result["h"]}'


def fixed_clock(driver, kind):
    """The original's clocks at 1/60 s a frame (ours has ONI_FIXED_FRAME_SECONDS)."""
    if kind == 'original':
        driver.request('setup.set', target='type:UnityEngine.Time', member='captureFramerate', value=60)


def stage_captures(args, report, kinds=('original', 'ours')):
    result = report.setdefault('captures', {})
    for kind in kinds:
        out = os.path.join(args.out, kind)
        # Ours in no-content mode, as macos.yml draws it: a player drawing every texture on the
        # runner's Metal device loses the runner, ours as the original (research note §11).
        env = ours_env(args) if kind == 'ours' else {}
        result[kind] = shots = {}
        reset()
        profile(profile_root(report), 'strings: {}\n' + WINDOW, args.driver)

        def menu(driver, player, kind=kind, out=out):
            fixed_clock(driver, kind)
            main_menu(driver)
            driver.frames(MENU_FRAMES)
            size = capture(driver, 'menu', out)
            # SystemInfo with the Metal device in place (the systeminfo stage's original runs
            # in batch mode, with Unity's null device).
            return {'size': size, 'quality': quality(driver), 'systeminfo': {e: value(driver, e) for e in systeminfo_expressions()}}

        shots['menu'] = run_player(args, kind, 'menu', menu, extra_env=env, rendered=True)
        for name, save in (('colony', args.save), ('late', args.late_save)):
            if not save:
                continue
            reset()
            colony_profile(report, save, '', args.driver)

            def colony(driver, player, name=name, kind=kind, out=out):
                fixed_clock(driver, kind)
                colony_loaded(driver, args.timeout)
                return {'size': capture(driver, name, out), 'quality': quality(driver)}

            shots[name] = run_player(args, kind, name, colony, extra_env=env, rendered=True)
        for name, got in shots.items():
            print(f'  {kind} {name}: {got.get("size") or got.get("failed")}')
    a, b = (result.get(k, {}).get('menu', {}).get('systeminfo', {}) for k in ('original', 'ours'))
    if a and b:
        differs = {e: {'original': a.get(e), 'ours': b.get(e)} for e in a if a.get(e) != b.get(e)}
        report['systeminfo_metal'] = {'differs': differs, 'equal': len(a) - len(differs)}
        print(f'  systeminfo on Metal: {len(a) - len(differs)} of {len(a)} values equal', flush=True)
        for e, d in differs.items():
            print(f'    {e}: original {json.dumps(d["original"])[:160]}, ours {json.dumps(d["ours"])[:160]}', flush=True)


def ours_env(args):
    """Ours with the game's clocks at 1/60 s a frame and, unless --content, in no-content mode
    as macos.yml draws it (a player drawing every texture at full size on the runner's Metal
    device loses the runner, ours as the original: research note §11)."""
    env = {'ONI_FIXED_FRAME_SECONDS': '0.016666668'}
    if not args.content:
        env['ONI_NO_CONTENT'] = '1'
    return env


def quality(driver):
    """The active quality level and the game's Low Res Textures pref, as the player reads them."""
    return {
        'level': value(driver, 'UnityEngine.QualitySettings.GetQualityLevel()'),
        'mipmap_limit': value(driver, 'UnityEngine.QualitySettings.globalTextureMipmapLimit'),
        'low_res_pref': value(driver, 'KPlayerPrefs.GetInt("LowResTextures")'),
    }


def colony_profile(report, save, strings, driver):
    """A fresh profile that resumes SAVE (copied into it) at the start, with STRINGS' other
    entries (indented kplayerprefs strings lines)."""
    root = profile_root(report)
    base = os.path.splitext(os.path.basename(save))[0]
    folder = os.path.join(root, 'cloud_save_files', hs.STEAM_USER, base)
    target = os.path.join(folder, base + '.sav')
    profile(root, f'strings:\n  AutoResumeSaveFile: {hs.quote(target)}\n' + strings + WINDOW, driver)
    os.makedirs(folder, exist_ok=True)
    shutil.copy(save, target)
    return root


def colony_loaded(driver, timeout):
    """Waits for the resumed colony, closes the dialogs its load opened (MOD DIFFERENCES: the
    save's mods are not the run's, as a player closes it with OK), then pauses it, so the
    captures are a still colony, and lets COLONY_FRAMES frames run."""
    deadline = time.monotonic() + timeout
    while True:
        state = driver.request('ping')
        if state.get('world') and state.get('paused') is not None:
            break
        if time.monotonic() > deadline:
            raise Failure('the colony did not load in time')
        time.sleep(1)
    soak.close_load_dialogs(driver)
    driver.request('setup.call', target='type:SpeedControlScreen::Instance', method='Pause', args=[False, False])
    driver.frames(COLONY_FRAMES)
    # A dialog raised later than the load (a mod's notice) would cover the captures as well.
    soak.close_load_dialogs(driver)


def missing_glyphs(path):
    """{character: [fonts]} of TextMeshPro's missing-character warnings in a player's log."""
    found = {}
    if os.path.exists(path):
        with open(path, encoding='utf-8', errors='replace') as f:
            for line in f:
                m = MISSING_GLYPH.search(line)
                if m and m.group(2) not in found.setdefault(m.group(1), []):
                    found[m.group(1)].append(m.group(2))
    return found


def translation_missing(ws):
    """Why the Japanese Language Pack cannot be installed from WS (None when it can): not
    downloaded there (scripts/e2e-macos/run.py --download-mods fetches and unpacks it), or the mod
    gate did not pass it. The gate reads WS itself, not its default folder."""
    folder = os.path.join(ws, JAPANESE_PACK)
    if not os.path.isdir(folder) or not os.listdir(folder):
        return f'{JAPANESE_PACK} is not in {ws} (scripts/e2e-macos/run.py --download-mods fetches it)'
    verdict = load('ws-mods').gate([JAPANESE_PACK], ws)[JAPANESE_PACK]
    if verdict.get('verdict') != 'pass':
        return f'the mod gate did not pass {JAPANESE_PACK}: {verdict.get("reason") or verdict}'
    return None


def install_translation(root, ws):
    """The Japanese Language Pack, from the unpacked Workshop folder WS after the mod gate passed
    it (translation_missing), as a Local mod of the profile."""
    wsm = load('ws-mods')
    missing = translation_missing(ws)
    if missing:
        raise Failure(missing)
    dest = os.path.join(root, 'mods', 'Local', JAPANESE_PACK)
    shutil.rmtree(dest, ignore_errors=True)
    shutil.copytree(os.path.join(ws, JAPANESE_PACK), dest)
    # In mods.json and disabled, as e2e.py's install_mods leaves a translation (KMod loads no
    # content of an enabled one and would mark it failed); the language comes from the prefs.
    yaml = os.path.join(dest, 'mod.yaml')
    text = open(yaml, encoding='utf-8-sig', errors='replace').read() if os.path.exists(yaml) else ''
    listing = os.path.join(root, 'mods', 'mods.json')
    with open(listing, encoding='utf-8') as f:
        mods = json.load(f)
    mods['mods'].insert(
        0,
        {
            'label': {
                'distribution_platform': 0,
                'id': JAPANESE_PACK,
                'title': wsm.yaml_value(text, 'title') or JAPANESE_PACK,
                'version': wsm.mono_hash(JAPANESE_PACK),
            },
            'status': 1,
            'enabled': False,
            'enabledForDlc': [],
            'crash_count': 0,
            'reinstall_path': None,
            'staticID': wsm.yaml_value(text, 'staticID') or JAPANESE_PACK,
        },
    )
    with open(listing, 'w', encoding='utf-8') as f:
        json.dump(mods, f)


TEXT_SCREENS = (
    ('priorities', 'ManagePriorities', '**/JobsTableScreen'),
    ('research', 'ManageResearch', '**/ResearchScreen/Content/ScrollRectRoot/ScrollContent'),
)


def stage_text(args, report, kinds=('original', 'ours')):
    """Each --language's main menu and colony screens by each player (module docstring)."""
    result = report.setdefault('text', {})
    for lang in args.language or []:
        strings, locale = LANGUAGES[lang]
        # Japanese needs the Workshop pack: without it (or without the gate's pass) the language
        # is skipped with the reason, and the others still run.
        skipped = translation_missing(args.ws) if lang == 'ja' else None
        if skipped:
            result[lang] = {'skipped': skipped}
            print(f'  {lang}: skipped: {skipped}', flush=True)
            continue
        for kind in kinds:
            out = os.path.join(args.out, kind)
            env = ours_env(args) if kind == 'ours' else {}
            shots = result.setdefault(lang, {}).setdefault(kind, {})

            def setup(root, lang=lang):
                if lang == 'ja':
                    install_translation(root, args.ws)

            def menu(driver, player, kind=kind, out=out, lang=lang):
                fixed_clock(driver, kind)
                main_menu(driver)
                driver.frames(MENU_FRAMES)
                return {'locale': value(driver, 'Localization.GetLocale().Code'), 'size': capture(driver, f'{lang}-menu', out), 'quality': quality(driver)}

            if 'menu' in args.text_screens:
                reset()
                root = profile_root(report)
                profile(root, strings + WINDOW, args.driver)
                setup(root)
                shots['menu'] = run_player(args, kind, f'text-{lang}-menu', menu, extra_env=env, rendered=True)
                shots['menu']['missing_glyphs'] = missing_glyphs(os.path.join(out, f'text-{lang}-menu.log'))

            def colony(driver, player, kind=kind, out=out, lang=lang):
                fixed_clock(driver, kind)
                colony_loaded(driver, args.timeout)
                got = {'locale': value(driver, 'Localization.GetLocale().Code'), 'colony': capture(driver, f'{lang}-colony', out)}
                for name, action, path in TEXT_SCREENS:
                    driver.request('ui.action', action=action)
                    driver.wait(path, 'stable', 3000)
                    driver.frames(COLONY_FRAMES)
                    got[name] = capture(driver, f'{lang}-{name}', out)
                    driver.request('ui.action', action=action)
                    driver.frames(10)
                return got

            if args.save and 'colony' in args.text_screens:
                reset()
                root = colony_profile(report, args.save, '' if lang == 'en' else strings.removeprefix('strings:\n'), args.driver)
                setup(root)
                shots['colony'] = run_player(args, kind, f'text-{lang}-colony', colony, extra_env=env, rendered=True)
                shots['colony']['missing_glyphs'] = missing_glyphs(os.path.join(out, f'text-{lang}-colony.log'))
            for name, got in shots.items():
                print(
                    f'  {kind} {lang} {name}: locale {got.get("locale")}, missing glyphs {json.dumps(got.get("missing_glyphs"))[:300]}{"; " + got["failed"] if "failed" in got else ""}',
                    flush=True,
                )
        for name in ('menu', 'colony'):
            a, b = (result[lang].get(k, {}).get(name, {}) for k in ('original', 'ours'))
            if a.get('locale') != locale or b.get('locale') != locale:
                print(f'  {lang} {name}: locale {a.get("locale")} in the original, {b.get("locale")} in ours, {locale} wanted', flush=True)


# ---------------------------------------------------------------- saves across players and platforms

# Where each player says a colony's saves go (saves-make).
SAVE_PATHS = {
    'root': 'Util.RootFolder()',
    'user_id': 'type:SaveLoader::GetUserID()',
    'cloud_prefix': 'type:SaveLoader::GetCloudSavePrefix()',
    'save_prefix': 'type:SaveLoader::GetSavePrefix()',
    'cloud_default': 'type:SaveLoader::GetCloudSavesDefault()',
    'cloud_available': 'type:SaveLoader::GetCloudSavesAvailable()',
    'active_save': 'type:SaveLoader::GetActiveSaveFilePath()',
    'colony_folder': 'type:SaveLoader::GetActiveSaveColonyFolder()',
    'autosave_folder': 'type:SaveLoader::GetActiveAutoSavePath()',
}

# A colony's facts, read before a save and after its load in the other player or platform.
FACTS = {
    'cycle': 'GameClock.Instance.GetCycle()',
    'time': 'GameClock.Instance.GetTime()',
    'duplicants': 'Components.LiveMinionIdentities.Count',
    'buildings': 'Components.BuildingCompletes.Count',
    'pickupables': 'Components.Pickupables.Count',
    'worlds': 'ClusterManager.Instance.WorldContainers.Count',
    'base_name': 'SaveGame.Instance.BaseName',
    'colony_guid': 'SaveLoader.Instance.GameInfo.colonyGuid.ToString()',
    'save_major': 'SaveLoader.Instance.GameInfo.saveMajorVersion',
    'save_minor': 'SaveLoader.Instance.GameInfo.saveMinorVersion',
}
# The clock and the pause right after a load.
FIRST_ANSWER = {
    'time': 'GameClock.Instance.GetTime()',
    'paused': 'SpeedControlScreen.Instance.IsPaused',
    'pause_count': 'SpeedControlScreen.Instance.pauseCount',
    'time_scale': 'UnityEngine.Time.timeScale',
    'frame': 'UnityEngine.Time.frameCount',
}
# Those a load must give back as the save had them.
KEPT = ('cycle', 'time', 'duplicants', 'buildings', 'worlds', 'base_name', 'colony_guid')
SAVE_TREES = ('cloud_save_files', 'save_files', 'RetiredColonies')


def facts(driver):
    return {k: value(driver, e) for k, e in FACTS.items()}


def save_tree(root):
    """The files under ROOT's save folders, ROOT-relative and sorted."""
    found = []
    for top in SAVE_TREES:
        for folder, _, files in os.walk(os.path.join(root, top)):
            found += [os.path.relpath(os.path.join(folder, f), root) for f in files]
    return sorted(found)


def wait_loaded(driver, timeout):
    deadline = time.monotonic() + timeout
    while True:
        state = driver.request('ping')
        if state.get('world') and state.get('paused') is not None:
            return
        if time.monotonic() > deadline:
            raise Failure('the colony did not load in time')
        time.sleep(1)


def pause(driver):
    driver.request('setup.call', target='type:SpeedControlScreen::Instance', method='Pause', args=[False, False])
    driver.frames(2)


def save_as(driver, player, path, out):
    """The colony saved to PATH as SaveScreen's new save does (SaveLoader.Save, the save
    pointer moved to it), waited for until the file is whole and its preview written, and
    copied to OUT."""
    offset = os.path.getsize(player.log) if os.path.exists(player.log) else 0
    started = time.monotonic()
    driver.request('setup.call', target='SaveLoader.Instance', method='Save', args=[path, False, True])
    written = soak.wait_save_written(path, player.log, offset)
    if written is None:
        raise Failure(f'{os.path.basename(path)} was not whole on disk after 300 s')
    preview = os.path.splitext(path)[0] + '.png'
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline and not os.path.exists(preview):
        time.sleep(0.5)
    os.makedirs(out, exist_ok=True)
    shutil.copy(path, os.path.join(out, os.path.basename(path)))
    return {'seconds': round(time.monotonic() - started, 1), 'bytes': os.path.getsize(path), 'preview': os.path.exists(preview)}


def resume_profile(report, save, driver, name=None):
    """A fresh profile with SAVE as its only colony, at cloud_save_files/USER/NAME/NAME.sav,
    resumed by the main menu."""
    reset()
    root = profile_root(report)
    base = name or os.path.splitext(os.path.basename(save))[0]
    folder = os.path.join(root, 'cloud_save_files', hs.STEAM_USER, base)
    target = os.path.join(folder, base + '.sav')
    profile(root, f'strings:\n  AutoResumeSaveFile: {hs.quote(target)}\n' + WINDOW, driver)
    os.makedirs(folder, exist_ok=True)
    shutil.copy(save, target)
    return root


def autosaves(root):
    return [p for p in save_tree(root) if 'auto_save' in p and p.endswith('.sav')]


def autosave(driver, root, timeout=180):
    """An autosave as the new cycle's makes it (GameClock.DoAutoSave), played until a new one is
    on disk (Game.StartDelayedSave waits for its indicator), then paused again."""
    before = len(autosaves(root))
    driver.request('setup.call', target='GameClock.Instance', method='DoAutoSave', args=[0])
    driver.request('setup.call', target='type:SpeedControlScreen::Instance', method='Unpause', args=[False])
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline and len(autosaves(root)) <= before:
        time.sleep(2)
    time.sleep(5)
    pause(driver)


def embark_and_autosave(driver, root, got, args):
    """From the Duplicant selection: embarked, the initial save waited for, SaveLoader's folders
    and the colony's facts read, then an autosave; the save files after each into GOT."""
    driver.click(driver.wait('**/MinionSelectScreen/Content/BottomContent/Buttons/ProceedButton', 'stable'))
    # The click embarks as the button does; when the screen is still up a minute later
    # (synthetic input on the drawn Mac player can miss), its own handler embarks.
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline and driver.find(path='**/MinionSelectScreen'):
        time.sleep(2)
    if driver.find(path='**/MinionSelectScreen'):
        got['embarked_by'] = 'MinionSelectScreen.OnProceed'
        driver.request('setup.call', target='all:MinionSelectScreen::[0]', method='OnProceed', args=[])
    else:
        got['embarked_by'] = 'the Proceed button'
    saves_before = sum(1 for p in save_tree(root) if p.endswith('.sav'))
    wait_loaded(driver, args.timeout)
    # The initial save (SaveLoader.InitialSave) comes once the printing pod has printed.
    deadline = time.monotonic() + 300
    while time.monotonic() < deadline and sum(1 for p in save_tree(root) if p.endswith('.sav')) <= saves_before:
        time.sleep(2)
    pause(driver)
    got['paths'] = {k: tilde(value(driver, e)) for k, e in SAVE_PATHS.items()}
    got['facts'] = facts(driver)
    got['after_initial_save'] = save_tree(root)
    try:
        autosave(driver, root)
    except hs.StageFailure as e:
        got['autosave_failed'] = str(e)[:300]
    got['after_autosave'] = save_tree(root)


OURS_ENV = {'ONI_NO_CONTENT': '1'}


def stage_saves_make(args, report, kinds=('original', 'ours')):
    """Each player on Metal (ours in no-content mode, as the captures): (1) a new colony from
    exact-worldgen's coordinate, embarked, where its saves go (SaveLoader's folders and the
    files the initial save and an autosave write); (2) SAVE (early-base) resumed, played for
    --play-seconds game seconds at speed 3 and saved as xplat-mac-KIND.sav in its colony
    folder, its facts read before the save. The saves go to OUT/saves."""
    result = report.setdefault('saves', {}).setdefault('made', {})
    out = os.path.join(args.out, 'saves')
    for kind in kinds:
        env = OURS_ENV if kind == 'ours' else {}
        reset()
        root = profile_root(report)
        profile(root, 'strings: {}\n' + WINDOW, args.driver)

        def fresh(driver, player, root=root):
            got = {'worldgen_s': new_game(driver, player, args)}
            embark_and_autosave(driver, root, got, args)
            return got

        result[kind + '_new_colony'] = got = run_player(args, kind, 'saves-new', fresh, extra_env=env, rendered=True)
        print(f'  {kind} new colony: {json.dumps(got.get("paths") or got.get("failed"))[:600]}', flush=True)
        for line in got.get('after_autosave', []):
            print(f'    {kind} file: {line}', flush=True)
        if not args.save:
            continue
        resume_profile(report, args.save, args.driver)

        def played(driver, player, kind=kind):
            wait_loaded(driver, args.timeout)
            soak.play(driver)
            start = value(driver, 'GameClock.Instance.GetTime()')
            deadline = time.monotonic() + args.timeout
            while True:
                now = value(driver, 'GameClock.Instance.GetTime()')
                if isinstance(now, (int, float)) and isinstance(start, (int, float)) and now - start >= args.play_seconds:
                    break
                if time.monotonic() > deadline:
                    raise Failure(f'{args.play_seconds} game seconds not played in time ({start} -> {now})')
                if value(driver, 'SpeedControlScreen.Instance.IsPaused') is True:
                    soak.play(driver)
                time.sleep(2)
            pause(driver)
            got = {'facts': facts(driver)}
            folder = value(driver, 'type:SaveLoader::GetActiveSaveColonyFolder()')
            got['save'] = save_as(driver, player, os.path.join(folder, f'xplat-mac-{kind}.sav'), out)
            got['facts_after_save'] = facts(driver)
            return got

        result[kind + '_played'] = got = run_player(args, kind, 'saves-played', played, extra_env=env, rendered=True)
        print(f'  {kind} played and saved: {json.dumps(got)[:600]}', flush=True)


def stage_saves_load(args, report, kinds=('original', 'ours')):
    """Each save of --load (the Linux players' saves) and of OUT/saves/xplat-mac-*.sav (this
    run's, from saves-make) resumed by each player on Metal, its facts read paused, then saved
    again at once as NAME-resaved-KIND.sav (OUT/saves) for a diff against the input."""
    result = report.setdefault('saves', {}).setdefault('loaded', {})
    out = os.path.join(args.out, 'saves')
    made = report.get('saves', {}).get('made', {})
    inputs = [os.path.abspath(p) for p in (args.load or [])]
    for kind in ('original', 'ours'):
        mine = os.path.join(out, f'xplat-mac-{kind}.sav')
        if os.path.exists(mine):
            inputs.append(mine)
    for save in inputs:
        base = os.path.splitext(os.path.basename(save))[0]
        for kind in kinds:
            env = OURS_ENV if kind == 'ours' else {}
            # A copy: the input in OUT/saves stays as it was made.
            resume_profile(report, save, args.driver, base + '-in')

            def load(driver, player, base=base, kind=kind):
                started = player.seconds()
                wait_loaded(driver, args.timeout)
                got = {'loaded_s': round(player.seconds() - started)}
                # The clock and the pause as the first answer after the load finds them, before
                # anything pauses the game (a load leaves it paused at the saved time).
                got['first_answer'] = {k: value(driver, e) for k, e in FIRST_ANSWER.items()}
                # The frames around the colony's spawn and the clock's first advances
                # (E2eDriver's LoadWatch, armed by E2E_LOAD_WATCH).
                got['load_watch'] = value(driver, 'type:E2eDriver.LoadWatch::Text')
                pause(driver)
                dismiss_errors(driver)
                got['facts'] = facts(driver)
                folder = value(driver, 'type:SaveLoader::GetActiveSaveColonyFolder()')
                got['resave'] = save_as(driver, player, os.path.join(folder, f'{base}-resaved-{kind}.sav'), out)
                return got

            got = run_player(args, kind, f'load-{base}', load, extra_env=dict(env, E2E_LOAD_WATCH='1'), rendered=True)
            for line in (got.get('load_watch') or '').splitlines()[:24]:
                print(f'    {kind} watch: {line}', flush=True)
            # Against the facts the maker read before saving (this run's own saves).
            maker = next((made.get(k + '_played', {}) for k in ('original', 'ours') if base == f'xplat-mac-{k}'), {})
            if maker.get('facts') and got.get('facts'):
                got['differs'] = {
                    f: {'saved': maker['facts'].get(f), 'loaded': got['facts'].get(f)} for f in KEPT if maker['facts'].get(f) != got['facts'].get(f)
                }
            result[f'{base} in {kind}'] = got
            print(f'  {base} in {kind}: {json.dumps({k: v for k, v in got.items() if k != "memory"})[:700]}', flush=True)


# ---------------------------------------------------------------- non-ASCII colony names (names)

# The colonies' names as a player types them (NFC): accented Latin, Vietnamese, Korean, Chinese
# and Japanese. The Linux players' saves (the fixtures xplat-name-LANG-MAKER) carry vi and ko.
NAMES = {
    'latin': 'Café Niño Glück',
    'vi': 'Thành phố Ước Mơ',
    'ko': '한국 기지',
    'zh': '家园',
    'ja': 'ニュー拠点',
}
LINUX_NAMES = ('vi', 'ko')


def form(text):
    """A name's Unicode normalization: NFC, NFD, same (neither changes it) or mixed."""
    nfc, nfd = unicodedata.is_normalized('NFC', text), unicodedata.is_normalized('NFD', text)
    return 'same' if nfc and nfd else 'NFC' if nfc else 'NFD' if nfd else 'mixed'


def described(path):
    """A path a player reported: home-relative, its file or folder name's form and, when not
    ASCII, that name's UTF-8 bytes in hex."""
    if not isinstance(path, str):
        return path
    name = os.path.basename(path.rstrip('/'))
    got = {'path': tilde(path), 'form': form(name)}
    if not name.isascii():
        got['hex'] = name.encode('utf-8', 'surrogatepass').hex()
    return got


def disk_names(root):
    """Every folder and file under ROOT's save trees as the file system stores its name (bytes,
    not the str Python would compose): root-relative, with each name's form and hex."""
    found = []
    base = os.fsencode(root)
    for top in SAVE_TREES:
        for folder, dirs, files in os.walk(os.path.join(base, top.encode())):
            for name in dirs + files:
                rel = os.path.relpath(os.path.join(folder, name), base).decode('utf-8', 'surrogateescape')
                text = name.decode('utf-8', 'surrogateescape')
                entry = {'path': rel, 'form': form(text)}
                if not name.isascii():
                    entry['hex'] = name.hex()
                found.append(entry)
    return sorted(found, key=lambda e: e['path'])


def duplicates(root):
    """Names in one folder of ROOT's save trees that differ only in normalization or case."""
    found = []
    for top in SAVE_TREES:
        for folder, dirs, files in os.walk(os.path.join(root, top)):
            seen = {}
            for name in dirs + files:
                seen.setdefault(unicodedata.normalize('NFC', name).casefold(), []).append(name)
            found += [[os.path.relpath(os.path.join(folder, n), root) for n in names] for names in seen.values() if len(names) > 1]
    return found


def call(driver, target, method, *args):
    try:
        return driver.request('setup.call', target=target, method=method, args=list(args))['value']
    except hs.StageFailure as e:
        return {'error': str(e).split(': ', 1)[-1][:200]}


def runtime_probes(driver):
    """What the runtime makes of a name in each form, against the saves on disk: the folders it
    lists, whether a path in the other form finds them, and how strings compare."""
    prefix = value(driver, 'type:SaveLoader::GetCloudSavePrefix()')
    got = {'folders': [described(p) for p in call(driver, 'type:System.IO.Directory', 'GetDirectories', prefix) or []]}
    for lang in LINUX_NAMES:
        nfc, nfd = (unicodedata.normalize(f, NAMES[lang]) for f in ('NFC', 'NFD'))
        got[lang] = {
            'Directory.Exists NFC': call(driver, 'type:System.IO.Directory', 'Exists', os.path.join(prefix, nfc)),
            'Directory.Exists NFD': call(driver, 'type:System.IO.Directory', 'Exists', os.path.join(prefix, nfd)),
            'File.Exists NFC': call(driver, 'type:System.IO.File', 'Exists', os.path.join(prefix, nfc, nfc + '.sav')),
            'File.Exists NFD': call(driver, 'type:System.IO.File', 'Exists', os.path.join(prefix, nfd, nfd + '.sav')),
            'String.Equals': call(driver, 'type:System.String', 'Equals', nfc, nfd),
            'String.Compare': call(driver, 'type:System.String', 'Compare', nfc, nfd),
            'Path.GetFileName NFD': described(call(driver, 'type:System.IO.Path', 'GetFileName', os.path.join(prefix, nfd))),
        }
    return got


def menu_texts(driver, under):
    """The non-ASCII texts shown under a UI path, with their forms."""
    shown = []
    for e in driver.request('ui.find', under=under, limit=500, hit=False)['elements']:
        text = e.get('text')
        if isinstance(text, str) and not text.isascii():
            shown.append({'text': text, 'form': form(text)})
    return shown


def press(driver, element):
    """A left click at the element's center, whatever the raycast hits there (a colony's title
    is a text in its button, which the raycast hits)."""
    center = element['center']
    driver.request('input.move', x=center['x'], y=center['y'])
    driver.frames(2)
    driver.request('input.button', button='left', down=True)
    driver.frames(2)
    driver.request('input.button', button='left', down=False)
    driver.frames(2)


def load_screen(driver):
    """The Load screen as the main menu's LOAD GAME opens it: the colony list's texts, then each
    colony's saves (its own view) by a click on its title."""
    got = {'resume': menu_texts(driver, '**/MainMenuButtons')}
    button = driver.find(text='LOAD GAME', under='**/MainMenuButtons')
    if not button:
        return dict(got, failed='no LOAD GAME button')
    driver.click(button[0])
    driver.frames(30)
    screen = driver.find(type='LoadScreen')
    if not screen:
        return dict(got, failed='no Load screen')
    under = screen[0]['path'] + '/**'
    got['colonies'] = menu_texts(driver, under)
    got['views'] = {}
    for title in [t['text'] for t in got['colonies']]:
        entry = driver.find(text=title, under=under)
        if not entry:
            continue
        press(driver, entry[0])
        driver.frames(30)
        got['views'][title] = menu_texts(driver, under)
        call(driver, 'LoadScreen.Instance', 'ShowColonyList')
        driver.frames(10)
    return got


def wait_new_game(driver, old, timeout):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        now = value(driver, 'Game.Instance')
        state = driver.request('ping')
        if (
            isinstance(now, dict)
            and now.get('id')
            and (not isinstance(old, dict) or now.get('id') != old.get('id'))
            and state.get('world')
            and state.get('paused') is not None
        ):
            return
        time.sleep(1)
    raise Failure('the colony did not load in time')


def save_to(driver, player, path):
    """SaveLoader.Save(PATH) as the pause menu's Save (the active save) or the Save screen (a
    typed name) call it, waited for until the file is whole and its preview written."""
    offset = os.path.getsize(player.log) if os.path.exists(player.log) else 0
    started = time.monotonic()
    driver.request('setup.call', target='SaveLoader.Instance', method='Save', args=[path, False, True])
    written = soak.wait_save_written(path, player.log, offset)
    time.sleep(3)
    return {'written': written is not None, 'seconds': round(time.monotonic() - started, 1)}


def list_and_load(driver, player, root, args, probes=False):
    """In the main menu: the saves SaveLoader lists, the Load screen, and (PROBES) the runtime's
    view of the names; then each colony's newest save loaded from that list as the Load button
    does, its facts read, saved again under its own path, under its name typed in NFC when the
    path holds another form, and autosaved, with the names on disk after each."""
    main_menu(driver)
    driver.frames(30)
    dismiss_errors(driver)
    got = {'before': disk_names(root)}
    entries = call(driver, 'type:SaveLoader', 'GetAllFiles', True) or []
    paths = [e.get('path') for e in entries if isinstance(e, dict)]
    got['listed'] = [described(p) for p in paths]
    if probes:
        got['probes'] = runtime_probes(driver)
    try:
        got['load_screen'] = load_screen(driver)
    except hs.StageFailure as e:
        got['load_screen'] = {'failed': str(e)[:300]}
    # The newest save of each colony folder, as the Load screen offers it first.
    colonies, seen = [], set()
    for path in paths:
        if isinstance(path, str) and 'auto_save' not in path and os.path.dirname(path) not in seen:
            seen.add(os.path.dirname(path))
            colonies.append(path)
    got['loads'] = []
    for path in colonies:
        one = {'listed': described(path)}
        got['loads'].append(one)
        try:
            old = value(driver, 'Game.Instance')
            if driver.request('ping').get('world'):
                pause(driver)
            driver.request('game.load', path=path)
            wait_new_game(driver, old, args.timeout)
            pause(driver)
            dismiss_errors(driver)
            one['facts'] = facts(driver)
            one['base_name_form'] = form(one['facts'].get('base_name') or '')
            active = value(driver, 'type:SaveLoader::GetActiveSaveFilePath()')
            one['active'] = described(active)
            one['colony_folder'] = described(value(driver, 'type:SaveLoader::GetActiveSaveColonyFolder()'))
            one['resave'] = save_to(driver, player, active)
            one['after_resave'] = disk_names(root)
            typed = os.path.join(os.path.dirname(active), unicodedata.normalize('NFC', os.path.basename(active)))
            if typed != active:
                one['typed_save'] = save_to(driver, player, typed)
                one['after_typed_save'] = disk_names(root)
            autosave(driver, root)
            one['after_autosave'] = disk_names(root)
            one['active_after'] = described(value(driver, 'type:SaveLoader::GetActiveSaveFilePath()'))
        except (hs.StageFailure, Failure) as e:
            one['failed'] = str(e)[:300]
    got['after'] = disk_names(root)
    got['duplicates'] = duplicates(root)
    got['missing_glyphs'] = missing_glyphs(player.log)
    return got


def type_colony_name(driver, name):
    """The colony's name typed into the Duplicant selection's name field (BaseNaming), as a player
    types it, and submitted."""
    naming = driver.find(type='BaseNaming')
    if not naming:
        raise Failure('no BaseNaming on the Duplicant selection')
    field = driver.find(type='TMP_InputField', under=naming[0]['path'] + '/**')
    if not field:
        raise Failure('no name field in BaseNaming')
    driver.click(field[0])
    driver.frames(5)
    path = field[0]['path']
    # The click focuses the field in some runs only (synthetic input on the drawn Mac player);
    # otherwise it is selected as the click selects it, through the event system.
    selected = value(driver, 'UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject')
    if not isinstance(selected, dict) or selected.get('name') != field[0]['name']:
        call(driver, 'UnityEngine.EventSystems.EventSystem.current', 'SetSelectedGameObject', {'$': f'ui:{path}::gameObject'})
        call(driver, f'ui:{path}::GetComponent<TMP_InputField>', 'ActivateInputField')
        driver.frames(5)
    driver.request('input.text', text=name)
    driver.request('input.submit')
    driver.frames(10)
    return {
        'base_name': value(driver, 'SaveGame.Instance.BaseName'),
        'active': described(value(driver, 'type:SaveLoader::GetActiveSaveFilePath()')),
        'field': value(driver, f'ui:{path}::GetComponent<TMP_InputField>.text'),
    }


def stage_names(args, report, kinds=('original', 'ours'), parts=('new', 'xplat')):
    """Non-ASCII colony names on the Mac (research note, "Non-ASCII colony names on macOS"), by
    each player on Metal:
    - new: a colony per NAMES entry from exact-worldgen's coordinate, its name typed on the
      Duplicant selection, embarked, saved and autosaved, all in one profile; then that profile
      listed and each colony loaded back (list_and_load);
    - xplat: the Linux players' saves (--load's xplat-name-LANG-MAKER.sav) copied in under the
      colony's name, the folder and the file, in NFC and, in another profile, in NFD, as Steam
      Cloud or a manual copy could leave them; then listed, loaded, saved again and autosaved."""
    result = report.setdefault('names', {})
    root = profile_root(report)
    for kind in kinds:
        env = OURS_ENV if kind == 'ours' else {}
        mine = result.setdefault(kind, {})
        if 'new' in parts:
            reset()
            profile(root, 'strings: {}\n' + WINDOW, args.driver)
            for lang, name in NAMES.items():

                def made(driver, player, name=name):
                    got = {'worldgen_s': new_game(driver, player, args)}
                    got['typed'] = type_colony_name(driver, name)
                    embark_and_autosave(driver, root, got, args)
                    got['disk'] = disk_names(root)
                    return got

                mine['new ' + lang] = got = run_player(args, kind, f'names-new-{lang}', made, extra_env=env, rendered=True)
                print(f'  {kind} new {lang}: {json.dumps(got.get("typed") or got.get("failed"), ensure_ascii=False)[:400]}', flush=True)
            mine['new listed'] = got = run_player(args, kind, 'names-new-list', lambda d, p: list_and_load(d, p, root, args), extra_env=env, rendered=True)
            print(f'  {kind} new colonies listed: {json.dumps(got.get("load_screen") or got.get("failed"), ensure_ascii=False)[:600]}', flush=True)
        if 'xplat' in parts:
            for maker in ('original', 'ours'):
                saves = {lang: next((p for p in args.load if os.path.basename(p) == f'xplat-name-{lang}-{maker}.sav'), None) for lang in LINUX_NAMES}
                if not all(saves.values()):
                    mine[f'linux-{maker}'] = {'failed': f'no xplat-name-*-{maker}.sav given with --load'}
                    continue
                for nf in ('NFC', 'NFD'):
                    reset()
                    profile(root, 'strings: {}\n' + WINDOW, args.driver)
                    for lang, save in saves.items():
                        name = unicodedata.normalize(nf, NAMES[lang])
                        folder = os.path.join(root, 'cloud_save_files', hs.STEAM_USER, name)
                        os.makedirs(folder, exist_ok=True)
                        shutil.copy(save, os.path.join(folder, name + '.sav'))
                    body = lambda d, p, nf=nf: list_and_load(d, p, root, args, probes=nf == 'NFD')  # noqa: E731
                    key = f'linux-{maker} {nf}'
                    mine[key] = got = run_player(args, kind, f'names-linux-{maker}-{nf}', body, extra_env=env, rendered=True)
                    print(f'  {kind} {key}: {json.dumps(got.get("after") or got.get("failed"), ensure_ascii=False)[:800]}', flush=True)


def names_summary(got):
    """What of a names run must match between the players: the names on disk and their forms
    after each step, what was listed and shown, the facts' names, duplicates and failures. The
    Duplicants' names in the colony summaries' portraits are random, so left out."""
    if not isinstance(got, dict):
        return got

    def disk(entries):
        return [(re.sub(r'/\d{5}/[^/]+_cycle_', '/NNNNN/DUPLICANT_cycle_', e['path']), e['form'], e.get('hex')) for e in entries or []]

    out = {'failed': 'failed' in got, 'duplicates': got.get('duplicates')}
    for key in ('before', 'after', 'disk'):
        if key in got:
            out[key] = disk(got[key])
    if 'listed' in got:
        out['listed'] = [(e.get('path'), e.get('form')) for e in got['listed'] if isinstance(e, dict)]
    if 'typed' in got:
        out['typed'] = {k: got['typed'].get(k) for k in ('base_name', 'active', 'field')}
    if 'probes' in got:
        # The order of a reflected Directory call is .NET's in ours (the game's own calls are
        # rewritten to Mono's order, MonoDirectoryListing), and culture-sensitive String.Compare
        # differs by design (ICU against Mono's collator; research note, "Non-ASCII colony names
        # on macOS"): both recorded only.
        probes = dict(got['probes'], folders=sorted(got['probes'].get('folders') or [], key=json.dumps))
        out['probes'] = {k: ({n: x for n, x in v.items() if n != 'String.Compare'} if isinstance(v, dict) else v) for k, v in probes.items()}
    screen = got.get('load_screen') or {}
    out['load_screen'] = {k: screen.get(k) for k in ('colonies', 'views', 'failed')}
    out['loads'] = [
        {
            k: (disk(v) if k.startswith('after') else v)
            for k, v in one.items()
            if k in ('listed', 'active', 'colony_folder', 'active_after', 'base_name_form', 'failed') or k.startswith('after')
        }
        | {'base_name': (one.get('facts') or {}).get('base_name')}
        for one in got.get('loads') or []
    ]
    return out


def names_problems(report):
    found = []
    names = report.get('names', {})
    a, b = names.get('original', {}), names.get('ours', {})
    for key in sorted(set(a) | set(b)):
        if key not in a or key not in b:
            continue
        x, y = names_summary(a[key]), names_summary(b[key])
        for field in sorted(set(x) | set(y)):
            if x.get(field) != y.get(field):
                found.append(
                    f'names {key} {field}: original {json.dumps(x.get(field), ensure_ascii=False)[:300]}, ours {json.dumps(y.get(field), ensure_ascii=False)[:300]}'
                )
        if y.get('duplicates'):
            found.append(f'names {key}: ours left names differing only in form or case: {y["duplicates"]}')
    return found


def log_tail(path, limit):
    """The last LIMIT lines of a player's log, each cut to 300 characters."""
    if not os.path.exists(path):
        return ['(no log)']
    with open(path, encoding='utf-8', errors='replace') as f:
        lines = f.read().splitlines()
    return [tilde(line[:300]) for line in lines[-limit:]]


def crash_report(since):
    """The newest crash report macOS wrote after SINCE (~/Library/Logs/DiagnosticReports, .ips: a
    JSON header line, then a JSON body): the exception, and the crashed thread's first frames as
    image + symbol or offset. None when there is none."""
    folder = os.path.join(HOME, 'Library', 'Logs', 'DiagnosticReports')
    try:
        names = [os.path.join(folder, n) for n in os.listdir(folder) if n.endswith('.ips')]
    except OSError:
        return None
    names = sorted((p for p in names if os.path.getmtime(p) >= since - 1), key=os.path.getmtime)
    if not names:
        return None
    try:
        with open(names[-1], encoding='utf-8', errors='replace') as f:
            header, _, body = f.read().partition('\n')
        head, report = json.loads(header), json.loads(body)
    except (OSError, ValueError):
        return {'file': os.path.basename(names[-1]), 'error': 'not read'}
    images = report.get('usedImages', [])
    frames = []
    for thread in report.get('threads', []):
        if thread.get('triggered'):
            for fr in thread.get('frames', [])[:25]:
                i = fr.get('imageIndex')
                image = images[i].get('name', '?') if isinstance(i, int) and i < len(images) else '?'
                frames.append(f'{image} {fr.get("symbol") or hex(fr.get("imageOffset", 0))}')
    return {
        'process': head.get('app_name') or report.get('procName'),
        'exception': report.get('exception'),
        'termination': report.get('termination', {}).get('indicator'),
        'frames': frames,
    }


def log_digest(path, limit=120, errors_only=False):
    """The lines of a player's log that tell how it started and failed: errors, exceptions, the
    graphics device, Steam and crashes (no game content), at most LIMIT."""
    if not os.path.exists(path):
        return ['(no log)']
    wanted = re.compile(
        r'rror|xception|Crash|Abort|signal' if errors_only else r'rror|xception|Metal|GfxDevice|Graphics|Renderer|Crash|Steam|Mono|Initiali|Abort|signal', re.I
    )
    lines = []
    with open(path, encoding='utf-8', errors='replace') as f:
        for line in f:
            if wanted.search(line):
                lines.append(tilde(line.rstrip()[:300]))
                if len(lines) >= limit:
                    break
    return lines


# ---------------------------------------------------------------- the Workshop loader mod

# Where Moono's loader installs on a Mac (ItemInstall.DefaultRoot: no ONI_MOONO_INSTALL_ROOT).
MOONO_ROOT = os.path.join(SUPPORT, 'oni-moono', 'versioned')
DIALOG = '**/MoonoDialog'
INSTALL = 'Install & copy launch option'


def item_version(item):
    with open(os.path.join(item, 'moono.json'), encoding='utf-8') as f:
        return json.load(f)['version']


def loader_profile(report, item, driver):
    """A fresh profile with Moono's Workshop item as a Local mod (mods/Local/Moono, enabled), as
    e2e.py's `moono_item` installs it for the original, and E2eDriver; no install of Moono yet."""
    reset()
    shutil.rmtree(os.path.dirname(MOONO_ROOT), ignore_errors=True)
    root = profile_root(report)
    profile(root, 'strings: {}\n' + WINDOW, driver)
    local = os.path.join(root, 'mods', 'Local', 'Moono')
    shutil.copytree(item, local)
    with open(os.path.join(local, 'mod.yaml'), 'w') as f:
        f.write('title: "Moono"\ndescription: "Moono\'s Workshop item, laid out from the Mac archive for a test"\nstaticID: MoonoItem\n')
    mods = os.path.join(root, 'mods', 'mods.json')
    with open(mods) as f:
        listed = json.load(f)
    listed['mods'].append(
        {
            'label': {'distribution_platform': 0, 'id': 'Moono', 'title': 'Moono', 'version': load('ws-mods').mono_hash('Moono')},
            'status': 1,
            'enabled': True,
            'enabledForDlc': ['', 'EXPANSION1_ID'],
            'crash_count': 0,
            'reinstall_path': None,
            'staticID': 'MoonoItem',
        }
    )
    with open(mods, 'w') as f:
        json.dump(listed, f)
    return local


def menu_shown(driver, seconds=600):
    """Until the main menu's buttons exist, by the clock (frames run slow while it loads)."""
    deadline = time.monotonic() + seconds
    while True:
        try:
            return driver.wait('**/MainMenuButtons', 'exists', 3000)
        except hs.StageFailure as e:
            if 'timeout' not in str(e) or time.monotonic() > deadline:
                raise


def past_video(driver):
    """The intro video of a first start closed with its close button, as a player does (or
    through VideoScreen.Stop, as main_menu, when it has none)."""
    if driver.find(path='**/VideoScreen/CloseButton'):
        driver.click(driver.wait('**/VideoScreen/CloseButton', 'stable', 3000))
    elif driver.find(path='**/VideoScreen'):
        driver.request('setup.call', target='type:VideoScreen::Instance', method='Stop', args=[])
    if driver.find(path='**/VideoScreen'):
        driver.wait('**/VideoScreen', 'gone', 600)


def text_of(driver, path):
    found = driver.find(path=path)
    return found[0].get('text') if found else None


def click_text(driver, text, under=DIALOG):
    found = driver.find(text=text, under=under)
    if not found:
        raise Failure(f'no "{text}" under {under}')
    driver.click(found[0])


def wait_text(driver, path, want, seconds=300):
    """Until PATH's text is WANT, by the clock (the install hashes about 120 MB off the main
    thread); a failed install's error fails at once."""
    deadline = time.monotonic() + seconds
    while True:
        try:
            return driver.wait(path, 'text', 600, value=want)
        except hs.StageFailure as e:
            if 'timeout' not in str(e) or time.monotonic() > deadline:
                raise
        if want != "COULDN'T INSTALL MOONO" and text_of(driver, DIALOG + '/**/Header/Label') == "COULDN'T INSTALL MOONO":
            raise Failure(f'the install failed: {text_of(driver, DIALOG + "/**/Reason")} ({text_of(driver, DIALOG + "/**/Details")})')


def expect_texts(driver, wanted, problems, where):
    """Each PATH's text against its value (exact, or ~substring); a difference is a problem."""
    got = {}
    for path, want in wanted.items():
        text = text_of(driver, DIALOG + '/**/' + path)
        got[path] = text
        ok = text is not None and (want[1:] in text if want.startswith('~') else text == want)
        if not ok:
            problems.append(f'{where}: {path} says {json.dumps(text, ensure_ascii=False)}, not {json.dumps(want, ensure_ascii=False)}')
    return got


def loader_lines(log):
    """The loader's own lines of the player's log, the home written as ~."""
    if not os.path.exists(log):
        return []
    with open(log, encoding='utf-8', errors='replace') as f:
        return [tilde(line.rstrip()) for line in f if '[MoonoLoader]' in line]


def quarantined(path):
    out = subprocess.run(['xattr', '-r', path], capture_output=True, text=True).stdout
    return sum('com.apple.quarantine' in line for line in out.splitlines())


def clipboard():
    try:
        return subprocess.run(['pbpaste'], capture_output=True, text=True, timeout=10).stdout
    except (OSError, subprocess.TimeoutExpired) as e:
        return {'error': str(e)}


def check_install(version, item, line, problems):
    """The versioned install the loader made: the version's player and the entry point
    executable, the state naming the version and the item, no quarantine."""
    root = MOONO_ROOT
    facts = {'root': tilde(root)}
    for name, path in (('entry point', os.path.join(root, 'OniMoono')), ('player', os.path.join(root, 'player', version, 'OniMoono'))):
        facts[name] = os.access(path, os.X_OK)
        if not facts[name]:
            problems.append(f'no executable {name} at {tilde(path)}')
    for name, want in (('current', version), ('source', item)):
        path = os.path.join(root, 'state', name)
        got = open(path).read().strip() if os.path.exists(path) else None
        facts['state ' + name] = tilde(got)
        if got != want:
            problems.append(f'state/{name} is {tilde(got)!r}, not {tilde(want)!r}')
    facts['quarantined'] = quarantined(root) if os.path.isdir(root) else None
    if facts['quarantined']:
        problems.append(f'{facts["quarantined"]} quarantined files in the install')
    want = f'"{os.path.join(root, "OniMoono")}" -- %command%'
    facts['launch option'] = tilde(line)
    if line != want:
        problems.append(f'the line copied is {tilde(line)!r}, not {tilde(want)!r}')
    return facts


def stage_loader(args, report):
    """Moono's Workshop item (--item, its osx-arm64/ laid out from the Mac archive) as a Local
    mod in Klei's Mac game: at the main menu the loader's dialog, its Install & copy launch
    option pressed, and the versioned install it makes in ~/Library/Application Support."""
    if not args.item:
        raise SystemExit('mac-original: the loader stages need --item')
    version = item_version(args.item)
    result = report['loader'] = {'version': version}
    problems = result['problems'] = []
    local = loader_profile(report, args.item, args.driver)
    out = os.path.join(args.out, 'original')

    def body(driver, player):
        got = {}
        menu_shown(driver)
        past_video(driver)
        driver.wait(DIALOG, 'stable', 1200)
        dismiss_errors(driver)
        got['platform'] = value(driver, 'type:MoonoLoader.Loader::Platform')
        got['asked'] = expect_texts(
            driver,
            {
                'Header/Label': 'Play with Moono?',
                'Step1': '1. Click Install & copy launch option to install Moono and copy:',
                'LaunchOption/**/Text': '~OniMoono" -- %command%',
                'LeftButton_Prefab/Text': 'Not now',
                'RightButton_Prefab/Text': INSTALL,
            },
            problems,
            'the dialog',
        )
        capture(driver, 'loader-asked', out)
        click_text(driver, INSTALL)
        wait_text(driver, DIALOG + '/**/RightButton_Prefab/Text', 'Close game')
        got['installed'] = expect_texts(driver, {'Step1': '1. Moono installed. Launch option copied.'}, problems, 'installed')
        capture(driver, 'loader-installed', out)
        got['copied'] = value(driver, 'type:MoonoLoader.MoonoDialog::LastCopied')
        got['clipboard'] = clipboard()
        click_text(driver, 'Not now')
        driver.wait(DIALOG, 'gone', 600)
        return got

    got = run_player(args, 'original', 'loader', body, rendered=True)
    lines = loader_lines(os.path.join(out, 'loader.log'))
    result.update(got, log=lines)
    if 'failed' in got:
        problems.append(got['failed'][:300])
        return
    if got.get('platform') != 'osx-arm64':
        problems.append(f'the loader took the {got.get("platform")} player, not osx-arm64')
    if not any(re.search(r'\[MoonoLoader\] loaded from .*/mods/Local/Moono/? \(osx-arm64\)', line) for line in lines):
        problems.append('no "[MoonoLoader] loaded from …/mods/Local/Moono (osx-arm64)" line')
    line = got.get('copied') if isinstance(got.get('copied'), str) else None
    if not line or not any(f'[MoonoLoader] Moono {version} installed in {tilde(MOONO_ROOT)}; launch option copied: {tilde(line)}' in x for x in lines):
        problems.append(f'no "Moono {version} installed in {tilde(MOONO_ROOT)}; launch option copied" line')
    if got.get('clipboard') != line:
        problems.append(f'the clipboard holds {tilde(got.get("clipboard"))!r}, not the line copied')
    result['install'] = check_install(version, local, line, problems)
    print(f'  loader: platform {got.get("platform")}, {json.dumps(result["install"], ensure_ascii=False)}')
    for p in problems:
        print(f'    {p}')


def stage_loader_errors(args, report):
    """The item again with the loader's test hook failing two installs: a permission error with
    Try again, then a version without this platform's files (its details name osx-arm64) with OK
    alone; the Mods screen's Play with Moono button shows the dialog again, and the third install
    succeeds."""
    if not args.item:
        raise SystemExit('mac-original: the loader stages need --item')
    version = item_version(args.item)
    result = report['loader_errors'] = {}
    problems = result['problems'] = []
    local = loader_profile(report, args.item, args.driver)
    out = os.path.join(args.out, 'original')

    def body(driver, player):
        got = {}
        menu_shown(driver)
        past_video(driver)
        driver.wait(DIALOG, 'stable', 1200)
        dismiss_errors(driver)
        click_text(driver, INSTALL)
        wait_text(driver, DIALOG + '/**/Reason', "Moono can't write to its install folder.", 60)
        got['permission'] = expect_texts(
            driver, {'Header/Label': "COULDN'T INSTALL MOONO", 'LeftButton_Prefab/Text': 'OK', 'RightButton_Prefab/Text': 'Try again'}, problems, 'permission'
        )
        capture(driver, 'loader-permission', out)
        click_text(driver, 'Try again')
        wait_text(driver, DIALOG + '/**/Reason', 'This version of Moono has no files for your system.', 60)
        got['no-player'] = expect_texts(driver, {'Details': '~has no osx-arm64 player', 'RightButton_Prefab/Text': 'OK'}, problems, 'no player')
        capture(driver, 'loader-no-player', out)
        click_text(driver, 'OK')
        driver.wait(DIALOG, 'gone', 600)
        click_text(driver, 'MODS', '**/MainMenuButtons')
        driver.wait('**/ModsScreen/Panel', 'stable', 600)
        driver.click(driver.wait('**/ModsScreen/**/Content/Moono/**/MoonoButton', 'stable', 600))
        driver.wait(DIALOG, 'stable', 600)
        click_text(driver, INSTALL)
        wait_text(driver, DIALOG + '/**/RightButton_Prefab/Text', 'Close game')
        capture(driver, 'loader-retried', out)
        got['copied'] = value(driver, 'type:MoonoLoader.MoonoDialog::LastCopied')
        click_text(driver, 'Not now')
        driver.wait(DIALOG, 'gone', 600)
        return got

    got = run_player(args, 'original', 'loader-errors', body, rendered=True, extra_env={'ONI_MOONO_LOADER_TEST_FAILURE': 'permission,no-player'})
    lines = loader_lines(os.path.join(out, 'loader-errors.log'))
    result.update(got, log=lines)
    if 'failed' in got:
        problems.append(got['failed'][:300])
        return
    for pattern in (
        r'not installed \(Permission\): Access to the path .* is denied\.',
        r'not installed \(NoPlayer\): version \S+ has no osx-arm64 player',
        rf'Moono {re.escape(version)} installed in ',
    ):
        if not any(re.search(pattern, x) for x in lines):
            problems.append(f'no log line matching {pattern}')
    result['install'] = check_install(version, local, got.get('copied'), problems)
    print(f'  loader-errors: {len(problems)} problems')
    for p in problems:
        print(f'    {p}')


def stage_loader_no_player(args, report):
    """An item without osx-arm64/ (a version from before the Mac player): the loader says there
    is nothing to do, no dialog shows, and nothing is installed."""
    if not args.item:
        raise SystemExit('mac-original: the loader stages need --item')
    result = report['loader_no_player'] = {}
    problems = result['problems'] = []
    item = os.path.join(args.out, 'item-no-osx-arm64')
    shutil.rmtree(item, ignore_errors=True)
    shutil.copytree(args.item, item, ignore=lambda at, names: ['osx-arm64'] if at == args.item else [])
    with open(os.path.join(item, 'moono.json'), encoding='utf-8') as f:
        info = json.load(f)
    if info.get('platforms', {}).pop('osx-arm64', None) is None:
        raise SystemExit('mac-original: the item has no osx-arm64 player to leave out')
    with open(os.path.join(item, 'moono.json'), 'w', encoding='utf-8') as f:
        json.dump(info, f, indent=2)
    loader_profile(report, item, args.driver)
    shutil.rmtree(item, ignore_errors=True)

    def body(driver, player):
        menu_shown(driver)
        past_video(driver)
        driver.wait('**/MainMenuButtons', 'stable', 1200)
        dismiss_errors(driver)
        driver.frames(120)
        return {'dialog': bool(driver.find(path=DIALOG))}

    got = run_player(args, 'original', 'loader-no-player', body, rendered=True)
    lines = loader_lines(os.path.join(args.out, 'original', 'loader-no-player.log'))
    result.update(got, log=lines)
    if 'failed' in got:
        problems.append(got['failed'][:300])
        return
    if got.get('dialog'):
        problems.append('the dialog showed for an item without osx-arm64/')
    if not any('[MoonoLoader] no Moono player for osx-arm64 in this version: nothing to do' in x for x in lines):
        problems.append('no "no Moono player for osx-arm64 in this version: nothing to do" line')
    if os.path.exists(os.path.dirname(MOONO_ROOT)):
        problems.append('an install folder was made')
    print(f'  loader-no-player: {len(problems)} problems')
    for p in problems:
        print(f'    {p}')


def probe(args, report, mode):
    """The original started once, in batch mode without graphics or drawn on Metal, with the
    driver in both candidate profile folders: whether it reaches the main menu, and a digest of
    its log. Each mode runs in a CI step of its own with the report uploaded after it, as a run
    that loses the runner leaves nothing else."""
    reset()
    for root in (NEW, LEGACY):
        profile(root, 'strings: {}\n' + WINDOW, args.driver)
    rendered = mode != 'batch'

    def body(driver, player):
        got = {'ping': driver.request('ping')}
        got.update(
            {e: tilde(value(driver, e)) for e in PATH_VALUES + ['UnityEngine.SystemInfo.graphicsDeviceType', 'UnityEngine.SystemInfo.graphicsDeviceName']}
        )
        try:
            main_menu(driver)
            got['main_menu'] = f'{player.seconds():.0f} s'
        except hs.StageFailure as e:
            got['main_menu'] = str(e)
        return got

    got = run_player(args, 'original', 'probe-' + mode, body, timeout=600, rendered=rendered, extra_args=['-force-metal'] if rendered else [])
    got['log'] = log_digest(os.path.join(args.out, 'original', f'probe-{mode}.log'))
    report.setdefault('probe', {})[mode] = got
    print(f'  probe {mode}: {json.dumps({k: v for k, v in got.items() if k != "log"})[:600]}', flush=True)
    for line in got['log'][:60]:
        print(f'    log: {line}', flush=True)


def problems(report):
    """Where ours differs from the original in what the report holds, as lines (the verdict)."""
    found = []
    for key in ('loader', 'loader_errors', 'loader_no_player'):
        found.extend(f'{key.replace("_", "-")}: {p}' for p in report.get(key, {}).get('problems', []))
    paths = report.get('paths', {})
    if 'original' in paths and 'ours' in paths:
        a, b = paths['original'], paths['ours']
        made = lambda run: sorted(k for k in ('new', 'legacy') if k in run.get('made', {}))  # noqa: E731
        if 'fresh' in a and 'fresh' in b and made(a['fresh']) != made(b['fresh']):
            found.append(f'paths: a new home gets {made(a["fresh"])} in the original, {made(b["fresh"])} in ours')
        for case in ('legacy', 'new', 'both'):
            for e in ('UnityEngine.Application.persistentDataPath', 'UnityEngine.Application.temporaryCachePath'):
                x, y = a.get(case, {}).get(e), b.get(case, {}).get(e)
                if x and y and x != y:
                    found.append(f'paths {case}: {e.rsplit(".", 1)[1]} {x} in the original, {y} in ours')
    prefs = report.get('prefs', {})
    for what, bad in prefs.get('checks', {}).items():
        if bad:
            found.append(f'prefs: {what}: {json.dumps(bad, ensure_ascii=False)}')
    for name, st in prefs.get('storage', {}).items():
        if st.get('original') != st.get('ours'):
            found.append(f'prefs storage {name}: {st.get("original")} in the original, {st.get("ours")} in ours')
    # Ours draws exact-worldgen's maps on arm64 (headless-smoke's worldgen stage), so the
    # original drawing others is a difference.
    w = report.get('worldgen')
    if w and (w.get('failed') or w.get('equal') != w.get('worlds')):
        found.append(f'worldgen: {w.get("equal")} of {w.get("worlds")} worlds as exact-worldgen\'s{" (" + w["failed"][:200] + ")" if w.get("failed") else ""}')
    for kind, shots in report.get('captures', {}).items():
        for name, got in shots.items():
            if 'failed' in got:
                found.append(f'captures: {kind} {name}: {got["failed"][:200]}')
    for lang, players in report.get('text', {}).items():
        locale = LANGUAGES[lang][1]
        for kind, runs in players.items():
            for name, got in runs.items():
                if 'failed' in got:
                    found.append(f'text {lang}: {kind} {name}: {got["failed"][:200]}')
                elif locale is not None and got.get('locale') != locale:
                    found.append(f'text {lang}: {kind} {name}: locale {got.get("locale")}, not {locale}')
        a, b = players.get('original', {}), players.get('ours', {})
        for name in set(a) & set(b):
            x, y = a[name].get('missing_glyphs') or {}, b[name].get('missing_glyphs') or {}
            if set(y) - set(x):
                found.append(f'text {lang} {name}: ours misses {sorted(set(y) - set(x))[:20]}, the original does not')
    saves = report.get('saves', {})
    for name, got in {**saves.get('made', {}), **saves.get('loaded', {})}.items():
        if 'failed' in got:
            found.append(f'saves: {name}: {got["failed"][:200]}')
        for fact, d in got.get('differs', {}).items():
            found.append(f'saves: {name}: {fact} saved as {d["saved"]}, loaded as {d["loaded"]}')
    found += names_problems(report)
    layouts = {k: normalized_layout(saves.get('made', {}).get(k + '_new_colony', {})) for k in ('original', 'ours')}
    if all(layouts.values()) and layouts['original'] != layouts['ours']:
        found.append(f'saves layout: the original writes {layouts["original"]}, ours {layouts["ours"]}')
    return found


def normalized_layout(got):
    """A new colony's save files and SaveLoader's folders with the colony's name and the Steam
    user written as COLONY and USER and the portraits' Duplicant as DUPLICANT (the names are
    random), or None."""
    name = (got.get('facts') or {}).get('base_name')
    if not isinstance(name, str) or 'after_autosave' not in got:
        return None

    def norm(text):
        if not isinstance(text, str):
            return text
        # The colony summary's portraits are named after a Duplicant, random as the colony's name.
        text = re.sub(r'/\d{5}/[^/]+_cycle_', '/NNNNN/DUPLICANT_cycle_', text)
        return text.replace(name, 'COLONY').replace(hs.STEAM_USER, 'USER')

    return {'files': [norm(p) for p in got['after_autosave']], 'paths': {k: norm(v) for k, v in got.get('paths', {}).items()}}


STAGES = {
    'probe-batch': lambda args, report: probe(args, report, 'batch'),
    'probe-rendered': lambda args, report: probe(args, report, 'rendered'),
    'paths': stage_paths,
    'paths-original': lambda args, report: stage_paths(args, report, ('original',)),
    'paths-ours': lambda args, report: stage_paths(args, report, ('ours',)),
    'prefs': stage_prefs,
    'systeminfo': stage_systeminfo,
    'worldgen': stage_worldgen,
    'captures': stage_captures,
    'captures-ours': lambda args, report: stage_captures(args, report, ('ours',)),
    'captures-original': lambda args, report: stage_captures(args, report, ('original',)),
    'text': stage_text,
    'text-ours': lambda args, report: stage_text(args, report, ('ours',)),
    'text-original': lambda args, report: stage_text(args, report, ('original',)),
    'saves-make': stage_saves_make,
    'saves-make-ours': lambda args, report: stage_saves_make(args, report, ('ours',)),
    'saves-make-original': lambda args, report: stage_saves_make(args, report, ('original',)),
    'saves-load': stage_saves_load,
    'names': stage_names,
    'names-original': lambda args, report: stage_names(args, report, ('original',)),
    'names-ours': lambda args, report: stage_names(args, report, ('ours',)),
    'names-new-original': lambda args, report: stage_names(args, report, ('original',), ('new',)),
    'names-new-ours': lambda args, report: stage_names(args, report, ('ours',), ('new',)),
    'names-xplat-original': lambda args, report: stage_names(args, report, ('original',), ('xplat',)),
    'names-xplat-ours': lambda args, report: stage_names(args, report, ('ours',), ('xplat',)),
    'loader-errors': stage_loader_errors,
    'loader-no-player': stage_loader_no_player,
    'loader': stage_loader,
}


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    sub = parser.add_subparsers(dest='command', required=True)
    p = sub.add_parser('prepare')
    p.add_argument('--app', required=True)
    p.add_argument('--steam', required=True)
    r = sub.add_parser('run')
    r.add_argument('--app', required=True, help='the original player\'s OxygenNotIncluded.app')
    r.add_argument('--steam', required=True, help='the DLC-owning Steam double (tools/SteamStub/build.sh --dlc)')
    r.add_argument('--driver', required=True, help='the folder of the E2eDriver.dll build')
    r.add_argument('--player', required=True, help="our osx-arm64 player's executable")
    r.add_argument('--save')
    r.add_argument('--late-save')
    r.add_argument('--out', required=True)
    r.add_argument('--stage', action='append', choices=list(STAGES))
    r.add_argument('--load', action='append', help='a save for saves-load and names (more than one: repeat)')
    r.add_argument('--play-seconds', type=float, default=300, help='game seconds saves-make plays before its save')
    r.add_argument('--timeout', type=int, default=900, help='seconds a player run may take')
    r.add_argument('--quality', type=int, help='the Unity quality level both players start at (1: Low Res Textures)')
    r.add_argument('--mipmap-limit', type=int, help='QualitySettings.globalTextureMipmapLimit set as soon as the driver answers')
    r.add_argument('--content', action='store_true', help='ours draws the bundle\'s textures (no ONI_NO_CONTENT)')
    r.add_argument('--language', action='append', choices=list(LANGUAGES), help='the text stage\'s languages')
    r.add_argument('--text-screens', default='menu,colony', help="the text stage's runs: menu, colony or both")
    r.add_argument('--item', help="the loader stages' Moono Workshop item (scripts/workshop-item.py --platforms osx-arm64)")
    r.add_argument('--ws', default=os.path.join(ROOT, 'out', 'ws'), help='unpacked Workshop mods (the Japanese Language Pack)')
    r.add_argument('--scratch-mac', action='store_true', help='allow a run outside CI (it deletes the game\'s folders in this home)')
    args = parser.parse_args()
    if sys.platform != 'darwin':
        sys.exit('mac-original: macOS only')
    if args.command == 'prepare':
        prepare(os.path.abspath(args.app), os.path.abspath(args.steam))
        return
    if os.environ.get('GITHUB_ACTIONS') != 'true' and not args.scratch_mac:
        sys.exit("mac-original: this deletes the game's folders and user defaults in this home; outside CI, pass --scratch-mac")
    global QUALITY, WINDOW
    if args.quality is not None:
        QUALITY = args.quality
        WINDOW += f'  LowResTextures: {args.quality}\n'
    for name in ('app', 'steam', 'driver', 'player', 'save', 'late_save', 'out', 'ws', 'item'):
        if getattr(args, name):
            setattr(args, name, os.path.abspath(getattr(args, name)))
    args.load = [os.path.abspath(p) for p in args.load or []]
    os.makedirs(args.out, exist_ok=True)
    report_path = os.path.join(args.out, 'report.json')
    report = {}
    if os.path.exists(report_path):
        with open(report_path, encoding='utf-8') as f:
            report = json.load(f)
    for name in args.stage or [n for n in STAGES if not n.startswith(('saves', 'names', 'loader'))]:
        print(f'== {name}')
        try:
            STAGES[name](args, report)
        finally:
            if ERRORS_SEEN:
                report.setdefault('error_dialogs', {})[name] = list(ERRORS_SEEN)
                for e in ERRORS_SEEN:
                    print(f'  error dialog: {json.dumps(e)[:400]}', flush=True)
                ERRORS_SEEN.clear()
            with open(report_path, 'w', encoding='utf-8') as f:
                json.dump(report, f, indent=1, ensure_ascii=False)
    reset()
    found = problems(report)
    for line in found:
        print(f'DIFFERS {line}', flush=True)
    if found:
        sys.exit(1)


if __name__ == '__main__':
    main()
