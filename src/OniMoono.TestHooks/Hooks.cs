using System;
using System.IO;
using System.Linq;
using System.Reflection;
using OniMoono.Engine;
using OniMoono.Host;
using OniMoono.Host.Sandbox;

namespace OniMoono.TestHooks
{
    /// The test hooks' entry (docs/DEVELOPMENT.md, "Test hooks"): TestHookSeam.Load calls
    /// Register at the start of Main when this assembly is beside the player, before the options
    /// are read and before any renderer or game code runs. Every test switch the player knows is
    /// read here or in the files beside this one; none of them is in the player's own assemblies.
    public static class Hooks
    {
        public static void Register()
        {
            Func<string, string?> env = Environment.GetEnvironmentVariable;
            // The launcher presents the sandboxed game's pictures by default (docs/SANDBOX.md, "How
            // the game is shown"): "game" turns it off as --sandbox-present-game does; on Linux
            // "probe" opens the launcher's own probe window, for Steam's overlay; F12 timed on its
            // way to the game; the overlay opened by the launcher after N s.
            SandboxPresent.TestSetting = env("ONI_TEST_SANDBOX_PRESENT");
            // The camera trace of the pictures the launcher presents with the smooth camera off.
            SandboxPresent.TracePath = TestCameraTrace.Path;
            OniMoono.Desktop.Gl.LauncherWindow.Probe = env("ONI_TEST_SANDBOX_PRESENT_PROBE") == "1";
            if (int.TryParse(env("ONI_TEST_SANDBOX_PRESENT_ACTIVATE"), out int activate)) OniMoono.Desktop.Gl.LauncherProbeWindow.ActivateAfter = activate;
            TestHookSeam.Option = HookOptions.Read;
            TestHookSeam.Usage = HookOptions.Usage;
            TestHookSeam.Started = inSandbox =>
            {
                // The window's input taken late (TestCameraLoad), in the sandbox's launcher.
                if (!inSandbox) TestCameraLoad.InstallLauncher(OniMoono.Host.Launch.LaunchStep.Log.Add);
                if (OperatingSystem.IsWindows()) TestSandboxAudit.Load(inSandbox);
                // ONI_TEST_SANDBOX_STEAM_REFUSE=FILE: the Steam calls the broker refuses for the
                // real-Steam check (TestSteamRefuse), read in the launcher before the game starts.
                if (!inSandbox) OniMoono.Host.Sandbox.Steam.TestSteamRefuse.Install(env("ONI_TEST_SANDBOX_STEAM_REFUSE"));
                // ONI_TEST_SANDBOX_TUNNEL=stdio: the launcher's standard streams carry the e2e
                // tunnel to the sandboxed game's OniMcp and E2eDriver (TestTunnel).
                if (!inSandbox && TestTunnel.Asked && !OperatingSystem.IsMacOS()) TestTunnel.TakeStdio();
            };
            TestHookSeam.RestartArgumentsSet = TestAppRestart.Take;
            TestHookSeam.SandboxRunHomeLeftOut = () => env("ONI_TEST_SANDBOX_NO_RUN_HOME") == "1";
            // ONI_TEST_SANDBOX_DROP_CAPS=NAME,...: capabilities the Windows sandbox's game goes
            // without (lpacMedia: its sound device can't open, #219).
            if (env("ONI_TEST_SANDBOX_DROP_CAPS") is { Length: > 0 } drop)
            {
                var names = drop.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                TestHookSeam.SandboxCapabilities = caps => caps.Where(c => !names.Contains(c)).ToArray();
            }
            // ONI_TEST_SOUND_NOTICES_REFUSED=1: Windows' device-change notices taken as refused
            // for FMOD, with the sound device itself given (#227).
            TestHookSeam.SoundNoticesRefused = env("ONI_TEST_SOUND_NOTICES_REFUSED") == "1";
            // ONI_TEST_SANDBOX_OPENED=FILE: the pages and folders the sandbox's launcher checked and
            // didn't show, a line each (e2e's opened-urls.txt, as its stand-in xdg-open writes it).
            if (env("ONI_TEST_SANDBOX_OPENED") is { Length: > 0 } opened)
            {
                var gate = new object();
                TestHookSeam.SandboxNotShown = what => { lock (gate) File.AppendAllText(opened, what + "\n"); };
            }
            // The sandboxed game's camera trace (TestCameraTrace) goes to its Player.log.
            TestHookSeam.FirstGameEnvironment = () =>
            {
                var list = new System.Collections.Generic.List<(string, string)>();
                if (TestAppRestart.At >= 0) list.Add(("ONI_TEST_APP_RESTART", TestAppRestart.Value));
                if (TestCameraTrace.Path != null) list.Add(("ONI_TEST_CAMERA_TRACE", TestCameraTrace.Path));
                list.AddRange(TestCameraLoad.GameEnvironment());
                return list;
            };
            TestHookSeam.CrashesInstalled = options =>
            {
                if (options.TestNativeCrash == null || options.TestNativeCrashFrame >= 0) return false;
                NativeCrashTest.Test(options.TestNativeCrash);
                return true;
            };
            TestHookSeam.GameStarting = options =>
            {
                if (OperatingSystem.IsMacOS()) TestPrefsProbeMac.Start(EngineLog.Engine);
                if (options.AudioWav != null) AudioCapture.Install(options.AudioWav);
                TestCameraLoad.InstallGame(EngineLog.Engine);
                GitHubInstall(options, EngineLog.Engine);
                if (options.TestNativeCrash != null && options.TestNativeCrashFrame >= 0)
                {
                    var (what, at) = (options.TestNativeCrash, options.TestNativeCrashFrame);
                    TestHookSeam.FrameStarting = frame =>
                    {
                        if (frame == at) NativeCrashTest.Test(what);
                    };
                }
            };
            TestHookSeam.LauncherStarting = options => GitHubInstall(options, OniMoono.Host.Launch.LaunchStep.Log.Add);
            TestGitHubUpdate.Take();
            TestCameraInput.Install();
            TestCameraPointer.Install();
            OniMoono.Engine.Rendering.AsyncCamera.TracePaths = TestCameraTrace.Path != null;
            TestHookSeam.FrameEnded = frame =>
            {
                TestHang.Frame(frame);
                TestCameraInput.Frame(frame);
                TestCameraTrace.Frame();
                TestCameraLoad.Frame(frame);
                TestAppRestart.Frame(frame);
                TestGitHubUpdate.Frame(frame);
            };
            TestHookSeam.SandboxedGame = log =>
            {
                var given = SandboxChild.Current?.Given;
                TestSandboxOwnFolders.Start(log);
                if (OperatingSystem.IsWindows()) TestSandboxProbe.Start(log);
                if (OperatingSystem.IsMacOS() && given != null) TestSandboxProbeMac.Start(given.LocalLow, log);
                if (OperatingSystem.IsLinux() && given != null) TestSandboxProbeLinux.Start(log, given);
                if (!OperatingSystem.IsWindows() && given != null) TestFolderSwap.Start(given.LocalLow, log);
                if (TestTunnel.Asked && !OperatingSystem.IsMacOS())
                {
                    TestHookSeam.ModImage = TunnelHttp.Retarget.Image;
                    TestTunnel.Connect(log);
                }
            };
            // ONI_TEST_QUIT_DELAY_MS: the game's quit takes that much longer once agreed (a slow
            // quit, for scripts/check-restart.sh).
            if (int.TryParse(env("ONI_TEST_QUIT_DELAY_MS"), out int quitDelay) && quitDelay > 0)
                TestHookSeam.QuitAgreed = () =>
                {
                    EngineLog.Engine($"single instance: ONI_TEST_QUIT_DELAY_MS: the quit takes {quitDelay} ms more");
                    System.Threading.Thread.Sleep(quitDelay);
                };

            // ONI_TEST_SANDBOX_FOLDER_PAUSE_MS: the sandbox's launcher waits that long between a
            // folder's checks and its opening, the window the game's swap probe
            // (TestFolderSwap) uses.
            if (int.TryParse(env("ONI_TEST_SANDBOX_FOLDER_PAUSE_MS"), out int folderPause) && folderPause > 0)
                TestHookSeam.FolderChecked = _ => System.Threading.Thread.Sleep(folderPause);

            // ONI_TEST_GITHUB_URL: the GitHub updater's releases from a local server in place of
            // GitHub's (its web host and the asset host both; plain HTTP allowed).
            if (env("ONI_TEST_GITHUB_URL") is { Length: > 0 } github && Uri.TryCreate(github, UriKind.Absolute, out var githubUri))
                TestHookSeam.GitHub = () => new OniMoono.Host.Install.GitHubEndpoints(githubUri.GetLeftPart(UriPartial.Authority), "tigin-backwards/oni-moono", [githubUri.Host], PlainHttp: true);
            // ONI_TEST_GITHUB_ROOT: the GitHub install a release's player makes and forwards to, in
            // a test run's folder (tests/e2e/github-plain-update.yaml).
            if (env("ONI_TEST_GITHUB_ROOT") is { Length: > 0 } githubRoot)
                TestHookSeam.GitHubRoot = () => githubRoot;
            // ONI_TEST_FORWARD_LOG=FILE: each forward to the GitHub install's entry point appends a line.
            if (env("ONI_TEST_FORWARD_LOG") is { Length: > 0 } forwardLog)
                TestHookSeam.Forwarding = entry => File.AppendAllText(forwardLog, $"forwarded from {AppContext.BaseDirectory} to {entry}\n");

            // The engine's and the renderers' test switches.
            LongWaits.StallFence = env("ONI_TEST_STALL_FENCE") == "1";
            OniMoono.Desktop.GlfwPlatform.TestNoMonitor = env("ONI_TEST_NO_MONITOR") == "1";
            if (env("ONI_CAPTURE_WINDOW") is { Length: > 0 } window) OniMoono.Engine.Rendering.FrameRenderer.forcedWindow = OniMoono.Engine.Rendering.FrameRenderer.ParseWindow(window);
            if (int.TryParse(env("ONI_CAPTURE_MAX_TEXTURE"), out int maxTexture) && maxTexture > 0) OniMoono.Engine.Rendering.FrameRenderer.forcedMaxTexture = maxTexture;
            OniMoono.Desktop.Vulkan.VkFault.Use(env("ONI_VULKAN_FAIL"));
            OniMoono.Desktop.D3d11.D3d11Fault.Use(env(OniMoono.Desktop.D3d11.D3d11Fault.Variable));
            OniMoono.Desktop.Metal.MetalRefusals.Faults = env("ONI_METAL_FAIL");

            // The game tweaks' checks: ONI_TWEAK_TEST_UNREVIEWED, ONI_TWEAK_TEST_MISSING (TweakChecks).
            OniMoono.Host.GameTweaks.TweakChecks.TestUnreviewed = List(env("ONI_TWEAK_TEST_UNREVIEWED"));
            OniMoono.Host.GameTweaks.TweakChecks.TestMissing = List(env("ONI_TWEAK_TEST_MISSING"));

            // The game tweaks' own switches, once their assembly loads (it is built against the
            // game's assemblies, so these are set by name).
            AppDomain.CurrentDomain.AssemblyLoad += (_, e) => GameTweaksLoaded(e.LoadedAssembly);
            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies()) GameTweaksLoaded(loaded);
        }

        /// ONI_TEST_GITHUB_INSTALL=ROOT: this player, run from wherever, counts as a GitHub install
        /// with ROOT as its root and ONI_UPDATE_TAG's version playing (the update and versions
        /// dialogs, the launcher's versions, and the updater writing into ROOT;
        /// tests/e2e/github-update.yaml, scripts/check-launcher.sh). Set once: before the
        /// launcher's window, else as the game starts.
        static void GitHubInstall(Options options, Action<string> log)
        {
            if (OniMoono.Host.Install.VersionedStart.GitHub != null) return;
            if (Environment.GetEnvironmentVariable("ONI_TEST_GITHUB_INSTALL") is { Length: > 0 } githubRoot && SandboxChild.Current == null
                && OniMoono.Engine.Platform.GameLayout.Find(options.GameDir)?.DataDir is { } data
                && OniMoono.Host.Install.GameBuild.Read(Path.Combine(data, "Managed")) is { } build
                && UpdateCheck.Version(UpdateCheck.CurrentTag() ?? "") is { } playing)
            {
                var install = new OniMoono.Host.Install.VersionedInstall(githubRoot, OniMoono.Host.Install.VersionedInstall.ThisPlatform, log);
                OniMoono.Host.Install.VersionedStart.GitHub = new(install, build, playing);
                OniMoono.Host.Install.VersionedStart.GitHubVersion = playing;
                log($"test hooks: ONI_TEST_GITHUB_INSTALL: a GitHub install at {githubRoot}, {playing} playing, game build {build}");
            }
        }

        static string[] List(string? text) => (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);

        /// OniMoono.GameTweaks' test switches: ONI_TEST_FAILED_LOAD_IDS (FailedLoadDialog),
        /// ONI_TEST_SIMDATA_SKIP (SimDataCheck), ONI_TWEAK_TEST_SAMPLE_CORRUPT (SampleChecks),
        /// ONI_TWEAK_TEST_MENU_MISSING (MoonoTweaksMenu).
        static void GameTweaksLoaded(Assembly assembly)
        {
            if (assembly.GetName().Name != "OniMoono.GameTweaks" || assembly.ReflectionOnly) return;
            const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            void Set(string type, string field, object value) =>
                (assembly.GetType("OniMoono.GameTweaks." + type)?.GetField(field, Static) ?? throw new MissingFieldException("OniMoono.GameTweaks." + type, field)).SetValue(null, value);
            if (Environment.GetEnvironmentVariable("ONI_TEST_FAILED_LOAD_IDS") is { Length: > 0 } ids) Set("FailedLoadDialog", "TestExtraIds", List(ids));
            if (int.TryParse(Environment.GetEnvironmentVariable("ONI_TEST_SIMDATA_SKIP"), out int skip)) Set("SimDataCheck", "TestSkipAt", Math.Max(2, skip));
            if (Environment.GetEnvironmentVariable("ONI_TWEAK_TEST_SAMPLE_CORRUPT") == "1") Set("SampleChecks", "TestCorrupt", true);
            if (Environment.GetEnvironmentVariable("ONI_TWEAK_TEST_MENU_MISSING") is { Length: > 0 } missing) Set("MoonoTweaksMenu", "TestMissing", List(missing));
        }
    }
}
