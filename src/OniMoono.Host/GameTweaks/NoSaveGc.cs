using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.Host.GameTweaks
{
    /// Game tweak `no-save-gc` (on by default): SaveLoader.Save ends with GC.Collect(), a full blocking
    /// collection of the whole heap on the main thread (about 9 GB in a large colony), to release
    /// the save's buffers. The collector reclaims them on its own schedule anyway; this removes the
    /// forced collection from saving and nothing else. Its transpiler runs last (Priority.Last), after
    /// any mod's: a mod's transpiler sees the game's call and can hook it (RemoteWarpConduit,
    /// 3845187392, finds the one GC.Collect() to run its save confirmation before it).
    [GameMember(GameUse.Transpiler, "System.String SaveLoader::Save(System.String,System.Boolean,System.Boolean)", "905dcad114d8f685 linux-744825 win-744825", "fccecb11030b621c linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612", "759b12b5f8a89718 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", Rewrites = 1)]
    internal static class NoSaveGc
    {
        public const string Name = GameTweakNames.NoSaveGc;

        public static void Install(Harmony harmony)
            => harmony.Patch(AccessTools.Method("SaveLoader:Save", [typeof(string), typeof(bool), typeof(bool)]),
                transpiler: new HarmonyMethod(typeof(NoSaveGc), nameof(Transpiler)) { priority = Priority.Last });

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, System.Reflection.MethodBase original)
        {
            var collect = AccessTools.Method(typeof(GC), nameof(GC.Collect), Type.EmptyTypes);
            int removed = 0;
            foreach (var i in instructions)
            {
                if (i.Calls(collect))
                {
                    removed++;
                    yield return new CodeInstruction(OpCodes.Nop) { labels = i.labels, blocks = i.blocks };
                }
                else yield return i;
            }
            // One GC.Collect() in SaveLoader.Save (TweakInstall checks the count).
            OniMoono.Tweaks.TranspilerCounts.Report(Name, original, removed);
        }
    }
}
