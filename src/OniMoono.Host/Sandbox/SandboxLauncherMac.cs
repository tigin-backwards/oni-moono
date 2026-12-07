#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using OniMoono.Host.Launch;

namespace OniMoono.Host.Sandbox
{
    /// The launcher on macOS (docs/SANDBOX.md, "macOS"): this process, outside the sandbox,
    /// decides the level (the policy file, `--sandbox`, the game's request, as on Windows),
    /// writes the game's Seatbelt profile (MacProfile) and starts the game with it: the same
    /// executable, its responsibility disclaimed, which applies the profile to itself first thing
    /// (SandboxChild) after quarantining what it writes. It serves the game's socket (the
    /// network broker, pages, folders, restarts, the block log), checks that the game's process
    /// is sandboxed (sandbox_check) and ends it otherwise. The crash watcher is the game's own
    /// (crash_mac.c: the process this one starts is the watcher, which starts the game), so it
    /// runs outside the sandbox, as on Windows.
    [SupportedOSPlatform("macos")]
    internal static class SandboxLauncherMac
    {
        public const string ProfileVariable = "ONI_MOONO_SANDBOX_PROFILE";
        static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(30);
        /// How long a game process may run before its profile must be on.
        static readonly TimeSpan SandboxDeadline = TimeSpan.FromSeconds(20);
        const string DefaultBundleId = "io.github.tigin-backwards.OniMoono";

        /// ~/Library/Application Support (a test run's in its run home): the policy's folder is
        /// oni-moono/sandbox there.
        public static string SupportFolder(string? runHome) =>
            Path.Combine(runHome != null ? Path.GetFullPath(runHome) : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support");

        /// Null: go on in this process (no sandbox); else the exit code of the game it ran.
        public static int? Run(LaunchContext c)
        {
            var o = c.Options;
            var support = SupportFolder(o.RunHome);
            var policyPath = SandboxPolicy.PathIn(support);
            var policy = SandboxPolicy.Read(policyPath, out var policyProblem);
            if (policyProblem != null) LaunchStep.Log.Add($"sandbox: {policyPath} could not be read, so the sandbox is off: {policyProblem}");
            string? notHere = o.Headless || o.BatchMode ? "a headless run"
                : o.CheckTypes || o.CheckTweaks != null || o.CheckAssets || o.CheckBind || o.CheckShaders || o.CheckNatives || o.DumpShader != null || o.DumpScript != null || o.DeviceScenes != null ? "a check run"
                : o.TestNativeCrash != null && o.TestNativeCrashFrame < 0 ? "a native crash test before the game"
                : null;
            var policyLevel = policyProblem == null ? policy.Level : SandboxLevel.Off;
            if (policy.Migrated && policyProblem == null) WritePolicy(policy, policyPath);
            var dialog = new DesktopDialog();
            bool quiet = DesktopDialog.Quiet(Environment.GetEnvironmentVariable, test: false);
            // A level on trial (SandboxProbation): the player's No at the menu goes back; a trial
            // that ended before the answer is asked about again, and only a Yes goes back.
            if (o.Sandbox == null && notHere == null && policyProblem == null)
            {
                SandboxLevel? back = null;
                bool changed = false;
                if (SandboxProbation.RevertAtStart(policy) is { } asked)
                {
                    back = asked;
                    changed = true;
                    LaunchStep.Log.Add($"sandbox: back to {SandboxLevels.Name(asked)}, as the player asked when the game reached its menu last time");
                }
                else if (SandboxProbation.Unfinished(policy))
                {
                    var (trial, previous) = (policy.Level, policy.Previous);
                    // Only Yes goes back; No, a closed dialog, none shown and a test run keep the level.
                    bool goBack = !quiet && dialog.Ask((previous == SandboxLevel.Off
                            ? StartText.TextWithEnglish(StartText.SandboxUnfinishedOff, [StartText.SandboxLevelName(trial)], [SandboxLevels.Name(trial)])
                            : StartText.TextWithEnglish(StartText.SandboxUnfinished, [StartText.SandboxLevelName(trial), StartText.SandboxLevelName(previous)], [SandboxLevels.Name(trial), SandboxLevels.Name(previous)]))
                            + "\n\n" + StartText.TextWithEnglish(StartText.SandboxModCanAsk, []) + ModsChanged(support, c.PersistentDataPath, c.GameDir),
                        warning: false, test: false) == true;
                    if (goBack) LaunchStep.Log.AddRange(ModsManifest.Seen(support));
                    SandboxProbation.AnswerUnfinished(policy, goBack);
                    changed = true;
                    if (goBack) back = previous;
                    LaunchStep.Log.Add(goBack
                        ? $"sandbox: the game didn't reach the main menu in the sandbox last time; back to {SandboxLevels.Name(previous)}, as the player said"
                        : $"sandbox: the game didn't reach the main menu in the sandbox last time; {SandboxLevels.Name(trial)} kept and on trial again{(quiet ? $" ({DesktopDialog.NoDialogVariable}=1: kept)" : "")}");
                }
                if (changed)
                {
                    WritePolicy(policy, policyPath);
                    policyLevel = policy.Level;
                }
                // Gone back: the settings file's request (the game writes its level back there)
                // would only turn the trial on again, so it is taken out.
                if (back != null && c.Settings.Sandbox != null)
                {
                    c.Settings.Sandbox = null;
                    WriteSettings(c);
                }
            }
            var decision = SandboxStart.Decide(true, o.Sandbox, policyLevel, c.Settings.Sandbox, notHere);
            var level = decision.Level;
            string why = decision.Why;
            if (decision.PolicyChange == SandboxStart.Change.Tighten)
            {
                SandboxProbation.Begin(policy, policyLevel);
                policy.Level = decision.Requested;
                WritePolicy(policy, policyPath);
            }
            else if (decision.PolicyChange == SandboxStart.Change.AskToLoosen)
            {
                var question = (decision.Requested == SandboxLevel.Off
                    ? StartText.TextWithEnglish(StartText.SandboxAskOff, [])
                    : StartText.TextWithEnglish(StartText.SandboxAskLooser, [StartText.SandboxLevelName(policyLevel), StartText.SandboxLevelName(decision.Requested)],
                        [SandboxLevels.Name(policyLevel), SandboxLevels.Name(decision.Requested)]))
                    + ModsChanged(support, c.PersistentDataPath, c.GameDir);
                if (dialog.Ask(question, warning: true, test: false) == true)
                {
                    LaunchStep.Log.AddRange(ModsManifest.Seen(support));
                    SandboxProbation.End(policy);
                    policy.Level = decision.Requested;
                    WritePolicy(policy, policyPath);
                    level = decision.Requested;
                    why = $"{SandboxLevels.Name(level)}, chosen in Moono Tweaks and confirmed";
                }
                else why = $"kept {SandboxLevels.Name(level)}: {SandboxLevels.Name(decision.Requested)} lets mods do more and needs a yes, "
                           + (quiet ? $"and {DesktopDialog.NoDialogVariable}=1 shows no question" : "which was not given");
            }
            if (decision.TakesRequest && c.Settings.Sandbox != null)
            {
                c.Settings.Sandbox = null;
                WriteSettings(c);
            }
            if (level == SandboxLevel.Off)
            {
                LaunchStep.Log.Add($"sandbox: off ({why})");
                return null;
            }
            var lines = new List<string>(LaunchStep.Log) { $"sandbox: {SandboxLevels.Name(level)} ({why}); the launcher is process {Environment.ProcessId}" };
            try
            {
                return Launch(c, policy, level, support, lines, quiet, fromPolicy: o.Sandbox == null);
            }
            catch (Exception e) when (!started && e is SetupFailed or IOException or UnauthorizedAccessException or Win32Exception or FormatException or InvalidOperationException or SocketException)
            {
                foreach (var line in lines) Console.Error.WriteLine(line);
                Console.Error.WriteLine("sandbox: could not be set up: " + e.Message);
                AppendToLog(c.LogPath, lines.Append($"sandbox: could not be set up: {e.Message}").Select(c.Scrub));
                // Never a silent start without it: the player turned it on to be safe.
                if (dialog.Ask(StartText.TextWithEnglish(StartText.SandboxFailed, [e.Message]), warning: true, test: false) != true) return 2;
                policy.Level = SandboxLevel.Off;
                WritePolicy(policy, policyPath);
                c.Settings.Sandbox = null;
                WriteSettings(c);
                LaunchStep.Log.Add($"sandbox: off (it could not be set up and the player turned it off: {e.Message})");
                return null;
            }
        }

        sealed class SetupFailed(string message) : Exception(message);

        /// The game was started once: a failure after that is no setup failure.
        static bool started;

        /// What sandboxed runs changed in the mods folder that will run without the sandbox, for a
        /// question that lowers the level (ModsManifest.Question), each logged to `log` (the
        /// start's log by default). The mods folder is Util.RootFolder's on macOS: the persistent
        /// data folder's.
        static string ModsChanged(string support, string persistentDataPath, string gameDir, List<string>? log = null)
        {
            var workshop = WorkshopContent(gameDir);
            return ModsManifest.Question(support, Path.Combine(Path.GetFullPath(persistentDataPath), "mods"),
                rel => workshop != null ? Path.Combine(workshop, rel) : null, log ?? LaunchStep.Log);
        }

        /// Steam's downloads of the game's Workshop items (steamapps/workshop/content/457140 beside
        /// the game's app), or null.
        static string? WorkshopContent(string gameDir)
        {
            var common = Path.TrimEndingDirectorySeparator(gameDir);
            if (common.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) common = Path.GetDirectoryName(common)!;
            var folder = Path.GetFullPath(Path.Combine(common, "..", "..", "workshop", "content", "457140"));
            return Directory.Exists(folder) ? folder : null;
        }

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

        [DllImport("libc", SetLastError = true)] static extern int open(string path, int flags);

        /// Appends the launcher's lines to Player.log, which is in the game's folder: a link, a
        /// named pipe or anything else the game put at its path is removed, never followed (this
        /// process runs outside the sandbox: a link would have it write any file of the user's),
        /// and each line stays one line (the game names part of some of them).
        static void AppendToLog(string path, IEnumerable<string> lines)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var text = Encoding.UTF8.GetBytes(string.Concat(lines.Select(l => "[engine] " + OneLine(l) + "\n")));
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    // O_WRONLY | O_APPEND | O_NOFOLLOW | O_NONBLOCK (a pipe without a reader fails) | O_CLOEXEC
                    int fd = open(path, 0x1 | 0x8 | 0x100 | 0x4 | 0x1000000);
                    if (fd >= 0)
                    {
                        using var handle = new Microsoft.Win32.SafeHandles.SafeFileHandle(fd, ownsHandle: true);
                        RandomAccess.Write(handle, text, RandomAccess.GetLength(handle));
                        return;
                    }
                    else if (Marshal.GetLastPInvokeError() == 2 /* ENOENT */)
                    {
                        try { new FileStream(path, FileMode.CreateNew, FileAccess.Write).Dispose(); } catch (IOException) { }
                        continue;
                    }
                    // A link (ELOOP), a pipe without a reader (ENXIO), a socket: removed, then a file.
                    File.Delete(path);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        /// Control characters (a new line among them) as spaces.
        internal static string OneLine(string line) => BlockLog.OneLine(line);

        /// The settings file written by the launcher, which runs outside the sandbox: only when no
        /// folder from the game's folder down to it is a link (the game could make one), and through
        /// a temporary file made new (PlayerSettings.Write).
        static void WriteSettings(LaunchContext c)
        {
            if (GrantedPaths.Check(Path.GetFullPath(c.SettingsPath), [Path.TrimEndingDirectorySeparator(Path.GetFullPath(c.PersistentDataPath))]) is { Full: null, Why: var why })
            {
                LaunchStep.Log.Add($"sandbox: {c.SettingsPath} not written: {why}");
                return;
            }
            try { c.Settings.Write(c.SettingsPath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LaunchStep.Log.Add($"sandbox: could not write {c.SettingsPath}: {e.Message}"); }
        }

        /// A folder made if missing, then its real path (links resolved: what the profile matches).
        static string Made(string path)
        {
            Directory.CreateDirectory(path);
            return SandboxMac.RealPath(path);
        }

        /// A private folder (mode 700) made if missing.
        static string Private(string path)
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return SandboxMac.RealPath(path);
        }

        /// The app bundle's identifier (its Info.plist's CFBundleIdentifier) when this runs from
        /// one, else Moono's.
        static string BundleId(string exe)
        {
            var macos = Path.GetDirectoryName(exe);
            var plist = macos != null ? Path.Combine(Path.GetDirectoryName(macos)!, "Info.plist") : null;
            try
            {
                if (plist != null && File.Exists(plist)
                    && Regex.Match(File.ReadAllText(plist), @"<key>CFBundleIdentifier</key>\s*<string>([^<]+)</string>") is { Success: true } m)
                    return m.Groups[1].Value;
            }
            catch (IOException) { }
            return DefaultBundleId;
        }

        static int Launch(LaunchContext c, SandboxPolicy policy, SandboxLevel level, string support, List<string> lines, bool quiet, bool fromPolicy)
        {
            var o = c.Options;
            var sandboxFolder = SandboxPolicy.FolderIn(support);
            Directory.CreateDirectory(sandboxFolder);
            FileStream running;
            try
            {
                running = new FileStream(Path.Combine(sandboxFolder, "running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                if (!quiet) new DesktopDialog().Tell(StartText.Text(StartText.SandboxRunning), error: false, test: false);
                Console.Error.WriteLine("sandbox: Moono already runs in this sandbox");
                return 2;
            }
            using (running)
                return Owned(c, policy, level, support, lines, quiet, fromPolicy);
        }

        static int Owned(LaunchContext c, SandboxPolicy policy, SandboxLevel level, string support, List<string> lines, bool quiet, bool fromPolicy)
        {
            var o = c.Options;
            var home = SandboxMac.RealPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var exe = Environment.ProcessPath ?? throw new SetupFailed("this process has no executable path");
            var playerDir = SandboxMac.RealPath(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
            var gameDir = SandboxMac.RealPath(c.GameDir);
            // The folders shared for writing are never a link: one could have been made by a mod
            // in an earlier sandboxed start, and the profile would follow it.
            var dataAsGiven = Path.TrimEndingDirectorySeparator(Path.GetFullPath(c.PersistentDataPath));
            var logsAsGiven = Path.GetDirectoryName(Path.GetFullPath(c.LogPath))!;
            foreach (var folder in new[] { dataAsGiven, logsAsGiven })
                if (new DirectoryInfo(folder) is { Exists: true, LinkTarget: not null })
                    throw new SetupFailed($"{folder} is a link, and the sandbox shares no folder through one");
            var data = Made(dataAsGiven);
            var logs = Made(logsAsGiven);
            var temp = Private(Path.Combine(Path.GetTempPath(), "oni-moono-sandbox"));
            var libraries = Private(Path.Combine(Path.GetTempPath(), "oni-moono-sandbox-libraries"));
            var brokerFolder = Private(Path.Combine(Path.GetTempPath(), "oni-moono-broker-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8))));
            var socket = Path.Combine(brokerFolder, "s");
            var cache = SandboxMac.RealPath(SandboxMac.UserCacheDir());
            var userTemp = SandboxMac.RealPath(SandboxMac.UserTempDir());
            var bundleId = BundleId(exe);

            // The Workshop's downloads beside the game's folder (mods). Steam's client runs in the
            // broker below, outside the sandbox: the profile has nothing of Steam's.
            string? workshop = null;
            {
                var common = gameDir.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(gameDir)! : gameDir;
                var item = Path.GetFullPath(Path.Combine(common, "..", "..", "workshop", "content", "457140"));
                if (Directory.Exists(item)) workshop = SandboxMac.RealPath(item);
            }

            // A test run's own folders: its run home (read, write), and the folders of
            // --native-override libraries (the offline Steam double).
            var extra = new List<(string, bool, string)>();
            if (o.RunHome != null) extra.Add((Made(o.RunHome), true, "the test run's run home (read, write)"));
            foreach (var (name, path) in o.NativeOverrides)
                if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder && Directory.Exists(folder) && SandboxMac.RealPath(folder) is var real && !extra.Any(e => e.Item1 == real))
                    extra.Add((real, false, $"--native-override {name}'s folder (read)"));
            var folders = new List<PolicyFolder>();
            foreach (var f in policy.Folders)
            {
                if (!Directory.Exists(f.Path)) { lines.Add($"sandbox: the policy's folder {f.Path} doesn't exist; left out"); continue; }
                var real = SandboxMac.RealPath(f.Path);
                if (f.Write && MacProfile.FirstProgramIn(real) is { } program)
                {
                    lines.Add($"sandbox: refused: writing to {real}: it holds a program ({program}), so it is shared to read only");
                    folders.Add(new PolicyFolder(real, false));
                }
                else folders.Add(new PolicyFolder(real, f.Write));
            }
            // Links in the game's folder out of it (saves moved to another drive): their targets,
            // found again at each start (SandboxLinks; the profile refuses the game a link).
            var links = SandboxLinks.Find(new SandboxLinks.Inputs([data], IgnoreCase: true, SandboxLinks.RealPath));
            lines.AddRange(SandboxLinks.Lines(links));
            folders.AddRange(SandboxLinks.Grants(links, ignoreCase: true).Select(target => new PolicyFolder(target, true)));
            var prefs = c.PrefsKey;
            var inputs = new MacProfileInputs(home, playerDir, gameDir, data, logs, temp, libraries, cache, userTemp, bundleId, prefs, level, socket,
                workshop, folders, extra);
            var (profile, parameters) = MacProfile.Make(inputs);
            lines.Add($"sandbox: Seatbelt profile ({profile.Length} characters): player {playerDir}, game {gameDir}, read and write {data}, {logs}, {temp}"
                      + (workshop != null ? $"; Workshop {workshop}" : ""));
            foreach (var f in folders) lines.Add($"sandbox: the policy's folder {f.Path} ({(f.Write ? "read, write" : "read")})");

            var blockLog = new BlockLog(BlockLog.PathIn(support));
            var launcherLog = new List<string>();
            var service = new BrokerService(BrokerService.NetworkHandler(), () => policy.FetchEntries(level), () => policy.OpenEntries(level), blockLog,
                line => { lock (launcherLog) if (launcherLog.Count < 500) launcherLog.Add(line); });
            service.Updater = OniMoono.Host.Install.UpdaterService.ForThisProcess(line => { lock (launcherLog) launcherLog.Add(line); });
            service.OpenPage = url => Process.Start(new ProcessStartInfo("/usr/bin/open", [url]) { UseShellExecute = false })?.Dispose();
            // Finder reveals what it is given (`open -R`), which never starts it: `open FOLDER` would
            // start an app the game put at the folder's path after the check (FolderOpening.RevealTarget).
            service.FolderOpener = "Finder";
            // The game's refused paths in its folder (WriteDenied): the game starts no dialog program.
            service.GameFolder = data;
            service.Links = SandboxLinks.ByLink(links);
            service.Tell = message => new DesktopDialog().Tell(message, error: true, test: false);
            service.Folders = new FolderOpening(new[] { data, logs, gameDir, workshop }.OfType<string>())
            {
                Open = (folder, item, _) => Process.Start(new ProcessStartInfo("/usr/bin/open", ["-R", FolderOpening.RevealTarget(folder, item)]) { UseShellExecute = false })?.Dispose(),
            };
            if (Environment.GetEnvironmentVariable("ONI_MOONO_SANDBOX_NO_OPEN") == "1")
            {
                service.OpenPage = url => { lock (launcherLog) launcherLog.Add($"sandbox: (test run, ONI_MOONO_SANDBOX_NO_OPEN=1: not shown) {url}"); };
                service.Folders.Open = (folder, item, _) => { lock (launcherLog) launcherLog.Add($"sandbox: (test run, ONI_MOONO_SANDBOX_NO_OPEN=1: not shown) {item ?? folder}"); };
                lines.Add("sandbox: test run (ONI_MOONO_SANDBOX_NO_OPEN=1): pages and folders are checked, not shown");
            }
            lines.Add(level == SandboxLevel.Relaxed
                ? $"sandbox: relaxed: the game reaches the internet itself (not this machine's ports); opens {string.Join(", ", policy.OpenEntries(level))} in the browser (policy {SandboxPolicy.PathIn(support)})"
                : $"sandbox: the game reaches {string.Join(", ", policy.FetchEntries(level))} through the launcher; opens {string.Join(", ", policy.OpenEntries(level))} in the browser (policy {SandboxPolicy.PathIn(support)})");
            lines.Add($"sandbox: blocks are recorded in {BlockLog.PathIn(support)}");

            // Steam (docs/SANDBOX.md, "Steam"): Valve's library started here, in the broker; the
            // game binds Moono's stand-in. Steam writes only into the game's folders, reads only
            // from those shared with it.
            var writable = new[] { data, logs, temp }.Concat(folders.Where(f => f.Write).Select(f => f.Path)).Concat(extra.Where(e => e.Item2).Select(e => e.Item1)).ToArray();
            var readable = new[] { data, logs, temp, gameDir, playerDir }.Concat(workshop != null ? [workshop] : []).Concat(folders.Select(f => f.Path)).Concat(extra.Select(e => e.Item1)).ToArray();
            Steam.SteamBroker? steam = null;
            if (Environment.GetEnvironmentVariable("ONI_MOONO_SANDBOX_NO_STEAM") == "1") lines.Add("sandbox: Steam left out (ONI_MOONO_SANDBOX_NO_STEAM=1); the game runs without Steam");
            else steam = Steam.SteamBroker.Start(o.NativeOverrides, policy, level, c.DataDir, workshop, writable, readable,
                Path.Combine(SandboxPolicy.FolderIn(support), "steam-downloads"), lines, launcherLog, brokerFolder);
            var server = new UnixBrokerServer(socket, service, blockLog, lines, exe, line => { lock (launcherLog) launcherLog.Add(line); });
            // The launcher presents the game's pictures (SandboxPresent), unless turned off; its
            // window needs the main thread, which MainDispatcher gives it (Program).
            string? notPresenting = SandboxPresent.WhyNot(o, c.Settings);
            if (notPresenting != null || !OniMoono.Desktop.Gl.MainDispatcher.Active)
            {
                lines.Add($"sandbox: the game presents its pictures itself ({notPresenting ?? "the launcher's main thread is not free for a window"}); Steam's overlay isn't available in the sandbox");
                Environment.SetEnvironmentVariable(SandboxPresent.Variable, null);
            }
            else
            {
                server.Present = new SandboxPresentServer(o.NoFocus, line => { lock (launcherLog) if (launcherLog.Count < 500) launcherLog.Add(line); }) { PrivateFolder = brokerFolder };
                lines.Add("sandbox: the launcher presents the game's pictures in its own window, where Steam's overlay draws (--sandbox-present-game: the game presents them itself)");
                Environment.SetEnvironmentVariable(SandboxPresent.Variable, "launcher");
            }
            server.Libraries = libraries;
            server.SteamBroker = steam;
            server.Start();
            var handover = new SandboxChild.Handover(socket, gameDir, Path.Combine(home, "Documents"), home, data, prefs, BlockLog.PathIn(support), playerDir,
                OniMoono.Host.Install.VersionedStart.UpdatesFrom, SandboxLevels.Name(level), GitHubVersion: OniMoono.Host.Install.VersionedStart.GitHubVersion);
            // The crash watcher's paths, from here: never from the record the game writes
            // (crash_mac.c, take_trust).
            var hidden = new StringBuilder();
            if (c.HideLogPaths)
                foreach (var (path, replacement) in NativeCrashes.HiddenFolders())
                    hidden.Append(path).Append('\x1F').Append(replacement).Append('\x1F');
            var trust = new Dictionary<string, string>
            {
                ["ONI_MOONO_CRASH_TRUST_LOG"] = Path.GetFullPath(c.LogPath),
                ["ONI_MOONO_CRASH_TRUST_SAVES"] = data,
                ["ONI_MOONO_CRASH_TRUST_HIDE"] = hidden.ToString(),
            };
            // The first start at a level just turned on or made stricter is its trial: kept once
            // the game reaches its menu and the player says so (SandboxProbation).
            var policyPath = SandboxPolicy.PathIn(support);
            TrialQuestion? trialQuestion = null;
            if (fromPolicy && SandboxProbation.Starting(policy, level))
            {
                WritePolicy(policy, policyPath);
                lines.Add($"sandbox: {SandboxLevels.Name(level)} is on trial: kept once the game reaches its menu and the player says so; a start that ends before that asks again at the next start");
                var previous = policy.Previous;
                // Shown 3 s after the menu; No asks again with what sandboxed runs changed and the
                // warning, so lowering takes No then Yes (SandboxDialogs.Keep, the Windows one).
                trialQuestion = new TrialQuestion(() =>
                {
                    if (quiet) return true;
                    Thread.Sleep(3000);
                    string[] names = [StartText.SandboxLevelName(level), StartText.SandboxLevelName(previous)], english = [SandboxLevels.Name(level), SandboxLevels.Name(previous)];
                    var dialog = new DesktopDialog();
                    if (dialog.Ask(StartText.TextWithEnglish(StartText.SandboxKeep, names, english), warning: false, test: false) != false) return true;
                    var asked = new List<string>();
                    var confirm = StartText.TextWithEnglish(StartText.SandboxKeepConfirm, names, english) + "\n\n" + StartText.TextWithEnglish(StartText.SandboxModCanAsk, [])
                                  + ModsChanged(support, c.PersistentDataPath, c.GameDir, asked);
                    bool lower = dialog.Ask(confirm, warning: true, test: false) == true;
                    lock (launcherLog) launcherLog.AddRange(asked);
                    if (lower) lock (launcherLog) launcherLog.AddRange(ModsManifest.Seen(support));
                    return !lower;
                }, keep =>
                {
                    string line;
                    lock (policy)
                    {
                        SandboxProbation.Answer(policy, keep);
                        try { policy.Write(policyPath); line = keep ? $"sandbox: {SandboxLevels.Name(level)} kept{(quiet ? $" ({DesktopDialog.NoDialogVariable}=1: kept)" : "")}" : $"sandbox: {SandboxLevels.Name(level)} not kept; back to {SandboxLevels.Name(previous)} at the next start"; }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { line = $"sandbox: could not write {policyPath}: {e.Message}"; }
                    }
                    lock (launcherLog) launcherLog.Add(line);
                });
                server.OnMenu = trialQuestion.Start;
            }
            // The mods folder as this start finds it (ModsManifest), and Moono's loader mod's copy.
            var modsFolder = Path.Combine(data, "mods");
            var downloads = WorkshopContent(gameDir);
            var manifestPath = ModsManifest.PathIn(support);
            var (lastStart, _) = ModsManifest.Read(manifestPath);
            lines.AddRange(LoaderCopy.Check(modsFolder, downloads, lastStart));
            var modsAtStart = ModsManifest.Take(modsFolder, DateTime.UtcNow);
            try
            {
                ModsManifest.Write(manifestPath, modsAtStart, null);
                lines.Add($"sandbox: the mods folder's {modsAtStart.Programs.Count} program files and {modsAtStart.Enabled.Count} enabled mods recorded in {manifestPath}{(modsAtStart.Partial ? " (not all: too many)" : "")}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                server.Dispose();
                server.Present?.Dispose();
                steam?.Dispose();
                try { Directory.Delete(brokerFolder, recursive: true); } catch (Exception d) when (d is IOException or UnauthorizedAccessException) { }
                throw new SetupFailed($"{manifestPath} could not be written: {e.Message}");
            }
            int code = 1;
            try
            {
                for (int start = 0; ; start++)
                {
                    code = RunOnce(exe, c.Args, profile, parameters, handover, temp, trust, server, launcherLog, lines, first: start == 0);
                    if (!server.RestartAsked || start >= SandboxLauncher.MostRestarts) break;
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
                // The question that keeps a level on trial is answered before the launcher ends.
                if (trialQuestion is { Asking: true })
                {
                    lock (launcherLog) launcherLog.Add("sandbox: the game ended; waiting for the answer to keep the level on trial");
                    trialQuestion.Wait();
                }
                var end = new List<string>(TakeLines(launcherLog));
                var atEnd = ModsManifest.Take(modsFolder, DateTime.UtcNow);
                var changes = ModsManifest.Changes(modsAtStart, atEnd, rel => downloads != null ? Path.Combine(downloads, rel) : null);
                foreach (var change in changes)
                    end.Add($"sandbox: while the game ran in the sandbox, the mods folder: {change} (it runs without the sandbox: the original game, or Moono with the sandbox off)");
                try { if (changes.Count > 0) ModsManifest.AddPending(ModsManifest.PendingPathIn(support), changes); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { end.Add($"sandbox: the mods folder's changes could not be kept: {e.Message}"); }
                try { ModsManifest.Write(manifestPath, modsAtStart, atEnd); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { end.Add($"sandbox: the mods folder's record could not be written: {e.Message}"); }
                end.AddRange(LoaderCopy.Check(modsFolder, downloads, modsAtStart));
                end.Add($"sandbox: the game exited with {code}");
                AppendToLog(c.LogPath, end.Select(c.Scrub));
                // The server first: its socket wakes its accept (UnixBrokerServer.Dispose).
                server.Dispose();
                server.Present?.Dispose();
                steam?.Dispose();
                try { Directory.Delete(brokerFolder, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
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

        static int RunOnce(string exe, string[] args, string profile, string[] parameters, SandboxChild.Handover handover, string temp,
            Dictionary<string, string> trust, UnixBrokerServer server, List<string> log, List<string> hello, bool first)
        {
            // Only what macOS, the runtime, Steam and Moono's settings need (a token or key the
            // player's shell holds stays out of the sandbox): SandboxEnvironment.
            var env = SandboxEnvironment.ForMac(Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(e => ((string)e.Key, (string?)e.Value)));
            env.Remove("ONI_MOONO_STDERR");
            env.Remove("ONI_MOONO_CRASH_PAGE");
            // The crash watcher's own values (it takes them out before it starts the game).
            foreach (var (name, value) in trust) env[name] = value;
            // Steam's overlay (gameoverlayrenderer.dylib, inserted by Steam): Steam's app bundle is
            // not in the profile, and the overlay has no Steam to talk to in the sandbox.
            env.Remove("DYLD_INSERT_LIBRARIES");
            env[SandboxChild.Variable] = handover.ToJson();
            env[ProfileVariable] = new JsonObject { ["text"] = profile, ["parameters"] = new JsonArray(parameters.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()) }.ToJsonString();
            // The game's own temporary folder (the runtime's sockets, Unity's cache, MonoMod's).
            env["TMPDIR"] = temp + "/";
            if (first && TestHookSeam.FirstGameEnvironment != null)
                foreach (var (name, value) in TestHookSeam.FirstGameEnvironment()) env[name] = value;
            int pid;
            bool disclaimed;
            try
            {
                pid = SandboxMac.Spawn(exe, args.Prepend(exe).ToList(), env, out disclaimed);
            }
            catch (Win32Exception e)
            {
                throw new SetupFailed($"the game could not be started: {e.Message}");
            }
            started = true;
            server.Expect(pid);
            lock (log) log.Add($"sandbox: started process {pid}{(disclaimed ? " (its own responsible process: none of the starting app's privacy grants)" : " (responsibility not disclaimed: this macOS lacks responsibility_spawnattrs_setdisclaim)")}");
            var firstSeen = new Dictionary<int, DateTime>();
            // The crash watcher: a process here that has had a child (it starts the game and
            // runs none of the game's code). It outlives the game for a moment, childless then.
            var parents = new HashSet<int>();
            while (true)
            {
                if (SandboxMac.Wait(pid, 1000) is int code)
                {
                    server.Expect(0);
                    return code;
                }
                // Every process of the game's executable under the one started here must run in
                // the sandbox within SandboxDeadline, but the crash watcher.
                var now = DateTime.UtcNow;
                foreach (var p in SandboxMac.TreeOf(pid))
                {
                    if (!firstSeen.TryGetValue(p, out var since)) firstSeen[p] = since = now;
                    if (SandboxMac.ChildrenOf(p).Length > 0) parents.Add(p);
                    if (now - since < SandboxDeadline || parents.Contains(p) || SandboxMac.IsSandboxed(p)) continue;
                    if (!string.Equals(SandboxMac.PathOf(p), exe, StringComparison.Ordinal)) continue;
                    lock (log) log.Add($"sandbox: process {p} ran {SandboxDeadline.TotalSeconds:0} s without its profile; the launcher ended it");
                    SandboxMac.Signal(p, SandboxMac.SIGKILL);
                    SandboxMac.Signal(pid, SandboxMac.SIGKILL);
                }
                if (server.ExitingSince is { } exiting && now - exiting > ExitGrace)
                {
                    lock (log) log.Add($"sandbox: the game said it was ending ({server.ExitingWhy}) and still ran {ExitGrace.TotalSeconds:0} s later; the launcher ended it");
                    if (server.GamePid != 0) SandboxMac.Signal(server.GamePid, SandboxMac.SIGKILL);
                    server.ExitingSince = null;
                }
            }
        }
    }

    /// The launcher's socket on macOS (BrokerProtocol over a Unix socket in a folder only this
    /// user reaches; the profile lets the game connect to it alone). Only the game's process is
    /// answered: a process of the game's executable, started here or by its crash watcher, that
    /// runs in a sandbox (sandbox_check).
    [SupportedOSPlatform("macos")]
    internal sealed class UnixBrokerServer : IDisposable
    {
        readonly string path;
        readonly BrokerService service;
        readonly BlockLog blocks;
        readonly List<string> hello;
        readonly string exe;
        readonly Action<string> log;
        readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        volatile int child;
        volatile bool stopping;
        Thread? accepting;

        public volatile bool RestartAsked;
        /// PROTOTYPE: the launcher presents the game's pictures (SandboxPresent); else null.
        public SandboxPresentServer? Present;
        /// The game reached its menu (its `menu`, once): OnMenu runs then, on its own thread.
        public volatile bool MenuReached;
        public Action? OnMenu;
        public DateTime? ExitingSince;
        public string? ExitingWhy;
        /// The game's process, once it has called.
        public volatile int GamePid;
        /// The Steam broker (null: Steam left out).
        public Steam.SteamBroker? SteamBroker;

        public UnixBrokerServer(string path, BrokerService service, BlockLog blocks, List<string> hello, string exe, Action<string> log)
        {
            this.path = path;
            this.service = service;
            this.blocks = blocks;
            this.hello = hello;
            this.exe = exe;
            this.log = log;
        }

        /// The process started now (0: none).
        public void Expect(int pid)
        {
            child = pid;
            GamePid = 0;
            ExitingSince = null;
        }

        public void Start()
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(64);
            accepting = new Thread(Accept) { IsBackground = true, Name = "Sandbox broker" };
            accepting.Start();
        }

        void Accept()
        {
            while (!stopping)
            {
                Socket connection;
                try { connection = listener.Accept(); }
                catch (Exception e) when (e is SocketException or ObjectDisposedException) { if (stopping) return; continue; }
                if (stopping)
                {
                    connection.Dispose();
                    return;
                }
                ThreadPool.QueueUserWorkItem(_ => Serve(connection));
            }
        }

        bool IsGame(int pid)
        {
            int started = child;
            if (pid <= 0 || started == 0) return false;
            if (pid != started && SandboxMac.ParentOf(pid) != started) return false;
            if (!string.Equals(SandboxMac.PathOf(pid), exe, StringComparison.Ordinal)) return false;
            return SandboxMac.IsSandboxed(pid);
        }

        void Serve(Socket connection)
        {
            using var stream = new NetworkStream(connection, ownsSocket: true);
            try
            {
                int pid = SandboxMac.PeerPid(connection);
                if (!IsGame(pid))
                {
                    log($"sandbox: refused a connection from process {pid}: not the sandboxed game");
                    return;
                }
                GamePid = pid;
                var (request, body) = BrokerProtocol.Read(stream, BrokerProtocol.MostRequestBody);
                switch (request["op"]?.GetValue<string>())
                {
                    // PROTOTYPE (SandboxPresent): the launcher's window and presentation.
                    case "present" when Present != null:
                        Present.ServePresent(stream, IntPtr.Zero, connection);
                        return;
                    case "present-input" when Present != null:
                        Present.ServeInput(stream);
                        return;
                    case "present-control" when Present != null:
                        Present.ServeControl(stream);
                        return;
                    case "present-window" when Present != null:
                        BrokerProtocol.Write(stream, Present.Window(request), []);
                        return;
                    case "present-clipboard" when Present != null:
                        var (clipAnswer, clipBody) = Present.Clipboard();
                        BrokerProtocol.Write(stream, clipAnswer, clipBody);
                        return;
                    // Steam's calls: this connection carries them until the game closes it.
                    case "steam":
                        SteamBroker?.Serve(stream);
                        return;
                    // Steam's hand-over, then its shared memory's descriptor (SteamMemory).
                    case "steam-hello":
                        var hello = SteamBroker?.Hello(0, pid) ?? new JsonObject { ["ok"] = false, ["error"] = "no-steam", ["message"] = "Steam is left out of the sandbox" };
                        BrokerProtocol.Write(stream, hello, []);
                        if (SteamBroker != null)
                        {
                            Steam.UnixDescriptors.Send(connection, SteamBroker.SharedFds.Ring);
                            Steam.UnixDescriptors.Send(connection, SteamBroker.SharedFds.Reader);
                        }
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
                case "denied":
                    return (service.Denied(request), []);
                case "restart":
                    RestartAsked = true;
                    return (Ok(), []);
                case var op when BrokerService.IsUpdaterOp(op):
                    return (service.Update(request), []);
                case "menu":
                    if (!MenuReached)
                    {
                        MenuReached = true;
                        if (OnMenu is { } onMenu) new Thread(() => onMenu()) { IsBackground = true, Name = "Sandbox trial" }.Start();
                    }
                    return (Ok(), []);
                case "exiting":
                    ExitingWhy = BlockLog.Clean(request["why"] is System.Text.Json.Nodes.JsonValue why && why.TryGetValue<string>(out var w) ? w : "?", 200);
                    ExitingSince = DateTime.UtcNow;
                    return (Ok(), []);
                case "block":
                    if (request["record"] is JsonObject record) blocks.Add((JsonObject)record.DeepClone());
                    return (Ok(), []);
                case "library":
                    return (Library(body, request["name"]?.GetValue<string>() ?? "a library"), []);
                default:
                    return (new JsonObject { ["ok"] = false, ["error"] = "bad-request", ["message"] = "unknown op" }, []);
            }
        }

        /// The launcher's folder of libraries for the game (MonoModHelper): the game reads and loads
        /// from it, never writes. Null: none.
        public string? Libraries;

        /// A library the game would write and load (MonoMod's helper), written here instead: the
        /// game's own files are quarantined, which Gatekeeper holds at load. Only a Mach-O image,
        /// at most 16 MB, named by its SHA-256 and not executable: Launch Services can't start one,
        /// and loaded, it runs in the sandbox like the game's own code.
        JsonObject Library(byte[] image, string name)
        {
            if (Libraries == null) return new JsonObject { ["ok"] = false, ["error"] = "refused", ["message"] = "no library folder" };
            if (image.Length < 32 || image.Length > 16 << 20) return new JsonObject { ["ok"] = false, ["error"] = "refused", ["message"] = $"{image.Length} bytes is no library" };
            uint magic = BitConverter.ToUInt32(image, 0);
            if (magic != MachOExports.MH_MAGIC_64 && magic != 0xBEBAFECA /* FAT_MAGIC, read little-endian */)
                return new JsonObject { ["ok"] = false, ["error"] = "refused", ["message"] = "not a Mach-O image" };
            var file = Path.Combine(Libraries, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image)).ToLowerInvariant() + ".dylib");
            if (!File.Exists(file))
            {
                File.WriteAllBytes(file + ".tmp", image);
                File.SetUnixFileMode(file + ".tmp", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
                File.Move(file + ".tmp", file, overwrite: true);
            }
            log($"sandbox: wrote {BlockLog.Clean(name, 200)} for the game ({image.Length} bytes): {file}");
            return new JsonObject { ["ok"] = true, ["path"] = file };
        }

        public void Dispose()
        {
            stopping = true;
            // A blocked accept() isn't woken by closing its socket on macOS, and Socket.Dispose
            // waits for it (measured: the launcher stayed after the game's end). A connection of
            // our own wakes it, and the thread ends.
            try
            {
                using var poke = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                poke.Connect(new UnixDomainSocketEndPoint(path));
            }
            catch (SocketException) { }
            accepting?.Join(2000);
            listener.Dispose();
            try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
