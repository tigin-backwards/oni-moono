#!/usr/bin/env python3
"""Checks the macOS release archive (scripts/release.sh, MOONO_PLATFORMS=macos) from the zip
alone: one oni-moono folder of plain files (no links, no AppleDouble ._ files); setup.sh,
player/OniMoono and player/Restarter executable; player/OniMoono an arm64 Mach-O executable, Moono's own (src/OniMoono.NativeHost: it exports
moono_crash_install), with SDL 3 and SDL3_ttf beside it for its crash window and the launcher's
AccessKit (libaccesskit.dylib); and
every Mach-O file arm64 (thin, or a universal file with an arm64 slice) with a code signature,
which Apple Silicon requires of arm64 code (an ad-hoc one is enough; docs/research/macos-metal.md
§6). And the app bundle player/OniMoono.app, which player/OniMoono hands over to so that Game Mode
turns on (ARCHITECTURE §2, "The macOS app bundle"): Contents/MacOS/OniMoono and
Contents/MacOS/Restarter both Moono's own executable, executable; Contents/Info.plist an
application's (CFBundlePackageType APPL, CFBundleExecutable OniMoono, the bundle identifier) of the
games category with LSSupportsGameMode; the seal Contents/_CodeSignature/CodeResources; nothing
else in the bundle (no Contents/Resources, which GLFW would make the working folder). Whether the
seal verifies takes codesign, on a Mac (scripts/mac-bundle-check.py). Runs on any OS.

    scripts/check-macos-archive.py out/release/oni-moono-VERSION-osx-arm64.zip

Exits 1 on a failed check.
"""

import plistlib
import stat
import struct
import sys
import zipfile

TOP = 'oni-moono'
BUNDLE = 'player/OniMoono.app/Contents/'
EXECUTABLE = ('setup.sh', 'player/OniMoono', 'player/Restarter', BUNDLE + 'MacOS/OniMoono', BUNDLE + 'MacOS/Restarter')
PRESENT = (
    'README.md',
    'NOTICE.txt',
    'player/OniMoono.dll',
    'player/libcoreclr.dylib',
    'player/libglfw.dylib',
    'player/libstb.dylib',
    'player/libfreetype.dylib',
    'player/libvma.dylib',
    'player/libshaderc_shared.dylib',
    'player/libSPIRV-Tools-shared.dylib',
    'player/libSDL3.0.dylib',
    'player/libSDL3_ttf.0.dylib',
    'player/libaccesskit.dylib',
    BUNDLE + 'Info.plist',
    BUNDLE + '_CodeSignature/CodeResources',
)
# Moono's own executable (its export): the player's, and in the bundle its executable and Restarter.
OWN = ('player/OniMoono', BUNDLE + 'MacOS/OniMoono', BUNDLE + 'MacOS/Restarter')
# What the bundle's Info.plist must say: Launch Services' record of an application of the games
# category, which Game Mode reads (docs/research/macos-metal.md §19.9), and the player's minimum
# macOS (§28).
INFO = {
    'CFBundlePackageType': 'APPL',
    'CFBundleExecutable': 'OniMoono',
    'CFBundleIdentifier': 'io.github.tigin-backwards.OniMoono',
    'LSApplicationCategoryType': 'public.app-category.games',
    'LSSupportsGameMode': True,
    'LSMinimumSystemVersion': '15.0',
}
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


def info_problems(data):
    """What the bundle's Info.plist lacks of INFO, as messages; [] when it says all of it."""
    try:
        info = plistlib.loads(data)
    except Exception as e:  # plistlib raises several kinds on a malformed file
        return [f'{BUNDLE}Info.plist: not a property list ({e})']
    return [f'{BUNDLE}Info.plist: {key} is {info.get(key)!r}, not {want!r}' for key, want in INFO.items() if info.get(key) != want]


def check(path):
    """The archive's problems, as messages; [] when it passes. Also the counts, for the summary."""
    errors, machos, files, info_data = [], 0, {}, None
    with zipfile.ZipFile(path) as z:
        for info in z.infolist():
            name = info.filename
            if name.split('/')[0] != TOP:
                errors.append(f'{name}: outside {TOP}/')
                continue
            if info.is_dir():
                continue
            # The Unix mode the entry records (create_system 3), which unzip, ditto and Archive
            # Utility restore.
            mode = (info.external_attr >> 16) if info.create_system == 3 else 0
            if stat.S_IFMT(mode) not in (0, stat.S_IFREG):
                errors.append(f'{name}: not a plain file')
                continue
            rel = name[len(TOP) + 1 :]
            if rel.split('/')[-1].startswith('._'):
                errors.append(f'{name}: an AppleDouble file')
            files[rel] = mode
            data = z.read(info)
            if rel == BUNDLE + 'Info.plist':
                info_data = data
            if rel in OWN and b'_moono_crash_install\0' not in data:
                errors.append(f"{rel}: not Moono's own executable" + (" (the SDK's apphost?)" if rel == 'player/OniMoono' else ''))
            kind = arm64_slice(data)
            if kind is None:
                continue
            machos += 1
            if kind == 'no arm64':
                errors.append(f'{rel}: a Mach-O file without arm64 code')
            elif not kind[1]:
                errors.append(f'{rel}: arm64 code without a signature (Apple Silicon refuses to run it)')
            elif rel in OWN and kind[0] != MH_EXECUTE:
                errors.append(f'{rel}: not an executable')
    for rel in EXECUTABLE:
        if rel not in files:
            errors.append(f'{rel}: missing')
        elif not files[rel] & 0o111:
            errors.append(f'{rel}: not executable')
    errors += [f'{rel}: missing' for rel in PRESENT if rel not in files]
    if info_data is not None:
        errors += info_problems(info_data)
    allowed = {BUNDLE + 'Info.plist', BUNDLE + '_CodeSignature/CodeResources', BUNDLE + 'MacOS/OniMoono', BUNDLE + 'MacOS/Restarter'}
    errors += [
        f'{rel}: in the app bundle, which holds only its executable, Restarter, Info.plist and seal'
        for rel in sorted(files)
        if rel.startswith('player/OniMoono.app/') and rel not in allowed
    ]
    if 'player/OniMoono' in files and not machos:
        errors.append('player/OniMoono: not a Mach-O file')
    return errors, len(files), machos


def main():
    path = sys.argv[1]
    errors, files, machos = check(path)
    if errors:
        print(f'{path}: {len(errors)} problems')
        for e in errors[:40]:
            print('  ' + e)
        sys.exit(1)
    print(f'{path}: {files} files, {machos} Mach-O files, all arm64 and signed; the app bundle an application of the games category')


if __name__ == '__main__':
    main()
