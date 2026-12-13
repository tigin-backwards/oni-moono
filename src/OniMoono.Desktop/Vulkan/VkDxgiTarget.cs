using OniMoono.Engine.Rendering;
using System;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Win32;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;

namespace OniMoono.Desktop.Vulkan
{
    /// Windows, Vulkan: the presenter's picture goes to the screen through DxgiSwapChain, as the
    /// original's does, instead of a VkSwapchainKHR (which the driver may layer on DXGI as it
    /// likes; Windows then cannot tell the game is SDR). ARCHITECTURE §3.5, "Presentation on
    /// Windows".
    ///
    /// The picture is a D3D11 texture of ours made with an NT handle and a keyed mutex, imported
    /// as a Vulkan image (VK_KHR_external_memory_win32, a dedicated allocation). The presenter's
    /// submission that fills it acquires the mutex with key 0 and releases it with key 1
    /// (VK_KHR_win32_keyed_mutex); D3D11 then acquires key 1, copies it into the swap chain's back
    /// buffer and releases key 0 before presenting. The mutex orders the two APIs' GPU work both
    /// ways. D3D11's AcquireSync may hold the presenter thread until Vulkan's release (Microsoft:
    /// the calling CPU thread stalls while another device owns the surface); no other CPU wait
    /// stands between them. Vulkan's and D3D11's images are both stored top row
    /// first: no flip. The texture is made again only when the window outgrows it.
    ///
    /// Threads: made on the thread that makes the presenter, then used and released by the
    /// presenter thread alone.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal sealed unsafe class VkDxgiTarget : IDisposable
    {
        const uint MutexTimeoutMilliseconds = 1000;

        readonly VkContext vk;
        readonly IntPtr hwnd;
        DxgiSwapChain chain;
        // The shared texture and its keyed mutex (one COM reference each, released once).
        void* shared, keyedMutex;
        // Its Vulkan import.
        VkImage image;
        VkDeviceMemory memory;
        VkImageView view;
        int capacityWidth, capacityHeight, acquires, imports;
        string failure;
        // The shared texture holds the picture last presented (a Show went through since it was
        // made, and the swap chain has kept its size): a repeat can show it again.
        bool holdsPicture;

        public VkImage Image => image;
        public VkImageView View => view;
        public VkDeviceMemory Memory => memory;
        public const VkFormat Format = VkFormat.R8G8B8A8UNorm;
        public int Width => remote ? remoteWidth : chain.Width;
        public int Height => remote ? remoteHeight : chain.Height;
        public long AdapterLuid => remote ? vk.Luid : chain?.AdapterLuid ?? 0;
        public string Failure => failure ?? chain?.Failure;
        public long LastWait => remote ? remoteLastWait : chain?.LastWait ?? 0;

        // PROTOTYPE (RemotePresent): the launcher makes the texture and presents it; no D3D11 here.
        readonly bool remote = RemotePresent.On;
        int remoteWidth, remoteHeight;
        long remoteLastWait;

        /// Show failed because D3D11's AcquireSync(1) timed out: Vulkan's release of the picture
        /// did not reach D3D11 within MutexTimeoutMilliseconds.
        public bool HandoverTimedOut { get; private set; }

        /// The next picture waits for one more to retire first (DxgiSwapChain.HoldBack).
        public void HoldBack() { if (!remote) chain?.HoldBack(); }

        VkDxgiTarget(VkContext vk, IntPtr hwnd)
        {
            this.vk = vk;
            this.hwnd = hwnd;
        }

        /// The target for window `hwnd`, for a first picture of `width` x `height`; null, with the
        /// reason, when any step fails (what was made is released; the device is idle).
        public static VkDxgiTarget Create(VkContext vk, IntPtr hwnd, int width, int height, out string reason, out bool windowTouched)
        {
            var target = new VkDxgiTarget(vk, hwnd);
            try
            {
                reason = target.Start(Math.Max(1, width), Math.Max(1, height));
            }
            catch (Exception e) when (e is VkResultError or DllNotFoundException or EntryPointNotFoundException)
            {
                reason = $"{e.GetType().Name}: {e.Message}";
            }
            windowTouched = target.chain?.WindowTouched ?? false;
            if (reason == null) return target;
            target.Dispose();
            return null;
        }

        string Start(int w, int h)
        {
            if (DxgiSwapChain.RestartRefused) return "a restart that fails";
            DxgiWindowReport.NoteModulesBeforeDxgi();
            if (!vk.DxgiInterop) return VkDxgiSupport.MissingExtensions(vk.ExternalMemoryWin32, vk.Win32KeyedMutex) ?? "the Vulkan device was made without the interop extensions";
            if (DxgiSwapChain.Faulty("adapter") || vk.Luid == 0) return "the Vulkan device gives no LUID to find its DXGI adapter by";
            if (!Importable(out string why)) return why;
            if (remote)
            {
                remoteWidth = w;
                remoteHeight = h;
                if (!MakeShared(w, h)) return Failure;
                EngineLog.Engine($"present: the launcher presents the game's pictures (shared texture {capacityWidth}x{capacityHeight} made by the launcher, imported by NT handle, keyed mutex)");
                return null;
            }
            // The device and the import first, the swap chain last: once the window has had one,
            // the device's own presentation is not reliably shown on it.
            chain = DxgiSwapChain.Open(vk.Luid, out string reason, AsyncCamera.Requested);
            if (chain == null) return reason;
            chain.Sharing = "the swap chain's D3D11 device shares its texture with Vulkan by an NT handle and a keyed mutex (no OpenGL interop)";
            if (!MakeShared(w, h)) return Failure;
            reason = chain.AttachWindow(hwnd, w, h);
            if (reason != null) return reason;
            EngineLog.Engine(chain.Describe("the Vulkan device's LUID", $"shared texture {capacityWidth}x{capacityHeight} (VK_KHR_external_memory_win32, keyed mutex)"));
            return null;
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
            Usage = VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.ColorAttachmentBit,
            SharingMode = VkSharingMode.Exclusive,
            InitialLayout = VkImageLayout.Undefined,
        };

        /// The driver can import a D3D11 texture as such an image (VkDxgiSupport.NotImportable).
        bool Importable(out string why)
        {
            var external = new VkPhysicalDeviceExternalImageFormatInfo { HandleType = VkDxgiSupport.HandleType };
            var info = new VkPhysicalDeviceImageFormatInfo2
            {
                Next = &external, Format = Format, Type = VkImageType._2D, Tiling = VkImageTiling.Optimal,
                Usage = VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.ColorAttachmentBit,
            };
            var externalProps = new VkExternalImageFormatProperties();
            var props = new VkImageFormatProperties2 { Next = &externalProps };
            var r = vk.Instance.PInvoke.vkGetPhysicalDeviceImageFormatProperties2.Invoke(vk.Physical.Handle, &info, &props);
            externalMemory = externalProps.ExternalMemoryProperties;
            why = VkDxgiSupport.NotImportable(r, externalMemory);
            return why == null;
        }

        // The external image-format query's answer (Importable), for the import's log line.
        VkExternalMemoryProperties externalMemory;
        // The import's log line went out (once per session).
        static bool importDescribed;

        public bool Fail(string reason)
        {
            failure ??= reason;
            return false;
        }

        /// The shared texture, at least `w` x `h`, and its Vulkan import, made anew when the one
        /// there is smaller. The caller has made sure no submitted work still uses the old one.
        bool MakeShared(int w, int h)
        {
            holdsPicture = false;
            ReleaseShared();
            capacityWidth = capacityWidth == 0 ? w : Dxgi.Capacity(capacityWidth, w);
            capacityHeight = capacityHeight == 0 ? h : Dxgi.Capacity(capacityHeight, h);
            if (remote)
            {
                IntPtr remoteHandle = RemotePresent.Presenter.Texture(vk.Luid, capacityWidth, capacityHeight, out string reason);
                if (remoteHandle == IntPtr.Zero) return Fail($"the launcher's shared texture: {reason}");
                try { return Import(remoteHandle); }
                finally { Dxgi.CloseHandle(remoteHandle); }
            }
            var desc = new Dxgi.Texture2DDesc
            {
                Width = (uint)capacityWidth, Height = (uint)capacityHeight, MipLevels = 1, ArraySize = 1, Format = Dxgi.FormatR8G8B8A8Unorm,
                SampleCount = 1, BindFlags = Dxgi.BindRenderTarget | Dxgi.BindShaderResource,
                MiscFlags = Dxgi.MiscSharedNtHandle | Dxgi.MiscSharedKeyedMutex,
            };
            void* t;
            int hr = Dxgi.CreateTexture2D(chain.Device, &desc, &t);
            if (Dxgi.Failed(hr)) return Fail($"CreateTexture2D {capacityWidth}x{capacityHeight} (shared) failed ({Dxgi.Hr(hr)}{chain.DeviceState(hr)})");
            shared = t;
            void* m;
            hr = Dxgi.QueryInterface(shared, Dxgi.IIDKeyedMutex, &m);
            if (Dxgi.Failed(hr)) return Fail($"no IDXGIKeyedMutex ({Dxgi.Hr(hr)})");
            keyedMutex = m;
            void* resource1;
            hr = Dxgi.QueryInterface(shared, Dxgi.IIDResource1, &resource1);
            if (Dxgi.Failed(hr)) return Fail($"no IDXGIResource1 ({Dxgi.Hr(hr)})");
            IntPtr handle = IntPtr.Zero;
            hr = Dxgi.CreateSharedHandle(resource1, Dxgi.SharedResourceRead | Dxgi.SharedResourceWrite, &handle);
            Dxgi.Release(ref resource1);
            if (Dxgi.Failed(hr)) return Fail($"CreateSharedHandle failed ({Dxgi.Hr(hr)})");
            try
            {
                return Import(handle);
            }
            finally
            {
                // Importing an NT handle does not take it over: it is closed once imported.
                Dxgi.CloseHandle(handle);
            }
        }

        bool Import(IntPtr handle)
        {
            if (DxgiSwapChain.Faulty("import")) return Fail("the Vulkan import of the shared texture failed");
            var device = vk.Device.Handle;
            var external = new VkExternalMemoryImageCreateInfo { HandleTypes = VkDxgiSupport.HandleType };
            var info = ImageInfo(capacityWidth, capacityHeight, &external);
            VkImage img;
            var r = vk.Device.PInvoke.vkCreateImage.Invoke(device, &info, null, &img);
            if (r != VkResult.Success) return Fail($"vkCreateImage (shared texture) failed ({r})");
            image = img;
            var handleProps = new VkMemoryWin32HandlePropertiesKHR();
            r = vk.Device.PInvoke.vkGetMemoryWin32HandlePropertiesKHR.Invoke(device, VkDxgiSupport.HandleType, handle, &handleProps);
            if (r != VkResult.Success) return Fail($"vkGetMemoryWin32HandlePropertiesKHR failed ({r})");
            var dedicatedNeeds = new VkMemoryDedicatedRequirements();
            var requirements2 = new VkMemoryRequirements2 { Next = &dedicatedNeeds };
            var requirementsInfo = new VkImageMemoryRequirementsInfo2 { Image = image };
            vk.Device.PInvoke.vkGetImageMemoryRequirements2.Invoke(device, &requirementsInfo, &requirements2);
            var requirements = requirements2.MemoryRequirements;
            uint imageTypes = (uint)requirements.MemoryTypeBits, handleTypes = (uint)handleProps.MemoryTypeBits;
            var memoryProperties = vk.Physical.GetMemoryProperties();
            Span<VkMemoryPropertyFlags> typeFlags = stackalloc VkMemoryPropertyFlags[(int)Math.Min(32u, (uint)memoryProperties.MemoryTypeCount)];
            for (int i = 0; i < typeFlags.Length; i++) typeFlags[i] = memoryProperties.MemoryTypes[i].PropertyFlags;
            int type = VkDxgiSupport.MemoryType(imageTypes, handleTypes, typeFlags);
            if (!importDescribed)
            {
                importDescribed = true;
                EngineLog.Engine(VkDxgiSupport.DescribeImport(externalMemory, imageTypes, handleTypes, type, type >= 0 ? typeFlags[type] : default,
                    dedicatedNeeds.RequiresDedicatedAllocation, dedicatedNeeds.PrefersDedicatedAllocation));
            }
            if (type < 0) return Fail($"no memory type for the shared texture (image {imageTypes:X}, handle {handleTypes:X})");
            // Always dedicated: D3D11_TEXTURE imports may be DEDICATED_ONLY.
            var dedicated = new VkMemoryDedicatedAllocateInfo { Image = image };
            var import = new VkImportMemoryWin32HandleInfoKHR { Next = &dedicated, HandleType = VkDxgiSupport.HandleType, Handle = handle };
            var allocate = new VkMemoryAllocateInfo { Next = &import, AllocationSize = requirements.Size, MemoryTypeIndex = type };
            VkDeviceMemory mem;
            r = vk.Device.PInvoke.vkAllocateMemory.Invoke(device, &allocate, null, &mem);
            if (r != VkResult.Success) return Fail($"vkAllocateMemory (import of the shared texture) failed ({r})");
            memory = mem;
            r = vk.Device.PInvoke.vkBindImageMemory.Invoke(device, image, memory, default);
            if (r != VkResult.Success) return Fail($"vkBindImageMemory (shared texture) failed ({r})");
            // In play too (the window outgrew the texture): a failure here, out of memory, say, is
            // DXGI's to recover from (a restart), not the game's end.
            try
            {
                if (DxgiSwapChain.Faulty("importview", ++imports)) throw new VkResultError(VkResult.ErrorOutOfDeviceMemory, "--dxgi-fault importview");
                view = vk.Device.CreateImageView(new VkImageViewCreateInfo
                {
                    Image = image, ViewType = VkImageViewType._2D, Format = Format,
                    SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 },
                }, null);
            }
            catch (VkResultError e)
            {
                return Fail($"vkCreateImageView (shared texture) failed ({e.Result})");
            }
            if (PresentTrace.Enabled) PresentTrace.Log($"dxgi: shared texture {capacityWidth}x{capacityHeight} imported into Vulkan");
            return true;
        }

        void ReleaseShared()
        {
            if (!view.IsNull()) vk.Device.DestroyImageView(view, null);
            if (!image.IsNull()) vk.Device.DestroyImage(image, null);
            if (!memory.IsNull()) vk.Device.FreeMemory(memory, null);
            view = default;
            image = default;
            memory = default;
            Dxgi.Release(ref keyedMutex);
            Dxgi.Release(ref shared);
        }

        /// Makes the swap chain `w` x `h` and the shared texture at least that (presenter thread,
        /// before recording a picture). `idle` is called first when the texture is made anew: no
        /// submitted work may still use the old one.
        IntPtr mapDisplay;
        // In the sandbox: the launcher's display thread runs the map (RemotePresent.CameraStart);
        // refused once, the launcher presents Show's pictures for the rest of the run.
        bool remoteCamera, remoteCameraRefused;
        public bool NativeMap => mapDisplay != IntPtr.Zero || remoteCamera;
        public long GuardRevision { get; private set; }

        // Only the terrain belongs to the loaded world. The native camera, guard and
        // overlay history still end when a full-screen menu takes over the swap chain.
        WeakReference<AsyncCamera.Overview> background;
        IntPtr terrain;
        bool terrainBound;
        byte[] warningPixels;
        public void SetBackground(WeakReference<AsyncCamera.Overview> next)
        {
            // The border artwork is available even when ONI cannot render a full-world photograph.
            var pattern = AsyncCamera.WarningPattern;
            bool terrainChanged = !ReferenceEquals(next, background);
            if (pattern.Pixels != null && (terrainChanged || !ReferenceEquals(warningPixels, pattern.Pixels)))
            {
                if (remoteCamera) RemotePresent.Presenter.CameraImage(0, pattern.Pixels, pattern.Width, pattern.Height);
                else fixed (byte* mask = pattern.Pixels) NativeAsyncCamera.camera_warning(mapDisplay, mask, pattern.Width, pattern.Height);
                warningPixels = pattern.Pixels;
            }
            if (remoteCamera)
            {
                // The launcher keeps the photograph through its display thread's restarts (menus,
                // resizes) until another one, or none, comes (SandboxPresentServer.CameraImage).
                if (!terrainChanged) return;
                AsyncCamera.Overview photo = null;
                next?.TryGetTarget(out photo);
                RemotePresent.Presenter.CameraImage(1, photo?.Pixels, photo?.Width ?? 0, photo?.Height ?? 0);
                background = next;
                return;
            }
            if (terrainChanged)
            {
                ReleaseTerrain();
                if (next != null && next.TryGetTarget(out var image))
                {
                    fixed (byte* p = image.Pixels)
                        terrain = NativeAsyncCamera.camera_create_background(mapDisplay, p, image.Width, image.Height);
                }
                background = next;
            }
            if (!terrainBound)
            {
                NativeAsyncCamera.camera_bind_background(mapDisplay, terrain);
                terrainBound = true;
            }
        }

        void ReleaseTerrain()
        {
            if (terrain != IntPtr.Zero) NativeAsyncCamera.camera_release_background(terrain);
            else if (remote && background != null) RemotePresent.Presenter?.CameraImage(1, null, 0, 0);
            terrain = IntPtr.Zero;
            background = null;
            terrainBound = false;
        }
        void EndMap()
        {
            if (!NativeMap) return;
            if (remoteCamera)
            {
                RemotePresent.Presenter?.CameraStop();
                remoteCamera = false;
                GuardRevision = 0;
                // The launcher keeps the photograph (`background` names the one it holds).
                warningPixels = null;
                AsyncCamera.NativeView = null;
                return;
            }
            CameraInput.DisplayStopping();
            NativeAsyncCamera.camera_stop(mapDisplay);
            mapDisplay = IntPtr.Zero;
            GuardRevision = 0;
            // A failed allocation may be retried on the next camera start.
            if (terrain == IntPtr.Zero) background = null;
            terrainBound = false;
            warningPixels = null;
            AsyncCamera.NativeView = null;
            chain.ResumeAfterMap();
        }

        internal static int HistoryRows(int height) => NativeAsyncCamera.HistoryRows(height);

        public bool Prepare(int w, int h, Action idle, bool map = false, bool cleanSky = false)
        {
            if (Failure != null) return false;
            w = Math.Max(1, w);
            h = Math.Max(1, h);
            // A colony unloaded (AsyncCamera.ReleaseBackground) takes its photograph's GPU memory along.
            if (!map && background != null && !ReferenceEquals(background, AsyncCamera.ActiveBackgroundReference))
                ReleaseTerrain();
            if (remote)
            {
                if (!map || w != remoteWidth || h != remoteHeight) EndMap();
                remoteWidth = w;
                remoteHeight = h;
                if (map && !NativeMap && !remoteCameraRefused)
                {
                    if (RemotePresent.Presenter.CameraStart(w, h, out string why))
                    {
                        remoteCamera = true;
                        AsyncCamera.NativeView = RemotePresent.CameraView;
                        EngineLog.Engine("smooth camera: the launcher's native display thread shows the map");
                    }
                    else
                    {
                        remoteCameraRefused = true;
                        EngineLog.Engine($"smooth camera: the launcher has no native display thread ({why}); the game's presenter moves the map");
                    }
                }
                if (NativeMap)
                {
                    w *= 2;
                    h = NativeAsyncCamera.Rows(h, cleanSky, AsyncCamera.LeadScale > 1);
                }
            }
            else
            {
                if (!map || w != chain.Width || h != chain.Height) EndMap();
                if (w != chain.Width || h != chain.Height) holdsPicture = false;
                if (!chain.Resize(w, h)) return false;
                if (map && !NativeMap)
                {
                    mapDisplay = NativeAsyncCamera.Start(hwnd, chain.Device, chain.SwapChain, chain.LatencyWaitable);
                    if (mapDisplay != IntPtr.Zero) CameraInput.DisplayStarted(mapDisplay, hwnd);
                }
                if (NativeMap)
                {
                    w *= 2;
                    h = NativeAsyncCamera.Rows(h, cleanSky, AsyncCamera.LeadScale > 1);
                }
            }
            if (w > capacityWidth || h > capacityHeight)
            {
                idle();
                if (!MakeShared(w, h)) return false;
            }
            return true;
        }

        /// The keyed mutex's part of the submission that fills the texture (acquire key 0,
        /// release key 1), written into `info` (kept alive by the caller until the submit).
        public void MutexInfo(VkWin32KeyedMutexAcquireReleaseInfoKHR* info, VkDeviceMemory* memoryCell, nint* acquireKey, nint* releaseKey, int* timeout)
        {
            *memoryCell = memory;
            *acquireKey = 0;
            *releaseKey = 1;
            *timeout = (int)MutexTimeoutMilliseconds;
            *info = new VkWin32KeyedMutexAcquireReleaseInfoKHR
            {
                AcquireCount = 1, AcquireSyncs = memoryCell, AcquireKeys = acquireKey, AcquireTimeouts = timeout,
                ReleaseCount = 1, ReleaseSyncs = memoryCell, ReleaseKeys = releaseKey,
            };
        }

        /// After the submission that filled the texture: D3D11 takes it (key 1), copies it into
        /// the swap chain's back buffer, gives it back (key 0) and presents. `gameInterval`, the
        /// game's swap interval, paces the frames the display thread takes (Paced).
        public bool Show(int interval, int gameInterval, in NativeAsyncCamera.Frame mapFrame, VkFence fence, long guardRevision)
        {
            if (Failure != null) return false;
            acquires++;
            if (remote && remoteCamera)
            {
                // As HandOverCamera: the fence first, so the launcher's display thread never
                // waits on the game's GPU work.
                var ready = WaitForSnapshot(fence);
                int? result = RemotePresent.Presenter.CameraHandOver(in mapFrame, ready == VkResult.Timeout ? 0 : MutexTimeoutMilliseconds, out string why);
                if (result == Dxgi.S_OK)
                {
                    Paced(gameInterval, mapFrame.Hz);
                    GuardRevision = guardRevision;
                    if (OniMoono.Engine.PlayerLoop.FrameStats) ReportCamera();
                    return true;
                }
                EndMap();
                HandoverTimedOut = result == Dxgi.WaitTimedOut;
                return Fail($"the launcher's camera handover failed ({(result is int r ? KeyResult(r) : why)})");
            }
            if (remote)
            {
                if (!RemotePresent.Presenter.Show(remoteWidth, remoteHeight, interval, out long period, out remoteLastWait, out string why)) return Fail($"the launcher's present: {why}");
                if (interval == 0 || period == 0) FramePacing.UnpacedPresent();
                else FramePacing.PacedPresent(period);
                return true;
            }
            bool fault = DxgiSwapChain.Faulty("lock", acquires);
            if (NativeMap)
            {
                int result = fault ? Dxgi.WaitTimedOut : HandOverCamera(in mapFrame, fence);
                if (result == Dxgi.S_OK)
                {
                    Paced(gameInterval, mapFrame.Hz);
                    GuardRevision = guardRevision;
                    if (OniMoono.Engine.PlayerLoop.FrameStats) ReportCamera();
                    return true;
                }
                EndMap(); // Stop all native DXGI calls before probing or recovering the shared texture.
                HandoverTimedOut = result == Dxgi.WaitTimedOut;
                return Fail($"native camera texture handover failed ({KeyResult(result)})");
            }
            int hr = fault ? Dxgi.WaitTimedOut : Dxgi.AcquireSync(keyedMutex, 1, MutexTimeoutMilliseconds);
            HandoverTimedOut = hr == Dxgi.WaitTimedOut;
            if (hr != Dxgi.S_OK) return Fail($"IDXGIKeyedMutex::AcquireSync(1) failed ({(hr == Dxgi.WaitTimedOut ? "timed out" : hr == Dxgi.WaitAbandoned ? "abandoned" : Dxgi.Hr(hr))}{chain.DeviceState(hr)})");
            chain.CopyToBackBuffer(shared);
            hr = Dxgi.ReleaseSync(keyedMutex, 0);
            if (Dxgi.Failed(hr)) return Fail($"IDXGIKeyedMutex::ReleaseSync(0) failed ({Dxgi.Hr(hr)}{chain.DeviceState(hr)})");
            holdsPicture = chain.PresentCopied(interval);
            return holdsPicture;
        }

        /// The display thread presents the frame and the moved pictures after it, on a timer of
        /// its own, so no swap waits for a vblank and the game, with vsync, ran uncapped (100 to
        /// 140 fps on a 60 Hz display). The main thread keeps to the display's refresh period
        /// times the interval instead (FramePacing.HandedOver).
        static void Paced(int interval, int hz) =>
            FramePacing.HandedOver(interval > 0 ? FramePacing.RefreshPeriodOr(hz) * interval : 0);

        long cameraReported;
        /// With --frame-stats, every 5 s: the native display thread's pictures, and how many moved
        /// while the game gave none (a GC or a save holding the game's frame).
        void ReportCamera()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (cameraReported == 0) { Stats(out _, out _); cameraReported = now; return; }
            double seconds = (now - cameraReported) / (double)System.Diagnostics.Stopwatch.Frequency;
            if (seconds < 5) return;
            cameraReported = now;
            if (!Stats(out var s, out var motion)) return;
            EngineLog.Engine($"smooth camera: native display, last {seconds:0.0} s: {s.Presents} pictures, {s.Moved} moved; " +
                $"longest wait for a game picture {s.LongestGap * 1000:0} ms, {s.MovedInLongestGap} moved pictures in it; " +
                $"handovers held the display {s.HandoverHeldMean * 1000:0.00} ms mean, {s.HandoverHeldMax * 1000:0.0} ms max over {s.HeldHandovers}; " +
                $"{s.BlockedDraws} draws waited, longest {s.BlockedMax * 1000:0.0} ms; " +
                $"DXGI {s.DxgiPresents} presents over {s.DxgiRefreshes} refreshes, {s.DxgiSkipped} reads skipped, {s.DxgiFailed} failed; " +
                $"{s.LatePictures} moved pictures a refresh late, {s.LateAfterHandover} of them within 50 ms after a handover; " +
                $"fill over {s.FillPictures} moved pictures: game frame {s.FillFrame * 100:0.0} %, lead {s.FillLead * 100:0.0} %, worst {s.FillWorst * 100:0.0} %, real pixels {s.FillReal * 100:0.0} % (worst {s.FillRealWorst * 100:0.0} %); " +
                $"presented composed {s.ModeComposed}, on an overlay plane {s.ModeOverlay}, neither {s.ModeNone}, composition failed {s.ModeFailed}");
            CameraMotion.Log(motion, seconds);
            if (CameraInput.ReportLine() is string input) EngineLog.Engine(input);
        }

        bool Stats(out NativeAsyncCamera.Stats s, out CameraMotionReport motion)
        {
            if (remoteCamera) return RemotePresent.Presenter.CameraStats(out s, out motion);
            NativeAsyncCamera.camera_stats(mapDisplay, out s);
            NativeAsyncCamera.camera_motion(mapDisplay, out motion);
            return true;
        }

        int HandOverCamera(in NativeAsyncCamera.Frame frame, VkFence fence)
        {
            var ready = WaitForSnapshot(fence);
            // Raw input's steer (the display thread's own) follows the game's camera bindings.
            CameraInput.HandingOver();
            return NativeAsyncCamera.camera_handover(mapDisplay, shared, keyedMutex,
                ready == VkResult.Timeout ? 0 : MutexTimeoutMilliseconds, in frame);
        }

        /// The frame's GPU work done before the display thread takes the texture. Acquiring key 1
        /// orders the display's reads after Vulkan's writes, but on some drivers (NVIDIA) the
        /// acquire returns at once and the display device's queue then waits on the GPU for the
        /// game's frame: about 20 ms in a late-game colony at 2560x1440, longer than a refresh,
        /// so the moved pictures queued behind it missed theirs. Waiting here keeps that context
        /// free to display the last frame while Vulkan is busy.
        VkResult WaitForSnapshot(VkFence fence)
        {
            var ready = vk.Device.PInvoke.vkWaitForFences.Invoke(vk.Device.Handle, 1, &fence, true,
                (nint)MutexTimeoutMilliseconds * 1_000_000);
            if (ready != VkResult.Timeout) VkCheck.Ok(ready, "vkWaitForFences (smooth camera snapshot)");
            return ready;
        }

        /// After a handover timeout: what AcquireSync with a zero timeout gives for key 1 and for
        /// key 0 now (a key taken is handed back at once as it was), and D3D11's device-removed
        /// reason (S_OK: not removed). Diagnostics only; the target is released next.
        public (int Key1, int Key0, int Removed) ProbeAfterTimeout()
        {
            int key1 = Probe(1), key0 = key1 == Dxgi.S_OK ? Dxgi.WaitTimedOut : Probe(0);
            return (key1, key0, chain?.Device != null ? Dxgi.GetDeviceRemovedReason(chain.Device) : Dxgi.S_OK);
        }

        int Probe(ulong key)
        {
            if (keyedMutex == null) return Dxgi.WaitTimedOut;
            int hr = Dxgi.AcquireSync(keyedMutex, key, 0);
            if (hr == Dxgi.S_OK) Dxgi.ReleaseSync(keyedMutex, key);
            return hr;
        }

        public static string KeyResult(int hr) => hr == Dxgi.S_OK ? "free" : hr == Dxgi.WaitTimedOut ? "held" : hr == Dxgi.WaitAbandoned ? "abandoned" : Dxgi.Hr(hr);

        public const uint MutexTimeout = MutexTimeoutMilliseconds;

        /// Pictures D3D11 has tried to take from Vulkan since this target was made.
        public int Acquires => acquires;

        /// Whether a repeat may go now: the shared texture holds the last picture and the display
        /// has taken it (DxgiSwapChain.LastPictureRetired).
        public bool MayRepeat() => !remote && !NativeMap && Failure == null && holdsPicture && chain.LastPictureRetired();

        /// Presents the last picture again (StallRepeats, DxgiSwapChain.PresentRepeat) from the
        /// shared texture, which still holds it: D3D11 alone, no Vulkan work. Show left the
        /// keyed mutex released with key 0 and only the presenter thread's next submission
        /// acquires it again, so D3D11 takes key 0 at once and gives it back as it found it.
        public bool ShowRepeat()
        {
            if (Failure != null) return false;
            int hr = Dxgi.AcquireSync(keyedMutex, 0, MutexTimeoutMilliseconds);
            if (hr != Dxgi.S_OK) return Fail($"IDXGIKeyedMutex::AcquireSync(0) for a repeat failed ({(hr == Dxgi.WaitTimedOut ? "timed out" : hr == Dxgi.WaitAbandoned ? "abandoned" : Dxgi.Hr(hr))}{chain.DeviceState(hr)})");
            chain.CopyToBackBuffer(shared);
            hr = Dxgi.ReleaseSync(keyedMutex, 0);
            if (Dxgi.Failed(hr)) return Fail($"IDXGIKeyedMutex::ReleaseSync(0) after a repeat failed ({Dxgi.Hr(hr)}{chain.DeviceState(hr)})");
            return chain.PresentRepeatCopied();
        }

        /// Releases everything (presenter thread, or the thread that made it when it failed).
        /// The caller has waited for the queue to be idle. Safe more than once.
        public void Dispose()
        {
            EndMap();
            ReleaseTerrain();
            ReleaseShared();
            chain?.Dispose();
            chain = null;
        }
    }
}
