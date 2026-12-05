"""The memory line (`[engine] memory:` and `[engine] memory counts:`, src/OniMoono.UnityEngine/
Engine/MemoryLine.cs) read back, and the memory samples a compare run takes (e2e.py's
E2E_SAMPLE_MEMORY on Linux, scripts/e2e-windows/sampler.ps1 on Windows), summed up."""

import json, re

UNITS = {'KB': 1e3, 'MB': 1e6, 'GB': 1e9, 'TB': 1e12, 'MiB': 1 << 20, 'GiB': 1 << 30, 'KiB': 1 << 10}
SIZE = r'(-?[\d,.]+) (KB|MB|GB|TB|KiB|MiB|GiB)'


def size(text):
    """Bytes of '6.8 GB' or '1,234 MB' (the line's units, powers of 1,000); None for '?'."""
    m = re.fullmatch(SIZE, text.strip())
    if not m:
        return None
    return int(float(m.group(1).replace(',', '')) * UNITS[m.group(2)])


def number(text):
    return int(text.replace(',', ''))


def parse_memory_line(line):
    """{field: value} of one `memory:` line: cycle, up_minutes, load, private, working_set,
    system_committed, commit_limit, ram_free, paged_pool, nonpaged_pool, managed, managed_committed,
    fragmented, texels, native_arrays, fmod, other_native, gpu (bytes; minutes for up); None when
    LINE is not one."""
    i = line.find('[engine] memory: ')
    if i < 0:
        return None
    text = line[i + len('[engine] memory: ') :]
    out = {}
    patterns = {
        'cycle': r'\bcycle ([\d,]+)',
        'game_seconds': r'game time ([\d,]+) s',
        'up': r'\bup ([\d.,]+ (?:min|h))',
        'load': r'since load (\d+)',
        'private': r'process private ' + SIZE,
        'working_set': r'working set ' + SIZE,
        'system_committed': r'system committed ' + SIZE,
        'commit_limit': r'system committed [\d,.]+ \w+ of ' + SIZE,
        'ram_free': r'RAM ' + SIZE + ' free',
        'paged_pool': r'kernel pool ' + SIZE + ' paged',
        'nonpaged_pool': r'paged / ' + SIZE + ' nonpaged',
        'managed': r'managed heap ' + SIZE,
        'managed_committed': r'managed heap [\d,.]+ \w+ \(committed ' + SIZE,
        'fragmented': r'fragmented ' + SIZE,
        'texels': r'texels ' + SIZE,
        'native_arrays': r'native arrays ' + SIZE,
        'fmod': r'FMOD ' + SIZE,
        'other_native': r'other native \([^)]*\) ' + SIZE,
        'gpu': r'GPU asked for ' + SIZE,
    }
    for key, pattern in patterns.items():
        m = re.search(pattern, text)
        if not m:
            continue
        if key in ('cycle', 'game_seconds', 'load'):
            out[key] = number(m.group(1))
        elif key == 'up':
            value, unit = m.group(1).split()
            out['up_minutes'] = float(value.replace(',', '')) * (60 if unit == 'h' else 1)
        else:
            out[key] = size(m.group(1) + ' ' + m.group(2))
    return out


def parse_counts_line(line):
    """{field: value} of one `memory counts:` line: gen0/gen1/gen2 collections, handles (or the
    fd table), threads, engine_objects, game_objects, loads, and the game's named counts
    (duplicants, pickupables, ...); None when LINE is not one."""
    i = line.find('[engine] memory counts: ')
    if i < 0:
        return None
    text = line[i + len('[engine] memory counts: ') :]
    out = {}
    m = re.search(r'collections ([\d,]+)/([\d,]+)/([\d,]+)', text)
    if m:
        out['gen0'], out['gen1'], out['gen2'] = (number(g) for g in m.groups())
    for key, pattern in (
        ('handles', r'(?:handles|fd table) ([\d,]+)'),
        ('gdi', r'GDI objects ([\d,]+)'),
        ('user', r'USER objects ([\d,]+)'),
        ('threads', r'threads ([\d,]+)'),
        ('engine_objects', r'engine objects ([\d,]+)'),
        ('game_objects', r'game objects ([\d,]+)'),
        ('loads', r'colony loads (\d+)'),
    ):
        m = re.search(pattern, text)
        if m:
            out[key] = number(m.group(1))
    # The game's counts after the loads: "duplicants 14, other brains 151, ..." up to the next ';'.
    m = re.search(r'colony loads \d+; ([^;]*)', text)
    if m:
        for pm in re.finditer(r'(?:^|, )([a-z][a-z ]*?) (\d{1,3}(?:,\d{3})+|\d+)(?=, |$)', m.group(1).strip()):
            out[pm.group(1).replace(' ', '_')] = number(pm.group(2))
    return out


def memory_lines(lines):
    """[(memory, counts or None)] for each memory line of LINES, its counts line paired when it
    follows within two lines."""
    found = []
    for i, line in enumerate(lines):
        m = parse_memory_line(line)
        if m is None:
            continue
        counts = None
        for later in lines[i + 1 : i + 3]:
            counts = parse_counts_line(later)
            if counts is not None:
                break
        found.append((m, counts))
    return found


TREND_FIELDS = ('private', 'working_set', 'managed', 'managed_committed', 'other_native', 'system_committed', 'commit_limit')


def trend(pairs):
    """{field: {first, peak, last}} over the memory lines' PAIRS, plus count, the span in minutes
    and the counts line's first and last values."""
    if not pairs:
        return None
    out = {'count': len(pairs)}
    for field in TREND_FIELDS:
        values = [m[field] for m, _ in pairs if m.get(field) is not None]
        if values:
            out[field] = {'first': values[0], 'peak': max(values), 'last': values[-1]}
    ups = [m['up_minutes'] for m, _ in pairs if 'up_minutes' in m]
    if ups:
        out['up_minutes'] = {'first': ups[0], 'last': ups[-1]}
    counts = [c for _, c in pairs if c]
    if counts:
        out['counts'] = {'first': counts[0], 'last': counts[-1]}
    return out


def fmt(n):
    """N bytes as the memory line writes them (KB, MB, GB with one decimal: powers of 1,000)."""
    if n is None:
        return '?'
    a = abs(n)
    if a < 1e6:
        return f'{n / 1e3:,.0f} KB'
    if a < 1e9:
        return f'{n / 1e6:,.0f} MB'
    return f'{n / 1e9:,.1f} GB'


def trend_text(t):
    """The trend as lines of text."""
    if not t:
        return ['no memory lines (the line starts a minute after a colony loads)']
    span = ''
    if 'up_minutes' in t:
        span = f' over up {t["up_minutes"]["first"]:.0f} to {t["up_minutes"]["last"]:.0f} min'
    lines = [f'{t["count"]} memory lines{span}; first / peak / last:']
    names = {
        'private': 'process private',
        'working_set': 'working set',
        'managed': 'managed heap',
        'managed_committed': 'managed committed',
        'other_native': 'other native',
        'system_committed': 'system commit',
        'commit_limit': 'commit limit',
    }
    for field, name in names.items():
        if field in t:
            v = t[field]
            lines.append(f'  {name:18} {fmt(v["first"]):>9} / {fmt(v["peak"]):>9} / {fmt(v["last"]):>9}')
    if 'system_committed' in t and 'commit_limit' in t and t['commit_limit']['last']:
        lines.append(f'  system commit at the end: {100 * t["system_committed"]["last"] / t["commit_limit"]["last"]:.0f}% of its limit')
    c = t.get('counts')
    if c:
        keys = [k for k in ('engine_objects', 'game_objects', 'handles', 'threads', 'pickupables', 'duplicants') if k in c['last']]
        lines.append('  counts first -> last: ' + ', '.join(f'{k.replace("_", " ")} {c["first"].get(k, "?"):,} -> {c["last"][k]:,}' for k in keys))
    return lines


# ---------------------------------------------------------------- samples


def read_samples(path):
    """The samples of one player: JSON lines (utf-8, with or without a BOM)."""
    rows = []
    with open(path, encoding='utf-8-sig') as f:
        for line in f:
            line = line.strip()
            if line:
                try:
                    rows.append(json.loads(line))
                except ValueError:
                    pass
    return rows


def slope(xs, ys):
    """The least-squares slope of YS over XS (nan with under 3 points)."""
    n = len(xs)
    if n < 3:
        return float('nan')
    mx, my = sum(xs) / n, sum(ys) / n
    sxx = sum((x - mx) ** 2 for x in xs)
    return sum((x - mx) * (y - my) for x, y in zip(xs, ys)) / sxx if sxx else float('nan')


def sample_rows(rows):
    """[(seconds since the game started, private, working set, handles)] of the samples that saw
    the game: e2e.py's Linux rows ({up, private, ws, handles}) and sampler.ps1's ({game: {...}})."""
    out = []
    for r in rows:
        g = r.get('game', r) if isinstance(r, dict) else None
        if not isinstance(g, dict) or 'private' not in g:
            continue
        out.append((g.get('up', 0), g.get('private'), g.get('ws'), g.get('handles')))
    return out


def sample_summary(rows):
    """{samples, private: {first, peak, last, steady}, ws: {...}, handles: {...}, rate_mb_min}:
    steady is the median over the last two thirds (after the load); rate_mb_min the private
    bytes' slope over that part, in MB a minute."""
    data = sample_rows(rows)
    if not data:
        return None
    out = {'samples': len(data), 'seconds': data[-1][0]}
    tail = [d for d in data if d[0] >= data[-1][0] / 3] or data
    for i, key in ((1, 'private'), (2, 'ws'), (3, 'handles')):
        values = [d[i] for d in data if d[i] is not None]
        if not values:
            continue
        steady = sorted(d[i] for d in tail if d[i] is not None)
        out[key] = {'first': values[0], 'peak': max(values), 'last': values[-1], 'steady': steady[len(steady) // 2] if steady else None}
    rate = slope([d[0] / 60 for d in tail], [d[1] for d in tail])
    out['rate_mb_min'] = None if rate != rate else rate / 1e6
    return out
