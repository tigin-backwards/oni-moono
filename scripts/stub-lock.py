#!/usr/bin/env python3
"""Keeps OniMoono.exe, the Windows player's stub (src/OniMoono.NativeHost/stub.c), the same file
from release to release (ARCHITECTURE §2, "The Windows executable"). Windows and antivirus
software judge an executable by its hash: a new one starts SmartScreen's and the antivirus'
reputation afresh, and loses the settings Windows keeps per executable (graphics preference,
firewall rules, antivirus exceptions). So its sources change only on purpose.

src/OniMoono.NativeHost/stub.lock records the SHA-256 of the stub's sources (SOURCES below) and,
per compiler (MSVC's VCToolsVersion), the SHA-256 of the OniMoono.exe that compiler built from
them.

    scripts/stub-lock.py                    the sources as recorded (check.sh); exit 1 otherwise
    scripts/stub-lock.py --update           record the sources as they are now: a deliberate new
                                            stub (and forget the built hashes, now stale)
    scripts/stub-lock.py --built EXE --toolset VERSION [--record]
                                            EXE's hash against the one recorded for VERSION
                                            (scripts/build-native-host.sh); exit 1 when the
                                            sources differ from the record, or the same compiler
                                            built other bytes (the build is not reproducible).
                                            A compiler with no record is a note (--record adds it).
"""

import argparse
import hashlib
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LOCK = os.path.join(ROOT, "src", "OniMoono.NativeHost", "stub.lock")
# What OniMoono.exe is built from (build-stub.cmd), relative to the repository.
SOURCES = (
    "src/OniMoono.NativeHost/stub.c",
    "src/OniMoono.NativeHost/stub.rc",
    "src/OniMoono.NativeHost/build-stub.cmd",
    "src/OniMoono.NativeHost/OniMoono.exe.manifest",
    "src/OniMoono.Host/Moo.ico",
)
HEADER = """# OniMoono.exe, the Windows player's stub (stub.c): the same file in every release, so Windows and
# antivirus software keep what they learned of it (ARCHITECTURE §2, "The Windows executable").
# A change to its sources is a new exe for every player: make it on purpose, then record it with
# scripts/stub-lock.py --update. check.sh fails while the sources differ from this record.
# "built TOOLSET SHA256": the exe that MSVC TOOLSET built from them (scripts/build-native-host.sh).
"""


def sources_hash(root=ROOT):
    """SHA-256 over each source's path and bytes, in SOURCES' order; text with LF line ends, as
    the repository holds it (a checkout gives .cmd files CRLF: .gitattributes)."""
    h = hashlib.sha256()
    for rel in SOURCES:
        with open(os.path.join(root, rel), "rb") as f:
            data = f.read()
        if not rel.endswith(".ico"):
            data = data.replace(b"\r\n", b"\n")
        h.update(rel.encode() + b"\0" + str(len(data)).encode() + b"\0" + data)
    return h.hexdigest()


def read(path=LOCK):
    """(sources hash or None, {toolset: exe hash})"""
    sources, built = None, {}
    if not os.path.exists(path):
        return sources, built
    with open(path, encoding="utf-8") as f:
        for line in f:
            parts = line.split()
            if not parts or parts[0].startswith("#"):
                continue
            if parts[0] == "sources" and len(parts) == 2:
                sources = parts[1]
            elif parts[0] == "built" and len(parts) == 3:
                built[parts[1]] = parts[2]
    return sources, built


def write(sources, built, path=LOCK):
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(HEADER)
        f.write(f"sources {sources}\n")
        for toolset in sorted(built):
            f.write(f"built {toolset} {built[toolset]}\n")


def main(argv=None, root=ROOT, lock=LOCK):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--update", action="store_true")
    ap.add_argument("--built")
    ap.add_argument("--toolset")
    ap.add_argument("--record", action="store_true")
    a = ap.parse_args(argv)
    now = sources_hash(root)
    recorded, built = read(lock)
    if a.update:
        if now != recorded:
            built = {}
        write(now, built, lock)
        print(f"stub-lock: sources recorded ({now[:16]})")
        return 0
    if now != recorded:
        print(
            "stub-lock: FAIL the stub's sources (" + ", ".join(os.path.basename(s) for s in SOURCES) + ") differ from "
            "src/OniMoono.NativeHost/stub.lock: OniMoono.exe would change for every player (its reputation and Windows' "
            "per-exe settings start afresh). Undo the change, or make it on purpose: scripts/stub-lock.py --update"
        )
        return 1
    if not a.built:
        print(f"stub-lock: the stub's sources as recorded ({now[:16]})")
        return 0
    if not a.toolset:
        ap.error("--built needs --toolset")
    with open(a.built, "rb") as f:
        exe = hashlib.sha256(f.read()).hexdigest()
    want = built.get(a.toolset)
    if want is None:
        if a.record:
            built[a.toolset] = exe
            write(recorded, built, lock)
            print(f"stub-lock: OniMoono.exe {exe} recorded for MSVC {a.toolset}")
        else:
            print(f"stub-lock: OniMoono.exe {exe}, MSVC {a.toolset}: no hash recorded for this compiler (--record adds it)")
        return 0
    if want != exe:
        print(f"stub-lock: FAIL OniMoono.exe {exe}, but MSVC {a.toolset} built {want} from the same sources: the build is not reproducible")
        return 1
    print(f"stub-lock: OniMoono.exe {exe}, as recorded for MSVC {a.toolset}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
