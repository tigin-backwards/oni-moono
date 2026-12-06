#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace OniMoono.Host.Install
{
    /// `--install-versioned [ROOT]`: makes a GitHub install (docs/INSTALL-MODES.md, "GitHub
    /// install") from the release this player came in, run outside the game (by hand or by a
    /// script; in the game the first Update does the same: PlainPlayer). It fetches the release's
    /// moono-release.json and manifest from its tag over HTTPS, copies this player into
    /// ROOT/player/VERSION with every file checked against that manifest, writes state/origin
    /// (`github`) and the entry point, and prints the launch-option line and, last,
    /// `entry: PATH` for setup. ROOT defaults to oni-moono/github in the local application data
    /// folder. Nothing of a Workshop install (oni-moono/versioned) is touched.
    internal static class InstallCommand
    {
        public const string Option = "--install-versioned";

        /// The default root: %LOCALAPPDATA%\oni-moono\github, ~/.local/share/oni-moono/github,
        /// or ~/Library/Application Support/oni-moono/github.
        public static string DefaultRoot() => TestHookSeam.GitHubRoot?.Invoke() ??
            Path.Combine(OperatingSystem.IsMacOS()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "oni-moono", VersionedStart.GitHubOrigin);

        public static int Run(string? root, Action<string> say, Action<string> error) =>
            Run(root ?? DefaultRoot(), UpdateCheck.Version(UpdateCheck.CurrentTag() ?? ""), AppContext.BaseDirectory, VersionedInstall.ThisPlatform, null, say, error);

        /// `version`: this player's release (null for a build that is none); `playerDir`: its
        /// folder, player/ of the release's oni-moono folder.
        internal static int Run(string root, string? version, string playerDir, string platform, GitHubEndpoints? endpoints, Action<string> say, Action<string> error)
        {
            if (version == null)
            {
                error("this player is no release build (no release tag), so it can't be installed for updates from GitHub; download a release");
                return 2;
            }
            var log = new List<string>();
            var install = new VersionedInstall(root, platform, log.Add);
            var target = Path.Combine(install.PlayerDir, version);
            try
            {
                if (!Directory.Exists(target))
                {
                    using var source = new GitHubSource(install, platform, log.Add, endpoints);
                    var problem = CopyRunning(install, source, version, playerDir, platform, CancellationToken.None);
                    if (problem != null)
                    {
                        error($"Moono {version} was not installed: {problem}. Extract the release's archive again and run this from its folder.");
                        return 1;
                    }
                }
                install.WriteState("origin", VersionedStart.GitHubOrigin);
                Entry.Install(install, target, log);
                install.WriteState("current", version);
            }
            catch (UpdateException e)
            {
                error(e.Kind == UpdateFailure.Unreachable || e.Kind == UpdateFailure.Busy
                    ? $"GitHub couldn't be reached to check Moono {version}: {e.Message}"
                    : $"Moono {version} was not installed: {e.Message}");
                return 1;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error($"Moono {version} was not installed in {root}: {e.Message}");
                return 1;
            }
            var entry = Entry.PathIn(install.Root);
            say($"Moono {version} is installed in {install.Root}, and updates from GitHub releases when you press Update on the main menu.");
            say($"Launch options: \"{entry}\" -- %command%");
            say($"entry: {entry}");
            return 0;
        }

        /// Copies the player in `playerDir` (player/ of a release's oni-moono folder) into
        /// `install` as `version`, every file checked against that release's manifest, which is
        /// fetched from its tag with its moono-release.json (nothing else is downloaded). Null
        /// when done, else what was wrong.
        internal static string? CopyRunning(VersionedInstall install, GitHubSource source, string version, string playerDir, string platform, CancellationToken token)
        {
            var release = source.Release(version, token);
            var manifest = source.Manifest(release, token);
            var releaseFolder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(playerDir)))!;
            return PlayerFiles.Copy(releaseFolder, manifest, release.Manifest, GitHubSource.MarkerFor(release, platform), GitHubSource.ModInfoFor(release),
                install.PlayerDir, version, VersionedInstall.EntryFileInPlayer, Environment.ProcessId, OperatingSystem.IsWindows() ? null : MarkExecutable);
        }

        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        static void MarkExecutable(string path) =>
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }
}
