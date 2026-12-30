using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fix-sweepy-dock-crash` (Bug fixes, on by default;
    /// docs/tweaks/fix-sweepy-dock-crash.md). Issue #242.
    ///
    /// A Sweepy's dock marks what is stored in it for sweeping (SweepBotStation.OnStorageChanged):
    /// Clearable.MarkForClear sets isMarkedForClear and registers the item with the sweep errands.
    /// An item split off a larger pile on its way into the dock spawns after that, and
    /// Clearable.OnSpawn takes a marked, stored item for one restored from a save. It asks the
    /// parent's first Storage whether marks are allowed. The dock's first Storage is the one for
    /// Sweepy's metal, which says no, so OnSpawn clears isMarkedForClear and leaves the item
    /// registered. CancelClearing does nothing for an unmarked item: the item stays a sweep
    /// errand wherever it goes next, a conveyor rail included. A Duplicant or Flydo then takes it
    /// off the rail, the rail keeps moving it, and what destroys it later can't remove it from
    /// the storage it is in. A critter that looks for food in a feeder with such an item crashes
    /// the game (SolidConsumerMonitor.FindFood).
    ///
    /// The tweak marks an item again that OnSpawn left registered: it is swept from the dock as
    /// before, and the game's own CancelClearing ends the errand when the item is stored elsewhere.
    [GameMember(GameUse.Postfix, "System.Void Clearable::OnSpawn()")]
    [GameMember(GameUse.Uses, "System.Boolean Clearable::isMarkedForClear")]
    [GameMember(GameUse.Uses, "HandleVector`1/Handle<System.Int32> Clearable::clearHandle")]
    [GameMember(GameUse.Uses, "System.Void Clearable::RefreshClearableStatus(System.Boolean)")]
    public static class SweepyDockCrash
    {
        public const string Name = "fix-sweepy-dock-crash";

        public static void Install(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(Clearable), "OnSpawn"),
                postfix: new HarmonyMethod(typeof(SweepyDockCrash), nameof(Spawned)));

        static void Spawned(Clearable __instance)
        {
            if (__instance.isMarkedForClear || !__instance.clearHandle.IsValid()) return;
            __instance.isMarkedForClear = true;
            __instance.RefreshClearableStatus(force_update: true);
        }
    }
}
