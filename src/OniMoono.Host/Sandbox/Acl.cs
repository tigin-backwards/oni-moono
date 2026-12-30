#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OniMoono.Host.Sandbox
{
    /// Security identifiers in their binary and text forms ("S-1-15-2-…"), without Windows: the
    /// sandbox's grant and revoke edit access control lists as bytes (Acl), which the tests run
    /// on any system.
    internal static class Sids
    {
        /// ALL RESTRICTED APPLICATION PACKAGES: what every LPAC process is (Program Files,
        /// Windows and the drivers grant it read).
        public const string AllRestrictedPackages = "S-1-15-2-2";

        public static byte[] Parse(string text)
        {
            var parts = text.Split('-');
            if (parts.Length < 3 || parts[0] != "S" || parts[1] != "1") throw new FormatException($"not a SID: {text}");
            ulong authority = ulong.Parse(parts[2], CultureInfo.InvariantCulture);
            int subs = parts.Length - 3;
            if (subs > 15) throw new FormatException($"too many subauthorities: {text}");
            var sid = new byte[8 + 4 * subs];
            sid[0] = 1;
            sid[1] = (byte)subs;
            for (int i = 0; i < 6; i++) sid[2 + i] = (byte)(authority >> (8 * (5 - i)));
            for (int i = 0; i < subs; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(sid.AsSpan(8 + 4 * i), uint.Parse(parts[3 + i], CultureInfo.InvariantCulture));
            return sid;
        }

        public static string Format(ReadOnlySpan<byte> sid)
        {
            int subs = sid[1];
            ulong authority = 0;
            for (int i = 0; i < 6; i++) authority = (authority << 8) | sid[2 + i];
            var text = new System.Text.StringBuilder("S-1-").Append(authority.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < subs; i++) text.Append('-').Append(BinaryPrimitives.ReadUInt32LittleEndian(sid.Slice(8 + 4 * i)).ToString(CultureInfo.InvariantCulture));
            return text.ToString();
        }

        public static int Length(ReadOnlySpan<byte> sid) => 8 + 4 * sid[1];
    }

    /// A discretionary access control list as Windows stores it (ACL header, then ACEs), parsed
    /// and written back byte for byte. The sandbox only adds and removes plain allow entries for
    /// its container's SID; every other entry, of any type, is kept as it was.
    internal sealed class Acl
    {
        public const byte AccessAllowed = 0, AccessDenied = 1;
        public const byte ObjectInherit = 0x1, ContainerInherit = 0x2, NoPropagate = 0x4, InheritOnly = 0x8, Inherited = 0x10;

        /// One entry: its type and flags, and the rest of it as stored (the mask and SID of an
        /// allow or deny entry; anything for another type).
        public sealed class Entry
        {
            public byte Type, Flags;
            public byte[] Body = [];

            public bool IsPlain => Type is AccessAllowed or AccessDenied;
            public uint Mask => IsPlain ? BinaryPrimitives.ReadUInt32LittleEndian(Body) : 0;
            public ReadOnlySpan<byte> Sid => IsPlain ? Body.AsSpan(4, Sids.Length(Body.AsSpan(4))) : default;
            public bool IsFor(ReadOnlySpan<byte> sid) => IsPlain && Sid.SequenceEqual(sid);

            public static Entry Allow(ReadOnlySpan<byte> sid, uint mask, byte flags)
            {
                var body = new byte[4 + sid.Length];
                BinaryPrimitives.WriteUInt32LittleEndian(body, mask);
                sid.CopyTo(body.AsSpan(4));
                return new Entry { Type = AccessAllowed, Flags = flags, Body = body };
            }
        }

        public byte Revision = 2;
        public readonly List<Entry> Entries = new();

        public static Acl Parse(ReadOnlySpan<byte> bytes)
        {
            var acl = new Acl { Revision = bytes[0] };
            int size = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(2));
            int count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(4));
            int at = 8;
            for (int i = 0; i < count; i++)
            {
                if (at + 4 > size) throw new FormatException("ACL entry past the list's end");
                int length = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(at + 2));
                if (length < 4 || at + length > size) throw new FormatException("ACL entry of a bad size");
                acl.Entries.Add(new Entry { Type = bytes[at], Flags = bytes[at + 1], Body = bytes.Slice(at + 4, length - 4).ToArray() });
                at += length;
            }
            return acl;
        }

        public byte[] ToBytes()
        {
            int size = 8 + Entries.Sum(e => 4 + Padded(e.Body.Length));
            var bytes = new byte[size];
            bytes[0] = Revision;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)size);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), (ushort)Entries.Count);
            int at = 8;
            foreach (var e in Entries)
            {
                int length = 4 + Padded(e.Body.Length);
                bytes[at] = e.Type;
                bytes[at + 1] = e.Flags;
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 2), (ushort)length);
                e.Body.CopyTo(bytes.AsSpan(at + 4));
                at += length;
            }
            return bytes;
        }

        static int Padded(int n) => (n + 3) & ~3;

        /// Removes this SID's own (not inherited) allow and deny entries; how many there were.
        public int Revoke(ReadOnlySpan<byte> sid)
        {
            int removed = 0;
            for (int i = Entries.Count - 1; i >= 0; i--)
                if ((Entries[i].Flags & Inherited) == 0 && Entries[i].IsFor(sid))
                {
                    Entries.RemoveAt(i);
                    removed++;
                }
            return removed;
        }

        /// This SID's allow entry with `mask` and `flags`, in place of its own entries: after
        /// the list's own deny entries and before its inherited ones (Windows' canonical order).
        public void Grant(ReadOnlySpan<byte> sid, uint mask, byte flags)
        {
            Revoke(sid);
            int at = 0;
            while (at < Entries.Count && (Entries[at].Flags & Inherited) == 0 && Entries[at].Type == AccessDenied) at++;
            Entries.Insert(at, Entry.Allow(sid, mask, flags));
        }

        /// The entries this list holds itself (inherited ones left out): what a folder's DACL is
        /// set to, Windows adding the inherited entries from its parent again.
        public Acl ExplicitOnly()
        {
            var acl = new Acl { Revision = Revision };
            acl.Entries.AddRange(Entries.Where(e => (e.Flags & Inherited) == 0));
            return acl;
        }

        /// Whether an entry that applies to the object itself (not inherit-only) allows `sid` all
        /// of `mask`, generic rights mapped to a file's.
        public bool Allows(ReadOnlySpan<byte> sid, uint mask)
        {
            uint granted = 0;
            foreach (var e in Entries)
                if (e.Type == AccessAllowed && (e.Flags & InheritOnly) == 0 && e.IsFor(sid)) granted |= FileRights(e.Mask);
            return (granted & mask) == mask;
        }

        /// Whether entries that apply to the object itself allow `sids` together all of `mask`
        /// (an AppContainer's process: its container's SID, its capabilities and ALL RESTRICTED
        /// APPLICATION PACKAGES, whose rights Windows adds up).
        public bool AllowsAny(IReadOnlyList<byte[]> sids, uint mask)
        {
            uint granted = 0;
            foreach (var e in Entries)
                if (e.Type == AccessAllowed && (e.Flags & InheritOnly) == 0)
                    foreach (var sid in sids)
                        if (e.IsFor(sid))
                        {
                            granted |= FileRights(e.Mask);
                            break;
                        }
            return (granted & mask) == mask;
        }

        /// GENERIC_READ, _WRITE, _EXECUTE and _ALL as a file's rights.
        public static uint FileRights(uint mask)
        {
            uint m = mask & 0x0FFFFFFF;
            if ((mask & 0x80000000) != 0) m |= 0x120089;
            if ((mask & 0x40000000) != 0) m |= 0x120116;
            if ((mask & 0x20000000) != 0) m |= 0x1200A0;
            if ((mask & 0x10000000) != 0) m |= 0x1F01FF;
            return m;
        }

        /// The SID's own entries are exactly one allow entry with `mask` and `flags` (a kept grant
        /// as it was made: nothing added, changed or removed since).
        public bool Holds(ReadOnlySpan<byte> sid, uint mask, byte flags)
        {
            int n = 0;
            bool same = false;
            foreach (var e in Entries)
                if ((e.Flags & Inherited) == 0 && e.IsFor(sid))
                {
                    n++;
                    same = e.Type == AccessAllowed && e.Mask == mask && e.Flags == flags;
                }
            return n == 1 && same;
        }

        public int CountFor(ReadOnlySpan<byte> sid)
        {
            int n = 0;
            foreach (var e in Entries)
                if ((e.Flags & Inherited) == 0 && e.IsFor(sid)) n++;
            return n;
        }
    }
}
