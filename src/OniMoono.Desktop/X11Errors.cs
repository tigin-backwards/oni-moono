using System;
using System.Runtime.InteropServices;
using System.Threading;
using OniMoono.Desktop.D3d11;

namespace OniMoono.Desktop
{
    /// Xlib's error handlers for the process, the game's and the launcher's. Xlib's default handler
    /// for a protocol error prints it and calls exit(1), so one failed request ends the player.
    /// Requests fail through no fault of the player's: a RandR one naming a monitor the server has
    /// just removed, before GLFW has seen it go (#129); the answer to a program that pastes from the
    /// player and has closed its window by then, which GLFW and SDL send without a handler of their
    /// own. Ours logs the error and goes on: the request returns its failure (XRRGetOutputInfo and
    /// XRRGetCrtcInfo NULL, which ScreenDpi and GLFW check). GLFW's and SDL's own handlers, put in
    /// around requests whose errors they read, save and put back the one before, so ours stays.
    ///
    /// A lost connection (the X server or XWayland gone) still ends the process, as Xlib does
    /// after any IO error handler returns; ours logs it first, so the log says why it ended.
    ///
    /// Unity's player does not go on after a paste whose window has gone: the original hangs in
    /// the exit (measured on U60).
    internal static unsafe class X11Errors
    {
        /// The errors logged one by one; after them, only how many.
        const int Logged = 20;

        static int installed, count;

        /// The errors handled so far.
        internal static int Count => Volatile.Read(ref count);

        /// Installs the handlers, once a process: after GLFW or SDL has started on X11.
        internal static void Install()
        {
            if (Interlocked.Exchange(ref installed, 1) != 0) return;
            XSetErrorHandler(&OnError);
            XSetIOErrorHandler(&OnIOError);
        }

        /// One error's log line.
        internal static string Describe(byte errorCode, byte requestCode, byte minorCode, nuint resource, int seen)
            => $"x11: X error {errorCode} on request {requestCode}.{minorCode} (resource 0x{resource:x}), ignored"
                + (seen == Logged ? "; further ones are counted, not logged" : "");

        [UnmanagedCallersOnly]
        static int OnError(nint display, XErrorEvent* e)
        {
            try
            {
                int seen = Interlocked.Increment(ref count);
                if (seen <= Logged) OniMoono.Engine.EngineLog.Engine(Describe(e->ErrorCode, e->RequestCode, e->MinorCode, e->ResourceId, seen));
            }
            catch { }
            return 0;
        }

        [UnmanagedCallersOnly]
        static int OnIOError(nint display)
        {
            try
            {
                OniMoono.Engine.EngineLog.Engine("x11: the connection to the X server is gone; Xlib ends the process");
            }
            catch { }
            return 0;
        }

        /// XErrorEvent (Xlib.h).
        [StructLayout(LayoutKind.Sequential)]
        [NotNative("a Linux library (libX11, libXrandr, libxkbcommon, libc), not in the Windows SDK")]
        internal struct XErrorEvent
        {
            public int Type;
            public nint Display;
            public nuint ResourceId;
            public nuint Serial;
            public byte ErrorCode, RequestCode, MinorCode;
        }

        [NotNative("a Linux library (libX11, libXrandr, libxkbcommon, libc), not in the Windows SDK")]
        [DllImport("libX11.so.6")]
        static extern delegate* unmanaged<nint, XErrorEvent*, int> XSetErrorHandler(delegate* unmanaged<nint, XErrorEvent*, int> handler);

        [NotNative("a Linux library (libX11, libXrandr, libxkbcommon, libc), not in the Windows SDK")]
        [DllImport("libX11.so.6")]
        static extern nint XSetIOErrorHandler(delegate* unmanaged<nint, int> handler);
    }
}
