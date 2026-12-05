using System;
using System.Runtime.InteropServices;

namespace OniMoono.Host
{
    /// The native host's exports (src/OniMoono.NativeHost: the crash records, the sandbox's
    /// block watch). On Windows they are OniMoonoHost.dll's, which OniMoono.exe (the stub, the
    /// same in every release) loads from its own folder; a single OniMoono.exe from before the
    /// split (a versioned install's entry point not yet updated) exports them itself. On Linux and
    /// macOS, the executable's.
    internal static class NativeHost
    {
        /// The Windows native host's file name (stub.c).
        public const string WindowsLibrary = "OniMoonoHost.dll";

        /// The module to look the native host's exports up in: OniMoonoHost.dll when this process
        /// loaded it (never loaded here), else the executable.
        public static IntPtr Exports()
        {
            if (OperatingSystem.IsWindows())
            {
                var host = GetModuleHandleW(WindowsLibrary);
                if (host != IntPtr.Zero) return host;
            }
            return NativeLibrary.GetMainProgramHandle();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern IntPtr GetModuleHandleW(string name);
    }
}
