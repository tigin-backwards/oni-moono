#!/usr/bin/env python3
"""How smooth the view moved, as a player sees it, from the camera trace (ONI_TEST_CAMERA_TRACE;
docs/tweaks/smooth-camera.md, "How smoothness is measured"): the view's position on screen at each
display refresh, set against an ideal path fitted to it, during motion.

    camera-smoothness.py [--trace FILE] [--log Player.log] [--pans pans.log] [--period S]
                         [--drop-every N] [--json] [--worst N]

--trace: the display thread's lines (P, Q, R, H, I, D, L; async_camera_metrics.h), or with the
smooth camera off in the sandbox the launcher's (O: each picture's present count and time; R).
--log: the game's `camera trace: G` lines (TestCameraTrace), the pictures when there is no display
thread (the smooth camera off), put on their refreshes by the O and R lines when there are some. --pans: scripts/smooth-camera-pans.sh's pans.log, for the latency of its key presses
and a row per case (CASES=1). --drop-every N leaves out every Nth moved picture (a synthetic
stutter, to check the metrics). Not part of the product.

The refreshes: with the trace's R lines (DXGI's frame statistics), the display's own: its period
fitted to the refreshes' times, and each picture on the refresh its present reached the screen at
(the Q lines name each picture's present). Without them, the period the display thread paced by
(the P lines') and the refresh each picture was drawn for. --period overrides the period.

Metrics (over the refreshes during motion; px are screen pixels, a zoom counted as the picture's
edges' motion):
- error p50/p99/max (px): the shown position's distance from the ideal path, a local quadratic
  least-squares fit over +-100 ms of refreshes; a step, a hitch or a stray picture shows here.
  Input may change the motion at once: no fit crosses an input's span (the trace's I lines and
  pans.log's keys, clicks and drags, those 50 ms apart merged) and the RESPONSE after it, and
  those refreshes are not sampled (the latency covers them). Nor does one cross the refresh where
  the view comes to a world edge (the trace's L lines give the limits): ConstrainToWorld stops it
  there from one frame to the next, as ONI does.
- jitter (%): the RMS of each refresh's motion less the ideal path's, over the ideal path's mean
  motion a refresh (refreshes moving at least 0.5 px).
- held (%): refreshes that showed the last picture again in the middle of a motion (moves of
  0.5 px or more the same way before and after).
- jank (%): refreshes whose motion differs from the ideal path's by more than 1 px + 25 % of it
  (a visible hitch); `major` (/min): those off by over 4 px, a minute of motion. Split into stall
  jank, at a refresh that got no new picture or the two after it (the display missed a refresh), or
  whose picture replaced one that never showed (two presents in one refresh: a step skipped),
  and path jank, the rest (pictures that each came on time but were drawn off the path). With
  pans.log, the major path jank is also split by the input it came after (within AFTER): a pan
  key's press or release, a pointer button's release (a click's or drag's end), none.
- back steps: refreshes whose step goes back against the view's motion over the 4 refreshes
  before it (a mean of 1 px a refresh or more) by over 1 px and a tenth of that motion: the view
  snapping back. Counted over all refreshes, input spans too (a snap back follows an input as
  often as not), but not a zoom's nor after the game moved the camera itself; with the worst.
- steady pans (with pans.log): while a pan key is held at full speed, each refresh's step along it
  against the mean of the STEADY_SPAN refreshes either side: the spread (RMS over the mean step)
  and the uneven refreshes (off by over 1 px + 25 %); near-display-rate judder (steady_pans).
- screen (with R lines): how many refreshes after its draw each picture reached the screen (1:
  drawn just after a refresh, shown at the next; 2: it waited a refresh behind the one before), and
  the pictures that never showed: the statistics never named them, and a read of them (each draw
  reads them) during the refresh they would have had still found an earlier one on the screen.
  Their refresh counts as one that showed the last picture again (held, stall jank).
- missed refreshes while moving (with R lines; /min of motion, so rates compare across refresh
  rates): refreshes that showed a moved picture again because the next one came late; `late draw`
  when the display thread drew none for that refresh (not counted during a posted drag, whose
  pointer moves every 8 ms), `late flip` when it drew and presented one in time that reached the
  screen a refresh or more later (refresh_misses).
- latency p50/p95 (ms): from each pan key's press (pans.log) to the first refresh that moved the
  view at least 0.5 px its way; without pans.log, from each steered input event (I lines) to the
  first refresh whose motion changed by 0.5 px.
A game frame landing FLIGHT px or more off after the game set a camera target (the H line's flight
flag, or --log's `camera trace: T` line within TARGET_TIME before: a message focusing the camera,
the Home key; a pan key held then cancels the flight at once but not its zoom) is eased by design;
the refreshes in the FLIGHT_TIME after it are left out. A frame that far off otherwise is the
display's own miss and counted (traces without the flag leave out every such frame). The flights'
starts are reported apart (`game flights`): the largest step a refresh from such a frame to FIT
after the refreshes left out, and the refreshes moving over FLIGHT_STEP px, which read as a jump."""

import argparse
import bisect
import json
import math
import os
import re
import sys

VISIBLE = 1 / 16  # px: async_camera_metrics.h's CAMERA_MOTION_VISIBLE_PIXELS
FIT = 0.1  # s: the ideal path's half window
BURST_GAP = 0.15  # s without motion ends a burst (at least 4 refreshes)
RESPONSE = 0.12  # s after an input's span that belong to its response
FLIGHT = 500  # px: a game frame this far off moved the camera itself (a message focusing it)
FLIGHT_TIME = 0.4  # s after it left out (async_camera_law.h's CAMERA_FLIGHT_GLIDE)
FLIGHT_STEP = 200  # px a refresh: a flight's start counted as a jump (reported apart, not in jank)
TARGET_TIME = 0.5  # s: a frame this soon after the game set a camera target (T) may land far off
DIRECTIONS = {'w': (0, 1), 'a': (-1, 0), 's': (0, -1), 'd': (1, 0)}
BACK_WINDOW = 4  # refreshes of motion a back step is measured against
AFTER = 0.5  # s: path jank this soon after an input is counted as that input's
CAUSES = ('key down', 'key up', 'button up', 'none')


def read_trace(path, limits=None, stats=None, presents=None):
    pictures, handovers, inputs = [], [], []
    with open(path, errors='replace') as f:
        for line in f:
            p = line.split()
            if not p or p[0].startswith('#'):
                continue
            try:
                if p[0] == 'P' and len(p) >= 9:
                    seen = pictures[-1].get('seen') if pictures else None
                    pictures.append(
                        {
                            'shown': float(p[1]),
                            'at': float(p[2]),
                            'moved': int(p[3]),
                            'x': float(p[4]),
                            'y': float(p[5]),
                            'size': float(p[6]),
                            'height': int(p[7]),
                            'period': float(p[8]),
                        }
                    )
                    if seen is not None:
                        pictures[-1]['seen'] = seen
                elif p[0] == 'Q' and len(p) >= 2 and pictures:
                    pictures[-1]['id'] = int(p[1])
                elif p[0] == 'R' and len(p) >= 5 and stats is not None:
                    stats.append((int(p[1]), int(p[2]), int(p[3]), float(p[4])))
                    if pictures:
                        pictures[-1]['seen'] = max(pictures[-1].get('seen', 0), int(p[1]))
                elif p[0] == 'H' and len(p) >= 5:
                    handovers.append((float(p[1]), float(p[2]), int(p[3]), int(p[5]) if len(p) >= 6 else None))
                elif p[0] == 'I' and len(p) >= 2:
                    inputs.append(float(p[1]))
                elif p[0] == 'O' and len(p) >= 4 and presents is not None:
                    presents.append((int(p[1]), float(p[2]), int(p[3])))
                elif p[0] == 'L' and len(p) >= 7 and limits is not None:
                    limits.append(tuple(float(v) for v in p[1:7]))
            except ValueError:
                continue
    return pictures, handovers, inputs


def read_targets(path):
    """The times the game set a camera target (`camera trace: T`)."""
    out = []
    try:
        for line in open(path, errors='replace'):
            i = line.find('camera trace: T ')
            if i >= 0:
                try:
                    out.append(float(line[i + 16 :].split()[0]))
                except (ValueError, IndexError):
                    pass
    except OSError:
        pass
    return sorted(out)


def read_game(path):
    """The game's pictures (`camera trace: G`) and the screen's refresh rate."""
    pictures, hz = [], 0.0
    with open(path, errors='replace') as f:
        for line in f:
            i = line.find('camera trace: ')
            if i < 0:
                continue
            p = line[i + 14 :].split()
            try:
                if p[0] == 'refresh':
                    hz = float(p[1])
                elif p[0] == 'G' and len(p) >= 6:
                    t = float(p[1])
                    pictures.append(
                        {'shown': t, 'at': t, 'moved': 1, 'x': float(p[2]), 'y': float(p[3]), 'size': float(p[4]), 'height': int(p[5]), 'period': 0.0}
                    )
            except (ValueError, IndexError):
                continue
    return pictures, hz


def name_presents(pictures, presents):
    """The game's frames (`camera trace: G`, logged as the game's thread ends the frame) get the
    present count of the launcher's picture they were (the trace's O lines, written as each present
    returned). The game's presenter thread presents a frame after its thread logged it, often a
    frame or two later, so the first O line after a frame can be an earlier frame's: each frame is
    one present, so frame i is present i + k for the k most frames give (the first O line after
    them), and a frame whose present would come before it gets none. The share of the O lines'
    pictures DWM composed (1 composed, 2 an overlay plane, 0 neither), or None."""
    times = [t for _, t, _ in presents]
    at = {p: t for p, t, _ in presents}
    offsets = {}
    for i, p in enumerate(pictures):
        j = bisect.bisect_right(times, p['shown'])
        if j < len(presents):
            k = presents[j][0] - i
            offsets[k] = offsets.get(k, 0) + 1
    if offsets:
        k = max(offsets, key=offsets.get)
        for i, p in enumerate(pictures):
            t = at.get(i + k)
            if t is not None and t >= p['shown'] - 0.001 and t - p['shown'] < 0.25:
                p['id'] = i + k
    modes = [m for _, _, m in presents if m > 0]
    return sum(1 for m in modes if m == 1) / len(modes) if modes else None


STEADY_FROM = 0.3  # s after a pan key's press: ONI's pan has eased in
STEADY_SPAN = 3  # refreshes either side of the local mean step


def read_holds(path):
    """Pan keys held (down, up, direction) and pointer button spans (down, up) from pans.log."""
    holds, buttons, down = [], [], {}
    with open(path, errors='replace') as f:
        for line in f:
            m = re.match(r'([0-9.]+) (key [wasd]|rclick|rdrag|click) (down|up)', line)
            if not m:
                continue
            t, what, edge = float(m.group(1)), m.group(2), m.group(3)
            if edge == 'down':
                down[what] = t
            elif what in down:
                a = down.pop(what)
                if what.startswith('key'):
                    holds.append((a, t, DIRECTIONS[what[-1]]))
                else:
                    buttons.append((a, t))
    return holds, buttons


def steady_pans(series, holds, buttons, flights, period):
    """How evenly the view stepped while a pan key was held at full speed (from STEADY_FROM after
    the press to the release, no pointer button down then or in the 0.5 s before, no game flight):
    each refresh's step along the key against the mean of the STEADY_SPAN refreshes either side.
    At a steady 60 fps on a 60 Hz display every step is the same; a game a little slower than the
    display repeats a picture every few refreshes (judder: steps of 0, 1.2, 1.2, ...), one a
    little faster skips one. Returns (spread %, uneven %, refreshes, largest step off the local mean
    px): the RMS of the steps less their local means over the mean of those; the refreshes off their
    local mean by over 1 px + 25 % of it (each one a visible stumble)."""
    times = [t for _, _, _, t in series]
    pos = [p for _, p, _, _ in series]
    sq = med_sum = 0.0
    n = uneven = 0
    worst = 0.0
    for a, b, (dx, dy) in holds:
        a += STEADY_FROM
        if b - a < 0.15 or any(x - 0.5 < b and a < y + 0.5 for x, y in buttons):
            continue
        if any(a - FLIGHT_TIME - FIT < f < b for f in flights):
            continue
        i0, i1 = bisect.bisect_left(times, a), bisect.bisect_right(times, b)
        steps = [step(pos, i) for i in range(max(i0, 1), i1)]
        if len(steps) < 2 * STEADY_SPAN + 2 or any(abs(v[2]) > 0.5 for v in steps):
            continue
        along = [v[0] * dx + v[1] * dy for v in steps]
        for j, v in enumerate(along):
            near = along[max(0, j - STEADY_SPAN) : j + STEADY_SPAN + 1]
            m = sum(near) / len(near)
            if m < 1:
                continue
            n += 1
            sq += (v - m) ** 2
            med_sum += m
            worst = max(worst, abs(v - m))
            if abs(v - m) > 1 + 0.25 * m:
                uneven += 1
    if not n:
        return None
    return 100 * math.sqrt(sq / n) / (med_sum / n), 100 * uneven / n, n, worst


def refresh_misses(pictures, period, buttons=()):
    """Refreshes the display missed while the view moved: two moved pictures in a row, both placed
    by the statistics, with a refresh or more between them on the screen that showed the first one
    again. Split by the display thread's own timing: `late draw` when the second was drawn for a
    refresh past the one after the first (the thread woke or finished late, or had nothing new to
    draw), `late flip` when it was drawn for the next refresh and presented in time but reached the
    screen later (the GPU or the flip). A miss during a pointer button's span (pans.log) is left
    out of `late draw`: a posted drag's pointer moves every 8 ms, so above 125 Hz some refreshes
    have no new pointer to show. Returns (late draw, late flip, moving refresh pairs)."""
    placed = sorted((p['id'], p) for p in pictures if 'id' in p and 'n' in p and not p.get('estimated') and not p.get('lost'))
    draw = flip = pairs = 0
    for (ia, a), (ib, b) in zip(placed, placed[1:]):
        if ib != ia + 1 or not (a['moved'] and b['moved']):
            continue
        pairs += 1
        missed = b['n'] - a['n'] - 1
        if missed <= 0:
            continue
        if b['at'] - a['at'] > 1.5 * period:
            if not any(x <= b['shown'] <= y + 0.03 for x, y in buttons):
                draw += missed
        else:
            flip += missed
    return draw, flip, pairs


def read_pans(path):
    """Key presses (time, direction), cases (name, start, end), input spans (start, end: a key's
    or button's change, a drag from down to up) and the inputs by kind (time, one of CAUSES) from
    pans.log."""
    keys, cases, spans, current, drag, causes = [], [], [], None, None, []
    with open(path, errors='replace') as f:
        for line in f:
            m = re.match(r'([0-9.]+) (key [wasd]|rclick|rdrag|click) (down|up)?', line)
            if m:
                t = float(m.group(1))
                if m.group(2) == 'rdrag' and m.group(3) == 'down':
                    drag = t
                elif m.group(2) == 'rdrag' and drag is not None:
                    spans.append((drag, t))
                    drag = None
                else:
                    spans.append((t, t))
                if m.group(2).startswith('key') and m.group(3) == 'down':
                    keys.append((t, DIRECTIONS[m.group(2)[-1]]))
                if m.group(2).startswith('key'):
                    causes.append((t, f'key {m.group(3)}'))
                elif m.group(3) != 'down':
                    causes.append((t, 'button up'))
                continue
            m = re.match(r'([0-9.]+) case (\S+)', line)
            if m:
                t, name = float(m.group(1)), m.group(2)
                if name == 'end' and current:
                    cases.append((current[0], current[1], t + 1.5))
                    current = None
                elif name != 'end':
                    current = (name, t)
    return keys, cases, spans, sorted(causes)


def path_causes(samples, causes, period):
    """Major path jank a minute of motion, by the input it came after (CAUSES)."""
    times = [t for t, _ in causes]
    minutes = len(samples.rows) * period / 60
    out = dict.fromkeys(CAUSES, 0.0)
    if not minutes:
        return out
    for t, _, dev, speed, _, stall in samples.rows:
        if stall or not (dev > 1 + 0.25 * speed and dev > 4):
            continue
        i = bisect.bisect_right(times, t) - 1
        out[causes[i][1] if i >= 0 and t - causes[i][0] < AFTER else 'none'] += 1 / minutes
    return out


def clamped(p, limit):
    """Whether ConstrainToWorld holds the picture's view at an edge of `limit` (time, left, bottom,
    width, height, aspect; async_camera_law.h's camera_law_constrain)."""
    _, left, bottom, width, height, aspect = limit
    my = 0.34 * p['size']
    mx = my * aspect
    if not (width > 0 and height > 0 and 2 * mx <= width and 2 * my <= height):
        return False
    near = lambda a, b: abs(a - b) <= 1e-4 * max(1.0, abs(b))
    return near(p['x'], left + mx) or near(p['x'], left + width - mx) or near(p['y'], bottom + my) or near(p['y'], (bottom + height) * 1.1 - my)


def edge_stops(pictures, limits, period):
    """The refreshes where the view came to a world edge (the trace's L lines): ONI's
    ConstrainToWorld stops it there from one frame to the next, at whatever speed, so the motion
    changes at once as it does on an input event."""
    if not limits:
        return []
    times = [l[0] for l in limits]
    out, was = [], True
    for p in pictures:
        i = bisect.bisect_right(times, p['shown']) - 1
        now = i >= 0 and clamped(p, limits[i])
        if now and not was:
            out.append(p['at'])
        was = now
    return out


def display_clock(stats, paced):
    """The display's refresh period from the R lines' refresh times: the median time between
    refreshes counted one apart, then the mean over runs of up to 4 refreshes that fit it. A
    composed window's count can skip refreshes nothing was composed in, so the count alone does not
    give the period. None with under 20 such pairs."""
    seen = {}
    for _, _, sync, t in stats:
        seen.setdefault(sync, t)
    points = sorted(seen.items())
    ones = sorted(b[1] - a[1] for a, b in zip(points, points[1:]) if b[0] - a[0] == 1)
    ones = [d for d in ones if not paced or 0.5 * paced < d < 1.5 * paced]
    if len(ones) < 20:
        return None
    period = ones[len(ones) // 2]
    for _ in range(2):
        num = den = 0.0
        for a, b in zip(points, points[1:]):
            dt = b[1] - a[1]
            k = round(dt / period)
            if 1 <= k <= 4 and abs(dt / period - k) < 0.2:
                num, den = num + dt, den + k
        if den:
            period = num / den
    return period


def place(pictures, stats, period):
    """Each picture's refresh on the display (its 'n', counted on from the first placed picture's
    time) and that refresh's time, from the statistics: the time each present the R lines name
    reached the screen, and presents between two of them that took a refresh each. Pictures the
    statistics leave open go after their nearest placed neighbor by the times they were drawn for.
    Returns how many pictures were placed."""
    shown_at = {}
    for present, refresh, sync, t in stats:
        if refresh == sync:
            shown_at.setdefault(present, t)
    ids = sorted((p['id'], i) for i, p in enumerate(pictures) if 'id' in p)
    known = [(pid, i, shown_at[pid]) for pid, i in ids if pid in shown_at]
    if not known:
        return 0
    n0 = round(known[0][2] / period)
    placed = {known[0][1]: (n0, known[0][2])}
    for (a, ia, ta), (b, ib, tb) in zip(known, known[1:]):
        na = placed[ia][0]
        steps = max(1, round((tb - ta) / period))
        placed[ib] = (na + steps, tb)
        if steps == b - a:
            for pid, i in ids:
                if a < pid < b:
                    placed[i] = (na + pid - a, ta + (pid - a) * period)
    order = sorted(placed)
    for i, p in enumerate(pictures):
        if i in placed:
            p['n'], p['time'] = placed[i]
            continue
        k = bisect.bisect_left(order, i)
        near = min((order[j] for j in (k - 1, k) if 0 <= j < len(order)), key=lambda j: abs(j - i))
        nq, tq = placed[near]
        steps = round((p['at'] - pictures[near]['at']) / period)
        p['n'], p['time'], p['estimated'] = nq + steps, tq + steps * period, True
    # A picture the statistics never named, put on a refresh during which a read of them (each
    # draw reads them just after its present: the P line's time, the latest present it found in
    # 'seen') still found an earlier picture on the screen, never showed: a later one replaced it
    # before it reached the screen, and its refresh showed the last picture again.
    reads = sorted((p['shown'], p['seen']) for p in pictures if 'seen' in p)
    at = [r[0] for r in reads]
    for p in pictures:
        if 'id' not in p or p['id'] in shown_at or 'time' not in p:
            continue
        k = bisect.bisect_left(at, p['time'] + 0.0002)
        if k < len(at) and at[k] < p['time'] + period - 0.0002 and reads[k][1] < p['id']:
            p['lost'] = True
    return len(placed)


def screen_lag(pictures, period):
    """How many refreshes after its draw each picture the statistics placed reached the screen
    (place; a picture drawn just after a refresh and shown at the next one is 1), the share of each
    count, and the pictures that never showed (place's 'lost')."""
    lags = {}
    for p in pictures:
        if 'time' in p and not p.get('estimated') and not p.get('lost'):
            k = max(0, math.ceil((p['time'] - p['shown']) / period - 0.05))
            lags[k] = lags.get(k, 0) + 1
    total = sum(lags.values())
    shares = {k: v / total for k, v in sorted(lags.items())} if total else {}
    return shares, sum(1 for p in pictures if p.get('lost'))


def refreshes(pictures, period, game=False):
    """The position shown at each refresh: a list of (index, (X, Y, Z), new, time), `new` whether a
    picture came at that refresh and none was lost there. A picture placed by the display's statistics (place) shows from
    its refresh, a later one on the same refresh replacing it, and the refresh's time is the
    display's. Else it shows from the refresh it was drawn for, or the first one after its present
    when it came late, and each picture takes a refresh of its own (a flip queue with sync
    interval 1); refresh n is at n * period. X and Y are summed from each picture's step at its own
    scale; Z is the zoom as the edges' offset."""
    # A refresh whose moved picture replaced another that never showed (two presents reached the
    # screen in one refresh) skipped a step: a hitch of the pacing, as a refresh that got none.
    shown, times, last, prev, lost = {}, {}, None, None, set()
    pos = [0.0, 0.0, 0.0]
    for p in pictures:
        if not (p['size'] > 0) or p['height'] <= 0:
            continue
        scale = p['height'] / (2 * p['size'])
        if prev is not None:
            pos[0] += (p['x'] - prev['x']) * scale
            pos[1] += (p['y'] - prev['y']) * scale
        pos[2] = math.log(p['size']) * p['height'] / 2
        prev = p
        if p.get('lost'):
            continue
        if 'n' in p:
            n = p['n']
        elif game:
            n = math.ceil(p['shown'] / period - 1e-6)
        else:
            late = max(0, math.ceil((p['shown'] - p['at']) / period - 1e-3))
            n = round((p['at'] + late * period) / period)
        if last is not None and n < last or (n == last and ('n' not in p or p.get('estimated'))):
            n = last + 1
        if n in shown and p['moved']:
            lost.add(n)
        shown[n] = tuple(pos)
        if 'time' in p and not p.get('estimated'):
            times[n] = p['time']
        last = n
    if not shown:
        return []
    out, first, held, anchor = [], min(shown), None, None
    for n in range(first, last + 1):
        held = shown.get(n, held)
        if n in times:
            anchor = (n, times[n])
        t = anchor[1] + (n - anchor[0]) * period if anchor else n * period
        out.append((n, held, n in shown and n not in lost, t))
    return out


def dist(a, b):
    return math.sqrt(sum((x - y) ** 2 for x, y in zip(a, b)))


def step(pos, m):
    return [pos[m][d] - pos[m - 1][d] for d in range(3)]


def norm(v):
    return math.sqrt(sum(x * x for x in v))


def bursts(series, period):
    """(start, end) indices into series of each motion: from the first refresh that moved until
    BURST_GAP (at least 4 refreshes) passes without one."""
    gap = max(4, math.ceil(BURST_GAP / period))
    out, start, lastmove = [], None, None
    for i in range(1, len(series)):
        moved = dist(series[i][1], series[i - 1][1]) >= VISIBLE
        if moved:
            if start is None:
                start = i
            lastmove = i
        elif start is not None and i - lastmove > gap:
            out.append((start, lastmove))
            start = None
    if start is not None:
        out.append((start, lastmove))
    return [(a, b) for a, b in out if b - a >= 2]


def fit(series, i, k, segment):
    """The ideal path at refresh i: a quadratic least-squares fit to the positions within k
    refreshes in the same segment (none across an input's span). Its position and its motion over
    the refresh before (px), or None with fewer than 3 points."""
    xs = [j - i for j in range(max(0, i - k), min(len(series), i + k + 1)) if segment[j] == segment[i]]
    if len(xs) < 3:
        return None
    degree = 2 if len(xs) >= 5 else 1
    # The normal equations of the polynomial in x (a 2x2 or 3x3 system, solved per axis).
    powers = [sum(x**e for x in xs) for e in range(2 * degree + 1)]
    m = [[powers[r + c] for c in range(degree + 1)] for r in range(degree + 1)]
    pos, motion = [], []
    for d in range(3):
        rhs = [sum(x**r * series[i + x][1][d] for x in xs) for r in range(degree + 1)]
        c = solve(m, rhs)
        if c is None:
            return None
        c2 = c[2] if degree == 2 else 0.0
        pos.append(c[0])
        motion.append(c[1] - c2)  # the derivative halfway to the refresh before
    return pos, motion


def solve(m, rhs):
    n = len(rhs)
    a = [row[:] + [rhs[r]] for r, row in enumerate(m)]
    for col in range(n):
        piv = max(range(col, n), key=lambda r: abs(a[r][col]))
        if abs(a[piv][col]) < 1e-12:
            return None
        a[col], a[piv] = a[piv], a[col]
        for r in range(n):
            if r != col:
                f = a[r][col] / a[col][col]
                a[r] = [x - f * y for x, y in zip(a[r], a[col])]
    return [a[r][n] / a[r][r] for r in range(n)]


def spans_of(events, spans, gap=0.05):
    """Input spans (start, end) from single events and spans, those closer than `gap` merged."""
    merged = []
    for a, b in sorted([(t, t) for t in events] + list(spans)):
        if merged and a - merged[-1][1] <= gap:
            merged[-1] = (merged[-1][0], max(merged[-1][1], b))
        else:
            merged.append((a, b))
    return merged


def percentile(values, share):
    if not values:
        return 0.0
    s = sorted(values)
    return s[min(len(s) - 1, max(0, math.ceil(share * len(s)) - 1))]


class Samples:
    """Per-refresh samples during motion: time, error, deviation of the motion, ideal motion, held."""

    def __init__(self):
        self.rows = []
        self.flights = 0
        self.ours = 0
        self.back = []
        self.flight_starts = []

    def add(self, t, err, dev, speed, held, stall=False):
        self.rows.append((t, err, dev, speed, held, stall))

    def within(self, a, b):
        s = Samples()
        s.rows = [r for r in self.rows if a <= r[0] < b]
        s.back = [r for r in self.back if a <= r[0] < b]
        return s

    def summary(self, period):
        rows = self.rows
        out = {'refreshes': len(rows), 'seconds': len(rows) * period}
        if not rows:
            return out
        errs = [r[1] for r in rows]
        out['error_p50'], out['error_p99'], out['error_max'] = percentile(errs, 0.5), percentile(errs, 0.99), max(errs)
        fast = [r for r in rows if r[3] >= 0.5]
        mean = sum(r[3] for r in fast) / len(fast) if fast else 0
        out['jitter'] = 100 * math.sqrt(sum(r[2] ** 2 for r in fast) / len(fast)) / mean if mean else 0.0
        out['held'] = 100 * sum(1 for r in rows if r[4]) / len(rows)
        janky = [r for r in rows if r[2] > 1 + 0.25 * r[3]]
        minutes = out['seconds'] / 60
        out['jank'] = 100 * len(janky) / len(rows)
        out['major'] = sum(1 for r in janky if r[2] > 4) / minutes if minutes else 0.0
        for kind, which in (('stall', True), ('path', False)):
            mine = [r for r in janky if r[5] == which]
            out[f'jank_{kind}'] = 100 * len(mine) / len(rows)
            out[f'major_{kind}'] = sum(1 for r in mine if r[2] > 4) / minutes if minutes else 0.0
        out['back_steps'] = len(self.back)
        out['back_max'] = max((b for _, b in self.back), default=0.0)
        events = [(r[0], r[2], r[5]) for r in janky]
        out['events'] = sorted(events, key=lambda e: -e[1])
        return out


def back_steps(series, flights, ours=()):
    """The refreshes that stepped back against the motion before them: (time, px back), the
    BACK_WINDOW refreshes after each left out (one snap back counts once). A step over FLIGHT px
    is the game's move (left out) unless it follows one of `ours`, a frame that far off on no
    flight."""
    out, i = [], BACK_WINDOW + 1
    while i < len(series):
        t = series[i][3]
        f = bisect.bisect_right(flights, t) - 1
        o = bisect.bisect_right(ours, t) - 1
        mine = o >= 0 and t - ours[o] < FLIGHT_TIME
        steps = [step([p for _, p, _, _ in series[j - 1 : j + 1]], 1) for j in range(i - BACK_WINDOW, i + 1)]
        if (f >= 0 and t - flights[f] < FLIGHT_TIME) or any(abs(v[2]) > 0.5 or (norm(v) > FLIGHT and not mine) for v in steps):
            i += 1
            continue
        mean = [sum(v[d] for v in steps[:-1]) / BACK_WINDOW for d in range(2)]
        speed = norm(mean)
        along = (steps[-1][0] * mean[0] + steps[-1][1] * mean[1]) / speed if speed >= 1 else 0
        if along < -max(1.0, 0.1 * speed):
            out.append((t, -along))
            i += BACK_WINDOW
        i += 1
    return out


def analyse(pictures, period, game=False, keys=(), inputs=(), handovers=(), spans=(), limits=(), targets=()):
    series = refreshes(pictures, period, game)
    k = max(2, round(FIT / period))
    samples = Samples()

    # A frame FLIGHT px off on the game's flight is the game's move; on none (the flag known) ours.
    def games(h):
        i = bisect.bisect_right(targets, h[0]) - 1
        return h[3] != 0 or (i >= 0 and h[0] - targets[i] < TARGET_TIME)

    far = [h for h in handovers if h[1] >= FLIGHT]
    flights = sorted(h[0] for h in far if games(h))
    ours = sorted(h[0] for h in far if not games(h))
    samples.ours = len(ours)
    # Refreshes during an input's span and RESPONSE after it are the input's (its latency): the
    # ideal path may change its motion there, so no fit crosses them and they are not sampled. A
    # stop at the world's edge changes the motion at once too.
    edges = [(t, t) for t in edge_stops(pictures, sorted(limits), period)]
    zones = [(a, b + RESPONSE) for a, b in spans_of(inputs, list(spans) + edges)]
    starts = [z[0] for z in zones]
    segment, current, inside = [], 0, False
    for _, _, _, t in series:
        z = bisect.bisect_right(starts, t) - 1
        if z >= 0 and t <= zones[z][1]:
            segment.append(None)
            inside = True
            continue
        if inside:
            current += 1
            inside = False
        segment.append(current)
    pos = [p for _, p, _, _ in series]
    new = [c for _, _, c, _ in series]
    for a, b in bursts(series, period):
        for i in range(max(a, 1), b + 1):
            if segment[i] is None:
                continue
            t = series[i][3]
            f = bisect.bisect_right(flights, t) - 1
            if (f >= 0 and t - flights[f] < FLIGHT_TIME) or bisect.bisect_right(flights, t + FIT + period) > f + 1:
                samples.flights += 1
                continue
            ideal = fit(series, i, k, segment)
            if ideal is None:
                continue
            v = step(pos, i)
            speed = norm(ideal[1])
            dev = norm([v[d] - ideal[1][d] for d in range(3)])
            # A refresh that showed the last picture again while the motion went on around it: the
            # moves before and after it at least 0.5 px, the same way (not a stop and a new start).
            held = False
            if a < i < b and norm(v) < VISIBLE:
                before = next((step(pos, m) for m in range(i - 1, a - 1, -1) if norm(step(pos, m)) >= VISIBLE), None)
                after = next((step(pos, m) for m in range(i + 1, b + 1) if norm(step(pos, m)) >= VISIBLE), None)
                held = before is not None and after is not None and norm(before) >= 0.5 and norm(after) >= 0.5 and sum(x * y for x, y in zip(before, after)) > 0
            # A stall: this refresh or one of the two before got no new picture (the display missed
            # one, or the view held still, and the pictures after catch up), against path jank from
            # pictures each on time.
            stall = not all(new[max(0, i - 2) : i + 1])
            samples.add(t, dist(pos[i], ideal[0]), dev, speed, held, stall)
    samples.back = back_steps(series, flights, ours)
    # Each flight's start on its own: the view's largest step a refresh from the far frame through
    # the refreshes left out after it (FLIGHT_TIME) and a little more, and how many went over
    # FLIGHT_STEP px (a picture that far from the last reads as a jump, not a move).
    times = [t for _, _, _, t in series]
    begun = None
    for h in flights:
        if begun is not None and h - begun < TARGET_TIME:
            continue
        begun = h
        a, b = bisect.bisect_left(times, h - period), bisect.bisect_right(times, h + FLIGHT_TIME + FIT)
        steps = [norm(step(pos, i)) for i in range(max(a, 1), b)]
        if steps:
            samples.flight_starts.append((h, max(steps), sum(1 for v in steps if v > FLIGHT_STEP)))
    latencies = []
    times = [t for _, _, _, t in series]
    if keys:
        for t, (dx, dy) in keys:
            i = bisect.bisect_left(times, t)
            while i < len(series) and times[i] - t <= 0.5:
                if i > 0:
                    v = [series[i][1][d] - series[i - 1][1][d] for d in range(2)]
                    if v[0] * dx + v[1] * dy >= 0.5:
                        latencies.append(times[i] - t)
                        break
                i += 1
    else:
        for t in inputs:
            i = bisect.bisect_left(times, t)
            while i < len(series) and times[i] - t <= 0.5:
                if i > 1:
                    v = [series[i][1][d] - series[i - 1][1][d] for d in range(3)]
                    w = [series[i - 1][1][d] - series[i - 2][1][d] for d in range(3)]
                    if dist(v, w) >= 0.5:
                        latencies.append(times[i] - t)
                        break
                i += 1
    return samples, latencies, [h[0] for h in handovers]


def fmt(s, latencies=None):
    if not s.get('refreshes'):
        return 'no motion'
    text = (
        f"error p50 {s['error_p50']:.2f} / p99 {s['error_p99']:.1f} / max {s['error_max']:.0f} px, "
        f"jitter {s['jitter']:.0f} %, held {s['held']:.1f} %, jank {s['jank']:.1f} % (major {s['major']:.0f}/min; "
        f"path {s['jank_path']:.1f} %, {s['major_path']:.0f}/min; stall {s['jank_stall']:.1f} %, {s['major_stall']:.0f}/min), "
        f"back steps {s['back_steps']}" + (f" (worst {s['back_max']:.0f} px)" if s['back_steps'] else '')
    )
    if latencies:
        ms = [1000 * x for x in latencies]
        text += f", latency p50 {percentile(ms, 0.5):.0f} / p95 {percentile(ms, 0.95):.0f} ms ({len(ms)})"
    return text + f" over {s['seconds']:.1f} s of motion"


def presentation(path):
    """How DXGI presented the display thread's pictures over the run (the native display lines'
    `presented composed C, on an overlay plane O, neither N`): the share DWM composed, or None.
    Composed, the refresh times are DWM's and a picture misses about twice as often."""
    composed = shown = 0
    try:
        for line in open(path, errors='replace'):
            m = re.search(r'presented composed (\d+), on an overlay plane (\d+), neither (\d+)', line)
            if m:
                c, o, n = (int(g) for g in m.groups())
                composed += c
                shown += c + o + n
    except OSError:
        return None
    return composed / shown if shown else None


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    ap.add_argument('--trace')
    ap.add_argument('--log')
    ap.add_argument('--pans')
    ap.add_argument('--period', type=float)
    ap.add_argument('--drop-every', type=int, default=0)
    ap.add_argument('--worst', type=int, default=5)
    ap.add_argument('--json', action='store_true')
    a = ap.parse_args(argv)
    pictures, handovers, inputs, game, hz, limits, stats, presents = [], [], [], False, 0.0, [], [], []
    if a.trace:
        try:
            pictures, handovers, inputs = read_trace(a.trace, limits, stats, presents)
        except OSError:
            pass
    game_composed = None
    if not pictures and a.log:
        pictures, hz = read_game(a.log)
        game = True
        # With the smooth camera off in the sandbox, the launcher's O and R lines put each frame
        # on the refresh it showed at (name_presents), as the display thread's pictures.
        if presents and stats:
            game_composed = name_presents(pictures, presents)
    if not pictures:
        print('camera smoothness: no camera trace')
        return 1
    periods = sorted(p['period'] for p in pictures if 1e-3 < p['period'] < 1)
    paced = periods[len(periods) // 2] if periods else 0.0
    period = a.period or (paced if paced else 1 / hz if hz > 0 else 1 / 60)
    clock = None if a.period or (game and not presents) else display_clock(stats, paced)
    placed = 0
    if clock:
        period = clock
        placed = place(pictures, stats, clock)
    if a.drop_every > 0:
        moved = [i for i, p in enumerate(pictures) if p['moved']]
        drop = set(moved[a.drop_every - 1 :: a.drop_every])
        pictures = [p for i, p in enumerate(pictures) if i not in drop]
    keys, cases, spans, causes = read_pans(a.pans) if a.pans and os.path.exists(a.pans) else ([], [], [], [])
    targets = read_targets(a.log) if a.log and not game else []
    samples, latencies, handover_times = analyse(pictures, period, game, keys, inputs, handovers, spans, limits, targets)
    total = samples.summary(period)
    steady = None
    if a.pans and os.path.exists(a.pans):
        holds, buttons = read_holds(a.pans)
        flights = [h[0] for h in handovers if h[1] >= FLIGHT and h[3]] + (read_targets(a.log) if a.log else [])
        steady = steady_pans(refreshes(pictures, period, game), holds, buttons, sorted(flights), period)
    source = 'the game\'s frames' if game else 'the display thread'
    if a.json:
        total.pop('events', None)
        total['latency_p50'] = 1000 * percentile(latencies, 0.5) if latencies else None
        total['latency_p95'] = 1000 * percentile(latencies, 0.95) if latencies else None
        if causes:
            total['major_path_after'] = path_causes(samples, causes, period)
        if a.log and not game:
            total['composed'] = presentation(a.log)
        elif game_composed is not None:
            total['composed'] = game_composed
        if steady:
            total['steady_spread'], total['steady_uneven'], total['steady_refreshes'], total['steady_worst'] = steady
        if placed and not game:
            lags, never = screen_lag(pictures, period)
            total['screen_lag'] = {str(k): v for k, v in lags.items()}
            total['never_shown'] = never
        json.dump(
            {
                'source': source,
                'period': period,
                'paced_period': paced,
                'placed': placed,
                'flights': samples.flights,
                'own_far': samples.ours,
                'flight_starts': [{'time': t, 'peak': m, 'over': n} for t, m, n in samples.flight_starts],
                **total,
            },
            sys.stdout,
        )
        print()
        return 0
    left = f'; {samples.flights} refreshes after the game moved the camera left out' if samples.flights else ''
    if samples.ours:
        left += f'; {samples.ours} game frames {FLIGHT} px or more off on no flight counted'
    rate = f'{1 / period:.0f} Hz'
    if clock:
        rate = (
            f'{1 / period:.3f} Hz from the display, paced at {1 / paced:.3f} Hz, {100 * placed / max(1, len(pictures)):.0f} % of pictures placed'
            if paced
            else f'{1 / period:.3f} Hz from the display, {100 * placed / max(1, len(pictures)):.0f} % of pictures placed'
        )
    composed = game_composed if game else presentation(a.log) if a.log else None
    if composed is not None:
        rate += f', {100 * composed:.0f} % composed by DWM'
    print(f'camera smoothness ({source}, {rate}): {fmt(total, latencies)}{left}')
    if placed and not game:
        lags, never = screen_lag(pictures, period)
        print(
            '  screen: drawn to shown '
            + ', '.join(f"{k} refresh{'es' if k != 1 else ''} {100 * v:.0f} %" for k, v in lags.items() if v >= 0.005)
            + f'; {never} pictures never shown (a later one replaced them)'
        )
    if samples.flight_starts:
        peaks = sorted(f[1] for f in samples.flight_starts)
        print(
            f'  game flights: {len(peaks)}, largest step a refresh at their start {peaks[-1]:.0f} px'
            f' (median {peaks[len(peaks) // 2]:.0f}), {sum(f[2] for f in samples.flight_starts)} refreshes over {FLIGHT_STEP} px'
        )
    if placed and not game:
        late_draw, late_flip, pairs = refresh_misses(pictures, period, read_holds(a.pans)[1] if a.pans and os.path.exists(a.pans) else ())
        if pairs:
            minutes = pairs * period / 60
            print(
                f'  missed refreshes while moving: {(late_draw + late_flip) / minutes:.0f}/min'
                f' (late draw {late_draw / minutes:.0f}, late flip {late_flip / minutes:.0f}), one in {pairs / max(1, late_draw + late_flip):.0f}'
            )
    if steady:
        print(
            f'  steady pans: step spread {steady[0]:.0f} %, uneven {steady[1]:.1f} % of {steady[2]} refreshes'
            f' ({steady[2] * period:.1f} s), largest {steady[3]:.0f} px off the local mean'
        )
    if causes and samples.rows:
        after = path_causes(samples, causes, period)
        print('  major path jank after (/min): ' + ', '.join(f'{k} {v:.0f}' for k, v in after.items()))
    if cases:
        print(f"  {'case':12} {'error p99':>9} {'max':>5} {'jitter':>6} {'held':>5} {'jank':>6} {'major/min':>9} {'path':>6} {'stall':>6}")
        for name, start, end in cases:
            s = samples.within(start, end).summary(period)
            if not s.get('refreshes'):
                print(f'  {name:12} no motion')
                continue
            print(
                f"  {name:12} {s['error_p99']:7.1f} px {s['error_max']:5.0f} {s['jitter']:5.0f} % {s['held']:4.1f} {s['jank']:4.1f} % {s['major']:9.0f}"
                f" {s['jank_path']:4.1f} % {s['jank_stall']:4.1f} %"
            )
    if a.worst and total.get('events'):
        start = keys[0][0] if keys else (cases[0][1] if cases else samples.rows[0][0])
        worst = []
        for t, dev, stall in total['events'][: a.worst]:
            near = [h for h in handover_times if 0 <= t - h < 3 * period]
            worst.append(f"{t - start:.2f} s {dev:.0f} px{' (handover)' if near else ''}{' (stall)' if stall else ''}")
        print('  worst jank: ' + ', '.join(worst))
    return 0


if __name__ == '__main__':
    sys.exit(main())
