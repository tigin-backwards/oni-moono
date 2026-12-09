using System;
using HarmonyLib;
using KMod;
using OniMoono.Tweaks;
using System.Reflection;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    /// Always on (not a Moono Tweaks row): Moono's own Workshop item (docs/INSTALL-MODES.md),
    /// which carries Moono's players and is no mod, never reaches the game's mod manager while
    /// Moono runs the game: no mod is made for it and no event reported, so it is neither a
    /// broken mod nor a mod event; a mod the profile's mods.json has for it (the original game,
    /// which runs the item's loader mod, keeps one) is dropped from the list too. U59's KMod.Steam.MakeMod takes a Workshop item only as a legacy
    /// zip and reports a folder (as this item is) as DownloadFailed; U60's
    /// MakeModAndReportOutcome takes folders and lists this one with no supported content. Each
    /// build has one of the two returning a KMod.Mod, and that one is patched. The item is told by
    /// its moono.json marker (MoonoItemMarker), not by an ID. Every other item goes through the
    /// game's own code.
    ///
    /// Steamworks is reached by reflection (the tweaks are built against the game's assemblies
    /// CI has, which leave Steamworks.NET out).
    [GameMember(GameUse.Prefix | GameUse.Replaces, "KMod.Mod KMod.Steam::MakeModAndReportOutcome(SteamUGCService/Mod)", "04a676d4fb13bce4 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612", "62403b9d64479bf0 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Uses, "Steamworks.PublishedFileId_t SteamUGCService/Mod::get_fileId()")]
    [GameMember(GameUse.Uses, "KMod.Steam/MakeModResult KMod.Steam::MakeMod(SteamUGCService/Mod)")]
    public static class OwnWorkshopItem
    {
        public const string Name = "skip-own-workshop-item";

        static bool logged;
        static MethodInfo installInfo;
        static PropertyInfo fileId;

        public static void Install(Harmony harmony)
        {
            installInfo = AccessTools.Method("Steamworks.SteamUGC:GetItemInstallInfo")
                ?? throw new MissingMethodException("Steamworks.SteamUGC", "GetItemInstallInfo");
            fileId = AccessTools.Property(typeof(SteamUGCService.Mod), "fileId") ?? throw new MissingMemberException("SteamUGCService.Mod", "fileId");
            var target = AccessTools.Method(typeof(Steam), "MakeModAndReportOutcome", new[] { typeof(SteamUGCService.Mod) });
            if (target == null || target.ReturnType != typeof(Mod)) target = AccessTools.Method(typeof(Steam), "MakeMod", new[] { typeof(SteamUGCService.Mod) });
            if (target == null || target.ReturnType != typeof(Mod)) throw new MissingMethodException("KMod.Steam", "MakeMod");
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(OwnWorkshopItem), nameof(MakeMod)));
        }

        /// Null for Moono's item, as the game returns for an item it makes no mod of (its caller
        /// subscribes nothing then); the game's code for any other.
        static bool MakeMod(SteamUGCService.Mod subscribed, ref Mod __result)
        {
            if (subscribed == null) return true;
            // SteamUGC.GetItemInstallInfo(fileId, out sizeOnDisk, out folder, 1024, out timeStamp), as MakeMod asks.
            var id = fileId.GetValue(subscribed);
            var args = new object[] { id, 0UL, null, 1024u, 0u };
            if (!(installInfo.Invoke(null, args) is bool found) || !found || !(args[2] is string folder)) return true;
            if (!MoonoItemMarker.IsMoonoItem(folder)) return true;
            // A mod the profile's mods.json kept for the item (the original game lists it and
            // runs its loader mod) leaves the list as well, without an event: Manager.Sanitize
            // would otherwise uninstall it and report that in a dialog at the main menu.
            var label = id.ToString();
            int dropped = Global.Instance.modManager.mods.RemoveAll(m => m.label.distribution_platform == Label.DistributionPlatform.Steam && m.label.id == label);
            if (!logged)
            {
                logged = true;
                Debug.Log($"[Moono] Workshop item {subscribed.title} is Moono itself, not a mod: left out of the mod list"
                    + (dropped > 0 ? " (and out of mods.json's)" : ""));
            }
            __result = null;
            return false;
        }
    }
}
