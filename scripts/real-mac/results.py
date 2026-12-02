#!/usr/bin/env python3
"""Reads the rented Mac's results (scripts/real-mac/real-mac.sh, docs/research/macos-metal.md §19):
the parsers the Mac-side runs (mac-runs.py) use as they go, and a summary of a part's folder
once it is back on this machine.

    results.py summary DIR       DIR/summary.md and DIR/summary.json from a part's folder
                                 (out/real-mac-results/DATE/PART), printed too

What each parser reads:
- PerfProbe's log lines (`PERF loading`, `PERF colony`, `PERF f... fps ...`) with the wall time
  mac-runs.py stamped on each as it was written, and its frametimes.csv (each 600-frame
  window's frame times): a launch's frame rate (the mean of its kept windows), the median and
  p99 frame and the 1% low (1,000 / p99), as docs/PERFORMANCE.md takes them;
- start-up times (seconds to the main menu of second and later launches);
- powermetrics' plist samples (`-f plist`, NUL-separated): each cluster's active share and
  frequency, and the game's task rows (CPU time and whatever QoS fields this macOS gives);
- the Metal device's frame counts lines: pass traffic (attachments loaded and stored);
- the crash watcher's dump line and createdump's time (ONI_MOONO_CRASH_DEBUG).

No game data is read or written: logs are read for these lines only. Not part of the product."""

import json
import os
import plistlib
import re
import statistics
import sys

# ---------------------------------------------------------------- PerfProbe

STAMPED = re.compile(r'^(\d+(?:\.\d+)?) (.*)$')
WINDOW = re.compile(r'PERF f(\d+) fps (-?[\d.]+) cycle (-?\d+) time (-?[\d.]+) paused (\w+)')


def stamped_lines(path):
    """[(seconds since the launch, text)] of a stamped log (mac-runs.py's `log-times.txt`)."""
    found = []
    try:
        with open(path, encoding='utf-8', errors='replace') as f:
            for line in f:
                m = STAMPED.match(line.rstrip('\n'))
                if m:
                    found.append((float(m.group(1)), m.group(2)))
    except OSError:
        pass
    return found


def frame_times(path):
    """PerfProbe's frametimes.csv: {a window's last frame: its frame times in ms}."""
    times = {}
    try:
        with open(path, encoding='utf-8') as f:
            for line in f:
                parts = line.split()
                if len(parts) > 1:
                    try:
                        times[int(parts[0])] = [float(x) for x in parts[1:]]
                    except ValueError:
                        continue
    except OSError:
        pass
    return times


def percentile(ordered, q):
    """The value q of the way through a sorted list (0.99: the frame 1% of frames are slower than)."""
    return ordered[min(len(ordered) - 1, int(len(ordered) * q))]


def perf_launch(lines, times=None, skip=3):
    """A perf launch from its stamped lines: load time (PERF loading to PERF colony), and over the
    windows after the first SKIP (warm-up): the mean frame rate, the median and p99 frame, the 1%
    low, and how many kept windows ran paused (a dialog the probe did not close)."""
    loading = colony = None
    windows = []
    for at, text in lines:
        if loading is None and 'PERF loading ' in text:
            loading = at
        elif colony is None and 'PERF colony ' in text:
            colony = at
        elif m := WINDOW.search(text):
            windows.append({'frame': int(m.group(1)), 'fps': float(m.group(2)), 'cycle': int(m.group(3)), 'paused': m.group(5) == 'True', 'at': at})
    kept = windows[skip:]
    out = {
        'load_s': round(colony - loading, 1) if loading is not None and colony is not None else None,
        'to_colony_s': round(colony, 1) if colony is not None else None,
        'windows': len(windows),
        'kept': len(kept),
        'paused_windows': sum(1 for w in kept if w['paused']),
    }
    if kept:
        out['fps'] = round(statistics.fmean(w['fps'] for w in kept), 2)
        out['fps_min'] = round(min(w['fps'] for w in kept), 2)
        out['fps_max'] = round(max(w['fps'] for w in kept), 2)
        out['cycles'] = kept[-1]['cycle'] - kept[0]['cycle']
    frames = sorted(t for w in kept for t in (times or {}).get(w['frame'], ()))
    if frames:
        p99 = percentile(frames, 0.99)
        out.update(frames=len(frames), p50_ms=round(percentile(frames, 0.5), 2), p99_ms=round(p99, 2), low_1pct_fps=round(1000.0 / p99, 1) if p99 > 0 else None)
    return out


def startup(seconds):
    """Start-up times of the measured (second and later) launches."""
    got = [s for s in seconds if isinstance(s, (int, float))]
    if not got:
        return {'launches': 0}
    return {'launches': len(got), 'median_s': round(statistics.median(got), 2), 'min_s': round(min(got), 2), 'max_s': round(max(got), 2)}


# ---------------------------------------------------------------- powermetrics


def powermetrics_samples(data):
    """powermetrics -f plist's output: one property list a sample, NUL-separated."""
    samples = []
    for chunk in data.split(b'\0'):
        chunk = chunk.strip()
        if not chunk:
            continue
        try:
            samples.append(plistlib.loads(chunk))
        except (plistlib.InvalidFileException, ValueError, TypeError):
            continue
    return samples


def _mean(values):
    values = [v for v in values if isinstance(v, (int, float))]
    return round(statistics.fmean(values), 4) if values else None


def powermetrics_summary(samples, pids=(), names=()):
    """Each cluster's mean active share (1 - idle_ratio) and frequency, each CPU's, and the
    matching tasks' (by pid or name) mean CPU time a second and every numeric QoS field
    (`qos*`) the plist gives, averaged over the samples."""
    clusters, cpus, tasks = {}, {}, {}
    for s in samples:
        for c in (s.get('processor') or {}).get('clusters') or ():
            name = c.get('name', '?')
            entry = clusters.setdefault(name, {'active': [], 'freq_hz': []})
            if isinstance(c.get('idle_ratio'), (int, float)):
                entry['active'].append(1 - c['idle_ratio'])
            entry['freq_hz'].append(c.get('freq_hz'))
            for cpu in c.get('cpus') or ():
                key = f'{name}/{cpu.get("cpu", "?")}'
                e = cpus.setdefault(key, {'active': [], 'freq_hz': []})
                if isinstance(cpu.get('idle_ratio'), (int, float)):
                    e['active'].append(1 - cpu['idle_ratio'])
                e['freq_hz'].append(cpu.get('freq_hz'))
        for t in s.get('tasks') or ():
            if t.get('pid') not in pids and t.get('name') not in names:
                continue
            key = f'{t.get("name")}[{t.get("pid")}]'
            e = tasks.setdefault(key, {})
            for field, value in t.items():
                if field == 'cputime_ms_per_s' or field.startswith('qos'):
                    if isinstance(value, dict):
                        for k, v in value.items():
                            e.setdefault(f'{field}.{k}', []).append(v)
                    else:
                        e.setdefault(field, []).append(value)
    return {
        'samples': len(samples),
        'clusters': {k: {'active': _mean(v['active']), 'freq_mhz': (_mean(v['freq_hz']) or 0) / 1e6 or None} for k, v in clusters.items()},
        'cpus': {k: {'active': _mean(v['active']), 'freq_mhz': (_mean(v['freq_hz']) or 0) / 1e6 or None} for k, v in cpus.items()},
        'tasks': {k: {f: _mean(v) for f, v in fields.items()} for k, fields in tasks.items()},
    }


# ---------------------------------------------------------------- frame counts, dumps

TRAFFIC = re.compile(
    r'attachments loaded (\d+) KB, stored (\d+) KB, depth stores never read (\d+) KB, '
    r'passes with depth unused (\d+(?:[.,]\d+)?) \((\d+) KB\), passes ended by clears (\d+(?:[.,]\d+)?), multisampled passes (\d+(?:[.,]\d+)?)'
)
TRAFFIC_FIELDS = ('loaded_kb', 'stored_kb', 'depth_never_read_kb', 'depth_unused_passes', 'depth_unused_kb', 'ended_by_clears', 'multisampled_passes')


def pass_traffic(lines, skip=10):
    """The median of each pass-traffic count over the frame counts lines after the first SKIP."""
    rows = []
    for line in lines:
        m = TRAFFIC.search(line)
        if m:
            # Builds before 2026-12-02 wrote the device thread's decimals in the system's
            # locale ("2,8" on a French Mac).
            rows.append([float(x.replace(',', '.')) for x in m.groups()])
    kept = rows[skip:] if len(rows) > skip else rows
    if not kept:
        return {'lines': 0}
    out = {'lines': len(kept)}
    for i, name in enumerate(TRAFFIC_FIELDS):
        out[name] = statistics.median(r[i] for r in kept)
    return out


DUMP = re.compile(r'native crash dump: (.+?\.dmp) \((\d+) KB\)')
CREATEDUMP = re.compile(r'createdump ended \(status (0x[0-9a-f]+)\) after (\d+) ms')
NO_DUMP = re.compile(r'native crash dump: none was written \((.*)\)')


def dump_record(lines):
    """The watcher's dump line and createdump's own time from a crashed run's log and stderr."""
    out = {}
    for line in lines:
        if m := DUMP.search(line):
            out.update(dump=os.path.basename(m.group(1)), dump_kb=int(m.group(2)))
        elif m := NO_DUMP.search(line):
            out['no_dump'] = m.group(1)
        elif m := CREATEDUMP.search(line):
            out.update(createdump_status=m.group(1), createdump_ms=int(m.group(2)))
    return out


# ---------------------------------------------------------------- summaries


def _load(path):
    try:
        with open(path, encoding='utf-8') as f:
            return json.load(f)
    except (OSError, ValueError):
        return None


def table(header, rows):
    lines = ['| ' + ' | '.join(header) + ' |', '|' + '---|' * len(header)]
    lines += ['| ' + ' | '.join('' if v is None else str(v) for v in row) + ' |' for row in rows]
    return '\n'.join(lines)


def summarize_perf(report):
    rows = []
    for save, players in sorted((report.get('saves') or {}).items()):
        for kind, got in sorted(players.items()):
            p, s = got.get('perf') or {}, got.get('startup') or {}
            rows.append(
                [
                    save,
                    kind,
                    p.get('fps'),
                    p.get('p50_ms'),
                    p.get('p99_ms'),
                    p.get('low_1pct_fps'),
                    p.get('load_s'),
                    s.get('median_s'),
                    got.get('peak_footprint_mb'),
                    got.get('failed', ''),
                ]
            )
    return table(['save', 'player', 'fps', 'p50 ms', 'p99 ms', '1% low fps', 'load s', 'start-up s', 'peak footprint MB', 'failed'], rows)


def summarize_memory(report):
    rows = []
    for kind, got in sorted((report.get('players') or {}).items()):
        f = got.get('footprint_mb') or {}
        rows.append([kind, got.get('save'), got.get('minutes'), f.get('start'), f.get('end'), f.get('peak'), got.get('cycles'), got.get('failed', '')])
    return table(['player', 'save', 'minutes', 'footprint start MB', 'end MB', 'peak MB', 'cycles', 'failed'], rows)


def summarize(folder):
    """A part's report.json (written by mac-runs.py) as Markdown, by part."""
    report = _load(os.path.join(folder, 'report.json')) or {}
    part = report.get('part') or os.path.basename(os.path.normpath(folder))
    md = [f'# {part}', '']
    if report.get('machine'):
        md += ['Machine: ' + ', '.join(f'{k} {v}' for k, v in report['machine'].items()), '']
    if part == 'perf':
        md.append(summarize_perf(report))
    elif part == 'memory':
        md.append(summarize_memory(report))
    else:
        md += ['```', json.dumps({k: v for k, v in report.items() if k not in ('machine', 'part')}, indent=1)[:20000], '```']
    text = '\n'.join(md) + '\n'
    with open(os.path.join(folder, 'summary.md'), 'w', encoding='utf-8') as f:
        f.write(text)
    with open(os.path.join(folder, 'summary.json'), 'w', encoding='utf-8') as f:
        json.dump(report, f, indent=1)
    return text


def main():
    if len(sys.argv) == 3 and sys.argv[1] == 'summary':
        if not os.path.isdir(sys.argv[2]):
            sys.exit(f'results: no folder {sys.argv[2]}')
        print(summarize(sys.argv[2]), end='')
        return
    sys.exit('usage: results.py summary DIR')


if __name__ == '__main__':
    main()
