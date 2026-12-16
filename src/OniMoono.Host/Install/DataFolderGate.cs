#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace OniMoono.Host.Install
{
    /// While the launcher's game data folder is not the default (Launch.DataFolder, #210), no
    /// version without the game-data-folder capability (Capabilities) starts: it would use the
    /// default folder, and its sandbox would grant that one (docs/INSTALL-MODES.md,
    /// "Capabilities"). VersionedStart picks a version that has it, the updater refuses to switch
    /// to one that doesn't, and the versions dialogs gray it. Back to Default, nothing is refused.
    internal static class DataFolderGate
    {
        /// The game data folder the launcher recorded, when it isn't the game's default; null with
        /// the default. `runHome`: a test run's.
        public static string? Custom(string? runHome)
        {
            var defaultFolder = Launch.PlayerLanguage.SettingsFolder(runHome, OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), OperatingSystem.IsMacOS());
            var data = Launch.DataFolder.Resolve(defaultFolder, Launch.DataFolder.MoonoFolder(Launch.DataFolder.LocalData(runHome)));
            return data.IsDefault ? null : data.Folder;
        }

        static string? runHome;

        /// This process's run home (LaunchStep sets it before any version is chosen).
        public static void Use(string? home) => runHome = home;

        /// This process's game data folder when it isn't the default, read each time: setting it
        /// back to Default lifts the block at once.
        public static string? Active() => Custom(runHome);

        /// Whether an installed version can play while a custom folder is set: it declares the
        /// capability, or it is the running one (this code).
        public static bool Supports(VersionedInstall.Installed version, string running) =>
            version.Name == running || Capabilities.Has(version.Dir, Capabilities.GameDataFolder);

        /// The newest installed version for the game's build that supports it (Latest's order,
        /// among those); null when none does.
        public static VersionedInstall.Installed? Newest(VersionedInstall install, long gameBuild, IReadOnlySet<string> subscribedDlc, string running) =>
            install.InstalledVersions()
                .Where(v => v.Info.DlcAllowed(subscribedDlc) && v.Info.ApiVersion is 2 or 0 && v.Info.MinimumSupportedBuild <= gameBuild && Supports(v, running))
                .OrderByDescending(v => v.Info.MinimumSupportedBuild)
                .FirstOrDefault();
    }
}
