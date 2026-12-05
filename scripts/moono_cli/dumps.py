"""The dumps in a crash zip: a Windows minidump's own streams (system, comment, exception,
threads, modules) read as bytes, then a standard cdb pass with the release's symbols and SOS for
the managed frames; a Linux
createdump core's notes (signal, threads, mapped files) and its crashreport.json when there is
one. Nothing here runs anything from the zip: cdb reads the dump as data."""

import contextlib, glob, hashlib, json, os, re, shutil, struct, subprocess, urllib.request, zipfile

from .common import CACHE, REPO, Failure, gh, run, say, wpath, wsl_windows_temp

ARCH = {0: 'x86', 5: 'ARM', 9: 'x64', 12: 'ARM64'}
SYMBOL_SERVER = 'https://msdl.microsoft.com/download/symbols'
# The dotnet-sos package fetched when no SOS is installed here (its Windows x64 sos.dll).
SOS_VERSION = '10.0.750501'
SOS_PACKAGE = 'https://api.nuget.org/v3-flatcontainer/dotnet-sos/{0}/dotnet-sos.{0}.nupkg'
# SOS is loaded under its own name, so WinDbg's own SOS (loaded with the runtime's data library)
# never answers in its place: !moonosos.clrstack.
SOS_NAME = 'moonosos'


def kind_of(path):
    with open(path, 'rb') as f:
        head = f.read(4)
    if head == b'MDMP':
        return 'minidump'
    if head == b'\x7fELF':
        return 'elf-core'
    return None


# ---------------------------------------------------------------- Windows minidumps


def md_string(d, rva):
    if not rva or rva + 4 > len(d):
        return None
    (n,) = struct.unpack_from('<I', d, rva)
    return d[rva + 4 : rva + 4 + n].decode('utf-16-le', 'replace')


def minidump_info(path):
    """{arch, cpus, windows_build, cpu_vendor, cpu_family, cpu_model, comment, exception_code,
    exception_address, exception_module, exception_thread, threads, modules} from the minidump's
    streams."""
    with open(path, 'rb') as f:
        d = f.read()
    sig, _, n, rva = struct.unpack_from('<IIII', d, 0)
    streams = {}
    for i in range(n):
        t, size, srva = struct.unpack_from('<III', d, rva + 12 * i)
        streams.setdefault(t, (size, srva))
    out = {}
    if 7 in streams:
        s = streams[7][1]
        arch, _, _, nproc, _, major, minor, build = struct.unpack_from('<HHHBBIII', d, s)
        v0, v1, v2, ver = struct.unpack_from('<IIII', d, s + 32)
        family, model = (ver >> 8) & 0xF, (ver >> 4) & 0xF
        if family == 0xF:
            family += (ver >> 20) & 0xFF
        if family in (6, 0xF) or family > 0xF:
            model += ((ver >> 16) & 0xF) << 4
        vendor = struct.pack('<III', v0, v1, v2).decode('latin1').strip('\x00')
        out.update(arch=ARCH.get(arch, str(arch)), cpus=nproc, windows_build=f'{major}.{minor}.{build}')
        # The CPUID vendor and model: only when the dump holds x86 CPU information (else the
        # bytes are processor feature bits).
        if re.fullmatch(r'[A-Za-z ]{12}', vendor):
            out.update(cpu_vendor=vendor, cpu_family=family, cpu_model=model)
    for t in (11, 10):  # CommentStreamW, CommentStreamA
        if t in streams:
            size, s = streams[t]
            raw = d[s : s + size]
            out['comment'] = (raw.decode('utf-16-le', 'replace') if t == 11 else raw.decode('latin1')).strip('\x00 ')
            break
    modules = []
    if 4 in streams:
        s = streams[4][1]
        (count,) = struct.unpack_from('<I', d, s)
        for i in range(min(count, 4096)):
            base, size, _, _, name_rva = struct.unpack_from('<QIIII', d, s + 4 + 108 * i)
            modules.append((base, size, md_string(d, name_rva) or '?'))
    out['modules'] = len(modules)
    if 3 in streams:
        out['threads'] = struct.unpack_from('<I', d, streams[3][1])[0]
    if 6 in streams:
        s = streams[6][1]
        tid, _, code, _, _, addr = struct.unpack_from('<IIIIQQ', d, s)
        out.update(exception_thread=tid, exception_code=f'0x{code:08X}', exception_address=f'0x{addr:X}')
        for base, size, name in modules:
            if base <= addr < base + size:
                out['exception_module'] = f'{name.replace(chr(92), "/").rsplit("/", 1)[-1]}+0x{addr - base:X}'
                break
    return out


def cdb_path():
    found = shutil.which('cdbX64.exe')
    if found:
        return found
    hits = glob.glob('/mnt/c/Users/*/AppData/Local/Microsoft/WindowsApps/cdbX64.exe')
    return hits[0] if hits else None


def release_symbols(version, cache=CACHE):
    """The folder of the Windows release VERSION's player (its DLLs, executables and PDBs),
    fetched from the release's assets once into CACHE/symbols/VERSION/player."""
    folder = os.path.join(cache, 'symbols', version, 'player')
    if os.path.exists(os.path.join(folder, '.complete')):
        return folder
    asset = f'oni-moono-{version}-windows-x64.zip'
    dl = os.path.join(cache, 'releases', version)
    os.makedirs(dl, exist_ok=True)
    if not os.path.exists(os.path.join(dl, asset)):
        say(f'symbols: downloading {asset} from the release v{version}')
        gh('release', 'download', f'v{version}', '-R', REPO, '-p', asset, '-D', dl, '--clobber')
    shutil.rmtree(folder, ignore_errors=True)
    os.makedirs(folder)
    prefix = 'oni-moono/player/'
    with zipfile.ZipFile(os.path.join(dl, asset)) as z:
        for info in z.infolist():
            name = info.filename
            if not name.startswith(prefix) or info.is_dir() or '..' in name.split('/'):
                continue
            if not name.lower().endswith(('.dll', '.exe', '.pdb')):
                continue
            target = os.path.join(folder, *name[len(prefix) :].split('/'))
            os.makedirs(os.path.dirname(target), exist_ok=True)
            with z.open(info) as src, open(target, 'wb') as out:
                shutil.copyfileobj(src, out)
    open(os.path.join(folder, '.complete'), 'w').close()
    return folder


def version_key(path):
    """A sortable key of the first all-digits version folder in PATH (10.0.750501 after 9.0.13)."""
    for part in path.replace('\\', '/').split('/'):
        if re.fullmatch(r'\d+(\.\d+)+', part):
            return [int(n) for n in part.split('.')]
    return []


def installed_sos(home=None, windows_users='/mnt/c/Users'):
    """The newest Windows x64 sos.dll installed here: dotnet-sos's install on the Windows side
    (%USERPROFILE%\\.dotnet\\sos), else the win-x64 one in a dotnet-sos or dotnet-dump global
    tool here. None without one."""
    found = sorted(glob.glob(os.path.join(windows_users, '*', '.dotnet', 'sos', 'sos.dll')))
    if found:
        return found[0]
    store = os.path.join(home or os.path.expanduser('~'), '.dotnet', 'tools', '.store')
    found = [
        p for tool in ('dotnet-sos', 'dotnet-dump') for p in glob.glob(os.path.join(store, tool, '*', tool, '*', 'tools', '*', 'any', 'win-x64', 'sos.dll'))
    ]
    return max(found, key=version_key) if found else None


def fetched_sos(cache=CACHE, version=SOS_VERSION):
    """The dotnet-sos package's Windows x64 sos.dll, fetched from NuGet once into
    CACHE/sos/VERSION."""
    folder = os.path.join(cache, 'sos', version)
    target = os.path.join(folder, 'sos.dll')
    if os.path.exists(os.path.join(folder, '.complete')):
        return target
    say(f'sos: downloading dotnet-sos {version} from NuGet')
    shutil.rmtree(folder, ignore_errors=True)
    os.makedirs(folder)
    package = os.path.join(folder, 'dotnet-sos.nupkg')
    request = urllib.request.Request(SOS_PACKAGE.format(version), headers={'User-Agent': 'moono-crash/1'})
    with urllib.request.urlopen(request, timeout=300) as r, open(package, 'wb') as f:
        shutil.copyfileobj(r, f)
    with zipfile.ZipFile(package) as z:
        for info in z.infolist():
            parts = info.filename.split('/')
            # tools/TFM/any/win-x64/NAME: the files beside sos.dll, no folders below.
            if len(parts) != 5 or parts[0] != 'tools' or parts[2:4] != ['any', 'win-x64'] or not parts[4] or parts[4] in ('.', '..'):
                continue
            with z.open(info) as src, open(os.path.join(folder, parts[4]), 'wb') as out:
                shutil.copyfileobj(src, out)
    os.remove(package)
    if not os.path.exists(target):
        raise Failure(f'dotnet-sos {version} has no win-x64 sos.dll')
    open(os.path.join(folder, '.complete'), 'w').close()
    return target


def staged_sos(temp):
    """SOS staged in Windows' TEMP as SOS_NAME.dll with the files beside it, as a WSL path; the
    installed one, else the fetched one."""
    sos = installed_sos() or fetched_sos()
    source = os.path.dirname(sos)
    stage = os.path.join(temp, 'moono', 'sos', hashlib.sha1(source.encode()).hexdigest()[:12])
    target = os.path.join(stage, SOS_NAME + '.dll')
    if not os.path.exists(os.path.join(stage, '.complete')):
        shutil.rmtree(stage, ignore_errors=True)
        os.makedirs(stage)
        for name in os.listdir(source):
            path = os.path.join(source, name)
            if os.path.isfile(path) and name.lower().endswith('.dll'):
                shutil.copyfile(path, target if name.lower() == 'sos.dll' else os.path.join(stage, name))
        open(os.path.join(stage, '.complete'), 'w').close()
    return target


def cdb_commands(hang, main_tid=None, sos=None, dac=None):
    """cdb's commands, each part after an `.echo ==== NAME` marker: the exception's context and
    !analyze for a crash; for a hang the main thread and the GC's state (server and workstation
    GC: the set of the GC not in use reads zeros). With SOS (its staged sos.dll) and DAC (the
    folder of the release's mscordaccore.dll), the managed stack of the main thread (a hang) or
    of the faulting thread (a crash) and the managed threads. Then the busiest threads, every
    thread's stack and the handle summary."""

    def part(name, *commands):
        return [f'.echo ==== {name}', *commands]

    main = f'~~[0x{main_tid:x}]s' if main_tid else '~0s'
    managed = []
    if sos:
        load = [f'.cordll -ve -u -lp {dac}'] if dac else []
        load.append(f'.load {sos}')
        managed = [*load, *part('managed stack', main if hang else '.ecxr', f'!{SOS_NAME}.clrstack'), *part('managed threads', f'!{SOS_NAME}.clrthreads')]
    common = [*part('runaway', '!runaway 7'), *part('threads', '~*k 25'), *part('handles', '!handle 0 0')]
    if not hang:
        return ['.lines -d', *part('exception', '.ecxr', 'kc 40'), *managed, *part('analyze', '!analyze -v'), *common]
    gc = [
        'dx coreclr!SVR::gc_heap::gc_started',
        'dx coreclr!SVR::gc_heap::internal_gc_done',
        'dx coreclr!SVR::gc_heap::n_heaps',
        'dx -r2 coreclr!SVR::gc_t_join',
        'dx coreclr!SVR::gc_heap::settings',
        'dx coreclr!WKS::gc_heap::gc_started',
        'dx -r1 coreclr!WKS::gc_heap::settings',
    ]
    return ['.lines -d', *part('main thread', main, 'kc 60'), *managed, *part('gc', *gc), *common, *part('analyze', '!analyze -v -hang')]


def cdb_parts(text):
    """{part name: [lines]} of cdb's output, split at the `==== NAME` markers."""
    parts, name = {}, None
    for line in text.replace('\r', '').splitlines():
        m = re.match(r'^==== (.+)$', line.strip())
        if m:
            name = m.group(1)
            parts[name] = []
        elif name:
            parts[name].append(line)
    return parts


GC_FIELDS = re.compile(
    r'(gc_started|internal_gc_done|n_heaps|n_threads|joined_p|join_lock|r_join_lock|wait_done|gc_index|condemned_generation|reason|b_state)\s+:'
)


CLR_FRAME = re.compile(r'^\s*[0-9A-Fa-f]{8,16} [0-9A-Fa-f]{8,16} (.+?)\s*$')
SOS_FAILURE = re.compile(r'Failed|Unable|failed|No export|not a managed|Error', re.I)


def clrstack_frames(lines):
    """The methods of SOS's !clrstack output, top first: a runtime frame's method after its
    `[KindFrame: ADDRESS]` (a P/Invoke's), the source as (File.cs:LINE); frames that name no
    method left out, a repeat of the one before too."""
    frames = []
    for line in lines:
        m = CLR_FRAME.match(line)
        if not m:
            continue
        site = re.sub(r'^\[\w+: [0-9A-Fa-f]+\]\s*', '', m.group(1))
        if not site or site.startswith('['):
            continue
        site = re.sub(r'\s*\[[^\]]*?([^\\/\]]+) @ (\d+)\]$', r' (\1:\2)', site)
        if not frames or frames[-1] != site:
            frames.append(site)
    return frames


def method_name(frame):
    """A !clrstack frame without its parameters and source: Namespace.Type.Method."""
    return re.sub(r'\(.*$', '', frame).strip()


def managed_lines(parts, hang):
    """The managed stack's lines for the highlights: a one-line summary (a hang's kind: busy in
    managed code unless the main thread's top native frame is a system call's), then the
    frames; or why there were none."""
    lines = parts.get('managed stack')
    if lines is None:
        return []
    frames = clrstack_frames(lines)
    if not frames:
        failures = [ln.strip() for ln in lines + parts.get('managed threads', []) if SOS_FAILURE.search(ln) and not ln.startswith('SOS_HOSTING')]
        lacking = next((f for f in failures if 'ThreadStore' in f or 'stack walk' in f), None)
        if lacking:
            return [f"managed stack: none read: the dump lacks the runtime's data (SOS: {lacking})"]
        return [f'managed stack: none read: {failures[0] if failures else "SOS named no frame"}']
    top = ' <- '.join(method_name(f) for f in frames[:4])
    if hang:
        native = [ln.strip() for ln in parts.get('main thread', []) if ln.strip() and not ln.strip().endswith(':')]
        native = native[native.index('Call Site') + 1 :] if 'Call Site' in native else []
        # Busy unless the thread is in a system call (a wait, a sleep): its top native frame is
        # managed code, unnamed (JIT-compiled) or named (ReadyToRun), or the runtime's own.
        busy = bool(native) and not re.match(r'(ntdll|win32u|KERNELBASE|kernel32)!', native[0], re.I)
        head = f'busy hang in managed code: {top}' if busy else f'hang, the main thread waiting in managed code: {top}'
    else:
        head = f"faulting thread's managed stack: {top}"
    return [head, f'managed stack (top 15 of {len(frames)} frames):', *('  ' + f[:200] for f in frames[:15])]


def cdb_highlights(text, hang=None):
    """The lines of cdb's output worth printing: the managed stack's summary, the bucket,
    faulting symbol and module, the exception, the main thread's or the faulting stack's top
    frames (native, then managed), the GC's state, the busiest threads and the handle summary."""
    lines = text.replace('\r', '').splitlines()
    parts = cdb_parts(text)
    if hang is None:
        hang = 'main thread' in parts
    managed = managed_lines(parts, hang)
    picks = managed[:1]
    for key in ('FAILURE_BUCKET_ID', 'SYMBOL_NAME', 'MODULE_NAME', 'EXCEPTION_CODE_STR', 'FAULTING_THREAD'):
        for line in lines:
            if line.startswith(key + ':'):
                picks.append(re.sub(r'\s+', ' ', line.strip()))
                break
    for name in ('main thread', 'exception'):
        frames = [ln.strip() for ln in parts.get(name, []) if re.match(r'^[\w.$#-]+!\S', ln.strip()) and not ln.strip().endswith(':')]
        if frames:
            picks.append(f'{name} (top 15 of {len(frames)} frames):')
            picks += ['  ' + f[:200] for f in frames[:15]]
    if 'main thread' not in parts and 'exception' not in parts or not any(p.endswith('frames):') for p in picks):
        for i, line in enumerate(lines):
            if line.startswith('STACK_TEXT:'):
                frames = [ln.rsplit(' : ', 1)[-1].strip() for ln in lines[i + 1 : i + 40] if ' : ' in ln][:12]
                picks.append('STACK_TEXT (top 12):')
                picks += ['  ' + f[:200] for f in frames]
                break
    picks += managed[1:]
    gc = [ln.strip() for ln in parts.get('gc', []) if GC_FIELDS.search(ln) and 'Unable to read memory' not in ln]
    if 'gc' in parts and not gc:
        picks.append('GC state: not in the dump (its memory was not saved)')
    if gc:
        picks.append('GC state:')
        picks += ['  ' + re.sub(r'\s+\[Type: [^]]+\]$', '', g) for g in gc]
    runaway = [ln.strip() for ln in parts.get('runaway', []) if re.match(r'^\s*\d+:[0-9a-f]+\s', ln)]
    if runaway:
        picks.append('!runaway (top 5, user time):')
        picks += ['  ' + r for r in runaway[:5]]
    handles = [ln.strip() for ln in parts.get('handles', []) if ln.strip()]
    if handles:
        total = next((h for h in handles if re.match(r'^\d+ Handles$', h)), None)
        picks.append('handles: ' + (total or handles[0][:120]))
        if total:
            picks += ['  ' + h for h in handles if re.match(r'^\w[\w ]*\s+\d+$', h)][:12]
    return picks


def windows_pass(dump, version, out_dir, hang=False, main_tid=None, key='crash'):
    """Runs cdb on DUMP with the release's symbols. Returns (raw output path, highlights) or
    raises Failure with why it was skipped."""
    cdb = cdb_path()
    if not cdb:
        raise Failure('cdb (cdbX64.exe, the WinDbg package) is not installed')
    temp = wsl_windows_temp()
    if not temp:
        raise Failure('no Windows %TEMP% (not on WSL)')
    if not version or not re.fullmatch(r'\d{4}\.\d\d\.\d\d\.\d\d', version):
        raise Failure(f'no release to take symbols from (version {version!r})')
    symbols = release_symbols(version)
    stage = os.path.join(temp, 'moono', 'symbols', version)
    if not os.path.exists(os.path.join(stage, '.complete')):
        shutil.rmtree(stage, ignore_errors=True)
        shutil.copytree(symbols, stage)
    dumps = os.path.join(temp, 'moono', 'dumps', key)
    os.makedirs(dumps, exist_ok=True)
    staged = os.path.join(dumps, os.path.basename(dump))
    shutil.copyfile(dump, staged)
    wstage = wpath(stage)
    sympath = f'srv*{wpath(os.path.join(temp, "SymbolCache"))}*{SYMBOL_SERVER};{wstage}'
    try:
        sos = wpath(staged_sos(temp))
    except (Failure, OSError) as e:
        say(f'sos: none, so no managed frames ({e})')
        sos = None
    commands = '; '.join([*cdb_commands(hang, main_tid, sos, wstage), 'q'])
    say(f'cdb: {os.path.basename(dump)} ({"hang" if hang else "crash"}; symbols v{version}); this can take minutes the first time')
    try:
        done = subprocess.run([cdb, '-z', wpath(staged), '-y', sympath, '-i', wstage, '-c', commands], capture_output=True, timeout=1200, cwd='/mnt/c')
    except subprocess.TimeoutExpired:
        raise Failure('cdb took over 20 minutes')
    text = (done.stdout + done.stderr).decode('utf-8', 'replace').replace('\r', '')
    raw = os.path.join(out_dir, f'cdb-{os.path.splitext(os.path.basename(dump))[0]}.txt')
    with open(raw, 'w', encoding='utf-8') as f:
        f.write(text)
    with contextlib.suppress(OSError):
        os.remove(staged)
    return raw, cdb_highlights(text, hang)


# ---------------------------------------------------------------- Linux cores


NT_PRSTATUS, NT_FILE = 1, 0x46494C45
SIGNALS = {4: 'SIGILL', 5: 'SIGTRAP', 6: 'SIGABRT', 7: 'SIGBUS', 8: 'SIGFPE', 9: 'SIGKILL', 11: 'SIGSEGV', 15: 'SIGTERM'}


def core_info(path, limit=64 << 20):
    """{threads, signal, mapped (unique file basenames)} from an ELF core's notes."""
    out = {'threads': 0, 'signal': None, 'mapped': []}
    with open(path, 'rb') as f:
        head = f.read(64)
        if head[:4] != b'\x7fELF' or head[4] != 2:
            return out
        e_type, _, _, _, e_phoff = struct.unpack_from('<HHIQQ', head, 16)
        e_phentsize, e_phnum = struct.unpack_from('<HH', head, 54)
        out['type'] = 'core' if e_type == 4 else f'ELF type {e_type}'
        f.seek(e_phoff)
        phs = f.read(e_phentsize * e_phnum)
        names = []
        for i in range(e_phnum):
            p_type, _, p_offset, _, _, p_filesz = struct.unpack_from('<IIQQQQ', phs, i * e_phentsize)
            if p_type != 4 or p_filesz > limit:
                continue
            f.seek(p_offset)
            notes = f.read(p_filesz)
            pos = 0
            while pos + 12 <= len(notes):
                namesz, descsz, ntype = struct.unpack_from('<III', notes, pos)
                pos += 12 + ((namesz + 3) & ~3)
                desc = notes[pos : pos + descsz]
                pos += (descsz + 3) & ~3
                if ntype == NT_PRSTATUS:
                    out['threads'] += 1
                    if out['signal'] is None and len(desc) >= 14:
                        sig = struct.unpack_from('<h', desc, 12)[0] or struct.unpack_from('<i', desc, 0)[0]
                        out['signal'] = SIGNALS.get(sig, str(sig))
                elif ntype == NT_FILE and len(desc) >= 16:
                    count, _ = struct.unpack_from('<QQ', desc, 0)
                    strings = desc[16 + 24 * count :].split(b'\x00')
                    names += [s.decode('utf-8', 'replace') for s in strings[:count]]
        out['mapped'] = sorted({n.rsplit('/', 1)[-1] for n in names if n})
    out['graphics'] = graphics_drivers(out['mapped'])
    return out


GRAPHICS = (
    (r'libGLX_nvidia\.so\.([\d.]+)', 'NVIDIA {}'),
    (r'libnvidia-glcore\.so\.([\d.]+)', 'NVIDIA {}'),
    (r'libGLX_mesa\.so', 'Mesa (GLX)'),
    (r'(\w+)_dri\.so', 'Mesa DRI {}'),
    (r'libgallium-([\d.]+)', 'Mesa {}'),
    (r'amdvlk64\.so|libamdvlk', 'AMDVLK'),
)


def graphics_drivers(mapped):
    """The graphics drivers a core's mapped files name ('NVIDIA 580.196.07', 'Mesa DRI radeonsi')."""
    found = []
    for name in mapped:
        for pattern, label in GRAPHICS:
            m = re.match(pattern, name)
            if m:
                text = label.format(*m.groups())
                if text not in found:
                    found.append(text)
    return found


def crashreport(path):
    """The few fields of createdump's crashreport.json worth printing."""
    try:
        with open(path, encoding='utf-8') as f:
            data = json.load(f)
    except (OSError, ValueError):
        return None
    payload = data.get('payload', data) if isinstance(data, dict) else {}
    threads = payload.get('threads') or []
    out = {'threads': len(threads)}
    for t in threads:
        if isinstance(t, dict) and t.get('crashed') in (True, 'true'):
            out['crashed_thread'] = t.get('native_thread_id')
            out['exception'] = t.get('managed_exception_type') or t.get('exception_type')
            frames = t.get('stack_frames') or []
            out['frames'] = [
                f'{fr.get("module_name", "?")}!{fr.get("method_name") or fr.get("native_address", "")}' for fr in frames[:12] if isinstance(fr, dict)
            ]
            break
    return out


def linux_pass(dump):
    """What can be read from a Linux core here: its notes, and gdb or lldb when installed."""
    info = core_info(dump)
    tool = shutil.which('gdb') or shutil.which('lldb')
    info['debugger'] = tool
    if tool and tool.endswith('gdb'):
        done = run([tool, '-nx', '-batch', '-iex', 'set auto-load off', '-ex', 'info threads', '-ex', 'thread apply all bt 20', '-c', dump], timeout=600)
        info['gdb'] = done.stdout[-20000:]
    return info
