using System.Collections.Generic;
using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fix-destroyed-item-memory` (Bug fixes, on by default;
    /// docs/tweaks/fix-destroyed-item-memory.md). Items that were used up, merged or destroyed
    /// stayed in memory until the colony was closed, and dead critters' labels while the camera
    /// was zoomed out (issue #228).
    ///
    /// WorldInventory files each item that can be fetched under every tag it has at that moment,
    /// and takes it out again under the tags it has when it no longer can be. A tag lost in
    /// between keeps the item: `Reachable` always is, as a destroyed item's ReachabilityMonitor
    /// stops, and removes the tag, before its FetchableMonitor reports the item gone; `Fresh` and
    /// `Sealed` when the item changed meanwhile. The tweak takes the item out under every tag.
    ///
    /// NameDisplayScreen removes the labels (name, health bar) of Duplicants and critters that are
    /// gone from LateUpdate, but only while labels show: zoomed in, with no overlay. The tweak
    /// has it remove them every ten seconds of real time in any view.
    [GameMember(GameUse.Postfix, "System.Void WorldInventory::OnRemovedFetchable(System.Object)")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.Dictionary`2<Tag,System.Collections.Generic.HashSet`1<Pickupable>> WorldInventory::Inventory")]
    [GameMember(GameUse.Postfix, "System.Void NameDisplayScreen::LateUpdate()")]
    [GameMember(GameUse.Uses, "System.Void NameDisplayScreen::RemoveDestroyedEntries()")]
    public static class DestroyedItemRelease
    {
        public const string Name = "fix-destroyed-item-memory";

        const float LabelSeconds = 10f;
        static float nextLabels;

        public static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(WorldInventory), nameof(WorldInventory.OnRemovedFetchable)),
                postfix: new HarmonyMethod(typeof(DestroyedItemRelease), nameof(Removed)));
            harmony.Patch(AccessTools.Method(typeof(NameDisplayScreen), nameof(NameDisplayScreen.LateUpdate)),
                postfix: new HarmonyMethod(typeof(DestroyedItemRelease), nameof(LabelsUpdated)));
        }

        static void Removed(WorldInventory __instance, object data)
        {
            var item = ((UnityEngine.GameObject)data).GetComponent<Pickupable>();
            foreach (var entry in __instance.Inventory) entry.Value.Remove(item);
        }

        static void LabelsUpdated(NameDisplayScreen __instance)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < nextLabels || App.isLoading || App.IsExiting) return;
            nextLabels = now + LabelSeconds;
            __instance.RemoveDestroyedEntries();
        }
    }
}
