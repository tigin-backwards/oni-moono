using System.Collections.Generic;
using System.Linq;
using OniMoono.Desktop.Vulkan;
using Xunit;
using static OniMoono.Desktop.Vulkan.Vk;

namespace OniMoono.Tests
{
    /// The bookkeeping of video memory over-budget handling (#162, VkDevice.Eviction): which
    /// textures count as idle, which go first, how much over-budget frees, and where each level
    /// lies in a texture's CPU copy.
    public class VkEvictionTests
    {
        sealed record Tex(string Name, long Stamp, long Bytes, bool Evictable = true);

        static List<string> Choose(IEnumerable<Tex> textures, long before, long needed)
            => VkEvictionPlan.Choose(textures.ToHashSet(), t => t.Stamp, t => t.Bytes, t => t.Evictable, before, needed).Select(t => t.Name).ToList();

        [Fact]
        public void TheLeastRecentlyUsedIdleTexturesGoFirstUntilEnoughIsFound()
        {
            var textures = new[]
            {
                new Tex("used now", 50, 100), new Tex("idle 3", 30, 100), new Tex("idle 1", 10, 100), new Tex("idle 2", 20, 100),
                new Tex("never used", -1, 100), new Tex("render texture", 0, 100, Evictable: false),
            };
            // Idle: last used before batch 40.
            Assert.Equal(new[] { "never used", "idle 1", "idle 2" }, Choose(textures, before: 40, needed: 250));
            // Everything idle when more is needed than there is; the used one never.
            Assert.Equal(new[] { "never used", "idle 1", "idle 2", "idle 3" }, Choose(textures, before: 40, needed: 10_000));
            // A last use in the threshold's own batch is not idle.
            Assert.Equal(new[] { "never used" }, Choose(textures, before: 10, needed: 10_000));
            Assert.Empty(Choose(textures, before: 40, needed: 0));
        }

        [Fact]
        public void IdlenessCountsFramesThroughTheBatchEachFrameBeganWith()
        {
            var ages = new VkFrameAges(8);
            // Nothing is old before any frame was presented.
            Assert.Equal(0, ages.Threshold(3));
            // Frames of two batches each (a readback submits mid-frame): frame k begins at 2k.
            for (int frame = 0; frame < 5; frame++) ages.Present(2 * (frame + 1));
            Assert.Equal(5, ages.Presented);
            // Recording frame 5 (from batch 10): idle through it and the 3 before means last
            // used before frame 2, which began at batch 4.
            Assert.Equal(4, ages.Threshold(3));
            Assert.Equal(8, ages.Threshold(1));
            // More frames than presented: nothing is that old.
            Assert.Equal(0, ages.Threshold(6));
            // The ring keeps its span: older questions clamp to it.
            for (int frame = 5; frame < 20; frame++) ages.Present(2 * (frame + 1));
            // 7 frames back from frame 20: frame 13, which began at batch 26.
            Assert.Equal(26, ages.Threshold(7));
            Assert.Equal(26, ages.Threshold(100));
        }

        [Fact]
        public void OverBudgetFreesDownToFivePercentUnderItAtMostSoMuchAtATime()
        {
            Assert.Equal(0, VkEvictionPlan.OverBudget(3000, 3000, 1000));
            Assert.Equal(0, VkEvictionPlan.OverBudget(100, 0, 1000));
            Assert.Equal(100 + 150, VkEvictionPlan.OverBudget(3100, 3000, 1000));
            Assert.Equal(200, VkEvictionPlan.OverBudget(3600, 3000, 200));
        }

        /// #196: AMD's Windows driver reports a full heap's budget as its use (7106 MB of 7106
        /// MB): with a margin, a heap at its budget, or within the margin of it, frees down to
        /// the margin and 5 % under it.
        [Fact]
        public void WithAMarginAHeapAtItsBudgetFreesDownToTheMarginUnderIt()
        {
            Assert.Equal(0, VkEvictionPlan.OverBudget(2800, 3000, 1000, 200));
            Assert.Equal(200 + 150, VkEvictionPlan.OverBudget(3000, 3000, 1000, 200));
            Assert.Equal(100 + 150, VkEvictionPlan.OverBudget(2900, 3000, 1000, 200));
            Assert.Equal(256, VkEvictionPlan.OverBudget(7106, 7106, 256, 128));
        }

        [Fact]
        public void ACopyPacksEachLevelAtA16ByteBoundary()
        {
            // 64x48 RGBAFloat, 3 levels: 49152, 12288, 3072 bytes.
            var offsets = VkTexelLayout.Offsets(64, 48, 1, 3, 1, 16, 1, volume: false, out long total);
            Assert.Equal(new long[] { 0, 49152, 49152 + 12288 }, offsets);
            Assert.Equal(49152 + 12288 + 3072, total);
            // R8 5x3: levels of 15, 2 (2x1) and 1 bytes, each from a 16-byte boundary.
            offsets = VkTexelLayout.Offsets(5, 3, 1, 3, 1, 1, 1, volume: false, out total);
            Assert.Equal(new long[] { 0, 16, 32 }, offsets);
            Assert.Equal(48, total);
            // BC3 (16-byte 4x4 blocks), an array of 2: 8x8 is 4 blocks, 4x4 one, 2x2 one.
            offsets = VkTexelLayout.Offsets(8, 8, 1, 3, 2, 16, 4, volume: false, out total);
            Assert.Equal(new long[] { 0, 128, 160 }, offsets);
            Assert.Equal(192, total);
            // 3D 4x4x4 RGBA8: slices halve with the levels.
            offsets = VkTexelLayout.Offsets(4, 4, 4, 2, 1, 4, 1, volume: true, out total);
            Assert.Equal(new long[] { 0, 256 }, offsets);
            Assert.Equal(256 + 32, total);
        }

        [Fact]
        public unsafe void EvictedTexelsAreCountedWhileHeld()
        {
            long before = VkEvictedTexels.LiveBytes;
            var copy = VkEvictedTexels.Make(VkImageViewType.Type2d, 16, 16, 1, 1, 1, 16, 1);
            Assert.Equal(4096, copy.Size);
            Assert.Equal((16, 16, 1), copy.Extent(0));
            Assert.Equal(before + 4096, VkEvictedTexels.LiveBytes);
            copy.Data[4095] = 7;
            copy.Free();
            copy.Free();
            Assert.Equal(before, VkEvictedTexels.LiveBytes);
        }

        [Fact]
        public void TheDeviceFullFaultParses()
        {
            Assert.Equal("2900", VkFault.Parse("device-full:2900,alloc-every:40")["device-full"]);
        }
    }
}
