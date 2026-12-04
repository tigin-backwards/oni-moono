#nullable enable
using System;
using System.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;

namespace OniMoono.Host.Sandbox
{
    /// The game's side of the sandbox (docs/SANDBOX.md): this process runs in the launcher's
    /// AppContainer when ONI_MOONO_SANDBOX holds the launcher's hand-over (Handover). It skips
    /// the launch step the launcher did, takes its folders from the hand-over (the container can't
    /// look up known folders), sends its HTTP, its browser pages and its restart through the
    /// launcher, has Steam answered by the broker (SteamStandIn), and tells each refusal (SandboxBlocks).
    internal sealed class SandboxChild
    {
        public const string Variable = "ONI_MOONO_SANDBOX";

        /// What the launcher hands over: the pipe, the game's folder, the user's folders the game
        /// reads (the run home's in a test run), the PlayerPrefs key, its block log, Moono's player
        /// folder, the sandbox's level (SandboxLevels: relaxed, standard or strict), and the user's
        /// fonts folder when it is shared (the container's LOCALAPPDATA is its own). Steam's state
        /// comes from the broker (SteamStandIn) on Windows. macOS, whose Steam client runs in the
        /// game, also hands over the folders shared for writing and for reading, which Steam's
        /// calls that take a path are held to (SandboxSteamMac).
        public sealed record Handover(string Pipe, string GameDir, string Documents, string Profile, string LocalLow, string PrefsKey,
            string BlockLog, string PlayerDir, string? UpdatesFrom, string Level, string[]? Writable = null, string[]? Readable = null,
            string? UserFonts = null)
        {
            public string ToJson() => JsonSerializer.Serialize(this);
            public static Handover? Parse(string? json)
            {
                if (string.IsNullOrEmpty(json)) return null;
                try { return JsonSerializer.Deserialize<Handover>(json); }
                catch (JsonException) { return null; }
            }
        }

        public static SandboxChild? Current { get; private set; }

        /// The level this game runs at (SandboxLevels): off outside the sandbox.
        public static string RunningLevel => Current?.Given.Level ?? SandboxLevels.Off;
        public readonly Handover Given;
        /// The container's own folder (LOCALAPPDATA in the sandbox).
        readonly string containerLocal;

        SandboxChild(Handover given)
        {
            Given = given;
            containerLocal = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath();
        }

        /// This process's hand-over, read once at start (null outside the sandbox).
        /// On macOS the process puts itself in the sandbox here, before anything else runs
        /// (EnterMac): a hand-over without the profile, or a profile that can't be applied, ends
        /// it (exit 78), never a game outside the sandbox the launcher started it for.
        public static SandboxChild? FromEnvironment()
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) return null;
            var given = Handover.Parse(Environment.GetEnvironmentVariable(Variable));
            if (given == null) return null;
            Environment.SetEnvironmentVariable(Variable, null);
            if (OperatingSystem.IsMacOS()) EnterMac();
            if (OperatingSystem.IsLinux()) SandboxLinuxChild.Enforce();
            // The engine's font lookup (SystemFonts) reads the user's fonts folder from here.
            if (given.UserFonts != null) AppContext.SetData("OniMoono.UserFontsFolder", given.UserFonts);
            BrokerClient.PipeName = given.Pipe;
            OniMoono.Host.Install.VersionedStart.UpdatesFrom = given.UpdatesFrom;
            return Current = new SandboxChild(given);
        }

        /// The launcher's profile (SandboxLauncherMac.ProfileVariable: its text and parameters),
        /// after quarantining every file this process writes (SandboxMac.QuarantineWrites).
        [SupportedOSPlatform("macos")]
        static void EnterMac()
        {
            var json = Environment.GetEnvironmentVariable(SandboxLauncherMac.ProfileVariable);
            Environment.SetEnvironmentVariable(SandboxLauncherMac.ProfileVariable, null);
            string? why;
            try
            {
                var given = JsonNode.Parse(json ?? "") as JsonObject ?? throw new FormatException("not a JSON object");
                var text = given["text"]?.GetValue<string>() ?? throw new FormatException("no profile");
                var parameters = (given["parameters"] as JsonArray ?? throw new FormatException("no parameters")).Select(p => p?.GetValue<string>() ?? "").ToArray();
                why = SandboxMac.QuarantineWrites("io.github.tigin-backwards.OniMoono") is { } q ? "the quarantine of what it writes: " + q
                    : SandboxMac.Apply(text, parameters) is { } a ? "the profile: " + a
                    : !SandboxMac.IsSandboxed(Environment.ProcessId) ? "the profile was applied but sandbox_check says no sandbox"
                    : null;
            }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
            {
                why = "the launcher's profile could not be read: " + e.Message;
            }
            if (why == null)
            {
                MonoModHelper.Active = true;
                return;
            }
            Console.Error.WriteLine($"sandbox: this game was started to run in Moono's sandbox and could not enter it ({why}); it ends");
            Environment.Exit(78);
        }

        /// Known folders as the launcher found them, first thing (the log's path hiding and the
        /// game read them): Documents and the profile the user's, local and roaming application
        /// data the container's own.
        public void RedirectFolders()
        {
            var harmony = new Harmony("OniMoono.Host.Sandbox.Folders");
            var withOption = typeof(Environment).GetMethod(nameof(Environment.GetFolderPath), [typeof(Environment.SpecialFolder), typeof(Environment.SpecialFolderOption)])!;
            var plain = typeof(Environment).GetMethod(nameof(Environment.GetFolderPath), [typeof(Environment.SpecialFolder)])!;
            harmony.Patch(withOption, prefix: new HarmonyMethod(typeof(SandboxChild), nameof(FolderPrefix)));
            harmony.Patch(plain, prefix: new HarmonyMethod(typeof(SandboxChild), nameof(FolderPrefix)));
            try { Directory.CreateDirectory(Path.Combine(containerLocal, "Roaming")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        static bool FolderPrefix(Environment.SpecialFolder folder, ref string __result)
        {
            var c = Current!;
            switch (folder)
            {
                case Environment.SpecialFolder.MyDocuments:
                    __result = c.Given.Documents;
                    return false;
                case Environment.SpecialFolder.UserProfile:
                    __result = c.Given.Profile;
                    return false;
                case Environment.SpecialFolder.LocalApplicationData:
                    __result = c.containerLocal;
                    return false;
                case Environment.SpecialFolder.ApplicationData:
                    __result = Path.Combine(c.containerLocal, "Roaming");
                    return false;
                default:
                    return true;
            }
        }

        /// Once the game's types load: tells the launcher when the main menu is up (`menu`), for a
        /// level on trial (SandboxProbation) and the hint after a start that ended before it.
        public static void WatchMenu()
        {
            var mainMenu = AccessTools.TypeByName("MainMenu");
            var spawn = mainMenu != null ? AccessTools.Method(mainMenu, "OnSpawn") : null;
            if (spawn != null) new Harmony("OniMoono.Host.Sandbox.Menu").Patch(spawn, postfix: new HarmonyMethod(typeof(SandboxChild), nameof(MenuReached)));
        }

        static int menuTold;

        static void MenuReached()
        {
            if (Interlocked.Exchange(ref menuTold, 1) == 0) BrokerClient.Post(new JsonObject { ["op"] = "menu" });
        }

        /// Once the log is open: the launcher's lines, the block reports, and the routes through
        /// the launcher.
        public void Install(string dataDir, Action<string> log)
        {
            try
            {
                var hello = BrokerClient.Call(new JsonObject { ["op"] = "hello", ["pid"] = Environment.ProcessId });
                foreach (var line in (hello["log"] as JsonArray ?? new JsonArray()).Select(n => n?.GetValue<string>() ?? "")) log(line);
            }
            catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException)
            {
                log($"sandbox: the launcher could not be reached ({e.Message}); the game runs without the network, the browser and Steam");
            }
            if (OperatingSystem.IsLinux()) log("sandbox: " + SandboxLinuxChild.Applied());
            log($"sandbox: this game runs in Moono's sandbox ({(OperatingSystem.IsMacOS() ? "a Seatbelt profile" : OperatingSystem.IsLinux() ? "Landlock and seccomp" : "an LPAC AppContainer")}). Every refusal is a \"sandbox blocked:\" line here and a record in the launcher's block log, {Given.BlockLog}, one JSON object a line (kind, target, detail, error, who, mod, assembly, workshopId, stack, time)");
            SandboxBlocks.Log = log;
            SandboxBlocks.BlockLogPath = Given.BlockLog;
            SandboxBlocks.Send = record => BrokerClient.Post(new JsonObject { ["op"] = "block", ["record"] = record });
            // The mods folder: the game's own folder's on Linux, else Documents'.
            SandboxBlocks.ModsFolder = OperatingSystem.IsLinux() ? Path.Combine(Given.LocalLow, "mods") : Path.Combine(Given.Documents, "Klei", "OxygenNotIncluded", "mods");
            SandboxBlocks.OwnFolders = [Path.GetFullPath(dataDir), AppContext.BaseDirectory, Path.GetDirectoryName(typeof(object).Assembly.Location)!];
            SandboxBlocks.WatchExceptions();
            // A mod's own calls of Windows (its P/Invokes, its DLLs), refused without an exception.
            if (OperatingSystem.IsWindows()) log(NativeBlocks.Install(SandboxBlocks.ModsFolder, Given.Level == SandboxLevels.Relaxed));

            var harmony = new Harmony("OniMoono.Host.Sandbox");
            // Relaxed: the container has the internet itself (internetClient); else every HTTP
            // request goes through the launcher.
            if (Given.Level == SandboxLevels.Relaxed) log("sandbox: relaxed: the game reaches the internet itself (not the local machine or network)");
            else SandboxNet.Install(harmony);
            harmony.Patch(AccessTools.Method(typeof(Process), nameof(Process.Start), Type.EmptyTypes), prefix: new HarmonyMethod(typeof(SandboxChild), nameof(StartPrefix)));
            // A registry refusal names no key (SecurityException): told at the call, with its key.
            if (OperatingSystem.IsWindows())
            {
                var key = typeof(Microsoft.Win32.RegistryKey);
                foreach (var method in new[]
                {
                    AccessTools.Method(key, nameof(Microsoft.Win32.RegistryKey.OpenSubKey), [typeof(string), typeof(bool)]),
                    AccessTools.Method(key, nameof(Microsoft.Win32.RegistryKey.CreateSubKey), [typeof(string)]),
                    AccessTools.Method(key, nameof(Microsoft.Win32.RegistryKey.CreateSubKey), [typeof(string), typeof(bool)]),
                    AccessTools.Method(key, nameof(Microsoft.Win32.RegistryKey.SetValue), [typeof(string), typeof(object)]),
                    AccessTools.Method(key, nameof(Microsoft.Win32.RegistryKey.DeleteValue), [typeof(string)]),
                })
                    harmony.Patch(method, finalizer: new HarmonyMethod(typeof(SandboxChild), nameof(RegistryFinalizer)));
            }
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (!args.IsTerminating) return;
                try { BrokerClient.Call(new JsonObject { ["op"] = "exiting", ["why"] = "an unhandled exception" }); }
                catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException) { }
            };
            if (OperatingSystem.IsWindows())
            {
                Steam.SteamLayout.Use();
                Steam.SteamStandIn.Install(Given.PlayerDir, log);
            }
            if (OperatingSystem.IsMacOS())
            {
                SandboxSteamMac.Prepare(AssemblyPolicy.PluginPath("steam_api"), Given.Writable ?? [], Given.Readable ?? [], log);
                if (SandboxSteamMac.LeftOut) GamePlugins.Refused.UnionWith(["steam_api", "steam_api64"]);
            }
            if (OperatingSystem.IsWindows()) TestSandboxProbe.Start(log);
            if (OperatingSystem.IsMacOS()) TestSandboxProbeMac.Start(Given.LocalLow, log);
            if (OperatingSystem.IsLinux())
            {
                SandboxSteamLinux.Prepare(AssemblyPolicy.PluginPath("steam_api"), Given.Writable ?? [], Given.Readable ?? [], log);
                if (SandboxSteamLinux.LeftOut) GamePlugins.Refused.UnionWith(["steam_api", "steam_api64"]);
                TestSandboxProbeLinux.Start(log, Given);
            }
        }

        static Exception? RegistryFinalizer(object __instance, System.Reflection.MethodBase __originalMethod, object[] __args, Exception? __exception)
        {
            if (__exception is System.Security.SecurityException or UnauthorizedAccessException && OperatingSystem.IsWindows())
                SandboxBlocks.Report("registry", $"{((Microsoft.Win32.RegistryKey)__instance).Name}\\{__args[0]}", $"RegistryKey.{__originalMethod.Name}",
                    error: $"{__exception.GetType().Name}: {__exception.Message}");
            return __exception;
        }

        /// Process.Start in the sandbox (every overload ends in the instance Start this replaces),
        /// as StartRoute sorts it: a web page goes to the launcher (the browser, when the policy
        /// allows the page); a folder in the game's folders opens in Explorer through the launcher;
        /// the Restarter (App.Restart) and Steam's start of this game (`steam://rungameid/457140`,
        /// the DLC screen's) ask the launcher to start the game again once it exits. Anything else
        /// is told, and then fails quietly, as a start that started nothing: the instance Start
        /// returns false and the static ones null, never an exception into a mod that doesn't
        /// catch one.
        static bool StartPrefix(Process __instance, ref bool __result)
        {
            __result = false;
            var info = __instance.StartInfo;
            var file = info.FileName ?? "";
            var arguments = info.ArgumentList.Count > 0 ? info.ArgumentList.ToList() : null;
            var route = StartRoute.Of(file, arguments, info.Arguments ?? "", path => Directory.Exists(path),
                OperatingSystem.IsLinux() ? Path.Combine(Current!.Given.PlayerDir, "Restarter") : null);
            switch (route.Kind)
            {
                case StartRoute.Route.Page:
                {
                    var caller = SandboxBlocks.Caller(1).Record;
                    try
                    {
                        var answer = BrokerClient.Call(new JsonObject { ["op"] = "open", ["url"] = route.Target, ["caller"] = caller });
                        if (answer["error"]?.GetValue<string>() == "blocked")
                            SandboxBlocks.Report("browser", new Uri(route.Target).Host, answer["why"]?.GetValue<string>() ?? "", toLauncher: false, caller: caller);
                    }
                    catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException)
                    {
                        SandboxBlocks.Report("browser", route.Target, "the launcher could not be reached", error: e.Message);
                    }
                    return false;
                }
                case StartRoute.Route.Folder:
                {
                    var caller = SandboxBlocks.Caller(1).Record;
                    try
                    {
                        var answer = BrokerClient.Call(new JsonObject { ["op"] = "folder", ["path"] = route.Target, ["select"] = route.Select, ["caller"] = caller });
                        if (answer["error"]?.GetValue<string>() == "blocked")
                            SandboxBlocks.Report("folder", route.Target, answer["why"]?.GetValue<string>() ?? "", toLauncher: false, caller: caller);
                    }
                    catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException)
                    {
                        SandboxBlocks.Report("folder", route.Target, "the launcher could not be reached", error: e.Message);
                    }
                    return false;
                }
                case StartRoute.Route.Restart:
                    try
                    {
                        BrokerClient.Call(new JsonObject { ["op"] = "restart" });
                        SandboxBlocks.Log($"sandbox: the game asked to restart ({route.Target}); the launcher starts it again once it exits");
                    }
                    catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException)
                    {
                        SandboxBlocks.Log($"sandbox: the restart could not be asked for ({e.Message}); start the game again yourself");
                    }
                    return false;
                default:
                    SandboxBlocks.Report("process", route.Target, route.Why);
                    return false;
            }
        }
    }
}
