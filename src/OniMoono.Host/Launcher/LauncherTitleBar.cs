#nullable enable
using System;

namespace OniMoono.Host.Launcher
{
    /// The title bar's strip (docs/LAUNCHER.md, "Title bar"): on Windows and macOS the window's
    /// top is the launcher's, the app's icon and name in the sidebar's column (after the traffic
    /// lights on macOS) and, on Windows, the minimize, maximize (restore) and close buttons at the
    /// right in Windows 11's look. Linux keeps the window manager's title bar.
    internal sealed unsafe partial class LauncherWindow
    {
        internal enum Chrome { System, Windows, Mac }

        Chrome chrome;
        /// The window has the keyboard's focus (the strip's title and glyphs dim without it).
        bool windowFocused;

        /// The strip's height (0: the system's title bar).
        float Top => chrome switch { Chrome.Windows => TitleBar.Height, Chrome.Mac => MacTitleBar.Height, _ => 0 };

        /// The pages' first line: 32 below the window's top, or 12 below the strip.
        float PageTop => Top > 0 ? Top + 12 : 32;

        /// What the pages' layout moves down for the strip.
        float Lift => PageTop - 32;

        /// The window's title bar made the launcher's, before the window shows.
        static Chrome TakeTitleBar(nint window)
        {
            if (OperatingSystem.IsWindows() && WinTitleBar.Install(Sdl.WindowPointer(window, "SDL.window.win32.hwnd"))) return Chrome.Windows;
            if (OperatingSystem.IsMacOS() && MacTitleBar.Apply(Sdl.WindowPointer(window, "SDL.window.cocoa.window"))) return Chrome.Mac;
            return Chrome.System;
        }

        static string CaptionId(TitleBar.Part part) => part switch
        {
            TitleBar.Part.Minimize => "caption:minimize",
            TitleBar.Part.Maximize => "caption:maximize",
            _ => "caption:close",
        };

        /// The strip over everything else (a dialog's shade included, as a native title bar).
        void TitleStrip(float display)
        {
            if (chrome == Chrome.System) return;
            var t = g.T;
            float top = Top;
            if (chrome == Chrome.Windows)
            {
                // What else takes the pointer in the strip: not the strip that drags.
                WinTitleBar.Widgets = ui.Reach.ToArray();
                WinTitleBar.Scale = display;
            }
            g.Fill(new Box(0, 0, SidebarWidth, top), t.Sidebar);
            g.Fill(new Box(SidebarWidth - 1, 0, 1, top), t.Border.Over(t.Sidebar));
            g.Fill(new Box(SidebarWidth, 0, width - SidebarWidth, top), t.Window);
            // The icon and the name (the window's title: not read again).
            bool mac = chrome == Chrome.Mac;
            float x = mac ? (MacTitleBar.InFullScreen ? 16 : MacTitleBar.Lights) : 12;
            if (logo != 0) g.Picture(logo, new Box(x, (top - 16) / 2, 16, 16));
            var face = mac ? Face.SemiBold : Face.Regular;
            float size = mac ? 13 : 12;
            ui.Quiet(true);
            g.Text("Moono", x + 16 + (mac ? 6 : 12), (top - g.LineHeight(face, size)) / 2, face, size, windowFocused ? t.Text : t.Muted);
            ui.Quiet(false);
            if (chrome == Chrome.Windows) CaptionButtons(display);
        }

        /// Windows 11's caption buttons: hover and press as the system draws its own (WinUI's
        /// title bar colors), Close red under the pointer (in a contrast theme each button takes
        /// the selection's colors), the glyphs dimmed in a window without the focus unless the
        /// pointer is on them. The pointer's hover and press come from
        /// Windows (WinTitleBar), a script's and a screen reader's from Ui.
        void CaptionButtons(float display)
        {
            var t = g.T;
            bool maximized = WinTitleBar.Maximized;
            foreach (var part in TitleBar.Buttons)
            {
                var b = TitleBar.Button(part, width);
                var id = CaptionId(part);
                bool click = ui.Clicked(id, b, hand: false, focusable: false);
                var name = part switch
                {
                    TitleBar.Part.Minimize => L("MINIMIZE"),
                    TitleBar.Part.Maximize => maximized ? L("RESTORE") : L("MAXIMIZE"),
                    _ => L("CLOSE"),
                };
                ui.Mark(id, AxRole.Button, label: name);
                bool hover = WinTitleBar.Hover == part || ui.Hot == id;
                bool pressed = WinTitleBar.Pressed == part && WinTitleBar.Hover == part || ui.Held(id);
                bool close = part == TitleBar.Part.Close;
                var red = Rgba.Hex(0xC42B1C);
                Rgba glyph = windowFocused || hover ? t.Text : t.Muted;
                if (t.HighContrast && (hover || pressed))
                {
                    // A contrast theme: the selection's colors, Close's red included.
                    g.Fill(b, t.Primary);
                    glyph = t.PrimaryText;
                }
                else if (close && (hover || pressed))
                {
                    g.Fill(b, pressed ? red.With(0.9f) : red);
                    glyph = Rgba.Hex(0xFFFFFF, pressed ? 0.7f : 1f);
                }
                else if (pressed)
                {
                    g.Fill(b, t.Text.With(t.Dark ? 0.04f : 0.024f));
                    glyph = t.Text.With(t.Dark ? 0.77f : 0.62f);
                }
                else if (hover) g.Fill(b, t.Text.With(t.Dark ? 0.06f : 0.035f));
                Glyph(part, b, maximized, glyph, display);
                if (click) WinTitleBar.Command(part);
            }
        }

        /// A caption button's glyph, 10 units square at its middle, its lines on whole pixels.
        void Glyph(TitleBar.Part part, Box b, bool maximized, Rgba c, float s)
        {
            if (s <= 0) s = 1;
            float line = Math.Max(1, MathF.Round(s)), size = MathF.Round(10 * s);
            float x0 = MathF.Round((b.X + b.W / 2) * s - size / 2), y0 = MathF.Round((b.Y + b.H / 2) * s - size / 2);
            // Pixels to the window's logical units.
            Box P(float x, float y, float w, float h) => new(x / s, y / s, w / s, h / s);
            // A square's outline, four lines (a rounded outline this small fills in).
            void Square(float x, float y, float size)
            {
                g.Fill(P(x, y, size, line), c);
                g.Fill(P(x, y + size - line, size, line), c);
                g.Fill(P(x, y + line, line, size - 2 * line), c);
                g.Fill(P(x + size - line, y + line, line, size - 2 * line), c);
            }
            switch (part)
            {
                case TitleBar.Part.Minimize:
                    g.Fill(P(x0, y0 + MathF.Round(size / 2), size, line), c);
                    break;
                case TitleBar.Part.Maximize when !maximized:
                    Square(x0, y0, size);
                    break;
                case TitleBar.Part.Maximize:
                {
                    // Restore: a square, and the edges of one behind it up and to the right.
                    float back = MathF.Round(2 * s), front = size - back;
                    Square(x0, y0 + back, front);
                    g.Fill(P(x0 + back, y0, front, line), c);
                    g.Fill(P(x0 + size - line, y0, line, front), c);
                    break;
                }
                default:
                {
                    float x1 = (x0 + size) / s, y1 = (y0 + size) / s, xa = x0 / s, ya = y0 / s;
                    g.Stroke([(xa, ya), (x1, y1)], line / s, c);
                    g.Stroke([(x1, ya), (xa, y1)], line / s, c);
                    break;
                }
            }
        }
    }
}
