#nullable enable
using System;
using System.Globalization;
using OniMoono.Desktop;

namespace OniMoono.TestHooks
{
    /// ONI_TEST_CAMERA_INPUT=FRAME[:SECONDS] (scripts/smooth-camera-pans.sh RAW=1): raw input
    /// steering on (--smooth-camera-raw-input), and from game frame FRAME, a native thread of the
    /// display's DLL plays pan keys and wheel turns for SECONDS (40 by default) as a raw input
    /// source would see them, each at its own time between the game's frames
    /// (camera_input_test_play); the game's window gets each at its next poll, as a real event's
    /// message. It proves the matching of the two, the steering (also while the game is stopped)
    /// and the frames landing where the view was shown; not the system's raw input itself.
    internal static class TestCameraInput
    {
        static readonly (int Frame, double Seconds) at = Parse(Environment.GetEnvironmentVariable("ONI_TEST_CAMERA_INPUT"));

        static (int, double) Parse(string? value)
        {
            if (string.IsNullOrEmpty(value)) return (-1, 0);
            var parts = value.Split(':');
            double seconds = parts.Length > 1 && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var s) ? s : 40;
            return int.TryParse(parts[0], out var frame) ? (frame, seconds) : (-1, 0);
        }

        public static void Install()
        {
            if (at.Frame >= 0) CameraInput.Requested = true;
            // ONI_TEST_INPUT_TRACE=1: the window's input events, logged (scripts/raw-input-delivery.sh).
            if (Environment.GetEnvironmentVariable("ONI_TEST_INPUT_TRACE") == "1")
                OniMoono.Desktop.GlfwPlatform.TestInputTrace = line => OniMoono.Engine.EngineLog.Engine("input trace: " + line);
        }

        // ONI_TEST_STALLS=EVERY:MS (scripts/raw-input-linux.sh): the main thread sleeps MS ms after
        // every EVERY-th frame, a stall that leaves the window's own input on (a script's
        // --input F:stall:MS takes the user's input away).
        static readonly (int Every, int Ms) stalls = ParseStalls(Environment.GetEnvironmentVariable("ONI_TEST_STALLS"));

        static (int, int) ParseStalls(string? value)
        {
            var parts = (value ?? "").Split(':');
            return parts.Length == 2 && int.TryParse(parts[0], out var every) && every > 0 && int.TryParse(parts[1], out var ms) ? (every, ms) : (0, 0);
        }

        public static void Frame(int frame)
        {
            if (stalls.Every > 0 && frame % stalls.Every == 0) System.Threading.Thread.Sleep(stalls.Ms);
            if (frame != at.Frame) return;
            OniMoono.Engine.EngineLog.Engine(CameraInput.TestPlay(at.Seconds)
                ? $"ONI_TEST_CAMERA_INPUT: pan keys and wheel turns as raw input for {at.Seconds:0} s"
                : "ONI_TEST_CAMERA_INPUT: no raw input steering to play into");
        }
    }
}
