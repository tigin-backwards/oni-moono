"""scripts/real-mac: the rented Mac's result parsers, and real-mac.sh's dry run (no Mac needed)."""

import os, plistlib, subprocess, tempfile, unittest

import helpers

results = helpers.script('real-mac/results.py')
REAL_MAC = os.path.join(helpers.SCRIPTS, 'real-mac', 'real-mac.sh')


def window(frame, fps, cycle=100, paused='False'):
    return f'[12:00:00] PERF f{frame} fps {fps} cycle {cycle} time 300 paused {paused} worst1% 30.0 ms'


class PerfLaunchTests(unittest.TestCase):
    def test_load_time_and_kept_windows(self):
        lines = [(10.0, 'PERF loading /x/2minnow.sav'), (25.5, 'PERF colony f900 cycle 2000')]
        lines += [(30.0 + i, window(900 + 600 * (i + 1), fps)) for i, fps in enumerate([10, 20, 30, 60, 62, 64])]
        times = {900 + 600 * (i + 1): [16.0] * 590 + [40.0] * 10 for i in range(6)}
        got = results.perf_launch(lines, times, skip=3)
        self.assertEqual(got['load_s'], 15.5)
        self.assertEqual(got['windows'], 6)
        self.assertEqual(got['kept'], 3)
        self.assertEqual(got['fps'], 62.0)
        self.assertEqual(got['p50_ms'], 16.0)
        self.assertEqual(got['p99_ms'], 40.0)
        self.assertEqual(got['low_1pct_fps'], 25.0)
        self.assertEqual(got['paused_windows'], 0)

    def test_no_windows(self):
        got = results.perf_launch([(1.0, 'PERF loading x')], {})
        self.assertIsNone(got['load_s'])
        self.assertEqual(got['kept'], 0)
        self.assertNotIn('fps', got)

    def test_paused_windows_are_counted(self):
        lines = [(1.0 + i, window(600 * (i + 1), 50, paused='True' if i == 4 else 'False')) for i in range(5)]
        self.assertEqual(results.perf_launch(lines, skip=3)['paused_windows'], 1)

    def test_files(self):
        with tempfile.TemporaryDirectory() as d:
            stamps = os.path.join(d, 'log-times.txt')
            with open(stamps, 'w') as f:
                f.write('1.5 PERF loading a\nnot a stamped line\n2.25 PERF colony f1\n')
            self.assertEqual(results.stamped_lines(stamps), [(1.5, 'PERF loading a'), (2.25, 'PERF colony f1')])
            csv = os.path.join(d, 'frametimes.csv')
            with open(csv, 'w') as f:
                f.write('1200 16.00 17.50\nbroken line\n')
            self.assertEqual(results.frame_times(csv), {1200: [16.0, 17.5]})
            self.assertEqual(results.frame_times(os.path.join(d, 'missing.csv')), {})

    def test_startup(self):
        self.assertEqual(results.startup([12.0, 10.0, 11.0]), {'launches': 3, 'median_s': 11.0, 'min_s': 10.0, 'max_s': 12.0})
        self.assertEqual(results.startup([]), {'launches': 0})


class PowermetricsTests(unittest.TestCase):
    def sample(self, e_idle, p_idle, cpu_ms):
        return plistlib.dumps(
            {
                'processor': {
                    'clusters': [
                        {'name': 'E-Cluster', 'idle_ratio': e_idle, 'freq_hz': 1.0e9, 'cpus': [{'cpu': 0, 'idle_ratio': e_idle, 'freq_hz': 1.0e9}]},
                        {'name': 'P0-Cluster', 'idle_ratio': p_idle, 'freq_hz': 4.0e9, 'cpus': []},
                    ]
                },
                'tasks': [
                    {'pid': 42, 'name': 'OniMoono', 'cputime_ms_per_s': cpu_ms, 'qos': {'user_interactive_ms_per_s': cpu_ms / 2}},
                    {'pid': 7, 'name': 'WindowServer', 'cputime_ms_per_s': 100.0},
                ],
            }
        )

    def test_nul_separated_samples_and_summary(self):
        data = self.sample(0.5, 0.25, 800.0) + b'\0' + self.sample(0.7, 0.75, 400.0) + b'\0\n'
        samples = results.powermetrics_samples(data + b'\0garbage')
        self.assertEqual(len(samples), 2)
        got = results.powermetrics_summary(samples, pids=(42,))
        self.assertEqual(got['clusters']['E-Cluster']['active'], 0.4)
        self.assertEqual(got['clusters']['P0-Cluster']['active'], 0.5)
        self.assertEqual(got['clusters']['P0-Cluster']['freq_mhz'], 4000.0)
        self.assertEqual(got['cpus']['E-Cluster/0']['active'], 0.4)
        self.assertEqual(list(got['tasks']), ['OniMoono[42]'])
        self.assertEqual(got['tasks']['OniMoono[42]']['cputime_ms_per_s'], 600.0)
        self.assertEqual(got['tasks']['OniMoono[42]']['qos.user_interactive_ms_per_s'], 300.0)


class LineTests(unittest.TestCase):
    def test_pass_traffic(self):
        line = (
            '[engine] frame counts (a frame): render passes 41, attachments loaded 73000 KB, stored 104000 KB, depth stores never read 15600 KB, '
            'passes with depth unused 2.4 (7300 KB), passes ended by clears 0.0, multisampled passes 0.0, multisampled textures 0'
        )
        got = results.pass_traffic([line, line.replace('73000', '75000'), 'other'], skip=0)
        self.assertEqual(got['lines'], 2)
        self.assertEqual(got['loaded_kb'], 74000)
        self.assertEqual(got['depth_unused_passes'], 2.4)
        self.assertEqual(results.pass_traffic([]), {'lines': 0})

    def test_dump_record(self):
        got = results.dump_record(
            [
                '[crash-watch] createdump ended (status 0x0) after 5321 ms; its output:\n',
                '[engine] native crash dump: /Users/m1/x/log/crash-20261203-101500.dmp (812345 KB)\n',
            ]
        )
        self.assertEqual(got, {'createdump_status': '0x0', 'createdump_ms': 5321, 'dump': 'crash-20261203-101500.dmp', 'dump_kb': 812345})
        self.assertEqual(results.dump_record(['native crash dump: none was written (createdump did not run)']), {'no_dump': 'createdump did not run'})


class DryRunTests(unittest.TestCase):
    def run_script(self, *args, env=None, config=None):
        environment = {k: v for k, v in os.environ.items() if not k.startswith('REAL_MAC_')}
        environment.update(env or {})
        with tempfile.TemporaryDirectory() as d:
            path = os.path.join(d, 'real-mac.env')
            with open(path, 'w') as f:
                f.write(config or '')
            return subprocess.run(
                ['bash', REAL_MAC, '--config', path, '--dry-run', '--date', '2026-12-03', *args], capture_output=True, text=True, env=environment
            )

    def test_needs_the_host_and_user(self):
        got = self.run_script('check')
        self.assertEqual(got.returncode, 2)
        self.assertIn('REAL_MAC_HOST', got.stderr)

    def test_refuses_a_bad_host(self):
        got = self.run_script('check', env={'REAL_MAC_HOST': 'x;rm -rf /', 'REAL_MAC_USER': 'm1'})
        self.assertEqual(got.returncode, 2)

    def test_config_file_and_printed_commands(self):
        got = self.run_script('perf', '--saves', '2minnow', config='# the lease\nREAL_MAC_HOST=203.0.113.7\nREAL_MAC_USER=m1\nREAL_MAC_PORT=2222\n')
        self.assertEqual(got.returncode, 0, got.stderr)
        self.assertIn('m1@203.0.113.7', got.stderr)
        self.assertIn('-p 2222', got.stderr)
        self.assertIn('mac-runs.py\\ perf', got.stderr)
        self.assertIn('2026-12-03/perf', got.stderr)
        self.assertIn('rsync', got.stderr)
        self.assertNotIn('--exclude \\*.sav', got.stdout)

    def test_environment_wins_over_the_config(self):
        got = self.run_script('check', env={'REAL_MAC_HOST': '198.51.100.2', 'REAL_MAC_USER': 'm1'}, config='REAL_MAC_HOST=203.0.113.7\n')
        self.assertIn('m1@198.51.100.2', got.stderr)

    def test_token_mode_never_shows_a_token(self):
        got = self.run_script('prepare', '--fetch', 'token', '--no-build', env={'REAL_MAC_HOST': '203.0.113.7', 'REAL_MAC_USER': 'm1'})
        self.assertEqual(got.returncode, 0, got.stderr)
        self.assertIn('\\<token\\>', got.stderr)
        self.assertIn('read\\ -r\\ GH_TOKEN', got.stderr)

    def test_unknown_part(self):
        got = self.run_script('fly', env={'REAL_MAC_HOST': '203.0.113.7', 'REAL_MAC_USER': 'm1'})
        self.assertEqual(got.returncode, 2)


if __name__ == '__main__':
    unittest.main()
