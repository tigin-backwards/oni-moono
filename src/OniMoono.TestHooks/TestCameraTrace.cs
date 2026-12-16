#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using OniMoono.Engine;

namespace OniMoono.TestHooks
{
    /// ONI_TEST_CAMERA_TRACE=PATH (scripts/smooth-camera-pans.sh, scripts/camera-smoothness.py):
    /// the smooth camera's display thread appends a line per picture to PATH
    /// (async_camera_metrics.h), and the game logs at the end of each frame (its presenter thread
    /// may present it a frame or two later), where the world camera was for that frame: `camera trace: G TIME X Y SIZE HEIGHT`
    /// (Stopwatch seconds, the display thread's clock; the view's center and half height in world
    /// units; the picture's height in pixels), after one `camera trace: refresh HZ` line. With the
    /// smooth camera off, these are the pictures the screen shows. The engine adds
    /// `camera trace: U` for each pan button a frame lands on (AsyncCamera.ShownAfterGrab; `U-`
    /// when it lands on none, and why) and `camera trace: M` for each trajectory a frame hands over
    /// (`g` the game's, `p` the presenter's: frame, time, frame time, its law's and the
    /// trajectory's, start, pose, keys) and `camera trace: T` for each camera target the game set
    /// (SetTargetPos: the frame's time, the target and its size).
    internal static class TestCameraTrace
    {
        public static readonly string? Path = Environment.GetEnvironmentVariable("ONI_TEST_CAMERA_TRACE") is { Length: > 0 } p ? p : null;
        static bool started;

        public static void Frame()
        {
            if (Path == null || UnityEngine.Camera.main is not { } camera) return;
            var c = CultureInfo.InvariantCulture;
            if (!started)
            {
                started = true;
                var rate = UnityEngine.Screen.currentResolution.refreshRateRatio;
                double hz = rate.denominator > 0 ? (double)rate.numerator / rate.denominator : 0;
                EngineLog.Engine(string.Create(c, $"camera trace: refresh {hz:0.###}"));
            }
            var at = camera.transform.position;
            double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            EngineLog.Engine(string.Create(c, $"camera trace: G {now:0.000000} {at.x:0.00000} {at.y:0.00000} {camera.orthographicSize:0.00000} {camera.pixelHeight}"));
        }
    }
}
