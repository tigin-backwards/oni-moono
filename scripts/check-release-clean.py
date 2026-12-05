#!/usr/bin/env python3
"""Checks that a release package holds none of the player's test hooks (docs/DEVELOPMENT.md,
"Test hooks"): no OniMoono.TestHooks assembly, and no test switch or probe in any file, as
UTF-8 or UTF-16 text (native strings and symbols, .NET metadata names and string literals):

- ONI_TEST_, ONI_TWEAK_TEST_, ONI_MOONO_TEST_ and ONI_MOONO_LOADER_TEST_ (the test switches'
  names: the hooks read them, the player's own assemblies and executables don't);
- moono_crash_test (the executables' crash test, MOONO_NO_TEST_HOOKS);
- "sandbox probe:" and "prefs probe:" (the sandbox probes' log lines);
- example.com (the probes' host not allowed; the sandbox's policy examples name it only in
  documentation comments, which no binary holds).

A package is a folder (release.sh's staged oni-moono folder, a Workshop item) or an archive
(.zip, .tar.gz). Exits 1 naming each hit.

    scripts/check-release-clean.py PACKAGE...
"""

import os
import sys
import tarfile
import zipfile

HOOKS_FILES = ("OniMoono.TestHooks.dll", "OniMoono.TestHooks.pdb")
MARKERS = ("ONI_TEST_", "ONI_TWEAK_TEST_", "ONI_MOONO_TEST_", "ONI_MOONO_LOADER_TEST_", "moono_crash_test", "sandbox probe:", "prefs probe:", "example.com")
PATTERNS = [(m, m.encode("ascii")) for m in MARKERS] + [(m, m.encode("utf-16-le")) for m in MARKERS]


def files(package):
    """(path in the package, bytes) of each file."""
    if os.path.isdir(package):
        for d, _, names in os.walk(package):
            for n in sorted(names):
                path = os.path.join(d, n)
                if os.path.isfile(path) and not os.path.islink(path):
                    with open(path, "rb") as f:
                        yield os.path.relpath(path, package).replace(os.sep, "/"), f.read()
    elif package.endswith(".zip"):
        with zipfile.ZipFile(package) as z:
            for info in z.infolist():
                if not info.is_dir():
                    yield info.filename, z.read(info)
    elif package.endswith((".tar.gz", ".tgz")):
        with tarfile.open(package, "r:gz") as t:
            for member in t:
                if member.isfile():
                    yield member.name, t.extractfile(member).read()
    else:
        raise ValueError(f"{package}: not a folder, .zip or .tar.gz")


def check(package):
    """The problems found, one line each; [] for a clean package."""
    problems, count = [], 0
    for name, data in files(package):
        count += 1
        if os.path.basename(name) in HOOKS_FILES:
            problems.append(f"{name}: the test hooks' assembly")
            continue
        hits = sorted({marker for marker, pattern in PATTERNS if pattern in data})
        if hits:
            problems.append(f"{name}: {', '.join(hits)}")
    if count == 0:
        problems.append("no files")
    return problems


def main(argv):
    if len(argv) < 2:
        print(__doc__.strip().splitlines()[-1].strip(), file=sys.stderr)
        return 2
    failed = 0
    for package in argv[1:]:
        problems = check(package)
        for p in problems:
            print(f"FAIL {package}: {p}")
        if problems:
            failed = 1
        else:
            print(f"ok   {package}: no test hooks")
    return failed


if __name__ == "__main__":
    sys.exit(main(sys.argv))
