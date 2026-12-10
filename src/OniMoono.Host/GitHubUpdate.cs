#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using OniMoono.Host.Install;

namespace OniMoono.Host
{
    /// The game's side of the GitHub install's updater (docs/INSTALL-MODES.md, "GitHub install"):
    /// what the update and versions dialogs (OniMoono.GameTweaks.GitHubDialogs) send and read.
    /// In the sandbox every request goes to the launcher over its pipe or socket
    /// (Sandbox.BrokerClient), which does the work; at sandbox level Off this process serves them
    /// itself (Install.UpdaterService). Requests carry version names, never URLs. Everything shown
    /// here is for display: the updater checks each request again. Plain .NET with no game types.
    internal static class GitHubUpdate
    {
        /// Whether this is a GitHub install: the dialogs and the Update button show only then.
        public static bool Available => VersionedStart.GitHubVersion != null;

        static UpdaterService? local;

        /// One request, answered by the launcher (sandboxed) or here.
        public static JsonObject Call(JsonObject request, Action<string> log)
        {
            try
            {
                if (Sandbox.SandboxChild.Current != null) return Sandbox.BrokerClient.Call(request);
                local ??= UpdaterService.ForThisProcess(log);
                return local?.Handle(request) ?? new JsonObject { ["ok"] = false, ["error"] = "no-updater", ["message"] = "not a GitHub install" };
            }
            catch (Exception e) when (e is System.IO.IOException or TimeoutException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
            {
                log($"github: the request {(string?)request["op"]} failed: {e.GetType().Name}: {e.Message}");
                return new JsonObject { ["ok"] = false, ["phase"] = "failed", ["failure"] = nameof(UpdateFailure.Other), ["message"] = e.Message };
            }
        }

        /// The dialogs' requests: `update`, `use-version` (with a version), `update-cancel`; the
        /// status after it, as Status gives it.
        public static string[] Send(string op, string? version, Action<string> log)
        {
            var request = new JsonObject { ["op"] = op };
            if (version != null) request["version"] = version;
            log($"github: {op}{(version != null ? " " + version : "")} asked from the game");
            return Row(Call(request, log));
        }

        /// The job's status: [phase (idle, running, done, failed), version, the step's bytes done,
        /// its bytes in all (0: not known), failure (UpdateFailure's name, "" when none), message,
        /// the version a restart plays ("" before a job finished), the step (GitHubSource.StepProgress:
        /// checking, copying, downloading, unpacking, installing; "" when no job runs)].
        public static string[] Status(Action<string> log) => Row(Call(new JsonObject { ["op"] = "update-status" }, log));

        /// A request refused at once (ok false: a bad name, a job running, not a GitHub install)
        /// reads as failed, whatever the last job did.
        static string[] Row(JsonObject s)
        {
            bool refused = s["ok"] is JsonValue ok && ok.TryGetValue<bool>(out var good) && !good;
            return
            [
                refused ? "failed" : Text(s["phase"]) is { Length: > 0 } phase ? phase : "idle",
                Text(s["version"]), Text(s["done"]), Text(s["total"]),
                refused ? Text(s["failure"]) is { Length: > 0 } f ? f : nameof(UpdateFailure.Refused) : Text(s["failure"]),
                Text(s["message"]), refused ? "" : Text(s["switchTo"]), refused ? "" : Text(s["step"]),
            ];
        }

        static string Text(JsonNode? n) => n is JsonValue v ? v.ToString() : "";

        /// What a restart needs before App.Restart once a job finished. Outside the sandbox,
        /// state/current names the version, so the entry point starts it straight away (a
        /// release's player restarts itself, and forwards to the GitHub install: PlainPlayer); in
        /// the sandbox the launcher does it when the game asks to restart.
        public static void BeforeRestart()
        {
            if (Sandbox.SandboxChild.Current != null || local?.SwitchTo is not { } version) return;
            if (VersionedStart.GitHub is { } g) g.Install.WriteState("current", version);
            else if (local.PlainDir != null) local.RestartInto();
        }

        /// The versions dialog's rows, newest first: the installed versions and the releases of the
        /// update check's list that the updater can install (with moono-release.json). Each:
        /// [version, date (yyyy-MM-dd, "" when unknown), labels (playing, installed, pinned, latest;
        /// comma-separated), the game update it is for ("" when unknown), download size in MB ("" when
        /// installed), "1" when it can be chosen for this game, its notes (TMP rich text)].
        public static string[][] Versions(IReadOnlyList<MoonoRelease>? releases, Action<string> log)
        {
            var status = Call(new JsonObject { ["op"] = "update-status" }, log);
            var running = Text(status["running"]) is { Length: > 0 } r ? r : VersionedStart.GitHubVersion ?? "";
            var pin = Text(status["pin"]);
            long build = long.TryParse(Text(status["build"]), out var b) ? b : 0;
            var minimum = new Dictionary<string, long>(StringComparer.Ordinal);
            var installed = new HashSet<string>(StringComparer.Ordinal);
            if (status["installed"] is JsonArray list)
                foreach (var v in list)
                    if (Text(v?["name"]) is { Length: > 0 } name)
                    {
                        installed.Add(name);
                        if (long.TryParse(Text(v!["minimumSupportedBuild"]), out var m)) minimum[name] = m;
                    }
            if (status["releases"] is JsonObject known)
                foreach (var (name, value) in known)
                    if (long.TryParse(Text(value), out var m)) minimum.TryAdd(name, m);
            var platform = VersionedInstall.ThisPlatform;
            var usable = (releases ?? []).Where(x => !x.Prerelease && x.HasReleaseFile && UpdateCheck.Version(x.Tag) != null)
                .GroupBy(x => UpdateCheck.Version(x.Tag)!).ToDictionary(g => g.Key, g => g.First());
            var latest = usable.Keys.DefaultIfEmpty("").Max(StringComparer.Ordinal) ?? "";
            // The game's rule among what is known: the highest minimumSupportedBuild at or below the build.
            long best = minimum.Values.Where(m => m <= build).DefaultIfEmpty(-1).Max();
            var rows = new List<string[]>();
            foreach (var version in installed.Union(usable.Keys).OrderByDescending(v => v, Comparer<string>.Create(VersionedInstall.CompareVersions)))
            {
                usable.TryGetValue(version, out var release);
                var labels = new List<string>();
                if (version == running) labels.Add("playing");
                if (installed.Contains(version)) labels.Add("installed");
                if (version == pin) labels.Add("pinned");
                if (version == latest) labels.Add("latest");
                bool knownBuild = minimum.TryGetValue(version, out var forBuild);
                bool choosable = build == 0 || !knownBuild || (forBuild <= build && forBuild == best);
                var date = release != null && DateTime.TryParse(release.Published, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var when)
                    ? when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
                var size = installed.Contains(version) || version == running || release == null || release.ArchiveSize(platform) <= 0 ? ""
                    : Math.Max(1, (int)Math.Round(release.ArchiveSize(platform) / 1e6)).ToString(CultureInfo.InvariantCulture);
                rows.Add([version, date, string.Join(",", labels), knownBuild ? GameUpdate(forBuild) : "", size, choosable ? "1" : "0",
                    release != null ? UpdateCheck.Notes([release], out _, int.MaxValue) : ""]);
            }
            return rows.ToArray();
        }

        /// A version's release page on github.com and its zip's download link for this platform,
        /// for a player whose network can't reach GitHub's download host (the failure dialog's
        /// OPEN RELEASE PAGE and COPY DOWNLOAD LINK, the update dialog's Release page): the
        /// latest release's page when the version isn't known.
        public static string[] Links(string? version)
        {
            var repo = GitHubEndpoints.Real.Web + "/" + GitHubEndpoints.Real.Repository;
            if (string.IsNullOrEmpty(version) || UpdateCheck.Version("v" + version) == null) return [repo + "/releases/latest", ""];
            return [$"{repo}/releases/tag/v{version}", $"{repo}/releases/download/v{version}/oni-moono-{version}-{VersionedInstall.ThisPlatform}.zip"];
        }

        /// The game update a minimumSupportedBuild is for, as players know it.
        public static string GameUpdate(long build) => build switch
        {
            >= 762230 => "U60",
            >= 744825 => "U59",
            _ => $"build {build}",
        };
    }
}
