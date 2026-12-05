"""The dumps in a crash zip: a Windows minidump's own streams (system, comment, exception,
threads, modules) read as bytes, then a standard cdb pass with the release's symbols; a Linux
createdump core's notes (signal, threads, mapped files) and its crashreport.json when there is
one. Nothing here runs anything from the zip: cdb reads the dump as data."""

import contextlib, glob, json, os, re, shutil, struct, subprocess, zipfile

from .common import CACHE, REPO, Failure, gh, run, say, wpath, wsl_windows_temp

ARCH = {0: 'x86', 5: 'ARM', 9: 'x64', 12: 'ARM64'}
SYMBOL_SERVER = 'https://msdl.microsoft.com/download/symbols'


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


def cdb_commands(hang, main_tid=None):
    """cdb's commands, each part after an `.echo ==== NAME` marker: the exception's context and
    !analyze for a crash; for a hang the main thread and the GC's state (server and workstation
    GC: the set of the GC not in use reads zeros). Then the busiest threads, every thread's
    stack and the handle summary."""

    def part(name, *commands):
        return [f'.echo ==== {name}', *commands]

    common = [*part('runaway', '!runaway 7'), *part('threads', '~*k 25'), *part('handles', '!handle 0 0')]
    if not hang:
        return ['.lines -d', *part('exception', '.ecxr', 'kc 40'), *part('analyze', '!analyze -v'), *common]
    main = f'~~[0x{main_tid:x}]s' if main_tid else '~0s'
    gc = [
        'dx coreclr!SVR::gc_heap::gc_started',
        'dx coreclr!SVR::gc_heap::internal_gc_done',
        'dx coreclr!SVR::gc_heap::n_heaps',
        'dx -r2 coreclr!SVR::gc_t_join',
        'dx coreclr!SVR::gc_heap::settings',
        'dx coreclr!WKS::gc_heap::gc_started',
        'dx -r1 coreclr!WKS::gc_heap::settings',
    ]
    return ['.lines -d', *part('main thread', main, 'kc 60'), *part('gc', *gc), *common, *part('analyze', '!analyze -v -hang')]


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


def cdb_highlights(text):
    """The lines of cdb's output worth printing: the bucket, faulting symbol and module, the
    exception, the main thread's or the faulting stack's top frames, the GC's state, the busiest
    threads and the handle summary."""
    lines = text.replace('\r', '').splitlines()
    parts = cdb_parts(text)
    picks = []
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
    commands = '; '.join([*cdb_commands(hang, main_tid), 'q'])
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
    return raw, cdb_highlights(text)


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
