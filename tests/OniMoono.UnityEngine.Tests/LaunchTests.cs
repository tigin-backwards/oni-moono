#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OniMoono.Engine.Platform;
using OniMoono.Host.Launch;
using Xunit;

namespace OniMoono.Tests
{
    /// The standalone launch (src/OniMoono.Host/Launch, compiled in here) on made-up Steam
    /// installs: library folders, appmanifests (complete, update pending, missing), the
    /// client's registry.vdf, a test start command. Nothing here reads or starts the real
    /// Steam: every Machine names its own roots (SteamLibrary.RootsVariable).
    public sealed class LaunchTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "oni-moono-launch-" + Guid.NewGuid().ToString("N"));
        readonly Dictionary<string, string> env = new();

        public LaunchTests() => Directory.CreateDirectory(dir);
        public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

        SteamLibrary.Machine Machine(bool windows = false, bool mac = false) => new()
        {
            Windows = windows,
            Mac = mac,
            Home = Path.Combine(dir, "home"),
            Env = name => env.TryGetValue(name, out var v) ? v : null,
            Registry = (_, _) => null,
        };

        /// A Steam install at ROOT with the given extra libraries, and the game in `gameIn`
        /// (the root or a library) with an appmanifest of `stateFlags` (null: none).
        string Steam(string name, string[] libraries, string? gameIn, int? stateFlags)
        {
            var root = Path.Combine(dir, name);
            Directory.CreateDirectory(Path.Combine(root, "steamapps"));
            var vdf = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + root.Replace("\\", "\\\\") + "\"\n\t}\n";
            for (int i = 0; i < libraries.Length; i++)
            {
                Directory.CreateDirectory(Path.Combine(libraries[i], "steamapps"));
                vdf += $"\t\"{i + 1}\"\n\t{{\n\t\t\"path\"\t\t\"{libraries[i].Replace("\\", "\\\\")}\"\n\t\t\"apps\" {{ \"457140\" \"1\" }}\n\t}}\n";
            }
            File.WriteAllText(Path.Combine(root, "steamapps", "libraryfolders.vdf"), vdf + "}\n");
            if (gameIn != null) Game(gameIn, stateFlags);
            return root;
        }

        static void Game(string library, int? stateFlags)
        {
            Directory.CreateDirectory(Path.Combine(library, "steamapps", "common", "OxygenNotIncluded", "OxygenNotIncluded_Data", "Managed"));
            if (stateFlags != null)
                File.WriteAllText(Path.Combine(library, "steamapps", "appmanifest_457140.acf"),
                    $"\"AppState\"\n{{\n\t\"appid\"\t\t\"457140\"\n\t\"name\"\t\t\"Oxygen Not Included\"\n\t\"StateFlags\"\t\t\"{stateFlags}\"\n\t\"installdir\"\t\t\"OxygenNotIncluded\"\n\t\"buildid\"\t\t\"20000000\"\n}}\n");
        }

        /// The client as running and logged in (registry.vdf in the test root, with this test's pid).
        static void Running(string root, bool loggedIn = true) =>
            File.WriteAllText(Path.Combine(root, "registry.vdf"),
                $"\"Registry\"\n{{\n\"HKCU\"\n{{\n\"Software\"\n{{\n\"Valve\"\n{{\n\"Steam\"\n{{\n\"ActiveProcess\"\n{{\n\"pid\"\t\"{Environment.ProcessId}\"\n\"ActiveUser\"\t\"{(loggedIn ? 1234 : 0)}\"\n}}\n}}\n}}\n}}\n}}\n}}\n");

        StandaloneLaunch.Plan Decide(Func<IReadOnlyList<SteamLibrary.GameInstall>, int?>? choose = null, bool steamCommand = false, bool gameGiven = false, List<string>? clientLog = null)
        {
            var machine = Machine();
            var library = new SteamLibrary(machine);
            var client = new SteamClient(library, machine, (clientLog ?? new List<string>()).Add) { Sleep = _ => System.Threading.Thread.Sleep(20) };
            return StandaloneLaunch.Decide(steamCommand, gameGiven, library, client, Path.Combine(dir, "launch.json"),
                choose ?? (_ => throw new InvalidOperationException("asked")), TimeSpan.FromSeconds(10));
        }

        [Fact]
        public void VdfReadsBlocksEscapesAndComments()
        {
            var vdf = Vdf.Parse("// a comment\n\"A\"\n{\n  \"path\"  \"C:\\\\Steam \\\"x\\\"\"\n  \"Inner\" { \"k\" \"v\" }\n  bare value\n}\n");
            var a = vdf.Block("a")!;
            Assert.Equal("C:\\Steam \"x\"", a.Value("PATH"));
            Assert.Equal("v", a.Path("inner")!.Value("k"));
            Assert.Equal("value", a.Value("bare"));
            Assert.Empty(Vdf.Parse("\"broken\" {").Block("broken")!.Entries);
        }

        [Fact]
        public void SteamCommandAndDirectStartsAreUnchanged()
        {
            Assert.Equal(StandaloneLaunch.Mode.SteamCommand, Decide(steamCommand: true).Mode);
            Assert.Equal(StandaloneLaunch.Mode.Direct, Decide(gameGiven: true).Mode);
        }

        /// A game folder named `name` with the plugin files `plugins` (paths under Plugins) and,
        /// when `appIdFile`, steam_appid.txt.
        string GameFolder(string name, string[] plugins, bool appIdFile = false)
        {
            var game = Path.Combine(dir, name);
            var pluginsDir = Path.Combine(game, "OxygenNotIncluded_Data", "Plugins");
            Directory.CreateDirectory(pluginsDir);
            foreach (var plugin in plugins)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(pluginsDir, plugin))!);
                File.WriteAllText(Path.Combine(pluginsDir, plugin), "");
            }
            if (appIdFile) File.WriteAllText(Path.Combine(game, "steam_appid.txt"), SteamLibrary.AppId);
            return game;
        }

        StandaloneLaunch.Plan Direct(string game, bool windows, string? noSteamStart, List<string> clientLog)
        {
            var machine = Machine();
            var library = new SteamLibrary(machine);
            var client = new SteamClient(library, machine, clientLog.Add) { Sleep = _ => System.Threading.Thread.Sleep(20) };
            return StandaloneLaunch.Direct(game, windows, noSteamStart, library, client, TimeSpan.FromSeconds(10));
        }

        [Fact]
        public void DirectStartOfASteamCopySetsTheAppId()
        {
            var root = Steam("steam", [], null, null);
            Running(root);
            env[SteamLibrary.RootsVariable] = root;
            // The Windows and Linux Steam builds' plugins (U60), and a folder with steam_appid.txt alone.
            var windows = GameFolder("win", ["x86_64/steam_api64.dll", "ARM64/EOSSDK-Win64-Shippingarm64.dll"]);
            var linux = GameFolder("linux", ["AnyCPU/libsteam_api.so"]);
            var appIdFile = GameFolder("appid", [], appIdFile: true);
            foreach (var (game, isWindows) in new[] { (windows, true), (linux, false), (appIdFile, false), (appIdFile, true) })
            {
                var log = new List<string>();
                var plan = Direct(game, isWindows, null, log);
                Assert.Equal(StandaloneLaunch.Mode.Direct, plan.Mode);
                Assert.True(plan.SteamAppId, game);
                Assert.Contains(plan.Log, l => l == "launch: direct (--game): SteamAppId=457140 set (a Steam copy)");
                Assert.Empty(log); // Steam is running: nothing started
            }
        }

        [Fact]
        public void DirectStartOfANonSteamCopyLeavesTheAppIdAndSteamAlone()
        {
            env[SteamLibrary.RootsVariable] = Steam("steam", [], null, null);
            var marker = Path.Combine(dir, "started");
            env[SteamClient.StartVariable] = $"touch '{marker}'";
            // An Epic copy: EOS's plugins, no steam_api; and the Linux library on a Windows start.
            var epic = GameFolder("epic", ["x86_64/EOSSDK-Win64-Shipping.dll"]);
            var linux = GameFolder("linux", ["AnyCPU/libsteam_api.so"]);
            foreach (var (game, isWindows) in new[] { (epic, true), (epic, false), (linux, true) })
            {
                var log = new List<string>();
                var plan = Direct(game, isWindows, null, log);
                Assert.Equal(StandaloneLaunch.Mode.Direct, plan.Mode);
                Assert.False(plan.SteamAppId);
                Assert.Contains("not a Steam copy", Assert.Single(plan.Log));
                Assert.Empty(log);
            }
            Assert.False(File.Exists(marker));
        }

        [Fact]
        public void DirectStartStartsSteamUnlessATestRunOrAStandInSteamApi()
        {
            var root = Steam("steam", [], null, null);
            env[SteamLibrary.RootsVariable] = root;
            var game = GameFolder("game", ["AnyCPU/libsteam_api.so"]);
            Directory.CreateDirectory(Path.Combine(dir, "later"));
            Running(Path.Combine(dir, "later"));
            var marker = Path.Combine(dir, "started");
            env[SteamClient.StartVariable] = $"touch '{marker}'; sleep 0.2; cp '{Path.Combine(dir, "later", "registry.vdf")}' '{Path.Combine(root, "registry.vdf")}'";

            // A reason not to: Steam is neither started nor waited for, and the app id is still set.
            var log = new List<string>();
            var plan = Direct(game, false, "--native-override steam_api", log);
            Assert.Equal(StandaloneLaunch.Mode.Direct, plan.Mode);
            Assert.True(plan.SteamAppId);
            Assert.Contains(plan.Log, l => l == "launch: direct (--game): Steam not started or waited for (--native-override steam_api)");
            Assert.Empty(log);
            Assert.False(File.Exists(marker));

            // No reason: Steam is started and waited for.
            plan = Direct(game, false, null, log);
            Assert.Equal(StandaloneLaunch.Mode.Direct, plan.Mode);
            Assert.True(plan.SteamAppId);
            Assert.Contains(log, l => l.Contains("starting it"));
            Assert.Contains(log, l => l.Contains("Steam is up"));
            Assert.True(File.Exists(marker));

            // Steam that never comes up: the copy starts as it is, without the app id.
            File.Delete(Path.Combine(root, "registry.vdf"));
            env.Remove(SteamClient.StartVariable);
            plan = Direct(game, false, null, new List<string>());
            Assert.Equal(StandaloneLaunch.Mode.Direct, plan.Mode);
            Assert.False(plan.SteamAppId);
            Assert.Null(plan.Message);
            Assert.Contains(plan.Log, l => l == "launch: direct (--game): Steam isn't running; the game starts as it is, SteamAppId not set");
        }

        [Fact]
        public void TestRunsAndStandInSteamApisDoNotStartSteam()
        {
            var library = new SteamLibrary(Machine());
            string? Reason(params string[] args) => LaunchStep.NoSteamStart(OniMoono.Host.Options.Parse(["--game", "/g", .. args])!, library, name => env.TryGetValue(name, out var v) ? v : null);
            Assert.Null(Reason());
            Assert.Equal("--native-override steam_api", Reason("--native-override", "steam_api=/stub/libsteam_api.so"));
            Assert.Equal("--native-override steam_api64", Reason("--native-override", "steam_api64=C:/stub/steam_api64.dll"));
            Assert.Null(Reason("--native-override", "SimDLL=/sim/libSimDLL.so"));
            Assert.Equal("a test run: --run-home", Reason("--run-home", Path.Combine(dir, "home")));
            Assert.Equal("a headless run", Reason("--headless"));
            Assert.Equal("a check run", Reason("--check-natives"));
            env["ONI_CONTAINED"] = "1";
            Assert.Equal("a test run: scripts/contain.sh", Reason());
            env.Remove("ONI_CONTAINED");
            env[SteamLibrary.RootsVariable] = Path.Combine(dir, "none");
            Assert.Equal("a test run: " + SteamLibrary.RootsVariable, Reason());
        }

        [Fact]
        public void CompleteInstallInALibraryStartsStandalone()
        {
            var library = Path.Combine(dir, "lib2");
            var root = Steam("steam", [library], library, 4);
            Running(root);
            env[SteamLibrary.RootsVariable] = root;
            var plan = Decide();
            Assert.Equal(StandaloneLaunch.Mode.Standalone, plan.Mode);
            Assert.Equal(Path.Combine(library, "steamapps", "common", "OxygenNotIncluded"), plan.GameDir);
            Assert.Contains(plan.Log, l => l.Contains("started directly, not by Steam: Steam Cloud syncs on the next start from Steam"));
        }

        [Theory]
        [InlineData(6)]    // fully installed, update required
        [InlineData(1026)] // update running
        [InlineData(2)]    // update required, not fully installed
        [InlineData(null)] // no appmanifest
        public void PendingUpdateOrIncompleteInstallOpensSteamsGamePage(int? flags)
        {
            var root = Steam("steam", [], dir + "/steam", flags);
            Running(root);
            env[SteamLibrary.RootsVariable] = root;
            var plan = Decide();
            Assert.Equal(StandaloneLaunch.Mode.HandOff, plan.Mode);
            // Never rungameid: the launch options could start the original game.
            Assert.Equal("steam://nav/games/details/457140", plan.Url);
            Assert.NotNull(plan.Message);
        }

        [Fact]
        public void NoGameFails()
        {
            env[SteamLibrary.RootsVariable] = Steam("steam", [], null, null);
            var plan = Decide();
            Assert.Equal(StandaloneLaunch.Mode.Failed, plan.Mode);
            Assert.Contains("wasn't found", plan.Message);
        }

        [Fact]
        public void SeveralInstallsAskOnceAndRemember()
        {
            var a = Steam("steam", [], dir + "/steam", 4);
            var other = Path.Combine(dir, "other");
            var b = Steam("steam2", [other], other, 4);
            Running(a);
            env[SteamLibrary.RootsVariable] = a + Path.PathSeparator + b;
            int asked = 0;
            var first = Decide(installs => { asked++; Assert.Equal(2, installs.Count); return 1; });
            Assert.Equal(StandaloneLaunch.Mode.Standalone, first.Mode);
            Assert.Equal(Path.Combine(other, "steamapps", "common", "OxygenNotIncluded"), first.GameDir);
            var second = Decide(); // asking again throws
            Assert.Equal(first.GameDir, second.GameDir);
            Assert.Equal(1, asked);
            Assert.Equal(StandaloneLaunch.Mode.Failed, new Func<StandaloneLaunch.Plan>(() =>
            {
                File.Delete(Path.Combine(dir, "launch.json"));
                return Decide(_ => null);
            })().Mode);
        }

        [Fact]
        public void SteamNotRunningIsStartedAndWaitedFor()
        {
            var root = Steam("steam", [], dir + "/steam", 4);
            env[SteamLibrary.RootsVariable] = root;
            // The test double's start: writes the running, logged-in client's registry.vdf.
            Directory.CreateDirectory(Path.Combine(dir, "later"));
            Running(Path.Combine(dir, "later"));
            env[SteamClient.StartVariable] = $"sleep 0.2; cp '{Path.Combine(dir, "later", "registry.vdf")}' '{Path.Combine(root, "registry.vdf")}'";
            var log = new List<string>();
            var plan = Decide(clientLog: log);
            Assert.Equal(StandaloneLaunch.Mode.Standalone, plan.Mode);
            Assert.Contains(log, l => l.Contains("starting it"));
            Assert.Contains(log, l => l.Contains("Steam is up"));
        }

        [Fact]
        public void SteamThatNeverComesUpFails()
        {
            var root = Steam("steam", [], dir + "/steam", 4);
            env[SteamLibrary.RootsVariable] = root;
            // No start command in a test run: nothing is started.
            var plan = Decide();
            Assert.Equal(StandaloneLaunch.Mode.Failed, plan.Mode);
            Running(root, loggedIn: false);
            var machine = Machine();
            var library = new SteamLibrary(machine);
            var clock = TimeSpan.Zero;
            var client = new SteamClient(library, machine, _ => { }) { Elapsed = () => clock, Sleep = d => clock += d };
            Assert.False(client.EnsureRunning(null, TimeSpan.FromSeconds(90)));
            Assert.True(clock >= TimeSpan.FromSeconds(90));
        }

        [Fact]
        public void LinuxPlacesAreSetupsAndALinkedRootCountsOnce()
        {
            // The places setup.sh looks in on Linux, in its order (its steam_roots off macOS).
            var setup = File.ReadAllText(Path.Combine(RepoRoot(), "setup.sh"));
            var places = System.Text.RegularExpressions.Regex.Matches(setup.Substring(setup.IndexOf("steam_roots=(\"$HOME/.steam/steam\"", StringComparison.Ordinal)), "\"\\$HOME/([^\"]+)\"")
                .Select(m => m.Groups[1].Value).Take(4).ToArray();
            Assert.Equal(SteamLibrary.LinuxRoots, places);
            // setup.ps1 reads the registry's SteamPath, as SteamLibrary does on Windows.
            Assert.Contains(@"'HKCU:\Software\Valve\Steam'", File.ReadAllText(Path.Combine(RepoRoot(), "setup.ps1")));
            Assert.Contains(".SteamPath", File.ReadAllText(Path.Combine(RepoRoot(), "setup.ps1")));
            // build.sh and build.ps1 find the game through setup's own lookup, not places of their own.
            var buildSh = File.ReadAllText(Path.Combine(RepoRoot(), "build.sh"));
            Assert.Contains("setup.sh\" --print-game", buildSh);
            Assert.DoesNotContain("steam_roots", buildSh);
            var buildPs1 = File.ReadAllText(Path.Combine(RepoRoot(), "build.ps1"));
            Assert.Contains("-PrintGame", buildPs1);
            Assert.DoesNotContain("SteamPath", buildPs1);

            var home = Path.Combine(dir, "home");
            var real = Path.Combine(home, ".local", "share", "Steam");
            Directory.CreateDirectory(Path.Combine(real, "steamapps"));
            File.WriteAllText(Path.Combine(real, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\" { }");
            Game(real, 4);
            Directory.CreateDirectory(Path.Combine(home, ".steam"));
            File.CreateSymbolicLink(Path.Combine(home, ".steam", "steam"), real);
            var library = new SteamLibrary(Machine());
            Assert.Single(library.Roots());
            Assert.Single(library.GameInstalls());
        }

        [Fact]
        public void WindowsFindsSteamThroughTheRegistry()
        {
            var root = Steam("steam", [], dir + "/steam", 4);
            var machine = Machine(windows: true);
            machine.Registry = (key, name) => key == @"Software\Valve\Steam" && name == "SteamPath" ? root : null;
            var installs = new SteamLibrary(machine).GameInstalls();
            Assert.Single(installs);
            Assert.True(installs[0].Manifest!.Ready);
        }

        [Fact]
        public void MacFindsSteamInApplicationSupport()
        {
            var home = Path.Combine(dir, "home");
            var root = Path.Combine(home, "Library", "Application Support", "Steam");
            Directory.CreateDirectory(Path.Combine(root, "steamapps"));
            File.WriteAllText(Path.Combine(root, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\" { }");
            // The Mac's game folder holds the bundle, no OxygenNotIncluded_Data; no appmanifest.
            var game = Path.Combine(root, "steamapps", "common", "OxygenNotIncluded");
            Directory.CreateDirectory(Path.Combine(game, "OxygenNotIncluded.app", "Contents", "Resources", "Data"));
            // Linux's places are not looked in on a Mac.
            Game(Path.Combine(home, ".local", "share", "Steam"), 4);
            var library = new SteamLibrary(Machine(mac: true));
            var installs = library.GameInstalls();
            Assert.Single(installs);
            Assert.Equal(game, installs[0].Dir);
            Assert.Equal(GameLayout.DefaultMacSteamInstall(home), installs[0].Dir);
            // The client's state in registry.vdf in Steam's folder.
            Running(root);
            Assert.Equal((true, true), library.ClientState(pid => pid == Environment.ProcessId));
            Assert.Equal(Path.Combine(home, "Library", "Application Support", "oni-moono", "launch.json"), StandaloneLaunch.MemoryPath(null, Machine(mac: true)));
        }

        [Fact]
        public void MacDialogsGoThroughOsascript()
        {
            var ran = new List<string>();
            var dialog = Dialog(new() { ["osascript"] = (0, "") }, ran);
            dialog.Mac = true;
            env.Remove("DISPLAY");
            Assert.Equal("osascript", dialog.Tell("a \"b\" & c", error: true, test: false));
            // The message is an argument of the script, not part of its text.
            Assert.Equal(["osascript -e on run argv -e display dialog (item 1 of argv) with title \"Moono\" buttons {\"OK\"} default button 1 with icon stop -e end run a \"b\" & c"], ran);
            ran.Clear();
            var chooser = Dialog(new() { ["osascript"] = (0, "1\n") }, ran);
            chooser.Mac = true;
            Assert.Equal((true, 1), chooser.Choose("Which?", ["/a", "/b"], test: false));
            Assert.EndsWith("-e end run Which? /a /b", ran[0]);
            // Canceled: nothing back.
            var canceled = Dialog(new() { ["osascript"] = (0, "\n") }, ran);
            canceled.Mac = true;
            Assert.Equal((true, (int?)null), canceled.Choose("Which?", ["/a", "/b"], test: false));
            // Quiet in test runs.
            Assert.Null(dialog.Tell("x", error: true, test: true));
        }

        [Fact]
        public void OptionsTellAStandaloneStart()
        {
            Assert.False(OniMoono.Host.Options.Parse([])!.GameDirGiven);
            Assert.True(OniMoono.Host.Options.Parse(["--game", "/x"])!.GameDirGiven);
            var steam = OniMoono.Host.Options.Parse(["--", "/games/OxygenNotIncluded/OxygenNotIncluded.exe"]);
            Assert.True(steam!.GameDirGiven);
            Assert.Equal("1.0", OniMoono.Host.Options.Parse(["--use-version", "1.0"])!.UseVersion);
        }

        /// A DesktopDialog whose programs are made up: `installed` maps a tool to its exit code
        /// and output; the others can't be started. `ran` records each attempt.
        DesktopDialog Dialog(Dictionary<string, (int, string)> installed, List<string> ran, bool errorTerminal = false, bool inputTerminal = false)
        {
            env["DISPLAY"] = ":99";
            return new DesktopDialog
            {
                Env = name => env.TryGetValue(name, out var v) ? v : null,
                Run = (tool, args) =>
                {
                    ran.Add(tool + " " + string.Join(" ", args));
                    return installed.TryGetValue(tool, out var r) ? r : null;
                },
                ErrorIsTerminal = errorTerminal,
                InputIsTerminal = inputTerminal,
                Mac = false,
            };
        }

        [Fact]
        public void DialogsTryZenityThenKdialogThenNotifySend()
        {
            var ran = new List<string>();
            Assert.Equal("zenity", Dialog(new() { ["zenity"] = (0, ""), ["kdialog"] = (0, "") }, ran).Tell("a <b> & c", error: true, test: false));
            Assert.Equal(["zenity --error --title=Moono --text=a &lt;b&gt; &amp; c --width=420"], ran);

            ran.Clear();
            Assert.Equal("kdialog", Dialog(new() { ["kdialog"] = (0, "") }, ran).Tell("hi", error: false, test: false));
            Assert.Equal(["zenity --info --title=Moono --text=hi --width=420", "kdialog --title Moono --msgbox hi"], ran);

            // zenity that fails (255: no GTK) and no kdialog: a notification.
            ran.Clear();
            Assert.Equal("notify-send", Dialog(new() { ["zenity"] = (255, ""), ["notify-send"] = (0, "") }, ran).Tell("x", error: true, test: false));
            Assert.Equal(3, ran.Count);
            Assert.StartsWith("notify-send --app-name=Moono --urgency=critical --icon=dialog-error Moono x", ran[2]);

            // Closed with Escape is still seen; notify-send's 1 (no notification server) isn't.
            ran.Clear();
            Assert.Equal("zenity", Dialog(new() { ["zenity"] = (1, "") }, ran).Tell("x", error: true, test: false));
            ran.Clear();
            Assert.Null(Dialog(new() { ["notify-send"] = (1, "") }, ran).Tell("x", error: true, test: false));
            Assert.Equal(3, ran.Count);
        }

        [Fact]
        public void DialogsOnlyWithoutATerminalOutsideTests()
        {
            var tools = new Dictionary<string, (int, string)> { ["zenity"] = (0, "") };
            var ran = new List<string>();
            Assert.Null(Dialog(tools, ran, errorTerminal: true).Tell("x", error: true, test: false));
            Assert.Null(Dialog(tools, ran).Tell("x", error: true, test: true));
            env[DesktopDialog.NoDialogVariable] = "1";
            Assert.Null(Dialog(tools, ran).Tell("x", error: true, test: false));
            env.Remove(DesktopDialog.NoDialogVariable);
            var noDisplay = Dialog(tools, ran);
            env.Remove("DISPLAY");
            Assert.Null(noDisplay.Tell("x", error: true, test: false));
            env["WAYLAND_DISPLAY"] = "wayland-0";
            Assert.Equal("zenity", noDisplay.Tell("x", error: true, test: false));
            Assert.Single(ran);
        }

        [Fact]
        public void AQuitErrorStaysOnScreenOutsideTestRuns()
        {
            var shown = new List<string>();
            var ran = new List<string>();
            Func<string, string?> lookup = name => env.TryGetValue(name, out var v) ? v : null;
            Assert.Equal("message box", StandaloneLaunch.TellBeforeQuit("Vulkan stopped working", true, lookup, shown.Add, Dialog(new(), ran)));
            Assert.Equal(["Vulkan stopped working"], shown);
            Assert.Equal("zenity", StandaloneLaunch.TellBeforeQuit("x", false, lookup, shown.Add, Dialog(new() { ["zenity"] = (0, "") }, ran)));
            Assert.StartsWith("zenity --error ", ran[0]);
            Assert.StartsWith("none: stderr", StandaloneLaunch.TellBeforeQuit("x", false, lookup, shown.Add, Dialog(new(), ran, errorTerminal: true)));
            // Test runs: never a box nor a dialog.
            env[DesktopDialog.NoDialogVariable] = "1";
            ran.Clear();
            Assert.Equal("none: ONI_HOST_NO_DIALOG=1", StandaloneLaunch.TellBeforeQuit("x", true, lookup, shown.Add, Dialog(new(), ran)));
            Assert.Equal("none: ONI_HOST_NO_DIALOG=1", StandaloneLaunch.TellBeforeQuit("x", false, lookup, shown.Add, Dialog(new() { ["zenity"] = (0, "") }, ran)));
            env.Remove(DesktopDialog.NoDialogVariable);
            Assert.Single(shown);
            Assert.Empty(ran);
        }

        [Fact]
        public void ChooserAsksThroughADialogWithoutATerminal()
        {
            var installs = new List<SteamLibrary.GameInstall>
            {
                new("/a/OxygenNotIncluded", "/a", new("/a", SteamLibrary.Sandbox.None), null),
                new("/b/OxygenNotIncluded", "/b", new("/b", SteamLibrary.Sandbox.None), null),
            };
            var ran = new List<string>();
            // zenity prints the hidden index column of the row chosen.
            Assert.Equal(1, StandaloneLaunch.Choose(installs, Machine(), false, Dialog(new() { ["zenity"] = (0, "1\n") }, ran)));
            Assert.Contains("--hide-column=1 --print-column=1 --width=640 --height=320 0 /a/OxygenNotIncluded 1 /b/OxygenNotIncluded", ran[0]);
            // Canceled: none chosen.
            Assert.Null(StandaloneLaunch.Choose(installs, Machine(), false, Dialog(new() { ["zenity"] = (1, "") }, ran)));
            // kdialog's menu prints the tag.
            ran.Clear();
            Assert.Equal(0, StandaloneLaunch.Choose(installs, Machine(), false, Dialog(new() { ["kdialog"] = (0, "0\n") }, ran)));
            Assert.Equal(2, ran.Count);
            Assert.StartsWith("kdialog --title Moono --menu ", ran[1]);
            // No chooser at all, or dialogs off: the first install.
            Assert.Equal(0, StandaloneLaunch.Choose(installs, Machine(), false, Dialog(new(), ran)));
            env[DesktopDialog.NoDialogVariable] = "1";
            ran.Clear();
            Assert.Equal(0, StandaloneLaunch.Choose(installs, Machine(), false, Dialog(new() { ["zenity"] = (0, "1") }, ran)));
            Assert.Empty(ran);
            // A test run never asks.
            env.Remove(DesktopDialog.NoDialogVariable);
            Assert.Null(StandaloneLaunch.Choose(installs, Machine(), true, Dialog(new() { ["zenity"] = (0, "1") }, ran)));
            Assert.Empty(ran);
        }

        static string RepoRoot() => TestRepo.Root;
    }
}
