using Brutal.VulkanApi;
using OniMoono.Desktop.Vulkan;
using Xunit;

namespace OniMoono.Tests
{
    /// Where images ask VMA to put them (VkImageResource.MemoryFor, #115): render targets on
    /// memory of their own at the highest priority, everything else in the shared blocks.
    public class VkImageAllocationTests
    {
        const VkImageUsageFlags Texture = VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferDstBit;

        [Theory]
        [InlineData(VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit)]
        [InlineData(VkImageUsageFlags.DepthStencilAttachmentBit | VkImageUsageFlags.TransferDstBit)]
        [InlineData(VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit)]
        public void RenderTargetsGetMemoryOfTheirOwnAtHighPriority(VkImageUsageFlags usage)
        {
            var a = VkImageResource.MemoryFor(usage, ownTargetMemory: true);
            Assert.Equal(Vma.MemoryUsageAutoPreferDevice, a.usage);
            Assert.Equal(Vma.AllocationCreateDedicatedMemoryBit, a.flags);
            Assert.Equal(1f, a.priority);
        }

        [Fact]
        public void TexturesShareTheBlocks()
        {
            var a = VkImageResource.MemoryFor(Texture, ownTargetMemory: true);
            Assert.Equal(Vma.MemoryUsageAutoPreferDevice, a.usage);
            Assert.Equal(0u, a.flags);
            Assert.Equal(0f, a.priority);
        }

        [Fact]
        public void PooledTargetsShareTheBlocksAsBefore()
        {
            var a = VkImageResource.MemoryFor(VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit, ownTargetMemory: false);
            Assert.Equal(0u, a.flags);
            Assert.Equal(0f, a.priority);
        }
    }
}
