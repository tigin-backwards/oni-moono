using System;
using UnityEngine;

namespace OniMoono.Engine.Platform
{
    /// Unity's pointer coordinates for a pointer on a pixel given from the top left, as the
    /// original player reports them (PerfProbe pointer.txt: column 640, row 360 of a 1280x720
    /// screen is Input.mousePosition (640, 359) and Event.mousePosition (640, 361)).
    internal static class PointerPixels
    {
        /// Input.mousePosition: from the bottom left, the bottom row 0.
        public static Vector2 Screen(Vector2 topLeft, float height) => new(topLeft.x, height - 1f - topLeft.y);

        /// Input.mousePosition in Klei's Mac player: from the bottom left edge (AppKit's own
        /// coordinates, no row less), in whole pixels. Measured (macos-metal.md §19.7): the pointer
        /// 40 points above the window's bottom read y 40 at 1x and 80 at 2x (ours, as on other
        /// platforms, gave 39 and 79), and in a 1600x900 fullscreen window on a 1920x1080 display
        /// 33 (33.3 unrounded).
        public static Vector2 ScreenMac(Vector2 topLeft, float height) => new(MathF.Floor(topLeft.x), MathF.Floor(height - topLeft.y));

        /// Event.mousePosition: the screen height less the screen position's y.
        public static Vector2 Gui(Vector2 screen, float height) => new(screen.x, height - screen.y);
    }
}
