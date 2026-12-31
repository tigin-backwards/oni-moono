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

        /// The policy file can't be read: the game doesn't start until a level is chosen
        /// (SandboxStart), but with --sandbox LEVEL for this start.
        public bool SandboxUndecided => Policy != null && PolicyProblem != null && C.Options.Sandbox == null;

        /// The policy file's level (off when it can't be read).
        public SandboxLevel SandboxLevel => PolicyProblem == null && Policy is var p ? p.Level : SandboxLevel.Off;

        /// The sandbox's level from the next Play, chosen here, outside the game, so it needs no
        /// question. The launcher turns itself on for good, as the sandbox needs it. Why it could
        /// not be saved, or null.
        public string? SetSandboxLevel(SandboxLevel level)
        {
            var p = Policy;
            if (PolicyProblem != null)
            {
                // A new file: the one that can't be read is kept beside it.
                try { C.Log($"launcher: the unreadable policy ({PolicyProblem}) kept as {SandboxPolicy.KeepUnreadable(PolicyPath)}"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
                p = policy = new SandboxPolicy();
                PolicyProblem = null;
            }
            else if (p.Level == level) return null;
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
            // (A level that can't be read may have been the tightest.)
            if (!SandboxLevels.Looser(level, PolicyProblem != null ? SandboxLevel.Strict : SandboxLevel)) return "";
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

        /// Shares a folder with the sandbox (`folders`), to read unless `write`; one shared
        /// already keeps its access.
        public string? AllowFolder(string typed, bool write = false)
        {
            if (PolicyProblem != null) return LauncherText.T("POLICY_UNREADABLE", PolicyPath, PolicyProblem);
            if (SandboxData.FolderEntry(typed, OperatingSystem.IsWindows(), Directory.Exists, out var problem) is not { } path) return problem;
            if (Policy.Folders.Any(f => SamePath(f.Path, path))) return null;
            Policy.Folders.Add(new PolicyFolder(path, write));
            if (WritePolicy() is { } failed) return failed;
            C.Log($"launcher: allowed folder {path} ({(write ? "read-write" : "read")}) (policy {PolicyPath})");
            return null;
        }

        /// A shared folder's access: read, or read and write.
        public string? SetFolderAccess(string path, bool write)
        {
            if (PolicyProblem != null) return LauncherText.T("POLICY_UNREADABLE", PolicyPath, PolicyProblem);
            int i = Policy.Folders.FindIndex(f => f.Path == path);
            if (i < 0 || Policy.Folders[i].Write == write) return null;
            var before = Policy.Folders[i];
            Policy.Folders[i] = before with { Write = write };
            if (WritePolicy() is { } failed) return failed;
            C.Log($"launcher: folder {path} is now {(write ? "read-write" : "read")} (policy {PolicyPath})");
            return null;
        }

        public string? RemoveFolder(string path)
        {
            if (PolicyProblem != null) return LauncherText.T("POLICY_UNREADABLE", PolicyPath, PolicyProblem);
            if (Policy.Folders.RemoveAll(f => f.Path == path) == 0) return null;
            if (WritePolicy() is { } failed) return failed;
            C.Log($"launcher: folder no longer allowed: {path} (policy {PolicyPath})");
            return null;
        }

        static bool SamePath(string a, string b) => string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        /// The folder a folder or file refusal needs (SandboxData.FolderOf), or null.
        public static string? FolderOf(Refusal r) => SandboxData.FolderOf(r, OperatingSystem.IsWindows(), Directory.Exists);

        /// Whether a policy folder shares `folder` now.
        public bool Shares(string folder) => SandboxData.Sharing(Policy.Folders, folder, OperatingSystem.IsWindows()) != null;

        /// The broad folders a warning names (SandboxData.HowBroad): the user's Documents,
        /// Desktop, Downloads and application data on this system.
        public static readonly string[] BroadFolders = MakeBroadFolders();

        static string[] MakeBroadFolders()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home.Length == 0) return [];
            var list = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Path.Combine(home, "Downloads"),
            };
            if (OperatingSystem.IsWindows())
                list.AddRange([Path.Combine(home, "AppData"), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)]);
            else if (OperatingSystem.IsMacOS()) list.AddRange([Path.Combine(home, "Library")]);
            else list.AddRange([Path.Combine(home, ".config"), Path.Combine(home, ".local")]);
            return list.Where(f => f.Length > 0 && f != home).Distinct().ToArray();
        }

        /// What a folder gives mods, as a warning line, or null for a narrow one.
        public static string? BreadthWarning(string path)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var (breadth, name) = SandboxData.HowBroad(path, OperatingSystem.IsWindows(), home, BroadFolders);
            return breadth switch
            {
                SandboxData.Breadth.Drive => LauncherText.T("WARN_DRIVE", name),
                SandboxData.Breadth.Everything => LauncherText.T("WARN_EVERYTHING"),
                SandboxData.Breadth.Home => LauncherText.T("WARN_HOME"),
                SandboxData.Breadth.Broad => LauncherText.T("WARN_BROAD", name),
                _ => null,
            };
        }

        /// The first program file in a folder, as the sandbox's check at start finds it (a folder
        /// shared to write that holds one is shared to read): slow on a big folder, so run off the
        /// window's thread.
        public static string? FirstProgramIn(string folder) =>
            OperatingSystem.IsWindows() ? ProgramFiles.FirstIn(folder) : OperatingSystem.IsMacOS() ? MacProfile.FirstProgramIn(folder) : LinuxPrograms.FirstIn(folder);

        List<Refusal>? refusals;
        public List<Refusal> RecentRefusals => refusals ??= SandboxData.Refusals(BlockLogPath, DateTime.UtcNow);

        /// Whether a website refusal is allowed now (the player allowed it since).
        public bool Allows(Refusal r) =>
            r.Kind is "network" or "browser" && Uri.TryCreate(r.Target.Contains("://", StringComparison.Ordinal) ? r.Target : "https://" + r.Target + "/", UriKind.Absolute, out var url)
            && Allowlist.Match(url, r.Kind == "network" ? Policy.FetchEntries(SandboxLevel) : Policy.OpenEntries(SandboxLevel)) != null;
    }
}
