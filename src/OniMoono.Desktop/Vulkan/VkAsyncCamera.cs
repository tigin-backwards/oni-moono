using System;
using static OniMoono.Desktop.Vulkan.Vk;
using OniMoono.Engine.Rendering;
using Area = OniMoono.Engine.Rendering.AsyncCamera.Area;

namespace OniMoono.Desktop.Vulkan
{
    // Both the detail image and the persistent asteroid map have their top row first.
    // Only the presenter writes the map, in the same queue as the game's captured frames.
    internal sealed unsafe class VkAsyncCamera(VkContext vk)
    {
        const int Resolution = 2048;
        VkImageResource atlas;
        (int Generation, int Overlay) content;
        int recorded = -1;
        Area bounds;

        static VkImageSubresourceLayers Layers => new() { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 };

        void Clear(VulkanCommands cb, VkImage image)
        {
            var background = new VkClearColorValue();
            var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 };
            vk.Device.Fn.vkCmdClearColorImage(cb.Handle, image, VkImageLayout.TransferDstOptimal, &background, 1, &range);
        }

        static int Pixel(float fraction, int extent) => Math.Clamp((int)MathF.Round(fraction * extent), 0, extent);

        internal static bool Project(Area a, int aw, int ah, Area b, int bw, int bh, out VkImageBlit blit)
        {
            blit = default;
            if (!a.Valid || !b.Valid) return false;
            float left = Math.Max(a.Left, b.Left), bottom = Math.Max(a.Bottom, b.Bottom);
            float top = Math.Min(a.Bottom + a.Height, b.Bottom + b.Height), right = Math.Min(a.Left + a.Width, b.Left + b.Width);
            if (right <= left || top <= bottom) return false;
            static VkOffset3D Point(Area r, float x, float y, int w, int h, int z) =>
                new(Pixel((x - r.Left) / r.Width, w), Pixel((r.Bottom + r.Height - y) / r.Height, h), z);
            blit.SrcSubresource = blit.DstSubresource = Layers;
            blit.SrcOffsets[0] = Point(a, left, top, aw, ah, 0);
            blit.SrcOffsets[1] = Point(a, right, bottom, aw, ah, 1);
            blit.DstOffsets[0] = Point(b, left, top, bw, bh, 0);
            blit.DstOffsets[1] = Point(b, right, bottom, bw, bh, 1);
            return blit.SrcOffsets[0].X < blit.SrcOffsets[1].X && blit.SrcOffsets[0].Y < blit.SrcOffsets[1].Y &&
                blit.DstOffsets[0].X < blit.DstOffsets[1].X && blit.DstOffsets[0].Y < blit.DstOffsets[1].Y;
        }

        static void Blit(VulkanCommands cb, VkImageResource from, Area source, VkImage to, Area dest, int width, int height)
        {
            if (Project(source, from.Width, from.Height, dest, width, height, out var region))
                cb.BlitImage(from.Image, VkImageLayout.TransferSrcOptimal, to, VkImageLayout.TransferDstOptimal,
                    new ReadOnlySpan<VkImageBlit>(&region, 1), VkFilter.Linear);
        }

        public void Draw(VulkanCommands cb, VkBackBuffer frame, VkImage target, int width, int height, Area view)
        {
            var detail = frame.Color;
            detail.ForTransferRead(cb);
            if (atlas == null)
                atlas = VkImageResource.Create(vk, VkFormat.R8G8B8A8Unorm, VkImageViewType.Type2d, Resolution, Resolution, 1, 1, 1,
                    VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.TransferSrcBit, name: "smooth camera", kind: "presenter");
            var key = (frame.MapGeneration, frame.MapScene.Overlay);
            if (content != key)
            {
                content = key;
                bounds = frame.MapScene.Bounds;
                atlas.ForTransferWrite(cb);
                Clear(cb, atlas.Image);
                recorded = -1;
            }
            var source = frame.MapScene.Camera.View(frame.MapScene.Aspect);
            var clean = frame.WorldAnnotations ? frame.HasCleanWorld ? frame.CleanWorld : null : detail;
            if (clean != null && recorded != frame.MapFrame)
            {
                clean.ForTransferRead(cb);
                atlas.ForTransferWrite(cb);
                Blit(cb, clean, source, atlas.Image, bounds, atlas.Width, atlas.Height);
                recorded = frame.MapFrame;
            }
            atlas.ForTransferRead(cb);
            if (!source.Covers(view))
            {
                if (!bounds.Covers(view)) { Clear(cb, target); OrderWrites(cb, target); }
                Blit(cb, atlas, bounds, target, view, width, height);
                OrderWrites(cb, target);
            }
            Blit(cb, detail, source, target, view, width, height);
            detail.ForAttachment(cb);
        }

        static void OrderWrites(VulkanCommands cb, VkImage image) => VkPresenter.Barrier(cb, image,
            VkImageLayout.TransferDstOptimal, VkImageLayout.TransferDstOptimal, VkPipelineStageFlags2.AllTransferBit,
            VkAccessFlags2.TransferWriteBit, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit);

        public void Dispose() => atlas?.Destroy(vk);
    }
}
