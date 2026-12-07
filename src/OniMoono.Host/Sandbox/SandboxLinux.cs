#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using OniMoono.Host.Launch;

namespace OniMoono.Host.Sandbox
{
    /// The Linux launcher (docs/SANDBOX.md, "Linux"): this process, outside the sandbox, decides
    /// the level as on Windows (the policy file, `--sandbox`, the Moono Tweaks request), serves the
    /// broker on a Unix socket, and starts the game: OniMoono again, whose watcher (crash_linux.c)
    /// stays outside and whose game applies the rules (sandbox_linux.c: Landlock and seccomp)
    /// before its runtime starts. Nothing is granted on disk, so nothing is taken back: the rules
    /// last as long as the game's process.
    [SupportedOSPlatform("linux")]
    internal static unsafe class SandboxLinux
    {
        /// The game's exit status when its rules could not be applied (SANDBOX_FAILED_STATUS).
        public const int FailedStatus = 78;
        static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(30);

        /// Where the launcher keeps the policy and the block log: ~/.local/share/oni-moono/sandbox
        /// (XDG_DATA_HOME's), or the run home's local/share in a test run.
        public static string LocalData(string? runHome) =>
            runHome != null ? Path.Combine(Path.GetFullPath(runHome), "local", "share") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        sealed class SetupFailed(string message) : Exception(message);
        static bool started;

        /// Null: go on in this process (no sandbox); else the exit code of the game it ran.
        public static int? Run(LaunchContext c)
        {
            var o = c.Options;
            string localData = LocalData(o.RunHome);
            var policyPath = SandboxPolicy.PathIn(localData);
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
            var dialog = new DesktopDialog();
            bool quiet = DesktopDialog.Quiet(Environment.GetEnvironmentVariable, test: false);
            string? commandLine = o.Sandbox;
            // A level on trial (SandboxProbation): the player's No at the menu goes back; a trial
            // that ended before the answer is asked about again, and only a Yes goes back.
            if (commandLine == null && notHere == null && policyProblem == null)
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
                            + "\n\n" + StartText.TextWithEnglish(StartText.SandboxModCanAsk, []) + ModsChanged(localData, c.PersistentDataPath, c.GameDir),
                        warning: false, test: false) == true;
                    if (goBack) LaunchStep.Log.AddRange(ModsManifest.Seen(localData));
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
                    try { c.Settings.Write(c.SettingsPath); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LaunchStep.Log.Add($"sandbox: could not write {c.SettingsPath}: {e.Message}"); }
                }
            }
            var decision = SandboxStart.Decide(true, commandLine, policyLevel, c.Settings.Sandbox, notHere);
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
                    + ModsChanged(localData, c.PersistentDataPath, c.GameDir);
                bool yes = dialog.Ask(question, warning: false, test: false) == true;
                if (yes)
                {
                    LaunchStep.Log.AddRange(ModsManifest.Seen(localData));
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
                try { c.Settings.Write(c.SettingsPath); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LaunchStep.Log.Add($"sandbox: could not write {c.SettingsPath}: {e.Message}"); }
            }
            if (level == SandboxLevel.Off)
            {
                LaunchStep.Log.Add($"sandbox: off ({why})");
                return null;
            }
            var lines = new List<string>(LaunchStep.Log) { $"sandbox: {SandboxLevels.Name(level)} ({why}); the launcher is process {Environment.ProcessId}" };
            try
            {
                try
                {
                    return Launch(c, policy, level, localData, lines, quiet, fromPolicy: commandLine == null);
                }
                catch (Exception e) when (e is not SetupFailed && !started)
                {
                    throw new SetupFailed($"{e.GetType().Name}: {e.Message}");
                }
            }
            catch (SetupFailed failure) when (!started || failure.Message.StartsWith("the game's rules", StringComparison.Ordinal))
            {
                foreach (var line in lines) Console.Error.WriteLine(line);
                Console.Error.WriteLine("sandbox: " + failure.Message);
                AppendToLog(c.LogPath, lines.Append($"sandbox: could not be set up: {failure.Message}").Select(c.Scrub));
                bool off = dialog.Ask(StartText.TextWithEnglish(StartText.SandboxFailed, [failure.Message]), warning: true, test: false) == true;
                if (!off) return 2;
                policy.Level = SandboxLevel.Off;
                WritePolicy(policy, policyPath);
                c.Settings.Sandbox = null;
                try { c.Settings.Write(c.SettingsPath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                LaunchStep.Log.Add($"sandbox: off (it could not be set up and the player turned it off: {failure.Message})");
                return null;
            }
        }

        /// What sandboxed runs changed in the mods folder that will run without the sandbox, for a
        /// question that lowers the level (ModsManifest.Question), each logged to `log` (the
        /// start's log by default).
        static string ModsChanged(string localData, string persistentDataPath, string gameDir, List<string>? log = null)
        {
            var workshop = Path.GetFullPath(Path.Combine(gameDir, "..", "..", "workshop", "content", "457140"));
            return ModsManifest.Question(localData, Path.Combine(Path.GetFullPath(persistentDataPath), "mods"),
                rel => Directory.Exists(workshop) ? Path.Combine(workshop, rel) : null, log ?? LaunchStep.Log);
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

        static List<string> TakeLines(List<string> log)
        {
            lock (log)
            {
                var copy = log.ToList();
                log.Clear();
                return copy;
            }
        }

        /// Why this system can't run the sandbox (OniMoono's moono_sandbox_support), or null.
        static string? Unsupported(out int abi)
        {
            abi = 0;
            if (!NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "moono_sandbox_support", out var support))
                return "this OniMoono has no sandbox (it is the .NET SDK's apphost, not Moono's own executable)";
            var text = new byte[512];
            fixed (byte* t = text) abi = ((delegate* unmanaged<byte*, int, int>)support)(t, text.Length);
            var why = Encoding.UTF8.GetString(text, 0, Math.Max(0, Array.IndexOf(text, (byte)0)));
            return why.Length > 0 ? why : null;
        }

        static int Launch(LaunchContext c, SandboxPolicy policy, SandboxLevel level, string localData, List<string> lines, bool quiet, bool fromPolicy)
        {
            var o = c.Options;
            if (Unsupported(out int abi) is { } unsupported) throw new SetupFailed(unsupported);
            // One game in the sandbox at a time (a lock beside the policy, which the game can't reach).
            var folder = SandboxPolicy.FolderIn(localData);
            Directory.CreateDirectory(folder);
            FileStream running;
            try { running = new FileStream(Path.Combine(folder, "running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException)
            {
                if (!quiet) new DesktopDialog().Tell(StartText.Text(StartText.SandboxRunning), error: false, test: false);
                Console.Error.WriteLine("sandbox: Moono already runs in this sandbox");
                return 2;
            }
            using (running) return Owned(c, policy, level, localData, lines, abi, quiet, fromPolicy);
        }

        /// The .NET this player runs on when it isn't self-contained (a development build).
        static string? DotnetRoot(string playerDir)
        {
            if (File.Exists(Path.Combine(playerDir, "libhostfxr.so"))) return null;
            var core = Path.GetDirectoryName(typeof(object).Assembly.Location);
            // shared/Microsoft.NETCore.App/VERSION → the installation's root.
            var root = core != null ? Path.GetFullPath(Path.Combine(core, "..", "..", "..")) : null;
            return root != null && Directory.Exists(Path.Combine(root, "host")) ? root : null;
        }

        static int Owned(LaunchContext c, SandboxPolicy policy, SandboxLevel level, string localData, List<string> lines, int abi, bool quiet, bool fromPolicy)
        {
            var o = c.Options;
            var playerDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            var exe = Path.Combine(playerDir, "OniMoono");
            if (!File.Exists(exe)) throw new SetupFailed($"{exe} is missing");
            string home = Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } h ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string gameDir = Path.GetFullPath(c.GameDir);
            string gameFolder = Path.GetFullPath(c.PersistentDataPath);
            Directory.CreateDirectory(gameFolder);
            // The folder shared for writing is never a link: one could have been made to point
            // the sandbox's writes at another folder of the user's.
            if (new DirectoryInfo(gameFolder).LinkTarget != null) throw new SetupFailed($"{gameFolder} is a link, and the sandbox shares no folder through one");
            string? workshop = Path.GetFullPath(Path.Combine(gameDir, "..", "..", "workshop", "content", "457140"));
            if (!Directory.Exists(workshop)) workshop = null;
            // The game's cache and temporary files: its own, beside the policy's folder (never in it).
            var own = Path.Combine(localData, "oni-moono", "sandbox-game");
            string cache = Path.Combine(own, "cache"), temp = Path.Combine(own, "tmp");
            Directory.CreateDirectory(cache);
            Directory.CreateDirectory(temp);
            // The broker's socket, in a folder of the user's alone.
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } r && Directory.Exists(r) ? r : Path.GetTempPath();
            var brokerFolder = Path.Combine(runtime, "oni-moono-sandbox-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant());
            Directory.CreateDirectory(brokerFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var brokerPath = Path.Combine(brokerFolder, "broker");
            var soundPath = Path.Combine(brokerFolder, "sound");

            var extra = new List<(string, bool, string)>();
            if (o.RunHome != null) extra.Add((Path.GetFullPath(o.RunHome), true, "the test run's run home"));
            // Links in the game's folder out of it (saves moved to another drive): their targets,
            // found again at each start (SandboxLinks; the game can't make a link).
            var links = SandboxLinks.Find(new SandboxLinks.Inputs([gameFolder], IgnoreCase: false, SandboxLinks.RealPath));
            lines.AddRange(SandboxLinks.Lines(links));
            foreach (var target in SandboxLinks.Grants(links, ignoreCase: false)) extra.Add((target, true, "a link in the game's folder"));
            foreach (var (name, path) in o.NativeOverrides)
                if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } overrideFolder && !extra.Any(e => e.Item1 == overrideFolder)) extra.Add((overrideFolder, false, $"--native-override {name}'s folder"));
            if (o.AudioWav != null) extra.Add((Path.GetFullPath(o.AudioWav), true, "--audio-wav's folder"));
            string? resolv = null;
            try { resolv = File.ReadAllText("/etc/resolv.conf"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            // The launcher presents the game's pictures (SandboxPresent), unless turned off or the
            // game would draw with OpenGL: the game then needs no display at all, neither its
            // socket nor its variables reach the sandbox.
            string? notPresenting = SandboxPresent.WhyNot(o, c.Settings);
            Func<string, string?> planEnv = notPresenting == null
                ? name => name is "DISPLAY" or "WAYLAND_DISPLAY" or "XAUTHORITY" ? null : Environment.GetEnvironmentVariable(name)
                : Environment.GetEnvironmentVariable;
            var plan = SandboxLinuxPlan.Make(new SandboxLinuxInputs(level, playerDir, gameDir, workshop, gameFolder, cache, temp, brokerPath, home,
                planEnv, policy.Folders, extra, p => File.Exists(p) || Directory.Exists(p), folderPath => LinuxPrograms.FirstIn(folderPath),
                SandboxLinuxPlan.Resolvers(resolv), DotnetRoot(playerDir), InputDevices.Controllers(), soundPath));
            // The system's files /etc links elsewhere (pressure-vessel's ld.so.cache, without
            // which the C library finds none of the runtime's libraries; the time zone).
            foreach (var file in new[] { "/etc/ld.so.cache", "/etc/localtime", "/etc/resolv.conf", "/etc/machine-id", "/etc/hosts", "/etc/nsswitch.conf" })
            {
                try
                {
                    if (new FileInfo(file).ResolveLinkTarget(returnFinalTarget: true) is { Exists: true } target && !target.FullName.StartsWith("/etc/", StringComparison.Ordinal))
                        plan.Rules.Add("ro " + target.FullName);
                }
                catch (IOException) { }
            }
            var failurePath = Path.Combine(brokerFolder, "failure");
            plan.Rules.Add("failure " + failurePath);
            // What the watcher trusts once the game has gone (not the game's own say).
            plan.Rules.Add("log " + Path.GetFullPath(c.LogPath));
            plan.Rules.Add("game " + gameFolder);
            // The runtime's createdump, which the watcher runs for a native crash's dump: named
            // here, in the folder of the runtime this player runs on (the game's too), never found
            // from the game's own memory map, where a mod can map a libcoreclr.so of its own.
            var core = Path.GetDirectoryName(typeof(object).Assembly.Location);
            plan.Rules.Add("createdump " + Path.Combine(string.IsNullOrEmpty(core) ? playerDir : core, "createdump"));
            lines.Add($"sandbox: Landlock ABI {abi}; seccomp; the game's connect and bind answered by its watcher; {plan.Rules.Count} rules");
            lines.AddRange(plan.Log);

            var blockLog = new BlockLog(BlockLog.PathIn(localData));
            var launcherLog = new List<string>();
            var service = new BrokerService(BrokerService.NetworkHandler(), () => policy.FetchEntries(level), () => policy.OpenEntries(level), blockLog,
                line => { lock (launcherLog) if (launcherLog.Count < 500) launcherLog.Add(line); })
            {
                OpenPage = url => Opener(url),
                FolderOpener = "the file manager",
                // The game's refused paths in its folder (WriteDenied): the game starts no dialog program.
                GameFolder = gameFolder,
                Links = SandboxLinks.ByLink(links),
                Tell = message =>
                {
                    Console.Error.WriteLine(message);
                    return new DesktopDialog().Tell(message, error: true, test: false);
                },
                Folders = new FolderOpening(new[] { gameFolder, gameDir, workshop }.OfType<string>(), [gameFolder]) { Open = (folderPath, _, root) => OpenFolder(folderPath, root) },
            };
            if (Environment.GetEnvironmentVariable("ONI_MOONO_SANDBOX_NO_OPEN") == "1")
            {
                service.OpenPage = url => { lock (launcherLog) launcherLog.Add($"sandbox: (test run, ONI_MOONO_SANDBOX_NO_OPEN=1: not shown) {url}"); };
                service.Folders.Open = (folderPath, _, root) => { Checked(folderPath, root); lock (launcherLog) launcherLog.Add($"sandbox: (test run, ONI_MOONO_SANDBOX_NO_OPEN=1: not shown) {folderPath}"); };
                lines.Add("sandbox: test run (ONI_MOONO_SANDBOX_NO_OPEN=1): pages and folders are checked, not shown");
            }
            service.Updater = OniMoono.Host.Install.UpdaterService.ForThisProcess(line => { lock (launcherLog) launcherLog.Add(line); });
            // Steam (docs/SANDBOX.md, "Steam"): Valve's library started here, in the broker; the
            // game binds Moono's stand-in. Steam writes only into the game's folders, reads only
            // from those shared with it.
            Steam.SteamBroker? steam = null;
            if (Environment.GetEnvironmentVariable("ONI_MOONO_SANDBOX_NO_STEAM") == "1") lines.Add("sandbox: Steam left out (ONI_MOONO_SANDBOX_NO_STEAM=1); the game runs without Steam");
            else steam = Steam.SteamBroker.Start(o.NativeOverrides, policy, level, c.DataDir, workshop, plan.Writable.ToArray(), plan.Readable.ToArray(),
                Path.Combine(SandboxPolicy.FolderIn(localData), "steam-downloads"), lines, launcherLog);
            using var steamBroker = steam;
            using var present = notPresenting == null
                ? new SandboxPresentServer(o.NoFocus, line => { lock (launcherLog) if (launcherLog.Count < 500) launcherLog.Add(line); })
                : null;
            if (present != null)
            {
                lines.Add("sandbox: the launcher presents the game's pictures in its own window, where Steam's overlay draws (--sandbox-present-game: the game presents them itself)");
                Environment.SetEnvironmentVariable(SandboxPresent.Variable, "launcher");
            }
            else
            {
                lines.Add($"sandbox: the game presents its pictures itself ({notPresenting}); Steam's overlay isn't available in the sandbox");
                Environment.SetEnvironmentVariable(SandboxPresent.Variable, null);
            }
            using var server = new LinuxBrokerServer(brokerPath, service, blockLog, lines) { SteamBroker = steam, Present = present };
            server.Start();
            // PROTOTYPE (docs/research/sandbox-overlay.md): the launcher presents a window of its own.
            OniMoono.Desktop.Gl.LauncherProbeWindow? probeWindow = null;
            if (SandboxPresent.TestSetting == "probe")
                probeWindow = new OniMoono.Desktop.Gl.LauncherProbeWindow(1280, 720, line => { lock (launcherLog) if (launcherLog.Count < 500) launcherLog.Add(line); });
            using var probeClose = new ProbeClose(probeWindow);
            // The game's sound server: the launcher's filter, passing on playback only.
            using var sound = plan is { SoundServer: { } soundServer, SoundFilter: { } }
                ? new SandboxSoundFilter(soundPath, soundServer, server.IsWatcher, (what, why) =>
                {
                    var record = new JsonObject { ["kind"] = "socket", ["target"] = "sound server: " + what, ["who"] = "the game", ["detail"] = why };
                    if (blockLog.Add(record)) lock (launcherLog) if (launcherLog.Count < 500) launcherLog.Add(SandboxBlocks.Line("socket", "sound server: " + what, "the game", why, null, []));
                })
                : null;
            sound?.Start();
            lines.Add(level == SandboxLevel.Relaxed
                ? $"sandbox: relaxed: the game reaches the internet itself, not the local machine or network; opens {string.Join(", ", policy.OpenEntries(level))} in the browser (policy {SandboxPolicy.PathIn(localData)})"
                : $"sandbox: the game reaches {string.Join(", ", policy.FetchEntries(level))} through the launcher; opens {string.Join(", ", policy.OpenEntries(level))} in the browser (policy {SandboxPolicy.PathIn(localData)})");
            lines.Add($"sandbox: blocks are recorded in {BlockLog.PathIn(localData)}");

            var handover = new SandboxChild.Handover(brokerPath, gameDir, Path.Combine(home, "Documents"), home, gameFolder, "",
                BlockLog.PathIn(localData), playerDir, OniMoono.Host.Install.VersionedStart.UpdatesFrom, SandboxLevels.Name(level),
                GitHubVersion: OniMoono.Host.Install.VersionedStart.GitHubVersion);
            // The first start at a level just turned on or made stricter is its trial: kept once
            // the game reaches its menu and the player says so (SandboxProbation).
            var policyPath = SandboxPolicy.PathIn(localData);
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
                    System.Threading.Thread.Sleep(3000);
                    string[] names = [StartText.SandboxLevelName(level), StartText.SandboxLevelName(previous)], english = [SandboxLevels.Name(level), SandboxLevels.Name(previous)];
                    var dialog = new DesktopDialog();
                    if (dialog.Ask(StartText.TextWithEnglish(StartText.SandboxKeep, names, english), warning: false, test: false) != false) return true;
                    var asked = new List<string>();
                    var confirm = StartText.TextWithEnglish(StartText.SandboxKeepConfirm, names, english) + "\n\n" + StartText.TextWithEnglish(StartText.SandboxModCanAsk, [])
                                  + ModsChanged(localData, c.PersistentDataPath, c.GameDir, asked);
                    bool lower = dialog.Ask(confirm, warning: true, test: false) == true;
                    lock (launcherLog) launcherLog.AddRange(asked);
                    if (lower) lock (launcherLog) launcherLog.AddRange(ModsManifest.Seen(localData));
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
            var modsFolder = Path.Combine(gameFolder, "mods");
            var manifestPath = ModsManifest.PathIn(localData);
            var (lastStart, _) = ModsManifest.Read(manifestPath);
            lines.AddRange(LoaderCopy.Check(modsFolder, workshop, lastStart));
            var modsAtStart = ModsManifest.Take(modsFolder, DateTime.UtcNow);
            try
            {
                ModsManifest.Write(manifestPath, modsAtStart, null);
                lines.Add($"sandbox: the mods folder's {modsAtStart.Programs.Count} program files and {modsAtStart.Enabled.Count} enabled mods recorded in {manifestPath}{(modsAtStart.Partial ? " (not all: too many)" : "")}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new SetupFailed($"{manifestPath} could not be written: {e.Message}"); }
            int code = 1;
            try
            {
                for (int start = 0; ; start++)
                {
                    code = RunOnce(exe, c.Args, playerDir, handover, plan, cache, temp, server, launcherLog, first: start == 0);
                    if (code == FailedStatus && !server.Hello)
                    {
                        string? failure = null;
                        try { failure = File.ReadAllText(failurePath).Trim(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        throw new SetupFailed("the game's rules could not be applied: " + (failure is { Length: > 0 } ? failure : "its standard error says why"));
                    }
                    if (!server.RestartAsked || start >= SandboxLauncherShared.MostRestarts) break;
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
                end.AddRange(server.NativeBlocks());
                var atEnd = ModsManifest.Take(modsFolder, DateTime.UtcNow);
                var changes = ModsManifest.Changes(modsAtStart, atEnd, rel => workshop != null ? Path.Combine(workshop, rel) : null);
                foreach (var change in changes)
                    end.Add($"sandbox: while the game ran in the sandbox, the mods folder: {change} (it runs without the sandbox: the original game, or Moono with the sandbox off)");
                try { if (changes.Count > 0) ModsManifest.AddPending(ModsManifest.PendingPathIn(localData), changes); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { end.Add($"sandbox: the mods folder's changes could not be kept: {e.Message}"); }
                try { ModsManifest.Write(manifestPath, modsAtStart, atEnd); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { end.Add($"sandbox: the mods folder's record could not be written: {e.Message}"); }
                end.AddRange(LoaderCopy.Check(modsFolder, workshop, modsAtStart));
                end.Add($"sandbox: the game exited with {code}");
                AppendToLog(c.LogPath, end.Select(c.Scrub));
                try { Directory.Delete(brokerFolder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        static int RunOnce(string exe, string[] args, string playerDir, SandboxChild.Handover handover, SandboxLinuxPlan plan, string cache, string temp,
            LinuxBrokerServer server, List<string> log, bool first)
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = playerDir };
            foreach (var a in args) start.ArgumentList.Add(a);
            // An allowlisted environment, not the launcher's (a token or key in the player's
            // shell stays out of the sandbox): SandboxEnvironment.ForLinux.
            var env = start.Environment;
            var allowed = SandboxEnvironment.ForLinux(env.Select(e => (e.Key, e.Value)));
            env.Clear();
            foreach (var (name, value) in allowed) env[name] = value;
            env.Remove("ONI_MOONO_STDERR");
            env[SandboxChild.Variable] = handover.ToJson();
            env["ONI_MOONO_SANDBOX_RULES"] = plan.Text;
            env["XDG_CACHE_HOME"] = cache;
            env["TMPDIR"] = temp;
            // The sound server: the launcher's filter (SandboxSoundFilter), or none.
            if (plan.SoundFilter != null) env["PULSE_SERVER"] = "unix:" + plan.SoundFilter;
            else env.Remove("PULSE_SERVER");
            // Harmony's MonoMod writes a helper library to /tmp unless told where (its
            // HelperDropPath switch): the game's own temporary folder.
            env["MONOMOD_HelperDropPath"] = temp;
            // PROTOTYPE (SandboxPresent): no display for the game; the launcher's window shows it.
            if (Environment.GetEnvironmentVariable(SandboxPresent.Variable) == "launcher")
                foreach (var name in new[] { "DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY" }) env.Remove(name);
            // No diagnostics socket or debugger pipes (the sandbox refuses the game's own sockets).
            env["DOTNET_EnableDiagnostics"] = "0";
            // Steam's overlay out of LD_PRELOAD: it has no Steam to talk to in the sandbox (Steam
            // runs in the launcher's broker), and its folder isn't the game's to read.
            if (env.TryGetValue("LD_PRELOAD", out var preload) && preload != null)
            {
                var kept = SandboxLinuxPlan.Preloads(preload);
                if (kept.Count == 0) env.Remove("LD_PRELOAD");
                else env["LD_PRELOAD"] = string.Join(':', kept);
            }
            if (first && TestHookSeam.FirstGameEnvironment != null)
                foreach (var (name, value) in TestHookSeam.FirstGameEnvironment()) env[name] = value;
            Process game;
            try
            {
                game = Process.Start(start) ?? throw new SetupFailed("the game could not be started");
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                throw new SetupFailed($"the game could not be started: {e.Message}");
            }
            using (game)
            {
                server.SetChild(game.Id);
                started = true;
                lock (log) log.Add($"sandbox: the game's watcher (process {game.Id}) runs outside the sandbox: it records crashes and answers the game's connects");
                while (!game.WaitForExit(1000))
                {
                    if (server.ExitingSince is { } since && DateTime.UtcNow - since > ExitGrace)
                    {
                        lock (log) log.Add($"sandbox: the game said it was ending ({server.ExitingWhy}) and still ran {ExitGrace.TotalSeconds:0} s later; the launcher ended it");
                        if (server.GamePid > 0 && server.IsGame(server.GamePid)) kill(server.GamePid, 9);
                        game.WaitForExit(10_000);
                        break;
                    }
                }
                server.SetChild(0);
                return game.HasExited ? game.ExitCode : 1;
            }
        }

        [DllImport("libc", SetLastError = true)] static extern int kill(int pid, int signal);

        /// A page in the browser: xdg-open with the URL, which the broker checked.
        static void Opener(string url)
        {
            var start = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            start.ArgumentList.Add(url);
            using var p = Process.Start(start);
        }

        /// The folder, checked again just before: no link on the way from the root, still a folder.
        static string Checked(string folder, string root)
        {
            var (full, _, why) = GrantedPaths.Check(folder, [root]);
            if (full == null || !Directory.Exists(full)) throw new IOException(why ?? "no longer a folder");
            return full;
        }

        /// A folder in the file manager: the desktop's file manager service (FileManager1, on the
        /// session bus) shows it, and starts nothing whatever is at the path by then. Without one
        /// the folder isn't shown: the game can swap the folder for a file after the check (a
        /// rename in its own folder), and xdg-open opens a file with its type's program (GNOME's
        /// `gio open` drops a final slash that names a folder only, KDE's `kfmclient exec` runs a
        /// .desktop file).
        static void OpenFolder(string folder, string root)
        {
            var full = Checked(folder, root);
            if (!FolderOpening.ShowFolder(full))
                throw new IOException("no file manager answered on the session bus (org.freedesktop.FileManager1), and the sandbox opens folders through nothing else: xdg-open could run a file the game put in the folder's place");
        }
    }

    /// What both launchers share.
    sealed class ProbeClose(OniMoono.Desktop.Gl.LauncherProbeWindow? window) : IDisposable
    {
        public void Dispose() => window?.Close();
    }

    internal static class SandboxLauncherShared
    {
        public const int MostRestarts = 20;
    }

    /// The Linux launcher's broker: a Unix socket in a folder of the user's alone. The game's
    /// connects are made by its watcher (sandbox_linux.c), so the peer is the watcher: only the
    /// launcher's own child (SO_PEERCRED) is answered.
    [SupportedOSPlatform("linux")]
    internal sealed class LinuxBrokerServer : IDisposable
    {
        readonly string path;
        readonly BrokerService service;
        readonly BlockLog blocks;
        readonly List<string> hello;
        readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        readonly List<string> nativeBlocks = new();
        volatile int child;
        volatile bool stopping;
        Thread? accepting;

        public volatile bool RestartAsked;
        /// The game reached its main menu (`menu`), and what the launcher does then once (a level
        /// on trial, SandboxProbation).
        public volatile bool MenuReached;
        public Action? OnMenu;
        public DateTime? ExitingSince;
        public string? ExitingWhy;
        /// The game's own process (its hello), for ending it.
        public volatile int GamePid;
        /// The game said hello: its rules were applied.
        public volatile bool Hello;
        /// The Steam broker (null: Steam left out).
        public Steam.SteamBroker? SteamBroker { get; init; }
        /// PROTOTYPE: the launcher presents the game's pictures (SandboxPresent); else null.
        public SandboxPresentServer? Present { get; init; }
        public LinuxBrokerServer(string path, BrokerService service, BlockLog blocks, List<string> hello)
        {
            this.path = path;
            this.service = service;
            this.blocks = blocks;
            this.hello = hello;
        }

        public void SetChild(int pid)
        {
            child = pid;
            ExitingSince = null;
            if (pid != 0) { GamePid = 0; Hello = false; }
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
                ThreadPool.QueueUserWorkItem(_ => Serve(connection));
            }
        }

        /// The peer's process and user (SO_PEERCRED).
        static (int Pid, uint Uid) Peer(Socket s)
        {
            Span<byte> credentials = stackalloc byte[12];
            int n = s.GetRawSocketOption(1 /* SOL_SOCKET */, 17 /* SO_PEERCRED */, credentials);
            if (n < 12) return (0, uint.MaxValue);
            return (BitConverter.ToInt32(credentials), BitConverter.ToUInt32(credentials[4..]));
        }

        [DllImport("libc")] static extern uint getuid();

        /// Whether a connection to one of the launcher's sockets is the game's: made by its
        /// watcher (the launcher's child), as the user.
        public bool IsWatcher(Socket connection)
        {
            var (pid, uid) = Peer(connection);
            return pid != 0 && pid == child && uid == getuid();
        }

        void Serve(Socket connection)
        {
            using (connection)
            using (var stream = new NetworkStream(connection, ownsSocket: false))
            {
                try
                {
                    var (pid, uid) = Peer(connection);
                    if (pid == 0 || pid != child || uid != getuid()) return;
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
                        // The peer is the game's watcher, a new one each start (a restart's
                        // game starts clean).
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
        }

        static JsonObject Ok() => new() { ["ok"] = true };

        (JsonObject, byte[]) Handle(JsonObject request, byte[] body)
        {
            switch (request["op"]?.GetValue<string>())
            {
                case "hello":
                    // The game's word for its process, kept only when it is the watcher's child:
                    // the launcher ends that process if it hangs (kill), and a mod could name any
                    // other of the user's.
                    int said = request["pid"]?.GetValue<int>() ?? 0;
                    if (IsGame(said)) GamePid = said;
                    else
                    {
                        lock (nativeBlocks) nativeBlocks.Add($"sandbox blocked: the game's hello named process {said}, not the game (the watcher's child): refused");
                        return (new JsonObject { ["ok"] = false, ["error"] = "bad-request", ["message"] = "not the game's process" }, []);
                    }
                    Hello = true;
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
                case "exiting":
                    ExitingWhy = BlockLog.Clean(request["why"] is System.Text.Json.Nodes.JsonValue why && why.TryGetValue<string>(out var w) ? w : "?", 200);
                    ExitingSince = DateTime.UtcNow;
                    return (Ok(), []);
                case "menu":
                    if (!MenuReached)
                    {
                        MenuReached = true;
                        if (OnMenu is { } onMenu) new Thread(() => onMenu()) { IsBackground = true, Name = "Sandbox trial" }.Start();
                    }
                    return (Ok(), []);
                case "block":
                    if (request["record"] is JsonObject record)
                    {
                        var copy = BlockLog.Sanitize(record);
                        // The watcher's own (a native connect refused): told at the game's end too.
                        if (copy["native"]?.GetValue<bool>() == true && blocks.Add(copy))
                            lock (nativeBlocks) nativeBlocks.Add(SandboxBlocks.Line(copy["kind"]?.GetValue<string>() ?? "?", copy["target"]?.GetValue<string>() ?? "?",
                                copy["who"]?.GetValue<string>() ?? "?", copy["detail"]?.GetValue<string>() ?? "", null, []));
                        else if (copy["native"]?.GetValue<bool>() != true) blocks.Add(copy);
                    }
                    return (Ok(), []);
                default:
                    return (new JsonObject { ["ok"] = false, ["error"] = "bad-request", ["message"] = "unknown op" }, []);
            }
        }

        /// Whether `pid` is the game: a child of the watcher, the launcher's child.
        public bool IsGame(int pid) => pid > 0 && child > 0 && ParentOf(pid) == child;

        /// A process's parent (/proc/PID/stat's fourth field, after the name in parentheses), or 0.
        static int ParentOf(int pid)
        {
            try
            {
                var stat = File.ReadAllText($"/proc/{pid}/stat");
                var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                return fields.Length > 1 && int.TryParse(fields[1], out var parent) ? parent : 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return 0;
            }
        }

        /// The refusals the watcher saw (native code's connects), for Player.log at the end.
        public List<string> NativeBlocks()
        {
            lock (nativeBlocks) return nativeBlocks.ToList();
        }

        public void Dispose()
        {
            stopping = true;
            try { listener.Dispose(); } catch (SocketException) { }
            accepting?.Join(2000);
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}
