using System;
using System.Runtime.InteropServices;
using OniMoono.Desktop.D3d11;

namespace OniMoono.Desktop
{
    /// Windows: the game window's title bar in the game's dark slate (Moono Tweaks' "Dark title
    /// bar"; the original's is the system's, white in Windows' light mode). The bar stays Windows'
    /// own, with its buttons, snap layouts and menu: only its colors are set, through
    /// DwmSetWindowAttribute. Windows 10 (from 20H1) has the dark bar without the colors, and an
    /// older one keeps its bar (the calls fail). Under a contrast theme nothing is set. Off: no
    /// call at all.
    internal static unsafe class Win32TitleBar
    {
        /// The player's choice, set before a window is made (the game's process, and the
        /// sandbox's launcher, whose window shows the game).
        public static bool Dark;

        // COLORREFs (0x00BBGGRR): the slate of the game's own panels, and the near-white of its text.
        const uint Caption = 0x382C28, Text = 0xEBE4E1;

        /// Before the window is shown, so that it never shows the other bar.
        public static void Apply(IntPtr hwnd)
        {
            if (!Dark || hwnd == IntPtr.Zero || Contrast()) return;
            Set(hwnd, 20, 1); // DWMWA_USE_IMMERSIVE_DARK_MODE
            Set(hwnd, 35, Caption); // DWMWA_CAPTION_COLOR
            Set(hwnd, 36, Text); // DWMWA_TEXT_COLOR
        }

        static void Set(IntPtr hwnd, uint attribute, uint value) => _ = DwmSetWindowAttribute(hwnd, attribute, &value, sizeof(uint));

        static bool Contrast()
        {
            var hc = new HighContrast { Size = (uint)sizeof(HighContrast) };
            return SystemParametersInfoW(0x42, hc.Size, &hc, 0) != 0 && (hc.Flags & 1) != 0; // SPI_GETHIGHCONTRAST, HCF_HIGHCONTRASTON
        }

        [NotNative("a window call (user32, dwmapi), outside the renderer's binding: not declared to the check")]
        [StructLayout(LayoutKind.Sequential)]
        struct HighContrast
        {
            public uint Size, Flags;
            public IntPtr DefaultScheme;
        }

        [NotNative("a window call (user32, dwmapi), outside the renderer's binding: not declared to the check")]
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, uint* value, uint size);

        [NotNative("a window call (user32, dwmapi), outside the renderer's binding: not declared to the check")]
        [DllImport("user32.dll")]
        static extern int SystemParametersInfoW(uint action, uint param, HighContrast* value, uint winIni);
    }
}
