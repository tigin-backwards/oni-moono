#nullable enable
using System;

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
    /// them. Border only divides (no control is drawn by it alone). The focus ring is Text.
    internal sealed record Theme(bool Dark, Rgba Window, Rgba Sidebar, Rgba Text, Rgba Text2, Rgba Muted, Rgba Panel, Rgba Border, Rgba Hover,
        Rgba Selected, Rgba Ring, Rgba Primary, Rgba PrimaryText, Rgba Amber, Rgba Green, Rgba Field, Rgba Control)
    {
        public static Theme For(bool dark) => dark
            ? new(true, Rgba.Hex(0x191512), Rgba.Hex(0x100C0A), Rgba.Hex(0xE9E8E4), Rgba.Hex(0xC1BDB8), Rgba.Hex(0x948E89), Rgba.Hex(0x120F0C),
                Rgba.Hex(0xFFFFFF, 0.10f).Over(Rgba.Hex(0x191512)), Rgba.Hex(0x272320), Rgba.Hex(0x2C2825), Rgba.Hex(0x68625E), Rgba.Hex(0xE9E8E4),
                Rgba.Hex(0x100C0A), Rgba.Hex(0xD9A441), Rgba.Hex(0x8FBF8A), Rgba.Hex(0x120F0C), Rgba.Hex(0x86807B))
            : new(false, Rgba.Hex(0xFFFCF6), Rgba.Hex(0xF7F4ED), Rgba.Hex(0x15110D), Rgba.Hex(0x413C38), Rgba.Hex(0x68625E), Rgba.Hex(0xF7F4ED),
                Rgba.Hex(0xDDD9CF), Rgba.Hex(0xEBE7DE), Rgba.Hex(0xE5E0D6), Rgba.Hex(0x948E89), Rgba.Hex(0x15110D),
                Rgba.Hex(0xFAFAFA), Rgba.Hex(0x80570B), Rgba.Hex(0x33662F), Rgba.Hex(0xFFFFFF), Rgba.Hex(0x77716B));
    }

    /// The launcher toolkit's plain choices (Ui): the pointer's shape and a widget's look by its
    /// state, and the hit targets' smallest size.
    internal static class UiRules
    {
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
