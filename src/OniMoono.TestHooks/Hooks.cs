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
            TestHookSeam.Option = HookOptions.Read;
            TestHookSeam.Usage = HookOptions.Usage;
            TestHookSeam.Started = inSandbox =>
            {
                if (OperatingSystem.IsWindows()) TestSandboxAudit.Load(inSandbox);
            };
            TestHookSeam.RestartArgumentsSet = TestAppRestart.Take;
            TestHookSeam.FirstGameEnvironment = () => TestAppRestart.At >= 0 ? [("ONI_TEST_APP_RESTART", TestAppRestart.Value)] : [];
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
                if (options.TestNativeCrash != null && options.TestNativeCrashFrame >= 0)
                {
                    var (what, at) = (options.TestNativeCrash, options.TestNativeCrashFrame);
                    TestHookSeam.FrameStarting = frame =>
                    {
                        if (frame == at) NativeCrashTest.Test(what);
                    };
                }
            };
            TestHookSeam.FrameEnded = frame =>
            {
                TestHang.Frame(frame);
                TestAppRestart.Frame(frame);
            };
            TestHookSeam.SandboxedGame = log =>
            {
                var given = SandboxChild.Current?.Given;
                if (OperatingSystem.IsWindows()) TestSandboxProbe.Start(log);
                if (OperatingSystem.IsMacOS() && given != null) TestSandboxProbeMac.Start(given.LocalLow, log);
                if (OperatingSystem.IsLinux() && given != null) TestSandboxProbeLinux.Start(log, given);
                if (!OperatingSystem.IsWindows() && given != null) TestFolderSwap.Start(given.LocalLow, log);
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

            // The engine's and the renderers' test switches.
            LongWaits.StallFence = env("ONI_TEST_STALL_FENCE") == "1";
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
