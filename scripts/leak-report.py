#!/usr/bin/env python3
"""Leak windows, the original against Moono (tests/e2e/leak/*.yaml, tools/LeakProbeTestMod).

    scripts/e2e.py --player original tests/e2e/leak/leak-ui.yaml     # one job each, either order
    scripts/e2e.py --player ours tests/e2e/leak/leak-ui.yaml
    scripts/leak-report.py leak-ui [leak-reload ...]   # each spec's newest original and ours runs
    scripts/leak-report.py --pair ORIGINAL_DIR OURS_DIR  # two runs' player folders (…/original-1)
        [--top N] [--json FILE]

Each spec loads one colony, warms it up, then runs windows of one trigger each (idle, saves, a
reload, the overlays, the big screens, a mod-heavy colony), with a census at each window's ends:
every live Unity object by type (Resources.FindObjectsOfTypeAll), the managed heap after a full
collection, the game's clock and the frame count (LeakProbeTestMod's Census.Take, recorded in the
player folder's values.json). The colony grows in both players as it plays, so growth alone
proves nothing: a type leaks in ours when it grows in ours notably faster than in the original
over the same window, from the same save and inputs.

A type is flagged in a window when all of these hold:
- ours grows by 30 objects or more in the window (below that, pooled effects and debris come and
  go by a few dozen between two censuses);
- ours grows by at least 50 objects a game minute more than the original. At speed 3 that is
  about 150 a real minute, 0.04 a frame at 60 frames a second: some 150 times less than the
  about 6 objects a frame #146's log showed. A leak under it would take days of play to matter;
- ours grows at least twice as fast as the original both per game minute and per frame (or the
  original does not grow at all). The two players draw different numbers of frames for the same
  game time (ours several times more on the lanes), so a type made per game second and one made
  per frame each read alike in one of the two measures: requiring both leaves out what only the
  frame rate explains.

The managed heap (GC.GetTotalMemory after a full collection, at each window's end) is flagged
when ours grows by 10 MB a game minute or more and at least twice as fast as the original: #146's
heap reached 18.8 GB in 4 h 35 min, about 20 MB a game minute at speed 3. Ours' engine lines are
listed too: `D TYPE` counts destroyed objects something still references (ONI_OBJECT_DESTROYED=1,
ours only; their growth is shown, not compared), `X` the engine's own totals.
"""

import argparse
import glob
import json
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.environ.get('E2E_OUT', os.path.join(ROOT, 'out', 'e2e'))

MIN_GROWTH = 30
MIN_EXCESS_PER_MIN = 50.0
MIN_RATIO = 2.0
HEAP_MB_PER_MIN = 10.0


def parse(text):
    """A census text: (meta, types, destroyed, extras)."""
    meta, types, destroyed, extras = {}, {}, {}, {}
    for line in text.splitlines():
        if not line:
            continue
        kind, _, rest = line.partition(' ')
        if kind == 'M':
            for part in rest.split(' '):
                k, _, v = part.partition('=')
                meta[k] = v if k == 'name' else float(v)
            continue
        key, _, value = rest.rpartition('=')
        target = {'T': types, 'D': destroyed, 'X': extras}.get(kind)
        if target is not None and key:
            target[key] = int(value) if value.lstrip('-').isdigit() else value
    return meta, types, destroyed, extras


def censuses(folder):
    """The censuses a player folder's values.json holds, in step order."""
    path = os.path.join(folder, 'values.json')
    if not os.path.exists(path):
        sys.exit(f'leak-report: no values.json in {folder}')
    with open(path) as f:
        values = json.load(f)
    found = []
    for v in values:
        if 'LeakProbeTestMod.Census::Take' in v.get('expr', '') and isinstance(v.get('value'), str):
            found.append(parse(v['value']))
    return found


def newest(spec, player):
    """The newest run folder of SPEC with a finished PLAYER-1 (values.json written)."""
    name = os.path.basename(spec).removesuffix('.yaml')
    runs = sorted(glob.glob(os.path.join(OUT, name, '*', f'{player}-1', 'values.json')))
    if not runs:
        sys.exit(f'leak-report: no {player} run of {name} under {OUT}')
    return os.path.dirname(runs[-1])


def rate(delta, per):
    return delta / per if per > 0 else 0.0


def ratio(ours, original):
    if ours <= 0:
        return 0.0
    return float('inf') if original <= 0 else ours / original


def window(o0, o1, u0, u1):
    """One window's comparison: (rows, heap, destroyed)."""
    og = max((o1[0]['game'] - o0[0]['game']) / 60, 1 / 60)
    ug = max((u1[0]['game'] - u0[0]['game']) / 60, 1 / 60)
    of = max((o1[0]['frame'] - o0[0]['frame']) / 1000, 0.001)
    uf = max((u1[0]['frame'] - u0[0]['frame']) / 1000, 0.001)
    rows = []
    for t in sorted(set(o0[1]) | set(o1[1]) | set(u0[1]) | set(u1[1])):
        od = o1[1].get(t, 0) - o0[1].get(t, 0)
        ud = u1[1].get(t, 0) - u0[1].get(t, 0)
        if od == 0 and ud == 0:
            continue
        om, um = rate(od, og), rate(ud, ug)
        ok_, uk = rate(od, of), rate(ud, uf)
        flagged = ud >= MIN_GROWTH and um - om >= MIN_EXCESS_PER_MIN and ratio(um, om) >= MIN_RATIO and ratio(uk, ok_) >= MIN_RATIO
        rows.append(
            {
                'type': t,
                'ours': u1[1].get(t, 0),
                'ours_delta': ud,
                'ours_per_min': um,
                'ours_per_kframe': uk,
                'original': o1[1].get(t, 0),
                'original_delta': od,
                'original_per_min': om,
                'original_per_kframe': ok_,
                'flag': flagged,
            }
        )
    mb = 1 << 20
    oh, uh = (o1[0]['heap'] - o0[0]['heap']) / mb, (u1[0]['heap'] - u0[0]['heap']) / mb
    heap = {
        'original_mb': o1[0]['heap'] / mb,
        'ours_mb': u1[0]['heap'] / mb,
        'original_delta_mb': oh,
        'ours_delta_mb': uh,
        'original_mb_per_min': oh / og,
        'ours_mb_per_min': uh / ug,
        'game_min': {'original': og, 'ours': ug},
        'kframes': {'original': of, 'ours': uf},
    }
    heap['flag'] = heap['ours_mb_per_min'] >= HEAP_MB_PER_MIN and ratio(heap['ours_mb_per_min'], heap['original_mb_per_min']) >= MIN_RATIO
    destroyed = sorted(
        ((t, u1[2].get(t, 0), u1[2].get(t, 0) - u0[2].get(t, 0)) for t in set(u0[2]) | set(u1[2])),
        key=lambda e: -e[2],
    )
    return rows, heap, destroyed


def fmt(v):
    return '∞' if v == float('inf') else f'{v:.1f}'


def report(name, original, ours, top):
    oc, uc = censuses(original), censuses(ours)
    print(f'## {name}\n\noriginal: {original}\nours:     {ours}\n')
    if len(oc) != len(uc) or len(oc) < 2:
        print(f'{len(oc)} censuses in the original, {len(uc)} in ours: nothing to compare\n')
        return []
    windows = []
    for i in range(1, len(oc)):
        title = uc[i][0]['name']
        rows, heap, destroyed = window(oc[i - 1], oc[i], uc[i - 1], uc[i])
        flagged = [r for r in rows if r['flag']]
        g = heap['game_min']
        k = heap['kframes']
        print(
            f'### {title}: {g["ours"]:.1f} game min ({k["ours"] * 1000:.0f} frames) in ours, {g["original"]:.1f} ({k["original"] * 1000:.0f} frames) in the original\n'
        )
        print(
            f'heap after a full collection: ours {heap["ours_mb"]:.0f} MB ({heap["ours_delta_mb"]:+.1f}, {heap["ours_mb_per_min"]:+.1f} MB/game min), '
            f'original {heap["original_mb"]:.0f} MB ({heap["original_delta_mb"]:+.1f}, {heap["original_mb_per_min"]:+.1f} MB/game min)'
            + ('  **FLAG**' if heap['flag'] else '')
            + '\n'
        )
        print('| type | ours Δ | ours /min | ours /kframe | original Δ | original /min | original /kframe | flag |')
        print('|---|---:|---:|---:|---:|---:|---:|---|')
        shown = sorted(rows, key=lambda r: -r['ours_per_min'])[:top]
        for r in shown + [r for r in flagged if r not in shown]:
            print(
                f'| {r["type"]} | {r["ours_delta"]:+d} | {fmt(r["ours_per_min"])} | {fmt(r["ours_per_kframe"])} | {r["original_delta"]:+d} | '
                f'{fmt(r["original_per_min"])} | {fmt(r["original_per_kframe"])} | {"LEAK?" if r["flag"] else ""} |'
            )
        print()
        grown = [d for d in destroyed if d[2]][:8]
        if grown:
            print('ours, destroyed but still referenced: ' + ', '.join(f'{t} {n} ({d:+d})' for t, n, d in grown) + '\n')
        extras = {key: uc[i][3].get(key) for key in uc[i][3]}
        if extras:
            print('ours, engine: ' + ', '.join(f'{key}={v}' for key, v in extras.items()) + '\n')
        print(f'census time: ours {uc[i][0].get("ms", 0):.0f} ms, original {oc[i][0].get("ms", 0):.0f} ms\n')
        windows.append({'spec': name, 'window': title, 'flagged': flagged, 'heap': heap, 'top': shown, 'destroyed': grown})
    return windows


def main():
    ap = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    ap.add_argument('specs', nargs='*', help='spec names (their newest original and ours runs)')
    ap.add_argument('--pair', nargs=2, action='append', default=[], metavar=('ORIGINAL', 'OURS'))
    ap.add_argument('--top', type=int, default=12)
    ap.add_argument('--json')
    args = ap.parse_args()
    pairs = [(os.path.basename(os.path.dirname(o.rstrip('/'))), o, u) for o, u in args.pair]
    pairs += [(s, newest(s, 'original'), newest(s, 'ours')) for s in args.specs]
    if not pairs:
        ap.error('name a spec or a --pair')
    everything = []
    for name, original, ours in pairs:
        everything += report(name, original, ours, args.top)
    flagged = [(w['spec'], w['window'], r['type']) for w in everything for r in w['flagged']]
    heaps = [(w['spec'], w['window']) for w in everything if w['heap']['flag']]
    print('## Verdict\n')
    if not flagged and not heaps:
        print('No type and no heap grows in ours notably faster than in the original in any window.')
    for spec, win, t in flagged:
        print(f'- {spec} / {win}: {t} grows notably faster in ours')
    for spec, win in heaps:
        print(f'- {spec} / {win}: the managed heap grows notably faster in ours')
    if args.json:
        with open(args.json, 'w') as f:
            json.dump(everything, f, indent=1, default=str)
    return 1 if flagged or heaps else 0


if __name__ == '__main__':
    sys.exit(main())
