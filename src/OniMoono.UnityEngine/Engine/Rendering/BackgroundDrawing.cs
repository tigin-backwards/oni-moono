using System.Diagnostics;
using UnityEngine;

namespace OniMoono.Engine.Rendering
{
    /// The "Draw less in the background" setting: while another window has the focus, the frame
    /// loop runs on as usual and about one frame a second is drawn and presented
    /// (FrameRenderer). The game's full screen is a borderless window, which stays where it is when
    /// the player switches away, so without this it draws at full speed behind the other window.
    /// The first frame with the focus back is drawn. Only the focus counts: whether anything of the
    /// window still shows is not known on every system, and one frame a second still shows
    /// how the colony is doing on a second monitor.
    ///
    /// Start-up and loads draw as usual. A frame not drawn is not presented either, so no swap
    /// paces it: the main thread holds it to the display's refresh rate (FramePacing.HandedOver),
    /// without vsync too, where it would only run the game's frames faster than anything shows.
    internal static class BackgroundDrawing
    {
        /// The setting (Program).
        public static bool Enabled;

        /// The time between two drawn frames.
        internal static readonly long Interval = Stopwatch.Frequency;

        /// Neither starting nor loading a colony (tests set their own).
        internal static System.Func<bool> Playing = () => StartupProgress.Done && !Platform.MainThreadPump.Loading;

        static long drawnAt;
        static volatile bool holding;

        /// Frames are held back now: the presenters don't show the last picture again while none
        /// comes (StallRepeats; any thread).
        public static bool Holding => holding;

        /// Whether this frame is drawn (main thread, once a frame).
        public static bool DrawsFrame()
        {
            bool holds = Enabled && !PlayerLoop.HasFocus && Playing();
            if (holding && !holds) FramePacing.HandedOver(0);
            holding = holds;
            return Draws(holds, Stopwatch.GetTimestamp(), ref drawnAt);
        }

        internal static bool Draws(bool holds, long now, ref long drawnAt)
        {
            if (holds && now - drawnAt < Interval) return false;
            drawnAt = now;
            return true;
        }

        /// A frame ended without being presented.
        public static void NotPresented()
        {
            // What the frame recorded all the same (the game's draws into its textures) goes to the
            // device thread now, not a second's worth of it at once.
            GraphicsDevice.Current.FlushRecorded();
            FramePacing.HandedOver(FramePacing.RefreshPeriodOr(AsyncCamera.RefreshHz) * System.Math.Max(1, QualitySettings.vSyncCount));
        }
    }
}
