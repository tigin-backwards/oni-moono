using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;

namespace OniMoono.Desktop.Vulkan
{
    /// A texture's texels in CPU memory while it has no image (VkTexture.Evicted): each level
    /// tightly packed (its layers, or its 3D slices, one after another), each level at a
    /// 16-byte boundary, as copies between an image and a buffer lay them out. Native memory
    /// the system may page out, never host-visible video memory.
    internal sealed unsafe class VkEvictedTexels
    {
        public byte* Data;
        public long Size;
        public long[] Offsets;
        public VkImageViewType ViewType;
        public int Width, Height, Depth, Levels, Layers;

        static long liveBytes;
        static int live;

        /// What every texture's CPU copy holds (diagnostics).
        public static long LiveBytes => System.Threading.Interlocked.Read(ref liveBytes);
        public static int Live => live;

        public static VkEvictedTexels Make(VkImageViewType type, int width, int height, int depth, int levels, int layers, int blockBytes, int blockSize)
        {
            var offsets = VkTexelLayout.Offsets(width, height, depth, levels, layers, blockBytes, blockSize, type == VkImageViewType._3D, out long total);
            var e = new VkEvictedTexels
            {
                ViewType = type, Width = width, Height = height, Depth = depth, Levels = levels, Layers = layers, Offsets = offsets, Size = total,
                Data = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, total)),
            };
            System.Threading.Interlocked.Add(ref liveBytes, total);
            System.Threading.Interlocked.Increment(ref live);
            return e;
        }

        public void Free()
        {
            if (Data == null) return;
            NativeMemory.Free(Data);
            Data = null;
            System.Threading.Interlocked.Add(ref liveBytes, -Size);
            System.Threading.Interlocked.Decrement(ref live);
        }

        /// The extent of level `level`.
        public (int W, int H, int D) Extent(int level)
            => (Math.Max(1, Width >> level), Math.Max(1, Height >> level), ViewType == VkImageViewType._3D ? Math.Max(1, Depth >> level) : 1);
    }

    /// Where each level of a texture goes in a tightly packed copy (VkEvictedTexels).
    internal static class VkTexelLayout
    {
        /// One layer's (or one 3D slice's) bytes at a level of `width` x `height` texels.
        public static long SliceBytes(int width, int height, int blockBytes, int blockSize)
            => (long)((width + blockSize - 1) / blockSize) * ((height + blockSize - 1) / blockSize) * blockBytes;

        public static long[] Offsets(int width, int height, int depth, int levels, int layers, int blockBytes, int blockSize, bool volume, out long total)
        {
            var offsets = new long[levels];
            total = 0;
            for (int m = 0; m < levels; m++)
            {
                offsets[m] = total;
                int d = volume ? Math.Max(1, depth >> m) : 1;
                long bytes = SliceBytes(Math.Max(1, width >> m), Math.Max(1, height >> m), blockBytes, blockSize) * d * Math.Max(1, layers);
                total = (total + bytes + 15) & ~15L;
            }
            return offsets;
        }
    }

    /// The batch each recent frame began with (VkFrames.Batch at each present), so that "not
    /// used for N frames" is one comparison with a texture's batch stamps.
    internal sealed class VkFrameAges(int span)
    {
        readonly long[] starts = new long[span];
        long presented;

        public long Presented => presented;

        /// A frame was presented; `nextBatch` is the first batch of the frame that follows.
        public void Present(long nextBatch)
        {
            starts[presented % starts.Length] = nextBatch;
            presented++;
        }

        /// The first batch of the frame `frames` frames before the one being recorded: a texture
        /// whose last use came before it went unused through those frames and this one. 0 until
        /// that many frames have been presented (nothing is that old). At most the ring's span
        /// less one frame back.
        public long Threshold(int frames)
        {
            frames = Math.Clamp(frames, 1, starts.Length - 1);
            // starts[k] is where frame k + 1 began.
            long frame = presented - frames - 1;
            return frame < 0 ? 0 : starts[frame % starts.Length];
        }
    }

    /// Which textures to evict (VkDevice.Eviction): the least recently used of those idle
    /// since `before`, until `needed` bytes are found.
    internal static class VkEvictionPlan
    {
        public static List<T> Choose<T>(IEnumerable<T> textures, Func<T, long> stamp, Func<T, long> bytes, Func<T, bool> evictable, long before, long needed)
        {
            var idle = new List<(long Stamp, T Texture)>();
            foreach (var t in textures)
                if (evictable(t) && stamp(t) < before) idle.Add((stamp(t), t));
            idle.Sort((a, b) => a.Stamp.CompareTo(b.Stamp));
            var chosen = new List<T>();
            long found = 0;
            foreach (var (_, t) in idle)
            {
                if (found >= needed) break;
                chosen.Add(t);
                found += bytes(t);
            }
            return chosen;
        }

        /// The bytes to free when `usage` is less than `margin` under `budget` (or over it): down
        /// to `margin` and 5 % under it, at most `most` at a time; 0 further under it.
        public static long OverBudget(long usage, long budget, long most, long margin = 0)
            => budget <= 0 || usage + margin <= budget ? 0 : Math.Min(most, usage + margin - budget + budget / 20);
    }

    /// Video memory over-budget handling (#162). A colony can need more texture memory than a
    /// small GPU's budget (a 4 GB GTX 1650 Ti: 3.5 GB of textures, a 3.18 GB budget). D3D11 pages
    /// the surplus out to system memory; Vulkan leaves it to VMA, whose spill into system memory
    /// can fail as well, and an image that is not made samples as unbound (black). So:
    /// - **Eviction.** When the largest device-local heap is over its budget or within
    ///   VkContext.RoomMargin of it (checked every PressureEvery frames; AMD's Windows driver
    ///   reports a full heap's budget as its use, never less, #196) or an image allocation runs out of device memory, the least
    ///   recently used textures that no draw, upload or binding used for IdleFrames (OomIdleFrames
    ///   after a failed allocation) are copied to CPU memory (VkEvictedTexels), their images and
    ///   views destroyed, and the allocation tried again. Use is the batch stamps a texture
    ///   already carries (LastUsedBatch, set where a draw binds it; UploadedBatch; MadeBatch)
    ///   against the batch each recent frame began with (VkFrameAges): nothing per draw.
    /// - **Restore.** A draw that samples an evicted texture makes its image again and copies
    ///   the texels back in, ahead of the batch's rendering, as an upload; the CPU copy is then
    ///   freed. An upload into an evicted texture makes new storage and drops the copy.
    /// - **Last resort.** An image that cannot be made even after eviction: a new texture keeps
    ///   its uploaded texels as if evicted, and draws that sample it are skipped (the target
    ///   keeps what it held, as when the frame before drew it) until a restore succeeds, tried
    ///   again every RestoreRetryFrames frames. A texture that had an image keeps it (as before).
    /// Render textures are never evicted: their contents are the GPU's (a readback would be
    /// needed), they are few, rendered into every frame and in memory of their own at the
    /// highest priority (VkImageResource.MemoryFor). ONI_VULKAN_EVICT=off turns all of it off
    /// (an image that does not fit then fails, as before #162's fix).
    internal sealed unsafe partial class VkDevice
    {
        static readonly bool EvictionOff = Environment.GetEnvironmentVariable("ONI_VULKAN_EVICT") == "off";

        const int PressureEvery = 30, IdleFrames = 120, OomIdleFrames = 3, RestoreRetryFrames = 30;
        const long ReadbackChunk = 64L << 20, OomEvictAtLeast = 64L << 20, PressureEvictAtMost = 256L << 20;

        readonly VkFrameAges frameAges = new(256);
        VkCommandPool evictionPool;
        CommandBuffer evictionCb;
        bool evictionCbMade;
        long evictions, evictedTextures, evictedBytes, restoredTextures, skippedDraws, keptAfterFailure;
        int evictionLines;
        bool noRoomLogged;

        /// The draw whose evicted textures are being restored (PrepareTextures): its other
        /// textures are not evicted to make room for them.
        ProgramInputs restoringFor;

        bool InDraw(VkTexture vt)
        {
            var r = restoringFor;
            if (r == null) return false;
            for (int i = 0; i < r.TextureCount; i++)
                if (r.Textures[i].Texture.Vk == vt) return true;
            return false;
        }

        /// A draw left out: a texture it samples could not be made again. Always false.
        bool SkipDraw()
        {
            skippedDraws++;
            return false;
        }

        static long Stamp(VkTexture vt) => Math.Max(vt.LastUsedBatch, Math.Max(vt.UploadedBatch, vt.MadeBatch));

        static bool Evictable(VkTexture vt) => vt.Image != null && !vt.RenderTarget && vt.Evicted == null && vt.Texel.BlockBytes > 0 && vt.Image.Samples == 1
                                               && (vt.Image.Aspect & VkImageAspectFlags.ColorBit) != 0;

        /// At each present: every PressureEvery frames, the texture heap's use against its
        /// budget less VkContext.RoomMargin, the room descriptor pools are made in
        /// (ONI_VULKAN_FAIL=device-full: the textures' allocations against 95 % of its size, no
        /// margin). Nothing else on a GPU with that room. AMD's Windows driver gives a full heap
        /// a budget equal to its use (#196: 7106 MB used of 7106 MB, the process 318 MB over
        /// its DXGI budget), so an over-budget check alone never fires there. An integrated
        /// GPU's device memory is system memory already: nothing to gain there.
        void PressureAtPresent()
        {
            frameAges.Present(frames.Batch);
            if (frameAges.Presented % PressureEvery != 0 || deviceLost || EvictionOff) return;
            long usage, budget, margin = VkContext.RoomMargin;
            if (VkImageResource.DeviceFullBytes > 0) (usage, budget, margin) = (VkImageResource.TextureBytes, VkImageResource.DeviceFullBytes / 20 * 19, 0);
            else if (vk.Properties.DeviceType == VkPhysicalDeviceType.IntegratedGpu) return;
            else (usage, budget) = vk.TextureHeapUse();
            long over = VkEvictionPlan.OverBudget(usage, budget, PressureEvictAtMost, margin);
            if (over > 0) Evict(over, IdleFrames, null, $"video memory over budget or near it ({usage / 1_000_000} MB used of {budget / 1_000_000} MB)");
        }

        /// A texture image (VkImageResource.Create's arguments), made after evicting idle
        /// textures when the first try runs out of device memory. `keep` is never evicted (the
        /// texture the image is for).
        VkImageResource CreateImage(VkTexture keep, VkFormat format, VkImageViewType type, int width, int height, int depth, int levels, int layers,
            VkImageUsageFlags usage, int samples = 1, VkComponentMapping? swizzle = null, string name = null, string kind = "other images")
        {
            try
            {
                return VkImageResource.Create(vk, format, type, width, height, depth, levels, layers, usage, samples, swizzle, name, kind);
            }
            catch (Exception e) when (VkFault.IsOutOfMemory(e) && !deviceLost && !EvictionOff)
            {
                long estimate = VkTexelLayout.SliceBytes(width, height, 16, 1) * Math.Max(1, depth) * Math.Max(1, layers) * Math.Max(1, samples) * (levels > 1 ? 2 : 1);
                if (Evict(Math.Max(OomEvictAtLeast, 2 * estimate), OomIdleFrames, keep, $"vmaCreateImage {width}x{height} {format} ran out of device memory") == 0) throw;
                return VkImageResource.Create(vk, format, type, width, height, depth, levels, layers, usage, samples, swizzle, name, kind);
            }
        }

        long relievedAt = -1;

        /// A descriptor pool is needed, no spare is left and video memory has no room
        /// (PoolReserve.Relieve, VkPrograms.Relieve): textures idle for OomIdleFrames evicted to
        /// make some, at most once a frame.
        void RelieveForPools()
        {
            if (EvictionOff || relievedAt == frameAges.Presented) return;
            relievedAt = frameAges.Presented;
            Evict(OomEvictAtLeast, OomIdleFrames, null, "a descriptor pool needed with no room in video memory");
        }

        /// Copies the least recently used idle textures (at least `needed` bytes of their images,
        /// if there are so many) to CPU memory and destroys their images; the bytes freed.
        /// Their copies run in a command buffer of their own, submitted ahead of the batch being
        /// recorded (which does not use them: they are idle), and the queue is waited for, so
        /// no submitted work names the images when they go.
        long Evict(long needed, int idleFrames, VkTexture keep, string why)
        {
            if (deviceLost || needed <= 0) return 0;
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            var victims = VkEvictionPlan.Choose(liveTextures, Stamp, vt => vt.Image.Bytes, vt => vt != keep && Evictable(vt) && !InDraw(vt), frameAges.Threshold(idleFrames), needed);
            if (victims.Count == 0) return 0;
            long freed = 0, texels = 0, chunk = ReadbackChunk;
            int count = 0;
            try
            {
                for (int i = 0; i < victims.Count;)
                {
                    long total = 0;
                    int first = i;
                    var copies = new List<(VkTexture Texture, VkEvictedTexels Copy, long At)>();
                    try
                    {
                        while (i < victims.Count && (total == 0 || total < chunk))
                        {
                            var vt = victims[i++];
                            var image = vt.Image;
                            var copy = VkEvictedTexels.Make(image.ViewType, image.Width, image.Height, image.Depth, image.Levels, image.Layers, vt.Texel.BlockBytes, vt.Texel.BlockSize);
                            copies.Add((vt, copy, total));
                            total += copy.Size;
                        }
                        ReadBack(copies, total);
                    }
                    catch (Exception e) when (VkFault.IsOutOfMemory(e) && copies.Count > 1)
                    {
                        // No host memory for the readback buffer (#196: 64 MB refused while
                        // device memory was out): the same textures in smaller pieces.
                        foreach (var c in copies) c.Copy.Free();
                        i = first;
                        chunk = Math.Min(chunk, total) / 4;
                        continue;
                    }
                    catch
                    {
                        foreach (var c in copies) c.Copy.Free();
                        throw;
                    }
                    foreach (var (vt, copy, _) in copies)
                    {
                        freed += vt.Image.Bytes;
                        texels += copy.Size;
                        vt.Image.Destroy(vk);
                        vt.Image = null;
                        vt.Evicted = copy;
                        // The copy holds the same texels: the restore's storage is new, so the
                        // next upload into it is whole and keeps its rows again.
                        vt.UploadedRows = null;
                        count++;
                    }
                }
            }
            catch (Exception e) when (!IsDeviceLost(e))
            {
                if (failuresLogged.Add("eviction: " + e.Message)) EngineLog.Engine($"vulkan: evicting textures failed: {e.GetType().Name}: {e.Message}");
            }
            if (count == 0) return 0;
            evictions++;
            evictedTextures += count;
            evictedBytes += freed;
            int n = ++evictionLines;
            if (n <= 8 || (n & (n - 1)) == 0)
                EngineLog.Engine($"vulkan: {why}: evicted {count} textures unused for {idleFrames}+ frames ({freed / 1_000_000.0:F1} MB of video memory, {texels / 1_000_000.0:F1} MB of texels "
                                 + $"to CPU memory) in {(System.Diagnostics.Stopwatch.GetTimestamp() - t) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F1} ms; "
                                 + $"{VkEvictedTexels.Live} evicted in all ({VkEvictedTexels.LiveBytes / 1_000_000} MB); {HeapUsage()} ({n} {(n == 1 ? "eviction" : "evictions")} so far)");
            return freed;
        }

        /// The images' levels into one host buffer (each at its At), then into their copies.
        void ReadBack(List<(VkTexture Texture, VkEvictedTexels Copy, long At)> copies, long total)
        {
            var buffer = VkBufferAlloc.Create(vk, Math.Max(16, total), VkBufferUsageFlags.TransferDstBit, hostWrite: false, readback: true, kind: "eviction readback");
            try
            {
                var cb = BeginEviction();
                // Levels: at most 15 (16384 texels).
                var regions = stackalloc VkBufferImageCopy[32];
                foreach (var (vt, copy, at) in copies)
                {
                    var image = vt.Image;
                    image.ForTransferRead(cb);
                    for (int m = 0; m < copy.Levels; m++)
                    {
                        var (w, h, d) = copy.Extent(m);
                        regions[m] = new VkBufferImageCopy
                        {
                            BufferOffset = (Brutal.ByteSize64)(at + copy.Offsets[m]),
                            ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = m, LayerCount = copy.Layers },
                            ImageExtent = new VkExtent3D(w, h, d),
                        };
                    }
                    vk.Device.PInvoke.vkCmdCopyImageToBuffer.Invoke(cb.Handle, image.Image, VkImageLayout.TransferSrcOptimal, buffer.Buffer, copy.Levels, regions);
                }
                VkCheck.Ok(vk.Device.PInvoke.vkEndCommandBuffer.Invoke(cb.Handle), "vkEndCommandBuffer (eviction)");
                var info = new VkCommandBufferSubmitInfo { CommandBuffer = cb.Handle };
                var submit = new VkSubmitInfo2 { CommandBufferInfoCount = 1, CommandBufferInfos = &info };
                vk.Queue.Submit2(new Span<VkSubmitInfo2>(&submit, 1), default);
                vk.Queue.WaitIdle();
                buffer.Invalidate(vk);
                foreach (var (_, copy, at) in copies) Buffer.MemoryCopy(buffer.Mapped + at, copy.Data, copy.Size, copy.Size);
            }
            finally
            {
                buffer.Destroy(vk);
            }
        }

        CommandBuffer BeginEviction()
        {
            if (!evictionCbMade)
            {
                evictionPool = vk.Device.CreateCommandPool(new VkCommandPoolCreateInfo { QueueFamilyIndex = vk.QueueFamily, Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit }, null);
                evictionCb = Brutal.VulkanApi.Abstractions.DeviceExtensions.AllocateCommandBuffer(vk.Device,
                    new VkCommandBufferAllocateInfo { CommandPool = evictionPool, Level = VkCommandBufferLevel.Primary });
                evictionCbMade = true;
            }
            else VkCheck.Ok(vk.Device.PInvoke.vkResetCommandBuffer.Invoke(evictionCb.Handle, 0), "vkResetCommandBuffer (eviction)");
            var begin = new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit };
            VkCheck.Ok(vk.Device.PInvoke.vkBeginCommandBuffer.Invoke(evictionCb.Handle, &begin), "vkBeginCommandBuffer (eviction)");
            return evictionCb;
        }

        /// A draw samples an evicted texture (frame path, PrepareTextures): its image made again
        /// and its texels copied back ahead of the batch's rendering. False when the image could
        /// not be made (tried again after RestoreRetryFrames).
        bool Restore(VkTexture vt)
        {
            if (deviceLost || frameAges.Presented < vt.RestoreAfter) return false;
            var e = vt.Evicted;
            VkImageResource image;
            try
            {
                image = CreateImage(vt, vt.Texel.Format, e.ViewType, e.Width, e.Height, e.Depth, e.Levels, e.Layers, VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferDstBit,
                    swizzle: vt.Texel.Swizzle, kind: TextureKind(vt.StorageFormat, vt.Texel, e.ViewType));
            }
            catch (Exception ex) when (VkFault.IsOutOfMemory(ex))
            {
                vt.RestoreAfter = (int)frameAges.Presented + RestoreRetryFrames;
                NoteNoRoom(ex);
                return false;
            }
            BoundStaging(e.Size);
            var cb = ForUpdate(vt);
            var (buffer, offset, p) = frames.Staging(e.Size, 16);
            Buffer.MemoryCopy(e.Data, (void*)p, e.Size, e.Size);
            image.ForTransferWrite(cb);
            var regions = stackalloc VkBufferImageCopy[e.Levels];
            for (int m = 0; m < e.Levels; m++)
            {
                var (w, h, d) = e.Extent(m);
                regions[m] = new VkBufferImageCopy
                {
                    BufferOffset = (Brutal.ByteSize64)(offset + e.Offsets[m]),
                    ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = m, LayerCount = e.Layers },
                    ImageExtent = new VkExtent3D(w, h, d),
                };
            }
            vk.Device.PInvoke.vkCmdCopyBufferToImage.Invoke(cb.Handle, buffer, image.Image, VkImageLayout.TransferDstOptimal, e.Levels, regions);
            image.ForSampling(cb);
            textureUploadBytes += e.Size;
            vt.Image = image;
            vt.UploadedBatch = vt.MadeBatch = frames.Batch;
            vt.LastUsedBatch = -1;
            e.Free();
            vt.Evicted = null;
            restoredTextures++;
            return true;
        }

        /// The last resort for a new texture whose image could not be made even after eviction:
        /// its texels kept in CPU memory, as an evicted texture's, to be made on a later draw.
        void KeepTexels(VkTexture vt, TexelUpload u, VkTextureFormat f, VkImageViewType type, int levels, int layers, int depth)
        {
            vt.Evicted?.Free();
            vt.Evicted = null;
            var e = VkEvictedTexels.Make(type, u.Width, u.Height, depth, levels, layers, f.BlockBytes, f.BlockSize);
            try
            {
                byte* memory = u.Memory.Pointer;
                for (int m = 0; m < levels; m++)
                {
                    int w = Math.Max(1, u.Width >> m), h = Math.Max(1, u.Height >> m);
                    long slice = VkTexelLayout.SliceBytes(w, h, f.BlockBytes, f.BlockSize);
                    if (type == VkImageViewType._2DArray)
                    {
                        long mipSize = TextureFormats.MipSize(u.Format, w, h);
                        for (int s = 0; s < layers; s++) Put(e, m, s * slice, slice, memory + s * u.SliceBytes + u.MipOffset(m), mipSize, u.Format, f, w, h);
                    }
                    else if (type == VkImageViewType._3D)
                    {
                        int d = Math.Max(1, depth >> m);
                        long source = TextureFormats.MipSize(u.Format, w, h);
                        for (int z = 0; z < d; z++) Put(e, m, z * slice, slice, memory + u.MipOffset(m) + z * source, source, u.Format, f, w, h);
                    }
                    else Put(e, m, 0, slice, memory + u.MipOffset(m), u.MipSize(m), u.Format, f, w, h);
                }
            }
            catch
            {
                e.Free();
                throw;
            }
            vt.Evicted = e;
            vt.Texel = f;
            vt.StorageFormat = u.Format;
            vt.UploadedRows = null;
            vt.MadeBatch = frames.Batch;
            vt.RestoreAfter = (int)frameAges.Presented + RestoreRetryFrames;
            keptAfterFailure++;
        }

        void Put(VkEvictedTexels e, int level, long at, long length, byte* texels, long sourceLength, UnityEngine.TextureFormat format, VkTextureFormat f, int w, int h)
        {
            var data = VkFormats.Convert(f.Conversion, format, texels, sourceLength, w, h, ref conversionScratch);
            data[..(int)Math.Min(length, data.Length)].CopyTo(new Span<byte>(e.Data + e.Offsets[level] + at, (int)length));
        }

        /// No room for an image even after eviction: logged once, and noted as running out of
        /// video memory (the start-up guard's choice for the next start, as NoteFailure's).
        void NoteNoRoom(Exception e)
        {
            if (noRoomLogged) return;
            noRoomLogged = true;
            EngineLog.Engine($"vulkan: no room for a texture even after eviction: {e.Message}; its texels wait in CPU memory and draws that sample it are skipped until it fits");
            NoteOutOfMemory(e);
        }

        /// Frame counters (--frame-stats): evictions and what came of them since the last take.
        string TakeEvictionCounters(int n)
        {
            if (evictions == 0 && restoredTextures == 0 && skippedDraws == 0 && keptAfterFailure == 0) return "";
            var text = $"; evictions {evictions} ({evictedTextures} textures, {evictedBytes >> 20} MiB), restored {restoredTextures}, kept after a failure {keptAfterFailure}, "
                       + $"draws skipped {skippedDraws / (double)n:F1}";
            evictions = evictedTextures = evictedBytes = restoredTextures = skippedDraws = keptAfterFailure = 0;
            return text;
        }

        /// The textures' video memory against their texels, and their CPU copies (MemoryCounters).
        string TextureMemory()
        {
            long allocated = 0, texelBytes = 0, kept = 0;
            int resident = 0;
            foreach (var vt in liveTextures)
            {
                if (vt.UploadedRows != null) kept += 8L * vt.UploadedRows.Length;
                var image = vt.Image;
                if (image == null || vt.RenderTarget || vt.Texel.BlockBytes == 0) continue;
                resident++;
                allocated += image.Bytes;
                VkTexelLayout.Offsets(image.Width, image.Height, image.Depth, image.Levels, image.Layers, vt.Texel.BlockBytes, vt.Texel.BlockSize, image.ViewType == VkImageViewType._3D, out long size);
                texelBytes += size;
            }
            return $"uploaded textures {resident}: {allocated >> 20} MiB allocated for {texelBytes >> 20} MiB of texels; evicted {VkEvictedTexels.Live} ({VkEvictedTexels.LiveBytes >> 20} MiB in CPU memory); "
                   + $"row hashes kept for partial uploads {kept >> 10} KiB";
        }

        void DestroyEviction()
        {
            if (evictionCbMade) vk.Device.DestroyCommandPool(evictionPool, null);
            evictionCbMade = false;
        }
    }
}
