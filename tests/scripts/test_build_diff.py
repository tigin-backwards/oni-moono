"""build-diff.py on small PE32+ and ELF64 files built here: a new signature is "re-signed", new
build noise (time stamps, the PDB's id, version strings, build numbers) is "rebuilt, same
code", and any other byte is a change, in code or in data."""

import os, struct, tempfile, unittest

import helpers

bd = helpers.script('build-diff.py')

OLD, NEW = '764961', '766087'
NUMBERS = bd.build_numbers(OLD, NEW)
TEXT_RAW, RDATA_RAW = 0x400, 0x600


def node(key, value=b'', kind=0, children=b''):
    """A VS_VERSIONINFO tree node: header, UTF-16 key, value and children, each 4-aligned."""
    body = key.encode('utf-16-le') + b'\0\0'
    head = 6 + len(body)
    pad1 = -head % 4
    pad2 = -(head + pad1 + len(value)) % 4 if children else 0
    length = head + pad1 + len(value) + pad2 + len(children)
    value_length = len(value) // 2 if kind == 1 else len(value)
    return struct.pack('<HHH', length, value_length, kind) + body + bytes(pad1) + value + bytes(pad2) + children


def text_value(s):
    return s.encode('utf-16-le') + b'\0\0'


def version_info(file_version, ms_ls):
    fixed = struct.pack('<13I', 0xFEEF04BD, 0x10000, *ms_ls, *ms_ls, 0x3F, 0, 4, 2, 0, 7, 8)
    strings = b''
    for key, value in (('FileVersion', file_version), ('ProductVersion', file_version), ('CompanyName', 'Klei')):
        strings += bytes(-len(strings) % 4) + node(key, text_value(value), 1)
    table = node('040904b0', b'', 1, strings)
    return node('VS_VERSION_INFO', fixed, 0, node('StringFileInfo', b'', 1, table))


def pe(text=b'\x48\x31\xc0\xc3', stamp=1, guid=b'\x11' * 16, age=1, build=OLD, file_version='1.0.0.1', version_ms_ls=(1, 1), data=b'some data'):
    """A PE32+ with .text (RVA 0x1000) and .rdata (RVA 0x2000) holding a debug directory with a
    CodeView record, an export directory, a resource tree with a version resource, `data` and
    the build string; COFF and directory time stamps `stamp`."""
    rdata = bytearray(0x600)
    pdb = f'C:\\build\\{build}\\SimDLL.pdb'.encode() + b'\0'
    rsds = b'RSDS' + guid + struct.pack('<I', age) + pdb
    rdata[0:28] = struct.pack('<IIHHIIII', 0, stamp, 0, 0, 2, len(rsds), 0x2040, RDATA_RAW + 0x40)
    rdata[0x40 : 0x40 + len(rsds)] = rsds
    rdata[0x100 : 0x100 + len(data)] = data
    rdata[0x140 : 0x140 + 13] = f'Build {build}\0'.encode()
    rdata[0x160 : 0x160 + 14] = f'B{build}'.encode('utf-16-le')
    rdata[0x180 : 0x180 + 40] = struct.pack('<IIHHIIIIIII', 0, stamp, 0, 0, 0, 1, 0, 0, 0, 0, 0)
    # The resource tree at 0x200: type 16 -> id 1 -> language 0x409 -> the data entry.
    base, info = 0x200, version_info(file_version, version_ms_ls)
    rdata[base : base + 24] = struct.pack('<IIHHHH', 0, stamp, 0, 0, 0, 1) + struct.pack('<II', 16, 0x80000000 | 0x18)
    rdata[base + 0x18 : base + 0x30] = struct.pack('<IIHHHH', 0, stamp, 0, 0, 0, 1) + struct.pack('<II', 1, 0x80000000 | 0x30)
    rdata[base + 0x30 : base + 0x48] = struct.pack('<IIHHHH', 0, stamp, 0, 0, 0, 1) + struct.pack('<II', 0x409, 0x48)
    rdata[base + 0x48 : base + 0x58] = struct.pack('<IIII', 0x2000 + base + 0x60, len(info), 0, 0)
    rdata[base + 0x60 : base + 0x60 + len(info)] = info

    head = bytearray(0x400)
    head[0:2] = b'MZ'
    struct.pack_into('<i', head, 0x3C, 0x80)
    head[0x80:0x84] = b'PE\0\0'
    struct.pack_into('<HHIIIHH', head, 0x84, 0x8664, 2, stamp, 0, 0, 240, 0x2022)
    opt = 0x98
    struct.pack_into('<H', head, opt, 0x20B)
    struct.pack_into('<I', head, opt + 16, 0x1000)  # AddressOfEntryPoint
    struct.pack_into('<II', head, opt + 32, 0x1000, 0x200)  # alignments
    struct.pack_into('<III', head, opt + 56, 0x3000, 0x400, 0xABCD)  # SizeOfImage, SizeOfHeaders, CheckSum
    struct.pack_into('<I', head, opt + 108, 16)
    dirs = opt + 112
    struct.pack_into('<II', head, dirs + 0 * 8, 0x2180, 40)  # export
    struct.pack_into('<II', head, dirs + 2 * 8, 0x2200, 0x200)  # resources
    struct.pack_into('<II', head, dirs + 6 * 8, 0x2000, 28)  # debug
    sections = opt + 240
    struct.pack_into('<8sIIII', head, sections, b'.text', 0x200, 0x1000, 0x200, TEXT_RAW)
    struct.pack_into('<8sIIII', head, sections + 40, b'.rdata', 0x600, 0x2000, 0x600, RDATA_RAW)
    code = bytearray(0x200)
    code[: len(text)] = text
    code[0x100:0x106] = b'\xb8' + struct.pack('<I', int(build)) + b'\xc3'  # mov eax, build; ret
    return bytes(head + code + rdata)


def sign(file, blob, checksum=0x12345678):
    """The file as a signing tool leaves it (PeImageHashTests.Sign): padded to 8 bytes, a
    WIN_CERTIFICATE of `blob` appended, the certificate entry and the checksum set."""
    start = (len(file) + 7) & ~7
    padded = (8 + len(blob) + 7) & ~7
    out = bytearray(file) + bytes(start - len(file))
    out += struct.pack('<IHH', padded, 0x200, 2) + blob + bytes(padded - 8 - len(blob))
    struct.pack_into('<II', out, 0x98 + 112 + 32, start, padded)
    struct.pack_into('<I', out, 0x98 + 64, checksum)
    return bytes(out)


def elf(text=b'\x31\xc0\xc3', build_id=b'\x22' * 20, build=OLD):
    """An ELF64 with .text, .note.gnu.build-id, .rodata (the build string) and .shstrtab."""
    names = b'\0.text\0.note.gnu.build-id\0.rodata\0.shstrtab\0'
    off = {n: names.index(n.encode()) for n in ('.text', '.note.gnu.build-id', '.rodata', '.shstrtab')}
    body = bytearray(0x200)
    body[0x100 : 0x100 + len(text)] = text
    body[0x140 : 0x140 + 36] = struct.pack('<III', 4, 20, 3) + b'GNU\0' + build_id
    body[0x180 : 0x180 + 13] = f'Build {build}\0'.encode()
    body[0x1C0 : 0x1C0 + len(names)] = names
    body[0:4] = b'\x7fELF'
    body[4:7] = bytes([2, 1, 1])
    struct.pack_into('<HHI', body, 0x10, 3, 62, 1)
    struct.pack_into('<Q', body, 0x28, 0x200)
    struct.pack_into('<HHHHHH', body, 0x34, 64, 0, 0, 64, 5, 4)
    sh = bytes(64)
    for name, kind, at, size in (
        ('.text', 1, 0x100, 0x40),
        ('.note.gnu.build-id', 7, 0x140, 36),
        ('.rodata', 1, 0x180, 0x40),
        ('.shstrtab', 3, 0x1C0, len(names)),
    ):
        sh += struct.pack('<IIQQQQIIQQ', off[name], kind, 0, 0, at, size, 0, 0, 1, 0)
    return bytes(body) + sh


class ImageHash(unittest.TestCase):
    def test_a_signature_leaves_it_as_it_is(self):
        for file in (pe(), pe() + b'\xa5\xa5\xa5'):
            h = bd.image_hash(file)
            self.assertEqual(h, bd.image_hash(sign(file, bytes(range(200)))))
            self.assertEqual(h, bd.image_hash(sign(file, b'\x07' * 1001, 0x9ABCDEF0)))

    def test_any_other_byte_changes_it(self):
        signed = sign(pe(), b'sig')
        h = bd.image_hash(signed)
        for spot in (0x02, 0x88, 0x98 + 60, 0x98 + 68, TEXT_RAW + 1, RDATA_RAW + 0x100):
            copy = bytearray(signed)
            copy[spot] ^= 1
            self.assertNotEqual(h, bd.image_hash(bytes(copy)), hex(spot))

    def test_refuses_a_certificate_table_outside_the_end(self):
        signed = bytearray(sign(pe(), b'sig'))
        struct.pack_into('<II', signed, 0x98 + 112 + 32, TEXT_RAW, len(signed) - TEXT_RAW)
        with self.assertRaises(ValueError):
            bd.image_hash(bytes(signed))
        with self.assertRaises(ValueError):
            bd.image_hash(sign(pe(), b'sig') + bytes(8))
        with self.assertRaises(ValueError):
            bd.image_hash(bytes(4096))


class Folders(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.old = os.path.join(self.tmp.name, f'oni-win-{OLD}')
        self.new = os.path.join(self.tmp.name, f'oni-win-{NEW}')

    def tearDown(self):
        self.tmp.cleanup()

    def put(self, side, rel, data):
        path = os.path.join(side, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, 'wb') as f:
            f.write(data)

    def pair(self, name, old, new):
        self.put(self.old, name, old)
        self.put(self.new, name, new)

    def test_classifies_each_file(self):
        plugins = 'OxygenNotIncluded_Data/Plugins/x86_64/'
        self.pair('Same File.txt', b'same', b'same')
        self.pair('notes.txt', b'old', b'new')
        self.put(self.old, 'gone.txt', b'x')
        self.put(self.new, 'new one.txt', b'y')
        self.put(self.old, '.DepotDownloader/state.bin', b'1')
        self.put(self.new, '.DepotDownloader/state.bin', b'2')
        self.pair(plugins + 'resigned.dll', sign(pe(), b'one'), sign(pe(), b'another one', 0x55))
        self.pair(plugins + 'now signed.dll', pe(), sign(pe(), b'sig'))
        rebuilt_old = pe(stamp=0x60000000, guid=b'\x11' * 16, age=1, build=OLD, file_version='2.0.764961.0', version_ms_ls=(2, 764961))
        rebuilt_new = pe(stamp=0x60001234, guid=b'\x99' * 16, age=2, build=NEW, file_version='2.0.766087.1', version_ms_ls=(2, 766087))
        self.pair(plugins + 'SimDLL.dll', sign(rebuilt_old, b'a'), sign(rebuilt_new, b'b'))
        self.pair(plugins + 'code.dll', sign(pe(), b'a'), sign(pe(text=b'\x48\x31\xc9\xc3'), b'a'))
        self.pair(plugins + 'data.dll', pe(), pe(data=b'other data'))
        bad = bytearray(sign(pe(), b'sig'))
        struct.pack_into('<II', bad, 0x98 + 112 + 32, TEXT_RAW, len(bad) - TEXT_RAW)
        self.pair(plugins + 'odd.dll', sign(pe(), b'sig'), bytes(bad))
        self.pair(plugins + 'libSimDLL.so', elf(build_id=b'\x01' * 20, build=OLD), elf(build_id=b'\x02' * 20, build=NEW))
        self.pair(plugins + 'libcode.so', elf(), elf(text=b'\x31\xc9\xc3'))

        r = bd.diff(self.old, self.new)
        self.assertEqual(r['builds'], [OLD, NEW])
        self.assertEqual(r['added'], ['new one.txt'])
        self.assertEqual(r['removed'], ['gone.txt'])
        self.assertEqual(r['unchanged'], ['Same File.txt'])
        self.assertEqual(r['resigned'], [plugins + 'now signed.dll', plugins + 'resigned.dll'])
        self.assertEqual(r['rebuilt'], [plugins + 'SimDLL.dll', plugins + 'libSimDLL.so'])
        changed = {c['path']: c for c in r['changed']}
        self.assertEqual(sorted(changed), sorted([plugins + n for n in ('code.dll', 'data.dll', 'odd.dll', 'libcode.so')] + ['notes.txt']))
        self.assertEqual(changed[plugins + 'code.dll']['kind'], 'code changed')
        self.assertEqual(changed[plugins + 'code.dll']['sections']['.text']['bytes_differ'], 1)
        self.assertEqual(changed[plugins + 'code.dll']['sections']['.text']['ranges'], [(TEXT_RAW + 2, 1)])
        self.assertEqual(changed[plugins + 'data.dll']['kind'], 'data/layout changed, code same')
        self.assertEqual(list(changed[plugins + 'data.dll']['sections']), ['.rdata'])
        self.assertIn('certificate table', changed[plugins + 'odd.dll']['why'])
        self.assertEqual(changed[plugins + 'libcode.so']['kind'], 'code changed')
        self.assertNotIn('kind', changed['notes.txt'])
        text = bd.summary(r)
        self.assertIn('2 re-signed only and 2 rebuilt with the same code', text)
        self.assertNotIn('.DepotDownloader', text)

    def test_without_the_build_numbers_a_rebuild_is_a_change(self):
        self.pair('SimDLL.dll', pe(build=OLD), pe(build=NEW))
        self.assertEqual(bd.diff(self.old, self.new)['rebuilt'], ['SimDLL.dll'])
        r = bd.diff(self.old, self.new, builds=('1', '2'))
        self.assertEqual(r['rebuilt'], [])
        self.assertEqual(r['changed'][0]['kind'], 'code changed')  # the mov eax, imm32

    def test_image_hash_command(self):
        self.put(self.old, 'a b.dll', sign(pe(), b'sig'))
        path = os.path.join(self.old, 'a b.dll')
        import contextlib, io

        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            bd.main(['--image-hash', path])
        self.assertEqual(out.getvalue(), f'{bd.image_hash(pe())} {path}\n')


if __name__ == '__main__':
    unittest.main()
