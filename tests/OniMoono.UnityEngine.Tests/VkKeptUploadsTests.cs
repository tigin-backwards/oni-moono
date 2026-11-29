using OniMoono.Desktop.Vulkan;
using Xunit;

namespace OniMoono.Tests
{
    /// The texels a texture keeps for partial uploads (VkTexture.UploadedTexels) stand for
    /// copies recorded in the open batch until it is submitted (KeptUploads, #122): a batch that
    /// never reaches the GPU leaves nothing for the next upload to skip rows against.
    public class VkKeptUploadsTests
    {
        [Fact]
        public void ALostBatchForgetsTheTexelsItsCopiesKept()
        {
            var kept = new KeptUploads();
            var a = new VkTexture { UploadedTexels = new byte[] { 1, 2, 3, 4 } };
            var b = new VkTexture { UploadedTexels = new byte[] { 5, 6, 7, 8 } };
            kept.Add(a);
            kept.Add(b);
            kept.Lost();
            Assert.Null(a.UploadedTexels);
            Assert.Null(b.UploadedTexels);
            Assert.Equal(0, kept.Count);
        }

        [Fact]
        public void ASubmittedBatchsTexelsOutliveALaterLostOne()
        {
            var kept = new KeptUploads();
            var a = new VkTexture { UploadedTexels = new byte[] { 1, 2, 3, 4 } };
            var b = new VkTexture { UploadedTexels = new byte[] { 5, 6, 7, 8 } };
            kept.Add(a);
            kept.Submitted();
            kept.Add(b);
            kept.Lost();
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, a.UploadedTexels);
            Assert.Null(b.UploadedTexels);
        }

        /// A texture kept by a submitted batch and changed again in a lost one forgets all it
        /// kept: its image holds the first batch's rows, not the second's.
        [Fact]
        public void ATextureChangedAgainInALostBatchIsForgotten()
        {
            var kept = new KeptUploads();
            var a = new VkTexture { UploadedTexels = new byte[] { 1, 2, 3, 4 } };
            kept.Add(a);
            kept.Submitted();
            a.UploadedTexels[0] = 9;
            kept.Add(a);
            kept.Lost();
            Assert.Null(a.UploadedTexels);
        }
    }
}
