#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OniMoono.Host.Install
{
    /// The parts of a zip the GitHub updater reads with Range requests (GitHubSource): the end of
    /// central directory record (Zip64's too) and the central directory's entries, and each
    /// entry's local header. Only what a release archive needs: one disk, Stored or Deflate, no
    /// encryption. Anything else is malformed (FormatException), and the updater then takes the
    /// whole zip.
    internal static class ZipRanges
    {
        /// How much of the zip's end is read first: the end record, its comment (at most 64 KB) and
        /// Zip64's locator.
        public const int TailSize = 64 << 10;

        public const ushort Stored = 0, Deflate = 8;

        /// One central directory entry.
        public sealed record Entry(string Name, ushort Method, ushort Flags, long CompressedSize, long Size, long Offset);

        /// Where the central directory is (from the end record), or what to read to find it: a
        /// Zip64 end record outside `tail` (`Zip64At` set, the rest 0).
        public readonly record struct Directory(long Offset, long Size, long Entries, long Zip64At);

        /// The central directory's place, from the zip's last `tail.Length` bytes (which end at
        /// `zipSize`). `zip64Record`: the Zip64 end record's bytes, once read (a second call).
        public static Directory FindDirectory(ReadOnlySpan<byte> tail, long zipSize, ReadOnlySpan<byte> zip64Record = default)
        {
            long tailStart = zipSize - tail.Length;
            int at = -1;
            for (int i = tail.Length - 22; i >= 0; i--)
                if (U32(tail, i) == 0x06054b50 && i + 22 + U16(tail, i + 20) == tail.Length) { at = i; break; }
            if (at < 0) throw new FormatException("no end of central directory record");
            if (U16(tail, at + 4) != 0 || U16(tail, at + 6) != 0) throw new FormatException("a zip of several disks");
            long entries = U16(tail, at + 10), size = U32(tail, at + 12), offset = U32(tail, at + 16);
            if (entries == 0xFFFF || size == 0xFFFFFFFF || offset == 0xFFFFFFFF)
            {
                if (at < 20 || U32(tail, at - 20) != 0x07064b50) throw new FormatException("no Zip64 end of central directory locator");
                long recordAt = (long)U64(tail, at - 12);
                ReadOnlySpan<byte> record;
                if (zip64Record.Length >= 56) record = zip64Record;
                else if (recordAt >= tailStart && recordAt + 56 <= zipSize) record = tail.Slice((int)(recordAt - tailStart), 56);
                else return new Directory(0, 0, 0, recordAt);
                if (U32(record, 0) != 0x06064b50) throw new FormatException("no Zip64 end of central directory record");
                entries = (long)U64(record, 32);
                size = (long)U64(record, 40);
                offset = (long)U64(record, 48);
            }
            if (offset < 0 || size < 0 || offset + size > zipSize || entries < 0 || entries > size / 46) throw new FormatException("the central directory is outside the zip");
            return new Directory(offset, size, entries, 0);
        }

        /// The central directory's entries (`directory`: its bytes, `count`: the end record's count).
        public static List<Entry> ReadDirectory(ReadOnlySpan<byte> directory, long count, long zipSize)
        {
            var entries = new List<Entry>((int)Math.Min(count, 100_000));
            int at = 0;
            for (long n = 0; n < count; n++)
            {
                if (at + 46 > directory.Length || U32(directory, at) != 0x02014b50) throw new FormatException("a malformed central directory entry");
                ushort flags = U16(directory, at + 8), method = U16(directory, at + 10);
                long compressed = U32(directory, at + 20), size = U32(directory, at + 24);
                int nameLength = U16(directory, at + 28), extraLength = U16(directory, at + 30), commentLength = U16(directory, at + 32);
                long offset = U32(directory, at + 42);
                if (U16(directory, at + 34) != 0) throw new FormatException("an entry on another disk");
                int end = at + 46 + nameLength + extraLength + commentLength;
                if (end > directory.Length) throw new FormatException("a central directory entry past its end");
                var name = Encoding.UTF8.GetString(directory.Slice(at + 46, nameLength));
                // Zip64's extended sizes and offset, for the fields set to their marker.
                var extra = directory.Slice(at + 46 + nameLength, extraLength);
                for (int e = 0; e + 4 <= extra.Length;)
                {
                    ushort id = U16(extra, e), length = U16(extra, e + 2);
                    if (e + 4 + length > extra.Length) throw new FormatException("a malformed extra field");
                    if (id == 0x0001)
                    {
                        var z = extra.Slice(e + 4, length);
                        int p = 0;
                        if (size == 0xFFFFFFFF) size = Next64(z, ref p);
                        if (compressed == 0xFFFFFFFF) compressed = Next64(z, ref p);
                        if (offset == 0xFFFFFFFF) offset = Next64(z, ref p);
                    }
                    e += 4 + length;
                }
                if (offset < 0 || compressed < 0 || size < 0 || offset + 30 + compressed > zipSize) throw new FormatException($"{name}: outside the zip");
                entries.Add(new Entry(name, method, flags, compressed, size, offset));
                at = end;
            }
            return entries;
        }

        /// Whether the updater can read an entry: Stored or Deflate, not encrypted (flag bits 0 and 6).
        public static bool Readable(Entry e) => (e.Method == Stored || e.Method == Deflate) && (e.Flags & 0x41) == 0;

        /// The bytes of a local header before its data: 30 and its name and extra field. `head`:
        /// at least the header's first 30 bytes.
        public static int LocalHeaderLength(ReadOnlySpan<byte> head)
        {
            if (head.Length < 30 || U32(head, 0) != 0x04034b50) throw new FormatException("no local file header where the central directory says");
            return 30 + U16(head, 26) + U16(head, 28);
        }

        static long Next64(ReadOnlySpan<byte> z, ref int p)
        {
            if (p + 8 > z.Length) throw new FormatException("a short Zip64 extra field");
            var v = (long)U64(z, p);
            p += 8;
            return v;
        }

        static ushort U16(ReadOnlySpan<byte> b, int at) => (ushort)(b[at] | b[at + 1] << 8);
        static uint U32(ReadOnlySpan<byte> b, int at) => (uint)(b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24);
        static ulong U64(ReadOnlySpan<byte> b, int at) => U32(b, at) | (ulong)U32(b, at + 4) << 32;

        /// A stream of the next `length` bytes of `inner`, which it leaves open; Drain reads what
        /// the reader left.
        internal sealed class Slice(Stream inner, long length, Action<int> read) : Stream
        {
            long left = length;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

            public override int Read(Span<byte> buffer)
            {
                if (left <= 0) return 0;
                int n = inner.Read(buffer[..(int)Math.Min(buffer.Length, left)]);
                if (n <= 0) throw new UpdateException(UpdateFailure.Unreachable, "the answer ended early");
                left -= n;
                read(n);
                return n;
            }

            public void Drain()
            {
                var skip = new byte[1 << 14];
                while (left > 0) _ = Read(skip.AsSpan());
            }
        }
    }
}
