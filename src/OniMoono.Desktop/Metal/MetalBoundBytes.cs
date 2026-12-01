using System;

namespace OniMoono.Desktop.Metal
{
    /// The constant blocks a render encoder holds (setVertexBytes, setFragmentBytes), by stage and
    /// buffer slot: a draw whose block is the bytes already set at its slot sets nothing (they
    /// stay bound until the encoder ends or the slot is set again). Device thread only.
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
}
