using OniMoono.Engine.Platform;
using System;
using System.Collections.Generic;
using System.Globalization;
using OniMoono.Desktop;
using UnityEngine;

namespace OniMoono.Host
{
    /// `--input FRAME:ACTION[:ARGS]` (development and test runs): input delivered through the
    /// same feed as the window's, before the given frame. Positions are screen pixels with the
    /// origin at the top left (as in captures), or a UI element: `@PATH[:ANCHOR][+DX,DY]` (UiTarget,
    /// UiPath: a `--dump-ui` key pattern), resolved at that frame to the element's center or
    /// anchor. A path that matches no element on screen or more than one, or whose element is not
    /// what a click there hits, logs a ScriptedInputError line and the action is dropped: nothing is
    /// moved, pressed or released. Actions: `move:POS`, `click:POS[,BUTTON]` (button down, up the
    /// next frame at the same point; left unless BUTTON is 1 right or 2 middle),
    /// `press:POS[,BUTTON]` / `release:POS[,BUTTON]` (for drags), `key:KEYCODE` (down, up the next frame),
    /// `keydown:KEYCODE` / `keyup:KEYCODE` (held keys, e.g. modifiers for chords), `scroll:DX,DY` (wheel
    /// steps at the pointer), `text:STRING`, `burst:POS[,N]` (N clicks delivered before one frame,
    /// the last held a frame), `resize:W,H[,MODE]` (Screen.SetResolution, windowed unless MODE is exclusive, borderless
    /// or maximized), `vsync:N` (QualitySettings.vSyncCount), `minimize` / `restore` (Windows: the
    /// window, activating none), `stall:MS` (the main thread held up MS milliseconds), `gc` (a full blocking collection, logged with its span on the Stopwatch clock), `fly:X,Y,SIZE[,SPEED]` (the camera flies there), `focus` / `focusother` (Windows: the
    /// window, or a small one of the process's own, asks for the foreground), `allowforeground` (any
    /// process may take the foreground from this one), `monitor:N` (a windowed window centered on
    /// monitor N by its own position, nothing activated). POS is X,Y or a UI element. A run
    /// with a script ignores the window's own mouse and keyboard, so it is reproducible.
    sealed class ScriptedInput
    {
        readonly SortedDictionary<int, List<Action>> byFrame = new();
        readonly InputStateFeed feed = new();

        /// A script is present: the run ignores the window's own input.
        public bool Any => byFrame.Count > 0;

        public void Add(string spec)
        {
            var parts = spec.Split(':', 3);
            if (parts.Length < 2) throw new ArgumentException($"--input expects FRAME:ACTION[:ARGS], got '{spec}'");
            int frame = int.Parse(parts[0]);
            string arg = parts.Length > 2 ? parts[2] : "";
            switch (parts[1])
            {
                case "move":
                {
                    var at = Position(arg, out _);
                    At(frame, () => { if (Resolve(at, frame, "move") is { } p) Move(p); });
                    break;
                }
                case "click":
                {
                    var at = Position(arg, out var rest);
                    int button = Button(rest);
                    // Resolved once, at the down: the up goes to the same point (the click may
                    // close what it clicked), and none follows a dropped down.
                    Vector2? clicked = null;
                    At(frame, () =>
                    {
                        clicked = Resolve(at, frame, "click");
                        if (clicked is { } p) { Move(p); feed.MouseDown(button, 0, Gui(p)); }
                    });
                    At(frame + 1, () => { if (clicked is { } p) feed.MouseUp(button, 0, Gui(p)); });
                    break;
                }
                case "press":
                {
                    var at = Position(arg, out var rest);
                    int button = Button(rest);
                    At(frame, () => { if (Resolve(at, frame, "press") is { } p) { Move(p); feed.MouseDown(button, 0, Gui(p)); } });
                    break;
                }
                case "release":
                {
                    var at = Position(arg, out var rest);
                    int button = Button(rest);
                    At(frame, () => { if (Resolve(at, frame, "release") is { } p) { Move(p); feed.MouseUp(button, 0, Gui(p)); } });
                    break;
                }
                case "key":
                    var key = Enum.Parse<KeyCode>(arg);
                    At(frame, () => feed.KeyDown(key, Modifiers(), repeat: false, Vector2.zero));
                    At(frame + 1, () => feed.KeyUp(key, Modifiers(), Vector2.zero));
                    break;
                case "keydown":
                    var down = Enum.Parse<KeyCode>(arg);
                    At(frame, () => { held.Add(down); feed.KeyDown(down, Modifiers(), repeat: false, Vector2.zero); });
                    break;
                case "keyup":
                    var up = Enum.Parse<KeyCode>(arg);
                    At(frame, () => { held.Remove(up); feed.KeyUp(up, Modifiers(), Vector2.zero); });
                    break;
                case "scroll":
                    var delta = Point(arg);
                    At(frame, () => feed.Scrolled(delta, Gui(pointer)));
                    break;
                case "text":
                    At(frame, () => { foreach (var r in arg.EnumerateRunes()) feed.Text((uint)r.Value, 0); });
                    break;
                case "burst":
                {
                    // N clicks (down and up) delivered together before one frame, as a fast
                    // double-click lands at a low frame rate; then held down for a frame and released.
                    var at = Position(arg, out var rest);
                    int n = rest.Length > 0 ? int.Parse(rest[0], CultureInfo.InvariantCulture) : 2;
                    Vector2? burst = null;
                    At(frame, () =>
                    {
                        burst = Resolve(at, frame, "burst");
                        if (burst is not { } point) return;
                        Move(point);
                        for (int i = 0; i < n; i++)
                        {
                            feed.MouseDown(0, 0, Gui(point));
                            if (i < n - 1) feed.MouseUp(0, 0, Gui(point));
                        }
                    });
                    At(frame + 1, () => { if (burst is { } p) feed.MouseUp(0, 0, Gui(p)); });
                    break;
                }
                case "resize":
                {
                    // The window to W×H, as the game's resolution options do (Screen.SetResolution),
                    // windowed unless a mode follows (exclusive, borderless, maximized).
                    var size = Point(arg);
                    var mode = arg.Split(',') is { Length: > 2 } p ? p[2] switch
                    {
                        "exclusive" => FullScreenMode.ExclusiveFullScreen,
                        "borderless" => FullScreenMode.FullScreenWindow,
                        "maximized" => FullScreenMode.MaximizedWindow,
                        "windowed" => FullScreenMode.Windowed,
                        var m => throw new ArgumentException($"Unknown --input resize mode '{m}'"),
                    } : FullScreenMode.Windowed;
                    At(frame, () => Screen.SetResolution((int)size.x, (int)size.y, mode));
                    break;
                }
                // QualitySettings.vSyncCount set as the game's options set it (a running toggle).
                case "vsync": At(frame, () => QualitySettings.vSyncCount = int.Parse(arg)); break;
                // The window minimized or restored, no window activated (Windows; test runs).
                case "minimize": At(frame, () => (PlatformServices.Current as GlfwPlatform)?.ShowMinimizedWithoutFocus(true)); break;
                case "restore": At(frame, () => (PlatformServices.Current as GlfwPlatform)?.ShowMinimizedWithoutFocus(false)); break;
                // The main thread held up for MS milliseconds before the frame, as an autosave or
                // a load hitch holds it (repeats and the presenters' pacing; test runs).
                case "stall": At(frame, () => System.Threading.Thread.Sleep(int.Parse(arg))); break;
                // A full blocking collection before the frame, every managed thread suspended for
                // it (the async camera's display threads keep moving the view; test runs).
                case "gc":
                    At(frame, () =>
                    {
                        long start = System.Diagnostics.Stopwatch.GetTimestamp();
                        System.GC.Collect(2, System.GCCollectionMode.Forced, blocking: true, compacting: true);
                        long end = System.Diagnostics.Stopwatch.GetTimestamp();
                        double f = System.Diagnostics.Stopwatch.Frequency;
                        OniMoono.Engine.EngineLog.Engine(FormattableString.Invariant($"input f{frame} gc: {start / f:0.000} s to {end / f:0.000} s"));
                    });
                    break;
                // The camera flies to X,Y at zoom SIZE (CameraController.SetTargetPos, as a
                // notification's click does), at zoom speed SPEED if given (SetOverrideZoomSpeed;
                // the async camera's tests on slow devices, where the default arrives in a frame).
                case "fly":
                {
                    var v = Array.ConvertAll(arg.Split(','), a => float.Parse(a, CultureInfo.InvariantCulture));
                    At(frame, () =>
                    {
                        var type = HarmonyLib.AccessTools.TypeByName("CameraController");
                        var instance = HarmonyLib.AccessTools.Property(type, "Instance")?.GetValue(null);
                        if (v.Length > 3) HarmonyLib.AccessTools.Method(type, "SetOverrideZoomSpeed", [typeof(float)])?.Invoke(instance, [v[3]]);
                        HarmonyLib.AccessTools.Method(type, "SetTargetPos", [typeof(Vector3), typeof(float), typeof(bool)])
                            ?.Invoke(instance, [new Vector3(v[0], v[1], -100f), v[2], false]);
                    });
                    break;
                }
                // The window asks for the foreground, or a window of this process's own takes it
                // (Windows; the D3D11 plan's M4 desktop runs). No key is sent, the pointer not moved.
                // The window moved to monitor N, windowed, by its own position (test runs).
                case "monitor": At(frame, () => OniMoono.Engine.EngineLog.Engine($"input monitor {arg}: {(PlatformServices.Current as GlfwPlatform)?.MoveToMonitor(int.Parse(arg))}")); break;
                case "focus": At(frame, () => OniMoono.Engine.EngineLog.Engine($"input focus: {(PlatformServices.Current as GlfwPlatform)?.TakeForeground()}")); break;
                case "allowforeground": At(frame, () => OniMoono.Engine.EngineLog.Engine($"input allowforeground: {(PlatformServices.Current as GlfwPlatform)?.AllowAnyForeground()}")); break;
                case "focusother": At(frame, () => OniMoono.Engine.EngineLog.Engine($"input focusother: {(PlatformServices.Current as GlfwPlatform)?.GiveForegroundToOwnWindow()}")); break;
                default: throw new ArgumentException($"Unknown --input action '{parts[1]}'");
            }
        }

        readonly HashSet<KeyCode> held = new();

        /// Event modifiers of the keys the script holds down.
        EventModifiers Modifiers()
        {
            EventModifiers m = 0;
            if (held.Contains(KeyCode.LeftShift) || held.Contains(KeyCode.RightShift)) m |= EventModifiers.Shift;
            if (held.Contains(KeyCode.LeftControl) || held.Contains(KeyCode.RightControl)) m |= EventModifiers.Control;
            if (held.Contains(KeyCode.LeftAlt) || held.Contains(KeyCode.RightAlt)) m |= EventModifiers.Alt;
            return m;
        }

        void At(int frame, Action action)
        {
            if (!byFrame.TryGetValue(frame, out var list)) byFrame[frame] = list = new List<Action>();
            list.Add(action);
        }

        public void Apply(int frame)
        {
            if (byFrame.TryGetValue(frame, out var list))
                foreach (var a in list) a();
        }

        /// The button of a `click`/`press`/`release`: the number after the position (0 left,
        /// 1 right, 2 middle), left when absent.
        static int Button(string[] rest) => rest.Length > 0 ? int.Parse(rest[0], CultureInfo.InvariantCulture) : 0;

        static Vector2 Point(string arg)
        {
            var xy = arg.Split(',');
            return new Vector2(float.Parse(xy[0], CultureInfo.InvariantCulture), float.Parse(xy[1], CultureInfo.InvariantCulture));
        }

        /// A pointer position: a pixel (`X,Y`, top left origin) or a UI element (`@PATH...`),
        /// and the numbers that follow it.
        static object Position(string arg, out string[] rest)
        {
            if (arg.StartsWith('@')) return UiTarget.Parse(arg, out rest);
            var parts = arg.Split(',');
            if (parts.Length < 2) throw new ArgumentException($"--input expects X,Y or @PATH, got '{arg}'");
            rest = parts[2..];
            return Point(arg);
        }

        /// The actions dropped because their UI element could not be pointed at (one line each).
        public readonly List<string> Failures = new();

        /// The pixel a position names at this frame, or null (logged) when its UI element cannot
        /// be pointed at.
        Vector2? Resolve(object position, int frame, string action)
        {
            if (position is Vector2 pixel) return pixel;
            var target = (UiTarget)position;
            var platform = PlatformServices.Current;
            var point = UiTargets.Resolve(target, platform.FramebufferWidth, platform.FramebufferHeight, out var error, out var chosen);
            if (point is { } p)
            {
                OniMoono.Engine.EngineLog.Engine(FormattableString.Invariant($"input f{frame} {action} {target.Text}: {chosen} at {p.x},{p.y}"));
                return p;
            }
            var line = $"ScriptedInputError: f{frame} {action} {target.Text}: {error}; not delivered";
            Failures.Add(line);
            OniMoono.Engine.EngineLog.Engine(line);
            return null;
        }

        static float Height => PlatformServices.Current.FramebufferHeight;

        /// Top-left pixel position → the feed's screen position (origin bottom left).
        void Move(Vector2 topLeft)
        {
            pointer = topLeft;
            feed.MouseMoved(PointerPixels.Screen(topLeft, Height));
        }

        /// Where the script last put the pointer (top-left origin).
        Vector2 pointer;

        /// The GUI position of the pixel the script names (top left origin).
        static Vector2 Gui(Vector2 topLeft) => PointerPixels.Gui(PointerPixels.Screen(topLeft, Height), Height);
    }
}
