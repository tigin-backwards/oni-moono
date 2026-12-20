#nullable enable
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ObjC = OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Host.Launcher
{
    /// What the system asks of the launcher's contrast (docs/LAUNCHER.md, "Contrast themes"):
    /// Windows' contrast theme on (SPI_GETHIGHCONTRAST) and its colors (GetSysColor), macOS'
    /// Increase contrast (NSWorkspace.accessibilityDisplayShouldIncreaseContrast), GNOME's high
    /// contrast (gsettings, read once, as Motion reads enable-animations). Windows and macOS are
    /// read each frame, so a change shows at once. ONI_LAUNCHER_CONTRAST (captures and tests)
    /// overrides it: off, increase, or a contrast theme's name (SystemColors.Named). Anything
    /// missing reads as no contrast setting.
    internal static unsafe class SystemContrast
    {
        /// The system's contrast theme's colors, or null; Increase: the skin's own variant.
        public readonly record struct Setting(SystemColors? Colors, bool Increase);

        static readonly string? forced = Environment.GetEnvironmentVariable("ONI_LAUNCHER_CONTRAST");
        static bool? gnome;
        static nint workspace;
        static bool broken;

        public static Setting Read()
        {
            if (!string.IsNullOrEmpty(forced))
                return forced == "increase" ? new(null, true) : new(SystemColors.Named(forced), false);
            if (broken) return default;
            try
            {
                if (OperatingSystem.IsWindows()) return Windows();
                if (OperatingSystem.IsMacOS()) return new(null, Mac());
                return new(null, gnome ??= Gnome());
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or System.ComponentModel.Win32Exception or InvalidOperationException or System.IO.IOException)
            {
                broken = true;
                return default;
            }
        }

        static Setting Windows()
        {
            var hc = new HighContrast { Size = (uint)sizeof(HighContrast) };
            if (!SystemParametersInfoW(0x42, hc.Size, &hc, 0) || (hc.Flags & 1) == 0) return default; // SPI_GETHIGHCONTRAST, HCF_HIGHCONTRASTON
            static Rgba C(int index) => SystemColors.FromColorRef(GetSysColor(index));
            return new(new SystemColors(C(5), C(8), C(17), C(13), C(14), C(15), C(18), C(26)), false);
        }

        static bool Mac()
        {
            if (workspace == 0) workspace = ObjC.Send(ObjC.Class("NSWorkspace"), ObjC.Sel("sharedWorkspace"));
            return workspace != 0 && ObjC.SendBool(workspace, ObjC.Sel("accessibilityDisplayShouldIncreaseContrast"));
        }

        static bool Gnome()
        {
            using var p = Process.Start(new ProcessStartInfo("gsettings", "get org.gnome.desktop.a11y.interface high-contrast")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            });
            if (p == null) return false;
            var answer = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(1000)) { p.Kill(); return false; }
            return p.ExitCode == 0 && answer.Trim() == "true";
        }

        [StructLayout(LayoutKind.Sequential)] struct HighContrast { public uint Size, Flags; public nint Scheme; }

        [DllImport("user32.dll", ExactSpelling = true)]
        static extern bool SystemParametersInfoW(uint action, uint param, HighContrast* value, uint winIni);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern uint GetSysColor(int index);
    }
}
