using System.Collections.Generic;
using HarmonyLib;

namespace OniMoono.GameTweaks
{
    using Handle = HandleVector<int>.Handle;

    /// The handles freed from the scene partitioner since its last Sim1000ms, by node, shared by
    /// fast-partitioner-cleanup and fast-partitioner-events (installed once by whichever is on;
    /// both declare the members it patches and reads).
    ///
    /// A handle is freed only through GameScenePartitioner.Free, which first removes it from the
    /// partitioner: ScenePartitioner.Remove, which marks the nodes it is in dirty and leaves the
    /// handle in their lists. Those lists drop a freed handle only when a walk (an event, a gather,
    /// a visit) or Sim1000ms's scan of the dirty nodes looks it up. A handle the scan finds looking
    /// up stays: one removed and freed whose slot was handed out again with its byte version back
    /// at the handle's (a slot freed and reused 256 times before the scan, #134). Its record is
    /// kept past the scan (`Carried`): when the slot's owner is freed the copy fails its lookup,
    /// and the game drops it at that node's next scan or walk although the node is not dirty
    /// until then. So every freed handle in a node's list is among those recorded for it.
    internal static class PartitionerFreed
    {
        /// The partitioner the records are for (each colony load makes a new one): the records
        /// are complete for it alone, from its first removal on.
        public static ScenePartitioner Owner { get; private set; }

        /// The handles removed since the last Sim1000ms, by node (layer, y, x); each DropFreed of a
        /// node keeps only those still in it and not yet freed (PartitionerWalkCore.FreedPlaces).
        /// After a Sim1000ms, the ones still in their node (PartitionerWalkCore.KeepListed).
        public static readonly Dictionary<(int, int, int), List<Handle>> Removed = new();

        /// How many nodes' records the last Sim1000ms kept: their nodes may hold a freed handle
        /// although they are not dirty (fast-partitioner-events then drops it as the walk does).
        public static int Carried { get; private set; }

        /// Lists `Removed` let go of, cleared, with their storage.
        static readonly Stack<List<Handle>> spareLists = new();

        public static void Install(Harmony harmony)
        {
            var remove = AccessTools.Method(typeof(ScenePartitioner), nameof(ScenePartitioner.Remove));
            // Under the first caller's Harmony ID; again if that tweak's install was taken back.
            if (ForeignPatches.Hooked(remove, typeof(PartitionerFreed))) return;
            harmony.Patch(remove, prefix: new HarmonyMethod(typeof(PartitionerFreed), nameof(Removing)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(typeof(ScenePartitioner), nameof(ScenePartitioner.Sim1000ms)), postfix: new HarmonyMethod(typeof(PartitionerFreed), nameof(Scanned)) { priority = Priority.Last });
        }

        static void Release()
        {
            foreach (var list in Removed.Values)
            {
                list.Clear();
                spareLists.Push(list);
            }
            Removed.Clear();
            Carried = 0;
        }

        /// ScenePartitioner.Remove: the nodes it is about to mark dirty, with the handle.
        static void Removing(ScenePartitioner __instance, Handle handle)
        {
            if (!GameScenePartitioner.Instance.Lookup(handle, out var entry)) return;
            if (!ReferenceEquals(Owner, __instance)) { Release(); Owner = __instance; }
            var e = __instance.GetNodeExtents(entry);
            for (int y = e.y; y < e.y + e.height; y++)
                for (int x = e.x; x < e.x + e.width; x++)
                {
                    if (!Removed.TryGetValue((entry.layer, y, x), out var list)) Removed[(entry.layer, y, x)] = list = spareLists.Count > 0 ? spareLists.Pop() : new List<Handle>();
                    list.Add(handle);
                }
        }

        static readonly List<(int, int, int)> letGo = new();

        /// After Sim1000ms's scan every dirty node has been cleaned: the records are done with but
        /// for the handles still in their node (looked up by the scan: a wrapped version).
        static void Scanned(ScenePartitioner __instance)
        {
            if (!ReferenceEquals(Owner, __instance)) return;
            var nodes = __instance.nodes;
            letGo.Clear();
            foreach (var pair in Removed)
            {
                var (layer, y, x) = pair.Key;
                if (pair.Value.Count == 0 || PartitionerWalkCore.KeepListed(nodes[layer, y, x].entries.dict, pair.Value) == 0) letGo.Add(pair.Key);
            }
            foreach (var key in letGo)
            {
                spareLists.Push(Removed[key]);
                Removed.Remove(key);
            }
            Carried = Removed.Count;
        }

        static readonly List<(int Place, Handle Handle)> dropping = new();
        static readonly System.Func<Handle, bool> freed = h => !GameScenePartitioner.Instance.Lookup(h, out _);

        /// Drops the node's freed handles as the game's descending walk would: how many.
        public static int DropFreed(HybridListHashSet<Handle> entries, int layer, int y, int x)
        {
            if (!Removed.TryGetValue((layer, y, x), out var handles)) return 0;
            PartitionerWalkCore.FreedPlaces(entries.dict, handles, freed, dropping);
            foreach (var (_, handle) in dropping) entries.Remove(handle);
            return dropping.Count;
        }
    }
}
