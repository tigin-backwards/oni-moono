#!/usr/bin/env python3
"""Compares two devices' device scenes (the host's --device-scenes, src/OniMoono.Host/DeviceScenes.cs):
the reference device's pictures (OpenGL on Linux) against another's (Metal on macOS).

    device-scenes-compare.py REFERENCE_DIR NEW_DIR [--level N] [--fraction F] [--rgb]

Every PNG of REFERENCE_DIR must be in NEW_DIR with the same size; a pixel differs when a channel
(RGBA) differs by more than --level (default 4: blending and filtering round differently across
GPUs), and a scene fails when more than --fraction of its pixels differ (default 0.01: the edges of
diagonal triangles rasterize alike under both APIs' top-left rule, a few may not). --rgb leaves
alpha out (screen captures of two players, whose back buffers' alpha nothing shows). Prints a line
per scene and exits 1 on any failure. The standard library only (the PNGs are the engine's own
EncodeToPNG output: 8-bit RGBA or RGB, not interlaced)."""

import argparse
import os
import struct
import sys
import zlib


def read_png(path):
    with open(path, 'rb') as f:
        data = f.read()
    if data[:8] != b'\x89PNG\r\n\x1a\n':
        raise ValueError(f'{path}: not a PNG')
    pos, idat, width, height, kind = 8, b'', 0, 0, 0
    while pos < len(data):
        length, tag = struct.unpack('>I4s', data[pos : pos + 8])
        body = data[pos + 8 : pos + 8 + length]
        pos += 12 + length
        if tag == b'IHDR':
            width, height, depth, kind, _, _, interlace = struct.unpack('>IIBBBBB', body)
            if depth != 8 or kind not in (2, 6) or interlace:
                raise ValueError(f'{path}: depth {depth}, color type {kind}, interlace {interlace} not read')
        elif tag == b'IDAT':
            idat += body
        elif tag == b'IEND':
            break
    channels = 4 if kind == 6 else 3
    raw = zlib.decompress(idat)
    stride = width * channels
    rows, prev, at = [], bytearray(stride), 0
    for _ in range(height):
        filt = raw[at]
        line = bytearray(raw[at + 1 : at + 1 + stride])
        at += 1 + stride
        for i in range(stride):
            a = line[i - channels] if i >= channels else 0
            b = prev[i]
            c = prev[i - channels] if i >= channels else 0
            if filt == 1:
                line[i] = (line[i] + a) & 255
            elif filt == 2:
                line[i] = (line[i] + b) & 255
            elif filt == 3:
                line[i] = (line[i] + (a + b) // 2) & 255
            elif filt == 4:
                p = a + b - c
                pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                line[i] = (line[i] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
        rows.append(bytes(line) if channels == 4 else bytes(v for px in range(width) for v in (*line[px * 3 : px * 3 + 3], 255)))
        prev = line
    return width, height, rows


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('reference')
    parser.add_argument('new')
    parser.add_argument('--level', type=int, default=4)
    parser.add_argument('--fraction', type=float, default=0.01)
    parser.add_argument('--rgb', action='store_true', help='compare the color channels only')
    args = parser.parse_args()
    names = sorted(n for n in os.listdir(args.reference) if n.endswith('.png'))
    if not names:
        print(f'device-scenes-compare: no pictures in {args.reference}')
        return 1
    failed = 0
    channels = 3 if args.rgb else 4
    for name in names:
        other = os.path.join(args.new, name)
        if not os.path.exists(other):
            print(f'  FAIL {name}: missing from {args.new}')
            failed += 1
            continue
        w, h, a = read_png(os.path.join(args.reference, name))
        w2, h2, b = read_png(other)
        if (w, h) != (w2, h2):
            print(f'  FAIL {name}: {w2}x{h2}, the reference {w}x{h}')
            failed += 1
            continue
        differing, largest, first = 0, 0, None
        for y in range(h):
            ra, rb = a[y], b[y]
            for x in range(w):
                d = max(abs(ra[x * 4 + c] - rb[x * 4 + c]) for c in range(channels))
                largest = max(largest, d)
                if d > args.level:
                    differing += 1
                    if first is None:
                        # Rows from the top, as the PNG stores them.
                        first = (x, y, tuple(ra[x * 4 : x * 4 + 4]), tuple(rb[x * 4 : x * 4 + 4]))
        share = differing / (w * h)
        ok = share <= args.fraction
        failed += not ok
        detail = f', first at ({first[0]}, {first[1]} from the top): {first[3]}, the reference {first[2]}' if first else ''
        print(
            f'  {"ok  " if ok else "FAIL"} {name}: {differing} of {w * h} pixels differ by more than {args.level} ({share:.2%}), largest difference {largest}{detail}'
        )
    print(f'device-scenes-compare: {len(names) - failed} of {len(names)} scenes within the tolerance')
    return 1 if failed else 0


if __name__ == '__main__':
    sys.exit(main())
