"""Method names from a .NET assembly's metadata (ECMA-335 II.22-24), read as bytes: SOS names a
method of a minidump's JIT-compiled code only by its token when the dump lacks the module's
metadata, and the game's own Assembly-CSharp.dll turns the token back into Type.Method."""

import struct

# The tables' columns in order: 'h' or 'i' (2 or 4 bytes), 'S', 'G', 'B' (a heap's index), a table's
# number (an index into that table) or a coded index's name.
SCHEMA = {
    0x00: ('h', 'S', 'G', 'G', 'G'),
    0x01: ('ResolutionScope', 'S', 'S'),
    0x02: ('i', 'S', 'S', 'TypeDefOrRef', 0x04, 0x06),
    0x03: (0x04,),
    0x04: ('h', 'S', 'B'),
    0x05: (0x06,),
    0x06: ('i', 'h', 'h', 'S', 'B', 0x08),
    0x07: (0x08,),
    0x08: ('h', 'h', 'S'),
    0x09: (0x02, 'TypeDefOrRef'),
    0x0A: ('MemberRefParent', 'S', 'B'),
    0x0B: ('h', 'HasConstant', 'B'),
    0x0C: ('HasCustomAttribute', 'CustomAttributeType', 'B'),
    0x0D: ('HasFieldMarshal', 'B'),
    0x0E: ('h', 'HasDeclSecurity', 'B'),
    0x0F: ('h', 'i', 0x02),
    0x10: ('i', 0x04),
    0x11: ('B',),
    0x12: (0x02, 0x14),
    0x13: (0x14,),
    0x14: ('h', 'S', 'TypeDefOrRef'),
    0x15: (0x02, 0x17),
    0x16: (0x17,),
    0x17: ('h', 'S', 'B'),
    0x18: ('h', 0x06, 'HasSemantics'),
    0x19: (0x02, 'MethodDefOrRef', 'MethodDefOrRef'),
    0x1A: ('S',),
    0x1B: ('B',),
    0x1C: ('h', 'MemberForwarded', 'S', 0x1A),
    0x1D: ('i', 0x04),
    0x1E: ('i', 'i'),
    0x1F: ('i',),
    0x20: ('i', 'h', 'h', 'h', 'h', 'i', 'B', 'S', 'S'),
    0x21: ('i',),
    0x22: ('i', 'i', 'i'),
    0x23: ('h', 'h', 'h', 'h', 'i', 'B', 'S', 'S', 'B'),
    0x24: ('i', 0x23),
    0x25: ('i', 'i', 'i', 0x23),
    0x26: ('i', 'S', 'B'),
    0x27: ('i', 'i', 'S', 'S', 'Implementation'),
    0x28: ('i', 'i', 'S', 'Implementation'),
    0x29: (0x02, 0x02),
    0x2A: ('h', 'h', 'TypeOrMethodDef', 'S'),
    0x2B: ('MethodDefOrRef', 'B'),
    0x2C: (0x2A, 'TypeDefOrRef'),
}
CODED = {
    'TypeDefOrRef': (0x02, 0x01, 0x1B),
    'HasConstant': (0x04, 0x08, 0x17),
    'HasCustomAttribute': (0x06, 0x04, 0x01, 0x02, 0x08, 0x09, 0x0A, 0x00, 0x0E, 0x17, 0x14, 0x11, 0x1A, 0x1B, 0x20, 0x23, 0x26, 0x27, 0x28, 0x2A, 0x2C, 0x2B),
    'HasFieldMarshal': (0x04, 0x08),
    'HasDeclSecurity': (0x02, 0x06, 0x20),
    'MemberRefParent': (0x02, 0x01, 0x1A, 0x06, 0x1B),
    'HasSemantics': (0x14, 0x17),
    'MethodDefOrRef': (0x06, 0x0A),
    'MemberForwarded': (0x04, 0x06),
    'Implementation': (0x26, 0x23, 0x27),
    'CustomAttributeType': (None, None, 0x06, 0x0A, None),
    'ResolutionScope': (0x00, 0x1A, 0x23, 0x01),
    'TypeOrMethodDef': (0x02, 0x06),
}


def metadata(data):
    """{stream name: bytes} of the assembly DATA's metadata."""
    pe = struct.unpack_from('<I', data, 0x3C)[0]
    if data[pe : pe + 4] != b'PE\0\0':
        raise ValueError('not a PE file')
    sections, opt_size = struct.unpack_from('<H12xH', data, pe + 6)
    opt = pe + 24
    magic = struct.unpack_from('<H', data, opt)[0]
    cli_rva = struct.unpack_from('<I', data, opt + (224 if magic == 0x20B else 208))[0]
    table = [struct.unpack_from('<IIII', data, opt + opt_size + 40 * i + 8) for i in range(sections)]

    def offset(rva):
        for vsize, va, raw_size, raw in table:
            if va <= rva < va + max(vsize, raw_size):
                return rva - va + raw
        raise ValueError(f'RVA 0x{rva:x} in no section')

    if not cli_rva:
        raise ValueError('no CLI header')
    root = offset(struct.unpack_from('<I', data, offset(cli_rva) + 8)[0])
    if data[root : root + 4] != b'BSJB':
        raise ValueError('no metadata root')
    version_len = struct.unpack_from('<I', data, root + 12)[0]
    pos = root + 16 + version_len
    (count,) = struct.unpack_from('<H', data, pos + 2)
    pos += 4
    streams = {}
    for _ in range(count):
        start, size = struct.unpack_from('<II', data, pos)
        end = data.index(b'\0', pos + 8)
        streams[data[pos + 8 : end].decode('ascii')] = data[root + start : root + start + size]
        pos = (end + 4) & ~3
    return streams


def tables(streams):
    """{table: [row tuples]} for the TypeDef (2), MethodDef (6) and NestedClass (0x29) tables."""
    t = streams.get('#~') or streams.get('#-')
    heaps = t[6]
    (valid,) = struct.unpack_from('<Q', t, 8)
    pos, rows = 24, {}
    for n in range(64):
        if valid >> n & 1:
            rows[n] = struct.unpack_from('<I', t, pos)[0]
            pos += 4
    if heaps & 0x40:
        pos += 4

    def size(col):
        if col in ('h', 'i'):
            return 2 if col == 'h' else 4
        if col in ('S', 'G', 'B'):
            return 4 if heaps & {'S': 1, 'G': 2, 'B': 4}[col] else 2
        if isinstance(col, int):
            return 4 if rows.get(col, 0) >= 1 << 16 else 2
        targets = [x for x in CODED[col] if x is not None]
        bits = (len(CODED[col]) - 1).bit_length()
        return 4 if max(rows.get(x, 0) for x in targets) >= 1 << (16 - bits) else 2

    out = {}
    for n in sorted(rows):
        if n not in SCHEMA:
            raise ValueError(f'metadata table 0x{n:x} unknown')
        widths = [size(c) for c in SCHEMA[n]]
        row = sum(widths)
        if n in (0x02, 0x06, 0x29):
            fmt = '<' + ''.join('H' if w == 2 else 'I' for w in widths)
            out[n] = [struct.unpack_from(fmt, t, pos + row * i) for i in range(rows[n])]
        pos += row * rows[n]
    return out


def string(heap, index):
    return heap[index : heap.index(b'\0', index)].decode('utf-8', 'replace')


def method_names(path, tokens, rewritten=False):
    """{token: 'Namespace.Type+Nested.Method'} for the MethodDef TOKENS (0x06xxxxxx) of the
    assembly at PATH; tokens it lacks left out. REWRITTEN: the tokens are those of the assembly
    as the host's Cecil passes wrote it at load, which lists each type's nested types right after
    it (MonoTypeOrder), so its methods are numbered in that order."""
    with open(path, 'rb') as f:
        streams = metadata(f.read())
    rows = tables(streams)
    heap = streams['#Strings']
    types, methods = rows.get(0x02, []), rows.get(0x06, [])
    enclosing = {nested: outer for nested, outer in rows.get(0x29, [])}

    def type_name(rid):
        _, name, namespace = types[rid - 1][:3]
        text = string(heap, name)
        if rid in enclosing:
            return f'{type_name(enclosing[rid])}+{text}'
        space = string(heap, namespace)
        return f'{space}.{text}' if space else text

    order = list(range(1, len(types) + 1))
    if rewritten:
        nested = {}
        for rid in order:
            if rid in enclosing:
                nested.setdefault(enclosing[rid], []).append(rid)
        order = []

        def walk(rid):
            order.append(rid)
            for inner in nested.get(rid, []):
                walk(inner)

        for rid in range(1, len(types) + 1):
            if rid not in enclosing:
                walk(rid)
    # Each type's methods: from its method list to the next type's, in the file.
    listed = []
    for rid in order:
        end = types[rid][5] if rid < len(types) else len(methods) + 1
        listed += [(rid, m) for m in range(types[rid - 1][5], end)]
    out = {}
    for token in tokens:
        rid = token & 0xFFFFFF
        if token >> 24 != 0x06 or not 1 <= rid <= len(listed):
            continue
        owner, method = listed[rid - 1]
        out[token] = f'{type_name(owner)}.{string(heap, methods[method - 1][3])}'
    return out
