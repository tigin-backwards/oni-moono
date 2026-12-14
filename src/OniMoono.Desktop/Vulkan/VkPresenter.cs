using System;
using System.Collections.Generic;
using System.Threading;
using Brutal.GlfwApi;
using Brutal.GlfwApi.Win32;
using Brutal.GlfwApi.X11;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Win32;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;

namespace OniMoono.Desktop.Vulkan
{
    /// One offscreen back buffer: color and depth-stencil images the device thread renders a
    /// frame into, with what was drawn into it (as GlPresenter's buffers).
    internal sealed class VkBackBuffer
    {
        public VkImageResource Color, Depth;
        public int Width, Height, Index, DrawnFrame = -1;
        public bool DrawnThisFrame, ClearedLast, DrawnSinceAllocation;
        public VkImageResource MapHud, MapPointer;
        /// The async camera's frame with its HUD and hover layers drawn over (ScreenImage).
        public VkImageResource Composed;
        public VkImageResource MapSky, MapWhite;
        public VkGuardLayers Guard;
        /// The lead drawn with this frame (AsyncCamera.CaptureLead), against the two backdrops.
        public VkImageResource LeadDark, LeadLight;
        public AsyncCamera.LeadCapture Lead;
        public (UnityEngine.Vector4 Bounds, float Strength) Warning;
        public bool WorldAnnotations, HistoryReady;
        public VkImageResource CleanWorld, CleanReference;
        public (int Frame, int Generation, int Overlay, AsyncCamera.Pose Camera, int Sky) CleanSource;
        public bool HasCleanWorld;
        public bool HasSky, SkyHasMaterial;
        public bool HasPointer;
        public UnityEngine.Rect PointerArea;
        public UnityEngine.Vector3 Mouse;
        public WeakReference<AsyncCamera.Overview> Background;
        public AsyncCamera.Scene MapScene;
        public AsyncCamera.Grip MapGrip;
        public int MapGeneration, MapFrame = -1;
    }

    // The wider photograph often spans several game frames. Only the presenter
    // reads its images. The device thread can write them again once no other
    // back buffer can still present them, under the same queue ordering as Color.
    internal sealed class VkGuardLayers
    {
        public AsyncCamera.GuardCapture Capture;
        public VkImageResource Dark, Light, Sky;

        public void Destroy(VkContext vk)
        {
            Dark?.Destroy(vk);
            Light?.Destroy(vk);
            Sky?.Destroy(vk);
        }

        public static VkGuardLayers ForCapture(long revision, VkGuardLayers[] pool, VkBackBuffer[] buffers, VkBackBuffer writing)
        {
            foreach (var layers in pool)
                if (layers?.Capture.Revision == revision) return layers;
            // The other back buffers can hold at most one set each. A pool as
            // large as the buffer ring always has a slot the writer can take.
            for (int i = 0; i < pool.Length; i++)
            {
                var layers = pool[i];
                if (layers == null) return pool[i] = new();
                if (CanWrite(layers)) return layers;
            }
            throw new InvalidOperationException("No free smooth camera guard for the current back buffer");

            bool CanWrite(VkGuardLayers layers)
            {
                foreach (var buffer in buffers)
                    if (buffer != writing && buffer.Guard == layers) return false;
                return true;
            }
        }
    }

    /// Presentation on a thread of its own, as GlPresenter (ARCHITECTURE §3.5): the device thread
    /// renders each frame into one of three offscreen back buffers, submits it, and hands the
    /// buffer over; this thread acquires a swapchain image, copies the frame into it (both are
    /// stored top row first), draws the loading splash over it while that runs, and presents. Up to
    /// two frames are queued for presentation, one with vsync; the swapchain uses FIFO with vsync
    /// and IMMEDIATE (else MAILBOX) without. The swapchain is made again when the window's size or
    /// the present mode changes or the surface reports it out of date; a minimized window (a 0x0
    /// surface) is not presented to, while frames go on rendering at the size the window had (issue
    /// #29); with vsync its pictures are paced at 60 Hz as if presented, as the original's are (and
    /// OpenGL's and DXGI's, measured), rather than running as fast as the frames come.
    ///
    /// Ordering needs no semaphores between the two threads: both submit to the one queue, the
    /// frame before the copy that reads it, and each image's barriers wait for the work that
    /// earlier submissions did on it. The copy leaves the back buffer as the device thread
    /// left it (a color attachment), so its layout tracking stays right.
    internal sealed unsafe class VkPresenter : IDisposable
    {
        const int MaxQueued = 2, MaxQueuedWithVsync = 1, Slots = 2;

        /// As GlPresenter.QueueLimit: one with vsync, else QualitySettings.maxQueuedFrames, at
        /// most two (three back buffers).
        static int QueueLimit(int interval) => interval > 0 ? MaxQueuedWithVsync : Math.Clamp(UnityEngine.QualitySettings.maxQueuedFrames, 1, MaxQueued);

        readonly VkContext vk;
        readonly GlfwWindow window;
        readonly VkSurfaceKHR surface;
        readonly VkSplash splash;
        /// The loading screen's animation while a save loads (LoadingScreen, VkLoadAnimation).
        readonly VkLoadAnimation loading;
        readonly VkBackBuffer[] buffers = [new() { Index = 0 }, new() { Index = 1 }, new() { Index = 2 }];
        VkGuardLayers[] guardPool;
        readonly VkFormat depthFormat;
        int current;
        VkBackBuffer handedOver, shown;

        // Swapchain (presenter thread after construction).
        VkSwapchainKHR swapchain;
        VkImage[] images = Array.Empty<VkImage>();
        VkImageView[] views = Array.Empty<VkImageView>();
        VkSemaphore[] renderDone = Array.Empty<VkSemaphore>();
        VkImageLayout[] imageLayouts = Array.Empty<VkImageLayout>();
        public VkFormat SwapchainFormat { get; private set; }
        VkExtent2D extent;
        VkPresentModeKHR presentMode;
        int swapInterval = -1;
        // When the next picture of a minimized window is due, with vsync (PaceMinimized).
        long minimizedDue;
        bool outOfDate;
        readonly VkPresentModeKHR[] presentModes = Array.Empty<VkPresentModeKHR>();
        /// Swapchain creations that failed in a row (made again after a growing delay, 0.1 s
        /// doubling to 2 s, and given up after five tries and ten seconds).
        int recreateFailures;
        const int RecreateAttempts = 5;
        bool disposed, ownsSplash;

        /// Windows: DXGI's swap chain in place of Vulkan's (VkDxgiTarget; null: the
        /// VkSwapchainKHR), the window's handle, and its restarts after a failure while running:
        /// Vulkan's swapchain stands in until one succeeds (DxgiRestarts: bursts of at most ten
        /// tries, 1 to 8 s apart). It does reach the screen after DXGI's (measured), unlike
        /// OpenGL's SwapBuffers; DXGI is restarted all the same, for how Windows treats the picture.
        VkDxgiTarget dxgi;
        /// PROTOTYPE, Linux (Gl.RemotePresent): the sandbox's launcher presents (VkRemoteTarget);
        /// no surface or swapchain of the game's then.
        VkRemoteTarget remote;
        /// Linux: the async camera's native display thread while the camera is drawn
        /// (VkNativeCamera), which owns the window's swapchain then; null otherwise, and for
        /// good once it could not start or failed (`nativeCameraOff`).
        VkNativeCamera nativeCamera;
        bool nativeCameraOff;
        readonly ulong x11Window;
        AsyncCameraMotion mapMotion;
        VkAsyncCamera map;
        VkAsyncCameraHud mapHud;
        readonly VkPrograms programs;
        public bool WritingMapHud { get; private set; }
        AsyncCamera.Area mapView;
        bool drawingMap;
        long nextMapPicture;
        readonly IntPtr dxgiWindow;
        bool dxgiLost;
        readonly DxgiRestarts dxgiRestarts = new();
        Action waitIdle;
        static string MadeUp => DxgiSwapChain.Fault != null ? $" (a made-up fault: --dxgi-fault {DxgiSwapChain.Fault})" : "";

        // Per presenter frame in flight.
        readonly VkCommandPool pool;
        readonly CommandBuffer[] commands = new CommandBuffer[Slots];
        readonly VkFence[] fences = new VkFence[Slots];
        readonly bool[] submitted = new bool[Slots];
        readonly VkSemaphore[] acquired = new VkSemaphore[Slots];
        int slot;

        readonly Thread thread;
        readonly object gate = new();
        readonly Queue<(VkBackBuffer Buffer, int Interval, int Width, int Height, long Started, int Frame, long Need)> queue = new();
        /// The frames through this presenter, which the main thread waits on with vsync.
        public readonly QueuedFrames Presented = new();
        int queued, waitingProducers;
        bool stopping, refreshWanted;
        volatile Exception failure;

        /// Why presenting stopped for good (the presenter thread ended), or null. The device
        /// treats it as a lost device: the game quits with the error.
        public Exception Failure => failure;
        volatile int windowWidth, windowHeight;

        /// The main thread's frame the device thread is executing (diagnostics).
        public int Frame;
        /// When the game frame being handed over began (device thread; PresenterTimings).
        public long FrameStarted;

        /// Makes the surface's first swapchain at once (on the calling thread), so that a
        /// window Vulkan cannot present to falls back to OpenGL before the game starts.
        public VkPresenter(VkContext vk, GlfwWindow window, VkSurfaceKHR surface, VkSplash splash, int width, int height, VkFormat depthFormat, VkPrograms programs)
        {
            this.programs = programs;
            this.vk = vk;
            this.window = window;
            this.surface = surface;
            this.splash = splash;
            this.depthFormat = depthFormat;
            if (OperatingSystem.IsLinux() && Glfw.GetPlatform() == Brutal.GlfwApi.GlfwPlatform.X11)
                x11Window = window.GetX11Window();
            loading = new VkLoadAnimation(vk);
            windowWidth = Math.Max(1, width);
            windowHeight = Math.Max(1, height);
            try
            {
                if (OperatingSystem.IsLinux() && Gl.RemotePresent.On)
                {
                    remote = VkRemoteTarget.Create(vk, windowWidth, windowHeight, out string why);
                    if (remote == null) throw new VulkanUnavailableException($"the launcher's presentation could not start: {why}");
                    SwapchainFormat = VkRemoteTarget.Format;
                    presentModes = [];
                }
                else
                {
                    if (!vk.Physical.GetSurfaceSupportKHR(vk.QueueFamily, surface)) throw new VulkanUnavailableException("the graphics queue cannot present to the window");
                    int modes = vk.Physical.GetSurfacePresentModesKHR_Count(surface);
                    presentModes = new VkPresentModeKHR[modes];
                    vk.Physical.GetSurfacePresentModesKHR_Write(surface, presentModes);
                }
                pool = vk.Device.CreateCommandPool(new VkCommandPoolCreateInfo { QueueFamilyIndex = vk.QueueFamily, Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit }, null);
                for (int i = 0; i < Slots; i++)
                {
                    commands[i] = Brutal.VulkanApi.Abstractions.DeviceExtensions.AllocateCommandBuffer(vk.Device, new VkCommandBufferAllocateInfo { CommandPool = pool, Level = VkCommandBufferLevel.Primary });
                    fences[i] = vk.Device.CreateFence(new VkFenceCreateInfo(), null);
                    acquired[i] = vk.Device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
                }
                // Windows: DXGI's swap chain in place of Vulkan's (VkDxgiTarget), when it is on and
                // starts; one log line says which, and why not DXGI.
                if (OperatingSystem.IsWindows() && (DxgiSwapChain.Enabled || Gl.RemotePresent.On))
                {
                    dxgiWindow = (IntPtr)window.GetWin32Window();
                    dxgi = VkDxgiTarget.Create(vk, dxgiWindow, windowWidth, windowHeight, out string reason, out bool windowTouched);
                    if (dxgi == null)
                    {
                        // A failure after the swap chain was made (its last steps) is one while
                        // running: Vulkan's swapchain stands in and DXGI is restarted.
                        dxgiLost = windowTouched;
                        EngineLog.Engine($"present: Vulkan's swapchain, since DXGI could not start: {reason}{MadeUp}"
                            + (windowTouched ? "; the window had DXGI's swap chain by then, so DXGI is restarted" : ""));
                        // The sandbox's launcher could not present (its texture): the game does.
                        if (Gl.RemotePresent.On) Gl.RemotePresent.GiveUp(reason);
                    }
                    else SwapchainFormat = VkDxgiTarget.Format;
                }
                else if (OperatingSystem.IsWindows()) EngineLog.Engine("present: Vulkan's swapchain (DXGI is off)");
                if (dxgi == null && remote == null)
                {
                    Recreate(windowWidth, windowHeight, 1);
                    if (swapchain.IsNull()) throw new VulkanUnavailableException("no swapchain could be made for the window");
                }
                VkContext.FailAt("presenter-create");
            }
            catch
            {
                // The splash stays the caller's until the presenter is made (VkDevice releases it).
                ownsSplash = false;
                Dispose();
                throw;
            }
            ownsSplash = true;
            AsyncCamera.Capable = dxgi != null || OperatingSystem.IsLinux();
            if (AsyncCamera.Requested && AsyncCamera.Capable)
            {
                map = new VkAsyncCamera(vk);
                mapMotion = new AsyncCameraMotion();
                AsyncCamera.Supported = true;
            }
            thread = new Thread(Run) { Name = "Presenter", IsBackground = true };
            thread.Start();
        }

        // ----- Device thread -----

        /// The back buffer this frame draws into, at the rendering size (kept at the size a frame
        /// began drawing at; see GlPresenter.BackBuffer).
        public VkBackBuffer BackBuffer(int width, int height, VkFrames frames)
        {
            var b = buffers[current];
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            if (b.Color == null || (b.Width != width || b.Height != height) && !b.DrawnThisFrame) Allocate(b, width, height, frames);
            else if (PresentTrace.Enabled && (b.Width != width || b.Height != height))
                PresentTrace.Log($"frame {Frame}: back buffer {b.Index} kept at {b.Width}x{b.Height} for the rest of the frame (the window is {width}x{height})");
            return b;
        }

        /// The back buffer to read from (ReadPixels of the screen): this frame's, at the size it
        /// was drawn.
        public VkBackBuffer ReadBuffer(int width, int height, VkFrames frames)
        {
            var b = buffers[current];
            return b.Color != null && b.DrawnThisFrame ? b : BackBuffer(width, height, frames);
        }

        VkAsyncCameraHud captureHud;

        /// The screen as it shows (ReadPixels of the screen, screen captures): the back buffer,
        /// with the async camera's HUD and hover layers drawn over it when this frame drew them
        /// apart (CaptureMap). Device thread.
        public VkImageResource ScreenImage(CommandBuffer cb, int width, int height, VkFrames frames)
        {
            var b = ReadBuffer(width, height, frames);
            if (!WritingMapHud || b.MapHud == null || b.MapHud.Width != b.Width || b.MapHud.Height != b.Height) return b.Color;
            if (b.Composed == null || b.Composed.Width != b.Width || b.Composed.Height != b.Height)
            {
                var previous = b.Composed;
                b.Composed = VkImageResource.Create(vk, b.Color.Format, VkImageViewType._2D, b.Width, b.Height, 1, 1, 1,
                    VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit, name: "smooth camera capture", kind: "presenter");
                if (previous != null) frames.Retire(() => previous.Destroy(vk));
            }
            var c = b.Composed;
            b.Color.ForTransferRead(cb);
            c.ForTransferWrite(cb);
            var sub = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 };
            var copy = new VkImageCopy { SrcSubresource = sub, DstSubresource = sub, Extent = new VkExtent3D(b.Width, b.Height, 1) };
            vk.Device.PInvoke.vkCmdCopyImage.Invoke(cb.Handle, b.Color.Image, VkImageLayout.TransferSrcOptimal, c.Image, VkImageLayout.TransferDstOptimal, 1, &copy);
            c.ForAttachment(cb);
            captureHud ??= new VkAsyncCameraHud(vk, programs, c.Format);
            captureHud.Draw(cb, b.MapHud, c.AttachmentView, b.Width, b.Height, 0);
            if (b.HasPointer && b.MapPointer != null && b.MapPointer.Width == b.Width && b.MapPointer.Height == b.Height)
                captureHud.Draw(cb, b.MapPointer, c.AttachmentView, b.Width, b.Height, 1);
            return c;
        }

        public void Drew(bool clear)
        {
            var b = buffers[current];
            b.DrawnThisFrame = true;
            b.DrawnSinceAllocation = true;
            b.ClearedLast = clear;
        }

        public bool WritingMapPointer { get; private set; }
        public void SwitchMapPointer(CommandBuffer cb, VkFrames frames, bool active, UnityEngine.Rect bounds)
        {
            var b = buffers[current];
            WritingMapPointer = active;
            if (!active) return;
            if (b.HasPointer)
            {
                var a = b.PointerArea;
                b.PointerArea = UnityEngine.Rect.MinMaxRect(Math.Min(a.xMin, bounds.xMin), Math.Min(a.yMin, bounds.yMin),
                    Math.Max(a.xMax, bounds.xMax), Math.Max(a.yMax, bounds.yMax));
                return;
            }
            b.PointerArea = bounds;
            if (b.MapPointer == null || b.MapPointer.Width != b.Width || b.MapPointer.Height != b.Height)
            {
                var previous = b.MapPointer;
                b.MapPointer = VkImageResource.Create(vk, VkFormat.R8G8B8A8UNorm, VkImageViewType._2D, b.Width, b.Height, 1, 1, 1,
                    VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.ColorAttachmentBit, name: "smooth camera pointer", kind: "presenter");
                if (previous != null) frames.Retire(() => previous.Destroy(vk));
            }
            b.MapPointer.ForTransferWrite(cb);
            var clear = new VkClearColorValue();
            var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 };
            vk.Device.PInvoke.vkCmdClearColorImage.Invoke(cb.Handle, b.MapPointer.Image, VkImageLayout.TransferDstOptimal, &clear, 1, &range);
            b.HasPointer = true;
        }

        // Save the camera input before the first ephemeral draw. Its ordinary rendering
        // continues on the same target, including depth and any downstream image effects.
        // The copies, in display row order, belong to this back buffer until presentation.
        public void CaptureCleanMap(CommandBuffer cb, VkFrames frames, AsyncCamera.Scene scene, int generation,
            int frame, int sky, VkImageResource world, VkImageResource reference, bool flip)
        {
            var b = buffers[current];
            Copy(ref b.CleanWorld, world, flip);
            if (reference != null) Copy(ref b.CleanReference, reference, true);
            b.CleanSource = (frame, generation, scene.Overlay, scene.Camera, sky);

            void Copy(ref VkImageResource dest, VkImageResource src, bool flipY)
            {
                if (dest == null || dest.Width != src.Width || dest.Height != src.Height || dest.Format != src.Format)
                {
                    var previous = dest;
                    dest = VkImageResource.Create(vk, src.Format, VkImageViewType._2D, src.Width, src.Height, 1, 1, 1,
                        VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit, name: "colony terrain before annotations", kind: "presenter");
                    if (previous != null) frames.Retire(() => previous.Destroy(vk));
                }
                src.ForTransferRead(cb);
                dest.ForTransferWrite(cb);
                var layer = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 };
                var region = new VkImageBlit { SrcSubresource = layer, DstSubresource = layer };
                region.SrcOffsets[0] = new VkOffset3D(0, flipY ? src.Height : 0, 0);
                region.SrcOffsets[1] = new VkOffset3D(src.Width, flipY ? 0 : src.Height, 1);
                region.DstOffsets[1] = new VkOffset3D(src.Width, src.Height, 1);
                cb.BlitImage(src.Image, VkImageLayout.TransferSrcOptimal, dest.Image, VkImageLayout.TransferDstOptimal,
                    new ReadOnlySpan<VkImageBlit>(&region, 1), VkFilter.Nearest);
            }
        }

        public void CaptureMap(CommandBuffer cb, VkFrames frames, AsyncCamera.Scene scene, int generation, int frame, bool worldAnnotations, UnityEngine.Vector3 mouse, AsyncCamera.Overview background, VkImageResource sky, VkImageResource white,
            AsyncCamera.GuardCapture guard, VkImageResource guardDark, VkImageResource guardLight, VkImageResource guardSky, (UnityEngine.Vector4 Bounds, float Strength) warning, bool skyHasMaterial, bool historyReady,
            AsyncCamera.Grip grip, AsyncCamera.LeadCapture lead = default, VkImageResource leadDark = null, VkImageResource leadLight = null)
        {
            var b = buffers[current];
            if (b.Color == null || !b.DrawnThisFrame) return;
            if (b.MapHud == null || b.MapHud.Width != b.Width || b.MapHud.Height != b.Height)
            {
                var previous = b.MapHud;
                b.MapHud = VkImageResource.Create(vk, VkFormat.R8G8B8A8UNorm, VkImageViewType._2D, b.Width, b.Height, 1, 1, 1,
                    VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.ColorAttachmentBit, name: "smooth camera HUD", kind: "presenter");
                if (previous != null) frames.Retire(() => previous.Destroy(vk));
            }
            b.MapHud.ForTransferWrite(cb);
            var clear = new VkClearColorValue();
            var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 };
            vk.Device.PInvoke.vkCmdClearColorImage.Invoke(cb.Handle, b.MapHud.Image, VkImageLayout.TransferDstOptimal, &clear, 1, &range);
            b.Warning = warning;
            b.WorldAnnotations = worldAnnotations;
            b.HistoryReady = historyReady;
            b.HasSky = sky != null && white != null;
            b.SkyHasMaterial = skyHasMaterial;
            int skyMode = !b.HasSky ? 0 : scene.Overlay == 0 ? 1 : b.SkyHasMaterial ? 3 : 2;
            b.HasCleanWorld = worldAnnotations && b.CleanSource == (frame, generation, scene.Overlay, scene.Camera, skyMode) &&
                b.CleanWorld?.Width == b.Width && b.CleanWorld.Height == b.Height;
            if (b.HasSky)
            {
                CopyLayer(ref b.MapSky, sky, "colony sky");
                CopyLayer(ref b.MapWhite, white, "colony coverage reference");
            }
            if (!b.HasSky || guardDark == null || guardLight == null || (scene.Overlay != 0 && guardSky == null))
                b.Guard = null;
            else if (guard.Revision != b.Guard?.Capture.Revision)
            {
                guardPool ??= new VkGuardLayers[buffers.Length];
                var layers = VkGuardLayers.ForCapture(guard.Revision, guardPool, buffers, b);
                if (layers.Capture.Revision != guard.Revision)
                {
                    layers.Capture = default;
                    CopyLayer(ref layers.Dark, guardDark, "colony edge dark reference");
                    CopyLayer(ref layers.Light, guardLight, "colony edge light reference");
                    if (guardSky != null) CopyLayer(ref layers.Sky, guardSky, "colony edge isolated sky");
                    layers.Capture = guard;
                }
                b.Guard = layers;
            }
            b.Lead = default;
            if (lead.Frame != 0 && leadDark != null && leadLight != null && leadDark.Width == b.Width && leadDark.Height == b.Height)
            {
                CopyLayer(ref b.LeadDark, leadDark, "colony lead dark reference");
                CopyLayer(ref b.LeadLight, leadLight, "colony lead light reference");
                b.Lead = lead;
            }
            void CopyLayer(ref VkImageResource dest, VkImageResource src, string name)
            {
                if (dest == null || dest.Width != src.Width || dest.Height != src.Height)
                {
                    var previous = dest;
                    dest = VkImageResource.Create(vk, src.Format, VkImageViewType._2D, src.Width, src.Height, 1, 1, 1,
                        VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit, name: name, kind: "presenter");
                    if (previous != null) frames.Retire(() => previous.Destroy(vk));
                }
                src.ForTransferRead(cb);
                dest.ForTransferWrite(cb);
                var sub = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 };
                var copy = new VkImageCopy { SrcSubresource = sub, DstSubresource = sub, Extent = new VkExtent3D(src.Width, src.Height, 1) };
                vk.Device.PInvoke.vkCmdCopyImage.Invoke(cb.Handle, src.Image, VkImageLayout.TransferSrcOptimal,
                    dest.Image, VkImageLayout.TransferDstOptimal, 1, &copy);
            }
            b.HasPointer = false;
            b.Mouse = mouse;
            b.Background = background?.UploadReference;
            WritingMapHud = true;
            b.MapGeneration = generation;
            b.MapFrame = frame;
            b.MapScene = scene;
            b.MapGrip = grip;
        }

        void Allocate(VkBackBuffer b, int width, int height, VkFrames frames)
        {
            if (PresentTrace.Enabled)
                PresentTrace.Log($"frame {Frame}: back buffer {b.Index} allocated {width}x{height} (was {b.Width}x{b.Height}){(b.DrawnThisFrame ? ", discarding what the frame drew into it" : "")}");
            // Both images are made before the old pair is retired: one that cannot be made (out of
            // device memory, #114) leaves the buffer as it was, not holding a retired image or
            // half a pair.
            var color = VkImageResource.Create(vk, VkFormat.R8G8B8A8UNorm, VkImageViewType._2D, width, height, 1, 1, 1,
                VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit, name: "back buffer", kind: "presenter");
            VkImageResource depth;
            try
            {
                depth = VkImageResource.Create(vk, depthFormat, VkImageViewType._2D, width, height, 1, 1, 1,
                    VkImageUsageFlags.DepthStencilAttachmentBit, name: "back buffer depth", kind: "presenter");
            }
            catch
            {
                color.Destroy(vk);
                throw;
            }
            var (oldColor, oldDepth) = (b.Color, b.Depth);
            if (oldColor != null) frames.Retire(() => { oldColor.Destroy(vk); oldDepth.Destroy(vk); });
            (b.Color, b.Depth) = (color, depth);
            b.Width = width;
            b.Height = height;
            b.DrawnSinceAllocation = false;
        }

        /// Hands the frame drawn into the current back buffer to the presenter (device thread,
        /// after the frame's commands are submitted), as GlPresenter.Present: a frame that drew
        /// nothing shows the last frame again.
        /// `need`: the main and device threads' time on the frame (QueuedFrames).
        public void Present(int interval, int width, int height, long need = 0)
        {
            WritingMapHud = WritingMapPointer = false;
            // The window's size, which a frame of another size is stretched over (RecordCopy).
            windowWidth = Math.Max(1, width);
            windowHeight = Math.Max(1, height);
            var b = buffers[current];
            var choice = GlPresenter.Choose(b.Color != null, b.DrawnSinceAllocation, b.DrawnThisFrame, handedOver != null);
            bool complete = choice == GlPresenter.PresentChoice.Frame;
            if (!complete)
            {
                b.DrawnThisFrame = false;
                if (choice == GlPresenter.PresentChoice.Nothing)
                {
                    Presented.Done(Frame);
                    return;
                }
                b = handedOver;
            }
            else
            {
                b.DrawnFrame = Frame;
                b.DrawnThisFrame = false;
            }
            lock (gate)
            {
                if (queued >= QueueLimit(interval))
                {
                    long waiting = GlTimings.Now;
                    waitingProducers++;
                    try { while (queued >= QueueLimit(interval) && failure == null) Monitor.Wait(gate); }
                    finally { waitingProducers--; }
                    long waited = GlTimings.Now - waiting;
                    Interlocked.Add(ref OniMoono.Engine.DeviceThreadStats.PresentWaitTicks, waited);
                    if (OniMoono.Engine.PlayerLoop.FrameStats) Interlocked.Add(ref OniMoono.Engine.FrameStatsWindow.PresenterQueueWait, waited);
                }
                if (failure != null) return; // VkDevice reports it (Failure); Run's end stopped Presented
                queue.Enqueue((b, interval, Math.Max(1, width), Math.Max(1, height), complete ? FrameStarted : 0, Frame, need));
                queued++;
                Monitor.PulseAll(gate);
            }
            if (!complete) return;
            handedOver = b;
            current = (current + 1) % buffers.Length;
        }

        // ----- Main thread -----

        /// The window's contents were damaged: the last frame is shown again (GlPresenter.Refresh).
        public void Refresh()
        {
            lock (gate)
            {
                refreshWanted = true;
                Monitor.PulseAll(gate);
            }
        }

        /// The loading screen's arming changed (main thread, LoadingScreen.Changed).
        public void Poke()
        {
            lock (gate) Monitor.PulseAll(gate);
        }

        /// The loading screen's kanim frames, their rendering submitted and `image` left in
        /// TransferSrcOptimal (render thread).
        public void HandOverLoading(LoadingScreen.KanimFrames frames, VkImageResource image)
        {
            lock (gate)
            {
                loading.HandOver(frames, image);
                Monitor.PulseAll(gate);
            }
        }

        /// Under the gate: 0 when the loading screen's animation is due over the frame shown now,
        /// else milliseconds until it may be, -1 never (GlPresenter.LoadingWait).
        int LoadingWait()
        {
            if (!LoadingScreen.Enabled || shown == null || splash != null && splash.Active) return -1;
            int armed = LoadingScreen.ArmedFrame, overlay = LoadingScreen.OverlayFrame;
            double idle = loading.IdleMs;
            if (GlLoadAnimation.Wanted(shown.DrawnFrame, armed, overlay, idle))
            {
                loading.Begin(armed, byWatchdog: !(armed >= 0 && shown.DrawnFrame < armed), waitSubmitted ??= WaitSubmitted);
                return 0;
            }
            return GlLoadAnimation.WatchdogDue(shown.DrawnFrame, overlay, idle);
        }

        Action waitSubmitted;

        /// Waits for every submission of the presenter's slots (presenter thread): what they read
        /// may then go.
        void WaitSubmitted()
        {
            for (int s = 0; s < Slots; s++)
                if (submitted[s]) VkCheck.Ok(VkFenceWait.Wait(vk, fences[s], "presenter: before the loading frames go back", s), "vkWaitForFences (presenter)");
        }

        public void WaitIdle()
        {
            lock (gate)
            {
                waitingProducers++;
                try { while (queued > 0 && failure == null) Monitor.Wait(gate); }
                finally { waitingProducers--; Monitor.PulseAll(gate); }
            }
        }

        // ----- Presenter thread -----

        void Run()
        {
            try
            {
                while (true)
                {
                    (VkBackBuffer Buffer, int Interval, int Width, int Height, long Started, int Frame, long Need) frame = default;
                    bool redraw = false, repeat = false;
                    lock (gate)
                    {
                        while (queue.Count == 0 && !stopping && !(refreshWanted && shown != null))
                        {
                            if (splash != null && splash.Active)
                            {
                                if (!Monitor.Wait(gate, PresenterTimings.SplashWait(dxgi != null))) { redraw = true; break; }
                            }
                            // DXGI: the last frame again once no frame has come for a while
                            // (StallRepeats). The wait is the one there was, timed.
                            // The loading screen's animation, 30 times a second while a save
                            // loads; or a timed wait for its watchdog.
                            else if (map != null && AsyncCamera.Open && shown?.MapHud != null && shown.MapFrame == shown.DrawnFrame)
                            {
                                // Let the device thread hand over a real frame (or drain the presenter)
                                // before another map redraw claims the last queue slot.
                                if ((OperatingSystem.IsWindows() && dxgi?.NativeMap == true) || nativeCamera != null || waitingProducers != 0 || !mapMotion.Moving || mapStale) { Monitor.Wait(gate); continue; }
                                if (OperatingSystem.IsWindows() && !timerRaised) timerRaised = Dxgi.timeBeginPeriod(1) == 0;
                                long due = nextMapPicture;
                                int ms = (int)Math.Clamp(Math.Ceiling((due - GlTimings.Now) * 1000.0 / System.Diagnostics.Stopwatch.Frequency), 0, 100);
                                if (ms == 0) { redraw = true; break; }
                                Monitor.Wait(gate, ms);
                            }
                            else if (LoadingWait() is int loadingWait && loadingWait >= 0)
                            {
                                if (loadingWait == 0)
                                {
                                    // Windows' default timer resolution would make 33 ms 47.
                                    if (OperatingSystem.IsWindows() && !timerRaised) timerRaised = Dxgi.timeBeginPeriod(1) == 0;
                                    if (!Monitor.Wait(gate, loading.WaitMs)) { redraw = true; break; }
                                }
                                else Monitor.Wait(gate, loadingWait);
                            }
                            else if (MayRepeat)
                            {
                                int ms = stall.WaitMilliseconds(GlTimings.Now);
                                if (ms == 0) { repeat = true; break; }
                                Monitor.Wait(gate, ms);
                            }
                            else Monitor.Wait(gate);
                        }
                        if (queue.Count > 0)
                        {
                            frame = queue.Dequeue();
                            redraw = repeat = false;
                        }
                        else if (stopping) break;
                        else if (!repeat) redraw = true;
                        if (!repeat) refreshWanted = false;
                        // A repeat does not count as queued: it reads no back buffer (the shared
                        // texture still holds the picture), so frames handed over meanwhile need
                        // nothing kept from them.
                        if (redraw) queued++;
                    }
                    if (repeat)
                    {
                        if (OperatingSystem.IsWindows()) Repeat();
                        continue;
                    }
                    long presenterBusy = 0;
                    if (redraw) Show(shown, swapInterval < 0 ? 1 : swapInterval, windowWidth, windowHeight, gameFrame: false);
                    else
                    {
                        // vSyncCount 2-4: FIFO shows an image per vertical blank, so the frame
                        // is presented that many times (OpenGL's swap interval does the same).
                        PresenterTimings.FrameStarted = frame.Started;
                        if (Presented.Drain() && OperatingSystem.IsWindows() && dxgi?.NativeMap == false) dxgi.HoldBack();
                        long t = GlTimings.Now;
                        Show(frame.Buffer, frame.Interval, frame.Width, frame.Height, gameFrame: true);
                        presenterBusy = GlTimings.Now - t - lastWait;
                        PresenterTimings.FrameStarted = 0;
                        FramePresented();
                        // (DXGI's Present takes the interval itself.)
                        for (int again = 1; again < frame.Interval && dxgi == null && remote == null && nativeCamera == null; again++) Show(frame.Buffer, frame.Interval, frame.Width, frame.Height, gameFrame: false);
                    }
                    lock (gate)
                    {
                        queued--;
                        Monitor.PulseAll(gate);
                    }
                    if (!redraw) Presented.Done(frame.Frame, frame.Need > 0 ? frame.Need + presenterBusy : 0);
                }
            }
            catch (Exception e)
            {
                lock (gate)
                {
                    failure = e;
                    queue.Clear();
                    queued = 0;
                    Monitor.PulseAll(gate);
                }
                Presented.Stop();
            }
            finally
            {
                if (timerRaised && OperatingSystem.IsWindows()) _ = Dxgi.timeEndPeriod(1);
            }
        }

        // ----- Repeats while no frame comes (StallRepeats; presenter thread) -----

        readonly StallRepeats stall = new();
        bool timerRaised;

        /// Repeats are on, through DXGI, with a frame shown and the splash gone (the wait loop
        /// checks the splash first). Vulkan's own swapchain has none: FIFO shows each image for
        /// at least a refresh, so a frame presented after a repeat would wait for it.
        bool MayRepeat => DxgiSwapChain.Repeats && OperatingSystem.IsWindows() && dxgi != null && !dxgiLost && shown != null;

        /// A game frame was presented: repeats start over; the timer resolution raised for them
        /// goes back once the frame is out (GlPresenter.FramePresented).
        void FramePresented()
        {
            long now = GlTimings.Now;
            if (stall.Run > 0 && PresentTrace.Enabled)
                PresentTrace.Log($"frame {shown?.DrawnFrame ?? -1} presented again {stall.Run} times over {(now - stall.RunStarted) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F0} ms while no frame came (every {stall.Cadence * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F1} ms)");
            stall.Frame(now);
            if (timerRaised && !drawingMap && OperatingSystem.IsWindows())
            {
                timerRaised = false;
                _ = Dxgi.timeEndPeriod(1);
            }
        }

        /// Presents the last picture again through DXGI (VkDxgiTarget.ShowRepeat: D3D11 copies
        /// it from the shared texture again) once the display has taken the last picture; else
        /// it waits for the next due time. The waits between repeats need a 1 ms timer
        /// resolution, raised for the run of repeats only (GlPresenter.Repeat).
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        void Repeat()
        {
            if (!timerRaised) timerRaised = Dxgi.timeBeginPeriod(1) == 0;
            if (!dxgi.MayRepeat())
            {
                stall.Skipped(GlTimings.Now);
                return;
            }
            if (!dxgi.ShowRepeat())
            {
                // The next frame shows on what stands in (or on DXGI restarted).
                DxgiFailed();
                return;
            }
            stall.Repeated(GlTimings.Now);
            PresenterTimings.Repeated();
        }

        /// Copies a back buffer (null: black) into the window's next picture, the splash over it,
        /// and presents: through DXGI (ShowDxgi) or Vulkan's swapchain (ShowSwapchain).
        void Show(VkBackBuffer b, int interval, int width, int height, bool gameFrame)
        {
            if (gameFrame) shown = b;
            if (gameFrame && splash != null && splash.Active) splash.GameFrame();
            // Nothing is drawn over a game frame; one after the loading screen's ends its animation.
            if (gameFrame) loading.GameFrame(GlLoadAnimation.Wanted(b.DrawnFrame, LoadingScreen.ArmedFrame, LoadingScreen.OverlayFrame, 0));
            drawLoading = !gameFrame && b != null && loading.Running && !(splash != null && splash.Active);
            long t = GlTimings.Now;
            lastWait = 0;
            if (OperatingSystem.IsWindows() && dxgiLost && RestartDxgi() is { } restarted) dxgi = restarted;
            drawingMap = false;
            if (gameFrame) mapStale = false;
            if (map != null && b?.MapHud != null && b.MapFrame == b.DrawnFrame &&
                !AsyncCamera.Current(b.MapGeneration)) mapStale = true;
            else if (map != null && b?.MapHud != null && b.MapFrame == b.DrawnFrame)
            {
                long now = GlTimings.Now;
                long frequency = System.Diagnostics.Stopwatch.Frequency;
                mapView = mapMotion.Sample(b.MapGeneration, b.MapFrame, b.MapScene, now / (double)frequency)
                    .View(b.MapScene.Aspect);
                drawingMap = true;
                long period = frequency / AsyncCamera.RefreshHz;
                if (nextMapPicture <= now) nextMapPicture = now + period - (now - nextMapPicture) % period;
            }
            if (OperatingSystem.IsWindows() && dxgi != null) ShowDxgi(b, interval, width, height);
            else if (remote != null) ShowRemote(b, interval, width, height);
            else ShowSwapchain(b, interval, width, height);
            PresenterTimings.Add(ref PresenterTimings.Show, GlTimings.Now - t - lastWait);
            PresenterTimings.Add(ref PresenterTimings.Wait, lastWait);
            PresenterTimings.Shown(lastWait);
        }

        /// The shown frame's map is of an older camera generation (a world switch, a resize): no
        /// redraws until the next game frame. Its pose doesn't move with the new one, and the
        /// redraw wait would not pace (nextMapPicture only moves with a current map).
        bool mapStale;

        /// Time the last Show waited for its picture to be on its way (Stopwatch ticks).
        long lastWait;

        /// This picture is a redraw with the loading screen's animation over it.
        bool drawLoading;

        /// Records the loading screen's kanim tile and bar into `target` (in TransferDstOptimal
        /// after the frame's copy), leaving it in ColorAttachmentOptimal (presenter thread).
        VkImageLayout RecordLoading(CommandBuffer cb, VkImage target, VkImageView view, VkFormat format, int width, int height)
        {
            loading.TargetFormat(format);
            double t = loading.RecordKanim(cb, target, width, height);
            Barrier(cb, target, VkImageLayout.TransferDstOptimal, VkImageLayout.ColorAttachmentOptimal, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit,
                VkPipelineStageFlags2.ColorAttachmentOutputBit, VkAccessFlags2.ColorAttachmentReadBit | VkAccessFlags2.ColorAttachmentWriteBit);
            loading.RecordBar(cb, view, width, height, t);
            return VkImageLayout.ColorAttachmentOptimal;
        }

        /// After a redraw's submission to slot `s`: the replay check's copies are compared once
        /// the slot is done.
        void AfterLoading(int s)
        {
            if (!drawLoading) return;
            if (loading.VerifyPending)
            {
                VkCheck.Ok(VkFenceWait.Wait(vk, fences[s], "presenter: the loading replay check", s), "vkWaitForFences (presenter)");
                loading.VerifyCompare();
            }
            loading.Shown();
        }

        /// The command buffer of the next presenter slot, once its last submission is done.
        CommandBuffer BeginSlot(out int s)
        {
            s = slot;
            slot = (slot + 1) % Slots;
            if (submitted[s])
            {
                var fence = fences[s];
                VkCheck.Ok(VkFenceWait.Wait(vk, fence, "presenter: a slot's last copy", s, stallable: true), "vkWaitForFences (presenter)");
                vk.Device.PInvoke.vkResetFences.Invoke(vk.Device.Handle, 1, &fence);
                submitted[s] = false;
            }
            return commands[s];
        }

        /// Records the copy of `b` (null: black) into `target` (in TransferDstOptimal), scaled to
        /// `width` x `height` when its size differs. Both are stored top row first
        /// (RenderConventions).
        void RecordCopy(CommandBuffer cb, VkBackBuffer b, VkImage target, int width, int height)
        {
            if (b != null)
            {
                var color = b.Color;
                // The frame is complete: it was submitted before it was handed over.
                color.ForTransferRead(cb);
                bool scaled = b.Width != width || b.Height != height;
                var blit = new VkImageBlit
                {
                    SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
                    DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
                };
                blit.SrcOffsets[0] = new VkOffset3D(0, 0, 0);
                blit.SrcOffsets[1] = new VkOffset3D(b.Width, b.Height, 1);
                blit.DstOffsets[0] = new VkOffset3D(0, 0, 0);
                blit.DstOffsets[1] = new VkOffset3D(width, height, 1);
                cb.BlitImage(color.Image, VkImageLayout.TransferSrcOptimal, target, VkImageLayout.TransferDstOptimal, new ReadOnlySpan<VkImageBlit>(&blit, 1),
                    scaled ? VkFilter.Linear : VkFilter.Nearest);
                // Back to what the device thread expects.
                color.ForAttachment(cb);
            }
            else
            {
                var black = new VkClearColorValue();
                var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 };
                vk.Device.PInvoke.vkCmdClearColorImage.Invoke(cb.Handle, target, VkImageLayout.TransferDstOptimal, &black, 1, &range);
            }
        }

        /// A minimized window has no swapchain to wait on: with vsync each picture not presented
        /// takes what is left of one refresh at 60 Hz (the monitor is out of reach here: GLFW's
        /// are the main thread's), counted from when the last was due so that Sleep's coarse steps
        /// even out. One refresh a call, as FIFO would wait one blank a present: a frame at
        /// vSyncCount 2 to 4 is shown that many times already. Measured minimized (U60, a paused
        /// colony, the game's vsync on Windows): the original stayed at or under 60 fps, OpenGL
        /// and DXGI at 60, and this path at 69 to 75 before this.
        void PaceMinimized(int interval)
        {
            long period = MinimizedPeriod(interval);
            if (period == 0) return;
            long wait = MinimizedWait(ref minimizedDue, GlTimings.Now, period);
            if (wait > 0) Thread.Sleep((int)(wait * 1000 / System.Diagnostics.Stopwatch.Frequency));
        }

        /// The time a minimized window's picture takes (Stopwatch ticks): one refresh at 60 Hz
        /// with vsync, whatever the interval (each frame comes that many times); none without.
        internal static long MinimizedPeriod(int interval) => interval > 0 ? System.Diagnostics.Stopwatch.Frequency / 60 : 0;

        /// The wait before a minimized window's picture (Stopwatch ticks), moving `due` on a
        /// period; a picture more than a period late starts the count again from now.
        internal static long MinimizedWait(ref long due, long now, long period)
        {
            if (due < now - period) due = now;
            long wait = due - now;
            due += period;
            return Math.Max(0, wait);
        }

        /// Through Vulkan's swapchain.
        void ShowSwapchain(VkBackBuffer b, int interval, int width, int height)
        {
            if (OperatingSystem.IsLinux())
            {
                if (drawingMap && !nativeCameraOff && ShowNative(b, interval, width, height)) return;
                if (nativeCamera != null) EndNative(null);
            }
            if (interval != swapInterval || outOfDate || FailNextRecreate || OutOfMemoryRecreates > 0 || width != extent.Width || height != extent.Height || swapchain.IsNull())
            {
                if (!TryRecreate(width, height, interval)) return;
                if (swapchain.IsNull())
                {
                    PaceMinimized(interval);
                    return;
                }
            }
            // The copy fills the swapchain's images, whose size is the surface's now, which can
            // differ from the size the frame was handed over with (the window changed since).
            width = extent.Width;
            height = extent.Height;
            var cb = BeginSlot(out int s);
            int index = 0;
            var r = vk.Device.PInvoke.vkAcquireNextImageKHR.Invoke(vk.Device.Handle, swapchain, -1, acquired[s], default, &index);
            if (r == VkResult.ErrorOutOfDateKHR)
            {
                outOfDate = true;
                return;
            }
            if (r == VkResult.SuboptimalKHR) outOfDate = true;
            else VkCheck.Ok(r, "vkAcquireNextImageKHR"); // surface lost: presenting ends (Failure)

            VkCheck.Ok(vk.Device.PInvoke.vkResetCommandBuffer.Invoke(cb.Handle, 0), "vkResetCommandBuffer");
            var begin = new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit };
            VkCheck.Ok(vk.Device.PInvoke.vkBeginCommandBuffer.Invoke(cb.Handle, &begin), "vkBeginCommandBuffer (presenter)");
            var target = images[index];
            Barrier(cb, target, imageLayouts[index], VkImageLayout.TransferDstOptimal, VkPipelineStageFlags2.AllTransferBit, 0, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit);
            if (drawingMap) map.Draw(cb, b, target, width, height, mapView);
            else RecordCopy(cb, b, target, width, height);
            var layout = VkImageLayout.TransferDstOptimal;
            if (b?.MapHud != null && b.MapFrame == b.DrawnFrame)
                DrawMapHud(cb, b, target, views[index], SwapchainFormat, width, height, s, ref layout);
            else if (splash != null && splash.Active)
            {
                Barrier(cb, target, layout, VkImageLayout.ColorAttachmentOptimal, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit,
                    VkPipelineStageFlags2.ColorAttachmentOutputBit, VkAccessFlags2.ColorAttachmentReadBit | VkAccessFlags2.ColorAttachmentWriteBit);
                layout = VkImageLayout.ColorAttachmentOptimal;
                splash.Draw(cb, views[index], SwapchainFormat, width, height, s);
            }
            else if (drawLoading) layout = RecordLoading(cb, target, views[index], SwapchainFormat, width, height);
            Barrier(cb, target, layout, VkImageLayout.PresentSrcKHR, VkPipelineStageFlags2.AllCommandsBit,
                VkAccessFlags2.TransferWriteBit | VkAccessFlags2.ColorAttachmentWriteBit, VkPipelineStageFlags2.None, 0);
            imageLayouts[index] = VkImageLayout.PresentSrcKHR;
            VkCheck.Ok(vk.Device.PInvoke.vkEndCommandBuffer.Invoke(cb.Handle), "vkEndCommandBuffer (presenter)");

            var wait = new VkSemaphoreSubmitInfo { Semaphore = acquired[s], StageMask = VkPipelineStageFlags2.AllTransferBit };
            var signal = new VkSemaphoreSubmitInfo { Semaphore = renderDone[index], StageMask = VkPipelineStageFlags2.AllCommandsBit };
            var buffer = new VkCommandBufferSubmitInfo { CommandBuffer = cb.Handle };
            var submit = new VkSubmitInfo2
            {
                WaitSemaphoreInfoCount = 1, WaitSemaphoreInfos = &wait,
                CommandBufferInfoCount = 1, CommandBufferInfos = &buffer,
                SignalSemaphoreInfoCount = 1, SignalSemaphoreInfos = &signal,
            };
            vk.Queue.Submit2(new Span<VkSubmitInfo2>(&submit, 1), fences[s]);
            submitted[s] = true;
            AfterLoading(s);
            var sc = swapchain;
            var done = renderDone[index];
            var present = new VkPresentInfoKHR { WaitSemaphoreCount = 1, WaitSemaphores = &done, SwapchainCount = 1, Swapchains = &sc, ImageIndices = &index };
            try
            {
                if (vk.Queue.PresentKHR(present) == VkResult.SuboptimalKHR) outOfDate = true;
                if (drawingMap) AsyncCamera.Presented(b.MapGeneration, mapView);
            }
            catch (VkResultError e) when (e.Result == VkResult.ErrorOutOfDateKHR)
            {
                outOfDate = true;
            }
            if (interval > 0)
            {
                // With vsync a frame counts as queued until its copy is done (GlPresenter).
                long t = GlTimings.Now;
                var fence = fences[s];
                VkCheck.Ok(VkFenceWait.Wait(vk, fence, "presenter: the copy before a vsynced present", s), "vkWaitForFences (presenter)");
                lastWait = GlTimings.Now - t;
            }
        }

        /// Linux, the async camera drawn: the frame goes to the native display thread
        /// (VkNativeCamera), which presents it and the moved pictures after it. Starts the thread
        /// first, giving it the window's surface (this presenter's swapchain goes). False: it is
        /// off for good (it could not start or failed), and the frame is presented here.
        [System.Runtime.Versioning.SupportedOSPlatform("linux")]
        bool ShowNative(VkBackBuffer b, int interval, int width, int height)
        {
            if (nativeCamera == null)
            {
                if (!swapchain.IsNull())
                {
                    vk.Queue.WaitIdle();
                    DestroyImages();
                    vk.Device.DestroySwapchainKHR(swapchain, null);
                    swapchain = default;
                }
                nativeCamera = VkNativeCamera.Start(vk, surface, x11Window, width, height, out string why);
                if (nativeCamera == null)
                {
                    nativeCameraOff = true;
                    outOfDate = true;
                    EngineLog.Engine($"smooth camera: no native display thread ({why}); the presenter draws the camera between frames");
                    return false;
                }
            }
            swapInterval = interval;
            int rows = NativeAsyncCamera.Rows(height, b is { HasCleanWorld: true, HasSky: true }, AsyncCamera.LeadScale > 1);
            if (!nativeCamera.Prepare(2 * width, rows, waitIdle ??= () => vk.Queue.WaitIdle(), out string failed))
                return EndNative(failed);
            var cb = BeginSlot(out int s);
            VkCheck.Ok(vk.Device.PInvoke.vkResetCommandBuffer.Invoke(cb.Handle, 0), "vkResetCommandBuffer");
            var begin = new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit };
            VkCheck.Ok(vk.Device.PInvoke.vkBeginCommandBuffer.Invoke(cb.Handle, &begin), "vkBeginCommandBuffer (presenter)");
            var target = nativeCamera.Image;
            // Taken from the camera's device; what it held is not kept (each region read is written).
            ExternalBarrier(cb, target, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, acquire: true,
                VkPipelineStageFlags2.None, 0, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit);
            if (b.MapScene.Overlay == 0) nativeCamera.SetBackground(b.Background);
            var snapshot = RecordNativeSnapshot(cb, b, target, width, height, nativeCamera.GuardRevision, out long guardRevision);
            ExternalBarrier(cb, target, VkImageLayout.TransferDstOptimal, VkImageLayout.General, acquire: false,
                VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit, VkPipelineStageFlags2.None, 0);
            VkCheck.Ok(vk.Device.PInvoke.vkEndCommandBuffer.Invoke(cb.Handle), "vkEndCommandBuffer (presenter)");
            // The camera's last reads of the image are done before this submission writes it.
            if (!nativeCamera.Acquire()) return EndNative("the display thread failed");
            var buffer = new VkCommandBufferSubmitInfo { CommandBuffer = cb.Handle };
            var submit = new VkSubmitInfo2 { CommandBufferInfoCount = 1, CommandBufferInfos = &buffer };
            vk.Queue.Submit2(new Span<VkSubmitInfo2>(&submit, 1), fences[s]);
            submitted[s] = true;
            long t = GlTimings.Now;
            var fence = fences[s];
            VkCheck.Ok(VkFenceWait.Wait(vk, fence, "presenter: the camera's handover picture", s), "vkWaitForFences (presenter)");
            lastWait = GlTimings.Now - t;
            if (!nativeCamera.HandOver(snapshot)) return EndNative("the display thread failed");
            // No swap paces the game now: with vsync the main thread keeps to the refresh.
            OniMoono.Engine.FramePacing.HandedOver(interval > 0 ? OniMoono.Engine.FramePacing.RefreshPeriodOr(AsyncCamera.RefreshHz) * interval : 0);
            nativeCamera.GuardRevision = guardRevision;
            if (OniMoono.Engine.PlayerLoop.FrameStats) nativeCamera.Report();
            return true;
        }

        /// Stops the native display thread; with `why` (a failure) it stays off for good. The
        /// swapchain is made again here at the next picture. Always false (ShowNative's).
        [System.Runtime.Versioning.SupportedOSPlatform("linux")]
        bool EndNative(string why)
        {
            try { vk.Queue.WaitIdle(); } catch (VkResultError) { }
            nativeCamera?.Dispose();
            nativeCamera = null;
            outOfDate = true;
            if (why != null)
            {
                nativeCameraOff = true;
                EngineLog.Engine($"smooth camera: the native display thread stopped ({why}); the presenter draws the camera between frames");
            }
            return false;
        }

        void DrawMapHud(CommandBuffer cb, VkBackBuffer b, VkImage target, VkImageView view, VkFormat format,
            int width, int height, int s, ref VkImageLayout layout)
        {
            Barrier(cb, target, layout, VkImageLayout.ColorAttachmentOptimal, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit,
                VkPipelineStageFlags2.ColorAttachmentOutputBit, VkAccessFlags2.ColorAttachmentReadBit | VkAccessFlags2.ColorAttachmentWriteBit);
            layout = VkImageLayout.ColorAttachmentOptimal;
            mapHud ??= new VkAsyncCameraHud(vk, programs, format);
            mapHud.Draw(cb, b.MapHud, view, width, height, s);
        }

        /// Through DXGI (VkDxgiTarget): the copy goes into the shared image, which the
        /// submission takes from and gives back to D3D11 (queue family EXTERNAL, the keyed mutex);
        /// D3D11 then copies and presents it. A failure restarts DXGI (or, until that works,
        /// Vulkan's swapchain stands in); the picture is not shown.
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        void ShowDxgi(VkBackBuffer b, int interval, int width, int height)
        {
            // The interval redraws between frames use (Run).
            swapInterval = interval;
            var cb = BeginSlot(out int s);
            var output = dxgi;
            if (!output.Prepare(width, height, waitIdle ??= () => vk.Queue.WaitIdle(), drawingMap, b is { HasCleanWorld: true, HasSky: true }))
            {
                DxgiFailed();
                return;
            }
            width = output.Width;
            height = output.Height;
            bool separateHud = b?.MapHud != null && b.MapFrame == b.DrawnFrame;
            VkCheck.Ok(vk.Device.PInvoke.vkResetCommandBuffer.Invoke(cb.Handle, 0), "vkResetCommandBuffer");
            var begin = new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit };
            VkCheck.Ok(vk.Device.PInvoke.vkBeginCommandBuffer.Invoke(cb.Handle, &begin), "vkBeginCommandBuffer (presenter)");
            var target = output.Image;
            // Taken from D3D11; what it held is not kept (the copy writes the whole picture).
            ExternalBarrier(cb, target, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, acquire: true,
                VkPipelineStageFlags2.None, 0, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit);
            bool native = output.NativeMap;
            NativeAsyncCamera.Frame snapshot = default;
            long guardRevision = 0;
            if (native)
            {
                if (b.MapScene.Overlay == 0) output.SetBackground(b.Background);
                snapshot = RecordNativeSnapshot(cb, b, target, width, height, output.GuardRevision, out guardRevision);
            }
            else if (drawingMap) map.Draw(cb, b, target, width, height, mapView);
            else RecordCopy(cb, b, target, width, height);
            var layout = VkImageLayout.TransferDstOptimal;
            if (separateHud && !native)
                DrawMapHud(cb, b, target, output.View, VkDxgiTarget.Format, width, height, s, ref layout);
            else if (!drawingMap && splash != null && splash.Active)
            {
                Barrier(cb, target, layout, VkImageLayout.ColorAttachmentOptimal, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit,
                    VkPipelineStageFlags2.ColorAttachmentOutputBit, VkAccessFlags2.ColorAttachmentReadBit | VkAccessFlags2.ColorAttachmentWriteBit);
                layout = VkImageLayout.ColorAttachmentOptimal;
                splash.Draw(cb, dxgi.View, VkDxgiTarget.Format, width, height, s);
            }
            else if (!drawingMap && drawLoading) layout = RecordLoading(cb, target, dxgi.View, VkDxgiTarget.Format, width, height);
            // Given back to D3D11.
            ExternalBarrier(cb, target, layout, VkImageLayout.General, acquire: false,
                VkPipelineStageFlags2.AllCommandsBit, VkAccessFlags2.TransferWriteBit | VkAccessFlags2.ColorAttachmentWriteBit, VkPipelineStageFlags2.None, 0);
            VkCheck.Ok(vk.Device.PInvoke.vkEndCommandBuffer.Invoke(cb.Handle), "vkEndCommandBuffer (presenter)");

            VkWin32KeyedMutexAcquireReleaseInfoKHR mutex;
            VkDeviceMemory memoryCell;
            nint acquireKey, releaseKey;
            int timeout;
            output.MutexInfo(&mutex, &memoryCell, &acquireKey, &releaseKey, &timeout);
            var buffer = new VkCommandBufferSubmitInfo { CommandBuffer = cb.Handle };
            var submit = new VkSubmitInfo2 { Next = &mutex, CommandBufferInfoCount = 1, CommandBufferInfos = &buffer };
            // vkQueueSubmit2's only success code is VK_SUCCESS (vk.xml); its errors throw and end
            // presenting (Failure). VK_KHR_win32_keyed_mutex does not say what happens when the
            // acquire times out. One that never completes is not known to happen; if it did, the
            // waits for the queue would freeze the game. Nothing handles it.
            vk.Queue.Submit2(new Span<VkSubmitInfo2>(&submit, 1), fences[s]);
            submitted[s] = true;
            AfterLoading(s);
            if (!output.Show(drawingMap ? 1 : interval, interval, snapshot, fences[s], guardRevision))
            {
                // No picture has ever come through: the keyed mutex's handover from Vulkan to
                // D3D11 does not work on this device (Intel UHD on driver 101.7092 timed out on
                // every one of ten starts, one D3D11CreateDevice between them failing with
                // DXGI_ERROR_DEVICE_REMOVED, before the session froze; #107). Restarting only
                // repeats that.
                if (dxgi.HandoverTimedOut) EngineLog.Engine(HandoverReport(s) + MadeUp);
                bool neverWorked = dxgi.HandoverTimedOut && !dxgiRestarts.EverPresented;
                if (neverWorked) dxgiRestarts.GiveUp();
                DxgiFailed();
                if (neverWorked)
                    EngineLog.Engine("present: DXGI has not presented a picture from Vulkan (the keyed mutex's first handover timed out): no restarts, Vulkan's swapchain from here on");
                return;
            }
            if (drawingMap && !native) AsyncCamera.Presented(b.MapGeneration, mapView);
            lastWait = output.LastWait;
            dxgiRestarts.Presented(GlTimings.Now);
        }

        /// The native display thread's handover picture (Windows: VkDxgiTarget's shared texture;
        /// Linux: VkNativeCamera's handover image), recorded into `target` in TransferDstOptimal:
        /// the frame and its sky, the HUD, the coverage reference, the guard's layers when they are
        /// newer than `shownGuard`, the hover layer and the clean history strip; async-camera.cpp's
        /// layout. Returns the frame's camera data; `guardRevision` the guard it carries.
        NativeAsyncCamera.Frame RecordNativeSnapshot(CommandBuffer cb, VkBackBuffer b, VkImage target, int width, int height, long shownGuard, out long guardRevision)
        {
            NativeAsyncCamera.Frame snapshot;
            var scene = b.MapScene;
            RecordCopy(cb, b, target, width, height);
            var grip = b.MapGrip;
            var guard = width >= 2 && height >= 2 && b.Guard != null ? b.Guard.Capture : default;
            guardRevision = guard.Revision;
            snapshot = new()
            {
                BorderLeft = b.Warning.Bounds.x, BorderBottom = b.Warning.Bounds.y,
                BorderRight = b.Warning.Bounds.z, BorderTop = b.Warning.Bounds.w, BorderStrength = b.Warning.Strength,
                GuardX = guard.Camera.X, GuardY = guard.Camera.Y, GuardSize = guard.Camera.Size,
                GameFrame = b.MapFrame, GuardFrame = guard.Frame, KeysWithoutFocus = (byte)(scene.KeysWithoutFocus ? 1 : 0),
                CameraKeys = (byte)scene.CameraKeys, InputSequence = (ushort)scene.InputSequence,
                HasSky = !b.HasSky ? 0 : b.SkyHasMaterial ? 3 : scene.Overlay != 0 ? 2 : 1,
                Generation = b.MapGeneration, Overlay = scene.Overlay, Width = width, Height = height,
                // The pointer in the game's render target, scaled to the picture (DXGI can stretch one to the other).
                HasPointer = b.HasPointer ? 1 : 0, RenderHeight = b.Height,
                MouseX = b.Mouse.x * ((float)width / b.Width), MouseY = (b.Height - 1 - b.Mouse.y) * ((float)height / b.Height),
                X = scene.Camera.X, Y = scene.Camera.Y, Size = scene.Camera.Size, DragButton = grip.Button,
                Path = mapMotion.Path, AnchorX = grip.X, AnchorY = grip.Y, Hz = AsyncCamera.RefreshHz,
                ReleaseSequence = scene.ReleaseSequence, WorldAnnotations = b.WorldAnnotations ? 1 : 0, HistoryReady = b.HistoryReady ? 1 : 0,
                MapLeft = scene.Bounds.Left, MapBottom = scene.Bounds.Bottom, MapWidth = scene.Bounds.Width, MapHeight = scene.Bounds.Height
            };
            var hud = b.MapHud;
            hud.ForTransferRead(cb);
            var layer = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 };
            var region = new VkImageBlit { SrcSubresource = layer, DstSubresource = layer };
            if (b.HasCleanWorld)
            {
                snapshot.CleanHeight = b.HasSky ? NativeAsyncCamera.HistoryRows(height) : height;
                int top = b.HasSky ? 3 * height : 0;
                for (int i = 0; i < (b.HasSky ? 2 : 1) && snapshot.CleanHeight > 0; i++)
                {
                    var clean = i == 0 ? b.CleanWorld : b.CleanReference;
                    int left = b.HasSky ? i * width : width;
                    clean.ForTransferRead(cb);
                    region.SrcOffsets[1] = new VkOffset3D(clean.Width, clean.Height, 1);
                    region.DstOffsets[0] = new VkOffset3D(left, top, 0);
                    region.DstOffsets[1] = new VkOffset3D(left + width, top + snapshot.CleanHeight, 1);
                    cb.BlitImage(clean.Image, VkImageLayout.TransferSrcOptimal, target, VkImageLayout.TransferDstOptimal,
                        new ReadOnlySpan<VkImageBlit>(&region, 1), VkFilter.Nearest);
                }
            }
            region.SrcOffsets[1] = new VkOffset3D(hud.Width, hud.Height, 1);
            region.DstOffsets[0] = new VkOffset3D(0, height, 0);
            region.DstOffsets[1] = new VkOffset3D(width, height * 2, 1);
            cb.BlitImage(hud.Image, VkImageLayout.TransferSrcOptimal, target, VkImageLayout.TransferDstOptimal,
                new ReadOnlySpan<VkImageBlit>(&region, 1), VkFilter.Nearest);
            hud.ForAttachment(cb);
            if (b.HasSky)
            {
                var sky = b.MapSky;
                sky.ForTransferRead(cb);
                // The render texture's row zero is the bottom of the camera picture.
                region.SrcOffsets[0] = new VkOffset3D(0, sky.Height, 0);
                region.SrcOffsets[1] = new VkOffset3D(sky.Width, 0, 1);
                region.DstOffsets[0] = new VkOffset3D(width, 0, 0);
                region.DstOffsets[1] = new VkOffset3D(width * 2, height, 1);
                cb.BlitImage(sky.Image, VkImageLayout.TransferSrcOptimal, target, VkImageLayout.TransferDstOptimal,
                    new ReadOnlySpan<VkImageBlit>(&region, 1), VkFilter.Nearest);
                var white = b.MapWhite;
                white.ForTransferRead(cb);
                region.DstOffsets[0] = new VkOffset3D(width, height * 2, 0);
                region.DstOffsets[1] = new VkOffset3D(width * 2, height * 3, 1);
                cb.BlitImage(white.Image, VkImageLayout.TransferSrcOptimal, target, VkImageLayout.TransferDstOptimal,
                    new ReadOnlySpan<VkImageBlit>(&region, 1), VkFilter.Nearest);
            }
            if (guardRevision != 0 && guardRevision != shownGuard)
            {
                int gw = width / 2, gh = height / 2;
                var layers = b.Guard;
                region.SrcOffsets[0] = new VkOffset3D(0, layers.Dark.Height, 0);
                region.SrcOffsets[1] = new VkOffset3D(layers.Dark.Width, 0, 1);
                int count = scene.Overlay == 0 ? 2 : 3;
                for (int i = 0; i < count; i++)
                {
                    var image = i == 0 ? layers.Dark : i == 1 ? layers.Light : layers.Sky;
                    image.ForTransferRead(cb);
                    int x = width + (i & 1) * gw, y = height + (i / 2) * gh;
                    region.DstOffsets[0] = new VkOffset3D(x, y, 0);
                    region.DstOffsets[1] = new VkOffset3D(x + gw, y + gh, 1);
                    cb.BlitImage(image.Image, VkImageLayout.TransferSrcOptimal, target, VkImageLayout.TransferDstOptimal,
                        new ReadOnlySpan<VkImageBlit>(&region, 1), VkFilter.Nearest);
                }
                snapshot.NewGuard = 1;
            }
            int leadRow = NativeAsyncCamera.LeadRow(height, b is { HasCleanWorld: true, HasSky: true });
            if (b.Lead.Frame != 0 && AsyncCamera.LeadScale > 1 && leadRow + height <= 16384 && b.LeadDark != null &&
                b.LeadLight?.Width == b.LeadDark.Width && b.LeadLight.Height == b.LeadDark.Height)
            {
                // The render textures' row zero is the bottom of the picture; scaled to the
                // picture's size as the frame is.
                region.SrcOffsets[0] = new VkOffset3D(0, b.LeadDark.Height, 0);
                region.SrcOffsets[1] = new VkOffset3D(b.LeadDark.Width, 0, 1);
                for (int i = 0; i < 2; i++)
                {
                    var image = i == 0 ? b.LeadDark : b.LeadLight;
                    image.ForTransferRead(cb);
                    region.DstOffsets[0] = new VkOffset3D(i * width, leadRow, 0);
                    region.DstOffsets[1] = new VkOffset3D((i + 1) * width, leadRow + height, 1);
                    cb.BlitImage(image.Image, VkImageLayout.TransferSrcOptimal, target, VkImageLayout.TransferDstOptimal,
                        new ReadOnlySpan<VkImageBlit>(&region, 1), VkFilter.Nearest);
                }
                snapshot.NewLead = 1;
                snapshot.LeadRow = leadRow;
                snapshot.LeadX = b.Lead.Camera.X;
                snapshot.LeadY = b.Lead.Camera.Y;
                snapshot.LeadSize = b.Lead.Camera.Size;
            }
            snapshot.Cache = AsyncCamera.WorldCache ? 1 : 0;
            if (b.HasPointer)
            {
                var box = b.PointerArea;
                int x0 = (int)MathF.Floor(box.xMin * width), y0 = (int)MathF.Floor(box.yMin * height);
                int x1 = (int)MathF.Ceiling(box.xMax * width), y1 = (int)MathF.Ceiling(box.yMax * height);
                snapshot.PointerLeft = x0; snapshot.PointerTop = y0;
                snapshot.PointerRight = x1; snapshot.PointerBottom = y1;
                if (x1 > x0 && y1 > y0)
                {
                    b.MapPointer.ForTransferRead(cb);
                    region.SrcOffsets[0] = new VkOffset3D((int)MathF.Floor(box.xMin * hud.Width), (int)MathF.Floor(box.yMin * hud.Height), 0);
                    region.SrcOffsets[1] = new VkOffset3D((int)MathF.Ceiling(box.xMax * hud.Width), (int)MathF.Ceiling(box.yMax * hud.Height), 1);
                    region.DstOffsets[0] = new VkOffset3D(x0, height * 2 + y0, 0);
                    region.DstOffsets[1] = new VkOffset3D(x1, height * 2 + y1, 1);
                    cb.BlitImage(b.MapPointer.Image, VkImageLayout.TransferSrcOptimal, target, VkImageLayout.TransferDstOptimal,
                        new ReadOnlySpan<VkImageBlit>(&region, 1), VkFilter.Nearest);
                }
                else snapshot.HasPointer = 0;
            }
            return snapshot;
        }

        /// PROTOTYPE, Linux: the copy goes into the launcher's image (VkRemoteTarget), the
        /// submission waiting for `free` and signaling `ready`, then the launcher presents it. A
        /// failure ends presenting (Failure): there is no window of the game's to fall back to.
        void ShowRemote(VkBackBuffer b, int interval, int width, int height)
        {
            // The launcher's display thread shows the map (VkNativeCamera through RemotePresent).
            if (OperatingSystem.IsLinux())
            {
                if (drawingMap && !nativeCameraOff && ShowNative(b, interval, width, height)) return;
                if (nativeCamera != null) EndNative(null);
            }
            swapInterval = interval;
            var cb = BeginSlot(out int s);
            if (!remote.Prepare(width, height, waitIdle ??= () => vk.Queue.WaitIdle()))
                throw new VulkanUnavailableException($"present: the launcher's presentation failed: {remote.Failure}");
            width = remote.Width;
            height = remote.Height;
            VkCheck.Ok(vk.Device.PInvoke.vkResetCommandBuffer.Invoke(cb.Handle, 0), "vkResetCommandBuffer");
            var begin = new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit };
            VkCheck.Ok(vk.Device.PInvoke.vkBeginCommandBuffer.Invoke(cb.Handle, &begin), "vkBeginCommandBuffer (presenter)");
            var target = remote.Image;
            ExternalBarrier(cb, target, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, acquire: true,
                VkPipelineStageFlags2.None, 0, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit);
            if (drawingMap) map.Draw(cb, b, target, width, height, mapView);
            else RecordCopy(cb, b, target, width, height);
            var layout = VkImageLayout.TransferDstOptimal;
            if (b?.MapHud != null && b.MapFrame == b.DrawnFrame)
                DrawMapHud(cb, b, target, remote.View, VkRemoteTarget.Format, width, height, s, ref layout);
            else if (splash != null && splash.Active)
            {
                Barrier(cb, target, layout, VkImageLayout.ColorAttachmentOptimal, VkPipelineStageFlags2.AllTransferBit, VkAccessFlags2.TransferWriteBit,
                    VkPipelineStageFlags2.ColorAttachmentOutputBit, VkAccessFlags2.ColorAttachmentReadBit | VkAccessFlags2.ColorAttachmentWriteBit);
                layout = VkImageLayout.ColorAttachmentOptimal;
                splash.Draw(cb, remote.View, VkRemoteTarget.Format, width, height, s);
            }
            else if (drawLoading) layout = RecordLoading(cb, target, remote.View, VkRemoteTarget.Format, width, height);
            ExternalBarrier(cb, target, layout, VkImageLayout.General, acquire: false,
                VkPipelineStageFlags2.AllCommandsBit, VkAccessFlags2.TransferWriteBit | VkAccessFlags2.ColorAttachmentWriteBit, VkPipelineStageFlags2.None, 0);
            VkCheck.Ok(vk.Device.PInvoke.vkEndCommandBuffer.Invoke(cb.Handle), "vkEndCommandBuffer (presenter)");
            bool semaphores = !remote.Ready.IsNull();
            var wait = new VkSemaphoreSubmitInfo { Semaphore = remote.Free, StageMask = VkPipelineStageFlags2.AllTransferBit };
            var signal = new VkSemaphoreSubmitInfo { Semaphore = remote.Ready, StageMask = VkPipelineStageFlags2.AllCommandsBit };
            var buffer = new VkCommandBufferSubmitInfo { CommandBuffer = cb.Handle };
            var submit = new VkSubmitInfo2
            {
                WaitSemaphoreInfoCount = semaphores ? 1 : 0, WaitSemaphoreInfos = &wait,
                CommandBufferInfoCount = 1, CommandBufferInfos = &buffer,
                SignalSemaphoreInfoCount = semaphores ? 1 : 0, SignalSemaphoreInfos = &signal,
            };
            vk.Queue.Submit2(new Span<VkSubmitInfo2>(&submit, 1), fences[s]);
            submitted[s] = true;
            AfterLoading(s);
            // Without shared semaphores, the image is complete before the launcher reads it (and
            // the launcher's copy was done before its last answer).
            if (!semaphores)
            {
                var fence = fences[s];
                VkCheck.Ok(VkFenceWait.Wait(vk, fence, "presenter: the picture before the launcher takes it", s), "vkWaitForFences (presenter)");
            }
            if (!remote.Show(interval)) throw new VulkanUnavailableException($"present: the launcher's presentation failed: {remote.Failure}");
            if (drawingMap) AsyncCamera.Presented(b.MapGeneration, mapView);
            lastWait = remote.LastWait;
        }

        /// D3D11's AcquireSync(1) timed out on the picture slot `s` submitted (#107): whether that
        /// batch, which releases key 1, had completed on the GPU then (its fence), and if not
        /// whether it does within VkDxgiSupport.LateWaitMilliseconds; then which key is free and
        /// D3D11's device-removed reason. One line per timeout.
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        string HandoverReport(int s)
        {
            var device = vk.Device.Handle;
            var fence = fences[s];
            var atTimeout = vk.Device.PInvoke.vkGetFenceStatus.Invoke(device, fence);
            var later = atTimeout == VkResult.NotReady
                ? vk.Device.PInvoke.vkWaitForFences.Invoke(device, 1, &fence, true, (nint)VkDxgiSupport.LateWaitMilliseconds * 1_000_000)
                : atTimeout;
            var (key1, key0, removed) = dxgi.ProbeAfterTimeout();
            uint t = VkDxgiTarget.MutexTimeout;
            return $"present: DXGI handover timed out (picture {dxgi.Acquires} of this swap chain{(dxgiRestarts.EverPresented ? "" : ", none presented yet")}): "
                   + $"Vulkan's batch (acquire key 0 within {t} ms, release key 1; vkQueueSubmit2 VK_SUCCESS) fence {atTimeout} at D3D11's AcquireSync(1, {t} ms) timeout, "
                   + $"{later} after; then key 1 {VkDxgiTarget.KeyResult(key1)}" + (key1 == Dxgi.S_OK ? "" : $", key 0 {VkDxgiTarget.KeyResult(key0)}")
                   + $"; D3D11 device removed reason {(removed == Dxgi.S_OK ? "S_OK (not removed)" : Dxgi.Hr(removed))}: {VkDxgiSupport.Verdict(atTimeout, later, key1, key0)}";
        }

        /// DXGI failed while running: everything it held is released, and it is restarted, or
        /// Vulkan's swapchain stands in until a restart works.
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        void DxgiFailed()
        {
            EngineLog.Engine($"present: DXGI failed: {dxgi.Failure}{MadeUp}");
            try { vk.Queue.WaitIdle(); } catch (VkResultError) { }
            dxgi.Dispose();
            dxgi = null;
            dxgiLost = true;
            outOfDate = true;
            dxgi = RestartDxgi();
        }

        /// DXGI started anew after it failed, when DxgiRestarts allows a try; null when it does
        /// not start (or may not be tried yet). Vulkan's swapchain, standing in, gives the window
        /// up first (a window has one swap chain at a time).
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        VkDxgiTarget RestartDxgi()
        {
            long now = GlTimings.Now;
            if (!dxgiRestarts.MayTry(now)) return null;
            dxgiRestarts.Tried(now);
            int tries = dxgiRestarts.Tries;
            if (!swapchain.IsNull())
            {
                vk.Queue.WaitIdle();
                mapHud?.Dispose();
                mapHud = null;
                DestroyImages();
                vk.Device.DestroySwapchainKHR(swapchain, null);
                swapchain = default;
            }
            var restarted = VkDxgiTarget.Create(vk, dxgiWindow, windowWidth, windowHeight, out string reason, out _);
            if (restarted != null)
            {
                EngineLog.Engine($"present: DXGI started again (restart {tries})");
                dxgiRestarts.Started(GlTimings.Now);
                dxgiLost = false;
                SwapchainFormat = VkDxgiTarget.Format;
                return restarted;
            }
            if (Gl.RemotePresent.On)
            {
                // The sandbox's launcher shows its own window, which Vulkan's swapchain on the
                // game's hidden one never reaches: the game presents itself from here on, as when
                // DXGI could not start.
                dxgiRestarts.GiveUp();
                EngineLog.Engine($"present: DXGI restart {tries} failed: {reason}{MadeUp}; the game presents its pictures itself from here on");
                Gl.RemotePresent.GiveUp(reason);
                outOfDate = true;
                return null;
            }
            EngineLog.Engine(!dxgiRestarts.Exhausted
                ? $"present: DXGI restart {tries} failed: {reason}{MadeUp}; Vulkan's swapchain until the next in {DxgiRestarts.DelaySeconds(tries):F0} s"
                : $"present: DXGI restart {tries} failed: {reason}{MadeUp}; no more tries: Vulkan's swapchain from here on");
            outOfDate = true;
            return null;
        }

        /// An ownership transfer of `image` from (`acquire`) or to D3D11 (queue family EXTERNAL),
        /// with a layout change.
        void ExternalBarrier(CommandBuffer cb, VkImage image, VkImageLayout from, VkImageLayout to, bool acquire,
            VkPipelineStageFlags2 srcStage, VkAccessFlags2 srcAccess, VkPipelineStageFlags2 dstStage, VkAccessFlags2 dstAccess)
        {
            var barrier = new VkImageMemoryBarrier2
            {
                SrcStageMask = srcStage, SrcAccessMask = srcAccess, DstStageMask = dstStage, DstAccessMask = dstAccess,
                OldLayout = from, NewLayout = to,
                SrcQueueFamilyIndex = acquire ? VK.QUEUE_FAMILY_EXTERNAL : vk.QueueFamily,
                DstQueueFamilyIndex = acquire ? vk.QueueFamily : VK.QUEUE_FAMILY_EXTERNAL,
                Image = image,
                SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 },
            };
            var dependency = new VkDependencyInfo { ImageMemoryBarrierCount = 1, ImageMemoryBarriers = &barrier };
            cb.PipelineBarrier2(dependency);
        }

        internal static void Barrier(CommandBuffer cb, VkImage image, VkImageLayout from, VkImageLayout to, VkPipelineStageFlags2 srcStage, VkAccessFlags2 srcAccess,
            VkPipelineStageFlags2 dstStage, VkAccessFlags2 dstAccess)
        {
            var barrier = new VkImageMemoryBarrier2
            {
                SrcStageMask = srcStage, SrcAccessMask = srcAccess, DstStageMask = dstStage, DstAccessMask = dstAccess,
                OldLayout = from == VkImageLayout.PresentSrcKHR ? VkImageLayout.Undefined : from, NewLayout = to,
                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED, DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                Image = image,
                SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 },
            };
            var dependency = new VkDependencyInfo { ImageMemoryBarrierCount = 1, ImageMemoryBarriers = &barrier };
            cb.PipelineBarrier2(dependency);
        }

        VkPresentModeKHR ModeFor(int interval)
        {
            if (interval > 0) return VkPresentModeKHR.FifoKHR;
            if (Array.IndexOf(presentModes, VkPresentModeKHR.ImmediateKHR) >= 0) return VkPresentModeKHR.ImmediateKHR;
            if (Array.IndexOf(presentModes, VkPresentModeKHR.MailboxKHR) >= 0) return VkPresentModeKHR.MailboxKHR;
            return VkPresentModeKHR.FifoKHR;
        }

        /// Recreate on the presenter thread: a creation that fails (the driver out of memory
        /// during a resize would be one; none has been seen) leaves no swapchain and is tried again
        /// after a delay (0.1 s, doubling to 2 s; frames meanwhile are not shown); after
        /// RecreateAttempts failures in a row spanning RecreateGiveUp seconds, or for a failure that
        /// cannot pass (a lost surface, a format that takes no copies), it is thrown and presenting
        /// ends (Failure).
        bool TryRecreate(int width, int height, int interval)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (recreateFailures > 0 && now < nextRecreate) return false; // backing off: the frame is not shown
            try
            {
                if (OutOfMemoryRecreates > 0)
                {
                    OutOfMemoryRecreates--;
                    outOfDate = true;
                    throw new VkResultError(VkResult.ErrorOutOfDeviceMemory, "ONI_VULKAN_FAIL=present-oom-after (a test of a swapchain out of memory)");
                }
                Recreate(width, height, interval);
                if (recreateFailures > 0) EngineLog.Engine($"vulkan: the swapchain was made after {recreateFailures} failed attempt(s)");
                recreateFailures = 0;
                return true;
            }
            // What Recreate's calls can return that may pass (vk.xml's error codes of
            // vkCreateSwapchainKHR, the surface queries and vkGetSwapchainImagesKHR): out of host
            // or device memory, a window still held by another swap chain, and, for
            // vkCreateSwapchainKHR, VK_ERROR_INITIALIZATION_FAILED (an object's initialization
            // "could not be completed for implementation-specific reasons", the specification's
            // general definition). None of them returns VK_ERROR_OUT_OF_DATE_KHR.
            catch (VkResultError e) when (e.Result is VkResult.ErrorOutOfHostMemory or VkResult.ErrorOutOfDeviceMemory
                or VkResult.ErrorNativeWindowInUseKHR or VkResult.ErrorInitializationFailed)
            {
                if (recreateFailures++ == 0) firstFailure = now;
                // Given up only after both RecreateAttempts tries and RecreateGiveUp seconds, so a
                // burst of failures (a resize while memory is short) has time to pass.
                if (recreateFailures >= RecreateAttempts && now - firstFailure > RecreateGiveUp * System.Diagnostics.Stopwatch.Frequency) throw;
                double delay = Math.Min(MaxBackoff, 0.1 * Math.Pow(2, recreateFailures - 1));
                nextRecreate = now + (long)(delay * System.Diagnostics.Stopwatch.Frequency);
                EngineLog.Engine($"vulkan: the swapchain could not be made ({e.Result}); trying again in {delay * 1000:F0} ms");
                outOfDate = true;
                return false;
            }
        }

        long firstFailure, nextRecreate;
        const double MaxBackoff = 2, RecreateGiveUp = 10;

        /// Test hook (present-oom-after:N): swapchain creations still to fail as out of memory.
        public volatile int OutOfMemoryRecreates;

        /// (Re)makes the swapchain for the window's size and the swap interval; leaves it null
        /// while the window is minimized.
        void Recreate(int width, int height, int interval)
        {
            if (FailNextRecreate)
            {
                FailNextRecreate = false;
                throw new VkResultError(VkResult.ErrorSurfaceLostKHR, "ONI_VULKAN_FAIL=present (a test of a presenter failure)");
            }
            bool force = outOfDate;
            outOfDate = false;
            swapInterval = interval;
            var caps = vk.Physical.GetSurfaceCapabilitiesKHR(surface);
            var size = caps.CurrentExtent.Width != -1 ? caps.CurrentExtent : new VkExtent2D(width, height);
            size = new VkExtent2D(Math.Clamp(size.Width, caps.MinImageExtent.Width, Math.Max(caps.MinImageExtent.Width, caps.MaxImageExtent.Width)),
                Math.Clamp(size.Height, caps.MinImageExtent.Height, Math.Max(caps.MinImageExtent.Height, caps.MaxImageExtent.Height)));
            var mode = ModeFor(interval);
            if (!swapchain.IsNull() && size.Width == extent.Width && size.Height == extent.Height && mode == presentMode && !force && size.Width > 0) return;
            // Minimized and already without a swapchain: nothing to wait for or release.
            if (swapchain.IsNull() && (size.Width == 0 || size.Height == 0))
            {
                extent = size;
                return;
            }
            // The images about to be replaced may still be read by submitted work.
            vk.Queue.WaitIdle();
            var old = swapchain;
            swapchain = default;
            DestroyImages();
            if (size.Width == 0 || size.Height == 0)
            {
                if (!old.IsNull()) vk.Device.DestroySwapchainKHR(old, null);
                extent = size;
                return;
            }
            int formatCount = vk.Physical.GetSurfaceFormatsKHR_Count(surface);
            var formats = new VkSurfaceFormatKHR[formatCount];
            vk.Physical.GetSurfaceFormatsKHR_Write(surface, formats);
            // Gamma color space: the frame's values go to the display as they are, as OpenGL's
            // default framebuffer (no sRGB encoding).
            var chosen = formats[0];
            foreach (var f in formats)
                if (f.ColorSpace == VkColorSpaceKHR.SRGBNonlinearKHR && f.Format is VkFormat.B8G8R8A8UNorm or VkFormat.R8G8B8A8UNorm) { chosen = f; break; }
            var features = vk.Physical.GetFormatProperties(chosen.Format).OptimalTilingFeatures;
            if ((features & VkFormatFeatureFlags.BlitDstBit) == 0 || (caps.SupportedUsageFlags & VkImageUsageFlags.TransferDstBit) == 0)
                throw new VulkanUnavailableException($"the window's swapchain format {chosen.Format} takes no copies");
            int count = Math.Max(caps.MinImageCount, 3);
            if (caps.MaxImageCount > 0) count = Math.Min(count, caps.MaxImageCount);
            var composite = (caps.SupportedCompositeAlpha & VkCompositeAlphaFlagsKHR.OpaqueBitKHR) != 0 ? VkCompositeAlphaFlagsKHR.OpaqueBitKHR
                : (VkCompositeAlphaFlagsKHR)((int)caps.SupportedCompositeAlpha & -(int)caps.SupportedCompositeAlpha);
            try
            {
                swapchain = vk.Device.CreateSwapchainKHR(new VkSwapchainCreateInfoKHR
                {
                    Surface = surface, MinImageCount = count, ImageFormat = chosen.Format, ImageColorSpace = chosen.ColorSpace, ImageExtent = size,
                    ImageArrayLayers = 1, ImageUsage = VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.TransferDstBit,
                    ImageSharingMode = VkSharingMode.Exclusive, PreTransform = caps.CurrentTransform, CompositeAlpha = composite,
                    PresentMode = mode, Clipped = true, OldSwapchain = old,
                }, null);
            }
            finally
            {
                // The old swapchain is retired even when the new one could not be made.
                if (!old.IsNull()) vk.Device.DestroySwapchainKHR(old, null);
            }
            if (SwapchainFormat != chosen.Format)
            {
                mapHud?.Dispose();
                mapHud = null;
            }
            SwapchainFormat = chosen.Format;
            extent = size;
            presentMode = mode;
            int n = vk.Device.GetSwapchainImagesKHR_Count(swapchain);
            images = new VkImage[n];
            vk.Device.GetSwapchainImagesKHR_Write(swapchain, images);
            views = new VkImageView[n];
            renderDone = new VkSemaphore[n];
            imageLayouts = new VkImageLayout[n];
            for (int i = 0; i < n; i++)
            {
                views[i] = vk.Device.CreateImageView(new VkImageViewCreateInfo
                {
                    Image = images[i], ViewType = VkImageViewType._2D, Format = chosen.Format,
                    SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 },
                }, null);
                renderDone[i] = vk.Device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
            }
            EngineLog.Engine($"vulkan: swapchain {size.Width}x{size.Height} {chosen.Format}, {n} images, {mode}");
        }

        void DestroyImages()
        {
            foreach (var v in views) vk.Device.DestroyImageView(v, null);
            foreach (var s in renderDone) vk.Device.DestroySemaphore(s, null);
            views = Array.Empty<VkImageView>();
            renderDone = Array.Empty<VkSemaphore>();
            images = Array.Empty<VkImage>();
        }

        /// Test hook (ONI_VULKAN_FAIL=present-after:N, VkDevice): the next swapchain creation
        /// fails as on a lost surface.
        public volatile bool FailNextRecreate;

        /// The player quits: presents what was handed over and stops the thread, the queue idle
        /// after. Its objects, the swapchain and the back buffers are left to the process's end.
        public void StopForQuit()
        {
            if (disposed) return;
            disposed = true;
            StopThread();
        }

        void StopThread()
        {
            if (thread != null)
            {
                lock (gate)
                {
                    stopping = true;
                    Monitor.PulseAll(gate);
                }
                thread.Join();
            }
            Presented.Stop();
            try { vk.Queue.WaitIdle(); } catch (VkResultError) { }
            // The display thread presents nothing more (it gave the surface back).
            if (OperatingSystem.IsLinux() && nativeCamera != null) EndNative(null);
        }

        /// Presents what was handed over, stops the thread and releases its objects and the
        /// back buffers (the device is idle after). Safe to call again.
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            StopThread();
            if (ownsSplash) splash?.Dispose();
            map?.Dispose();
            mapHud?.Dispose();
            captureHud?.Dispose();
            if (OperatingSystem.IsWindows()) dxgi?.Dispose();
            dxgi = null;
            remote?.Dispose();
            remote = null;
            DestroyImages();
            if (!swapchain.IsNull()) vk.Device.DestroySwapchainKHR(swapchain, null);
            swapchain = default;
            for (int i = 0; i < Slots; i++)
            {
                if (!fences[i].IsNull()) vk.Device.DestroyFence(fences[i], null);
                if (!acquired[i].IsNull()) vk.Device.DestroySemaphore(acquired[i], null);
            }
            if (!pool.IsNull()) vk.Device.DestroyCommandPool(pool, null);
            foreach (var b in buffers)
            {
                b.Color?.Destroy(vk);
                b.MapHud?.Destroy(vk);
                b.MapPointer?.Destroy(vk);
                b.Composed?.Destroy(vk);
                b.MapSky?.Destroy(vk);
                b.MapWhite?.Destroy(vk);
                b.CleanWorld?.Destroy(vk);
                b.CleanReference?.Destroy(vk);
                b.LeadDark?.Destroy(vk);
                b.LeadLight?.Destroy(vk);
                b.Depth?.Destroy(vk);
                b.Color = b.Depth = null;
            }
            if (guardPool != null)
                foreach (var layers in guardPool) layers?.Destroy(vk);
        }
    }
}
