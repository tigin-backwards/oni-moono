using System;
using HarmonyLib;
using OniMoono.Tweaks;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    /// Not a Moono Tweaks row: the launcher's Game data folder (docs/LAUNCHER.md, "The game data
    /// folder", #210), installed only while a folder other than the game's default is active.
    /// Util.RootFolder is where the game builds every path to its data (saves, mods, kplayerprefs,
    /// key bindings, unlocks, retired colonies, blueprints): it answers that folder. The host
    /// installs it with the other tweaks, before any game code runs, so no caller has inlined
    /// the original. Util.GetKleiRootPath stays as it is: it holds Klei's Agreements (the data
    /// collection choice), shared by Klei's games, and only RootFolder reads it for the data.
    ///
    /// Steam Cloud saves need the default folder (Steam's Auto-Cloud for the game is fixed to
    /// it), so SaveLoader.GetCloudSavesAvailable answers false: the game then runs as without
    /// Steam's cloud. Its cloud and local buttons (the load screen, the new colony's screen, the
    /// options) don't show, new colonies go to save_files, and the load screen's
    /// CheckCloudLocalOverlap, which would move a colony's local saves into the cloud folder,
    /// does nothing.
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.String Util::RootFolder()", "ca6affa672630d67 linux-744825 linux-763796 linux-764025 linux-764961 linux-766087 linux-766861 win-744825 win-763796 win-764025 win-764961 win-766087 win-766861", "ad3a33acea9fa20f linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Boolean SaveLoader::GetCloudSavesAvailable()", "44e4ee6e8c34f346 linux-744825 linux-763796 linux-764025 linux-764961 linux-766087 linux-766861 win-744825 win-763796 win-764025 win-764961 win-766087 win-766861", "615b64f6403764cd linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    public static class GameDataFolder
    {
        public const string Name = "game-data-folder";
        /// The active folder; the host sets it before the install.
        public static string Path;
        static bool logged;

        public static void Install(Harmony harmony)
        {
            var root = AccessTools.Method(typeof(Util), nameof(Util.RootFolder)) ?? throw new MissingMethodException("Util", "RootFolder");
            var cloud = AccessTools.Method(typeof(SaveLoader), nameof(SaveLoader.GetCloudSavesAvailable)) ?? throw new MissingMethodException("SaveLoader", "GetCloudSavesAvailable");
            harmony.Patch(root, prefix: new HarmonyMethod(typeof(GameDataFolder), nameof(RootFolder)));
            harmony.Patch(cloud, prefix: new HarmonyMethod(typeof(GameDataFolder), nameof(CloudSaves)));
        }

        static bool RootFolder(ref string __result)
        {
            if (string.IsNullOrEmpty(Path)) return true;
            __result = Path;
            if (!logged)
            {
                logged = true;
                Debug.Log($"[Moono] {Name}: the game's data folder is {Path} (the launcher's choice); Steam Cloud saves are off");
            }
            return false;
        }

        static bool CloudSaves(ref bool __result)
        {
            if (string.IsNullOrEmpty(Path)) return true;
            __result = false;
            return false;
        }
    }
}
