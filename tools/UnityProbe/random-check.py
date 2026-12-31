#!/usr/bin/env python3
"""Compares two players' random calls (tools/UnityProbe/RandomCalls.cs, "AG random NAME SEED ...").
  random-check.py ORIGINAL OURS [NAME...]
Numbers may differ by 1e-4 of their size (or 1e-5): a sum of floats rounds differently. Prints, for
each function, how many calls differ and the first few of them, cut to where they part."""

import re, sys

NUMBER = re.compile(r'-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?|-?NaN|-?Infinity|∞')


def calls(path):
    out = {}
    for line in open(path, encoding='utf-8', errors='replace'):
        m = re.search(r'AG random (\S+) (\d+) (.*)$', line.rstrip('\n'))
        if m:
            out[m.group(1), int(m.group(2))] = m.group(3)
    return out


def near(a, b):
    if a == b:
        return True
    try:
        x, y = float(a), float(b)
    except ValueError:
        return False
    if x != x or y != y:
        return x != x and y != y
    return abs(x - y) <= max(1e-5, 1e-4 * max(abs(x), abs(y)))


def parting(a, b):
    """Where two results part: the character in each, or None. A part one player lacks
    (MISSING) is only counted."""
    if 'MISSING' in b:
        x, y = a.split(' , '), b.split(' , ')
        return None if len(x) == len(y) and all(v == 'MISSING' or parting(u, v) is None for u, v in zip(x, y)) else (0, 0)
    p, q = list(NUMBER.finditer(a)), list(NUMBER.finditer(b))
    if NUMBER.sub('#', a) != NUMBER.sub('#', b):
        i = next((i for i, (x, y) in enumerate(zip(a, b)) if x != y), min(len(a), len(b)))
        for x, y in zip(p, q):
            if not near(x.group(), y.group()):
                return x.start(), y.start()
        return i, i
    return next(((x.start(), y.start()) for x, y in zip(p, q) if not near(x.group(), y.group())), None)


a, b, names = calls(sys.argv[1]), calls(sys.argv[2]), sys.argv[3:]
bad = 0
for name in dict.fromkeys(k[0] for k in list(a) + list(b)):
    if names and name not in names:
        continue
    keys = [k for k in dict.fromkeys(list(a) + list(b)) if k[0] == name]
    found = [(k, p) for k in keys if (p := (0, 0) if k not in a or k not in b else parting(a[k], b[k]))]
    lacks = sum('MISSING' in b.get(k, '') for k in keys)
    print(f'{name}: {len(keys)} calls, {len(found) or "none"} differ' + (f', {lacks} with a member ours lacks' if lacks else ''))
    for k, (i, j) in found[: 60 if names else 3]:
        print(f'  {k[1]} original …{a.get(k, "missing")[max(0, i - 60) : i + 100]}\n  {k[1]} ours     …{b.get(k, "missing")[max(0, j - 60) : j + 100]}')
    bad += len(found)
sys.exit(1 if bad else 0)
