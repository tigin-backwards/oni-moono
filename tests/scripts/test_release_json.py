"""release-json.py: moono-release.json names each platform's archive and manifest with their sizes
and digests, and its check refuses one that doesn't match the assets."""

import hashlib, json, os, subprocess, sys, tempfile, unittest

import helpers

SCRIPT = os.path.join(helpers.SCRIPTS, 'release-json.py')
release_json = helpers.script('release-json.py')


def assets(folder, version='2026.12.20.01', capabilities=()):
    for platform in release_json.PLATFORMS:
        sums = ''.join(f'{"0" * 64}  {p}\n' for p in ('player/OniMoono.dll', *(f'player/capabilities/{c}' for c in capabilities)))
        for ext, body in (('zip', f'zip {platform}'), ('SHA256SUMS', sums + platform)):
            with open(os.path.join(folder, f'oni-moono-{version}-{platform}.{ext}'), 'w') as f:
                f.write(body)


class ReleaseJsonTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.dir = self.tmp.name

    def tearDown(self):
        self.tmp.cleanup()

    def run_script(self, *args):
        return subprocess.run([sys.executable, '-I', SCRIPT, *args, self.dir], capture_output=True, text=True)

    def test_written_and_checked(self):
        assets(self.dir)
        p = self.run_script('--tag', 'v2026.12.20.01')
        self.assertEqual(p.returncode, 0, p.stderr)
        with open(os.path.join(self.dir, 'moono-release.json')) as f:
            info = json.load(f)
        self.assertEqual((info['version'], info['tag']), ('2026.12.20.01', 'v2026.12.20.01'))
        self.assertEqual(info['minimumSupportedBuild'], helpers.script('workshop-item.py').MINIMUM_BUILD)
        win = info['platforms']['windows-x64']
        self.assertEqual(win['archive'], 'oni-moono-2026.12.20.01-windows-x64.zip')
        self.assertEqual(win['archiveSize'], len('zip windows-x64'))
        self.assertEqual(win['archiveSha256'], hashlib.sha256(b'zip windows-x64').hexdigest())
        self.assertEqual(win['manifestSha256'], hashlib.sha256(f'{"0" * 64}  player/OniMoono.dll\nwindows-x64'.encode()).hexdigest())
        self.assertEqual(info['capabilities'], [])
        self.assertEqual(sorted(info['platforms']), sorted(release_json.PLATFORMS))
        self.assertEqual(self.run_script('--check').returncode, 0)

    def test_capabilities_come_from_the_manifests(self):
        assets(self.dir, capabilities=('game-data-folder',))
        self.assertEqual(self.run_script('--tag', 'v2026.12.20.01').returncode, 0)
        with open(os.path.join(self.dir, 'moono-release.json')) as f:
            info = json.load(f)
        self.assertEqual(info['capabilities'], ['game-data-folder'])
        self.assertEqual(self.run_script('--check').returncode, 0)
        # A file that drops them fails the check.
        info['capabilities'] = []
        with open(os.path.join(self.dir, 'moono-release.json'), 'w') as f:
            json.dump(info, f)
        p = self.run_script('--check')
        self.assertEqual(p.returncode, 1)
        self.assertIn('capabilities', p.stderr)

    def test_platforms_must_agree_on_capabilities(self):
        assets(self.dir, capabilities=('game-data-folder',))
        name = os.path.join(self.dir, 'oni-moono-2026.12.20.01-linux-x64.SHA256SUMS')
        with open(name, 'w') as f:
            f.write(f'{"0" * 64}  player/OniMoono.dll\n')
        p = self.run_script('--tag', 'v2026.12.20.01')
        self.assertNotEqual(p.returncode, 0)
        self.assertIn('another platform', p.stderr)

    def test_a_changed_asset_fails_the_check(self):
        assets(self.dir)
        self.assertEqual(self.run_script('--tag', 'v2026.12.20.01').returncode, 0)
        with open(os.path.join(self.dir, 'oni-moono-2026.12.20.01-linux-x64.zip'), 'a') as f:
            f.write('!')
        p = self.run_script('--check')
        self.assertEqual(p.returncode, 1)
        self.assertIn('linux-x64:', p.stderr)

    def test_a_missing_platform_or_bad_tag_is_refused(self):
        assets(self.dir)
        os.remove(os.path.join(self.dir, 'oni-moono-2026.12.20.01-osx-arm64.zip'))
        p = self.run_script('--tag', 'v2026.12.20.01')
        self.assertNotEqual(p.returncode, 0)
        self.assertIn('osx-arm64.zip', p.stderr)
        self.assertIn('vYYYY.MM.DD.NN', self.run_script('--tag', '2026.12.20.01').stderr)


if __name__ == '__main__':
    unittest.main()
