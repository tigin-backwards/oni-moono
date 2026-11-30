using System;
using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fix-old-colony-memory` (Bug fixes, on by default; docs/tweaks/fix-old-colony-memory.md). Each load of a save, from a colony or from
    /// the main menu, kept every object of the colony before it in memory, so a session that loads
    /// a few times grows by its colony's size each time (a mid-game colony: about 0.5 GB in Moono,
    /// 1.8 GB in the original game; issue #146's report).
    ///
    /// The game tears a colony down in Game.DestroyInstances, which resets its static managers,
    /// while the scene's objects skip their own clean-up (KMonoBehaviour.OnDestroy calls
    /// OnLoadLevel, not OnCleanUp, while a scene loads). TemperatureOverlayInfraredVisualizerBase's
    /// sets of visible and tinted visualizers are static and are not among those reset, so they
    /// keep the old colony's visualizers, and through them the rest of it. The tweak clears them
    /// after DestroyInstances. The new colony's visualizers add themselves as they spawn, as in
    /// a first load.
    [GameMember(GameUse.Postfix, "System.Void Game::DestroyInstances()")]
    [GameMember(GameUse.Uses, "HybridListHashSet`1<TemperatureOverlayInfraredVisualizerBase> TemperatureOverlayInfraredVisualizerBase::visibleVisualizers")]
    [GameMember(GameUse.Uses, "HybridListHashSet`1<TemperatureOverlayInfraredVisualizerBase> TemperatureOverlayInfraredVisualizerBase::tintedVisualizers")]
    [GameMember(GameUse.Uses, "HybridListHashSet`1<TemperatureOverlayInfraredVisualizerBase> TemperatureOverlayInfraredVisualizerBase::clearingVisualizers")]
    public static class OldColonyRelease
    {
        public const string Name = "fix-old-colony-memory";

        static HybridListHashSet<TemperatureOverlayInfraredVisualizerBase>[] sets;

        /// For tests: how many visualizers the last teardown let go of.
        public static int Released { get; private set; }

        public static void Install(Harmony harmony)
        {
            sets = new[] { Set("visibleVisualizers"), Set("tintedVisualizers"), Set("clearingVisualizers") };
            harmony.Patch(AccessTools.Method(typeof(Game), "DestroyInstances"), postfix: new HarmonyMethod(typeof(OldColonyRelease), nameof(TornDown)));
        }

        static HybridListHashSet<TemperatureOverlayInfraredVisualizerBase> Set(string name)
        {
            var field = AccessTools.Field(typeof(TemperatureOverlayInfraredVisualizerBase), name)
                        ?? throw new InvalidOperationException($"{Name}: TemperatureOverlayInfraredVisualizerBase.{name} was not found");
            return (HybridListHashSet<TemperatureOverlayInfraredVisualizerBase>)field.GetValue(null);
        }

        static void TornDown()
        {
            int n = 0;
            foreach (var set in sets)
            {
                n += set.Count;
                set.Clear();
            }
            Released = n;
            if (n > 0) global::Debug.Log($"{Name}: let go of {n} infrared visualizers of the colony torn down");
        }
    }
}
