using System;
using System.Reflection;
using HarmonyLib;
using OniMoono.Tweaks;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    /// Game tweak `paused-sim` (exact): a paused game calls the native sim only when something
    /// could have changed.
    ///
    /// While the game is paused, every frame calls Game.UnsafeSim200ms(0): a frame of no time for
    /// the sim, whose whole state is then read back. SimDLL goes over every cell for it, so its
    /// cost follows the map's size and the frame rate. Nothing comes of it unless the game sent
    /// the sim a message (docs/tweaks/paused-sim.md, "What was checked").
    ///
    /// With the tweak, a paused frame calls the sim (PausedSimCore) for 17 frames after the last
    /// frame with time, for three after a message to the sim or a key or mouse press, on every
    /// frame the left button is held (a tool dragged), and otherwise five times a second. The
    /// first frame after a pause calls it before its own work if the last paused one did not.
    /// Messages are counted where they enter SimDLL (the host's SimMessageCount).
    ///
    /// The prefix is SimEveryTickLoop's, shared with sim-step-pace and low-fps-timing. Off for the
    /// session once another Harmony owner patches SimEveryTick, UnsafeSim200ms or StepTheSim
    /// (checked at the first paused frame, then every 4,096).
    ///
    /// With ONI_TWEAK_VERIFY=1 each frame it would leave out calls the sim, and the sim's grids and
    /// textures must come back as they were.
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void Game::SimEveryTick(System.Single)", "0339e1b13ef02096 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "5c36683191300649 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Uses, "System.Void Game::UnsafeSim200ms(System.Single)")]
    [GameMember(GameUse.Uses, "Sim/GameDataUpdate* Game::StepTheSim(System.Single)")]
    [GameMember(GameUse.Uses, "System.Single Game::simDt")]
    [GameMember(GameUse.Uses, "System.Int32 Game::simSubTick")]
    [GameMember(GameUse.Uses, "System.Boolean Game::hasFirstSimTickRun")]
    public static class PausedSim
    {
        public const string Name = "paused-sim";

        static readonly bool verify = Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") == "1";

        static AccessTools.FieldRef<int> sent;
        static Func<bool> anyKeyDown;
        static Func<int, bool> mouseButton;
        static MethodBase[] guarded;
        static PausedSimCore core;
        static Game colony;
        static long frames;
        static bool installed, off;

        /// Test infrastructure (PerfProbe's ab.txt): true calls the sim on every paused frame.
        public static bool Bypass;

        /// Paused frames since the start that called the sim, and those left out (E2eDriver's
        /// state reads, PerfProbe); Mismatches: verify mode's.
        public static long Called, Skipped, Mismatches;

        [NameLookupReviewed("the host's own type, the method its rewrite of the game's Sim adds, and Unity's public Input")]
        public static void Install(Harmony harmony)
        {
            var count = Type.GetType("OniMoono.Host.SimMessageCount, OniMoono", true).GetField("Sent");
            var methods = Array.ConvertAll(typeof(Sim).GetMethods(AccessTools.all), m => m.Name);
            foreach (var entry in new[] { "SIM_HandleMessage", "SIM_HandleMessages" })
                if (Array.IndexOf(methods, $"<{entry}>native") < 0)
                    throw new InvalidOperationException($"the messages through Sim.{entry} are not counted");
            sent = AccessTools.StaticFieldRefAccess<int>(count);
            // By name: the reference assemblies CI builds against (ci/game-refs.json) don't have
            // Input's module.
            var input = typeof(Time).Assembly.GetType("UnityEngine.Input", true);
            anyKeyDown = AccessTools.MethodDelegate<Func<bool>>(AccessTools.PropertyGetter(input, "anyKeyDown"));
            mouseButton = AccessTools.MethodDelegate<Func<int, bool>>(AccessTools.Method(input, "GetMouseButton", new[] { typeof(int) }));
            guarded = Guarded();
            SimEveryTickLoop.Install(harmony);
            installed = true;
        }

        /// The methods another owner's patch makes this tweak stand down (ModOverlaps).
        internal static MethodBase[] Guarded() =>
            new[] { AccessTools.Method(typeof(Game), "SimEveryTick"), AccessTools.Method(typeof(Game), "UnsafeSim200ms"), AccessTools.Method(typeof(Game), "StepTheSim") };

        /// A frame with game time: whether the sim is called before it.
        internal static bool Resume() => installed && !off && core.Resume();

        /// Whether this paused frame leaves the sim alone.
        internal static bool Skip(Game game)
        {
            if (!installed || off || Bypass) return false;
            if ((frames++ & 0xFFF) == 0 && ForeignPatches.Find(guarded) is { } why)
            {
                off = true;
                global::Debug.Log($"{Name}: off ({why})");
                return false;
            }
            if (!ReferenceEquals(game, colony))
            {
                colony = game;
                core.Resume();
            }
            if (core.Call(sent(), anyKeyDown() || mouseButton(0), Time.unscaledTime))
            {
                Called++;
                return false;
            }
            Skipped++;
            if (!verify) return true;
            Verify.Before();
            game.UnsafeSim200ms(0f);
            Verify.After();
            return true;
        }

        /// Verify mode: the sim's data copied before the call the tweak would leave out, compared
        /// with what the call brings (SimDLL swaps two buffers, so the old one is written again).
        static unsafe class Verify
        {
            static readonly string[] names = { "element", "temperature", "mass", "properties", "insulation", "strength", "radiation", "germs", "germ count", "flow", "flow texture", "liquid texture", "liquid data texture", "material texture", "sunlight texture" };
            static readonly byte[][] before = new byte[names.Length][];

            static byte* Data(int i, out int size)
            {
                switch (i)
                {
                    case 0: size = 2; return (byte*)Grid.elementIdx;
                    case 1: size = 4; return (byte*)Grid.temperature;
                    case 2: size = 4; return (byte*)Grid.mass;
                    case 3: size = 1; return Grid.properties;
                    case 4: size = 1; return Grid.insulation;
                    case 5: size = 1; return Grid.strengthInfo;
                    case 6: size = 4; return (byte*)Grid.radiation;
                    case 7: size = 1; return Grid.diseaseIdx;
                    case 8: size = 4; return (byte*)Grid.diseaseCount;
                    case 9: size = 4; return (byte*)Grid.AccumulatedFlowValues;
                    case 10: size = 8; return (byte*)PropertyTextures.externalFlowTex;
                    case 11: size = 4; return (byte*)PropertyTextures.externalLiquidTex;
                    case 12: size = 4; return (byte*)PropertyTextures.externalLiquidDataTex;
                    case 13: size = 4; return (byte*)PropertyTextures.externalMaterialDataTex;
                    default: size = 1; return (byte*)PropertyTextures.externalExposedToSunlight;
                }
            }

            public static void Before()
            {
                for (int i = 0; i < names.Length; i++)
                {
                    var data = Data(i, out int size);
                    int length = data == null ? 0 : size * Grid.CellCount;
                    if (before[i] == null || before[i].Length != length) before[i] = new byte[length];
                    if (length > 0) new ReadOnlySpan<byte>(data, length).CopyTo(before[i]);
                }
            }

            public static void After()
            {
                for (int i = 0; i < names.Length; i++)
                {
                    var data = Data(i, out _);
                    if (data == null || before[i].Length == 0 || new ReadOnlySpan<byte>(data, before[i].Length).SequenceEqual(before[i])) continue;
                    if (++Mismatches <= 5) global::Debug.LogError($"{Name} verify: MISMATCH: a paused frame left out would have changed the sim's {names[i]}");
                }
                if (Skipped % 1000 == 0) global::Debug.Log($"{Name} verify: {Skipped} paused frames left out, {Mismatches} mismatches");
            }
        }
    }
}
