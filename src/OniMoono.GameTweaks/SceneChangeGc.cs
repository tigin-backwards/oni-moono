using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using OniMoono.Tweaks;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    /// Always on (not a Moono Tweaks row), #192: a scene change (Save and Quit to the main menu,
    /// loading another colony) runs one full collection fewer when Resources.UnloadUnusedAssets
    /// has just run them.
    ///
    /// App.LateUpdate changes the scene with `Resources.UnloadUnusedAssets(); GC.Collect();`.
    /// In Unity, UnloadUnusedAssets runs no managed collection of its own. Ours finds what is
    /// unused by collecting (AssetUnloader.UnloadUnused: GC.Collect, WaitForPendingFinalizers,
    /// GC.Collect), so the game's GC.Collect right after is a third full blocking collection of
    /// the same heap with nothing changed in between: about 2.5 s more on a large colony's 6 GB
    /// heap, on top of the 5 s before it, long enough for Windows to call the window hung.
    ///
    /// Here the game's GC.Collect after UnloadUnusedAssets is skipped when a full collection
    /// completed during UnloadUnusedAssets (the gen2 count moved over the call). Otherwise it
    /// runs as the game's: an UnloadUnusedAssets that ran none (a mod's prefix that skips it),
    /// or another owner's patch of App.LateUpdate or of UnloadUnusedAssets (that owner may have
    /// put work between the two or rely on the collection). Assets kept alive only by a
    /// finalizer are unloaded as before: the engine's two collections are unchanged.
    [GameMember(GameUse.Transpiler, "System.Void App::LateUpdate()", "f554137a65fc1c00 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "23049f9b3ce00ef2 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612", Rewrites = 1)]
    public static class SceneChangeGc
    {
        public const string Name = "no-repeat-scene-gc";

        /// For tests (E2eDriver's state reads): collections skipped, and those run as the game's.
        public static int Skipped, Collected;

        static int countBefore, countAfter;
        static MethodBase[] guarded;

        public static void Install(Harmony harmony)
        {
            guarded = Guarded();
            harmony.Patch(AccessTools.Method(typeof(App), nameof(App.LateUpdate)), transpiler: new HarmonyMethod(typeof(SceneChangeGc), nameof(Transpiler)));
        }

        /// The methods another owner's patch makes this tweak stand down.
        internal static MethodBase[] Guarded() =>
            new MethodBase[] { AccessTools.Method(typeof(App), nameof(App.LateUpdate)), AccessTools.Method(typeof(Resources), nameof(Resources.UnloadUnusedAssets)) };

        /// `call Resources.UnloadUnusedAssets; pop; call GC.Collect()` becomes
        /// `call Unload; pop; call Collect`.
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var unload = AccessTools.Method(typeof(Resources), nameof(Resources.UnloadUnusedAssets));
            var collect = AccessTools.Method(typeof(GC), nameof(GC.Collect), Type.EmptyTypes);
            var codes = new List<CodeInstruction>(instructions);
            int rewritten = 0;
            for (int i = 0; i + 2 < codes.Count; i++)
            {
                if (!codes[i].Calls(unload) || codes[i + 1].opcode != OpCodes.Pop || !codes[i + 2].Calls(collect)) continue;
                codes[i].operand = AccessTools.Method(typeof(SceneChangeGc), nameof(Unload));
                codes[i + 2].operand = AccessTools.Method(typeof(SceneChangeGc), nameof(Collect));
                rewritten++;
            }
            // One UnloadUnusedAssets and GC.Collect pair in App.LateUpdate (TweakInstall checks the count).
            TranspilerCounts.Report(Name, original, rewritten);
            return codes;
        }

        static AsyncOperation Unload()
        {
            countBefore = GC.CollectionCount(2);
            var op = Resources.UnloadUnusedAssets();
            countAfter = GC.CollectionCount(2);
            return op;
        }

        static void Collect()
        {
            bool fresh = countAfter > countBefore && GC.CollectionCount(2) == countAfter;
            countBefore = countAfter = 0;
            if (fresh)
            {
                if (ForeignPatches.Find(guarded) is { } why) global::Debug.Log($"{Name}: off ({why})");
                else
                {
                    Skipped++;
                    global::Debug.Log($"{Name}: skipped the scene change's GC.Collect, UnloadUnusedAssets had just collected");
                    return;
                }
            }
            Collected++;
            GC.Collect();
        }
    }
}
