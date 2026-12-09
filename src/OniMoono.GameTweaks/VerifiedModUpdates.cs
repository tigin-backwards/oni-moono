using System;
using System.Reflection;
using HarmonyLib;
using KMod;
using OniMoono.Tweaks;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    /// Not a Moono Tweaks row: part of the launcher's Update before Play (docs/LAUNCHER.md, "Mod
    /// updates"; docs/tweaks/verified-mod-updates.md). Installed only when the launcher is on and
    /// Update before Play is ticked (the host's gate, GameTweakNames.Gated): the launcher has then
    /// checked every Workshop mod against the Workshop and updated it before the game started, so
    /// the game's own start-up check, SteamUGCService.NeedsUpdate (Steam's install time older than
    /// the upload: a forced DownloadItem, then KMod.Manager.Update reinstalling the mod and asking
    /// for a restart when it is on), answers no. That check judges by Steam's install time, which
    /// a stale record of Steam's keeps old after the content is current: the game then downloads
    /// nothing new, reinstalls the same files and asks for a restart at every start.
    ///
    /// Everything else is the game's: the first details query and label.version's re-copy
    /// (KMod.Manager.Subscribe), a corrupt mod's re-download (ForceDownloadContent), a new
    /// upload's reinstall and restart prompt. It stays on whatever other mods do: the launcher
    /// has verified and updated every Workshop mod, so a forced download from Steam's install
    /// time is redundant even where another updater would have asked for one. Mod Updater (with
    /// its auto-update) takes the service's clients, which leaves this patch with nothing to
    /// stop; Mod Manager patches other methods. A foreign patch of NeedsUpdate or another
    /// service is named in the log, and changes nothing.
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Boolean SteamUGCService::NeedsUpdate(Steamworks.SteamUGCDetails_t)", "76bc5b6cd1157166 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612 win-761211-nosim", "2a61dd9511af4d31 linux-763796 linux-764025 linux-764961 linux-766087 linux-766861 win-763796 win-764025 win-764961 win-766087 win-766861")]
    public static class VerifiedModUpdates
    {
        public const string Name = "verified-mod-updates";

        static MethodBase needsUpdate;
        static string noted;
        static bool decided;

        public static void Install(Harmony harmony)
        {
            needsUpdate = AccessTools.Method(typeof(SteamUGCService), "NeedsUpdate") ?? throw new MissingMethodException("SteamUGCService", "NeedsUpdate");
            harmony.Patch(needsUpdate, prefix: new HarmonyMethod(typeof(VerifiedModUpdates), nameof(NeedsUpdate)));
        }

        /// For the log only: a foreign patch of NeedsUpdate, or another SteamUGCService than the
        /// game's. Neither turns it off.
        static string Other()
        {
            var service = SteamUGCService.Instance;
            if (service == null) return "no SteamUGCService";
            if (service.GetType() != typeof(SteamUGCService)) return $"SteamUGCService is {service.GetType().FullName}";
            return ForeignPatches.Find(needsUpdate);
        }

        /// No forced download: the launcher updated the mods before the game started, whatever
        /// other mods do (their own updates still apply).
        static bool NeedsUpdate(ref bool __result)
        {
            var other = Other();
            if (!decided || other != noted)
            {
                decided = true;
                noted = other;
                Debug.Log($"[Moono] {Name}: the launcher updated the Workshop mods before the start: no forced downloads from Steam's install times"
                    + (other != null ? $" (also: {other}; it stays on)" : ""));
            }
            __result = false;
            return false;
        }
    }
}
