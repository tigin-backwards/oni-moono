using System;

namespace OniMoono.Desktop.Metal
{
    /// The constant blocks a render encoder holds, by stage and buffer slot: a draw whose block is
    /// the bytes already bound at its slot binds nothing (they stay bound until the encoder ends
    /// or the slot is set again). Device thread only.
    internal sealed class MetalBoundBytes
    {
        public const int Slots = 31;
        readonly byte[][][] kept = [new byte[Slots][], new byte[Slots][]];
        readonly int[][] lengths = [new int[Slots], new int[Slots]];

        /// Blocks set and blocks left as they were, for the frame counts.
        public long Set, Unchanged;

        /// True when `bytes` differ from what `stage`'s `slot` holds (and are kept as what it
        /// holds now: the caller sets them).
        public bool Changed(int stage, int slot, ReadOnlySpan<byte> bytes)
        {
            if ((uint)slot >= Slots)
            {
                Set++;
                return true;
            }
            var k = kept[stage][slot];
            if (k != null && lengths[stage][slot] == bytes.Length && bytes.SequenceEqual(k.AsSpan(0, bytes.Length)))
            {
                Unchanged++;
                return false;
            }
            if (k == null || k.Length < bytes.Length) kept[stage][slot] = k = new byte[Math.Max(bytes.Length, 64)];
            bytes.CopyTo(k);
            lengths[stage][slot] = bytes.Length;
            Set++;
            return true;
        }

        /// A new encoder holds no blocks.
        public void Forget()
        {
            Array.Fill(lengths[0], -1);
            Array.Fill(lengths[1], -1);
        }
    }

    /// What a buffer bound at a stage's slot needs from the encoder.
    internal enum BufferBind
    {
        /// Bound there at that offset already.
        None,
        /// Bound there at another offset: `set…BufferOffset`, which adds no resource to the
        /// encoder's list.
        Offset,
        /// `set…Buffer:offset:atIndex:`.
        Buffer,
    }

    /// The buffers a render encoder holds, by stage (vertex, fragment) and slot, with their
    /// offsets. Device thread only.
    internal sealed class MetalBoundBuffers
    {
        public const int Slots = 31;
        readonly nint[][] buffers = [new nint[Slots], new nint[Slots]];
        readonly long[][] offsets = [new long[Slots], new long[Slots]];

        /// What binding `buffer` at `offset` to `stage`'s `slot` takes (and kept as bound).
        public BufferBind Bind(int stage, int slot, nint buffer, long offset)
        {
            var b = buffers[stage];
            var o = offsets[stage];
            if (b[slot] == buffer && buffer != 0)
            {
                if (o[slot] == offset) return BufferBind.None;
                o[slot] = offset;
                return BufferBind.Offset;
            }
            b[slot] = buffer;
            o[slot] = offset;
            return BufferBind.Buffer;
        }

        /// The slot's buffer is let go of (its handle may name another buffer later): the next
        /// bind there sets the buffer.
        public void Forget(int stage, int slot) => buffers[stage][slot] = 0;

        /// A new encoder holds no buffers.
        public void Forget()
        {
            Array.Clear(buffers[0]);
            Array.Clear(buffers[1]);
        }
    }
}
