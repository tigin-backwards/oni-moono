#!/usr/bin/env python3
"""Where a frame's time goes, from a player's frame stats lines (`--frame-stats`, docs/PERFORMANCE.md
"Frame stats in a player's log"): the main thread's phases, the device thread's parts and its
waits, the GPU's time and the main thread's waits, each the median over the run's windows, to set
renderers side by side (docs/research/macos-metal.md §15). With the smooth camera's native display
thread, a second table: its smoothness while the camera moves (the `smooth camera: motion` lines,
docs/tweaks/smooth-camera.md), summed over the run.

    frame-split.py [--skip N] [--json OUT] [--label NAME] LOG...

Each LOG is a player's log or soak.py's frame-stats.txt; --label names each column (in order).
The first N 60-frame windows (default 10) and the first window of the 600-frame lines are left
out (the load settling). Prints a Markdown table, ms a frame, with each row's share of the frame
(the sum of the main thread's phases, `present` among them). Not part of the product."""

import argparse
import json
import re
import statistics

PAIR = re.compile(r'([A-Za-z][A-Za-z0-9+.\- ]*?)\s+(-?\d+(?:\.\d+)?)(?=[\s,;:)]|$)')
# Words that start the device thread's line, by renderer.
DEVICE = ('metal thread busy', 'vulkan thread busy', 'gl thread busy', 'd3d11 thread busy')
PHASES = ('early+fixed', 'update', 'late', 'post-late', 'particles', 'render', 'gui', 'end of frame', 'present')


def pairs(text):
    """`name value` pairs of a line's text, names cut at their last opening parenthesis or
    colon (`draws 1.20 (pipelines made 0.10` gives `draws` and `pipelines made`)."""
    found = {}
    for part in re.split(r'[,;(]', text):
        for name, value in PAIR.findall(part):
            name = name.strip().split(':')[-1].strip()
            if name and name not in found:
                found[name] = float(value)
    return found


def text_of(line):
    line = line.rstrip('\n')
    return line.split('] ', 1)[1] if line.startswith('[') and '] ' in line else line


def parse(path):
    """{section: {name: [values per window]}} of one log."""
    out = {}

    def add(section, values):
        d = out.setdefault(section, {})
        for k, v in values.items():
            d.setdefault(k, []).append(v)

    with open(path, encoding='utf-8', errors='replace') as f:
        for raw in f:
            t = text_of(raw)
            if t.startswith('frame stats (ms/frame over 60):'):
                add('main', pairs(t.split(':', 1)[1]))
            elif t.startswith(DEVICE):
                head, _, rest = t.partition('; ')
                device = pairs(head.replace(' thread busy ', ' busy ', 1).split(' ', 1)[1])
                add('device', device)
                if rest.startswith('waits:') or 'waits:' in rest:
                    add('device', pairs(rest.split('waits:', 1)[1].split(';')[0]))
                m = re.search(r'buffers made (\d+(?:\.\d+)?)', rest)
                if m:
                    add('device', {'buffers made': float(m.group(1))})
            elif t.startswith('frame counts (per frame over 60): '):
                # A device line within the frame counts (Vulkan's and Direct3D 11's come first).
                body = t.split(': ', 1)[1]
                if body.startswith(DEVICE):
                    head = body.split('; ')[0]
                    add('device', pairs(head.replace(' thread busy ', ' busy ', 1).split(' ', 1)[1]))
                    rest = body.split('; ', 1)[1] if '; ' in body else ''
                    if 'waits:' in rest:
                        add('device', pairs(rest.split('waits:', 1)[1].split(';')[0]))
                    m = re.search(r'buffers made (\d+(?:\.\d+)?)', rest)
                    if m:
                        add('device', {'buffers made': float(m.group(1))})
                    m = re.search(r'frame-latency wait (\d+(?:\.\d+)?)', rest)
                    if m:
                        add('device', {'frame-latency wait': float(m.group(1))})
            elif t.startswith('smooth camera: motion, last ') or t.startswith('smooth camera: motion burst: '):
                # `smooth camera: motion, last 5.0 s: moving 1.82 s, refreshes 108, ...`
                values = pairs(t.split(': ', 2)[2])
                out.setdefault('camera bursts' if 'burst' in t.split(': ', 2)[1] else 'camera windows', []).append(values)
            elif t.startswith('main thread waits (ms/frame over'):
                body = t.split(':', 1)[1]
                w = {}
                for k, v in pairs(body).items():
                    if k in ('device frame', 'queued frames', 'device calls', 'texel copies', 'device thread waiting for the presenter', 'GC paused', 'JIT'):
                        w[k] = v
                add('waits', w)
    return out


def medians(parsed, skip):
    result = {}
    for section, values in parsed.items():
        if section.startswith('camera'):
            continue
        cut = skip if section != 'waits' else 1
        result[section] = {k: statistics.median(v[cut:] if len(v) > cut else v) for k, v in values.items() if v}
    return result


ROWS = [('main', p) for p in PHASES] + [
    ('main', 'gpu'),
    ('device', 'busy'),
    ('device', 'draws'),
    ('device', 'pipelines made'),
    ('device', 'GL.Begin'),
    ('device', 'texture uploads'),
    ('device', 'mesh uploads'),
    ('device', 'targets'),
    ('device', 'present'),
    ('device', 'read-backs'),
    ('device', 'program compiles'),
    ('device', 'drawable'),
    ('device', 'frames in flight'),
    ('device', 'frame-latency wait'),
    ('device', 'buffers made'),
    ('waits', 'device frame'),
    ('waits', 'queued frames'),
    ('waits', 'device calls'),
    ('waits', 'texel copies'),
    ('waits', 'device thread waiting for the presenter'),
    ('waits', 'GC paused'),
    ('waits', 'JIT'),
]


def table(columns, labels):
    frames = [sum(c.get('main', {}).get(p, 0) for p in PHASES) for c in columns]
    lines = ['| | ' + ' | '.join(labels) + ' |', '|---|' + '---|' * len(labels)]
    lines.append('| **frame (sum of phases)** | ' + ' | '.join(f'**{f:.2f}**' for f in frames) + ' |')
    for section, name in ROWS:
        cells = []
        for c, frame in zip(columns, frames):
            v = c.get(section, {}).get(name)
            if v is None:
                cells.append('')
            elif name == 'buffers made':
                cells.append(f'{v:.1f}')
            else:
                share = f' ({100 * v / frame:.0f}%)' if frame > 0 and v >= 0 and section != 'device' or name == 'busy' else ''
                cells.append(f'{v:.2f}{share}')
        if any(cells):
            # The GPU's time comes in the main thread's line but is no phase of it: the
            # command buffers' GPUEndTime - GPUStartTime a frame (Metal), the GPU busy that
            # long, its share of the frame's time.
            row = 'gpu: command buffers' if (section, name) == ('main', 'gpu') else f'{section}: {name}'
            lines.append(f'| {row} | ' + ' | '.join(cells) + ' |')
    return '\n'.join(lines)


def camera(parsed):
    """The smooth camera's motion over a run: windows summed (coverage of all their refreshes,
    intervals' mean weighted by time moving, the worst p99 and longest), and its bursts' count
    and worst coverage. None without motion lines."""
    windows, bursts = parsed.get('camera windows', []), parsed.get('camera bursts', [])
    if not windows and not bursts:
        return None
    total = lambda k: sum(w.get(k, 0) for w in windows)  # noqa: E731
    moving, refreshes, missed, snaps = total('moving'), total('refreshes'), total('missed'), total('snaps')
    mean = sum(w.get('interval mean', 0) * w.get('moving', 0) for w in windows) / moving if moving else 0
    coverage = lambda w: 100 * (1 - w.get('missed', 0) / w['refreshes']) if w.get('refreshes') else 100  # noqa: E731
    return {
        'moving s': moving,
        'refreshes': refreshes,
        'missed': missed,
        'coverage %': 100 * (1 - missed / refreshes) if refreshes else 100,
        'interval mean ms': mean,
        'p99 ms (worst window)': max((w.get('p99', 0) for w in windows), default=0),
        'longest ms': max((w.get('longest', 0) for w in windows + bursts), default=0),
        'snaps': snaps,
        'snap mean px': sum(w.get('snap mean', 0) * w.get('snaps', 0) for w in windows) / snaps if snaps else 0,
        'snap max px': max((w.get('snap max', 0) for w in windows), default=0),
        'bursts': len(bursts),
        'worst burst coverage %': min((coverage(b) for b in bursts), default=100),
    }


def camera_table(columns, labels):
    rows = [k for c in columns if c for k in c]
    rows = list(dict.fromkeys(rows))
    lines = ['| smooth camera, moving | ' + ' | '.join(labels) + ' |', '|---|' + '---|' * len(labels)]
    for name in rows:
        cells = []
        for c in columns:
            v = c.get(name) if c else None
            cells.append('' if v is None else f'{v:.0f}' if name in ('refreshes', 'missed', 'snaps', 'bursts') else f'{v:.1f}')
        lines.append(f'| {name} | ' + ' | '.join(cells) + ' |')
    return '\n'.join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('logs', nargs='+')
    parser.add_argument('--skip', type=int, default=10)
    parser.add_argument('--label', action='append')
    parser.add_argument('--json')
    args = parser.parse_args()
    labels = args.label or args.logs
    parsed = [parse(p) for p in args.logs]
    columns = [medians(p, args.skip) for p in parsed]
    print(table(columns, labels))
    cameras = [camera(p) for p in parsed]
    if any(cameras):
        print()
        print(camera_table(cameras, labels))
        for label, c in zip(labels, cameras):
            if c:
                columns[labels.index(label)]['camera'] = c
    if args.json:
        with open(args.json, 'w') as f:
            json.dump(dict(zip(labels, columns)), f, indent=1)


if __name__ == '__main__':
    main()
