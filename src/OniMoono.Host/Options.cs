#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace OniMoono.Host
{
    internal sealed class Options
    {
        public string GameDir = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steamapps", "common", "OxygenNotIncluded")
            : OperatingSystem.IsMacOS()
            ? OniMoono.Engine.Platform.GameLayout.DefaultMacSteamInstall(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "projects", "oni-linux");
        /// The game folder came from the command line (`--game`, or Steam's `-- %command%`); else
        /// the start is standalone (Launch.StandaloneLaunch finds the game).
        public bool GameDirGiven;
        /// `--use-version VERSION|latest`: a versioned install's version pinned by hand, or the
        /// pin cleared (Install.VersionedStart).
        public string? UseVersion;
        /// Test runs (`--run-home DIR`): the player's per-user data (Unity's persistent and cache
        /// paths, and on Windows the Documents and local application data folders the game reads)
        /// under DIR instead of the user's (RunHome).
        public string? RunHome;
        /// `--load-save PATH` (the launcher's Continue and Load): the game loads that save from its
        /// main menu's first frame, as its own Resume does (OniMoono.GameTweaks.LoadSaveAtStart).
        public string? LoadSave;
        /// Test runs (the test hooks' `--audio-wav DIR`, TestHookSeam): the game's audio written to
        /// DIR/fmodoutput.wav instead of the sound device; the sandbox grants the folder.
        public string? AudioWav;
        public string? LogPath;
        public bool Headless;
        public bool BatchMode;
        public bool CheckTypes;
        /// `--check-tweaks check|review|declare`: the game tweaks against the build at --game,
        /// without starting it (TweakCheckTool); `--tweak-listings DIR`: review's bodies to DIR.
        public string? CheckTweaks;
        public string? TweakListings;
        /// `--check-steam check|write`: the build at --game's Steamworks (bindings, Valve's
        /// library; a Windows, Linux or macOS build) against its system's record of the sandbox's
        /// Steam stand-in (SteamRecord), or the record written.
        public string? CheckSteam;
        /// `--game-tweak` values, in order (GameTweaks, EffectiveOptions): when any is given, they
        /// alone choose the game tweaks, over the Moono Tweaks settings.
        public readonly List<string> GameTweaks = new();
        public bool CheckAssets;
        /// With --check-assets: where to list the script classes the data uses.
        public string? ListDataScripts;
        public bool CheckBind;
        public bool CheckShaders;
        /// --check-natives: the P/Invokes against the install's plugins (NativeCheck).
        public bool CheckNatives;
        /// With --check-natives: the architecture checked (`--native-arch x86_64|arm64`; the
        /// process's by default) and a host folder whose natives are checked (`--native-dir`).
        public int? NativeArch;
        public string? NativeDir;
        public string? DumpShader;
        /// --device-scenes DIR: DeviceScenes into DIR, then exit.
        public string? DeviceScenes;
        /// --call-scenes, with --device-scenes: CallScenes too, for recordings of the device's calls.
        public bool CallScenes;
        public string? DumpScript;
        public int Frames = -1;
        /// --max-frame-rate N[:FRAMES]: an upper bound on the frame rate whatever the game asks
        /// for (scripted runs whose schedules count frames), for the first FRAMES frames when
        /// given; 0 for none.
        /// Null: the settings file's FPS limit (EffectiveOptions.MaxFrameRate); 0: none.
        public int? MaxFrameRate;
        public int MaxFrameRateFrames = int.MaxValue;
        /// --background-max-frame-rate N: the same while another window has the focus. Null and 0 as above.
        public int? BackgroundMaxFrameRate;
        /// --background-draw-less on|off: a few frames a second drawn while another window has the
        /// focus (BackgroundDrawing); null when not given.
        public bool? BackgroundDrawLess;
        /// Diagnostics: log every first-chance exception with IL offsets per frame (game code
        /// has no symbols, so offsets locate the throwing instruction).
        public bool TraceExceptions;
        /// Diagnostics (--gl-debug): the driver's GL debug output in the log (debug context).
        public bool GlDebug;
        /// --background: the window takes no focus and the desktop's mouse and keyboard reach
        /// nothing (test runs on a desktop someone is using). The player counts as focused, with
        /// the pointer over the window at (0, 0), so the game hovers there every frame: in U57 at
        /// 1280x720 that cost EventSystem.Update about 1.3 ms a frame and the frame rate about a
        /// quarter. Frame-rate runs use --no-focus instead.
        public bool Background;
        /// --no-focus: the window opens without taking the focus, and takes input once focused
        /// (Windows test runs on the user's second monitor: scripts/run-windows.sh).
        public bool NoFocus;
        /// --sandbox-present-game: in the sandbox the game presents its pictures itself, not the
        /// launcher (Sandbox/SandboxPresent; for diagnosis, docs/SANDBOX.md).
        public bool SandboxPresentGame;
        /// --smooth-camera [on|off]: the smooth camera (docs/tweaks/smooth-camera.md); null when not given.
        public bool? AsyncCamera;
        /// --smooth-camera-margin off|normal|wide: the smooth camera's lead (AsyncCamera.LeadScale); null when not given.
        public string? SmoothCameraMargin;
        /// --smooth-camera-cache on|off: the smooth camera's world cache (AsyncCamera.WorldCache); null when not given.
        public bool? SmoothCameraCache;
        /// --smooth-camera-raw-input on|off: outside the sandbox, keys, the wheel and pan buttons move
        /// the smooth camera's view from the system's raw input as they come (CameraInput; on by
        /// default); null when not given.
        public bool? SmoothCameraRawInput;
        /// --splash moo|none: the player's own loading splash (Gassy Moos falling while it loads),
        /// over the Moono Tweaks settings; null when not given (then the effective value).
        public string? Splash;
        /// --frame-stats: average frame phase times in the log (PlayerLoop.FrameStats), over the
        /// Moono Tweaks settings.
        public bool FrameStats;
        /// --log-paths hidden|full: personal paths in Player.log and the console replaced, or as
        /// logged (LogScrubber), over the Moono Tweaks settings; null when not given.
        public string? LogPaths;
        /// --gpu default|discrete|integrated: the GPU of a laptop with two (GpuChoice), over the
        /// Moono Tweaks settings; null when not given.
        public string? Gpu;
        /// --renderer auto|vulkan|opengl|d3d11|metal: the graphics API (OniMoono.Desktop.Renderers), over the
        /// Moono Tweaks settings; null when not given. After the options resolve, the effective
        /// choice and where it came from (RendererSource).
        public string? Renderer;
        public string RendererSource = "";
        /// Diagnostics (--vulkan-validation, or ONI_VULKAN_VALIDATION=1): the Khronos validation
        /// layer on the Vulkan device, its messages in the log.
        public bool VulkanValidation;
        /// `--d3d11-debug`: the Direct3D 11 device with the debug layer (D3d11Context.Validation).
        public bool D3d11Debug;
        /// Unity's -force-feature-level-11-0: the Direct3D 11 device asks for feature level 11_0
        /// alone.
        public bool D3d11FeatureLevel110;
        /// --dxgi on|off: Windows, presenting through DXGI (OniMoono.Desktop.Gl.DxgiTarget), over
        /// the Moono Tweaks settings; null when not given (then the effective value).
        public bool? Dxgi;
        /// --stall-repeats on|off: Windows, DXGI: the last picture presented again while no
        /// frame comes (OniMoono.Desktop.Gl.StallRepeats), over the Moono Tweaks settings; null
        /// when not given (then the effective value).
        public bool? StallRepeats;

        /// Windows: the game window's title bar dark (OniMoono.Desktop.Win32TitleBar), from the
        /// Moono Tweaks settings; no launch option.
        public bool DarkTitleBar = EffectiveOptions.DefaultDarkTitleBar;
        /// --gc fast|low-memory: the garbage collection (GcMode), over the Moono Tweaks settings;
        /// null when not given. OniMoono.exe reads it too, before the runtime starts.
        public string? Gc;
        /// --gc-pinning auto|on|off: Server GC's threads pinned to processors (GcMode), over the
        /// Moono Tweaks settings; null when not given. OniMoono.exe and OniMoono read it too.
        public string? GcPinning;

        /// --large-pages on|off: Linux, the colony's memory on 2 MB pages (LargePages), over the
        /// Moono Tweaks settings; null leaves the choice to them.
        public bool? LargePages;
        /// --auto-hdr follow|on|off: Windows, letting Auto HDR apply to the executable (AutoHdr),
        /// over the Moono Tweaks settings; null when not given.
        public string? AutoHdr;
        /// --sandbox off|relaxed|standard|strict: Windows, macOS and Linux, the level of Moono's sandbox
        /// (Sandbox/SandboxStart) for this start whatever the policy file says; null when not given.
        public string? Sandbox;
        /// --launcher on|off: the Moono launcher before the game for this start, whatever the
        /// settings file says (Launcher.LauncherStart); null when not given.
        public bool? Launcher;
        /// --sandbox-revoke: Windows, take back everything of the sandbox's (its kept folder
        /// grants, its profile) and exit; before deleting Moono (docs/SANDBOX.md).
        public bool SandboxRevoke;
        /// --install-versioned [ROOT]: make a GitHub install from this release's player and exit
        /// (Install.InstallCommand; docs/INSTALL-MODES.md, "GitHub install"); ROOT null for the
        /// default.
        public bool InstallVersioned;
        public string? InstallVersionedRoot;
        /// --crash-dumps on|off|full: a minidump beside Player.log when the player crashes in
        /// native code or its window hangs (Windows; NativeCrashes), the two newest of each kind
        /// kept. On by default; `full` adds the process's memory to a crash's (diagnostics: as
        /// large as the game's private memory); a hang's stays small.
        /// ONI_CRASH_DUMPS=on|off|full, for test runs, takes the place of the option.
        public string CrashDumps = "on";
        /// --crash-dialog on|off: the crash window after a crash (Windows; NativeCrashes,
        /// crash_dialog.cpp). On by default, off for a run with --run-home (test runs, which no
        /// window may wait on); ONI_MOONO_CRASH_DIALOG=on|off|inactive takes the place of both.
        public string? CrashDialog;
        /// The test hooks' `--test-native-crash WHERE[:FRAME]` (TestHookSeam): a crash on purpose
        /// once the log is open, or at the start of frame FRAME on the main thread; a check run,
        /// which the sandbox and the single-instance check leave alone.
        public string? TestNativeCrash;
        public int TestNativeCrashFrame = -1;
        /// --no-tweaks-menu: the main menu without our Moono Tweaks button, as the original's (test
        /// runs compared with the original game: scripts/e2e.py).
        public bool NoTweaksMenu;
        /// --allow-multiple: start even when Moono already runs, without the single-instance
        /// check the original's player makes (SingleInstance; ONI_MOONO_ALLOW_MULTIPLE=1 too).
        public bool AllowMultiple;
        /// --no-forward: a release's player whose Update was pressed plays itself instead of
        /// starting the GitHub install (Install.PlainPlayer.Forward).
        public bool NoForward;
        /// Diagnostics (--log-pointer-hits): the UI element under the mouse, logged when it changes.
        public bool LogPointerHits;
        /// Diagnostics (--vsync-count N): the swap interval regardless of the quality settings.
        public int VSyncCount = -1;
        /// Diagnostics (--gpu-profile): GPU time by operation with the frame counters.
        public bool GpuProfile;
        /// Diagnostics (--no-bindless): textures bound to units even where bindless textures exist.
        public bool NoBindless;
        /// --no-ui-reorder: overlay canvases draw in hierarchy order, merging only consecutive
        /// draws (CanvasSystem.Reorder; ONI_CANVAS_REORDER=0 does the same).
        public bool NoUiReorder;
        /// --bindless: bindless textures even on AMD's drivers, which bind to units by default.
        public bool Bindless;
        public readonly ScriptedInput Input = new();
        // Unity's standalone player arguments.
        public int ScreenWidth = -1, ScreenHeight = -1;
        public int ScreenFullscreen = -1;
        public int Monitor;
        public string? WindowMode;
        /// Unity's -logFile PATH: the log's file when --log names none.
        public string? UnityLogFile;
        /// Unity arguments ignored or malformed, for the log once it is open.
        public readonly List<string> ArgumentNotes = new();
        /// Development: "frame:path.png[:superSize]" calls ScreenCapture.CaptureScreenshot in
        /// that frame.
        public readonly List<(int Frame, string Path, int Scale)> Captures = new();
        /// --probe-ui FRAME:X,Y: logs the canvas elements drawn at a window point (top-left
        /// origin, as --input) as of that frame.
        public readonly List<(int Frame, float X, float Y)> Probes = new();
        /// --dump-hierarchy FRAME:PATH: logs the subtree at a GameObject path (GameObject.Find
        /// syntax) as of that frame: active flags, rect transforms, components.
        public readonly List<(int Frame, string Path)> HierarchyDumps = new();
        /// --report-builtin-assets FILE: at exit, the objects the run loaded from Unity's built-in
        /// resource files (tab-separated).
        public string? BuiltinReport;
        /// --dump-component FRAME:PATH|TYPE: logs the serialized fields of a component (by type
        /// name) on the GameObject at PATH as of that frame.
        public readonly List<(int Frame, string Spec)> ComponentDumps = new();
        /// --dump-ui FRAME:PATH: writes every active UI element (rects, canvas renderer output,
        /// package component state) as of that frame (PLAN M9's differential oracle).
        public readonly List<(int Frame, string Path)> UiDumps = new();
        /// --native-override NAME=PATH: a native library loaded from PATH (AssemblyPolicy).
        public readonly Dictionary<string, string> NativeOverrides = new(StringComparer.Ordinal);
        /// The game's command line (GameCommandLine, #53): what the original player's
        /// Environment.GetCommandLineArgs() gives after the executable, every argument it was
        /// started with. In the Steam form every argument after the game's executable, which is
        /// GameExecutable; before it, and in the direct form, Unity's player arguments and stray
        /// words among ours (with the values Unity documents for them) and each --game-arg value,
        /// never our own `--` options. In command-line order.
        public readonly List<string> GameArguments = new();
        /// The game's executable Steam's command names (`-- %command%`); null in the direct form.
        public string? GameExecutable;

        /// --native-override is for test runs (scripts/contain.sh, runq, or ONI_HOST_NO_DIALOG=1,
        /// as test runs set them; never the command line alone, which Steam's launch options and
        /// a friend's join string can add to): elsewhere, a release player's, it is dropped. The
        /// log's line when it was, else null.
        public string? NativeOverridesForTestsOnly(Func<string, string?> env)
        {
            if (NativeOverrides.Count == 0 || IsTestRun(env)) return null;
            var names = string.Join(", ", NativeOverrides.Keys);
            NativeOverrides.Clear();
            return $"--native-override {names}: ignored, as it is for test runs only (scripts/contain.sh, runq or ONI_HOST_NO_DIALOG=1 in the environment)";
        }

        /// A test run's signals in the environment: scripts/contain.sh, a runq job, no dialogs.
        public static bool IsTestRun(Func<string, string?> env) =>
            env("ONI_CONTAINED") is { Length: > 0 } || env("RUNQ_JOB") is { Length: > 0 } || env("ONI_HOST_NO_DIALOG") == "1";

        public static Options? Parse(string[] args)
        {
            var o = new Options();
            int i = 0;
            try
            {
                if (!ParseInto(o, args, ref i)) return null;
            }
            catch (Exception e) when (e is FormatException or OverflowException or IndexOutOfRangeException or ArgumentException)
            {
                // One of ours with a malformed or missing value: said, as an unknown one is.
                int at = Math.Min(i, args.Length - 1);
                while (at > 0 && !args[at].StartsWith("--", StringComparison.Ordinal)) at--;
                Console.Error.WriteLine(e is IndexOutOfRangeException ? $"Option {args[at]} has no value" : $"Option {args[at]} {args[Math.Min(i, args.Length - 1)]}: {e.Message}");
                return null;
            }
            // --log wins over Unity's -logFile.
            o.LogPath ??= o.UnityLogFile;
            return o;
        }

        static string? GameDirOf(string arg)
        {
            try { return OniMoono.Engine.Platform.GameLayout.GameDirOfExecutable(arg); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        }

        static bool ParseInto(Options o, string[] args, ref int i)
        {
            // In the Steam form, the first argument after the game's executable: from there every
            // argument is the game's.
            int gameFrom = args.Length;
            for (; i < args.Length; i++)
            {
                int at = i;
                // After the game's executable Steam appends what it adds itself, a friend's join
                // string among it (their game's rich presence "connect"), so Moono's own options
                // there are never read: they go to the game only. Unity's player arguments are
                // still read there (screen, monitor, renderer), but for -logFile, a path.
                if (at >= gameFrom && args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    o.ArgumentNotes.Add($"{EpicLogin.ForLog(args[i])}: after the game's executable, so not read by this player (Moono's options go before --); passed to the game");
                    continue;
                }
                // Launch options without `--` (`OniMoono %command%`): the game's executable starts
                // the game's arguments just the same.
                if (at < gameFrom && o.GameExecutable == null && !args[i].StartsWith('-') && GameDirOf(args[i]) is { } dir)
                {
                    o.GameDir = dir;
                    o.GameDirGiven = true;
                    o.GameExecutable = args[i];
                    gameFrom = i + 1;
                    o.GameArguments.AddRange(args[gameFrom..]);
                    o.ArgumentNotes.Add($"{args[i]}: the game's executable, without -- before it; what follows is the game's, and Moono's options there are not read");
                    continue;
                }
                switch (args[i])
                {
                    case "--game": o.GameDir = args[++i]; o.GameDirGiven = true; break;
                    case "--use-version" when at < gameFrom: o.UseVersion = args[++i]; break;
                    case "--" when at < gameFrom:
                    {
                        // Steam launch options `OniMoono [options] -- %command%`: Steam's command
                        // for the game, any wrappers of Steam's (launch wrapper, reaper) followed by
                        // the game's executable and its arguments. The game directory is the
                        // executable's. The arguments after it are the game's, every one, as the
                        // original player passes them on; of them the player reads Unity's
                        // (-screen-width and the like, not -logFile) and none of its own.
                        int exe = Array.FindIndex(args, i + 1, a => OniMoono.Engine.Platform.GameLayout.GameDirOfExecutable(a) != null);
                        if (exe < 0)
                        {
                            Console.Error.WriteLine("Moono: no OxygenNotIncluded executable after --; the Steam launch options should end with -- %command%");
                            return false;
                        }
                        o.GameDir = OniMoono.Engine.Platform.GameLayout.GameDirOfExecutable(args[exe])!;
                        o.GameDirGiven = true;
                        o.GameExecutable = args[exe];
                        gameFrom = exe + 1;
                        o.GameArguments.AddRange(args[gameFrom..]);
                        i = exe;
                        break;
                    }
                    case "--log": o.LogPath = args[++i]; break;
                    // --game-arg ARG: an argument for the game itself (GameArguments), any argument
                    // (one of ours too, or a `--` option the game or a mod reads).
                    case "--game-arg" when at < gameFrom: o.GameArguments.Add(args[++i]); break;
                    case "--run-home": o.RunHome = Path.GetFullPath(args[++i]); break;
                    case "--load-save": o.LoadSave = Path.GetFullPath(args[++i]); break;
                    case "--headless": o.Headless = true; break;
                    case "--batchmode": o.BatchMode = true; break;
                    case "--check-types": o.CheckTypes = true; break;
                    case "--check-tweaks":
                        o.CheckTweaks = args[++i];
                        if (o.CheckTweaks is not ("check" or "review" or "declare"))
                        {
                            Console.Error.WriteLine($"--check-tweaks takes check, review or declare, not {o.CheckTweaks}");
                            return false;
                        }
                        break;
                    case "--check-steam":
                        o.CheckSteam = args[++i];
                        if (o.CheckSteam is not ("check" or "write"))
                        {
                            Console.Error.WriteLine($"--check-steam takes check or write, not {o.CheckSteam}");
                            return false;
                        }
                        break;
                    case "--tweak-listings": o.TweakListings = Path.GetFullPath(args[++i]); break;
                    case "--check-assets": o.CheckAssets = true; break;
                    case "--list-data-scripts": o.ListDataScripts = args[++i]; break;
                    case "--game-tweak":
                    {
                        var name = args[++i];
                        if (OniMoono.Host.GameTweaks.GameTweakNames.IsRetired(name, out var replacement))
                        {
                            if (replacement == null)
                            {
                                Console.Error.WriteLine($"Game tweak {name} is no longer part of Moono: the game fixes it now; ignored");
                                break;
                            }
                            Console.Error.WriteLine($"Game tweak {name} is replaced by {replacement}; using that");
                            name = replacement;
                        }
                        if (!OniMoono.Host.GameTweaks.GameTweakNames.IsKnown(name))
                        {
                            Console.Error.WriteLine($"Unknown game tweak {name}; known: none, performance or all (all but {string.Join(", ", OniMoono.Host.GameTweaks.GameTweakNames.CostingSpeed)}), exact (all but {string.Join(", ", OniMoono.Host.GameTweaks.GameTweakNames.ChangingBehaviour)}), {string.Join(", ", OniMoono.Host.GameTweaks.GameTweakNames.All)}");
                            return false;
                        }
                        o.GameTweaks.Add(name);
                        break;
                    }
                    case "--check-bind": o.CheckBind = true; break;
                    case "--check-shaders": o.CheckShaders = true; break;
                    case "--check-natives": o.CheckNatives = true; break;
                    case "--native-arch": o.NativeArch = OniMoono.Engine.Platform.NativeExports.Cpu(args[++i]) ?? throw new ArgumentException("--native-arch expects x86_64 or arm64"); break;
                    case "--native-dir": o.NativeDir = Path.GetFullPath(args[++i]); break;
                    case "--dump-shader": o.DumpShader = args[++i]; break;
                    case "--device-scenes": o.DeviceScenes = args[++i]; break;
                    case "--call-scenes": o.CallScenes = true; break;
                    case "--dump-script": o.DumpScript = args[++i]; break;
                    case "--frames": o.Frames = int.Parse(args[++i]); break;
                    case "--trace-exceptions": o.TraceExceptions = true; break;
                    case "--gl-debug": o.GlDebug = true; break;
                    case "--background": o.Background = true; break;
                    case "--no-focus": o.NoFocus = true; break;
                    // PROTOTYPE (Sandbox/SandboxPresent.cs, docs/research/sandbox-overlay.md).
                    // The launcher presents in the sandbox by default (Sandbox/SandboxPresent);
                    // --sandbox-present-launcher is kept as a no-op for the launch options that
                    // name it.
                    case "--sandbox-present-launcher": break;
                    case "--sandbox-present-game": o.SandboxPresentGame = true; break;
                    case "--smooth-camera":
                        o.AsyncCamera = true;
                        if (i + 1 < args.Length && args[i + 1] is "on" or "off")
                            o.AsyncCamera = args[++i] == "on";
                        break;
                    case "--smooth-camera-margin":
                        o.SmoothCameraMargin = args[++i];
                        if (o.SmoothCameraMargin is not ("off" or "normal" or "wide"))
                        {
                            Console.Error.WriteLine($"--smooth-camera-margin expects off, normal or wide, got '{o.SmoothCameraMargin}'");
                            return false;
                        }
                        break;
                    case "--smooth-camera-cache":
                        if (i + 1 >= args.Length || args[i + 1] is not ("on" or "off"))
                        {
                            Console.Error.WriteLine("--smooth-camera-cache expects on or off");
                            return false;
                        }
                        o.SmoothCameraCache = args[++i] == "on";
                        break;
                    case "--smooth-camera-raw-input":
                        if (i + 1 >= args.Length || args[i + 1] is not ("on" or "off"))
                        {
                            Console.Error.WriteLine("--smooth-camera-raw-input expects on or off");
                            return false;
                        }
                        o.SmoothCameraRawInput = args[++i] == "on";
                        break;
                    case "--allow-multiple": o.AllowMultiple = true; break;
                    case "--no-forward": o.NoForward = true; break;
                    case "--splash":
                        o.Splash = args[++i];
                        if (!PlayerSettings.IsSplash(o.Splash))
                        {
                            Console.Error.WriteLine($"Unknown splash {o.Splash}; known: moo, none");
                            return false;
                        }
                        break;
                    case "--log-paths":
                        o.LogPaths = args[++i];
                        if (!PlayerSettings.IsLogPaths(o.LogPaths))
                        {
                            Console.Error.WriteLine($"Unknown log paths {o.LogPaths}; known: hidden, full");
                            return false;
                        }
                        break;
                    case "--log-pointer-hits": o.LogPointerHits = true; break;
                    case "--vsync-count": o.VSyncCount = int.Parse(args[++i]); break;
                    case "--gpu-profile": o.GpuProfile = true; break;
                    case "--no-bindless": o.NoBindless = true; break;
                    case "--no-ui-reorder": o.NoUiReorder = true; break;
                    case "--bindless": o.Bindless = true; break;
                    case "--input": o.Input.Add(args[++i]); break;
                    // --input-file PATH: --input steps, one a line (scripts too long for a command line).
                    case "--input-file":
                        foreach (var line in File.ReadAllLines(args[++i]))
                            if (line.Trim() is { Length: > 0 } step && !step.StartsWith('#')) o.Input.Add(step);
                        break;
                    case "--frame-stats": o.FrameStats = true; break;
                    case "--gpu":
                        o.Gpu = args[++i];
                        if (!GpuChoice.IsChoice(o.Gpu))
                        {
                            Console.Error.WriteLine($"Unknown gpu {o.Gpu}; known: {string.Join(", ", GpuChoice.Choices)}");
                            return false;
                        }
                        break;
                    case "--renderer":
                        o.Renderer = args[++i];
                        if (!OniMoono.Desktop.Renderers.IsChoice(o.Renderer))
                        {
                            Console.Error.WriteLine($"Unknown renderer {o.Renderer}; known: {string.Join(", ", OniMoono.Desktop.Renderers.Choices)}");
                            return false;
                        }
                        break;
                    case "--vulkan-validation": o.VulkanValidation = true; break;
                    case "--d3d11-debug": o.D3d11Debug = true; break;
                    case "--dxgi":
                    {
                        var value = args[++i];
                        if (value is not ("on" or "off"))
                        {
                            Console.Error.WriteLine($"Unknown dxgi {value}; known: on, off");
                            return false;
                        }
                        o.Dxgi = value == "on";
                        break;
                    }
                    case "--stall-repeats":
                    {
                        var value = args[++i];
                        if (value is not ("on" or "off"))
                        {
                            Console.Error.WriteLine($"Unknown stall-repeats {value}; known: on, off");
                            return false;
                        }
                        o.StallRepeats = value == "on";
                        break;
                    }
                    case "--gc":
                        o.Gc = args[++i];
                        if (!GcMode.IsChoice(o.Gc))
                        {
                            Console.Error.WriteLine($"Unknown gc {o.Gc}; known: {string.Join(", ", GcMode.Choices)}");
                            return false;
                        }
                        break;
                    case "--large-pages":
                    {
                        var value = args[++i];
                        if (value is not ("on" or "off"))
                        {
                            Console.Error.WriteLine($"Unknown large-pages {value}; known: on, off");
                            return false;
                        }
                        o.LargePages = value == "on";
                        break;
                    }
                    case "--gc-pinning":
                        o.GcPinning = args[++i];
                        if (!GcMode.IsPinningChoice(o.GcPinning))
                        {
                            Console.Error.WriteLine($"Unknown gc-pinning {o.GcPinning}; known: {string.Join(", ", GcMode.PinningChoices)}");
                            return false;
                        }
                        break;
                    case "--sandbox-revoke": o.SandboxRevoke = true; break;
                    case "--install-versioned":
                        o.InstallVersioned = true;
                        if (i + 1 < args.Length && !args[i + 1].StartsWith('-')) o.InstallVersionedRoot = args[++i];
                        break;
                    case "--launcher":
                    {
                        var value = args[++i];
                        if (value is not ("on" or "off"))
                        {
                            Console.Error.WriteLine($"Unknown launcher {value}; known: on, off");
                            return false;
                        }
                        o.Launcher = value == "on";
                        break;
                    }
                    case "--sandbox":
                        o.Sandbox = args[++i];
                        if (!OniMoono.Host.Sandbox.SandboxLevels.IsName(o.Sandbox))
                        {
                            Console.Error.WriteLine($"Unknown sandbox {o.Sandbox}; known: {string.Join(", ", OniMoono.Host.Sandbox.SandboxLevels.Names)}");
                            return false;
                        }
                        break;
                    case "--auto-hdr":
                        o.AutoHdr = args[++i];
                        if (!OniMoono.Host.AutoHdr.IsChoice(o.AutoHdr))
                        {
                            Console.Error.WriteLine($"Unknown auto-hdr {o.AutoHdr}; known: {string.Join(", ", OniMoono.Host.AutoHdr.Choices)}");
                            return false;
                        }
                        break;
                    case "--crash-dumps":
                    {
                        var value = args[++i];
                        if (value is not ("on" or "off" or "full"))
                        {
                            Console.Error.WriteLine($"Unknown crash dumps {value}; known: on, off, full");
                            return false;
                        }
                        o.CrashDumps = value;
                        break;
                    }
                    case "--crash-dialog":
                    {
                        var value = args[++i];
                        if (value is not ("on" or "off"))
                        {
                            Console.Error.WriteLine($"Unknown crash dialog {value}; known: on, off");
                            return false;
                        }
                        o.CrashDialog = value;
                        break;
                    }
                    case "--no-tweaks-menu": o.NoTweaksMenu = true; break;
                    case "--max-frame-rate":
                    {
                        var spec = args[++i].Split(':');
                        o.MaxFrameRate = int.Parse(spec[0]);
                        if (spec.Length > 1) o.MaxFrameRateFrames = int.Parse(spec[1]);
                        break;
                    }
                    case "--background-max-frame-rate": o.BackgroundMaxFrameRate = int.Parse(args[++i]); break;
                    case "--background-draw-less":
                    {
                        var value = args[++i];
                        if (value is not ("on" or "off"))
                        {
                            Console.Error.WriteLine($"--background-draw-less {value}: use on or off");
                            return false;
                        }
                        o.BackgroundDrawLess = value == "on";
                        break;
                    }
                    case "--dump-render-textures":
                    {
                        var spec = args[++i];
                        int colon = spec.IndexOf(':');
                        OniMoono.Engine.Rendering.FrameRenderer.DumpFrame = int.Parse(spec[..colon]);
                        OniMoono.Engine.Rendering.FrameRenderer.DumpDirectory = Path.GetFullPath(spec[(colon + 1)..]);
                        break;
                    }
                    case "--native-override":
                    {
                        var spec = args[++i];
                        int eq = spec.IndexOf('=');
                        if (eq <= 0) throw new ArgumentException("--native-override expects NAME=PATH");
                        o.NativeOverrides[spec[..eq]] = Path.GetFullPath(spec[(eq + 1)..]);
                        break;
                    }
                    // Unity's player arguments (UnityArguments): what is wrong with one is noted in
                    // the log, and the setting keeps its default.
                    case "-screen-width": o.ScreenWidth = UnityArguments.Int(args, ref i, o.ArgumentNotes, min: 1) ?? o.ScreenWidth; break;
                    case "-screen-height": o.ScreenHeight = UnityArguments.Int(args, ref i, o.ArgumentNotes, min: 1) ?? o.ScreenHeight; break;
                    case "-screen-fullscreen": o.ScreenFullscreen = UnityArguments.Int(args, ref i, o.ArgumentNotes, min: 0, max: 1) ?? o.ScreenFullscreen; break;
                    case "-monitor": o.Monitor = UnityArguments.Int(args, ref i, o.ArgumentNotes, min: 0) ?? o.Monitor; break;
                    case "-window-mode":
                    {
                        // Unity's are exclusive and borderless (Windows only); windowed is ours.
                        if (UnityArguments.Value(args, ref i, o.ArgumentNotes) is not { } value) break;
                        if (value is "exclusive" or "borderless" or "windowed") o.WindowMode = value;
                        else o.ArgumentNotes.Add($"-window-mode {value}: not exclusive, borderless or windowed; ignored");
                        break;
                    }
                    case "-logFile" when at < gameFrom:
                    {
                        // Unity's "-" (the console) is not a file: the log stays where it was.
                        if (UnityArguments.Value(args, ref i, o.ArgumentNotes) is not { } value) break;
                        if (value == "-") o.ArgumentNotes.Add("-logFile -: the log goes to its file, not the console");
                        else o.UnityLogFile = value;
                        break;
                    }
                    case "--dump-component":
                    {
                        var spec = args[++i];
                        int colon = spec.IndexOf(':');
                        o.ComponentDumps.Add((int.Parse(spec[..colon]), spec[(colon + 1)..]));
                        break;
                    }
                    case "--report-builtin-assets": o.BuiltinReport = args[++i]; break;
                    case "--dump-hierarchy":
                    {
                        var spec = args[++i];
                        int colon = spec.IndexOf(':');
                        o.HierarchyDumps.Add((int.Parse(spec[..colon]), spec[(colon + 1)..]));
                        break;
                    }
                    case "--dump-ui-vertices": OniMoono.Engine.UI.UiDump.VerticesFilter = args[++i]; break;
                    case "--dump-ui":
                    {
                        var spec = args[++i];
                        int colon = spec.IndexOf(':');
                        o.UiDumps.Add((int.Parse(spec[..colon]), spec[(colon + 1)..]));
                        break;
                    }
                    case "--probe-ui":
                    {
                        var parts = args[++i].Split(':', ',');
                        o.Probes.Add((int.Parse(parts[0]), float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture)));
                        break;
                    }
                    case "--capture":
                    {
                        // FRAME:PATH[:SCALE]; the path may hold a colon itself (a Windows drive).
                        var spec = args[++i];
                        int colon = spec.IndexOf(':');
                        var path = spec[(colon + 1)..];
                        int scale = 1;
                        int last = path.LastIndexOf(':');
                        if (last > 0 && int.TryParse(path[(last + 1)..], out int s)) { scale = s; path = path[..last]; }
                        o.Captures.Add((int.Parse(spec[..colon]), path, scale));
                        break;
                    }
                    // Unity's renderer choice (-force-glcore, -force-opengl, -force-vulkan, -force-d3d11): as
                    // --renderer; the later of the two wins.
                    case var force when UnityArguments.Renderer(force) is { } renderer:
                        o.Renderer = renderer;
                        break;
                    // Unity's -force-feature-level-11-0, "Force DirectX 11.0 feature level 11.0"
                    // (Unity's command-line arguments list it for Universal Windows Platform
                    // only); observed in the original's standalone player, which then reports
                    // "Direct3D 11.0 [level 11.0]" (d3d11-plan.md "M7", j0009690). Kept among the
                    // game's arguments as the other Unity ones are.
                    case var level when string.Equals(level, "-force-feature-level-11-0", StringComparison.OrdinalIgnoreCase):
                        o.D3d11FeatureLevel110 = true;
                        break;
                    // Another of Unity's (-popupwindow, -force-d3d12, -screen-quality…) or a stray
                    // word: ignored, as Unity's player ignores what it does not know. Ours are strict.
                    case var unitys when UnityArguments.IsUnitys(unitys):
                        UnityArguments.Ignore(args, ref i, o.ArgumentNotes);
                        break;
                    // An unknown `--` option after the game's executable: the game's or a mod's.
                    case var _ when at >= gameFrom:
                        o.ArgumentNotes.Add($"{EpicLogin.ForLog(args[i])}: not read by this player; passed to the game");
                        break;
                    // One of the test hooks' options, in a test build (TestHookSeam).
                    // (-1: not theirs; -2: theirs, with a wrong value they told.)
                    case var _ when TestHookSeam.Option is { } hook && hook(args, i, o) is int last and (>= 0 or -2):
                        if (last == -2) return false;
                        i = last;
                        break;
                    default:
                        Console.Error.WriteLine($"Unknown option {args[i]}");
                        Console.Error.WriteLine($"usage: OniMoono [--game DIR] [--log FILE] [--run-home DIR] [--load-save PATH] [--headless] [--batchmode] [--frames N] [--native-override NAME=PATH] [--trace-exceptions] [--gl-debug] [--background] [--no-focus] [--allow-multiple] [--no-forward] [--splash moo|none] [--log-pointer-hits] [--vsync-count N] [--gpu-profile] [--no-bindless] [--bindless] [--no-ui-reorder] [--input FRAME:ACTION[:ARGS]] [--input-file PATH] [--frame-stats] [--log-paths hidden|full] [--gpu default|discrete|integrated] [--renderer auto|vulkan|opengl|d3d11|metal] [--vulkan-validation] [--d3d11-debug] [--dxgi on|off] [--smooth-camera [on|off]] [--smooth-camera-margin off|normal|wide] [--smooth-camera-cache on|off] [--smooth-camera-raw-input on|off] [--stall-repeats on|off] [--gc fast|low-memory] [--gc-pinning auto|on|off] [--large-pages on|off] [--auto-hdr follow|on|off] [--sandbox off|relaxed|standard|strict] [--sandbox-present-game] [--sandbox-revoke] [--launcher on|off] [--install-versioned [ROOT]] [--crash-dumps on|off|full] [--crash-dialog on|off] [--no-tweaks-menu] [--max-frame-rate N[:FRAMES]] [--background-max-frame-rate N] [--background-draw-less on|off] [--dump-render-textures FRAME:DIR] [-screen-width W] [-screen-height H] [-screen-fullscreen 0|1] [-window-mode exclusive|borderless|windowed] [-monitor N] [-logFile PATH] [other Unity player arguments, passed to the game] [--check-types] [--check-tweaks check|review|declare [--tweak-listings DIR]] [--check-steam check|write] [--game-tweak NAME|-NAME|performance|exact|none] [--check-assets [--list-data-scripts FILE]] [--check-bind] [--check-shaders] [--device-scenes DIR [--call-scenes]] [--check-natives [--native-arch x86_64|arm64] [--native-dir DIR]] [--dump-shader NAME:DIR] [--capture FRAME:PATH[:SCALE]] [--probe-ui FRAME:X,Y] [--dump-ui FRAME:PATH] [--dump-ui-vertices PATH-SUBSTRING] [--dump-hierarchy FRAME:PATH] [--report-builtin-assets FILE] [--dump-component FRAME:PATH|TYPE] [--game-arg ARG]{TestHookSeam.Usage} [-- STEAM-COMMAND [ARG...]]");
                        return false;
                }
                // Unity's player arguments and stray words among ours, with their values: the
                // game's too, as the original player passes them on.
                if (at < gameFrom && UnityArguments.IsUnitys(args[at])) o.GameArguments.AddRange(args[at..(i + 1)]);
            }
            return true;
        }
    }
}
