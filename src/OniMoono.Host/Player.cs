using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using OniMoono.Engine;
using OniMoono.Engine.Assets;
using UnityEngine;

namespace OniMoono.Host
{
    /// The player: start-up in Unity's order, then the frame loop.
    internal static class Player
    {
        /// `patches`: the host's patches, put in before the first scene loads (game code runs
        /// from there on).
        public static int Run(Options options, string dataDir, Action patches)
        {
            StartupStats.Mark("player starts");
            QuitSignals.Install();
            // The memory sticks for crash triage, on a thread of their own.
            HardwareFacts.Start(memory => NativeCrashes.Describe("hardware", memory));
            AssetSystem.Initialize(dataDir);
            ProjectSettings.Load();
            QualitySettings.RestoreSavedLevel();
            BundlePrefetch.Start(EngineConfig.StreamingAssetsPath);
            OniMoono.Engine.Text.SystemFonts.Prefetch();
            if (options.Splash == "moo" && !options.Headless && !options.BatchMode)
                OniMoono.Desktop.Gl.GlDevice.Splash = System.Threading.Tasks.Task.Run(OniMoono.Engine.Rendering.SplashArt.Load);
            PlayerLoop.Initialize();
            OniMoono.Desktop.GlfwPlatform? platform = null;
            if (options.Headless || options.BatchMode) OniMoono.Engine.Platform.PlatformLoop.Install(null);
            else
            {
                OniMoono.Desktop.Gl.GlDevice.DebugOutput = options.GlDebug;
                OniMoono.Desktop.Gl.GlDevice.SwapIntervalOverride = options.VSyncCount;
                OniMoono.Desktop.Vulkan.VkDevice.SwapIntervalOverride = options.VSyncCount;
                OniMoono.Desktop.Vulkan.VkContext.Validation = options.VulkanValidation;
                OniMoono.Desktop.D3d11.D3d11Context.Validation = options.D3d11Debug;
                OniMoono.Desktop.D3d11.D3d11Context.FeatureLevel110Only = options.D3d11FeatureLevel110;
                OniMoono.Desktop.D3d11.D3d11Device.SwapIntervalOverride = options.VSyncCount;
                OniMoono.Desktop.Gl.GlGpuProfile.Enabled = options.GpuProfile;
                OniMoono.Desktop.Gl.GlBindless.Disabled = options.NoBindless;
                if (options.NoUiReorder) OniMoono.Engine.UI.CanvasSystem.Reorder = false;
                OniMoono.Desktop.Gl.GlBindless.Forced = options.Bindless;
                OniMoono.Desktop.Gl.DxgiSwapChain.Enabled = options.Dxgi != false;
                OniMoono.Desktop.Win32TitleBar.Dark = options.DarkTitleBar;
                OniMoono.Desktop.Gl.DxgiSwapChain.Repeats = options.StallRepeats != false;
                OniMoono.Engine.Rendering.RenderDevice device;
                try
                {
                    (platform, device) = OpenDevice(options);
                }
                catch (OniMoono.Desktop.GraphicsUnavailableException e)
                {
                    return NoGraphics(e);
                }
                OniMoono.Engine.Platform.PlatformLoop.Install(platform);
                OniMoono.Engine.Platform.MainThreadPump.Maybe();
                OniMoono.Engine.Rendering.GraphicsDevice.Install(device);
                // The crash window opens on the game window's monitor (Windows) and names its GPU.
                if (OperatingSystem.IsWindows()) NativeCrashes.Describe("window", ((long)platform.Win32Handle).ToString("x"));
                // PROTOTYPE (Gl.RemotePresent): the launcher shows the game; this window stays hidden.
                if (OperatingSystem.IsWindows() && OniMoono.Desktop.Gl.RemotePresent.On) NativeCrashes.Describe("window-hidden", "1");
                NativeCrashes.Describe("gpu", device.Caps.DeviceName);
            }
            StartupStats.Mark("window and device ready");
            StartupProgress.Checkpoint("window");
            OniMoono.Engine.Rendering.FrameRenderer.Install();
            OniMoono.Engine.UI.CanvasSystem.Install();
            OniMoono.Engine.IMGUI.GUIManager.Install();
            if (OniMoono.Engine.Assets.NoContent.Enabled) EngineLog.Engine("no-content mode (ONI_NO_CONTENT=1): textures a stripped copy of the game dropped draw as placeholders, its videos play blank");
            EngineLog.Engine($"Project: {EngineConfig.CompanyName} / {EngineConfig.ProductName} {EngineConfig.Version} (Unity {EngineConfig.UnityVersion})");

            patches();
            var hooks = RuntimeInitializeHooks.Load(dataDir);
            hooks.Run(RuntimeInitializeLoadType.SubsystemRegistration);
            hooks.Run(RuntimeInitializeLoadType.AfterAssembliesLoaded);
            hooks.Run(RuntimeInitializeLoadType.BeforeSplashScreen);
            hooks.Run(RuntimeInitializeLoadType.BeforeSceneLoad);
            SceneLoader.LoadNow(0);
            StartupProgress.Checkpoint("scene0");
            hooks.Run(RuntimeInitializeLoadType.AfterSceneLoad);

            var clock = Stopwatch.StartNew();
            double last = 0;
            int frame = 0;
            while (!PlayerLoop.QuitRequested && (options.Frames < 0 || frame < options.Frames))
            {
                double now = clock.Elapsed.TotalSeconds;
                // With vsync, whole refreshes (FramePacing), as Unity times a frame by its presentation.
                float dt = frame == 0 ? 0f : FramePacing.Delta(now - last);
                last = now;
                foreach (var (captureFrame, path, scale) in options.Captures)
                    if (captureFrame == frame) ScreenCapture.CaptureScreenshot(path, scale);
                foreach (var (probeFrame, x, y) in options.Probes)
                    if (probeFrame == frame && platform != null)
                        EngineLog.Engine(OniMoono.Engine.UI.CanvasSystem.Probe(new Vector2(x, platform.FramebufferHeight - y)));
                foreach (var (dumpFrame, path) in options.UiDumps)
                    if (dumpFrame == frame) OniMoono.Engine.UI.UiDump.Write(path);
                foreach (var (dumpFrame, spec) in options.ComponentDumps)
                    if (dumpFrame == frame) EngineLog.Engine(ComponentDump(spec));
                foreach (var (dumpFrame, path) in options.HierarchyDumps)
                    if (dumpFrame == frame) EngineLog.Engine($"mouse {Input.mousePosition} dt {Time.unscaledDeltaTime}\n" + HierarchyDump(path));
                options.Input.Apply(frame);
                TestHookSeam.FrameStarting?.Invoke(frame);
                PlayerLoop.RunFrame(dt);
                StartupStats.FrameEnd(frame);
                if (frame == 0 && OniMoono.Engine.Platform.MainThreadPump.FirstFrameEnded() is { } startupGaps) EngineLog.Engine(startupGaps);
                StartupProgress.FrameEnded(frame);
                // At the menu: the caches' unused entries go, off the main thread.
                if (StartupProgress.Done)
                {
                    CachePrune.StartOnce();
                    // This version has started: the previous one goes.
                    Install.VersionedStart.Started(EngineLog.Engine);
                }
                if (options.LogPointerHits) PointerHitLog.Frame(frame);
                NativeCrashes.Frame(frame);
                TestHookSeam.FrameEnded?.Invoke(frame);
                frame++;
                Throttle(clock, now, platform != null, EffectiveOptions.FrameRateLimit(frame <= options.MaxFrameRateFrames ? options.MaxFrameRate ?? 0 : 0,
                    // Not while starting or loading, whose frames a limit would only lengthen.
                    options.BackgroundMaxFrameRate ?? 0, !PlayerLoop.HasFocus && StartupProgress.Done && !OniMoono.Engine.Platform.MainThreadPump.Loading));
            }

            // Unity's quit: OnApplicationQuit, then every object is destroyed (OnDisable,
            // OnDestroy), then the process ends (threads the game started do not keep it alive).
            // Ours runs the same callbacks in the same order. The window leaves the screen as
            // soon as OnApplicationQuit has run and the saves in flight are written, so nothing
            // stays on screen unresponsive while the objects are destroyed. The device stops
            // there too: nothing is drawn any more, and destroying an object releases no GPU
            // object. GPU objects, contexts, swap chains and windows are not released one by
            // one: the process ends without exit handlers (ProcessExit), and the system takes
            // them back.
            if (options.BuiltinReport != null) WriteBuiltinReport(options.BuiltinReport);
            var quitClock = Stopwatch.StartNew();
            EngineLog.Engine(PatchedTiering.Summary());
            EngineLog.Engine(DetourRoom.Summary());
            QuitStats.Start();
            PlayerLoop.SendApplicationQuit();
            QuitStats.Mark("OnApplicationQuit");
            // The window answers the system while a save is written (PumpEvents).
            GameTweaks.GameTweaks.FinishSaves(platform == null ? null : () =>
            {
                try { platform.PumpEvents(); }
                catch (Exception) { }
            });
            QuitStats.Mark("saves");
            if (platform != null)
            {
                // A window that leaves for the quit is no hang (crash.c, window_hung).
                NativeCrashes.Describe("window", "0");
                platform.HideForQuit();
                QuitStats.Mark("hiding the window");
                double hidden = quitClock.Elapsed.TotalMilliseconds;
                EngineLog.Engine($"Quit: the window left the screen {hidden:0} ms after the last frame");
                // The device's threads end with their work done: a thread cut off inside a GPU
                // wait by the process's end has been followed by a kernel soft lockup on WSL.
                OniMoono.Engine.Rendering.GraphicsDevice.Current.StopForQuit();
                OniMoono.Engine.Rendering.GraphicsDevice.Install(new OniMoono.Engine.Rendering.NullRenderDevice());
                // A quit for an error (the graphics device stopped working): the error stays on
                // screen until the player closes it, then the quit goes on.
                if (PlayerLoop.QuitError is { } error)
                {
                    EngineLog.Engine($"Quit: the error for the player: {Launch.StandaloneLaunch.TellBeforeQuit(error)}");
                    QuitStats.Mark("the error");
                }
            }
            SceneLoader.UnloadAll();
            Lifecycle.ProcessDestroyQueue(drain: true);
            QuitStats.Mark("unloading");
            // A save an OnDestroy started is finished too.
            GameTweaks.GameTweaks.Shutdown();
            QuitStats.Mark("tweaks");
            double total = quitClock.Elapsed.TotalMilliseconds;
            EngineLog.Engine($"Quit took {total:0} ms");
            QuitStats.Log();
            OniMoono.Engine.UI.CanvasSystem.LogSkipTotals();
            OniMoono.Engine.UI.TextScaleWatch.LogTotals();
            EngineLog.Engine($"Exiting after {frame} frames with code {PlayerLoop.ExitCode}");
            EngineLog.Close();
            Console.Out.Flush();
            Console.Error.Flush();
            // The process ends here without running native libraries' exit-time teardown: game
            // threads may still be inside native plugins (worldgen settling in SimDLL), and the
            // plugins' static destructors would free state under them. Unity's player likewise
            // ends without waiting for or tearing down under foreign threads. The game registers
            // no ProcessExit handlers.
            ProcessExit(PlayerLoop.ExitCode);
            return PlayerLoop.ExitCode;
        }

        /// The builtin objects the game's files loaded (`--report-builtin-assets`).
        [RunsRarely("for a report from the command line")]
        static void WriteBuiltinReport(string path) =>
            File.WriteAllLines(path, OniMoono.Engine.Assets.ObjectLoader.BuiltinLoads()
                .Select(b => $"{b.File}\t{b.PathId}\t{b.ClassId}\t{b.Type}\t{b.Name}"));

        /// No renderer could start (Renderers.Open tried each): the player is told why, with each
        /// renderer's reason, and the game ends with exit code 1, a quit and no crash. No window
        /// exists: the crash window tells it, with the log to report, once the process has ended, or
        /// without one a message as at a quit for an error (TellBeforeQuit).
        [RunsRarely("at start-up and exit")]
        static int NoGraphics(OniMoono.Desktop.GraphicsUnavailableException e)
        {
            EngineLog.Engine($"renderer: none could start ({string.Join("; ", e.Reasons)})");
            var message = Launch.StartText.Text(Launch.StartText.NoGraphics,
                string.Join("\n", e.Reasons.Select(r => "• " + r)), EngineLog.FilePath ?? Application.consoleLogPath);
            var told = NativeCrashes.Failure(NativeCrashes.FailureKind.Graphics, string.Join("; ", e.Reasons)) ? "the crash window" : Launch.StandaloneLaunch.TellBeforeQuit(message);
            EngineLog.Engine($"Quit: the error for the player: {told}");
            EngineLog.Engine("Exiting after 0 frames with code 1");
            EngineLog.Close();
            Console.Out.Flush();
            Console.Error.Flush();
            ProcessExit(1);
            return 1;
        }

        static readonly object stopping = new();

        /// A file the game can't go on without (AssemblyPolicy: one of Moono's own an antivirus
        /// blocks, a game file another process holds), whenever the game first needs it: the error
        /// for the player as at a quit for one (TellBeforeQuit), then the process ends with 2, as
        /// Program's start-up messages do. Once: another thread's failure waits here until then.
        internal static void StopForFile(string logLine, string message)
        {
            lock (stopping)
            {
                EngineLog.Engine(logLine);
                EngineLog.Engine($"Quit: the error for the player: {Launch.StandaloneLaunch.TellBeforeQuit(message)}");
                EngineLog.Engine("Exiting with code 2");
                EngineLog.Close();
                Console.Out.Flush();
                Console.Error.Flush();
                ProcessExit(2);
            }
        }

        /// The window and its graphics device for the renderer option (Renderers.Open: Vulkan
        /// unless it cannot start or OpenGL was chosen).
        internal static (OniMoono.Desktop.GlfwPlatform, OniMoono.Engine.Rendering.RenderDevice) OpenDevice(Options options, OniMoono.Desktop.WindowSettings? settings = null)
        {
            var cache = string.IsNullOrEmpty(EngineConfig.TemporaryCachePath) ? null : Path.Combine(EngineConfig.TemporaryCachePath, "oni-moono");
            return OniMoono.Desktop.Renderers.Open(settings ?? WindowSettingsFor(options), options.Renderer ?? OniMoono.Desktop.Renderers.Auto,
                options.RendererSource is { Length: > 0 } s ? s : "default", options.Gpu ?? GpuChoice.Default, cache);
        }

        /// Diagnostics (`--dump-hierarchy`): the subtree at a path, one line per GameObject.
        [RunsRarely("for a dump from the command line")]
        static string HierarchyDump(string path)
        {
            var root = FindIncludingInactive(path);
            if (root == null) return $"hierarchy {path}: not found";
            var text = new System.Text.StringBuilder($"hierarchy {path}:");
            void Walk(Transform t, int depth)
            {
                var go = t.gameObject;
                var rect = (t is RectTransform rt ? $" rect {rt.rect} anchored {rt.anchoredPosition}" : "") + (t.localScale != Vector3.one ? $" scale {t.localScale}" : "") + $" world {t.position}";
                var comps = string.Join(",", go.GetComponents<Component>().Where(c => c != null && c is not Transform).Select(c => c is Behaviour b && !b.enabled ? c.GetType().Name + "(off)" : c.GetType().Name));
                text.Append($"\n{new string(' ', depth * 2)}{go.name} self={go.activeSelf} hier={go.activeInHierarchy}{rect} [{comps}]");
                for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), depth + 1);
            }
            Walk(root.transform, 1);
            return text.ToString();
        }

        /// A GameObject by path, inactive objects included (GameObject.Find sees active ones
        /// only): the deepest active prefix by GameObject.Find, the rest by walking children. A
        /// `*` segment matches the first child that leads to a match.
        static GameObject? FindIncludingInactive(string path)
        {
            if (!path.Contains('*') && GameObject.Find(path) is { } direct) return direct;
            var parts = path.TrimStart('/').Split('/');
            static Transform? Descend(Transform t, ReadOnlySpan<string> rest)
            {
                if (rest.Length == 0) return t;
                for (int i = 0; i < t.childCount; i++)
                {
                    var child = t.GetChild(i);
                    if (rest[0] != "*" && child.name != rest[0]) continue;
                    var found = Descend(child, rest[1..]);
                    if (found != null) return found;
                }
                return null;
            }
            for (int n = parts.Length; n > 0; n--)
            {
                if (parts.AsSpan(0, n).Contains("*")) continue;
                var found = GameObject.Find("/" + string.Join('/', parts[..n]));
                if (found != null) return Descend(found.transform, parts.AsSpan(n))?.gameObject;
            }
            return null;
        }

        /// Diagnostics (`--dump-component`): a component's serialized fields (public or
        /// [SerializeField], not [NonSerialized]) and their current values.
        [RunsRarely("for a dump from the command line")]
        static string ComponentDump(string spec)
        {
            int bar = spec.LastIndexOf('|');
            var go = FindIncludingInactive(spec[..bar]);
            if (go == null) return $"component {spec}: GameObject not found";
            var component = go.GetComponents<Component>().FirstOrDefault(c => c != null && c.GetType().Name == spec[(bar + 1)..]);
            if (component == null) return $"component {spec}: not found";
            var text = new System.Text.StringBuilder($"component {spec}:");
            for (var t = component.GetType(); t != null && t != typeof(MonoBehaviour) && t != typeof(Component); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    bool serialized = (f.IsPublic || f.IsDefined(typeof(SerializeField), false)) && !f.IsDefined(typeof(NonSerializedAttribute), false);
                    if (!serialized) continue;
                    var v = f.GetValue(component);
                    var shown = v is LayerMask m ? $"LayerMask {m.value} (0x{m.value:X})" : v?.ToString() ?? "null";
                    text.Append($"\n  {t.Name}.{f.Name} = {shown}");
                }
            return text.ToString();
        }

        /// Ends the process at once, without static destructors or other exit handlers: _exit on
        /// Linux, TerminateProcess of the current process on Windows (ExitProcess would run the
        /// plugins' DLL detach code, under their own threads, as static destructors would).
        static void ProcessExit(int status)
        {
            NativeCrashes.Exiting(status);
            if (OperatingSystem.IsWindows()) TerminateProcess(GetCurrentProcess(), (uint)status);
            else LinuxExit(status);
        }

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "_exit")]
        static extern void LinuxExit(int status);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool TerminateProcess(IntPtr process, uint exitCode);

        /// The player window as Unity's player opens it: the mode and size saved at the last run
        /// (ScreenManagerPrefs), else PlayerSettings' (native resolution when so configured),
        /// overridden by Unity's -screen-* / -window-mode arguments.
        static OniMoono.Desktop.WindowSettings WindowSettingsFor(Options options)
        {
            var defaults = OniMoono.Engine.Platform.ScreenManagerPrefs.ProjectDefaults() ?? throw new InvalidOperationException("project settings not loaded");
            var saved = OniMoono.Engine.Platform.ScreenManagerPrefs.Saved(defaults);
            var (width, height, mode) = OniMoono.Engine.Platform.ScreenManagerPrefs.Start(saved, options.ScreenWidth, options.ScreenHeight, options.ScreenFullscreen, options.WindowMode);
            EngineLog.Engine($"window: opens {Size(width, height)} {mode} (from {(saved == defaults.Window ? "PlayerSettings" : "the saved window")}: {Size(saved.Width, saved.Height)} {saved.Mode})");
            return new OniMoono.Desktop.WindowSettings(EngineConfig.ProductName, width, height, mode)
            {
                IgnoreUserInput = options.Input.Any || options.Background, DebugContext = options.GlDebug, Monitor = options.Monitor, NoFocus = options.NoFocus,
                ContextFreeWindow = OperatingSystem.IsWindows() && options.Dxgi != false,
                Position = OperatingSystem.IsMacOS() ? OniMoono.Engine.Platform.ScreenManagerPrefs.SavedPosition() : null,
            };
        }

        static string Size(int width, int height) => width > 0 && height > 0 ? $"{width}x{height}" : "monitor-sized";

        /// Frame pacing as in Unity's desktop player: with vSync the swap paces frames (the
        /// presenter's wait for the previous frame), otherwise Application.targetFrameRate when
        /// set, otherwise none. Without a display there is no swap; frames are paced at
        /// targetFrameRate or 60 Hz. --max-frame-rate bounds the rate in any case. The cap is
        /// paced against a running deadline (FramePace). While the smooth camera's display thread
        /// presents, no swap paces the frames: with vsync they are capped at the refresh rate
        /// divided by the swap interval, as the swap would (FramePacing.HandedOver).
        static void Throttle(Stopwatch clock, double frameStart, bool display, int maxFrameRate)
        {
            int target = PlayerLoop.TargetFrameRate;
            if (display && QualitySettings.vSyncCount > 0) target = 0;
            else if (!display && target <= 0) target = 60;
            if (maxFrameRate > 0 && (target <= 0 || target > maxFrameRate)) target = maxFrameRate;
            double period = target > 0 ? 1.0 / target : 0;
            long handover = display ? FramePacing.HandoverPeriodTicks : 0;
            double limit = period;
            if (handover > 0) period = Math.Max(period, (double)handover / Stopwatch.Frequency);
            // (Called without a cap too: the next capped frame then counts from its own start.)
            double remaining = pace.RemainingFor(clock.Elapsed.TotalSeconds, frameStart, period);
            // Held by a limit under vsync: the frame's time is the limit's, not whole refreshes.
            FramePacing.Limited(remaining > 0.001 && period == limit ? limit : 0);
            if (remaining > 0.001) FrameSleep.For(remaining);
        }

        static FramePace pace;
    }

    /// The frame cap's sleep. Windows' Sleep ends on the system timer's tick, 15.6 ms unless a
    /// process raised the resolution, so a 12 ms sleep took 15.6 or 31 ms: a cap of 50 fps ran at
    /// 32. A high-resolution waitable timer (Windows 10 1803 on) ends within about half a
    /// millisecond, without raising the timer's resolution for the whole system; elsewhere, or
    /// when the timer cannot be made, Thread.Sleep.
    internal static class FrameSleep
    {
        static IntPtr timer;
        static bool tried;

        public static void For(double seconds)
        {
            if (OperatingSystem.IsWindows() && Timer() != IntPtr.Zero)
            {
                long due = -(long)(seconds * 10_000_000);
                if (SetWaitableTimerEx(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0) != 0
                    && WaitForSingleObject(timer, 1000) == 0)
                    return;
            }
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
        }

        static IntPtr Timer()
        {
            if (!tried)
            {
                tried = true;
                // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS.
                timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 0x2, 0x1F0003);
            }
            return timer;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern int SetWaitableTimerEx(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr arg, IntPtr wakeContext, uint tolerableDelay);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    }

    /// [RuntimeInitializeOnLoadMethod] methods, as recorded at build time in
    /// RuntimeInitializeOnLoads.json, run by load phase.
    internal sealed class RuntimeInitializeHooks
    {
        readonly (int phase, string assembly, string type, string method)[] entries;

        RuntimeInitializeHooks((int, string, string, string)[] e) => entries = e;

        [RunsRarely("at start-up and exit")]
        public static RuntimeInitializeHooks Load(string dataDir)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dataDir, "RuntimeInitializeOnLoads.json")));
            var list = doc.RootElement.GetProperty("root"u8).EnumerateArray().Select(e =>
            {
                var ns = e.GetProperty("nameSpace"u8).GetString()!;
                var cls = e.GetProperty("className"u8).GetString()!;
                return (e.GetProperty("loadTypes"u8).GetInt32(), e.GetProperty("assemblyName"u8).GetString()!, ns.Length > 0 ? ns + "." + cls : cls, e.GetProperty("methodName"u8).GetString()!);
            }).ToArray();
            return new RuntimeInitializeHooks(list);
        }

        [RunsRarely("at start-up and exit")]
        public void Run(RuntimeInitializeLoadType phase)
        {
            foreach (var (p, asmName, typeName, methodName) in entries)
            {
                if (p != (int)phase) continue;
                OniMoono.Engine.Platform.MainThreadPump.Maybe();
                // Hooks of assemblies the player does not load (Unity's support packages) don't run.
                var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == asmName);
                if (asm == null) continue;
                var method = asm.GetType(typeName, true)!.GetMethod(methodName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                             ?? throw new MissingMethodException(typeName, methodName);
                try
                {
                    method.Invoke(null, null);
                }
                catch (TargetInvocationException e) when (e.InnerException != null)
                {
                    UnityEngine.Debug.LogException(e.InnerException);
                }
            }
        }
    }
}
