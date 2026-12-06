"""setup.sh and build.sh in a copy of the source tree (as GitHub's "Source code" archive has it):
setup.sh alone stops at once and downloads nothing; build.sh builds the player into out/player
and hands off to setup.sh. A made-up home, game and Steam; dotnet, curl, the C compiler's build
and the clipboard tools are stubs, so nothing is downloaded, built or copied for real."""

import json, os, shutil, subprocess, tempfile, textwrap, unittest

import helpers

STUBS = {
    # Records each call; a download would show here.
    'curl': 'echo "curl $*" >> "$STUB_LOG"; exit 1',
    # An SDK of global.json's version; `build` writes the player's build output.
    'dotnet': textwrap.dedent('''\
        echo "dotnet $*" >> "$STUB_LOG"
        case "$1" in
            --list-sdks) echo "$STUB_SDK [/stub]" ;;
            build) out="$(dirname "$(dirname "$2")")/out/bin/OniMoono.Host/release_linux-x64"
                   mkdir -p "$out"; printf apphost > "$out/OniMoono"; chmod +x "$out/OniMoono"
                   printf x > "$out/OniMoono.dll"; printf x > "$out/FacadeGen.dll" ;;
        esac'''),
    # The clipboard tools: never the user's clipboard.
    'wl-copy': 'cat > /dev/null',
    'xclip': 'cat > /dev/null',
    'xsel': 'cat > /dev/null',
    'pbcopy': 'cat > /dev/null',
    # A C compiler is there (the native host's build-linux.sh stub doesn't call it).
    'cc': 'exit 0',
}


def write(path, text, mode=0o644):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, 'w') as f:
        f.write(text)
    os.chmod(path, mode)


class SetupScriptsTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix='setup-scripts-')
        self.addCleanup(shutil.rmtree, self.tmp)
        self.tree = os.path.join(self.tmp, 'oni-moono-master')
        for name in ('setup.sh', 'build.sh', 'global.json'):
            os.makedirs(self.tree, exist_ok=True)
            shutil.copy2(os.path.join(helpers.ROOT, name), self.tree)
        os.makedirs(os.path.join(self.tree, 'src', 'OniMoono.Host'))
        # The native host's sources as build.sh copies them, with a build that writes OniMoono.
        native = os.path.join(self.tree, 'src', 'OniMoono.NativeHost')
        for name in ('host.c', 'crash.h', 'fonts_linux.S', 'exports_linux.list', 'fonts/a.ttf', 'crash-moo.png'):
            write(os.path.join(native, name), 'x')
        write(os.path.join(native, 'build-linux.sh'), 'printf native > OniMoono; chmod +x OniMoono\n')
        write(os.path.join(self.tree, 'src', 'OniMoono.Host', 'Moo.ico'), 'x')
        self.home = os.path.join(self.tmp, 'home')
        self.game = os.path.join(self.tmp, 'game')
        write(os.path.join(self.game, 'OxygenNotIncluded'), '', 0o755)
        os.makedirs(os.path.join(self.game, 'OxygenNotIncluded_Data', 'Managed'))
        stubs = os.path.join(self.tmp, 'stubs')
        for name, body in STUBS.items():
            write(os.path.join(stubs, name), '#!/bin/sh\n' + body + '\n', 0o755)
        self.log = os.path.join(self.tmp, 'stub.log')
        with open(os.path.join(helpers.ROOT, 'global.json')) as f:
            sdk = json.load(f)['sdk']['version']
        self.env = {
            'PATH': stubs + os.pathsep + os.environ['PATH'],
            'HOME': self.home,
            'STUB_LOG': self.log,
            'STUB_SDK': sdk,
            'ONI_STEAM_SANDBOX': 'none',
            'LANG': 'C.UTF-8',
        }

    def run_script(self, name, *args):
        return subprocess.run(
            ['bash', os.path.join(self.tree, name), *args], env=self.env, stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=60
        )

    def calls(self):
        return open(self.log).read() if os.path.exists(self.log) else ''

    def test_setup_without_player_stops_and_downloads_nothing(self):
        result = self.run_script('setup.sh', '--no-menu', self.game)
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn('setup: this folder has no player', result.stderr)
        self.assertIn('https://github.com/tigin-backwards/oni-moono/releases/latest', result.stderr)
        self.assertIn('oni-moono-…-linux-x64.zip', result.stderr)
        self.assertIn('./build.sh', result.stderr)
        self.assertNotIn('Game:', result.stdout)
        self.assertEqual(self.calls(), '')
        self.assertFalse(os.path.exists(os.path.join(self.home, '.dotnet')))
        self.assertFalse(os.path.exists(os.path.join(self.tree, 'out')))

    def test_build_builds_and_hands_off_to_setup(self):
        result = self.run_script('build.sh', '--no-menu', self.game)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        player = os.path.join(self.tree, 'out', 'player')
        with open(os.path.join(player, 'OniMoono')) as f:
            self.assertEqual(f.read(), 'native')  # Moono's own, over the SDK's apphost
        self.assertTrue(os.access(os.path.join(player, 'OniMoono'), os.X_OK))
        self.assertFalse(os.path.exists(os.path.join(player, 'FacadeGen.dll')))
        self.assertIn(f'Game: {self.game}', result.stdout)
        self.assertIn('Setup.', result.stdout)  # setup.sh's own start
        self.assertIn(f'"{player}/OniMoono" -- %command%', result.stdout)
        calls = self.calls()
        self.assertIn(f'-p:OniGameDir={self.game}', calls)
        self.assertNotIn('curl', calls)
        # Then setup.sh alone takes out/player, and builds nothing.
        os.remove(self.log)
        again = self.run_script('setup.sh', '--no-menu', self.game)
        self.assertEqual(again.returncode, 0, again.stdout + again.stderr)
        self.assertIn(f'"{player}/OniMoono" -- %command%', again.stdout)
        self.assertEqual(self.calls(), '')

    def test_build_stops_when_setup_finds_no_game(self):
        result = self.run_script('build.sh', '--no-menu', os.path.join(self.tmp, 'nowhere'))
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("isn't an Oxygen Not Included install", result.stderr)
        self.assertEqual(self.calls(), '')

    def test_release_setup_uses_player_beside_it(self):
        write(os.path.join(self.tree, 'player', 'OniMoono'), 'x', 0o755)
        result = self.run_script('setup.sh', '--no-menu', self.game)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn(f'"{self.tree}/player/OniMoono" -- %command%', result.stdout)
        self.assertEqual(self.calls(), '')

    def test_release_setup_with_github_installs_through_the_player(self):
        # The player's --install-versioned (a stub here) makes the GitHub install and names its
        # entry point, which the launch options then start.
        entry = os.path.join(self.home, '.local', 'share', 'oni-moono', 'github', 'OniMoono')
        write(
            os.path.join(self.tree, 'player', 'OniMoono'),
            f'#!/bin/sh\necho "player $*" >> "$STUB_LOG"\necho "Moono 2026.12.05.01 is installed"\necho "entry: {entry}"\n',
            0o755,
        )
        result = self.run_script('setup.sh', '--no-menu', '--github', self.game)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.calls(), 'player --install-versioned\n')
        self.assertIn('Moono 2026.12.05.01 is installed', result.stdout)
        self.assertNotIn('entry: ', result.stdout)
        self.assertIn(f'"{entry}" -- %command%', result.stdout)
        # Without a terminal and without --github, nothing is asked and the release's player plays.
        os.remove(self.log)
        result = self.run_script('setup.sh', '--no-menu', self.game)
        self.assertIn(f'"{self.tree}/player/OniMoono" -- %command%', result.stdout)
        self.assertEqual(self.calls(), '')


if __name__ == '__main__':
    unittest.main()
