"""scripts/mac-idle.py: its parsers of ps, powermetrics and the frame watch (no Mac needed)."""

import os, plistlib, tempfile, unittest

import helpers

idle = helpers.script('mac-idle.py')


class CpuSecondsTests(unittest.TestCase):
    def test_formats(self):
        self.assertAlmostEqual(idle.cpu_seconds('0:12.34'), 12.34)
        self.assertAlmostEqual(idle.cpu_seconds('3:00.50'), 180.5)
        self.assertAlmostEqual(idle.cpu_seconds('1:02:03.00'), 3723.0)
        self.assertAlmostEqual(idle.cpu_seconds('2-00:00:01.00'), 2 * 86400 + 1)


class ThreadsTests(unittest.TestCase):
    def test_ps_threads(self):
        text = (
            'USER     PID   TT  %CPU STAT PRI     STIME     UTIME COMMAND\n'
            'runner  4242   ??  35.2 S    31T   0:01.00   0:09.00 /x/OniMoono --game y\n'
            '        4242        0.0 S    31T   0:00.00   0:00.00\n'
            '        4242        8.6 R    47T   0:00.50   0:02.00\n'
            '        4242        1.2 S    31T   0:00.10   0:00.20\n'
        )
        saved = idle.run_text
        idle.run_text = lambda command, timeout=60: text
        try:
            got = idle.busiest_threads(4242, top=2)
        finally:
            idle.run_text = saved
        self.assertEqual(got, {'threads': 4, 'busiest_pct': [35.2, 8.6], 'above_1pct': 3})


class PacingTests(unittest.TestCase):
    def test_percentiles(self):
        got = idle.pacing(','.join(['16.667'] * 98 + ['33.333', '100']))
        self.assertEqual(got['frames'], 100)
        self.assertEqual(got['p50_ms'], 16.67)
        self.assertEqual(got['max_ms'], 100.0)
        self.assertEqual(got['over_50ms'], 1)
        self.assertAlmostEqual(got['fps'], 100 * 1000 / (98 * 16.667 + 133.333), places=1)

    def test_nothing(self):
        self.assertEqual(idle.pacing(''), {'frames': 0})
        self.assertEqual(idle.pacing(None), {'frames': 0})


class PowerMetricsTests(unittest.TestCase):
    def test_tasks_of_the_player_averaged(self):
        def sample(cpu, wakeups):
            return plistlib.dumps(
                {
                    'tasks': [
                        {'pid': 7, 'name': 'OniMoono', 'cputime_ms_per_s': cpu, 'idle_wakeups_per_s': wakeups, 'energy_impact': 3.0},
                        {'pid': 9, 'name': 'other', 'cputime_ms_per_s': 999.0},
                    ]
                }
            )

        with tempfile.TemporaryDirectory() as d:
            path = os.path.join(d, 'pm.plist')
            with open(path, 'wb') as f:
                f.write(sample(100.0, 10.0) + b'\0' + sample(300.0, 30.0) + b'\0<?xml trunc')
            pm = idle.PowerMetrics.__new__(idle.PowerMetrics)
            pm.path = path
            pm.process = type('P', (), {'communicate': lambda self, timeout=None: (None, b'')})()
            got = pm.finish({7})
        self.assertEqual(got['samples'], 2)
        self.assertEqual(got['cputime_ms_per_s'], 200.0)
        self.assertEqual(got['idle_wakeups_per_s'], 20.0)
        self.assertEqual(got['energy_impact'], 3.0)


if __name__ == '__main__':
    unittest.main()
