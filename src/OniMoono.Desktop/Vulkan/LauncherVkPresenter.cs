using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace OniMoono.Desktop.Vulkan
{
    /// PROTOTYPE, Linux, the launcher's side of VkRemoteTarget (docs/research/sandbox-overlay.md):
    /// a Vulkan device of the launcher's on the game's GPU (matched by device and driver UUID),
    /// a swapchain on the launcher's window, and the image and two semaphores it shares with the
    /// game as opaque descriptors. Each picture: wait for `ready` (the game filled the image) and
    /// an acquired swapchain image, blit, signal `free` and present. Steam's overlay hooks this
    /// device's present (its Vulkan layer) and the window's input (gameoverlayrenderer.so).
    ///
    /// Threads: made and used on the thread that serves the game's presenter.
    internal sealed unsafe class LauncherVkPresenter : IDisposable
    {
        const int Slots = 2;

        Instance instance;
        PhysicalDevice physical;
        Device device;
        Queue queue;
        int family;
        VkSurfaceKHR surface;
        VkSwapchainKHR swapchain;
        VkImage[] images = [];
        VkSemaphore[] renderDone = [];
        VkExtent2D extent;
        VkFormat swapFormat;
        int swapInterval = -1;
        VkCommandPool pool;
        readonly CommandBuffer[] commands = new CommandBuffer[Slots];
        readonly VkFence[] fences = new VkFence[Slots];
        readonly VkSemaphore[] acquired = new VkSemaphore[Slots];
        readonly bool[] submitted = new bool[Slots];
        int slot;
        // The shared image and semaphores.
        VkImage image;
        VkDeviceMemory memory;
        VkSemaphore ready, free;
        int imageWidth, imageHeight;
        readonly Func<(int Width, int Height)> windowSize;
        public string Description { get; private set; } = "";

        LauncherVkPresenter(Func<(int, int)> windowSize) => this.windowSize = windowSize;

        /// Linux, before the launcher starts the game: null when the game will draw with Vulkan on
        /// a GPU that can share its pictures with the launcher (VK_KHR_external_memory_fd), else
        /// why not. The game then keeps its display and presents itself. `softwareAllowed`: a
        /// software device counts (`--renderer vulkan`; as auto the game refuses lavapipe and
        /// would draw with OpenGL).
        public static string Probe(bool softwareAllowed)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
                return "no display for the launcher's window";
            Instance probe = null;
            try
            {
                fixed (byte* appName = "Oxygen Not Included\0"u8)
                fixed (byte* engineName = "Moono launcher\0"u8)
                {
                    var app = new VkApplicationInfo { ApplicationName = appName, EngineName = engineName, ApiVersion = VkContext.RequiredApi };
                    probe = Brutal.VulkanApi.Vulkan.CreateInstance(new Instance.CreateInfo { AppInfo = app, EnabledExtensions = new HashSet<string>(), EnabledLayers = new HashSet<string>() });
                }
                bool software = false;
                foreach (var pd in probe.PhysicalDevices)
                {
                    if (pd.VkHandle == 0 || !pd.SupportsExtension("VK_KHR_external_memory_fd"u8)) continue;
                    if (pd.GetProperties().DeviceType == VkPhysicalDeviceType.Cpu && !softwareAllowed) { software = true; continue; }
                    return null;
                }
                return software ? "the only Vulkan device is a software one, which the game takes only with --renderer vulkan; it would draw with OpenGL"
                    : "no Vulkan device shares memory by descriptor (VK_KHR_external_memory_fd); the game would draw with OpenGL";
            }
            catch (Exception e) when (e is VkResultError or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
            {
                return $"no Vulkan ({e.Message}); the game would draw with OpenGL";
            }
            finally
            {
                probe?.Dispose();
            }
        }

        /// The device on the GPU with these UUIDs and a swapchain's surface on `window` (made with
        /// no client API); null, with the reason, when any step fails.
        public static LauncherVkPresenter Create(GlfwWindow window, Func<(int, int)> windowSize, byte[] deviceUuid, byte[] driverUuid, out string reason)
        {
            var p = new LauncherVkPresenter(windowSize);
            try
            {
                reason = p.Start(window, deviceUuid, driverUuid);
            }
            catch (Exception e) when (e is VkResultError or InvalidOperationException or DllNotFoundException)
            {
                reason = $"{e.GetType().Name}: {e.Message}";
            }
            if (reason == null) return p;
            p.Dispose();
            return null;
        }

        string Start(GlfwWindow window, byte[] deviceUuid, byte[] driverUuid)
        {
            var extensions = new HashSet<string>();
            byte** required = Glfw.GetRequiredInstanceExtensions(out uint count);
            if (required == null) return "GLFW names no surface extensions";
            for (int i = 0; i < count; i++) extensions.Add(Marshal.PtrToStringUTF8((nint)required[i]));
            fixed (byte* appName = "Oxygen Not Included\0"u8)
            fixed (byte* engineName = "Moono launcher\0"u8)
            {
                var app = new VkApplicationInfo { ApplicationName = appName, EngineName = engineName, ApiVersion = VkContext.RequiredApi };
                instance = Brutal.VulkanApi.Vulkan.CreateInstance(new Instance.CreateInfo { AppInfo = app, EnabledExtensions = extensions, EnabledLayers = new HashSet<string>() });
            }
            foreach (var pd in instance.PhysicalDevices)
            {
                if (pd.VkHandle == 0) continue;
                var ids = new VkPhysicalDeviceIdProperties();
                var props = new VkPhysicalDeviceProperties2 { Next = &ids };
                pd.GetProperties2(ref props);
                if (new ReadOnlySpan<byte>(ids.DeviceUUID, 16).SequenceEqual(deviceUuid) && new ReadOnlySpan<byte>(ids.DriverUUID, 16).SequenceEqual(driverUuid))
                {
                    physical = pd;
                    var name = props.Properties.DeviceName;
                    Description = Marshal.PtrToStringUTF8((nint)name) ?? "?";
                    break;
                }
            }
            if (physical == null) return "no GPU here has the game's device and driver UUIDs";
            if (!physical.SupportsExtension("VK_KHR_external_memory_fd"u8)) return "the GPU has no VK_KHR_external_memory_fd";
            semaphoreFd = physical.SupportsExtension("VK_KHR_external_semaphore_fd"u8);
            if (Glfw.CreateWindowSurface(instance.Handle.VkHandle, window, out ulong rawSurface) != 0) return "no Vulkan surface for the launcher's window";
            surface = new VkSurfaceKHR((nint)rawSurface);
            family = physical.GetFirstQueueFamilyWithFlag(VkQueueFlags.GraphicsBit);
            if (family < 0 || !physical.GetSurfaceSupportKHR(family, surface)) return "the GPU's graphics queue cannot present to the launcher's window";
            float priority = 1f;
            var queueInfo = new VkDeviceQueueCreateInfo { QueueFamilyIndex = family, QueueCount = 1, QueuePriorities = &priority };
            var enable13 = new VkPhysicalDeviceVulkan13Features { Synchronization2 = true };
            var enable = new VkPhysicalDeviceFeatures2 { Next = &enable13 };
            device = physical.CreateDevice(new Device.CreateInfo
            {
                Extensions = semaphoreFd
                    ? new HashSet<string> { VK.KHR_SWAPCHAIN_EXTENSION_NAME, "VK_KHR_external_memory_fd", "VK_KHR_external_semaphore_fd" }
                    : new HashSet<string> { VK.KHR_SWAPCHAIN_EXTENSION_NAME, "VK_KHR_external_memory_fd" },
                QueueCreateInfos = new ReadOnlySpan<VkDeviceQueueCreateInfo>(&queueInfo, 1),
                Next = new Brutal.Pointers.Ptr(&enable),
            });
            queue = device.GetQueue(family, 0);
            pool = device.CreateCommandPool(new VkCommandPoolCreateInfo { QueueFamilyIndex = family, Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit }, null);
            for (int i = 0; i < Slots; i++)
            {
                commands[i] = DeviceExtensions.AllocateCommandBuffer(device, new VkCommandBufferAllocateInfo { CommandPool = pool, Level = VkCommandBufferLevel.Primary });
                fences[i] = device.CreateFence(new VkFenceCreateInfo(), null);
                acquired[i] = device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
            }
            return null;
        }

        /// The shared image `width` x `height` and its semaphores, made anew, as descriptors for the
        /// game (which takes them over); `free` signaled once. Null on success, else the reason.
        bool semaphoreFd;

        public string MakeShared(int width, int height, bool semaphores, out Gl.RemoteFdTexture texture)
        {
            texture = new Gl.RemoteFdTexture { MemoryFd = -1, ReadyFd = -1, FreeFd = -1, MemoryType = -1 };
            queue.WaitIdle();
            ReleaseShared();
            var external = new VkExternalMemoryImageCreateInfo { HandleTypes = VkExternalMemoryHandleTypeFlags.OpaqueFdBit };
            var info = new VkImageCreateInfo
            {
                Next = &external, ImageType = VkImageType._2D, Format = VkRemoteTarget.Format, Extent = new VkExtent3D(width, height, 1),
                MipLevels = 1, ArrayLayers = 1, Samples = VkSampleCountFlags._1Bit, Tiling = VkImageTiling.Optimal, Usage = VkRemoteTarget.Usage,
                SharingMode = VkSharingMode.Exclusive, InitialLayout = VkImageLayout.Undefined,
            };
            VkImage img;
            var r = device.PInvoke.vkCreateImage.Invoke(device.Handle, &info, null, &img);
            if (r != VkResult.Success) return $"vkCreateImage failed ({r})";
            image = img;
            imageWidth = width;
            imageHeight = height;
            var requirements = new VkMemoryRequirements2();
            var requirementsInfo = new VkImageMemoryRequirementsInfo2 { Image = image };
            device.PInvoke.vkGetImageMemoryRequirements2.Invoke(device.Handle, &requirementsInfo, &requirements);
            var mp = physical.GetMemoryProperties();
            int type = -1;
            uint bits = (uint)requirements.MemoryRequirements.MemoryTypeBits;
            for (int i = 0; i < mp.MemoryTypeCount && type < 0; i++)
                if ((bits & (1u << i)) != 0 && (mp.MemoryTypes[i].PropertyFlags & VkMemoryPropertyFlags.DeviceLocalBit) != 0) type = i;
            for (int i = 0; i < mp.MemoryTypeCount && type < 0; i++)
                if ((bits & (1u << i)) != 0) type = i;
            if (type < 0) return "no memory type for the image";
            var dedicated = new VkMemoryDedicatedAllocateInfo { Image = image };
            var export = new VkExportMemoryAllocateInfo { Next = &dedicated, HandleTypes = VkExternalMemoryHandleTypeFlags.OpaqueFdBit };
            var allocate = new VkMemoryAllocateInfo { Next = &export, AllocationSize = requirements.MemoryRequirements.Size, MemoryTypeIndex = type };
            VkDeviceMemory mem;
            r = device.PInvoke.vkAllocateMemory.Invoke(device.Handle, &allocate, null, &mem);
            if (r != VkResult.Success) return $"vkAllocateMemory (exportable) failed ({r})";
            memory = mem;
            r = device.PInvoke.vkBindImageMemory.Invoke(device.Handle, image, memory, default);
            if (r != VkResult.Success) return $"vkBindImageMemory failed ({r})";
            var getFd = new VkMemoryGetFdInfoKHR { Memory = memory, HandleType = VkExternalMemoryHandleTypeFlags.OpaqueFdBit };
            int fd;
            r = device.PInvoke.vkGetMemoryFdKHR.Invoke(device.Handle, &getFd, &fd);
            if (r != VkResult.Success) return $"vkGetMemoryFdKHR failed ({r})";
            texture.MemoryFd = fd;
            texture.Size = (ulong)(long)requirements.MemoryRequirements.Size;
            texture.MemoryType = type;
            if (!semaphores || !semaphoreFd) return null;
            string why = ExportSemaphore(out ready, out texture.ReadyFd) ?? ExportSemaphore(out free, out texture.FreeFd);
            if (why != null) return why;
            // `free` signaled once: the game's first picture waits for it.
            var signal = new VkSemaphoreSubmitInfo { Semaphore = free, StageMask = VkPipelineStageFlags2.AllCommandsBit };
            var submit = new VkSubmitInfo2 { SignalSemaphoreInfoCount = 1, SignalSemaphoreInfos = &signal };
            queue.Submit2(new Span<VkSubmitInfo2>(&submit, 1), default);
            return null;
        }

        string ExportSemaphore(out VkSemaphore semaphore, out int fd)
        {
            fd = -1;
            var export = new VkExportSemaphoreCreateInfo { HandleTypes = VkExternalSemaphoreHandleTypeFlags.OpaqueFdBit };
            var info = new VkSemaphoreCreateInfo { Next = &export };
            semaphore = device.CreateSemaphore(info, null);
            var get = new VkSemaphoreGetFdInfoKHR { Semaphore = semaphore, HandleType = VkExternalSemaphoreHandleTypeFlags.OpaqueFdBit };
            int f;
            var r = device.PInvoke.vkGetSemaphoreFdKHR.Invoke(device.Handle, &get, &f);
            if (r != VkResult.Success) return $"vkGetSemaphoreFdKHR failed ({r})";
            fd = f;
            return null;
        }

        /// The game's picture, `width` x `height` of the image's top left, presented at `interval`.
        /// Null on success, else the reason.
        public string Show(int width, int height, int interval)
        {
            if (image.IsNull()) return "no image";
            var (ww, wh) = windowSize();
            if (swapchain.IsNull() || interval != swapInterval || ww != extent.Width || wh != extent.Height) Recreate(ww, wh, interval);
            int s = slot;
            slot = (slot + 1) % Slots;
            var fence = fences[s];
            if (submitted[s])
            {
                device.PInvoke.vkWaitForFences.Invoke(device.Handle, 1, &fence, true, -1);
                device.PInvoke.vkResetFences.Invoke(device.Handle, 1, &fence);
                submitted[s] = false;
            }
            int index = -1;
            if (!swapchain.IsNull())
            {
                var r = device.PInvoke.vkAcquireNextImageKHR.Invoke(device.Handle, swapchain, -1, acquired[s], default, &index);
                if (r == VkResult.ErrorOutOfDateKHR) { swapchain = Retire(swapchain); index = -1; }
                else if (r != VkResult.Success && r != VkResult.SuboptimalKHR) return $"vkAcquireNextImageKHR failed ({r})";
            }
            var cb = commands[s];
            device.PInvoke.vkResetCommandBuffer.Invoke(cb.Handle, 0);
            var begin = new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit };
            device.PInvoke.vkBeginCommandBuffer.Invoke(cb.Handle, &begin);
            // The game's image, taken from it (EXTERNAL) as it left it (GENERAL), given back after.
            Barrier(cb, image, VkImageLayout.General, VkImageLayout.TransferSrcOptimal, VK.QUEUE_FAMILY_EXTERNAL, family,
                VkPipelineStageFlags2.None, 0, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferReadBit);
            if (index >= 0)
            {
                var target = images[index];
                Barrier(cb, target, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, VK.QUEUE_FAMILY_IGNORED, VK.QUEUE_FAMILY_IGNORED,
                    VkPipelineStageFlags2.AllTransferBit, 0, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit);
                var blit = new VkImageBlit
                {
                    SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
                    DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
                };
                blit.SrcOffsets[0] = new VkOffset3D(0, 0, 0);
                blit.SrcOffsets[1] = new VkOffset3D(Math.Min(width, imageWidth), Math.Min(height, imageHeight), 1);
                blit.DstOffsets[0] = new VkOffset3D(0, 0, 0);
                blit.DstOffsets[1] = new VkOffset3D(extent.Width, extent.Height, 1);
                bool scaled = width != extent.Width || height != extent.Height;
                cb.BlitImage(image, VkImageLayout.TransferSrcOptimal, target, VkImageLayout.TransferDstOptimal, new ReadOnlySpan<VkImageBlit>(&blit, 1), scaled ? VkFilter.Linear : VkFilter.Nearest);
                Barrier(cb, target, VkImageLayout.TransferDstOptimal, VkImageLayout.PresentSrcKHR, VK.QUEUE_FAMILY_IGNORED, VK.QUEUE_FAMILY_IGNORED,
                    VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit, VkPipelineStageFlags2.None, 0);
            }
            Barrier(cb, image, VkImageLayout.TransferSrcOptimal, VkImageLayout.General, family, VK.QUEUE_FAMILY_EXTERNAL,
                VkPipelineStageFlags2.AllTransferBit, 0, VkPipelineStageFlags2.None, 0);
            device.PInvoke.vkEndCommandBuffer.Invoke(cb.Handle);
            // Without shared semaphores the game's picture was complete before its request, and the
            // copy is waited for below before answering.
            bool shared = !ready.IsNull();
            var waits = stackalloc VkSemaphoreSubmitInfo[2];
            var signals = stackalloc VkSemaphoreSubmitInfo[2];
            int waitCount = 0, signalCount = 0;
            if (shared)
            {
                waits[waitCount++] = new VkSemaphoreSubmitInfo { Semaphore = ready, StageMask = VkPipelineStageFlags2.AllTransferBit };
                signals[signalCount++] = new VkSemaphoreSubmitInfo { Semaphore = free, StageMask = VkPipelineStageFlags2.AllCommandsBit };
            }
            if (index >= 0)
            {
                waits[waitCount++] = new VkSemaphoreSubmitInfo { Semaphore = acquired[s], StageMask = VkPipelineStageFlags2.AllTransferBit };
                signals[signalCount++] = new VkSemaphoreSubmitInfo { Semaphore = renderDone[index], StageMask = VkPipelineStageFlags2.AllCommandsBit };
            }
            var buffer = new VkCommandBufferSubmitInfo { CommandBuffer = cb.Handle };
            var submit = new VkSubmitInfo2
            {
                WaitSemaphoreInfoCount = waitCount, WaitSemaphoreInfos = waits,
                CommandBufferInfoCount = 1, CommandBufferInfos = &buffer,
                SignalSemaphoreInfoCount = signalCount, SignalSemaphoreInfos = signals,
            };
            queue.Submit2(new Span<VkSubmitInfo2>(&submit, 1), fence);
            submitted[s] = true;
            if (!shared) device.PInvoke.vkWaitForFences.Invoke(device.Handle, 1, &fence, true, -1);
            if (index < 0) return null;
            var sc = swapchain;
            var done = renderDone[index];
            uint ui = (uint)index;
            var present = new VkPresentInfoKHR { WaitSemaphoreCount = 1, WaitSemaphores = &done, SwapchainCount = 1, Swapchains = &sc, ImageIndices = (int*)&ui };
            try
            {
                var r = queue.PresentKHR(present);
                if (r == VkResult.SuboptimalKHR) swapInterval = -1;
            }
            catch (VkResultError e) when (e.Result == VkResult.ErrorOutOfDateKHR)
            {
                swapInterval = -1;
            }
            // With vsync, the copy done before answering: the game's next picture then waits as
            // for its own swapchain.
            if (interval > 0) device.PInvoke.vkWaitForFences.Invoke(device.Handle, 1, &fence, true, -1);
            return null;
        }

        static void Barrier(CommandBuffer cb, VkImage image, VkImageLayout from, VkImageLayout to, int srcFamily, int dstFamily,
            VkPipelineStageFlags2 srcStage, VkAccessFlags2 srcAccess, VkPipelineStageFlags2 dstStage, VkAccessFlags2 dstAccess)
        {
            var barrier = new VkImageMemoryBarrier2
            {
                SrcStageMask = srcStage, SrcAccessMask = srcAccess, DstStageMask = dstStage, DstAccessMask = dstAccess,
                OldLayout = from, NewLayout = to, SrcQueueFamilyIndex = srcFamily, DstQueueFamilyIndex = dstFamily, Image = image,
                SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 },
            };
            var dependency = new VkDependencyInfo { ImageMemoryBarrierCount = 1, ImageMemoryBarriers = &barrier };
            cb.PipelineBarrier2(dependency);
        }

        /// The async camera's display thread takes the window's surface (its own device presents
        /// to it): this presenter's swapchain goes, and Show makes it again after TakeSurface.
        public (nint Instance, nint Physical, ulong Surface, int Family) GiveSurface()
        {
            swapchain = Retire(swapchain);
            return (instance.Handle.VkHandle, physical.VkHandle, (ulong)surface.VkHandle, family);
        }

        public void TakeSurface() => swapchain = Retire(swapchain);

        VkSwapchainKHR Retire(VkSwapchainKHR old)
        {
            queue.WaitIdle();
            foreach (var d in renderDone) device.DestroySemaphore(d, null);
            renderDone = [];
            images = [];
            if (!old.IsNull()) device.DestroySwapchainKHR(old, null);
            return default;
        }

        void Recreate(int width, int height, int interval)
        {
            var caps = physical.GetSurfaceCapabilitiesKHR(surface);
            var size = caps.CurrentExtent.Width != -1 ? caps.CurrentExtent : new VkExtent2D(Math.Max(1, width), Math.Max(1, height));
            swapchain = Retire(swapchain);
            swapInterval = interval;
            extent = size;
            if (size.Width == 0 || size.Height == 0) return;
            int formatCount = physical.GetSurfaceFormatsKHR_Count(surface);
            var formats = new VkSurfaceFormatKHR[formatCount];
            physical.GetSurfaceFormatsKHR_Write(surface, formats);
            var chosen = formats[0];
            foreach (var f in formats)
                if (f.ColorSpace == VkColorSpaceKHR.SRGBNonlinearKHR && f.Format is VkFormat.B8G8R8A8UNorm or VkFormat.R8G8B8A8UNorm) { chosen = f; break; }
            int modeCount = physical.GetSurfacePresentModesKHR_Count(surface);
            var modes = new VkPresentModeKHR[modeCount];
            physical.GetSurfacePresentModesKHR_Write(surface, modes);
            var mode = interval > 0 ? VkPresentModeKHR.FifoKHR
                : Array.IndexOf(modes, VkPresentModeKHR.ImmediateKHR) >= 0 ? VkPresentModeKHR.ImmediateKHR
                : Array.IndexOf(modes, VkPresentModeKHR.MailboxKHR) >= 0 ? VkPresentModeKHR.MailboxKHR : VkPresentModeKHR.FifoKHR;
            int count = Math.Max(caps.MinImageCount, 3);
            if (caps.MaxImageCount > 0) count = Math.Min(count, caps.MaxImageCount);
            var composite = (caps.SupportedCompositeAlpha & VkCompositeAlphaFlagsKHR.OpaqueBitKHR) != 0 ? VkCompositeAlphaFlagsKHR.OpaqueBitKHR
                : (VkCompositeAlphaFlagsKHR)((int)caps.SupportedCompositeAlpha & -(int)caps.SupportedCompositeAlpha);
            swapchain = device.CreateSwapchainKHR(new VkSwapchainCreateInfoKHR
            {
                Surface = surface, MinImageCount = count, ImageFormat = chosen.Format, ImageColorSpace = chosen.ColorSpace, ImageExtent = size,
                ImageArrayLayers = 1, ImageUsage = VkImageUsageFlags.TransferDstBit, ImageSharingMode = VkSharingMode.Exclusive,
                PreTransform = caps.CurrentTransform, CompositeAlpha = composite, PresentMode = mode, Clipped = true,
            }, null);
            swapFormat = chosen.Format;
            int n = device.GetSwapchainImagesKHR_Count(swapchain);
            images = new VkImage[n];
            device.GetSwapchainImagesKHR_Write(swapchain, images);
            renderDone = new VkSemaphore[n];
            for (int i = 0; i < n; i++) renderDone[i] = device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
            Description = $"{Description.Split(';')[0]}; swapchain {size.Width}x{size.Height} {swapFormat}, {n} images, {mode}";
        }

        void ReleaseShared()
        {
            if (!image.IsNull()) device.DestroyImage(image, null);
            if (!memory.IsNull()) device.FreeMemory(memory, null);
            if (!ready.IsNull()) device.DestroySemaphore(ready, null);
            if (!free.IsNull()) device.DestroySemaphore(free, null);
            image = default;
            memory = default;
            ready = free = default;
        }

        public void Dispose()
        {
            if (device != null)
            {
                try { queue?.WaitIdle(); } catch (VkResultError) { }
                ReleaseShared();
                swapchain = Retire(swapchain);
                for (int i = 0; i < Slots; i++)
                {
                    if (!fences[i].IsNull()) device.DestroyFence(fences[i], null);
                    if (!acquired[i].IsNull()) device.DestroySemaphore(acquired[i], null);
                }
                if (!pool.IsNull()) device.DestroyCommandPool(pool, null);
                device.Dispose();
                device = null;
            }
            if (!surface.IsNull()) instance.DestroySurfaceKHR(surface, null);
            instance?.Dispose();
            instance = null;
        }
    }
}
