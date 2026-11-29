using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    using Handle = HandleVector<int>.Handle;

    /// Game tweak `partitioner-slot-quarantine` (Bug fixes, on by default; it changes which slot a
    /// new scene-partitioner entry gets, so it is left out of `exact`): a freed scene-partitioner
    /// handle's slot is not handed out again until the partitioner's next Sim1000ms has dropped
    /// the handle's copies from its nodes (#134, Klei's r51270).
    ///
    /// The bug. GameScenePartitioner keeps its entries in a KCompactedVector, whose HandleVector
    /// gives each slot a byte version: a free bumps it and pushes the slot on a stack, and the
    /// next Add pops it straight away. ScenePartitioner.Remove only marks the entry's nodes dirty;
    /// the freed handle stays in their lists until Sim1000ms scans them, or a walk meets it,
    /// and either drops it because its lookup fails. When one slot is freed and reused 256 times
    /// before that (a pile of debris landing: each Pickupable.AddFaller adds and frees an entry,
    /// 512 times a frame measured on a late-game colony), the version wraps back to the stale
    /// copy's, and the copy names the slot's new owner, in another layer: a fetch-chore gather
    /// returns a falling item (ChoreConsumer.FindNextChore's "found an entry that wasn't a
    /// FetchChore"), or, in Moono, FetchAreaChore's visitor reads it as a FetchChore and crashes.
    ///
    /// The fix. GameScenePartitioner.Free still frees the slot as the game does (the version
    /// moves on, so the stale copies fail their lookup as before), then takes it back off the
    /// free stack and holds it (SlotQuarantine) until a Sim1000ms that started after the free has
    /// completed. That scan has cleaned every node the free marked dirty, which holds every copy
    /// of the handle: Remove marks the entry's current nodes, and UpdatePosition takes the handle
    /// out of the nodes it leaves. With fast-partitioner-cleanup the scan drops the same handles
    /// (PartitionerFreed's records of the nodes). The slots then go back on the stack in the order
    /// they were freed. A slot's version so moves by one a sweep at most, and no copy outlives
    /// the sweep after its free, so it never names the next owner. The cost: the slots freed
    /// within a game second (about 1,600 on a late-game colony, up to 2,900 held at once) are
    /// new ones for a while, so the slot table is that much longer (5 bytes a slot), and each
    /// free appends to a list.
    ///
    /// Nothing in the game depends on which slot an entry gets: handles are never saved, the
    /// entries' data list is ordered by Allocate and Free alone (KCompactedVector), and the
    /// nodes' lists by insertion. SlotQuarantine.DefaultCap slots held before a sweep (a load
    /// frees hundreds of thousands of entries before its first one) all go back at once: each
    /// was freed once since it was handed out, so a version then moves by one every 16,384
    /// frees, and a wrap would take over 4 million before a sweep. A colony's unload (GameScenePartitioner.OnForcedCleanUp, which clears the vector) or a new
    /// partitioner drops what is held. Every free and sweep is on the main thread (the vector
    /// has no lock); a Free whose slot is not on top of the stack afterwards (another mod's
    /// change of it) is left as it is.
    [GameMember(GameUse.Prefix | GameUse.Postfix, "System.Void GameScenePartitioner::Free(HandleVector`1/Handle<System.Int32>&)")]
    [GameMember(GameUse.Postfix, "System.Void GameScenePartitioner::OnForcedCleanUp()")]
    [GameMember(GameUse.Prefix | GameUse.Postfix, "System.Void ScenePartitioner::Sim1000ms(System.Single)")]
    [GameMember(GameUse.Uses, "KCompactedVector`1<ScenePartitionerEntry> GameScenePartitioner::scenePartitionerEntries")]
    [GameMember(GameUse.Uses, "ScenePartitioner GameScenePartitioner::partitioner")]
    [GameMember(GameUse.Uses, "HandleVector`1<System.Int32> KCompactedVectorBase::handles")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.Stack`1<HandleVector`1/Handle<!0>> HandleVector`1::freeHandles")]
    public static class PartitionerSlotQuarantine
    {
        public const string Name = "partitioner-slot-quarantine";

        /// Whether the tweak is installed (test mods read it).
        public static bool Active { get; private set; }

        static readonly SlotQuarantine<Handle> held = new();
        // The slot table the held slots are of.
        static HandleVector<int> owner;

        /// Slots held now, at most at once, let go by sweeps and let go early (the cap).
        public static int Held => held.Count;
        public static int Peak => held.Peak;
        public static long Released => held.Released;
        public static long Spilled => held.Spilled;

        public static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(GameScenePartitioner), nameof(GameScenePartitioner.Free)),
                prefix: new HarmonyMethod(typeof(PartitionerSlotQuarantine), nameof(Freeing)),
                postfix: new HarmonyMethod(typeof(PartitionerSlotQuarantine), nameof(Freed)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(GameScenePartitioner), "OnForcedCleanUp"),
                postfix: new HarmonyMethod(typeof(PartitionerSlotQuarantine), nameof(Unloaded)));
            harmony.Patch(AccessTools.Method(typeof(ScenePartitioner), nameof(ScenePartitioner.Sim1000ms)),
                prefix: new HarmonyMethod(typeof(PartitionerSlotQuarantine), nameof(Sweeping)) { priority = Priority.Last },
                postfix: new HarmonyMethod(typeof(PartitionerSlotQuarantine), nameof(Swept)) { priority = Priority.Last });
            Active = true;
        }

        /// Before a Free: the slot and how many slots the free stack holds (-1: nothing to free).
        static void Freeing(GameScenePartitioner __instance, ref Handle handle, out long __state)
        {
            __state = handle.IsValid() ? (long)__instance.scenePartitionerEntries.handles.freeHandles.Count << 32 | (uint)(handle.index & 0xFFFFFF) : -1;
        }

        /// After it: the slot it pushed, held instead.
        static void Freed(GameScenePartitioner __instance, long __state)
        {
            if (__state < 0) return;
            var handles = __instance.scenePartitionerEntries.handles;
            var free = handles.freeHandles;
            if (free.Count != (int)(__state >> 32) + 1 || (free.Peek().index & 0xFFFFFF) != (int)(__state & 0xFFFFFF)) return;
            if (!ReferenceEquals(owner, handles))
            {
                held.Clear();
                owner = handles;
            }
            held.Hold(free.Pop(), free);
        }

        static void Unloaded()
        {
            held.Clear();
            owner = null;
        }

        static bool Ours(ScenePartitioner partitioner) =>
            GameScenePartitioner.Instance is { } game && ReferenceEquals(game.partitioner, partitioner)
            && ReferenceEquals(game.scenePartitionerEntries.handles, owner);

        static void Sweeping(ScenePartitioner __instance)
        {
            if (Ours(__instance)) held.SweepStarting();
        }

        /// After a completed scan of the dirty nodes: the slots freed before it go back.
        static void Swept(ScenePartitioner __instance, bool __runOriginal)
        {
            if (!Ours(__instance)) return;
            if (__runOriginal) held.SweepDone(owner.freeHandles);
            else held.SweepSkipped();
        }
    }
}
