#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using OniMoono.Host;

namespace OniMoono.TestHooks
{
    /// A loaded machine's uneven timing, for the smooth camera's handovers (scripts/smooth-camera-pans.sh
    /// JITTER=, HANDOVER_DELAY=, INPUT_DELAY=). A fixed frame cap gives steady frames that reach the
    /// launcher at once; a CPU-loaded PC gives frames of 40, 250, 60 ms, pictures that reach the
    /// launcher long after their pose was read, and window messages handled late. Each variable is
    /// `SEED:MIN-MAX[:SPIKE[:SMIN-SMAX[:FROM[:HITCH:HMIN-HMAX]]]]`, in milliseconds: a time drawn evenly
    /// from MIN to MAX, or with SPIKE percent chance from SMIN to SMAX (150-300 by default), or with
    /// HITCH percent chance from HMIN to HMAX (a rarer, longer stop beside the spikes), from a
    /// System.Random of SEED, so a run repeats; FROM, the first game frame it applies to (0).
    /// - ONI_TEST_CAMERA_FRAMES (the game): each frame lasts at least the time drawn, from the end of
    ///   the frame before (the frame cap and the smooth camera's pacing still apply after it).
    /// - ONI_TEST_CAMERA_HANDOVER_DELAY (the sandboxed game): each picture's handover to the
    ///   launcher waits the time drawn (SandboxPresent's CameraHandOver), after its pose was read.
    /// - ONI_TEST_CAMERA_INPUT_DELAY (the sandbox's launcher): each key, button, wheel and pointer
    ///   event of the window that finds its thread idle waits the time drawn before it is taken
    ///   (and timed); the events queued meanwhile follow at once, as a busy window thread's do.
    /// Unset, nothing is installed: the hooks stay null.
    internal static class TestCameraLoad
    {
        public const string Frames = "ONI_TEST_CAMERA_FRAMES", Handover = "ONI_TEST_CAMERA_HANDOVER_DELAY", Input = "ONI_TEST_CAMERA_INPUT_DELAY";

        internal sealed class Draw
        {
            readonly Random random;
            readonly double min, max, spike, spikeMin, spikeMax, hitch, hitchMin, hitchMax;
            public readonly int From;
            public int Spikes;

            Draw(int seed, double min, double max, double spike, double spikeMin, double spikeMax, int from, double hitch, double hitchMin, double hitchMax)
            {
                random = new Random(seed);
                (this.min, this.max, this.spike, this.spikeMin, this.spikeMax, From) = (min, max, spike, spikeMin, spikeMax, from);
                (this.hitch, this.hitchMin, this.hitchMax) = (hitch, hitchMin, hitchMax);
            }

            /// The spec, or null when it is unset or malformed.
            public static Draw? Parse(string? value)
            {
                if (string.IsNullOrEmpty(value)) return null;
                var p = value.Split(':');
                var c = CultureInfo.InvariantCulture;
                static bool Range(string s, out double a, out double b)
                {
                    var r = s.Split('-');
                    a = b = 0;
                    return r.Length is 1 or 2 && double.TryParse(r[0], CultureInfo.InvariantCulture, out a)
                        && double.TryParse(r[^1], CultureInfo.InvariantCulture, out b) && a >= 0 && b >= a;
                }
                if (p.Length < 2 || !int.TryParse(p[0], out int seed) || !Range(p[1], out double min, out double max)) return null;
                double spike = 0, spikeMin = 150, spikeMax = 300;
                int from = 0;
                if (p.Length > 2 && !double.TryParse(p[2], c, out spike)) return null;
                if (p.Length > 3 && !Range(p[3], out spikeMin, out spikeMax)) return null;
                if (p.Length > 4 && !int.TryParse(p[4], out from)) return null;
                double hitch = 0, hitchMin = 0, hitchMax = 0;
                if (p.Length is 6 or > 7) return null;
                if (p.Length == 7 && (!double.TryParse(p[5], c, out hitch) || !Range(p[6], out hitchMin, out hitchMax))) return null;
                return new Draw(seed, min, max, spike, spikeMin, spikeMax, from, hitch, hitchMin, hitchMax);
            }

            /// The next time, in seconds.
            public double Next()
            {
                lock (random)
                {
                    double roll = spike > 0 || hitch > 0 ? random.NextDouble() * 100 : 100; // as before HITCH: no draw without spikes
                    bool isHitch = hitch > 0 && roll < hitch, isSpike = !isHitch && spike > 0 && roll < hitch + spike;
                    if (isSpike || isHitch) Spikes++;
                    var (a, b) = isHitch ? (hitchMin, hitchMax) : isSpike ? (spikeMin, spikeMax) : (min, max);
                    return (a + random.NextDouble() * (b - a)) / 1000;
                }
            }

            public override string ToString() =>
                string.Create(CultureInfo.InvariantCulture, $"{min:0.#}-{max:0.#} ms, {spike:0.##} % spikes of {spikeMin:0}-{spikeMax:0} ms")
                + (hitch > 0 ? string.Create(CultureInfo.InvariantCulture, $", {hitch:0.##} % hitches of {hitchMin:0}-{hitchMax:0} ms") : "")
                + string.Create(CultureInfo.InvariantCulture, $", from frame {From}");
        }

        static Draw? frames;
        static long lastEnd;
        static int frameCount;

        /// The game: the frame jitter (TestHookSeam.FrameEnded calls Frame) and the handover delay.
        public static void InstallGame(Action<string> log)
        {
            frames = Draw.Parse(Environment.GetEnvironmentVariable(Frames));
            if (frames != null) log($"test hooks: {Frames}: game frames of {frames}");
            if (Draw.Parse(Environment.GetEnvironmentVariable(Handover)) is { } handover)
            {
                log($"test hooks: {Handover}: camera handovers held {handover}");
                TestHookSeam.CameraHandingOver = () =>
                {
                    if (frameCount >= handover.From) Wait(handover.Next());
                };
            }
        }

        /// The sandbox's launcher: the window's input delay.
        public static void InstallLauncher(Action<string> log)
        {
            if (Draw.Parse(Environment.GetEnvironmentVariable(Input)) is not { } input) return;
            log($"test hooks: {Input}: window input held {input}");
            // The thread wakes late for an event that found it idle, then takes the ones queued
            // meanwhile at once (not each late again).
            long idleSince = 0;
            TestHookSeam.SandboxInputTaking = () =>
            {
                if ((Stopwatch.GetTimestamp() - idleSince) * 1000.0 / Stopwatch.Frequency > 2) Wait(input.Next());
                idleSince = Stopwatch.GetTimestamp();
            };
        }

        /// The end of a game frame: it lasts at least the time drawn from the end of the one before.
        public static void Frame(int frame)
        {
            frameCount = frame;
            if (frames == null) return;
            long now = Stopwatch.GetTimestamp();
            if (frame >= frames.From && lastEnd != 0)
            {
                double left = frames.Next() - (double)(now - lastEnd) / Stopwatch.Frequency;
                if (left > 0) Wait(left);
            }
            lastEnd = Stopwatch.GetTimestamp();
        }

        /// The variables for the sandboxed game (the launcher's FirstGameEnvironment).
        public static System.Collections.Generic.IEnumerable<(string, string)> GameEnvironment()
        {
            foreach (var name in new[] { Frames, Handover })
                if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) yield return (name, value);
        }

        [ThreadStatic] static IntPtr timer;

        /// Sleeps `seconds` within about half a millisecond (a high-resolution waitable timer of the
        /// thread's own on Windows; Thread.Sleep elsewhere).
        static void Wait(double seconds)
        {
            if (seconds <= 0) return;
            if (OperatingSystem.IsWindows())
            {
                // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS.
                if (timer == IntPtr.Zero) timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 0x2, 0x1F0003);
                long due = -(long)(seconds * 10_000_000);
                if (timer != IntPtr.Zero && SetWaitableTimerEx(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0) != 0
                    && WaitForSingleObject(timer, 2000) == 0)
                    return;
            }
            System.Threading.Thread.Sleep(TimeSpan.FromSeconds(seconds));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);

        [DllImport("kernel32.dll")]
        static extern int SetWaitableTimerEx(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr arg, IntPtr wakeContext, uint tolerableDelay);

        [DllImport("kernel32.dll")]
        static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    }
}
