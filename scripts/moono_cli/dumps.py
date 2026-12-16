"""The dumps in a crash zip: a Windows minidump's own streams (system, comment, exception,
threads, modules) read as bytes, then a standard cdb pass with the release's symbols and SOS for
the managed frames; a Linux
createdump core's notes (signal, threads, mapped files) and its crashreport.json when there is
one. Nothing here runs anything from the zip: cdb reads the dump as data."""

import bisect, contextlib, glob, hashlib, json, os, re, shutil, struct, subprocess, urllib.request, zipfile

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
        head = f.read(16)
    if head[:4] == b'MDMP':
        return 'minidump'
    if head[:4] == b'\x7fELF':
        return 'elf-core'
    if len(head) == 16 and struct.unpack_from('<I', head)[0] == MH_MAGIC_64 and struct.unpack_from('<I', head, 12)[0] == MH_CORE:
        return 'macho-core'
    return None


# ---------------------------------------------------------------- macOS Mach-O cores

MH_MAGIC_64, MH_CORE = 0xFEEDFACF, 4
LC_SEGMENT_64, LC_THREAD, LC_NOTE = 0x19, 0x4, 0x31
CPU_ARM64, CPU_X86_64 = 0x0100000C, 0x01000007
ARM_THREAD_STATE64, X86_THREAD_STATE64 = 6, 4


def macho_core_info(path, frames_most=40):
    """{arch, threads: [{pc, lr, sp, frames: [module+offset or 0xADDRESS]}], images: [(load
    address, uuid, path)]} of a Mach-O core (MH_CORE: crash_core_mac.c's own, createdump's):
    each LC_THREAD's registers and a frame-pointer walk of its stack through the core's
    memory (LC_SEGMENT_64), the modules from its "all image infos" LC_NOTE (lldb's corefile
    format). The crashed thread is the first (crash_core_mac.c writes it first, as lldb selects
    the first). Read through mmap: a core can be GBs."""
    import bisect, mmap

    with open(path, 'rb') as f, mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_READ) as d:
        _, cpu, _, _, ncmds, _, _, _ = struct.unpack_from('<IiiIIIII', d, 0)
        arch = {CPU_ARM64: 'arm64', CPU_X86_64: 'x86_64'}.get(cpu & 0xFFFFFFFF, f'cpu 0x{cpu & 0xFFFFFFFF:x}')
        off, segs, states, note = 32, [], [], None
        for _ in range(min(ncmds, 1 << 20)):
            if off + 8 > len(d):
                break
            cmd, size = struct.unpack_from('<II', d, off)
            if size < 8:
                break
            if cmd == LC_SEGMENT_64:
                _, vmaddr, vmsize, fileoff, filesize = struct.unpack_from('<16sQQQQ', d, off + 8)
                if filesize:
                    segs.append((vmaddr, vmaddr + min(vmsize, filesize), fileoff))
            elif cmd == LC_THREAD:
                at = off + 8
                while at + 8 <= off + size:
                    flavor, count = struct.unpack_from('<II', d, at)
                    if flavor == ARM_THREAD_STATE64 and count >= 66:
                        r = struct.unpack_from('<33Q', d, at + 8)  # x0-x28, fp, lr, sp, pc
                        states.append({'fp': r[29], 'lr': r[30], 'sp': r[31], 'pc': r[32]})
                        break
                    if flavor == X86_THREAD_STATE64 and count >= 42:
                        r = struct.unpack_from('<21Q', d, at + 8)  # rax rbx rcx rdx rdi rsi rbp rsp r8-r15 rip
                        states.append({'fp': r[6], 'lr': 0, 'sp': r[7], 'pc': r[16]})
                        break
                    at += 8 + 4 * count
                else:
                    states.append(None)
            elif cmd == LC_NOTE:
                owner = bytes(d[off + 8 : off + 24]).rstrip(b'\0')
                if owner == b'all image infos':
                    note = struct.unpack_from('<QQ', d, off + 24)
            off += size
        segs.sort()
        starts = [s[0] for s in segs]

        def q(a):
            i = bisect.bisect_right(starts, a) - 1
            if i < 0 or a + 8 > segs[i][1]:
                return None
            return struct.unpack_from('<Q', d, segs[i][2] + a - segs[i][0])[0]

        images = []
        if note:
            o = note[0]
            _, count, entries, entry_size, _ = struct.unpack_from('<IIQII', d, o)
            for i in range(min(count, 8192)):
                at = entries + i * entry_size
                if at + 48 > len(d):
                    break
                name_at, uuid, load, segments_at, segment_count, _ = struct.unpack_from('<Q16sQQII', d, at)
                end = d.find(b'\0', name_at, name_at + 4096) if name_at < len(d) else -1
                name = bytes(d[name_at:end]).decode('utf-8', 'replace') if end > 0 else '?'
                # The image's extent: up to its last segment but __LINKEDIT (whose size the note
                # leaves out) and 8 MB past that segment's start.
                last = load
                for j in range(min(segment_count, 64)):
                    if segments_at + 32 * j + 32 > len(d):
                        break
                    seg, vmaddr, _ = struct.unpack_from('<16sQQ', d, segments_at + 32 * j)
                    if not seg.startswith(b'__LINKEDIT') and not seg.startswith(b'__PAGEZERO'):
                        last = max(last, vmaddr)
                images.append((load, uuid.hex(), name, last + (8 << 20)))
        images.sort()
        loads = [i[0] for i in images]

        def where(a):
            a &= 0x0000FFFFFFFFFFFF  # arm64e's pointer authentication bits
            i = bisect.bisect_right(loads, a) - 1
            if i < 0 or a >= images[i][3]:
                return f'0x{a:x}'
            return f'{images[i][2].rsplit("/", 1)[-1]}+0x{a - loads[i]:x}'

        threads = []
        for st in states:
            if not st:
                threads.append({'frames': []})
                continue
            frames = [where(st['pc'])]
            if st['lr']:
                frames.append(where(st['lr']))
            fp, n = st['fp'], 0
            while fp and n < frames_most:
                nfp, ret = q(fp), q(fp + 8)
                if nfp is None or ret is None:
                    break
                if ret:
                    frames.append(where(ret))
                if nfp <= fp:
                    break
                fp, n = nfp, n + 1
            # The link register's return is the first frame's when the walk starts at a frame
            # that saved it: no repeat.
            dedup = [f for i, f in enumerate(frames) if i == 0 or f != frames[i - 1]]
            threads.append({'pc': f'0x{st["pc"]:x}', 'sp': f'0x{st["sp"]:x}', 'frames': dedup})
        return {'arch': arch, 'threads': threads, 'images': [i[:3] for i in images]}


def macho_lines(info, threads_most=12, frames_most=25):
    """The lines worth printing of a Mach-O core: the crashed (first) thread's frames, then the
    other threads' top frames, frames outside every image (generated code: managed or JIT) as
    runs."""

    def frames_text(frames, most):
        out, run = [], 0
        for f in frames[:most]:
            if f.startswith('0x'):
                run += 1
                continue
            if run:
                out.append(f'{run} frame{"s" if run > 1 else ""} outside every image (managed or generated code)')
                run = 0
            out.append(f)
        if run:
            out.append(f'{run} frame{"s" if run > 1 else ""} outside every image (managed or generated code)')
        return out

    lines = [f'{info["arch"]}, {len(info["threads"])} threads, {len(info["images"])} images']
    for i, t in enumerate(info['threads'][:threads_most]):
        head = "crashed thread (the core's first)" if i == 0 else f'thread {i}'
        frames = frames_text(t['frames'], frames_most if i == 0 else 8)
        lines.append(f'{head}:')
        lines += ['  ' + f for f in frames] or ['  (no registers)']
    graphics = sorted({name.rsplit('/', 1)[-1] for _, _, name in info['images'] if re.search(r'AGX|IOGPU|Metal|GPU', name.rsplit('/', 1)[-1])})
    if graphics:
        lines.append('graphics images: ' + ', '.join(graphics[:12]))
    return lines


# ---------------------------------------------------------------- Windows minidumps


def md_string(d, rva):
    if not rva or rva + 4 > len(d):
        return None
    (n,) = struct.unpack_from('<I', d, rva)
    return d[rva + 4 : rva + 4 + n].decode('utf-16-le', 'replace')


# x64 faults Windows dispatches to user mode through KiUserExceptionDispatcher, whose frame holds
# the fault's CONTEXT at its stack pointer and the EXCEPTION_RECORD 0x4F0 bytes above it.
DISPATCHED_FAULTS = (0xC0000005, 0xC0000006, 0xC000001D, 0xC0000096, 0xC00000FD, 0xC000008C, 0xC000008E, 0xC0000094, 0x80000002)
DISPATCH_RECORD = 0x4F0
CONTEXT_AMD64 = 0x100000
ACCESS = {0: 'reading', 1: 'writing', 8: 'executing'}


def memory_ranges(d, streams):
    """The minidump's saved memory as sorted (address, offset in the file, size): its memory list
    (MemoryListStream) and its full-memory list (Memory64ListStream)."""
    ranges = []
    if 5 in streams:
        s = streams[5][1]
        (count,) = struct.unpack_from('<I', d, s)
        for i in range(count):
            start, size, at = struct.unpack_from('<QII', d, s + 4 + 16 * i)
            ranges.append((start, at, size))
    if 9 in streams:
        s = streams[9][1]
        count, at = struct.unpack_from('<QQ', d, s)
        for i in range(count):
            start, size = struct.unpack_from('<QQ', d, s + 16 + 16 * i)
            ranges.append((start, at, size))
            at += size
    return sorted(ranges)


def stack_segments(d, ranges, start, at, size, low):
    """The thread's stack from address LOW to its end (START + SIZE) as contiguous (address,
    bytes) pieces: the thread list's own copy (AT), else the memory list's ranges in it."""
    end = start + size
    if at and at + size <= len(d):
        return [(low, d[at + low - start : at + size])] if start <= low < end else []
    pieces = []
    first = max(0, bisect.bisect_right(ranges, (low, len(d) + 1, 0)) - 1)
    for r_start, r_at, r_size in ranges[first:]:
        if r_start >= end:
            break
        lo, hi = max(r_start, low), min(r_start + r_size, end)
        if lo >= hi:
            continue
        chunk = d[r_at + lo - r_start : r_at + hi - r_start]
        if pieces and pieces[-1][0] + len(pieces[-1][1]) == lo:
            pieces[-1] = (pieces[-1][0], pieces[-1][1] + chunk)
        else:
            pieces.append((lo, chunk))
    return pieces


def dispatched_faults(d, threads, modules, ranges=()):
    """The faults still being dispatched on the threads' stacks: for each thread (THREADS: the
    minidump's thread list entries as (id, stack start, stack bytes' offset, size, context
    offset, context size); RANGES: memory_ranges, for stacks the thread list holds no copy of),
    each KiUserExceptionDispatcher frame above its stack pointer, as {thread, code, address,
    module, access, target, context} (CONTEXT: the frame's address, for cdb's .cxr), the
    innermost first. A dump written while the runtime ends the process from inside its vectored
    handler (its fatal error for a fault in its own code) has the fault only there; its
    exception stream, if any, is not the fault."""
    found = []
    codes = [struct.pack('<I', c) for c in DISPATCHED_FAULTS]
    for tid, start, at, size, ctx_at, ctx_size in threads:
        rsp = struct.unpack_from('<Q', d, ctx_at + 0x98)[0] if ctx_size >= 0xA0 and ctx_at + 0xA0 <= len(d) else start
        low = rsp if start <= rsp < start + size else start
        for base_address, stack in stack_segments(d, ranges, start, at, size, low):
            hits = []
            for code in codes:
                i = stack.find(code, DISPATCH_RECORD)
                while i >= 0:
                    frame = i - DISPATCH_RECORD
                    if (base_address + frame) % 16 == 0 and i + 0x98 <= len(stack):
                        hits.append(frame)
                    i = stack.find(code, i + 4)
            for frame in sorted(hits):
                flags = struct.unpack_from('<I', stack, frame + 0x30)[0]
                ctx_rsp, rip = struct.unpack_from('<Q', stack, frame + 0x98)[0], struct.unpack_from('<Q', stack, frame + 0xF8)[0]
                code, _, nested, address, params = struct.unpack_from('<IIQQI', stack, frame + DISPATCH_RECORD)
                if not flags & CONTEXT_AMD64 or nested or address != rip or params > 15 or not base_address + frame < ctx_rsp < start + size:
                    continue
                fault = {'thread': tid, 'code': f'0x{code:08X}', 'address': f'0x{address:X}', 'context': base_address + frame}
                for base, msize, name in modules:
                    if base <= address < base + msize:
                        fault['module'] = f'{name.replace(chr(92), "/").rsplit("/", 1)[-1]}+0x{address - base:X}'
                        break
                if code in (0xC0000005, 0xC0000006) and params >= 2:
                    kind, target = struct.unpack_from('<QQ', stack, frame + DISPATCH_RECORD + 0x20)
                    fault['access'], fault['target'] = ACCESS.get(kind, f'access {kind}'), f'0x{target:X}'
                found.append(fault)
    return found


def fault_line(fault):
    """A dispatched fault (dispatched_faults) as one line of text."""
    access = f' ({fault["access"]} {fault["target"]})' if fault.get('access') else ''
    return f'{fault["code"]}{access} at {fault.get("module") or fault["address"]} on thread {fault["thread"]} (0x{fault["thread"]:x}; its context at 0x{fault["context"]:x}, KiUserExceptionDispatcher\'s frame)'


def minidump_info(path):
    """{arch, cpus, windows_build, cpu_vendor, cpu_family, cpu_model, comment, exception_code,
    exception_address, exception_module, exception_thread, threads, modules} from the minidump's
    streams; with `dispatched` (dispatched_faults) when the dump's exception stream is missing or
    is no fault with its context (a breakpoint, or no context)."""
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
    threads = []
    if 3 in streams:
        s = streams[3][1]
        out['threads'] = count = struct.unpack_from('<I', d, s)[0]
        for i in range(min(count, 65536)):
            if s + 4 + 48 * (i + 1) > len(d):
                break
            tid, _, _, _, _, start, size, at, ctx_size, ctx_at = struct.unpack_from('<IIIIQQIIII', d, s + 4 + 48 * i)
            threads.append((tid, start, at, size, ctx_at, ctx_size))
    sound = False
    if 6 in streams:
        s = streams[6][1]
        tid, _, code, _, _, addr = struct.unpack_from('<IIIIQQ', d, s)
        ctx_size = struct.unpack_from('<I', d, s + 160)[0]
        sound = code != 0x80000003 and ctx_size > 0
        out.update(exception_thread=tid, exception_code=f'0x{code:08X}', exception_address=f'0x{addr:X}')
        for base, size, name in modules:
            if base <= addr < base + size:
                out['exception_module'] = f'{name.replace(chr(92), "/").rsplit("/", 1)[-1]}+0x{addr - base:X}'
                break
    if not sound and out.get('arch', 'x64') == 'x64' and not (out.get('comment') or '').startswith('hang'):
        dispatched = dispatched_faults(d, threads, modules, memory_ranges(d, streams))
        if dispatched:
            out['dispatched'] = dispatched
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


FAULT_FRAME = re.compile(r'\[FaultingExceptionFrame: ([0-9A-Fa-f]+)\]')
CLR_FRAME_IP = re.compile(r'^\s*[0-9A-Fa-f]{8,16} ([0-9A-Fa-f]{8,16}) (.+?)\s*$')
# The fault's CONTEXT inside the runtime's FaultingExceptionFrame (after its vtable, next frame
# and return address fields).
FAULT_CONTEXT = 0x20
NATIVE_FRAME = re.compile(r'^[\w.$#-]+!\S')
EXCEPTION_CODES = {'System.AccessViolationException': 'c0000005'}


def saved_fault(parts):
    """{thread, frame, below} when the dump's exception holds no context for the fault but the
    faulting thread's managed stack holds the runtime's FaultingExceptionFrame: a dump written
    from the runtime's fatal-error path (the 'Fatal error' an access violation in managed code
    ends in), whose exception is that path's breakpoint, not the fault; else None. BELOW: the
    (IP, !clrstack line) of the frames under the fault, top first."""
    if not any("doesn't have an exception context" in ln for ln in parts.get('exception', [])):
        return None
    thread = frame = None
    below = []
    for line in parts.get('managed stack', []):
        m = re.search(r'OS Thread Id: 0x([0-9A-Fa-f]+)', line)
        if m:
            thread = int(m.group(1), 16)
        elif frame is None:
            m = FAULT_FRAME.search(line)
            frame = int(m.group(1), 16) if m else None
        else:
            m = CLR_FRAME_IP.match(line)
            if m:
                below.append((m.group(1).lower(), line))
    if thread is None or frame is None:
        return None
    return {'thread': thread, 'frame': frame, 'context': frame + FAULT_CONTEXT, 'below': below}


def dispatched_fault(info):
    """The fault for a second pass from minidump_info's `dispatched` faults (the first one: the
    innermost on the first thread that has one), as saved_fault gives one; None without."""
    found = (info or {}).get('dispatched')
    if not found:
        return None
    f = found[0]
    return {'thread': f['thread'], 'context': f['context'], 'below': [], 'code': f['code'][2:].lower(), 'dispatched': f}


def unnamed_ips(fault):
    """The IPs of the frames under the fault SOS names no method of (their module lacks its
    metadata in the dump), for !ip2md's tokens; the first 15."""
    return [ip for ip, line in fault['below'] if '<unknown method>' in line][:15]


def fault_commands(fault, sos=None, dac=None):
    """cdb's commands for a saved fault: the faulting thread, the fault's context from its
    FaultingExceptionFrame and the stack from it; with SOS, the method tokens of the unnamed
    managed frames under it."""
    commands = ['.lines -d', f'~~[0x{fault["thread"]:x}]s', '.echo ==== fault context', f'.cxr 0x{fault["context"]:x}', 'kc 40']
    ips = unnamed_ips(fault)
    if sos and ips:
        commands += [f'.cordll -ve -u -lp {dac}'] if dac else []
        commands.append(f'.load {sos}')
        for ip in ips:
            commands += [f'.echo ==== method {ip}', f'!{SOS_NAME}.ip2md 0x{ip}']
    return commands


def fault_highlights(parts, fault, fault_text, name_method=None):
    """The lines for a saved fault: the managed summary, the bucket from the fault's context
    (the dump's own, the fatal-error path's breakpoint, after it), the faulting instruction, the
    stack from the fault's context and the managed frames under it. NAME_METHOD(module, token)
    names a frame SOS left unnamed (None: left as it is)."""
    fparts = cdb_parts(fault_text)
    context = fparts.get('fault context', [])
    if not any(ln.startswith('rip=') for ln in context):
        return None
    tokens = {}
    for name, lines in fparts.items():
        m = re.match(r'method ([0-9a-f]+)$', name)
        token = next((re.search(r'mdToken:\s+([0-9A-Fa-f]+)', ln) for ln in lines if 'mdToken:' in ln), None)
        if m and token:
            tokens[m.group(1)] = int(token.group(1), 16)
    below = []
    for ip, line in fault['below']:
        frames = clrstack_frames([line])
        if not frames:
            continue
        site = frames[0]
        module = site.split('!', 1)[0] if '!<unknown method>' in site else None
        if module and ip in tokens:
            named = name_method(module, tokens[ip]) if name_method else None
            site = f'{module}!{named or "<unknown method>"} (token 0x{tokens[ip]:08x})'
        if not below or below[-1] != site:
            below.append(site)
    native = [ln.strip() for ln in context if NATIVE_FRAME.match(ln.strip()) and not ln.strip().endswith(':')]
    instruction = next((m.group(1) for m in (re.match(r'^[0-9a-f]{8}`[0-9a-f]{8} [0-9a-f]+\s+(.+)$', ln.strip()) for ln in context) if m), None)
    tid = f'{fault["thread"]:x}'
    exception = next(
        (m.group(1) for m in (re.match(rf'^\s*\S+\s+\d+\s+{tid}\s.*\s(System\.[\w.]+Exception)\b', ln) for ln in parts.get('managed threads', [])) if m),
        None,
    )
    code = fault.get('code') or EXCEPTION_CODES.get(exception, (exception or 'unknown').rsplit('.', 1)[-1])
    top = native[0] if native else 'unknown!unknown'
    module, symbol = top.split('!', 1)
    if symbol == 'Unknown' and below and below[0].startswith(module + '!') and '<unknown method>' not in below[0]:
        symbol = below[0].split('!', 1)[1].split(' (token', 1)[0]
    own = next((re.sub(r'\s+', ' ', ln.split(':', 1)[1].strip()) for ln in parts.get('analyze', []) if ln.startswith('FAILURE_BUCKET_ID:')), None)
    picks = []
    if below:
        picks.append("faulting thread's managed stack: " + ' <- '.join(method_name(f).split(' (token', 1)[0] for f in below[:4]))
    if fault.get('dispatched'):
        picks.append(f'fault: {fault_line(fault["dispatched"])}; the dump has no exception of its own for it')
    else:
        picks.append(
            f'fault: {exception or "an exception"} on thread {tid}, its context read from the runtime\'s FaultingExceptionFrame'
            f' (.cxr 0x{fault["context"]:x}); the dump\'s own exception is the fatal-error path\'s breakpoint'
        )
    picks.append(f'FAILURE_BUCKET_ID: {code}_{module}!{re.sub(r"\(.*$", "", symbol)}' + (f' (the dump\'s own: {own})' if own else ''))
    if instruction:
        picks.append(f'faulting instruction: {re.sub(r"\s+", " ", instruction)}')
    if native:
        picks.append(f'fault (top 15 of {len(native)} frames):')
        picks += ['  ' + f[:200] for f in native[:15]]
    if below:
        picks.append(f'managed stack from the fault (top 15 of {len(below)} frames):')
        picks += ['  ' + f[:200] for f in below[:15]]
    return picks


def cdb_highlights(text, hang=None, fault_text=None, name_method=None, fault=None):
    """The lines of cdb's output worth printing: the managed stack's summary, the bucket,
    faulting symbol and module, the exception, the main thread's or the faulting stack's top
    frames (native, then managed), the GC's state, the busiest threads and the handle summary.
    FAULT_TEXT: the output of fault_commands for a saved fault, whose lines then take the
    place of the fatal-error path's (fault_highlights); FAULT: that pass's fault (else the saved
    fault the output names)."""
    lines = text.replace('\r', '').splitlines()
    parts = cdb_parts(text)
    if hang is None:
        hang = 'main thread' in parts
    if fault is None:
        fault = saved_fault(parts) if fault_text and not hang else None
    elif not fault_text or hang:
        fault = None
    fault_picks = fault_highlights(parts, fault, fault_text, name_method) if fault else None
    if fault_picks:
        # The fault's stacks in place of the fatal-error path's.
        picks, managed = fault_picks, []
    else:
        managed = managed_lines(parts, hang)
        picks = managed[:1]
        for key in ('FAILURE_BUCKET_ID', 'SYMBOL_NAME', 'MODULE_NAME', 'EXCEPTION_CODE_STR', 'FAULTING_THREAD'):
            for line in lines:
                if line.startswith(key + ':'):
                    picks.append(re.sub(r'\s+', ' ', line.strip()))
                    break
    for name in ('main thread',) if fault_picks else ('main thread', 'exception'):
        frames = [ln.strip() for ln in parts.get(name, []) if re.match(r'^[\w.$#-]+!\S', ln.strip()) and not ln.strip().endswith(':')]
        if frames:
            picks.append(f'{name} (top 15 of {len(frames)} frames):')
            picks += ['  ' + f[:200] for f in frames[:15]]
    if not fault_picks and ('main thread' not in parts and 'exception' not in parts or not any(p.endswith('frames):') for p in picks)):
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


def module_stamp(dump, name):
    """The time stamp of module NAME (its file name) in minidump DUMP's module list, or None."""
    with open(dump, 'rb') as f:
        d = f.read()
    count, rva = struct.unpack_from('<II', d, 8)
    for i in range(count):
        kind, _, at = struct.unpack_from('<III', d, rva + 12 * i)
        if kind != 4:
            continue
        for j in range(struct.unpack_from('<I', d, at)[0]):
            m = at + 4 + 108 * j
            name_at = struct.unpack_from('<I', d, m + 20)[0]
            text = d[name_at + 4 : name_at + 4 + struct.unpack_from('<I', d, name_at)[0]].decode('utf-16-le', 'replace')
            if text.rsplit('\\', 1)[-1].lower() == name:
                return struct.unpack_from('<I', d, m + 16)[0]
    return None


def installed_runtime(stamp):
    """The folder of the installed .NET runtime (Windows' Program Files) whose coreclr.dll has
    time stamp STAMP, or None."""
    for folder in sorted(glob.glob('/mnt/c/Program Files/dotnet/shared/Microsoft.NETCore.App/*')):
        try:
            with open(os.path.join(folder, 'coreclr.dll'), 'rb') as f:
                head = f.read(4096)
        except OSError:
            continue
        nt = struct.unpack_from('<I', head, 0x3C)[0]
        if stamp is not None and nt + 12 <= len(head) and struct.unpack_from('<I', head, nt + 8)[0] == stamp:
            return folder
    return None


def windows_pass(dump, version, out_dir, hang=False, main_tid=None, key='crash', name_method=None, symbols=None):
    """Runs cdb on DUMP with the release's symbols (SYMBOLS: a local player folder in their
    place, a build of our own); for a dump whose fault the runtime saved in a
    FaultingExceptionFrame (saved_fault), or that has no exception for a fault still on a thread's
    stack (dispatched_fault), a second pass on the fault's context. Returns (raw
    output path, highlights) or raises Failure with why it was skipped. NAME_METHOD(module,
    token): see fault_highlights."""
    cdb = cdb_path()
    if not cdb:
        raise Failure('cdb (cdbX64.exe, the WinDbg package) is not installed')
    temp = wsl_windows_temp()
    if not temp:
        raise Failure('no Windows %TEMP% (not on WSL)')
    if symbols:
        # A local build's folder, staged afresh (it changes from build to build).
        version = 'local-' + hashlib.sha1(os.path.abspath(symbols).encode()).hexdigest()[:12]
        stage = os.path.join(temp, 'moono', 'symbols', version)
        shutil.rmtree(stage, ignore_errors=True)
        shutil.copytree(symbols, stage, ignore=shutil.ignore_patterns('*.dmp', 'packages', 'engine', 'translations', 'FacadeGen'))
        if not os.path.exists(os.path.join(stage, 'mscordaccore.dll')):
            # A framework-dependent build: the installed runtime the dump's coreclr.dll is.
            runtime = installed_runtime(module_stamp(dump, 'coreclr.dll'))
            for f in glob.glob(os.path.join(runtime, 'coreclr.dll')) + glob.glob(os.path.join(runtime, 'mscordaccore*.dll')) if runtime else []:
                shutil.copy(f, stage)
    else:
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

    def run_cdb(commands):
        try:
            done = subprocess.run(
                [cdb, '-z', wpath(staged), '-y', sympath, '-i', wstage, '-c', '; '.join([*commands, 'q'])], capture_output=True, timeout=1200, cwd='/mnt/c'
            )
        except subprocess.TimeoutExpired:
            raise Failure('cdb took over 20 minutes')
        return (done.stdout + done.stderr).decode('utf-8', 'replace').replace('\r', '')

    say(f'cdb: {os.path.basename(dump)} ({"hang" if hang else "crash"}; symbols v{version}); this can take minutes the first time')
    text = run_cdb(cdb_commands(hang, main_tid, sos, wstage))
    fault = None if hang else saved_fault(cdb_parts(text))
    fault_text = None
    if fault:
        say(f'cdb: the dump holds the fatal-error path\'s breakpoint; reading the fault from its FaultingExceptionFrame on thread {fault["thread"]:x}')
    elif not hang:
        fault = dispatched_fault(minidump_info(dump))
        if fault:
            say(f'cdb: the dump has no exception for the fault; reading it from KiUserExceptionDispatcher\'s frame on thread {fault["thread"]:x}')
    if fault:
        fault_text = run_cdb(fault_commands(fault, sos, wstage))
    raw = os.path.join(out_dir, f'cdb-{os.path.splitext(os.path.basename(dump))[0]}.txt')
    with open(raw, 'w', encoding='utf-8') as f:
        f.write(text)
        if fault_text:
            f.write('\n\n######## the fault pass\n' + fault_text)
    with contextlib.suppress(OSError):
        os.remove(staged)
    return raw, cdb_highlights(text, hang, fault_text, name_method, fault)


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
