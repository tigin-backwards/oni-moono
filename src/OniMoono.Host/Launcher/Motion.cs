#nullable enable
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Launcher
{
    /// Whether the system asks for less motion (the launcher's animations then jump to their end):
    /// Windows' "Animation effects" (SPI_GETCLIENTAREAANIMATION), macOS' Reduce motion
    /// (NSWorkspace.accessibilityDisplayShouldReduceMotion), GNOME's enable-animations
    /// (gsettings). Read once; unknown means animate.
    internal static unsafe class Motion
    {
        static bool? reduced;

        public static bool Reduced => reduced ??= Read();

        static bool Read()
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    int on = 1;
                    return SystemParametersInfoW(0x1042, 0, &on, 0) && on == 0;
                }
                if (OperatingSystem.IsMacOS())
                {
                    var objc = NativeLibrary.Load("/usr/lib/libobjc.dylib");
                    var getClass = (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(objc, "objc_getClass");
                    var sel = (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(objc, "sel_registerName");
                    var send = NativeLibrary.GetExport(objc, "objc_msgSend");
                    NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
                    nint workspace;
                    fixed (byte* c = "NSWorkspace\0"u8) fixed (byte* s = "sharedWorkspace\0"u8)
                        workspace = ((delegate* unmanaged<nint, nint, nint>)send)(getClass(c), sel(s));
                    if (workspace == 0) return false;
                    fixed (byte* s = "accessibilityDisplayShouldReduceMotion\0"u8)
                        return ((delegate* unmanaged<nint, nint, byte>)send)(workspace, sel(s)) != 0;
                }
                // Linux: GNOME's setting, when gsettings is there.
                using var p = Process.Start(new ProcessStartInfo("gsettings", "get org.gnome.desktop.interface enable-animations")
                {
                    RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                });
                if (p == null) return false;
                var answer = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(1000)) { p.Kill(); return false; }
                return p.ExitCode == 0 && answer.Trim() == "false";
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or System.IO.IOException)
            {
                return false;
            }
        }

        [DllImport("user32.dll")]
        static extern bool SystemParametersInfoW(uint action, uint param, int* value, uint winIni);
    }
}
