using System;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace OniMoono.GameTweaks
{
    /// The memory line's game counts (the engine's MemoryLine; not a tweak, always on): each a
    /// read of a game list's Count or a static, on the main thread, once a line.
    ///
    /// Each count is read by a method of its own, so a member a game version lacks fails that
    /// method as it is compiled: the count is then left out for the session, the others go on.
    /// Install's patch, a postfix on Game.OnSpawn, only tells the engine a colony has loaded.
    public static class MemoryCounts
    {
        /// The counts' names, in the order Take fills them. The engine takes "colony" (1 while
        /// a Game exists), "cycle", "game seconds" and "fmod bytes" for the line's other parts.
        public static readonly string[] Names =
        [
            "colony", "cycle", "game seconds", "fmod bytes",
            "duplicants", "other brains", "pickupables", "entombed", "falling",
            "notifications", "report days", "partitioner entries", "anim updates",
        ];

        static readonly Func<long>[] readers =
        [
            Colony, Cycle, GameSeconds, FmodBytes,
            Duplicants, OtherBrains, Pickupables, Entombed, Falling,
            Notifications, ReportDays, PartitionerEntries, AnimUpdates,
        ];

        /// Counts whose reader failed once: left out from then on.
        static readonly bool[] failed = new bool[readers.Length];

        static System.Action loaded;

        /// `colonyLoaded` is called at the end of each Game.OnSpawn.
        public static void Install(Harmony harmony, System.Action colonyLoaded)
        {
            loaded = colonyLoaded;
            harmony.Patch(AccessTools.Method(typeof(Game), "OnSpawn") ?? throw new MissingMethodException("Game", "OnSpawn"),
                postfix: new HarmonyMethod(typeof(MemoryCounts), nameof(Spawned)) { priority = Priority.Last });
        }

        static void Spawned() => loaded?.Invoke();

        /// Fills `values` (as long as Names; -1 where unknown).
        public static void Take(long[] values)
        {
            for (int i = 0; i < readers.Length && i < values.Length; i++)
            {
                if (failed[i]) continue;
                try
                {
                    values[i] = readers[i]();
                }
                catch (Exception)
                {
                    // A member this game lacks, or a manager half torn down: this count goes.
                    if (i != 0) failed[i] = true;
                    values[i] = -1;
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long Colony() => Game.Instance != null ? 1 : 0;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long Cycle() => GameClock.Instance is { } c && c != null ? c.GetCycle() : -1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long GameSeconds() => GameClock.Instance is { } c && c != null ? (long)c.GetTime() : -1;

        /// FMOD's allocations (its own count; non-blocking, so it may lag a call behind).
        [MethodImpl(MethodImplOptions.NoInlining)]
        static long FmodBytes() => FMOD.Memory.GetStats(out int current, out _, false) == FMOD.RESULT.OK ? current : -1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long Duplicants() => Components.LiveMinionIdentities?.Count ?? -1;

        /// Brains that are not a live Duplicant's: critters and robots.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static long OtherBrains()
        {
            if (Components.Brains == null || Components.LiveMinionIdentities == null) return -1;
            return Math.Max(0, Components.Brains.Count - Components.LiveMinionIdentities.Count);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long Pickupables() => Components.Pickupables?.Count ?? -1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long Entombed() => SaveGame.Instance is { } save && save != null && save.entombedItemManager is { } m && m != null ? m.pickupables.Count : -1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long Falling() => GameComps.Gravities?.Count ?? -1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long Notifications() => NotificationManager.Instance is { } n && n != null ? n.notifications.Count : -1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long ReportDays() => ReportManager.Instance is { } r && r != null ? r.reports.Count : -1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long PartitionerEntries() => GameScenePartitioner.instance is { } p && p != null ? p.scenePartitionerEntries.Count : -1;

        /// The controllers KBatchedAnimUpdater updates (those it registered, both lists).
        [MethodImpl(MethodImplOptions.NoInlining)]
        static long AnimUpdates()
        {
            var updater = Singleton<KBatchedAnimUpdater>.Instance;
            return updater == null ? -1 : updater.updateList.Count + updater.alwaysUpdateList.Count;
        }
    }
}
