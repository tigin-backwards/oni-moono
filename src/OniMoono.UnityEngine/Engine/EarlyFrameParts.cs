using System.Diagnostics;

namespace OniMoono.Engine
{
    /// Frame stats (`--frame-stats`): what a frame's early+fixed phase spent its time on, for
    /// windows where that phase took more than it usually does (#220: 50 ms stalls in it while
    /// the camera panned on Linux, from a log that could not tell which part). Main thread only;
    /// added to only with frame stats on. Stopwatch ticks.
    ///
    /// The parts: the frame's start (last frame's texel copies, sweeps, FrameStart), the window's
    /// events (the platform's native poll, its callbacks inside it, and the platform's queries
    /// after it), the engine's other EarlyUpdate work, the Starts before the fixed steps, and the
    /// fixed steps.
    internal static class EarlyFrameParts
    {
        public const int Start = 0, Poll = 1, Window = 2, OtherEarly = 3, Starts = 4, Fixed = 5, Count = 6;

        static readonly string[] names = { "frame start", "window events", "window queries", "other early", "starts", "fixed" };

        /// This frame's parts (Poll and Window from the platform, the rest from PlayerLoop).
        public static readonly long[] Frame = new long[Count];

        /// This frame's fixed steps, key and pointer callbacks, and layout lookups (the platform's
        /// keyboard layout read at a key press, with the time it took).
        public static int FixedSteps, Keys, Pointer, Layouts;
        public static long LayoutTicks;

        static readonly long[] window = new long[Count];
        static int windowSteps, windowKeys, windowPointer, windowLayouts;
        static long windowLayoutTicks;

        static readonly long[] longest = new long[Count];
        static long longestTotal;
        static int longestSteps, longestKeys, longestPointer, longestLayouts;
        static long longestLayoutTicks;

        /// The platform's poll: its time without the native poll's own (`native`) is its queries.
        public static void PlatformPolled(long native, long all)
        {
            Frame[Poll] += native;
            Frame[Window] += all - native;
        }

        /// The frame's early+fixed phase ended.
        public static void EndFrame()
        {
            long total = 0;
            for (int i = 0; i < Count; i++)
            {
                window[i] += Frame[i];
                total += Frame[i];
            }
            windowSteps += FixedSteps;
            windowKeys += Keys;
            windowPointer += Pointer;
            windowLayouts += Layouts;
            windowLayoutTicks += LayoutTicks;
            if (total > longestTotal)
            {
                longestTotal = total;
                System.Array.Copy(Frame, longest, Count);
                longestSteps = FixedSteps;
                longestKeys = Keys;
                longestPointer = Pointer;
                longestLayouts = Layouts;
                longestLayoutTicks = LayoutTicks;
            }
            System.Array.Clear(Frame);
            FixedSteps = Keys = Pointer = Layouts = 0;
            LayoutTicks = 0;
        }

        /// The window's line, or null when its early+fixed phase took its usual time (under
        /// 0.5 ms a frame on average): the logs stay as they were.
        public static string TakeWindow(int frames, double earlyFixedMs)
        {
            string line = null;
            if (earlyFixedMs >= 0.5)
            {
                var text = new System.Text.StringBuilder($"early+fixed parts (ms/frame over {frames}): ");
                Parts(text, window, frames, windowSteps, windowKeys, windowPointer, windowLayouts, windowLayoutTicks);
                text.Append($"; the slowest frame's ({Ms(longestTotal):F1} ms): ");
                Parts(text, longest, 1, longestSteps, longestKeys, longestPointer, longestLayouts, longestLayoutTicks);
                line = text.ToString();
            }
            System.Array.Clear(window);
            System.Array.Clear(longest);
            windowSteps = windowKeys = windowPointer = windowLayouts = 0;
            windowLayoutTicks = longestTotal = 0;
            longestSteps = longestKeys = longestPointer = longestLayouts = 0;
            longestLayoutTicks = 0;
            return line;
        }

        static void Parts(System.Text.StringBuilder text, long[] parts, int frames, int steps, int keys, int pointer, int layouts, long layoutTicks)
        {
            for (int i = 0; i < Count; i++)
            {
                if (i > 0) text.Append(", ");
                text.Append($"{names[i]} {Ms(parts[i]) / frames:F2}");
                if (i == Poll) text.Append($" ({keys} keys, {pointer} pointer events, {layouts} layout reads {Ms(layoutTicks):F1} ms)");
                if (i == Fixed) text.Append($" ({steps} steps)");
            }
        }

        static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
    }
}
