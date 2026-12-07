using System;
using Brutal.VulkanApi;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;

namespace OniMoono.Desktop.Vulkan
{
    /// PROTOTYPE, Linux (docs/research/sandbox-overlay.md): the presenter's picture goes to the
    /// sandbox's launcher, which presents it in its own window (Gl.RemotePresent), instead of to a
    /// VkSwapchainKHR of the game's.
    ///
    /// The launcher makes the image's memory and two binary semaphores on a Vulkan device of its
    /// own on the same GPU (matched by device and driver UUID), exports them as opaque file
    /// descriptors, and sends them over its socket. This side makes an image with the same
    /// parameters, imports the memory (a dedicated allocation of the size and type the launcher
    /// used, as opaque descriptors require) and the semaphores. Each picture's submission waits
    /// for `free` (the launcher has copied the last picture out), takes the image from queue
    /// family EXTERNAL, fills it, gives it back in GENERAL layout, and signals `ready`; the
    /// launcher's submission waits for `ready` and signals `free`. The launcher signals `free`
    /// once when it makes them, so every signal has exactly one wait.
    internal sealed unsafe class VkRemoteTarget : IDisposable
    {
        public const VkFormat Format = VkFormat.R8G8B8A8UNorm;

        /// Usage both sides make the image with (they must match).
        public const VkImageUsageFlags Usage = VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.ColorAttachmentBit;

        readonly VkContext vk;
        VkImage image;
        VkDeviceMemory memory;
        VkImageView view;
        VkSemaphore ready, free;
        int capacityWidth, capacityHeight, width, height;
        long lastWait;
        string failure;

        public VkImage Image => image;
        public VkImageView View => view;
        public VkSemaphore Ready => ready;
        public VkSemaphore Free => free;
        public int Width => width;
        public int Height => height;
        public long LastWait => lastWait;
        public string Failure => failure;

        VkRemoteTarget(VkContext vk) => this.vk = vk;

        public static VkRemoteTarget Create(VkContext vk, int width, int height, out string reason)
        {
            var target = new VkRemoteTarget(vk);
            reason = null;
            if (!vk.ExternalFd) reason = "the device has no VK_KHR_external_memory_fd";
            else
            {
                try
                {
                    target.width = Math.Max(1, width);
                    target.height = Math.Max(1, height);
                    if (!target.MakeShared(target.width, target.height)) reason = target.failure;
                }
                catch (VkResultError e)
                {
                    reason = $"{e.Result}: {e.Message}";
                }
            }
            if (reason == null)
            {
                EngineLog.Engine($"present: PROTOTYPE: the launcher presents the game's pictures (image {target.capacityWidth}x{target.capacityHeight} made by the launcher, imported by opaque descriptor, "
                    + (target.ready.IsNull() ? "no semaphores: both sides wait for their GPU work on the CPU)" : "two semaphores)"));
                return target;
            }
            target.Dispose();
            return null;
        }

        bool Fail(string why)
        {
            failure ??= why;
            return false;
        }

        static VkImageCreateInfo ImageInfo(int width, int height, VkExternalMemoryImageCreateInfo* external) => new()
        {
            Next = external,
            ImageType = VkImageType._2D,
            Format = Format,
            Extent = new VkExtent3D(width, height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = VkSampleCountFlags._1Bit,
            Tiling = VkImageTiling.Optimal,
            Usage = Usage,
            SharingMode = VkSharingMode.Exclusive,
            InitialLayout = VkImageLayout.Undefined,
        };

        /// The launcher's image and semaphores, at least `w` x `h`; the caller has made sure no
        /// submitted work still uses the old ones.
        bool MakeShared(int w, int h)
        {
            Release();
            capacityWidth = capacityWidth == 0 ? w : Gl.Dxgi.Capacity(capacityWidth, w);
            capacityHeight = capacityHeight == 0 ? h : Gl.Dxgi.Capacity(capacityHeight, h);
            if (!RemotePresent.Presenter.TextureFd(vk.DeviceUuid, vk.DriverUuid, capacityWidth, capacityHeight, vk.ExternalSemaphoreFd, out var t, out string reason))
                return Fail($"the launcher's image: {reason}");
            try
            {
                var device = vk.Device.Handle;
                var external = new VkExternalMemoryImageCreateInfo { HandleTypes = VkExternalMemoryHandleTypeFlags.OpaqueFdBit };
                var info = ImageInfo(capacityWidth, capacityHeight, &external);
                VkImage img;
                var r = vk.Device.PInvoke.vkCreateImage.Invoke(device, &info, null, &img);
                if (r != VkResult.Success) return Fail($"vkCreateImage (shared) failed ({r})");
                image = img;
                var requirements = new VkMemoryRequirements2();
                var requirementsInfo = new VkImageMemoryRequirementsInfo2 { Image = image };
                vk.Device.PInvoke.vkGetImageMemoryRequirements2.Invoke(device, &requirementsInfo, &requirements);
                var memoryProperties = vk.Physical.GetMemoryProperties();
                if (t.MemoryType < 0 || t.MemoryType >= memoryProperties.MemoryTypeCount || ((uint)requirements.MemoryRequirements.MemoryTypeBits & (1u << t.MemoryType)) == 0)
                    return Fail($"the launcher's memory type {t.MemoryType} is not one the image takes ({(uint)requirements.MemoryRequirements.MemoryTypeBits:X})");
                if (t.Size < (ulong)(long)requirements.MemoryRequirements.Size)
                    return Fail($"the launcher's memory ({t.Size} bytes) is smaller than the image needs ({requirements.MemoryRequirements.Size})");
                var dedicated = new VkMemoryDedicatedAllocateInfo { Image = image };
                // Imported, the descriptor belongs to the driver (it is not closed here).
                var import = new VkImportMemoryFdInfoKHR { Next = &dedicated, HandleType = VkExternalMemoryHandleTypeFlags.OpaqueFdBit, Fd = t.MemoryFd };
                var allocate = new VkMemoryAllocateInfo { Next = &import, AllocationSize = (Brutal.ByteSize64)(long)t.Size, MemoryTypeIndex = t.MemoryType };
                VkDeviceMemory mem;
                r = vk.Device.PInvoke.vkAllocateMemory.Invoke(device, &allocate, null, &mem);
                if (r != VkResult.Success) return Fail($"vkAllocateMemory (import of the launcher's memory) failed ({r})");
                t.MemoryFd = -1;
                memory = mem;
                r = vk.Device.PInvoke.vkBindImageMemory.Invoke(device, image, memory, default);
                if (r != VkResult.Success) return Fail($"vkBindImageMemory (shared) failed ({r})");
                view = vk.Device.CreateImageView(new VkImageViewCreateInfo
                {
                    Image = image, ViewType = VkImageViewType._2D, Format = Format,
                    SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 },
                }, null);
                if (t.ReadyFd >= 0 && t.FreeFd >= 0 && (!ImportSemaphore(ref t.ReadyFd, out ready) || !ImportSemaphore(ref t.FreeFd, out free))) return false;
                return true;
            }
            finally
            {
                Close(t.MemoryFd);
                Close(t.ReadyFd);
                Close(t.FreeFd);
            }
        }

        bool ImportSemaphore(ref int fd, out VkSemaphore semaphore)
        {
            semaphore = vk.Device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
            var import = new VkImportSemaphoreFdInfoKHR { Semaphore = semaphore, HandleType = VkExternalSemaphoreHandleTypeFlags.OpaqueFdBit, Fd = fd };
            var r = vk.Device.PInvoke.vkImportSemaphoreFdKHR.Invoke(vk.Device.Handle, &import);
            if (r != VkResult.Success) return Fail($"vkImportSemaphoreFdKHR failed ({r})");
            fd = -1;
            return true;
        }

        [D3d11.NotNative("a Linux library (libc), not in the Windows SDK")]
        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "close")] static extern int CloseFd(int fd);

        static void Close(int fd)
        {
            if (fd >= 0) CloseFd(fd);
        }

        /// The picture `w` x `h`; the image made anew when it outgrew it (`idle` first).
        public bool Prepare(int w, int h, Action idle)
        {
            if (failure != null) return false;
            width = Math.Max(1, w);
            height = Math.Max(1, h);
            if (width > capacityWidth || height > capacityHeight)
            {
                idle();
                if (!MakeShared(width, height)) return false;
            }
            return true;
        }

        /// After the submission that filled the image: the launcher presents it.
        public bool Show(int interval)
        {
            if (failure != null) return false;
            if (!RemotePresent.Presenter.Show(width, height, interval, out long period, out lastWait, out string why)) return Fail($"the launcher's present: {why}");
            if (interval == 0 || period == 0) FramePacing.UnpacedPresent();
            else FramePacing.PacedPresent(period);
            return true;
        }

        void Release()
        {
            if (!view.IsNull()) vk.Device.DestroyImageView(view, null);
            if (!image.IsNull()) vk.Device.DestroyImage(image, null);
            if (!memory.IsNull()) vk.Device.FreeMemory(memory, null);
            if (!ready.IsNull()) vk.Device.DestroySemaphore(ready, null);
            if (!free.IsNull()) vk.Device.DestroySemaphore(free, null);
            view = default;
            image = default;
            memory = default;
            ready = free = default;
        }

        /// The caller has waited for the queue to be idle.
        public void Dispose() => Release();
    }
}
