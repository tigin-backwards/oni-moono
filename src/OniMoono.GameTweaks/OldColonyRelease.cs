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
    ///
    /// Game.SpawnFXParams.Pool, a static pool of effect requests, keeps the ones it got back with
    /// their last fields set: the Game's pool of that effect's objects, whose factory holds the
    /// Game, and through it the whole colony. The tweak empties that pool too; the next effect
    /// makes a fresh request, as the pool does when it is empty.
    [GameMember(GameUse.Postfix, "System.Void Game::DestroyInstances()")]
    [GameMember(GameUse.Uses, "HybridListHashSet`1<TemperatureOverlayInfraredVisualizerBase> TemperatureOverlayInfraredVisualizerBase::visibleVisualizers")]
    [GameMember(GameUse.Uses, "HybridListHashSet`1<TemperatureOverlayInfraredVisualizerBase> TemperatureOverlayInfraredVisualizerBase::tintedVisualizers")]
    [GameMember(GameUse.Uses, "HybridListHashSet`1<TemperatureOverlayInfraredVisualizerBase> TemperatureOverlayInfraredVisualizerBase::clearingVisualizers")]
    [GameMember(GameUse.Uses, "UnityEngine.Pool.ObjectPool`1<Game/SpawnFXParams> Game/SpawnFXParams::Pool")]
    public static class OldColonyRelease
    {
        public const string Name = "fix-old-colony-memory";

        static HybridListHashSet<TemperatureOverlayInfraredVisualizerBase>[] sets;
        static object fxPool;
        static System.Reflection.MethodInfo fxPoolClear;
        static System.Reflection.PropertyInfo fxPoolCount;

        /// For tests: how many visualizers the last teardown let go of.
        public static int Released { get; private set; }

        public static void Install(Harmony harmony)
        {
            sets = new[] { Set("visibleVisualizers"), Set("tintedVisualizers"), Set("clearingVisualizers") };
            var paramsType = AccessTools.Inner(typeof(Game), "SpawnFXParams") ?? throw new InvalidOperationException($"{Name}: Game.SpawnFXParams was not found");
            fxPool = (AccessTools.Field(paramsType, "Pool") ?? throw new InvalidOperationException($"{Name}: Game.SpawnFXParams.Pool was not found")).GetValue(null);
            fxPoolClear = fxPool.GetType().GetMethod("Clear", Type.EmptyTypes) ?? throw new InvalidOperationException($"{Name}: the effect pool has no Clear");
            fxPoolCount = fxPool.GetType().GetProperty("CountInactive");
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
            int fx = fxPoolCount?.GetValue(fxPool) is int c ? c : 0;
            fxPoolClear.Invoke(fxPool, null);
            Released = n;
            if (n > 0 || fx > 0) global::Debug.Log($"{Name}: let go of {n} infrared visualizers and {fx} effect requests of the colony torn down");
        }
    }
}
