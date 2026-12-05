using System;
using System.Diagnostics;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    /// A tweak's sampled checks: always on (ONI_TWEAK_SAMPLE_VERIFY=0 turns them off, and
    /// ONI_TWEAK_VERIFY=1's full checks replace them): a few of the tweak's shortcuts a second
    /// checked against what the game would have done, so any player's Player.log shows whether the tweak
    /// drifted from the original. The first mismatches are logged in detail; after that, a line at
    /// most once a minute while mismatches keep coming. A session without mismatches logs nothing
    /// but the line at the tweak's first check. Main thread only; no allocation but a mismatch's
    /// text.
    internal sealed class SampleChecks
    {
        /// Whether sampled checks run: not off, and not replaced by the full verify mode.
        internal static readonly bool On = Environment.GetEnvironmentVariable("ONI_TWEAK_SAMPLE_VERIFY") != "0"
                                           && Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") != "1";
        /// Set by the test hooks (ONI_TWEAK_TEST_SAMPLE_CORRUPT=1): each tweak spoils one of its
        /// shortcuts' results once, at a sampled check, which must then report a mismatch.
#pragma warning disable CS0649 // set by reflection
        internal static bool TestCorrupt;
#pragma warning restore CS0649
        static readonly bool timing = Environment.GetEnvironmentVariable("ONI_TWEAK_TIMING") == "1";

        const int Detailed = 5;

        readonly string name;
        public long Checks, Mismatches;
        long reportedChecks, reportedMismatches;
        float summaryAt = -1f;
        int frame = -1;
        bool announced;
        // ONI_TWEAK_TIMING: the checks' time, and the longest, over the 600-frame windows.
        long ticks, longest;
        int windowStart = -1;

        public SampleChecks(string name) => this.name = name;

        /// Starts a check: its timestamp for End (0 unless ONI_TWEAK_TIMING).
        public long Begin()
        {
            int now = Time.frameCount;
            if (now != frame)
            {
                if (frame >= 0) Report();
                frame = now;
            }
            if (!announced)
            {
                announced = true;
                global::Debug.Log($"{name}: sampled checks on (ONI_TWEAK_SAMPLE_VERIFY=0 turns them off)");
            }
            Checks++;
            return timing ? Stopwatch.GetTimestamp() : 0;
        }

        public void End(long started)
        {
            if (!timing) return;
            long t = Stopwatch.GetTimestamp() - started;
            ticks += t;
            if (t > longest) longest = t;
        }

        /// A check found the shortcut's result differing from the game's: `what` says where.
        public void Mismatch(string what)
        {
            Mismatches++;
            if (Mismatches <= Detailed)
                global::Debug.Log($"{name}: sampled check mismatch {Mismatches}: {what}"
                                  + (Mismatches == Detailed ? " (more are counted, a line a minute)" : ""));
        }

        void Report()
        {
            float t = Time.realtimeSinceStartup;
            if (summaryAt < 0f) summaryAt = t + 60f;
            if (timing)
            {
                if (windowStart < 0) windowStart = frame;
                int n = frame - windowStart;
                if (n >= 600)
                {
                    double ms = 1000.0 / Stopwatch.Frequency;
                    global::Debug.Log($"{name}: sampled checks over {n} frames: {ticks * ms / n:F4} ms a frame, longest {longest * ms:F4} ms, {Checks} checks so far");
                    windowStart = frame;
                    ticks = longest = 0;
                }
            }
            if (t < summaryAt) return;
            summaryAt = t + 60f;
            if (Mismatches != reportedMismatches)
                global::Debug.Log($"{name}: sampled checks: {Mismatches - reportedMismatches} mismatches in {Checks - reportedChecks} checks over the last minute ({Mismatches} in {Checks} in all)");
            reportedMismatches = Mismatches;
            reportedChecks = Checks;
        }

        /// Picks the sampled candidate of every `every`th frame, anew each time from as many
        /// candidates as the frame before had, so each of them is checked now and then.
        internal sealed class Picker
        {
            readonly int every;
            int frame = -1, seen, target;

            public Picker(int every = 1) => this.every = every;

            /// Whether this candidate is the sampled one.
            public bool Take()
            {
                int now = Time.frameCount;
                if (now != frame)
                {
                    frame = now;
                    target = now % every != 0 ? -1 : seen > 1 ? (int)((uint)(now * -1640531535) % (uint)seen) : 0;
                    seen = 0;
                }
                return seen++ == target;
            }
        }
    }
}
