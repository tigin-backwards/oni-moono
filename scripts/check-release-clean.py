#!/usr/bin/env python3
"""Checks that a release package holds none of the player's test hooks (docs/DEVELOPMENT.md,
"Test hooks"): no OniMoono.TestHooks assembly, and no test switch or probe in any file, as
UTF-8 or UTF-16 text (native strings and symbols, .NET metadata names and string literals):

- ONI_TEST_, ONI_TWEAK_TEST_, ONI_MOONO_TEST_ and ONI_MOONO_LOADER_TEST_ (the test switches'
  names: the hooks read them, the player's own assemblies and executables don't);
- moono_crash_test (the executables' crash test, MOONO_NO_TEST_HOOKS);
- "sandbox probe:" and "prefs probe:" (the sandbox probes' log lines);
- "resolve example.com" (the probes' lookup of their host not allowed; the launcher's Sandbox
  page names example.com in its field's placeholder, so the host alone isn't a marker);
- "MOONO-TEST-TUNNEL" and "test-tunnel" (the e2e tunnel's first line and its op on the
  sandbox's pipe, TestTunnel: a release's launcher has no tunnel into its sandbox).

And that each Windows stub (an OniMoono.exe that loads moono_host_main, src/OniMoono.NativeHost/stub.c)
has the native host it loads, OniMoonoHost.dll, beside it (at a Workshop item's top, in
windows-x64/player/ under it).

A package is a folder (release.sh's staged oni-moono folder, a Workshop item) or an archive
(.zip). Exits 1 naming each hit.

    scripts/check-release-clean.py PACKAGE...
"""

import os
import sys
import zipfile

HOOKS_FILES = ("OniMoono.TestHooks.dll", "OniMoono.TestHooks.pdb")
MARKERS = (
    "ONI_TEST_",
    "ONI_TWEAK_TEST_",
    "ONI_MOONO_TEST_",
    "ONI_MOONO_LOADER_TEST_",
    "moono_crash_test",
    "sandbox probe:",
    "prefs probe:",
    "resolve example.com",
    "MOONO-TEST-TUNNEL",
    "test-tunnel",
)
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
    else:
        raise ValueError(f"{package}: not a folder or .zip")


STUB_MARK = b"moono_host_main\0"
HOST_DLL = "OniMoonoHost.dll"


def check(package):
    """The problems found, one line each; [] for a clean package."""
    problems, count, names, stubs = [], 0, set(), []
    for name, data in files(package):
        count += 1
        names.add(name)
        if os.path.basename(name) == "OniMoono.exe" and data[:2] == b"MZ" and STUB_MARK in data:
            stubs.append(name)
        if os.path.basename(name) in HOOKS_FILES:
            problems.append(f"{name}: the test hooks' assembly")
            continue
        hits = sorted({marker for marker, pattern in PATTERNS if pattern in data})
        if hits:
            problems.append(f"{name}: {', '.join(hits)}")
    for stub in stubs:
        folder = os.path.dirname(stub)
        beside = [f"{folder}/{rel}" if folder else rel for rel in (HOST_DLL, f"windows-x64/player/{HOST_DLL}")]
        if not any(b in names for b in beside):
            problems.append(f"{stub}: the stub without {HOST_DLL} beside it")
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
