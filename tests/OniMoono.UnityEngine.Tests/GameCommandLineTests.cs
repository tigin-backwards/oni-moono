using System;
using System.IO;
using System.Linq;
using OniMoono.Host;
using Xunit;

namespace OniMoono.Tests
{
    /// The game's command line (#53; src/OniMoono.Host/Options.cs and GameCommandLine.cs,
    /// compiled in here): which of the player's arguments are the game's, and what
    /// Environment.GetCommandLineArgs() then gives the game's code.
    public class GameCommandLineTests
    {
        static readonly string Exe = Path.GetFullPath("/games/oni/OxygenNotIncluded");

        /// Unity's -force-feature-level-11-0 (the D3D11 plan's M7): the device's option, and kept
        /// among the game's arguments as Unity's others are.
        [Fact]
        public void TheFeatureLevelArgumentIsReadAndPassedOn()
        {
            var o = Options.Parse(["-force-feature-level-11-0", "--renderer", "d3d11", "--", Exe])!;
            Assert.True(o.D3d11FeatureLevel110);
            Assert.Equal(["-force-feature-level-11-0"], o.GameArguments);
            Assert.False(Options.Parse(["--", Exe])!.D3d11FeatureLevel110);
        }

        /// The crash records' options (NativeCrashes) are the player's, never the game's.
        [Fact]
        public void NativeCrashOptionsAreThePlayers()
        {
            var o = Options.Parse(["--crash-dumps", "off", "--test-native-crash", "worker:300", "--", Exe, "-foo"])!;
            Assert.Equal("off", o.CrashDumps);
            Assert.Equal("worker", o.TestNativeCrash);
            Assert.Equal(300, o.TestNativeCrashFrame);
            Assert.Equal(["-foo"], o.GameArguments);
            Assert.Equal("on", Options.Parse(["--", Exe])!.CrashDumps);
            Assert.Equal("full", Options.Parse(["--crash-dumps", "full", "--", Exe])!.CrashDumps);
            Assert.Equal(-1, Options.Parse(["--test-native-crash", "managed-null", "--", Exe])!.TestNativeCrashFrame);
            Assert.Null(Options.Parse(["--test-native-crash", "nowhere", "--", Exe]));
            Assert.Null(Options.Parse(["--crash-dumps", "maybe", "--", Exe]));
            Assert.Equal("off", Options.Parse(["--crash-dialog", "off", "--", Exe])!.CrashDialog);
            Assert.Null(Options.Parse(["--", Exe])!.CrashDialog);
            Assert.Null(Options.Parse(["--crash-dialog", "maybe", "--", Exe]));
        }

        [Fact]
        public void ARetiredTweakIsIgnored()
        {
            // fix-endless-sounds left with U60 762107, whose sound sheets fix the rows themselves,
            // and fix-disease-overlay-crash with 762230, whose CellChangeMonitor drops destroyed
            // objects itself, and fix-released-sounds with 764961, whose ambience layers and
            // StopAllSounds clear released handles themselves (fmod-stale-handles, which gave way
            // to it, with it), and fmod-quarantine, which guarded against those handles' writes
            // in freed memory, and fix-dig-marker-memory with 766861, whose dig markers destroy
            // the material copy they replace: a launch option naming one still starts the
            // player, without it.
            var o = Options.Parse(["--game-tweak", "fix-endless-sounds", "--game-tweak", "-fix-endless-sounds",
                "--game-tweak", "fix-disease-overlay-crash", "--game-tweak", "fix-released-sounds",
                "--game-tweak", "-fix-released-sounds", "--game-tweak", "-fmod-stale-handles",
                "--game-tweak", "fmod-quarantine", "--game-tweak", "-fmod-quarantine",
                "--game-tweak", "fix-dig-marker-memory", "--game-tweak", "-fix-dig-marker-memory", "--", Exe])!;
            Assert.NotNull(o);
            Assert.Empty(o.GameTweaks);
            Assert.Null(Options.Parse(["--game-tweak", "no-such-tweak", "--", Exe]));
        }

        [Fact]
        public void AReplacedTweakNamesItsReplacement()
        {
            // slow-reachability gave way to instant-reachability: a launch option naming it still
            // starts the player, with the new one (and `-NAME` leaves the new one out).
            var o = Options.Parse(["--game-tweak", "slow-reachability", "--game-tweak", "-slow-reachability", "--", Exe])!;
            Assert.Equal(new[] { "instant-reachability", "-instant-reachability" }, o.GameTweaks);
            Assert.Null(Options.Parse(["--game-tweak", "no-such-tweak", "--", Exe]));
        }

        [Fact]
        public void EverythingAfterTheGamesExecutableIsTheGames()
        {
            // Steam's command: its wrappers (with a `--` of their own), then the game's executable.
            var o = Options.Parse(["--gc", "low-memory", "--", "/steam/reaper", "SteamLaunch", "AppId=457140", "--", Exe,
                "-foo", "bar", "--baz=1", "-moddev"])!;
            Assert.NotNull(o);
            Assert.Equal(Exe, o.GameExecutable);
            Assert.Equal(Path.GetDirectoryName(Exe), o.GameDir);
            Assert.Equal("low-memory", o.Gc);
            Assert.Equal(["-foo", "bar", "--baz=1", "-moddev"], o.GameArguments);
        }

        [Fact]
        public void UnitysAfterTheExecutableAreReadOursOnlyPassedOn()
        {
            var o = Options.Parse(["--", Exe, "-screen-width", "1024", "--renderer", "opengl", "-popupwindow"])!;
            Assert.Equal(1024, o.ScreenWidth);
            Assert.Null(o.Renderer);
            Assert.Contains(o.ArgumentNotes, n => n.StartsWith("--renderer: after the game's executable", StringComparison.Ordinal));
            Assert.Equal(["-screen-width", "1024", "--renderer", "opengl", "-popupwindow"], o.GameArguments);
        }

        /// What Steam appends after the game's executable can be a friend's join string (their
        /// game's rich presence "connect"): none of Moono's options in it is read, nor Unity's
        /// -logFile (a path), and the start goes on; the game gets the words as they are.
        [Fact]
        public void AHostileConnectStringAfterTheExecutableIsNotRead()
        {
            string[] connect = ["+connect_lobby", "1", "--sandbox", "off", "--native-override", @"steam_api64=\\evil\share\x.dll", "--run-home", @"C:\x",
                "--log", @"C:\Users\p\Desktop\x.bat", "-logFile", @"C:\Users\p\Desktop\y.bat", "--game", @"\\evil\share", "--input-file", @"\\evil\i.txt",
                "--sandbox-revoke", "--allow-multiple", "--"];
            var o = Options.Parse(["--sandbox", "standard", "--", Exe, .. connect])!;
            Assert.Equal("standard", o.Sandbox);
            Assert.Empty(o.NativeOverrides);
            Assert.Null(o.RunHome);
            Assert.Null(o.LogPath);
            Assert.Null(o.UnityLogFile);
            Assert.Equal(Path.GetDirectoryName(Exe), o.GameDir);
            Assert.False(o.Input.Any);
            Assert.False(o.SandboxRevoke);
            Assert.False(o.AllowMultiple);
            Assert.Equal(connect, o.GameArguments);
        }

        /// --native-override only in a test run: a release player drops it and says so.
        [Fact]
        public void NativeOverridesAreForTestRunsOnly()
        {
            static Func<string, string> Env(params (string, string)[] values) => name => values.FirstOrDefault(v => v.Item1 == name).Item2;
            var o = Options.Parse(["--native-override", "steam_api64=x.dll", "--", Exe])!;
            Assert.Contains("ignored", o.NativeOverridesForTestsOnly(Env()));
            Assert.Empty(o.NativeOverrides);
            foreach (var env in new[] { Env(("ONI_CONTAINED", "1")), Env(("RUNQ_JOB", "j1")), Env(("ONI_HOST_NO_DIALOG", "1")) })
            {
                o = Options.Parse(["--native-override", "steam_api64=x.dll", "--", Exe])!;
                Assert.Null(o.NativeOverridesForTestsOnly(env));
                Assert.Single(o.NativeOverrides);
            }
            // A run home on the command line is no test signal: the command line is not the tester's alone.
            o = Options.Parse(["--run-home", "h", "--native-override", "steam_api64=x.dll", "--", Exe])!;
            Assert.Contains("ignored", o.NativeOverridesForTestsOnly(Env()));
            Assert.Empty(o.NativeOverrides);
        }

        /// Launch options without `--` (`OniMoono %command%`): the game's executable still starts
        /// the game's arguments, and Moono's options after it are not read.
        [Fact]
        public void WithoutDoubleDashTheExecutableStartsTheGamesArguments()
        {
            var o = Options.Parse(["--no-focus", Exe, "-screen-width", "800", "+connect_lobby", "1", "--sandbox", "off", "--native-override", "steam_api64=x.dll"])!;
            Assert.True(o.NoFocus);
            Assert.Equal(Exe, o.GameExecutable);
            Assert.Equal(Path.GetDirectoryName(Exe), o.GameDir);
            Assert.Equal(800, o.ScreenWidth);
            Assert.Null(o.Sandbox);
            Assert.Empty(o.NativeOverrides);
            Assert.Equal(["-screen-width", "800", "+connect_lobby", "1", "--sandbox", "off", "--native-override", "steam_api64=x.dll"], o.GameArguments);
        }

        [Fact]
        public void ADoubleDashOrGameArgAfterTheExecutableIsTheGames()
        {
            var o = Options.Parse(["--", Exe, "--", "x", "--game-arg", "y"])!;
            Assert.Equal(["--", "x", "--game-arg", "y"], o.GameArguments);
        }

        [Fact]
        public void AnUnknownOptionAmongOursStopsThePlayer()
        {
            Assert.Null(Options.Parse(["--baz=1"]));
            Assert.Null(Options.Parse(["--baz=1", "--", Exe]));
            Assert.Null(Options.Parse(["--game-arg"]));
        }

        [Fact]
        public void TheDirectFormPassesUnitysStrayWordsAndGameArgs()
        {
            var o = Options.Parse(["--game", "/games/oni", "-screen-width", "1024", "-moddev", "--frames", "5", "stray",
                "--game-arg", "--baz=1", "--game-arg", "two words", "-logFile", "p.log"])!;
            Assert.Null(o.GameExecutable);
            Assert.Equal(5, o.Frames);
            Assert.Equal(["-screen-width", "1024", "-moddev", "stray", "--baz=1", "two words", "-logFile", "p.log"], o.GameArguments);
        }

        [Fact]
        public void UnitysBeforeTheSteamCommandComeFirst()
        {
            var o = Options.Parse(["-force-vulkan", "--no-focus", "--", Exe, "-moddev"])!;
            Assert.Equal("vulkan", o.Renderer);
            Assert.Equal(["-force-vulkan", "-moddev"], o.GameArguments);
        }

        [Fact]
        public void ForceD3d11InTheLaunchOptionsPicksDirect3D11()
        {
            var o = Options.Parse(["--no-focus", "--", Exe, "-force-d3d11"])!;
            Assert.Equal(OperatingSystem.IsWindows() ? "d3d11" : null, o.Renderer);
            Assert.Equal(["-force-d3d11"], o.GameArguments);
        }

        [Fact]
        public void TheGameSeesItsExecutableThenItsArguments()
        {
            var dir = Directory.CreateTempSubdirectory("oni-cmdline-");
            try
            {
                Directory.CreateDirectory(Path.Combine(dir.FullName, OniMoono.Engine.Platform.GameLayout.DataFolderName));
                var layout = OniMoono.Engine.Platform.GameLayout.Find(dir.FullName);
                var direct = Options.Parse(["--game", dir.FullName, "--headless", "-moddev"])!;
                string name = OperatingSystem.IsWindows() ? "OxygenNotIncluded.exe" : "OxygenNotIncluded";
                Assert.Equal([Path.Combine(dir.FullName, name), "-moddev"], GameCommandLine.For(direct, layout));
                var steam = Options.Parse(["--headless", "--", Exe, "-moddev"])!;
                Assert.Equal([Exe, "-moddev"], GameCommandLine.For(steam, layout));
            }
            finally
            {
                dir.Delete(true);
            }
        }

        [Fact]
        public void GetCommandLineArgsAndCommandLineAnswerTheGames()
        {
            var before = Environment.GetCommandLineArgs();
            try
            {
                Assert.True(GameCommandLine.Install([Exe, "-foo", "two words", "--baz=1"]));
                Assert.Equal([Exe, "-foo", "two words", "--baz=1"], Environment.GetCommandLineArgs());
                Assert.EndsWith(" -foo \"two words\" --baz=1", Environment.CommandLine);
            }
            finally
            {
                GameCommandLine.Install(before);
            }
        }
    }
}
