"""scripts/mod-gate.py: a mod passes only when onimaxxing reviewed the exact upload SteamCMD or
DepotDownloader fetched and the unpacked copy is that upload; ws-mods.py unpacks either
download's layout, and profile installs nothing the gate skips. onimaxxing's CDN is a fake
here; nothing is fetched."""

import contextlib, hashlib, io, json, os, tempfile, time, unittest, zipfile
from unittest import mock

import helpers

gate = helpers.script('mod-gate.py')
ws_mods = helpers.script('ws-mods.py')

MID = '3823197258'
HANDLE = 16165179261256059114  # as onimaxxing gives it
SIGNED = HANDLE - (1 << 64)  # as SteamCMD's acf records it
DLL = b'MZ' + b'\0' * 62 + b'mod code'
SHA = hashlib.sha256(DLL).hexdigest()


def acf(handles):
    items = ''.join(
        f'\t\t"{mid}"\n\t\t{{\n\t\t\t"size"\t\t"1"\n\t\t\t"timeupdated"\t\t"1"\n\t\t\t"manifest"\t\t"-1"\n\t\t\t"ugchandle"\t\t"{h}"\n\t\t}}\n'
        for mid, h in handles.items()
    )
    return f'"AppWorkshop"\n{{\n\t"WorkshopItemsInstalled"\n\t{{\n{items}\t}}\n}}\n'


class Fake:
    """onimaxxing's CDN: {path under the build: JSON value}; others are 404."""

    def __init__(self, files):
        self.files, self.urls = files, []

    def __call__(self, url):
        self.urls.append(url)
        rel = url.split('/mods-data/761015/', 1)[1]
        return json.dumps(self.files[rel]).encode() if rel in self.files else None


def onimaxxing(analysis=None, versions=None, facts=None):
    analysis = {'malware': False, 'credentials': False, 'chatWebhook': False, 'obfuscated': False, **(analysis or {})}
    files = {
        'catalog.json': {'format': 2, 'count': 1, 'cols': {'id': [MID], 'analysis': [analysis]}},
        f'mod/{MID}/index.json': {
            'id': MID,
            'current': str(HANDLE),
            'versions': versions if versions is not None else [{'file': str(HANDLE), 'version': '1.1.1', 'reviewed': True}],
        },
    }
    files[f'mod/{MID}/{HANDLE}.json'] = (
        facts if facts is not None else {'id': MID, 'hcontentFile': str(HANDLE), 'managed': [{'path': 'DirectOrders.dll', 'sha256': SHA}]}
    )
    return files


class Gate(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.ws = os.path.join(self.temp.name, 'ws')
        self.acf = os.path.join(self.temp.name, 'appworkshop_457140.acf')
        self.depot = os.path.join(self.temp.name, 'handles.json')  # DepotDownloader's, none unless a test writes it
        self.mod(MID, {'DirectOrders.dll': DLL, 'mod.yaml': b'title: Direct Orders\n'})
        with open(self.acf, 'w') as f:
            f.write(acf({MID: SIGNED}))

    def tearDown(self):
        self.temp.cleanup()

    def mod(self, mid, files):
        for name, data in files.items():
            path = os.path.join(self.ws, mid, name)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, 'wb') as f:
                f.write(data)

    def run_gate(self, files, ids=(MID,)):
        # A fresh cache for each run: a cached copy would stand in for FILES.
        self.fake, self.cache = Fake(files), tempfile.mkdtemp(dir=self.temp.name)
        oni = gate.Onimaxxing(761015, cache=self.cache, fetch=self.fake)
        return gate.gate(list(ids), ws=self.ws, acf=self.acf, oni=oni, depot=self.depot)

    def test_reviewed_upload_with_its_dlls_passes(self):
        result = self.run_gate(onimaxxing())[MID]
        self.assertEqual(result['verdict'], 'pass', result)
        self.assertIn(str(HANDLE), result['reason'])

    def test_signed_acf_handle_is_taken_mod_2_64(self):
        self.assertEqual(gate.upload_handles(self.acf, self.depot), {MID: str(HANDLE)})

    def test_another_upload_is_skipped(self):
        files = onimaxxing(versions=[{'file': '9422738633831198253', 'version': '1.0.0', 'reviewed': True}])
        result = self.run_gate(files)[MID]
        self.assertEqual(result['verdict'], 'skip')
        self.assertIn('not reviewed by onimaxxing yet', result['reason'])

    def test_analysed_but_unreviewed_upload_is_skipped(self):
        files = onimaxxing(versions=[{'file': str(HANDLE), 'version': '1.1.1', 'reviewed': False}])
        result = self.run_gate(files)[MID]
        self.assertEqual(result['verdict'], 'skip')
        self.assertIn('analyzed, not reviewed', result['reason'])

    def test_unpacked_copy_of_another_upload_is_skipped(self):
        self.mod(MID, {'DirectOrders.dll': DLL + b'changed'})
        result = self.run_gate(onimaxxing())[MID]
        self.assertEqual(result['verdict'], 'skip')
        self.assertIn('DirectOrders.dll differ', result['reason'])

    def test_a_users_exception_passes_only_its_pinned_upload_and_files(self):
        # Not analyzed by onimaxxing at all; the exception pins the handle and every binary.
        files = onimaxxing(versions=[])
        pinned = {MID: (str(HANDLE), {'DirectOrders.dll': SHA}, 'an exception')}
        with mock.patch.object(gate, 'USER_EXCEPTIONS', pinned):
            self.assertEqual(self.run_gate(files)[MID]['verdict'], 'pass')
            self.mod(MID, {'Extra.dll': b'MZ more'})
            result = self.run_gate(files)[MID]
            self.assertEqual(result['verdict'], 'skip')
            self.assertIn('not the pinned ones', result['reason'])
        with mock.patch.object(gate, 'USER_EXCEPTIONS', {MID: ('1', {'DirectOrders.dll': SHA}, 'an exception')}):
            self.assertIn('pinned to upload 1', self.run_gate(files)[MID]['reason'])
        with mock.patch.object(gate, 'USER_EXCEPTIONS', pinned):
            self.assertEqual(self.run_gate(onimaxxing(analysis={'malware': True}, versions=[]))[MID]['verdict'], 'skip')

    def test_dlls_match_by_hash_not_by_path(self):
        # A non-ASCII name the zip gave in another encoding, and a library onimaxxing lists without a hash.
        os.remove(os.path.join(self.ws, MID, 'DirectOrders.dll'))
        self.mod(MID, {'╦╖╧.dll': DLL, 'PLib.dll': b'MZ library'})
        facts = {'id': MID, 'hcontentFile': str(HANDLE), 'managed': [{'path': '大一统.dll', 'sha256': SHA}, {'path': 'PLib.dll'}]}
        self.assertEqual(self.run_gate(onimaxxing(facts=facts))[MID]['verdict'], 'pass')

    def test_catalog_flags_skip(self):
        for flag in gate.FLAGS:
            with self.subTest(flag=flag):
                result = self.run_gate(onimaxxing(analysis={flag: True}))[MID]
                self.assertEqual(result['verdict'], 'skip')
                self.assertIn(flag, result['reason'])

    def test_steampipe_upload_is_keyed_by_its_manifest(self):
        with open(self.acf, 'w') as f:
            f.write(
                f'"AppWorkshop"\n{{\n\t"WorkshopItemsInstalled"\n\t{{\n\t\t"{MID}"\n\t\t{{\n\t\t\t"manifest"\t\t"{HANDLE}"\n\t\t\t"timeupdated"\t\t"1"\n\t\t}}\n\t}}\n}}\n'
            )
        self.assertEqual(gate.upload_handles(self.acf, self.depot), {MID: str(HANDLE)})
        self.assertEqual(self.run_gate(onimaxxing())[MID]['verdict'], 'pass')
        # Another manifest is another upload, which onimaxxing did not review.
        with open(self.acf, 'w') as f:
            f.write(f'"AppWorkshop"\n{{\n\t"WorkshopItemsInstalled"\n\t{{\n\t\t"{MID}"\n\t\t{{\n\t\t\t"manifest"\t\t"42"\n\t\t}}\n\t}}\n}}\n')
        self.assertEqual(self.run_gate(onimaxxing())[MID]['verdict'], 'skip')

    def test_no_handle_is_skipped(self):
        with open(self.acf, 'w') as f:
            f.write(acf({}))
        self.assertIn('no upload handle', self.run_gate(onimaxxing())[MID]['reason'])

    def test_depotdownloaders_recorded_handle_stands_in_for_steamcmds(self):
        with open(self.acf, 'w') as f:
            f.write(acf({}))
        with open(self.depot, 'w') as f:
            json.dump({MID: str(HANDLE)}, f)
        self.assertEqual(self.run_gate(onimaxxing())[MID]['verdict'], 'pass')
        # SteamCMD's handle, when it has one, is the one checked.
        with open(self.acf, 'w') as f:
            f.write(acf({MID: 7}))
        self.assertIn('upload 7 is not analyzed', self.run_gate(onimaxxing())[MID]['reason'])

    def test_mod_without_binaries_passes_unless_flagged(self):
        self.mod('1135041189', {'strings.po': b'msgid ""\n', 'mod_info.yaml': b'x: 1\n'})
        self.assertEqual(self.run_gate(onimaxxing(), ['1135041189'])['1135041189']['verdict'], 'pass')
        # A binary is one by its bytes too, whatever its name.
        self.mod('1135041189', {'data.bin': b'\x7fELF payload'})
        self.assertEqual(self.run_gate(onimaxxing(), ['1135041189'])['1135041189']['verdict'], 'skip')

    def test_not_downloaded_and_bad_ids_are_skipped(self):
        results = self.run_gate(onimaxxing(), ['1', '../x'])
        self.assertEqual(results['1']['reason'], 'not downloaded')
        self.assertEqual(results['../x']['reason'], 'not a Workshop id')
        # An empty folder, what a failed unpack left, is not a mod without binaries.
        os.makedirs(os.path.join(self.ws, '1'))
        self.assertEqual(self.run_gate(onimaxxing(), ['1'])['1']['reason'], 'not downloaded')

    def test_fast_track_is_skipped_on_u60(self):
        self.mod('9000000001', {'mod.yaml': b'title: Fast Track\n', 'FastTrack.dll': b'MZ fast track'})
        self.assertIn('does not run on U60', self.run_gate(onimaxxing(), ['9000000001'])['9000000001']['reason'])

    def test_data_is_cached_with_its_fetch_time(self):
        self.run_gate(onimaxxing())
        fetched = len(self.fake.urls)
        oni = gate.Onimaxxing(761015, cache=self.cache, fetch=self.fake)
        gate.gate([MID], ws=self.ws, acf=self.acf, oni=oni, depot=self.depot)
        self.assertEqual(len(self.fake.urls), fetched)  # all from the cache
        with open(os.path.join(self.cache, 'catalog.json.meta')) as f:
            self.assertLessEqual(time.time() - json.load(f)['fetchedAt'], 60)
        with self.assertRaises(ValueError):
            oni.get('../../etc/passwd')

    def test_gates_at_once_share_the_cache(self):
        # A sweep's two players install at once: both gates fetch and write the same files.
        import threading

        files, cache = onimaxxing(), tempfile.mkdtemp(dir=self.temp.name)
        barrier = threading.Barrier(4)
        fake = Fake(files)

        def fetch(url):
            data = fake(url)
            with contextlib.suppress(threading.BrokenBarrierError):
                barrier.wait(timeout=2)  # every gate fetched: they write together
            return data

        verdicts = []

        def one():
            verdicts.append(gate.gate([MID], ws=self.ws, acf=self.acf, oni=gate.Onimaxxing(761015, cache=cache, fetch=fetch), depot=self.depot))

        threads = [threading.Thread(target=one) for _ in range(4)]
        for t in threads:
            t.start()
        for t in threads:
            t.join()
        self.assertEqual([v[MID]['verdict'] for v in verdicts], ['pass'] * 4)
        self.assertEqual([f for _, _, names in os.walk(cache) for f in names if f.endswith('.tmp')], [])

    def test_unreachable_onimaxxing_skips(self):
        def down(url):
            raise ConnectionError('down')

        oni = gate.Onimaxxing(761015, cache=os.path.join(self.temp.name, 'cache2'), fetch=down)
        result = gate.gate([MID], ws=self.ws, acf=self.acf, oni=oni, depot=self.depot)[MID]
        self.assertEqual(result['verdict'], 'skip')

    def run_builds(self, by_build, build=761015):
        """The gate on BUILD with onimaxxing's data per build ({build: files})."""
        urls = []

        def fetch(url):
            urls.append(url)
            b, rel = url.split('/mods-data/', 1)[1].split('/', 1)
            files = by_build.get(int(b), {})
            return json.dumps(files[rel]).encode() if rel in files else None

        cache = os.path.join(tempfile.mkdtemp(dir=self.temp.name), str(build))
        oni = gate.Onimaxxing(build, cache=cache, fetch=fetch)
        return gate.gate([MID], ws=self.ws, acf=self.acf, oni=oni, depot=self.depot, builds=(766087, 764961, 761015, 744825))[MID]

    def test_no_data_on_the_build_takes_the_newest_build_that_reviewed_the_upload(self):
        result = self.run_builds({764961: onimaxxing(), 744825: onimaxxing()})
        self.assertEqual(result['verdict'], 'pass')
        self.assertIn('on build 764961 (onimaxxing has no data for it on 761015)', result['reason'])
        # An older build's review serves when the newer ones have none.
        self.assertIn('on build 744825', self.run_builds({744825: onimaxxing()})['reason'])

    def test_the_fallback_needs_the_same_upload_and_files(self):
        other = onimaxxing(versions=[{'file': '1', 'version': '0.9', 'reviewed': True}])
        self.assertEqual(self.run_builds({764961: other})['verdict'], 'skip')
        moved = onimaxxing(facts={'id': MID, 'hcontentFile': str(HANDLE), 'managed': [{'path': 'DirectOrders.dll', 'sha256': '0' * 64}]})
        self.assertEqual(self.run_builds({764961: moved})['verdict'], 'skip')
        flagged = onimaxxing(analysis={'malware': True})
        self.assertEqual(self.run_builds({764961: flagged})['verdict'], 'skip')
        self.assertIn('no other build reviewed', self.run_builds({})['reason'])

    def test_a_build_with_data_decides_alone(self):
        unreviewed = onimaxxing(versions=[{'file': str(HANDLE), 'version': '1.1.1', 'reviewed': False}])
        result = self.run_builds({761015: unreviewed, 764961: onimaxxing()})
        self.assertEqual(result['verdict'], 'skip')
        self.assertIn('not reviewed', result['reason'])

    def test_build_from_game_folder(self):
        with mock.patch.dict(os.environ, {'ONI_GAME_BUILD': '', 'ONI_GAME_DIR': '/x/oni-linux-761015'}):
            self.assertEqual(gate.game_build(), 761015)
        with mock.patch.dict(os.environ, {'ONI_GAME_BUILD': '', 'ONI_GAME_DIR': '/x/oni-linux'}):
            self.assertEqual(gate.game_build(), gate.U59_BUILD)


class Profile(unittest.TestCase):
    def test_profile_installs_nothing_the_gate_skips(self):
        with tempfile.TemporaryDirectory() as temp:
            with (
                mock.patch.object(ws_mods, 'WS', os.path.join(temp, 'ws')),
                mock.patch.object(ws_mods, 'unpack', lambda i: None),
                mock.patch.object(ws_mods, 'gate', lambda ids: {i: {'id': i, 'verdict': 'skip', 'reason': 'not reviewed'} for i in ids}),
            ):
                with self.assertRaises(ws_mods.GateSkipped) as caught:
                    ws_mods.profile(os.path.join(temp, 'mods'), ['3823197258'])
            self.assertIn('3823197258: not reviewed', str(caught.exception))
            self.assertFalse(os.path.exists(os.path.join(temp, 'mods')))

    def test_unpack_takes_the_main_checkouts_copy_and_leaves_no_empty_folder(self):
        with tempfile.TemporaryDirectory() as temp:
            ws, shared = os.path.join(temp, 'ws'), os.path.join(temp, 'main', 'ws')
            os.makedirs(os.path.join(shared, '9000000001'))
            with open(os.path.join(shared, '9000000001', 'FastTrack.dll'), 'wb') as f:
                f.write(b'MZ fast track')
            os.makedirs(os.path.join(ws, '9000000001'))  # left empty by an earlier failed unpack
            with (
                mock.patch.object(ws_mods, 'WS', ws),
                mock.patch.object(ws_mods, 'CONTENT', os.path.join(temp, 'content')),
                mock.patch.object(ws_mods, 'main_ws', lambda: shared),
            ):
                self.assertEqual(ws_mods.unpack('9000000001'), os.path.join(ws, '9000000001'))
                self.assertEqual(os.listdir(os.path.join(ws, '9000000001')), ['FastTrack.dll'])
                # Nowhere to take it from: no folder, so the gate says not downloaded.
                self.assertIsNone(ws_mods.unpack('9000000002'))
                self.assertFalse(os.path.exists(os.path.join(ws, '9000000002')))

    def test_steamcmd_is_the_main_checkouts_when_the_worktree_has_none(self):
        with tempfile.TemporaryDirectory() as temp:
            tree, main = os.path.join(temp, 'tree'), os.path.join(temp, 'main')
            own, shared = (os.path.join(r, 'out', 'local-tools', 'steamcmd') for r in (tree, main))
            find = lambda env: ws_mods.steamcmd_folder(env, tree, lambda root: main)
            self.assertEqual(find({}), own)  # neither has it: this checkout's, as before
            os.makedirs(shared)
            open(os.path.join(shared, 'steamcmd.sh'), 'w').close()
            self.assertEqual(find({}), shared)
            os.makedirs(own)
            open(os.path.join(own, 'steamcmd.sh'), 'w').close()
            self.assertEqual(find({}), own)
            self.assertEqual(find({'ONI_STEAMCMD': '/elsewhere'}), '/elsewhere')


class Layouts(unittest.TestCase):
    """unpack's sources: SteamCMD's legacy zip or plain folder, else DepotDownloader's plain
    files, whose .DepotDownloader folder is not the mod's."""

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.ws = os.path.join(self.temp.name, 'ws')
        self.content = os.path.join(self.temp.name, 'steamcmd')
        self.depot = os.path.join(self.temp.name, 'depotdownloader', 'ws')
        patches = [
            mock.patch.object(ws_mods, 'WS', self.ws),
            mock.patch.object(ws_mods, 'CONTENT', self.content),
            mock.patch.object(ws_mods, 'DEPOTDL', os.path.dirname(self.depot)),
            mock.patch.object(ws_mods, 'DEPOTDL_CONTENT', self.depot),
            mock.patch.object(ws_mods, 'DEPOTDL_HANDLES', os.path.join(self.depot, 'handles.json')),
            mock.patch.object(ws_mods, 'main_ws', lambda: None),
        ]
        for p in patches:
            p.start()
            self.addCleanup(p.stop)

    def tearDown(self):
        self.temp.cleanup()

    def write(self, root, files):
        for name, data in files.items():
            path = os.path.join(root, name)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, 'wb') as f:
                f.write(data)

    def tree(self, root):
        return sorted(os.path.relpath(os.path.join(b, n), root) for b, _, names in os.walk(root) for n in names)

    def depot_download(self, mid, files):
        meta = {'.DepotDownloader/457140_1920473549218534375.manifest': b'manifest', '.DepotDownloader/depot.config': b'config'}
        self.write(os.path.join(self.depot, mid), {**meta, **files})

    def test_depotdownloaders_plain_files_are_unpacked_without_its_folder(self):
        self.depot_download(MID, {'DirectOrders.dll': DLL, 'mod.yaml': b'title: x\n', 'archived_versions/U59/DirectOrders.dll': DLL, 'data.bin': b'not a zip'})
        self.assertTrue(ws_mods.downloaded(MID))
        self.assertEqual(ws_mods.unpack(MID), os.path.join(self.ws, MID))
        self.assertEqual(self.tree(os.path.join(self.ws, MID)), ['DirectOrders.dll', 'archived_versions/U59/DirectOrders.dll', 'data.bin', 'mod.yaml'])

    def test_a_folder_with_only_depotdownloaders_state_is_not_a_download(self):
        self.depot_download(MID, {})
        self.assertFalse(ws_mods.downloaded(MID))
        self.assertIsNone(ws_mods.unpack(MID))
        self.assertFalse(os.path.exists(os.path.join(self.ws, MID)))

    def test_steamcmds_legacy_zip_comes_first(self):
        data = io.BytesIO()
        with zipfile.ZipFile(data, 'w') as z:
            z.writestr('DirectOrders.dll', DLL)
            z.writestr('archived_versions\\U59\\DirectOrders.dll', DLL)
        self.write(os.path.join(self.content, MID), {'123_legacy.bin': data.getvalue()})
        self.depot_download(MID, {'Other.dll': DLL})
        self.assertTrue(ws_mods.downloaded(MID))
        ws_mods.unpack(MID)
        self.assertEqual(self.tree(os.path.join(self.ws, MID)), ['DirectOrders.dll', 'archived_versions/U59/DirectOrders.dll'])

    def run_depotdownloader(self, output, files=None):
        def run(cmd, **kwargs):
            if cmd[0] == 'wslpath':
                return mock.Mock(stdout='E:\\x\n', returncode=0)
            self.assertIn('-remember-password', cmd)
            self.assertIs(kwargs.get('stdin'), ws_mods.subprocess.DEVNULL)
            if files:
                self.depot_download(MID, files)
            return mock.Mock(stdout=output, stderr='', returncode=0)

        with mock.patch.object(ws_mods.subprocess, 'run', run), contextlib.redirect_stdout(io.StringIO()):
            return ws_mods.depotdownloader(MID)

    def test_depotdownloader_records_the_manifest_as_the_upload_handle(self):
        out = "Logging 'u' into Steam3...\n Done!\nManifest 1920473549218534375 (11/29/2026 05:47:29)\nTotal downloaded: 1 bytes\n"
        self.assertEqual(self.run_depotdownloader(out, {'DirectOrders.dll': DLL}), '1920473549218534375')
        with open(ws_mods.DEPOTDL_HANDLES) as f:
            self.assertEqual(json.load(f), {MID: '1920473549218534375'})
        with mock.patch.dict(os.environ, {}):
            self.assertEqual(gate.upload_handles(os.path.join(self.temp.name, 'none.acf'), ws_mods.DEPOTDL_HANDLES), {MID: '1920473549218534375'})

    def test_a_failed_download_leaves_no_folder_and_a_refused_login_stops(self):
        self.assertIsNone(self.run_depotdownloader("Logging 'u' into Steam3...\n Done!\nError: item not found\n", {'Partial.dll': DLL}))
        self.assertFalse(os.path.exists(os.path.join(self.depot, MID)))
        with self.assertRaises(ws_mods.LoginRefused):
            self.run_depotdownloader("Logging 'u' into Steam3...\nEnter account password for \"u\": \n")


if __name__ == '__main__':
    unittest.main()
