#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace OniMoono.Host.Launcher
{
    /// A folder the System page opens: its name, its path, and the path as the page shows it.
    internal sealed record LauncherFolder(string Id, string Name, string Path, string Shown);

    internal sealed partial class LauncherModel
    {
        IReadOnlyList<LauncherFolder>? folders;
        /// (Read again after the data folder moved: Retarget.)

        /// The System page's folders that exist, found once: the saves, the mods, the logs and
        /// crash reports, Moono's settings, the game's files, Moono's installed versions.
        public IReadOnlyList<LauncherFolder> Folders => folders ??= FindFolders();

        IReadOnlyList<LauncherFolder> FindFolders()
        {
            // Shown as Player.log writes paths: the home folder as %USERPROFILE% or ~ (and a
            // Steam ID hidden) while "Hide personal paths in the log" is on, else in full.
            var scrubber = Effective.HideLogPaths ? Engine.LogScrubber.ForThisMachine() : null;
            var list = new List<LauncherFolder>();
            void Add(string id, string name, string? path)
            {
                if (path == null || !Directory.Exists(path)) return;
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                list.Add(new LauncherFolder(id, name, path, scrubber?.Scrub(path) ?? path));
            }
            Add("saves", LauncherText.T("FOLDER_SAVES"), SaveFiles.NewColonyFolder(C.GameSettings));
            Add("mods", LauncherText.T("MODS"), Path.Combine(C.GameSettings, "mods"));
            Add("logs", LauncherText.T("FOLDER_LOGS"), C.LogFolder);
            Add("settings", LauncherText.T("FOLDER_SETTINGS"), Path.GetDirectoryName(C.SettingsPath));
            Add("game", LauncherText.T("FOLDER_GAME"), C.GameDir);
            Add("moono", "Moono", MoonoFolder());
            return list;
        }

        /// The oni-moono folder holding Moono's installed versions (docs/INSTALL-MODES.md): the
        /// running install's (ONI_MOONO_INSTALL_ROOT's parent: versioned/ and github/ are in it),
        /// else where the updater makes the GitHub install (%LOCALAPPDATA%\oni-moono,
        /// ~/.local/share/oni-moono, ~/Library/Application Support/oni-moono).
        static string? MoonoFolder()
        {
            var root = Environment.GetEnvironmentVariable(Install.VersionedInstall.RootVariable) is { Length: > 0 } r ? r : Install.InstallCommand.DefaultRoot();
            return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));
        }
    }
}
