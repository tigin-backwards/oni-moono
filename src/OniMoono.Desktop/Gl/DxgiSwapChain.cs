using System;
using System.Diagnostics;
using System.Threading;
using OniMoono.Engine;
using OniMoono.Desktop.D3d11;

namespace OniMoono.Desktop.Gl
{
    /// Windows: the D3D11 device and flip-model swap chain both devices present through
    /// (DxgiTarget for OpenGL, Vulkan.VkDxgiTarget for Vulkan), as the original (Unity 6 on D3D11)
    /// presents, so that Windows knows the game is SDR. The swap chain's settings are the
    /// original's: R8G8B8A8_UNORM, FLIP_SEQUENTIAL, two buffers, the default color space, a
    /// frame-latency waitable object at a latency of 2, tearing only without vsync (AttachWindow).
    /// Each device renders into a D3D11 texture of the target's, shared with it; Present copies
    /// it into the back buffer (CopySubresourceRegion) and presents.
    /// ARCHITECTURE §3.5, "Presentation on Windows".
    ///
    /// Threads: made on one thread and from then on used and released by the presenter thread
    /// alone. DXGI is told to leave the window alone (DXGI_MWA_NO_WINDOW_CHANGES | NO_ALT_ENTER)
    /// and the swap chain is never put in DXGI's fullscreen state, so neither Present nor
    /// ResizeBuffers sends the window a message the main thread (the window's, which may be
    /// waiting on the device thread, which may be waiting on the presenter) would have to answer.
    /// A window resized by the main thread is stretched by DXGI (DXGI_SCALING_STRETCH) until the
    /// next picture resizes the buffers.
    internal sealed unsafe class DxgiSwapChain : IDisposable
    {
        /// Present through DXGI (the Moono Tweaks screen's "dxgi" row, `--dxgi on|off`); set by the
        /// host before the device starts.
        public static bool Enabled;

        /// The last picture is presented again while no frame comes (StallRepeats; the Moono
        /// Tweaks screen's "stall-repeats" row, `--stall-repeats on|off`); set by the host.
        public static bool Repeats = true;

        /// Diagnostics (`--dxgi-fault WHAT[,WHAT]`): failures made up, for testing the ways back.
        /// At start-up (the device's own presentation instead): "adapter", "device", "swapchain",
        /// "association" (after the swap chain is made: DXGI is then restarted), "occupied" (not
        /// made up: a second device gives the window a flip-model swap chain before ours);
        /// OpenGL's "extension" (no WGL_NV_DX_interop2) and "register"; Vulkan's "import" and
        /// "importview:N" (the Nth image view of the shared texture: 2, a grown one, in play). While
        /// running (DXGI is then restarted): "lock:N" (the Nth interop lock, or keyed-mutex
        /// acquire), "resize:N", "removed:N" (the Nth Present failing with
        /// DXGI_ERROR_DEVICE_REMOVED). "norestart": every restart fails too. Each happens once,
        /// so a restart succeeds. "vsyncoff", throughout: vsynced pictures are presented at sync
        /// interval 0, as when a driver forces vsync off, while they still count as vsynced.
        public static string Fault;

        static bool faultDone;

        static bool HasFault(string token) => Fault != null && Array.IndexOf(Fault.Split(','), token) >= 0;

        /// The made-up fault at `step` (start-up), once.
        public static bool Faulty(string step)
        {
            if (faultDone || !HasFault(step)) return false;
            faultDone = true;
            return true;
        }

        /// The made-up fault at the Nth time of `step` (1-based), once.
        public static bool Faulty(string step, int count)
        {
            if (faultDone || !HasFault($"{step}:{count}")) return false;
            faultDone = true;
            return true;
        }

        /// A restart after a made-up fault, with "norestart": it fails.
        public static bool RestartRefused => faultDone && HasFault("norestart");

        /// "vsyncoff": every picture presented at sync interval 0 (FramePacing's test).
        static bool VsyncForcedOff => Fault != null && HasFault("vsyncoff");

        public const uint BufferCount = 2;
        /// Pictures in flight with vsync: 2, Unity's default of two queued frames. Measured on U60
        /// at 60 Hz (a light colony): with 1, Vulkan on the AMD iGPU ran at 55.2 fps against 59.9
        /// on its own swapchain; with 2, at 59.5; on the RTX 3090 both held 60. Diagnostics:
        /// ONI_DXGI_LATENCY=1 to 3.
        public static readonly uint MaximumFrameLatency = uint.TryParse(Environment.GetEnvironmentVariable("ONI_DXGI_LATENCY"), out uint l) && l is >= 1 and <= 3 ? l : 2;
        /// Presents that may still go before one is waited for (MaximumFrameLatency - 1 after a
        /// resync).
        int freeSlots;

        /// The next present first waits for one more picture to retire (presenter thread;
        /// QueuedFrames: the main thread's wait turned on, and the pictures queued meanwhile are
        /// shed). The display shows its last picture a refresh longer, once.
        public void HoldBack() => holdBack = true;
        bool holdBack;
        // How long the last present waited for its predecessor to retire, in Stopwatch ticks.
        long lastPostWait;
        /// How long a present waits for its picture to be on its way before going on regardless.
        /// It does happen: on Windows 11 25H2 with an RTX 3090, a switch to borderless fullscreen
        /// (from windowed, or from exclusive) and an outside display-mode change each logged
        /// "not on its way after 1000 ms" once, a stall of about 1 s, then frames went on (the
        /// cleanup QA of 2026-10-31, OpenGL and Vulkan, 1 in about 150 switches).
        const uint WaitMilliseconds = 1000;

        // COM objects (one reference each, released once in Dispose).
        void* factory, device, context, swapChain, swapChain2, backBuffer;
        IntPtr waitable;
        uint swapFlags;
        bool tearing, occluded;
        int featureLevel;
        /// The waitable object's count may be off by pictures not waited for (its count before
        /// the first Present, which Microsoft does not document; a wait that timed out, seen on
        /// mode switches (WaitMilliseconds); an occluded picture, which flip model is documented
        /// never to report): taken down to nothing before the next Present.
        bool resync = true;
        /// A repeat was presented since the last game picture: the next resync counts it as in
        /// flight unless it has retired (PresentRepeat).
        bool repeatSent;
        int resizes, presents, waitTimeouts;
        /// The refresh period of the display the window is on (Stopwatch ticks, which are QPC
        /// ticks on Windows; 0: not known), for FramePacing: its current mode's refresh rate
        /// (QueryDisplayConfig), looked up again every RefreshLookupPresents pictures, so a move
        /// to another monitor or a mode change is followed within seconds. DXGI's frame
        /// statistics would give the measured period, but Windows updates them only now and then
        /// for a windowed swap chain (measured on Windows 11: in some runs they stayed on one
        /// picture for all of 30 s); the mode's rate agreed with them to 0.003% (59.951 Hz).
        long refreshPeriod;
        string lastOutput;
        int refreshLookupIn;
        const int RefreshLookupPresents = 300;

        public void* SwapChain => swapChain;
        public IntPtr LatencyWaitable => waitable;
        public void ResumeAfterMap() => resync = true;
        public void* Device => device;
        public void* Context => context;
        public long AdapterLuid { get; }
        public string AdapterName { get; private set; } = "";
        public int Width { get; private set; }
        public int Height { get; private set; }
        public string Failure { get; private set; }
        /// The part of the last Present spent waiting for the picture to be on its way.
        public long LastWait { get; private set; }

        /// The display's refresh period (Stopwatch ticks; 0 unknown), for the launcher's
        /// presentation of a sandboxed game's pictures (PROTOTYPE, RemotePresent).
        public long RefreshPeriod => Interlocked.Read(ref refreshPeriod);

        /// A swap chain was made for the window: from then on, Windows will not show the device's
        /// own presentation reliably on it (OpenGL's SwapBuffers stays frozen), so a failure after
        /// this point is treated as one while running (DXGI is restarted).
        public bool WindowTouched { get; private set; }

        DxgiSwapChain(long luid) => AdapterLuid = luid;

        /// A D3D11 device on the adapter `luid`, without a swap chain yet (AttachWindow makes it,
        /// once the device's interop has been shown to work); null, with the reason, when any step
        /// fails (what was made is released).
        public static DxgiSwapChain Open(long luid, out string reason, bool smoothCamera = false)
        {
            var chain = new DxgiSwapChain(luid);
            try
            {
                reason = chain.OpenDevice(smoothCamera);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                reason = e.Message;
            }
            if (reason == null) return chain;
            chain.Dispose();
            return null;
        }

        // The camera thread has a display deadline, a driver's helper thread does not.
        // On a busy collection Present waited for that thread for several refreshes,
        // even with DO_NOT_WAIT. Ask for the work inline on this presentation device
        // only. This is not SINGLETHREADED: the game's handovers still use the device.
        internal static uint DeviceFlags(bool smoothCamera) => smoothCamera
            ? (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_PREVENT_INTERNAL_THREADING_OPTIMIZATIONS : 0;

        string OpenDevice(bool smoothCamera)
        {
            var iid = Dxgi.IIDFactory2;
            void* f;
            int hr = Dxgi.CreateDXGIFactory2(0, &iid, &f);
            if (Dxgi.Failed(hr)) return $"CreateDXGIFactory2 failed ({Dxgi.Hr(hr)})";
            factory = f;
            void* f4 = null, adapter = null;
            hr = Dxgi.QueryInterface(factory, Dxgi.IIDFactory4, &f4);
            if (Dxgi.Failed(hr)) return $"no IDXGIFactory4 ({Dxgi.Hr(hr)})";
            hr = Dxgi.EnumAdapterByLuid(f4, AdapterLuid, Dxgi.IIDAdapter1, &adapter);
            Dxgi.Release(ref f4);
            if (Dxgi.Failed(hr)) return $"no DXGI adapter with the device's LUID {AdapterLuid:X} ({Dxgi.Hr(hr)})";
            Dxgi.AdapterDesc1 desc1;
            if (!Dxgi.Failed(Dxgi.GetDesc1(adapter, &desc1))) AdapterName = desc1.Name;
            void* d = null, c = null;
            int level = 0;
            if (Faulty("device")) hr = unchecked((int)0x887A0004);
            else
            {
                hr = Dxgi.D3D11CreateDevice(adapter, Dxgi.DriverTypeUnknown, IntPtr.Zero, DeviceFlags(smoothCamera), null, 0, Dxgi.D3D11SdkVersion, &d, &level, &c);
                if (smoothCamera && Dxgi.Failed(hr))
                {
                    EngineLog.Engine($"present: D3D11CreateDevice with the smooth camera's threading flag failed ({Dxgi.Hr(hr)}), trying the default");
                    hr = Dxgi.D3D11CreateDevice(adapter, Dxgi.DriverTypeUnknown, IntPtr.Zero, 0, null, 0, Dxgi.D3D11SdkVersion, &d, &level, &c);
                }
            }
            Dxgi.Release(ref adapter);
            if (Dxgi.Failed(hr)) return $"D3D11CreateDevice on {AdapterName} failed ({Dxgi.Hr(hr)})";
            device = d;
            context = c;
            featureLevel = level;
            void* f5;
            if (!Dxgi.Failed(Dxgi.QueryInterface(factory, Dxgi.IIDFactory5, &f5)))
            {
                int allow = 0;
                tearing = !Dxgi.Failed(Dxgi.CheckFeatureSupport(f5, Dxgi.FeaturePresentAllowTearing, &allow, sizeof(int))) && allow != 0;
                Dxgi.Release(ref f5);
            }
            return null;
        }

        /// The swap chain for window `hwnd`, `w` x `h`: the last step of a start, once the
        /// device's interop has been shown to work. Null on success, else the reason;
        /// WindowTouched says whether the failure came after the swap chain was made.
        public string AttachWindow(IntPtr hwnd, int w, int h)
        {
            window = hwnd;
            w = Math.Max(1, w);
            h = Math.Max(1, h);
            // The original's swap chain as its GetDesc1 reports it (d3d11-captures.md §1, on the
            // d3d11 branch): FLIP_SEQUENTIAL, usage SHADER_INPUT | RENDER_TARGET_OUTPUT, alpha
            // UNSPECIFIED, flags ALLOW_MODE_SWITCH | FRAME_LATENCY_WAITABLE_OBJECT | ALLOW_TEARING.
            // What these change for us (Microsoft Learn, DXGI_SWAP_EFFECT, DXGI_SWAP_CHAIN_FLAG,
            // IDXGISwapChain::ResizeBuffers):
            // - FLIP_SEQUENTIAL "forces DXGI to guarantee that the contents of each back buffer is
            //   preserved across IDXGISwapChain::Present calls", where FLIP_DISCARD lets the
            //   compositor DirectFlip even when the window is not the only thing on screen. We
            //   overwrite buffer 0's whole picture every frame, so the preserved contents are
            //   never read. The sync interval 0 that StallRepeats rely on keeps its flip-model
            //   meaning on FLIP_SEQUENTIAL: the runtime "presents the next frame instead of any
            //   previously queued frames" (DXGI_SWAP_EFFECT's remarks).
            // - ALLOW_MODE_SWITCH lets "an application ... switch modes by calling
            //   IDXGISwapChain::ResizeTarget", changing the display mode "when switching from
            //   windowed to full-screen mode". We call neither ResizeTarget nor
            //   SetFullscreenState, and MakeWindowAssociation blocks Alt+Enter, so it changes
            //   nothing here.
            // - ResizeBuffers "can't be used to add or remove" ALLOW_TEARING, so every
            //   ResizeBuffers passes swapFlags unchanged.
            swapFlags = Dxgi.SwapChainFlagAllowModeSwitch | Dxgi.SwapChainFlagFrameLatencyWaitable | (tearing ? Dxgi.SwapChainFlagAllowTearing : 0);
            var desc = new Dxgi.SwapChainDesc1
            {
                Width = (uint)w, Height = (uint)h, Format = Dxgi.FormatR8G8B8A8Unorm, SampleCount = 1,
                BufferUsage = Dxgi.UsageShaderInput | Dxgi.UsageRenderTargetOutput, BufferCount = BufferCount, Scaling = Dxgi.ScalingStretch,
                SwapEffect = Dxgi.SwapEffectFlipSequential, AlphaMode = Dxgi.AlphaModeUnspecified, Flags = swapFlags,
            };
            void* s = null;
            if (Faulty("occupied")) Occupy(hwnd, &desc);
            int hr = Faulty("swapchain") ? Dxgi.AccessDenied : Dxgi.CreateSwapChainForHwnd(factory, device, hwnd, &desc, &s);
            if (Dxgi.Failed(hr)) return $"CreateSwapChainForHwnd failed ({Dxgi.Hr(hr)}); {DxgiWindowReport.Describe(factory, hwnd, AdapterLuid, AdapterName)}";
            swapChain = s;
            WindowTouched = true;
            Width = w;
            Height = h;
            hr = Faulty("association") ? unchecked((int)0x887A0001) : Dxgi.MakeWindowAssociation(factory, hwnd, Dxgi.WindowAssociationNoWindowChanges | Dxgi.WindowAssociationNoAltEnter);
            if (Dxgi.Failed(hr)) return $"MakeWindowAssociation failed ({Dxgi.Hr(hr)})";
            void* s2;
            hr = Dxgi.QueryInterface(swapChain, Dxgi.IIDSwapChain2, &s2);
            if (Dxgi.Failed(hr)) return $"no IDXGISwapChain2 ({Dxgi.Hr(hr)})";
            swapChain2 = s2;
            hr = Dxgi.SetMaximumFrameLatency(swapChain2, MaximumFrameLatency);
            if (Dxgi.Failed(hr)) return $"SetMaximumFrameLatency failed ({Dxgi.Hr(hr)})";
            waitable = Dxgi.GetFrameLatencyWaitableObject(swapChain2);
            if (waitable == IntPtr.Zero) return "no frame latency waitable object";
            if (!GetBackBuffer()) return Failure;
            return null;
        }

        IntPtr window;
        /// How the device's picture reaches the swap chain's D3D11 device, for the log's line
        /// about what a hook sees of a present (DxgiWindowReport.DescribePresent); set by the
        /// target.
        public string Sharing = "";
        /// The presents that line is logged at: the first, and one some seconds into play, by
        /// when an overlay's hook has been loaded.
        const int DescribedLater = 1000;

        // `--dxgi-fault occupied`: a second D3D11 device and its flip-model swap chain, made on the
        // window before ours, as another presenter in the process would hold one (released with
        // ours, in Dispose).
        void* occupierDevice, occupierContext, occupierChain;

        /// Gives the window a real flip-model swap chain of another device first (the "occupied"
        /// fault): DXGI then refuses ours as it would when someone else presents to the window.
        void Occupy(IntPtr hwnd, Dxgi.SwapChainDesc1* desc)
        {
            void* f4 = null, adapter = null, d = null, c = null, s = null;
            int level = 0;
            int hr = Dxgi.QueryInterface(factory, Dxgi.IIDFactory4, &f4);
            if (!Dxgi.Failed(hr)) hr = Dxgi.EnumAdapterByLuid(f4, AdapterLuid, Dxgi.IIDAdapter1, &adapter);
            Dxgi.Release(ref f4);
            if (!Dxgi.Failed(hr)) hr = Dxgi.D3D11CreateDevice(adapter, Dxgi.DriverTypeUnknown, IntPtr.Zero, 0, null, 0, Dxgi.D3D11SdkVersion, &d, &level, &c);
            Dxgi.Release(ref adapter);
            occupierDevice = d;
            occupierContext = c;
            if (!Dxgi.Failed(hr)) hr = Dxgi.CreateSwapChainForHwnd(factory, occupierDevice, hwnd, desc, &s);
            occupierChain = s;
            EngineLog.Engine(Dxgi.Failed(hr)
                ? $"present: the occupying swap chain was not made ({Dxgi.Hr(hr)})"
                : "present: the window has another device's flip-model swap chain (a made-up fault: --dxgi-fault occupied)");
        }

        /// The start-up log line: the adapter (`how` it was found), the swap chain's settings as
        /// DXGI reports them, and `shared`, what the device renders into.
        public string Describe(string how, string shared)
        {
            var actual = new Dxgi.SwapChainDesc1();
            int hr = Dxgi.GetDesc1(swapChain, &actual);
            if (Dxgi.Failed(hr)) return $"present: DXGI on {AdapterName} ({how}); IDXGISwapChain1::GetDesc1 failed ({Dxgi.Hr(hr)})";
            return $"present: DXGI on {AdapterName} ({how}), feature level {featureLevel >> 12}_{(featureLevel >> 8) & 0xF}: swap chain {actual.Width}x{actual.Height} "
                + $"{(actual.Format == Dxgi.FormatR8G8B8A8Unorm ? "R8G8B8A8_UNORM" : actual.Format.ToString())}, "
                + $"{(actual.SwapEffect == Dxgi.SwapEffectFlipDiscard ? "FLIP_DISCARD" : actual.SwapEffect == Dxgi.SwapEffectFlipSequential ? "FLIP_SEQUENTIAL" : actual.SwapEffect.ToString())}, "
                + $"{actual.BufferCount} buffers, usage 0x{actual.BufferUsage:X}, alpha mode {actual.AlphaMode}, flags 0x{actual.Flags:X}, color space RGB_FULL_G22_NONE_P709 (default, SDR), scaling {(actual.Scaling == Dxgi.ScalingStretch ? "STRETCH" : actual.Scaling.ToString())}, "
                + $"maximum frame latency {MaximumFrameLatency} (waitable), tearing without vsync {(tearing ? "allowed" : "not supported")}; {shared}";
        }

        public bool Fail(string reason)
        {
            Failure ??= reason;
            return false;
        }

        /// For a failed call's message: why the device was removed, when it was. A lost device
        /// is remembered for Dispose (DeviceLost).
        public string DeviceState(int hr)
        {
            if (!Dxgi.DeviceLost(hr)) return "";
            DeviceLost = true;
            return device != null ? $"; device removed reason {Dxgi.Hr(Dxgi.GetDeviceRemovedReason(device))}" : "";
        }

        /// A call failed with a lost device's HRESULT (Dxgi.DeviceLost): Dispose keeps the device
        /// and its immediate context instead of releasing them (see Dispose).
        public bool DeviceLost { get; private set; }

        bool GetBackBuffer()
        {
            void* b;
            int hr = Dxgi.GetBuffer(swapChain, 0, Dxgi.IIDTexture2D, &b);
            if (Dxgi.Failed(hr)) return Fail($"GetBuffer failed ({Dxgi.Hr(hr)}{DeviceState(hr)})");
            backBuffer = b;
            return true;
        }

        /// The buffers made `w` x `h` when they are not.
        public bool Resize(int w, int h)
        {
            if (Failure != null) return false;
            if (w == Width && h == Height) return true;
            resizes++;
            Dxgi.Release(ref backBuffer);
            // Nothing of the swap chain's may still be referenced, bound or queued.
            Dxgi.ClearState(context);
            Dxgi.Flush(context);
            int hr = Faulty("resize", resizes) ? Dxgi.ErrorDeviceRemoved : Dxgi.ResizeBuffers(swapChain, 0, (uint)w, (uint)h, 0, swapFlags);
            if (Dxgi.Failed(hr)) return Fail($"ResizeBuffers to {w}x{h} failed ({Dxgi.Hr(hr)}{DeviceState(hr)})");
            if (PresentTrace.Enabled) PresentTrace.Log($"dxgi: buffers resized {Width}x{Height} -> {w}x{h}");
            Width = w;
            Height = h;
            return GetBackBuffer();
        }

        /// Copies the top-left Width x Height of `source` (a D3D11 texture of the device's) into
        /// the back buffer, presents it `interval` vertical blanks after the last (0: at once)
        /// and, with vsync, waits until the picture before it is on its way (MaximumFrameLatency
        /// pictures in flight): the waitable object is signaled as each presented picture
        /// retires; an occluded picture would not be queued and is not waited for. The
        /// caller has made `source` ready for D3D11 (the interop unlock, the keyed mutex).
        public bool Present(void* source, int interval)
        {
            if (Failure != null) return false;
            CopyToBackBuffer(source);
            return PresentCopied(interval);
        }

        /// Presents what was copied into the back buffer (Present's second half, for a caller
        /// that must release `source` between the copy and Present: the keyed mutex).
        public bool PresentCopied(int interval)
        {
            LastWait = 0;
            if (Failure != null) return false;
            presents++;
            // After repeats, a repeat not yet retired counts as in flight: this picture then
            // waits after its Present for it to retire (or to be discarded for this one), at most
            // a refresh, so the pictures in flight are as many as without repeats.
            bool afterRepeat = false;
            if (resync)
            {
                int drained = 0;
                while (drained < 16 && Dxgi.WaitForSingleObjectEx(waitable, 0, 0) == Dxgi.WaitObject0) drained++;
                resync = false;
                freeSlots = (int)MaximumFrameLatency - 1;
                if (repeatSent && drained == 0)
                {
                    freeSlots = Math.Max(0, (int)MaximumFrameLatency - 2);
                    afterRepeat = freeSlots == 0;
                }
                repeatSent = false;
                holdBack = false;
            }
            // Held back (QueuedFrames): when the last present waited most of a refresh for its
            // predecessor (the queue full), one more picture retires before this one goes, so
            // one fewer is in flight from here on. At most a refresh: with none in flight
            // nothing would retire.
            else if (holdBack && interval > 0 && freeSlots == 0 && Interlocked.Read(ref refreshPeriod) is long period && period > 0 && lastPostWait > period / 2)
            {
                long t = GlTimings.Now;
                Dxgi.WaitForSingleObjectEx(waitable, (uint)(period * 1000 / Stopwatch.Frequency) + 2, 0);
                LastWait = GlTimings.Now - t;
            }
            holdBack = false;
            uint sync = (uint)Math.Clamp(interval, 0, 4);
            uint presentSync = VsyncForcedOff ? 0 : sync;
            uint flags = presentSync == 0 && tearing ? Dxgi.PresentAllowTearing : 0;
            int hr = Faulty("removed", presents) ? Dxgi.ErrorDeviceRemoved : Dxgi.Present(swapChain, presentSync, flags);
            // DXGI_STATUS_OCCLUDED does not come from a flip-model swap chain (Microsoft's
            // DXGI_STATUS list: "You will not receive DXGI_STATUS_OCCLUDED if you're using a flip
            // model swap chain"); it is handled only in case a driver or Windows does send it.
            bool nowOccluded = hr == Dxgi.StatusOccluded;
            if (nowOccluded != occluded && PresentTrace.Enabled) PresentTrace.Log($"dxgi: present {presents}: {(nowOccluded ? "occluded (not shown)" : "shown again")}");
            occluded = nowOccluded;
            if (Dxgi.Failed(hr)) return Fail($"Present failed ({Dxgi.Hr(hr)}{DeviceState(hr)})");
            if (presents is 1 or DescribedLater) EngineLog.Engine(DxgiWindowReport.DescribePresent(window, presents, Sharing, device));
            // Without vsync nothing waits, as on the swapchain paths: retiring can take a frame or
            // two (measured on the AMD iGPU, its picture copied to a monitor on another GPU: 29 ms
            // a picture), which would cap the frame rate. The next Present resyncs the count; the
            // interop lock or keyed mutex keeps at most a picture in flight meanwhile.
            if (nowOccluded || sync == 0) resync = true;
            else if (freeSlots > 0) freeSlots--;
            else
            {
                long t = GlTimings.Now;
                long period = Interlocked.Read(ref refreshPeriod);
                uint wait = afterRepeat ? (uint)(period > 0 ? period * 1000 / Stopwatch.Frequency : 34) + 2 : WaitMilliseconds;
                if (Dxgi.WaitForSingleObjectEx(waitable, wait, 0) != Dxgi.WaitObject0)
                {
                    resync = true;
                    if (!afterRepeat && waitTimeouts++ < 3) EngineLog.Engine($"present: DXGI picture {presents} not on its way after {WaitMilliseconds} ms; going on");
                }
                lastPostWait = GlTimings.Now - t;
                LastWait += lastPostWait;
            }
            if (sync == 0 || nowOccluded) FramePacing.UnpacedPresent();
            else
            {
                MeasureRefresh();
                FramePacing.PacedPresent(Interlocked.Read(ref refreshPeriod));
            }
            return true;
        }

        /// Repeats presented (StallRepeats).
        public int RepeatsPresented { get; private set; }

        /// Whether the display has taken the last picture (its frame-latency wait is signaled),
        /// without waiting: a repeat goes only then, so it never queues behind a picture or
        /// blocks in Present. Takes the signal; the next game picture counts the waitable anew.
        public bool LastPictureRetired()
        {
            if (Failure != null) return false;
            if (Dxgi.WaitForSingleObjectEx(waitable, 0, 0) != Dxgi.WaitObject0) return false;
            resync = true;
            return true;
        }

        /// Copies `source` into the back buffer and presents it again at sync interval 0, after
        /// LastPictureRetired: in the flip model such a picture is discarded when a newer one is
        /// queued before it is shown (IDXGISwapChain::Present: "discard this frame if a newer
        /// frame is queued"), so a game picture presented just after it is shown at the vertical
        /// blank it would have had. Never tears (no ALLOW_TEARING). Nothing waits after it, and
        /// frame pacing, the present count and the fault steps do not count it.
        public bool PresentRepeat(void* source)
        {
            if (Failure != null) return false;
            CopyToBackBuffer(source);
            return PresentRepeatCopied();
        }

        /// PresentRepeat's second half (as PresentCopied: the keyed mutex is released between).
        public bool PresentRepeatCopied()
        {
            if (Failure != null) return false;
            int hr = Dxgi.Present(swapChain, 0, 0);
            if (Dxgi.Failed(hr)) return Fail($"Present (a repeat) failed ({Dxgi.Hr(hr)}{DeviceState(hr)})");
            resync = true;
            repeatSent = true;
            RepeatsPresented++;
            return true;
        }

        /// Looks refreshPeriod up now and then (see refreshPeriod): the containing output on the
        /// presenter thread, the display configuration (milliseconds at times) on the thread
        /// pool, so no picture waits for it.
        void MeasureRefresh()
        {
            if (--refreshLookupIn > 0) return;
            refreshLookupIn = RefreshLookupPresents;
            string name = OutputName();
            if (name == null) { Interlocked.Exchange(ref refreshPeriod, 0); return; }
            // A move to another output is logged with its refresh, even when the rate is the same.
            bool moved = name != lastOutput;
            lastOutput = name;
            System.Threading.Tasks.Task.Run(() =>
            {
                long period = LookUpRefreshPeriod(name);
                long before = Interlocked.Exchange(ref refreshPeriod, period);
                if (moved) EngineLog.Engine($"present: the swap chain is on {name}; refresh period {(period > 0 ? $"{period * 1000.0 / Stopwatch.Frequency:F4} ms" : "not known")}");
                if (period != before)
                    EngineLog.Engine(period > 0 ? $"present: {name} refreshes every {period * 1000.0 / Stopwatch.Frequency:F4} ms; vsynced frames last whole refreshes" : $"present: {name}'s refresh rate not known; frames timed by the wall clock");
            });
        }

        /// The GDI name of the output the swap chain is on (\\.\DISPLAY2), or null.
        string OutputName() => OutputNameOf(swapChain);

        /// The GDI name of the output `swapChain` (an IDXGISwapChain) is on, or null (the
        /// Direct3D 11 device's swap chain too: D3d11SwapChain).
        internal static string OutputNameOf(void* swapChain)
        {
            void* output;
            if (Dxgi.Failed(Dxgi.GetContainingOutput(swapChain, &output))) return null;
            Dxgi.OutputDesc desc;
            int hr = Dxgi.GetDesc(output, &desc);
            Dxgi.Release(ref output);
            return Dxgi.Failed(hr) ? null : desc.Name;
        }

        /// The refresh period of the named display's current mode, or 0.
        internal static long LookUpRefreshPeriod(string name)
        {
            uint pathCount, modeCount;
            if (Dxgi.GetDisplayConfigBufferSizes(Dxgi.QdcOnlyActivePaths, &pathCount, &modeCount) != 0 || pathCount == 0) return 0;
            var paths = new Dxgi.DisplayConfigPath[pathCount];
            var modes = new byte[modeCount * Dxgi.DisplayConfigModeInfoSize];
            fixed (Dxgi.DisplayConfigPath* p = paths)
            fixed (byte* m = modes)
            {
                if (Dxgi.QueryDisplayConfig(Dxgi.QdcOnlyActivePaths, &pathCount, p, &modeCount, m, null) != 0) return 0;
                for (int i = 0; i < pathCount; i++)
                {
                    var request = new Dxgi.DisplayConfigSourceName { Header = new() { Type = Dxgi.DisplayConfigGetSourceName, Size = 84, Adapter = p[i].SourceAdapter, Id = p[i].SourceId } };
                    if (Dxgi.DisplayConfigGetDeviceInfo(&request.Header) != 0) continue;
                    if (new string(request.GdiName, 0, 32).TrimEnd('\0') != name) continue;
                    uint num = p[i].RefreshNumerator, den = p[i].RefreshDenominator;
                    if (num == 0 || den == 0) return 0;
                    long period = (long)((double)den / num * Stopwatch.Frequency);
                    // 20 to 500 Hz.
                    return period >= Stopwatch.Frequency / 500 && period <= Stopwatch.Frequency / 20 ? period : 0;
                }
            }
            return 0;
        }

        /// Copies into the back buffer without presenting (see PresentCopied).
        public void CopyToBackBuffer(void* source)
        {
            var box = new Dxgi.Box { Right = (uint)Width, Bottom = (uint)Height, Back = 1 };
            Dxgi.CopySubresourceRegion(context, backBuffer, 0, 0, 0, 0, source, 0, &box);
        }

        /// Releases everything, in the reverse order of making it. Safe after a failure at any
        /// step, and more than once. The caller releases its shared texture first.
        ///
        /// After a lost device (DeviceLost) the device and its immediate context are kept, never
        /// released: the swap chain still goes, and ClearState and Flush let its deferred
        /// destruction give the window up for a restart's swap chain. On a laptop presenting
        /// from a GeForce GTX 1060 through Intel HD Graphics 630 (driver 23.20.16.5018, 2018),
        /// Present failed with DXGI_ERROR_DEVICE_REMOVED while the device itself reported S_OK
        /// (the display GPU's side was lost), and the device's last Release then crashed in
        /// Intel's driver: d3d11 destroying the device's cross-adapter driver instance
        /// (NDXGI::CDevice::DestroyDriverInstance) entered a critical section the driver had
        /// torn down (an access violation reading 0xFFFFFFFFFFFFFFFF; crashes#34). The device
        /// stays unused until the game ends; restarts are few (DxgiRestarts).
        public void Dispose()
        {
            FramePacing.UnpacedPresent();
            Dxgi.Release(ref backBuffer);
            Dxgi.Release(ref swapChain2);
            Dxgi.Release(ref swapChain);
            if (context != null)
            {
                Dxgi.ClearState(context);
                Dxgi.Flush(context);
                if (DeviceLost) context = null;
                else Dxgi.Release(ref context);
            }
            if (DeviceLost && device != null)
            {
                device = null;
                EngineLog.Engine("present: the lost D3D11 device is kept, not released (a driver crashed releasing one); unused until the game ends");
            }
            Dxgi.Release(ref device);
            Dxgi.Release(ref occupierChain);
            if (occupierContext != null)
            {
                Dxgi.ClearState(occupierContext);
                Dxgi.Flush(occupierContext);
                Dxgi.Release(ref occupierContext);
            }
            Dxgi.Release(ref occupierDevice);
            Dxgi.Release(ref factory);
            if (waitable != IntPtr.Zero)
            {
                Dxgi.CloseHandle(waitable);
                waitable = IntPtr.Zero;
            }
        }
    }
}
