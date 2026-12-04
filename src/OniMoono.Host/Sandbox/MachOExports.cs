#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace OniMoono.Host.Sandbox
{
    /// A Mach-O image's exported symbols, as dyld finds them for dlsym: the export trie
    /// (LC_DYLD_EXPORTS_TRIE, or LC_DYLD_INFO's export part), walked by name. Reading and
    /// rewriting an export's address in place (SandboxSteamMac points steam_api's calls that take
    /// a path at its checks, as SandboxSteam does in steam_api64.dll's export table on Windows).
    /// Plain .NET over bytes: the tests run it on images of their own and on real dylibs.
    internal static class MachOExports
    {
        public const uint MH_MAGIC_64 = 0xFEEDFACF;
        const uint LC_SEGMENT_64 = 0x19, LC_DYLD_INFO = 0x22, LC_DYLD_INFO_ONLY = 0x80000022, LC_DYLD_EXPORTS_TRIE = 0x80000033;
        const ulong EXPORT_SYMBOL_FLAGS_REEXPORT = 0x08, EXPORT_SYMBOL_FLAGS_STUB_AND_RESOLVER = 0x10;

        /// Where the export trie is, from the image's start in memory (what dyld maps:
        /// __LINKEDIT's address plus the trie's place in it), and its size; null when the
        /// image has none. `header`: the image from its Mach header on (its load commands).
        public static (long At, int Size)? Trie(ReadOnlySpan<byte> header)
        {
            if (header.Length < 32 || BitConverter.ToUInt32(header) != MH_MAGIC_64) return null;
            uint count = BitConverter.ToUInt32(header[16..]);
            int at = 32;
            ulong? textVm = null, linkVm = null, linkFile = null;
            uint trieOff = 0, trieSize = 0;
            for (uint k = 0; k < count && at + 8 <= header.Length; k++)
            {
                uint cmd = BitConverter.ToUInt32(header[at..]), size = BitConverter.ToUInt32(header[(at + 4)..]);
                if (size < 8 || at + size > header.Length) return null;
                var c = header.Slice(at, (int)size);
                if (cmd == LC_SEGMENT_64 && size >= 72)
                {
                    var name = Encoding.ASCII.GetString(c.Slice(8, 16)).TrimEnd('\0');
                    if (name == "__TEXT") textVm = BitConverter.ToUInt64(c[24..]);
                    if (name == "__LINKEDIT") { linkVm = BitConverter.ToUInt64(c[24..]); linkFile = BitConverter.ToUInt64(c[40..]); }
                }
                else if (cmd == LC_DYLD_EXPORTS_TRIE && size >= 16) { trieOff = BitConverter.ToUInt32(c[8..]); trieSize = BitConverter.ToUInt32(c[12..]); }
                else if ((cmd == LC_DYLD_INFO || cmd == LC_DYLD_INFO_ONLY) && size >= 48 && trieSize == 0) { trieOff = BitConverter.ToUInt32(c[40..]); trieSize = BitConverter.ToUInt32(c[44..]); }
                at += (int)size;
            }
            if (trieSize == 0 || textVm == null || linkVm == null || linkFile == null || trieOff < linkFile) return null;
            return ((long)(linkVm.Value + (trieOff - linkFile.Value) - textVm.Value), (int)trieSize);
        }

        /// Where the trie is in the image's file (its file offset), for a dylib read from disk.
        public static (long At, int Size)? TrieInFile(ReadOnlySpan<byte> file)
        {
            if (file.Length < 32 || BitConverter.ToUInt32(file) != MH_MAGIC_64) return null;
            uint count = BitConverter.ToUInt32(file[16..]);
            int at = 32;
            for (uint k = 0; k < count && at + 8 <= file.Length; k++)
            {
                uint cmd = BitConverter.ToUInt32(file[at..]), size = BitConverter.ToUInt32(file[(at + 4)..]);
                if (size < 8) return null;
                if (cmd == LC_DYLD_EXPORTS_TRIE) return (BitConverter.ToUInt32(file[(at + 8)..]), (int)BitConverter.ToUInt32(file[(at + 12)..]));
                if (cmd is LC_DYLD_INFO or LC_DYLD_INFO_ONLY) return (BitConverter.ToUInt32(file[(at + 40)..]), (int)BitConverter.ToUInt32(file[(at + 44)..]));
                at += (int)size;
            }
            return null;
        }

        public static ulong ReadUleb(ReadOnlySpan<byte> s, ref int at)
        {
            ulong value = 0;
            int shift = 0;
            while (true)
            {
                if (at >= s.Length || shift > 63) throw new FormatException("a ULEB128 past the trie's end");
                byte b = s[at++];
                value |= (ulong)(b & 0x7f) << shift;
                if ((b & 0x80) == 0) return value;
                shift += 7;
            }
        }

        /// `value` written as ULEB128 in exactly `into.Length` bytes (padded with continuation
        /// bytes, which dyld reads as the same value); false when it needs more.
        public static bool WriteUleb(Span<byte> into, ulong value)
        {
            if (into.Length == 0) return false;
            for (int k = 0; k < into.Length; k++)
            {
                byte b = (byte)(value & 0x7f);
                value >>= 7;
                into[k] = k < into.Length - 1 ? (byte)(b | 0x80) : b;
            }
            return value == 0;
        }

        /// The largest value a ULEB128 of `length` bytes holds.
        public static ulong MostFor(int length) => length >= 9 ? ulong.MaxValue : (1UL << (7 * length)) - 1;

        /// An export: its flags, its address (from the image's start) and where that address's
        /// ULEB128 is in the trie (start, length). Re-exports and resolvers have none to rewrite.
        public readonly record struct Export(ulong Flags, ulong Address, int AddressAt, int AddressLength);

        /// `name`'s export in `trie`, or null.
        public static Export? Find(ReadOnlySpan<byte> trie, string name)
        {
            var wanted = Encoding.UTF8.GetBytes(name);
            int node = 0, matched = 0;
            for (int guard = 0; guard < 4096; guard++)
            {
                int at = node;
                ulong terminal = ReadUleb(trie, ref at);
                int children = at + (int)terminal;
                if (matched == wanted.Length)
                {
                    if (terminal == 0) return null;
                    ulong flags = ReadUleb(trie, ref at);
                    if ((flags & (EXPORT_SYMBOL_FLAGS_REEXPORT | EXPORT_SYMBOL_FLAGS_STUB_AND_RESOLVER)) != 0) return new Export(flags, 0, -1, 0);
                    int addressAt = at;
                    ulong address = ReadUleb(trie, ref at);
                    return new Export(flags, address, addressAt, at - addressAt);
                }
                at = children;
                if (at >= trie.Length) return null;
                int edges = trie[at++];
                int next = -1;
                for (int e = 0; e < edges && next < 0; e++)
                {
                    int start = at;
                    while (at < trie.Length && trie[at] != 0) at++;
                    var label = trie[start..at];
                    at++;
                    ulong child = ReadUleb(trie, ref at);
                    if (label.Length > 0 && matched + label.Length <= wanted.Length && label.SequenceEqual(wanted.AsSpan(matched, label.Length)))
                    {
                        matched += label.Length;
                        next = (int)child;
                    }
                }
                if (next < 0 || next >= trie.Length) return null;
                node = next;
            }
            return null;
        }

        public const uint CPU_TYPE_ARM64 = 0x0100000C, CPU_TYPE_X86_64 = 0x01000007;

        /// The thin image of CPU type `cpu` in a file (a universal file's slice, or the file
        /// itself when it is thin and of that type), or null.
        public static ReadOnlyMemory<byte>? Slice(ReadOnlyMemory<byte> file, uint cpu)
        {
            var s = file.Span;
            if (s.Length < 8) return null;
            if (BitConverter.ToUInt32(s) == MH_MAGIC_64) return BitConverter.ToUInt32(s[4..]) == cpu ? file : null;
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(s) != 0xCAFEBABE) return null;
            uint n = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(s[4..]);
            for (int k = 0; k < n && 8 + 20 * (k + 1) <= s.Length; k++)
            {
                var arch = s.Slice(8 + 20 * k, 20);
                if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(arch) != cpu) continue;
                int offset = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(arch[8..]), size = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(arch[12..]);
                return offset + (long)size <= s.Length ? file.Slice(offset, size) : null;
            }
            return null;
        }

        /// Every name the trie exports (for the tests).
        public static List<string> Names(ReadOnlySpan<byte> trie)
        {
            var names = new List<string>();
            var pending = new Stack<(int Node, string Prefix)>();
            pending.Push((0, ""));
            while (pending.Count > 0 && names.Count < 100_000)
            {
                var (node, prefix) = pending.Pop();
                int at = node;
                ulong terminal = ReadUleb(trie, ref at);
                if (terminal > 0) names.Add(prefix);
                at += (int)terminal;
                int edges = trie[at++];
                for (int e = 0; e < edges; e++)
                {
                    int start = at;
                    while (trie[at] != 0) at++;
                    var label = Encoding.UTF8.GetString(trie[start..at]);
                    at++;
                    pending.Push(((int)ReadUleb(trie, ref at), prefix + label));
                }
            }
            return names;
        }

        /// A trie of these exports (name, address), as ld64 writes one (one edge a name, all from
        /// the root): for the tests.
        public static byte[] Build(IReadOnlyList<(string Name, ulong Address)> exports, int addressLength = 0)
        {
            static void Uleb(List<byte> o, ulong v, int length = 0)
            {
                var b = new List<byte>();
                do { byte x = (byte)(v & 0x7f); v >>= 7; b.Add((byte)(x | (v != 0 ? 0x80 : 0))); } while (v != 0);
                while (b.Count < length) { b[^1] |= 0x80; b.Add(0); }
                o.AddRange(b);
            }
            // Root: no terminal, N edges; each child: terminal (flags 0, address).
            var terminals = new List<byte[]>();
            foreach (var (_, address) in exports)
            {
                var payload = new List<byte>();
                Uleb(payload, 0);
                Uleb(payload, address, addressLength);
                var node = new List<byte>();
                Uleb(node, (ulong)payload.Count);
                node.AddRange(payload);
                node.Add(0); // no children
                terminals.Add(node.ToArray());
            }
            // Fixed-width child offsets (4 bytes each) keep the layout simple.
            var root = new List<byte> { 0, (byte)exports.Count };
            int rootSize = 2;
            foreach (var (name, _) in exports) rootSize += Encoding.UTF8.GetByteCount(name) + 1 + 4;
            int offset = rootSize;
            for (int k = 0; k < exports.Count; k++)
            {
                root.AddRange(Encoding.UTF8.GetBytes(exports[k].Name));
                root.Add(0);
                Uleb(root, (ulong)offset, 4);
                offset += terminals[k].Length;
            }
            foreach (var t in terminals) root.AddRange(t);
            return root.ToArray();
        }
    }
}
