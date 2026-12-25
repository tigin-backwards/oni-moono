#nullable enable
using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Launcher
{
    /// Windows' text size (Settings, Accessibility, Text size: 100 to 225 %), 1 elsewhere. The
    /// whole window grows by it, as a browser's page zoomed. Read again twice a second, so a
    /// change shows at once. ONI_LAUNCHER_TEXT_SIZE=150 (tests) overrides it.
    internal static unsafe class SystemTextSize
    {
        static readonly string? forced = Environment.GetEnvironmentVariable("ONI_LAUNCHER_TEXT_SIZE");
        static float scale = 1;
        static long read = long.MinValue / 2;

        public static float Scale
        {
            get
            {
                if (Environment.TickCount64 - read < 500) return scale;
                read = Environment.TickCount64;
                return scale = Math.Clamp(Percent(), 100, 225) / 100f;
            }
        }

        static int Percent()
        {
            if (!string.IsNullOrEmpty(forced)) return int.TryParse(forced, CultureInfo.InvariantCulture, out var f) ? f : 100;
            if (!OperatingSystem.IsWindows()) return 100;
            uint value, size = 4;
            // HKEY_CURRENT_USER, RRF_RT_REG_DWORD; no such value until it is first changed.
            fixed (char* key = "Software\\Microsoft\\Accessibility", name = "TextScaleFactor")
                return RegGetValueW(unchecked((nint)(int)0x80000001), key, name, 0x10, null, &value, &size) == 0 ? (int)value : 100;
        }

        [DllImport("advapi32.dll", ExactSpelling = true)]
        static extern int RegGetValueW(nint key, char* subkey, char* value, uint flags, uint* type, void* data, uint* size);
    }
}
