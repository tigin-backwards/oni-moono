using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fast-anim-frames`. KAnim.Anim.GetFrameIdx picks an animation's frame for its
    /// elapsed time, and for a looping animation first takes `elapsedSeconds %= totalTime`: a
    /// call to the C runtime's fmodf (the JIT's CORINFO_HELP_FLTREM). A controller's elapsed
    /// time is never wrapped, so on a colony that has run for a while the operands' exponents are
    /// far apart, and fmodf, which reduces bit by bit, is slow: on an M2 about 0.5 ms of an
    /// 18 ms frame on a late-game colony (docs/research/macos-metal.md §27), through
    /// KBatchedAnimController.UpdateAnim, which reaches it twice for each visible animation.
    ///
    /// The tweak's transpiler makes that `%` a call to FloatRemainder.Rem, which returns the
    /// same bits for every input (proved in its notes, checked exhaustively for common
    /// animation lengths: FloatRemainderTests and docs/research/perf-wins.md) without the call
    /// for the remainders an animation has. Every caller of GetFrameIdx gets it, and
    /// fast-anim-events' mirror of GetFrameIdx uses it while this tweak is on.
    ///
    /// With ONI_TWEAK_VERIFY=1 each remainder is also taken with `%` and compared bit for bit;
    /// the game's value is used, and the counts are logged every 2^20 remainders.
    [GameMember(GameUse.Transpiler, "System.Int32 KAnim/Anim::GetFrameIdx(KAnim/PlayMode,System.Single)", "f1225a79599ed43a linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612", "935caccae1bc048b linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", Rewrites = 1)]
    public static class FastAnimFrames
    {
        public const string Name = "fast-anim-frames";

        static readonly bool verify = Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") == "1";

        /// Whether the transpiler is in (fast-anim-events' mirror follows it).
        public static bool On;

        /// Test infrastructure (PerfProbe's ab.txt): true takes the game's `%`, for an A/B in one run;
        /// ONI_TWEAK_BYPASS=NAME,... (a test run's) starts it true.
        public static bool Bypass = Array.IndexOf((Environment.GetEnvironmentVariable("ONI_TWEAK_BYPASS") ?? "").Split(','), Name) >= 0;

        static long checks, wrong;

        public static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(KAnim.Anim), nameof(KAnim.Anim.GetFrameIdx), new[] { typeof(KAnim.PlayMode), typeof(float) }),
                transpiler: new HarmonyMethod(typeof(FastAnimFrames), nameof(Transpiler)));
            On = true;
        }

        /// GetFrameIdx's one float `rem` becomes a call to Rem.
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var rem = AccessTools.Method(typeof(FastAnimFrames), nameof(Rem));
            int found = 0;
            foreach (var i in instructions)
            {
                if (i.opcode == OpCodes.Rem) { i.opcode = OpCodes.Call; i.operand = rem; found++; }
                yield return i;
            }
            OniMoono.Tweaks.TranspilerCounts.Report(Name, original, found);
        }

        /// `x % y` (the game's `elapsedSeconds %= totalTime`), bit for bit.
        public static float Rem(float x, float y) => verify ? Verified(x, y) : Bypass ? x % y : FloatRemainder.Rem(x, y);

        static float Verified(float x, float y)
        {
            float ours = FloatRemainder.Rem(x, y), game = x % y;
            if (BitConverter.SingleToInt32Bits(ours) != BitConverter.SingleToInt32Bits(game) && !(float.IsNaN(ours) && float.IsNaN(game)))
            {
                wrong++;
                if (wrong <= 5) global::Debug.Log($"{Name}: {x:R} % {y:R} is {game:R}, ours {ours:R} ({wrong})");
            }
            if ((++checks & 0xFFFFF) == 0) global::Debug.Log($"{Name}: {checks} remainders checked, {wrong} wrong");
            return game;
        }
    }
}
