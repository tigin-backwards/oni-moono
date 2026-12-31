using System.Collections.Generic;
using System.Reflection;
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
    /// their cell or the cell they come from) is on screen. For the rest it works out where the
    /// game's move would put the item and moves it only when that is in another cell than the one
    /// it was last put in: once a step instead of every frame. An item skipped while moving is
    /// placed at its cell's center once it stops (where a finished move leaves it); one that comes
    /// on screen moves from there on as before.
    ///
    /// The cell an item is in is the game's at every frame. That cell is where the sim's element
    /// chunk for the item exchanges heat (SimTemperatureTransfer.OnCellChanged moves it), and
    /// where the game files the item for partitioner lookups, decor and radiation. An off-screen
    /// item's position within its cell lags until it changes cell, stops or comes on screen.
    /// The flow itself — what is carried where, and when it arrives — is the conveyor grid's and
    /// is not affected.
    [GameMember(GameUse.Prefix, "Pickupable SolidConduitFlow::RemovePickupable(System.Int32)")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void SolidConduitFlow::RenderEveryTick(System.Single)", "3b200f787174ece4 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "00b36f18a107e8ed linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    public static class OffscreenConveyors
    {
        public const string Name = "off-screen-conveyors";

        /// Items skipped while moving and not yet placed again, with the cell each was last put in.
        static readonly Dictionary<int, int> skipped = new Dictionary<int, int>();

        /// The flow `skipped` belongs to; another (a new game) starts it empty.
        static SolidConduitFlow skippedFor;

        public static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(SolidConduitFlow), nameof(SolidConduitFlow.RenderEveryTick)), prefix: new HarmonyMethod(typeof(OffscreenConveyors), nameof(RenderEveryTick)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(SolidConduitFlow), nameof(SolidConduitFlow.RemovePickupable)), prefix: new HarmonyMethod(typeof(OffscreenConveyors), nameof(RemovingPickupable)));
        }

        /// The method another owner's patch turns the tweak off for (postfixes run after it all the same).
        internal static IEnumerable<MethodBase> Guarded() => new[] { AccessTools.Method(typeof(SolidConduitFlow), nameof(SolidConduitFlow.RenderEveryTick)) };
        internal static ProbeRepairPolicy.GuardedKinds KindsOf(MethodBase method) => ProbeRepairPolicy.GuardedKinds.AllButPostfixes;

        internal static readonly StandAside Aside = new StandAside(Name, 1024, Guarded, KindsOf);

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

        /// SolidConduitFlow.RenderEveryTick(float), with off-screen items moved only into another cell.
        static bool RenderEveryTick(SolidConduitFlow __instance)
        {
            if (!ReferenceEquals(__instance, skippedFor))
            {
                skipped.Clear();
                skippedFor = __instance;
            }
            var soa = __instance.GetSOAInfo();
            if (Aside.On)
            {
                // The game's code moves the items under way; the skipped ones at rest are placed here.
                for (int i = 0; i < soa.NumEntries && skipped.Count > 0; i++)
                {
                    var conduit = soa.GetConduit(i);
                    if (conduit.GetLastFlowInfo(__instance).direction == SolidConduitFlow.FlowDirection.None) PlaceIfSkipped(__instance, conduit.GetCell(__instance));
                }
                skipped.Clear();
                return true;
            }
            var updater = Singleton<KBatchedAnimUpdater>.Instance;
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
                Vector3 a = Grid.CellToPosCCC(cell, Grid.SceneLayer.SolidConduitContents);
                Vector3 b = Grid.CellToPosCCC(from, Grid.SceneLayer.SolidConduitContents);
                Vector3 at = Vector3.Lerp(a, b, lerp);
                int handle = contents.pickupableHandle.index;
                if (updater != null && !Visible(updater, cell) && !Visible(updater, from))
                {
                    // The game's move, made only when it changes the item's cell.
                    int to = Grid.PosToCell(at);
                    bool known = skipped.TryGetValue(handle, out int placed);
                    if (known && placed == to) continue;
                    var item = __instance.GetPickupable(contents.pickupableHandle);
                    if (item == null) continue;
                    // Not skipped before: it is where its last move (on screen, or onto the rail) put it.
                    if (known || Grid.PosToCell(item.transform.GetPosition()) != to) item.transform.SetPosition(at);
                    skipped[handle] = to;
                    continue;
                }
                skipped.Remove(handle);
                var pickupable = __instance.GetPickupable(contents.pickupableHandle);
                if (pickupable != null) pickupable.transform.SetPosition(at);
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
