using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Brutal.VulkanApi;
using OniMoono.Desktop.D3d11;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;

namespace OniMoono.Desktop.Vulkan
{
    /// Linux: the async camera's display thread (src/OniMoono.NativeHost/async_camera_linux.c,
    /// in Moono's own OniMoono executable): a Vulkan device of its own on the game's GPU, which
    /// owns the window's swapchain while it runs and shows every picture, moved between game
    /// frames even while the game's managed threads are suspended (docs/tweaks/async-camera.md).
    ///
    /// Each game frame the presenter copies the frame's layers into the handover image (made by
    /// the native side, imported here by opaque descriptor, as VkRemoteTarget imports the
    /// launcher's): Acquire before the submission that writes it, the submission's fence waited
    /// on, then HandOver with the frame's camera data. The waits are on the CPU, as lavapipe has
    /// no external semaphores; none of them takes a lock a suspended thread could hold (the
    /// native side's mutex is only ever held inside its own calls).
    [SupportedOSPlatform("linux")]
    internal sealed unsafe class VkNativeCamera : IDisposable
    {
        const string Abi = "Moono camera C API (async_camera_linux.c), found through GetMainProgramHandle";

        [NotNative(Abi), StructLayout(LayoutKind.Sequential)]
        struct StartInfo
        {
            public int Size, FrameSize, ViewSize, QueueFamily;
            public nint Instance, Physical;
            public ulong Surface, X11Window;
        }

        [NotNative(Abi), StructLayout(LayoutKind.Sequential)]
        struct Target
        {
            public int Fd, Width, Height, MemoryType;
            public ulong AllocationSize;
            public int Serial, Pad;
        }

        [NotNative(Abi), StructLayout(LayoutKind.Sequential)]
        struct View
        {
            public int Generation;
            public float Left, Bottom, Width, Height;
            public float SourceLeft, SourceBottom, SourceWidth, SourceHeight;
        }

        /// The exports, or null when this OniMoono has none (the SDK's apphost).
        [NotNative(Abi)]
        sealed class Api
        {
            [NotNative(Abi)] public delegate* unmanaged<StartInfo*, nint> Start;
            [NotNative(Abi)] public delegate* unmanaged<byte*> Why;
            [NotNative(Abi)] public delegate* unmanaged<nint, int> Pointer;
            [NotNative(Abi)] public delegate* unmanaged<nint, int, int, Target*, int> Target;
            [NotNative(Abi)] public delegate* unmanaged<nint, int> Acquire;
            [NotNative(Abi)] public delegate* unmanaged<nint, NativeAsyncCamera.Frame*, int> HandOver;
            [NotNative(Abi)] public delegate* unmanaged<nint, byte*, int, int, int> Warning;
            [NotNative(Abi)] public delegate* unmanaged<nint, byte*, int, int, int> Background;
            [NotNative(Abi)] public delegate* unmanaged<nint, void> Stop;
            [NotNative(Abi)] public delegate* unmanaged<nint, int> Failed;
            [NotNative(Abi)] public delegate* unmanaged<nint, NativeAsyncCamera.Stats*, void> Stats;
            [NotNative(Abi)] public delegate* unmanaged<nint, CameraMotionReport*, void> Motion;
            [NotNative(Abi)] public delegate* unmanaged<nint, int> DisplayTimed;
            [NotNative(Abi)] public delegate* unmanaged<View*, void> Read;
        }

        static Api api;
        static bool resolved;

        static Api Resolve(out string why)
        {
            why = null;
            if (resolved) { why = api == null ? "this OniMoono has no display thread" : null; return api; }
            resolved = true;
            var exe = NativeLibrary.GetMainProgramHandle();
            nint Get(string name) => NativeLibrary.TryGetExport(exe, name, out var p) ? p : 0;
            string[] names = ["moono_camera_start", "moono_camera_why", "moono_camera_pointer", "moono_camera_target", "moono_camera_acquire",
                "moono_camera_handover", "moono_camera_warning", "moono_camera_background", "moono_camera_stop", "moono_camera_failed",
                "moono_camera_stats", "moono_camera_motion", "moono_camera_display_timed", "moono_camera_read"];
            var found = new nint[names.Length];
            for (int i = 0; i < names.Length; i++)
                if ((found[i] = Get(names[i])) == 0) { why = "this OniMoono has no display thread (not Moono's own executable)"; return null; }
            api = new Api
            {
                Start = (delegate* unmanaged<StartInfo*, nint>)found[0], Why = (delegate* unmanaged<byte*>)found[1],
                Pointer = (delegate* unmanaged<nint, int>)found[2], Target = (delegate* unmanaged<nint, int, int, Target*, int>)found[3],
                Acquire = (delegate* unmanaged<nint, int>)found[4], HandOver = (delegate* unmanaged<nint, NativeAsyncCamera.Frame*, int>)found[5],
                Warning = (delegate* unmanaged<nint, byte*, int, int, int>)found[6], Background = (delegate* unmanaged<nint, byte*, int, int, int>)found[7],
                Stop = (delegate* unmanaged<nint, void>)found[8], Failed = (delegate* unmanaged<nint, int>)found[9],
                Stats = (delegate* unmanaged<nint, NativeAsyncCamera.Stats*, void>)found[10], Motion = (delegate* unmanaged<nint, CameraMotionReport*, void>)found[11],
                DisplayTimed = (delegate* unmanaged<nint, int>)found[12], Read = (delegate* unmanaged<View*, void>)found[13],
            };
            return api;
        }

        /// In the sandbox the presenter stays the managed one (the launcher-side design is later).
        static bool Sandboxed()
        {
            if (!NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "moono_sandbox_applied", out var applied)) return false;
            byte one;
            return ((delegate* unmanaged<byte*, int, int>)applied)(&one, 1) != 0;
        }

        readonly VkContext vk;
        nint handle;
        VkImage image;
        VkDeviceMemory memory;
        int serial, capacityWidth, capacityHeight;
        AsyncCamera.Overview background;
        byte[] warningPixels;
        long reported;

        public VkImage Image => image;
        public long GuardRevision { get; set; }
        public bool Failed => handle == 0 || api.Failed(handle) != 0;

        VkNativeCamera(VkContext vk) => this.vk = vk;

        /// Starts the display thread on the window's surface (the presenter has given its own
        /// swapchain up); null, with `why`, when it can't, and the presenter keeps presenting.
        public static VkNativeCamera Start(VkContext vk, VkSurfaceKHR surface, ulong x11Window, out string why)
        {
            // ONI_ASYNC_CAMERA_THREAD: 0 keeps the presenter's camera, 1 starts the thread on a
            // software device too (docs/tweaks/async-camera.md, "Tests").
            string forced = Environment.GetEnvironmentVariable("ONI_ASYNC_CAMERA_THREAD");
            if (forced == "0") { why = "ONI_ASYNC_CAMERA_THREAD=0"; return null; }
            // On llvmpipe the layers the game renders for the thread (the clean world, the HUD,
            // the sky; twice the draws) and its passes take the game's cores: frames took 350 ms
            // in place of 160 on a test lane.
            if (vk.Properties.DeviceType == VkPhysicalDeviceType.Cpu && forced != "1") { why = "a software device"; return null; }
            if (Resolve(out why) is not { } a) return null;
            if (Sandboxed()) { why = "the sandbox keeps the presenter's own swapchain"; return null; }
            if (!vk.ExternalFd) { why = "the device has no VK_KHR_external_memory_fd"; return null; }
            var info = new StartInfo
            {
                Size = sizeof(StartInfo), FrameSize = sizeof(NativeAsyncCamera.Frame), ViewSize = sizeof(View), QueueFamily = vk.QueueFamily,
                Instance = vk.Instance.Handle.VkHandle, Physical = vk.Physical.VkHandle, Surface = (ulong)surface.VkHandle, X11Window = x11Window,
            };
            nint h = a.Start(&info);
            if (h == 0) { why = Marshal.PtrToStringUTF8((nint)a.Why()); return null; }
            var camera = new VkNativeCamera(vk) { handle = h };
            AsyncCamera.NativeView = Read;
            EngineLog.Engine($"async camera: native display thread (a Vulkan device of its own; pointer {(a.Pointer(h) != 0 ? "from X11" : "from game frames only")}; " +
                $"refreshes {(a.DisplayTimed(h) != 0 ? "from VK_GOOGLE_display_timing" : "from present times")})");
            return camera;
        }

        static (int, AsyncCamera.Area, AsyncCamera.Area) Read()
        {
            View v;
            api.Read(&v);
            return (v.Generation, new(v.Left, v.Bottom, v.Width, v.Height), new(v.SourceLeft, v.SourceBottom, v.SourceWidth, v.SourceHeight));
        }

        /// The handover image at least `w` x `h`, imported anew when the native side made a new
        /// one (`idle` first: no submission of the presenter's still writes the old one).
        public bool Prepare(int w, int h, Action idle, out string why)
        {
            why = null;
            if (w <= capacityWidth && h <= capacityHeight && !image.IsNull()) return true;
            idle();
            Target t;
            if (api.Target(handle, Math.Max(w, capacityWidth), Math.Max(h, capacityHeight), &t) == 0) { why = "the native side's handover image"; return false; }
            if (t.Fd < 0 && t.Serial == serial && !image.IsNull()) return true;
            Release();
            try { return Import(t, out why); }
            finally { if (t.Fd >= 0) CloseFd(t.Fd); }
        }

        bool Import(Target t, out string why)
        {
            why = null;
            var device = vk.Device.Handle;
            var external = new VkExternalMemoryImageCreateInfo { HandleTypes = VkExternalMemoryHandleTypeFlags.OpaqueFdBit };
            var info = new VkImageCreateInfo
            {
                Next = &external, ImageType = VkImageType._2D, Format = VkFormat.R8G8B8A8UNorm, Extent = new VkExtent3D(t.Width, t.Height, 1),
                MipLevels = 1, ArrayLayers = 1, Samples = VkSampleCountFlags._1Bit, Tiling = VkImageTiling.Optimal,
                Usage = VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.SampledBit,
                SharingMode = VkSharingMode.Exclusive, InitialLayout = VkImageLayout.Undefined,
            };
            VkImage img;
            var r = vk.Device.PInvoke.vkCreateImage.Invoke(device, &info, null, &img);
            if (r != VkResult.Success) { why = $"vkCreateImage (handover) failed ({r})"; return false; }
            image = img;
            var requirementsInfo = new VkImageMemoryRequirementsInfo2 { Image = image };
            var requirements = new VkMemoryRequirements2();
            vk.Device.PInvoke.vkGetImageMemoryRequirements2.Invoke(device, &requirementsInfo, &requirements);
            if (((uint)requirements.MemoryRequirements.MemoryTypeBits & (1u << t.MemoryType)) == 0 || t.AllocationSize < (ulong)(long)requirements.MemoryRequirements.Size)
            { why = $"the handover memory (type {t.MemoryType}, {t.AllocationSize} bytes) does not fit the image"; return false; }
            var dedicated = new VkMemoryDedicatedAllocateInfo { Image = image };
            var import = new VkImportMemoryFdInfoKHR { Next = &dedicated, HandleType = VkExternalMemoryHandleTypeFlags.OpaqueFdBit, Fd = t.Fd };
            var allocate = new VkMemoryAllocateInfo { Next = &import, AllocationSize = (Brutal.ByteSize64)(long)t.AllocationSize, MemoryTypeIndex = t.MemoryType };
            VkDeviceMemory mem;
            r = vk.Device.PInvoke.vkAllocateMemory.Invoke(device, &allocate, null, &mem);
            if (r != VkResult.Success) { why = $"vkAllocateMemory (import of the handover image) failed ({r})"; return false; }
            memory = mem;
            // Imported, the descriptor belongs to the driver now.
            t.Fd = -1;
            r = vk.Device.PInvoke.vkBindImageMemory.Invoke(device, image, memory, default);
            if (r != VkResult.Success) { why = $"vkBindImageMemory (handover) failed ({r})"; return false; }
            capacityWidth = t.Width;
            capacityHeight = t.Height;
            serial = t.Serial;
            return true;
        }

        /// Before the submission that writes the handover image.
        public bool Acquire() => api.Acquire(handle) != 0;

        /// After that submission completed.
        public bool HandOver(in NativeAsyncCamera.Frame frame)
        {
            fixed (NativeAsyncCamera.Frame* f = &frame) return api.HandOver(handle, f) != 0;
        }

        /// The colony's photograph and the border's artwork (VkDxgiTarget.SetBackground's).
        public void SetBackground(AsyncCamera.Overview next)
        {
            var pattern = AsyncCamera.WarningPattern;
            bool terrainChanged = !ReferenceEquals(next, background);
            if (pattern.Pixels != null && (terrainChanged || !ReferenceEquals(warningPixels, pattern.Pixels)))
            {
                fixed (byte* mask = pattern.Pixels) api.Warning(handle, mask, pattern.Width, pattern.Height);
                warningPixels = pattern.Pixels;
            }
            if (!terrainChanged) return;
            if (next?.Pixels != null)
                fixed (byte* p = next.Pixels) api.Background(handle, p, next.Width, next.Height);
            background = next;
        }

        /// With --frame-stats, every 5 s: the pictures as VkDxgiTarget.ReportCamera logs them,
        /// and the motion-only smoothness lines (CameraMotion).
        public void Report()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (reported == 0) { NativeAsyncCamera.Stats s0; api.Stats(handle, &s0); CameraMotionReport m0; api.Motion(handle, &m0); reported = now; return; }
            double seconds = (now - reported) / (double)System.Diagnostics.Stopwatch.Frequency;
            if (seconds < 5) return;
            reported = now;
            NativeAsyncCamera.Stats s;
            api.Stats(handle, &s);
            EngineLog.Engine($"async camera: native display, last {seconds:0.0} s: {s.Presents} pictures, {s.Moved} moved; " +
                $"longest wait for a game picture {s.LongestGap * 1000:0} ms, {s.MovedInLongestGap} moved pictures in it");
            CameraMotionReport m;
            api.Motion(handle, &m);
            CameraMotion.Log(m, seconds);
        }

        void Release()
        {
            if (!image.IsNull()) vk.Device.DestroyImage(image, null);
            if (!memory.IsNull()) vk.Device.FreeMemory(memory, null);
            image = default;
            memory = default;
            capacityWidth = capacityHeight = 0;
        }

        [NotNative("a Linux library (libc), not in the Windows SDK")]
        [DllImport("libc", EntryPoint = "close")] static extern int CloseFd(int fd);

        /// Stops the thread (it gives the swapchain up) and releases the import. The caller has
        /// waited for its queue to be idle.
        public void Dispose()
        {
            if (handle != 0) api.Stop(handle);
            handle = 0;
            AsyncCamera.NativeView = null;
            Release();
        }
    }
}
