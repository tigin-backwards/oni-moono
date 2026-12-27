"""runq's Windows isolation and legacy bridge, without Windows: the job environment and folders,
the volume settings, the rules a game's command line must keep, cleanup through a fake backend
that records calls, and the shim's take of the legacy locks."""

import fcntl, json, os, subprocess, tempfile, time, unittest

import helpers  # noqa: F401
from runqlib import cleanup, config, legacy, shim, winenv

CFG = config.DEFAULTS
TEMP = 'C:\\Users\\u\\AppData\\Local\\Temp'


def job(kind='windows', id='j0000042', **extra):
    d = {'id': id, 'dir': f'/tmp/runs/{id}', 'owner': 'o', 'level': 'study', 'kind': kind, 'needs': config.kind_needs(CFG, kind)}
    d.update(extra)
    return d


class Environment(unittest.TestCase):
    def test_windows_job_gets_its_own_folders_and_rules(self):
        caller = {'PATH': '/usr/bin', 'WSLENV': 'FOO/p', 'ONI_WIN_MONITOR': '1', 'DISPLAY': ':0'}
        base = winenv.filter_env(caller, CFG['env_allow'])
        j = job()
        env = winenv.job_env(base, j, {'lanes': [], 'needs': j['needs']}, CFG, TEMP)
        self.assertEqual(env['ONI_RUN_HOME'], TEMP + '\\oni-runq\\j0000042\\home')
        self.assertEqual(env['ONI_WIN_STAGE'], TEMP + '\\oni-runq\\j0000042\\stage')
        self.assertEqual(env['ONI_WIN_MONITOR'], '2')  # never monitor 1, whatever the caller set
        self.assertEqual(env['ONI_HOST_NO_DIALOG'], '1')
        wslenv = env['WSLENV'].split(':')
        self.assertEqual(wslenv[0], 'FOO/p')
        for name in ('ONI_HOST_NO_DIALOG', 'ONI_RUN_HOME', 'ONI_WIN_STAGE', 'ONI_WIN_MONITOR'):
            self.assertIn(name, wslenv)
        self.assertNotIn('DISPLAY', env)
        self.assertEqual(env['SDL_AUDIODRIVER'], 'dummy')

    def test_monitor_option_moves_one_job_and_its_rule(self):
        # --monitor 1 (a run the user allowed there): that job's env and rule say 1, others stay 2.
        j = job(monitor=1)
        env = winenv.job_env({}, j, {'lanes': [], 'needs': j['needs']}, CFG, TEMP)
        self.assertEqual(env['ONI_WIN_MONITOR'], '1')
        self.assertEqual(winenv.job_monitor(j, CFG), 1)
        self.assertEqual(winenv.job_monitor(job(), CFG), 2)
        on1 = 'OniMoono.exe -monitor 1 --no-focus --run-home C:\\x\\oni-runq\\j0000042\\home'
        self.assertEqual(winenv.violations(on1, winenv.job_monitor(j, CFG)), [])
        self.assertTrue(winenv.violations(on1, winenv.job_monitor(job(), CFG)))

    def test_callers_run_home_is_kept_and_matched(self):
        j = job()
        env = winenv.job_env({'ONI_RUN_HOME': 'C:\\runs\\gc79-home'}, j, {'lanes': [], 'needs': j['needs']}, CFG, TEMP)
        self.assertEqual(env['ONI_RUN_HOME'], 'C:\\runs\\gc79-home')
        self.assertEqual(winenv.run_home_matches('j0000042', env), ['\\oni-runq\\j0000042\\', 'C:\\runs\\gc79-home'])

    def test_linux_job_has_no_windows_folders(self):
        j = job('linux-player')
        env = winenv.job_env({}, j, {'lanes': [3], 'needs': j['needs']}, CFG, TEMP)
        self.assertNotIn('ONI_RUN_HOME', env)
        self.assertEqual(env['RUNQ_LANES'], '3')
        self.assertEqual((env['E2E_MEMORY_GB'], env['E2E_MAX_PLAYERS']), ('6', '1'))

    def test_proxies_reach_the_job(self):
        # scripts/e2e-klei-unreachable.sh points every proxy variable at a closed port.
        names = ('http_proxy', 'https_proxy', 'all_proxy', 'no_proxy', 'HTTP_PROXY', 'HTTPS_PROXY', 'ALL_PROXY', 'NO_PROXY')
        caller = {n: 'http://u:secret@127.0.0.1:9' for n in names}
        caller['ftp_proxy_x'] = 'dropped'
        j = job('linux-player')
        env = winenv.job_env(winenv.filter_env(caller, CFG['env_allow']), j, {'lanes': [3], 'needs': j['needs']}, CFG, TEMP)
        self.assertEqual({n: env.get(n) for n in names}, {n: caller[n] for n in names})
        self.assertNotIn('ftp_proxy_x', env)

    def test_job_environment_files_are_private(self):
        with tempfile.TemporaryDirectory() as d:
            shim.write_json(os.path.join(d, 'env.json'), {'https_proxy': 'http://u:secret@proxy:3128'}, private=True)
            self.assertEqual(os.stat(os.path.join(d, 'env.json')).st_mode & 0o777, 0o600)
            shim.write_json(os.path.join(d, 'env.json'), {}, private=True)  # a rewrite stays private
            self.assertEqual(os.stat(os.path.join(d, 'env.json')).st_mode & 0o777, 0o600)

    def test_wsl_path(self):
        self.assertEqual(winenv.wsl_path('C:\\Users\\u\\x'), '/mnt/c/Users/u/x')
        with self.assertRaises(ValueError):
            winenv.wsl_path('/home/u')


class Interop(unittest.TestCase):
    """Jobs start Windows processes through a WSL session's interop socket that does not give
    them PreferSystem32Images (init's does: Doorstop's winhttp.dll then never loads)."""

    def test_sockets_of_live_relays_longest_lived_first_wsls_own_last(self):
        with tempfile.TemporaryDirectory() as d:
            sleeper = subprocess.Popen(['sleep', '30'])
            try:
                for pid in (1, os.getpid(), sleeper.pid, 999999999):
                    open(os.path.join(d, f'{pid}_interop'), 'w').close()
                open(os.path.join(d, 'other'), 'w').close()
                found = [pid for _, pid in winenv.interop_sockets(d)]
                self.assertEqual(found, [os.getpid(), sleeper.pid, 1])  # the dead relay's is left out
            finally:
                sleeper.kill()
                sleeper.wait()

    def test_choose_skips_sockets_that_prefer_system32(self):
        fake = winenv.FakeWindows()
        fake.policy = {'/run/WSL/1_interop': True, '/run/WSL/750_interop': True, '/run/WSL/900_interop': False}
        sockets = [('/run/WSL/750_interop', 750), ('/run/WSL/900_interop', 900), ('/run/WSL/1_interop', 1)]
        self.assertEqual(winenv.choose_interop(sockets, fake.prefers_system32), '/run/WSL/900_interop')
        fake.policy = {'/run/WSL/750_interop': None}
        self.assertIsNone(winenv.choose_interop(sockets, fake.prefers_system32))


class Volume(unittest.TestCase):
    def prefs(self, text):
        with tempfile.TemporaryDirectory() as home:
            path = os.path.join(home, 'Documents', 'Klei', 'OxygenNotIncluded', 'kplayerprefs.yaml')
            if text is not None:
                os.makedirs(os.path.dirname(path))
                with open(path, 'w') as f:
                    f.write(text)
            winenv.mute_prefs(home)
            with open(path) as f:
                return f.read()

    def test_new_prefs(self):
        out = self.prefs(None)
        for v in winenv.VOLUMES:
            self.assertIn(f'  {v}: 0', out)

    def test_empty_floats(self):
        out = self.prefs('strings:\n  AutoResumeSaveFile: x\nints:\n  FullScreen: 0\nfloats: {}\n')
        self.assertIn('AutoResumeSaveFile: x', out)
        self.assertIn('FullScreen: 0', out)
        self.assertIn('  Volume_Master: 0', out)
        self.assertNotIn('{}\n', out.split('floats:')[1])

    def test_existing_volumes_replaced(self):
        out = self.prefs('strings: {}\nfloats:\n  Volume_Master: 0.8\n  UIScale: 1\nints: {}\n')
        self.assertNotIn('0.8', out)
        self.assertIn('  UIScale: 1', out)
        self.assertEqual(out.count('Volume_Master'), 1)
        self.assertIn('ints: {}', out)

    def test_custom_data_folder(self):
        # The launcher's game data folder (#210): the mute goes there, never to the default.
        with tempfile.TemporaryDirectory() as home:
            record = os.path.join(home, 'AppData', 'Local', 'oni-moono', 'data-folder.json')
            os.makedirs(os.path.dirname(record))
            with open(record, 'w') as f:
                f.write('{"folder": "Z:\\\\nowhere\\\\Klei\\\\OxygenNotIncluded"}')
            winenv.mute_prefs(home)
            self.assertFalse(os.path.exists(os.path.join(home, 'Documents')), 'a missing custom folder: nothing written')
            with open(record, 'w') as f:
                f.write('{ damaged')
            winenv.mute_prefs(home)
            self.assertFalse(os.path.exists(os.path.join(home, 'Documents')), 'an unreadable record: nothing written')
            with open(record, 'w') as f:
                f.write('{}')
            winenv.mute_prefs(home)
            self.assertTrue(os.path.exists(os.path.join(home, 'Documents', 'Klei', 'OxygenNotIncluded', 'kplayerprefs.yaml')))

    def test_data_folder_maps_the_record(self):
        with tempfile.TemporaryDirectory() as home:
            record = os.path.join(home, 'AppData', 'Local', 'oni-moono', 'data-folder.json')
            os.makedirs(os.path.dirname(record))
            with open(record, 'w') as f:
                f.write('{"folder": "C:\\\\Users\\\\x\\\\AppData\\\\Local\\\\Klei\\\\OxygenNotIncluded"}')
            folder = '/mnt/c/Users/x/AppData/Local/Klei/OxygenNotIncluded'
            self.assertEqual(winenv.data_folder(home), folder if os.path.isdir(folder) else None)


class Rules(unittest.TestCase):
    def test_violations(self):
        good = 'C:\\x\\OniMoono.exe --game G --run-home H -screen-fullscreen 0 -monitor 2 --no-focus'
        self.assertEqual(winenv.violations(good, 2), [])
        self.assertTrue(winenv.violations(good.replace(' --no-focus', ''), 2))
        self.assertTrue(winenv.violations(good.replace('-monitor 2', '-monitor 1'), 2))
        self.assertTrue(winenv.violations(good + ' ' + winenv.BACKGROUND, 2))
        # The original has no --no-focus of ours.
        self.assertEqual(winenv.violations('E:\\c\\BrutalNotIncluded.exe -logFile H\\Player.log -screen-fullscreen 0 -monitor 2', 2), [])

    def test_rule_breaks_of_a_jobs_games(self):
        good = {'pid': 1, 'cmdline': 'C:\\T\\oni-runq\\j1\\stage\\host\\OniMoono.exe --run-home H -monitor 2 --no-focus'}
        focused = {'pid': 2, 'cmdline': 'C:\\T\\oni-runq\\j1\\stage\\host\\OniMoono.exe --run-home H -screen-fullscreen 0'}
        watcher = {'pid': 3, 'cmdline': '"C:\\T\\oni-runq\\j1\\stage\\host\\OniMoono.exe" --crash-watch 194 1a0'}
        pinned = {'pid': 4, 'cmdline': good['cmdline'] + ' ' + winenv.BACKGROUND}
        self.assertEqual(winenv.rule_breaks([good, watcher], 2), [])
        broken = winenv.rule_breaks([focused], 2)
        self.assertTrue(any('--no-focus' in b for b in broken) and any('monitor 2' in b for b in broken), broken)
        self.assertTrue(winenv.rule_breaks([pinned], 2))

    def test_classification(self):
        self.assertTrue(winenv.legacy_test_game('OniMoono.exe --run-home C:\\T\\oni-brutal\\run-home'))
        self.assertTrue(winenv.legacy_test_game('X.exe -logFile C:\\h\\Player.log'))
        self.assertFalse(winenv.legacy_test_game('"C:\\Program Files (x86)\\Steam\\steamapps\\common\\OxygenNotIncluded\\OxygenNotIncluded.exe"'))
        self.assertFalse(winenv.legacy_test_game('OniMoono.exe --run-home C:\\T\\oni-runq\\j0000001\\home'))

    def test_user_in_oni_needs_a_game_of_theirs(self):
        user = {'pid': 5, 'cmdline': '"C:\\Program Files (x86)\\Steam\\steamapps\\common\\OxygenNotIncluded\\OxygenNotIncluded.exe"'}
        moono = {
            'pid': 6,
            'cmdline': '"C:\\Users\\u\\AppData\\Local\\oni-moono\\versioned\\OniMoono.exe" -- "C:\\Steam\\steamapps\\common\\OxygenNotIncluded\\OxygenNotIncluded.exe"',
        }
        orig = {'pid': 7, 'cmdline': 'BrutalNotIncluded-763023.exe -logFile C:\\T\\oni-runq\\j0000213\\home\\Player.log -monitor 2'}
        bepinex = {'pid': 8, 'cmdline': '"E:\\Development\\u59bake\\TestingNotIncluded\\TestingNotIncluded.exe" -popupwindow -logFile E:\\x\\unity.log'}
        # Test games, whatever Steam's RunningAppID says (a stale or test-set value): not the user.
        self.assertFalse(winenv.user_playing([orig, bepinex]))
        self.assertFalse(winenv.user_playing([]))
        self.assertTrue(winenv.user_playing([orig, user]))
        self.assertTrue(winenv.user_playing([moono]))
        # A test build they play from Downloads is theirs; a test's run from there is not.
        given = '"C:\\Users\\u\\Downloads\\moono-test\\player\\OniMoono.exe"'
        self.assertTrue(winenv.user_playing([{'pid': 9, 'cmdline': given}]))
        self.assertFalse(winenv.legacy_test_game(given))
        self.assertFalse(winenv.user_playing([{'pid': 9, 'cmdline': given + ' --run-home C:\\T\\h'}]))
        self.assertTrue(winenv.legacy_test_game(bepinex['cmdline']))
        # A game the daemon tied to a job is not the user's.
        self.assertFalse(winenv.user_playing([user], attributed={5}))

    def test_moonos_launcher_alone_is_not_the_user_playing(self):
        exe = '"C:\\Users\\u\\AppData\\Local\\oni-moono\\versioned\\OniMoono.exe"'

        def player(pid, parent, loaded=False, args='', created=1000, unread=0):
            return {'pid': pid, 'parent': parent, 'cmdline': exe + args, 'created': created, 'loaded': loaded, 'unread': unread}

        entry, watch = player(10, 1, loaded=None), player(11, 10, loaded=None, args=' --crash-watch 240 24c')
        launcher = player(12, 10)
        idle = [entry, watch, launcher, player(13, 12, loaded=None, args=' --crash-watch 224 230')]
        self.assertFalse(winenv.user_playing(idle, now=5000))
        # Play: the game runs under the launcher, from its first second.
        self.assertTrue(winenv.user_playing([*idle, player(14, 12, loaded=True)], now=5000))
        self.assertTrue(winenv.user_playing([*idle, player(14, 12, created=4990)], now=5000))
        # Without the launcher the game is the entry point's child itself.
        self.assertTrue(winenv.user_playing([entry, player(12, 10, loaded=True)], now=5000))
        self.assertTrue(winenv.user_playing([entry, launcher], now=1030))
        # What can't be read (the sandboxed game) counts as a game.
        self.assertTrue(winenv.user_playing([entry, player(12, 10, loaded=None)], now=5000))
        self.assertTrue(winenv.user_playing([entry, player(12, 10, unread=1)], now=5000))
        # The launcher is still the user's, never a test game to end.
        self.assertFalse(winenv.legacy_test_game(launcher['cmdline']))

    def test_background_games_are_neither_tests_to_kill_nor_the_users(self):
        paths = CFG['background_game_paths']
        g = {'pid': 9, 'created': 100, 'cmdline': '"E:\\Development\\u59bake\\TestingNotIncluded\\TestingNotIncluded.exe" -popupwindow'}
        self.assertTrue(winenv.background_game(g['cmdline'], paths))
        self.assertFalse(winenv.background_game('"E:\\Development\\Other\\X.exe"', paths))
        self.assertFalse(winenv.user_playing([g]))
        self.assertEqual(winenv.attribute([g], 50, background=paths), [])

    def test_steam_tracked_processes(self):
        log = """[t] AppID 457140 adding PID 15016 as a tracked process "x"
[t] AppID 457140 adding PID 45716 as a tracked process "y"
[t] AppID 457140 no longer tracking PID 15016, exit code 0
[t] AppID 999 adding PID 7 as a tracked process "z"
"""
        self.assertEqual(winenv.steam_tracked(log), {45716})
        self.assertEqual(winenv.steam_tracked(log + '[t] Remove 457140 from running list\n'), set())

    def test_a_jobs_games_are_only_its_own(self):
        # j0000321's own game, run from its stage with its run home; an onimaxxing tester that only
        # started while it ran (j0000321 and j0000346 were stopped for one); another job's; the
        # user's; a test game outside runq under its own home.
        matches = winenv.run_home_matches('j0000321', {'ONI_RUN_HOME': 'C:\\T\\oni-runq\\j0000321\\home'})
        games = [
            {'pid': 1, 'created': 100, 'cmdline': '"C:\\T\\oni-runq\\j0000321\\stage\\host\\OniMoono.exe" --run-home C:\\T\\oni-runq\\j0000321\\home'},
            {'pid': 2, 'created': 120, 'cmdline': '"E:\\Development\\TestingNotIncluded\\TestingNotIncluded.exe" -popupwindow -logFile E:\\x\\unity.log'},
            {'pid': 3, 'created': 130, 'cmdline': 'OniMoono.exe --run-home C:\\T\\oni-runq\\j0000009\\home'},
            {'pid': 4, 'created': 140, 'cmdline': '"C:\\Steam\\steamapps\\common\\OxygenNotIncluded\\OxygenNotIncluded.exe"'},
            {'pid': 5, 'created': 150, 'cmdline': 'X.exe -logFile C:\\T\\oni-brutal\\qa-win\\home-original\\Player.log'},
        ]
        self.assertEqual([g['pid'] for g in winenv.attribute(games, matches, CFG['background_game_paths'])], [1])
        # A caller's own run home outside oni-runq counts (gc79's %TEMP%\\oni-gc79 homes).
        gc = winenv.run_home_matches('j0000184', {'ONI_RUN_HOME': 'C:\\T\\oni-gc79\\home-hf1'})
        g = {'pid': 6, 'created': 1, 'cmdline': 'OniMoono.exe --run-home C:\\T\\oni-gc79\\home-hf1'}
        self.assertEqual(len(winenv.attribute([g], gc)), 1)

    def test_onimaxxing_copies_are_background(self):
        for exe in (
            'TestingNotIncluded\\TestingNotIncluded.exe',
            'TestingNotIncluded-U59-744825\\TestingNotIncluded.exe',
            'SimNotIncluded\\SimNotIncluded.exe',
            'DataNotIncluded-U60-761015\\DataNotIncluded.exe',
            'u59bake\\TestingNotIncluded\\TestingNotIncluded.exe',
        ):
            self.assertTrue(winenv.background_game(f'"E:\\Development\\{exe}" -popupwindow', CFG['background_game_paths']), exe)
        # Our test original's copy is not one.
        self.assertFalse(winenv.background_game('"E:\\Development\\BrutalNotIncluded\\BrutalNotIncluded.exe" -logFile x', CFG['background_game_paths']))

    def test_every_windows_jobs_game_is_unthrottled(self):
        jobs = [
            {'id': 'j1', 'kind': 'windows', 'needs': {'windows': 1}, 'env': {}, 'games': [{'pid': 9, 'created': 5}]},
            {'id': 'j2', 'kind': 'win-perf', 'needs': {'windows': 1, 'perf': 1}, 'env': {}},
            {'id': 'j3', 'kind': 'check', 'needs': {'cpu': 8}},
        ]
        got = winenv.boost_targets(jobs, CFG)
        self.assertIn(('j1', ('match', '\\oni-runq\\j1\\'), 'Normal'), got)
        self.assertIn(('j1', ('pid', 9, 5), 'Normal'), got)
        self.assertIn(('j2', ('match', '\\oni-runq\\j2\\'), 'High'), got)
        self.assertFalse([t for t in got if t[0] == 'j3'])

    def test_short_matches_refused(self):
        w = winenv.Windows()
        for bad in ('', 'OniMoono', '.exe'):
            with self.assertRaises(ValueError):
                w.kill(bad)
            with self.assertRaises(ValueError):
                w.boost(bad)

    def test_remove_only_job_folders(self):
        with self.assertRaises(ValueError):
            winenv.Windows().remove('C:\\Users\\u\\Documents')
        with self.assertRaises(ValueError):
            winenv.Windows().remove_test_prefs('C:\\Users\\u\\Documents')
        # Never the game's key, only the tests' root.
        self.assertEqual(winenv.test_prefs_key('C:\\T\\oni-runq\\j1'), 'HKCU\\Software\\OniMoonoTests\\C:\\T\\oni-runq\\j1')


class Cleanup(unittest.TestCase):
    def test_kills_the_jobs_games_by_pid_and_start_time(self):
        with tempfile.TemporaryDirectory() as d:
            j = job(dir=d, win_temp=TEMP, windows_used=True)
            with open(os.path.join(d, 'games.json'), 'w') as f:
                json.dump(
                    [
                        {'pid': 9936, 'created': 1000, 'cmdline': 'B.exe -logFile ' + TEMP + '\\oni-runq\\j0000042\\home\\Player.log'},
                        {'pid': 77, 'created': 5, 'cmdline': '"E:\\\\Development\\\\TestingNotIncluded\\\\T.exe"'},
                    ],
                    f,
                )
            fake = winenv.FakeWindows(TEMP)
            fake.procs = [{'pid': 9936, 'created': 1000, 'cmdline': 'B.exe -logFile C:\\T\\oni-brutal\\qa-win\\home-original\\Player.log'}]
            cleanup.windows_cleanup(j, fake, lambda s: None)
            self.assertIn(('killpid', 9936, 1000), fake.calls)
            self.assertNotIn(('killpid', 77, 5), fake.calls)  # not the job's own
            self.assertEqual(fake.procs, [])

    def test_windows_cleanup_kills_by_run_home_then_removes(self):
        with tempfile.TemporaryDirectory() as d:
            j = job(dir=d, win_temp=TEMP, windows_used=True)
            with open(os.path.join(d, 'env.json'), 'w') as f:
                json.dump({'ONI_RUN_HOME': TEMP + '\\oni-runq\\j0000042\\home'}, f)
            fake = winenv.FakeWindows(TEMP)
            fake.procs = [
                {'pid': 1, 'name': 'OniMoono.exe', 'cmdline': 'OniMoono.exe --run-home ' + TEMP + '\\oni-runq\\j0000042\\home'},
                {'pid': 2, 'name': 'OniMoono.exe', 'cmdline': 'OniMoono.exe'},  # the user's
            ]
            lines = []
            cleanup.windows_cleanup(j, fake, lines.append)
            self.assertEqual(
                fake.calls,
                [
                    ('kill', '\\oni-runq\\j0000042\\'),
                    ('remove', TEMP + '\\oni-runq\\j0000042'),
                    ('prefs', 'HKCU\\Software\\OniMoonoTests\\' + TEMP + '\\oni-runq\\j0000042'),
                ],
            )
            self.assertEqual([p['pid'] for p in fake.procs], [2])

    def test_keep_home(self):
        with tempfile.TemporaryDirectory() as d:
            j = job(dir=d, win_temp=TEMP, windows_used=True, keep_home=1)
            fake = winenv.FakeWindows(TEMP)
            cleanup.windows_cleanup(j, fake, lambda s: None)
            self.assertEqual([c[0] for c in fake.calls], ['kill'])

    def test_main_clears_the_shims_legacy_entries(self):
        with tempfile.TemporaryDirectory() as d:
            locks = os.path.join(d, 'locks')
            os.makedirs(locks)
            sleeper = subprocess.Popen(['sleep', '30'])
            try:
                start = legacy.process_start(sleeper.pid)
                with open(os.path.join(locks, 'perf.wanted'), 'w') as f:
                    f.write(f'{sleeper.pid}\n')
                with open(os.path.join(locks, 'players.json'), 'w') as f:
                    json.dump(
                        [
                            {'pid': sleeper.pid, 'start': start, 'gb': 6, 'label': 'runq j1'},
                            {'pid': os.getpid(), 'start': legacy.process_start(os.getpid()), 'gb': 3, 'label': 'other'},
                        ],
                        f,
                    )
                for name, data in (('job.json', {'id': 'j1', 'dir': d}), ('grant.json', {'lock_dir': locks}), ('shim.json', {'pid': sleeper.pid})):
                    with open(os.path.join(d, name), 'w') as f:
                        json.dump(data, f)
                cleanup.main(d, environ={'SERVICE_RESULT': 'success', 'EXIT_CODE': 'exited', 'EXIT_STATUS': '0'})
                self.assertFalse(os.path.exists(os.path.join(locks, 'perf.wanted')))
                self.assertEqual([e['label'] for e in legacy.read_ledger(locks)], ['other'])
                with open(os.path.join(d, 'cleanup.json')) as f:
                    self.assertEqual(json.load(f)['exit_status'], '0')
            finally:
                sleeper.kill()
                sleeper.wait()


class Bridge(unittest.TestCase):
    def test_holds_take_in_order_and_lose_races_whole(self):
        with tempfile.TemporaryDirectory() as locks:
            h = shim.Holds({'id': 'j7', 'cwd': '/'}, locks)
            h.take({'needs': {'perf': 1, 'windows': 1, 'players': 1, 'mem': 6}, 'lanes': [5], 'lane_locks': 'shim'})
            self.assertEqual(legacy.wanted_pid(locks), os.getpid())
            self.assertEqual(len(legacy.read_ledger(locks)), 1)
            self.assertEqual(len(h.fds), 3)
            h.release()
            self.assertIsNone(legacy.wanted_pid(locks))
            self.assertEqual(legacy.read_ledger(locks), [])
            # An old script holds windows-game.lock: nothing stays held.
            other = open(os.path.join(locks, 'windows-game.lock'), 'a')
            fcntl.flock(other, fcntl.LOCK_EX)
            with self.assertRaises(legacy.LostRace):
                h.take({'needs': {'perf': 1, 'windows': 1}, 'lanes': []})
            self.assertEqual(h.fds, [])
            self.assertIsNone(legacy.wanted_pid(locks))
            f = open(os.path.join(locks, 'perf.lock'), 'a')
            fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)  # free again
            f.close()
            other.close()

    def test_perf_wanted_of_a_live_old_script_is_a_lost_race(self):
        with tempfile.TemporaryDirectory() as locks:
            sleeper = subprocess.Popen(['sleep', '30'])
            try:
                with open(os.path.join(locks, 'perf.wanted'), 'w') as f:
                    f.write(f'{sleeper.pid}\n')
                h = shim.Holds({'id': 'j8'}, locks)
                with self.assertRaises(legacy.LostRace):
                    h.take({'needs': {'perf': 1}, 'lanes': []})
                # The daemon's own drain claim is replaced.
                h.take({'needs': {'perf': 1}, 'lanes': [], 'daemon_pid': sleeper.pid})
                self.assertEqual(legacy.wanted_pid(locks), os.getpid())
                h.release()
            finally:
                sleeper.kill()
                sleeper.wait()

    def test_scan_counts_occupants_outside_runq(self):
        with tempfile.TemporaryDirectory() as locks:
            cfg = config.merge(CFG, {'legacy_perf_patterns': [r'^sleep 4242'], 'capacity': {'lane_first': 101, 'lane_last': 103}})
            holder = subprocess.Popen(['flock', '-s', os.path.join(locks, 'perf.lock'), 'sleep', '30'])
            lane = subprocess.Popen(['flock', os.path.join(locks, 'lane-102.lock'), 'sleep', '30'])
            win = subprocess.Popen(['flock', os.path.join(locks, 'windows-game.lock'), 'sleep', '30'])
            try:
                deadline = time.time() + 20  # until each flock holds its lock
                names = ('perf.lock', 'lane-102.lock', 'windows-game.lock')
                while not all(legacy.flock_holders(os.path.join(locks, n)) for n in names) and time.time() < deadline:
                    time.sleep(0.05)
                procs = [(1, 'sleep 4242'), (2, '/bin/bash scripts/qa.sh perf')]
                ext, free = legacy.scan(cfg, locks, procs=procs, port_busy=lambda p: False, display_busy=lambda d: False)
                self.assertEqual(ext.perf_shared, 1)
                self.assertTrue(ext.windows)
                self.assertTrue(ext.perf)  # the perf pattern
                sleeper = subprocess.Popen(['sleep', '30'])
                with open(os.path.join(locks, 'perf.wanted'), 'w') as f:
                    f.write(f'{sleeper.pid}\n')
                ext2, _ = legacy.scan(cfg, locks, procs=[], port_busy=lambda p: False, display_busy=lambda d: False)
                sleeper.kill()
                sleeper.wait()
                self.assertTrue(ext2.perf)
                self.assertGreaterEqual(ext2.load, 1)
                self.assertEqual(ext.mem, CFG['legacy_qa_gb'])  # qa.sh
                self.assertEqual(free, (101, 103))
            finally:
                for p in (holder, lane, win):
                    p.kill()
                    p.wait()


# Command lines as /proc shows them (arguments split on spaces), and whether each runs qa.sh.
ROOT = '/home/u/projects/oni-brutal'
QA_CASES = [
    # runq's own processes: a client waiting for its queued qa.sh job, the installed client.
    (f'python3 {ROOT}/scripts/runq run --kind qa --owner facade -- {ROOT}/scripts/qa.sh verify', False),
    (f'/usr/bin/python3 -I {ROOT}/scripts/runq submit --kind qa -- scripts/qa.sh', False),
    ('/usr/bin/python3 /home/u/.local/share/oni-runq/abc123/runq wait j0004385', False),
    (f'/home/u/.local/share/oni-runq/abc123/runq run -- {ROOT}/scripts/qa.sh verify', False),
    # An agent's shell that waits on runq: the string is only inside its command.
    (f'/bin/bash -c -l source /home/u/.claude/shell-snapshots/s.sh && eval \'cd {ROOT} && scripts/runq run -- scripts/qa.sh verify\'', False),
    ('bash -ec scripts/qa.sh verify', False),
    # Other programs naming it.
    ('grep -n scripts/qa.sh docs/RUNQ.md', False),
    ('flock -x /tmp/l scripts/qa.sh', False),  # flock's child is the qa.sh
    ('vim scripts/qa.sh', False),
    # A qa.sh that runs.
    (f'/bin/bash {ROOT}/scripts/qa.sh verify', True),
    ('bash scripts/qa.sh u57', True),
    ('/usr/bin/env bash ./scripts/qa.sh perf', True),
    ('bash -o pipefail scripts/qa.sh', True),
    (f'{ROOT}/scripts/qa.sh', True),
]
QA = [r'(^|/)scripts/qa\.sh\b']


class OutsideRunq(unittest.TestCase):
    """What counts as running outside runq: the program a process runs, never a string anywhere
    in its arguments (a runq client waiting for its qa.sh job once held back the job it waited for)."""

    def test_the_program_decides(self):
        for line, expected in QA_CASES:
            with self.subTest(line=line):
                self.assertEqual(legacy.runs(QA, line), expected)
                self.assertEqual(legacy.runs(QA, line.split()), expected)
        perf = CFG['legacy_perf_patterns']
        self.assertTrue(legacy.runs(perf, 'python3 -u -X dev scripts/flamegraph.py --pid 4'))
        self.assertTrue(legacy.runs(perf, 'perf record -g -p 4'))
        self.assertTrue(legacy.runs(perf, f'bash {ROOT}/out/local-tools/measure.sh'))
        self.assertFalse(legacy.runs(perf, f'python3 {ROOT}/scripts/runq run --kind perf -- {ROOT}/out/local-tools/measure.sh'))
        self.assertFalse(legacy.runs(perf, 'bash -c perf record -g -p 4'))
        self.assertFalse(legacy.runs(perf, 'python3 -c import scripts/flamegraph.py'))
        self.assertEqual(legacy.program_args('python3 -m flamegraph x'), ['flamegraph', 'x'])

    def scan(self, locks, procs):
        cfg = config.merge(CFG, {'legacy_perf_patterns': CFG['legacy_perf_patterns'], 'capacity': {'lane_first': 101, 'lane_last': 101}})
        return legacy.scan(cfg, locks, procs=procs, port_busy=lambda p: False, display_busy=lambda d: False)

    def test_scan_skips_runq_clients_and_their_callers(self):
        # Pids that do not exist: no parent, no runq unit.
        procs = [(999999901 + i, line) for i, (line, _) in enumerate(QA_CASES)]
        with tempfile.TemporaryDirectory() as locks:
            ext, _ = self.scan(locks, procs)
        counted = sorted(pid for pid, _ in ext.procs)
        self.assertEqual(counted, [pid for pid, (_, real) in zip((p for p, _ in procs), QA_CASES) if real])
        self.assertEqual(ext.players, sum(real for _, real in QA_CASES))
        self.assertIn(f'qa.sh pid 999999910: /bin/bash {ROOT}/scripts/qa.sh verify', ext.why)
        self.assertFalse(ext.perf)

    def test_a_player_outside_runq_is_named_with_its_command_line(self):
        game = subprocess.Popen(['bash', '-c', 'exec -a OxygenNotIncluded sleep 30'])
        try:
            with tempfile.TemporaryDirectory() as locks:
                for _ in range(100):  # until the exec
                    if legacy.cmdline(game.pid).startswith('OxygenNotIncluded'):
                        break
                    time.sleep(0.05)
                entry = {'pid': game.pid, 'start': legacy.process_start(game.pid), 'gb': 6, 'label': 'spec x', 'token': 't'}
                legacy.write_ledger(locks, [entry])
                ext, _ = self.scan(locks, [])
        finally:
            game.kill()
            game.wait()
        self.assertEqual(ext.players, 1)
        self.assertEqual(ext.procs, ((game.pid, 'OxygenNotIncluded 30'),))


class SharedWithE2e(unittest.TestCase):
    """runqlib copies e2e.py's view of the lock directory, lanes and budget (it must not import
    e2e.py: the daemon runs from its installed copy). A change to one side fails here until the
    other follows."""

    def test_constants(self):
        import e2e

        cap = CFG['capacity']
        self.assertEqual(CFG['legacy_perf_patterns'], e2e.PERF_JOBS)
        self.assertEqual(CFG['legacy_qa_gb'], e2e.QA_GB)
        self.assertEqual((cap['lane_first'], cap['lane_last']), (e2e.FIRST_LANE, e2e.LAST_LANE))
        self.assertEqual((cap['mem_gb'], cap['players']), (e2e.MEMORY_GB, e2e.MAX_PLAYERS))
        self.assertEqual(config.legacy_dir(), e2e.shared_dir())

    def test_lanes_ranges_and_processes(self):
        import inspect

        import e2e

        for lane in (e2e.FIRST_LANE, 7, e2e.LAST_LANE):
            self.assertEqual(legacy.lane_ports(lane), e2e.lane_ports(lane))
            self.assertEqual(f':{legacy.lane_display(lane)}', e2e.lane_display(lane))
        text = '8788, 8820-8831 :80-:85'
        self.assertEqual(legacy.parse_ranges(text), e2e.parse_ranges(text))
        reserved = 'ports 8788 8820-8831;displays :80-:85 :91  # theirs'
        with tempfile.TemporaryDirectory() as locks:
            self.assertEqual(legacy.reservations(locks, reserved), e2e.reservations(locks, reserved))
            with open(os.path.join(locks, 'perf.lock'), 'a') as f:
                fcntl.flock(f, fcntl.LOCK_SH)
                path = os.path.join(locks, 'perf.lock')
                self.assertEqual(legacy.flock_holders(path), e2e.flock_holders(path))
                self.assertEqual(legacy.flock_holders(path), [(os.getpid(), 'shared')])
        self.assertEqual(legacy.process_start(os.getpid()), e2e.process_start(os.getpid()))
        self.assertIn(f"r'{e2e.QA_JOBS[0]}'", inspect.getsource(legacy.scan))  # scan's qa.sh pattern

    def test_same_program_rule(self):
        import e2e

        perf = CFG['legacy_perf_patterns']
        lines = [line for line, _ in QA_CASES] + ['perf record -g', 'python3 -m flamegraph', 'bash -c perf stat', 'env A=1 python3 -u scripts/flamegraph.py']
        for line in lines:
            with self.subTest(line=line):
                self.assertEqual(legacy.program_args(line), e2e.program_args(line))
                self.assertEqual(legacy.runs(QA, line), e2e.runs(e2e.QA_JOBS, line))
                self.assertEqual(legacy.runs(perf, line), e2e.runs(e2e.PERF_JOBS, line))
        ps = [f' {100 + i} 60 {line}' for i, (line, _) in enumerate(QA_CASES)]
        self.assertEqual([pid for pid, _, _ in e2e.qa_processes(ps)], [100 + i for i, (_, real) in enumerate(QA_CASES) if real])


if __name__ == '__main__':
    unittest.main()
