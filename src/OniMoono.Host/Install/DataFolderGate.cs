#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace OniMoono.Host.Install
{
    /// While the launcher's game data folder is not the default (Launch.DataFolder, #210), no
    /// version older than the setting starts: it would use the default folder, and its sandbox
    /// would grant that one (docs/INSTALL-MODES.md, "Versions older than the game data folder").
    /// VersionedStart picks a newer one, the updater refuses to switch to an older one, and the
    /// versions dialogs gray it. Back to Default, nothing is refused.
    internal static class DataFolderGate
    {
        /// The last release without the game data folder setting (v2026.12.15.02): a version
        /// supports a custom folder when it is newer than this by VersionedInstall.CompareVersions.
        /// That compares the numbers, a missing one counting as 0, so a development build named by
        /// its commit's date alone (scripts/release-version.sh) of 2026.12.15 is older, and is
        /// held back even when built after the setting came; one of a later day is newer. Releases
        /// are named by their tag, so a release's version (an installed folder's name, a tag
        /// without its v) is judged before anything is downloaded.
        public const string LastWithout = "2026.12.15.02";

        /// Whether the version named `version` reads the launcher's game data folder.
        public static bool Supports(string version) => VersionedInstall.CompareVersions(version, LastWithout) > 0;

        /// The game data folder the launcher recorded, when it isn't the game's default; null with
        /// the default. An unreadable record counts as a custom folder (its path is given): an
        /// older version would use the default folder. `runHome`: a test run's.
        public static string? Custom(string? runHome)
        {
            var defaultFolder = Launch.PlayerLanguage.SettingsFolder(runHome, OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), OperatingSystem.IsMacOS());
            var data = Launch.DataFolder.Resolve(defaultFolder, Launch.DataFolder.MoonoFolder(Launch.DataFolder.LocalData(runHome)));
            if (data.Problem != null) return Launch.DataFolder.StatePath(Launch.DataFolder.MoonoFolder(Launch.DataFolder.LocalData(runHome)));
            return data.IsDefault ? null : data.Folder;
        }

        static string? runHome;

        /// This process's run home (LaunchStep sets it before any version is chosen).
        public static void Use(string? home) => runHome = home;

        /// This process's game data folder when it isn't the default, read each time: setting it
        /// back to Default lifts the block at once.
        public static string? Active() => Custom(runHome);

        /// Whether a version can play while a custom folder is set: it is newer than LastWithout,
        /// or it is the running one (this code, whatever its name).
        public static bool Supports(string version, string running) => version == running || Supports(version);

        /// The newest installed version for the game's build that supports it (Latest's order,
        /// among those); null when none does.
        public static VersionedInstall.Installed? Newest(VersionedInstall install, long gameBuild, IReadOnlySet<string> subscribedDlc, string running) =>
            install.InstalledVersions()
                .Where(v => v.Info.DlcAllowed(subscribedDlc) && v.Info.ApiVersion is 2 or 0 && v.Info.MinimumSupportedBuild <= gameBuild && Supports(v.Name, running))
                .OrderByDescending(v => v.Info.MinimumSupportedBuild)
                .FirstOrDefault();
    }
}
