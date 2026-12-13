"""A Player.log read for triage: the build and machine, the renderer, sandbox and GC, the mods,
language, session length and colony loads, the memory trend, the last lines before the end, and
the crash record (the watcher's `[engine] native crash` lines, else the last exception)."""

import re

from . import memory

UNITY_TIME = re.compile(r'^\[(\d\d):(\d\d):(\d\d)(?:\.(\d+))?\] ')
# Lines that say nothing about how a session ended: the start-up's long lists of tweaks, patches
# and mod checks, Unity's system info block, stack frames.
NOISE = re.compile(
    r'^\[engine\] (?:game tweak |patch dependents|option |mod (?:nested types|missing types|stack frames|dictionaries|stack probes|conversions'
    r'|enum|generic|field|method|static)|memory(?: counts)?:)'
    r'|^\s{4}\w+=|^SYSTEM INFO:|^\s*$|^\s+at |^\s*---'
)
# The watcher's record: `native crash:`, `native crash stack:`, `native crash dump:`; never the
# start-up's `native crashes: ...` line.
CRASH_LINE = re.compile(r'^\[engine\] (?:test )?native crash(?!es)')
EXCEPTION = re.compile(r'(?:^|\] )(?:[\w.]+\.)?[\w]+Exception(?::|$)|Unhandled exception')
MOD_CONTENT = re.compile(r'Loading mod content \w+ \[(.+):(\d{6,})\]')
MOD_LOADED = re.compile(r'\[INFO\] (.+): Successfully loaded from path')


def first(lines, pattern, group=1):
    rx = re.compile(pattern)
    for line in lines:
        m = rx.search(line)
        if m:
            return m.group(group)
    return None


def system_info(lines):
    """{key: value} of Unity's SYSTEM INFO block (OSname, CPUtype, CPUmodel, SystemMemoryMegs,
    GPUname, GPUgraphicsDeviceVersion, System Language, ...)."""
    info = {}
    for i, line in enumerate(lines):
        if line.startswith('SYSTEM INFO:'):
            for later in lines[i + 1 : i + 60]:
                m = re.match(r'^\s{2,}([\w ]+?)=(.*)$', later)
                if not m:
                    break
                info[m.group(1).strip()] = m.group(2).strip()
            break
    return info


def session_seconds(lines):
    """Seconds from the first to the last Unity timestamp (a day added at each wrap past
    midnight), or None."""
    total, prev, start = 0.0, None, None
    for line in lines:
        m = UNITY_TIME.match(line)
        if not m:
            continue
        t = int(m.group(1)) * 3600 + int(m.group(2)) * 60 + int(m.group(3)) + float('0.' + (m.group(4) or '0'))
        if prev is None:
            start = prev = t
            continue
        if t < prev - 60:
            total += 86400
        prev = t
    if start is None:
        return None
    return prev + total - start


def cpu_vendor(name):
    n = (name or '').lower()
    for key, vendor in (('amd', 'AMD'), ('ryzen', 'AMD'), ('intel', 'Intel'), ('apple', 'Apple'), ('snapdragon', 'Qualcomm')):
        if key in n:
            return vendor
    return None


def crash_record(lines):
    """The crash record: the watcher's `[engine] native crash` lines; when there are none, the
    last exception and its stack frames."""
    record = [line for line in lines if CRASH_LINE.match(line)]
    if record:
        return record
    for i in range(len(lines) - 1, -1, -1):
        if EXCEPTION.search(lines[i]) and not lines[i].lstrip().startswith('at '):
            j = i + 1
            while j < len(lines) and j < i + 40 and (lines[j].startswith((' ', '\t')) or lines[j].startswith('---')):
                j += 1
            return lines[i:j]
    return []


def last_lines(lines, n=20):
    """The last N lines before the crash record that are not start-up noise or frames."""
    end = len(lines)
    for i, line in enumerate(lines):
        if CRASH_LINE.match(line):
            end = i
            break
    picked = [line for line in lines[:end] if not NOISE.search(line)]
    return picked[-n:]


def mods(lines):
    """{'count': N, 'loaded': [titles], 'workshop': [(id, title)]}."""
    workshop = {}
    for line in lines:
        m = MOD_CONTENT.search(line)
        if m:
            workshop.setdefault(m.group(2), m.group(1))
    loaded = list(dict.fromkeys(m.group(1).strip() for line in lines for m in [MOD_LOADED.search(line)] if m))
    return {'count': max(len(loaded), len(workshop)), 'loaded': loaded, 'workshop': sorted(workshop.items(), key=lambda kv: kv[1].lower())}


def gpu(lines, info):
    """(name, driver) from the engine's device lines, else Unity's system info."""
    m = None
    for line in lines:
        m = re.search(r'\[engine\] d3d11: gpu option \S+: the device is made on (.+?) \(vendor [^)]*?driver ([\d.]+)\)', line)
        if m:
            return m.group(1), m.group(2)
    gl = first(lines, r'\[engine\] OpenGL: ([^/]+?) / ([^/]+?) /', 0)
    if gl:
        m = re.search(r'\[engine\] OpenGL: ([^/]+?) / ([^/]+?) /', gl)
        return m.group(2).replace('/PCIe/SSE2', '').strip(), m.group(1).strip()
    vk = first(lines, r'\[engine\] vulkan: device (.+ \((?:discrete|integrated|virtual|software|cpu|other)[^)]*\))')
    if vk:
        name, _, kind = vk.rpartition(' (')
        return (f'{name} (Vulkan, {kind.split(",")[0]})' if 'software' in kind or 'cpu' in kind else name), None
    if info.get('GPUname'):
        return info['GPUname'], info.get('GPUgraphicsDeviceVersion')
    return None, None


def summarize(text):
    """The summary of a Player.log's TEXT, as a dict."""
    lines = text.splitlines()
    info = system_info(lines)
    s = {}
    s['version'] = (
        first(lines, r'\[engine\] install: game build \d+: playing version (\S+)')
        or first(lines, r'\[engine\] update check: .*this build is v([\d.]+)\)')
        or first(lines, r'\[engine\] update check: v([\d.]+) is the newest')
    )
    s['commit'] = first(lines, r'\[engine\] Moono starting: commit=([0-9a-f]+)')
    s['dotnet'] = first(lines, r'\[engine\] Moono starting:.* \.NET=(\S+)')
    s['game_build'] = first(lines, r'\] Build: (U\d+-\d+-\w+)') or first(lines, r'\[engine\] install: game build (\d+)')
    s['game_build_number'] = first(lines, r'\[engine\] install: game build (\d+)') or first(lines, r'\] Build: U\d+-(\d+)-')
    s['platform'] = info.get('Platform')
    s['os'] = info.get('OSname')
    s['cpu'] = info.get('CPUtype')
    s['cpu_vendor'] = cpu_vendor(info.get('CPUtype'))
    s['cpu_count'] = info.get('CPUcount') or first(lines, r'\[engine\] processors: (\d+) logical')
    s['machine'] = info.get('CPUmodel')
    s['ram_mb'] = int(info['SystemMemoryMegs']) if (info.get('SystemMemoryMegs') or '').isdigit() else None
    # HardwareFacts' start-up line: the memory sticks (type, speed, voltage, XMP/EXPO, mixed sticks).
    s['ram_sticks'] = first(lines, r'\[engine\] ram: (.*)')
    s['gpu'], s['gpu_driver'] = gpu(lines, info)
    renderer = first(lines, r'\[engine\] renderer: (.*)')
    if renderer:
        m = re.match(r'([\w ]+?)(?: \((.*)\))?(?:; (.*))?$', renderer)
        s['renderer'] = m.group(1) if m else renderer
        s['renderer_why'] = (m.group(2) or m.group(3)) if m else None
    else:
        s['renderer'] = s['renderer_why'] = None
    s['sandbox'] = first(lines, r'\[engine\] sandbox: (.*)')
    s['gc'] = first(lines, r'\[engine\] gc: (.*)')
    s['language'] = first(lines, r'\[engine\] start messages: (.*)') or info.get('System Language')
    s['mods'] = mods(lines)
    seconds = session_seconds(lines)
    s['session_seconds'] = seconds
    pairs = memory.memory_lines(lines)
    loads = [c.get('loads', 0) for _, c in pairs if c] + [m.get('load', 0) for m, _ in pairs]
    loads.append(sum(1 for line in lines if "[engine] loading animation: the load's phases" in line))
    s['colony_loads'] = max(loads) if loads else 0
    s['memory'] = memory.trend(pairs)
    s['last_lines'] = last_lines(lines)
    s['crash_record'] = crash_record(lines)
    s['dump_named'] = first(lines, r'\[engine\] native crash dump: (.*?) \(\d')
    return s


def duration(seconds):
    if seconds is None:
        return '?'
    seconds = int(seconds)
    if seconds < 120:
        return f'{seconds} s'
    if seconds < 7200:
        return f'{seconds // 60} min'
    return f'{seconds // 3600} h {seconds % 3600 // 60} min'
