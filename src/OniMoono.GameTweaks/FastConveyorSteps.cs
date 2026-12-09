using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using OniMoono.Tweaks;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fast-conveyor-steps`. Every frame SolidConduitFlow.RenderEveryTick moves each
    /// item traveling on a conveyor rail a step (a late-game colony: about 950 items a frame) with
    /// TransformExtensions.SetPosition, which reads Singleton&lt;CellChangeMonitor&gt;.Instance
    /// twice, and that getter takes a lock on every read. On an M2 the locks cost about 0.17 ms of
    /// an 18 ms frame on a late-game colony (docs/research/macos-metal.md §27).
    ///
    /// The tweak's transpiler reads the instance once, at the start of each RenderEveryTick, and
    /// makes the loop's SetPosition call SetPosition here, which does what the game's does with
    /// that instance: sets the transform's position, then marks it dirty in the monitor when there
    /// is one. The instance is the same as the game's reads would give: it is set only by
    /// Singleton.CreateInstance and DestroyInstance, which Game calls on the main thread when a
    /// game starts and ends (Game.OnPrefabInit, Game.OnDestroy), and nothing in the loop (the
    /// flow's lookups, the position setter, CellChangeMonitor.MarkDirty) calls them.
    ///
    /// Another owner's patch of SetPosition or of the instance getter makes the loop call the
    /// game's SetPosition (checked at the first call, then every 4,096 calls). With
    /// ONI_TWEAK_VERIFY=1 each move also reads the instance as the game does and compares it with
    /// the one read up front; the counts are logged every 65,536 moves.
    [GameMember(GameUse.Transpiler, "System.Void SolidConduitFlow::RenderEveryTick(System.Single)", "3b200f787174ece4 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "00b36f18a107e8ed linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612", Rewrites = 1)]
    [GameMember(GameUse.Mirrors, "UnityEngine.Vector3 TransformExtensions::SetPosition(UnityEngine.Transform,UnityEngine.Vector3)", "7717a9b2683a8ab8 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612", "31e4bc4bf0c98a16 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Uses, "!0 Singleton`1::get_Instance()")]
    [GameMember(GameUse.Uses, "System.Void CellChangeMonitor::MarkDirty(UnityEngine.Transform,UnityEngine.Vector3)")]
    public static class FastConveyorSteps
    {
        public const string Name = "fast-conveyor-steps";

        static readonly bool verify = Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") == "1";

        static readonly MethodInfo setPosition = AccessTools.Method(typeof(TransformExtensions), nameof(TransformExtensions.SetPosition), new[] { typeof(Transform), typeof(Vector3) });
        static readonly MethodBase instanceGetter = AccessTools.PropertyGetter(typeof(Singleton<CellChangeMonitor>), nameof(Singleton<CellChangeMonitor>.Instance));

        /// Test infrastructure (PerfProbe's ab.txt): true calls the game's SetPosition, for an A/B in one run;
        /// ONI_TWEAK_BYPASS=NAME,... (a test run's) starts it true.
        public static bool Bypass = Array.IndexOf((Environment.GetEnvironmentVariable("ONI_TWEAK_BYPASS") ?? "").Split(','), Name) >= 0;

        static long calls, moves, wrong;
        static bool off;

        public static void Install(Harmony harmony)
        {
            if (setPosition == null || instanceGetter == null) throw new InvalidOperationException($"{Name}: TransformExtensions.SetPosition or Singleton<CellChangeMonitor>.Instance was not found");
            harmony.Patch(AccessTools.Method(typeof(SolidConduitFlow), nameof(SolidConduitFlow.RenderEveryTick)),
                transpiler: new HarmonyMethod(typeof(FastConveyorSteps), nameof(Transpiler)));
        }

        /// The methods another owner's patch makes the loop call the game's SetPosition.
        internal static IEnumerable<MethodBase> Guarded() => new[] { setPosition, instanceGetter };

        /// RenderEveryTick: `monitor = Monitor()` first, and its one SetPosition call takes
        /// `monitor` as a third argument and calls SetPosition here.
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator, MethodBase original)
        {
            var list = new List<CodeInstruction>(instructions);
            int found = list.FindAll(i => i.Calls(setPosition)).Count;
            if (found != 1)
            {
                // Not as expected: the game's loop stays (never thrown: Harmony runs this again
                // inside a mod's later Patch of the method). The count turns the tweak off at install.
                OniMoono.Tweaks.TranspilerCounts.Report(Name, original, found);
                return list;
            }
            var monitor = generator.DeclareLocal(typeof(CellChangeMonitor));
            int at = list.FindIndex(i => i.Calls(setPosition));
            list[at] = new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FastConveyorSteps), nameof(SetPosition))).MoveLabelsFrom(list[at]).MoveBlocksFrom(list[at]);
            list.Insert(at, new CodeInstruction(OpCodes.Ldloc, monitor));
            list.InsertRange(0, new[]
            {
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FastConveyorSteps), nameof(Monitor))),
                new CodeInstruction(OpCodes.Stloc, monitor),
            });
            // The read goes before the first instruction, whose labels (if anything branches
            // back to it) stay on it: the read runs once a call.
            OniMoono.Tweaks.TranspilerCounts.Report(Name, original, found);
            return list;
        }

        /// Singleton&lt;CellChangeMonitor&gt;.Instance, once a call of RenderEveryTick.
        static CellChangeMonitor Monitor()
        {
            if ((calls++ & 0xFFF) == 0 && !off && ForeignPatches.Find(Guarded()) is { } why)
            {
                off = true;
                global::Debug.Log($"{Name}: off ({why})");
            }
            return Singleton<CellChangeMonitor>.Instance;
        }

        /// TransformExtensions.SetPosition(transform, position) with the monitor read up front.
        [MirrorsGame("UnityEngine.Vector3 TransformExtensions::SetPosition(UnityEngine.Transform,UnityEngine.Vector3)")]
        static Vector3 SetPosition(Transform transform, Vector3 position, CellChangeMonitor monitor)
        {
            if (off || Bypass) return transform.SetPosition(position);
            if (verify) Check(monitor);
            transform.position = position;
            if (monitor != null) monitor.MarkDirty(transform, position);
            return position;
        }

        static void Check(CellChangeMonitor monitor)
        {
            var game = Singleton<CellChangeMonitor>.Instance;
            if (!ReferenceEquals(game, monitor) && ++wrong <= 5) global::Debug.Log($"{Name}: the monitor changed during a step ({wrong})");
            if ((++moves & 0xFFFF) == 0) global::Debug.Log($"{Name}: {moves} moves checked, {wrong} wrong");
        }
    }
}
