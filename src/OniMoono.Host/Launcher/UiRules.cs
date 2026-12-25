#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace OniMoono.Host.Launcher
{
    /// A color, 0..1 per channel.
    internal readonly record struct Rgba(float R, float G, float B, float A = 1f)
    {
        public static Rgba Hex(uint rgb, float a = 1f) => new(((rgb >> 16) & 0xff) / 255f, ((rgb >> 8) & 0xff) / 255f, (rgb & 0xff) / 255f, a);
        public Rgba With(float a) => this with { A = a };
        /// This color over `under`, as one opaque color.
        public Rgba Over(Rgba under) => new(R * A + under.R * (1 - A), G * A + under.G * (1 - A), B * A + under.B * (1 - A));
    }

    /// A rectangle in the window's logical units (DIPs).
    internal readonly record struct Box(float X, float Y, float W, float H)
    {
        public float Right => X + W;
        public float Bottom => Y + H;
        public bool Contains(float x, float y) => x >= X && y >= Y && x < X + W && y < Y + H;
        public Box Inset(float d) => new(X + d, Y + d, W - 2 * d, H - 2 * d);
        public Box Inset(float h, float v) => new(X + h, Y + v, W - 2 * h, H - 2 * v);
    }

    /// The launcher's palette: the crash window's (the onimaxxing site's), dark or light
    /// (crash_window.c, cw_palette_for): Hover is its accent (hover:bg-accent), Ring its ring.
    /// Every text color, muted and disabled included, is at least 4.5:1 against the window, the
    /// sidebar, the panels, a hovered and a selected row (light's amber and green darker for it);
    /// Control, the outline of a check box, a switch, a field and a button, at least 3:1 against
    /// them. Border only divides (no control is drawn by it alone). Link is a link's color, Focus
    /// the keyboard's focus ring (FocusWidth units wide). HighContrast: Windows' contrast theme
    /// (FromSystem), drawn in the system's colors.
    internal sealed record Theme(bool Dark, Rgba Window, Rgba Sidebar, Rgba Text, Rgba Text2, Rgba Muted, Rgba Panel, Rgba Border, Rgba Hover,
        Rgba Selected, Rgba Ring, Rgba Primary, Rgba PrimaryText, Rgba Amber, Rgba Green, Rgba Field, Rgba Control, Rgba Link, Rgba Focus,
        float FocusWidth = 2, bool HighContrast = false)
    {
        /// `contrast`: macOS' Increase contrast (GNOME's high contrast): the same skin with its
        /// text at full contrast, stronger borders and outlines and a wider focus ring.
        public static Theme For(bool dark, bool contrast = false)
        {
            var t = dark
                ? new Theme(true, Rgba.Hex(0x191512), Rgba.Hex(0x100C0A), Rgba.Hex(0xE9E8E4), Rgba.Hex(0xC1BDB8), Rgba.Hex(0x948E89), Rgba.Hex(0x120F0C),
                    Rgba.Hex(0xFFFFFF, 0.10f).Over(Rgba.Hex(0x191512)), Rgba.Hex(0x272320), Rgba.Hex(0x2C2825), Rgba.Hex(0x68625E), Rgba.Hex(0xE9E8E4),
                    Rgba.Hex(0x100C0A), Rgba.Hex(0xD9A441), Rgba.Hex(0x8FBF8A), Rgba.Hex(0x120F0C), Rgba.Hex(0x86807B), Rgba.Hex(0xC1BDB8), Rgba.Hex(0xE9E8E4))
                : new Theme(false, Rgba.Hex(0xFFFCF6), Rgba.Hex(0xF7F4ED), Rgba.Hex(0x15110D), Rgba.Hex(0x413C38), Rgba.Hex(0x68625E), Rgba.Hex(0xF7F4ED),
                    Rgba.Hex(0xDDD9CF), Rgba.Hex(0xEBE7DE), Rgba.Hex(0xE5E0D6), Rgba.Hex(0x948E89), Rgba.Hex(0x15110D),
                    Rgba.Hex(0xFAFAFA), Rgba.Hex(0x80570B), Rgba.Hex(0x33662F), Rgba.Hex(0xFFFFFF), Rgba.Hex(0x77716B), Rgba.Hex(0x413C38), Rgba.Hex(0x15110D));
            if (!contrast) return t;
            // Each text color a step toward full contrast, the outlines where the secondary text
            // was, the dividers where the outlines were.
            var full = Rgba.Hex(dark ? 0xFFFFFFu : 0x000000u);
            return t with
            {
                Text = full,
                Text2 = t.Text,
                Muted = t.Text2,
                Link = t.Text,
                Focus = full,
                FocusWidth = 3,
                Border = t.Control,
                Control = t.Text2,
                Primary = full,
            };
        }

        /// Windows' contrast theme as the launcher's palette (docs/LAUNCHER.md, "Contrast
        /// themes"): the window, its text and the disabled text, the selection's colors for the
        /// primary button and the scroll bars, the button text for the controls' outlines and
        /// the link color for links. A hovered and a selected row are the window tinted toward
        /// the text, as far as every text color keeps 4.5:1 on them. A system color that doesn't
        /// reach the contrast its use needs gives way to the window's text.
        public static Theme FromSystem(SystemColors c)
        {
            static bool Reads(Rgba x, Rgba on, double ratio) => RichText.Contrast(x, on) >= ratio;
            var window = c.Window;
            var text = c.WindowText;
            bool dark = RichText.Luminance(window) < RichText.Luminance(text);
            var panel = Reads(text, c.ButtonFace, 4.5) && Reads(c.GrayText, c.ButtonFace, 4.5) ? c.ButtonFace : window;
            var muted = Reads(c.GrayText, window, 4.5) && Reads(c.GrayText, panel, 4.5) ? c.GrayText : text;
            var link = Reads(c.HotLight, window, 4.5) && Reads(c.HotLight, panel, 4.5) ? c.HotLight : text;
            Rgba[] texts = [text, muted, link];
            // The farthest a row may go from the window toward `ink` (at most 22 %) with every
            // text color still readable on it.
            int Room(Rgba ink)
            {
                for (int step = 22; step > 0; step--)
                {
                    var tinted = UiRules.Mix(window, ink, step / 100f);
                    if (Array.TrueForAll(texts, x => Reads(x, tinted, 4.5))) return step;
                }
                return 0;
            }
            // Toward the text, or away from it when that leaves more room (a dark gray window
            // whose disabled text is close to 4.5:1 darkens).
            var away = Rgba.Hex(dark ? 0x000000u : 0xFFFFFFu);
            int toText = Room(text), toAway = Room(away);
            var (ink, room) = RichText.Contrast(UiRules.Mix(window, text, toText / 100f), window) >= RichText.Contrast(UiRules.Mix(window, away, toAway / 100f), window)
                ? (text, toText) : (away, toAway);
            var selected = UiRules.Mix(window, ink, room / 100f);
            var hover = UiRules.Mix(window, ink, room / 200f);
            Rgba[] surfaces = [window, panel, hover, selected];
            bool OnAll(Rgba x, double ratio) => Array.TrueForAll(surfaces, s => Reads(x, s, ratio));
            var control = OnAll(c.ButtonText, 3) ? c.ButtonText : text;
            var border = OnAll(c.GrayText, 3) ? c.GrayText : text;
            var highlight = OnAll(c.Highlight, 3) ? c.Highlight : text;
            bool selection = Reads(c.HighlightText, c.Highlight, 4.5) && OnAll(c.Highlight, 3);
            var primary = selection ? c.Highlight : text;
            var primaryText = selection ? c.HighlightText : window;
            return new Theme(dark, window, window, text, text, muted, panel, border, hover, selected, highlight, primary, primaryText,
                text, text, window, control, link, text, FocusWidth: 3, HighContrast: true);
        }
    }

    /// Windows' system colors a contrast theme sets (GetSysColor): the window and its text, the
    /// disabled text, the selection, the buttons and the links.
    internal readonly record struct SystemColors(Rgba Window, Rgba WindowText, Rgba GrayText, Rgba Highlight, Rgba HighlightText,
        Rgba ButtonFace, Rgba ButtonText, Rgba HotLight)
    {
        /// Windows 11's contrast themes, by the names ONI_LAUNCHER_CONTRAST takes (the captures
        /// and the tests: the system's own setting is never changed for them).
        public static SystemColors? Named(string name) => name switch
        {
            "aquatic" => new(Rgba.Hex(0x202020), Rgba.Hex(0xFFFFFF), Rgba.Hex(0xA6A6A6), Rgba.Hex(0x8EE3F0), Rgba.Hex(0x263B50), Rgba.Hex(0x202020), Rgba.Hex(0xFFFFFF), Rgba.Hex(0x75E9FC)),
            "desert" => new(Rgba.Hex(0xFFFAEF), Rgba.Hex(0x3D3D3D), Rgba.Hex(0x676767), Rgba.Hex(0x903909), Rgba.Hex(0xFFF5E3), Rgba.Hex(0xFFFAEF), Rgba.Hex(0x202020), Rgba.Hex(0x1C5E75)),
            "dusk" => new(Rgba.Hex(0x2D3236), Rgba.Hex(0xFFFFFF), Rgba.Hex(0xA6A6A6), Rgba.Hex(0xA1BFDE), Rgba.Hex(0x212D3B), Rgba.Hex(0x2D3236), Rgba.Hex(0xB6F6F0), Rgba.Hex(0x70EBDE)),
            "night-sky" => new(Rgba.Hex(0x000000), Rgba.Hex(0xFFFFFF), Rgba.Hex(0xA6A6A6), Rgba.Hex(0xD6B4FD), Rgba.Hex(0x2B2B2B), Rgba.Hex(0x000000), Rgba.Hex(0xFFEE32), Rgba.Hex(0x8080FF)),
            _ => null,
        };

        /// A COLORREF (0x00BBGGRR) as a color.
        public static Rgba FromColorRef(uint c) => new((c & 0xff) / 255f, ((c >> 8) & 0xff) / 255f, ((c >> 16) & 0xff) / 255f);
    }

    /// The launcher toolkit's plain choices (Ui): the pointer's shape and a widget's look by its
    /// state, and the hit targets' smallest size.
    internal static class UiRules
    {
        /// Where Tab (`back`: Shift+Tab) goes from the widget `at` (-1: none) in drawing order. A
        /// group is one stop, entered at its first widget; from a list's row Tab goes through the
        /// row's own buttons (`Row`: the row's id) before it leaves the list.
        public static int TabTo(IReadOnlyList<(string Id, string Group, string Row)> order, int at, bool back)
        {
            int n = order.Count, step = back ? -1 : 1;
            if (at < 0) return First(back ? n - 1 : 0);
            int next = (at + step + n) % n;
            var row = order[at].Row.Length > 0 ? order[at].Row : order[at].Id;
            if (back ? order[at].Row.Length > 0 && (order[next].Row == row || order[next].Id == row) : order[next].Row == row) return next;
            if (order[at].Group.Length > 0)
                while (next != at && order[next].Group == order[at].Group) next = (next + step + n) % n;
            return First(next);

            int First(int i)
            {
                if (back && order[i].Group.Length > 0)
                    while (i > 0 && order[i - 1].Group == order[i].Group) i--;
                return i;
            }
        }

        /// Where an arrow key goes from `at` within its group: from row to row, past the rows' own
        /// buttons; Left and Right (`along`) go through a row and its buttons where the group's rows
        /// have any. `at` when there is nowhere to go.
        public static int ArrowTo(IReadOnlyList<(string Id, string Group, string Row)> order, int at, bool forward, bool along)
        {
            string group = order[at].Group;
            var row = order[at].Row.Length > 0 ? order[at].Row : order[at].Id;
            int step = forward ? 1 : -1;
            bool In(int i) => i >= 0 && i < order.Count && order[i].Group == group;
            if (along && order.Any(o => o.Group == group && o.Row.Length > 0))
                return In(at + step) && (order[at + step].Row == row || order[at + step].Id == row) ? at + step : at;
            for (int i = at + step; In(i); i += step)
                if (order[i].Row.Length == 0 && order[i].Id != row) return i;
            return at;
        }

        /// SDL_SystemCursor's values.
        public const int SystemCursorDefault = 0, SystemCursorText = 1, SystemCursorPointer = 11;

        /// The pointer's shape for a kind of element: a hand over what clicks, a beam over text.
        public enum Element { Plain, Clickable, Text }

        public static int CursorFor(Element e) => e switch
        {
            Element.Clickable => SystemCursorPointer,
            Element.Text => SystemCursorText,
            _ => SystemCursorDefault,
        };

        /// How a widget looks this frame.
        public enum Look { Normal, Hover, Pressed, Disabled }

        public static Look LookFor(bool enabled, bool hot, bool held) => !enabled ? Look.Disabled : held ? Look.Pressed : hot ? Look.Hover : Look.Normal;

        /// An eased value between `from` and `to` (ease-out cubic) `elapsed` ms into a `duration`
        /// ms animation, and whether it still runs.
        public static (float Value, bool Running) Ease(float from, float to, long elapsed, long duration)
        {
            if (duration <= 0 || elapsed >= duration) return (to, false);
            float t = Math.Max(0, elapsed) / (float)duration, e = 1 - (1 - t) * (1 - t) * (1 - t);
            return (from + (to - from) * e, true);
        }

        /// A color between two (each channel straight).
        public static Rgba Mix(Rgba a, Rgba b, float t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);

        /// The smallest height of a hit target (a check box, a chip, a link), padded around a
        /// smaller drawing.
        public const float MinTarget = 32;

        public static Box Target(Box b)
        {
            float h = Math.Max(b.H, MinTarget), w = Math.Max(b.W, MinTarget);
            return new Box(b.X - (w - b.W) / 2, b.Y - (h - b.H) / 2, w, h);
        }
    }
}
