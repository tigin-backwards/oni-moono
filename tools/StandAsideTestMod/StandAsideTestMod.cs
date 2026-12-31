using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KMod;

namespace StandAsideTestMod
{
    /// Counts, by patch, the calls of methods that game tweaks replace or call less often
    /// (tests/e2e/tweaks-stand-aside.yaml). The game stays as it is: every prefix returns true.
    /// The replaced methods get a prefix returning bool, as mods that gate them have (Harmony
    /// skips it after another prefix's false return); the ones called less often a postfix.
    ///
    /// With ONI_STAND_ASIDE_TEST=fetch, none of these, but a prefix that skips the Duplicants'
    /// fetch update (PickupableSensor.Update), as Fast Track's own update did on U59
    /// (tests/e2e/fast-offset-tables-no-fetch.yaml). They fetch nothing then.
    public sealed class Mod : UserMod2
    {
        public static long Brains, Rails, Cleanups, Items, Sublimations, Setters, Offsets, Frees;

        public override void OnLoad(Harmony harmony)
        {
            if (Environment.GetEnvironmentVariable("ONI_STAND_ASIDE_TEST") == "fetch")
            {
                harmony.Patch(AccessTools.Method(typeof(PickupableSensor), "Update"), prefix: new HarmonyMethod(typeof(Mod), nameof(Skip)));
                return;
            }
            void Patch(MethodBase method, string prefix, string postfix) => harmony.Patch(method,
                prefix == null ? null : new HarmonyMethod(typeof(Mod), prefix), postfix == null ? null : new HarmonyMethod(typeof(Mod), postfix));
            Patch(AccessTools.Method(typeof(BrainScheduler), "RenderEveryTick"), nameof(Brain), null);
            Patch(AccessTools.Method(typeof(SolidConduitFlow), "RenderEveryTick"), nameof(Rail), null);
            Patch(AccessTools.Method(typeof(KBatchedAnimUpdater), "CleanUp"), nameof(Cleanup), null);
            Patch(AccessTools.Method(typeof(JobManager), "DoNextWorkItem"), null, nameof(Item));
            Patch(AccessTools.Method(typeof(Sublimates), "Sim200ms"), null, nameof(Sublimated));
            foreach (var setter in AccessTools.GetDeclaredMethods(typeof(SymbolOverrideInfoGpuData)))
                if (setter.Name == "SetSymbolOverrideInfo") Patch(setter, nameof(Setter), null);
            Patch(AccessTools.Method(typeof(OffsetTracker), "ValidateOffsets"), null, nameof(Offset));
            Patch(AccessTools.Method(typeof(GameScenePartitioner), "Free"), nameof(Free), null);
            Debug.Log("[StandAsideTestMod] patched");
        }

        static bool Skip() => false;
        static bool Brain() { Brains++; return true; }
        static bool Rail() { Rails++; return true; }
        static bool Cleanup() { Cleanups++; return true; }
        static bool Setter() { Setters++; return true; }
        static bool Free() { Frees++; return true; }
        // The game calls these from its workers too: the counts are lower bounds there.
        static void Item() => Items++;
        static void Offset() => Offsets++;
        static void Sublimated() => Sublimations++;
    }
}
