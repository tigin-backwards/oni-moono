"""scripts/periodic.py: the oldest results first, and a result taken from e2e.py's runs."""

import unittest

import helpers

periodic = helpers.script('periodic.py')


def run(spec, started, verdict='pass', player='ours'):
    return {'spec': spec, 'started': started, 'verdict': verdict, 'player': player}


class Periodic(unittest.TestCase):
    def test_oldest_first_and_never_run_before_all(self):
        results = {'a': ('2026-12-30', 'pass', ''), 'u60/b': ('2026-12-01', 'pass', '')}
        self.assertEqual(periodic.oldest(results, ['a', 'u60/b', 'c']), ['c', 'u60/b', 'a'])

    def test_the_newest_run_in_our_player_counts(self):
        runs = [
            run('b', '2026-12-31T10:00', 'fail'),
            run('b', '2026-12-30T10:00'),
            run('b', '2027-01-01T10:00', player='original'),
            run('other', '2026-12-31T10:00'),
        ]
        self.assertEqual(periodic.record({}, ['u60/b'], runs), {'u60/b': ('2026-12-31', 'fail', '')})

    def test_an_older_run_replaces_nothing(self):
        newest = {'a': ('2026-12-31', 'pass', '')}
        self.assertEqual(periodic.record(dict(newest), ['a'], [run('a', '2026-12-01T10:00', 'fail')]), newest)

    def test_a_note_stays_until_the_test_passes(self):
        noted = {'a': ('2026-12-01', 'fail', 'why')}
        self.assertEqual(periodic.record(dict(noted), ['a'], [run('a', '2026-12-31T10:00', 'fail')])['a'], ('2026-12-31', 'fail', 'why'))
        self.assertEqual(periodic.record(dict(noted), ['a'], [run('a', '2026-12-31T10:00')])['a'], ('2026-12-31', 'pass', ''))

    def test_every_result_is_of_a_listed_test(self):
        self.assertLessEqual(set(periodic.read()), set(periodic.tests()))


if __name__ == '__main__':
    unittest.main()
