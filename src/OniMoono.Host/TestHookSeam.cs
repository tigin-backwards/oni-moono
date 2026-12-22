#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Loader;

namespace OniMoono.Host
{
    /// The player's one way to its test hooks (src/OniMoono.TestHooks, docs/DEVELOPMENT.md "Test
    /// hooks"): the switches and probes only tests use. Test builds put OniMoono.TestHooks.dll
    /// beside the player; release packages never hold it (scripts/release.sh, checked by
    /// scripts/check-release-clean.py). Load finds it there and lets it fill the hooks below.
    /// Without it each hook stays null: no test option is known, no test variable is read, and
    /// each call below costs one null check.
    internal static class TestHookSeam
    {
        public const string FileName = "OniMoono.TestHooks.dll";

        /// Reads one of the hooks' command-line options at args[at] into `options`: the index of
        /// its last argument, or -1 when it is not theirs.
        public delegate int OptionReader(string[] args, int at, Options options);

        // Assigned by the hooks' assembly (InternalsVisibleTo), not in this one.
#pragma warning disable CS0649
        public static OptionReader? Option;
        /// The hooks' options, for the usage line ("" without them).
        public static string Usage = "";
        /// Main's first step, once the sandbox's hand-over is read: whether this is the sandboxed game.
        public static Action<bool>? Started;
        /// Once the Restarter's arguments are set in the environment.
        public static Action? RestartArgumentsSet;
        /// Once the native crash records are installed: true ends the run here (exit code 0).
        public static Func<Options, bool>? CrashesInstalled;
        /// Before the game's patches are made, once the run home's folders are in place.
        public static Action<Options>? GameStarting;
        /// Before the launcher's window (Program.RunLauncher).
        public static Action<Options>? LauncherStarting;
        /// The start of a frame, before the game's loop runs it, and its end.
        public static Action<int>? FrameStarting, FrameEnded;
        /// The sandboxed game, once its Steam stand-in is in: the log's writer.
        public static Action<Action<string>>? SandboxedGame;
        /// The sandbox's launcher, for the game's first start: variables for its environment.
        public static Func<IEnumerable<(string Name, string Value)>>? FirstGameEnvironment;
        /// The sandbox's launcher in a test run: true leaves the run home's grant out (the
        /// sandbox checks' case of Moono's own folders, which the run home holds).
        public static Func<bool>? SandboxRunHomeLeftOut;
        /// The Windows sandbox's launcher in a test run: the capabilities the game gets, from the
        /// level's (#219's check: a sound device the sandbox can't open).
        public static Func<string[], string[]>? SandboxCapabilities;
        /// The sandbox's launcher in a test run (ONI_MOONO_SANDBOX_NO_OPEN=1): a page or folder the
        /// game asked for, checked and not shown.
        public static Action<string>? SandboxNotShown;
        /// The game's quit, once agreed and marked (SingleInstance).
        public static Action? QuitAgreed;
        /// The sandbox's launcher, once a folder the game asked for passed its checks and before
        /// it is opened (BrokerService.Folder): the folder.
        public static Action<string>? FolderChecked;
        /// The GitHub updater's endpoints in place of GitHub's (Install.GitHubEndpoints): a local
        /// release server; null for GitHub's.
        public static Func<OniMoono.Host.Install.GitHubEndpoints?>? GitHub;
        /// The GitHub install's root in place of the default (InstallCommand.DefaultRoot): a test
        /// run's, never the user's; null for the default.
        public static Func<string?>? GitHubRoot;
        /// A release's player forwards to the GitHub install's entry point (PlainPlayer.Forward).
        public static Action<string>? Forwarding;
        /// The sandbox's launcher, for a request on its pipe whose op it doesn't serve itself
        /// (the e2e tunnel's, TestTunnel): true when the hooks took the connection (they serve
        /// it until it closes). Without the hooks every such op is "unknown".
        public static Func<string, Stream, bool>? BrokerOp;
        /// A mod assembly about to load (ModAccess): the image the hooks load in its place
        /// (the e2e tunnel's OniMcp, TestTunnelHttp), or null for the usual load.
        public static Func<string, byte[]?>? ModImage;
        /// The Steam broker, before each call the game sends (SteamBrokerCore.Handle): why the
        /// test refuses that export (the real-Steam check's list, TestSteamRefuse), or null to go on.
        public static Func<string, string?>? SteamRefused;
        /// The sandbox's launcher on Windows, for each pointer event of its window as it goes to the
        /// game: a button (its GLFW number and action, the pointer's place left as it was) or the
        /// pointer's place (u and v, 0 to 1 of the window from its top left; button -1).
        public static Action<int, int, double, double>? SandboxPointer;
        /// The sandboxed game, before each camera picture goes to the launcher (CameraHandOver): a
        /// late handover (ONI_TEST_CAMERA_HANDOVER_DELAY, TestCameraLoad).
        public static Action? CameraHandingOver;
        /// The sandbox's launcher, before it takes each key, button, wheel and pointer event of its
        /// window: input handled late (ONI_TEST_CAMERA_INPUT_DELAY, TestCameraLoad).
        public static Action? SandboxInputTaking;
        /// On Windows, the game's process: true has Windows' device-change notices taken as
        /// refused for FMOD (ONI_TEST_SOUND_NOTICES_REFUSED=1, #227's case outside the sandbox),
        /// as the sound device check and FMOD's wrapped enumerator see them.
        public static bool SoundNoticesRefused;
#pragma warning restore CS0649

        /// Loads the hooks when their assembly is beside the player, and lets them register.
        /// The line for the launch step's log, or null without them.
        public static string? Load()
        {
            var path = Path.Combine(AppContext.BaseDirectory, FileName);
            if (!File.Exists(path)) return null;
            var register = AssemblyLoadContext.Default.LoadFromAssemblyPath(path).GetType("OniMoono.TestHooks.Hooks", throwOnError: true)!.GetMethod("Register")!;
            register.Invoke(null, null);
            return $"test hooks: {path}";
        }
    }
}
