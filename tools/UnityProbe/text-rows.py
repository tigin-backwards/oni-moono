#!/usr/bin/env python3
"""text-rows.py ORIGINAL.log... -- OURS.log... [--write FILE] [--every GROUP=N]...

Compares how both players lay out the texts of PROBE_RANDOM_ONLY=texttags, tagtexts, textone and
textcommon, and prints what differs. --write makes TestData/tmp-measured.tsv.gz, the rows of
TmpMeasuredTests: the original's, where ours are the same."""

import gzip
import re
import sys

GROUPS = {"tagtexts": "tags", "texttags": "values", "textone": "one", "textcommon": "common"}
FIELDS = ["chars", "size", "line", "origin", "advance", "baseline", "quad", "drawn", "links", "preferred"]


def load(paths):
    rows = {}
    for path in paths:
        for line in open(path, errors="replace"):
            m = re.search(r"AG random (\S+) (\d+) (.*)$", line.rstrip("\n"))
            if not m or m[1] not in GROUPS or " | counts=" not in m[3]:
                continue
            at = re.search(r" \| (set|counts)=", m[3]).start()
            row = dict(x.partition("=")[::2] for x in m[3][at + 3 :].split(" | "))
            row["text"] = m[3][5:at]
            row["line"] = re.sub(r"\.\d+", "", row["line"])
            rows[GROUPS[m[1]], int(m[2])] = row
    return rows


def rounded(s):
    def one(m):
        v = ("%.3f" % float(m[0])).rstrip("0").rstrip(".")
        return "0" if v in ("-0", "") else v

    return re.sub(r"-?\d+\.\d+(?:[eE][-+]?\d+)?", one, s)


def same(a, b):
    a, b = re.split("[ ,]", a), re.split("[ ,]", b)
    if len(a) != len(b):
        return False
    for x, y in zip(a, b):
        if x == y:
            continue
        try:
            if abs(float(x) - float(y)) > max(0.004, 2e-5 * abs(float(x))):
                return False
        except ValueError:
            return False
    return True


def plain(s):
    """The text the probe shows as {a} for a line feed and {6f22} for a character."""
    return re.sub(r"\{([0-9a-f]+)\}", lambda m: {"a": "\\n", "d": "\\r"}.get(m[1], chr(int(m[1], 16))), s)


def main(args):
    write, every = None, {}
    while "--write" in args:
        i = args.index("--write")
        write = args[i + 1]
        del args[i : i + 2]
    while "--every" in args:
        i = args.index("--every")
        group, n = args[i + 1].split("=")
        every[group] = int(n)
        del args[i : i + 2]
    cut = args.index("--")
    original, ours = load(args[:cut]), load(args[cut + 1 :])
    out, count = [], {}
    for key in sorted(original):
        o, u = original[key], ours.get(key)
        if u is None:
            continue
        seen = count.setdefault(key[0], [0, 0])
        wrong = [f for f in FIELDS if not same(rounded(o[f]), rounded(u[f]))]
        if wrong:
            seen[1] += 1
            print(f"{key[0]} {key[1]} {o['text'][:160]} [{o['setup']}]")
            for f in wrong[:2]:
                print(f"    {f}\n      player {o[f][:200]}\n      ours   {u[f][:200]}")
            continue
        seen[0] += 1
        if seen[0] % every.get(key[0], 1) == 0:
            setup = o["setup"] + (",alpha=153" if key[0] == "tags" else "")
            out.append("\t".join([key[0], plain(o["text"]), setup] + [rounded(o[f]) for f in FIELDS]))
    for group, (good, bad) in count.items():
        print(f"{group}: {good} the same, {bad} different")
    if write:
        with open(write, "wb") as f, gzip.GzipFile(filename="", mode="wb", fileobj=f, mtime=0) as z:
            z.write(("\n".join(out) + "\n").encode())


main(sys.argv[1:])
