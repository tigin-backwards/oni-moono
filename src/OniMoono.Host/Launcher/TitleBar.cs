#nullable enable
using System;

namespace OniMoono.Host.Launcher
{
    /// The launcher's own title bar on Windows and macOS (docs/LAUNCHER.md, "Title bar"): a strip
    /// across the window's top, the window's caption buttons at its right on Windows (Windows 11's:
    /// 46 units wide each, the strip's height). Where a point of it falls, for Windows'
    /// WM_NCHITTEST (WinTitleBar). Plain .NET: the tests compile it in.
    internal static class TitleBar
    {
        /// The strip's height on Windows, in logical units (macOS: its own title bar's, MacTitleBar).
        public const float Height = 32;
        public const float ButtonWidth = 46;

        /// What a point of the window's top is: the page (Client), the strip that drags the window
        /// (Caption), the top edge and corners that resize it, or a caption button.
        public enum Part { Client, Caption, Top, TopLeft, TopRight, Minimize, Maximize, Close }

        /// A caption button's box in a window `width` units wide: Close at the right, Maximize
        /// (Restore) and Minimize left of it.
        public static Box Button(Part part, float width, float height = Height) => part switch
        {
            Part.Close => new Box(width - ButtonWidth, 0, ButtonWidth, height),
            Part.Maximize => new Box(width - 2 * ButtonWidth, 0, ButtonWidth, height),
            Part.Minimize => new Box(width - 3 * ButtonWidth, 0, ButtonWidth, height),
            _ => throw new ArgumentOutOfRangeException(nameof(part)),
        };

        /// The caption buttons, right to left.
        public static readonly Part[] Buttons = [Part.Close, Part.Maximize, Part.Minimize];

        /// The part of the window at (x, y), in the client area's pixels of a window `width` pixels
        /// wide at `scale` pixels a logical unit. `resize`: the top resize edge's height in pixels
        /// (none while maximized, as a native window's). `widgets`: the boxes (logical units) of
        /// what takes the pointer within the strip; the strip drags elsewhere.
        public static Part HitTest(float x, float y, float width, float scale, bool maximized, float resize, ReadOnlySpan<Box> widgets, bool buttons = true, float height = Height)
        {
            if (scale <= 0) scale = 1;
            if (!maximized && y >= 0 && y < resize)
                return x < resize ? Part.TopLeft : x >= width - resize ? Part.TopRight : Part.Top;
            float lx = x / scale, ly = y / scale, lw = width / scale;
            if (ly < 0 || ly >= height) return Part.Client;
            if (buttons)
                foreach (var p in Buttons)
                    if (Button(p, lw, height).Contains(lx, ly)) return p;
            foreach (var w in widgets)
                if (w.Contains(lx, ly)) return Part.Client;
            return Part.Caption;
        }

        /// Windows' WM_NCHITTEST answer for a part (winuser.h's HT values).
        public static int WindowsCode(Part part) => part switch
        {
            Part.Caption => 2,     // HTCAPTION
            Part.Top => 12,        // HTTOP
            Part.TopLeft => 13,    // HTTOPLEFT
            Part.TopRight => 14,   // HTTOPRIGHT
            Part.Minimize => 8,    // HTMINBUTTON (HTREDUCE)
            Part.Maximize => 9,    // HTMAXBUTTON (HTZOOM): Windows 11's snap layouts on hover
            Part.Close => 20,      // HTCLOSE
            _ => 1,                // HTCLIENT
        };

        /// The caption button a WM_NCMOUSEMOVE's or WM_NCLBUTTON…'s hit code names (Client for
        /// any other).
        public static Part ButtonOf(nint code) => code switch
        {
            8 => Part.Minimize,
            9 => Part.Maximize,
            20 => Part.Close,
            _ => Part.Client,
        };
    }
}
