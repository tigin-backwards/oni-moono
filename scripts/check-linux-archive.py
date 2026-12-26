#!/usr/bin/env python3
"""Checks the Linux release archive (scripts/release.sh) from the zip alone: the files a player
starts are there and executable (setup.sh, the launcher oni-moono.desktop, player/OniMoono and
player/Restarter), the menu entry's icon player/Moo.png is there, and the launcher is a desktop
entry that runs player/OniMoono beside itself (its Exec read as the Desktop Entry Specification
says, with %k its own path) without a terminal (docs/INSTALL-MODES.md, Linux launcher); and
player/OniMoono is Moono's own executable (src/OniMoono.NativeHost, scripts/build-native-host-linux.sh),
not the SDK's apphost, with SDL 3 and SDL3_ttf beside it for its crash window, and the launcher's
AccessKit (libaccesskit.so, scripts/build-accesskit.sh); and the engine's native libraries are the
ones scripts/build-native-libs-linux.sh builds, beside it, with no package's in player/runtimes.

    scripts/check-linux-archive.py out/release/oni-moono-VERSION-linux-x64.zip

The modes are the Unix ones each entry records (create_system 3, external_attr's high 16 bits),
which unzip, bsdtar and file managers restore. Exits 1 on a failed check.
"""

import stat
import sys
import zipfile

TOP = 'oni-moono'
EXECUTABLE = ('setup.sh', 'oni-moono.desktop', 'player/OniMoono', 'player/Restarter')
LIBRARIES = tuple(
    f'player/{n}'
    for n in ('libglfw.so', 'libstb.so', 'libfreetype.so', 'libvma.so', 'libshaderc_shared.so', 'libSPIRV-Tools-shared.so', 'libSDL3.so.0', 'libSDL3_ttf.so.0')
)
PRESENT = ('player/Moo.png', 'README.md', 'NOTICE.txt', 'player/libaccesskit.so', *LIBRARIES)


def desktop_entry(text):
    """The [Desktop Entry] group's keys, their string escapes (\\s \\n \\t \\r \\\\) undone."""
    escapes = {'s': ' ', 'n': '\n', 't': '\t', 'r': '\r', '\\': '\\'}
    group, keys = None, {}
    for line in text.splitlines():
        line = line.strip()
        if not line or line.startswith('#'):
            continue
        if line.startswith('['):
            group = line[1:-1]
            continue
        if group != 'Desktop Entry' or '=' not in line:
            continue
        key, value = (part.strip() for part in line.split('=', 1))
        out, i = '', 0
        while i < len(value):
            if value[i] == '\\' and i + 1 < len(value):
                if value[i + 1] not in escapes:
                    raise ValueError(f'{key}: invalid escape \\{value[i + 1]}')
                out += escapes[value[i + 1]]
                i += 2
            else:
                out += value[i]
                i += 1
        keys[key] = out
    return keys


def exec_argv(exec_value, location):
    """Exec's arguments as a launcher runs them: split at spaces, double-quoted arguments with
    \\" \\` \\$ \\\\ escaped, the field codes expanded (%k: `location`, %% a %, the others
    dropped as with no files or URLs)."""
    args, arg, quoted, started, i = [], '', False, False, 0
    while i < len(exec_value):
        c = exec_value[i]
        if quoted:
            if c == '\\' and i + 1 < len(exec_value) and exec_value[i + 1] in '"`$\\':
                arg += exec_value[i + 1]
                i += 2
                continue
            if c == '"':
                quoted = False
            else:
                arg += c
        elif c == '"':
            quoted = started = True
        elif c == ' ':
            if started:
                args.append(arg)
            arg, started = '', False
        elif c == '%' and i + 1 < len(exec_value):
            code = exec_value[i + 1]
            if code in '%k':
                arg += '%' if code == '%' else location
                started = True
            elif code not in 'fFuUic':
                raise ValueError(f'unknown field code %{code}')
            i += 2
            continue
        else:
            arg += c
            started = True
        i += 1
    if quoted:
        raise ValueError('Exec: an unterminated quote')
    if started:
        args.append(arg)
    return args


def launcher_problems(text):
    """What is wrong with the launcher's desktop entry (an empty list: nothing)."""
    try:
        keys = desktop_entry(text)
    except ValueError as e:
        return [str(e)]
    problems = []
    for key, want in (('Type', 'Application'), ('Terminal', 'false')):
        if keys.get(key) != want:
            problems.append(f'{key} is {keys.get(key)!r}, not {want}')
    for key in ('Name', 'Exec'):
        if not keys.get(key):
            problems.append(f'no {key}')
    if '%k' not in keys.get('Exec', ''):
        problems.append("Exec doesn't use %k (its own path): a relative Exec doesn't work")
    else:
        try:
            exec_argv(keys['Exec'], '/x/oni-moono/oni-moono.desktop')
        except ValueError as e:
            problems.append(str(e))
    return problems


def unix_mode(info):
    """The Unix mode a zip entry records; 0 for one written without (create_system other than 3)."""
    return (info.external_attr >> 16) if info.create_system == 3 else 0


def check(path):
    problems = []
    with zipfile.ZipFile(path) as archive:
        members = {i.filename.removeprefix('./'): i for i in archive.infolist()}

        def is_file(info):
            return not info.is_dir() and stat.S_IFMT(unix_mode(info)) in (0, stat.S_IFREG)

        for name in EXECUTABLE + PRESENT:
            member = members.get(f'{TOP}/{name}')
            if member is None or not is_file(member):
                problems.append(f'{TOP}/{name} missing')
            elif name in EXECUTABLE and unix_mode(member) & 0o111 != 0o111:
                problems.append(f'{TOP}/{name} is not executable (mode {unix_mode(member) & 0o7777:o})')
        problems += [f"{n}: a package's native library" for n in sorted(members) if n.startswith(f'{TOP}/player/runtimes/')]
        host = members.get(f'{TOP}/player/OniMoono')
        if host is not None and is_file(host) and b'moono_crash_install\0' not in archive.read(host):
            problems.append(f"{TOP}/player/OniMoono is the .NET SDK's apphost, not Moono's own executable")
        launcher = members.get(f'{TOP}/oni-moono.desktop')
        if launcher is not None and is_file(launcher):
            problems += [f'{TOP}/oni-moono.desktop: {p}' for p in launcher_problems(archive.read(launcher).decode())]
    return problems


def main(argv):
    if len(argv) != 2:
        print('usage: scripts/check-linux-archive.py ARCHIVE.zip', file=sys.stderr)
        return 2
    problems = check(argv[1])
    for p in problems:
        print(f'check-linux-archive: {p}', file=sys.stderr)
    if not problems:
        print(f'check-linux-archive: {argv[1]}: the launcher, setup.sh and the player are there and executable')
    return 1 if problems else 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
