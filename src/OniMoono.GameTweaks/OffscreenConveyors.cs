using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `off-screen-conveyors` (changes behavior, see below). Every frame
    /// SolidConduitFlow.RenderEveryTick moves every item traveling on a conveyor rail a step along
    /// it (a late-game colony: about 950 items a frame, 85% of them off screen), and each move
    /// marks the item for the cell-change monitor and its animation for an update.
    ///
    /// This makes the same moves, in the same order, for items whose rail section (the chunk of
    /// their cell or the cell they come from) is on screen, and skips them for the rest. An item
    /// skipped while moving is placed at its cell's center once it stops (where a finished move
    /// leaves it); one that comes on screen moves from there on as before.
    ///
    /// What changes: while off screen, a traveling item's transform (and with it the cell the game
    /// files it under for partitioner lookups, decor and radiation) lags behind its place in the
    /// conveyor's flow until it stops or comes on screen. The flow itself — what is carried where,
    /// and when it arrives — is the conveyor grid's and is not affected.
    [GameMember(GameUse.Prefix, "Pickupable SolidConduitFlow::RemovePickupable(System.Int32)")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void SolidConduitFlow::RenderEveryTick(System.Single)", "3b200f787174ece4 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "00b36f18a107e8ed linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    public static class OffscreenConveyors
    {
        public const string Name = "off-screen-conveyors";

        /// Items skipped while moving and not yet placed again.
        static readonly HashSet<int> skipped = new HashSet<int>();

        /// The flow `skipped` belongs to; another (a new game) starts it empty.
        static SolidConduitFlow skippedFor;

        public static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(SolidConduitFlow), nameof(SolidConduitFlow.RenderEveryTick)), prefix: new HarmonyMethod(typeof(OffscreenConveyors), nameof(RenderEveryTick)));
            harmony.Patch(AccessTools.Method(typeof(SolidConduitFlow), nameof(SolidConduitFlow.RemovePickupable)), prefix: new HarmonyMethod(typeof(OffscreenConveyors), nameof(RemovingPickupable)));
        }

        /// SolidConduitFlow.RemovePickupable(cell), every way an item leaves the rail (taken by a
        /// consumer, bridge or filter, emptied, or dumped when the conveyor is deconstructed): a
        /// skipped item is first placed where the game's last move would have put it, so it does
        /// not leave the rail (or drop into the world) where it was last moved.
        internal static void RemovingPickupable(SolidConduitFlow __instance, int cell_idx)
        {
            if (skipped.Count == 0 || !ReferenceEquals(__instance, skippedFor)) return;
            var contents = __instance.GetContents(cell_idx);
            if (!contents.pickupableHandle.IsValid() || !skipped.Remove(contents.pickupableHandle.index)) return;
            var pickupable = __instance.GetPickupable(contents.pickupableHandle);
            if (pickupable == null) return;
            // Where the game's last move put it: an item is drawn by the conduit it came from, whose
            // last flow points into this cell, between that conduit's cell and this one (as in
            // RenderEveryTick); an item that did not move this step rests at the cell's center.
            Vector3 at = Grid.CellToPosCCC(cell_idx, Grid.SceneLayer.SolidConduitContents);
            foreach (int source in new[] { Grid.CellAbove(cell_idx), Grid.CellBelow(cell_idx), Grid.CellLeft(cell_idx), Grid.CellRight(cell_idx) })
            {
                if (!Grid.IsValidCell(source)) continue;
                var conduit = __instance.GetConduit(source);
                if (conduit.idx == -1) continue;
                var flow = conduit.GetLastFlowInfo(__instance);
                if (flow.direction == SolidConduitFlow.FlowDirection.None || SolidConduitFlow.GetCellFromDirection(source, flow.direction) != cell_idx) continue;
                at = Vector3.Lerp(Grid.CellToPosCCC(source, Grid.SceneLayer.SolidConduitContents), at, __instance.ContinuousLerpPercent);
                break;
            }
            pickupable.transform.SetPosition(at);
        }

        /// SolidConduitFlow.RenderEveryTick(float), with off-screen moves skipped.
        static bool RenderEveryTick(SolidConduitFlow __instance)
        {
            if (!ReferenceEquals(__instance, skippedFor))
            {
                skipped.Clear();
                skippedFor = __instance;
            }
            var updater = Singleton<KBatchedAnimUpdater>.Instance;
            var soa = __instance.GetSOAInfo();
            float lerp = __instance.ContinuousLerpPercent;
            for (int i = 0; i < soa.NumEntries; i++)
            {
                var conduit = soa.GetConduit(i);
                var flow = conduit.GetLastFlowInfo(__instance);
                int cell = conduit.GetCell(__instance);
                if (flow.direction == SolidConduitFlow.FlowDirection.None)
                {
                    if (skipped.Count > 0) PlaceIfSkipped(__instance, cell);
                    continue;
                }
                int from = SolidConduitFlow.GetCellFromDirection(cell, flow.direction);
                var contents = __instance.GetContents(from);
                if (!contents.pickupableHandle.IsValid()) continue;
                if (updater != null && !Visible(updater, cell) && !Visible(updater, from))
                {
                    skipped.Add(contents.pickupableHandle.index);
                    continue;
                }
                skipped.Remove(contents.pickupableHandle.index);
                Vector3 a = Grid.CellToPosCCC(cell, Grid.SceneLayer.SolidConduitContents);
                Vector3 b = Grid.CellToPosCCC(from, Grid.SceneLayer.SolidConduitContents);
                var pickupable = __instance.GetPickupable(contents.pickupableHandle);
                if (pickupable != null) pickupable.transform.SetPosition(Vector3.Lerp(a, b, lerp));
            }
            return false;
        }

        /// An item in `cell` (at rest, or leaving the rail) that was skipped while moving goes to the
        /// cell's center.
        static void PlaceIfSkipped(SolidConduitFlow flow, int cell)
        {
            var contents = flow.GetContents(cell);
            if (!contents.pickupableHandle.IsValid() || !skipped.Remove(contents.pickupableHandle.index)) return;
            var pickupable = flow.GetPickupable(contents.pickupableHandle);
            if (pickupable != null) pickupable.transform.SetPosition(Grid.CellToPosCCC(cell, Grid.SceneLayer.SolidConduitContents));
        }

        static bool Visible(KBatchedAnimUpdater updater, int cell)
            => updater.IsChunkVisible(KBatchedAnimUpdater.PosToChunkXY(Grid.CellToPos(cell)));
    }
}
