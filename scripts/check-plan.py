#!/usr/bin/env python3
"""check-plan.py: which of scripts/check.sh's steps the changed files need (docs/DEVELOPMENT.md,
"Testing").

The changed files are those since the merge base of HEAD and origin/master, committed or not,
with untracked files inside the tracked top-level folders. Each file takes the steps of the
first rule it matches, and the steps they depend on. A file that matches no rule runs every
step. So does --full (check.sh --full, CHECK_FULL=1), a tree with no changes against
origin/master (a clean master: the full gate), and a repository without origin/master.

    scripts/check-plan.py [--full] [--base REF] [FILE...]

FILEs stand in for the changed files. Prints `run STEP` for each step to run, in check.sh's
order, then the lines check.sh shows: what changed, and each skipped step with why.
"""

import fnmatch, os, subprocess, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# check.sh's steps in its order, each with what it is skipped for want of.
STEPS = [
    ('build-native-host-linux', 'no native host changes'),
    ('dotnet-build', 'no C# or build changes'),
    ('lint', 'no source, script or workflow changes'),
    ('lint-docs', 'no README changes'),
    ('OniMoono.UnityEngine.Tests', 'no engine, host, tweak or translation changes'),
    ('OniMoono.Assets.Tests', 'no engine, host or asset changes'),
    ('ModTriage.Tests', 'no ModTriage changes'),
    ('scripts-tests', 'no script, test-script, CI or native changes'),
    ('publish-osx', 'no host, engine or translation changes'),
    ('mac-checks', 'no host, engine or shader changes'),
    ('build-engine', 'no engine changes'),
    ('apicheck', 'no engine changes'),
    ('check-types', 'no host, engine or tweak changes'),
    ('check-tweaks', 'no host, tweak or translation changes'),
    ('check-steam', 'no host or sandbox Steam changes'),
    ('check-assets', 'no host or engine changes'),
    ('check-bind', 'no host or engine changes'),
    ('check-natives', 'no host or engine changes'),
    ('stub-lock', 'no native host changes'),
    ('check-windows-host', 'no native host changes'),
    ('com-check', 'no native host or Desktop declaration changes'),
    ('c-header-check', 'no engine, host or header changes'),
    ('check-native-crash', 'no native host or host changes'),
    ('build-packages', 'no UI package or engine changes'),
]
ALL = frozenset(s for s, _ in STEPS)

# What a step needs built before it: added whenever the step runs.
DEPS = {
    'OniMoono.UnityEngine.Tests': {'dotnet-build'},
    'OniMoono.Assets.Tests': {'dotnet-build'},
    'ModTriage.Tests': {'dotnet-build'},
    'publish-osx': {'dotnet-build'},
    'mac-checks': {'dotnet-build', 'publish-osx'},
    'apicheck': {'build-engine'},
    'check-types': {'dotnet-build'},
    'check-tweaks': {'dotnet-build'},
    'check-steam': {'dotnet-build'},
    'check-assets': {'dotnet-build'},
    'check-bind': {'dotnet-build'},
    'check-natives': {'dotnet-build'},
    'c-header-check': {'dotnet-build'},
    'check-native-crash': {'dotnet-build'},
    'build-packages': {'dotnet-build', 'build-engine'},
}

TESTS = {'OniMoono.UnityEngine.Tests', 'OniMoono.Assets.Tests', 'ModTriage.Tests'}
SCRIPT = {'scripts-tests', 'lint'}  # any script: its tests, shellcheck and ruff
# The C# of the player (src/ by default): every step but the scripts' tests.
CS = ALL - {'scripts-tests', 'lint-docs'}
NATIVE = {'build-native-host-linux', 'dotnet-build', 'lint', 'stub-lock', 'check-windows-host', 'com-check', 'check-native-crash', 'scripts-tests'}
TWEAKS = {'dotnet-build', 'lint', 'OniMoono.UnityEngine.Tests', 'check-types', 'check-tweaks'}

# (patterns, steps): the first rule a path matches gives its steps. fnmatch patterns, where *
# also matches /. Most specific first.
RULES = [
    # check.sh itself, this plan and what every step runs under: everything.
    (['scripts/check.sh', 'scripts/check-plan.py', 'scripts/env.sh', 'scripts/contain.sh', 'scripts/oni-tests.slice', 'scripts/runq-submit.sh'], ALL),
    # Docs: no step reads them. The README's translations name its blob.
    (['README*.md'], {'lint-docs'}),
    (['docs/*', 'tools/*.md'], set()),
    # The native host: its builds, stub, PE file, COM check, crash records and the script
    # tests that read its sources.
    (['src/OniMoono.NativeHost/*'], NATIVE),
    # The game tweaks: the build, their tests, the type and tweak checks.
    (['src/OniMoono.GameTweaks/*', 'src/OniMoono.Host/GameTweaks/*'], TWEAKS),
    (['translations/*'], {'dotnet-build', 'lint', 'OniMoono.UnityEngine.Tests', 'publish-osx', 'check-tweaks'}),
    # The Steamworks.NET checkout also feeds the Steam stand-ins' script test.
    (['src/ThirdParty/*'], CS | {'scripts-tests'}),
    (['src/*', 'Directory.Build.props', 'Directory.Packages.props', 'global.json', 'OniMoono.slnx', 'NOTICE.txt'], CS),
    # The test suites, each alone; tests/Shared is all three's.
    (['tests/OniMoono.UnityEngine.Tests/*'], {'dotnet-build', 'lint', 'OniMoono.UnityEngine.Tests'}),
    (['tests/OniMoono.Assets.Tests/*'], {'dotnet-build', 'lint', 'OniMoono.Assets.Tests'}),
    (['tests/ModTriage.Tests/*', 'tools/ModTriage/*'], {'dotnet-build', 'lint', 'ModTriage.Tests'}),
    (['tests/Shared/*'], {'dotnet-build', 'lint'} | TESTS),
    (['tests/scripts/*', 'tests/e2e/*'], SCRIPT),
    # The scripts check.sh's steps run, with their step.
    (
        [
            'scripts/lint.sh',
            'scripts/lint-tools.sh',
            'scripts/fetch-lint-tools.sh',
            'scripts/check-readme-translations.sh',
            '.shellcheckrc',
            'ruff.toml',
            '.editorconfig',
            '*/.shellcheckrc',
        ],
        SCRIPT,
    ),
    (['scripts/test-skips.py'], SCRIPT | TESTS),
    (['scripts/check-release-clean.py'], SCRIPT | {'publish-osx'}),
    (['scripts/build-engine.sh'], SCRIPT | {'build-engine', 'apicheck', 'build-packages'}),
    (['scripts/apicheck.sh'], SCRIPT | {'apicheck'}),
    (['scripts/build-packages.sh'], SCRIPT | {'build-packages'}),
    (['scripts/check-tweaks.sh'], SCRIPT | {'check-tweaks'}),
    (['scripts/check-steam.sh'], SCRIPT | {'check-steam'}),
    (['scripts/stub-lock.py', 'scripts/stub-reuse.py'], SCRIPT | {'stub-lock'}),
    (['scripts/check-windows-host.py'], SCRIPT | {'check-windows-host'}),
    (['scripts/build-native-host.sh'], SCRIPT | {'stub-lock', 'check-windows-host', 'com-check'}),
    (['scripts/com-check.sh'], SCRIPT | {'com-check'}),
    (['scripts/c-header-check.sh', 'scripts/c-header-check-windows.sh', 'scripts/build-library-call-trace.sh'], SCRIPT | {'c-header-check'}),
    (['scripts/build-native-host-linux.sh', 'scripts/check-linux-host.py'], SCRIPT | {'build-native-host-linux', 'c-header-check', 'check-native-crash'}),
    (['scripts/build-native-libs-linux.sh'], SCRIPT | CS),
    (['scripts/build-accesskit.sh'], SCRIPT | {'build-native-host-linux'}),
    (['scripts/check-native-crash.sh', 'scripts/windows-run-home.sh'], SCRIPT | {'check-native-crash'}),
    (['scripts/*', 'build.sh', 'build.ps1', 'build.cmd', 'setup.sh', 'setup.ps1', 'setup.cmd'], SCRIPT),
    # The tools check.sh's steps build, with their step; the solution's others only build.
    (['tools/ShaderSurvey/*'], {'dotnet-build', 'lint', 'mac-checks'}),
    (['tools/ApiCheck/*'], {'dotnet-build', 'lint', 'apicheck', 'build-packages'}),
    (['tools/FacadeGen/*'], {'dotnet-build', 'lint', 'build-engine', 'apicheck', 'build-packages', 'publish-osx'}),
    (['tools/ComCheckGen/*'], {'dotnet-build', 'lint', 'com-check', 'scripts-tests'}),
    (['tools/VkBindGen/*'], {'dotnet-build', 'lint', 'c-header-check', 'scripts-tests'}),
    (['tools/CHeaderCheckGen/*'], {'dotnet-build', 'lint', 'c-header-check', 'scripts-tests'}),
    (['tools/LibraryCallTrace/*'], {'lint', 'c-header-check'}),
    (['tools/SteamBroker/*'], {'dotnet-build', 'lint', 'check-steam', 'scripts-tests'}),
    (
        [
            'tools/AssemblyDiff/*',
            'tools/BindingCompare/*',
            'tools/D3d11Smoke/*',
            'tools/GameStrip/*',
            'tools/GlCallBench/*',
            'tools/Inventory/*',
            'tools/MetalCheck/*',
            'tools/SurfaceGen/*',
            'tools/UnityApi/*',
        ],
        {'dotnet-build', 'lint'},
    ),
    (['tools/BlockDecodingFixtures/*', 'tools/UnityProbe/*'], {'dotnet-build', 'lint', 'OniMoono.UnityEngine.Tests'}),
    # The e2e test mods: e2e builds them, check.sh only lints them. The tools of e2e, perf,
    # sandbox and Mac runs, outside the solution: lint, and the script tests that use them.
    (['tools/*TestMod/*'], {'lint'}),
    (
        [
            f'tools/{t}/*'
            for t in (
                'AllocTrace',
                'CloudSyncRoot',
                'D3d11Native',
                'E2eDriver',
                'FmodLimits',
                'HdrCheck',
                'ImeProbe',
                'MacInput',
                'MacProbe',
                'MetalProbe',
                'NativeLibCompare',
                'OriginalIsolation',
                'PerfProbe',
                'PixelDiff',
                'SandboxAudit',
                'SteamStub',
                'TypeTrees',
            )
        ],
        SCRIPT,
    ),
    # CI: actionlint, and the scripts' tests that read workflows and ci/.
    (['.github/*', 'ci/*'], SCRIPT),
    # Other docs (folder READMEs and notes): no step reads them.
    (['*.md', '.gitignore'], set()),
]


def rule_for(path):
    """The steps PATH needs, or None when no rule matches it."""
    for patterns, steps in RULES:
        if any(fnmatch.fnmatchcase(path, p) for p in patterns):
            return set(steps)
    return None


def closure(steps):
    out, todo = set(), list(steps)
    while todo:
        s = todo.pop()
        if s not in out:
            out.add(s)
            todo.extend(DEPS.get(s, ()))
    return out


def plan(files, full_reason=None):
    """(steps to run, why a full run or None, files that matched no rule)."""
    if full_reason:
        return without_lint_docs(set(ALL)), full_reason, []
    steps, unknown = set(), []
    for f in files:
        r = rule_for(f)
        if r is None:
            unknown.append(f)
        else:
            steps |= r
    if unknown:
        return plan([], f'{len(unknown)} changed file(s) match no rule: ' + ', '.join(unknown[:5]))[0:2] + (unknown,)
    return without_lint_docs(closure(steps)), None, []


def without_lint_docs(steps):
    """lint runs the README translations' check too."""
    return steps - {'lint-docs'} if 'lint' in steps else steps


def git(*args):
    r = subprocess.run(['git', '-C', ROOT, *args], capture_output=True, text=True)
    return r.stdout if r.returncode == 0 else None


def changed_files(base_ref):
    """(files, base commit, why a full run or None)."""
    base = git('merge-base', 'HEAD', base_ref)
    if not base:
        return [], None, f'no merge base with {base_ref}'
    base = base.strip()
    files = set((git('diff', '--name-only', base) or '').splitlines())  # committed and uncommitted
    tracked_tops = {p.split('/', 1)[0] for p in (git('ls-files') or '').splitlines() if '/' in p}
    for f in (git('ls-files', '--others', '--exclude-standard') or '').splitlines():
        if '/' in f and f.split('/', 1)[0] in tracked_tops:
            files.add(f)
    if not files:
        branch = (git('rev-parse', '--abbrev-ref', 'HEAD') or '').strip()
        return [], base, f'no changes against {base_ref}' + (' (a clean master)' if branch == 'master' else '')
    return sorted(files), base, None


def main(argv):
    full = os.environ.get('CHECK_FULL', '') not in ('', '0')
    base_ref, files = 'origin/master', []
    args = iter(argv)
    for a in args:
        if a == '--full':
            full = True
        elif a == '--base':
            base_ref = next(args)
        else:
            files.append(a)
    base = None
    if full:
        full_reason = 'full run (--full or CHECK_FULL=1)'
    elif files:
        full_reason = None
    else:
        files, base, full_reason = changed_files(base_ref)
    steps, why, _ = plan(files, full_reason)
    for s, _ in STEPS:
        if s in steps:
            print(f'run {s}')
    if why:
        print(f'check plan: every step: {why}')
        return 0
    shown = ', '.join(files[:8]) + (f' and {len(files) - 8} more' if len(files) > 8 else '')
    since = f' since {base[:9]} ({base_ref})' if base else ''
    print(f'check plan: {len(files)} changed file(s){since}: {shown}')
    print(f'check plan: {len(steps)} of {len(STEPS)} steps; --full or CHECK_FULL=1 runs every one')
    for s, reason in STEPS:
        if s not in steps and not (s == 'lint-docs' and 'lint' in steps):
            print(f'skipping {s}: {reason}')
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
