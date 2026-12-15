using System;
using System.Runtime.InteropServices;
using OniMoono.Desktop.D3d11;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;

namespace OniMoono.Desktop.Vulkan
{
    internal static unsafe class NativeAsyncCamera
    {
        const string Library = "OniMoonoAsyncCamera.dll";
        const string CameraAbi = "Moono camera C API, checked by check-windows-natives.py";
        static bool unavailable;
        [NotNative("Moono camera C API; camera_start checks the size"), StructLayout(LayoutKind.Sequential)]
        internal struct Frame
        {
            public int Generation, Overlay, Width, Height, DragButton, Hz;
            public float X, Y, Size, AnchorX, AnchorY, MapLeft, MapBottom, MapWidth, MapHeight;
            public int HasPointer;
            public float MouseX, MouseY;
            public int PointerLeft, PointerTop, PointerRight, PointerBottom;
            public int HasSky, NewGuard;
            public float GuardX, GuardY, GuardSize;
            public float BorderLeft, BorderBottom, BorderRight, BorderTop, BorderStrength;
            public int ReleaseSequence, WorldAnnotations, HistoryReady, CleanHeight;
            public int GameFrame, GuardFrame;
            // The lead (AsyncCamera.LeadCapture) in this handover: its row in the image, its pose.
            public int NewLead, LeadRow;
            public float LeadX, LeadY, LeadSize;
            // Keep a world cache of the game frames on the display thread (AsyncCamera.WorldCache): 0 or 1.
            public int Cache;
            // Keys held that the window's focus does not let go (AsyncCamera.Scene.KeysWithoutFocus).
            public byte KeysWithoutFocus;
            // What held pan keys and the wheel do now (AsyncCamera.CameraKeys), and the key and
            // wheel events the game took before this frame: the sandbox's launcher moves the view
            // on the later ones itself (CameraSteer).
            public byte CameraKeys;
            public ushort InputSequence;
            public CameraTrajectory Path;
            // The game's render target's rows (Unity's pointer counts them): the picture's Height
            // is the output's, which DXGI can stretch it to.
            public int RenderHeight;
        }
        [NotNative("Moono camera C API; camera_start checks the size"), StructLayout(LayoutKind.Sequential)]
        struct View
        {
            public int Generation;
            public float Left, Bottom, Width, Height;
            public float SourceLeft, SourceBottom, SourceWidth, SourceHeight;
        }
        [NotNative(CameraAbi), DllImport(Library)] static extern IntPtr camera_start(IntPtr window, void* device, void* swapChain, int frameSize, int viewSize, IntPtr latencyWaitable);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern int camera_warning(IntPtr instance, byte* pixels, int width, int height);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern IntPtr camera_create_background(IntPtr instance, byte* pixels, int width, int height);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern void camera_bind_background(IntPtr instance, IntPtr image);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern void camera_release_background(IntPtr image);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern int camera_handover(IntPtr instance, void* texture, void* keyedMutex, uint timeout, in Frame frame);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern void camera_stop(IntPtr instance);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern int camera_steer(IntPtr instance, uint handovers, in Frame steered, double eventTime);
        [NotNative(CameraAbi), DllImport(Library)] static extern void camera_read(out View view);
        [NotNative(CameraAbi), DllImport(Library)] static extern void camera_grip(int hold, out View view);
        /// The refresh the last picture was drawn for, 0 before one.
        [NotNative(CameraAbi), DllImport(Library)] internal static extern double camera_drawn_for(IntPtr instance);
        [NotNative("Moono camera C API, diagnostics"), StructLayout(LayoutKind.Sequential)]
        internal struct Stats
        {
            public long Presents, Moved, MovedInLongestGap;
            public double LongestGap;
            public long HeldHandovers;
            public double HandoverHeldMean, HandoverHeldMax;
            public long BlockedDraws;
            public double BlockedMax;
            public long DxgiPresents, DxgiRefreshes, DxgiSkipped, DxgiFailed;
            public long LatePictures, LateAfterHandover;
            public long FillPictures;
            // FillReal: the share of a moved picture from real pixels, the game frame's or the world cache's.
            public double FillFrame, FillLead, FillWorst, FillReal, FillRealWorst;
            // Windows: DXGI's presentation mode at the frame statistics reads (IDXGISwapChainMedia).
            public long ModeComposed, ModeOverlay, ModeNone, ModeFailed;
        }
        [NotNative(CameraAbi), DllImport(Library)] internal static extern void camera_stats(IntPtr instance, out Stats stats);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern void camera_motion(IntPtr instance, out CameraMotionReport report);

        // A clean capture with sky transfers its two inputs in an additional strip.
        // Underground the ordinary sky slot is free. D3D11 limits either dimension to 16384
        // (and Vulkan's guaranteed limit is 4096; lavapipe and desktop GPUs take 16384).
        internal static int HistoryRows(int height) => Math.Clamp(16384 - 3 * height, 0, height);

        /// The handover image's rows for a picture `height` high: the three rows, the clean history
        /// strip when the frame carries one, then the lead's row when the lead is on and it fits.
        internal static int Rows(int height, bool cleanSky, bool lead)
        {
            int rows = LeadRow(height, cleanSky);
            return lead && rows + height <= 16384 ? rows + height : rows;
        }

        /// Where the lead's row starts (its dark reference on the left, its light one beside).
        internal static int LeadRow(int height, bool cleanSky) => 3 * height + (cleanSky ? HistoryRows(height) : 0);

        public static IntPtr Start(IntPtr window, void* device, void* chain, IntPtr latencyWaitable)
        {
            if (unavailable) return IntPtr.Zero;
            try
            {
                var instance = camera_start(window, device, chain, sizeof(Frame), sizeof(View), latencyWaitable);
                if (instance != IntPtr.Zero) { AsyncCamera.NativeView = Read; return instance; }
                EngineLog.Engine("smooth camera: native presentation unavailable on this swap chain");
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            { EngineLog.Engine($"smooth camera: native presentation unavailable: {e.Message}"); }
            unavailable = true;
            return IntPtr.Zero;
        }

        /// The sandbox's launcher (SandboxPresentServer): the display thread on its own window and
        /// swap chain, for the game's frames; the launcher has no AsyncCamera of its own to tell.
        public static IntPtr StartIn(IntPtr window, void* device, void* chain, IntPtr latencyWaitable, Action<string> log)
        {
            try
            {
                var instance = camera_start(window, device, chain, sizeof(Frame), sizeof(View), latencyWaitable);
                if (instance == IntPtr.Zero) log("sandbox: the smooth camera's display thread is unavailable on this swap chain");
                return instance;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                log($"sandbox: the smooth camera's display thread is unavailable: {e.Message}");
                return IntPtr.Zero;
            }
        }

        public static (int, AsyncCamera.Area, AsyncCamera.Area) ReadView() => Read();

        /// A pan button going down: the view shown, which it grips, held there in every picture
        /// drawn until Release (camera_grip).
        public static (int, AsyncCamera.Area) Grip()
        {
            camera_grip(1, out var v);
            return (v.Generation, new(v.Left, v.Bottom, v.Width, v.Height));
        }

        public static void Release() => camera_grip(0, out _);

        static (int, AsyncCamera.Area, AsyncCamera.Area) Read()
        {
            camera_read(out var v);
            return (v.Generation, new(v.Left, v.Bottom, v.Width, v.Height), new(v.SourceLeft, v.SourceBottom, v.SourceWidth, v.SourceHeight));
        }
    }
}
