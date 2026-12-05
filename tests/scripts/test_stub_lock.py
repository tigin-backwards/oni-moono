"""stub-lock.py: the stub's sources against their record, and a built exe against the hash
recorded for its compiler."""

import contextlib, io, os, shutil, tempfile, unittest

import helpers

lock = helpers.script('stub-lock.py')


class StubLock(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.root)
        for rel in lock.SOURCES:
            os.makedirs(os.path.join(self.root, os.path.dirname(rel)), exist_ok=True)
            with open(os.path.join(self.root, rel), 'wb') as f:
                f.write(rel.encode())
        self.lock = os.path.join(self.root, 'stub.lock')
        self.exe = os.path.join(self.root, 'OniMoono.exe')
        with open(self.exe, 'wb') as f:
            f.write(b'MZ stub')

    def run_lock(self, *argv):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = lock.main(list(argv), root=self.root, lock=self.lock)
        return code, out.getvalue()

    def test_a_changed_source_fails_until_recorded(self):
        self.assertEqual(self.run_lock('--update')[0], 0)
        self.assertEqual(self.run_lock()[0], 0)
        with open(os.path.join(self.root, lock.SOURCES[0]), 'ab') as f:
            f.write(b'\n')
        code, out = self.run_lock()
        self.assertEqual(code, 1)
        self.assertIn('FAIL', out)
        self.assertEqual(self.run_lock('--update')[0], 0)
        self.assertEqual(self.run_lock()[0], 0)

    def test_the_same_compiler_must_build_the_same_bytes(self):
        self.run_lock('--update')
        code, out = self.run_lock('--built', self.exe, '--toolset', '14.44')
        self.assertEqual(code, 0)
        self.assertIn('no hash recorded', out)
        self.assertEqual(self.run_lock('--built', self.exe, '--toolset', '14.44', '--record')[0], 0)
        code, out = self.run_lock('--built', self.exe, '--toolset', '14.44')
        self.assertEqual(code, 0)
        self.assertIn('as recorded', out)
        with open(self.exe, 'ab') as f:
            f.write(b'\0')
        code, out = self.run_lock('--built', self.exe, '--toolset', '14.44')
        self.assertEqual(code, 1)
        self.assertIn('not reproducible', out)
        # A new stub forgets the old compilers' hashes.
        with open(os.path.join(self.root, lock.SOURCES[0]), 'ab') as f:
            f.write(b'\n')
        self.run_lock('--update')
        self.assertEqual(lock.read(self.lock)[1], {})


if __name__ == '__main__':
    unittest.main()
