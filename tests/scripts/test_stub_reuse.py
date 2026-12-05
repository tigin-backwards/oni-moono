"""stub-reuse.py: which release's OniMoono.exe a release ships, with releases and gh mocked."""

import hashlib, io, os, shutil, tempfile, unittest, zipfile

import helpers

reuse = helpers.script('stub-reuse.py')
lock = reuse.stub_lock

STUB = {rel: f'{rel} v1'.encode() for rel in lock.SOURCES}
STUB2 = {rel: f'{rel} v2'.encode() for rel in lock.SOURCES}
H1 = lock.sources_hash_of(STUB.get)
H2 = lock.sources_hash_of(STUB2.get)
EXE_OLD = b'MZ stub from an earlier toolset'


def lock_text(h):
    return f'# header\nsources {h}\nmsvc 14.44.35207\nbuilt 14.44.35207 {"0" * 64}\n'.encode()


def archive(exe):
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, 'w') as z:
        z.writestr('oni-moono/player/OniMoono.exe', exe)
        z.writestr('oni-moono/player/OniMoonoHost.dll', b'MZ host')
    return buf.getvalue()


class FakeGh:
    """Releases by tag: commit, stub sources (None: before the stub), the archive's bytes, and
    which digests verify (attested)."""

    def __init__(self):
        self.rel = []
        self.trees = {}
        self.assets = {}
        self.attested = set()
        self.calls = []

    def add(self, tag, published, sources, exe=None, draft=False, prerelease=False, attest=True, zip_bytes=None):
        commit = hashlib.sha1(tag.encode()).hexdigest()
        files = None
        if sources is not None:
            files = dict(sources)
            files[reuse.LOCK_PATH] = lock_text(lock.sources_hash_of(sources.get))
        self.trees[tag] = self.trees[commit] = files
        assets = []
        if exe is not None or zip_bytes is not None:
            data = zip_bytes if zip_bytes is not None else archive(exe)
            aid = len(self.assets) + 1
            self.assets[aid] = data
            assets.append({'id': aid, 'name': f'oni-moono-{tag[1:]}-windows-x64.zip'})
            if attest:
                self.attested.add(hashlib.sha256(data).hexdigest())
                if exe is not None:
                    self.attested.add(hashlib.sha256(exe).hexdigest())
        self.rel.append(
            {
                'tag_name': tag,
                'draft': draft,
                'prerelease': prerelease,
                'published_at': None if draft else published,
                'target_commitish': commit,
                'assets': assets,
            }
        )
        return commit

    def releases(self):
        return list(self.rel)

    def commit(self, ref):
        return hashlib.sha1(ref.encode()).hexdigest()

    def file_at(self, ref, path):
        self.calls.append(('file', ref, path))
        files = self.trees.get(ref)
        return None if files is None else files.get(path)

    def download_asset(self, asset_id, dest):
        with open(dest, 'wb') as f:
            f.write(self.assets[asset_id])

    def verify(self, path, commit):
        with open(path, 'rb') as f:
            if hashlib.sha256(f.read()).hexdigest() not in self.attested:
                raise reuse.ReuseError(f'{os.path.basename(path)} does not verify')


class StubReuse(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.dir)
        self.out = os.path.join(self.dir, 'OniMoono.exe')
        self.gh = FakeGh()
        self.log = []

    def run_reuse(self, current=H1, include_draft=None):
        return reuse.run(self.gh, self.out, current, include_draft, self.log.append)

    def test_no_release_with_the_stub_builds_a_new_one(self):
        # The release before the split: no stub.lock.
        self.gh.add('v2026.12.05.01', '2026-12-05T20:00:00Z', None, exe=b'MZ monolithic')
        used, note = self.run_reuse()
        self.assertIsNone(used)
        self.assertIn('built from this commit', note)
        self.assertFalse(os.path.exists(self.out))

    def test_no_releases_at_all(self):
        self.assertIsNone(self.run_reuse()[0])

    def test_the_newest_matching_release_is_reused(self):
        self.gh.add('v2026.12.05.01', '2026-12-05T20:00:00Z', None, exe=b'MZ monolithic')
        self.gh.add('v2026.12.06.01', '2026-12-06T20:00:00Z', STUB, exe=EXE_OLD)
        self.gh.add('v2026.12.07.01', '2026-12-07T20:00:00Z', STUB, exe=b'MZ the same stub, reused again')
        used, note = self.run_reuse()
        self.assertEqual(used, "v2026.12.07.01")
        self.assertIn('v2026.12.07.01', note)
        with open(self.out, 'rb') as f:
            self.assertEqual(f.read(), b'MZ the same stub, reused again')

    def test_a_changed_stub_skips_to_an_older_match_and_stops_before_the_split(self):
        self.gh.add('v2026.12.05.01', '2026-12-05T20:00:00Z', None, exe=b'MZ monolithic')
        self.gh.add('v2026.12.06.01', '2026-12-06T20:00:00Z', STUB, exe=EXE_OLD)
        self.gh.add('v2026.12.07.01', '2026-12-07T20:00:00Z', STUB2, exe=b'MZ stub 2')
        self.assertIsNotNone(self.run_reuse(H1)[0])
        with open(self.out, 'rb') as f:
            self.assertEqual(f.read(), EXE_OLD)
        # Sources matching no release: fresh, and the search stops at the release without a stub.
        used, _ = self.run_reuse('f' * 64)
        self.assertIsNone(used)
        self.assertFalse(os.path.exists(self.out))
        self.assertIn('no stub.lock', self.log[-1])

    def test_drafts_and_prereleases_are_not_sources(self):
        self.gh.add('v2026.12.05.01', '2026-12-05T20:00:00Z', None, exe=b'MZ monolithic')
        self.gh.add('v2026.12.06.01', '2026-12-06T20:00:00Z', STUB, exe=b'MZ prerelease', prerelease=True)
        self.gh.add('vtest-2026.12.06.02-1', None, STUB, exe=b'MZ draft', draft=True)
        self.assertIsNone(self.run_reuse()[0])
        # Unless the dry run names its own draft.
        self.assertIsNotNone(self.run_reuse(include_draft='vtest-2026.12.06.02-1')[0])
        with open(self.out, 'rb') as f:
            self.assertEqual(f.read(), b'MZ draft')

    def test_an_unverifiable_archive_fails_loudly(self):
        self.gh.add('v2026.12.06.01', '2026-12-06T20:00:00Z', STUB, exe=EXE_OLD, attest=False)
        with self.assertRaisesRegex(reuse.ReuseError, 'does not verify'):
            self.run_reuse()
        self.assertFalse(os.path.exists(self.out))

    def test_an_attested_archive_with_an_unattested_exe_fails(self):
        data = archive(b'MZ swapped')
        self.gh.add('v2026.12.06.01', '2026-12-06T20:00:00Z', STUB, zip_bytes=data)
        self.gh.attested.add(hashlib.sha256(data).hexdigest())
        with self.assertRaisesRegex(reuse.ReuseError, 'OniMoono.exe does not verify'):
            self.run_reuse()

    def test_a_matching_release_without_its_windows_archive_fails(self):
        self.gh.add('v2026.12.06.01', '2026-12-06T20:00:00Z', STUB)
        with self.assertRaisesRegex(reuse.ReuseError, 'one Windows archive'):
            self.run_reuse()

    def test_a_lock_that_disagrees_with_its_sources_fails(self):
        commit = self.gh.add('v2026.12.06.01', '2026-12-06T20:00:00Z', STUB, exe=EXE_OLD)
        self.gh.trees[commit] = dict(self.gh.trees[commit], **{lock.SOURCES[0]: b'edited'})
        with self.assertRaisesRegex(reuse.ReuseError, 'hash to'):
            self.run_reuse()

    def test_the_hash_matches_stub_lock_on_disk(self):
        self.assertEqual(lock.sources_hash(), lock.sources_hash_of(lambda rel: open(os.path.join(helpers.ROOT, rel), 'rb').read()))


if __name__ == '__main__':
    unittest.main()
