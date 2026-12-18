"""scripts/mod-sweep.py's judging of a batch: ours in the sandbox, a failure checked outside it."""

import unittest

import helpers

sweep = helpers.script('mod-sweep.py')


def run(kind, mods, outcome=None):
    return {'kind': kind, 'mods': list(mods), 'outcome': outcome, 'signatures': [], 'loading': True, 'disabled': [], 'errors': ''}


class FakeRunner:
    """Runs that fail in ours when BAD is among their mods: in the sandbox only, or (OUTSIDE) also outside it."""

    def __init__(self, bad, outside=False, sandbox='standard'):
        self.bad, self.outside, self.sandbox = bad, outside, sandbox
        self.jobs = []

    def many(self, jobs):
        self.jobs += jobs
        out = []
        for job in jobs:
            kind, mods, _tag = job[:3]
            level = job[3] if len(job) > 3 else self.sandbox
            fails = kind == 'ours' and self.bad in mods and (level != 'off' or self.outside)
            out.append(run(kind, mods, 'step run: the player exited (1)' if fails else None))
        return out


class SandboxJudging(unittest.TestCase):
    baseline = {'original': [], 'ours': []}
    names = {'1': {'1'}, '2': {'2'}}

    def test_a_failure_that_passes_outside_the_sandbox_fails_only_there(self):
        runner = FakeRunner('2')
        verdicts = sweep.sweep_batch(runner, 0, ['1', '2'], self.baseline, self.names)
        self.assertEqual(verdicts['1'], ('ok', 'ok', ''))
        self.assertEqual(verdicts['2'][:2], ('ok', 'ok'))
        self.assertTrue(verdicts['2'][2].startswith('In the sandbox (standard): fails in the colony, outside it passes: '), verdicts['2'][2])
        self.assertIn(('ours', ['2'], 'b00', 'off'), runner.jobs)

    def test_a_failure_outside_the_sandbox_too_fails_in_ours(self):
        verdicts = sweep.sweep_batch(FakeRunner('2', outside=True), 0, ['1', '2'], self.baseline, self.names)
        self.assertEqual(verdicts['2'], ('ok', 'colony', 'step run: the player exited (1)'))

    def test_a_sweep_outside_the_sandbox_runs_nothing_more(self):
        runner = FakeRunner('2', outside=True, sandbox='off')
        verdicts = sweep.sweep_batch(runner, 0, ['1', '2'], self.baseline, self.names)
        self.assertEqual(verdicts['2'], ('ok', 'colony', 'step run: the player exited (1)'))
        self.assertFalse([j for j in runner.jobs if len(j) > 3])


if __name__ == '__main__':
    unittest.main()
