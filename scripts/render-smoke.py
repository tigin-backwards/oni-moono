#!/usr/bin/env python3
"""A rendered smoke run of the player with its captures, for machines without the e2e harness (the
macOS workflow, and the Linux job that makes its OpenGL reference): the main menu, then a colony,
each captured through E2eDriver's screen.capture, with scripts/headless-smoke.py's run homes,
driver protocol and signature checks.

  render-smoke.py --player EXE --game DIR --steam LIB --driver DIR --save SAVE --out DIR --renderer NAME [--stage all|menu|colony]

- menu: the launch scene to the main menu, then MENU_FRAMES more frames, captured as menu.png.
- colony (and late, with --late-save): SAVE as the profile's only colony, resumed by the main menu (KPlayerPrefs'
  AutoResumeSaveFile), paused once loaded, then COLONY_FRAMES more frames, captured as
  colony.png.

The game's clocks advance a fixed 1/60 s a frame (ONI_FIXED_FRAME_SECONDS, as
scripts/d3d11-pixel-diff.sh runs), so two runs show nearly the same animation frame. Each stage
passes when its capture exists and the log has no exception or error signature outside the
build's budget. The captures stay in --out; only verdicts are printed (CI logs are public, the
game's data is not). Comparing two runs' captures is scripts/device-scenes-compare.py's (with the
e2e `shot` level, 40). Not part of the product."""

import argparse
import importlib.util
import os
import shutil
import subprocess
import sys
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MENU_FRAMES = 120
COLONY_FRAMES = 60
# The game's own resolution settings (GraphicsOptionsScreen.SetResolutionFromPrefs, which otherwise
# takes the display's size): a 960x540 window on both machines (the macOS runner's display is
# 1024x768).
WINDOW = 'ints:\n  ResolutionWidth: 960\n  ResolutionHeight: 540\n  FullScreen: 0\n'


def headless_smoke():
    spec = importlib.util.spec_from_file_location('headless_smoke', os.path.join(ROOT, 'scripts', 'headless-smoke.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


hs = headless_smoke()


class Player(hs.Player):
    """headless-smoke's player, drawn: with a window on the renderer asked for, 960x540 (the macOS runner's display is 1024x768)."""

    def __init__(self, args, stage, home):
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
            ONI_FIXED_FRAME_SECONDS='0.016666668',
            E2E_DRIVER_PORT=str(hs.DRIVER_PORT),
        )
        self.start = time.monotonic()
        with open(os.path.join(args.out, stage + '.stdout.txt'), 'w') as out:
            self.process = subprocess.Popen(command, stdout=out, stderr=subprocess.STDOUT, env=env)


def capture(driver, name, out):
    result = driver.request('screen.capture', name=name)
    path = result['path']
    shutil.copy(path, os.path.join(out, name + '.png'))
    return f'{result["w"]}x{result["h"]}'


def menu(args, budget):
    home = os.path.join(args.out, 'menu-home')
    hs.prepare(home, 'strings: {}\n' + WINDOW, driver=args.driver)
    player = Player(args, 'menu', home)
    deadline = time.monotonic() + args.timeout
    ok, detail = False, ''
    try:
        driver = hs.Driver(player, deadline)
        if driver.find(path='**/VideoScreen/CloseButton'):
            driver.click(driver.wait('**/VideoScreen/CloseButton', 'stable'))
            driver.wait('**/VideoScreen', 'gone', 600)
        driver.wait('**/MainMenuButtons', 'stable')
        driver.frames(MENU_FRAMES)
        size = capture(driver, 'menu', args.out)
        ok, detail = True, f'main menu captured ({size})'
        driver.close()
    except hs.StageFailure as e:
        detail = str(e)
    except (OSError, ValueError, KeyError) as e:
        detail = f'E2eDriver: {e}'
    finally:
        code = player.stop()
    return hs.verdict('menu', ok, hs.new_signatures(player.log, budget), f'{detail} (exit code {code} after {player.seconds():.0f} s)', args.out)


def colony(args, budget, save, stage='colony'):
    if not save:
        sys.exit(f'render-smoke: the {stage} stage needs its save')
    home = os.path.join(args.out, stage + '-home')
    name = os.path.splitext(os.path.basename(save))[0]
    folder = os.path.join(hs.profile(home), 'cloud_save_files', hs.STEAM_USER, name)
    target = os.path.join(folder, name + '.sav')
    hs.prepare(home, f'strings:\n  AutoResumeSaveFile: {hs.quote(target)}\n' + WINDOW, driver=args.driver)
    os.makedirs(folder)
    shutil.copy(save, target)
    player = Player(args, stage, home)
    deadline = time.monotonic() + args.timeout
    ok, detail = False, ''
    try:
        driver = hs.Driver(player, deadline)
        started = player.seconds()
        while True:
            state = driver.request('ping')
            if state.get('world') and state.get('paused') is not None:
                break
            if time.monotonic() > deadline:
                raise hs.StageFailure('the colony did not load in time')
            time.sleep(1)
        loaded = player.seconds() - started
        # Paused, so the world holds still for the capture.
        try:
            driver.request('setup.call', target='type:SpeedControlScreen::Instance', method='Pause', args=[False, False])
        except hs.StageFailure as e:
            print(f'{stage}: not paused ({e})')
        driver.frames(COLONY_FRAMES)
        size = capture(driver, stage, args.out)
        ok, detail = True, f'colony loaded in {loaded:.0f} s and captured ({size})'
        driver.close()
    except hs.StageFailure as e:
        detail = str(e)
    except (OSError, ValueError, KeyError) as e:
        detail = f'E2eDriver: {e}'
    finally:
        code = player.stop()
    return hs.verdict(stage, ok, hs.new_signatures(player.log, budget), f'{detail} (exit code {code} after {player.seconds():.0f} s)', args.out)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('--player', required=True, help="the host's executable (OniMoono)")
    parser.add_argument('--game', required=True)
    parser.add_argument('--steam', required=True, help='the DLC-owning Steam double (tools/SteamStub/build.sh --dlc)')
    parser.add_argument('--driver', required=True, help='the folder of the E2eDriver.dll build')
    parser.add_argument('--save', help='the colony the colony stage resumes')
    parser.add_argument('--late-save', help='a late-game colony the late stage resumes, captured as late.png')
    parser.add_argument('--out', required=True)
    parser.add_argument('--renderer', required=True)
    parser.add_argument('--stage', choices=['all', 'menu', 'colony', 'late'], default='all')
    parser.add_argument('--timeout', type=int, default=1200, help='seconds per stage')
    parser.add_argument('--build', default='764961', help='the budget of allowed signatures (ci/game-tests/budget/BUILD.txt)')
    args = parser.parse_args()
    for name in ('out', 'game', 'player', 'steam', 'save', 'late_save', 'driver'):
        if getattr(args, name):
            setattr(args, name, os.path.abspath(getattr(args, name)))
    os.makedirs(args.out, exist_ok=True)
    budget = os.path.join(ROOT, 'ci', 'game-tests', 'budget', args.build + '.txt')
    ok = True
    if args.stage in ('all', 'menu'):
        ok &= menu(args, budget)
    if args.stage in ('all', 'colony'):
        ok &= colony(args, budget, args.save)
    if args.stage == 'late' or (args.stage == 'all' and args.late_save):
        ok &= colony(args, budget, args.late_save, 'late')
    sys.exit(0 if ok else 1)


if __name__ == '__main__':
    main()
