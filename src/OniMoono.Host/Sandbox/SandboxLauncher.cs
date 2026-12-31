#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using OniMoono.Host.Launch;

namespace OniMoono.Host.Sandbox
{
    /// What the launcher reads from Program.Main: the folders it resolved and the settings.
    internal sealed record LaunchContext(string[] Args, Options Options, string GameDir, string DataDir, string PersistentDataPath,
        string PrefsKey, string LogPath, PlayerSettings Settings, string SettingsPath, Func<string, string?> AutoHdrFor, Func<string, string> Scrub,
        bool HideLogPaths, string? GameData = null);

    /// The launcher (docs/SANDBOX.md, "How it's built"): this process, outside the sandbox, sets
    /// it up, starts the game in it, serves its pipe (BrokerService, Steam's handles, restarts,
    /// block records) and takes every grant back when the game ends. The crash watcher, the crash
    /// window and its upload run outside too: the watcher is started here for the game's process.
    [SupportedOSPlatform("windows")]
    internal static unsafe class SandboxLauncher
    {
        public const string ProfileName = "OniMoono.Sandbox";
        /// A test run's (run home) profile: its own, named after the run home.
        public static string ProfileFor(string? runHome) =>
            runHome == null ? ProfileName : ProfileName + ".Test." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(runHome).ToLowerInvariant())))[..16];

        public const int MostRestarts = 20;
        static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(30);

        /// Null: go on in this process (no sandbox); else the exit code of the game it ran.
        public static int? Run(LaunchContext c)
        {
            var o = c.Options;
            string localAppData = o.RunHome != null ? Path.Combine(Path.GetFullPath(o.RunHome), "AppData", "Local") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var policyPath = SandboxPolicy.PathIn(localAppData);
            var policy = SandboxPolicy.Read(policyPath, out var policyProblem);
            if (policyProblem != null) LaunchStep.Log.Add($"sandbox: {policyPath} could not be read: {policyProblem}");
            string? notHere = o.Headless || o.BatchMode ? "a headless run"
                : o.CheckTypes || o.CheckTweaks != null || o.CheckAssets || o.CheckBind || o.CheckShaders || o.CheckNatives || o.DumpShader != null || o.DumpScript != null || o.DeviceScenes != null ? "a check run"
                : o.TestNativeCrash != null && o.TestNativeCrashFrame < 0 ? "a native crash test before the game"
                : null;
            var policyLevel = policyProblem == null ? policy.Level : SandboxLevel.Off;
            if (policy.Migrated && policyProblem == null)
            {
                LaunchStep.Log.Add($"sandbox: {policyPath} had \"enabled\"; it now has \"level\": \"{SandboxLevels.Name(policy.Level)}\"");
                WritePolicy(policy, policyPath);
            }
            bool quiet = DesktopDialog.Quiet(Environment.GetEnvironmentVariable, test: false);
            string? commandLine = o.Sandbox;
            var decision = SandboxStart.Decide(true, commandLine, policyLevel, c.Settings.Sandbox, notHere, policyProblem);
            if (decision.Refused) return RefuseUnreadable(c, policyPath, policyProblem!, quiet);
            var level = decision.Level;
            string why = decision.Why;
            // A "sandbox" entry in the game's settings file (an older Moono Tweaks', or a mod's):
            // ignored and taken out, as the launcher chooses the level.
            if (decision.TakesRequest && c.Settings.Sandbox != null)
            {
                LaunchStep.Log.Add($"sandbox: the settings file's \"sandbox\": \"{c.Settings.Sandbox}\" ignored and taken out (the Moono launcher chooses the level)");
                c.Settings.Sandbox = null;
                try { c.Settings.Write(c.SettingsPath); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LaunchStep.Log.Add($"sandbox: could not write {c.SettingsPath}: {e.Message}"); }
            }
            if (level == SandboxLevel.Off)
            {
                LaunchStep.Log.Add($"sandbox: off ({why})");
                // Turned off (or the policy says off): the kept grants and the profile go, once.
                if (policyProblem == null && policy.Level == SandboxLevel.Off && File.Exists(GrantLedger.PathIn(localAppData))) RevokeAll(o.RunHome, LaunchStep.Log);
                return null;
            }
            // The launch step's lines (Steam, the version) go to the game's log with the launcher's.
            var lines = new List<string>(LaunchStep.Log) { $"sandbox: {SandboxLevels.Name(level)} ({why}); the launcher is process {Environment.ProcessId}" };
            try
            {
                try
                {
                    return Launch(c, policy, level, localAppData, lines, quiet);
                }
                catch (Exception e) when (e is not SetupFailed && !started)
                {
                    throw new SetupFailed($"{e.GetType().Name}: {e.Message}");
                }
            }
            catch (SetupFailed failure) when (!started)
            {
                foreach (var line in lines) Console.Error.WriteLine(line);
                Console.Error.WriteLine("sandbox: " + failure.Message);
                var message = StartText.TextWithEnglish(StartText.SandboxFailed, [failure.Shown], [failure.ShownEnglish]);
                // A test run sees the message's text.
                if (quiet)
                {
                    lines.Add($"sandbox: the message, not shown ({DesktopDialog.NoDialogVariable}=1): {message.ReplaceLineEndings(" ")}");
                    Console.Error.WriteLine(lines[^1]);
                }
                AppendToLog(c.LogPath, lines.Append($"sandbox: could not be set up: {failure.Message}").Select(c.Scrub));
                // Never a start without it: the player turns it off in the launcher.
                // A cause the player can't fix goes to the crash window, with the log to report.
                if (failure.Unexpected && NativeCrashes.SandboxFailure(c, failure.Message)) return 2;
                if (!quiet) MessageBoxW(IntPtr.Zero, message, "Moono", 0x30 | 0x40000 /* OK, WARNING, TOPMOST */);
                return 2;
            }
        }

        /// Why the sandbox can't be set up: `message` for the log, in English; `text` (a StartText
        /// string and its arguments) in the message box, in the player's language when there is a
        /// translation and in English below it, else `message`. `Unexpected`: no known cause, for a report.
        sealed class SetupFailed(string message, (string Name, object[] Args)? text = null) : Exception(message)
        {
            public bool Unexpected { get; init; } = text == null;
            public string Shown => text is { } t ? StartText.Text(t.Name, t.Args) : Message;
            public string ShownEnglish => text is { } t ? StartText.Text(null, t.Name, t.Args) : Message;
        }

        /// The game's mods folder (its Documents folder's, or a test run's; the launcher's Game data
        /// folder's when one is chosen).
        static string ModsFolder(LaunchContext c) =>
            Path.Combine(c.GameData ?? Path.Combine(c.Options.RunHome != null ? Path.Combine(Path.GetFullPath(c.Options.RunHome), "Documents") : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Klei", "OxygenNotIncluded"), "mods");

        /// Steam's downloads of the game's Workshop items (steamapps\workshop\content\457140 in
        /// the game's library), or null.
        static string? WorkshopContent(string gameDir)
        {
            var folder = Path.GetFullPath(Path.Combine(gameDir, "..", "..", "workshop", "content", "457140"));
            return Directory.Exists(folder) ? folder : null;
        }

        /// Everything of the sandbox's taken back: each grant the ledger lists (kept or not), the
        /// ledger, and the AppContainer profile. For turning the sandbox off, and
        /// `--sandbox-revoke` (before deleting Moono). Lines for the log; false when it could not
        /// (the game runs in the sandbox now, or a grant could not be revoked).
        public static bool RevokeAll(string? runHome, List<string> lines)
        {
            string localAppData = runHome != null ? Path.Combine(Path.GetFullPath(runHome), "AppData", "Local") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string profileName = ProfileFor(runHome);
            using var running = new Mutex(false, @"Local\" + profileName + ".Running");
            bool owned;
            try { owned = running.WaitOne(0); }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned)
            {
                lines.Add("sandbox: not revoked: Moono runs in the sandbox now; close it first");
                return false;
            }
            try
            {
                var ledgerPath = GrantLedger.PathIn(localAppData);
                bool clean = true;
                if (GrantLedger.Read(ledgerPath) is { } ledger)
                {
                    var sid = Sids.Parse(ledger.Sid);
                    foreach (var g in ledger.Run.Concat(ledger.Kept))
                    {
                        var result = Revoke(g, sid);
                        clean &= result.EndsWith("(0 left)", StringComparison.Ordinal) || result.EndsWith("(gone)", StringComparison.Ordinal);
                        lines.Add("sandbox: revoked " + result);
                    }
                    if (clean) File.Delete(ledgerPath);
                }
                // The sandbox's records (a run home never sandboxed has no folder for them, and
                // File.Delete throws for a missing folder, not for a missing file).
                if (clean)
                    foreach (var record in new[] { ModsManifest.PathIn(localAppData), ModsManifest.PendingPathIn(localAppData), SandboxSubscriptions.PathIn(localAppData) })
                        if (File.Exists(record)) File.Delete(record);
                int hr = SandboxWindows.DeleteProfile(profileName);
                lines.Add(hr == 0 ? $"sandbox: AppContainer profile {profileName} deleted" : $"sandbox: AppContainer profile {profileName}: 0x{hr:x8}");
                lines.Add(clean ? "sandbox: nothing of the sandbox's is left" : "sandbox: some grants could not be revoked; the ledger keeps them for the next try");
                return clean;
            }
            finally
            {
                running.ReleaseMutex();
            }
        }

        /// The policy file can't be read: the game doesn't start, and the message says where to
        /// choose a level again.
        static int RefuseUnreadable(LaunchContext c, string policyPath, string problem, bool quiet)
        {
            var message = StartText.TextWithEnglish(StartText.SandboxSettingsUnreadable, [policyPath, problem]);
            LaunchStep.Log.Add($"sandbox: the game was not started: {policyPath} can't be read; the launcher's Sandbox page makes a new one");
            foreach (var line in LaunchStep.Log) Console.Error.WriteLine(line);
            AppendToLog(c.LogPath, LaunchStep.Log.Select(c.Scrub));
            if (!quiet) MessageBoxW(IntPtr.Zero, message, "Moono", 0x30 | 0x40000 /* OK, WARNING, TOPMOST */);
            return 2;
        }

        /// The game was started once: a failure after that is no setup failure.
        static bool started;

        static void WritePolicy(SandboxPolicy policy, string path)
        {
            try
            {
                policy.Write(path);
                LaunchStep.Log.Add($"sandbox: {path}: level {SandboxLevels.Name(policy.Level)}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                LaunchStep.Log.Add($"sandbox: could not write {path}: {e.Message}");
            }
        }

        /// Lines appended to Player.log (before the game opens it, or after it ended), each one line.
        static void AppendToLog(string path, IEnumerable<string> lines)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.AppendAllText(path, string.Concat(lines.Select(l => "[engine] " + BlockLog.OneLine(l) + "\n")), new UTF8Encoding(false));
                    return;
                }
                catch (IOException) { Thread.Sleep(200); }
                catch (UnauthorizedAccessException) { return; }
            }
        }

        static int Launch(LaunchContext c, SandboxPolicy policy, SandboxLevel level, string localAppData, List<string> lines, bool quiet)
        {
            var o = c.Options;
            string profileName = ProfileFor(o.RunHome);
            using var running = new Mutex(false, @"Local\" + profileName + ".Running");
            bool owned;
            try { owned = running.WaitOne(0); }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned)
            {
                if (!quiet) MessageBoxW(IntPtr.Zero, StartText.Text(StartText.SandboxRunning), "Moono", 0x40 | 0x40000);
                Console.Error.WriteLine("sandbox: Moono already runs in this sandbox");
                return 2;
            }
            try
            {
                return Owned(c, policy, level, localAppData, lines, profileName, quiet);
            }
            finally
            {
                running.ReleaseMutex();
            }
        }

        /// A test run whose run home is not shared whole (a test hook: the sandbox checks' case of
        /// Moono's own folders, which the run home holds).
        static bool RunHomeLeftOut() => TestHookSeam.SandboxRunHomeLeftOut?.Invoke() == true;

        static int Owned(LaunchContext c, SandboxPolicy policy, SandboxLevel level, string localAppData, List<string> lines, string profileName, bool quiet)
        {
            var o = c.Options;
            string sid;
            try { sid = SandboxWindows.Profile(profileName, "Moono sandbox"); }
            catch (Win32Exception e) { throw new SetupFailed(e.Message); }
            var sidBytes = Sids.Parse(sid);
            var capabilities = SandboxPlan.CapabilitiesFor(level);
            if (TestHookSeam.SandboxCapabilities is { } test) capabilities = test(capabilities);
            lines.Add($"sandbox: AppContainer {profileName}, {sid}, LPAC, capabilities {string.Join(", ", capabilities)}, no child processes, job UI limits 0x{SandboxPlan.UiLimits:x}");

            var ledgerPath = GrantLedger.PathIn(localAppData);
            var earlier = GrantLedger.Read(ledgerPath);

            // The folders, as the game finds them outside the sandbox.
            var playerDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            var exe = Path.Combine(playerDir, "OniMoono.exe");
            if (!File.Exists(exe)) throw new SetupFailed($"{exe} is missing");
            string documents = o.RunHome != null ? Path.Combine(Path.GetFullPath(o.RunHome), "Documents") : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string localLow = o.RunHome != null ? Path.Combine(Path.GetFullPath(o.RunHome), "AppData", "LocalLow") : WindowsFolders.LocalAppDataLow();
            // The game's data folder: the launcher's Game data folder when one is chosen (it exists:
            // Program.Main checked), else Documents'.
            string gameDocuments = c.GameData ?? Path.Combine(documents, "Klei", "OxygenNotIncluded");
            string gameLocalLow = Path.GetFullPath(c.PersistentDataPath);
            Directory.CreateDirectory(gameDocuments);
            Directory.CreateDirectory(gameLocalLow);
            // The folders shared for writing are never a junction or link: one could have been made
            // by a mod in an earlier sandboxed start, and the grant would follow it.
            foreach (var folder in new[] { gameDocuments, gameLocalLow })
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                    throw new SetupFailed($"{folder} is a junction or link, and the sandbox shares no folder through one") { Unexpected = false };
            try { SandboxWindows.CreateKey(c.PrefsKey); }
            catch (Win32Exception e) { throw new SetupFailed(e.Message); }
            string gameDir = Path.GetFullPath(c.GameDir);
            string? workshop = Path.GetFullPath(Path.Combine(gameDir, "..", "..", "workshop", "content", "457140"));
            if (!Directory.Exists(workshop)) workshop = null;

            // A test run's own folders: its run home (the audio capture, logs, captures), and the
            // folders of --native-override libraries (the offline Steam double).
            var extra = new List<(string, bool, string)>();
            if (o.RunHome != null && !RunHomeLeftOut()) extra.Add((Path.GetFullPath(o.RunHome), true, "the test run's run home (read, write)"));
            foreach (var (name, path) in o.NativeOverrides)
                if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder && !extra.Any(e => e.Item1 == folder)) extra.Add((folder, false, $"--native-override {name}'s folder (read)"));
            // Junctions and links in the game's folders out of them (saves moved to another drive):
            // their targets, found again at each start (SandboxLinks; the game makes a junction only
            // to a folder it may write already).
            var links = SandboxLinks.Find(new SandboxLinks.Inputs([gameDocuments, gameLocalLow], IgnoreCase: true, entry => entry.ResolveLinkTarget(returnFinalTarget: true)?.FullName,
                Unshareable: folder => SandboxWindows.Volume(folder) is { } v && (v.Flags & SandboxPlan.PersistentAcls) == 0
                    ? $"it is on a drive with the {v.FileSystem} file system, which keeps no Windows permissions to share it with" : null));
            lines.AddRange(SandboxLinks.Lines(links));
            foreach (var target in SandboxLinks.Grants(links, ignoreCase: true)) extra.Add((target, true, "a junction or link in the game's folders (read, write)"));
            int session = SandboxWindows.Session();
            // Auto HDR's registry entries, which the game can't write from the sandbox; before the
            // plan, which shares the Direct3D key they make.
            var autoHdr = c.AutoHdrFor(exe);
            var userFonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
            var nvidiaDrs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NVIDIA Corporation", "Drs");
            var preferences = SandboxPlan.Preferences(exe, SandboxWindows.KeyExists, Directory.Exists(userFonts) ? userFonts : null,
                Directory.Exists(nvidiaDrs) ? nvidiaDrs : null, nvidiaSection: Directory.Exists(nvidiaDrs));
            var plan = SandboxPlan.Make(new SandboxInputs(playerDir, gameDir, workshop, gameDocuments, gameLocalLow, c.PrefsKey, session,
                policy.Folders, ReadableThrough, folder => ProgramFiles.FirstIn(folder), extra, preferences,
                Own: [Path.Combine(localAppData, "oni-moono"), playerDir],
                NamedLog: NamedLog.ToShare(o.LogPath, [gameDocuments, gameLocalLow, .. extra.Where(e => e.Item2).Select(e => e.Item1)], ignoreCase: true)));
            // exFAT, FAT32: no permissions to grant, and none to keep the game from the rest of
            // the drive.
            if (plan.WithoutPermissions(SandboxWindows.Volume) is { } bare)
                throw new SetupFailed($"{bare.Folder} is on a drive with the {bare.FileSystem} file system, which keeps no Windows permissions (no FILE_PERSISTENT_ACLS), so nothing on it can be shared with the sandbox or kept from it",
                    (StartText.SandboxNoPermissions, [bare.Folder, bare.FileSystem]));
            // What an earlier start left that this one doesn't keep: a run's grants (its launcher
            // died before its revoke), kept folders the plan no longer has.
            foreach (var (g, oldSid) in GrantLedger.Stale(earlier, sid, plan.Grants, plan.AlreadyReadable))
                lines.Add("sandbox: revoked an earlier start's " + Revoke(g, Sids.Parse(oldSid)));
            var kept = plan.Grants.Where(g => g.Kept).ToList();
            // An earlier start's grants on files that don't take their folder's (SharedFiles).
            kept.AddRange(GrantLedger.Carry(earlier, sid, plan.Grants, plan.AlreadyReadable));
            new GrantLedger(sid, kept, plan.Grants.Where(g => !g.Kept).ToList()).Write(ledgerPath);
            var made = new List<Grant>();
            int keptAlready = 0, granted = 0;
            Steam.SteamBroker? steam = null;
            ModsManifest? modsAtStart = null;
            var blockLog = new BlockLog(BlockLog.PathIn(localAppData));
            BrokerServer? server = null;
            SandboxPresentServer? present = null;
            StateRepositoryWatch.Snapshot? repositoryAtStart = null;
            var launcherLog = new List<string>();
            int code = 1;
            try
            {
                var timer = Stopwatch.StartNew();
                foreach (var g in plan.Grants)
                {
                    byte flags = g.Inherit ? (byte)(Acl.ObjectInherit | Acl.ContainerInherit) : (byte)0;
                    try
                    {
                        // A kept grant exactly as it was made stays; one changed or gone is made again.
                        if (g.Kept && SandboxWindows.Edit(g.Kind, g.Target, acl => acl.Holds(sidBytes, g.Access, flags) ? 1 : 0, write: false) == 1)
                        {
                            keptAlready++;
                            lines.Add("sandbox: kept " + g.Describe());
                            continue;
                        }
                        SandboxWindows.Edit(g.Kind, g.Target, acl => { acl.Grant(sidBytes, g.Access, flags); return 0; });
                        granted++;
                        if (!g.Kept) made.Add(g);
                        lines.Add("sandbox: grant " + g.Describe() + (g.Kept ? " (kept from now on)" : ""));
                    }
                    catch (Exception e) when (e is Win32Exception or FileNotFoundException or InvalidOperationException or FormatException)
                    {
                        if (g.Optional)
                        {
                            lines.Add($"sandbox: not shared: {g.Describe()} ({e.Message})");
                            continue;
                        }
                        throw new SetupFailed($"{g.Kind.ToString().ToLowerInvariant()} {(g.Kind == GrantKind.Key ? @"HKEY_CURRENT_USER\" : "")}{g.Target} could not be shared with the sandbox: {e.Message}",
                            g.Kind is GrantKind.Folder or GrantKind.File && e is Win32Exception { NativeErrorCode: 5 } ? (StartText.SandboxNoAccess, [g.Target]) : null);
                    }
                }
                foreach (var r in plan.AlreadyReadable) lines.Add($"sandbox: no grant needed: {r} (every LPAC process may read it)");
                foreach (var r in plan.Refused) lines.Add("sandbox: refused: " + r);
                lines.Add($"sandbox: {granted} grants made in {timer.ElapsedMilliseconds} ms, {keptAlready} kept from an earlier start");
                // Each file the game reads in Moono's folder and the game's takes the folder's
                // grant: one that doesn't is granted (SharedFiles), else the start stops here.
                var caps = capabilities.Select(SandboxWindows.CapabilitySid).ToList();
                var readers = new List<byte[]> { sidBytes, Sids.Parse(Sids.AllRestrictedPackages) };
                readers.AddRange(caps);
                foreach (var folder in new[] { playerDir, gameDir })
                    CheckShared(folder, plan, sidBytes, readers, kept, () => new GrantLedger(sid, kept, plan.Grants.Where(g => !g.Kept).ToList()).Write(ledgerPath), lines);
                // The mods folder as this start finds it (ModsManifest), and Moono's loader mod's copy.
                var modsFolder = Path.Combine(gameDocuments, "mods");
                var manifestPath = ModsManifest.PathIn(localAppData);
                var (lastStart, _) = ModsManifest.Read(manifestPath);
                lines.AddRange(LoaderCopy.Check(modsFolder, workshop, lastStart));
                modsAtStart = ModsManifest.Take(modsFolder, DateTime.UtcNow);
                try
                {
                    ModsManifest.Write(manifestPath, modsAtStart, null);
                    lines.Add($"sandbox: the mods folder's {modsAtStart.Programs.Count} program files, {modsAtStart.Links.Count} junctions or links and {modsAtStart.Enabled.Count} enabled mods recorded in {manifestPath}{(modsAtStart.Partial ? " (not all: too many)" : "")}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new SetupFailed($"{manifestPath} could not be written: {e.Message}"); }
                // The crash watcher's paths, from here: never from the record the game writes.
                var hidden = new StringBuilder();
                if (c.HideLogPaths)
                    foreach (var (path, replacement) in NativeCrashes.HiddenFolders())
                        hidden.Append(path).Append('\0').Append(replacement).Append('\0');
                hidden.Append('\0');
                var trust = (Path.GetFullPath(c.LogPath), gameDocuments, hidden.ToString());
                if (autoHdr != null) lines.Add(autoHdr + " (by the launcher)");
                var service = new BrokerService(BrokerService.NetworkHandler(), () => policy.FetchEntries(level), () => policy.OpenEntries(level), blockLog,
                    line => { lock (launcherLog) if (launcherLog.Count < 500) launcherLog.Add(line); });
                service.Updater = OniMoono.Host.Install.UpdaterService.ForThisProcess(line => { lock (launcherLog) launcherLog.Add(line); });
                // "Open folder": the game's own folders, in Explorer (FolderOpening).
                var folders = new FolderOpening(new[] { gameDocuments, gameLocalLow, gameDir, workshop }.OfType<string>(), [gameDocuments, gameLocalLow], new[] { workshop }.OfType<string>());
                folders.Open = (folder, item, root) => SandboxExplorer.Open(folder, item, root, () => folders.Again(folder));
                service.Folders = folders;
                if (!SandboxExplorer.Shown)
                {
                    service.OpenPage = url => { lock (launcherLog) launcherLog.Add($"sandbox: (test run, ONI_MOONO_SANDBOX_NO_OPEN=1: not shown) {url}"); TestHookSeam.SandboxNotShown?.Invoke(url); };
                    lines.Add("sandbox: test run (ONI_MOONO_SANDBOX_NO_OPEN=1): pages and folders are checked, not shown");
                }
                var writable = plan.Grants.Where(g => g.Kind == GrantKind.Folder && g.Access == SandboxPlan.Modify).Select(g => g.Target).ToArray();
                var readable = plan.Grants.Where(g => g.Kind == GrantKind.Folder && !g.Optional).Select(g => g.Target).Concat(plan.AlreadyReadable).ToArray();
                steam = StartSteam(c, policy, level, gameDir, workshop, writable, readable, localAppData, lines, launcherLog);
                server = new BrokerServer(sid, service, blockLog, lines, steam);
                // The launcher presents the game's pictures (SandboxPresent), unless turned off.
                if (SandboxPresent.WhyNot(o, c.Settings) is { } notPresenting)
                {
                    lines.Add($"sandbox: the game presents its pictures itself ({notPresenting}); Steam's overlay isn't available in the sandbox");
                    Environment.SetEnvironmentVariable(SandboxPresent.Variable, null);
                }
                else
                {
                    OniMoono.Desktop.Win32TitleBar.Dark = c.Settings.DarkTitleBar ?? EffectiveOptions.DefaultDarkTitleBar;
                    server.Present = present = new SandboxPresentServer(o.NoFocus, line => { lock (launcherLog) if (launcherLog.Count < 500) launcherLog.Add(line); });
                    lines.Add("sandbox: the launcher presents the game's pictures in its own window, where Steam's overlay draws (--sandbox-present-game: the game presents them itself)");
                    Environment.SetEnvironmentVariable(SandboxPresent.Variable, "launcher");
                }
                server.Start();
                lines.Add(level == SandboxLevel.Relaxed
                    ? $"sandbox: relaxed: the game reaches the internet itself (internetClient); opens {string.Join(", ", policy.OpenEntries(level))} in the browser (policy {SandboxPolicy.PathIn(localAppData)})"
                    : $"sandbox: the game reaches {string.Join(", ", policy.FetchEntries(level))} through the launcher; opens {string.Join(", ", policy.OpenEntries(level))} in the browser (policy {SandboxPolicy.PathIn(localAppData)})");
                lines.Add($"sandbox: blocks are recorded in {BlockLog.PathIn(localAppData)}");

                var handover = new SandboxChild.Handover(server.Name, gameDir, documents, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), localLow, c.PrefsKey,
                    BlockLog.PathIn(localAppData), playerDir, OniMoono.Host.Install.VersionedStart.UpdatesFrom, SandboxLevels.Name(level),
                    UserFonts: preferences.Any(g => g.Target == userFonts) ? userFonts : null, GitHubVersion: OniMoono.Host.Install.VersionedStart.GitHubVersion, GameData: c.GameData);
                var commandLine = SandboxWindows.Quote(exe) + string.Concat(c.Args.Select(a => " " + SandboxWindows.Quote(a)));
                // What lpacAppExperience lets the game write in the State Repository (app execution
                // aliases, secondary tiles): recorded now, checked once the game ended.
                var timerRepository = Stopwatch.StartNew();
                repositoryAtStart = StateRepositoryWatch.Take();
                lines.Add(repositoryAtStart.Why != null
                    ? "sandbox: State Repository: " + repositoryAtStart.Why
                    : $"sandbox: State Repository: {repositoryAtStart.Aliases.Count} app execution aliases and {repositoryAtStart.Tiles.Count} secondary tiles recorded in {timerRepository.ElapsedMilliseconds} ms");
                for (int start = 0; ; start++)
                {
                    try
                    {
                        code = RunOnce(exe, commandLine, playerDir, sid, caps, handover, server, launcherLog, trust, first: start == 0);
                    }
                    catch (SetupFailed e) when (start > 0)
                    {
                        lock (launcherLog) launcherLog.Add($"sandbox: the restart failed: {e.Message}");
                        break;
                    }
                    if (!server.RestartAsked || start >= MostRestarts) break;
                    server.RestartAsked = false;
                    // A finished update or switch: the entry point starts that version (state/switch, exit 77).
                    if (service.Updater?.RestartInto() == true)
                    {
                        lock (launcherLog) launcherLog.Add($"sandbox: the game exited with {code} and asked to restart into Moono {service.Updater.SwitchTo}; the entry point starts it");
                        // A release's player: this process starts the entry point once the launcher ends (PlainPlayer.Pending).
                        code = service.Updater.PlainDir != null ? 0 : OniMoono.Host.Install.VersionedInstall.SwitchExitCode;
                        break;
                    }
                    lock (launcherLog) launcherLog.Add($"sandbox: the game exited with {code} and asked to restart; starting it again");
                    AppendToLog(c.LogPath, TakeLines(launcherLog).Select(c.Scrub));
                }
                return code;
            }
            finally
            {
                server?.Dispose();
                present?.Dispose();
                ulong[] subscribed = [];
                if (steam != null) lock (steam.Core.Checks.Subscribed) subscribed = steam.Core.Checks.Subscribed.ToArray();
                steam?.Dispose();
                var end = new List<string>(TakeLines(launcherLog));
                // A game that ended before it took the launcher's lines (an exception as it
                // started) has them here.
                if (started && server is { Greeted: false })
                    end.InsertRange(0, lines.Prepend("sandbox: the game ended before it took the launcher's lines; they follow"));
                if (subscribed.Length > 0)
                {
                    try
                    {
                        SandboxSubscriptions.Add(SandboxSubscriptions.PathIn(localAppData), subscribed);
                        end.Add($"sandbox: the game subscribed to {subscribed.Length} Workshop items; the question before a start without the sandbox lists them");
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { end.Add($"sandbox: the subscriptions could not be recorded: {e.Message}"); }
                }
                if (repositoryAtStart != null) end.AddRange(StateRepositoryWatch.Check(repositoryAtStart));
                if (modsAtStart != null)
                {
                    var modsFolder = Path.Combine(gameDocuments, "mods");
                    var atEnd = ModsManifest.Take(modsFolder, DateTime.UtcNow);
                    var changes = ModsManifest.Changes(modsAtStart, atEnd, rel => workshop != null ? Path.Combine(workshop, rel) : null);
                    foreach (var change in changes) end.Add($"sandbox: while the game ran in the sandbox, the mods folder: {change} (it runs without the sandbox: the original game, or Moono with the sandbox off)");
                    try { if (changes.Count > 0) ModsManifest.AddPending(ModsManifest.PendingPathIn(localAppData), changes); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { end.Add($"sandbox: the mods folder's changes could not be kept: {e.Message}"); }
                    try { ModsManifest.Write(ModsManifest.PathIn(localAppData), modsAtStart, atEnd); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { end.Add($"sandbox: the mods folder's record could not be written: {e.Message}"); }
                    end.AddRange(LoaderCopy.Check(modsFolder, workshop, modsAtStart));
                }
                var timer = Stopwatch.StartNew();
                bool clean = true;
                foreach (var g in Enumerable.Reverse(made))
                {
                    var result = Revoke(g, sidBytes);
                    if (!result.EndsWith("(0 left)", StringComparison.Ordinal) && !result.Contains("gone", StringComparison.Ordinal)) clean = false;
                    end.Add("sandbox: revoked " + result);
                }
                // The kept folders stay in the ledger; the run's grants leave it once revoked.
                if (clean)
                {
                    try { new GrantLedger(sid, kept, []).Write(ledgerPath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
                end.Add($"sandbox: {made.Count} grants revoked in {timer.ElapsedMilliseconds} ms{(clean ? "" : "; some remain, and the next start revokes them again")}, {kept.Count} folder grants kept for the next start; the game exited with {code}");
                AppendToLog(c.LogPath, end.Select(c.Scrub));
            }
        }

        /// The Steam broker (docs/SANDBOX.md, "Steam"): Valve's steam_api64 (the game's; a test
        /// run's --native-override double) started here, outside the sandbox, with the table, the
        /// version gate's refusals and the checks' folders. Null when left out
        /// (ONI_MOONO_SANDBOX_NO_STEAM=1): Steam then doesn't start in the game.
        static Steam.SteamBroker? StartSteam(LaunchContext c, SandboxPolicy policy, SandboxLevel level, string gameDir, string? workshop, string[] writable, string[] readable,
            string localAppData, List<string> lines, List<string> launcherLog)
        {
            if (Environment.GetEnvironmentVariable("ONI_MOONO_SANDBOX_NO_STEAM") == "1")
            {
                lines.Add("sandbox: Steam left out (ONI_MOONO_SANDBOX_NO_STEAM=1); Steam doesn't start in the game");
                return null;
            }
            var dataDir = Directory.GetDirectories(gameDir, "*_Data").FirstOrDefault() ?? Path.Combine(gameDir, "OxygenNotIncluded_Data");
            return Steam.SteamBroker.Start(c.Options.NativeOverrides, policy, level, dataDir, workshop, writable, readable,
                Path.Combine(SandboxPolicy.FolderIn(localAppData), "steam-downloads"), lines, launcherLog, gameArguments: c.Options.GameArguments);
        }

        /// Every LPAC process reads the folder and each folder in it: a Workshop item's folder can
        /// lack the entry its parent passes on (one a program of the user's made).
        static bool ReadableThrough(string folder)
        {
            if (!SandboxWindows.ReadableByEveryLpac(folder)) return false;
            try
            {
                return Directory.EnumerateDirectories(folder).Take(5000).All(SandboxWindows.ReadableByEveryLpac);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// The files and folders below `folder` (Moono's, the game's; one granted to read, or one
        /// every LPAC process reads) the sandbox may not read and run are found, logged and
        /// granted: their permissions set again for those that take their folder's (moved in after
        /// its grant), so Windows adds the grant; a grant of their own for the rest (inheritance
        /// off, or what that didn't fix), each kept and in the
        /// ledger (`writeLedger`) before it is made. One still not readable, or whose grant
        /// Windows refused, is a setup failure: the player's question names it.
        static void CheckShared(string folder, SandboxPlan plan, byte[] sid, IReadOnlyList<byte[]> readers, List<Grant> kept, Action writeLedger, List<string> lines)
        {
            var grant = plan.Grants.FirstOrDefault(g => g.Kind == GrantKind.Folder && g.Access == SandboxPlan.ReadExecute && string.Equals(g.Target, folder, StringComparison.OrdinalIgnoreCase));
            if (grant == null && !plan.AlreadyReadable.Contains(folder, StringComparer.OrdinalIgnoreCase)) return;
            var timer = Stopwatch.StartNew();
            var entries = SandboxWindows.Entries(folder);
            var unreadable = SharedFiles.Unreadable(entries, readers);
            if (unreadable.Count == 0)
            {
                lines.Add($"sandbox: {folder}: {entries.Count} files and folders checked in {timer.ElapsedMilliseconds} ms, each readable in the sandbox");
                return;
            }
            lines.Add($"sandbox: {folder}: {unreadable.Count} of {entries.Count} files and folders not readable in the sandbox (checked in {timer.ElapsedMilliseconds} ms): {SharedFiles.Describe(unreadable)}");
            string? refused = null;
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int pass = 0; pass < 2 && unreadable.Count > 0; pass++)
            {
                // The second pass: what setting its permissions again didn't fix (Windows refused
                // to change that file's list) gets a grant of its own.
                var (inherit, own) = SharedFiles.Fixes(grant != null && pass == 0, unreadable);
                own.RemoveAll(g => !tried.Add(g.Target));
                foreach (var g in own)
                    if (!kept.Any(k => k.SameAs(g))) kept.Add(g);
                writeLedger();
                foreach (var path in inherit)
                {
                    try
                    {
                        // Its own entries set again: Windows adds its folder's (the grant among them).
                        SandboxWindows.Edit(GrantKind.File, path, _ => 0);
                        lines.Add($"sandbox: {path}: its permissions set again, to take its folder's grant");
                    }
                    catch (Exception e) when (e is Win32Exception or FileNotFoundException or InvalidOperationException or FormatException)
                    {
                        lines.Add($"sandbox: {path}: its permissions set again: FAILED: {e.Message}");
                    }
                }
                foreach (var g in own)
                {
                    try
                    {
                        SandboxWindows.Edit(GrantKind.File, g.Target, acl => { acl.Grant(sid, g.Access, g.Inherit ? (byte)(Acl.ObjectInherit | Acl.ContainerInherit) : (byte)0); return 0; });
                        lines.Add($"sandbox: grant {g.Describe()} (kept from now on)");
                    }
                    catch (Exception e) when (e is Win32Exception or FileNotFoundException or InvalidOperationException or FormatException)
                    {
                        lines.Add($"sandbox: grant {g.Describe()}: FAILED: {e.Message}");
                        refused ??= $"{g.Target} ({e.Message})";
                        // Not made: out of the ledger again.
                        kept.Remove(g);
                        writeLedger();
                    }
                }
                unreadable = SharedFiles.Unreadable(SandboxWindows.Entries(folder), readers);
            }
            lines.Add(unreadable.Count == 0
                ? $"sandbox: {folder}: each file and folder readable in the sandbox now ({timer.ElapsedMilliseconds} ms)"
                : $"sandbox: {folder}: still not readable in the sandbox: {SharedFiles.Describe(unreadable)}");
            if (unreadable.Count > 0)
            {
                var first = unreadable[0].Path;
                throw new SetupFailed($"{first} can't be read in the sandbox: its permissions don't take those of {folder}, and Windows didn't let Moono change them{(refused != null ? $": {refused}" : "")}",
                    (StartText.SandboxUnreadable, [first, folder]));
            }
        }

        static List<string> TakeLines(List<string> log)
        {
            lock (log)
            {
                var copy = log.ToList();
                log.Clear();
                return copy;
            }
        }

        /// One grant taken back; "KIND TARGET (N left)", or "… gone" when it no longer exists.
        static string Revoke(Grant g, byte[] sid)
        {
            var what = $"{g.Kind.ToString().ToLowerInvariant()} {(g.Kind == GrantKind.Key ? @"HKEY_CURRENT_USER\" : "")}{g.Target}";
            try
            {
                SandboxWindows.Edit(g.Kind, g.Target, acl => acl.Revoke(sid));
                return $"{what} ({SandboxWindows.Count(g.Kind, g.Target, sid)} left)";
            }
            catch (FileNotFoundException)
            {
                return what + " (gone)";
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or FormatException)
            {
                return $"{what}: FAILED: {e.Message}";
            }
        }

        delegate int ChildPrepare(IntPtr* inherit, char* env, int most);
        delegate int ChildWatch(IntPtr child, char* exe);

        static int RunOnce(string exe, string commandLine, string playerDir, string sid, List<byte[]> caps, SandboxChild.Handover handover,
            BrokerServer server, List<string> log, (string Log, string Saves, string Hidden) trust, bool first)
        {
            // What the game and the runtime need of the launcher's environment, no more (a token
            // or a key in it stays out of the sandbox): SandboxEnvironment.
            var env = SandboxEnvironment.For(Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(e => ((string)e.Key, (string?)e.Value)));
            env.Remove("ONI_MOONO_STDERR");
            env[SandboxChild.Variable] = handover.ToJson();
            env["ONI_MOONO_LOCALLOW"] = handover.LocalLow;
            // The test hooks' (a restart test's) for the first start only, as the Restarter's
            // start goes without them.
            if (first && TestHookSeam.FirstGameEnvironment != null)
                foreach (var (name, value) in TestHookSeam.FirstGameEnvironment()) env[name] = value;

            // The crash watcher's record and pipes, made here for the game (crash.c).
            var main = NativeHost.Exports();
            bool watcher = NativeLibrary.TryGetExport(main, "moono_crash_child_prepare", out var prepareAt) & NativeLibrary.TryGetExport(main, "moono_crash_child_watch", out var watchAt)
                & NativeLibrary.TryGetExport(main, "moono_crash_child_trust", out var trustAt);
            if (watcher)
                fixed (char* l = trust.Log + "\0", f = trust.Saves + "\0", h = trust.Hidden)
                    ((delegate* unmanaged<char*, char*, char*, void>)trustAt)(l, f, h);
            var inherit = new IntPtr[4];
            if (watcher)
            {
                var text = new char[160];
                int n;
                fixed (IntPtr* h = inherit)
                fixed (char* t = text)
                    n = ((delegate* unmanaged<IntPtr*, char*, int, int>)prepareAt)(h, t, text.Length);
                if (n > 0) env["ONI_MOONO_CRASH_CHILD"] = new string(text).TrimEnd('\0');
                else watcher = false;
            }
            SandboxWindows.ProcessInformation pi;
            IntPtr job;
            try
            {
                (pi, job) = SandboxWindows.StartSuspended(exe, commandLine, playerDir, env, sid, caps, SandboxPlan.UiLimits, inherit.Where(h => h != IntPtr.Zero).ToList());
            }
            catch (Win32Exception e)
            {
                throw new SetupFailed($"the game could not be started in the sandbox: {e.Message}");
            }
            try
            {
                bool watching = false;
                if (watcher)
                    fixed (char* e = exe + "\0")
                        watching = ((delegate* unmanaged<IntPtr, char*, int>)watchAt)(pi.Process, e) != 0;
                lock (log) log.Add(watching ? $"sandbox: the crash watcher runs outside the sandbox for process {pi.Pid}, with the launcher's paths" : "sandbox: no crash watcher (OniMoono.exe has no moono_crash_child_watch or moono_crash_child_trust, or it did not start)");
                server.SetChild(pi.Process, pi.Pid);
                started = true;
                SandboxWindows.ResumeThread(pi.Thread);
                // The game's end; one that said it is ending (an unhandled exception) and still
                // runs after ExitGrace is ended here.
                while (SandboxWindows.WaitForSingleObject(pi.Process, 1000) != 0)
                {
                    if (server.ExitingSince is { } since && DateTime.UtcNow - since > ExitGrace)
                    {
                        lock (log) log.Add($"sandbox: the game said it was ending ({server.ExitingWhy}) and still ran {ExitGrace.TotalSeconds:0} s later; the launcher ended it");
                        SandboxWindows.TerminateProcess(pi.Process, 0xE0434352);
                        SandboxWindows.WaitForSingleObject(pi.Process, 10_000);
                        break;
                    }
                }
                SandboxWindows.GetExitCodeProcess(pi.Process, out uint code);
                return unchecked((int)code);
            }
            finally
            {
                server.SetChild(IntPtr.Zero, 0);
                SandboxWindows.CloseHandle(job);
                SandboxWindows.CloseHandle(pi.Thread);
                SandboxWindows.CloseHandle(pi.Process);
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
    }

    /// The launcher's pipe (BrokerProtocol): only the container's SID (and this user) may open it,
    /// and only the running game's process is answered.
    [SupportedOSPlatform("windows")]
    internal sealed unsafe class BrokerServer : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint instances, uint outSize, uint inSize, uint timeout, ref SecurityAttributes sa);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ConnectNamedPipe(IntPtr pipe, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out int pid);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, int revision, out IntPtr sd, IntPtr size);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
        [StructLayout(LayoutKind.Sequential)] struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int Inherit; }

        public readonly string Name = "oni-moono-sandbox-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        readonly string sddl;
        readonly BrokerService service;
        readonly BlockLog blocks;
        readonly List<string> hello;
        readonly Steam.SteamBroker? steam;
        IntPtr child;
        int childPid;
        volatile bool stopping;
        Thread? accepting;

        public volatile bool RestartAsked;
        /// The game took the launcher's lines (`hello`, once its log is open).
        public volatile bool Greeted;
        /// PROTOTYPE: the launcher presents the game's pictures (SandboxPresent); else null.
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        public SandboxPresentServer? Present;
        public DateTime? ExitingSince;
        public string? ExitingWhy;

        public BrokerServer(string containerSid, BrokerService service, BlockLog blocks, List<string> hello, Steam.SteamBroker? steam)
        {
            var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
            // Read and write for the container (FILE_GENERIC_READ | FILE_GENERIC_WRITE without
            // FILE_APPEND_DATA, which on a pipe is the right to make another server instance of
            // it); its low integrity may write (the label).
            sddl = $"D:P(A;;GA;;;SY)(A;;GA;;;{user})(A;;0x12019b;;;{containerSid})S:(ML;;NW;;;LW)";
            this.service = service;
            this.blocks = blocks;
            this.hello = hello;
            this.steam = steam;
        }

        public void SetChild(IntPtr process, int pid)
        {
            child = process;
            childPid = pid;
            ExitingSince = null;
            if (OperatingSystem.IsWindows()) Present?.SetChild(process, pid);
        }

        IntPtr sd, firstPipe = (IntPtr)(-1);

        /// The first instance with FILE_FLAG_FIRST_PIPE_INSTANCE (no one made the name first), here
        /// so a failure is the setup's; the next one is made before a connected one is handed over,
        /// so the pipe always has an instance of this launcher's and its name never comes free for
        /// another server.
        public void Start()
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out sd, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
            firstPipe = Instance(first: true);
            if (firstPipe == (IntPtr)(-1))
            {
                int error = Marshal.GetLastPInvokeError();
                LocalFree(sd);
                throw new System.ComponentModel.Win32Exception(error, $"the launcher's pipe could not be made ({error})");
            }
            accepting = new Thread(Accept) { IsBackground = true, Name = "Sandbox broker" };
            accepting.Start();
        }

        IntPtr Instance(bool first)
        {
            var sa = new SecurityAttributes { Length = sizeof(SecurityAttributes), Descriptor = sd };
            return CreateNamedPipeW(@"\\.\pipe\" + Name, 0x3 /* DUPLEX */ | (first ? 0x00080000u /* FIRST_PIPE_INSTANCE */ : 0), 0x8 /* BYTE, WAIT, REJECT_REMOTE */,
                255, 65536, 65536, 0, ref sa);
        }

        void Accept()
        {
            var pipe = firstPipe;
            try
            {
                while (!stopping)
                {
                    if (!ConnectNamedPipe(pipe, IntPtr.Zero) && Marshal.GetLastPInvokeError() != 535 /* PIPE_CONNECTED */)
                    {
                        SandboxWindows.DisconnectNamedPipe(pipe);
                        continue;
                    }
                    if (stopping) break;
                    var next = Instance(first: false);
                    while (next == (IntPtr)(-1) && !stopping) { Thread.Sleep(100); next = Instance(first: false); }
                    var connected = pipe;
                    ThreadPool.QueueUserWorkItem(_ => Serve(connected));
                    pipe = next;
                }
            }
            finally
            {
                if (pipe != (IntPtr)(-1)) SandboxWindows.CloseHandle(pipe);
                LocalFree(sd);
            }
        }

        void Serve(IntPtr handle)
        {
            using var stream = new NamedPipeServerStream(PipeDirection.InOut, false, true, new SafePipeHandle(handle, true));
            try
            {
                if (!GetNamedPipeClientProcessId(handle, out int pid) || pid != childPid || childPid == 0) return;
                var (request, body) = BrokerProtocol.Read(stream, BrokerProtocol.MostRequestBody);
                if (TestHookSeam.BrokerOp is { } testOp && request["op"] is JsonValue o && o.TryGetValue<string>(out var opName) && testOp(opName, stream)) return;
                // Steam's calls: this connection carries them until the game closes it.
                if (request["op"]?.GetValue<string>() == "steam")
                {
                    steam?.Serve(stream);
                    return;
                }
                // PROTOTYPE (SandboxPresent): the launcher's window's events, and the presenter's calls.
                if (request["op"]?.GetValue<string>() == "present-input" && OperatingSystem.IsWindows())
                {
                    Present?.ServeInput(stream);
                    return;
                }
                if (request["op"]?.GetValue<string>() == "present-control" && OperatingSystem.IsWindows())
                {
                    Present?.ServeControl(stream);
                    return;
                }
                if (request["op"]?.GetValue<string>() == "present" && OperatingSystem.IsWindows())
                {
                    Present?.ServePresent(stream, child);
                    return;
                }
                var (answer, answerBody) = Handle(request, body);
                BrokerProtocol.Write(stream, answer, answerBody);
            }
            // Whatever the game sent: an exception left to the thread pool would end the
            // launcher, and the game with it.
            catch (Exception)
            {
            }
        }

        static JsonObject Ok() => new() { ["ok"] = true };
        static JsonObject Error(string error, string message) => new() { ["ok"] = false, ["error"] = error, ["message"] = message };

        (JsonObject, byte[]) Handle(JsonObject request, byte[] body)
        {
            switch (request["op"]?.GetValue<string>())
            {
                case "hello":
                    Greeted = true;
                    lock (hello) return (new JsonObject { ["ok"] = true, ["log"] = new JsonArray(hello.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()) }, []);
                case "http":
                    return service.Http(request, body).GetAwaiter().GetResult();
                case "open":
                    return (service.Open(request), []);
                case "folder":
                    return (service.Folder(request), []);
                case "restart":
                    RestartAsked = true;
                    return (Ok(), []);
                case var op when BrokerService.IsUpdaterOp(op):
                    return (service.Update(request), []);
                case "exiting":
                    ExitingWhy = BlockLog.Clean(request["why"] is System.Text.Json.Nodes.JsonValue why && why.TryGetValue<string>(out var w) ? w : "?", 200);
                    ExitingSince = DateTime.UtcNow;
                    return (Ok(), []);
                case "block":
                    if (request["record"] is JsonObject record) blocks.Add((JsonObject)record.DeepClone());
                    return (Ok(), []);
                case "present-window" when OperatingSystem.IsWindows():
                    return (Present?.Window(request) ?? Error("no-present", "the launcher does not present"), []);
                case "steam-hello":
                    return (steam?.Hello(child, childPid) ?? Error("no-steam", "Steam is left out of the sandbox"), []);
                default:
                    return (Error("bad-request", "unknown op"), []);
            }
        }

        public void Dispose()
        {
            stopping = true;
            try
            {
                using var poke = new NamedPipeClientStream(".", Name, PipeDirection.InOut);
                poke.Connect(500);
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { }
            accepting?.Join(2000);
        }
    }
}
