#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using OniMoono.Host;
using Xunit;

namespace OniMoono.Tests
{
    /// One Moono game at a time (src/OniMoono.Host/SingleInstance.cs, compiled in here): which
    /// starts make the check, its names, the Linux lock; and App.Restart starting the game again
    /// once however often it is called (RestartOnce), on a stand-in for the game's App.
    public sealed class SingleInstanceTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "oni-moono-single-" + Guid.NewGuid().ToString("N"));
        readonly Dictionary<string, string> env = new();

        public SingleInstanceTests() => Directory.CreateDirectory(dir);

        public void Dispose() => Directory.Delete(dir, true);

        string? Why(bool sandboxChild = false, bool windows = false, bool linux = true, params string[] args) =>
            SingleInstance.WhyOff(Options.Parse(["--game", "/g", .. args])!, sandboxChild, name => env.TryGetValue(name, out var v) ? v : null, windows, linux);

        [Fact]
        public void APlayersStartChecksOnWindowsAndLinux()
        {
            Assert.Null(Why());
            Assert.Null(Why(windows: true, linux: false));
            Assert.Null(Why(args: ["--no-focus", "-screen-width", "1280", "--", "/g/OxygenNotIncluded", "-moddev"]));
            Assert.Equal("macOS (the original's player makes no such check there)", Why(windows: false, linux: false));
            Assert.Equal("the game in the sandbox (its launcher made the check)", Why(sandboxChild: true, windows: true, linux: false));
        }

        [Fact]
        public void TestAndToolRunsSkipTheCheck()
        {
            Assert.Equal("a test run: --run-home", Why(args: ["--run-home", Path.Combine(dir, "home")]));
            Assert.Equal("a headless run", Why(args: ["--headless"]));
            Assert.Equal("a headless run", Why(args: ["--batchmode"]));
            Assert.Equal("a run that ends by itself (--frames)", Why(args: ["--frames", "600"]));
            Assert.Equal("a check run", Why(args: ["--check-types"]));
            Assert.Equal("a check run", Why(args: ["--test-native-crash", "exit"]));
            env["ONI_CONTAINED"] = "1";
            Assert.Equal("a test run: scripts/contain.sh", Why());
            env.Clear();
            env["RUNQ_JOB"] = "42";
            Assert.Equal("a test run: runq", Why());
            env.Clear();
            env["ONI_MOONO_STEAM_ROOTS"] = "";
            Assert.Equal("a test run: ONI_MOONO_STEAM_ROOTS", Why());
        }

        [Fact]
        public void AllowMultipleWinsOverEverything()
        {
            Assert.Equal("--allow-multiple", Why(args: ["--allow-multiple"]));
            env[SingleInstance.AllowVariable] = "1";
            Assert.Equal("ONI_MOONO_ALLOW_MULTIPLE=1", Why());
            env[SingleInstance.TestVariable] = "check";
            Assert.Equal("ONI_MOONO_ALLOW_MULTIPLE=1", Why());
            env.Remove(SingleInstance.AllowVariable);
            Assert.Equal("--allow-multiple", Why(args: ["--allow-multiple"]));
        }

        [Fact]
        public void ATestsOwnNameTurnsItOnInATestRun()
        {
            env[SingleInstance.TestVariable] = "check-restart-1234";
            env["ONI_CONTAINED"] = "1";
            Assert.Null(Why(args: ["--run-home", Path.Combine(dir, "home"), "--headless", "--frames", "600"]));
            Assert.Equal("the game in the sandbox (its launcher made the check)", Why(sandboxChild: true));
            Assert.Equal("OniMoono.Running", SingleInstance.Name(null));
            Assert.Equal("OniMoono.Running", SingleInstance.Name(""));
            var named = SingleInstance.Name("check-restart-1234");
            Assert.StartsWith("OniMoono.Running.Test.", named);
            Assert.Matches("^[A-Za-z0-9.]+$", named);
            Assert.NotEqual(named, SingleInstance.Name("check-restart-1235"));
        }

        [Fact]
        public void TheLinuxLockIsInTheUsersRuntimeFolder()
        {
            env["XDG_RUNTIME_DIR"] = dir;
            Assert.Equal(Path.Combine(dir, "OniMoono.Running.lock"), SingleInstance.LockPath("OniMoono.Running", name => env.TryGetValue(name, out var v) ? v : null));
            env["XDG_RUNTIME_DIR"] = Path.Combine(dir, "missing");
            Assert.Equal(Path.Combine(Path.GetTempPath(), $"OniMoono.Running.{Environment.UserName}.lock"),
                SingleInstance.LockPath("OniMoono.Running", name => env.TryGetValue(name, out var v) ? v : null));
        }

        [Fact]
        public void TheLinuxLockLetsOneHolderInAndNamesItToTheNext()
        {
            if (!OperatingSystem.IsLinux()) Assert.Skip("the Linux lock");
            var path = Path.Combine(dir, "OniMoono.Running.lock");
            var (first, none) = SingleInstance.TakeLinux(path, TimeSpan.Zero);
            Assert.NotNull(first);
            Assert.Equal(0, none);
            // flock's lock is the open file's: a second open, even in this process, is refused.
            var (second, other) = SingleInstance.TakeLinux(path, TimeSpan.Zero);
            Assert.Null(second);
            Assert.Equal(0, other);
            // Let go (as at exit): the file names the holder, as Unity's unity.lock, and the next
            // start takes it.
            first!.Dispose();
            Assert.Equal(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), File.ReadAllText(path).Trim());
            var (third, _) = SingleInstance.TakeLinux(path, TimeSpan.Zero);
            Assert.NotNull(third);
            third!.Dispose();
        }

        [Fact]
        public void ALinuxStartWaitsForAHolderThatIsQuittingOnly()
        {
            if (!OperatingSystem.IsLinux()) Assert.Skip("the Linux lock");
            var path = Path.Combine(dir, "OniMoono.Running.lock");
            var (first, _) = SingleInstance.TakeLinux(path, TimeSpan.Zero);
            Assert.NotNull(first);
            // Not quitting: refused at once, however long the wait allowed.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.Null(SingleInstance.TakeLinux(path, TimeSpan.FromSeconds(10)).Taken);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"took {clock.Elapsed}");
            // Quitting, and gone 0.5 s later: taken once it is.
            first!.MarkQuitting();
            Assert.True(File.Exists(path + ".quitting"));
            var release = new System.Threading.Thread(() => { System.Threading.Thread.Sleep(500); first.Dispose(); });
            release.Start();
            clock.Restart();
            var (second, _) = SingleInstance.TakeLinux(path, TimeSpan.FromSeconds(10));
            Assert.NotNull(second);
            Assert.InRange(clock.Elapsed.TotalSeconds, 0.3, 5);
            // The holder's quitting mark goes with the new holder.
            Assert.False(File.Exists(path + ".quitting"));
            // Quitting but never gone: given up after the wait.
            second!.MarkQuitting();
            clock.Restart();
            Assert.Null(SingleInstance.TakeLinux(path, TimeSpan.FromSeconds(1)).Taken);
            Assert.InRange(clock.Elapsed.TotalSeconds, 0.9, 5);
            second.Dispose();
            release.Join();
        }

        /// A stand-in for the game's App: Restart starts a Restarter (counted) and quits.
        public sealed class StandInApp
        {
            public static int Restarters, Quits;
            public static bool FailNext;

            public void Restart()
            {
                if (FailNext)
                {
                    FailNext = false;
                    throw new System.ComponentModel.Win32Exception("The system cannot find the file specified");
                }
                Restarters++;
                Quit();
            }

            public static void Quit() => Quits++;
        }

        [Fact]
        public void AppRestartStartsOneRestarterHoweverOftenItIsCalled()
        {
            RestartOnce.Reset();
            Assert.True(RestartOnce.Patch(typeof(StandInApp)));
            try
            {
                var app = new StandInApp();
                // A failed start counts for nothing: the next call tries again.
                StandInApp.FailNext = true;
                Assert.Throws<System.ComponentModel.Win32Exception>(app.Restart);
                Assert.Equal(0, StandInApp.Restarters);
                // ONI Together's: one call for each Steam mod installed.
                for (int i = 0; i < 30; i++) app.Restart();
                Assert.Equal(1, StandInApp.Restarters);
                Assert.Equal(30, StandInApp.Quits);
            }
            finally
            {
                new HarmonyLib.Harmony("OniMoono.Host.RestartOnce").UnpatchAll("OniMoono.Host.RestartOnce");
                RestartOnce.Reset();
            }
        }

        [Fact]
        public void ACopyNotFromSteamRestartsWithMoonosRestarter()
        {
            // #181: Windows, not Steam's copy (Epic's), or forced by check-restart.sh.
            Assert.True(RestartOnce.Own(windows: true, steamCopy: false, forced: false));
            Assert.False(RestartOnce.Own(windows: true, steamCopy: true, forced: false));
            Assert.True(RestartOnce.Own(windows: true, steamCopy: true, forced: true));
            Assert.False(RestartOnce.Own(windows: false, steamCopy: false, forced: true));
            RestartOnce.Reset();
            var started = new List<System.Diagnostics.ProcessStartInfo>();
            var start = RestartOnce.Start;
            RestartOnce.Start = started.Add;
            int restarters = StandInApp.Restarters, quits = StandInApp.Quits;
            Assert.True(RestartOnce.Patch(typeof(StandInApp), ownRestart: true));
            try
            {
                var app = new StandInApp();
                for (int i = 0; i < 3; i++) app.Restart();
                // The game's own Restart never ran; Moono's started one Restarter and each call quit.
                Assert.Equal(restarters, StandInApp.Restarters);
                Assert.Equal(quits + 3, StandInApp.Quits);
                var info = Assert.Single(started);
                var exe = Path.GetFullPath(Environment.ProcessPath!);
                Assert.Equal(Path.Combine(Path.GetDirectoryName(exe)!, "Restarter.exe"), info.FileName);
                Assert.StartsWith("\"" + exe + "\"", info.Arguments, StringComparison.Ordinal);
                Assert.True(info.UseShellExecute);
            }
            finally
            {
                new HarmonyLib.Harmony("OniMoono.Host.RestartOnce").UnpatchAll("OniMoono.Host.RestartOnce");
                RestartOnce.Reset();
                RestartOnce.Start = start;
                StandInApp.Quits = quits;
            }
        }

        [Fact]
        public void AStartWithEpicsOneTimeLoginCodeQuitsAndTellsThePlayer()
        {
            // #181: Legendary's start (the Epic Games Launcher's is the same), redacted.
            string[] epic = ["OxygenNotIncluded.exe", "-AUTH_LOGIN=unused", "-AUTH_PASSWORD=code", "-AUTH_TYPE=exchangecode",
                "-epicapp=Lotus", "-epicenv=Prod", "-EpicPortal", "-epicusername=name", "-epicuserid=id", "-epiclocale=en", "-epicsandboxid=sandbox"];
            Assert.True(RestartOnce.OneTimeEpicLogin(epic));
            Assert.True(RestartOnce.OneTimeEpicLogin(["-auth_type=ExchangeCode"]));
            Assert.False(RestartOnce.OneTimeEpicLogin(["OxygenNotIncluded.exe"]));
            Assert.False(RestartOnce.OneTimeEpicLogin(["-AUTH_TYPE=refreshtoken", "-EpicPortal"]));
            foreach (bool own in new[] { true, false })
            {
                RestartOnce.Reset();
                var started = new List<System.Diagnostics.ProcessStartInfo>();
                var told = new List<string>();
                var (start, arguments, tell) = (RestartOnce.Start, RestartOnce.Arguments, RestartOnce.TellAtQuit);
                RestartOnce.Start = started.Add;
                RestartOnce.Arguments = () => epic;
                RestartOnce.TellAtQuit = told.Add;
                int restarters = StandInApp.Restarters, quits = StandInApp.Quits;
                Assert.True(RestartOnce.Patch(typeof(StandInApp), ownRestart: own));
                try
                {
                    var app = new StandInApp();
                    for (int i = 0; i < 3; i++) app.Restart();
                    // Nothing starts the game again; each call quits; the player is told once.
                    Assert.Empty(started);
                    Assert.Equal(restarters, StandInApp.Restarters);
                    Assert.Equal(quits + 3, StandInApp.Quits);
                    Assert.Equal(OniMoono.Host.Launch.StartText.Text(null, OniMoono.Host.Launch.StartText.EpicRestart), Assert.Single(told));
                }
                finally
                {
                    new HarmonyLib.Harmony("OniMoono.Host.RestartOnce").UnpatchAll("OniMoono.Host.RestartOnce");
                    RestartOnce.Reset();
                    (RestartOnce.Start, RestartOnce.Arguments, RestartOnce.TellAtQuit) = (start, arguments, tell);
                    StandInApp.Quits = quits;
                }
            }
        }

        /// The game's LocString, as the label swap reads it: text, key, SetKey.
        public sealed class StandInLocString
        {
            public StandInLocString(string text) => this.text = text;
            public string text { get; }
            public string key { get; private set; } = "";
            public void SetKey(string key) => this.key = key;
        }

        static class StandInModDialogsRestart { public static StandInLocString OK = new("RESTART"); }
        static class StandInTranslationsScreen { public static StandInLocString RESTART = new("NEU STARTEN"); }
        static class StandInModErrors { public static StandInLocString CLOSE = new("SCHLIESSEN"); }

        [Fact]
        public void WithEpicsOneTimeLoginTheRestartButtonsSayClose()
        {
            StandInModDialogsRestart.OK.SetKey("STRINGS.UI.FRONTEND.MOD_DIALOGS.RESTART.OK");
            var types = new Dictionary<string, Type>
            {
                ["STRINGS.UI+FRONTEND+MOD_DIALOGS+RESTART"] = typeof(StandInModDialogsRestart),
                ["STRINGS.UI+FRONTEND+TRANSLATIONS_SCREEN"] = typeof(StandInTranslationsScreen),
                ["STRINGS.UI+FRONTEND+MOD_ERRORS"] = typeof(StandInModErrors),
                // METRICS_OPTIONS_SCREEN missing: skipped.
            };
            Assert.Equal(2, RestartOnce.SwapRestartLabels(name => types.GetValueOrDefault(name)));
            Assert.Equal("SCHLIESSEN", StandInModDialogsRestart.OK.text);
            Assert.Equal("STRINGS.UI.FRONTEND.MOD_DIALOGS.RESTART.OK", StandInModDialogsRestart.OK.key);
            Assert.Equal("SCHLIESSEN", StandInTranslationsScreen.RESTART.text);
            // No Close label: nothing changes.
            StandInTranslationsScreen.RESTART = new("NEU STARTEN");
            types.Remove("STRINGS.UI+FRONTEND+MOD_ERRORS");
            Assert.Equal(0, RestartOnce.SwapRestartLabels(name => types.GetValueOrDefault(name)));
            Assert.Equal("NEU STARTEN", StandInTranslationsScreen.RESTART.text);
        }
    }
}
