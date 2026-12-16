#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace OniMoono.Host.Install
{
    /// The GitHub install's updater, as requests (docs/INSTALL-MODES.md, "GitHub install"): the
    /// game's dialogs send `update`, `use-version` (a version name or `latest`), `update-cancel`
    /// and `update-status`. Outside the sandbox the game process serves them itself; in the
    /// sandbox the launcher does (its pipe or socket), and the game never writes the install.
    /// Every request is checked here, not in the game: a version is a strict release name, installed
    /// or a release whose moono-release.json this fetched from its own tag, and for this game
    /// build. One job runs at a time, on a thread of its own; the status says how far it is.
    /// A finished job leaves SwitchTo: the version the next start plays (the pin written or
    /// cleared), which a restart then starts (RestartInto).
    internal sealed class UpdaterService
    {
        readonly VersionedInstall install;
        readonly long build;
        readonly string running, platform;
        readonly Action<string> log;
        readonly Func<GitHubSource> source;
        /// The launcher's game data folder when it isn't the default (DataFolderGate.Active).
        readonly Func<string?> dataFolder;
        readonly object gate = new();
        CancellationTokenSource? cancel;
        GitHubSource? current;
        string phase = "idle", target = "", message = "";
        UpdateFailure? failure;

        /// The version the next start plays, once a job finished; null before.
        public string? SwitchTo { get; private set; }

        /// A release's player (PlainPlayer): its folder, which each job first copies the running
        /// version from into the GitHub install (when it isn't there yet) and records there;
        /// null when this runs from the GitHub install itself.
        public string? PlainDir { get; }

        /// `dataFolder`: the launcher's game data folder when it isn't the default; this process's
        /// (DataFolderGate.Active) when null.
        public UpdaterService(VersionedInstall install, long build, string running, Action<string> log, GitHubEndpoints? endpoints = null,
            Func<HttpMessageHandler>? handler = null, string? platform = null, string? plainDir = null, Func<string?>? dataFolder = null)
        {
            PlainDir = plainDir;
            this.dataFolder = dataFolder ?? DataFolderGate.Active;
            this.install = install;
            this.build = build;
            this.running = running;
            this.log = log;
            this.platform = platform ?? VersionedInstall.ThisPlatform;
            source = () => new GitHubSource(install, this.platform, log, endpoints, handler?.Invoke());
        }

        /// This process's updater: the GitHub install VersionedStart is playing; null for any other
        /// start (a Workshop install, launch options).
        public static UpdaterService? ForThisProcess(Action<string> log) =>
            VersionedStart.GitHub is { } g ? (Shared ??= new UpdaterService(g.Install, g.Build, g.Running, log))
            : VersionedStart.Plain is { } p ? (Shared ??= new UpdaterService(new VersionedInstall(InstallCommand.DefaultRoot(), VersionedInstall.ThisPlatform, log), p.Build, p.Version, log,
                plainDir: p.Dir))
            : null;

        static UpdaterService? Shared;

        public JsonObject Handle(JsonObject request)
        {
            var op = (string?)request["op"];
            switch (op)
            {
                case "update":
                    return Start("update", null);
                case "use-version":
                    var version = request["version"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
                    return Start("use-version", version);
                case "update-cancel":
                    lock (gate) cancel?.Cancel();
                    return Status();
                case "update-status":
                    return Status();
                default:
                    return new JsonObject { ["ok"] = false, ["error"] = "bad-request", ["message"] = "unknown op" };
            }
        }

        /// The job's state, and the install's versions and pin, for the game's dialogs:
        /// `dataFolder`, the launcher's game data folder when it isn't the default, and
        /// `gameDataFolder`, whether each version known here can use it (Capabilities).
        public JsonObject Status()
        {
            lock (gate)
            {
                var (step, done, total) = current?.StepProgress ?? ("", 0, 0);
                var installed = new JsonArray();
                var capable = new JsonObject();
                foreach (var release in GitHubSource.CachedReleases(install, platform)) capable[release.Version] = release.Has(Capabilities.GameDataFolder);
                foreach (var v in install.InstalledVersions())
                {
                    installed.Add(new JsonObject { ["name"] = v.Name, ["minimumSupportedBuild"] = v.Info.MinimumSupportedBuild });
                    capable[v.Name] = DataFolderGate.Supports(v, running);
                }
                capable[running] = true;
                var known = new JsonObject();
                foreach (var release in GitHubSource.CachedReleases(install, platform)) known[release.Version] = release.MinimumSupportedBuild;
                return new JsonObject
                {
                    ["ok"] = true,
                    ["phase"] = phase,
                    ["version"] = target,
                    ["step"] = step,
                    ["done"] = done,
                    ["total"] = total,
                    ["failure"] = failure?.ToString() ?? "",
                    ["message"] = message,
                    ["switchTo"] = SwitchTo ?? "",
                    ["running"] = running,
                    ["build"] = build,
                    ["pin"] = install.ReadState("pin") ?? "",
                    ["latestInstalled"] = install.Latest(build, NoDlc)?.Name ?? "",
                    ["installed"] = installed,
                    ["releases"] = known,
                    ["dataFolder"] = dataFolder() ?? "",
                    ["gameDataFolder"] = capable,
                };
            }
        }

        static readonly IReadOnlySet<string> NoDlc = new HashSet<string>();

        JsonObject Start(string op, string? version)
        {
            lock (gate)
            {
                if (phase == "running") return Refuse("busy", "an update is running");
                // Checked before anything runs: a name that is no release's (`latest` aside).
                if (op == "use-version" && version != "latest" && !GitHubSource.IsReleaseVersion(version))
                    return Refuse("bad-version", "not a release's version name");
                phase = "running";
                target = version ?? "";
                failure = null;
                message = "";
                SwitchTo = null;
                cancel = new CancellationTokenSource();
                current = source();
                var token = cancel.Token;
                var s = current;
                var thread = new Thread(() => Run(op, version, s, token)) { IsBackground = true, Name = "Moono updater" };
                thread.Start();
            }
            return Status();
        }

        JsonObject Refuse(string error, string why)
        {
            var status = Status();
            status["ok"] = false;
            status["failure"] = nameof(UpdateFailure.Refused);
            status["error"] = error;
            status["message"] = why;
            return status;
        }

        void Run(string op, string? version, GitHubSource s, CancellationToken token)
        {
            string? switchTo = null;
            try
            {
                if (PlainDir != null) Adopt(s, token);
                switchTo = op == "update" ? Update(s, token) : UseVersion(s, version!, token);
                lock (gate)
                {
                    phase = "done";
                    SwitchTo = switchTo;
                    target = switchTo;
                }
                log($"github: {op}{(version != null ? " " + version : "")}: done; the next start plays {switchTo}");
            }
            catch (Exception e)
            {
                var kind = e is UpdateException u ? u.Kind : e is OperationCanceledException ? UpdateFailure.Canceled : UpdateFailure.Other;
                lock (gate)
                {
                    phase = "failed";
                    failure = kind;
                    message = e.Message;
                }
                log($"github: {op}{(version != null ? " " + version : "")}: failed ({kind}): {e.GetType().Name}: {e.Message}");
            }
            finally
            {
                lock (gate) current = null;
                s.Dispose();
            }
        }

        /// A release's player's first press: the GitHub install made from its folder, as
        /// `--install-versioned` makes it (the running version copied, every file checked against
        /// its release's manifest; nothing of it downloaded), or the one there used; the folder
        /// recorded, so its starts forward there (PlainPlayer.Forward).
        void Adopt(GitHubSource s, CancellationToken token)
        {
            if (!install.InstalledVersions().Any(v => v.Name == running))
            {
                lock (gate) target = running;
                s.Begin("copying", 0);
                if (InstallCommand.CopyRunning(install, s, running, PlainDir!, platform, token) is { } problem)
                    throw new UpdateException(UpdateFailure.Damaged, $"this player's folder doesn't match Moono {running}'s release: {problem}");
                log($"github: Moono {running} copied from {PlainDir} into the GitHub install at {install.Root}");
            }
            install.WriteState("origin", VersionedStart.GitHubOrigin);
            var lines = new List<string>();
            Entry.Install(install, Path.Combine(install.PlayerDir, running), lines);
            foreach (var line in lines) log(line);
            if (install.ReadState("current") == null) install.WriteState("current", running);
            PlainPlayer.AddFolder(install, PlainDir!);
            log($"github: {PlainDir} forwards to the GitHub install from its next start");
            PlainPlayer.PointMenuEntry(PlainDir!, Entry.PathIn(install.Root), log);
            s.Begin("checking", 0);
        }

        /// Latest, resolved here: installed when it isn't, the pin cleared.
        string Update(GitHubSource s, CancellationToken token)
        {
            var latest = s.ResolveLatest(token);
            lock (gate) target = latest;
            var installed = install.InstalledVersions().FirstOrDefault(v => v.Name == latest);
            if (VersionedInstall.CompareVersions(latest, running) <= 0)
                throw new UpdateException(UpdateFailure.Refused, $"{latest}, the latest release, is not newer than {running}");
            var release = s.Release(latest, token);
            if (release.MinimumSupportedBuild > build)
                throw new UpdateException(UpdateFailure.Refused, $"{latest} is for game build {release.MinimumSupportedBuild} and later; this game is {build}");
            CheckDataFolder(latest, installed != null ? DataFolderGate.Supports(installed, running) : release.Has(Capabilities.GameDataFolder));
            if (installed == null) s.Install(release, token);
            install.WriteState("pin", null);
            return latest;
        }

        /// A switch to `version` (downloaded when it isn't installed), or back to the newest for
        /// the build (`latest`): pinned unless it is the newest for the build.
        string UseVersion(GitHubSource s, string version, CancellationToken token)
        {
            if (version == "latest")
            {
                var latest = install.Latest(build, NoDlc) ?? throw new UpdateException(UpdateFailure.Refused, $"no installed version is for game build {build}");
                CheckDataFolder(latest.Name, DataFolderGate.Supports(latest, running));
                install.WriteState("pin", null);
                return latest.Name;
            }
            var installed = install.InstalledVersions().FirstOrDefault(v => v.Name == version);
            long minimum;
            ReleaseFile? release = null;
            if (installed != null) minimum = installed.Info.MinimumSupportedBuild;
            else
            {
                release = s.Release(version, token);
                minimum = release.MinimumSupportedBuild;
            }
            // For this game build, by the game's rule among the versions known here (installed,
            // and the releases this install read): the highest minimumSupportedBuild at or below it.
            var known = install.InstalledVersions().Select(v => (long)v.Info.MinimumSupportedBuild).Concat(GitHubSource.CachedReleases(install, platform).Select(r => r.MinimumSupportedBuild)).Append(minimum);
            long best = known.Where(m => m <= build).DefaultIfEmpty(-1).Max();
            if (minimum > build || minimum != best)
                throw new UpdateException(UpdateFailure.Refused, $"{version} is for game build {minimum}, not this game's ({build})");
            // Checked from moono-release.json before anything is downloaded, and from the folder
            // once installed.
            CheckDataFolder(version, installed != null ? DataFolderGate.Supports(installed, running) : release!.Has(Capabilities.GameDataFolder));
            if (release != null) s.Install(release, token);
            var newest = install.Latest(build, NoDlc)?.Name;
            install.WriteState("pin", version == newest ? null : version);
            return version;
        }

        /// While the launcher's game data folder isn't the default, a version without the
        /// game-data-folder capability is refused (DataFolderGate): it would use the default folder.
        void CheckDataFolder(string version, bool supports)
        {
            if (supports || dataFolder() is not { } custom) return;
            throw new UpdateException(UpdateFailure.DataFolder, $"Moono {version} predates the game data folder setting and would not use {custom}");
        }

        /// Whether the installed `version` can't start now: a custom game data folder was set
        /// after the job switched to it (the launcher's System page, before Play).
        public bool HeldBack(string version)
        {
            if (dataFolder() is not { } custom || install.InstalledVersions().FirstOrDefault(v => v.Name == version) is not { } installed
                || DataFolderGate.Supports(installed, running)) return false;
            log($"github: Moono {version} predates the game data folder setting and would not use {custom}; it doesn't start");
            return true;
        }

        /// The launcher's Play after a finished job (docs/LAUNCHER.md, "Versions"): state/current
        /// names SwitchTo and the install's entry point is what Play starts, so the version
        /// switched to plays from this start on, with no restart. Null when no job finished or
        /// it leaves the running version playing.
        public string? StartAfterLauncher()
        {
            if (SwitchTo is not { } version || (PlainDir == null && version == running) || HeldBack(version)) return null;
            install.WriteState("current", version);
            return Entry.PathIn(install.Root);
        }

        /// The service this process made (ForThisProcess), if any: the launcher's Play asks it.
        public static UpdaterService? Made => Shared;

        /// What a restart after a finished job does: state/current names SwitchTo, and
        /// state/switch asks the entry point to start it (the launcher then exits with
        /// SwitchExitCode). False when no job finished.
        public bool RestartInto()
        {
            if (SwitchTo is not { } version || HeldBack(version)) return false;
            install.WriteState("current", version);
            // A release's player isn't started by the entry point: its restart starts the entry
            // point itself (PlainPlayer.Pending in the sandbox's launcher, a forward outside).
            if (PlainDir == null) install.WriteState("switch", version);
            else PlainPlayer.Pending = Entry.PathIn(install.Root);
            return true;
        }
    }
}
