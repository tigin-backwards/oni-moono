"""check-macos-archive.py on archives built here: the release's macOS layout with the app bundle
player/OniMoono.app that Game Mode needs (sealed, its Restarter Moono's executable), and what the
check says when the bundle is missing, incomplete or not an application of the games category."""

import io, os, plistlib, struct, tarfile, tempfile, unittest

import helpers

check = helpers.script('check-macos-archive.py')

INFO_PLIST = os.path.join(helpers.ROOT, 'src', 'OniMoono.NativeHost', 'Info-mac.plist')


def macho(extra=b''):
    """A signed arm64 Mach-O executable's header (one LC_CODE_SIGNATURE load command), then `extra`."""
    header = struct.pack('<IiIIIII', check.MH_MAGIC_64, check.CPU_ARM64, 0, check.MH_EXECUTE, 1, 16, 0) + b'\0' * 4
    return header + struct.pack('<IIII', check.LC_CODE_SIGNATURE, 16, 0, 0) + extra


HOST = macho(b'_moono_crash_install\0')


def bundle_info(**changes):
    """The bundle's Info.plist as build-native-host-mac.sh writes it: the embedded one with
    CFBundlePackageType APPL; `changes` set (None removes) keys."""
    with open(INFO_PLIST, 'rb') as f:
        info = plistlib.load(f)
    info['CFBundlePackageType'] = 'APPL'
    for key, value in changes.items():
        if value is None:
            info.pop(key, None)
        else:
            info[key] = value
    return plistlib.dumps(info)


def archive(path, skip=(), modes=None, data=None, extra=()):
    """A tar.gz of the release's macOS layout; `skip`: files left out, `modes`: {name: mode},
    `data`: {name: bytes} in place of the defaults, `extra`: more files."""
    modes, data = modes or {}, data or {}
    defaults = {
        'player/OniMoono': HOST,
        check.BUNDLE + 'MacOS/OniMoono': HOST,
        'player/Restarter': b'#!/bin/sh\n',
        check.BUNDLE + 'MacOS/Restarter': HOST,
        check.BUNDLE + '_CodeSignature/CodeResources': b'<plist/>',
        check.BUNDLE + 'Info.plist': bundle_info(),
        'player/libcoreclr.dylib': macho(),
    }
    with tarfile.open(path, 'w:gz') as tar:
        for name in dict.fromkeys(check.EXECUTABLE + check.PRESENT + tuple(extra)):
            if name in skip:
                continue
            body = data.get(name, defaults.get(name, b'x'))
            info = tarfile.TarInfo(f'oni-moono/{name}')
            info.size, info.mode = len(body), modes.get(name, 0o755 if name in check.EXECUTABLE else 0o644)
            tar.addfile(info, io.BytesIO(body))


class ArchiveTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.path = os.path.join(self.dir.name, 'a.tar.gz')

    def tearDown(self):
        self.dir.cleanup()

    def problems(self, **layout):
        archive(self.path, **layout)
        return check.check(self.path)[0]

    def test_release_layout_passes(self):
        self.assertEqual(self.problems(), [])

    def test_the_repositorys_plist_with_appl_is_a_game(self):
        with open(INFO_PLIST, 'rb') as f:
            self.assertEqual(check.info_problems(f.read()), [f'{check.BUNDLE}Info.plist: CFBundlePackageType is None, not \'APPL\''])
        self.assertEqual(check.info_problems(bundle_info()), [])

    def test_missing_bundle_fails(self):
        bundle = [n for n in check.EXECUTABLE + check.PRESENT if n.startswith(check.BUNDLE)]
        self.assertEqual(
            self.problems(skip=bundle),
            [
                f'{check.BUNDLE}MacOS/OniMoono: missing',
                f'{check.BUNDLE}MacOS/Restarter: missing',
                f'{check.BUNDLE}Info.plist: missing',
                f'{check.BUNDLE}_CodeSignature/CodeResources: missing',
            ],
        )

    def test_bundle_executable_without_executable_bit_fails(self):
        self.assertEqual(self.problems(modes={check.BUNDLE + 'MacOS/OniMoono': 0o644}), [f'{check.BUNDLE}MacOS/OniMoono: not executable'])

    def test_a_script_as_the_bundles_restarter_fails(self):
        self.assertEqual(
            self.problems(data={check.BUNDLE + 'MacOS/Restarter': b'#!/bin/sh\n'}),
            [f"{check.BUNDLE}MacOS/Restarter: not Moono's own executable"],
        )

    def test_plist_without_the_games_category_or_game_mode_fails(self):
        self.assertEqual(
            self.problems(data={check.BUNDLE + 'Info.plist': bundle_info(LSApplicationCategoryType='public.app-category.utilities', LSSupportsGameMode=None)}),
            [
                f"{check.BUNDLE}Info.plist: LSApplicationCategoryType is 'public.app-category.utilities', not 'public.app-category.games'",
                f'{check.BUNDLE}Info.plist: LSSupportsGameMode is None, not True',
            ],
        )

    def test_malformed_plist_fails(self):
        problems = self.problems(data={check.BUNDLE + 'Info.plist': b'<plist'})
        self.assertEqual(len(problems), 1)
        self.assertIn('not a property list', problems[0])

    def test_resources_folder_in_the_bundle_fails(self):
        self.assertEqual(
            self.problems(extra=(check.BUNDLE + 'Resources/icon.icns',)),
            [f'{check.BUNDLE}Resources/icon.icns: in the app bundle, which holds only its executable, Restarter, Info.plist and seal'],
        )

    def test_symbolic_link_fails(self):
        archive(self.path)
        with tarfile.open(self.path, 'r:gz') as t:
            members = [(m, t.extractfile(m).read() if m.isfile() else None) for m in t]
        with tarfile.open(self.path, 'w:gz') as tar:
            for m, body in members:
                tar.addfile(m, io.BytesIO(body) if body is not None else None)
            link = tarfile.TarInfo('oni-moono/player/Game')
            link.type, link.linkname = tarfile.SYMTYPE, 'OniMoono.app/Contents/MacOS/OniMoono'
            tar.addfile(link)
        self.assertEqual(check.check(self.path)[0], ['oni-moono/player/Game: not a plain file'])


if __name__ == '__main__':
    unittest.main()
