#nullable enable
using System;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Launcher
{
    /// Where the launcher's window was when it closed (LauncherState): its top left corner in the
    /// desktop's units, its size in logical units (so that it is as large on a display of another
    /// scale), and whether it was maximized (its size and corner are then the restored window's).
    internal sealed record WindowPlace(int X, int Y, float W, float H, bool Maximized)
    {
        /// A display's area without its taskbar, or a window's, in the desktop's units.
        internal readonly record struct Area(int X, int Y, int W, int H)
        {
            public int Right => X + W;
            public int Bottom => Y + H;
        }

        /// A window's borders and title bar around its content.
        internal readonly record struct Edges(int Top, int Left, int Bottom, int Right);

        /// How far a window's reported place and size are from the ones asked for (SDL on Windows
        /// counts the caption the launcher took off: a window asked for at y is above it, and
        /// taller). What is kept is what to ask for, or the window would move at every start.
        internal readonly record struct Skew(int X, int Y, int W, int H)
        {
            public Area Asked(Area shown) => new(shown.X - X, shown.Y - Y, shown.W - W, shown.H - H);
            /// The edges around the asked place for the ones around the shown window.
            public Edges Around(Edges shown) => new(shown.Top - Y, shown.Left - X, shown.Bottom + Y + H, shown.Right + X + W);
        }

        /// The window's content within a display: no larger than fits with its borders, moved as
        /// little as brings all of it on the display (`x`, `y` null: centered).
        public static Area Fit(Area display, Edges edges, int? x, int? y, int w, int h)
        {
            w = Math.Max(1, Math.Min(w, display.W - edges.Left - edges.Right));
            h = Math.Max(1, Math.Min(h, display.H - edges.Top - edges.Bottom));
            int left = display.X + edges.Left, top = display.Y + edges.Top;
            int lastX = Math.Max(left, display.Right - edges.Right - w), lastY = Math.Max(top, display.Bottom - edges.Bottom - h);
            return new Area(Math.Clamp(x ?? (left + lastX) / 2, left, lastX), Math.Clamp(y ?? (top + lastY) / 2, top, lastY), w, h);
        }

        /// The display (its index) a corner kept from last time is on, or -1: that monitor is gone.
        /// (`reach`: how far the window may have hung off its left or top edge.)
        public static int DisplayOf(ReadOnlySpan<Area> displays, int x, int y, int reach)
        {
            for (int i = 0; i < displays.Length; i++)
                if (x >= displays[i].X && x < displays[i].Right && y >= displays[i].Y && y < displays[i].Bottom) return i;
            for (int i = 0; i < displays.Length; i++)
                if (x + reach >= displays[i].X && x < displays[i].Right && y + reach >= displays[i].Y && y < displays[i].Bottom) return i;
            return -1;
        }

        public JsonObject ToJson() => new() { ["x"] = X, ["y"] = Y, ["w"] = W, ["h"] = H, ["maximized"] = Maximized };

        /// Null for anything that is no window's place.
        public static WindowPlace? From(JsonNode? node)
        {
            if (node is not JsonObject o) return null;
            double? Number(string name) => o[name] is JsonValue v && v.TryGetValue<double>(out var d) && Math.Abs(d) < 1e6 ? d : null;
            if (Number("x") is not { } x || Number("y") is not { } y || Number("w") is not { } w || Number("h") is not { } h || w < 100 || h < 100) return null;
            return new WindowPlace((int)x, (int)y, (float)w, (float)h, o["maximized"] is JsonValue m && m.TryGetValue<bool>(out var max) && max);
        }
    }
}
