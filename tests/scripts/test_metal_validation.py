"""scripts/metal-validation.py: Metal API validation's errors in a player's output fail the job."""

import os, tempfile, unittest

import helpers

mv = helpers.script('metal-validation.py')

ON = '2026-12-01 10:00:00.000 OniMoono[812:9031] Metal API Validation Enabled\n'
ERROR = (
    '2026-12-01 10:00:01.250 OniMoono[812:9044] -[MTLDebugRenderCommandEncoder setVertexBytes:length:atIndex:]:1601: '
    'failed assertion `Set Vertex Bytes Validation\n'
    'length(5000) must be <= 4096.\n'
    "'\n"
)


class MetalValidationTests(unittest.TestCase):
    def write(self, text):
        f = tempfile.NamedTemporaryFile('w', suffix='.txt', delete=False)
        f.write(text)
        f.close()
        self.addCleanup(os.unlink, f.name)
        return f.name

    def test_errors_are_counted_once_a_kind(self):
        enabled, errors, _ = mv.scan([self.write(ON + ERROR + ERROR + '[engine] metal: draws 900\n')])
        self.assertEqual(enabled, 1)
        self.assertEqual(sum(errors.values()), 2)
        self.assertEqual(len(errors), 1)
        self.assertIn('setVertexBytes', next(iter(errors)))

    def test_a_clean_run_has_none(self):
        enabled, errors, warnings = mv.scan([self.write(ON + '[engine] renderer: Metal\n')])
        self.assertEqual((enabled, len(errors), len(warnings)), (1, 0, 0))

    def test_validation_off_is_seen(self):
        enabled, errors, _ = mv.scan([self.write('[engine] renderer: Metal\n')])
        self.assertEqual((enabled, len(errors)), (0, 0))


if __name__ == '__main__':
    unittest.main()
