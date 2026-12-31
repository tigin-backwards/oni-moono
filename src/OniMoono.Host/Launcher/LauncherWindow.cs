#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using OniMoono.Host.GameTweaks;
using OniMoono.Host.Sandbox;

namespace OniMoono.Host.Launcher
{
    /// The Moono launcher's window (docs/LAUNCHER.md): SDL 3's window and renderer, drawn whole
    /// each frame (Ui, Gfx) in the crash window's onimaxxing skin, light or dark as the system is.
    /// A sidebar of pages (Play, Mods, Sandbox, Graphics, System, then the tweaks'
    /// sections) beside the page. Play closes it and the game starts.
    internal sealed unsafe partial class LauncherWindow : IDisposable
    {
        public enum Outcome { Play, Quit, Failed }

        const float SidebarWidth = 224;
        readonly LauncherModel m;
        readonly nint window, renderer;
        readonly Gfx g;
        readonly Ui ui;
        readonly nint[] cursors = new nint[16];
        nint logo;
        string page = "play";
        bool whatsNew;
        Outcome? outcome;
        float width = 1120, height = 700;
        /// Hover tooltips: the row under the pointer and since when.
        string? tipId;
        long tipSince;
        string? tipText;
        Task<List<MoonoRelease>>? notes;
        string? status;
        long statusUntil;

        /// The launcher's string `name` in the player's language (LauncherText).
        static string L(string name, params object[] args) => LauncherText.T(name, args);

        LauncherWindow(LauncherModel model, nint window, nint renderer, Chrome chrome)
        {
            m = model;
            this.window = window;
            this.renderer = renderer;
            this.chrome = chrome;
            // The caption buttons' hover and press, as Windows tells them: drawn at once.
            if (chrome == Chrome.Windows) WinTitleBar.Changed = Wake;
            g = new Gfx(window, renderer);
            ui = new Ui(g);
            taskbarIcon = new TaskbarIcon(OperatingSystem.IsWindows() ? Sdl.WindowPointer(window, "SDL.window.win32.hwnd") : 0, chrome == Chrome.Windows, m.C.Log);
            LoadLogo();
            // Screen readers (AccessKit): set up while the window is hidden still.
            access = AccessKitAdapter.Create(window, "Moono", Wake, m.C.Log);
        }

        /// The mods' downloads and installs on the taskbar button or the Dock icon.
        readonly TaskbarProgress taskbarProgress = new();
        readonly TaskbarIcon taskbarIcon;
        static readonly string? progressTest = Environment.GetEnvironmentVariable("ONI_LAUNCHER_PROGRESS");

        /// The screen readers' view of the window (null without AccessKit), and the tree each
        /// frame builds for it while one is active.
        readonly AccessKitAdapter? access;
        bool axLogged;
        readonly A11yTree axTree = new();

        /// Wakes the loop's wait (a screen reader's action or its first query, from any thread).
        static void Wake()
        {
            Sdl.Event e = default;
            e.Type = Sdl.EventUser;
            Sdl.PushEvent(&e);
        }

        /// The window's place for AT-SPI (Linux; X11 only knows it).
        void TellWindowBounds()
        {
            if (access == null || OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) return;
            int x, y, w, h, top = 0, left = 0, bottom = 0, right = 0;
            Sdl.GetWindowPosition(window, &x, &y);
            Sdl.GetWindowSize(window, &w, &h);
            Sdl.GetWindowBordersSize(window, &top, &left, &bottom, &right);
            access.WindowBounds(x, y, w, h, top, left, bottom, right);
        }

        /// Shows the launcher until Play or its window closes. Failed (with a log line) when it
        /// can't open: the game starts as without it.
        public static Outcome Run(LauncherModel model)
        {
            if (!Sdl.Load())
            {
                model.C.Log($"launcher: SDL could not be loaded ({Sdl.LoadProblem}); the game starts without it");
                return Outcome.Failed;
            }
            // macOS: no "reopen its windows?" alert after a run that crashed, which held the
            // window before its first frame until someone answered it (the game's own window
            // skips it the same way, GlfwPlatform.MacBundleLaunch).
            if (OperatingSystem.IsMacOS()) OniMoono.Desktop.GlfwPlatform.MacAppDefaults();
            Sdl.Hint("SDL_APP_NAME", "Moono");
            Sdl.Hint("SDL_APP_ID", "oni-moono");
            Sdl.Hint("SDL_VIDEO_ALLOW_SCREENSAVER", "1");
            // The click that brings the window to the front presses what it is on, as in other
            // Windows and Linux programs (macOS' only activate).
            if (!OperatingSystem.IsMacOS()) Sdl.Hint("SDL_MOUSE_FOCUS_CLICKTHROUGH", "1");
            // macOS: a click with Control held is a right click.
            if (OperatingSystem.IsMacOS()) Sdl.Hint("SDL_MAC_CTRL_CLICK_EMULATE_RIGHT_CLICK", "1");
            // --no-focus (test runs): shown without taking the focus.
            if (model.C.Options.NoFocus) Sdl.Hint("SDL_WINDOW_ACTIVATE_WHEN_SHOWN", "0");
            if (Sdl.Init(Sdl.InitVideo) == 0 || Sdl.TtfInit() == 0)
            {
                model.C.Log($"launcher: SDL could not start ({Sdl.Error()}); the game starts without it");
                return Outcome.Failed;
            }
            // Xlib's own handlers would end the launcher when a program pastes from it and closes.
            if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 })
            {
                try { OniMoono.Desktop.X11Errors.Install(); }
                catch (DllNotFoundException) { } // (no libX11: SDL runs on Wayland)
            }
            nint window = 0, renderer = 0;
            try
            {
                fixed (byte* title = Sdl.Utf8("Moono"))
                    window = Sdl.CreateWindow(title, 1120, 700, Sdl.WindowResizable | Sdl.WindowHighPixelDensity | Sdl.WindowHidden);
                if (window == 0) throw new InvalidOperationException("no window: " + Sdl.Error());
                // The title bar the launcher's (TitleStrip), on Windows and macOS. (Windows: the
                // caption's height goes to the client area, and SDL's sizes below count it as
                // before; macOS: the content grows under the title bar, which the sizes add.)
                var chrome = TakeTitleBar(window);
                int extra = chrome == Chrome.Mac ? (int)MacTitleBar.Height : 0;
                // The size in logical units: on Windows window units are pixels, so times the
                // display's scale there (elsewhere they are points already).
                float grow = Grow(window);
                // Where it was when last closed, on a display it fits.
                LauncherState.Read(model.C.PersistentDataPath);
                var skew = Place(window, LauncherState.Window, model.C.Options.Monitor, extra, grow, out var at);
                renderer = Sdl.CreateRenderer(window, null);
                if (renderer == 0) throw new InvalidOperationException("no renderer: " + Sdl.Error());
                Sdl.SetRenderVSync(renderer, 1);
                model.C.Log($"launcher: window open ({Marshal.PtrToStringUTF8((nint)Sdl.GetRendererName(renderer))})");
                using var launcher = new LauncherWindow(model, window, renderer, chrome) { placeSkew = skew, placeAt = at };
                return launcher.Loop();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                model.C.Log($"launcher: failed: {e.GetType().Name}: {e.Message}; the game starts without it");
                return Outcome.Failed;
            }
            finally
            {
                if (renderer != 0) Sdl.DestroyRenderer(renderer);
                // (After AccessKit's subclass went: LauncherWindow.Dispose.)
                WinTitleBar.Remove();
                WinTitleBar.Changed = null;
                if (window != 0) Sdl.DestroyWindow(window);
                Sdl.TtfQuit();
                Sdl.Quit();
            }
        }

        /// Window units a logical unit takes: the display's scale and the text size on Windows, 1
        /// elsewhere.
        static float Grow(nint window)
        {
            int pw, ph, ww, wh;
            Sdl.GetWindowSizeInPixels(window, &pw, &ph);
            Sdl.GetWindowSize(window, &ww, &wh);
            float display = Sdl.GetWindowDisplayScale(window), density = ww > 0 ? (float)pw / ww : 1f;
            return (display > 0.5f && display < 8f ? Math.Max(1f, display / density) : 1f) * SystemTextSize.Scale;
        }

        const float FirstW = 1120, FirstH = 700, LeastW = 900, LeastH = 600;

        /// The window's size and place before it shows: as last time when that monitor is still
        /// there (`-monitor N`, Unity's, 1 the first: when it was on that one), else centered, and
        /// always whole on its display, smaller than the least size where the display is.
        static WindowPlace.Skew Place(nint window, WindowPlace? last, int monitor, int extra, float grow, out (int X, int Y)? placed)
        {
            placed = null;
            // ONI_LAUNCHER_SIZE=WxH (captures at a size, the smallest one included): that size.
            (int W, int H)? asked = Environment.GetEnvironmentVariable("ONI_LAUNCHER_SIZE") is { } size && size.Split('x') is [var sw, var sh]
                && int.TryParse(sw, out var w0) && int.TryParse(sh, out var h0) ? (w0, h0) : null;
            if (asked != null) last = null;
            var areas = Displays(out var ids);
            int was = last != null ? WindowPlace.DisplayOf(areas, last.X, last.Y, 200) : -1, on = monitor > 0 && monitor <= areas.Length ? monitor - 1 : was;
            bool there = was >= 0 && was == on;
            if (on < 0) on = Array.IndexOf(ids, Sdl.GetDisplayForWindow(window));
            if (on < 0 && areas.Length > 0) on = 0;
            // (There first: a display of another scale changes how large the window is.)
            if (on >= 0 && (there || monitor > 0))
            {
                Sdl.SetWindowPosition(window, areas[on].X + 40, areas[on].Y + 40);
                grow = Grow(window);
            }
            float lw = asked?.W ?? Math.Max(LeastW, last?.W ?? FirstW), lh = asked?.H ?? Math.Max(LeastH, last?.H ?? FirstH);
            int w = (int)MathF.Round(lw * grow), h = (int)MathF.Round(lh * grow) + extra, minW = (int)(LeastW * grow), minH = (int)(LeastH * grow) + extra;
            if (on < 0 || asked != null)
            {
                Sdl.SetWindowMinimumSize(window, Math.Min(w, minW), Math.Min(h, minH));
                Sdl.SetWindowSize(window, w, h);
                if (on < 0 || monitor <= 0) return default;
            }
            // (The borders, where known before it shows; X11 only knows them after.)
            int top = 0, left = 0, bottom = 0, right = 0;
            if (Sdl.GetWindowBordersSize(window, &top, &left, &bottom, &right) == 0 && extra == 0) top = 36;
            WindowPlace.Skew skew = default;
            if (WinTitleBar.Hwnd != 0)
            {
                var ask = new WindowPlace.Area(areas[on].X + 40, areas[on].Y + 40, (int)(LeastW * grow), (int)(LeastH * grow));
                Sdl.SetWindowSize(window, ask.W, ask.H);
                Sdl.SetWindowPosition(window, ask.X, ask.Y);
                // (Its corner from Windows: SDL's stays the one asked for until the window shows.)
                var got = Shown(window);
                if (WinTitleBar.Corner() is var (cx, cy)) got = got with { X = cx, Y = cy };
                skew = new(got.X - ask.X, got.Y - ask.Y, got.W - ask.W, got.H - ask.H);
            }
            var at = WindowPlace.Fit(areas[on], skew.Around(new(top, left, bottom, right)), there ? last!.X : null, there ? last!.Y : null, w, h);
            if (asked == null)
            {
                Sdl.SetWindowMinimumSize(window, Math.Min(at.W, minW), Math.Min(at.H, minH));
                Sdl.SetWindowSize(window, at.W, at.H);
            }
            Sdl.SetWindowPosition(window, at.X, at.Y);
            placed = (at.X, at.Y);
            if (last is { Maximized: true }) Sdl.MaximizeWindow(window);
            return skew;
        }

        /// Each display's area without its taskbar, and its id.
        static WindowPlace.Area[] Displays(out uint[] ids)
        {
            int count;
            var displays = Sdl.GetDisplays(&count);
            ids = [];
            if (displays == null) return [];
            var areas = new List<WindowPlace.Area>();
            var known = new List<uint>();
            for (int i = 0; i < count; i++)
            {
                Sdl.Rect r;
                if (Sdl.GetDisplayUsableBounds(displays[i], &r) == 0) continue;
                areas.Add(new(r.X, r.Y, r.W, r.H));
                known.Add(displays[i]);
            }
            Sdl.Free(displays);
            ids = known.ToArray();
            return areas.ToArray();
        }

        /// The window's content as SDL reports it.
        static WindowPlace.Area Shown(nint window)
        {
            int x, y, w, h;
            Sdl.GetWindowPosition(window, &x, &y);
            Sdl.GetWindowSize(window, &w, &h);
            return new(x, y, w, h);
        }

        /// On another display (another scale, less room): the least size there.
        void KeepLeastSize()
        {
            var areas = Displays(out var ids);
            int on = Array.IndexOf(ids, Sdl.GetDisplayForWindow(window));
            if (on < 0) return;
            float grow = Grow(window);
            int extra = chrome == Chrome.Mac ? (int)MacTitleBar.Height : 0;
            Sdl.SetWindowMinimumSize(window, Math.Min((int)(LeastW * grow), areas[on].W), Math.Min((int)(LeastH * grow) + extra, areas[on].H));
        }

        WindowPlace.Skew placeSkew;
        /// Where Place put the window.
        (int X, int Y)? placeAt;
        WindowPlace? place, placeSettled;
        long placeSince;

        /// The window's place as it is now, kept once it has stayed a moment (a window being
        /// maximized has the new size before it says so).
        void WatchPlace()
        {
            if ((Sdl.GetWindowFlags(window) & (Sdl.WindowMaximized | Sdl.WindowMinimized | Sdl.WindowFullscreen)) != 0) { place = null; return; }
            var (x, y, w, h) = placeSkew.Asked(Shown(window));
            float grow = Grow(window);
            var now = new WindowPlace(x, y, w / grow, (h - (chrome == Chrome.Mac ? (int)MacTitleBar.Height : 0)) / grow, false);
            if (now != place) (place, placeSince) = (now, Environment.TickCount64);
            else if (Environment.TickCount64 - placeSince > 300) placeSettled = now;
        }

        /// The place written for the next start, when it changed.
        void SavePlace()
        {
            if (Environment.GetEnvironmentVariable("ONI_LAUNCHER_SIZE") != null) return;
            WatchPlace();
            bool maximized = (Sdl.GetWindowFlags(window) & Sdl.WindowMaximized) != 0;
            var last = maximized ? placeSettled ?? LauncherState.Window : place ?? placeSettled;
            if (last == null || last with { Maximized = maximized } is var next && next == LauncherState.Window) return;
            LauncherState.Window = next;
            LauncherState.Save(m.C.PersistentDataPath);
        }

        void LoadLogo()
        {
            // The app icon's largest picture (Moo.ico holds PNGs).
            try
            {
                using var stream = typeof(LauncherWindow).Assembly.GetManifestResourceStream("launcher/Moo.ico");
                if (stream == null) return;
                var ico = new byte[stream.Length];
                stream.ReadExactly(ico);
                int count = BitConverter.ToUInt16(ico, 4), best = -1, bestSize = 0;
                for (int i = 0; i < count; i++)
                {
                    int w = ico[6 + 16 * i] == 0 ? 256 : ico[6 + 16 * i];
                    if (w > bestSize) { bestSize = w; best = i; }
                }
                if (best < 0) return;
                int size = BitConverter.ToInt32(ico, 6 + 16 * best + 8), offset = BitConverter.ToInt32(ico, 6 + 16 * best + 12);
                logo = g.Image(ico[offset..(offset + size)], out var lw, out var lh);
                using var image = new OniMoono.Engine.StbImage(ico.AsSpan(offset, size), 4);
                fixed (byte* px = image.Pixels)
                {
                    var surface = Sdl.CreateSurfaceFrom(image.Width, image.Height, Sdl.PixelFormatAbgr8888, px, image.Width * 4);
                    if (surface != 0) { Sdl.SetWindowIcon(window, surface); Sdl.DestroySurface(surface); }
                }
            }
            catch (Exception e) when (e is IOException or ArgumentException or IndexOutOfRangeException) { }
        }

        Outcome Loop()
        {
            Saves(); // (read in the background, begun before the window shows)
            Sdl.ShowWindow(window);
            // (X11 shows a window where it was made, whatever it was told since.)
            if (OperatingSystem.IsLinux() && placeAt is var (px, py) && (Sdl.GetWindowFlags(window) & Sdl.WindowMaximized) == 0) Sdl.SetWindowPosition(window, px, py);
            if (!m.C.Options.NoFocus) Sdl.RaiseWindow(window);
            var capture = Environment.GetEnvironmentVariable("ONI_LAUNCHER_CAPTURE");
            if (m.Effective.UpdateCheck) UpdateCheck.Start(m.C.PersistentDataPath, GameVersionCheck.ThisIsBeta, m.C.Log, Install.VersionedStart.UpdatesFrom);
            if (!string.IsNullOrEmpty(capture)) return Capture(capture);
            bool autoplay = Environment.GetEnvironmentVariable("ONI_LAUNCHER_AUTOPLAY") == "1";
            var script = new Queue<string>((Environment.GetEnvironmentVariable("ONI_LAUNCHER_SCRIPT") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (script.Count > 0) capturing = true;
            string? releaseNext = null;
            int frames = 0;
            long frameStart = 0;
            Sdl.Event e;
            while (outcome == null)
            {
                LauncherTrace.On?.BeforeWait();
                // While something moves, or Steam's overlay is open (it draws only when the window
                // presents), a frame is due 16 ms after the last one began, its present's wait for
                // vsync included. (16 ms after the last one ended, frames came every 17 ms or so
                // on Windows, and about one in seven missed its refresh.)
                bool live = ui.Animating || frames < 2 || mods is { Ready: false } || mods?.Steam?.OverlayActive == true;
                int sinceFrame = (int)((System.Diagnostics.Stopwatch.GetTimestamp() - frameStart) * 1000 / System.Diagnostics.Stopwatch.Frequency);
                bool got = Sdl.WaitEventTimeout(&e, live ? Math.Clamp(16 - sinceFrame, 0, 16) : 250) != 0;
                LauncherTrace.On?.Woke(got);
                while (got)
                {
                    LauncherTrace.On?.Event(&e);
                    Handle(ref e);
                    got = Sdl.PollEvent(&e) != 0;
                }
                if (outcome != null) break;
                frameStart = System.Diagnostics.Stopwatch.GetTimestamp();
                if (releaseNext != null) { ui.Released = true; ui.Down = false; releaseNext = null; }
                else if (scriptWait > 0) scriptWait--;
                // (Held while a game data folder move runs, but for waits, a capture of its
                // progress, its Cancel and the window's close: DataStepWhileBusy.)
                else if (frames > 3 && script.Count > 0 && (!DataBusy || DataStepWhileBusy(script.Peek())) && (DataBusy || !Mods.Loading || LauncherTrace.Slowed))
                    RunStep(script.Dequeue(), ref releaseNext);
                Frame();
                if (frames > 2) WatchPlace();
                if (script.Count > 0 || releaseNext != null) ui.Animating = true;
                frames++;
                // Steam and the mods once the window shows (Steam takes a moment to start).
                if (frames == 2 && Environment.GetEnvironmentVariable("ONI_LAUNCHER_STEAM") != "off") Mods.Start();
                // Steam's callbacks, onimaxxing's catalog and the updates, whichever page shows
                // (the script waits for the catalog before its steps).
                // (Not while the game's data folder moves: the mods' model is held still.)
                if (frames > 2 && !DataBusy) Mods.Tick();
                // The mods' downloads and installs on the taskbar button (the Dock icon).
                // (ONI_LAUNCHER_PROGRESS=0.4 or busy: a mod held at that point, for the tests.)
                if (mods != null || progressTest != null)
                {
                    var items = mods?.ProgressItems() ?? [];
                    if (progressTest != null) items.Add(new ProgressItem("test", true, false, progressTest == "busy" ? null
                        : double.TryParse(progressTest, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : null));
                    var (state, fraction) = taskbarProgress.Next(items, Environment.TickCount64);
                    taskbarIcon.Show(state, fraction);
                }
                if (autoplay && frames == 3) PressPlay();
            }
            SavePlace();
            // A version download still running ends here (Versions).
            EndVersions();
            // The game's start-up sync of its Workshop mods, done first (docs/LAUNCHER.md, "Mods").
            // (Then the copies being made and the sync's pass waited for: the game starts after them.)
            if (outcome == Outcome.Play && mods != null)
            {
                mods.Sync("Play");
                mods.WaitForFiles();
            }
            // The save Play goes into (Continue, Load), for the game's start (`--load-save`).
            m.SaveToLoad = outcome == Outcome.Play ? playSave : null;
            return outcome.Value;
        }

        /// One step of ONI_LAUNCHER_SCRIPT (the launcher's tests: `;` between steps): `page:ID`
        /// shows a page (play, mods, sandbox, group:KEY), `click:ID` presses and releases the
        /// widget of that id where it was last drawn (`*…` here and in the steps that take an ID:
        /// the one whose id ends so, as `click:*early-base.sav` for a save whose path the script
        /// can't know), `type:TEXT` types into the focused field (`\s`: a space, as steps are trimmed),
        /// `key:NAME` (ScriptKey: `key:shift+tab`, `key:ctrl+z`, `key:word+backspace`), `hover:ID` puts the pointer
        /// over a widget (no press; an unknown ID takes it off the window), `focus:ID` logs
        /// whether the keyboard's focus is there, `tabto:ID` and `arrowto:ID` press Tab or Down
        /// until it is (logging how many), `wait:N` frames, `wheel:N` turns the wheel N notches where the pointer is (negative: down), `has:ID` logs whether that widget was drawn, `visible:ID` whether it was drawn inside the window, `capture:FILE` writes the
        /// window as PNG, `dblclick:` a selectable text (its id, `sel:…`) selects a word there,
        /// `tripleclick:ID` and `shiftclick:ID` (Shift held), `press:ID` (held down; `dblpress:` as a double click), `move:ID`
        /// (the held pointer there) and `release`, `rightclick:ID` (its menu: `menu:copy`, …), `touch:ID` (a finger held there), `swipe:N` (moved N
        /// units down, negative: up), each with `@X` for X units from the widget's
        /// left; `value:ID` logs a field's text and selection, `clipboard` what the clipboard
        /// holds, `play` and `quit`.
        void RunStep(string step, ref string? releaseNext)
        {
            int colon = step.IndexOf(':');
            var (verb, arg) = colon < 0 ? (step, "") : (step[..colon], step[(colon + 1)..]);
            // `ID@X`: X units from the widget's left (clicks, `press`, `move`).
            float? at = null;
            if (verb is "click" or "dblclick" or "tripleclick" or "shiftclick" or "rightclick" or "dblpress" or "press" or "move" or "touch" && arg.LastIndexOf('@') is var sign and > 0
                && float.TryParse(arg[(sign + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ax))
                (arg, at) = (arg[..sign], ax);
            m.C.Log($"launcher: script {step}");
            // `*…`: the widget drawn last frame whose id ends so.
            if (verb is "click" or "dblclick" or "tripleclick" or "shiftclick" or "rightclick" or "dblpress" or "press" or "move" or "touch" or "value" or "hover" or "has" or "focus" or "tabto" or "arrowto" && arg.StartsWith('*')
                && ui.Boxes.Keys.FirstOrDefault(k => k.EndsWith(arg[1..], StringComparison.Ordinal)) is { } whole) arg = whole;
            switch (verb)
            {
                case "page": page = arg; break;
                case "wait": scriptWait = int.TryParse(arg, out var n) ? n : 60; break;
                // The game data folder's picker, as if it gave this folder (LauncherDataFolder).
                case "pick": DataPickForTest(arg); break;
                case "click" or "dblclick" or "tripleclick" or "shiftclick" or "press" or "dblpress":
                    if (ui.Boxes.TryGetValue(arg, out var b))
                    {
                        // (A click's point: the widget's middle; `@X` X units from its left; a
                        // double click's 20 units in.)
                        float px = at ?? (verb == "dblclick" ? Math.Min(20, b.W / 2) : b.W / 2);
                        (ui.MouseX, ui.MouseY) = (b.X + px, b.Y + b.H / 2);
                        (ui.Touch, ui.Down, ui.Pressed) = (false, true, true);
                        ui.Clicks = verb switch { "dblclick" or "dblpress" => 2, "tripleclick" => 3, _ => 1 };
                        ui.PressMod = verb == "shiftclick" ? Sdl.ModShift : (ushort)0;
                        if (verb is not ("press" or "dblpress")) releaseNext = arg;
                    }
                    else m.C.Log($"launcher: script: no widget {arg} on this page");
                    break;
                case "rightclick":
                    if (ui.Boxes.TryGetValue(arg, out var rb))
                    {
                        (ui.MouseX, ui.MouseY) = (rb.X + (at ?? rb.W / 2), rb.Y + Math.Min(rb.H / 2, 12));
                        ui.RightClicked = true;
                    }
                    else m.C.Log($"launcher: script: no widget {arg} on this page");
                    break;
                case "move":
                    if (ui.Boxes.TryGetValue(arg, out var mb)) (ui.MouseX, ui.MouseY) = (mb.X + (at ?? mb.W / 2), mb.Y + mb.H / 2);
                    break;
                case "release": ui.Down = false; ui.Released = true; break;
                case "value":
                    if (ui.FieldState(arg) is { } f)
                        m.C.Log($"launcher: script value {arg}: [{f.Text}] selection {Math.Min(f.Anchor, f.Caret)}-{Math.Max(f.Anchor, f.Caret)} caret {f.Caret} scrolled {(f.Scroll > 0 ? "yes" : "no")}");
                    else m.C.Log($"launcher: script value {arg}: no field");
                    break;
                case "wheel": ui.Wheel = float.TryParse(arg, System.Globalization.CultureInfo.InvariantCulture, out var notches) ? notches : -1; break;
                case "clipboard": m.C.Log($"launcher: script clipboard: {Sdl.Clipboard()}"); break;
                case "has": m.C.Log($"launcher: script has {arg}: {(ui.Boxes.ContainsKey(arg) ? "yes" : "no")}"); break;
                case "visible":
                    m.C.Log($"launcher: script visible {arg}: {(ui.Boxes.TryGetValue(arg, out var vb) && vb.Y >= 0 && vb.Bottom <= height && vb.X >= 0 && vb.Right <= width ? "yes" : "no")}");
                    break;
                case "type": ui.Typed.Append(arg.Replace("\\s", " ")); break;
                case "drop": Dropped(arg.Split('|')); break;
                // A finger on a widget (`release` lifts it), and moved N units down (negative: up).
                case "touch":
                    if (ui.Boxes.TryGetValue(arg, out var tb))
                    {
                        (ui.MouseX, ui.MouseY) = (tb.X + (at ?? tb.W / 2), tb.Y + tb.H / 2);
                        (ui.Touch, ui.Down, ui.Pressed, ui.Clicks, ui.PressMod) = (true, true, true, 1, 0);
                    }
                    else m.C.Log($"launcher: script: no widget {arg} on this page");
                    break;
                case "back": historyStep = -1; break;
                case "forward": historyStep = 1; break;
                case "swipe": ui.MouseY += float.TryParse(arg, System.Globalization.CultureInfo.InvariantCulture, out var by) ? by : 0; break;
                case "key":
                    if (ScriptKey(arg) is { } k && HistoryKey(k.Item1, k.Item2) is var go and not 0) historyStep = go;
                    else if (ScriptKey(arg) is { } key) ui.Keys.Add(key);
                    else m.C.Log($"launcher: script: no key {arg}");
                    break;
                case "hover":
                    if (ui.Boxes.TryGetValue(arg, out var hb)) (ui.MouseX, ui.MouseY) = (hb.X + hb.W / 2, hb.Y + hb.H / 2);
                    else (ui.MouseX, ui.MouseY) = (-1, -1);
                    break;
                case "tabto" or "arrowto":
                {
                    // Tab (or Down) until the keyboard's focus is on the widget.
                    int presses = 0;
                    for (; presses < 400 && ui.KeyFocus != arg; presses++)
                    {
                        ui.Keys.Add((verb == "tabto" ? Sdl.KeyTab : Sdl.KeyDown, 0));
                        Frame(present: false);
                    }
                    m.C.Log($"launcher: script {verb} {arg}: {(ui.KeyFocus == arg ? $"reached after {presses}" : "not reached")}");
                    break;
                }
                case "focus": m.C.Log($"launcher: script focus {arg}: {(ui.KeyFocus == arg ? "yes" : "no (" + (ui.KeyFocus ?? "none") + ")")}"); break;
                case "capture": Frame(present: false); Save(arg); break;
                case "play": PressPlay(); break;
                case "quit": outcome = Outcome.Quit; break;
                // The window's close button (Alt+F4), as Handle takes it.
                case "close": if (!DataHoldQuit()) outcome = Outcome.Quit; break;
            }
        }

        /// A script's key: a name (enter, tab, space, escape, up, down, left, right, home, end,
        /// backspace, delete, a letter) after modifiers: `shift+`, `ctrl+` (the command key: Cmd on
        /// macOS), `word+` (the word key: Option on macOS, Ctrl elsewhere), `alt+`.
        static (uint, ushort)? ScriptKey(string name)
        {
            bool mac = OperatingSystem.IsMacOS();
            ushort mod = 0;
            var parts = name.Split('+');
            foreach (var p in parts[..^1])
                mod |= p switch
                {
                    "shift" => Sdl.ModShift,
                    "ctrl" => mac ? Sdl.ModGui : Sdl.ModCtrl,
                    "word" => mac ? Sdl.ModAlt : Sdl.ModCtrl,
                    "alt" => Sdl.ModAlt,
                    _ => (ushort)0,
                };
            uint? key = parts[^1] switch
            {
                "enter" => Sdl.KeyReturn,
                "tab" => Sdl.KeyTab,
                "space" => Sdl.KeySpace,
                "escape" => Sdl.KeyEscape,
                "up" => Sdl.KeyUp,
                "down" => Sdl.KeyDown,
                "left" => Sdl.KeyLeft,
                "right" => Sdl.KeyRight,
                "home" => Sdl.KeyHome,
                "end" => Sdl.KeyEnd,
                "pageup" => Sdl.KeyPageUp,
                "pagedown" => Sdl.KeyPageDown,
                "menu" => Sdl.KeyMenu,
                "backspace" => Sdl.KeyBackspace,
                "delete" => Sdl.KeyDelete,
                { Length: 1 } l when l[0] is >= 'a' and <= 'z' or >= '0' and <= '9' => l[0],
                _ => null,
            };
            return key is { } k ? (k, mod) : null;
        }

        /// Each page drawn and written to DIR as PNG (ONI_LAUNCHER_CAPTURE: screenshots for the
        /// docs and the specs), then the window closes as if Play was pressed when
        /// ONI_LAUNCHER_AUTOPLAY=1, else as if closed.
        Outcome Capture(string dir)
        {
            // The pages as they are, not where the pointer happens to be.
            capturing = true;
            (ui.MouseX, ui.MouseY) = (-1, -1);
            Directory.CreateDirectory(dir);
            var pages = new List<(string Name, string Page, bool WhatsNew)> { ("play", "play", false), ("whats-new", "play", true), ("mods", "mods", false), ("sandbox", "sandbox", false) };
            foreach (var group in m.Groups) pages.Add(("section-" + group.Key.ToLowerInvariant().Replace('_', '-'), "group:" + group.Key, false));
            Sdl.Event e;
            if (Environment.GetEnvironmentVariable("ONI_LAUNCHER_STEAM") != "off") Mods.Start();
            // The pages as a start shows them once onimaxxing's catalog came (at most 8 s).
            for (long wait = Environment.TickCount64 + 8000; (Mods.Loading || !UpdateCheck.Done) && Environment.TickCount64 < wait;) { Mods.Tick(); System.Threading.Thread.Sleep(50); }
            capturing = true;
            Mods.Tick();
            for (int i = 0; i < 5; i++) { while (Sdl.PollEvent(&e) != 0) Handle(ref e); Frame(); }
            foreach (var (name, p, dialog) in pages)
            {
                page = p;
                whatsNew = dialog;
                if (dialog) notes ??= LoadNotes();
                long until = Environment.TickCount64 + (dialog ? 4000 : p == "mods" ? 6000 : 300);
                do
                {
                    while (Sdl.PollEvent(&e) != 0) Handle(ref e);
                    Frame(present: false);
                    if (dialog && notes is { IsCompleted: true }) break;
                    if (p == "mods" && !Mods.Loading && Environment.TickCount64 > until - 4000) break;
                    System.Threading.Thread.Sleep(16);
                } while (Environment.TickCount64 < until && (dialog || p == "mods"));
                Frame(present: false);
                Save(Path.Combine(dir, name + ".png"));
                Sdl.RenderPresent(renderer);
            }
            return Environment.GetEnvironmentVariable("ONI_LAUNCHER_AUTOPLAY") == "1" ? Outcome.Play : Outcome.Quit;
        }

        void Save(string path)
        {
            var surface = ReadPixels(renderer, null);
            if (surface == 0) { m.C.Log($"launcher: capture failed: {Sdl.Error()}"); return; }
            var file = Sdl.Utf8(path);
            fixed (byte* f = file)
            {
                if (SavePng != null) SavePng(surface, f);
            }
            Sdl.DestroySurface(surface);
        }

        static delegate* unmanaged<nint, Sdl.Rect*, nint> readPixels;
        static delegate* unmanaged<nint, byte*, byte> savePng;
        static delegate* unmanaged<nint, Sdl.Rect*, nint> ReadPixels => readPixels != null ? readPixels
            : readPixels = (delegate* unmanaged<nint, Sdl.Rect*, nint>)NativeLibrary.GetExport(NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, SdlName)), "SDL_RenderReadPixels");
        static delegate* unmanaged<nint, byte*, byte> SavePng
        {
            get
            {
                if (savePng != null) return savePng;
                var lib = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, SdlName));
                return savePng = NativeLibrary.TryGetExport(lib, "SDL_SavePNG", out var f) ? (delegate* unmanaged<nint, byte*, byte>)f
                    : (delegate* unmanaged<nint, byte*, byte>)NativeLibrary.GetExport(lib, "SDL_SaveBMP");
            }
        }
        static string SdlName => OperatingSystem.IsWindows() ? "SDL3.dll" : OperatingSystem.IsMacOS() ? "libSDL3.0.dylib" : "libSDL3.so.0";

        /// The files of the drop under way.
        readonly List<string> drop = new();

        void Handle(ref Sdl.Event e)
        {
            fixed (Sdl.Event* p = &e)
            {
                byte* b = (byte*)p;
                switch (e.Type)
                {
                    case Sdl.EventQuit:
                    case Sdl.EventWindowCloseRequested:
                        // (During a game data folder move: canceled first, closed when undone.)
                        if (!DataHoldQuit()) outcome = Outcome.Quit;
                        break;
                    case Sdl.EventMouseMotion when capturing:
                        break;
                    case Sdl.EventMouseMotion:
                        ui.MouseX = *(float*)(b + 28) * pointScale;
                        ui.MouseY = *(float*)(b + 32) * pointScale;
                        break;
                    case Sdl.EventMouseButtonDown:
                    case Sdl.EventMouseButtonUp:
                        // (The right button's menu opens as it comes up.)
                        if (b[24] == 3 && b[25] == 0 && !ui.Down)
                        {
                            (ui.MouseX, ui.MouseY) = (*(float*)(b + 28) * pointScale, *(float*)(b + 32) * pointScale);
                            ui.RightClicked = true;
                        }
                        // (The side buttons, as they come up: Back and Forward.)
                        if (b[24] is 4 or 5 && b[25] == 0 && !ui.Down) historyStep = b[24] == 4 ? -1 : 1;
                        if (b[24] != 1) break;
                        ui.MouseX = *(float*)(b + 28) * pointScale;
                        ui.MouseY = *(float*)(b + 32) * pointScale;
                        bool down = b[25] != 0;
                        if (down) { ui.Touch = *(uint*)(b + 20) == Sdl.TouchMouse; ui.Down = true; ui.Pressed = true; ui.Clicks = b[26]; ui.PressMod = Sdl.GetModState(); }
                        else { ui.Down = false; ui.Released = true; }
                        break;
                    case Sdl.EventMouseWheel:
                        ui.Wheel += *(float*)(b + 28);
                        break;
                    case Sdl.EventWindowMouseLeave:
                        ui.MouseX = ui.MouseY = -1;
                        break;
                    case Sdl.EventWindowFocusGained or Sdl.EventWindowFocusLost:
                        windowFocused = e.Type == Sdl.EventWindowFocusGained;
                        access?.WindowFocus(windowFocused);
                        if (!windowFocused) ui.CloseMenu();
                        // Back from a browser or Steam: Workshop subscriptions made there show
                        // (docs/LAUNCHER.md, "Mods").
                        if (e.Type == Sdl.EventWindowFocusGained) mods?.FocusGained();
                        break;
                    case Sdl.EventWindowDisplayScaleChanged:
                        KeepLeastSize();
                        break;
                    case Sdl.EventWindowShown or Sdl.EventWindowMoved or Sdl.EventWindowResized:
                        TellWindowBounds();
                        break;
                    case Sdl.EventKeyDown:
                    {
                        // (A key held down presses once: a switch doesn't flip on and off, and the
                        // Enter that closed a dialog doesn't press Play.)
                        uint pressedKey = *(uint*)(b + 28);
                        if (HistoryKey(pressedKey, *(ushort*)(b + 32)) is var step and not 0)
                        {
                            historyStep = step;
                            break;
                        }
                        if (b[37] == 0 || pressedKey is not (Sdl.KeyReturn or Sdl.KeyKpEnter or Sdl.KeySpace or Sdl.KeyEscape or Sdl.KeyMenu or Sdl.KeyF10)) ui.Keys.Add((pressedKey, *(ushort*)(b + 32)));
                    }
                    break;
                    case Sdl.EventTextInput:
                        if (*(nint*)(b + 24) is var text and not 0) ui.Typed.Append(Marshal.PtrToStringUTF8(text));
                        ui.Composition = "";
                        break;
                    case Sdl.EventTextEditing:
                    {
                        // An input method's composition (SDL_TextEditingEvent: its text, and the
                        // cursor's start in characters): shown at the field's caret until it commits.
                        var composing = *(nint*)(b + 24) is var c and not 0 ? Marshal.PtrToStringUTF8(c) ?? "" : "";
                        ui.Composition = composing;
                        int start = *(int*)(b + 32);
                        ui.CompositionCursor = start < 0 ? composing.Length : A11yTree.CharToIndex(composing, start);
                        break;
                    }
                    // Mods' zips and folders dropped on the window: Add mod opens them, all of a
                    // drop together (an event each, then the drop's end).
                    case Sdl.EventDropFile:
                        if (Sdl.DroppedPath(p) is { Length: > 0 } path) drop.Add(path);
                        break;
                    case Sdl.EventDropComplete:
                        if (drop.Count > 0) Dropped(drop.ToArray());
                        drop.Clear();
                        break;
                }
            }
        }

        bool textInput;
        /// The text input area last given to SDL (x, y, w, h, cursor).
        (int, int, int, int, int) textArea;
        /// The page the text selection was made on.
        string? selectionPage;
        bool selectionDialog;
        /// Whether a dialog was open last frame, and what had the keyboard's focus before it.
        bool focusDialog;
        /// The dialog last drawn (OpenDialog).
        string? openDialog;
        string? focusBefore;
        /// The text size the window was last drawn at (SystemTextSize).
        float textSize = 1;
        /// Window units to logical units (Frame).
        float pointScale = 1f;
        /// The test script's `wait:N`: frames left before its next step.
        int scriptWait;
        /// Drawing the pages for ONI_LAUNCHER_CAPTURE: the pointer is left out.
        bool capturing;
        /// What the palette was made for: dark, and the system's contrast setting.
        (bool Dark, SystemContrast.Setting Contrast) themeOf = (true, default);

        /// The dialog over the page, by name (the game data folder's: its step too), or null.
        string? OpenDialog() => loadPicker ? "load" : versionsOpen ? "versions" : whatsNew ? "whats-new" : rollBack != null ? "roll-back" : deleteKept != null ? "delete-kept"
            : modSettings != null ? "mod-settings" : leaveManual != null ? "leave-manual" : dataStep != null ? "data:" + dataStep : lowerTo != null ? "lower" : null;

        /// What has the keyboard as a dialog opens: its main button; Cancel where the main one
        /// deletes or lowers the sandbox, the search in Load. Null: work in progress, whose one
        /// button is Cancel.
        string? MainButton(string dialog) => dialog switch
        {
            // (Opened by the keyboard: the version playing.)
            "versions" => versionChosen != null && ui.KeyboardUsed ? "version:" + versionChosen : "versions-close",
            "load" => "load-search",
            "whats-new" => "close-notes",
            "roll-back" => "roll-back-yes",
            "delete-kept" => "delete-kept-no",
            "mod-settings" => "*",
            "leave-manual" => "leave-manual-yes",
            "lower" => "lower-no",
            "data:delete" => "data-delete-no",
            "data:confirm" or "data:has-data" or "data:switch" or "data:use" => "data-yes",
            "data:checking" or "data:moving" => null,
            _ => dialog.StartsWith("data:", StringComparison.Ordinal) ? "data-close" : null,
        };

        void Frame(bool present = true)
        {
            if (present) LauncherTrace.On?.BeginFrame(g);
            int pw, ph, ww, wh;
            Sdl.GetWindowSizeInPixels(window, &pw, &ph);
            Sdl.GetWindowSize(window, &ww, &wh);
            // The display's scale (Windows' 150 %, a Retina screen's 2): the logical units are
            // the pixels over it. The pointer comes in window units (points on macOS and
            // Wayland, pixels on Windows): over pointScale.
            float density = ww > 0 ? (float)pw / ww : 1f, display = Sdl.GetWindowDisplayScale(window);
            if (!(display > 0.5f && display < 8f)) display = density;
            // ONI_LAUNCHER_SCALE=1.25 (captures at a scale this display doesn't have).
            if (float.TryParse(Environment.GetEnvironmentVariable("ONI_LAUNCHER_SCALE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var forced) && forced is > 0.5f and < 8f)
                display = forced * density;
            // Windows' text size: everything larger, as far as the pages still fit the window (a
            // display too small for it).
            float text = SystemTextSize.Scale;
            if (text != textSize)
            {
                textSize = text;
                m.C.Log(FormattableString.Invariant($"launcher: Windows' text size is {text * 100:0} %"));
                KeepLeastSize();
            }
            if (text > 1)
                display *= Math.Clamp(Math.Min(pw / LeastW, (ph - (chrome == Chrome.Mac ? MacTitleBar.Height * density : 0)) / LeastH) / display, 1, text);
            g.Rescale(display);
            pointScale = density / display;
            width = pw / display;
            height = ph / display;
            var theme = Environment.GetEnvironmentVariable("ONI_LAUNCHER_THEME");
            bool dark = theme == "light" ? false : theme == "dark" || Sdl.GetSystemTheme() != Sdl.ThemeLight;
            // Windows' contrast theme or the system's Increase contrast (SystemContrast).
            var contrast = SystemContrast.Read();
            if ((dark, contrast) != themeOf)
            {
                themeOf = (dark, contrast);
                g.T = contrast.Colors is { } colors ? Theme.FromSystem(colors) : Theme.For(dark, contrast.Increase);
                if (contrast != default) m.C.Log(contrast.Colors != null ? "launcher: Windows' contrast theme is on (the system's colors)" : "launcher: the system's increased contrast is on");
            }
            // A screen reader's actions on the last tree, then this frame's tree while one is
            // active (nothing is built otherwise).
            if (access != null)
            {
                while (access.TryAction(out var action))
                {
                    if (LauncherTrace.On != null) m.C.Log($"launcher: trace screen-reader action {action.Action} on {action.Key}");
                    ui.RunAction(action);
                }
                ui.Ax = access.Active ? axTree : null;
                if (access.Active != axLogged)
                {
                    axLogged = access.Active;
                    m.C.Log(axLogged ? "launcher: a screen reader is on (the window's tree is built)" : "launcher: the screen reader went (no tree)");
                }
                ui.Ax?.Begin(width, height, display);
            }
            StepHistory();
            // (Gone to another page from anywhere: the search is over.)
            if (page != "search") search = "";
            ui.BeginFrame();
            ui.ReachTop = Top;
            if (chrome == Chrome.Mac) MacTitleBar.Keep();
            g.Clear(g.T.Window);
            // The game data folder's check, move and delete taken in (LauncherDataFolder), with
            // or without its dialog.
            DataTick();
            // Under a dialog nothing takes the pointer or the keys.
            var (mx, my, pressed, released, wheel) = (ui.MouseX, ui.MouseY, ui.Pressed, ui.Released, ui.Wheel);
            var keys = ui.Keys.ToList();
            string? open = OpenDialog();
            bool dialog = open != null;
            if (dialog)
            {
                (ui.MouseX, ui.MouseY, ui.Pressed, ui.Released, ui.Wheel) = (-1, -1, false, false, 0);
                ui.Keys.Clear();
            }
            // The keyboard's focus goes back to where it was before the dialog.
            if (dialog != focusDialog)
            {
                if (dialog) focusBefore = ui.KeyFocus;
                else ui.KeyFocus = focusBefore;
                focusDialog = dialog;
            }
            // A dialog just opened takes the keyboard: Enter presses its main button.
            if (open != openDialog) (openDialog, ui.Wants) = (open, open == null ? null : MainButton(open));
            ui.Inert = dialog;
            // Another page, or a dialog opened or closed: the selection goes.
            if (page != selectionPage || dialog != selectionDialog) { ui.ClearSelection(); (selectionPage, selectionDialog) = (page, dialog); }
            ui.Part = "sidebar";
            Sidebar();
            ui.Part = "page";
            var main = new Box(SidebarWidth, 0, width - SidebarWidth, height);
            g.PushClip(main);
            if (page == "play") PlayPage(main);
            else if (page == "mods") ModsPage(main);
            else if (page == "sandbox") SandboxPage(main);
            else if (page == "search") SearchPage(main);
            else if (page.StartsWith("group:", StringComparison.Ordinal)) GroupPage(main, page[6..]);
            g.PopClip();
            ui.Inert = false;
            if (dialog)
            {
                ui.Part = "dialog";
                (ui.MouseX, ui.MouseY, ui.Pressed, ui.Released, ui.Wheel) = (mx, my, pressed, released, wheel);
                ui.Keys.AddRange(keys);
                // Modal for screen readers too: the page is left out of the tree (Ui.Inert).
                ui.Group("dialog", AxRole.Dialog, new Box(0, 0, width, height));
                if (loadPicker) LoadDialog();
                else if (versionsOpen) VersionsDialog();
                else if (whatsNew) WhatsNewDialog();
                else if (rollBack != null) RollBackDialog();
                else if (deleteKept != null) DeleteKeptDialog();
                else if (modSettings != null) ModSettingsDialog();
                else if (leaveManual != null) LeaveManualDialog();
                else if (dataStep != null) DataDialog();
                else LowerDialog();
                ui.EndGroup();
            }
            // (A cut text's whole, unless what it is on has a tooltip.)
            if (ui.CutTip is { } cut && ui.Hot == null) Tip(cut.Id, cut.Text);
            Tooltip();
            if (status != null && Environment.TickCount64 < statusUntil) Toast(status);
            TitleStrip(display);
            ui.ContextMenu(width, height, dialog ? "dialog" : null);
            if (ui.Editing != textInput)
            {
                textInput = ui.Editing;
                if (textInput) Sdl.StartTextInput(window); else Sdl.StopTextInput(window);
                textArea = default;
            }
            // The input method's candidates under the focused field's caret (in window units).
            if (textInput && ui.TextArea is { } area)
            {
                var r = new Sdl.Rect { X = (int)(area.Field.X / pointScale), Y = (int)(area.Field.Y / pointScale), W = (int)(area.Field.W / pointScale), H = (int)(area.Field.H / pointScale) };
                int cursor = (int)(area.Cursor / pointScale);
                if ((r.X, r.Y, r.W, r.H, cursor) != textArea)
                {
                    textArea = (r.X, r.Y, r.W, r.H, cursor);
                    Sdl.SetTextInputArea(window, &r, cursor);
                }
            }
            SetCursor(ui.Cursor);
            LogTextProblems();
            KeepHistory();
            // The tree's focus is the keyboard's (the window when nothing has it).
            string axFocus = ui.MenuFocus ?? ui.KeyFocus ?? ui.Focus ?? "";
            LauncherTrace.Moves((page, selectedMod, dialog, width, height), ui.Boxes, m.C.Log);
            ui.EndFrame();
            g.EndFrame();
            if (ui.Ax is { } tree) access!.Publish(tree.Nodes, tree.Finish(axFocus), display);
            if (!present) return;
            LauncherTrace.On?.Built();
            Sdl.RenderPresent(renderer);
            LauncherTrace.On?.Presented(page, g, m.C.Log);
            // This version has started: the previous one goes.
            Install.VersionedStart.Started(m.C.Log);
        }

        readonly HashSet<string> loggedText = new(StringComparer.Ordinal);

        /// A button whose label was cut, and a string the language's .po lacks: a log line each,
        /// once (scripts/check-launcher.sh looks for them in other languages).
        void LogTextProblems()
        {
            foreach (var id in ui.Overflows)
                if (loggedText.Add("overflow:" + id)) m.C.Log($"launcher: text: {id}'s label doesn't fit");
            lock (LauncherText.Missing)
                foreach (var key in LauncherText.Missing)
                    if (loggedText.Add("missing:" + key)) m.C.Log($"launcher: text: no {LauncherText.Code} translation of {key}");
        }

        void SetCursor(int shape)
        {
            if (cursors[shape] == 0) cursors[shape] = Sdl.CreateSystemCursor(shape);
            Sdl.SetCursor(cursors[shape]);
        }

        void Toast(string text)
        {
            // (Long ones wrap: an error's file and reason.)
            float wrap = Math.Min(560, width - SidebarWidth - 72);
            var (w, h) = g.Measure(text, Face.Regular, 13, wrap);
            var b = new Box(SidebarWidth + (width - SidebarWidth - w - 32) / 2, height - h - 40, w + 32, h + 16);
            // Read out as it shows (a live status).
            ui.Mark("toast", AxRole.Status, box: b);
            ui.Boxes["toast"] = b;
            // Stays while the pointer is on it.
            if (b.Contains(ui.MouseX, ui.MouseY)) statusUntil = Math.Max(statusUntil, Environment.TickCount64 + 1500);
            g.Fill(b, g.T.Primary, 8);
            g.Text(text, b.X + 16, b.Y + 8, Face.Regular, 13, g.T.PrimaryText, wrap);
            ui.Animating = true;
        }

        void Say(string text) => (status, statusUntil) = (text, Environment.TickCount64 + 4000);

        /// What went wrong, or why something can't be done now: up long enough to read all of it.
        void SayProblem(string text) => (status, statusUntil) = (text, Environment.TickCount64 + Math.Max(10_000, 90L * text.Length));

        /// A link to a web page: a press opens it, a right click copies its address.
        void PageLink(string id, float x, float y, string text, string address, float size = 13, Rgba? color = null, Face face = Face.Regular)
        {
            if (ui.Link(id, x, y, text, size, color, face, address)) Sdl.Open(address);
        }

        // ----- The sidebar -----

        void Sidebar()
        {
            var t = g.T;
            var side = new Box(0, 0, SidebarWidth, height);
            g.Fill(side, t.Sidebar);
            g.Fill(new Box(SidebarWidth - 1, 0, 1, height), t.Border.Over(t.Sidebar));
            // The icon and the name: the title bar's strip has them, when it is the launcher's.
            float y = Top + 8;
            if (Top == 0)
            {
                if (logo != 0) g.Picture(logo, new Box(18, 18, 40, 40));
                var (_, th) = g.Measure("Moono", Face.SemiBold, 22);
                ui.SelectableText("sel:sidebar-name", "Moono", 66, 18 + (40 - th) / 2, Face.SemiBold, 22, t.Text);
                y = 72;
            }
            y = SearchBox(y);
            // The pages as tabs for screen readers (the options' and the tweaks' sections).
            ui.Group("nav", AxRole.TabList, new Box(0, y, SidebarWidth, height - y - 60));
            y = Item(y, "play", L("PLAY"), null, 15, 36);
            y = Item(y, "mods", L("MODS"), ModsSummary(), 15, 36);
            y = Item(y, "sandbox", L("SANDBOX"), m.PolicyProblem == null ? LevelName(m.SandboxLevel) : null, 15, 36);
            foreach (var group in m.Groups.Where(GameTweakNames.IsOptions))
                y = Item(y, "group:" + group.Key, GroupTitle(group), null, 15, 36, m.RowsOf(group).Any(m.Changed));
            ui.EndGroup();
            y += 10;
            ui.SelectableText("sel:sidebar-tweaks", L("TWEAKS"), 22, y, Face.SemiBold, 12, t.Muted);
            y += 22;
            ui.Group("nav-tweaks", AxRole.TabList, new Box(0, y, SidebarWidth, height - y - 60), L("TWEAKS"));
            foreach (var group in m.Groups.Where(gr => !GameTweakNames.IsOptions(gr)))
                y = Item(y, "group:" + group.Key, GroupTitle(group), null, 14, 30, m.RowsOf(group).Any(m.Changed));
            ui.EndGroup();
            // The version (its release page) and the game's build, at the bottom.
            float by = height - 52;
            var version = m.Tag != null ? (UpdateCheck.Version(m.Tag) ?? m.Tag) : m.VersionLabel.Replace("Moono ", "");
            var releasePage = m.Tag != null ? $"https://github.com/tigin-backwards/oni-moono/releases/tag/{m.Tag}" : "https://github.com/tigin-backwards/oni-moono/releases";
            PageLink("version", 22, by, version, releasePage, 12, t.Muted, Face.Mono);
            if (m.GameBuild is { } build) ui.SelectableText("sel:sidebar-build", L("GAME_BUILD", build), 22, by + 20, Face.Regular, 12, t.Muted);
        }

        /// A section's name: the catalog's, translated (the launcher's own English for Graphics).
        static string GroupTitle(TweakGroup group) => group == GameTweakNames.Graphics && LauncherText.Code.Length == 0 ? L("GRAPHICS_AND_OVERLAYS")
            : LauncherText.Tweak(TweakStrings.GroupKey(group), group.Title);

        /// `changed`: a section with a row off its default, marked at its right.
        float Item(float y, string id, string label, string? right, float size, float h, bool changed = false)
        {
            var b = new Box(12, y, SidebarWidth - 24, h);
            bool selected = page == id;
            if (ui.Clicked("nav:" + id, b, group: "nav")) Go(id);
            ui.Mark("nav:" + id, AxRole.Tab, label: label, selected: selected, description: changed ? ChangedText : null);
            var look = UiRules.LookFor(true, ui.Hot == "nav:" + id, ui.Held("nav:" + id));
            if (selected || look == UiRules.Look.Pressed) g.Fill(b, g.T.Selected, 6);
            else if (look == UiRules.Look.Hover) g.Fill(b, g.T.Hover, 6);
            var face = selected ? Face.SemiBold : Face.Medium;
            float lh = g.LineHeight(face, size);
            // The text at the right: two sizes smaller when the two don't fit side by side (a
            // longer translation), then cut where it would reach the label, which stays whole.
            float labelW = g.Measure(label, face, size).W + (id.StartsWith("group:") && !id.StartsWith("group:OPTIONS") ? 0 : 30), rsize = size;
            if (right != null && g.Measure(right, Face.Regular, size).W + labelW + 28 > b.W) rsize = size - 2;
            float rw = right != null ? Math.Min(g.Measure(right, Face.Regular, rsize).W, Math.Max(48, b.W - 28 - labelW)) : changed ? 7 : 0;
            if (right != null) right = g.Fit(right, Face.Regular, rsize, rw);
            float lx = b.X + 10;
            if (NavIcon(id, b.X + 11, y + h / 2, selected ? g.T.Text : g.T.Muted)) lx += 30;
            g.Text(g.Fit(label, face, size, b.Right - 10 - lx - (rw > 0 ? rw + 8 : 0)), lx, y + (h - lh) / 2, face, size, selected ? g.T.Text : g.T.Text2);
            if (changed) ChangedDot(b.Right - 17, y + h / 2);
            if (right != null) g.Text(right, b.Right - 10 - rw, y + (h - g.LineHeight(Face.Regular, rsize)) / 2, Face.Regular, rsize, g.T.Muted);
            return y + h + 2;
        }

        /// A main page's icon, 18 units wide from `x` around `cy`, in the check mark's line; false
        /// for a page without one (the tweaks' sections).
        bool NavIcon(string id, float x, float cy, Rgba c)
        {
            const float line = 1.6f;
            void Line(params (float X, float Y)[] points)
            {
                for (int i = 0; i < points.Length; i++) points[i] = (x + points[i].X, cy - 9 + points[i].Y);
                g.Stroke(points, line, c);
            }
            switch (id)
            {
                case "play":
                    Line((5, 3), (14.5f, 9), (5, 15), (5, 3));
                    return true;
                case "mods": // a crate
                    Line((9, 1.8f), (15.5f, 5.4f), (15.5f, 12.6f), (9, 16.2f), (2.5f, 12.6f), (2.5f, 5.4f), (9, 1.8f));
                    Line((2.5f, 5.4f), (9, 9), (15.5f, 5.4f));
                    Line((9, 9), (9, 16.2f));
                    return true;
                case "sandbox": // a shield
                    Line((9, 1.8f), (15, 4), (15, 9), (13.2f, 12.8f), (9, 16.2f), (4.8f, 12.8f), (3, 9), (3, 4), (9, 1.8f));
                    return true;
                default:
                    if (id == "group:" + GameTweakNames.OptionsSystem.Key) // sliders
                    {
                        Line((2, 5), (9, 5));
                        Line((14, 5), (16, 5));
                        Line((2, 13), (4, 13));
                        Line((9, 13), (16, 13));
                        g.Outline(new Box(x + 9, cy - 6.5f, 5, 5), c, 2.5f, line);
                        g.Outline(new Box(x + 4, cy + 1.5f, 5, 5), c, 2.5f, line);
                        return true;
                    }
                    if (!id.StartsWith("group:OPTIONS", StringComparison.Ordinal)) return false;
                    // Graphics: a screen on its stand.
                    Line((2, 2.5f), (16, 2.5f), (16, 12), (2, 12), (2, 2.5f));
                    Line((9, 12), (9, 15.5f));
                    Line((5.5f, 15.5f), (12.5f, 15.5f));
                    return true;
            }
        }

        // ----- Pages -----

        /// A page's title, selectable as its other read-only text is.
        void Heading(string id, float x, float y, string title) => ui.SelectableText(id, title, x, y, Face.SemiBold, 28, g.T.Text);

        void PlayPage(Box main)
        {
            var t = g.T;
            float x = main.X + 36, y = PageTop;
            // Play (the main menu) is always the page's primary action, first, as on the game's own
            // menu; then Continue (the save the main menu's Resume would load) and Load… (the colony
            // picker). Enter presses Play, unless the keyboard's focus is on something else.
            var resume = ContinueSave();
            // The colony's own picture as the page, where it has one. A contrast theme or more
            // contrast asked for: the card, with no text over a picture.
            bool pictures = !t.HighContrast && themeOf.Contrast == default, hero = resume?.Picture != null && pictures;
            var cards = Cards().ToList();
            if (hero) y = ColonyHero(main, resume!, cards.Count) + 24;
            // (The saves still being read: the picture's place kept, so Play doesn't move under
            // the pointer when it comes.)
            else if (pictures && PictureComing) y = HeroBottom(cards.Count) + 24;
            else
            {
                Heading("sel:play-heading", x, y, "Oxygen Not Included");
                y += 60;
            }
            if (!PlayUpdating(x, y))
            {
                bool enter = !ui.Editing && ui.KeyFocus == null && ui.Key(Sdl.KeyReturn);
                float bx = x;
                float pw = ui.Width(L("PLAY"), 150, 16, Face.SemiBold);
                if (ui.Button("play", new Box(bx, y, pw, 44), L("PLAY"), Ui.ButtonKind.Primary, size: 16, face: Face.SemiBold) || enter)
                {
                    playSave = null;
                    PressPlay();
                }
                if (resume != null && ui.Pointed("play")) Tip("play", L("MAIN_MENU_TIP"));
                bx += pw + 12;
                if (resume != null)
                {
                    float cw = ui.Width(L("CONTINUE"), 132, 16);
                    if (ui.Button("continue", new Box(bx, y, cw, 44), L("CONTINUE"), Ui.ButtonKind.Tonal, size: 16)) Continue(resume);
                    bx += cw + 12;
                }
                if (Saves() is { Count: > 0 })
                    if (ui.Button("load", new Box(bx, y, ui.Width(L("LOAD_BUTTON"), 120, 16), 44), L("LOAD_BUTTON"), Ui.ButtonKind.Tonal, size: 16)) loadPicker = true;
            }
            y += 44 + 20;
            if (resume != null && !hero) y = ContinueCard(x, y, Math.Min(560, main.W - 72), resume) + 20;
            else y += 8;
            foreach (var card in cards)
            {
                var b = new Box(x, y, Math.Min(560, main.W - 72), 64);
                var cid = "card:" + card.Page + card.Title;
                bool click = ui.Clicked(cid, b, group: "cards", radius: 8);
                var look = UiRules.LookFor(true, ui.Hot == cid, ui.Held(cid));
                g.Frame(b, look == UiRules.Look.Normal ? t.Border : t.Control, look switch { UiRules.Look.Hover => t.Hover, UiRules.Look.Pressed => t.Selected, _ => t.Panel }, 8);
                g.Text(g.Fit(card.Title, Face.SemiBold, 16, b.W - 60), b.X + 16, b.Y + 13, Face.SemiBold, 16, card.Warn ? t.Amber : t.Text);
                g.Text(g.Fit(card.Detail, Face.Regular, 13, b.W - 60), b.X + 16, b.Y + 36, Face.Regular, 13, t.Muted);
                g.Text("›", b.Right - 26, b.Y + 20, Face.Regular, 18, t.Muted);
                if (click)
                {
                    page = card.Page.Split(':')[0];
                    if (card.Page.StartsWith("mods:", StringComparison.Ordinal)) modFilter = card.Page[5..];
                }
                y += 74;
            }
            y = ManualLine(x, y + 4);
            // An update or that there is none, What's new and Versions, quiet, at the bottom. (The
            // version is in the sidebar.)
            float ly = height - 44, lw = 0;
            if (VersionLine() is { } line) lw = ui.SelectableText("sel:play-version", line + " · ", x, ly, Face.Regular, 13, t.Muted).W;
            if (ui.Link("whats-new", x + lw, ly, L("WHATS_NEW"), 13, t.Text2))
                OpenNotes();
            // Versions, on an install the updater serves: Update, and a switch to another version.
            if (VersionsAvailable)
            {
                var (ww, _) = g.Measure(L("WHATS_NEW"), Face.Regular, 13);
                var (dotW, _) = ui.SelectableText("sel:play-versions-dot", " · ", x + lw + ww, ly, Face.Regular, 13, t.Muted);
                if (ui.Link("versions", x + lw + ww + dotW, ly, L("VERSIONS"), 13, t.Text2)) OpenVersions();
            }
        }

        void OpenNotes()
        {
            whatsNew = true;
            // (Asked again when the last answer brought none, such as offline.)
            if (notes is null or { IsCompleted: true, Result.Count: 0 }) notes = LoadNotes();
        }

        string? VersionLine()
        {
            if (UpdateCheck.Done && UpdateCheck.Result is { } found) return L("VERSION_OUT", UpdateCheck.Version(found.Tag) ?? found.Tag);
            // (Nothing when the check got no answer, such as offline.)
            if (m.Tag != null && UpdateCheck.Listed != null && m.Effective.UpdateCheck && Install.VersionedStart.UpdatesFrom == null) return L("VERSION_CURRENT");
            return null;
        }

        record Card(string Title, string Detail, string Page, bool Warn);

        /// Only what needs the player: broken mods, mod updates, refused websites (each its page's).
        IEnumerable<Card> Cards()
        {
            foreach (var c in ModCards()) yield return c;
            foreach (var c in SandboxCards()) yield return c;
        }

        /// A section's rows as Reset section or Turn all off found and left them.
        (string Key, List<(TweakInfo Row, int Was, int Now)> Rows)? sectionUndo;

        void GroupPage(Box main, string key)
        {
            var t = g.T;
            var group = GameTweakNames.Groups.First(gr => gr.Key == key);
            var rows = m.RowsOf(group).ToArray();
            float x = main.X + 36, y = PageTop, w = Math.Min(760, main.W - 72);
            Heading("sel:tweaks-heading", x, y, GroupTitle(group));
            // Reset section while a row is off its default; Turn all off in a tweaks' section
            // with a row on.
            bool changed = rows.Any(m.Changed), anyOn = rows.Any(r => r.Choices == null && r.Range == null && m.State(r) is { Locked: false, Value: 1 });
            // The button just pressed is its own Undo until a row changes.
            bool undo = sectionUndo is { } last && last.Key == key && last.Rows.TrueForAll(r => m.State(r.Row).Value == r.Now);
            string? action = undo ? L("UNDO") : changed ? L("RESET_SECTION") : !GameTweakNames.IsOptions(group) && anyOn ? L("TURN_ALL_OFF") : null;
            float aw = action != null ? ui.Width(action, 130) : 0;
            if (action != null && ui.Button("section-action", new Box(x + w - aw, y + 2, aw, 34), action)
                // (Not by the second click of a double click.)
                && !(undo && ui.ActivationKey == 0 && ui.Clicks > 1))
            {
                var changes = undo ? sectionUndo!.Value.Rows.ConvertAll(r => (r.Row, r.Was)) : rows.Where(r => !m.State(r).Locked).Select(r => (r, changed ? m.State(r).Default : r.Choices == null ? 0 : m.State(r).Value)).ToList();
                var was = changes.ConvertAll(c => (c.Item1, Was: m.State(c.Item1).Value));
                if (m.Set(changes) is { } problem) SayProblem(L("COULDNT_SAVE", problem));
                else sectionUndo = undo ? null : (key, was.ConvertAll(r => (r.Item1, r.Was, m.State(r.Item1).Value)));
            }
            y += 48;
            if (group.ChangesGameplay)
            {
                var note = group == GameTweakNames.BugFixes ? TweakUi("BUG_FIXES_NOTE", "These fix bugs in the game, so they change what the original does.")
                    : TweakUi("CHANGES_GAMEPLAY_NOTE", "These trade a little exactness for speed. Most are off by default.");
                y += ui.SelectableText("sel:tweaks-note", note, x, y, Face.Regular, 14, t.Muted, w).H + 12;
            }
            else y += 4;
            var view = new Box(main.X, y, main.W, height - y);
            var folders = group == GameTweakNames.OptionsSystem ? m.Folders : [];
            // System ends with the launcher's own Download through (GitHub mods' mirror), then Folders.
            bool mirror = group == GameTweakNames.OptionsSystem;
            float content = rows.Sum(r => RowHeight(r, TextWidth(r, w))) + (mirror ? mirrorHeight + dataHeight : 0) + FoldersHeight(folders) + 24;
            float scroll = ui.Scroll("page", view, content);
            g.PushClip(view);
            float ry = y - scroll;
            foreach (var row in rows)
            {
                float h = RowHeight(row, TextWidth(row, w));
                Row(new Box(x, ry, w, h), row);
                ry += h;
            }
            if (mirror) { mirrorHeight = MirrorRow(x, ry, w); ry += mirrorHeight; }
            // The game data folder (LauncherDataFolder), at the top of the folders.
            if (mirror) { dataViewTop = view.Y; dataHeight = DataFolderBlock(x, ry, w); ry += dataHeight; }
            if (folders.Count > 0) Folders(x, ry, w, folders);
            g.PopClip();
        }

        float mirrorHeight = 90;

        const float FolderRowHeight = 56, FoldersTop = 62;

        static float FoldersHeight(IReadOnlyList<LauncherFolder> folders) => folders.Count == 0 ? 0 : FoldersTop + folders.Count * FolderRowHeight;

        /// The System page's Folders: each folder's name, its path, and Open (the system's file
        /// manager, as the mod panel's Open folder).
        void Folders(float x, float y, float w, IReadOnlyList<LauncherFolder> folders)
        {
            var t = g.T;
            var heading = L("FOLDERS");
            ui.Group("folders", AxRole.Group, new Box(x, y + 24, w, FoldersHeight(folders) - 24), heading);
            ui.SelectableText("sel:folders-heading", heading, x, y + 24, Face.SemiBold, 16, t.Text);
            y += FoldersTop;
            g.Fill(new Box(x, y - 1, w, 1), t.Border);
            var open = L("OPEN");
            float ow = ui.Width(open, 64, 13), textWidth = w - ow - 16;
            foreach (var f in folders)
            {
                var b = new Box(x, y, w, FolderRowHeight);
                g.Fill(new Box(b.X, b.Bottom - 1, b.W, 1), t.Border);
                ui.CutText("sel:folder-name:" + f.Id, f.Name, textWidth, b.X, b.Y + 9, Face.Medium, 14, t.Text);
                var shown = g.FitMiddle(f.Shown, Face.Mono, 12, textWidth);
                ui.CutText("sel:folder-path:" + f.Id, shown, f.Shown, b.X, b.Y + 31, Face.Mono, 12, t.Muted);
                // The row's hover (the whole path, when cut) after its text, before its button.
                bool hover = ui.Hover("folder:" + f.Id, b);
                if (ui.Button("open:" + f.Id, new Box(b.Right - ow, b.Y + (b.H - 30) / 2, ow, 30), open, size: 13))
                {
                    m.C.Log($"launcher: open folder {f.Id}");
                    Sdl.Open(new Uri(f.Path + Path.DirectorySeparatorChar).AbsoluteUri);
                }
                ui.Mark("open:" + f.Id, label: L("OPEN_NAMED", f.Name), description: f.Shown);
                if (hover && ui.Hot == "folder:" + f.Id && shown != f.Shown) Tip("folder:" + f.Id, f.Shown);
                y += FolderRowHeight;
            }
            ui.EndGroup();
        }

        /// The row's control at its right: the choices' width, or the switch's.
        float ControlWidth(TweakInfo row) => row.Range != null ? NumberW : row.Choices != null ? row.Choices.Sum(c => g.Measure(ChoiceLabel(row, c), Face.Medium, 13).W + 22) + 6 : 36;

        /// What the title, effect and gain wrap in: the row less its control and, on a row that
        /// can't be changed here, the label beside the control that says why.
        float TextWidth(TweakInfo row, float w)
        {
            var why = m.State(row).Why;
            float label = why.Length > 0 && m.State(row).Locked ? g.Measure(why, Face.Regular, 12).W + 16 : 0;
            return Math.Max(200, w - ControlWidth(row) - label - 40);
        }

        float RowHeight(TweakInfo row, float textWidth)
        {
            float h = 14 + g.Measure(TitleOf(row), Face.Medium, 15, textWidth).H + 2 + g.Measure(EffectOf(row), Face.Regular, 13, textWidth).H + 14;
            if (GainOf(row) is { } gain) h += g.Measure(gain, Face.Regular, 12, textWidth).H + 2;
            return Math.Max(h, 64);
        }

        /// A screen label of the in-game Moono Tweaks screen (TweakStrings.Ui) the launcher shares.
        static string TweakUi(string name, string english) => LauncherText.Tweak(TweakStrings.Prefix + "UI." + name, english);
        static string EffectOf(TweakInfo row) => LauncherText.Tweak(TweakStrings.RowKey(row, "EFFECT"), row.Effect);
        static string DetailOf(TweakInfo row) => row.Detail.Length == 0 ? "" : LauncherText.Tweak(TweakStrings.RowKey(row, "DETAIL"), row.Detail);
        static string? GainOf(TweakInfo row) => GameTweakNames.GainText(row) is { } gain ? LauncherText.Tweak(TweakStrings.GainKey(gain.Gain), gain.Text) : null;
        /// A sandbox level's name as the launcher writes it: its Moono Tweaks choice, translated.
        static string LevelName(SandboxLevel level)
        {
            var row = GameTweakNames.Rows.First(r => r.Id == GameTweakNames.SandboxRow);
            var name = SandboxLevels.Name(level);
            return LauncherText.Capital(LauncherText.Tweak(TweakStrings.ChoiceKey(row, name), TweakStrings.ChoiceEnglish(row, name)));
        }

        void Row(Box b, TweakInfo row)
        {
            var t = g.T;
            var (value, byDefault, locked, why) = m.State(row);
            float textWidth = TextWidth(row, b.W);
            g.Fill(new Box(b.X, b.Bottom - 1, b.W, 1), t.Border);
            float y = b.Y + 14;
            var title = TitleOf(row);
            MarkWords(title, b.X, y, Face.Medium, 15, textWidth);
            var (tw, th) = ui.SelectableText("sel:tweak-title:" + row.Id, title, b.X, y, Face.Medium, 15, locked ? t.Muted : t.Text, textWidth);
            bool changed = !locked && value != byDefault;
            if (changed)
            {
                // The dot right after the title, as on the in-game screen; the tooltip says what
                // it means. (After a title that wraps, on its last line.)
                float lineH = g.LineHeight(Face.Medium, 15);
                ChangedDot(b.X + Math.Min(tw, textWidth) + 8, y + th - lineH / 2 + 1);
            }
            y += th + 2;
            // (The line under it only when the title isn't why it was found.)
            if (marking != null && SearchMatch.Rank(marking, title) == 0) MarkWords(EffectOf(row), b.X, y, Face.Regular, 13, textWidth);
            y += ui.SelectableText("sel:effect:" + row.Id, EffectOf(row), b.X, y, Face.Regular, 13, t.Muted, textWidth).H + 2;
            if (GainOf(row) is { } gain) ui.SelectableText("sel:tweak-gain:" + row.Id, gain, b.X, y, Face.Regular, 12, t.Green, textWidth);
            if (locked && why.Length > 0)
            {
                // Beside the control, on its line.
                var (ww, wh) = g.Measure(why, Face.Regular, 12);
                float controlH = row.Choices != null || row.Range != null ? 32 : 28;
                ui.SelectableText("sel:tweak-why:" + row.Id, why, b.Right - ControlWidth(row) - 12 - ww, b.Y + 14 + (controlH - wh) / 2, Face.Regular, 12, t.Muted);
            }
            // The row's hover (its tooltip) after its text, so the text shows the I-beam; before
            // the control, which takes the pointer from it.
            bool hover = ui.Hover("row:" + row.Id, b);
            // The control at the right: a switch, or the choices.
            float cy = b.Y + 14;
            if (row.Choices != null)
            {
                var labels = row.Choices.Select(c => ChoiceLabel(row, c)).ToArray();
                int index = value;
                float sw = ControlWidth(row);
                if (ui.Segments("choice:" + row.Id, new Box(b.Right - sw, cy, sw, 32), labels, ref index, !locked) && m.Set(row, index) is { } problem)
                    SayProblem(L("COULDNT_SAVE", problem));
                ui.Mark("choice:" + row.Id, label: title, description: locked && why.Length > 0 ? why : changed ? ChangedText : null);
            }
            else if (row.Range is { } range)
            {
                var wrong = NumberField(row, range, value, new Box(b.Right - NumberW, cy, NumberW, 32), locked);
                ui.Mark("number:" + row.Id, label: title, description: wrong ?? (locked && why.Length > 0 ? why : changed ? row.Effect + " " + ChangedText : row.Effect));
            }
            else
            {
                bool on = value != 0;
                if (ui.Switch("switch:" + row.Id, b.Right - 36, cy + 4, ref on, !locked) && m.Set(row, on ? 1 : 0) is { } problem)
                    SayProblem(L("COULDNT_SAVE", problem));
                ui.Mark("switch:" + row.Id, label: title, description: locked && why.Length > 0 ? why : changed ? row.Effect + " " + ChangedText : row.Effect);
            }
            if (hover && ui.Hot == "row:" + row.Id || ui.Hot == null && ui.Focused("switch:" + row.Id))
            {
                var last = string.Join("\n", new[]
                {
                    row.LaunchOption.Length > 0 ? TweakUi("LAUNCH_OPTION_LINE", "Launch option: {0}").Replace("{0}", row.LaunchOption, StringComparison.Ordinal) : "",
                    changed ? ChangedText : "",
                }.Where(s => s.Length > 0));
                var tip = string.Join("\n\n", new[] { DetailOf(row), last }.Where(s => s.Length > 0));
                Tip("row:" + row.Id, tip);
            }
        }

        const float NumberW = 104;

        /// The text of the number row being typed in, until the field is left.
        (string Id, string Text)? numberTyped;

        /// A row's number: digits in its range, or an empty field for none (0), saved as they are
        /// typed. What is wrong with the text, shown under the field; leaving it puts the saved
        /// number back.
        string? NumberField(TweakInfo row, (int Min, int Max) range, int value, Box b, bool locked)
        {
            string id = "number:" + row.Id, none = TweakUi("NO_LIMIT", "No limit");
            var written = value == 0 ? "" : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (locked)
            {
                ui.Disabled(id, b);
                g.Frame(b, g.T.Border, g.T.Panel, 7);
                ui.Quiet(true);
                g.Text(g.Fit(value == 0 ? none : written, Face.Regular, 13, b.W - 20), b.X + 10, b.Y + (b.H - g.LineHeight(Face.Regular, 13)) / 2, Face.Regular, 13, g.T.Muted);
                ui.Quiet(false);
                return null;
            }
            if (ui.Focus != id && numberTyped?.Id == id) numberTyped = null;
            var text = numberTyped is { } typed && typed.Id == id ? typed.Text : written;
            if (ui.Field(id, b, ref text, none, out _, size: 13, keep: true))
            {
                numberTyped = (id, text);
                if (SettingsEdit.Number(text, range) is { } number && number != value && m.Set(row, number) is { } problem) SayProblem(L("COULDNT_SAVE", problem));
            }
            if (numberTyped == null || SettingsEdit.Number(text, range) != null) return null;
            var wrong = L("NUMBER_RANGE", range.Min, range.Max);
            ui.SelectableText("sel:number-wrong:" + row.Id, wrong, b.Right - g.Measure(wrong, Face.Regular, 12).W, b.Bottom + 3, Face.Regular, 12, g.T.Amber);
            return wrong;
        }

        static string ChangedText => TweakUi("CHANGED_TIP", "Changed from the default.");

        /// The mark of a row off its default and of a section with one, 7 units wide, from `x`
        /// around `cy`: the in-game Moono Tweaks screen's dot, in the launcher's color for what is
        /// on or chosen (there the game's pink).
        void ChangedDot(float x, float cy) => g.Fill(new Box(x, cy - 3.5f, 7, 7), g.T.Text, 3.5f);

        static string TitleOf(TweakInfo row)
        {
            var title = LauncherText.Tweak(TweakStrings.RowKey(row, "TITLE"), row.Title);
            return row.Id == GameTweakNames.SandboxRow ? title.Replace("{0}", Sandbox.SandboxEngine.Name, StringComparison.Ordinal) : title;
        }
        /// A choice as the launcher writes it: the renderers by their names.
        static string ChoiceLabel(TweakInfo row, string choice) => choice switch
        {
            "opengl" => "OpenGL",
            "d3d11" => "Direct3D 11",
            "vulkan" => "Vulkan",
            "metal" => "Metal",
            _ => LauncherText.Capital(LauncherText.Tweak(TweakStrings.ChoiceKey(row, choice), TweakStrings.ChoiceEnglish(row, choice))),
        };

        void Tip(string id, string text)
        {
            if (text.Length == 0) return;
            if (tipId != id) { tipId = id; tipSince = Environment.TickCount64; }
            tipText = text;
        }

        void Tooltip()
        {
            if (tipId == null || !ui.Pointed(tipId) && ui.CutTip?.Id != tipId && !(ui.Hot == null && tipId.StartsWith("row:", StringComparison.Ordinal) && ui.Focused("switch:" + tipId[4..])) || tipText == null) { tipId = null; return; }
            if (Environment.TickCount64 - tipSince < 450) { ui.Animating = true; return; }
            var t = g.T;
            var (w, h) = g.Measure(tipText, Face.Regular, 13, 340);
            // By the pointer; for the keyboard's focus, under the widget (over it with no room there).
            var (px, py) = (ui.MouseX + 14, ui.MouseY + 18);
            if (ui.Hot == null && ui.CutTip?.Id != tipId && ui.Boxes.TryGetValue(tipId, out var under))
                (px, py) = (under.X, under.Bottom + 6 + h + 28 > height ? under.Y - h - 26 : under.Bottom + 6);
            float x = Math.Min(px, width - w - 32), y = Math.Max(4, Math.Min(py, height - h - 28));
            g.Frame(new Box(x, y, w + 24, h + 20), t.Border, t.Panel, 8);
            // (The pointer's: not read.)
            ui.Quiet(true);
            g.Text(tipText, x + 12, y + 10, Face.Regular, 13, t.Text2, 340);
            ui.Quiet(false);
        }

        public void Dispose()
        {
            // (Before SDL's window goes: the adapter gives its window procedure back.)
            access?.Dispose();
            taskbarIcon.Dispose();
            if (logo != 0) g.Destroy(logo);
            DisposeMods();
            foreach (var (tex, _, _, _) in savePictures.Values) if (tex != 0) g.Destroy(tex);
            savePictures.Clear();
            g.Dispose();
            foreach (var c in cursors) if (c != 0) { }
        }
    }
}
