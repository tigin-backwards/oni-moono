#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OniMoono.Host.Install
{
    /// A start of a versioned install (VersionedInstall; the entry point sets
    /// ONI_MOONO_INSTALL_ROOT), before anything of the game loads: install the source folder's
    /// version for the game's build when it is new, put the entry point in place, then play the
    /// installed version chosen for the build. When that is not the running one (a bootstrap copy started from the source folder, or another game build),
    /// state/current names it and the exit code asks the entry point to start it.
    internal static class VersionedStart
    {
        /// Kept open while this version plays, so pruning leaves it alone.
        static FileStream? held;

        /// Set by a start that plays an installed version: Started's work, done once.
        static Action<Action<string>>? dropPrevious;

        /// The version playing has started: the launcher or the game's main menu shows. The
        /// previous version, kept until then, is deleted (VersionedInstall.DropPrevious) off the
        /// calling thread.
        public static void Started(Action<string> log)
        {
            if (dropPrevious == null || System.Threading.Interlocked.Exchange(ref dropPrevious, null) is not { } drop) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                try { drop(log); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"install: the previous version was not removed: {e.Message}"); }
            });
        }

        static void DropWhenStarted(VersionedInstall install, string current, long build) =>
            dropPrevious = log => new VersionedInstall(install.Root, install.Platform, log).DropPrevious(current, build, NoDlc);

        /// The Workshop item this install updates from (state/source) once Run chose to play an
        /// installed version the item still updates; null otherwise (no versioned start, or an
        /// item with no version for this game). The update check skips such installs.
        public static string? UpdatesFrom { get; internal set; }

        /// state/origin's value for a GitHub install (docs/INSTALL-MODES.md, "GitHub install"),
        /// which `--install-versioned` writes: its versions come from GitHub releases alone, on
        /// the player's request (UpdaterService), never from Steam's copy of the Workshop item.
        public const string GitHubOrigin = "github";

        /// The GitHub install this process plays (its install, the game's build, the version
        /// playing); null for any other start. The sandboxed game has it from the hand-over.
        public sealed record GitHubInstall(VersionedInstall Install, long Build, string Running);
        public static GitHubInstall? GitHub { get; internal set; }
        /// The version a GitHub install plays: set by its start, and in the sandboxed game from
        /// the hand-over; null for any other install. What shows the game's Update button.
        public static string? GitHubVersion { get; internal set; }

        /// A release's player started from its own folder (Install.PlainPlayer): its folder, its
        /// version and the game's build; null for any other start. Its Update makes or uses the
        /// GitHub install.
        public sealed record PlainStart(string Dir, string Version, long Build);
        public static PlainStart? Plain { get; internal set; }

        /// The DLC subscribed is unknown before the game starts: versions are chosen as for a
        /// game with none, which only matters to one whose mod_info.yaml names DLC (Moono's don't).
        static readonly IReadOnlySet<string> NoDlc = new HashSet<string>();

        /// Null to go on playing this version, else the process's exit code. `useVersion`:
        /// `--use-version VERSION|latest`, pinning a version by hand (rollback) or clearing it.
        public static int? Run(string root, string gameDir, string? useVersion, List<string> log, string? runHome = null) =>
            Run(new VersionedInstall(root, VersionedInstall.ThisPlatform, log.Add), gameDir, useVersion, log, AppContext.BaseDirectory, Tell,
                () => SteamItem.Find(new Launch.SteamLibrary(), gameDir), GameWrites(runHome), () => DataFolderGate.Custom(runHome));

        /// The folders the game writes, and Moono's sandbox shares for writing: the game's settings
        /// folder and the launcher's Game data folder (their mods folders, where the original game
        /// keeps its copy of the Workshop item, are in them); on Windows also LocalLow's folder and the sandbox policy's read-write folders, on
        /// Linux the sandbox's cache and temporary folders and the policy's read-write ones. A
        /// mod could put a Moono there for a later start to install, outside the sandbox.
        static List<string> GameWrites(string? runHome)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            bool windows = OperatingSystem.IsWindows();
            var folders = new List<string>
            {
                Launch.PlayerLanguage.SettingsFolder(runHome, windows, Environment.GetEnvironmentVariable, home,
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), OperatingSystem.IsMacOS()),
            };
            // The launcher's Game data folder, when it isn't the default (Launch.DataFolder).
            if (DataFolderGate.Custom(runHome) is { } data) folders.Add(data);
            if (windows)
            {
                folders.Add(Path.Combine(runHome != null ? Path.Combine(runHome, "AppData", "LocalLow") : WindowsFolders.LocalAppDataLow(), "Klei", "Oxygen Not Included"));
                var localAppData = runHome != null ? Path.Combine(runHome, "AppData", "Local") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var policy = Sandbox.SandboxPolicy.Read(Sandbox.SandboxPolicy.PathIn(localAppData), out _);
                folders.AddRange(policy.Folders.Where(f => f.Write).Select(f => f.Path));
            }
            else if (OperatingSystem.IsLinux())
            {
                // Linux's sandbox also writes its own cache and temporary folders (SandboxLinux).
                var localData = runHome != null ? Path.Combine(Path.GetFullPath(runHome), "local", "share") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                folders.Add(Path.Combine(localData, "oni-moono", "sandbox-game"));
                var policy = Sandbox.SandboxPolicy.Read(Sandbox.SandboxPolicy.PathIn(localData), out _);
                folders.AddRange(policy.Folders.Where(f => f.Write && Sandbox.SandboxPolicy.IsUnixFullPath(f.Path)).Select(f => f.Path));
            }
            else if (OperatingSystem.IsMacOS())
            {
                var support = Path.Combine(runHome != null ? Path.GetFullPath(runHome) : home, "Library", "Application Support");
                var policy = Sandbox.SandboxPolicy.Read(Sandbox.SandboxPolicy.PathIn(support), out _);
                folders.AddRange(policy.Folders.Where(f => f.Write && Sandbox.SandboxPolicy.IsUnixFullPath(f.Path)).Select(f => f.Path));
            }
            return folders;
        }

        /// Whether `dir` is in one of `folders` (or is one).
        public static bool InAny(string dir, IReadOnlyList<string> folders) =>
            folders.Any(f => Sandbox.GrantedPaths.Within(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))));

        static void Tell(string message, bool error) => Launch.StandaloneLaunch.Tell(message, error, test: false);

        /// `tell`: a message to the player (a dialog; error or not). `playerDir`: the running player's folder.
        /// `steamItems`: Steam's copies of the Workshop item (SteamItem.Find); none when null.
        /// `gameWrites`: the folders the game writes (GameWrites), never a source. `dataFolder`: the
        /// launcher's game data folder when it isn't the default (DataFolderGate.Custom); none when null.
        public static int? Run(VersionedInstall install, string gameDir, string? useVersion, List<string> log, string playerDir, Action<string, bool> tell,
            Func<IReadOnlyList<SteamItem.Copy>>? steamItems = null, IReadOnlyList<string>? gameWrites = null, Func<string?>? dataFolder = null)
        {
            UpdatesFrom = null;
            GitHub = null;
            GitHubVersion = null;
            var here = Path.GetFullPath(playerDir).TrimEnd(Path.DirectorySeparatorChar);
            string running = Path.GetFileName(here);
            bool inRoot = string.Equals(Path.GetDirectoryName(here), install.PlayerDir, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            bool bootstrap = running.StartsWith(VersionedInstall.BootstrapPrefix, StringComparison.Ordinal);
            if (!inRoot)
            {
                log.Add($"install: {VersionedInstall.RootVariable} is {install.Root}, but this player runs from {here}; not a versioned start");
                return null;
            }

            var managed = OniMoono.Engine.Platform.GameLayout.Find(gameDir)?.DataDir is { } data ? Path.Combine(data, "Managed") : null;
            uint? build = managed != null ? GameBuild.Read(managed) : null;
            if (build == null)
            {
                log.Add($"install: the game's build at {gameDir} can't be read; playing {running}");
                return bootstrap ? Fail(log, tell, "the game's build can't be read") : null;
            }
            if (useVersion != null)
            {
                if (install.TryWriteState("pin", useVersion == "latest" ? null : useVersion))
                    log.Add(useVersion == "latest" ? "install: --use-version latest: no version pinned" : $"install: --use-version: {useVersion} pinned");
            }
            var custom = dataFolder?.Invoke();
            if (install.ReadState("origin") == GitHubOrigin) return RunGitHub(install, build.Value, running, bootstrap, log, tell, custom);

            // The folders to update from: the one this start was given (a first start from the
            // item) or the recorded one, and Steam's copies of the item. The recorded one can
            // be the game's copy of the item in its mods folder (the loader mod runs from
            // there), which only the original game refreshes: Steam's copy is recorded in its
            // place, so an install that began there heals at its next start.
            var given = Environment.GetEnvironmentVariable(VersionedInstall.SourceVariable);
            var recorded = install.ReadState("source");
            // Never from a folder the game writes (the original game's copy of the item in its mods
            // folder, which the loader mod records): a mod, in the sandbox or not, could have put
            // its own Moono there. Steam's copy, or the folder a release's setup gives, instead.
            if (gameWrites != null)
            {
                if (!string.IsNullOrEmpty(given) && InAny(given, gameWrites))
                {
                    log.Add($"install: {given} is in a folder the game writes; Moono is not installed from there");
                    given = null;
                }
                if (!string.IsNullOrEmpty(recorded) && InAny(recorded, gameWrites))
                {
                    log.Add($"install: the recorded source {recorded} is in a folder the game writes; Moono is not installed from there");
                    recorded = null;
                }
            }
            var sources = new List<(string Dir, bool Steam, VersionedInstall.SourceVersion? Version)>();
            void Add(string dir, bool steam)
            {
                dir = Path.GetFullPath(dir);
                if (!sources.Any(s => SamePath(s.Dir, dir))) sources.Add((dir, steam, install.VersionIn(dir, build.Value, NoDlc)));
            }
            // A copy Steam is still to update is left alone, unless this start was given it.
            var pending = new List<string>();
            IReadOnlyList<SteamItem.Copy> copies = [];
            try { copies = steamItems?.Invoke() ?? []; }
            catch (Exception e) { log.Add($"install: Steam's copy of the Workshop item wasn't looked for: {e.GetType().Name}: {e.Message}"); }
            foreach (var copy in copies)
            {
                if (copy.Pending == null || (!string.IsNullOrEmpty(given) && SamePath(copy.Dir, given))) Add(copy.Dir, steam: true);
                else
                {
                    pending.Add(copy.Dir);
                    log.Add($"install: Steam's copy of the Workshop item at {copy.Dir} isn't read this start: {copy.Pending}");
                }
            }
            var other = !string.IsNullOrEmpty(given) ? given : recorded;
            if (!string.IsNullOrEmpty(other) && !pending.Any(p => SamePath(p, other))) Add(other, steam: false);
            // The version that would play first (as Choose orders them); of equals Steam's copy.
            var ordered = sources.Where(s => s.Version != null)
                .OrderByDescending(s => s.Version!.MinimumSupportedBuild)
                .ThenByDescending(s => s.Version!.Name, Comparer<string>.Create(VersionedInstall.CompareVersions))
                .Concat(sources.Where(s => s.Version == null)).ToList();
            string? steamCopy = ordered.FirstOrDefault(s => s.Steam).Dir;
            var record = steamCopy ?? (string.IsNullOrEmpty(given) ? null : Path.GetFullPath(given));
            if (record != null && (recorded == null || !SamePath(recorded, record)))
            {
                install.TryWriteState("source", record);
                if (steamCopy != null) log.Add($"install: updates come from Steam's copy of the Workshop item, {steamCopy}{(string.IsNullOrEmpty(recorded) ? "" : $" (was {recorded})")}");
            }

            string? refused = null, refusal = null;
            int? needsBuild = null;
            bool looked = false;
            foreach (var (source, _, holds) in ordered)
            {
                // A version older than the one installed for this game would never play: not installed.
                if (holds != null && !install.WouldPlay(holds, build.Value, NoDlc))
                {
                    log.Add($"install: {source} holds version {holds.Name}, older than the installed one; not installed");
                    looked = true;
                    continue;
                }
                var result = install.InstallFrom(source, build.Value, NoDlc, out var version);
                if (result == VersionedInstall.SourceResult.NoSource) log.Add($"install: the source folder {source} is gone; no updates from it");
                if (result == VersionedInstall.SourceResult.Refused && refused == null)
                {
                    refusal = install.Refusal;
                    refused = $"Moono did not install {(version != null ? $"version {version}" : "an update")} from the Workshop item: {refusal}.";
                }
                if (install.SourceNeedsBuild is { } needs) needsBuild = Math.Min(needsBuild ?? needs, needs);
                else if (result != VersionedInstall.SourceResult.NoSource) looked = true;
                if (result is VersionedInstall.SourceResult.Installed or VersionedInstall.SourceResult.AlreadyInstalled) break;
            }
            // Told as an item for a newer game only when no folder had anything else to say.
            if (looked) needsBuild = null;

            var chosen = install.Choose(build.Value, NoDlc);
            if (chosen == null)
            {
                log.Add($"install: no installed version is for game build {build}; playing {running}");
                if (!bootstrap) return null;
                // A first start from an item that is for a newer game: where this game's Moono is.
                if (needsBuild != null)
                {
                    tell($"{OlderGame(build.Value, needsBuild.Value)} Install Moono for your game from a GitHub release instead: {ReleasesFor(build.Value)}", true);
                    return 2;
                }
                return Fail(log, tell, refused != null ? $"{refusal}" : $"no version for game build {build}");
            }
            chosen = Gate(install, chosen, build.Value, running, custom, log, tell, out var gated);
            if (chosen == null) return gated;
            // The item no longer has a version for this game (it carries the current game's build alone):
            // the installed version plays on, and the player is told once per game build
            // (state/no-updates) where its updates are. A game update to the item's build clears it.
            if (needsBuild != null)
            {
                if (install.ReadState("no-updates") != build.Value.ToString())
                {
                    install.TryWriteState("no-updates", build.Value.ToString());
                    tell($"{OlderGame(build.Value, needsBuild.Value)} Version {chosen.Name} plays on, without updates from the Workshop. Moono for your game is on GitHub: {ReleasesFor(build.Value)}", false);
                }
            }
            else if (install.ReadState("no-updates") != null) install.TryWriteState("no-updates", null);
            // A refused version is told once (state/refused), as the version installed plays on.
            if (refused != null && install.ReadState("refused") != refused)
            {
                install.TryWriteState("refused", refused);
                tell($"{refused} Version {chosen.Name} plays on; Player.log says why.", true);
            }
            // A version missing files of its saved manifest doesn't start: the player is told
            // which, and how to repair it.
            if (VersionedInstall.MissingFiles(chosen.Dir) is { Count: > 0 } missing)
            {
                log.Add($"install: version {chosen.Name} at {chosen.Dir} is missing {missing.Count} files of its manifest: {string.Join(", ", missing)}");
                tell(MissingMessage(chosen.Name, chosen.Dir, missing), true);
                return 2;
            }
            Entry.Install(install, chosen.Dir, log);
            if (chosen.Name != running) return Switch(install, chosen.Name, build.Value, running, bootstrap, log, tell);
            install.TryWriteState("current", chosen.Name);
            held?.Dispose();
            held = VersionedInstall.Hold(chosen.Dir);
            install.Prune(chosen.Name, build.Value, NoDlc);
            DropWhenStarted(install, chosen.Name, build.Value);
            UpdatesFrom = needsBuild == null ? install.ReadState("source") : null;
            log.Add($"install: game build {build}: playing version {chosen.Name} (installed: {string.Join(", ", install.InstalledVersions().Select(v => v.Name))})");
            return null;
        }

        /// A GitHub install's start: no source folder is read (no Steam copy, no state/source);
        /// it plays the installed version for the build (Choose), and a pin that no longer suits
        /// the game (after a game update: a version for another game build is the one the game's
        /// rule picks) is cleared, with one message.
        static int? RunGitHub(VersionedInstall install, uint build, string running, bool bootstrap, List<string> log, Action<string, bool> tell, string? custom)
        {
            if (install.ReadState("pin") is { Length: > 0 } pin && install.InstalledVersions().FirstOrDefault(v => v.Name == pin) is { } pinned
                && install.Latest(build, NoDlc) is { } latest && (pinned.Info.MinimumSupportedBuild > build || pinned.Info.MinimumSupportedBuild < latest.Info.MinimumSupportedBuild))
            {
                install.TryWriteState("pin", null);
                log.Add($"install: the pinned version {pin} is for game build {pinned.Info.MinimumSupportedBuild}, not this game's {build}; unpinned");
                tell($"Moono {pin}, the version you chose, is not for this game update (build {build}). Moono {latest.Name} plays instead.", false);
            }
            var chosen = install.Choose(build, NoDlc);
            if (chosen == null)
            {
                log.Add($"install: no installed version is for game build {build}; playing {running}");
                return bootstrap ? Fail(log, tell, $"no version for game build {build}") : null;
            }
            chosen = Gate(install, chosen, build, running, custom, log, tell, out var gated);
            if (chosen == null) return gated;
            if (VersionedInstall.MissingFiles(chosen.Dir) is { Count: > 0 } missing)
            {
                log.Add($"install: version {chosen.Name} at {chosen.Dir} is missing {missing.Count} files of its manifest: {string.Join(", ", missing)}");
                tell(MissingMessage(chosen.Name, chosen.Dir, missing), true);
                return 2;
            }
            Entry.Install(install, chosen.Dir, log);
            if (chosen.Name != running) return Switch(install, chosen.Name, build, running, bootstrap, log, tell);
            install.TryWriteState("current", chosen.Name);
            held?.Dispose();
            held = VersionedInstall.Hold(chosen.Dir);
            install.Prune(chosen.Name, build, NoDlc);
            DropWhenStarted(install, chosen.Name, build);
            GitHub = new GitHubInstall(install, build, chosen.Name);
            GitHubVersion = chosen.Name;
            log.Add($"install: GitHub install, game build {build}: playing version {chosen.Name} (installed: {string.Join(", ", install.InstalledVersions().Select(v => v.Name))})");
            return null;
        }

        /// The state file naming the version a custom game data folder last kept from playing, so
        /// the player is told once.
        const string DataFolderState = "data-folder";

        /// While the launcher's game data folder isn't the default (`custom`), a version older than
        /// the setting doesn't play (DataFolderGate): it would use the default folder. The newest
        /// installed one newer than it plays instead, a pin kept (Default brings
        /// the pinned version back), and the player is told once per version. With none for the
        /// game's build, nothing starts: null, and `exit` is the exit code.
        static VersionedInstall.Installed? Gate(VersionedInstall install, VersionedInstall.Installed chosen, uint build, string running, string? custom,
            List<string> log, Action<string, bool> tell, out int? exit)
        {
            exit = null;
            if (custom == null || DataFolderGate.Supports(chosen.Name, running))
            {
                if (install.ReadState(DataFolderState) != null) install.TryWriteState(DataFolderState, null);
                return chosen;
            }
            bool pinned = install.ReadState("pin") == chosen.Name;
            var instead = DataFolderGate.Newest(install, build, NoDlc, running);
            if (instead == null)
            {
                log.Add($"install: version {chosen.Name}{(pinned ? " (pinned)" : "")} predates the game data folder setting and would not use {custom}; no installed version for game build {build} has it, so the game doesn't start");
                tell(Launch.StartText.Text(Launch.StartText.DataFolderNoVersion, chosen.Name, custom), true);
                exit = 2;
                return null;
            }
            log.Add($"install: version {chosen.Name}{(pinned ? " (pinned)" : "")} predates the game data folder setting and would not use {custom}; playing {instead.Name}");
            if (install.ReadState(DataFolderState) != chosen.Name)
            {
                install.TryWriteState(DataFolderState, chosen.Name);
                tell(Launch.StartText.Text(Launch.StartText.DataFolderOldVersion, chosen.Name, custom, instead.Name), false);
            }
            return instead;
        }

        static bool SamePath(string a, string b) =>
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        /// What the player is told when an installed version is missing files: up to five of them.
        public static string MissingMessage(string version, string versionDir, IReadOnlyList<string> missing)
        {
            // Only program files gone after a whole install: an antivirus quarantine, likely.
            var lines = new List<string>
            {
                missing.All(PlayerFiles.IsProgram)
                    ? $"Moono's installed version {version} is missing {missing.Count} files, likely removed by your antivirus:"
                    : $"Moono's installed version {version} is missing {missing.Count} files:",
            };
            lines.AddRange(missing.Take(5));
            if (missing.Count > 5) lines.Add($"…and {missing.Count - 5} more (Player.log lists them all).");
            lines.Add("");
            lines.Add($"To repair, delete {Path.GetFullPath(versionDir)} and start the game again.");
            return string.Join("\n", lines);
        }

        /// What a player whose game is older than every version in the Workshop item is told first.
        static string OlderGame(uint build, int needsBuild) =>
            $"Moono's Workshop item is for {Update(needsBuild)} of Oxygen Not Included and later. Your game is {Update((int)build)}.";

        /// Where Moono for a game build is: U59's last release (the frozen u59 line's), else the
        /// releases.
        static string ReleasesFor(uint build) => build is >= 744825 and < 762230 ? VersionedInstall.ReleasesUrl + "/tag/v2026.11.19.03" : VersionedInstall.ReleasesUrl;

        /// A game build as players know it: its update's name and the number (GameBuild: U59 is
        /// 744825, U60 starts at 762230; a later update needs its line here).
        static string Update(int build) => build switch
        {
            >= 762230 => $"the U60 update (build {build})",
            >= 744825 => $"the U59 update (build {build})",
            _ => $"build {build}",
        };

        /// The exit code that has the entry point start `version`, recorded for it in the state. When
        /// that can't be written the running version plays (null), and a later start switches.
        static int? Switch(VersionedInstall install, string version, uint build, string running, bool bootstrap, List<string> log, Action<string, bool> tell)
        {
            if (install.TryWriteState("current", version) && install.TryWriteState("switch", version))
            {
                log.Add($"install: game build {build}: switching to version {version}");
                return VersionedInstall.SwitchExitCode;
            }
            if (bootstrap) return Fail(log, tell, $"its state can't be saved in {install.StateDir}");
            log.Add($"install: the switch to version {version} waits for a start that can record it; playing {running}");
            return null;
        }

        static int Fail(List<string> log, Action<string, bool> tell, string why)
        {
            log.Add($"install: nothing installed: {why}");
            tell($"Moono could not be installed: {why}.", true);
            return 2;
        }
    }
}
