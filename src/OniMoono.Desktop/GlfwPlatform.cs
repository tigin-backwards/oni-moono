using System.Linq;
using System;
using OniMoono.Engine.Rendering;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Brutal.GlfwApi;
using Brutal.GlfwApi.Win32;
using Brutal.Numerics;
using OniMoono.Engine.Platform;
using UnityEngine;
using static Brutal.GlfwApi.Glfw.Constants;

namespace OniMoono.Desktop
{
    /// Window startup settings: the window saved at the last run, else Unity's player defaults
    /// from PlayerSettings (ScreenManagerPrefs), overridable with Unity's player arguments -screen-width, -screen-height, -screen-fullscreen, -monitor and
    /// -window-mode. Unity documents -window-mode exclusive|borderless, for Windows only; ours
    /// takes them everywhere (exclusive is a fullscreen window off Windows), and windowed too.
    /// A device that makes exclusive full screen DXGI's own, as the original's Direct3D 11 does
    /// (D3d11Exclusive): the platform gives it a monitor-sized borderless window and asks it to
    /// go full screen (main thread). Enter returns SetFullscreenState's result: a failure leaves
    /// the window a fullscreen window, as the original falls back to FullScreenWindow.
    internal interface IExclusiveFullScreen
    {
        int Enter(int width, int height, uint refreshNumerator, uint refreshDenominator);
        void Leave();
        bool Active { get; }
    }

    internal sealed record WindowSettings(string Title, int Width, int Height, FullScreenMode Mode)
    {
        /// Development runs driven by scripted input ignore the window's own mouse and keyboard.
        public bool IgnoreUserInput { get; init; }
        /// Diagnostics (--gl-debug): a debug context, whose driver reports errors and
        /// performance problems through GL debug output.
        public bool DebugContext { get; init; }
        /// -monitor N: the monitor to open on, 1-based as in Unity (0: the primary one).
        public int Monitor { get; init; }
        /// The graphics API the window is made for: an OpenGL 4.5 core context (with a hidden
        /// window sharing it, for the GL thread), or none, for a Vulkan surface.
        public RenderApi Api { get; init; } = RenderApi.OpenGl;
        /// --no-focus: the window opens without taking the desktop's focus, and still takes
        /// input once someone focuses it (test runs on a desktop someone is using).
        public bool NoFocus { get; init; }
        /// macOS: the window frame's saved top left (global points), where a window opens.
        public (int X, int Y)? Position { get; init; }
        /// Windows, DXGI on, OpenGL: the visible window gets no OpenGL context or pixel format,
        /// so that only our DXGI swap chain presents to it (GlfwPlatform.PresentWindow).
        public bool ContextFreeWindow { get; init; }
    }

    internal enum RenderApi { OpenGl, Vulkan, Direct3D11, Metal }

    /// The player window (GLFW, with an OpenGL 4.5 core context or for a Vulkan surface) and
    /// its input devices.
    internal sealed unsafe class GlfwPlatform : IPlatform, IDisposable
    {
        readonly GlfwWindow window, renderWindow;
        /// OpenGL with a context-free window: the hidden stand-in for the presenter thread's
        /// context (else null: the presenter uses the visible window's).
        readonly GlfwWindow presentWindow;
        readonly InputStateFeed feed = new();
        FullScreenMode mode;
        int2 windowedPosition, windowedSize;
        /// In exclusive fullscreen, the monitor's mode from before the window took it: GLFW's
        /// video mode is the current one (glfwGetVideoMode), the exclusive mode until it is left.
        GlfwVidMode? desktopBeforeExclusive;
        /// Whether windowedPosition is one the window had as a window, not a fullscreen start's.
        bool windowedPositionKnown;
        bool cursorVisible = true;
        CursorLockMode cursorLock;
        GlfwCursor customCursor;
        /// Windows: custom cursors that follow the pointer size (made on first use).
        Win32Cursor win32Cursor;
        /// Windows: whether the window takes IME input (issue #30).
        Win32Ime ime;
        bool closeRequested;
        /// Our character callback, kept alive for as long as GLFW may call it.
        GlfwCharUnmanagedCallback charCallback;
        /// What a callback of ours threw, thrown again once GLFW's poll returns (an exception
        /// must not unwind through GLFW's native frames).
        Exception callbackFailure;

        public GlfwWindow Window => window;
        /// The window's HWND on Windows (the crash window opens on its monitor), else zero.
        public IntPtr Win32Handle => OperatingSystem.IsWindows() ? (IntPtr)window.GetWin32Window() : IntPtr.Zero;
        /// The window's NSView on macOS (the Metal device puts its CAMetalLayer there), else zero.
        public IntPtr CocoaView => OperatingSystem.IsMacOS() ? (IntPtr)Brutal.GlfwApi.Cocoa.CocoaExtensions.GetCocoaView(window) : IntPtr.Zero;
        /// The window's content scale (the Metal layer's contentsScale).
        public float ContentScale => window.ContentScale.X;
        /// The hidden window whose context the main thread renders with.
        public GlfwWindow RenderWindow => renderWindow;
        /// The window whose context the presenter thread presents with: the visible one, or with
        /// ContextFreeWindow a hidden one (GlPresenter puts that context on the visible window
        /// only if DXGI cannot present: Win32GlWindow).
        public GlfwWindow PresentWindow => presentWindow ?? window;
        /// Whether the visible window was made without the OpenGL context (WindowSettings).
        public bool ContextFreeWindow => presentWindow != null;

        readonly bool scripted;

        /// PROTOTYPE (Gl.RemotePresent), Linux and macOS: the launcher's monitor, which stands in
        /// for GLFW's null platform's (a made-up 1920x1080, one mode): the game's desktop mode,
        /// resolutions and DPI, and the size of its fullscreen window. Read once, as the window
        /// opens. Null elsewhere, and when the launcher could not say.
        readonly Gl.RemoteDisplay remoteDisplay;

        const int GLFW_ANY_PLATFORM = 0x00060000;
        const int GLFW_COCOA_CHDIR_RESOURCES = 0x00051001;
        // GLFW 3.4's string hint, which the binding's GlfwWindowHint does not name.
        const GlfwWindowHint GLFW_WAYLAND_APP_ID = (GlfwWindowHint)0x00026001;
        // GLFW_POSITION_X/Y's "no position" (the system picks one).
        const int GLFW_ANY_POSITION = unchecked((int)0x80000000);
        /// The original Linux player's executable name, its X11 WM_CLASS.
        const string ApplicationId = "OxygenNotIncluded";

        /// The API the window was made for.
        public RenderApi Api { get; }

        static bool errorCallbackSet, initialized;

        /// Initializes GLFW unless it is (the Vulkan device asks it about Vulkan support before
        /// a window exists). Unity's Linux player is an X11 client (XWayland under Wayland
        /// compositors), where window positions exist; GLFW's X11 backend is preferred, else
        /// whatever GLFW finds.
        public static void Initialize()
        {
            if (initialized) return;
            // Once a process: a platform made again (OpenGL after Vulkan could not start) keeps it.
            if (!errorCallbackSet) Glfw.ErrorCallback += (code, description) => Debug.LogWarning($"GLFW {code}: {description}");
            errorCallbackSet = true;
            if (OperatingSystem.IsMacOS() && !Gl.RemotePresent.On) MacBundleLaunch();
            // PROTOTYPE (Gl.RemotePresent, Linux): the sandbox's launcher shows the game, which has
            // no display: GLFW's null platform (GLFW_PLATFORM_NULL), its window and monitor in memory.
            if ((OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && Gl.RemotePresent.On)
            {
                Glfw.SetInitHint(GlfwInitHint.Platform, 0x00060005);
                if (!(initialized = InitWithoutJoysticks())) throw new InvalidOperationException("GLFW's null platform could not initialize.");
                return;
            }
            // Unity's Linux player is an X11 client (XWayland under Wayland compositors), where
            // window positions exist; prefer GLFW's X11 backend, else whatever GLFW finds. The
            // retry for when X11 is supported and DISPLAY set but its init fails is a guard only:
            // no such display has been seen.
            if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 }
                && Glfw.IsPlatformSupported(Brutal.GlfwApi.GlfwPlatform.X11))
            {
                Glfw.SetInitHint(GlfwInitHint.Platform, (int)Brutal.GlfwApi.GlfwPlatform.X11);
                initialized = InitWithoutJoysticks();
                if (!initialized) Glfw.SetInitHint(GlfwInitHint.Platform, GLFW_ANY_PLATFORM);
            }
            if (!initialized && !(initialized = InitWithoutJoysticks())) throw new InvalidOperationException("GLFW could not initialize (no display available).");
            // Xlib's default handler ends the process on any failed request: a RandR one fails
            // when a monitor goes before GLFW sees it go (#129).
            if (Glfw.GetPlatform() == Brutal.GlfwApi.GlfwPlatform.X11) X11Errors.Install(Brutal.GlfwApi.X11.X11Extensions.GetX11Display());
        }

        /// glfwInit as the binding's Glfw.Init, without its glfwSetJoystickCallback: that call
        /// starts GLFW's joystick support, which on Windows makes a DirectInput device list then
        /// and again on every HID device's arrival (WM_DEVICECHANGE to GLFW's helper window, on the
        /// main thread). DirectInput asks each HID device for its name (HidD_GetProductString),
        /// and one that never answered hung the game (crash 2026-12-06-f4239431). Nothing here
        /// reads a joystick through GLFW: controllers go through Steam Input, and GLFW starts
        /// joysticks only when one of its joystick functions is called. The monitor callback is
        /// set as Glfw.Init sets it, and the binding's Initialized, so that Glfw.Terminate runs.
        internal static bool InitWithoutJoysticks()
        {
            RuntimeHelpers.RunClassConstructor(typeof(Glfw).TypeHandle); // loads glfw3 and sets the error callback
            if (Glfw.PInvoke.Init() != GLFW_TRUE) return false;
            SetBindingInitialized(null, true);
            Glfw.PInvoke.SetMonitorCallback(BindingMonitorCallback(null));
            return true;
        }

        const string GlfwType = "Brutal.GlfwApi.Glfw, Brutal.Glfw";

        [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "set_Initialized")]
        static extern void SetBindingInitialized([UnsafeAccessorType(GlfwType)] object glfw, bool value);

        [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "MonitorUnmanagedCallback")]
        static extern ref GlfwMonitorUnmanagedCallback BindingMonitorCallback([UnsafeAccessorType(GlfwType)] object glfw);

        /// macOS: the player runs from an app bundle (OniMoono.app, for Game Mode: ARCHITECTURE §2,
        /// "The macOS app bundle"), and AppKit launches a bundled application as one:
        /// - After a run that did not quit (a crash, a kill), NSApplication's launch in glfwInit
        ///   asks whether to reopen its windows, in a modal alert, and the game waited there for
        ///   good before its first frame (measured on the real Mac, docs/research/macos-metal.md
        ///   §19.9). The game has no windows to restore: ApplePersistenceIgnoreState YES.
        /// - NSApplication would take a command-line argument it does not know (a path such as
        ///   `--game …/OxygenNotIncluded.app`) for a document to open: NSTreatUnknownArgumentsAsOpen
        ///   NO, as SDL sets it.
        /// Both in the registration domain, so a user's own setting still wins.
        /// - GLFW's init would make the bundle's Contents/Resources the working folder
        ///   (GLFW_COCOA_CHDIR_RESOURCES, on by default): the player keeps the one it was started
        ///   in, where a relative --game or --log resolves.
        static void MacBundleLaunch()
        {
            MacAppDefaults();
            Glfw.SetInitHint((GlfwInitHint)GLFW_COCOA_CHDIR_RESOURCES, 0);
        }

        /// The first two of MacBundleLaunch's: AppKit's defaults for an app with no windows to
        /// restore and no documents, before NSApplication launches (the launcher's SDL window
        /// too, LauncherWindow.Run).
        internal static void MacAppDefaults()
        {
            using (Metal.ObjC.Pool())
            {
                var defaults = Metal.ObjC.Send(Metal.ObjC.Class("NSUserDefaults"), Metal.ObjC.Sel("standardUserDefaults"));
                var registered = Metal.ObjC.Send(Metal.ObjC.Class("NSMutableDictionary"), Metal.ObjC.Sel("dictionary"));
                foreach (var (key, value) in new[] { ("ApplePersistenceIgnoreState", "YES"), ("NSTreatUnknownArgumentsAsOpen", "NO") })
                    Metal.ObjC.Call(registered, Metal.ObjC.Sel("setObject:forKey:"), Metal.ObjC.NSString(value), Metal.ObjC.NSString(key));
                Metal.ObjC.Call(defaults, Metal.ObjC.Sel("registerDefaults:"), registered);
            }
        }

        public GlfwPlatform(WindowSettings settings)
        {
            Api = settings.Api;
            Initialize();
            Glfw.DefaultWindowHints();
            bool contextFree = Api == RenderApi.OpenGl && settings.ContextFreeWindow && OperatingSystem.IsWindows();
            if (Api is RenderApi.Vulkan or RenderApi.Direct3D11 or RenderApi.Metal) Glfw.WindowHint(GlfwWindowHint.ClientApi, GLFW_NO_API);
            else
            {
                // A window has one flip-model swap chain at most (CreateSwapChainForHwnd), and an
                // OpenGL driver may give a window with a GL pixel format and context one of its
                // own: with NVIDIA's "Vulkan/OpenGL present method" at "Prefer layered on DXGI
                // swapchain" ours was refused with E_ACCESSDENIED (measured). So with DXGI the
                // visible window gets no context, and the presenter's lives on a hidden window
                // (presentWindow).
                Glfw.WindowHint(GlfwWindowHint.ClientApi, contextFree ? GLFW_NO_API : GLFW_OPENGL_API);
                Glfw.WindowHint(GlfwWindowHint.ContextVersionMajor, 4);
                Glfw.WindowHint(GlfwWindowHint.ContextVersionMinor, 5);
                Glfw.WindowHint(GlfwWindowHint.OpenGlProfile, GLFW_OPENGL_CORE_PROFILE);
                Glfw.WindowHint(GlfwWindowHint.OpenGlForwardCompat, GLFW_TRUE);
                Glfw.WindowHint(GlfwWindowHint.OpenGlDebugContext, settings.DebugContext ? GLFW_TRUE : GLFW_FALSE);
                Glfw.WindowHint(GlfwWindowHint.DepthBits, 24);
                Glfw.WindowHint(GlfwWindowHint.StencilBits, 8);
                Glfw.WindowHint(GlfwWindowHint.Doublebuffer, GLFW_TRUE);
            }
            Glfw.WindowHint(GlfwWindowHint.Visible, GLFW_FALSE);
            // Scripted runs take no input from the desktop and do not take its focus either.
            Glfw.WindowHint(GlfwWindowHint.FocusOnShow, settings.IgnoreUserInput || settings.NoFocus ? GLFW_FALSE : GLFW_TRUE);
            // The window identifies itself as the original's does, so desktops group it with,
            // and take its icon from, the same launchers. Unity's Linux player names the X11
            // class and instance after its executable (WM_CLASS "OxygenNotIncluded",
            // "OxygenNotIncluded" as shipped); GLFW would use the title. Unity's Wayland app ID
            // is unmeasured here, so ours takes the X11 class, the name a .desktop entry's
            // StartupWMClass already matches.
            Glfw.WindowHint(GlfwWindowHint.X11ClassName, ApplicationId);
            Glfw.WindowHint(GlfwWindowHint.X11InstanceName, ApplicationId);
            Glfw.WindowHint(GLFW_WAYLAND_APP_ID, ApplicationId);

            var monitors = TestNoMonitor ? default : StartMonitors();
            var monitor = TestNoMonitor ? GlfwMonitor.Null : Glfw.PrimaryMonitor;
            if (TestNoMonitor) OniMoono.Engine.EngineLog.Engine("window: no monitor connected (a test); the window opens without one");
            if (settings.Monitor >= 1 && settings.Monitor <= monitors.Length) monitor = monitors[settings.Monitor - 1];
            // With no monitor (GLFW lists none while Windows takes every display away), nothing
            // may reach GLFW's monitor functions (CurrentMonitor): the window opens at the size
            // asked for, else 1920x1080, at 0,0 (crashes#29).
            bool noMonitor = monitor.IsNull();
            if (Gl.RemotePresent.On && !OperatingSystem.IsWindows())
            {
                remoteDisplay = Gl.RemotePresent.Presenter.Display();
                OniMoono.Engine.EngineLog.Engine(remoteDisplay is { } d
                    ? $"window: the launcher's monitor, {d.Width}x{d.Height} at {d.Refresh} Hz ({d.Modes.Length} modes), stands in for GLFW's null one"
                    : "window: the launcher did not describe its monitor; GLFW's null one (1920x1080) stands in");
            }
            var read = noMonitor ? default : MonitorMode(monitor);
            var desktopSize = StartDesktopSize(new int2(read.Width, read.Height), settings.Width, settings.Height);
            var desktop = read.Width == desktopSize.X && read.Height == desktopSize.Y ? read : new GlfwVidMode { Width = desktopSize.X, Height = desktopSize.Y, RefreshRate = 60 };
            var monitorPosition = noMonitor ? default : monitor.Position;
            mode = StartMode(Supported(settings.Mode), noMonitor);
            // The size asked for is in pixels; GLFW's window sizes are in points (macOS).
            float scale = PixelsPerPoint(monitor);
            var desktopPixels = PointsToPixels(new int2(desktop.Width, desktop.Height), scale);
            int width = settings.Width > 0 ? settings.Width : desktopPixels.X;
            int height = settings.Height > 0 ? settings.Height : desktopPixels.Y;
            var windowPoints = PixelsToPoints(new int2(width, height), scale);
            // macOS: a fullscreen window is a window with its frame taken to a full-screen Space
            // once shown (MacFullScreen), created as the windowed window it comes back to.
            bool macSpace = MacSpaces && IsMacSpaceMode(mode);
            if (mode is FullScreenMode.FullScreenWindow && !macSpace) Glfw.WindowHint(GlfwWindowHint.Decorated, GLFW_FALSE);
            // GLFW minimizes a monitor's window when it loses the focus (X11's FocusOut); off
            // Windows that is every fullscreen window (WindowManagerFullscreen), and SDL, which
            // Unity's Linux player runs on, keeps a fullscreen-desktop window up.
            if (WindowManagerFullscreen) Glfw.WindowHint(GlfwWindowHint.AutoIconify, GLFW_FALSE);
            // The window is created where it will be placed, so that the placement it restores to
            // after being maximized while hidden is on its monitor. GLFW maximizes a hidden
            // window by hand (maximizeWindowManually: WS_MAXIMIZE and a move to the work area),
            // not through ShowWindow. Observed on Windows 11 (build 26200) with a hidden test
            // window: after a SetWindowPos to the second monitor and that manual maximize,
            // GetWindowPlacement still gave the CW_USEDEFAULT rectangle it was created with
            // (unless the placement had been read after the move), and our window, created at
            // the default position, came back on the first monitor when restored (06e61962).
            // Created at its position it is fine: GLFW's createNativeWindow itself reads and
            // sets the new window's placement (Get/SetWindowPlacement) after creating it.
            if (mode != FullScreenMode.ExclusiveFullScreen || macSpace)
            {
                var position = mode == FullScreenMode.FullScreenWindow && !macSpace
                    ? monitorPosition
                    : monitorPosition + (new int2(desktop.Width, desktop.Height) - windowPoints) / 2;
                Glfw.WindowHint(GlfwWindowHint.PositionX, position.X);
                Glfw.WindowHint(GlfwWindowHint.PositionY, position.Y);
            }
            window = Glfw.CreateWindow(new GlfwWindow.CreateInfo
            {
                Title = settings.Title,
                Size = mode == FullScreenMode.FullScreenWindow && !macSpace ? new int2(desktop.Width, desktop.Height) : windowPoints,
                Monitor = mode == FullScreenMode.ExclusiveFullScreen && !macSpace ? monitor : GlfwMonitor.Null,
            });
            Glfw.WindowHint(GlfwWindowHint.PositionX, GLFW_ANY_POSITION);
            Glfw.WindowHint(GlfwWindowHint.PositionY, GLFW_ANY_POSITION);
            windowedSize = windowPoints;
            if (mode == FullScreenMode.FullScreenWindow && !macSpace) window.Position = monitorPosition;
            else if ((mode != FullScreenMode.ExclusiveFullScreen || macSpace) && !noMonitor) window.CenterToMonitor(monitor);
            if (MacSpaces && !noMonitor) window.Position = macPlacedAt = MacWindowPlace(monitor, settings.Position);
            windowedPosition = window.Position;
            windowedPositionKnown = mode is FullScreenMode.Windowed or FullScreenMode.MaximizedWindow || macSpace;
            if (mode == FullScreenMode.ExclusiveFullScreen && !macSpace) desktopBeforeExclusive = desktop;
            if (scale != 1f)
                OniMoono.Engine.EngineLog.Engine($"window: {width}x{height} pixels at {scale} pixels a point: {windowPoints.X}x{windowPoints.Y} points");
            if (settings.Monitor > 0)
                OniMoono.Engine.EngineLog.Engine($"window: monitor {settings.Monitor} of {monitors.Length} at {monitorPosition.X},{monitorPosition.Y}; window at {window.Position.X},{window.Position.Y}");
            SetIcon(window);
            if (mode == FullScreenMode.MaximizedWindow && !macSpace
                || mode == FullScreenMode.Windowed && !noMonitor && TooLargeForWorkArea(monitor, windowPoints))
                MaximizeWindow();
            // OpenGL: rendering happens on this thread in a hidden window's context shared with
            // the presenter thread's (GlPresenter): the visible window's, or a context-free
            // window's hidden stand-in.
            if (Api == RenderApi.OpenGl)
            {
                if (contextFree)
                {
                    // Overlays that hook the APIs a process presents with see only DXGI: RivaTuner
                    // Statistics Server takes a process that has called SwapBuffers once for an
                    // OpenGL one and skips its DXGI presents for good (IgnoreDXGIInterop, its
                    // default), and it hooks only the Direct3D runtimes loaded by the time it
                    // injects, as windows are made (measured with RTSS 7.3.7). GLFW clears and swaps
                    // every double-buffered window once as it makes its context, so the hidden
                    // windows are single-buffered (never presented: the presenter draws into a
                    // framebuffer of its own), and d3d11.dll and dxgi.dll are loaded first. A driver
                    // with no single-buffered pixel format gets double-buffered ones, as before.
                    System.Runtime.InteropServices.NativeLibrary.TryLoad("d3d11.dll", typeof(Gl.Dxgi).Assembly, null, out _);
                    System.Runtime.InteropServices.NativeLibrary.TryLoad("dxgi.dll", typeof(Gl.Dxgi).Assembly, null, out _);
                    Glfw.WindowHint(GlfwWindowHint.ClientApi, GLFW_OPENGL_API);
                    presentWindow = HiddenGlWindow(settings.Title, default);
                    renderWindow = HiddenGlWindow(settings.Title, presentWindow);
                }
                else
                    renderWindow = Glfw.CreateWindow(new GlfwWindow.CreateInfo
                    {
                        Title = settings.Title,
                        Size = new int2(1, 1),
                        Monitor = GlfwMonitor.Null,
                        Share = PresentWindow,
                    });
                renderWindow.MakeContextCurrent();
            }
            if (OperatingSystem.IsWindows()) Win32TitleBar.Apply((IntPtr)window.GetWin32Window());
            // Before the window is shown, so that the focus it takes as it shows applies the mode.
            // (Gl.RemotePresent: the launcher's window has the IME, as the game asks: RemoteIme.)
            if (OperatingSystem.IsWindows() && !Gl.RemotePresent.On) ime = new Win32Ime((IntPtr)window.GetWin32Window(), OnImeResult, e => callbackFailure ??= e);
            // Precise scroll deltas at Unity's scale; the input method only while a text field
            // asks for it, its composition as Input.compositionString and its candidate window
            // at the field's caret, as Unity's Mac player (MacContentView).
            // ONI_MAC_GLFW_TEXT_INPUT=1 leaves GLFW's own text input, for comparisons.
            if (OperatingSystem.IsMacOS() && !settings.IgnoreUserInput && !Gl.RemotePresent.On)
                MacContentView.Install(CocoaView, Environment.GetEnvironmentVariable("ONI_MAC_GLFW_TEXT_INPUT") == "1" ? null : new MacTextInput(this), e => callbackFailure ??= e);
            // Showing it focuses it unless FocusOnShow is off (glfwShowWindow). An exclusive
            // fullscreen window is already shown and focused (_glfwCreateWindowWin32).
            // PROTOTYPE (Gl.RemotePresent): the window stays hidden; the launcher shows its own
            // over it and posts it the input.
            if (Gl.RemotePresent.On)
            {
                var at = window.Position;
                var size = window.Size;
                // The game presents itself after all (Gl.RemotePresent.GiveUp): its window shows.
                Gl.RemotePresent.Ended += () => remoteEnded = true;
                string why = Gl.RemotePresent.Presenter.WindowMade(OperatingSystem.IsWindows() ? (IntPtr)window.GetWin32Window() : IntPtr.Zero,
                    at.X, at.Y, size.X, size.Y, (int)RemoteGeometryFlags(), settings.Title, remoteEvents.Enqueue);
                OniMoono.Engine.EngineLog.Engine(why == null ? $"window: hidden; the launcher's window shows the game ({size.X}x{size.Y} at {at.X},{at.Y})" : $"window: the launcher's window failed: {why}");
            }
            else window.Visible = true;
            // Shown first: GLFW maps a hidden window as it gives it a monitor (X11's
            // glfwSetWindowMonitor), before the context above existed.
            if (WindowManagerFullscreen && mode == FullScreenMode.FullScreenWindow && !noMonitor) TakeMonitor(monitor);
            if (MacSpaces)
            {
                macWindow = MacFullScreen.Window(CocoaView);
                MacFullScreen.SetUp(macWindow);
                MacFullScreen.SetUpWindowMenu(macWindow);
                macWindowsMenu = MacFullScreen.WindowsMenu();
                if (macSpace) AskMacSpace(true, mode != FullScreenMode.MaximizedWindow);
            }

            // Scripted runs (host --input) take input only from the script.
            scripted = settings.IgnoreUserInput;
            if (scripted) InputState.Instance.MousePresent = true;
            else
            {
                // The modifiers held are read as each event comes in: one reported later (pumped
                // meanwhile) would otherwise take those of the last event GLFW has seen.
                window.OnKey += (w, key, scancode, action, mods) =>
                {
                    TestInputTrace?.Invoke($"key {(int)key} scancode {scancode} action {(int)action} mods {(int)mods}");
                    if (OniMoono.Engine.PlayerLoop.FrameStats) OniMoono.Engine.EarlyFrameParts.Keys++;
                    // Raw input steered the view from this key already (CameraInput): its time.
                    var code = keysHeld.Of(key, scancode, action);
                    if (CameraInput.Steering) CameraInput.TookKey(key, scancode, code, (int)action, CameraInput.Now);
                    KeyEvent(key, code, action, mods);
                };
                // BRUTAL's own character thunk cuts the code point to 16 bits ((ushort)point), so
                // characters above U+FFFF (emoji) arrived as others, or as a lone surrogate:
                // ours replaces it, with the whole code point. BRUTAL's other callbacks stay.
                charCallback = OnCharNative;
                Glfw.PInvoke.SetCharCallback(window, charCallback);
                window.OnMouseButton += (w, button, action, mods) =>
                {
                    TestInputTrace?.Invoke($"button {(int)button} action {(int)action} mods {(int)mods}");
                    var held = Modifiers();
                    bool steering = CameraInput.Steering;
                    CameraInput.Grab? sample = null;
                    double time = steering ? CameraInput.TookButton((int)button, (int)action, CameraInput.Now, out sample) : 0;
                    if (AsyncCamera.Open)
                    {
                        if (sample is { } raw)
                            raw.Apply((int)button == 1 ? 2 : 4, action == GlfwButtonAction.Press, FramebufferHeight, window.IsFocused);
                        else if ((int)button is 1 or 2)
                        {
                            double2 pos;
                            if (OperatingSystem.IsWindows() && Win32Cursor.ButtonPosition(Win32Handle, out int mx, out int my))
                                pos = new(mx, my);
                            else
                            {
                                Glfw.PInvoke.GetCursorPos(window, out double x, out double y);
                                pos = new(x, y);
                            }
                            var pixel = ToPixels(pos);
                            float u = pixel.x / Math.Max(1, FramebufferWidth), v = pixel.y / Math.Max(1, FramebufferHeight);
                            AsyncCamera.GripButton((int)button == 1 ? 2 : 4, action == GlfwButtonAction.Press, u, v, window.IsFocused, time);
                        }
                        var view = AsyncCamera.PointerSnapshot();
                        Report(() => { AsyncCamera.LatchPointer(view); OnMouseButton(button, action, held); });
                    }
                    else Report(() => OnMouseButton(button, action, held));
                };
                window.OnCursorPos += (_, pos) =>
                {
                    if (OniMoono.Engine.PlayerLoop.FrameStats) OniMoono.Engine.EarlyFrameParts.Pointer++;
                    Report(() => feed.MouseMoved(ToPixels(pos)));
                };
                window.OnScroll += (_, offset) =>
                {
                    TestInputTrace?.Invoke($"scroll {offset.X} {offset.Y}");
                    if (CameraInput.Steering) CameraInput.TookScroll(offset.Y, CameraInput.Now);
                    var (x, y) = OperatingSystem.IsMacOS() ? MacContentView.UnityScroll(offset.X, offset.Y, MacContentView.ScrollPrecise) : (offset.X, offset.Y);
                    Report(() => feed.Scrolled(new Vector2((float)x, (float)y), MouseGuiPosition()));
                };
                // PROTOTYPE: a hidden window gets WM_MOUSELEAVE after every move GLFW tracks.
                if (!Gl.RemotePresent.On) window.OnCursorEnter += (_, entered) => Report(() => InputState.Instance.MousePresent = entered);
            }
            window.OnClose += _ => Report(() => closeRequested = true);
            window.OnFramebufferSize += (_, size) => Report(ReadFramebufferSize);
            Glfw.MonitorCallback += (_, _) => Report(RefreshWindowState);
            // The window may have moved to another monitor.
            window.OnPosition += (_, _) => Report(RefreshWindowState);
            // Its DPI changed (WM_DPICHANGED on Windows: moved to a monitor of another scale, or
            // the scale changed): Screen.dpi follows.
            window.OnContentScale += (_, _) => Report(RefreshWindowState);
            // The system may have discarded what the window showed: GLFW's refresh callback says
            // so (exposure). Told at once, during a pump too: the presenter shows the last frame
            // again, which changes nothing the frame sees. Focus changes are told too, in case a
            // compositor changes how it presents a fullscreen window as it gains or loses the
            // focus without an expose; that is unconfirmed (never observed), but a present
            // again costs little.
            window.OnRefresh += _ => ContentsDamaged?.Invoke();
            window.OnFocus += (_, _) => { ContentsDamaged?.Invoke(); CameraInput.AskLayout(); };
            // DXGI's exclusive full screen losing the focus: the window goes windowed after this
            // poll (PollEvents), as the original's does (j0009185), not from inside the callback.
            window.OnFocus += (_, _) =>
            {
                if (!window.IsFocused && mode == FullScreenMode.ExclusiveFullScreen && DeviceExclusive is { Active: true }) exclusiveFocusLost = true;
            };
            if (Gl.PresentTrace.Enabled)
            {
                window.OnFocus += (_, e) => Trace($"focus {e}");
                window.OnIconify += (_, e) => Trace($"iconify {e}");
                window.OnMaximize += (_, e) => Trace($"maximize {e}");
                window.OnSize += (_, e) => Trace($"window size {e}");
                window.OnFramebufferSize += (_, e) => Trace($"framebuffer size {e}");
                window.OnPosition += (_, e) => Trace($"position {e}");
                window.OnRefresh += _ => Trace("refresh (contents damaged)");
            }
            RefreshWindowState();
            InputState.Instance.MousePresent = true;
            // Unity's player starts with the pointer where it is (the game's hover card shows for
            // what is under it before the mouse first moves); GLFW reports only movements. Asked
            // of GLFW: the window's CursorPos is what BRUTAL read as it created the window, before
            // it was moved, maximized and shown.
            if (!scripted)
            {
                Glfw.PInvoke.GetCursorPos(window, out double x, out double y);
                feed.MouseMoved(ToPixels(new double2(x, y)));
            }
            // Shown, the window answers Windows from here on: the device, the host's patches and
            // the first scene take seconds before the first frame's poll (MainThreadPump).
            PumpEvents();
            OniMoono.Engine.Platform.MainThreadPump.WindowOpened();
        }

        /// The window's contents may need presenting again (main thread, during PollEvents).
        public event Action ContentsDamaged;

        static void Trace(string text) => Gl.PresentTrace.Log($"frame {Time.frameCount}: window {text}");

        // ----- IPlatform -----

        public bool HasDisplay => true;
        // Window and monitor state is cached: Screen/Display properties are read many times per
        // frame and each GLFW query is a round trip to the display server.
        int2 framebufferSize;
        OniMoono.Engine.Platform.DisplayMode? desktopMode;
        float? dpi;

        void RefreshWindowState()
        {
            ReadFramebufferSize();
            desktopMode = null;
            dpi = null;
            // Where the window is after a move, for when it is on no monitor (CurrentMonitor).
            if (window.Monitor.IsNull() && MonitorHolding(Glfw.GetMonitors()) is { } holding) lastMonitor = holding;
            if (AsyncCamera.Requested)
            {
                var mode = DesktopMode;
                int hz = (int)Math.Round((double)mode.RefreshNumerator / Math.Max(1u, mode.RefreshDenominator));
                AsyncCamera.RefreshHz = hz is >= 24 and <= 1000 ? hz : 60;
            }
        }

        void ReadFramebufferSize() => framebufferSize = KeptFramebufferSize(window.FramebufferSize, framebufferSize);

        /// A minimized window's framebuffer is 0x0 (Windows), but Unity's player keeps the size
        /// it had: measured in the original, a minimized 1280x720 window (and a minimized
        /// 2560x1440 fullscreen one) keeps Screen.width/height, Display.renderingWidth/Height and
        /// the cameras' pixel sizes, and frames go on, until it is restored at the same size.
        internal static int2 KeptFramebufferSize(int2 reported, int2 last)
            => reported.X > 0 && reported.Y > 0 || last.X <= 0 || last.Y <= 0 ? reported : last;

        /// What the game renders at (Screen.width/height, Display.renderingWidth/Height): the
        /// window's framebuffer, or in a fullscreen window the size the game asked for.
        public int FramebufferWidth => RenderingSize.X;
        public int FramebufferHeight => RenderingSize.Y;

        /// The window's own framebuffer, which the presenter fills with the rendered frame.
        public int WindowFramebufferWidth => framebufferSize.X;
        public int WindowFramebufferHeight => framebufferSize.Y;

        /// In a fullscreen window, the size SetResolution asked for: Unity renders at that size
        /// and stretches it over the window (measured, below). Null in the other modes, which
        /// render at the window's size, and in a fullscreen window opened at start-up, which
        /// renders at the monitor's (the game applies its saved resolution on its first frames;
        /// how Unity's start-up arguments size a fullscreen window's rendering is unmeasured).
        int2? fullScreenWindowRequest;

        int2 RenderingSize => FullScreenWindowRendering(fullScreenWindowRequest, framebufferSize);

        /// The rendering size of a fullscreen window: the size asked for, per axis no larger than
        /// the window. Measured in the original Linux player on a 1280x720 Xvfb screen
        /// (Screen.SetResolution with FullScreenMode.FullScreenWindow): 960x720, 1024x576 and
        /// 800x600 gave those as Screen.width/height and Display.renderingWidth/Height, with
        /// systemWidth/Height and Screen.currentResolution staying 1280x720; larger sizes were
        /// cut per axis (1600x600 gave 1280x600, 640x900 640x720).
        internal static int2 FullScreenWindowRendering(int2? requested, int2 window)
            => requested is not { } r || r.X <= 0 || r.Y <= 0 || window.X <= 0 || window.Y <= 0
                ? window
                : new int2(Math.Min(r.X, window.X), Math.Min(r.Y, window.Y));

        /// A pointer position in the window's framebuffer pixels (from the top left) as one in the
        /// rendered frame, which is stretched over the whole window. Measured in the original (as
        /// above): at 960x720 the window's pixel 161,1 read as Input.mousePosition (120.75, 718),
        /// 1279,719 as (959.25, 0); at 800x600 100,100 as (62.5, 515.6667).
        internal static Vector2 WindowToRendering(Vector2 windowPixels, int2 window, int2 rendering)
            => window == rendering || window.X <= 0 || window.Y <= 0
                ? windowPixels
                : new Vector2(windowPixels.x * rendering.X / window.X, windowPixels.y * rendering.Y / window.Y);
        public FullScreenMode FullScreenMode => mode;
        /// Scripted runs behave as a focused window with the mouse over it, whatever the desktop
        /// is doing.
        public bool Focused => scripted || (Gl.RemotePresent.On ? remoteFocused : window.IsFocused);

        /// PROTOTYPE (Gl.RemotePresent): the hidden window's focus as the launcher's window posts
        /// it (WM_SETFOCUS, WM_KILLFOCUS); Windows' own answer (the active window) is never ours.
        bool remoteFocused;
        // The launcher's window's latest pointer position (window points).
        double2 remoteCursor;
        // The launcher sends the view and its button as two records. A poll
        // can end between them. The next frame must not replace that view.
        (int Generation, AsyncCamera.Area View)? remoteButtonView;

        /// Screen.dpi (ScreenDpi): the window's logical DPI on Windows, the RandR output's
        /// physical one on X11, else the monitor's physical one.
        public float Dpi => dpi ??= ReadDpi();

        /// The last DPI read, for while there is no monitor.
        float lastDpi;

        float ReadDpi()
        {
            var monitor = CurrentMonitor;
            if (monitor.IsNull()) return lastDpi;
            return lastDpi = ReadDpi(monitor);
        }

        float ReadDpi(GlfwMonitor monitor)
        {
            if (OperatingSystem.IsWindows()) return ScreenDpi.ReadWindows(window, monitor);
            if (remoteDisplay is { Dpi: > 0 } d) return d.Dpi;
            return MonitorDpiOf(monitor);
        }

        /// A monitor's Screen.dpi off Windows.
        internal static float MonitorDpiOf(GlfwMonitor monitor)
        {
            if (Glfw.GetPlatform() == Brutal.GlfwApi.GlfwPlatform.X11)
            {
                try
                {
                    return ScreenDpi.ReadX11(monitor);
                }
                // A guard: GLFW's X11 backend loads libXrandr itself.
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
            }
            // macOS: per pixel and whole, as the original reads it (184 on a 2x display of 92.02
            // per point, 79 on a 1x one of 79.04).
            if (OperatingSystem.IsMacOS()) return MathF.Round(MonitorDpi(monitor) * PixelsPerPoint(monitor));
            return MonitorDpi(monitor);
        }

        /// The pixels a point of `monitor` has (its backing scale) on macOS, whose window and
        /// monitor sizes GLFW gives in points; 1 elsewhere, where they are pixels. Klei's Mac
        /// player takes the sizes the game asks for, and reports the display's, in pixels: on a
        /// 2x display (3840x2160 pixels, 1920x1080 points) a 960x540 window was 480x270 points
        /// and rendered 960x540, Screen.currentResolution and Display.systemWidth/Height read
        /// 3840x2160 and Screen.dpi 184 (macos-metal.md §19).
        internal static float PixelsPerPoint(GlfwMonitor monitor)
        {
            if (!OperatingSystem.IsMacOS() || monitor.IsNull()) return 1f;
            float scale = monitor.ContentScale.X;
            return scale > 1f ? scale : 1f;
        }

        /// A size in pixels as one in points at `scale` pixels a point, rounded (an odd size at 2x
        /// cannot be kept: how Klei's player rounds it is unmeasured).
        internal static int2 PixelsToPoints(int2 pixels, float scale)
            => scale == 1f ? pixels : new int2(Math.Max(1, (int)MathF.Round(pixels.X / scale)), Math.Max(1, (int)MathF.Round(pixels.Y / scale)));

        internal static int2 PointsToPixels(int2 points, float scale)
            => scale == 1f ? points : new int2((int)MathF.Round(points.X * scale), (int)MathF.Round(points.Y * scale));

        internal static OniMoono.Engine.Platform.DisplayMode InPixels(OniMoono.Engine.Platform.DisplayMode mode, float scale)
        {
            if (scale == 1f) return mode;
            var size = PointsToPixels(new int2(mode.Width, mode.Height), scale);
            return mode with { Width = size.X, Height = size.Y };
        }

        /// A hidden 1x1 OpenGL window sharing `share`'s objects, single-buffered (no swap from GLFW,
        /// see the caller), else double-buffered when the driver has no such pixel format.
        static GlfwWindow HiddenGlWindow(string title, GlfwWindow share)
        {
            var info = new GlfwWindow.CreateInfo { Title = title, Size = new int2(1, 1), Monitor = GlfwMonitor.Null, Share = share };
            Glfw.WindowHint(GlfwWindowHint.Doublebuffer, GLFW_FALSE);
            try
            {
                return Glfw.CreateWindow(info);
            }
            catch (InvalidOperationException e) // a window that can't be made throws, never null
            {
                OniMoono.Engine.EngineLog.Engine($"window: no single-buffered OpenGL context for a hidden window; a double-buffered one instead ({e.Message})");
            }
            finally
            {
                Glfw.WindowHint(GlfwWindowHint.Doublebuffer, GLFW_TRUE);
            }
            return Glfw.CreateWindow(info);
        }

        /// The window and taskbar icon (the falling Gassy Moo, embedded). Wayland has no window icons: the
        /// compositor takes them from the desktop entry, and GLFW reports an error if asked.
        /// The launcher's window shows the sandboxed game (Gl.RemotePresent): the same icon.
        internal static void SetIconOf(GlfwWindow window) => SetIcon(window);

        static unsafe void SetIcon(GlfwWindow window)
        {
            if (Glfw.GetPlatform() == Brutal.GlfwApi.GlfwPlatform.Wayland) return;
            using var stream = typeof(GlfwPlatform).Assembly.GetManifestResourceStream("Moo.png");
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            using var image = Brutal.StbApi.Stb.LoadFromMemory(data, 4);
            fixed (byte* pixels = image.AsSpan())
            {
                var icon = new GlfwImage { Width = image.Width, Height = image.Height, Pixels = pixels };
                Glfw.PInvoke.SetWindowIcon(window, 1, &icon);
            }
            if (OperatingSystem.IsWindows()) SetClassIcon(window);
        }

        /// The taskbar asks the window for its icon, and while the main thread is busy loading the
        /// game (no message pump) it gives up and takes the window class's, which GLFW leaves as
        /// Windows' generic one. The class gets the exe's icon (resource 32512, the .NET SDK's
        /// ApplicationIcon), at the sizes the shell wants.
        static void SetClassIcon(GlfwWindow window)
        {
            const int GCLP_HICON = -14, GCLP_HICONSM = -34, SM_CXICON = 11, SM_CYICON = 12, SM_CXSMICON = 49, SM_CYSMICON = 50;
            var module = GetModuleHandleW(IntPtr.Zero);
            var big = LoadImageW(module, 32512, 1, GetSystemMetrics(SM_CXICON), GetSystemMetrics(SM_CYICON), 0);
            var small = LoadImageW(module, 32512, 1, GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), 0);
            if (big == IntPtr.Zero || small == IntPtr.Zero) return; // a host without the icon (tests)
            var hwnd = (IntPtr)window.GetWin32Window();
            SetClassLongPtrW(hwnd, GCLP_HICON, big);
            SetClassLongPtrW(hwnd, GCLP_HICONSM, small);
        }

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern IntPtr GetModuleHandleW(IntPtr name);

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr LoadImageW(IntPtr module, nint name, uint type, int width, int height, uint flags);

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetSystemMetrics(int index);

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SetClassLongPtrW(IntPtr hwnd, int index, IntPtr value);

        /// Test runs (`--input FRAME:minimize` and `restore`, Windows): the window minimized or
        /// restored without activating any window, so the desktop's focus stays where it is
        /// (ShowWindow's SW_SHOWMINNOACTIVE, "the window is not activated", and
        /// SW_SHOWNOACTIVATE, "the window is not activated"; winuser.h: 7 and 4).
        public void ShowMinimizedWithoutFocus(bool minimized)
        {
            if (OperatingSystem.IsWindows()) ShowWindow(Win32Handle, minimized ? 7 : 4);
        }

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int ShowWindow(IntPtr hwnd, int command);

        /// Test runs (`--input FRAME:monitor:N`, the D3D11 plan's monitor-move run): a windowed
        /// window centered on monitor N (1-based, as -monitor), by the window's own position
        /// (GLFW's glfwSetWindowPos, which on Windows moves it with SWP_NOACTIVATE: no window is
        /// activated, the pointer and keyboard are not touched). Says where it went.
        public string MoveToMonitor(int n)
        {
            var monitors = Glfw.GetMonitors();
            if (mode != FullScreenMode.Windowed) return $"not windowed ({mode}); not moved";
            if (n < 1 || n > monitors.Length) return $"no monitor {n} of {monitors.Length}; not moved";
            window.CenterToMonitor(monitors[n - 1]);
            return $"monitor {n} of {monitors.Length} at {monitors[n - 1].Position.X},{monitors[n - 1].Position.Y}; window at {window.Position.X},{window.Position.Y}";
        }

        /// Test runs (`--input FRAME:focus`, Windows, the user's word for the D3D11 plan's M4
        /// desktop runs): the window asks to be the foreground window (SetForegroundWindow, which
        /// Windows may refuse to a process not in the foreground), and says what it got. No key is
        /// sent and the pointer is not moved.
        public string TakeForeground()
        {
            if (!OperatingSystem.IsWindows()) return "not Windows";
            int ok = SetForegroundWindow(Win32Handle);
            string result = $"SetForegroundWindow {ok}, foreground now {(GetForegroundWindow() == Win32Handle ? "this window" : "another window")}";
            // The popup a focusother made has served: destroyed (on this thread, which made it).
            if (otherWindow != IntPtr.Zero)
            {
                DestroyWindow(otherWindow);
                otherWindow = IntPtr.Zero;
            }
            return result;
        }

        /// Test runs (`--input FRAME:focusother`): a small window of this process's own on the
        /// same monitor takes the foreground, as an alt-tab to another window would (made once,
        /// a popup tool window; destroyed with the process).
        public string GiveForegroundToOwnWindow()
        {
            if (!OperatingSystem.IsWindows()) return "not Windows";
            if (otherWindow == IntPtr.Zero)
            {
                // Over the player's window when its rect is known, else at the monitor's corner.
                int2 at = GetWindowRect(Win32Handle, out var r) != 0 ? new int2(r.Left + 40, r.Top + 40) : CurrentMonitor is var m && !m.IsNull() ? m.Position : new int2(0, 0);
                // WS_POPUP | WS_VISIBLE, WS_EX_TOOLWINDOW (winuser.h).
                otherWindow = CreateWindowExW(0x80, "STATIC", "Moono focus test", unchecked((int)0x90000000), at.X, at.Y, 160, 90, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            }
            if (otherWindow == IntPtr.Zero) return "CreateWindowEx failed";
            int ok = SetForegroundWindow(otherWindow);
            IntPtr fg = GetForegroundWindow();
            return $"SetForegroundWindow (another window of this process) {ok}, foreground now {(fg == otherWindow ? "that window" : fg == Win32Handle ? "this window" : "another process's window")}";
        }

        IntPtr otherWindow;

        /// Test runs (`--input FRAME:allowforeground`): any process may take the foreground from
        /// this one (AllowSetForegroundWindow with ASFW_ANY: "If this parameter is ASFW_ANY, all
        /// processes will be enabled to set the foreground window"; "The calling process must
        /// already be able to set the foreground window"), so another process's window can, for
        /// a refused exclusive full screen.
        public string AllowAnyForeground()
        {
            if (!OperatingSystem.IsWindows()) return "not Windows";
            return $"AllowSetForegroundWindow(ASFW_ANY) {AllowSetForegroundWindow(unchecked((uint)-1))}";
        }

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int AllowSetForegroundWindow(uint processId);

        /// Answers the messages other threads sent this (the window's) thread, leaving posted
        /// ones queued for GLFW: PeekMessage dispatches "pending, nonqueued messages, that is,
        /// messages sent to windows owned by the calling thread using the SendMessage ..."
        /// during the call; PM_QS_SENDMESSAGE: "Process all sent messages"; PM_NOREMOVE:
        /// "Messages are not removed from the queue" (PeekMessageW). For a wait on the device
        /// thread whose DXGI calls may send the window messages (GlWorker.WaitPump). GLFW's
        /// window procedure, and so its callbacks, run inside this call when a message was sent.
        public void PumpSentMessages()
        {
            if (OperatingSystem.IsWindows()) PeekMessageW(out _, IntPtr.Zero, 0, 0, 0x400000);
        }

        [OniMoono.Desktop.D3d11.NotNative("MSG for PeekMessageW, a window call outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct WinMsg
        {
            public IntPtr Hwnd;
            public uint Message;
            public UIntPtr WParam;
            public IntPtr LParam;
            public uint Time;
            public int X, Y, Private;
        }

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int PeekMessageW(out WinMsg msg, IntPtr hwnd, uint min, uint max, uint remove);

        [OniMoono.Desktop.D3d11.NotNative("RECT for GetWindowRect, a window call outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct WinRect
        {
            public int Left, Top, Right, Bottom;
        }

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int SetForegroundWindow(IntPtr hwnd);

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int DestroyWindow(IntPtr hwnd);

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowRect(IntPtr hwnd, out WinRect rect);

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu,
            IntPtr instance, IntPtr param);

        /// GLFW's monitors as the window opens. While it lists none (Windows takes every display
        /// away as a graphics driver installs or restarts; GLFW reads them again on
        /// WM_DISPLAYCHANGE, in its event processing), up to MonitorWait for one to come back.
        static ReadOnlySpan<GlfwMonitor> StartMonitors()
        {
            var monitors = Glfw.GetMonitors();
            if (monitors.Length > 0) return monitors;
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (monitors.Length == 0 && waited.Elapsed < MonitorWait)
            {
                System.Threading.Thread.Sleep(100);
                Glfw.PollEvents();
                monitors = Glfw.GetMonitors();
            }
            OniMoono.Engine.EngineLog.Engine(monitors.Length > 0
                ? $"window: no monitor connected; one came back after {waited.ElapsedMilliseconds} ms"
                : $"window: no monitor connected after {MonitorWait.TotalSeconds:0} s; the window opens without one");
            return monitors;
        }

        /// The test hooks' ONI_TEST_NO_MONITOR=1 (tests/e2e/no-monitor-at-start.yaml): the window
        /// opens as though GLFW listed no monitor, without the wait.
        internal static bool TestNoMonitor;

        static readonly TimeSpan MonitorWait = TimeSpan.FromSeconds(2);

        /// The desktop size a window opens against: the monitor's mode read, else (no monitor, or
        /// its mode unreadable: GLFW gives 0x0) the size asked for, else 1920x1080.
        internal static int2 StartDesktopSize(int2 read, int width, int height)
            => read.X > 0 && read.Y > 0 ? read : new(width > 0 ? width : 1920, height > 0 ? height : 1080);

        /// The mode a window opens in: exclusive fullscreen takes a monitor, so without one the
        /// window opens as a fullscreen window.
        internal static FullScreenMode StartMode(FullScreenMode asked, bool noMonitor)
            => noMonitor && asked == FullScreenMode.ExclusiveFullScreen ? FullScreenMode.FullScreenWindow : asked;

        static float MonitorDpi(GlfwMonitor m) => ScreenDpi.Physical(m.Size.X, m.PhysicalSize.X);

        /// The window's monitor, or Null while there is none: GLFW lists no monitor while Windows
        /// takes every display away, as when a graphics driver installs or restarts. GLFW's
        /// monitor functions read the monitor they are given without checking it, so a Null one
        /// must never reach them (glfwGetVideoMode's read of 0x108 in ntdll).
        GlfwMonitor CurrentMonitor
        {
            get
            {
                var m = window.Monitor;
                if (!m.IsNull()) return m;
                // A window (a fullscreen window too, which is a monitor-sized window): the
                // monitor holding its center, so a mode change keeps it on that monitor rather
                // than moving it to the primary one.
                var monitors = Glfw.GetMonitors();
                if (MonitorHolding(monitors) is { } holding) return lastMonitor = holding;
                // On none (minimized on Windows, the window is at -32000,-32000): the last one it
                // was seen on, while that is still connected.
                foreach (var monitor in monitors)
                    if (monitor.NativeHandle == lastMonitor.NativeHandle) return monitor;
                return Glfw.PrimaryMonitor;
            }
        }

        /// The monitor CurrentMonitor last found the window's center on.
        GlfwMonitor lastMonitor;

        GlfwMonitor? MonitorHolding(ReadOnlySpan<GlfwMonitor> monitors)
        {
            var position = window.Position;
            var size = window.Size;
            int cx = position.X + size.X / 2, cy = position.Y + size.Y / 2;
            foreach (var monitor in monitors)
            {
                var p = monitor.Position;
                var mode = MonitorMode(monitor);
                if (cx >= p.X && cy >= p.Y && cx < p.X + mode.Width && cy < p.Y + mode.Height) return monitor;
            }
            return null;
        }

        static OniMoono.Engine.Platform.DisplayMode ModeOf(GlfwVidMode m) => new(m.Width, m.Height, (uint)m.RefreshRate, 1);

        public OniMoono.Engine.Platform.DisplayMode DesktopMode => desktopMode ??= ReadDesktopMode();

        /// The last desktop mode read, for while there is no monitor or its mode can't be read
        /// (GLFW then gives 0x0, after "Win32: Failed to query display settings").
        OniMoono.Engine.Platform.DisplayMode? lastDesktopMode;

        OniMoono.Engine.Platform.DisplayMode ReadDesktopMode()
        {
            var monitor = CurrentMonitor;
            var read = monitor.IsNull() ? default : MonitorMode(monitor);
            return DesktopModeOf(read.Width > 0 && read.Height > 0 ? InPixels(ModeOf(read), PixelsPerPoint(monitor)) : null, ref lastDesktopMode, RenderingSize);
        }

        /// The desktop mode: the one read, else the last one read, else the window's size at 60 Hz.
        internal static OniMoono.Engine.Platform.DisplayMode DesktopModeOf(OniMoono.Engine.Platform.DisplayMode? read, ref OniMoono.Engine.Platform.DisplayMode? last, int2 window)
            => read is { } mode ? (last = mode).Value : last ?? new(Math.Max(1, window.X), Math.Max(1, window.Y), 60, 1);

        public OniMoono.Engine.Platform.DisplayMode CurrentResolution
            => CurrentResolutionOf(DesktopMode, RenderingSize, mode, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());

        /// Screen.currentResolution: the desktop's mode, but a fullscreen window's rendering size on
        /// Windows and macOS. Measured in the original: on Windows (a 2560x1440 monitor,
        /// SetResolution(1280, 720, FullScreenWindow)) it read 1280x720 while systemWidth/Height
        /// stayed 2560x1440; on macOS (a 2x display of 3840x2160 pixels, fullscreen at 1920x1080)
        /// 1920x1080 with systemWidth/Height 3840x2160; on Linux (a 1280x720 Xvfb screen at
        /// 960x720) it stayed 1280x720.
        internal static OniMoono.Engine.Platform.DisplayMode CurrentResolutionOf(OniMoono.Engine.Platform.DisplayMode desktop, int2 rendering, FullScreenMode mode, bool reportsRendering)
            => reportsRendering && mode == FullScreenMode.FullScreenWindow && rendering.X > 0 && rendering.Y > 0
                ? desktop with { Width = rendering.X, Height = rendering.Y }
                : desktop;

        public OniMoono.Engine.Platform.DisplayMode[] DisplayModes
        {
            get
            {
                var listed = new List<OniMoono.Engine.Platform.DisplayMode>();
                var monitor = CurrentMonitor;
                if (OperatingSystem.IsMacOS() && !monitor.IsNull() && remoteDisplay == null
                    && MacDisplayModes.Read(Brutal.GlfwApi.Cocoa.CocoaExtensions.GetCocoaMonitor(monitor), DesktopMode) is { Length: > 0 } mac)
                    return mac;
                if (remoteDisplay != null)
                    foreach (var (w, h, r) in remoteDisplay.Modes) listed.Add(new(w, h, (uint)r, 1));
                else if (!monitor.IsNull())
                    foreach (var m in monitor.VideoModes) listed.Add(ModeOf(m));
                return DisplayModesOf(listed, DesktopMode);
            }
        }

        /// Screen.resolutions from the modes a monitor lists: those, without repeats, by width,
        /// height and refresh rate. A display that reports only its current mode (virtual displays
        /// such as Xvfb or WSLg): Unity's Linux player then offers its table of standard
        /// resolutions that fit the desktop.
        internal static OniMoono.Engine.Platform.DisplayMode[] DisplayModesOf(IEnumerable<OniMoono.Engine.Platform.DisplayMode> listed, OniMoono.Engine.Platform.DisplayMode desktop)
        {
            var list = new List<OniMoono.Engine.Platform.DisplayMode>();
            foreach (var mode in listed)
                if (!list.Contains(mode)) list.Add(mode);
            if (list.Count > 1)
                return list.OrderBy(m => m.Width).ThenBy(m => m.Height).ThenBy(m => (double)m.RefreshNumerator / Math.Max(1u, m.RefreshDenominator)).ToArray();
            var standard = StandardModes(desktop);
            return standard.Length > 0 ? standard : list.ToArray();
        }

        /// Unity's standard resolutions that fit the desktop, at 60 Hz, in its order (measured:
        /// Screen.resolutions in the original player on a 1280x1024 Xvfb screen, PerfProbe
        /// measure.txt).
        internal static OniMoono.Engine.Platform.DisplayMode[] StandardModes(OniMoono.Engine.Platform.DisplayMode desktop)
        {
            var standard = new List<OniMoono.Engine.Platform.DisplayMode>();
            foreach (var (w, h) in StandardResolutions)
                if (w <= desktop.Width && h <= desktop.Height) standard.Add(new(w, h, 60, 1));
            return standard.ToArray();
        }

        static readonly (int Width, int Height)[] StandardResolutions =
        [
            (640, 480), (720, 480), (768, 480), (800, 480), (854, 480), (960, 540), (1024, 576), (800, 600),
            (1024, 600), (960, 640), (1024, 640), (1136, 640),
            (960, 720), (1152, 720), (1280, 720), (1024, 768), (1152, 768), (1280, 768), (1366, 768), (1280, 800),
            (1152, 864), (1280, 864), (1440, 900), (1600, 900), (1280, 960), (1440, 960), (1280, 1024), (1600, 1024),
            (1400, 1050), (1680, 1050), (1920, 1080), (2560, 1080), (2048, 1152), (1600, 1200), (1920, 1200),
            (1792, 1344), (1856, 1392), (1920, 1440), (2160, 1440), (2304, 1440), (2560, 1440), (3440, 1440),
            (2048, 1536), (2560, 1600), (2880, 1800), (3200, 1800), (2560, 1920), (2560, 2048), (3200, 2048), (3840, 2160),
        ];

        /// Unity supports exclusive fullscreen only in its Windows player; elsewhere a request for
        /// it gives a fullscreen window (as the Linux player reports: FullScreenWindow). Maximized
        /// windows are Windows' and macOS's only, and "on other platforms, this mode falls back
        /// to FullScreenWindow" (Unity's FullScreenMode.MaximizedWindow reference, 6000.3).
        static FullScreenMode Supported(FullScreenMode mode) => mode switch
        {
            // In the sandbox the launcher's window shows the game (Gl.RemotePresent): exclusive
            // full screen is a borderless monitor-sized window there, as no display mode is
            // changed from the sandbox (docs/SANDBOX.md).
            FullScreenMode.ExclusiveFullScreen when Gl.RemotePresent.On => FullScreenMode.FullScreenWindow,
            // Klei's Mac player reports ExclusiveFullScreen as asked; it is a full-screen Space
            // as FullScreenWindow is (MacFullScreen).
            FullScreenMode.ExclusiveFullScreen when !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS() => FullScreenMode.FullScreenWindow,
            FullScreenMode.MaximizedWindow when !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS() => FullScreenMode.FullScreenWindow,
            _ => mode,
        };

        /// Off Windows a fullscreen window is the monitor's in GLFW (glfwSetWindowMonitor at the
        /// monitor's current video mode, so the mode does not change): GLFW then asks the window
        /// manager for fullscreen, `_NET_WM_STATE_FULLSCREEN` on X11 and xdg_toplevel's fullscreen
        /// on Wayland, as SDL does for Unity's Linux player (its UnityPlayer.so is SDL 2 on X11,
        /// Wayland only with -force-wayland). An undecorated window of the monitor's size alone
        /// was kept out of the panels by KDE Plasma (XWayland: 1920x1004 on a 1920x1080 monitor,
        /// issue #108). Windows keeps its monitor-sized popup, which covers the taskbar.
        static bool WindowManagerFullscreen => !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS();

        /// macOS: a fullscreen window is a full-screen Space, as in Klei's Mac player (MacFullScreen).
        static bool MacSpaces => OperatingSystem.IsMacOS() && !Gl.RemotePresent.On;

        /// macOS: the window's NSWindow; whether it is in (or entering) a full-screen Space as last
        /// asked or seen; and the windowed size and mode to apply once it has left one (AppKit
        /// gives the window its pre-full-screen frame as it leaves, after the animation).
        nint macWindow, macWindowsMenu;
        bool macInSpace;
        (int Width, int Height, FullScreenMode Mode)? macLeaving;
        /// macOS: the Space change asked of AppKit and when (Stopwatch ticks), until the window
        /// has made it: the style mask changes as the animation starts, frames after the call.
        (bool InSpace, long At)? macAsked;

        void AskMacSpace(bool inSpace, bool hide = false)
        {
            macAsked = (inSpace, System.Diagnostics.Stopwatch.GetTimestamp());
            MacFullScreen.Set(macWindow, inSpace, hide);
        }

        /// macOS: where the window's content was put as it opened, and whether a saved position
        /// put it there.
        int2 macPlacedAt;
        bool macPositionSaved;

        /// macOS: where a window opens, as Klei's Mac player puts it (macos-metal.md §19.9): the
        /// frame at its saved top left, moved up as far as it must to end above the work area's
        /// bottom (the Dock's top: a 1280x748-point frame saved at y 300 opened at 242 above a
        /// Dock at 990), else centered across the monitor with its top 20 points below the work
        /// area's (the menu bar's) top: 960x540, 1280x720 and 1600x900 windows at y 50 on a
        /// 1920x1080 display with a 30-point menu bar. The content's position (GLFW's).
        int2 MacWindowPlace(GlfwMonitor monitor, (int X, int Y)? saved)
        {
            window.GetWindowFrameSize(out int left, out int top, out int right, out int bottom);
            monitor.GetMonitorWorkArea(out var workPosition, out var workSize);
            macPositionSaved = saved != null;
            if (saved is var (x, y))
                return MacSavedPlace(new int2(x, y), window.Size.Y + top + bottom, workPosition.Y, workSize.Y) + new int2(left, top);
            var desktop = monitor.VideoMode;
            return MacFirstPlace(monitor.Position, desktop.Width, workPosition.Y, window.Size.X + left + right) + new int2(left, top);
        }

        /// A saved frame top left, moved up to end above the work area's bottom (not above its top).
        internal static int2 MacSavedPlace(int2 saved, int frameHeight, int workAreaTop, int workAreaHeight)
            => new(saved.X, Math.Max(workAreaTop, Math.Min(saved.Y, workAreaTop + workAreaHeight - frameHeight)));

        /// The frame's top left for a window opened with no saved position: centered across the
        /// monitor, 20 points below the work area's top.
        internal static int2 MacFirstPlace(int2 monitorPosition, int monitorWidth, int workAreaTop, int frameWidth)
            => new(monitorPosition.X + (monitorWidth - frameWidth) / 2, workAreaTop + 20);

        /// macOS: the frame's top left while it is a window, once the user has moved it or a
        /// saved position placed it (the original writes it from its first move on).
        public (int X, int Y)? MovedWindowPosition
        {
            get
            {
                if (!MacSpaces || macInSpace || mode != FullScreenMode.Windowed) return null;
                var at = window.Position;
                if (at == macPlacedAt && !macPositionSaved) return null;
                window.GetWindowFrameSize(out int left, out int top, out _, out _);
                return (at.X - left, at.Y - top);
            }
        }

        /// The modes that are a full-screen Space on macOS: all but Windowed.
        static bool IsMacSpaceMode(FullScreenMode mode) => mode != FullScreenMode.Windowed;

        /// macOS, each poll: Window > Fullscreen (Cmd+F) as the game's fullscreen toggle; a
        /// full-screen Space entered or left from outside the game (the green button) as a mode
        /// change, as the original reports it; a size asked for while leaving one applied once
        /// it has left.
        void FollowMacSpace()
        {
            if (macWindow == 0) return;
            MacFullScreen.RemoveItems(macWindowsMenu);
            if (MacFullScreen.TakeToggle())
            {
                // Window > Fullscreen (Cmd+F): the game's fullscreen toggle, as Screen.fullScreen
                // set: a fullscreen window at the size rendered, or the window it was before.
                OniMoono.Engine.EngineLog.Engine($"window: Window > Fullscreen from {mode}");
                if (mode == FullScreenMode.Windowed) SetResolution(RenderingSize.X, RenderingSize.Y, FullScreenMode.FullScreenWindow, 0, 0);
                else
                {
                    var pixels = PointsToPixels(windowedSize, PixelsPerPoint(CurrentMonitor));
                    SetResolution(pixels.X, pixels.Y, FullScreenMode.Windowed, 0, 0);
                }
                return;
            }
            bool inSpace = MacFullScreen.IsFullScreen(macWindow);
            if (macAsked is var (asked, at))
            {
                // Not there yet: AppKit may still be starting the animation (it refuses none
                // known, but a change it never makes is taken as the user's after 5 s).
                if (inSpace != asked && System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalSeconds < 5) return;
                macAsked = null;
                if (inSpace == asked)
                {
                    macInSpace = inSpace;
                    if (!inSpace && macLeaving is var (lw, lh, lm))
                    {
                        macLeaving = null;
                        mode = FullScreenMode.Windowed;
                        SetResolution(lw, lh, lm, 0, 0);
                    }
                    RefreshWindowState();
                    return;
                }
                macLeaving = null;
            }
            if (inSpace == macInSpace) return;
            macInSpace = inSpace;
            if (inSpace)
            {
                // The green button: the original then reports MaximizedWindow.
                if (!IsMacSpaceMode(mode))
                {
                    mode = FullScreenMode.MaximizedWindow;
                    fullScreenWindowRequest = null;
                    OniMoono.Engine.EngineLog.Engine("window: entered a full-screen Space from the system (MaximizedWindow)");
                }
            }
            else if (IsMacSpaceMode(mode))
            {
                // Its green button again, or the Space closed: Windowed.
                mode = FullScreenMode.Windowed;
                fullScreenWindowRequest = null;
                MacFullScreen.SystemOptions();
                OniMoono.Engine.EngineLog.Engine("window: left the full-screen Space from the system (Windowed)");
            }
            RefreshWindowState();
        }

        void TakeMonitor(GlfwMonitor monitor)
        {
            var desktop = MonitorMode(monitor);
            // In the sandbox the launcher's window takes its monitor (Gl.RemotePresent): GLFW's
            // null monitor would fit this window to its own 1920x1080, so it is only sized.
            if (remoteDisplay != null) window.SetWindowed(monitor.Position, new int2(desktop.Width, desktop.Height));
            else window.SetFullscreen(monitor, new int2(desktop.Width, desktop.Height), desktop.RefreshRate);
        }

        /// The hidden window's client area from before it was maximized (Gl.RemotePresent, Windows).
        (int2 Position, int2 Size)? hiddenPlace;

        void MaximizeWindow()
        {
            if (OperatingSystem.IsWindows() && Gl.RemotePresent.On && !window.IsMaximised) hiddenPlace = (window.Position, window.Size);
            window.Maximize();
        }

        /// Out of maximized. GLFW restores with ShowWindow(SW_RESTORE), which "activates and
        /// displays the window": the game's hidden window then stood on the desktop beside the
        /// launcher's, never drawn to. A hidden window is restored by hand, as GLFW maximizes one
        /// (maximizeWindowManually): its style, then its place, told about the new frame.
        void RestoreWindow()
        {
            if (!OperatingSystem.IsWindows() || !Gl.RemotePresent.On || window.Visible)
            {
                window.Restore();
                return;
            }
            const int GWL_STYLE = -16;
            const nint WS_MAXIMIZE = 0x01000000;
            const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
            SetWindowLongPtrW(Win32Handle, GWL_STYLE, GetWindowLongPtrW(Win32Handle, GWL_STYLE) & ~WS_MAXIMIZE);
            SetWindowPos(Win32Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            if (hiddenPlace is var (position, size)) window.SetWindowed(position, size);
            hiddenPlace = null;
        }

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern nint GetWindowLongPtrW(IntPtr hwnd, int index);

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern nint SetWindowLongPtrW(IntPtr hwnd, int index, nint value);

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

        /// The monitor's current video mode: in the sandbox, the launcher's (remoteDisplay).
        GlfwVidMode MonitorMode(GlfwMonitor monitor)
            => remoteDisplay is { } d ? new GlfwVidMode { Width = d.Width, Height = d.Height, RefreshRate = d.Refresh } : monitor.VideoMode;

        /// Windows keeps a window within the monitor's size with its frame: a windowed request as
        /// tall as the monitor (the game's windowed mode at the native resolution) came out shorter
        /// than asked, its title bar above the screen and the desktop showing below it (measured:
        /// 3840x2160 at 150% scaling gave a 3840x2130 client area, the window at y -45). Such a
        /// window is maximized instead, which fills the work area with its title bar shown. The
        /// side borders don't count: Windows 10 and 11 draw them invisible, so a window as wide as
        /// the monitor shows whole.
        bool TooLargeForWorkArea(GlfwMonitor monitor, int2 size)
        {
            if (!OperatingSystem.IsWindows()) return false;
            window.GetWindowFrameSize(out _, out int top, out _, out int bottom);
            monitor.GetMonitorWorkArea(out _, out var workArea);
            return !FitsWorkArea(size, top + bottom, workArea);
        }

        internal static bool FitsWorkArea(int2 size, int frameHeight, int2 workArea)
            => size.X <= workArea.X && size.Y + frameHeight <= workArea.Y;

        /// Where a window's client area goes for its frame (as GLFW reports it, Windows' invisible
        /// resize borders included) to be centered on the monitor.
        internal static int2 CentredPosition(int2 monitorPosition, int2 monitorSize, int2 size, int left, int top, int right, int bottom)
            => new(monitorPosition.X + (monitorSize.X - (size.X + left + right)) / 2 + left,
                monitorPosition.Y + (monitorSize.Y - (size.Y + top + bottom)) / 2 + top);

        public void SetResolution(int width, int height, FullScreenMode newMode, uint refreshNumerator, uint refreshDenominator)
        {
            newMode = Supported(newMode);
            if (Gl.PresentTrace.Enabled) Trace($"SetResolution {width}x{height} {newMode} (was {mode}, framebuffer {framebufferSize.X}x{framebufferSize.Y}, rendering {FramebufferWidth}x{FramebufferHeight})");
            // Out of DXGI's exclusive full screen first: the window is a monitor-sized borderless
            // one again, left as a fullscreen window's is.
            if (mode == FullScreenMode.ExclusiveFullScreen && DeviceExclusive is { } leaving && !glfwExclusive)
            {
                // Also when DXGI left it already (D3d11Device.LeaveByDxgi): Leave then only stops
                // the waiting pump.
                leaving.Leave();
                mode = FullScreenMode.FullScreenWindow;
                desktopBeforeExclusive = null;
            }
            var monitor = CurrentMonitor;
            if (monitor.IsNull())
            {
                OniMoono.Engine.EngineLog.Engine($"window: no monitor connected; {width}x{height} {newMode} not applied");
                return;
            }
            // The monitor's desktop mode: in exclusive fullscreen, the one from before it.
            var desktop = mode == FullScreenMode.ExclusiveFullScreen && desktopBeforeExclusive is { } before ? before : MonitorMode(monitor);
            if (mode is FullScreenMode.Windowed or FullScreenMode.MaximizedWindow && !macInSpace)
            {
                windowedPosition = window.Position;
                windowedSize = window.Size;
                windowedPositionKnown = true;
            }
            int2? request = null;
            switch (newMode)
            {
                case FullScreenMode.FullScreenWindow or FullScreenMode.ExclusiveFullScreen or FullScreenMode.MaximizedWindow when MacSpaces:
                {
                    // Every fullscreen mode is a full-screen Space; FullScreenWindow and
                    // ExclusiveFullScreen render at the size asked for, as a fullscreen window
                    // does elsewhere, and hide the menu bar and Dock for good.
                    if (newMode != FullScreenMode.MaximizedWindow) request = new int2(width, height);
                    if (window.IsMaximised && !macInSpace) RestoreWindow();
                    macLeaving = null;
                    AskMacSpace(true, newMode != FullScreenMode.MaximizedWindow);
                    break;
                }
                case FullScreenMode.ExclusiveFullScreen when OperatingSystem.IsWindows() && DeviceExclusive != null:
                {
                    // The device's DXGI exclusive full screen (the original's: j0009185): a
                    // monitor-sized borderless window first, as for a fullscreen window, which
                    // DXGI then takes full screen at the mode asked for (below).
                    if (window.IsMaximised) RestoreWindow();
                    window.SetAttribute(GlfwWindowAttribute.Decorated, GLFW_FALSE);
                    window.SetWindowed(monitor.Position, new int2(desktop.Width, desktop.Height));
                    deviceExclusiveAsked = (width, height, refreshNumerator, refreshDenominator);
                    desktopBeforeExclusive = null;
                    break;
                }
                case FullScreenMode.ExclusiveFullScreen:
                {
                    if (window.IsMaximised) RestoreWindow();
                    int refresh = refreshDenominator == 0 || refreshNumerator == 0 ? desktop.RefreshRate : (int)Math.Round((double)refreshNumerator / refreshDenominator);
                    desktopBeforeExclusive = desktop;
                    window.SetFullscreen(monitor, new int2(width, height), refresh);
                    break;
                }
                case FullScreenMode.FullScreenWindow:
                {
                    // The window takes the monitor; the game renders at the size asked for.
                    request = new int2(width, height);
                    // A maximized window keeps its maximized placement under the new size.
                    if (window.IsMaximised) RestoreWindow();
                    window.SetAttribute(GlfwWindowAttribute.Decorated, GLFW_FALSE);
                    if (WindowManagerFullscreen) TakeMonitor(monitor);
                    else window.SetWindowed(monitor.Position, new int2(desktop.Width, desktop.Height));
                    break;
                }
                default:
                {
                    // Out of a full-screen Space: AppKit animates the window back to its frame
                    // from before, then FollowMacSpace applies the size asked for.
                    if (MacSpaces && MacFullScreen.IsFullScreen(macWindow))
                    {
                        macLeaving = (width, height, newMode);
                        AskMacSpace(false);
                        break;
                    }
                    var size = PixelsToPoints(new int2(width, height), PixelsPerPoint(monitor));
                    // Out of a fullscreen window, the window takes its windowed client rect while
                    // still undecorated, and only then its frame. GLFW keeps the client rect when
                    // the frame changes, so decorated first, the frame grew around the
                    // monitor-sized client onto the next monitor, for 8-35 ms at each switch
                    // (measured: 2552,-31 to 5128,1448 for a monitor at 2560,0); the original's
                    // frame stays on its monitor. With no windowed position yet (it started
                    // fullscreen), the client is centered without a frame here and again with it
                    // below; at the monitor's corner its frame was off the monitor too (measured
                    // out of exclusive fullscreen: 2552,-31 for about 100 ms).
                    var target = windowedPositionKnown ? windowedPosition : CentredPosition(monitor.Position, new int2(desktop.Width, desktop.Height), size, 0, 0, 0, 0);
                    if (mode == FullScreenMode.FullScreenWindow && newMode != FullScreenMode.MaximizedWindow && !TooLargeForWorkArea(monitor, size))
                        window.SetWindowed(target, size);
                    window.SetAttribute(GlfwWindowAttribute.Decorated, GLFW_TRUE);
                    // Out of exclusive fullscreen first: GLFW gives a window its frame only once it
                    // is no monitor's (glfwSetWindowAttrib stores DECORATED until then, and
                    // win32's frame size is a popup's, none), and the work area is the exclusive
                    // mode's until the desktop mode is back.
                    if (mode == FullScreenMode.ExclusiveFullScreen) window.SetWindowed(target, size);
                    bool maximize = newMode == FullScreenMode.MaximizedWindow || TooLargeForWorkArea(monitor, size);
                    bool restored = window.IsMaximised && !maximize;
                    if (restored) RestoreWindow();
                    bool fromFullscreen = mode is FullScreenMode.ExclusiveFullScreen or FullScreenMode.FullScreenWindow;
                    if (fromFullscreen && windowedPositionKnown)
                        window.SetWindowed(windowedPosition, size);
                    else if (fromFullscreen || restored)
                    {
                        // A maximized window made smaller is centered on the monitor it was
                        // maximized on, as Unity does (measured: the original maximized on a
                        // 2560x1440 second monitor at 2560,0, then 1024x768 windowed, gave a
                        // 1024x768 client at 3328,347: its frame centered on the whole monitor).
                        // So is a window that started fullscreen and never had a windowed
                        // position: placed at the monitor's corner, its title bar was off it.
                        window.GetWindowFrameSize(out int left, out int top, out int right, out int bottom);
                        window.SetWindowed(CentredPosition(monitor.Position, new int2(desktop.Width, desktop.Height), size, left, top, right, bottom), size);
                    }
                    // A window about to be maximized keeps its size: what it has when maximized
                    // is the size it restores to.
                    else if (!window.IsMaximised && !maximize) window.Size = size;
                    if (maximize) MaximizeWindow();
                    break;
                }
            }
            if (newMode != FullScreenMode.ExclusiveFullScreen) desktopBeforeExclusive = null;
            fullScreenWindowRequest = request;
            mode = newMode;
            if (deviceExclusiveAsked is var (w, h, rn, rd))
            {
                deviceExclusiveAsked = null;
                // The refresh rate as the game asked for it (0/0 when it asked none).
                int hr = DeviceExclusive.Enter(w, h, rn, rd);
                if (hr != 0)
                {
                    // As the original on DXGI_ERROR_NOT_CURRENTLY_AVAILABLE (j0009128, j0009178): a
                    // fullscreen window, the window and the rendering at the monitor's size (the
                    // original read "FullScreenWindow 2560x1440" after a refused 1920x1080,
                    // j0009128; SetFullscreenState: "your application can continue to run in
                    // windowed mode and try to switch to full-screen mode later"). The window is
                    // put back at the monitor's size: ResizeTarget, before the refusal, "resizes
                    // the target window when the swap chain is in windowed mode".
                    mode = FullScreenMode.FullScreenWindow;
                    fullScreenWindowRequest = null;
                    var desktopNow = monitor.VideoMode;
                    window.SetWindowed(monitor.Position, new int2(desktopNow.Width, desktopNow.Height));
                    OniMoono.Engine.EngineLog.Engine($"window: exclusive full screen {w}x{h} refused (0x{hr:X8}); a fullscreen window instead");
                }
            }
            window.Refresh();
            RefreshWindowState();
            SendRemoteGeometry();
        }

        /// The device that makes exclusive full screen DXGI's (the Direct3D 11 device), or null.
        public IExclusiveFullScreen DeviceExclusive { get; private set; }

        /// The window is exclusive full screen GLFW's way (glfwSetWindowMonitor with a mode):
        /// made so at start-up, before a device that makes it DXGI's existed.
        bool glfwExclusive => mode == FullScreenMode.ExclusiveFullScreen && !window.Monitor.IsNull();

        /// The device that makes exclusive full screen DXGI's (main thread, once it exists). A
        /// window that started exclusive GLFW's way (the window comes before the device) is
        /// made exclusive again DXGI's way: out of GLFW's mode, then as SetResolution does.
        public void AdoptDeviceExclusive(IExclusiveFullScreen device)
        {
            DeviceExclusive = device;
            if (device == null || !glfwExclusive) return;
            var size = window.Size;
            OniMoono.Engine.EngineLog.Engine($"window: started exclusive full screen {size.X}x{size.Y} through GLFW; made DXGI's");
            SetResolution(size.X, size.Y, FullScreenMode.ExclusiveFullScreen, 0, 0);
        }
        (int, int, uint, uint)? deviceExclusiveAsked;
        bool exclusiveFocusLost;

        /// Inside PumpEvents: what the callbacks report waits for the next PollEvents.
        bool pumping;
        readonly List<Action> pumped = new();

        // Inside a GLFW callback, or the frame's own poll: GLFW must not be polled from a
        // callback, and what a callback runs may log, which pumps (MainThreadPump).
        int inGlfw;

        void Report(Action report)
        {
            if (pumping) pumped.Add(report);
            else
            {
                inGlfw++;
                try { report(); }
                finally { inGlfw--; }
            }
        }

        /// GLFW's key callback (the window's, or the launcher's window's: RemotePresent).
        void KeyEvent(GlfwKey key, KeyCode code, GlfwKeyAction action, GlfwModifier mods)
        {
            var step = OperatingSystem.IsWindows() ? altGr.Step(key, action, mods, ControlKeyDown()) : AltGrStep.None;
            if (step == AltGrStep.ControlRepeats) action = GlfwKeyAction.Repeat;
            // AltGr's Left Ctrl goes down before its Right Alt and up before it, as
            // Windows sends them.
            if (step == AltGrStep.PressControlFirst) ReportAltGrControl(GlfwKeyAction.Press, mods, Modifiers(rightAlt: false));
            if (step == AltGrStep.ReleaseControlFirst) ReportAltGrControl(GlfwKeyAction.Release, mods, Modifiers(rightAlt: true));
            var held = Modifiers();
            // macOS: a key the input method took (MacContentView) is a key down without
            // IMGUI events, read as GLFW reports it.
            bool taken = OperatingSystem.IsMacOS() && MacContentView.KeyTakenByInputMethod;
            Report(() => OnKey(code, action, mods, held, taken));
        }

        /// PROTOTYPE (Gl.RemotePresent): the launcher's window's events, as its thread receives
        /// them; taken in order at each poll.
        readonly System.Collections.Concurrent.ConcurrentQueue<Gl.RemoteInput> remoteEvents = new();
        /// The keys down in the launcher's window (GLFW's own key state is the hidden window's).
        readonly HashSet<GlfwKey> remoteKeys = new();

        /// The test hooks' ONI_TEST_INPUT_TRACE=1: each key, character, button and wheel turn the
        /// window's callbacks get, logged (scripts/raw-input-delivery.sh: the same with and
        /// without raw input).
        internal static Action<string> TestInputTrace;

        /// The test source's events (CameraInput.TestWindow) as the window's callbacks take them.
        void DrainTestInput()
        {
            while (CameraInput.TestWindow(out int kind, out int code, out int action, out double value))
            {
                if (kind == CameraInput.KindKey)
                {
                    // The key's own scancode: the layout maps printable keys by it (scancode 0
                    // maps to no key, and the game then never saw the key held).
                    int scancode = Glfw.GetKeyScanCode(code);
                    var reported = keysHeld.Of((GlfwKey)code, scancode, (GlfwKeyAction)action);
                    CameraInput.TookKey((GlfwKey)code, scancode, reported, action, CameraInput.Now);
                    KeyEvent((GlfwKey)code, reported, (GlfwKeyAction)action, 0);
                }
                else if (kind == CameraInput.KindScroll)
                {
                    CameraInput.TookScroll(value, CameraInput.Now);
                    var offset = new Vector2(0, (float)value);
                    Report(() => feed.Scrolled(offset, MouseGuiPosition()));
                }
            }
        }

        void DrainRemote()
        {
            Gl.RemotePresent.InputTakenAt = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
            while (remoteEvents.TryDequeue(out var e))
            {
                switch (e.Kind)
                {
                    case Gl.RemoteKind.Key:
                    {
                        var key = (GlfwKey)e.A;
                        var action = (GlfwKeyAction)e.C;
                        Gl.RemotePresent.InputSequence = (ushort)e.Y;
                        var code = keysHeld.Of(key, e.B, action, OniMoono.Engine.Assets.ProjectSettings.UsePhysicalKeys ? null : e.KeyCode);
                        if (action != GlfwKeyAction.Repeat) Gl.RemotePresent.KeyAt((int)code, action == GlfwKeyAction.Press, e.X);
                        if (action == GlfwKeyAction.Press) remoteKeys.Add(key);
                        else if (action == GlfwKeyAction.Release) remoteKeys.Remove(key);
                        KeyEvent(key, code, action, (GlfwModifier)e.Modifiers);
                        break;
                    }
                    case Gl.RemoteKind.Char:
                    {
                        var held = Modifiers();
                        uint codepoint = (uint)e.A;
                        Report(() => feed.Text(codepoint, held));
                        break;
                    }
                    case Gl.RemoteKind.Button:
                    {
                        var held = Modifiers();
                        var button = (GlfwMouseButton)e.A;
                        var action = (GlfwButtonAction)e.B;
                        var sent = remoteButtonView;
                        remoteButtonView = null;
                        Gl.RemotePresent.InputSequence = (ushort)e.Y;
                        // The button reaches the game in scripted runs too (the launcher's
                        // window is not the one scripted input ignores): so do its grip and view.
                        if (AsyncCamera.Open)
                        {
                            // As the window's own callback does: the grip is where the user saw
                            // the pointer, in the view the launcher's display thread showed
                            // (CameraView, sent just before). Without the launcher window's focus
                            // too: the launcher holds the grip under the pointer itself then
                            // (CameraSteer), where the display thread's drag does not.
                            bool current = sent == null || AsyncCamera.Current(sent.Value.Generation);
                            if (current && sent is { } snapshot)
                                Gl.RemotePresent.SetCameraView(snapshot.Generation, snapshot.View);
                            if (current && (int)button is 1 or 2)
                            {
                                var pixel = ToPixels(remoteCursor);
                                float u = pixel.x / Math.Max(1, FramebufferWidth), v = pixel.y / Math.Max(1, FramebufferHeight);
                                AsyncCamera.GripButton((int)button == 1 ? 2 : 4, action == GlfwButtonAction.Press, u, v, time: e.X);
                            }
                            var view = AsyncCamera.PointerSnapshot();
                            Report(() => { AsyncCamera.LatchPointer(view); OnMouseButton(button, action, held); });
                        }
                        else Report(() => OnMouseButton(button, action, held));
                        break;
                    }
                    case Gl.RemoteKind.CameraView:
                    {
                        var (left, bottom, width, height) = Gl.RemotePresent.CameraViewOf(e);
                        if (float.IsFinite(left) && float.IsFinite(bottom) && float.IsFinite(width) && float.IsFinite(height))
                            remoteButtonView = (e.A, new AsyncCamera.Area(left, bottom, width, height));
                        break;
                    }
                    case Gl.RemoteKind.CursorPos:
                    {
                        var pos = new double2(e.X, e.Y);
                        remoteCursor = pos;
                        Report(() => feed.MouseMoved(ToPixels(pos)));
                        break;
                    }
                    case Gl.RemoteKind.Scroll:
                    {
                        Gl.RemotePresent.InputSequence = (ushort)e.A;
                        if (AsyncCamera.Open) AsyncCamera.SteerWheel(e.Y, e.ScrollTime);
                        var offset = new Vector2((float)e.X, (float)e.Y);
                        Report(() => feed.Scrolled(offset, MouseGuiPosition()));
                        break;
                    }
                    case Gl.RemoteKind.Focus:
                        remoteFocused = e.A != 0;
                        // As GLFW does for its own window: the keys held are released.
                        if (!remoteFocused)
                            foreach (var key in remoteKeys.ToArray())
                            {
                                remoteKeys.Remove(key);
                                var code = keysHeld.Of(key, 0, GlfwKeyAction.Release);
                                Gl.RemotePresent.KeyAt((int)code, false, Gl.RemotePresent.InputTakenAt);
                                KeyEvent(key, code, GlfwKeyAction.Release, 0);
                            }
                        ContentsDamaged?.Invoke();
                        break;
                    case Gl.RemoteKind.Size:
                        if (e.A > 0 && e.B > 0 && e.A <= 16384 && e.B <= 16384) window.Size = new int2(e.A, e.B);
                        break;
                    case Gl.RemoteKind.Position:
                        if (e.A is >= -32768 and <= 32767 && e.B is >= -32768 and <= 32767 && !window.IsMaximised) window.Position = new int2(e.A, e.B);
                        break;
                    case Gl.RemoteKind.Maximize:
                        if (e.A == 1 && !window.IsMaximised) MaximizeWindow();
                        else if (e.A == 0 && window.IsMaximised) RestoreWindow();
                        break;
                    case Gl.RemoteKind.Composition:
                        OniMoono.Engine.Platform.ImeInput.Composition = e.Text ?? "";
                        break;
                    case Gl.RemoteKind.Close:
                        closeRequested = true;
                        break;
                    case Gl.RemoteKind.Probe:
                        OniMoono.Engine.EngineLog.Engine($"input: probe {e.A}: F12 reached the game's poll {(System.Diagnostics.Stopwatch.GetTimestamp() - (long)e.X) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F3} ms after the launcher's GLFW reported it (frame {Time.frameCount})");
                        break;
                }
            }
        }

        /// PROTOTYPE (Gl.RemotePresent): the hidden window's mode, as the launcher's window takes it.
        Gl.GeometryFlags RemoteGeometryFlags()
        {
            Gl.GeometryFlags f = 0;
            if (mode is FullScreenMode.Windowed or FullScreenMode.MaximizedWindow) f |= Gl.GeometryFlags.Decorated;
            if (mode == FullScreenMode.MaximizedWindow || window.IsMaximised) f |= Gl.GeometryFlags.Maximized;
            if (mode is FullScreenMode.FullScreenWindow or FullScreenMode.ExclusiveFullScreen) f |= Gl.GeometryFlags.Fullscreen;
            return f;
        }

        /// The hidden window's place, size and mode to the launcher's window (after SetResolution).
        void SendRemoteGeometry()
        {
            if (!Gl.RemotePresent.On) return;
            var at = window.Position;
            var size = window.Size;
            Gl.RemotePresent.Presenter.Control(new Gl.RemoteControl { Kind = Gl.RemoteControlKind.Geometry, A = at.X, B = at.Y, C = Math.Max(1, size.X), D = Math.Max(1, size.Y), E = (int)RemoteGeometryFlags() });
        }

        (bool Wanted, int X, int Y)? remoteImeSent;

        /// What ImeInput asks for, to the launcher's window's IME when it changed.
        void RemoteIme()
        {
            bool wanted = OniMoono.Engine.Platform.ImeInput.WantedNow;
            var (x, y) = wanted ? OniMoono.Engine.Platform.ImeInput.CursorPixels : (0, 0);
            if (remoteImeSent == (wanted, x, y)) return;
            remoteImeSent = (wanted, x, y);
            Gl.RemotePresent.Presenter.Control(new Gl.RemoteControl { Kind = Gl.RemoteControlKind.Ime, A = wanted ? 1 : 0, B = Math.Clamp(x, -32768, 32767), C = Math.Clamp(y, -32768, 32767) });
        }

        /// GLFW's character callback: the Unicode code point typed (GLFWcharfun).
        void OnCharNative(GlfwWindowHandle* handle, uint codepoint)
        {
            TestInputTrace?.Invoke($"char {codepoint}");
            try
            {
                var held = Modifiers();
                Report(() => feed.Text(codepoint, held));
            }
            catch (Exception e)
            {
                callbackFailure ??= e;
            }
        }

        /// The text an IME composed: typed, one character event per UTF-16 unit, as GLFW's
        /// characters are (Win32Ime keeps it from GLFW, which would never see a composition).
        void OnImeResult(string text)
        {
            if (scripted) return;
            var held = Modifiers();
            foreach (var rune in text.EnumerateRunes())
            {
                uint codepoint = (uint)rune.Value;
                Report(() => feed.Text(codepoint, held));
            }
        }

        /// What MacContentView reads and reports of a text field and an input method.
        sealed class MacTextInput(GlfwPlatform platform) : MacContentView.ISink
        {
            public bool Wanted => OniMoono.Engine.Platform.ImeInput.WantedNow;

            public void Composed(string text) => OniMoono.Engine.Platform.ImeInput.Composition = text;

            public (double x, double y) Caret(nint view)
            {
                var rendering = platform.RenderingSize;
                return MacContentView.CaretInView(OniMoono.Engine.Platform.ImeInput.CursorPixels, (rendering.X, rendering.Y), MacContentView.BoundsSize(view));
            }

            public void Failed(Exception e) => platform.callbackFailure ??= e;
        }

        void ThrowCallbackFailure()
        {
            if (callbackFailure is not { } failure) return;
            callbackFailure = null;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }

        public void PumpEvents()
        {
            if (pumping || inGlfw > 0) return;
            pumping = true;
            try
            {
                Glfw.PollEvents();
            }
            finally
            {
                pumping = false;
            }
            ThrowCallbackFailure();
        }

        volatile bool remoteEnded;

        public bool PollEvents(InputState input)
        {
            long pollStarted = OniMoono.Engine.PlayerLoop.FrameStats ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            if (remoteEnded)
            {
                remoteEnded = false;
                remoteButtonView = null;
                window.Visible = true;
                if (OperatingSystem.IsWindows() && ime == null) ime = new Win32Ime((IntPtr)window.GetWin32Window(), OnImeResult, e => callbackFailure ??= e);
                if (!scripted) window.OnCursorEnter += (_, entered) => Report(() => InputState.Instance.MousePresent = entered);
            }
            // The IME mode the last frame left goes on before the messages since are read, so
            // their keys go through the input context it asks for.
            if (AsyncCamera.Open)
            {
                // The frame's picks between pointer buttons (a tool's preview, the hover) take the
                // view the display will show when the frame is handed over, so what the frame draws
                // at the pointer is under it then. In the sandbox the launcher sends its view with
                // each pointer button only: between them the view is the game's, from the last
                // frame's trajectory and the pan keys since, as the launcher steers it. A button's
                // own view (CameraView, in order) still replaces it while this frame's input drains.
                double now = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
                AsyncCamera.SteeredByLauncher = Gl.RemotePresent.On || CameraInput.Steering;
                if (Gl.RemotePresent.On && AsyncCamera.ShownView(now) is { } shown)
                    Gl.RemotePresent.SetCameraView(shown.Generation, shown.View);
                var pointer = AsyncCamera.PointerSnapshot();
                // Outside the sandbox the display thread's view now, moved on to the handover.
                if (!Gl.RemotePresent.On) pointer = pointer with { View = AsyncCamera.Ahead(pointer.View, now) };
                AsyncCamera.LatchPointer(pointer);
            }
            ime?.Apply();
            if (Gl.RemotePresent.On) RemoteIme();
            if (OperatingSystem.IsMacOS() && !Gl.RemotePresent.On) MacContentView.Apply();
            // What came in while the last frame pumped messages, in the order it came, then the
            // messages since.
            inGlfw++;
            long eventsStarted = OniMoono.Engine.PlayerLoop.FrameStats ? System.Diagnostics.Stopwatch.GetTimestamp() : 0, events = 0;
            try
            {
                if (pumped.Count > 0)
                {
                    var reports = pumped.ToArray();
                    pumped.Clear();
                    foreach (var report in reports) report();
                }
                bool steering = CameraInput.Steering;
                if (steering) CameraInput.PollStarting(CameraInput.Now);
                Glfw.PollEvents();
                if (Gl.RemotePresent.On) DrainRemote();
                else if (steering)
                {
                    DrainTestInput();
                    CameraInput.PollEnded(CameraInput.Now);
                }
            }
            finally
            {
                inGlfw--;
                if (OniMoono.Engine.PlayerLoop.FrameStats) events = System.Diagnostics.Stopwatch.GetTimestamp() - eventsStarted;
            }
            ThrowCallbackFailure();
            // DXGI's exclusive full screen lost the focus, or the device left it because DXGI did
            // (D3d11Device.LeaveByDxgi): the window goes windowed, as the original's.
            if (mode == FullScreenMode.ExclusiveFullScreen && DeviceExclusive is { Active: false } && !glfwExclusive) exclusiveFocusLost = true;
            if (exclusiveFocusLost)
            {
                exclusiveFocusLost = false;
                if (mode == FullScreenMode.ExclusiveFullScreen && DeviceExclusive != null)
                {
                    ReadFramebufferSize();
                    if (Gl.PresentTrace.Enabled) Trace("exclusive full screen lost the focus: windowed");
                    SetResolution(framebufferSize.X, framebufferSize.Y, FullScreenMode.Windowed, 0, 0);
                }
            }
            FollowMacSpace();
            ReadFramebufferSize();
            if (!scripted && !Gl.RemotePresent.On) FollowCursorOutside();
            // Each close of the window is one quit request: Application.wantsToQuit may refuse it.
            bool open = !closeRequested;
            closeRequested = false;
            if (OniMoono.Engine.PlayerLoop.FrameStats) OniMoono.Engine.EarlyFrameParts.PlatformPolled(events, System.Diagnostics.Stopwatch.GetTimestamp() - pollStarted);
            return open;
        }

        /// Unity's Input.mousePosition follows the pointer outside the window too, relative to the
        /// window (measured in the original player: (1400, -133) for a pointer beside a 1024x768
        /// window at the origin, then following it as it moves); GLFW reports movements only over
        /// the window, so outside it the position is read each frame. No GUI events come from it.
        void FollowCursorOutside()
        {
            // The window's CursorPos is the last position its callbacks reported: asked of GLFW.
            Glfw.PInvoke.GetCursorPos(window, out double x, out double y);
            var size = window.Size;
            if (x >= 0 && y >= 0 && x < size.X && y < size.Y) return;
            var pixels = ToPixels(new double2(x, y));
            if (pixels != (Vector2)InputState.Instance.MousePosition) InputState.Instance.MouseMoved(pixels);
        }

        public bool CursorVisible
        {
            get => cursorVisible;
            set
            {
                cursorVisible = value;
                ApplyCursorMode();
            }
        }

        public CursorLockMode CursorLockState
        {
            get => cursorLock;
            set
            {
                cursorLock = value;
                ApplyCursorMode();
            }
        }

        /// Locked: hidden and kept centered (GLFW disabled mode); Confined: kept inside the window.
        void ApplyCursorMode()
        {
            var glfwMode = cursorLock switch
            {
                CursorLockMode.Locked => GlfwCursorMode.Disabled,
                CursorLockMode.Confined => cursorVisible ? GlfwCursorMode.Captured : GlfwCursorMode.Hidden,
                _ => cursorVisible ? GlfwCursorMode.Normal : GlfwCursorMode.Hidden,
            };
            window.SetInputMode(GlfwInputMode.Cursor, (int)glfwMode);
            if (Gl.RemotePresent.On)
                Gl.RemotePresent.Presenter.Control(new Gl.RemoteControl { Kind = Gl.RemoteControlKind.CursorMode, A = glfwMode switch { GlfwCursorMode.Hidden => 1, GlfwCursorMode.Disabled => 2, GlfwCursorMode.Captured => 3, _ => 0 } });
            if (win32Cursor != null) win32Cursor.Shown = glfwMode is GlfwCursorMode.Normal or GlfwCursorMode.Captured;
        }

        /// Texture pixels run bottom-up; cursor images top-down.
        public void SetCursorImage(Color32[] pixels, int width, int height, Vector2 hotspot)
        {
            var rgba = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var c = pixels[(height - 1 - y) * width + x];
                    int o = (y * width + x) * 4;
                    rgba[o] = c.r;
                    rgba[o + 1] = c.g;
                    rgba[o + 2] = c.b;
                    rgba[o + 3] = c.a;
                }
            if (Gl.RemotePresent.On)
            {
                if (width is >= 1 and <= Gl.RemotePresent.MostCursorSide && height is >= 1 and <= Gl.RemotePresent.MostCursorSide)
                    Gl.RemotePresent.Presenter.Control(new Gl.RemoteControl
                    {
                        Kind = Gl.RemoteControlKind.CursorImage, A = width, B = height,
                        C = Math.Clamp((int)hotspot.x, 0, width - 1), D = Math.Clamp((int)hotspot.y, 0, height - 1),
                    }, rgba);
                return;
            }
            if (OperatingSystem.IsWindows())
            {
                win32Cursor ??= new Win32Cursor((IntPtr)window.GetWin32Window())
                {
                    Shown = cursorVisible && cursorLock != CursorLockMode.Locked,
                };
                if (!customCursor.IsNull())
                {
                    window.SetCursor(default);
                    customCursor.Dispose();
                    customCursor = default;
                }
                if (win32Cursor.Set(rgba, width, height, (int)hotspot.x, (int)hotspot.y)) return;
                win32Cursor.Clear(); // not loaded: GLFW's, unscaled
            }
            fixed (byte* p = rgba)
            {
                var cursor = Glfw.CreateCursor(new GlfwCursor.CreateInfo
                {
                    Image = new GlfwImage { Width = width, Height = height, Pixels = p },
                    Hot = new int2((int)hotspot.x, (int)hotspot.y),
                });
                window.SetCursor(cursor);
                if (!customCursor.IsNull()) customCursor.Dispose();
                customCursor = cursor;
            }
        }

        public void SetDefaultCursor()
        {
            if (Gl.RemotePresent.On) Gl.RemotePresent.Presenter.Control(new Gl.RemoteControl { Kind = Gl.RemoteControlKind.CursorDefault });
            win32Cursor?.Clear();
            window.SetCursor(default);
            if (!customCursor.IsNull()) customCursor.Dispose();
            customCursor = default;
        }

        public string Clipboard
        {
            // PROTOTYPE (Gl.RemotePresent, Linux): no display in the game; the launcher's clipboard.
            get => !OperatingSystem.IsWindows() && Gl.RemotePresent.On ? Gl.RemotePresent.Presenter.ClipboardGet() : Glfw.Clipboard ?? "";
            set
            {
                if (!OperatingSystem.IsWindows() && Gl.RemotePresent.On)
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(value ?? "");
                    if (bytes.Length <= Gl.RemotePresent.MostClipboard)
                        Gl.RemotePresent.Presenter.Control(new Gl.RemoteControl { Kind = Gl.RemoteControlKind.ClipboardSet, A = bytes.Length }, bytes);
                }
                else Glfw.SetClipboard(value ?? "");
            }
        }

        /// The player quits: the window leaves the screen at once, and stays alive (hidden) for
        /// the code that still runs. The cursor is freed first, and an exclusive fullscreen
        /// window gives the monitor its desktop mode back (GLFW hides no fullscreen window).
        public void HideForQuit()
        {
            try
            {
                window.SetInputMode(GlfwInputMode.Cursor, (int)GlfwCursorMode.Normal);
                if (DeviceExclusive is { Active: true } exclusive) exclusive.Leave();
                else if (mode == FullScreenMode.ExclusiveFullScreen && !macInSpace && CurrentMonitor is var monitor && !monitor.IsNull()) window.SetWindowed(monitor.Position, window.Size);
                window.Visible = false;
                if (Gl.RemotePresent.On) Gl.RemotePresent.Presenter.Control(new Gl.RemoteControl { Kind = Gl.RemoteControlKind.Hide });
            }
            catch (Exception e)
            {
                OniMoono.Engine.EngineLog.Engine($"quit: the window could not be hidden ({e.Message})");
            }
        }

        /// Runs first when the platform is disposed, while the windows still exist.
        public event Action Closing;

        public void Dispose()
        {
            Closing?.Invoke();
            win32Cursor?.Dispose(); // subclassed after ime: restored first
            ime?.Dispose();
            if (!customCursor.IsNull()) customCursor.Dispose();
            if (Api == RenderApi.OpenGl) renderWindow.Dispose();
            presentWindow?.Dispose();
            window.Dispose();
            OniMoono.Engine.QuitStats.Mark("windows");
            Glfw.Terminate();
            initialized = false;
            OniMoono.Engine.QuitStats.Mark("GLFW");
        }

        // ----- Input -----

        /// GLFW reports the cursor in window coordinates from the top left; Unity in framebuffer
        /// pixels from the bottom left.
        Vector2 ToPixels(double2 pos)
        {
            var size = window.Size;
            var fb = KeptFramebufferSize(window.FramebufferSize, framebufferSize);
            float sx = size.X == 0 ? 1f : (float)fb.X / size.X, sy = size.Y == 0 ? 1f : (float)fb.Y / size.Y;
            // In a fullscreen window rendering at a smaller size, in the rendered frame's pixels.
            var rendering = FullScreenWindowRendering(fullScreenWindowRequest, fb);
            var topLeft = WindowToRendering(new Vector2((float)pos.X * sx, (float)pos.Y * sy), fb, rendering);
            return OperatingSystem.IsMacOS() ? PointerPixels.ScreenMac(topLeft, rendering.Y) : PointerPixels.Screen(topLeft, rendering.Y);
        }

        Vector2 MouseGuiPosition()
        {
            return PointerPixels.Gui(InputState.Instance.MousePosition, FramebufferHeight);
        }

        /// The modifier keys held as GLFW has them now: read in the callback, the state just
        /// after the event (a Shift press holds Shift). GLFW's own `mods` would differ on X11,
        /// whose events carry the state from before them (translateState of the event's state).
        /// AltGr's Left Ctrl counts as held (Windows). `rightAlt` stands in for GLFW's Right Alt
        /// state, for the AltGr Left Ctrl events that come before Right Alt's own.
        EventModifiers Modifiers(bool? rightAlt = null)
        {
            EventModifiers m = 0;
            bool Down(GlfwKey k) => Gl.RemotePresent.On ? remoteKeys.Contains(k) : window.GetKey(k) == GlfwKeyAction.Press;
            if (Down(GlfwKey.LeftShift) || Down(GlfwKey.RightShift)) m |= EventModifiers.Shift;
            if (ControlKeyDown() || altGr.Held) m |= EventModifiers.Control;
            if (Down(GlfwKey.LeftAlt) || (rightAlt ?? Down(GlfwKey.RightAlt))) m |= EventModifiers.Alt;
            if (Down(GlfwKey.LeftSuper) || Down(GlfwKey.RightSuper)) m |= EventModifiers.Command;
            return m;
        }

        bool ControlKeyDown() => Gl.RemotePresent.On
            ? remoteKeys.Contains(GlfwKey.LeftControl) || remoteKeys.Contains(GlfwKey.RightControl)
            : window.GetKey(GlfwKey.LeftControl) == GlfwKeyAction.Press || window.GetKey(GlfwKey.RightControl) == GlfwKeyAction.Press;

        /// The Left Ctrl Windows sends with AltGr, which GLFW drops.
        AltGrControl altGr;

        void ReportAltGrControl(GlfwKeyAction action, GlfwModifier mods, EventModifiers held)
            => Report(() => OnKey(KeyCode.LeftControl, action, mods, held));

        /// The KeyCodes the window's keys report, by its layout.
        readonly KeyboardLayout.Held keysHeld = new();

        void OnKey(KeyCode code, GlfwKeyAction action, GlfwModifier mods, EventModifiers held, bool takenByInputMethod = false)
        {
            if (code == KeyCode.None || !KeyMap.Reported(code, OperatingSystem.IsMacOS())) return;
            var modifiers = held;
            if ((mods & GlfwModifier.CapsLock) != 0) modifiers |= EventModifiers.CapsLock;
            if (KeyMap.IsKeypad(code)) modifiers |= EventModifiers.Numeric;
            if (KeyMap.IsFunction(code)) modifiers |= EventModifiers.FunctionKey;
            switch (action)
            {
                case GlfwKeyAction.Press:
                    feed.KeyDown(code, modifiers, repeat: false, MouseGuiPosition(), events: !takenByInputMethod && KeyMap.HasKeyEvents(code, OperatingSystem.IsMacOS()));
                    break;
                case GlfwKeyAction.Repeat:
                    feed.KeyDown(code, modifiers, repeat: true, MouseGuiPosition(), events: !takenByInputMethod && KeyMap.HasKeyEvents(code, OperatingSystem.IsMacOS()));
                    break;
                case GlfwKeyAction.Release:
                    feed.KeyUp(code, modifiers, MouseGuiPosition());
                    break;
            }
        }

        void OnMouseButton(GlfwMouseButton button, GlfwButtonAction action, EventModifiers held)
        {
            int index = InputStateFeed.UnityButton((int)button);
            if (index < 0) return;
            if (action == GlfwButtonAction.Press) feed.MouseDown(index, held, MouseGuiPosition());
            else feed.MouseUp(index, held, MouseGuiPosition());
        }
    }

    /// Turns platform input into Unity's input state and IMGUI event stream. Unity sends a key
    /// press as a KeyDown event with the key code, and the character it types as a second
    /// KeyDown event with KeyCode.None (Return and Tab type '\n' and '\t').
    internal sealed class InputStateFeed(InputState state = null)
    {
        InputState State { get; } = state ?? InputState.Instance;
        int clickCount;
        float lastClickTime = -1f;
        int lastClickButton = -1;
        Vector2 dragStart;
        readonly bool[] buttonsDown = new bool[8];

        static void Queue(EventType type, EventModifiers modifiers, Vector2 guiPosition, Action<Event> fill = null)
        {
            var e = new Event { type = type, modifiers = modifiers, mousePosition = guiPosition };
            fill?.Invoke(e);
            Event.Enqueue(e);
        }

        /// A key press: Input's key state, and unless EVENTS is false (a key an input method took
        /// on macOS) its IMGUI events.
        public void KeyDown(KeyCode code, EventModifiers modifiers, bool repeat, Vector2 guiPosition, bool events = true)
        {
            if (!repeat) State.KeyPressed(code);
            if (!events) return;
            // Input.inputString's characters for keys that type none of their own: Keypad Enter
            // adds nothing there (measured on Unity's Linux player).
            char control = code switch
            {
                KeyCode.Backspace => '\b',
                KeyCode.Return => '\r',
                KeyCode.Tab => '\t',
                _ => '\0',
            };
            if (control != '\0') State.Typed(control);
            Queue(EventType.KeyDown, modifiers, guiPosition, e => e.keyCode = code);
            char typed = code switch
            {
                KeyCode.Return or KeyCode.KeypadEnter => '\n',
                KeyCode.Tab => '\t',
                _ => '\0',
            };
            if (typed != '\0') Queue(EventType.KeyDown, modifiers, guiPosition, e => e.character = typed);
        }

        public void KeyUp(KeyCode code, EventModifiers modifiers, Vector2 guiPosition)
        {
            State.KeyReleased(code);
            Queue(EventType.KeyUp, modifiers, guiPosition, e => e.keyCode = code);
        }

        /// Typed text: one character event per UTF-16 unit, and the units to Input.inputString.
        public void Text(uint codepoint, EventModifiers modifiers)
        {
            foreach (var ch in TextOf(codepoint))
            {
                State.Typed(ch);
                Queue(EventType.KeyDown, modifiers, Vector2.zero, e => e.character = ch);
            }
        }

        /// A typed code point's UTF-16 units; none for a value that is no character's (a
        /// surrogate, or above U+10FFFF), which no system should send but which must not stop
        /// the frame's input.
        internal static string TextOf(uint codepoint)
            => System.Text.Rune.IsValid(codepoint) ? new System.Text.Rune(codepoint).ToString() : "";

        public void MouseMoved(Vector2 pixels)
        {
            var previous = State.MousePosition;
            State.MouseMoved(pixels);
            var gui = PointerPixels.Gui(pixels, OniMoono.Engine.Platform.PlatformServices.Current.FramebufferHeight);
            var delta = new Vector2(pixels.x - previous.x, -(pixels.y - previous.y));
            int dragging = Array.IndexOf(buttonsDown, true);
            Queue(dragging >= 0 ? EventType.MouseDrag : EventType.MouseMove, 0, gui, e =>
            {
                e.delta = delta;
                e.button = Math.Max(0, dragging);
            });
        }

        public void Scrolled(Vector2 delta, Vector2 guiPosition)
        {
            State.Scrolled(delta);
            var lines = WheelEventDelta(delta, OperatingSystem.IsWindows());
            Queue(EventType.ScrollWheel, 0, guiPosition, e => e.delta = lines);
        }

        /// An IMGUI ScrollWheel event's delta for a wheel scroll of `notches` (up positive, as
        /// Input.mouseScrollDelta has it): it points down for wheel-down, one per notch on Linux
        /// and three on Windows, as Unity's players report it (measured with real wheel input).
        internal static Vector2 WheelEventDelta(Vector2 notches, bool windows)
            => new Vector2(-notches.x, -notches.y) * (windows ? 3f : 1f);

        /// The button Unity's player reports for GLFW's: GLFW numbers X11's side buttons 8 to 11
        /// as its 3 to 6, and Unity's X11 player reports X buttons 8 and 9 as 3 and 4
        /// (KeyCode.Mouse3, Mouse4), 10 as 6 (Mouse6) and 11 as 7, an IMGUI button without a key
        /// code; none is Mouse5 (measured on the U60 player, U60 QA spec I1). Only X11 has buttons
        /// past 9. -1 for one past them.
        internal static int UnityButton(int glfw) => glfw switch
        {
            < 0 or > 6 => -1,
            >= 5 => glfw + 1,
            _ => glfw,
        };

        public void MouseDown(int button, EventModifiers modifiers, Vector2 guiPosition)
        {
            buttonsDown[button] = true;
            if (button <= 6) State.KeyPressed(KeyCode.Mouse0 + button);
            float now = Time.realtimeSinceStartup;
            if (button == lastClickButton && IsDoubleClick(now - lastClickTime, guiPosition - dragStart)) clickCount++;
            else clickCount = 1;
            lastClickTime = now;
            lastClickButton = button;
            dragStart = guiPosition;
            int clicks = clickCount;
            Queue(EventType.MouseDown, modifiers, guiPosition, e =>
            {
                e.button = button;
                e.clickCount = clicks;
            });
        }

        /// A click of the same button `seconds` after the last and `offset` pixels from it counts
        /// on: on Windows within the system's double-click time and rectangle, which is centered
        /// on the first click (GetDoubleClickTime; GetSystemMetrics SM_CXDOUBLECLK and
        /// SM_CYDOUBLECLK), read at each click as the user may change them. Elsewhere 0.5 s and
        /// 5 pixels, values of ours, not measured in Unity's Linux player: X11 itself has no such
        /// setting, and desktops' own (XSETTINGS Net/DoubleClickTime) are not read.
        static bool IsDoubleClick(float seconds, Vector2 offset)
        {
            if (!OperatingSystem.IsWindows()) return seconds < 0.5f && offset.sqrMagnitude < 25f;
            const int SM_CXDOUBLECLK = 36, SM_CYDOUBLECLK = 37;
            return IsWithin(seconds, offset, GetDoubleClickTime() / 1000f, GetSystemMetrics(SM_CXDOUBLECLK), GetSystemMetrics(SM_CYDOUBLECLK));
        }

        /// Windows' rule (Microsoft Learn, About Mouse Input, "Double-Click Messages"): the second
        /// click's hot spot still within the rectangle centered on the first's, and "the elapsed
        /// time does not exceed the double-click time-out value".
        internal static bool IsWithin(float seconds, Vector2 offset, float time, int width, int height)
            => seconds <= time && Math.Abs(offset.x) <= width / 2 && Math.Abs(offset.y) <= height / 2;

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetDoubleClickTime();

        [OniMoono.Desktop.D3d11.NotNative("a window, input or IME call (user32, imm32, kernel32, shcore), outside the renderer's binding: not declared to the check")]
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetSystemMetrics(int index);

        public void MouseUp(int button, EventModifiers modifiers, Vector2 guiPosition)
        {
            buttonsDown[button] = false;
            if (button <= 6) State.KeyReleased(KeyCode.Mouse0 + button);
            int clicks = clickCount;
            Queue(EventType.MouseUp, modifiers, guiPosition, e =>
            {
                e.button = button;
                e.clickCount = clicks;
            });
        }
    }

    internal enum AltGrStep
    {
        None,
        /// Report a Left Ctrl press before this Right Alt press.
        PressControlFirst,
        /// Report a Left Ctrl release before this Right Alt release.
        ReleaseControlFirst,
        /// A real Left Ctrl press while AltGr's is held: it is down already, so a repeat.
        ControlRepeats,
    }

    /// AltGr on Windows. With a layout that has AltGr (KLLF_ALTGR), Windows sends AltGr as a
    /// Left Ctrl message followed by a Right Alt one with the same time, and the same pair on
    /// release; with one that has none (US), Right Alt alone. GLFW's Win32 backend discards that
    /// Left Ctrl (windowProc, "Alt Gr sends Left Ctrl followed by Right Alt"), so AltGr reached
    /// us as Right Alt only. Unity's Windows player reports both keys, as Windows' key state
    /// has them: in ONI AltGr stands for Ctrl+Alt (KInputController.CheckModifier reads
    /// Input.GetKey of LeftControl/RightControl and LeftAlt/RightAlt), and uGUI and TMP input
    /// fields type the character of a Ctrl+Alt key (their Ctrl shortcuts need Ctrl alone).
    /// Windows already applied the discarded Left Ctrl to the thread's key state, so GLFW's
    /// modifiers for the Right Alt press (GetKeyState(VK_CONTROL)) have Control while neither
    /// Ctrl key is down for GLFW: that Left Ctrl is AltGr's.
    internal struct AltGrControl
    {
        /// AltGr's Left Ctrl is down.
        public bool Held { get; private set; }

        /// `controlKeyDown`: GLFW has Left or Right Ctrl down, read in the callback.
        public AltGrStep Step(GlfwKey key, GlfwKeyAction action, GlfwModifier mods, bool controlKeyDown)
        {
            if (key == GlfwKey.RightAlt)
            {
                if (action == GlfwKeyAction.Press && !Held && !controlKeyDown && (mods & GlfwModifier.Control) != 0)
                {
                    Held = true;
                    return AltGrStep.PressControlFirst;
                }
                if (action == GlfwKeyAction.Release && Held)
                {
                    Held = false;
                    return AltGrStep.ReleaseControlFirst;
                }
            }
            else if (key == GlfwKey.LeftControl && action == GlfwKeyAction.Press && Held)
            {
                // The real key takes over: its release is GLFW's own.
                Held = false;
                return AltGrStep.ControlRepeats;
            }
            return AltGrStep.None;
        }
    }

    internal static class KeyMap
    {
        public static bool IsKeypad(KeyCode k) => k is >= KeyCode.Keypad0 and <= KeyCode.KeypadEquals;
        // Unity flags Backspace as a function key too (its text editing key bindings expect it).
        public static bool IsFunction(KeyCode k) => k is >= KeyCode.UpArrow and <= KeyCode.F15 or KeyCode.Delete or KeyCode.Insert or KeyCode.Backspace;

        /// Whether a key is reported at all: Unity's Mac player gives Caps Lock no key down
        /// (measured with the flagsChanged events that turn it on and off, §25.3).
        public static bool Reported(KeyCode k, bool mac) => !mac || k != KeyCode.CapsLock;

        /// Whether a key press has IMGUI KeyDown events. Unity's Mac player sends none for the
        /// modifier keys (Shift, Control, Option and Command, left or right), only
        /// their key downs (measured on an M2, docs/research/macos-metal.md §25.3); the Windows
        /// and Linux players send them.
        public static bool HasKeyEvents(KeyCode k, bool mac) => !mac || k is not (KeyCode.CapsLock or (>= KeyCode.RightShift and <= KeyCode.RightWindows) or KeyCode.AltGr);

        public static KeyCode ToUnity(GlfwKey key) => ToUnity(key, OperatingSystem.IsMacOS());

        /// F13 to F15 of a Mac keyboard by their virtual key codes (kVK_F13 0x69, kVK_F14 0x6B,
        /// kVK_F15 0x71, GLFW's scancodes on macOS): GLFW's Cocoa table gives F13 as Print Screen
        /// (measured on the runner: the F13 key read KeyCode.Print), where Unity's Mac player
        /// names the keys by their labels. KeyCode.None for any other key.
        internal static KeyCode MacFunctionKey(int scancode) => scancode switch
        {
            0x69 => KeyCode.F13,
            0x6B => KeyCode.F14,
            0x71 => KeyCode.F15,
            _ => KeyCode.None,
        };

        /// `mac`: the Command keys are Unity's Command key codes (LeftCommand, 310, which
        /// LeftApple and LeftMeta share), as Unity's Mac player reports Cmd; elsewhere GLFW's
        /// Super keys are the Windows keys (LeftWindows, 311).
        internal static KeyCode ToUnity(GlfwKey key, bool mac) => key switch
        {
            GlfwKey.LeftSuper when mac => KeyCode.LeftCommand,
            GlfwKey.RightSuper when mac => KeyCode.RightCommand,
            GlfwKey.Space => KeyCode.Space,
            GlfwKey.Apostrophe => KeyCode.Quote,
            GlfwKey.Comma => KeyCode.Comma,
            GlfwKey.Minus => KeyCode.Minus,
            GlfwKey.Period => KeyCode.Period,
            GlfwKey.Slash => KeyCode.Slash,
            >= GlfwKey.Number0 and <= GlfwKey.Number9 => KeyCode.Alpha0 + (key - GlfwKey.Number0),
            GlfwKey.Semicolon => KeyCode.Semicolon,
            GlfwKey.Equal => KeyCode.Equals,
            >= GlfwKey.A and <= GlfwKey.Z => KeyCode.A + (key - GlfwKey.A),
            GlfwKey.LeftBracket => KeyCode.LeftBracket,
            GlfwKey.Backslash => KeyCode.Backslash,
            GlfwKey.RightBracket => KeyCode.RightBracket,
            GlfwKey.GraveAccent => KeyCode.BackQuote,
            GlfwKey.Escape => KeyCode.Escape,
            GlfwKey.Enter => KeyCode.Return,
            GlfwKey.Tab => KeyCode.Tab,
            GlfwKey.Backspace => KeyCode.Backspace,
            GlfwKey.Insert => KeyCode.Insert,
            GlfwKey.Delete => KeyCode.Delete,
            GlfwKey.Right => KeyCode.RightArrow,
            GlfwKey.Left => KeyCode.LeftArrow,
            GlfwKey.Down => KeyCode.DownArrow,
            GlfwKey.Up => KeyCode.UpArrow,
            GlfwKey.PageUp => KeyCode.PageUp,
            GlfwKey.PageDown => KeyCode.PageDown,
            GlfwKey.Home => KeyCode.Home,
            GlfwKey.End => KeyCode.End,
            GlfwKey.CapsLock => KeyCode.CapsLock,
            GlfwKey.ScrollLock => KeyCode.ScrollLock,
            GlfwKey.NumLock => KeyCode.Numlock,
            GlfwKey.PrintScreen => KeyCode.Print,
            GlfwKey.Pause => KeyCode.Pause,
            >= GlfwKey.F1 and <= GlfwKey.F15 => KeyCode.F1 + (key - GlfwKey.F1),
            >= GlfwKey.Kp0 and <= GlfwKey.Kp9 => KeyCode.Keypad0 + (key - GlfwKey.Kp0),
            GlfwKey.KpDecimal => KeyCode.KeypadPeriod,
            GlfwKey.KpDivide => KeyCode.KeypadDivide,
            GlfwKey.KpMultiply => KeyCode.KeypadMultiply,
            GlfwKey.KpSubtract => KeyCode.KeypadMinus,
            GlfwKey.KpAdd => KeyCode.KeypadPlus,
            GlfwKey.KpEnter => KeyCode.KeypadEnter,
            GlfwKey.KpEqual => KeyCode.KeypadEquals,
            GlfwKey.LeftShift => KeyCode.LeftShift,
            GlfwKey.LeftControl => KeyCode.LeftControl,
            GlfwKey.LeftAlt => KeyCode.LeftAlt,
            GlfwKey.LeftSuper => KeyCode.LeftWindows,
            GlfwKey.RightShift => KeyCode.RightShift,
            GlfwKey.RightControl => KeyCode.RightControl,
            GlfwKey.RightAlt => KeyCode.RightAlt,
            GlfwKey.RightSuper => KeyCode.RightWindows,
            GlfwKey.Menu => KeyCode.Menu,
            _ => KeyCode.None,
        };
    }
}
