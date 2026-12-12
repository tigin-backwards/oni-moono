"""check-release-clean.py: a release package without the test hooks passes; their assembly, a
test switch's name (UTF-8 or UTF-16, as .NET string literals are), the crash test's export or a
probe's line fails it, in a folder and a zip alike."""

import os, tempfile, unittest, zipfile

import helpers

check = helpers.script('check-release-clean.py')


def folder(root, files):
    for name, data in files.items():
        path = os.path.join(root, 'oni-moono', name)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, 'wb') as f:
            f.write(data)
    return os.path.join(root, 'oni-moono')


CLEAN = {
    'player/OniMoono.dll': b'MZ..OniMoono.TestHooks.dll..' + 'TestHookSeam'.encode('utf-16-le'),
    'player/OniMoono': b'\x7fELF..moono_crash_install\0moono_crash_exiting\0',
    'README.md': b'# Moono',
}


class CleanTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()

    def tearDown(self):
        self.dir.cleanup()

    def test_clean_folder_passes(self):
        self.assertEqual(check.check(folder(self.dir.name, CLEAN)), [])

    def test_hooks_assembly_fails(self):
        problems = check.check(folder(self.dir.name, dict(CLEAN, **{'player/OniMoono.TestHooks.dll': b'MZ'})))
        self.assertEqual(problems, ["player/OniMoono.TestHooks.dll: the test hooks' assembly"])

    def test_markers_fail_in_either_encoding(self):
        cases = {
            'player/OniMoono.dll': 'ONI_TEST_HANG'.encode('utf-16-le'),
            'player/OniMoono': b'moono_crash_test\0',
            'player/OniMoono.Desktop.dll': b'sandbox probe: done',
            'player/OniMoono.GameTweaks.dll': 'ONI_TWEAK_TEST_MISSING'.encode('utf-16-le'),
            'MoonoLoader.dll': 'ONI_MOONO_LOADER_TEST_FAILURE'.encode('utf-16-le'),
            'player/OniMoonoWer.dll': b'resolve example.com',
            # The e2e tunnel into the sandbox (TestTunnel): its first line and its op.
            'player/OniMoono.UnityEngine.dll': 'MOONO-TEST-TUNNEL 1'.encode('utf-16-le'),
            'player/OniMoono.Assets.dll': b'"op":"test-tunnel"',
        }
        problems = check.check(folder(self.dir.name, dict(CLEAN, **cases)))
        self.assertEqual(len(problems), len(cases), problems)
        for name in cases:
            self.assertTrue(any(p.startswith(name + ':') for p in problems), (name, problems))

    def test_a_stub_needs_its_native_host_beside_it(self):
        stub = b'MZ..moono_host_main\0'
        problems = check.check(folder(self.dir.name, dict(CLEAN, **{'player/OniMoono.exe': stub})))
        self.assertEqual(problems, ['player/OniMoono.exe: the stub without OniMoonoHost.dll beside it'])
        self.assertEqual(check.check(folder(self.dir.name, dict(CLEAN, **{'player/OniMoonoHost.dll': b'MZ host'}))), [])
        # A Workshop item's top: the host in windows-x64/player/.
        item = os.path.join(self.dir.name, 'item')
        for name, data in {'OniMoono.exe': stub, 'windows-x64/player/OniMoono.exe': stub, 'windows-x64/player/OniMoonoHost.dll': b'MZ host'}.items():
            os.makedirs(os.path.dirname(os.path.join(item, name)), exist_ok=True)
            with open(os.path.join(item, name), 'wb') as f:
                f.write(data)
        self.assertEqual(check.check(item), [])

    def test_archives(self):
        root = folder(self.dir.name, dict(CLEAN, **{'player/OniMoono.TestHooks.dll': b'MZ'}))
        zpath = os.path.join(self.dir.name, 'a.zip')
        with zipfile.ZipFile(zpath, 'w') as z:
            for d, _, names in os.walk(root):
                for n in names:
                    path = os.path.join(d, n)
                    z.write(path, os.path.relpath(path, self.dir.name))
        self.assertEqual(check.check(zpath), ["oni-moono/player/OniMoono.TestHooks.dll: the test hooks' assembly"])

    def test_empty_fails(self):
        os.makedirs(os.path.join(self.dir.name, 'empty'))
        self.assertEqual(check.check(os.path.join(self.dir.name, 'empty')), ['no files'])


if __name__ == '__main__':
    unittest.main()
