#!/usr/bin/env python3
"""Compares two frozen game folders (an update's "Changed files" step, docs/GAME-UPDATES.md):
the files added, removed, unchanged and changed, by relative path and SHA-256, the
`.DepotDownloader` folder left out.

    python3 -I scripts/build-diff.py OLD_DIR NEW_DIR [--json OUT]
    python3 -I scripts/build-diff.py --image-hash FILE...

A changed PE file (.exe or .dll) whose Authenticode image hash is the same in both folders is
"re-signed": only its signature (the certificate table, the header's CheckSum and certificate
entry) differs, so it counts as unchanged. The image hash is PeImageHash.cs's
(src/OniMoono.Host/GameTweaks), with its refusal: a certificate table anywhere but the end of
the file, past the sections, makes the file "changed". PeImageHashTests.PythonAgrees runs
--image-hash on the files it hashes and compares.

--json writes the lists (and each changed file's sizes) to OUT, "-" for stdout.
"""

import argparse
import hashlib
import json
import os
import re
import struct
import sys

SKIP_DIRS = (".DepotDownloader",)
PE_SUFFIXES = (".exe", ".dll")


def is_pe(data):
    """Whether the bytes start as a PE image does (MZ, then PE\\0\\0 where e_lfanew says)."""
    if len(data) < 0x40 or data[:2] != b"MZ":
        return False
    pe = struct.unpack_from("<i", data, 0x3C)[0]
    return 0 < pe <= len(data) - 4 and data[pe : pe + 4] == b"PE\0\0"


def image_hash(data):
    """The Authenticode image hash (SHA-256, lowercase hex) of a PE file's bytes, as
    PeImageHash.Compute has it. ValueError when the file is no well-formed PE image or its
    certificate entry points anywhere but the end of the file, past the sections."""
    if not is_pe(data):
        raise ValueError("not a PE image")
    u16 = lambda at: struct.unpack_from("<H", data, at)[0]
    u32 = lambda at: struct.unpack_from("<I", data, at)[0]
    pe = struct.unpack_from("<i", data, 0x3C)[0]
    optional = pe + 24
    if optional + 2 > len(data):
        raise ValueError("truncated PE header")
    sections = u16(pe + 6)
    optional_size = u16(pe + 20)
    magic = u16(optional)
    if magic == 0x10B:
        directories = optional + 96
    elif magic == 0x20B:
        directories = optional + 112
    else:
        raise ValueError(f"unknown optional header magic 0x{magic:X}")
    checksum = optional + 64
    security = directories + 4 * 8
    if security + 8 > optional + optional_size or u32(directories - 4) <= 4:
        raise ValueError("no certificate table entry")
    headers = u32(optional + 60)
    table = optional + optional_size + 40 * sections
    if table > headers or headers > len(data):
        raise ValueError("the headers run past their size or the file")

    image_end = headers
    for i in range(sections):
        s = optional + optional_size + 40 * i
        size, at = u32(s + 16), u32(s + 20)
        if size == 0:
            continue
        if at + size > len(data):
            raise ValueError(f"section {i} runs past the file")
        image_end = max(image_end, at + size)

    certificates, certificates_size = u32(security), u32(security + 4)
    end = len(data)
    if certificates_size != 0:
        if certificates < image_end or certificates + certificates_size != len(data):
            raise ValueError("the certificate table is not at the end of the file, past the sections")
        end = certificates

    view = memoryview(data)
    h = hashlib.sha256()
    h.update(view[:checksum])
    h.update(view[checksum + 4 : security])
    h.update(view[security + 8 : end])
    if certificates_size == 0 and end % 8 != 0:
        h.update(bytes(8 - end % 8))
    return h.hexdigest()


class Pe:
    """A PE file's layout: its headers' offsets, sections and data directories."""

    def __init__(self, data):
        if not is_pe(data):
            raise ValueError("not a PE image")
        self.data = data
        pe = struct.unpack_from("<i", data, 0x3C)[0]
        self.coff = pe + 4
        self.optional = optional = pe + 24
        count, optional_size = struct.unpack_from("<HH", data, pe + 6)[0], struct.unpack_from("<H", data, pe + 20)[0]
        magic = struct.unpack_from("<H", data, optional)[0]
        if magic not in (0x10B, 0x20B):
            raise ValueError(f"unknown optional header magic 0x{magic:X}")
        self.directories = optional + (96 if magic == 0x10B else 112)
        n = min(struct.unpack_from("<I", data, self.directories - 4)[0], 16)
        self.dirs = [struct.unpack_from("<II", data, self.directories + 8 * i) for i in range(n)]
        self.sections = []
        for i in range(count):
            s = optional + optional_size + 40 * i
            name = data[s : s + 8].rstrip(b"\0").decode("latin-1")
            vsize, va, rsize, raw = struct.unpack_from("<IIII", data, s + 8)
            self.sections.append((name, va, max(vsize, rsize), raw, rsize))

    def offset(self, rva):
        """The file offset of an RVA, or None."""
        for _, va, vsize, raw, rsize in self.sections:
            if va <= rva < va + vsize:
                return raw + rva - va if rva - va < rsize else None
        return rva if rva < len(self.data) and (not self.sections or rva < self.sections[0][1]) else None

    def directory(self, index):
        """(file offset, size) of data directory `index`, or None."""
        if index >= len(self.dirs) or self.dirs[index][0] == 0:
            return None
        at = self.offset(self.dirs[index][0])
        return None if at is None else (at, self.dirs[index][1])

    def section_ranges(self):
        """{name: (file offset, size)} of each section with raw data."""
        return {name: (raw, rsize) for name, _, _, raw, rsize in self.sections if rsize}


def _zero(buf, at, n):
    if 0 <= at and at + n <= len(buf):
        buf[at : at + n] = bytes(n)


VERSION_STRINGS = ("FileVersion", "ProductVersion")


def _version_info(buf, at, end):
    """Zeroes a VS_VERSIONINFO tree's build values: VS_FIXEDFILEINFO's file and product versions
    and dates, and the FileVersion and ProductVersion strings."""
    while at + 6 <= end:
        length, value_length, kind = struct.unpack_from("<HHH", buf, at)
        if length < 6 or at + length > end:
            return
        key_end = at + 6
        while key_end + 2 <= at + length and buf[key_end : key_end + 2] != b"\0\0":
            key_end += 2
        key = bytes(buf[at + 6 : key_end]).decode("utf-16-le", "replace")
        value = (key_end + 2 + 3) & ~3
        value_bytes = value_length * (2 if kind == 1 else 1)
        if key == "VS_VERSION_INFO" and value_bytes >= 52 and struct.unpack_from("<I", buf, value)[0] == 0xFEEF04BD:
            _zero(buf, value + 8, 16)  # dwFileVersionMS/LS, dwProductVersionMS/LS
            _zero(buf, value + 44, 8)  # dwFileDateMS/LS
        elif key in VERSION_STRINGS and kind == 1:
            _zero(buf, value, min(value_bytes, at + length - value))
        children = (value + value_bytes + 3) & ~3
        if key in ("VS_VERSION_INFO", "StringFileInfo") or (len(key) == 8 and all(c in "0123456789abcdefABCDEF" for c in key)):
            _version_info(buf, children, at + length)
        at = (at + length + 3) & ~3


def _resources(pe, buf, base, at, depth, version):
    """Zeroes the TimeDateStamp of each resource directory under `at` and the version resource's
    build values (type 16, RT_VERSION)."""
    if depth > 3 or at + 16 > len(buf):
        return
    _zero(buf, at + 4, 4)
    named, ids = struct.unpack_from("<HH", buf, at + 12)
    for i in range(named + ids):
        e = at + 16 + 8 * i
        if e + 8 > len(buf):
            return
        name, target = struct.unpack_from("<II", buf, e)
        is_version = version or (depth == 0 and name == 16)
        if target & 0x80000000:
            _resources(pe, buf, base, base + (target & 0x7FFFFFFF), depth + 1, is_version)
        elif is_version and base + target + 16 <= len(buf):
            rva, size = struct.unpack_from("<II", buf, base + target)
            data = pe.offset(rva)
            if data is not None:
                _version_info(buf, data, min(data + size, len(buf)))


def build_numbers(*values):
    """The build-number spellings normalization replaces, longest first: ASCII, UTF-16LE and a
    little-endian 32-bit integer (SimDLL.dll returns its build number from a `mov eax, imm32`)."""
    out = []
    for v in values:
        if v:
            out += [v.encode(), v.encode("utf-16-le"), struct.pack("<I", int(v))]
    return sorted(set(out), key=len, reverse=True)


def replace_numbers(buf, numbers):
    for n in numbers:
        start = 0
        while (i := buf.find(n, start)) >= 0:
            buf[i : i + len(n)] = b"#" * len(n)
            start = i + len(n)


def normalize_pe(data, numbers):
    """The PE file's bytes with its build noise zeroed: the COFF and debug, export, import and
    resource time stamps, the CheckSum, the certificate entry and table, the CodeView record's
    GUID, age and PDB path (and a REPRO entry's hash), the version resource's file and product
    versions, and the build numbers. Returns (bytes, Pe)."""
    pe = Pe(data)
    buf = bytearray(data)
    _zero(buf, pe.coff + 4, 4)  # COFF TimeDateStamp
    _zero(buf, pe.optional + 64, 4)  # CheckSum
    if len(pe.dirs) > 4:
        cert, size = pe.dirs[4]
        _zero(buf, pe.directories + 32, 8)
        if size and cert + size == len(buf):
            del buf[cert:]
    buf += bytes(-len(buf) % 8)  # as a signing tool pads before the table
    if (d := pe.directory(0)) is not None:  # export directory
        _zero(buf, d[0] + 4, 4)
    if (d := pe.directory(1)) is not None:  # import descriptors
        at = d[0]
        while at + 20 <= len(buf) and any(buf[at : at + 20]):
            _zero(buf, at + 4, 4)
            at += 20
    if (d := pe.directory(2)) is not None:  # resources
        _resources(pe, buf, d[0], d[0], 0, False)
    if (d := pe.directory(6)) is not None:  # debug directory
        for at in range(d[0], min(d[0] + d[1], len(buf) - 27), 28):
            _zero(buf, at + 4, 4)
            kind, size, _, raw = struct.unpack_from("<IIII", buf, at + 12)
            if kind == 2 and buf[raw : raw + 4] == b"RSDS":  # CodeView: GUID, age, PDB path
                _zero(buf, raw + 4, min(size, len(buf) - raw) - 4)
            elif kind == 16:  # REPRO: the build's hash
                _zero(buf, raw, min(size, len(buf) - raw))
    replace_numbers(buf, numbers)
    return bytes(buf), pe


def is_elf(data):
    return data[:4] == b"\x7fELF" and len(data) >= 0x34 and data[4] in (1, 2) and data[5] == 1


def elf_sections(data):
    """{name: (file offset, size, type)} of a little-endian ELF file's sections."""
    wide = data[4] == 2
    if wide:
        (shoff,) = struct.unpack_from("<Q", data, 0x28)
        shentsize, shnum, shstrndx = struct.unpack_from("<HHH", data, 0x3A)
    else:
        (shoff,) = struct.unpack_from("<I", data, 0x20)
        shentsize, shnum, shstrndx = struct.unpack_from("<HHH", data, 0x2E)
    if not shoff or shoff + shentsize * shnum > len(data) or shstrndx >= shnum:
        raise ValueError("no section headers")

    def header(i):
        at = shoff + i * shentsize
        if wide:
            name, kind, _, _, off, size = struct.unpack_from("<IIQQQQ", data, at)
        else:
            name, kind, _, _, off, size = struct.unpack_from("<IIIIII", data, at)
        return name, kind, off, size

    _, _, stroff, _ = header(shstrndx)
    out = {}
    for i in range(1, shnum):
        name, kind, off, size = header(i)
        end = data.index(b"\0", stroff + name)
        out[data[stroff + name : end].decode("latin-1")] = (off, size if kind != 8 else 0, kind)  # SHT_NOBITS: no bytes
    return out


def normalize_elf(data, numbers):
    """The ELF file's bytes with the .note.gnu.build-id contents zeroed and the build numbers
    replaced. Returns (bytes, {section: (offset, size)})."""
    sections = elf_sections(data)
    buf = bytearray(data)
    if ".note.gnu.build-id" in sections:
        off, size, _ = sections[".note.gnu.build-id"]
        _zero(buf, off, size)
    replace_numbers(buf, numbers)
    return bytes(buf), {name: (off, size) for name, (off, size, _) in sections.items() if size}


def _ranges(a, b, base=0, limit=12):
    """The differing byte ranges of two equal-length byte strings: [(start, length)]."""
    out, i, n = [], 0, len(a)
    while i < n and len(out) < limit:
        if a[i] != b[i]:
            j = i
            while j < n and a[j] != b[j]:
                j += 1
            out.append((base + i, j - i))
            i = j
        else:
            i += 1
    return out


def _difference(x, y, base):
    """How two versions of a section differ: their sizes, the span from the first differing byte
    to the last (by common prefix and suffix, so an insertion is its own size, not a shift of
    everything after it), and for equal sizes the differing bytes and their ranges."""
    n = min(len(x), len(y))
    prefix = 0
    while prefix < n and x[prefix] == y[prefix]:
        prefix += 1
    suffix = 0
    while suffix < n - prefix and x[-1 - suffix] == y[-1 - suffix]:
        suffix += 1
    out = {"old_size": len(x), "new_size": len(y), "span_at": base + prefix, "old_span": len(x) - prefix - suffix, "new_span": len(y) - prefix - suffix}
    if len(x) == len(y):
        out["bytes_differ"] = sum(1 for i in range(prefix, len(x) - suffix) if x[i] != y[i])
        out["ranges"] = _ranges(x[prefix : len(x) - suffix], y[prefix : len(y) - suffix], base + prefix)
    return out


def _outside(data, sections):
    """The bytes of no section (headers, overlay, ELF section table), concatenated."""
    out, at = bytearray(), 0
    for o, size in sorted(sections.values()):
        if o > at:
            out += data[at:o]
        at = max(at, o + size)
    return bytes(out + data[at:])


def compare_binary(old, new, numbers):
    """Two native or managed binaries (PE or ELF) whose image differs: ("rebuilt", None) when
    equal after normalization, else ("data", detail) when .text is the same and ("code", detail)
    when it is not. None when they are neither PE nor ELF."""
    if is_pe(old) and is_pe(new):
        (a, pa), (b, pb) = normalize_pe(old, numbers), normalize_pe(new, numbers)
        sa, sb = pa.section_ranges(), pb.section_ranges()
    elif is_elf(old) and is_elf(new):
        (a, sa), (b, sb) = normalize_elf(old, numbers), normalize_elf(new, numbers)
    else:
        return None
    if a == b:
        return "rebuilt", None
    sections = {}
    for name in sorted(set(sa) | set(sb)):
        x = a[sa[name][0] : sa[name][0] + sa[name][1]] if name in sa else b""
        y = b[sb[name][0] : sb[name][0] + sb[name][1]] if name in sb else b""
        if x != y:
            sections[name] = _difference(x, y, sa.get(name, sb.get(name))[0])
    oa, ob = _outside(a, sa), _outside(b, sb)
    if oa != ob:
        sections["(outside the sections)"] = _difference(oa, ob, 0)
    code = ".text" in sections or not (".text" in sa or ".text" in sb)
    return ("code" if code else "data"), sections


def files(root):
    """{relative path with '/': absolute path} of every file under root, .DepotDownloader left out."""
    found = {}
    for here, dirs, names in os.walk(root):
        dirs[:] = sorted(d for d in dirs if d not in SKIP_DIRS)
        for name in names:
            path = os.path.join(here, name)
            found[os.path.relpath(path, root).replace(os.sep, "/")] = path
    return found


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def read(path):
    with open(path, "rb") as f:
        return f.read()


NATIVE_SUFFIXES = PE_SUFFIXES + (".so",)
KINDS = {"rebuilt": "rebuilt, same code", "data": "data/layout changed, code same", "code": "code changed"}


def classify(old_path, new_path, numbers):
    """("unchanged" | "resigned" | "rebuilt" | "changed", detail) of one file in both folders.
    A changed file's detail is {"kind": ..., "why": ..., "sections": ...} as far as known."""
    if os.path.getsize(old_path) == os.path.getsize(new_path) and sha256(old_path) == sha256(new_path):
        return "unchanged", None
    name = old_path.lower()
    if not (name.endswith(NATIVE_SUFFIXES) or ".so." in os.path.basename(name)):
        return "changed", {}
    old, new = read(old_path), read(new_path)
    detail = {}
    if is_pe(old) and is_pe(new):
        try:
            if image_hash(old) == image_hash(new):
                return "resigned", None
        except ValueError as e:
            detail["why"] = f"no image hash: {e}"
    try:
        found = compare_binary(old, new, numbers)
    except (ValueError, struct.error) as e:
        detail["why"] = f"not normalized: {e}"
        return "changed", detail
    if found is None:
        return "changed", detail
    kind, sections = found
    if kind == "rebuilt":
        return "rebuilt", None
    detail["kind"] = KINDS[kind]
    detail["sections"] = sections
    return "changed", detail


def build_number(path):
    """The last run of 6 or more digits in a folder's name (oni-win-766087: 766087), or None."""
    found = re.findall(r"\d{6,}", os.path.basename(os.path.normpath(path)))
    return found[-1] if found else None


def diff(old_dir, new_dir, builds=None):
    builds = builds or (build_number(old_dir), build_number(new_dir))
    numbers = build_numbers(*builds)
    old, new = files(old_dir), files(new_dir)
    result = {
        "old": old_dir,
        "new": new_dir,
        "builds": list(builds),
        "added": sorted(set(new) - set(old)),
        "removed": sorted(set(old) - set(new)),
        "unchanged": [],
        "resigned": [],
        "rebuilt": [],
        "changed": [],
    }
    for rel in sorted(set(old) & set(new)):
        kind, detail = classify(old[rel], new[rel], numbers)
        if kind == "changed":
            result["changed"].append({"path": rel, "old_size": os.path.getsize(old[rel]), "new_size": os.path.getsize(new[rel]), **detail})
        else:
            result[kind].append(rel)
    return result


def describe(c):
    text = f"{c['path']}  [{c['old_size']} -> {c['new_size']} bytes"
    if "kind" in c:
        text += f"; {c['kind']}"
    if "why" in c:
        text += f"; {c['why']}"
    text += "]"
    for name, s in (c.get("sections") or {}).items():
        if s["old_size"] == s["new_size"]:
            text += f"\n      {name}: {s['bytes_differ']} bytes differ"
            if s.get("ranges"):
                text += " at " + ", ".join(f"0x{o:X}+{n}" for o, n in s["ranges"])
        else:
            text += f"\n      {name}: {s['old_size']} -> {s['new_size']} bytes; differs over {s['old_span']} -> {s['new_span']} bytes from 0x{s['span_at']:X}"
    return text


def summary(r):
    lines = [
        f"{r['old']} -> {r['new']} (build numbers replaced: {', '.join(b for b in r['builds'] if b) or 'none'})",
        f"  {len(r['unchanged'])} unchanged, {len(r['resigned'])} re-signed only and {len(r['rebuilt'])} rebuilt "
        f"with the same code (both counted as unchanged), {len(r['changed'])} changed, "
        f"{len(r['added'])} added, {len(r['removed'])} removed",
    ]

    def block(title, items):
        if items:
            lines.append(f"{title} ({len(items)}):")
            lines.extend(f"  {i}" for i in items)

    block("Changed", [describe(c) for c in r["changed"]])
    block("Added", r["added"])
    block("Removed", r["removed"])
    block("Rebuilt, same code", r["rebuilt"])
    block("Re-signed only", r["resigned"])
    return "\n".join(lines)


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0], formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("paths", nargs="+", metavar="PATH")
    p.add_argument("--json", metavar="OUT", help='write the result as JSON to OUT ("-" for stdout)')
    p.add_argument("--builds", nargs=2, metavar=("OLD", "NEW"), help="the build numbers to replace (default: from the folders' names)")
    p.add_argument("--image-hash", action="store_true", help="print each FILE's image hash (or the refusal) instead")
    a = p.parse_args(argv)
    if a.image_hash:
        for path in a.paths:
            try:
                print(f"{image_hash(read(path))} {path}")
            except ValueError as e:
                print(f"refused ({e}) {path}")
        return 0
    if len(a.paths) != 2 or not all(os.path.isdir(d) for d in a.paths):
        p.error("give two game folders: OLD_DIR NEW_DIR")
    r = diff(*a.paths, builds=a.builds)
    if a.json == "-":
        json.dump(r, sys.stdout, indent=1)
        print()
        return 0
    print(summary(r))
    if a.json:
        with open(a.json, "w") as f:
            json.dump(r, f, indent=1)
    return 0


if __name__ == "__main__":
    sys.exit(main())
