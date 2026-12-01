#!/usr/bin/env python3
"""Checks the macOS release archive (scripts/release.sh, MOONO_PLATFORMS=macos) from the tar.gz
alone: one oni-moono folder of plain files (no links, no AppleDouble ._ files); setup.sh,
player/OniMoono and player/Restarter executable; player/OniMoono an arm64 Mach-O executable, Moono's own (src/OniMoono.NativeHost: it exports
moono_crash_install), with SDL 3 and SDL3_ttf beside it for its crash window; and
every Mach-O file arm64 (thin, or a universal file with an arm64 slice) with a code signature,
which Apple Silicon requires of arm64 code (an ad-hoc one is enough; docs/research/macos-metal.md
§6). Runs on any OS.

    scripts/check-macos-archive.py out/release/oni-moono-VERSION-osx-arm64.tar.gz

Exits 1 on a failed check.
"""

import struct
import sys
import tarfile

TOP = 'oni-moono'
EXECUTABLE = ('setup.sh', 'player/OniMoono', 'player/Restarter')
PRESENT = (
    'README.md',
    'NOTICE.txt',
    'player/OniMoono.dll',
    'player/libcoreclr.dylib',
    'player/libglfw.dylib',
    'player/libSDL3.0.dylib',
    'player/libSDL3_ttf.0.dylib',
)
MH_MAGIC_64, FAT_MAGIC = 0xFEEDFACF, 0xCAFEBABE
CPU_ARM64 = 0x0100000C
MH_EXECUTE = 2
LC_CODE_SIGNATURE = 0x1D


def slice_info(data, offset):
    """(cputype, filetype, signed) of the thin 64-bit Mach-O at offset, or None."""
    if len(data) < offset + 32 or struct.unpack_from('<I', data, offset)[0] != MH_MAGIC_64:
        return None
    cputype, _, filetype, ncmds, _ = struct.unpack_from('<iIIII', data, offset + 4)
    at, signed = offset + 32, False
    for _ in range(ncmds):
        cmd, size = struct.unpack_from('<II', data, at)
        signed |= cmd == LC_CODE_SIGNATURE
        at += size
    return cputype & 0xFFFFFFFF, filetype, signed


def arm64_slice(data):
    """(filetype, signed) of the file's arm64 slice; None for a file that is not Mach-O; 'no arm64'
    for a Mach-O file without one."""
    if len(data) >= 4 and struct.unpack_from('>I', data, 0)[0] == FAT_MAGIC:
        (count,) = struct.unpack_from('>I', data, 4)
        for i in range(count):
            cputype, _, offset, _, _ = struct.unpack_from('>iIIII', data, 8 + 20 * i)
            if cputype & 0xFFFFFFFF == CPU_ARM64:
                info = slice_info(data, offset)
                return (info[1], info[2]) if info else 'no arm64'
        return 'no arm64'
    info = slice_info(data, 0)
    if info is None:
        return None
    return (info[1], info[2]) if info[0] == CPU_ARM64 else 'no arm64'


def main():
    path = sys.argv[1]
    errors, machos, files = [], 0, {}
    with tarfile.open(path, 'r:gz') as t:
        for info in t:
            name = info.name
            if name.split('/')[0] != TOP:
                errors.append(f'{name}: outside {TOP}/')
                continue
            if info.isdir():
                continue
            if not info.isfile():
                errors.append(f'{name}: not a plain file')
                continue
            rel = name[len(TOP) + 1 :]
            if rel.split('/')[-1].startswith('._'):
                errors.append(f'{name}: an AppleDouble file')
            files[rel] = info.mode
            data = t.extractfile(info).read()
            if rel == 'player/OniMoono' and b'_moono_crash_install\0' not in data:
                errors.append(f"{rel}: the SDK's apphost, not Moono's own executable")
            kind = arm64_slice(data)
            if kind is None:
                continue
            machos += 1
            if kind == 'no arm64':
                errors.append(f'{rel}: a Mach-O file without arm64 code')
            elif not kind[1]:
                errors.append(f'{rel}: arm64 code without a signature (Apple Silicon refuses to run it)')
            elif rel == 'player/OniMoono' and kind[0] != MH_EXECUTE:
                errors.append(f'{rel}: not an executable')
    for rel in EXECUTABLE:
        if rel not in files:
            errors.append(f'{rel}: missing')
        elif not files[rel] & 0o111:
            errors.append(f'{rel}: not executable')
    errors += [f'{rel}: missing' for rel in PRESENT if rel not in files]
    if 'player/OniMoono' in files and not machos:
        errors.append('player/OniMoono: not a Mach-O file')
    if errors:
        print(f'{path}: {len(errors)} problems')
        for e in errors[:40]:
            print('  ' + e)
        sys.exit(1)
    print(f'{path}: {len(files)} files, {machos} Mach-O files, all arm64 and signed')


if __name__ == '__main__':
    main()
