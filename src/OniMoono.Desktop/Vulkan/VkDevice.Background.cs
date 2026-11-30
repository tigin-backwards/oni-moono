using System;
using System.Collections.Generic;
using Brutal.VulkanApi;
using OniMoono.Desktop.Gl;

namespace OniMoono.Desktop.Vulkan
{
    /// The background uploads' device side on Vulkan (GlBackgroundUploads, IBackgroundUploader):
    /// on the device thread while it has no frame to execute, each texture goes up in a submission
    /// of its own, ahead of the frame being recorded. It has its own command buffer, host staging
    /// and fence: a frame's staging and command buffers are the frame's, recycled only at its
    /// end. At most InFlightBytes of these uploads are on the queue at once (as OpenGL's fence
    /// every 32 MiB): a frame handed over waits at most for one texture's recording, never for
    /// the GPU to catch up with the uploads. A frame's commands that sample one of these textures
    /// come after its submission on the one queue, and its last barrier (to shader reads) orders
    /// them.
    internal sealed unsafe partial class VkDevice : IBackgroundUploader
    {
        sealed class BackgroundBatch
        {
            public CommandBuffer Cb;
            public VkFence Fence;
            /// Staging chunks this upload's copies read, back to the free list once its fence has
            /// signaled.
            public readonly List<VkBufferAlloc> Chunks = new();
            public long ChunkUsed;
            /// Storage the upload replaced that no open batch names: destroyed with the fence.
            public readonly List<Action> Retired = new();
            public long Bytes;
        }

        /// The upload recording now (device thread), null otherwise: Upload and Stage record into
        /// its command buffer and staging instead of the frame's.
        BackgroundBatch background;

        const long InFlightBytes = 32L << 20, BackgroundChunk = 8L << 20;
        /// Staging chunks kept between uploads (enough for InFlightBytes and one upload more).
        const int KeptBackgroundChunks = 6;
        VkCommandPool backgroundPool;
        readonly List<BackgroundBatch> backgroundInFlight = new();
        readonly Stack<BackgroundBatch> backgroundFree = new();
        readonly List<VkBufferAlloc> backgroundChunks = new();
        long backgroundBytes;

        /// Loaded textures go up in the background (main thread, as they load).
        public override bool UploadInBackground(OniMoono.Engine.Rendering.TextureNative texture) => GlBackgroundUploads.Queue(texture);

        public bool CaughtUp()
        {
            for (int i = 0; i < backgroundInFlight.Count; i++)
            {
                var b = backgroundInFlight[i];
                var r = vk.Device.PInvoke.vkGetFenceStatus.Invoke(vk.Device.Handle, b.Fence);
                if (r == VkResult.NotReady) continue;
                // Done, or the device was lost (nothing more runs; what it held is released).
                if (r != VkResult.Success && r != VkResult.ErrorDeviceLost) VkCheck.Ok(r, "vkGetFenceStatus");
                backgroundInFlight.RemoveAt(i--);
                Recycle(b);
            }
            return backgroundBytes < InFlightBytes;
        }

        void Recycle(BackgroundBatch b)
        {
            backgroundBytes -= b.Bytes;
            b.Bytes = 0;
            foreach (var release in b.Retired) release();
            b.Retired.Clear();
            foreach (var c in b.Chunks)
                if (c.Size == BackgroundChunk && backgroundChunks.Count < KeptBackgroundChunks) backgroundChunks.Add(c);
                else c.Destroy(vk);
            b.Chunks.Clear();
            b.ChunkUsed = 0;
            var fence = b.Fence;
            vk.Device.PInvoke.vkResetFences.Invoke(vk.Device.Handle, 1, &fence);
            backgroundFree.Push(b);
        }

        public void Upload(DeviceTexture g, TexelUpload u, GlTextures.SamplerSettings sampler, long bytes)
        {
            if (deviceLost) return;
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            var b = backgroundFree.Count > 0 ? backgroundFree.Pop() : NewBackgroundBatch();
            var begin = new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit };
            VkCheck.Ok(vk.Device.PInvoke.vkBeginCommandBuffer.Invoke(b.Cb.Handle, &begin), "vkBeginCommandBuffer");
            bool submitted = false;
            var before = g.Vk?.Image;
            background = b;
            try
            {
                Upload(g, u);
                ApplySampler(g, sampler);
                VkCheck.Ok(vk.Device.PInvoke.vkEndCommandBuffer.Invoke(b.Cb.Handle), "vkEndCommandBuffer");
                foreach (var c in b.Chunks) c.Flush(vk);
                var info = new VkCommandBufferSubmitInfo { CommandBuffer = b.Cb.Handle };
                var submit = new VkSubmitInfo2 { CommandBufferInfoCount = 1, CommandBufferInfos = &info };
                vk.Queue.Submit2(new Span<VkSubmitInfo2>(&submit, 1), b.Fence);
                submitted = true;
                b.Bytes = bytes;
                backgroundBytes += bytes;
                backgroundInFlight.Add(b);
            }
            catch (Exception e)
            {
                // As a recorded command's failure (a lost device, video memory run out), but the
                // frame being recorded is left as it is.
                NoteFailure(e);
            }
            finally
            {
                background = null;
                if (!submitted)
                {
                    // Nothing reached the queue: the buffer is reset for its next use, the storage
                    // it replaced goes with the frame, and storage it made holds nothing (its
                    // barriers never ran).
                    vk.Device.PInvoke.vkResetCommandBuffer.Invoke(b.Cb.Handle, 0);
                    if (g.Vk?.Image is { } made && made != before) (made.Layout, made.Stages, made.Access) = (VkImageLayout.Undefined, 0, 0);
                    foreach (var release in b.Retired) frames.RetireStorage(release);
                    b.Retired.Clear();
                    Recycle(b);
                }
                VkTimings.TextureUploads += System.Diagnostics.Stopwatch.GetTimestamp() - t;
            }
        }

        /// At each present (device thread): finished uploads give back their staging, and once
        /// none is queued or on the GPU the staging chunks kept for the next are released, so
        /// they hold no host memory between loads.
        void BackgroundAtPresent()
        {
            if (backgroundInFlight.Count > 0) CaughtUp();
            if (backgroundInFlight.Count > 0 || backgroundChunks.Count == 0 || GlBackgroundUploads.Pending) return;
            foreach (var c in backgroundChunks) c.Destroy(vk);
            backgroundChunks.Clear();
        }

        BackgroundBatch NewBackgroundBatch()
        {
            if (backgroundPool.IsNull())
                backgroundPool = vk.Device.CreateCommandPool(new VkCommandPoolCreateInfo { QueueFamilyIndex = vk.QueueFamily, Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit }, null);
            return new BackgroundBatch
            {
                Cb = Brutal.VulkanApi.Abstractions.DeviceExtensions.AllocateCommandBuffer(vk.Device,
                    new VkCommandBufferAllocateInfo { CommandPool = backgroundPool, Level = VkCommandBufferLevel.Primary }),
                Fence = vk.Device.CreateFence(new VkFenceCreateInfo(), null),
            };
        }

        /// Room in the background upload's staging for `data` (Stage, while `background` records).
        (VkBuffer Buffer, long Offset) BackgroundStaging(ReadOnlySpan<byte> data, long alignment)
        {
            var b = background;
            long at = 0;
            VkBufferAlloc chunk = b.Chunks.Count > 0 ? b.Chunks[^1] : null;
            if (chunk != null) at = (b.ChunkUsed + alignment - 1) / alignment * alignment;
            if (chunk == null || at + data.Length > chunk.Size)
            {
                if (data.Length <= BackgroundChunk && backgroundChunks.Count > 0)
                {
                    chunk = backgroundChunks[^1];
                    backgroundChunks.RemoveAt(backgroundChunks.Count - 1);
                }
                else chunk = VkBufferAlloc.Create(vk, Math.Max(BackgroundChunk, data.Length), VkBufferUsageFlags.TransferSrcBit, hostWrite: true, preferHost: true, kind: "background staging");
                if (chunk.Mapped == null) throw new InvalidOperationException("the background staging is not host visible");
                b.Chunks.Add(chunk);
                at = 0;
            }
            data.CopyTo(new Span<byte>(chunk.Mapped + at, data.Length));
            b.ChunkUsed = at + data.Length;
            return (chunk.Buffer, at);
        }

        /// The old storage of a texture a background upload replaced: destroyed once that upload
        /// has run when no batch being recorded names it, else with the frame (RetireStorage).
        void RetireReplaced(VkTexture vt, Action destroy)
        {
            if (background != null && vt.LastUsedBatch != frames.Batch && vt.UploadedBatch != frames.Batch) background.Retired.Add(destroy);
            else frames.RetireStorage(destroy);
        }

        /// What the background uploads hold (device idle: ReleaseAll).
        void DestroyBackground()
        {
            foreach (var b in backgroundInFlight) Recycle(b);
            backgroundInFlight.Clear();
            foreach (var b in backgroundFree) vk.Device.DestroyFence(b.Fence, null);
            backgroundFree.Clear();
            foreach (var c in backgroundChunks) c.Destroy(vk);
            backgroundChunks.Clear();
            if (!backgroundPool.IsNull()) vk.Device.DestroyCommandPool(backgroundPool, null);
            backgroundPool = default;
        }
    }
}
