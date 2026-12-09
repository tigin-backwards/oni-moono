#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using OniMoono.Host.Sandbox;

namespace OniMoono.Host.Launcher
{
    /// The launcher's Sandbox page: the level and the allowed websites, in the policy file
    /// (docs/SANDBOX.md, "The policy file"), which only what runs outside the sandbox writes; and
    /// what the sandbox refused recently, from its block log.
    internal sealed partial class LauncherModel
    {
        SandboxPolicy? policy;
        public string? PolicyProblem;

        public string PolicyPath => SandboxPolicy.PathIn(C.SandboxFolder);
        public string BlockLogPath => BlockLog.PathIn(C.SandboxFolder);

        public SandboxPolicy Policy
        {
            get
            {
                if (policy == null) policy = SandboxPolicy.Read(PolicyPath, out PolicyProblem);
                return policy;
            }
        }

        /// The policy file's level (off when it can't be read).
        public SandboxLevel SandboxLevel => PolicyProblem == null && Policy is var p ? p.Level : SandboxLevel.Off;

        /// The sandbox's level from the next Play, chosen here, outside the game, so it needs no
        /// question. The launcher turns itself on for good, as the sandbox needs it. Why it could
        /// not be saved, or null.
        public string? SetSandboxLevel(SandboxLevel level)
        {
            if (PolicyProblem != null) return LauncherText.T("POLICY_UNREADABLE", PolicyPath, PolicyProblem);
            var p = Policy;
            if (p.Level == level) return null;
            var before = p.Level;
            p.Level = level;
            if (WritePolicy() is { } problem) { p.Level = before; return problem; }
            C.Log($"launcher: sandbox {SandboxLevels.Name(before)} → {SandboxLevels.Name(level)} (policy {PolicyPath})");
            // The game's request in the settings file, from an older Moono Tweaks, is answered.
            if (Settings.Sandbox != null || (level != SandboxLevel.Off && Settings.Launcher != true))
            {
                var next = SettingsEdit.Apply(Settings, GameTweaks.GameTweakNames.Rows, level != SandboxLevel.Off ? [GameTweaks.GameTweakNames.LauncherRow] : [],
                    level != SandboxLevel.Off ? [1] : [], EffectiveOptions.DefaultSandbox, sandboxFromCommandLine: true);
                next.Sandbox = null;
                return WriteSettings(next);
            }
            return null;
        }

        /// For a looser level: what sandboxed runs changed in the mods folder (and the game's
        /// Workshop subscriptions) that will then run with less of the sandbox
        /// (ModsManifest.Question); "" when nothing did, or for a tighter level.
        public string LooserChanges(SandboxLevel level)
        {
            if (!SandboxLevels.Looser(level, SandboxLevel)) return "";
            var workshop = Path.GetFullPath(Path.Combine(C.GameDir, "..", "..", "workshop", "content", "457140"));
            var lines = new List<string>();
            try
            {
                return ModsManifest.Question(C.SandboxFolder, Path.Combine(C.GameSettings, "mods"),
                    rel => Directory.Exists(workshop) ? Path.Combine(workshop, rel) : null, lines).Trim().TrimStart('―').Trim();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
            finally { foreach (var line in lines) C.Log("launcher: " + line); }
        }

        /// The player saw the changes and lowered the level: they are not asked about again.
        public void ChangesSeen()
        {
            foreach (var line in ModsManifest.Seen(C.SandboxFolder)) C.Log("launcher: " + line);
        }

        string? WriteSettings(PlayerSettings next)
        {
            try
            {
                next.Write(C.SettingsPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
            Settings = next;
            Effective = ResolveFile(next);
            return null;
        }

        string? WritePolicy()
        {
            try
            {
                Policy.Write(PolicyPath);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                C.Log($"launcher: could not write {PolicyPath}: {e.Message}");
                policy = null;
                return e.Message;
            }
        }

        /// Adds a website the game may reach (and, `open`, open in the browser).
        public string? Allow(string typed, bool open = false)
        {
            if (PolicyProblem != null) return LauncherText.T("POLICY_UNREADABLE", PolicyPath, PolicyProblem);
            if (SandboxData.Entry(typed, out var problem) is not { } entry) return problem;
            var list = open ? Policy.OpenHosts : Policy.Hosts;
            if (list.Contains(entry, StringComparer.OrdinalIgnoreCase)) return null;
            list.Add(entry);
            if (WritePolicy() is { } failed) return failed;
            C.Log($"launcher: allowed {(open ? "opening" : "reaching")} {entry} (policy {PolicyPath})");
            return null;
        }

        public string? Remove(string entry)
        {
            if (PolicyProblem != null) return LauncherText.T("POLICY_UNREADABLE", PolicyPath, PolicyProblem);
            int removed = Policy.Hosts.RemoveAll(h => h == entry) + Policy.OpenHosts.RemoveAll(h => h == entry);
            if (removed == 0) return null;
            if (WritePolicy() is { } failed) return failed;
            C.Log($"launcher: no longer allowed: {entry} (policy {PolicyPath})");
            return null;
        }

        /// The websites the player allowed (both lists, once each).
        public IEnumerable<string> Allowed => Policy.Hosts.Concat(Policy.OpenHosts).Distinct(StringComparer.OrdinalIgnoreCase);

        List<Refusal>? refusals;
        public List<Refusal> RecentRefusals => refusals ??= SandboxData.Refusals(BlockLogPath, DateTime.UtcNow);

        /// Whether a website refusal is allowed now (the player allowed it since).
        public bool Allows(Refusal r) =>
            r.Kind is "network" or "browser" && Uri.TryCreate(r.Target.Contains("://", StringComparison.Ordinal) ? r.Target : "https://" + r.Target + "/", UriKind.Absolute, out var url)
            && Allowlist.Match(url, r.Kind == "network" ? Policy.FetchEntries(SandboxLevel) : Policy.OpenEntries(SandboxLevel)) != null;
    }
}
