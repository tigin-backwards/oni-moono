"""scripts/workshop-item.py: a master release's assets (made up here, laid out as release.sh
makes them) become the Workshop item's folder: the release at the root with its mod_info.yaml,
moono.json, manifests and players, no archived_versions, nothing at the top the game would load
but the loader mod, and SHA256SUMS over every file. A tampered archive, one with a path outside
its folder, a U60 beta build (-u60) and another release's assets are refused; older releases' date-only
names are taken. With --notes, the root's release-notes.json holds the releases up to the item's."""

import hashlib, json, os, stat, subprocess, sys, tempfile, unittest, zipfile

import helpers

SCRIPT = os.path.join(helpers.ROOT, 'scripts', 'workshop-item.py')


def read(path, mode='r'):
    with open(path, mode) as f:
        return f.read()


FILES = {
    'player/OniMoono.exe': b'MZ exe',
    'player/OniMoono.dll': b'MZ dll',
    'player/OniMoono': b'\x7fELF',
    'player/translations/zh.po': b'po',
    'setup.ps1': b'setup',
    'README.md': b'readme',
}


def release(folder, version, tamper=None, extra=None):
    os.makedirs(folder)
    manifest = ''.join(f'{hashlib.sha256(d).hexdigest()}  {p}\n' for p, d in sorted(FILES.items()))
    for plat in ('windows-x64', 'linux-x64'):
        base = os.path.join(folder, f'oni-moono-{version}-{plat}')
        with open(base + '.SHA256SUMS', 'w') as f:
            f.write(manifest)
        files = dict(FILES)
        if tamper and plat == 'linux-x64':
            files[tamper] = b'changed'
        if extra:
            files[extra] = b'x'
        with zipfile.ZipFile(base + '.zip', 'w') as z:
            for p, d in files.items():
                info = zipfile.ZipInfo('oni-moono/' + p if not p.startswith('../') else p)
                if plat != 'windows-x64':  # release.sh's Linux and macOS zips record Unix modes
                    info.create_system = 3
                    info.external_attr = (stat.S_IFREG | (0o755 if p == 'player/OniMoono' else 0o644)) << 16
                z.writestr(info, d)


class WorkshopItemTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.dir = self.tmp.name

    def tearDown(self):
        self.tmp.cleanup()

    def run_script(self, assets='assets', loader='MoonoLoader.dll', notes=None):
        out = os.path.join(self.dir, 'item')
        with open(os.path.join(self.dir, loader), 'wb') as f:
            f.write(b'MZ loader')
        p = subprocess.run(
            [sys.executable, '-I', SCRIPT, '--assets', os.path.join(self.dir, assets), '--tag', 'v2026.11.08.02']
            + ['--loader', os.path.join(self.dir, loader)]
            + (['--notes', notes] if notes else [])
            + [out],
            capture_output=True,
            text=True,
        )
        return p, out

    def check_sums(self, out):
        """SHA256SUMS lists every other file, with its digest."""
        lines = read(os.path.join(out, 'SHA256SUMS')).splitlines()
        listed = {l[66:]: l[:64] for l in lines}
        present = {os.path.relpath(os.path.join(d, f), out).replace(os.sep, '/') for d, _, fs in os.walk(out) for f in fs} - {'SHA256SUMS'}
        self.assertEqual(set(listed), present)
        for p_, h in listed.items():
            self.assertEqual(hashlib.sha256(read(os.path.join(out, p_), 'rb')).hexdigest(), h)
        return listed

    def test_layout(self):
        release(os.path.join(self.dir, 'assets'), '2026.11.08.02')
        p, out = self.run_script()
        self.assertEqual(p.returncode, 0, p.stderr)
        self.assertIn('minimumSupportedBuild: 763796\nAPIVersion: 2\n', read(os.path.join(out, 'mod_info.yaml')))
        meta = json.loads(read(os.path.join(out, 'moono.json')))
        self.assertEqual((meta['workshopItem'], meta['version'], meta['branch'], meta['tag']), ('oni-moono', '2026.11.08.02', 'master', 'v2026.11.08.02'))
        # One version: no archived version, and nothing of one in SHA256SUMS.
        self.assertEqual(
            sorted(os.listdir(out)),
            sorted(
                ['MoonoLoader.dll', 'OniMoono.exe', 'OniMoono.sh', 'README.md', 'SHA256SUMS', 'linux-x64', 'mod_info.yaml', 'moono.json', 'verify.ps1']
                + ['verify.sh', 'windows-x64', 'oni-moono-2026.11.08.02-linux-x64.SHA256SUMS', 'oni-moono-2026.11.08.02-windows-x64.SHA256SUMS']
            ),
        )
        self.assertFalse([p_ for p_ in self.check_sums(out) if p_.startswith('archived_versions/')])
        self.assertEqual(read(os.path.join(out, 'OniMoono.exe'), 'rb'), b'MZ exe')
        self.assertEqual(read(os.path.join(out, 'MoonoLoader.dll'), 'rb'), b'MZ loader')
        # The Linux zip's modes are restored (Python's zipfile alone drops them).
        self.assertTrue(os.access(os.path.join(out, 'linux-x64', 'player', 'OniMoono'), os.X_OK))
        self.assertFalse(os.access(os.path.join(out, 'linux-x64', 'README.md'), os.X_OK))

        # The release manifests check the players as verify.sh checks them.
        subprocess.run(
            ['sha256sum', '--quiet', '--strict', '-c', os.path.join(out, 'oni-moono-2026.11.08.02-linux-x64.SHA256SUMS')],
            cwd=os.path.join(out, 'linux-x64'),
            check=True,
        )

    def test_release_notes(self):
        """The releases list's releases up to the item's, newest first, drafts and other tags left
        out, with the fields the badge reads; listed in SHA256SUMS like every file."""
        release(os.path.join(self.dir, 'assets'), '2026.11.08.02')

        def r(tag, **extra):
            return dict(
                {'tag_name': tag, 'name': tag[1:], 'prerelease': False, 'draft': False, 'body': f'**Fixes**\n- {tag}', 'url': 'api'},
                html_url=f'https://github.com/tigin-backwards/oni-moono/releases/tag/{tag}',
                **extra,
            )

        listed = [r('v2026.11.09.01'), r('v2026.11.07.01', prerelease=True), r('v2026.11.08.02'), r('v2026.11.08.03', draft=True)]
        listed += [r('vtest-v2026.11.08.01-1'), r('v2026.11.06.01')]
        notes = os.path.join(self.dir, 'releases.json')
        with open(notes, 'w') as f:
            json.dump(listed, f)
        p, out = self.run_script(notes=notes)
        self.assertEqual(p.returncode, 0, p.stderr)
        kept = json.loads(read(os.path.join(out, 'release-notes.json')))
        self.assertEqual([k['tag_name'] for k in kept], ['v2026.11.08.02', 'v2026.11.07.01', 'v2026.11.06.01'])
        self.assertEqual(set(kept[0]), {'tag_name', 'name', 'prerelease', 'html_url', 'body'})
        self.assertTrue(kept[1]['prerelease'])
        self.assertIn('release-notes.json', self.check_sums(out))

    def test_tampered_archive_is_refused(self):
        release(os.path.join(self.dir, 'assets'), '2026.11.08', tamper='player/OniMoono.dll')
        p, _ = self.run_script()
        self.assertNotEqual(p.returncode, 0)
        self.assertIn('is not as', p.stderr)

    def test_paths_outside_are_refused(self):
        release(os.path.join(self.dir, 'assets'), '2026.11.08', extra='../evil')
        p, _ = self.run_script()
        self.assertNotEqual(p.returncode, 0)

    def test_loader_is_moonoloader(self):
        release(os.path.join(self.dir, 'assets'), '2026.11.08')
        p, _ = self.run_script(loader='Other.dll')
        self.assertIn('the loader is MoonoLoader.dll', p.stderr)

    def test_date_only_names_of_older_releases(self):
        # Releases up to v2026.11.20.04 were named by the tag's date alone.
        release(os.path.join(self.dir, 'assets'), '2026.11.08')
        p, out = self.run_script()
        self.assertEqual(p.returncode, 0, p.stderr)
        self.assertEqual(json.loads(read(os.path.join(out, 'moono.json')))['platforms']['linux-x64']['archive'], 'oni-moono-2026.11.08-linux-x64.zip')

    def test_another_releases_assets_are_refused(self):
        release(os.path.join(self.dir, 'assets'), '2026.11.08.01')
        p, _ = self.run_script()
        self.assertNotEqual(p.returncode, 0)
        self.assertIn("is not named by v2026.11.08.02's version", p.stderr)

    def test_a_u60_beta_build_is_refused(self):
        release(os.path.join(self.dir, 'assets'), '2026.11.08-u60')
        p, _ = self.run_script()
        self.assertNotEqual(p.returncode, 0)
        self.assertIn('is a U60 beta build', p.stderr)


if __name__ == '__main__':
    unittest.main()
