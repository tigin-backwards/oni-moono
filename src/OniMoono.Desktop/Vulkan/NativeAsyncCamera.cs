using System;
using System.Runtime.InteropServices;
using OniMoono.Desktop.D3d11;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;

namespace OniMoono.Desktop.Vulkan
{
    internal static unsafe class NativeAsyncCamera
    {
        const string Library = "MoonoAsyncCamera.dll";
        const string CameraAbi = "Moono camera C API, checked by check-windows-natives.py";
        static bool unavailable;
        [NotNative("Moono camera C API; the native camera checks the size"), StructLayout(LayoutKind.Sequential)]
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
            public CameraTrajectory Path;
            public int RenderHeight;
        }
        [NotNative("Moono camera C API; the native camera checks the size"), StructLayout(LayoutKind.Sequential)]
        struct View
        {
            public int Generation;
            public float Left, Bottom, Width, Height;
            public float SourceLeft, SourceBottom, SourceWidth, SourceHeight;
        }
        [NotNative(CameraAbi), DllImport(Library)] static extern IntPtr camera_start_v2(IntPtr window, void* device, void* swapChain, int frameSize, int viewSize, IntPtr latencyWaitable);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern int camera_warning(IntPtr instance, byte* pixels, int width, int height);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern IntPtr camera_create_background(IntPtr instance, byte* pixels, int width, int height);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern void camera_bind_background(IntPtr instance, IntPtr image);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern void camera_release_background(IntPtr image);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern int camera_handover(IntPtr instance, void* texture, void* keyedMutex, uint timeout, in Frame frame);
        [NotNative(CameraAbi), DllImport(Library)] internal static extern void camera_stop(IntPtr instance);
        [NotNative(CameraAbi), DllImport(Library)] static extern void camera_read(out View view);

        public static IntPtr Start(IntPtr window, void* device, void* chain, IntPtr latencyWaitable)
        {
            if (unavailable) return IntPtr.Zero;
            try
            {
                var instance = camera_start_v2(window, device, chain, sizeof(Frame), sizeof(View), latencyWaitable);
                if (instance != IntPtr.Zero) { AsyncCamera.NativeView = Read; return instance; }
                EngineLog.Engine("colony map: native presentation unavailable on this swap chain");
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            { EngineLog.Engine($"colony map: native presentation unavailable: {e.Message}"); }
            unavailable = true;
            return IntPtr.Zero;
        }

        static (int, AsyncCamera.Area, AsyncCamera.Area) Read()
        {
            camera_read(out var v);
            return (v.Generation, new(v.Left, v.Bottom, v.Width, v.Height), new(v.SourceLeft, v.SourceBottom, v.SourceWidth, v.SourceHeight));
        }
    }
}
