"""check-plan.py: the steps of scripts/check.sh that changed files need."""

import contextlib, io, os, re, unittest

import helpers

plan = helpers.script('check-plan.py')

EVERY = plan.ALL - {'lint-docs'}  # lint runs the README check too
NATIVE_ONLY = {'build-native-host-linux', 'stub-lock', 'check-windows-host'}


def steps(*files):
    return plan.plan(list(files))[0]


class CheckPlan(unittest.TestCase):
    def test_docs_need_nothing(self):
        self.assertEqual(steps('docs/DEVELOPMENT.md', 'docs/media/x.svg', 'tools/HdrCheck/README.md'), set())

    def test_the_readme_needs_its_translations_check(self):
        self.assertEqual(steps('README.md', 'README.de.md'), {'lint-docs'})
        self.assertNotIn('lint-docs', steps('README.md', 'scripts/qa.sh'))  # lint runs it

    def test_game_tweaks_skip_native_sandbox_and_scripts(self):
        for f in ('src/OniMoono.GameTweaks/FastJobs.cs', 'src/OniMoono.Host/GameTweaks/TweakStrings.cs', 'translations/de.po'):
            s = steps(f)
            self.assertTrue({'dotnet-build', 'lint', 'OniMoono.UnityEngine.Tests', 'check-tweaks'} <= s, f)
            self.assertFalse(s & (NATIVE_ONLY | {'check-native-crash', 'check-steam', 'scripts-tests'}), f)

    def test_native_host(self):
        s = steps('src/OniMoono.NativeHost/crash.c')
        self.assertTrue(NATIVE_ONLY | {'check-native-crash', 'com-check', 'scripts-tests', 'dotnet-build'} <= s)
        self.assertFalse(s & {'check-tweaks', 'OniMoono.UnityEngine.Tests', 'apicheck'})

    def test_other_host_code_runs_all_but_the_script_tests(self):
        self.assertEqual(steps('src/OniMoono.Desktop/Gl/Dxgi.cs'), EVERY - {'scripts-tests'})
        self.assertIn('scripts-tests', steps('src/ThirdParty/Steamworks.NET/x.cs'))

    def test_a_script_runs_its_tests_and_its_step(self):
        self.assertEqual(steps('scripts/qa.sh'), {'lint', 'scripts-tests'})
        self.assertEqual(steps('tests/scripts/test_x.py'), {'lint', 'scripts-tests'})
        self.assertIn('check-tweaks', steps('scripts/check-tweaks.sh'))
        self.assertIn('dotnet-build', steps('scripts/check-tweaks.sh'))  # its dependency

    def test_the_c_header_check_runs_for_its_tool_and_the_bindings(self):
        for f in ('tools/CHeaderCheckGen/Surfaces.cs', 'scripts/c-header-check.sh', 'src/OniMoono.Host/Launcher/Sdl.cs', 'src/OniMoono.NativeLibs/sources.sh'):
            self.assertTrue({'dotnet-build', 'c-header-check'} <= steps(f), f)

    def test_a_test_suite_runs_alone(self):
        self.assertEqual(steps('tests/OniMoono.Assets.Tests/A.cs'), {'dotnet-build', 'lint', 'OniMoono.Assets.Tests'})

    def test_ci_and_workflows(self):
        self.assertEqual(steps('.github/workflows/build.yml', 'ci/game-refs.json'), {'lint', 'scripts-tests'})

    def test_an_unknown_path_runs_everything(self):
        s, why, unknown = plan.plan(['docs/x.md', 'oni-moono.desktop'])
        self.assertEqual(s, EVERY)
        self.assertEqual(unknown, ['oni-moono.desktop'])
        self.assertIn('match no rule', why)

    def test_the_gate_itself_runs_everything(self):
        for f in ('scripts/check.sh', 'scripts/check-plan.py', 'scripts/env.sh'):
            self.assertEqual(steps(f), EVERY, f)

    def test_dependencies_are_known_steps(self):
        for s, deps in plan.DEPS.items():
            self.assertIn(s, plan.ALL)
            self.assertTrue(deps <= plan.ALL, s)
        for _, rule_steps in plan.RULES:
            self.assertTrue(set(rule_steps) <= plan.ALL)

    def test_check_sh_knows_every_step(self):
        with open(os.path.join(helpers.ROOT, 'scripts', 'check.sh')) as f:
            text = f.read()
        named = set(re.findall(r'want ([A-Za-z][A-Za-z0-9.-]*); then', text))
        named |= set(re.findall(r'^tests ([A-Za-z0-9.-]+)$', text, re.M))
        self.assertEqual(named, set(plan.ALL))

    def test_every_tracked_file_has_a_rule(self):
        # A new area runs everything until it has a rule; list the ones that do now.
        import subprocess

        files = subprocess.run(['git', '-C', helpers.ROOT, 'ls-files'], capture_output=True, text=True).stdout
        unknown = [f for f in files.splitlines() if plan.rule_for(f) is None]
        self.assertEqual(sorted({f.split('/')[0] + ('/' + f.split('/')[1] if '/' in f else '') for f in unknown}), sorted(EXPECTED_UNKNOWN))

    def test_full_and_the_printed_plan(self):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            plan.main(['--full'])
        self.assertEqual(len(re.findall(r'^run ', out.getvalue(), re.M)), len(EVERY))
        self.assertNotIn('skipping', out.getvalue())
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            plan.main(['src/OniMoono.GameTweaks/FastJobs.cs'])
        self.assertIn('skipping check-windows-host: no native host changes', out.getvalue())


# Tracked areas no rule covers, which run every step (the tools e2e and the perf runs use, and
# the desktop file): checked so that a new one is a decision.
EXPECTED_UNKNOWN = {
    '.gitattributes',
    'oni-moono.desktop',
}

if __name__ == '__main__':
    unittest.main()
