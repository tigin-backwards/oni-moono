using System;
using OniMoono.Desktop;
using Xunit;

namespace OniMoono.Tests
{
    /// The rows a partial upload sends: between the first and the last that changed since the
    /// upload before (UploadedRows).
    public class UploadedRowsTests
    {
        const int Rows = 16, RowBytes = 48;

        [Fact]
        public void TheSameTexelsChangeNothing()
        {
            var texels = Texels();
            Assert.False(UploadedRows.Changed(texels, UploadedRows.Of(texels, Rows), out _, out _));
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(15, 15)]
        [InlineData(3, 9)]
        [InlineData(0, 15)]
        public void TheRowsFromTheFirstToTheLastChangedAreFound(int from, int to)
        {
            var texels = Texels();
            var kept = UploadedRows.Of(texels, Rows);
            texels[from * RowBytes] ^= 1;
            if (to != from) texels[(to + 1) * RowBytes - 1] ^= 0x80;
            Assert.True(UploadedRows.Changed(texels, kept, out int first, out int last));
            Assert.Equal((from, to), (first, last));
            UploadedRows.Keep(texels, kept, first, last);
            Assert.False(UploadedRows.Changed(texels, kept, out _, out _));
            Assert.Equal(UploadedRows.Of(texels, Rows), kept);
        }

        /// Rows compared where they are: two that trade places both changed.
        [Fact]
        public void SwappedRowsChanged()
        {
            var texels = Texels();
            var kept = UploadedRows.Of(texels, Rows);
            var row = texels.AsSpan(2 * RowBytes, RowBytes).ToArray();
            texels.AsSpan(5 * RowBytes, RowBytes).CopyTo(texels.AsSpan(2 * RowBytes));
            row.CopyTo(texels.AsSpan(5 * RowBytes));
            Assert.True(UploadedRows.Changed(texels, kept, out int first, out int last));
            Assert.Equal((2, 5), (first, last));
        }

        static byte[] Texels()
        {
            var texels = new byte[Rows * RowBytes];
            new Random(1).NextBytes(texels);
            return texels;
        }
    }
}
