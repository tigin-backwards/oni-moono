#!/usr/bin/env python3
"""Writes src/OniMoono.Desktop/Vulkan/Vk.Generated.cs: the Vulkan functions, structs and enum values
that used.txt lists, declared from Khronos' registry (vk.xml of the Vulkan-Headers that
src/OniMoono.NativeLibs/sources.sh pins).

  tools/VkBindGen/generate.py            writes the file
  tools/VkBindGen/generate.py --check    fails when it isn't what would be written

used.txt has a name a line, as the registry spells it: a function, or an enum value. The structs,
handles and enums they need follow from them; `struct NAME` adds one that is only reached through a
pNext, `enum NAME` all of an enum's values (for one that is written to a log), and `constant NAME`
a (~0U) or the like. A pointer to a struct that nothing lists is a void*.

Names: a type keeps its C name, but FlagBits is Flags. A field loses its Hungarian p or pp and
begins with a capital (pNext: Next, sType: SType). An enum value loses its enum's words and is in
PascalCase, its vendor's suffix and words like R8G8 kept (VK_PRESENT_MODE_FIFO_KHR: VkPresentModeKHR.FifoKHR). A value
that would begin with a digit keeps the last of those words. names.txt has each name's C name, for
tools/CHeaderCheckGen.
"""

import os
import re
import sys
import tarfile
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
OUT = os.path.join(ROOT, 'src', 'OniMoono.Desktop', 'Vulkan', 'Vk.Generated.cs')
NAMES = os.path.join(HERE, 'names.txt')
VENDORS = ('KHR', 'EXT')
BASIC = {
    'void': 'void',
    'char': 'byte',
    'float': 'float',
    'double': 'double',
    'uint8_t': 'byte',
    'uint16_t': 'ushort',
    'uint32_t': 'uint',
    'uint64_t': 'ulong',
    'int32_t': 'int',
    'int64_t': 'long',
    'size_t': 'nuint',
    'int': 'int',
    'HANDLE': 'nint',
    'LPCWSTR': 'char*',
    'DWORD': 'uint',
}


def registry():
    """vk.xml, out of the archive that sources.sh pins (headers.sh fetches and checks it)."""
    with open(os.path.join(ROOT, 'src', 'OniMoono.NativeLibs', 'sources.sh'), encoding='utf-8') as f:
        commit = re.search(r'"vulkan-headers \S+ ([0-9a-f]{40}) ', f.read()).group(1)
    cache = os.environ.get('ONI_NATIVE_SOURCES') or os.path.expanduser('~/.cache/oni-moono/native-sources')
    archive = os.path.join(cache, f'vulkan-headers-{commit}.tar.gz')
    if not os.path.exists(archive):
        sys.exit(f'VkBindGen: no {archive}: run scripts/c-header-check.sh, which fetches it')
    with tarfile.open(archive) as tar:
        member = next(m for m in tar if m.name.endswith('/registry/vk.xml'))
        return ET.parse(tar.extractfile(member)).getroot(), commit


def is_vulkan(node):
    """Whether an element is Vulkan's and not only Vulkan SC's."""
    return 'vulkan' in (node.get('api') or 'vulkan').split(',')


def pascal(words):
    # (R8G8B8A8 and D3D11 stay as they are.)
    return ''.join(w if w in VENDORS or re.fullmatch(r'([A-Z]\d+)+', w) else w[:1].upper() + w[1:].lower() for w in words)


def flags_name(name):
    return name.replace('FlagBits', 'Flags')


# Structs that Vk.cs gives constructors.
CONSTRUCTED = {'VkExtent2D', 'VkExtent3D', 'VkOffset2D', 'VkOffset3D', 'VkRect2D'}


class Registry:
    def __init__(self, root):
        self.types, self.commands, self.enums, self.values, self.constants = {}, {}, {}, {}, {}
        for t in root.find('types'):
            name = t.get('name') or t.findtext('name')
            if name and is_vulkan(t):
                self.types[name] = t
        for c in root.find('commands'):
            name = c.get('name') or c.findtext('proto/name')
            if is_vulkan(c):
                self.commands[name] = c
        for group in root.findall('enums'):
            name = group.get('name')
            if group.get('type') not in ('enum', 'bitmask'):
                for e in group.findall('enum'):
                    if e.get('value'):
                        self.constants[e.get('name')] = e.get('value')
                continue
            self.enums[name] = group
            for e in group.findall('enum'):
                self.add(name, e, None)
        for holder in root.findall('feature') + root.findall('extensions/extension'):
            if 'vulkan' not in (holder.get('api') or holder.get('supported') or '').split(','):
                continue
            for e in holder.iter('enum'):
                if e.get('extends') and is_vulkan(e):
                    self.add(e.get('extends'), e, holder.get('number'))

    def add(self, enum, e, number):
        name = e.get('name')
        if e.get('alias'):
            self.values[name] = (enum, e.get('alias'))
        elif e.get('bitpos'):
            self.values[name] = (enum, 1 << int(e.get('bitpos')))
        elif e.get('value'):
            self.values[name] = (enum, int(e.get('value'), 0))
        else:
            value = 1000000000 + (int(e.get('extnumber') or number) - 1) * 1000 + int(e.get('offset'))
            self.values[name] = (enum, -value if e.get('dir') == '-' else value)

    def value(self, name):
        enum, value = self.values[name]
        return self.value(value) if isinstance(value, str) else value

    def resolve(self, name):
        """A type's name without its aliases."""
        while (t := self.types.get(name)) is not None and t.get('alias'):
            name = t.get('alias')
        return name


class Generator:
    def __init__(self, reg, used):
        self.reg = reg
        self.functions, self.wanted, self.values, self.constants = [], [], {}, []
        for line in used:
            if line.startswith('struct '):
                self.wanted.append(line.split()[1])
            elif line.startswith('enum '):
                enum = line.split()[1]
                self.values.setdefault(enum, []).extend(v for v, (e, value) in reg.values.items() if e == enum and not isinstance(value, str))
            elif line.startswith('constant '):
                self.constants.append(line.split()[1])
            elif line in reg.commands:
                self.functions.append(line)
            elif line in reg.values:
                self.values.setdefault(reg.values[line][0], []).append(line)
            else:
                sys.exit(f'VkBindGen: the registry has no {line}')
        self.structs, self.enums, self.handles, self.callbacks, self.arrays = {}, {}, {}, {}, {}
        self.names = []
        self.listed = set(self.wanted)
        # What a function takes or gives is listed too, and so is what those hold.
        for f in self.functions:
            command = self.command(f)
            for p in command.findall('param'):
                self.list_struct(p.findtext('type'))
        for name in list(self.listed):
            self.list_struct(name, again=True)

    def command(self, name):
        c = self.reg.commands[name]
        while c.get('alias'):
            c = self.reg.commands[c.get('alias')]
        return c

    def list_struct(self, name, again=False):
        name = self.reg.resolve(name)
        t = self.reg.types.get(name)
        if t is None or t.get('category') not in ('struct', 'union') or name in self.listed and not again:
            return
        self.listed.add(name)
        for m in t.findall('member'):
            if is_vulkan(m) and m.findtext('type') != name:
                self.list_struct(m.findtext('type'))

    # ---- types ----

    def type(self, name):
        """The C# type of a C type by value."""
        if name in BASIC:
            return BASIC[name]
        name = self.reg.resolve(name)
        t = self.reg.types.get(name)
        category = t.get('category') if t is not None else None
        if category in ('struct', 'union'):
            if name in self.listed:
                self.struct(name)
                return name
            return 'void'
        if category == 'handle':
            self.handles[name] = t.findtext('type') == 'VK_DEFINE_HANDLE'
            return name
        if category == 'enum':
            return self.enum(name, 'int' if 'FlagBits' not in name else self.width(name))
        if category == 'bitmask':
            bits = t.get('requires') or t.get('bitvalues')
            base = 'ulong' if t.findtext('type') == 'VkFlags64' else 'uint'
            return self.enum(bits, base) if bits else base
        if category == 'funcpointer':
            return self.callback(name, t)
        if category == 'basetype':
            return 'VkBool32' if name == 'VkBool32' else self.type(t.findtext('type'))
        if category is None or t.get('requires'):
            return 'void'  # a window system's
        sys.exit(f'VkBindGen: what is {name}?')

    def width(self, bits):
        return 'ulong' if self.reg.enums[bits].get('bitwidth') == '64' else 'uint'

    def enum(self, name, base):
        if name not in self.values and name != 'VkStructureType':
            return base  # none of its values is used
        self.enums[name] = base
        return flags_name(name)

    def callback(self, name, t):
        # The debug messenger's is the one we give; allocators' and the like stay addresses.
        self.callbacks[name] = True
        return 'nint'

    def pointer(self, node):
        """The stars after a declaration's type."""
        return (node.find('type').tail or '').count('*')

    def declared(self, node):
        base, stars = self.type(node.findtext('type')), self.pointer(node)
        if base == 'void' and not stars:
            sys.exit(f'VkBindGen: {node.findtext("name")} is a {node.findtext("type")} by value')
        return base + '*' * stars

    # ---- structs ----

    def struct(self, name):
        if name in self.structs:
            return
        self.structs[name] = None
        t = self.reg.types[name]
        union = t.get('category') == 'union'
        lines, kind = [], None
        for m in t.findall('member'):
            if not is_vulkan(m):
                continue
            c = m.findtext('name')
            if (m.find('name').tail or '').strip().startswith(':'):
                sys.exit(f'VkBindGen: {name}.{c} is a bit field')
            field = re.sub(r'^p{1,2}(?=[A-Z])', '', c)
            field = field[0].upper() + field[1:]
            self.names.append(f'{name}.{field} {c}')
            size = m.findtext('enum') or (re.search(r'\[(\d+)\]', m.find('name').tail or '') or [None, None])[1]
            if size:
                size = int(self.reg.constants.get(size, size))
            typed = self.declared(m)
            if m.get('values'):
                kind = m.get('values')
            at = '[FieldOffset(0)] ' if union else ''
            if not size:
                lines.append(f'{at}public {typed} {field};')
            elif typed in ('byte', 'uint', 'int', 'float', 'ulong'):
                lines.append(f'{at}public fixed {typed} {field}[{size}];')
            else:
                array = f'{typed}{size}'
                self.arrays[array] = (typed, size)
                lines.append(f'{at}public {array} {field};')
        if kind:
            self.values.setdefault('VkStructureType', []).append(kind)
            lines.insert(0, f'public {name}() => SType = VkStructureType.{self.value_name("VkStructureType", kind)};')
        self.structs[name] = (union, lines)

    # ---- the file ----

    def value_name(self, enum, value):
        words = re.sub(r'(?<=[a-z0-9])(?=[A-Z])', '_', enum.replace('FlagBits', '')).upper().split('_')
        words = [w for w in words if w]
        suffix = words[-1] if words[-1] in VENDORS else None
        if suffix:
            words.pop()
        if enum.endswith('2') and words[-1][-1:] == '2':
            words[-1:] = [words[-1][:-1], '2'] if len(words[-1]) > 1 else ['2']
        rest = value.split('_')
        taken = 0
        while taken < len(words) and taken < len(rest) - 1 and rest[taken] == words[taken]:
            taken += 1
        rest = rest[taken:] if taken else rest[1:]
        if rest[0] == 'VK':
            rest = rest[1:]
        if rest[0][0].isdigit():
            rest.insert(0, words[taken - 1])
        return pascal(rest)

    def write(self, commit):
        functions = []
        for name in self.functions:
            c = self.command(name)
            result = c.find('proto/type').text
            types = [self.declared(p) if not re.search(r'\[\d+\]', p.find('name').tail or '') else self.declared(p) + '*' for p in c.findall('param')]
            names = [p.findtext('name') for p in c.findall('param') if is_vulkan(p)]
            params = [p for p in c.findall('param') if is_vulkan(p)]
            types = [t for t, p in zip(types, c.findall('param'), strict=True) if is_vulkan(p)]
            first = params[0].findtext('type')
            level = 'Device' if first in ('VkDevice', 'VkQueue', 'VkCommandBuffer') else 'Instance' if first in ('VkInstance', 'VkPhysicalDevice') else 'Global'
            functions.append((level, name, types, names, self.type(result)))
        for name in self.wanted:
            self.type(name)
        missing = [e for e in self.values if e not in self.enums]
        for e in missing:
            self.enums[e] = 'uint' if 'FlagBits' in e else 'int'
        out = [
            f'// Written by tools/VkBindGen/generate.py from used.txt and vk.xml of Vulkan-Headers {commit[:12]}.',
            '// Change those and run it; scripts/c-header-check.sh compares this with the C headers.',
            'using System;',
            'using System.Runtime.CompilerServices;',
            'using System.Runtime.InteropServices;',
            '',
            'namespace OniMoono.Desktop.Vulkan',
            '{',
            '    internal static unsafe partial class Vk',
            '    {',
        ]
        add = out.append
        for constant in self.constants:
            name, value = pascal(constant.split('_')[1:]), re.fullmatch(r'\(~(\d)U\)', self.reg.constants[constant])
            self.names.append(f'{name} {constant}')
            add(f'        public const uint {name} = {hex(0xFFFFFFFF - int(value.group(1)))};')
        add('')
        for enum in sorted(self.enums):
            base = self.enums[enum]
            if 'FlagBits' in enum:
                add('        [Flags]')
            add(f'        public enum {flags_name(enum)} : {base}')
            add('        {')
            for v in sorted(set(self.values[enum]), key=lambda v: (self.reg.value(v), v)):
                name, value = self.value_name(enum, v), self.reg.value(v)
                self.names.append(f'{flags_name(enum)}.{name} {v}')
                add(f'            {name} = {hex(value) if "FlagBits" in enum else value},')
            add('        }')
            add('')
        for name in sorted(self.handles):
            dispatchable = self.handles[name]
            add(f'        public readonly record struct {name}({"nint" if dispatchable else "ulong"} Value)')
            add('        {')
            add('            public bool IsNull => Value == 0;')
            add('        }')
            add('')
        for array, (typed, size) in sorted(self.arrays.items()):
            add(f'        [InlineArray({size})]')
            add(f'        public struct {array}')
            add('        {')
            add(f'            public {typed} First;')
            add('        }')
            add('')
        for name in sorted(self.structs):
            union, lines = self.structs[name]
            if union:
                add('        [StructLayout(LayoutKind.Explicit)]')
            add(f'        public {"partial " if name in CONSTRUCTED else ""}struct {name}')
            add('        {')
            out.extend('            ' + line for line in lines)
            add('        }')
            add('')
        for level, of in (('Global', 'the loader, before there is an instance'), ('Instance', 'one instance'), ('Device', 'one device')):
            add(f'        /// The functions of {of}. One that the driver lacks is null.')
            add('        [OniMoono.Desktop.D3d11.NotNative("as Vk")]')
            add(f'        public sealed class {level}Functions')
            add('        {')
            mine = [f for f in functions if f[0] == level]
            for _, name, types, names, result in mine:
                add(f'            /// {", ".join(names)}')
                add(f'            public readonly delegate* unmanaged<{", ".join([*types, result])}> {name};')
            add('')
            add(f'            public {level}Functions(Func<string, nint> lookup)')
            add('            {')
            for _, name, types, _names, result in mine:
                add(f'                {name} = (delegate* unmanaged<{", ".join([*types, result])}>)lookup("{name}");')
            add('            }')
            add('        }')
            add('')
        out.pop()
        out += ['    }', '}', '']
        return '\n'.join(out), '\n'.join(sorted(set(self.names))) + '\n'


def main():
    root, commit = registry()
    with open(os.path.join(HERE, 'used.txt'), encoding='utf-8') as f:
        used = [line.split('#')[0].strip() for line in f]
    code, names = Generator(Registry(root), [u for u in used if u]).write(commit)
    for path, text in ((OUT, code), (NAMES, names)):
        if '--check' in sys.argv:
            with open(path, encoding='utf-8') as f:
                if f.read() != text:
                    sys.exit(f'VkBindGen: {os.path.relpath(path, ROOT)} is not what generate.py writes: run it')
        else:
            with open(path, 'w', encoding='utf-8') as f:
                f.write(text)


if __name__ == '__main__':
    main()
