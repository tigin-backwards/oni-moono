#nullable enable
using System;
using System.Collections.Generic;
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
            if (VersionedStart.GitHub is { } g) { if (!local.HeldBack(version)) g.Install.TryWriteState("current", version); }
            else if (local.PlainDir != null) local.RestartInto();
        }

        /// The versions dialog's rows (Install.VersionRows), from the updater's status.
        public static string[][] Versions(IReadOnlyList<MoonoRelease>? releases, Action<string> log) =>
            VersionRows.Rows(Call(new JsonObject { ["op"] = "update-status" }, log), VersionedStart.GitHubVersion, releases, VersionedInstall.ThisPlatform);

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
    }
}
