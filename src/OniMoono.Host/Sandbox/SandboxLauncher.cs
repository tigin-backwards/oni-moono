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
        string PrefsKey, string LogPath, PlayerSettings Settings, string SettingsPath, Func<string, string?> AutoHdrFor, Func<string, string> Scrub);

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
            if (policyProblem != null) LaunchStep.Log.Add($"sandbox: {policyPath} could not be read, so the sandbox is off: {policyProblem}");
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
            var decision = SandboxStart.Decide(true, o.Sandbox, policyLevel, c.Settings.Sandbox, notHere);
            bool quiet = DesktopDialog.Quiet(Environment.GetEnvironmentVariable, test: false);
            var level = decision.Level;
            string why = decision.Why;
            if (decision.PolicyChange == SandboxStart.Change.Tighten)
            {
                policy.Level = decision.Requested;
                WritePolicy(policy, policyPath);
            }
            else if (decision.PolicyChange == SandboxStart.Change.AskToLoosen)
            {
                var question = decision.Requested == SandboxLevel.Off
                    ? StartText.Text(StartText.SandboxAskOff)
                    : StartText.Text(StartText.SandboxAskLooser, StartText.SandboxLevelName(policyLevel), StartText.SandboxLevelName(decision.Requested));
                bool yes = !quiet && MessageBoxW(IntPtr.Zero, question, "Moono", 0x4 | 0x20 | 0x40000 /* YESNO, QUESTION, TOPMOST */) == 6;
                if (yes)
                {
                    policy.Level = decision.Requested;
                    WritePolicy(policy, policyPath);
                    level = decision.Requested;
                    why = $"{SandboxLevels.Name(level)}, chosen in Moono Tweaks and confirmed";
                }
                else why = $"kept {SandboxLevels.Name(level)}: {SandboxLevels.Name(decision.Requested)} lets mods do more and needs a yes, "
                           + (quiet ? $"and {DesktopDialog.NoDialogVariable}=1 shows no question" : "which was not given");
            }
            // The game's request answered: taken out of its settings file (the screen shows the
            // level the game runs at, from the hand-over).
            if (decision.TakesRequest && c.Settings.Sandbox != null)
            {
                c.Settings.Sandbox = null;
                try { c.Settings.Write(c.SettingsPath); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LaunchStep.Log.Add($"sandbox: could not write {c.SettingsPath}: {e.Message}"); }
            }
            if (level == SandboxLevel.Off)
            {
                LaunchStep.Log.Add($"sandbox: off ({why})");
                // Turned off (or the policy says off): the kept grants and the profile go, once.
                if (policy.Level == SandboxLevel.Off && File.Exists(GrantLedger.PathIn(localAppData))) RevokeAll(o.RunHome, LaunchStep.Log);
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
                AppendToLog(c.LogPath, lines.Append($"sandbox: could not be set up: {failure.Message}").Select(c.Scrub));
                bool off = !quiet && MessageBoxW(IntPtr.Zero, StartText.Text(StartText.SandboxFailed, failure.Message), "Moono", 0x4 | 0x30 | 0x40000 /* YESNO, WARNING, TOPMOST */) == 6;
                if (!off) return 2;
                policy.Level = SandboxLevel.Off;
                WritePolicy(policy, policyPath);
                c.Settings.Sandbox = null;
                try { c.Settings.Write(c.SettingsPath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                LaunchStep.Log.Add($"sandbox: off (it could not be set up and the player turned it off: {failure.Message})");
                RevokeAll(o.RunHome, LaunchStep.Log);
                return null;
            }
        }

        sealed class SetupFailed(string message) : Exception(message);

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

        /// Lines appended to Player.log (before the game opens it, or after it ended).
        static void AppendToLog(string path, IEnumerable<string> lines)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.AppendAllText(path, string.Concat(lines.Select(l => "[engine] " + l + "\n")), new UTF8Encoding(false));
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
                return Owned(c, policy, level, localAppData, lines, profileName);
            }
            finally
            {
                running.ReleaseMutex();
            }
        }

        static int Owned(LaunchContext c, SandboxPolicy policy, SandboxLevel level, string localAppData, List<string> lines, string profileName)
        {
            var o = c.Options;
            string sid;
            try { sid = SandboxWindows.Profile(profileName, "Moono sandbox"); }
            catch (Win32Exception e) { throw new SetupFailed(e.Message); }
            var sidBytes = Sids.Parse(sid);
            var capabilities = SandboxPlan.CapabilitiesFor(level);
            lines.Add($"sandbox: AppContainer {profileName}, {sid}, LPAC, capabilities {string.Join(", ", capabilities)}, no child processes, job UI limits 0x{SandboxPlan.UiLimits:x}");

            var ledgerPath = GrantLedger.PathIn(localAppData);
            var earlier = GrantLedger.Read(ledgerPath);

            // The folders, as the game finds them outside the sandbox.
            var playerDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            var exe = Path.Combine(playerDir, "OniMoono.exe");
            if (!File.Exists(exe)) throw new SetupFailed($"{exe} is missing");
            string documents = o.RunHome != null ? Path.Combine(Path.GetFullPath(o.RunHome), "Documents") : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string localLow = o.RunHome != null ? Path.Combine(Path.GetFullPath(o.RunHome), "AppData", "LocalLow") : WindowsFolders.LocalAppDataLow();
            string gameDocuments = Path.Combine(documents, "Klei", "OxygenNotIncluded");
            string gameLocalLow = Path.GetFullPath(c.PersistentDataPath);
            Directory.CreateDirectory(gameDocuments);
            Directory.CreateDirectory(gameLocalLow);
            try { SandboxWindows.CreateKey(c.PrefsKey); }
            catch (Win32Exception e) { throw new SetupFailed(e.Message); }
            string gameDir = Path.GetFullPath(c.GameDir);
            string? workshop = Path.GetFullPath(Path.Combine(gameDir, "..", "..", "workshop", "content", "457140"));
            if (!Directory.Exists(workshop)) workshop = null;

            // Steam: its process, when it runs (else the game runs without it).
            int steamPid = 0;
            string? steamClient = null;
            if (Environment.GetEnvironmentVariable("ONI_MOONO_SANDBOX_NO_STEAM") == "1") lines.Add("sandbox: Steam left out (ONI_MOONO_SANDBOX_NO_STEAM=1); the game runs without Steam");
            else if (int.TryParse(SandboxWindows.ReadValue(@"Software\Valve\Steam\ActiveProcess", "pid"), out int pid) && pid != 0
                     && SandboxWindows.ImageOf(pid) is { } image && Path.GetFileName(image).Equals("steam.exe", StringComparison.OrdinalIgnoreCase))
            {
                steamPid = pid;
                steamClient = SandboxWindows.ReadValue(@"Software\Valve\Steam\ActiveProcess", "SteamClientDll64");
                if (steamClient == null || !File.Exists(steamClient)) { steamPid = 0; steamClient = null; lines.Add("sandbox: Steam's client library was not found; the game runs without Steam"); }
            }
            else lines.Add("sandbox: Steam isn't running; the game runs without Steam");

            // A test run's own folders: its run home (the audio capture, logs, captures), and the
            // folders of --native-override libraries (the offline Steam double).
            var extra = new List<(string, bool, string)>();
            if (o.RunHome != null) extra.Add((Path.GetFullPath(o.RunHome), true, "the test run's run home (read, write)"));
            foreach (var (name, path) in o.NativeOverrides)
                if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder && !extra.Any(e => e.Item1 == folder)) extra.Add((folder, false, $"--native-override {name}'s folder (read)"));
            int session = SandboxWindows.Session();
            var plan = SandboxPlan.Make(new SandboxInputs(playerDir, gameDir, workshop, gameDocuments, gameLocalLow, c.PrefsKey, steamPid, session,
                policy.Folders, ReadableThrough, folder => ProgramFiles.FirstIn(folder), extra));
            // What an earlier start left that this one doesn't keep: a run's grants (its launcher
            // died before its revoke), kept folders the plan no longer has.
            foreach (var (g, oldSid) in GrantLedger.Stale(earlier, sid, plan.Grants))
                lines.Add("sandbox: revoked an earlier start's " + Revoke(g, Sids.Parse(oldSid)));
            var kept = plan.Grants.Where(g => g.Kept).ToList();
            new GrantLedger(sid, kept, plan.Grants.Where(g => !g.Kept).ToList()).Write(ledgerPath);
            var made = new List<Grant>();
            int keptAlready = 0, granted = 0;
            var linkHandles = new List<IntPtr>();
            IntPtr steamProcess = IntPtr.Zero;
            var blockLog = new BlockLog(BlockLog.PathIn(localAppData));
            BrokerServer? server = null;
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
                        if (!g.Steam) throw new SetupFailed($"{g.Kind.ToString().ToLowerInvariant()} {(g.Kind == GrantKind.Key ? @"HKEY_CURRENT_USER\" : "")}{g.Target} could not be shared with the sandbox: {e.Message}");
                        lines.Add($"sandbox blocked: steam {g.Target}: could not be shared ({e.Message}); the game runs without Steam");
                        steamPid = 0;
                    }
                }
                if (steamPid == 0)
                    foreach (var g in made.Where(g => g.Steam).ToList()) { lines.Add("sandbox: took back " + Revoke(g, sidBytes)); made.Remove(g); }
                foreach (var r in plan.AlreadyReadable) lines.Add($"sandbox: no grant needed: {r} (every LPAC process may read it)");
                foreach (var r in plan.Refused) lines.Add("sandbox: refused: " + r);
                lines.Add($"sandbox: {granted} grants made in {timer.ElapsedMilliseconds} ms, {keptAlready} kept from an earlier start");
                if (steamPid != 0)
                {
                    steamProcess = SandboxWindows.OpenProcess(0x40 /* PROCESS_DUP_HANDLE */, false, steamPid);
                    if (steamProcess == IntPtr.Zero)
                    {
                        lines.Add($"sandbox blocked: steam steam.exe: the launcher could not open it ({Marshal.GetLastPInvokeError()}); the game runs without Steam");
                        steamPid = 0;
                    }
                }
                // Auto HDR's registry entries, which the game can't write from the sandbox.
                if (c.AutoHdrFor(exe) is { } autoHdr) lines.Add(autoHdr + " (by the launcher)");
                var caps = capabilities.Select(SandboxWindows.CapabilitySid).ToList();
                var service = new BrokerService(BrokerService.NetworkHandler(), () => policy.FetchEntries(level), () => policy.OpenEntries(level), blockLog,
                    line => { lock (launcherLog) if (launcherLog.Count < 500) launcherLog.Add(line); });
                // "Open folder": the game's own folders, in Explorer (FolderOpening).
                service.Folders = new FolderOpening(new[] { gameDocuments, gameLocalLow, gameDir, workshop }.OfType<string>()) { Open = SandboxExplorer.Open };
                if (!SandboxExplorer.Shown)
                {
                    service.OpenPage = url => { lock (launcherLog) launcherLog.Add($"sandbox: (test run, ONI_MOONO_SANDBOX_NO_OPEN=1: not shown) {url}"); };
                    lines.Add("sandbox: test run (ONI_MOONO_SANDBOX_NO_OPEN=1): pages and folders are checked, not shown");
                }
                server = new BrokerServer(sid, service, blockLog, lines, steamProcess);
                server.Start();
                lines.Add(level == SandboxLevel.Relaxed
                    ? $"sandbox: relaxed: the game reaches the internet itself (internetClient); opens {string.Join(", ", policy.OpenEntries(level))} in the browser (policy {SandboxPolicy.PathIn(localAppData)})"
                    : $"sandbox: the game reaches {string.Join(", ", policy.FetchEntries(level))} through the launcher; opens {string.Join(", ", policy.OpenEntries(level))} in the browser (policy {SandboxPolicy.PathIn(localAppData)})");
                lines.Add($"sandbox: blocks are recorded in {BlockLog.PathIn(localAppData)}");

                var handover = new SandboxChild.Handover(server.Name, gameDir, documents, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), localLow, c.PrefsKey,
                    steamPid, steamPid != 0 ? steamClient : null, BlockLog.PathIn(localAppData), playerDir, OniMoono.Host.Install.VersionedStart.UpdatesFrom,
                    SandboxLevels.Name(level),
                    plan.Grants.Where(g => g.Kind == GrantKind.Folder && g.Access == SandboxPlan.Modify).Select(g => g.Target).ToArray(),
                    plan.Grants.Where(g => g.Kind == GrantKind.Folder).Select(g => g.Target).Concat(plan.AlreadyReadable).ToArray());
                var commandLine = SandboxWindows.Quote(exe) + string.Concat(c.Args.Select(a => " " + SandboxWindows.Quote(a)));
                for (int start = 0; ; start++)
                {
                    try
                    {
                        code = RunOnce(exe, commandLine, playerDir, sid, caps, handover, plan, session, server, steamPid, linkHandles, launcherLog, first: start == 0);
                    }
                    catch (SetupFailed e) when (start > 0)
                    {
                        lock (launcherLog) launcherLog.Add($"sandbox: the restart failed: {e.Message}");
                        break;
                    }
                    if (!server.RestartAsked || start >= MostRestarts) break;
                    server.RestartAsked = false;
                    lock (launcherLog) launcherLog.Add($"sandbox: the game exited with {code} and asked to restart; starting it again");
                    AppendToLog(c.LogPath, TakeLines(launcherLog).Select(c.Scrub));
                }
                return code;
            }
            finally
            {
                server?.Dispose();
                foreach (var h in linkHandles) SandboxWindows.CloseHandle(h);
                if (steamProcess != IntPtr.Zero) SandboxWindows.CloseHandle(steamProcess);
                var end = new List<string>(TakeLines(launcherLog));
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

        static int RunOnce(string exe, string commandLine, string playerDir, string sid, List<byte[]> caps, SandboxChild.Handover handover, SandboxPlan plan,
            int session, BrokerServer server, int steamPid, List<IntPtr> linkHandles, List<string> log, bool first)
        {
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry e in Environment.GetEnvironmentVariables()) env[(string)e.Key] = (string)e.Value!;
            env.Remove("ONI_MOONO_STDERR");
            env[SandboxChild.Variable] = handover.ToJson();
            env["ONI_MOONO_LOCALLOW"] = handover.LocalLow;
            // A restart test's (TestAppRestart) for the first start only, as the Restarter's start
            // goes without it.
            if (first && TestAppRestart.At >= 0) env["ONI_TEST_APP_RESTART"] = TestAppRestart.Value;

            // The crash watcher's record and pipes, made here for the game (crash.c).
            var main = NativeLibrary.GetMainProgramHandle();
            bool watcher = NativeLibrary.TryGetExport(main, "moono_crash_child_prepare", out var prepareAt) & NativeLibrary.TryGetExport(main, "moono_crash_child_watch", out var watchAt);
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
                foreach (var h in linkHandles) SandboxWindows.CloseHandle(h);
                linkHandles.Clear();
                foreach (var link in plan.Links.Where(_ => steamPid != 0))
                {
                    try { linkHandles.Add(SandboxWindows.Link(session, sid, link.Name, link.Target)); }
                    catch (Win32Exception e) { lock (log) log.Add($"sandbox blocked: steam {link.Name}: {e.Message}; Steam may not connect"); }
                }
                bool watching = false;
                if (watcher)
                    fixed (char* e = exe + "\0")
                        watching = ((delegate* unmanaged<IntPtr, char*, int>)watchAt)(pi.Process, e) != 0;
                lock (log) log.Add(watching ? $"sandbox: the crash watcher runs outside the sandbox for process {pi.Pid}" : "sandbox: no crash watcher (OniMoono.exe has no moono_crash_child_watch)");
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
        readonly IntPtr steamProcess;
        IntPtr child;
        int childPid;
        volatile bool stopping;
        Thread? accepting;

        public volatile bool RestartAsked;
        public DateTime? ExitingSince;
        public string? ExitingWhy;

        public BrokerServer(string containerSid, BrokerService service, BlockLog blocks, List<string> hello, IntPtr steamProcess)
        {
            var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
            // Read and write for the container (FILE_GENERIC_READ | FILE_GENERIC_WRITE); its low
            // integrity may write (the label).
            sddl = $"D:P(A;;GA;;;SY)(A;;GA;;;{user})(A;;0x12019f;;;{containerSid})S:(ML;;NW;;;LW)";
            this.service = service;
            this.blocks = blocks;
            this.hello = hello;
            this.steamProcess = steamProcess;
        }

        public void SetChild(IntPtr process, int pid)
        {
            child = process;
            childPid = pid;
            ExitingSince = null;
        }

        public void Start()
        {
            accepting = new Thread(Accept) { IsBackground = true, Name = "Sandbox broker" };
            accepting.Start();
        }

        void Accept()
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out var sd, IntPtr.Zero)) return;
            try
            {
                while (!stopping)
                {
                    var sa = new SecurityAttributes { Length = sizeof(SecurityAttributes), Descriptor = sd };
                    var pipe = CreateNamedPipeW(@"\\.\pipe\" + Name, 0x3 /* DUPLEX */, 0x8 /* BYTE, WAIT, REJECT_REMOTE */, 255, 65536, 65536, 0, ref sa);
                    if (pipe == (IntPtr)(-1)) { Thread.Sleep(100); continue; }
                    if (!ConnectNamedPipe(pipe, IntPtr.Zero) && Marshal.GetLastPInvokeError() != 535 /* PIPE_CONNECTED */)
                    {
                        SandboxWindows.CloseHandle(pipe);
                        continue;
                    }
                    if (stopping) { SandboxWindows.CloseHandle(pipe); break; }
                    ThreadPool.QueueUserWorkItem(_ => Serve(pipe));
                }
            }
            finally
            {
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
                var (answer, answerBody) = Handle(request, body);
                BrokerProtocol.Write(stream, answer, answerBody);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or FormatException or ObjectDisposedException)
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
                case "exiting":
                    ExitingWhy = request["why"]?.GetValue<string>() ?? "?";
                    ExitingSince = DateTime.UtcNow;
                    return (Ok(), []);
                case "block":
                    if (request["record"] is JsonObject record) blocks.Add((JsonObject)record.DeepClone());
                    return (Ok(), []);
                case "dup":
                    return (Dup(request), []);
                default:
                    return (Error("bad-request", "unknown op"), []);
            }
        }

        /// One of the game's handles into Steam, for Steam's client (SandboxSteam): only from the
        /// game, only into steam.exe, only with the access Steam's client asks for.
        JsonObject Dup(JsonObject request)
        {
            if (steamProcess == IntPtr.Zero) return Error("no-steam", "Steam is not shared with the sandbox");
            uint access = request["access"]?.GetValue<uint>() ?? 0;
            uint options = request["options"]?.GetValue<uint>() ?? 0;
            if (options != 0 || Array.IndexOf(SandboxSteam.DupAccess, access) < 0) return Error("refused", $"access 0x{access:x}, options {options}: not what Steam's client asks for");
            var source = (IntPtr)(request["handle"]?.GetValue<long>() ?? 0);
            if (!SandboxWindows.DuplicateHandle(child, source, steamProcess, out var target, access, false, 0))
            {
                var answer = Error("dup", "DuplicateHandle failed");
                answer["error-code"] = Marshal.GetLastPInvokeError();
                return answer;
            }
            var ok = Ok();
            ok["handle"] = target.ToInt64();
            return ok;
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
