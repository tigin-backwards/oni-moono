#nullable enable
using System;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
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
    /// hold it. The window's own message for the same event reaches the game at its next poll:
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
            testStarted = true;
            camera_input_test_play(seconds);
            return true;
        }

        [NotNative(Abi), DllImport(Library)] static extern int camera_input_start(IntPtr game, int* glfwByScan, int* unityByScan);
        [NotNative(Abi), DllImport(Library)] static extern IntPtr camera_input_why();
        [NotNative(Abi), DllImport(Library)] static extern void camera_input_attach(IntPtr camera);
        [NotNative(Abi), DllImport(Library)] static extern int camera_input_bindings(int* data, int length);
        [NotNative(Abi), DllImport(Library)] static extern void camera_input_poll(double now);
        [NotNative(Abi), DllImport(Library)] static extern int camera_input_took(int kind, int code, int action, double now, out double time);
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
        public static void DisplayStarted(IntPtr camera, IntPtr window)
        {
            if (!Requested || failed || !OperatingSystem.IsWindows()) return;
            if (!running)
            {
                var glfw = new int[512];
                var unity = new int[512];
                foreach (GlfwKey key in Enum.GetValues<GlfwKey>())
                {
                    if (key == GlfwKey.Unknown) continue;
                    int code = Glfw.GetKeyScanCode((int)key);
                    if (code is <= 0 or >= 512 || glfw[code] != 0) continue;
                    (glfw[code], unity[code]) = ((int)key, (int)KeyMap.ToUnity(key));
                }
                try
                {
                    fixed (int* g = glfw)
                    fixed (int* u = unity)
                        running = camera_input_start(window, g, u) != 0;
                    OniMoono.Engine.EngineLog.Engine(running ? "smooth camera: raw input: keys, the wheel and pan buttons move the view as they come"
                        : $"smooth camera: raw input unavailable ({Marshal.PtrToStringUTF8(camera_input_why())}); the view moves from the game's frames");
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
            camera_input_attach(camera);
            attached = true;
        }

        /// Before the display thread stops (render thread).
        public static void DisplayStopping()
        {
            if (!attached) return;
            attached = false;
            camera_input_attach(IntPtr.Zero);
        }

        /// Before a frame is handed over (render thread): the game's bindings when they changed.
        public static void HandingOver()
        {
            CheckTakenOver();
            if (!attached || AsyncCamera.CameraBindings?.Invoke() is not { Length: > 1 } bindings || bindings[0] == bindingsVersion) return;
            bindingsVersion = bindings[0];
            fixed (int* data = &bindings[1])
                if (camera_input_bindings(data, bindings.Length - 1) != 0)
                    OniMoono.Engine.EngineLog.Engine("smooth camera: raw input: the camera bindings were refused");
        }

        /// The game's poll starts (game thread).
        public static void PollStarting(double now) => camera_input_poll(now);

        /// The game's poll ended (game thread): its frame took the events up to the last one matched.
        public static void PollEnded(double now)
        {
            Gl.RemotePresent.InputSequence = (ushort)camera_input_taken();
            Gl.RemotePresent.InputTakenAt = now;
        }

        /// The game's window brought key `key` (GLFW's action: 0 up, 1 down, 2 repeat): the raw
        /// event's time, or `now` when the raw one has not come.
        public static double TookKey(GlfwKey key, int action, double now)
        {
            camera_input_took(KindKey, (int)key, action, now, out double time);
            if (action == 1) windowPresses++;
            if (action != 2) Gl.RemotePresent.KeyAt((int)KeyMap.ToUnity(key), action == 1, time);
            return time;
        }

        public static double TookButton(int button, int action, double now)
        {
            camera_input_took(KindButton, button, action, now, out double time);
            if (action == 1) windowPresses++;
            return time;
        }

        public static double TookScroll(double dy, double now)
        {
            if (dy == 0) return now;
            camera_input_took(KindScroll, 0, Math.Sign(dy), now, out double time);
            return time;
        }

        /// The test source's next event for the game's window (GlfwPlatform.DrainTestInput).
        public static bool TestWindow(out int kind, out int code, out int action, out double value)
        {
            if (!testStarted) { (kind, code, action, value) = (0, 0, 0, 0); return false; }
            return camera_input_test_window(out kind, out code, out action, out value) != 0;
        }

        /// The counts since the last call, for --frame-stats; and a registration another raw
        /// input user took over.
        public static string? ReportLine()
        {
            if (!running) return null;
            camera_input_report(out var r);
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
            camera_input_registrations(out int registered, out int takenOver, out long focused);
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
            camera_input_attach(IntPtr.Zero);
            OniMoono.Engine.EngineLog.Engine($"smooth camera: raw input: fault: the window brought {windowPresses} key and button presses and raw input none; the view moves from the game's frames");
        }

        /// The window's presses without a raw event before raw input counts as dead.
        const int FaultPresses = 8;

        static string Devices(int bits) => bits == 3 ? "the keyboard and the mouse" : bits == 1 ? "the keyboard" : "the mouse";
    }
}
