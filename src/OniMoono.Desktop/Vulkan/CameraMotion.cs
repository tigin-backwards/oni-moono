using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OniMoono.Desktop.D3d11;
using OniMoono.Engine;

namespace OniMoono.Desktop.Vulkan
{
    /// The async camera's smoothness while it moves, as the native display threads measure it
    /// (src/OniMoono.NativeHost/async_camera_metrics.h, camera_motion): refresh coverage, present
    /// intervals and the correction snap at each game frame. Logged with --frame-stats, a line per
    /// 5 s with motion in it and one per motion burst; scripts/frame-split.py reads them.
    [NotNative("Moono camera C API, diagnostics (async_camera_metrics.h)"), StructLayout(LayoutKind.Sequential)]
    internal struct CameraMotionSummary
    {
        public long Pictures, Refreshes, Missed, Snaps;
        public double Seconds, MeanInterval, P99Interval, LongestInterval, SnapMean, SnapMax;
        // The sandbox's launcher: input events that moved the view, and the time from each to
        // the first moved picture after it.
        public long Steers;
        public double SteerMean, SteerMax;
        // Of them, those that came while the game sent no frame for 100 ms (a collection).
        public long StalledSteers;
        public double StalledSteerMean, StalledSteerMax;
        // Of the snaps, the game frames' jumps the display eased out over the frame time
        // (camera_glide_start), with their size before it; they count as snaps of none.
        public long Glides;
        public double GlideMean, GlideMax;
        // The view's velocity changes between moved pictures (camera_motion_path), in screen
        // pixels per refresh per refresh: count, the jolts over 4 among them, the reversals (the
        // motion turning back), mean and largest; a burst's start on the display thread's clock.
        public long SpeedSteps, Jolts, Reversals;
        public double SpeedStepMean, SpeedStepMax, Start;

        /// Refreshes that got a new moved picture, of those that passed during motion.
        public double Coverage => Refreshes > 0 ? (double)(Refreshes - Missed) / Refreshes : 1;
    }

    [InlineArray(8)]
    internal struct CameraMotionBursts
    {
        CameraMotionSummary first;
    }

    [NotNative("Moono camera C API, diagnostics (async_camera_metrics.h)"), StructLayout(LayoutKind.Sequential)]
    internal struct CameraMotionReport
    {
        public CameraMotionSummary Window;
        public int Bursts, DroppedBursts;
        public CameraMotionBursts Burst;
    }

    internal static class CameraMotion
    {
        /// `name value unit` pairs, as frame-split.py's pairs() reads them.
        internal static string Describe(in CameraMotionSummary s) =>
            $"moving {s.Seconds:0.00} s, refreshes {s.Refreshes}, missed {s.Missed}, coverage {100 * s.Coverage:0.0} %, " +
            $"interval mean {s.MeanInterval * 1000:0.0} ms, p99 {s.P99Interval * 1000:0.0} ms, longest {s.LongestInterval * 1000:0.0} ms, " +
            $"snaps {s.Snaps}, snap mean {s.SnapMean:0.0} px, snap max {s.SnapMax:0.0} px" +
            (s.Glides > 0 ? $", glides {s.Glides}, glide mean {s.GlideMean:0.0} px, glide max {s.GlideMax:0.0} px" : "") +
            (s.Steers > 0 ? $", steers {s.Steers}, steer mean {s.SteerMean * 1000:0.0} ms, steer max {s.SteerMax * 1000:0.0} ms" : "") +
            (s.StalledSteers > 0 ? $", stalled steers {s.StalledSteers}, stalled steer mean {s.StalledSteerMean * 1000:0.0} ms, stalled steer max {s.StalledSteerMax * 1000:0.0} ms" : "") +
            (s.SpeedSteps > 0 ? $", speed step mean {s.SpeedStepMean:0.00} px, speed step max {s.SpeedStepMax:0.0} px, jolts {s.Jolts}, reversals {s.Reversals}" : "");

        /// The lines for one report: the window's when the camera moved, then each ended burst's.
        internal static string[] Lines(in CameraMotionReport m, double seconds)
        {
            int bursts = System.Math.Clamp(m.Bursts, 0, 8);
            // Moved: at least two moved pictures, an interval between them.
            bool moved = m.Window.Refreshes > 0;
            var lines = new string[(moved ? 1 : 0) + bursts + (m.DroppedBursts > 0 ? 1 : 0)];
            int n = 0;
            if (moved) lines[n++] = $"smooth camera: motion, last {seconds:0.0} s: {Describe(m.Window)}";
            for (int i = 0; i < bursts; i++) lines[n++] = $"smooth camera: motion burst: {Describe(m.Burst[i])}, from {m.Burst[i].Start:0.000} s";
            if (m.DroppedBursts > 0) lines[n] = $"smooth camera: motion, {m.DroppedBursts} more bursts not listed";
            return lines;
        }

        public static void Log(in CameraMotionReport m, double seconds)
        {
            foreach (var line in Lines(m, seconds)) EngineLog.Engine(line);
        }
    }
}
