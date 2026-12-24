using OniMoono.Desktop.Vulkan;
using Xunit;

namespace OniMoono.Tests
{
    /// The rows a texture keeps for partial uploads (VkTexture.UploadedRows) stand for
    /// copies recorded in the open batch until it is submitted (KeptUploads, #122): a batch that
    /// never reaches the GPU leaves nothing for the next upload to skip rows against.
    public class VkKeptUploadsTests
    {
        [Fact]
        public void ALostBatchForgetsTheRowsItsCopiesKept()
        {
            var kept = new KeptUploads();
            var a = new VkTexture { UploadedRows = new ulong[] { 1, 2, 3, 4 } };
            var b = new VkTexture { UploadedRows = new ulong[] { 5, 6, 7, 8 } };
            kept.Add(a);
            kept.Add(b);
            kept.Lost();
            Assert.Null(a.UploadedRows);
            Assert.Null(b.UploadedRows);
            Assert.Equal(0, kept.Count);
        }

        [Fact]
        public void ASubmittedBatchsRowsOutliveALaterLostOne()
        {
            var kept = new KeptUploads();
            var a = new VkTexture { UploadedRows = new ulong[] { 1, 2, 3, 4 } };
            var b = new VkTexture { UploadedRows = new ulong[] { 5, 6, 7, 8 } };
            kept.Add(a);
            kept.Submitted();
            kept.Add(b);
            kept.Lost();
            Assert.Equal(new ulong[] { 1, 2, 3, 4 }, a.UploadedRows);
            Assert.Null(b.UploadedRows);
        }

        /// A texture kept by a submitted batch and changed again in a lost one forgets all it
        /// kept: its image holds the first batch's rows, not the second's.
        [Fact]
        public void ATextureChangedAgainInALostBatchIsForgotten()
        {
            var kept = new KeptUploads();
            var a = new VkTexture { UploadedRows = new ulong[] { 1, 2, 3, 4 } };
            kept.Add(a);
            kept.Submitted();
            a.UploadedRows[0] = 9;
            kept.Add(a);
            kept.Lost();
            Assert.Null(a.UploadedRows);
        }
    }
}
