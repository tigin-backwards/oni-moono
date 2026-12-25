#nullable enable
using System;
using System.Runtime.InteropServices;
using static OniMoono.Desktop.Glfw;
using OniMoono.Desktop.D3d11;
using OniMoono.Engine.Rendering;

namespace OniMoono.Desktop
{
    /// Outside the sandbox, pan keys, the wheel and the pan buttons move the smooth camera's view
    /// from the moment they come, as the sandbox's launcher does (docs/tweaks/smooth-camera.md,
    /// "Raw input outside the sandbox"). The game's window gets its input once a frame (GLFW's
    /// poll), so its display thread would learn of a key only from the next game frame. On
    /// Windows a native thread in OniMoonoAsyncCamera.dll takes the system's raw input as it
    /// happens and steers the display thread itself by ONI's camera rule
    /// (async_camera_input.h, the C copy of CameraSteer), without .NET: a collection does not
    /// hold it. On Linux a thread of Moono's OniMoono executable does the same from the X Input
    /// Extension's raw events (async_camera_linux.c; X11 and XWayland windows only, as native
    /// Wayland has no such events for a client). The window's own message for the same event reaches the game at its next poll:
    /// the game's callbacks match it to the raw one (TookKey, TookButton, TookScroll), and the
    /// frame says the last one it took (RemotePresent.InputSequence), as a sandboxed game's
    /// frames do. The game then lands its frames where the view was shown, from the events'
    /// times (RemotePresent.KeyTimes, AsyncCamera.SteeredByLauncher).
    internal static unsafe class CameraInput
    {
        const string Library = "OniMoonoAsyncCamera.dll";
        const string Abi = "Moono camera C API, checked by check-windows-natives.py";

        /// Steer from raw input (on with the smooth camera; --smooth-camera-raw-input off turns it
        /// off). Set before the window opens.
        public static bool Requested;

        /// The display thread is steered from raw input: the game's frames take their times from
        /// it (RemotePresent.CameraTime). Read on the game thread at each poll.
        public static bool Steering => attached && running;

        public const int KindKey = 0, KindButton = 1, KindScroll = 2;

        static volatile bool attached;
        static bool running, failed;
        static int bindingsVersion = -1;

        static volatile bool testStarted;

        /// The test hooks' ONI_TEST_CAMERA_INPUT (game thread): `seconds` of pan keys and wheel
        /// turns from the native test source (camera_input_test_play), from now; false without
        /// raw input steering.
        public static bool TestPlay(double seconds)
        {
            if (!Steering) return false;
            if (linux)
            {
                if (Linux.TestPlay == null) return false;
                testStarted = true;
                Linux.TestPlay(seconds);
                return true;
            }
            testStarted = true;
            camera_input_test_play(seconds);
            return true;
        }

        static readonly bool linux = OperatingSystem.IsLinux();

        /// Linux: the same calls, exported by Moono's OniMoono executable (async_camera_linux.c),
        /// found as VkNativeCamera finds the display thread's.
        static class Linux
        {
            [NotNative(Abi)] public static delegate* unmanaged<nint, int*, int*, int> Start;
            [NotNative(Abi)] public static delegate* unmanaged<int*, void> Layout;
            [NotNative(Abi)] public static delegate* unmanaged<nint> Why;
            [NotNative(Abi)] public static delegate* unmanaged<nint, void> Attach;
            [NotNative(Abi)] public static delegate* unmanaged<int*, int, int> Bindings;
            [NotNative(Abi)] public static delegate* unmanaged<double, void> Poll;
            [NotNative(Abi)] public static delegate* unmanaged<int, int, int, double, double*, int> Took;
            [NotNative(Abi)] public static delegate* unmanaged<int, int, double, Grab*, int> TookGrab;
            [NotNative(Abi)] public static delegate* unmanaged<int> Taken;
            [NotNative(Abi)] public static delegate* unmanaged<Report*, void> ReportCounts;
            [NotNative(Abi)] public static delegate* unmanaged<int*, int*, long*, void> Registrations;
            // The test hooks' (not in release builds).
            [NotNative(Abi)] public static delegate* unmanaged<double, void> TestPlay;
            [NotNative(Abi)] public static delegate* unmanaged<int*, int*, int*, double*, int> TestWindow;

            /// Null when found, else why not.
            public static string? Resolve()
            {
                var exe = NativeLibrary.GetMainProgramHandle();
                nint Get(string name) => NativeLibrary.TryGetExport(exe, "moono_camera_input_" + name, out var p) ? p : 0;
                string[] names = ["start", "why", "attach", "bindings", "poll", "took", "taken", "report", "registrations", "layout"];
                var found = new nint[names.Length];
                for (int i = 0; i < names.Length; i++)
                    if ((found[i] = Get(names[i])) == 0) return "this OniMoono has no raw input (not Moono's own executable)";
                Start = (delegate* unmanaged<nint, int*, int*, int>)found[0];
                Why = (delegate* unmanaged<nint>)found[1];
                Attach = (delegate* unmanaged<nint, void>)found[2];
                Bindings = (delegate* unmanaged<int*, int, int>)found[3];
                Poll = (delegate* unmanaged<double, void>)found[4];
                Took = (delegate* unmanaged<int, int, int, double, double*, int>)found[5];
                TookGrab = (delegate* unmanaged<int, int, double, Grab*, int>)Get("took_grab");
                Taken = (delegate* unmanaged<int>)found[6];
                ReportCounts = (delegate* unmanaged<Report*, void>)found[7];
                Registrations = (delegate* unmanaged<int*, int*, long*, void>)found[8];
                Layout = (delegate* unmanaged<int*, void>)found[9];
                TestPlay = (delegate* unmanaged<double, void>)Get("test_play");
                TestWindow = (delegate* unmanaged<int*, int*, int*, double*, int>)Get("test_window");
                return null;
            }
        }

        // The platform's calls: OniMoonoAsyncCamera.dll's on Windows, OniMoono's own on Linux.
        static int Start(IntPtr window, int* glfw, int* unity) => linux ? Linux.Start(window, glfw, unity) : camera_input_start(window, glfw, unity);
        static void SetLayout(int* unity) { if (linux) Linux.Layout(unity); else camera_input_layout(unity); }
        static string? Why() => Marshal.PtrToStringUTF8(linux ? Linux.Why() : camera_input_why());
        static void Attach(IntPtr camera) { if (linux) Linux.Attach(camera); else camera_input_attach(camera); }
        static int Bindings(int* data, int length) => linux ? Linux.Bindings(data, length) : camera_input_bindings(data, length);
        static void Poll(double now) { if (linux) Linux.Poll(now); else camera_input_poll(now); }
        static double Took(int kind, int code, int action, double now)
        {
            double time;
            if (linux) Linux.Took(kind, code, action, now, &time);
            else camera_input_took(kind, code, action, now, out time);
            return time;
        }
        static int Taken() => linux ? Linux.Taken() : camera_input_taken();
        static void Counts(out Report report)
        {
            if (!linux) { camera_input_report(out report); return; }
            Report r;
            Linux.ReportCounts(&r);
            report = r;
        }
        static void Registrations(out int registered, out int takenOver, out long focused)
        {
            if (!linux) { camera_input_registrations(out registered, out takenOver, out focused); return; }
            int a, b;
            long c;
            Linux.Registrations(&a, &b, &c);
            (registered, takenOver, focused) = (a, b, c);
        }

        [NotNative(Abi), DllImport(Library)] static extern int camera_input_start(IntPtr game, int* glfwByScan, int* unityByScan);
        [NotNative(Abi), DllImport(Library)] static extern void camera_input_layout(int* unityByScan);
        [NotNative(Abi), DllImport(Library)] static extern IntPtr camera_input_why();
        [NotNative(Abi), DllImport(Library)] static extern void camera_input_attach(IntPtr camera);
        [NotNative(Abi), DllImport(Library)] static extern int camera_input_bindings(int* data, int length);
        [NotNative(Abi), DllImport(Library)] static extern void camera_input_poll(double now);
        [NotNative(Abi), DllImport(Library)] static extern int camera_input_took(int kind, int code, int action, double now, out double time);
        [NotNative(Abi), DllImport(Library)] static extern int camera_input_took_grab(int button, int action, double now, out Grab grab);
        [NotNative(Abi), DllImport(Library)] static extern int camera_input_taken();
        [NotNative(Abi), DllImport(Library)] static extern void camera_input_report(out Report report);
        [NotNative(Abi), DllImport(Library)] static extern void camera_input_test_play(double seconds);
        [NotNative(Abi), DllImport(Library)] static extern int camera_input_test_window(out int kind, out int code, out int action, out double value);

        [NotNative("Moono camera C API, diagnostics"), StructLayout(LayoutKind.Sequential)]
        struct Report
        {
            public long Sourced, Steered, Raced, Dropped, Background;
            public int Registered, TakenFirst, TakenOver;
        }

        public static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

        /// The display thread `camera` started on the game's window `window` (render thread): it
        /// is steered from here on; the raw input thread starts with the first one.
        /// On Linux `window` is the X11 window (0: a native Wayland one).
        public static void DisplayStarted(IntPtr camera, IntPtr window)
        {
            if (!Requested || failed || !(OperatingSystem.IsWindows() || linux)) return;
            if (!running)
            {
                if (linux && Linux.Resolve() is string missing)
                {
                    OniMoono.Engine.EngineLog.Engine($"smooth camera: raw input unavailable ({missing}); the view moves from the game's frames");
                    failed = true;
                    return;
                }
                var glfw = new int[512];
                var unity = new int[512]; // positions here; the game's thread reads the layout (ReadLayout)
                foreach (GlfwKey key in Enum.GetValues<GlfwKey>())
                {
                    if (key == GlfwKey.Unknown) continue;
                    int code = glfwGetKeyScancode((int)key);
                    if (code is <= 0 or >= 512 || glfw[code] != 0) continue;
                    (glfw[code], unity[code]) = ((int)key, (int)KeyMap.ToUnity(key));
                }
                glfwByScan = glfw;
                unityByScan = unity;
                try
                {
                    fixed (int* g = glfw)
                    fixed (int* u = unity)
                        running = Start(window, g, u) != 0;
                    OniMoono.Engine.EngineLog.Engine(running ? "smooth camera: raw input: keys, the wheel and pan buttons move the view as they come"
                        : $"smooth camera: raw input unavailable ({Why()}); the view moves from the game's frames");
                }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
                {
                    OniMoono.Engine.EngineLog.Engine($"smooth camera: raw input unavailable ({e.Message})");
                }
                failed = !running;
                if (!running) return;
            }
            if (faulted) return;
            bindingsVersion = -1;
            Attach(camera);
            attached = true;
        }

        /// Before the display thread stops (render thread).
        public static void DisplayStopping()
        {
            if (!attached) return;
            attached = false;
            Attach(IntPtr.Zero);
        }

        /// Before a frame is handed over (render thread): the game's bindings when they changed.
        public static void HandingOver()
        {
            CheckTakenOver();
            if (!attached || AsyncCamera.CameraBindings?.Invoke() is not { Length: > 1 } bindings || bindings[0] == bindingsVersion) return;
            bindingsVersion = bindings[0];
            fixed (int* data = &bindings[1])
                if (Bindings(data, bindings.Length - 1) != 0)
                    OniMoono.Engine.EngineLog.Engine("smooth camera: raw input: the camera bindings were refused");
        }

        /// The game's poll starts (game thread).
        public static void PollStarting(double now) => Poll(now);

        /// The game's poll ended (game thread): its frame took the events up to the last one matched.
        public static void PollEnded(double now)
        {
            Gl.RemotePresent.InputSequence = (ushort)Taken();
            Gl.RemotePresent.InputTakenAt = now;
            ReadLayout();
        }

        // Unity's KeyCode for each scancode, as the raw input thread has it, and the layout it is
        // of. Written before `running` is, then the game thread's.
        static int[] glfwByScan = [], unityByScan = [];
        static nint layout = -1;
        static bool layoutAsked = true;

        /// The raw input thread gets the keys of the layout active now, when it changed (game
        /// thread, whose window has the layout). On Windows asking costs nothing. X11 answers over
        /// its connection, so it is asked after what can have changed it: a key that types
        /// nothing went up (a shortcut that switches layouts ends so), the window got the focus,
        /// or a key was not what the thread has.
        static void ReadLayout()
        {
            if (linux && !layoutAsked) return;
            nint now = KeyboardLayout.Active();
            if (now == layout && !layoutAsked) return;
            bool first = layout == -1;
            layout = now;
            layoutAsked = false;
            var unity = new int[512];
            for (int code = 0; code < 512; code++)
                if (glfwByScan[code] != 0) unity[code] = (int)KeyboardLayout.Of((GlfwKey)glfwByScan[code], code);
            if (unity.AsSpan().SequenceEqual(unityByScan)) return;
            unityByScan = unity;
            fixed (int* u = unity) SetLayout(u);
            if (!first) OniMoono.Engine.EngineLog.Engine("smooth camera: raw input: the keyboard layout changed");
        }

        /// The window got the focus: the layout may have changed meanwhile.
        public static void AskLayout() => layoutAsked = true;

        /// The game's window brought key `key`, which the game gets as `code` (GLFW's action: 0 up,
        /// 1 down, 2 repeat): the raw event's time, or `now` when the raw one has not come.
        public static double TookKey(GlfwKey key, int scancode, UnityEngine.KeyCode code, int action, double now)
        {
            double time = Took(KindKey, (int)key, action, now);
            if (action == 1) windowPresses++;
            if (action != 2) Gl.RemotePresent.KeyAt((int)code, action == 1, time);
            if (action == 0 ? !KeyboardLayout.IsPrintable(key) : action == 1 && (uint)scancode < glfwByScan.Length && glfwByScan[scancode] == (int)key && unityByScan[scancode] != (int)code)
                layoutAsked = true;
            return time;
        }

        // A button can wait in the window queue for a whole drag. Use the same
        // world point on down and pointer on up that the native thread used.
        [NotNative(Abi), StructLayout(LayoutKind.Sequential)]
        internal struct Grab
        {
            public double Time;
            public int Generation;
            public float X, Y, ViewHeight, U, V;

            public readonly void Apply(int button, bool down, int height, bool focused)
            {
                if (!AsyncCamera.Current(Generation)) return;
                // The same bottom pixel row as camera_steer_apply (PointerPixels).
                float row = height > 0 ? 1f / height : 0;
                AsyncCamera.GripButton(button, down, U, V - row, focused, Time,
                    down ? new AsyncCamera.Grip(button, X, Y - row * ViewHeight) : default);
            }
        }

        static bool noGrabSample;
        public static double TookButton(int button, int action, double now, out Grab? sample)
        {
            if (action == 1) windowPresses++;
            sample = null;
            if (button is 1 or 2 && !noGrabSample && (!linux || Linux.TookGrab != null))
            {
                try
                {
                    Grab grab;
                    int matched = linux ? Linux.TookGrab(button, action, now, &grab) :
                        camera_input_took_grab(button, action, now, out grab);
                    if (matched != 0) sample = grab;
                    return grab.Time;
                }
                catch (EntryPointNotFoundException) { noGrabSample = true; } // an older camera DLL
            }
            return Took(KindButton, button, action, now);
        }

        public static double TookScroll(double dy, double now)
        {
            if (dy == 0) return now;
            double time = Took(KindScroll, 0, Math.Sign(dy), now);
            AsyncCamera.SteerWheel(dy, time);
            return time;
        }

        /// The test source's next event for the game's window (GlfwPlatform.DrainTestInput).
        public static bool TestWindow(out int kind, out int code, out int action, out double value)
        {
            if (!testStarted) { (kind, code, action, value) = (0, 0, 0, 0); return false; }
            if (!linux) return camera_input_test_window(out kind, out code, out action, out value) != 0;
            int k, c, a;
            double v;
            bool any = Linux.TestWindow(&k, &c, &a, &v) != 0;
            (kind, code, action, value) = (k, c, a, v);
            return any;
        }

        /// The counts since the last call, for --frame-stats; and a registration another raw
        /// input user took over.
        public static string? ReportLine()
        {
            if (!running) return null;
            Counts(out var r);
            string over = r.TakenOver == 0 ? "" : $"; taken over by another raw input user in the process: {Devices(r.TakenOver)} (not steered since)";
            if (r.Sourced == 0 && r.Background == 0 && over.Length == 0) return null;
            return $"smooth camera: raw input: {r.Sourced} events, {r.Steered} steered, {r.Raced} came after the window's, {r.Dropped} the game never took, {r.Background} without the window's focus{over}";
        }

        // Every 2 s: a registration another raw input user in the process took over, logged once.
        static long checkedAt;
        static int takenOverLogged;
        static void CheckTakenOver()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!running || now - checkedAt < 2 * System.Diagnostics.Stopwatch.Frequency) return;
            checkedAt = now;
            Registrations(out int registered, out int takenOver, out long focused);
            CheckAlive(focused);
            if ((takenOver & ~takenOverLogged) == 0) return;
            takenOverLogged |= takenOver;
            OniMoono.Engine.EngineLog.Engine($"smooth camera: raw input: another raw input user in the process took over {Devices(takenOver)}; the view moves from the game's frames for it");
        }

        [NotNative(Abi), DllImport(Library)] static extern void camera_input_registrations(out int registered, out int takenOver, out long focused);

        // Key and button presses the game's window brought while steering (game thread).
        static int windowPresses;
        static bool aliveLogged, faulted;

        // Raw input alive: its first events with the window in the foreground, logged once. None
        // while the window brought presses: raw input does not reach us (a driver, a remote
        // session, a Windows that holds it back); the view moves from the game's frames again.
        static void CheckAlive(long focused)
        {
            if (focused > 0)
            {
                if (aliveLogged) return;
                aliveLogged = true;
                OniMoono.Engine.EngineLog.Engine($"smooth camera: raw input: alive ({focused} events with the window in the foreground; {windowPresses} presses from the window)");
                return;
            }
            if (faulted || windowPresses < FaultPresses || !attached) return;
            faulted = true;
            attached = false;
            Attach(IntPtr.Zero);
            OniMoono.Engine.EngineLog.Engine($"smooth camera: raw input: fault: the window brought {windowPresses} key and button presses and raw input none; the view moves from the game's frames");
        }

        /// The window's presses without a raw event before raw input counts as dead.
        const int FaultPresses = 8;

        static string Devices(int bits) => bits == 3 ? "the keyboard and the mouse" : bits == 1 ? "the keyboard" : "the mouse";
    }
}
