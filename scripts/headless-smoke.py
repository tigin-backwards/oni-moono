#!/usr/bin/env python3
"""A headless smoke run of the player, for machines without the e2e harness (scripts/e2e.py
needs systemd and Xvfb): the macOS workflow. Two stages, each a fresh run home:

  headless-smoke.py --player EXE --game DIR --steam LIB --driver DIR --save SAVE --out DIR [--stage all|worldgen|load]
                    [--launch-option]

- worldgen: from the launch scene to a new colony, driven as tests/e2e/exact-worldgen.yaml is,
  with E2eDriver (tools/E2eDriver, a mod: its JSON-lines socket and its synthetic input, as a
  headless player has no window to send input to): the main menu's NEW GAME, Standard game,
  Classic style, the coordinate V-SNDST-C-12345-0-0-0 typed into the seed field, Launch; worldgen
  runs all eight worlds through the settling simulation and the colony loads, up to the
  Duplicant selection. Passes when the selection's Proceed button shows, with no exception or
  error signature. The worlds' hashes (E2eDriver's Worldgen::Lines) are compared with the
  spec's, which are the original Linux and Windows player's: printed, never a failure (the
  original on another CPU may draw other maps; ARCHITECTURE D25).
- load: SAVE as the profile's only colony, resumed by the main menu (KPlayerPrefs'
  AutoResumeSaveFile, as scripts/windows-run-home.sh does), and the game's own
  `devQuitAfterLoadingSave` (settings.yml beside the data folder, read by
  Klei.GenericGameSettings; docs/research/runtime.md §4.5) quitting once it has loaded
  (PerformanceCaptureMonitor.FinishedLoadingSave: exit code 1 when the crash reporter saw an
  error). Passes on exit code 0 with no signature.

The game's `devAutoWorldGen` setting cannot stand in for the menus: it starts worldgen before
any screen has set the coordinate, and CustomGameSettings.GetCurrentWorldgenSeed throws on the
empty seed (in either player).

--launch-option starts the player as Steam's launch options `"EXE" -- %command%` do, the game's
executable (the bundle's Contents/MacOS/Oxygen Not Included on macOS) after `--`, in place of
--game: the form setup.sh and the loader mod give (.github/workflows/macos-package.yml).

Signatures are scripts/qa-tools.py's, against the build's budget (ci/game-tests/budget/BUILD.txt,
as scripts/ci-game-tests.sh checks the Linux runs). settings.yml is written into the game folder
(the game reads it there), so DIR must be a copy of the game's own. The run's files stay in
--out; only verdicts and normalized signature lines are printed (CI logs are public, the game's
data is not). Not part of the product."""

import argparse
import json
import os
import re
import shutil
import signal
import socket
import subprocess
import sys
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
COMPANY, PRODUCT = 'Klei', 'Oxygen Not Included'
# The Steam double's user (tools/SteamStub/gen.py), whose cloud saves folder the game uses.
STEAM_USER = '76561197960265729'
SEED = 'V-SNDST-C-12345-0-0-0'
SPEC = os.path.join(ROOT, 'tests', 'e2e', 'exact-worldgen.yaml')
# The Mono string hash of the folder name E2eDriver: a local mod's mods.json version
# (tools/E2eDriver/README.md).
DRIVER_VERSION = 1399985550
DRIVER_PORT = 8797


class StageFailure(Exception):
    pass


def game_root(game):
    """The folder settings.yml goes in: the parent of Application.dataPath (the data folder on
    Linux and Windows, the bundle's Contents on macOS), as GenericGameSettings reads it."""
    if os.path.isdir(os.path.join(game, 'OxygenNotIncluded_Data')):
        return game
    if game.rstrip('/').endswith('.app'):
        return game
    apps = [a for a in os.listdir(game) if a.endswith('.app')]
    if len(apps) != 1:
        sys.exit(f'headless-smoke: no game in {game}')
    return os.path.join(game, apps[0])


def game_executable(game):
    """What Steam's %command% names: the bundle's executable on macOS, else OxygenNotIncluded."""
    root = game_root(game)
    if root.rstrip('/').endswith('.app'):
        return os.path.join(root, 'Contents', 'MacOS', PRODUCT)
    return os.path.join(root, 'OxygenNotIncluded')


def profile(home):
    """Util.RootFolder under a run home: Application.persistentDataPath on Linux and macOS (the
    host's Paths). On macOS unity.Klei.Oxygen Not Included, which a home without
    Klei/Oxygen Not Included gets, as the original's (OniMoono.Engine.Platform.MacUserFolders)."""
    if sys.platform == 'darwin':
        return os.path.join(home, 'Library', 'Application Support', f'unity.{COMPANY}.{PRODUCT}')
    return os.path.join(home, 'config', 'unity3d', COMPANY, PRODUCT)


def quote(text):
    return "'" + text.replace("'", "''") + "'"


def prepare(home, prefs, driver=None):
    """A fresh run home's game profile: no data collection (no crash report goes to Klei's
    server from a test run, as in scripts/e2e.py), KPlayerPrefs PREFS with the master volume at
    0, and E2eDriver installed and enabled from the folder DRIVER."""
    shutil.rmtree(home, ignore_errors=True)
    root = profile(home)
    agreements = os.path.join(root, 'Agreements', 'OxygenNotIncluded')
    os.makedirs(agreements)
    with open(os.path.join(agreements, 'kprivacyprefs.yaml'), 'w') as f:
        f.write('disableDataCollection: true\n')
    with open(os.path.join(root, 'kplayerprefs.yaml'), 'w') as f:
        f.write(prefs + 'floats:\n  Volume_Master: 0\n')
    if driver:
        dest = os.path.join(root, 'mods', 'Local', 'E2eDriver')
        os.makedirs(dest)
        shutil.copy(os.path.join(driver, 'E2eDriver.dll'), dest)
        for name in ('mod.yaml', 'mod_info.yaml'):
            shutil.copy(os.path.join(ROOT, 'tools', 'E2eDriver', name), dest)
        entry = {
            'label': {'distribution_platform': 0, 'id': 'E2eDriver', 'title': 'E2eDriver', 'version': DRIVER_VERSION},
            'status': 1,
            'enabled': True,
            'enabledForDlc': ['', 'EXPANSION1_ID'],
            'crash_count': 0,
            'reinstall_path': None,
            'staticID': 'E2eDriver',
        }
        with open(os.path.join(root, 'mods', 'mods.json'), 'w') as f:
            json.dump({'version': 1, 'mod_load_in_progress': False, 'mods': [entry]}, f)
    return root


class Player:
    def __init__(self, args, stage, home):
        self.log = os.path.join(args.out, stage + '.log')
        game = [] if args.launch_option else ['--game', args.game]
        command = [
            args.player,
            *game,
            '--run-home',
            home,
            '--headless',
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
        if args.launch_option:
            command += ['--', game_executable(args.game)]
        env = dict(
            os.environ,
            ONI_NO_CONTENT='1',
            ONI_HOST_NO_DIALOG='1',
            ONI_MOONO_CRASH_DIALOG='off',
            ONI_UPDATE_RELEASES_URL='none',
            E2E_DRIVER_PORT=str(DRIVER_PORT),
        )
        self.start = time.monotonic()
        with open(os.path.join(args.out, stage + '.stdout.txt'), 'w') as out:
            self.process = subprocess.Popen(command, stdout=out, stderr=subprocess.STDOUT, env=env)

    def seconds(self):
        return time.monotonic() - self.start

    def wait(self, timeout):
        try:
            return self.process.wait(timeout)
        except subprocess.TimeoutExpired:
            return None

    def stop(self):
        """SIGTERM, which the player takes as a quit (src/OniMoono.Host/QuitSignals.cs), then
        SIGKILL."""
        if self.process.poll() is None:
            self.process.send_signal(signal.SIGTERM)
            if self.wait(30) is None:
                self.process.kill()
                self.process.wait()
        return self.process.returncode


class Driver:
    """E2eDriver's JSON-lines socket (tools/E2eDriver/README.md)."""

    def __init__(self, player, deadline):
        while True:
            if player.process.poll() is not None:
                raise StageFailure(f'the player ended (exit code {player.process.returncode}) before E2eDriver answered')
            try:
                self.sock = socket.create_connection(('127.0.0.1', DRIVER_PORT), timeout=5)
                break
            except OSError:
                if time.monotonic() > deadline:
                    raise StageFailure('E2eDriver did not answer') from None
                time.sleep(1)
        self.sock.settimeout(None)
        self.file = self.sock.makefile('rw', encoding='utf-8', newline='\n')
        self.next = 0

    def request(self, cmd, **args):
        self.next += 1
        self.file.write(json.dumps({'id': self.next, 'cmd': cmd, 'args': args}) + '\n')
        self.file.flush()
        line = self.file.readline()
        if not line:
            raise StageFailure(f'{cmd}: E2eDriver closed the connection')
        answer = json.loads(line)
        if not answer.get('ok'):
            raise StageFailure(f'{cmd} {json.dumps(args)}: {answer.get("error")}')
        return answer.get('result')

    def wait(self, path, cond='exists', frames=3000, **more):
        return self.request('ui.wait', path=path, cond=cond, frames=frames, **more)['element']

    def click(self, element):
        """A left click at the element's center through synthetic input, as scripts/e2e.py
        presses a headless player's buttons."""
        # (A headless player's event system may report no raycast hit: no window, no camera
        # pixels; scripts/e2e.py clicks there as well.)
        if (element.get('hit') or {}).get('relation') in ('other', 'ancestor'):
            raise StageFailure(f'{element["path"]} is covered by {element["hit"].get("path")}')
        center = element['center']
        self.request('input.move', x=center['x'], y=center['y'])
        self.frames(2)
        self.request('input.button', button='left', down=True)
        self.frames(2)
        self.request('input.button', button='left', down=False)
        self.frames(2)

    def frames(self, n):
        """Lets N frames pass: each request is answered in its own frame's Update."""
        for _ in range(n):
            self.request('ping')

    def find(self, **query):
        return self.request('ui.find', **query)['elements']

    def close(self):
        self.sock.close()


def expected_worlds():
    """exact-worldgen.yaml's Worldgen::Lines, as the original player's."""
    text = open(SPEC, encoding='utf-8').read()
    block = text.split('equals: |-', 1)[1]
    return [line.strip() for line in block.splitlines() if line.startswith('          ') and line.strip()]


def worldgen(args, budget):
    home = os.path.join(args.out, 'worldgen-home')
    prepare(home, 'strings: {}\nints: {}\n', driver=args.driver)
    player = Player(args, 'worldgen', home)
    deadline = time.monotonic() + args.timeout
    reached, detail, parity = False, '', None
    try:
        driver = Driver(player, deadline)
        # The intro video of a first start, when it plays.
        if driver.find(path='**/VideoScreen/CloseButton'):
            driver.click(driver.wait('**/VideoScreen/CloseButton', 'stable'))
            driver.wait('**/VideoScreen', 'gone', 600)
        driver.wait('**/MainMenuButtons', 'stable')
        new_game = driver.find(text='NEW GAME', under='**/MainMenuButtons')
        if not new_game:
            raise StageFailure('no NEW GAME button')
        driver.click(new_game[0])
        driver.click(driver.wait('**/ModeSelectScreen/Panel/Content/RootToggles/StandardGame', 'stable'))
        driver.click(driver.wait('**/ClusterCategorySelectionScreen/Panel/Content/RootToggles/ClassicStyleGame', 'stable'))
        driver.wait('**/ColonyDestinationScreen2/Layout/Buttons/LaunchButton', 'stable')
        driver.click(driver.wait('**/CoordinateContainer/SeedInput', 'stable'))
        driver.request('input.text', text=SEED)
        driver.request('input.submit')
        driver.wait('**/CoordinateContainer/SeedInput/Text Area/Text', 'text', 600, value='~' + SEED)
        driver.click(driver.wait('**/ColonyDestinationScreen2/Layout/Buttons/LaunchButton', 'stable'))
        started = player.seconds()
        driver.wait('**/MinionSelectScreen/Content/BottomContent/Buttons/ProceedButton', 'stable', 60000)
        reached = True
        detail = f'reached the Duplicant selection, worldgen and the colony\'s load {player.seconds() - started:.0f} s'
        lines = driver.request('state.get', expr='type:E2eDriver.Worldgen::Lines')['value'] or ''
        got = lines.splitlines()
        want = expected_worlds()
        parity = sum(a == b for a, b in zip(sorted(got), sorted(want)))
        for line in sorted(set(got) - set(want)):
            print(f'  worldgen: {line.split()[0]} differs from the original\'s ({line.split(" ", 1)[1]})')
        print(f'worldgen: {parity} of {len(want)} worlds as the original player draws {SEED} ({len(got)} captured)')
        driver.close()
    except StageFailure as e:
        detail = str(e)
    except (OSError, ValueError) as e:
        detail = f'E2eDriver: {e}'
    finally:
        code = player.stop()
    return verdict('worldgen', reached, new_signatures(player.log, budget), f'{detail} (exit code {code} after {player.seconds():.0f} s)', args.out)


def load(args, budget, settings_file):
    if not args.save:
        sys.exit('headless-smoke: the load stage needs --save')
    home = os.path.join(args.out, 'load-home')
    name = os.path.splitext(os.path.basename(args.save))[0]
    folder = os.path.join(profile(home), 'cloud_save_files', STEAM_USER, name)
    target = os.path.join(folder, name + '.sav')
    prepare(home, f'strings:\n  AutoResumeSaveFile: {quote(target)}\nints: {{}}\n')
    os.makedirs(folder)
    shutil.copy(args.save, target)
    with open(settings_file, 'w') as f:
        f.write('devQuitAfterLoadingSave: true\n')
    try:
        player = Player(args, 'load', home)
        code = player.wait(args.timeout)
        if code is None:
            print(f'load: no end within {args.timeout} s')
        code = player.stop()
    finally:
        os.remove(settings_file)
    return verdict('load', code == 0, new_signatures(player.log, budget), f'exit code {code} after {player.seconds():.0f} s', args.out)


def new_signatures(log, budget):
    if not os.path.exists(log):
        return ["(no log: the player did not start; see the stage's stdout.txt)"]
    tools = os.path.join(ROOT, 'scripts', 'qa-tools.py')
    found = subprocess.run([sys.executable, '-I', tools, 'signatures', log], capture_output=True, text=True, check=True).stdout
    path = log + '.signatures'
    with open(path, 'w') as f:
        f.write(found)
    reference = budget if os.path.exists(budget) else os.devnull
    return subprocess.run([sys.executable, '-I', tools, 'new-signatures', reference, path], capture_output=True, text=True, check=True).stdout.splitlines()


def verdict(stage, ok, signatures, detail, out=None):
    for line in signatures[:20]:
        print(f'  new signature in {stage}: {line[:300]}')
    ok = ok and not signatures
    if not ok and out:
        # The player's own lines about how it ended (the runtime's, the host's), not the game's.
        path = os.path.join(out, stage + '.stdout.txt')
        if os.path.exists(path):
            # Its last 4 MB: a player that logged an exception every frame for half an hour
            # leaves gigabytes, which reading whole would take the runner's memory.
            with open(path, 'rb') as f:
                f.seek(max(0, os.path.getsize(path) - 4_000_000))
                lines = f.read().decode('utf-8', 'replace').splitlines()
            wanted = [
                line for line in lines if re.match(r'(\[engine\]|Unhandled|Fatal|Stack overflow|   at |Moono: |OniMoono: |You must install|Failed to)', line)
            ]
            for line in wanted[-40:]:
                print(f'  {stage} stdout: {line[:240]}')
    print(f'{"PASS" if ok else "FAIL"} {stage}: {detail}, {len(signatures)} new signature{"" if len(signatures) == 1 else "s"}')
    return ok


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('--player', required=True, help="the host's executable (OniMoono)")
    parser.add_argument('--game', required=True)
    parser.add_argument('--steam', required=True, help='the DLC-owning Steam double (tools/SteamStub/build.sh --dlc)')
    parser.add_argument('--driver', help='the folder of the E2eDriver.dll build (dotnet build tools/E2eDriver -c Release)')
    parser.add_argument('--save', help='the colony the load stage resumes')
    parser.add_argument('--out', required=True)
    parser.add_argument('--stage', choices=['all', 'worldgen', 'load'], default='all')
    parser.add_argument('--timeout', type=int, default=900, help='seconds per stage')
    parser.add_argument('--launch-option', action='store_true', help="the game as Steam's -- %%command%% names it, not --game")
    parser.add_argument('--build', default='764961', help='the budget of allowed signatures (ci/game-tests/budget/BUILD.txt)')
    args = parser.parse_args()
    for name in ('out', 'game', 'player', 'steam', 'save', 'driver'):
        if getattr(args, name):
            setattr(args, name, os.path.abspath(getattr(args, name)))
    os.makedirs(args.out, exist_ok=True)
    settings_file = os.path.join(game_root(args.game), 'settings.yml')
    budget = os.path.join(ROOT, 'ci', 'game-tests', 'budget', args.build + '.txt')
    ok = True
    if args.stage in ('all', 'worldgen'):
        if not args.driver:
            sys.exit('headless-smoke: the worldgen stage needs --driver')
        ok &= worldgen(args, budget)
    if args.stage in ('all', 'load'):
        ok &= load(args, budget, settings_file)
    sys.exit(0 if ok else 1)


if __name__ == '__main__':
    main()
