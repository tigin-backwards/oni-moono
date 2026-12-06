#!/usr/bin/env python3
"""Whether ONI saves are whole: the header's JSON reads, and the colony's compressed body (zlib,
after the header and KSerialization's type directory) decompresses to its end with its checksum
right and nothing after it. A save cut short, or one only its header was written to (Moono's
background-save before its write ends), fails. Not part of the product.

    scripts/save-intact.py SAVE...

One line a save, "intact PATH (N bytes, BODY bytes of colony)" or "BROKEN PATH: why"; exit 1 when
any is broken."""

import json
import struct
import sys
import zlib


def check(path):
    data = open(path, 'rb').read()
    if len(data) < 16:
        return f'{len(data)} bytes'
    _build, size, _version, compression = struct.unpack_from('<iiii', data, 0)
    try:
        info = json.loads(data[16 : 16 + size].decode('utf-8'))
    except (ValueError, UnicodeDecodeError) as e:
        return f'the header: {e}'
    rest = 16 + size
    if not compression:
        return (info.get('baseName'), len(data) - rest) if len(data) > rest else 'no body'
    # The body is the last thing in the file: the zlib stream that ends exactly there.
    at = data.find(b'\x78', rest)
    while at >= 0:
        if at + 1 < len(data) and (data[at] * 256 + data[at + 1]) % 31 == 0:
            d = zlib.decompressobj()
            try:
                body = d.decompress(data[at:])
                if d.eof and not d.unused_data:
                    return (info.get('baseName'), len(body))
            except zlib.error:
                pass
        at = data.find(b'\x78', at + 1)
    return 'no whole zlib body to the end of the file'


def main(paths):
    bad = 0
    for p in paths:
        try:
            r = check(p)
        except OSError as e:
            r = str(e)
        if isinstance(r, tuple):
            print(f'intact {p} ({len(open(p, "rb").read())} bytes, {r[1]} bytes of colony {r[0]})')
        else:
            print(f'BROKEN {p}: {r}')
            bad += 1
    return 1 if bad else 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
