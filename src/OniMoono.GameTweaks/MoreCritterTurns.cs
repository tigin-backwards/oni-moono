using System;
using System.Diagnostics;
using HarmonyLib;
using UnityEngine;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `more-critter-turns` (**changes behavior**; issue #233): more critters get a
    /// brain turn a frame where the game's 5 are too few for the colony.
    ///
    /// BrainScheduler gives 5 critters a turn a frame whatever their number, so with 9,000 at
    /// speed 3 and 30 fps a critter decides what to do every 180 game seconds: it stands idle
    /// between errands, misses meals and starts late for a groomer. The group's count
    /// (CreatureBrainGroup.InitialProbeCount) is raised to what a round within 15 game seconds
    /// takes, while the added turns take at most a tenth of the frame's time (CritterTurnCount).
    /// Where the game's count gives such a round (up to 1,000 critters at speed 3 and 40 fps),
    /// nothing changes. Notes: docs/tweaks/more-critter-turns.md.
    ///
    /// The turns are the game's own, in its order and on the main thread, only more of them a
    /// frame (docs/research/parallel-brains.md: why not on other threads). A group's turns are
    /// timed from the count's first read in the frame, at the start of its loop, to its
    /// PostRenderEveryTick, at the end; the frame's count is kept, as the game reads it again
    /// there, and critter-needs-first after it.
    ///
    /// With `brain-rate`, that tweak's cap applies to the raised count; its own floor, a round
    /// within the same 15 game seconds, never holds this one back.
    ///
    /// With ONI_TWEAK_VERIFY=1 or ONI_CRITTER_TURNS_SHARE the turns a frame, their cost and the round are logged every 20 s.
    [GameMember(GameUse.Postfix, "System.Int32 BrainScheduler/CreatureBrainGroup::InitialProbeCount()")]
    [GameMember(GameUse.Prefix, "System.Void BrainScheduler/CreatureBrainGroup::PostRenderEveryTick(System.Single)")]
    [GameMember(GameUse.Uses, "System.Int32 BrainScheduler/BrainGroup::get_BrainCount()")]
    public static class MoreCritterTurns
    {
        public const string Name = "more-critter-turns";

        /// PerfProbe's ab.txt compares the tweak with itself switched off here.
        public static bool Active = true;

        /// For tests: the critter turns given, and the frames they were given in.
        public static long Turns, Frames;
        public static float TurnMs => (float)count.TurnMs;

        static CritterTurnCount count = Count();
        static BrainScheduler.BrainGroup group;

        /// ONI_CRITTER_TURNS_SHARE=0.5 (measuring): another share of the frame.
        static CritterTurnCount Count() => new CritterTurnCount(double.TryParse(Environment.GetEnvironmentVariable("ONI_CRITTER_TURNS_SHARE"),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double share) ? share : CritterTurnCount.DefaultShare);

        static int frame = -1, turns;
        static long started;
        static readonly bool verify = Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") == "1" || Environment.GetEnvironmentVariable("ONI_CRITTER_TURNS_SHARE") != null;
        static long loggedTurns, loggedFrames;
        static double loggedMs;
        static float nextLog, loggedAt;

        public static void Install(Harmony harmony)
        {
            var critters = typeof(BrainScheduler.CreatureBrainGroup);
            // First of the postfixes: brain-rate's cap, on the same method, applies to what this returns.
            harmony.Patch(AccessTools.Method(critters, "InitialProbeCount"), postfix: new HarmonyMethod(typeof(MoreCritterTurns), nameof(InitialProbeCount)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(critters, "PostRenderEveryTick"), prefix: new HarmonyMethod(typeof(MoreCritterTurns), nameof(TurnsDone)));
        }

        static void InitialProbeCount(BrainScheduler.BrainGroup __instance, ref int __result)
        {
            // (A new colony's group: its turns cost what they cost there.)
            if (!ReferenceEquals(group, __instance)) { group = __instance; count = Count(); frame = -1; }
            if (frame != Time.frameCount)
            {
                frame = Time.frameCount;
                turns = Active ? count.For(__result, __instance.BrainCount, Time.deltaTime) : __result;
                started = Stopwatch.GetTimestamp();
            }
            __result = turns;
        }

        static void TurnsDone(BrainScheduler.BrainGroup __instance)
        {
            if (started == 0 || frame != Time.frameCount || !ReferenceEquals(group, __instance)) return;
            // (brain-rate's cap, where it gave fewer.)
            int given = Math.Min(BrainRate.CritterTurnsFrame == frame ? BrainRate.CritterTurns : turns, __instance.BrainCount);
            double ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            count.Took(given, ms, Time.unscaledDeltaTime * 1000);
            started = 0;
            Turns += given;
            Frames++;
            if (verify) Log(ms, __instance.BrainCount);
        }

        static void Log(double ms, int critters)
        {
            loggedMs += ms;
            if (Time.unscaledTime < nextLog || GameClock.Instance == null) return;
            double frames = Math.Max(1, Frames - loggedFrames), given = Math.Max(1, Turns - loggedTurns);
            if (nextLog > 0f)
                global::Debug.Log(FormattableString.Invariant($"{Name}: {(Active ? "on" : "off")}, {critters} critters, {given / frames:F1} turns a frame, {loggedMs / given * 1000:F0} µs each, {loggedMs / frames:F2} ms a frame, a round every {critters / given * (GameClock.Instance.GetTime() - loggedAt):F1} game seconds"));
            (loggedTurns, loggedFrames, loggedMs, loggedAt) = (Turns, Frames, 0, GameClock.Instance.GetTime());
            nextLog = Time.unscaledTime + 20f;
        }
    }
}
