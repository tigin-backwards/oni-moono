using System;
using System.IO.Hashing;

namespace OniMoono.Desktop
{
    /// What a texture's last upload held, one 64-bit hash a row: enough for the next upload into
    /// the same storage to send only the rows between the first and the last that differ, or
    /// none. A copy of the texels would tell the same for 128 times the memory (64x64 RGBAFloat):
    /// 555 MB for the animation batches of a late-game colony seen whole (#228).
    internal static class UploadedRows
    {
        /// Largest texture whose rows are kept.
        public const long Limit = 4 << 20;

        /// The hashes of `texels`, `rows` rows of the same length.
        public static ulong[] Of(ReadOnlySpan<byte> texels, int rows)
        {
            var hashes = new ulong[rows];
            Keep(texels, hashes, 0, rows - 1);
            return hashes;
        }

        /// The first and the last row of `texels` that differ from `before`'s; false when none do.
        public static bool Changed(ReadOnlySpan<byte> texels, ulong[] before, out int first, out int last)
        {
            int rowBytes = texels.Length / before.Length;
            first = 0;
            last = before.Length - 1;
            while (first <= last && Hash(texels, first, rowBytes) == before[first]) first++;
            if (first > last) return false;
            while (last > first && Hash(texels, last, rowBytes) == before[last]) last--;
            return true;
        }

        /// Rows `first` to `last` of `texels` were uploaded.
        public static void Keep(ReadOnlySpan<byte> texels, ulong[] into, int first, int last)
        {
            int rowBytes = texels.Length / into.Length;
            for (int y = first; y <= last; y++) into[y] = Hash(texels, y, rowBytes);
        }

        static ulong Hash(ReadOnlySpan<byte> texels, int row, int rowBytes) => XxHash3.HashToUInt64(texels.Slice(row * rowBytes, rowBytes));
    }
}
