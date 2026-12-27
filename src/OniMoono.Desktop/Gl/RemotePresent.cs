using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using static OniMoono.Desktop.Glfw;

namespace OniMoono.Desktop.Gl
{
    /// PROTOTYPE (docs/research/sandbox-overlay.md): the sandboxed game's pictures presented by
    /// its launcher, outside the sandbox, so that Steam's overlay (loaded into the launcher)
    /// hooks the launcher's swap chain and window. On only with ONI_TEST_SANDBOX_PRESENT=launcher
    /// in a sandboxed run; the host sets Presenter before the window is made.
    ///
    /// The game keeps its GLFW window, hidden. The launcher opens a GLFW window of its own at
    /// the same place and size (LauncherWindow) and sends the game GLFW's events as it gets them
    /// (RemoteInput records), which the game's platform takes as its own window's. What the game
    /// asks of its window (the cursor, the IME, the window's place, size and mode) goes the other
    /// way as RemoteControl records: a few integers each, range-checked by the launcher. The
    /// picture goes through a texture the launcher makes and shares with the game (Windows: D3D11
    /// with an NT handle and a keyed mutex, imported as VkDxgiTarget imports its own).
    internal interface IRemotePresenter
    {
        /// The window GLFW made (hidden): its handle, place, size, flags (RemoteControl.Geometry's)
        /// and title. The launcher opens its own there (or keeps the one of an earlier start) and
        /// starts sending its events to `input`. Null on success, else the reason.
        string WindowMade(IntPtr handle, int x, int y, int width, int height, int flags, string title, Action<RemoteInput> input);

        /// What the game asks of the launcher's window, sent on a thread of its own: the caller
        /// never waits.
        void Control(RemoteControl control, byte[] payload = null);

        /// A shared texture `width` x `height` on adapter `luid`, made by the launcher; the
        /// handle in this process (the caller closes it), or zero with the reason.
        IntPtr Texture(long luid, int width, int height, out string reason);

        /// Linux: the launcher's image memory and its two semaphores (ready, free) as descriptors
        /// in this process (the caller closes or imports them), on the GPU whose device and
        /// driver UUIDs these are. False, with the reason, when it could not make them.
        /// `semaphores`: this side can import them (VK_KHR_external_semaphore_fd); without them on
        /// either side, both sides wait for their GPU work on the CPU instead (ReadyFd, FreeFd -1).
        bool TextureFd(byte[] deviceUuid, byte[] driverUuid, int width, int height, bool semaphores, out RemoteFdTexture texture, out string reason);

        /// macOS: memory the launcher shares for pictures `width` x `height` (BGRA8 rows of
        /// `bytesPerRow`, `length` bytes), as a descriptor in this process (the caller maps and
        /// closes it). False, with the reason, on failure.
        bool TextureShm(int width, int height, out int fd, out int bytesPerRow, out long length, out string reason);

        /// Linux: the launcher's clipboard text ("" when none or unreachable).
        string ClipboardGet();

        /// The picture in the texture (`width` x `height` of its top left) presented by the
        /// launcher at sync interval `interval`, once the game's release reached it. False, with
        /// the reason, on failure. `period`: the display's refresh period (Stopwatch ticks, 0
        /// unknown); `lastWait`: the launcher's wait after the present.
        bool Show(int width, int height, int interval, out long period, out long lastWait, out string failure);

        /// The async camera's display thread in the launcher (docs/tweaks/smooth-camera.md, "In
        /// the sandbox"): started on the launcher's window and presentation for the map, after
        /// which the texture carries the frame's layers (twice as wide, three times as tall and
        /// the history rows) and HandOver replaces Show. False, with the reason, when the launcher
        /// has none.
        bool CameraStart(int width, int height, out string reason);

        /// The frame's layers in the texture and its camera data to the launcher's display
        /// thread, which waits up to `timeout` ms for the texture: the thread's result (an
        /// HRESULT on Windows, 0 on success) or null, with the failure, when the launcher could
        /// not be reached or refused it.
        int? CameraHandOver(in Vulkan.NativeAsyncCamera.Frame frame, uint timeout, out string failure);

        /// The border's pattern (kind 0) or the world's photograph (kind 1), RGBA rows.
        bool CameraImage(int kind, byte[] pixels, int width, int height);

        /// The display thread's counts since the last call (--frame-stats).
        bool CameraStats(out Vulkan.NativeAsyncCamera.Stats stats, out Vulkan.CameraMotionReport motion);

        /// The map is over: the launcher's presentation shows Show's pictures again.
        void CameraStop();

        /// Linux: the display thread's handover image, at least `width` x `height`: its memory as
        /// a descriptor in this process when made anew (Fd -1 when the one there still serves).
        bool CameraTarget(int width, int height, out Vulkan.CameraTarget target, out string reason);

        /// Linux: before the submission that writes the handover image (the thread's reads of it
        /// are done).
        bool CameraAcquire();

        /// Linux and macOS: the launcher's monitor, which the game takes for its own (it has no
        /// display: GLFW's null platform, whose one monitor is a made-up 1920x1080); null when the
        /// launcher could not say.
        RemoteDisplay Display();
    }

    /// The launcher's primary monitor, the one its window takes in full screen
    /// (LauncherWindow.Geometry): its desktop mode, DPI and video modes, in pixels.
    internal sealed unsafe record RemoteDisplay(int Width, int Height, int Refresh, float Dpi, (int Width, int Height, int Refresh)[] Modes)
    {
        /// The most video modes sent.
        public const int MostModes = 512;

        /// Read on GLFW's thread of the launcher; null without a monitor or its mode.
        public static RemoteDisplay Read()
        {
            GlfwPlatform.Initialize();
            var monitor = Glfw.PrimaryMonitor;
            if (monitor.IsNull) return null;
            var mode = monitor.VideoMode;
            if (mode.Width <= 0 || mode.Height <= 0) return null;
            // macOS: GLFW gives the monitor's sizes in points; the game's are pixels (its null
            // monitor has one pixel a point), as Klei's Mac player reports them, so the desktop
            // and its modes go in pixels (CoreGraphics' list, MacDisplayModes) and the launcher's
            // window converts (LauncherWindow.scale).
            float scale = GlfwPlatform.PixelsPerPoint(monitor);
            var desktop = GlfwPlatform.PointsToPixels(new Int2(mode.Width, mode.Height), scale);
            var modes = new List<(int, int, int)>();
            if (OperatingSystem.IsMacOS()
                && MacDisplayModes.Read(glfwGetCocoaMonitor(monitor.Handle), new(desktop.X, desktop.Y, (uint)mode.RefreshRate, 1)) is { Length: > 0 } mac)
            {
                foreach (var m in mac)
                    if (modes.Count < MostModes) modes.Add((m.Width, m.Height, (int)m.RefreshNumerator));
            }
            else
                foreach (var m in monitor.VideoModes)
                    if (modes.Count < MostModes)
                    {
                        var size = GlfwPlatform.PointsToPixels(new Int2(m.Width, m.Height), scale);
                        modes.Add((size.X, size.Y, m.RefreshRate));
                    }
            return new RemoteDisplay(desktop.X, desktop.Y, mode.RefreshRate, GlfwPlatform.MonitorDpiOf(monitor), modes.ToArray());
        }

        public JsonObject ToJson()
        {
            var modes = new JsonArray();
            foreach (var (w, h, r) in Modes) modes.Add(new JsonArray(w, h, r));
            return new JsonObject { ["width"] = Width, ["height"] = Height, ["refresh"] = Refresh, ["dpi"] = Dpi, ["modes"] = modes };
        }

        /// The launcher's answer, checked; null when it holds no usable desktop mode. Modes out
        /// of range are left out.
        public static RemoteDisplay FromJson(JsonObject json)
        {
            static int Int(JsonNode node) => node is JsonValue v && v.TryGetValue<int>(out int i) ? i : 0;
            static bool Fits(int w, int h) => w is > 0 and <= MostSide && h is > 0 and <= MostSide;
            if (json == null) return null;
            int width = Int(json["width"]), height = Int(json["height"]), refresh = Math.Clamp(Int(json["refresh"]), 0, 1000);
            if (!Fits(width, height)) return null;
            float dpi = json["dpi"] is JsonValue d && d.TryGetValue<float>(out float f) && float.IsFinite(f) && f is > 0 and < 10000 ? f : 0;
            var modes = new List<(int, int, int)>();
            if (json["modes"] is JsonArray list)
                foreach (var item in list)
                    if (modes.Count < MostModes && item is JsonArray { Count: 3 } m && Fits(Int(m[0]), Int(m[1])))
                        modes.Add((Int(m[0]), Int(m[1]), Math.Clamp(Int(m[2]), 0, 1000)));
            return new RemoteDisplay(width, height, refresh, dpi, modes.ToArray());
        }

        const int MostSide = 16384;
    }

    /// The launcher's image and semaphores, Linux (IRemotePresenter.TextureFd).
    internal struct RemoteFdTexture
    {
        public int MemoryFd, ReadyFd, FreeFd, MemoryType;
        public ulong Size;
    }

    internal static class RemotePresent
    {
        /// Set by the host in a sandboxed run with launcher presentation; else null.
        public static IRemotePresenter Presenter;

        public static bool On => Presenter != null;

        /// The view the launcher's display thread showed when it sent its latest pointer button
        /// (RemoteKind.CameraView) or took the latest frame; the game's NativeView while the
        /// launcher's thread runs.
        static (int Generation, OniMoono.Engine.Rendering.AsyncCamera.Area View, OniMoono.Engine.Rendering.AsyncCamera.Area Source) cameraView;
        static readonly object cameraViewGate = new();

        public static void SetCameraView(int generation, OniMoono.Engine.Rendering.AsyncCamera.Area view)
        {
            lock (cameraViewGate) cameraView = (generation, view, default);
        }

        public static (int, OniMoono.Engine.Rendering.AsyncCamera.Area, OniMoono.Engine.Rendering.AsyncCamera.Area) CameraView()
        {
            lock (cameraViewGate) return cameraView;
        }

        /// A view as a CameraView record: the generation in A, the left and bottom, width and
        /// height as float pairs in X and Y.
        public static RemoteInput CameraViewRecord(int generation, float left, float bottom, float width, float height) => new()
        {
            Kind = RemoteKind.CameraView, A = generation,
            X = BitConverter.Int64BitsToDouble((long)BitConverter.SingleToUInt32Bits(bottom) << 32 | BitConverter.SingleToUInt32Bits(left)),
            Y = BitConverter.Int64BitsToDouble((long)BitConverter.SingleToUInt32Bits(height) << 32 | BitConverter.SingleToUInt32Bits(width)),
        };

        public static (float Left, float Bottom, float Width, float Height) CameraViewOf(in RemoteInput e)
        {
            long x = BitConverter.DoubleToInt64Bits(e.X), y = BitConverter.DoubleToInt64Bits(e.Y);
            return (BitConverter.UInt32BitsToSingle((uint)x), BitConverter.UInt32BitsToSingle((uint)(x >> 32)),
                BitConverter.UInt32BitsToSingle((uint)y), BitConverter.UInt32BitsToSingle((uint)(y >> 32)));
        }

        /// The launcher's number of the last key or wheel event the game took (RemoteKind.Key's Y,
        /// Scroll's A), mod 65536: each frame tells the launcher's display thread which of the
        /// keys and wheel turns it saw first are in the frame (CameraSteer). Game thread.
        public static int InputSequence;

        /// When the game last took the launcher's input (Stopwatch seconds; 0: never), on the
        /// clock of the event times: the moment the frame's camera stands for in the sandbox,
        /// as its keys are those up to then. Game thread.
        public static double InputTakenAt;

        /// The frame's time for the camera: when its input was taken in the sandbox or from raw
        /// input (CameraInput), else the frame's start.
        public static double CameraTime() => (On || CameraInput.Steering) && InputTakenAt > 0 ? InputTakenAt :
            (double)OniMoono.Engine.PlayerLoop.FrameStartedAt / System.Diagnostics.Stopwatch.Frequency;

        // Record the pan action, not the physical key. An unrelated shortcut can
        // contain a pan key and fit entirely between two frames. Game thread.
        internal sealed class PanTimes
        {
            readonly CameraSteer.KeyState keys = new();
            readonly (double Down, double Up)[] times = new (double, double)[4];
            int[] bindings;

            public PanTimes() => Clear();

            void Clear()
            {
                keys.Rebind();
                Array.Fill(times, (double.NaN, double.NaN));
            }

            public void KeyAt(int key, bool down, double time, int[] current)
            {
                if (!double.IsFinite(time)) return;
                if (bindings != current)
                {
                    bindings = current;
                    Clear();
                }
                // The first word is the version, followed by CameraSteer's list.
                int action = keys.Take(current is { Length: > 1 } ? current.AsSpan(1) : default, key, down);
                int slot = action switch
                {
                    CameraSteer.PanLeft => 0,
                    CameraSteer.PanRight => 1,
                    CameraSteer.PanUp => 2,
                    CameraSteer.PanDown => 3,
                    _ => -1,
                };
                if (slot < 0) return;
                if (down) times[slot].Down = time;
                else times[slot].Up = time;
            }

            public (double Down, double Up) Get(int slot) =>
                (uint)slot < times.Length ? times[slot] : (double.NaN, double.NaN);
        }

        static readonly PanTimes pans = new();

        internal static void KeyAt(int key, bool down, double time)
        {
            if (OniMoono.Engine.Rendering.AsyncCamera.CameraBindings is { } bindings)
                pans.KeyAt(key, down, time, bindings());
        }

        public static (double Down, double Up) KeyTimes(int slot) => pans.Get(slot);

        /// The game presents its pictures itself from here on (GiveUp): its window is shown.
        public static event Action Ended;

        /// The launcher can't present this game's pictures (OpenGL, which draws to the game's own
        /// window, or a failure to share the picture): the launcher hides its window, and the game
        /// presents itself. Windows only shows a window then; on Linux and macOS the game has no
        /// display, so the launcher decides before it starts the game (SandboxPresent).
        public static void GiveUp(string why)
        {
            var p = Presenter;
            if (p == null) return;
            OniMoono.Engine.EngineLog.Engine($"present: the sandbox's launcher can't present the game's pictures ({why}); the game presents them itself, and Steam's overlay isn't available");
            p.Control(new RemoteControl { Kind = RemoteControlKind.PresentSelf });
            Presenter = null;
            Ended?.Invoke();
        }

        /// The longest side of a cursor image the launcher takes.
        public const int MostCursorSide = 256;
        /// The longest composition string the launcher sends, in UTF-16 units.
        public const int MostComposition = 512;
        /// The longest clipboard text either way, in UTF-8 bytes.
        public const int MostClipboard = 1 << 20;
    }

    internal enum RemoteKind
    {
        Key = 1,        // A key, B scancode, C action, D mods, X when (Stopwatch seconds), Y its input number (InputSequence)
        Char = 2,       // A code point, D mods
        Button = 3,     // A button, B action, D mods, X when (Stopwatch seconds), Y its input number (InputSequence)
        CursorPos = 4,  // X, Y (window points)
        Scroll = 5,     // X, Y; A its input number (InputSequence), B:C when (ScrollTime)
        Focus = 6,      // A 1 focused, 0 not
        Size = 7,       // A width, B height (the window's, points)
        Close = 8,
        Iconify = 9,    // A 1 iconified
        Probe = 10,     // test: A sequence number, X the launcher's Stopwatch timestamp when GLFW reported a key
        Position = 11,  // A x, B y (the window's client area, screen points)
        Maximize = 12,  // A 1 maximized, 0 restored
        Composition = 13, // E bytes of UTF-16 follow: the IME's composition ("" when it ends)
        // The view at the next button event. A is its generation, X and Y are
        // float pairs (RemotePresent.CameraViewRecord).
        CameraView = 14,
    }

    /// One GLFW event of the launcher's window, as sent to the game: 40 bytes, and E bytes after
    /// them (a composition's text).
    internal struct RemoteInput
    {
        public RemoteKind Kind;
        public int A, B, C, D, E;
        public double X, Y;
        public string Text;

        // Scroll uses both axes. Preserve the timestamp in two otherwise unused slots.
        public double ScrollTime
        {
            readonly get => BitConverter.Int64BitsToDouble((long)C << 32 | (uint)B);
            set
            {
                long bits = BitConverter.DoubleToInt64Bits(value);
                B = (int)bits;
                C = (int)(bits >> 32);
            }
        }

        /// A key: its KeyCode under the launcher's window's layout goes in D above GLFW's
        /// modifiers, with a bit that says it is there.
        public static RemoteInput Key(GlfwKey key, int scancode, GlfwAction action, GlfwModifier mods, UnityEngine.KeyCode code) => new()
        {
            Kind = RemoteKind.Key, A = (int)key, B = scancode, C = (int)action, D = (int)mods & 0x7fff | HasKeyCode | (int)code << 16,
        };

        const int HasKeyCode = 0x8000;

        public readonly int Modifiers => D & 0x7fff;

        /// Null: not given (a test's event).
        public readonly UnityEngine.KeyCode? KeyCode => (D & HasKeyCode) != 0 ? (UnityEngine.KeyCode)(D >> 16 & 0x7fff) : null;

        public const int Size = 40;

        public void Write(Span<byte> b)
        {
            BinaryPrimitives.WriteInt32LittleEndian(b, (int)Kind);
            BinaryPrimitives.WriteInt32LittleEndian(b[4..], A);
            BinaryPrimitives.WriteInt32LittleEndian(b[8..], B);
            BinaryPrimitives.WriteInt32LittleEndian(b[12..], C);
            BinaryPrimitives.WriteInt32LittleEndian(b[16..], D);
            BinaryPrimitives.WriteInt32LittleEndian(b[20..], E);
            BinaryPrimitives.WriteDoubleLittleEndian(b[24..], X);
            BinaryPrimitives.WriteDoubleLittleEndian(b[32..], Y);
        }

        public static RemoteInput Read(ReadOnlySpan<byte> b) => new()
        {
            Kind = (RemoteKind)BinaryPrimitives.ReadInt32LittleEndian(b),
            A = BinaryPrimitives.ReadInt32LittleEndian(b[4..]),
            B = BinaryPrimitives.ReadInt32LittleEndian(b[8..]),
            C = BinaryPrimitives.ReadInt32LittleEndian(b[12..]),
            D = BinaryPrimitives.ReadInt32LittleEndian(b[16..]),
            E = BinaryPrimitives.ReadInt32LittleEndian(b[20..]),
            X = BinaryPrimitives.ReadDoubleLittleEndian(b[24..]),
            Y = BinaryPrimitives.ReadDoubleLittleEndian(b[32..]),
        };

        public static RemoteInput Composition(string text)
        {
            if (text.Length > RemotePresent.MostComposition) text = text[..RemotePresent.MostComposition];
            return new() { Kind = RemoteKind.Composition, Text = text, E = text.Length * 2 };
        }
    }

    internal enum RemoteControlKind
    {
        CursorMode = 1,    // A: 0 normal, 1 hidden, 2 disabled (locked), 3 captured (confined)
        CursorImage = 2,   // A width, B height (1..MostCursorSide), C, D the hotspot; A*B*4 bytes of RGBA follow
        CursorDefault = 3,
        Ime = 4,           // A 1 wanted, B, C the caret (client pixels)
        Geometry = 5,      // A x, B y (client area, screen), C width, D height, E flags (GeometryFlags)
        Hide = 6,          // the game quits: the window leaves the screen
        Title = 7,         // A bytes of UTF-8 follow (at most 256)
        ClipboardSet = 8,  // A bytes of UTF-8 follow (at most MostClipboard)
        PresentSelf = 9,   // the game presents itself from here on: the launcher's window goes
        /// The launcher's own (never the game's: PayloadLength refuses it): a restarted game
        /// takes the window its earlier start hid as it quit (Hide), which shows again.
        Show = 10,
    }

    [Flags]
    internal enum GeometryFlags
    {
        Decorated = 1,
        Maximized = 2,
        /// A fullscreen window or exclusive full screen: undecorated, over the monitor.
        Fullscreen = 4,
    }

    /// One request of the game's to the launcher's window: 28 bytes, and the payload its kind says.
    internal struct RemoteControl
    {
        public RemoteControlKind Kind;
        public int A, B, C, D, E, F;

        public const int Size = 28;

        public void Write(Span<byte> b)
        {
            BinaryPrimitives.WriteInt32LittleEndian(b, (int)Kind);
            BinaryPrimitives.WriteInt32LittleEndian(b[4..], A);
            BinaryPrimitives.WriteInt32LittleEndian(b[8..], B);
            BinaryPrimitives.WriteInt32LittleEndian(b[12..], C);
            BinaryPrimitives.WriteInt32LittleEndian(b[16..], D);
            BinaryPrimitives.WriteInt32LittleEndian(b[20..], E);
            BinaryPrimitives.WriteInt32LittleEndian(b[24..], F);
        }

        public static RemoteControl Read(ReadOnlySpan<byte> b) => new()
        {
            Kind = (RemoteControlKind)BinaryPrimitives.ReadInt32LittleEndian(b),
            A = BinaryPrimitives.ReadInt32LittleEndian(b[4..]),
            B = BinaryPrimitives.ReadInt32LittleEndian(b[8..]),
            C = BinaryPrimitives.ReadInt32LittleEndian(b[12..]),
            D = BinaryPrimitives.ReadInt32LittleEndian(b[16..]),
            E = BinaryPrimitives.ReadInt32LittleEndian(b[20..]),
            F = BinaryPrimitives.ReadInt32LittleEndian(b[24..]),
        };

        /// The payload's length this control carries, or -1 when its values are out of range: the
        /// launcher's check, before it reads anything more of the game's.
        public int PayloadLength() => Kind switch
        {
            RemoteControlKind.CursorMode => A is >= 0 and <= 3 ? 0 : -1,
            RemoteControlKind.CursorImage => A is >= 1 and <= RemotePresent.MostCursorSide && B is >= 1 and <= RemotePresent.MostCursorSide
                && C >= 0 && C < A && D >= 0 && D < B ? A * B * 4 : -1,
            RemoteControlKind.CursorDefault or RemoteControlKind.Hide or RemoteControlKind.PresentSelf => 0,
            RemoteControlKind.Ime => A is 0 or 1 && B is >= -32768 and <= 32767 && C is >= -32768 and <= 32767 ? 0 : -1,
            RemoteControlKind.Geometry => A is >= -32768 and <= 32767 && B is >= -32768 and <= 32767 && C is >= 1 and <= 16384 && D is >= 1 and <= 16384
                && (E & ~7) == 0 ? 0 : -1,
            RemoteControlKind.Title => A is >= 0 and <= 256 ? A : -1,
            RemoteControlKind.ClipboardSet => A is >= 0 and <= RemotePresent.MostClipboard ? A : -1,
            _ => -1,
        };
    }

    /// PROTOTYPE, the launcher's side: the visible window (GLFW, no client API), on a thread of
    /// its own that makes it and pumps its events, each handed to `send` as it comes. The game's
    /// requests (Post) are applied on that thread.
    internal sealed unsafe class LauncherWindow
    {
        readonly Thread thread;
        readonly ManualResetEventSlim made = new();
        readonly ConcurrentQueue<(RemoteControl Control, byte[] Payload)> controls = new();
        readonly Action<RemoteInput> send;
        readonly Action<string> log;
        volatile bool closing;
        GlfwWindow window;
        readonly KeyboardLayout.Held keysHeld = new();
        nint customCursor;
        Win32Cursor win32Cursor;
        Win32Ime ime;
        bool imeWanted, cursorShown = true;
        (int x, int y) imeCaret;
        string failure;
        int probes, cursorImages, imeChanges;

        public IntPtr Hwnd { get; private set; }
        /// The window itself (the Linux presenter makes its surface on it).
        public GlfwWindow Native => window;
        /// Linux: the window's X11 id (0 on another window system), for the async camera's thread.
        public ulong X11Window => OperatingSystem.IsLinux() && glfwGetPlatform() == GLFW_PLATFORM_X11 ? glfwGetX11Window(window.Handle) : 0;
        /// The window's size as the game takes it: in pixels (macOS: its points at `scale`).
        public int Width { get; private set; }
        public int Height { get; private set; }
        /// macOS: the pixels a point of the window has (its screen's backing scale). The game's
        /// window, on GLFW's null platform, has one pixel a point and sizes the pictures by it,
        /// so its sizes and the pointer's positions are this window's points at this scale: a
        /// Retina screen gets the game's pictures pixel for pixel. 1 elsewhere.
        float scale = 1f;
        /// The window's close button: true when the launcher handled it (the game did not answer
        /// Windows and was ended), false to pass it to the game.
        public Func<bool> CloseHung;

        public static bool Probe;

        public LauncherWindow(int x, int y, int width, int height, int flags, string title, bool noFocus, Action<RemoteInput> send, Action<string> log)
        {
            this.send = send;
            this.log = log;
            // macOS: on the main thread (AppKit's), which MainDispatcher runs.
            if (MainDispatcher.Active)
            {
                MainDispatcher.Invoke(() =>
                {
                    Open(x, y, width, height, flags, title, noFocus);
                    MainDispatcher.GlfwStarted();
                });
                MainDispatcher.AddPump(Apply);
                return;
            }
            thread = new Thread(() =>
            {
                try
                {
                    Open(x, y, width, height, flags, title, noFocus);
                }
                catch (Exception e)
                {
                    failure = e.Message;
                }
                made.Set();
                if (failure != null) return;
                while (!closing)
                {
                    glfwWaitEventsTimeout(0.1);
                    Apply();
                }
                win32Cursor?.Dispose();
                ime?.Dispose();
                window.Dispose();
            })
            { IsBackground = true, Name = "Launcher window" };
            thread.Start();
            made.Wait();
            if (failure != null) throw new InvalidOperationException(failure);
        }

        void Open(int x, int y, int width, int height, int flags, string title, bool noFocus)
        {
            GlfwPlatform.Initialize();
            glfwDefaultWindowHints();
            glfwWindowHint(GLFW_CLIENT_API, GLFW_NO_API);
            glfwWindowHint(GLFW_VISIBLE, GLFW_FALSE);
            glfwWindowHint(GLFW_FOCUS_ON_SHOW, noFocus ? GLFW_FALSE : GLFW_TRUE);
            // Linux: full screen, the window takes its monitor (Geometry); it stays up without the
            // focus, as the game's own does (GlfwPlatform).
            if (OperatingSystem.IsLinux()) glfwWindowHint(GLFW_AUTO_ICONIFY, GLFW_FALSE);
            glfwWindowHint(GLFW_POSITION_X, x);
            glfwWindowHint(GLFW_POSITION_Y, y);
            window = new GlfwWindow(title, new Int2(width, height));
            GlfwPlatform.SetIconOf(window);
            if (OperatingSystem.IsWindows())
            {
                Hwnd = glfwGetWin32Window(window.Handle);
                Win32TitleBar.Apply(Hwnd);
                ime = new Win32Ime(Hwnd, () => imeWanted, () => imeCaret,
                    text => send(RemoteInput.Composition(text)),
                    text =>
                    {
                        foreach (var rune in text.EnumerateRunes()) send(new RemoteInput { Kind = RemoteKind.Char, A = rune.Value });
                    },
                    e => log?.Invoke($"sandbox: the launcher's IME: {e.Message}"));
            }
            if (OperatingSystem.IsMacOS()) scale = ScaleOf(window.ContentScale);
            Geometry(x, y, width, height, flags);
            var size = GlfwPlatform.PointsToPixels(window.Size, scale);
            Width = size.X;
            Height = size.Y;
            window.OnKey += (key, scancode, action, mods) =>
            {
                send(RemoteInput.Key(key, scancode, action, mods, keysHeld.Of(key, scancode, action, KeyboardLayout.Of(key, scancode, positions: false))));
                // Test hook: a key's way to the game timed (ONI_TEST_SANDBOX_PRESENT_PROBE).
                if (Probe && key == GlfwKey.F12 && action == GlfwAction.Press)
                    send(new RemoteInput { Kind = RemoteKind.Probe, A = ++probes, X = System.Diagnostics.Stopwatch.GetTimestamp() });
            };
            window.OnChar += codepoint => send(new RemoteInput { Kind = RemoteKind.Char, A = (int)codepoint });
            window.OnMouseButton += (button, action, mods) => send(new RemoteInput { Kind = RemoteKind.Button, A = button, B = (int)action, D = (int)mods });
            window.OnCursorPos += pos => send(new RemoteInput { Kind = RemoteKind.CursorPos, X = pos.X * scale, Y = pos.Y * scale });
            window.OnScroll += offset => send(new RemoteInput { Kind = RemoteKind.Scroll, X = offset.X, Y = offset.Y });
            window.OnFocus += focused => send(new RemoteInput { Kind = RemoteKind.Focus, A = focused ? 1 : 0 });
            window.OnSize += s => Resized(s);
            // macOS: moved to a screen of another backing scale, the same points are other pixels.
            if (OperatingSystem.IsMacOS())
                window.OnContentScale += s =>
                {
                    float now = ScaleOf(s);
                    if (now == scale) return;
                    scale = now;
                    Resized(window.Size);
                };
            window.OnPosition += p => send(new RemoteInput { Kind = RemoteKind.Position, A = p.X, B = p.Y });
            window.OnMaximize += _ =>
            {
                bool maximized = window.IsMaximized;
                send(new RemoteInput { Kind = RemoteKind.Maximize, A = maximized ? 1 : 0 });
                // Windows says where the window went before it says it is no longer maximized, and
                // the game takes no position while it is.
                if (!maximized) send(new RemoteInput { Kind = RemoteKind.Position, A = window.Position.X, B = window.Position.Y });
            };
            window.OnIconify += iconified => send(new RemoteInput { Kind = RemoteKind.Iconify, A = iconified ? 1 : 0 });
            window.OnClose += () =>
            {
                // The game decides (Application.wantsToQuit): the window stays until it ends,
                // unless the game no longer answers Windows (CloseHung).
                glfwSetWindowShouldClose(window.Handle, GLFW_FALSE);
                if (CloseHung?.Invoke() != true) send(new RemoteInput { Kind = RemoteKind.Close });
            };
            window.Visible = true;
            log?.Invoke($"sandbox: the launcher's window {Width}x{Height} at {x},{y}{(scale != 1f ? $" ({scale}x: {window.Size.X}x{window.Size.Y} points)" : "")} shows the game{(noFocus ? " (not focused)" : "")}");
        }

        static float ScaleOf(float contentScale) => float.IsFinite(contentScale) && contentScale > 1f ? contentScale : 1f;

        /// The window's new size (points on macOS), to the game in its pixels.
        void Resized(Int2 points)
        {
            var s = GlfwPlatform.PointsToPixels(points, scale);
            Width = s.X;
            Height = s.Y;
            send(new RemoteInput { Kind = RemoteKind.Size, A = s.X, B = s.Y });
        }

        readonly ConcurrentQueue<TaskCompletionSourceLite> clipboardReads = new();

        sealed class TaskCompletionSourceLite
        {
            public string Text;
            public readonly ManualResetEventSlim Done = new();
        }

        /// The clipboard's text, read on the window's thread (at most 2 s).
        public string ReadClipboard()
        {
            var read = new TaskCompletionSourceLite();
            clipboardReads.Enqueue(read);
            glfwPostEmptyEvent();
            return read.Done.Wait(2000) ? read.Text ?? "" : "";
        }

        /// A request of the game's (any thread): applied on the window's thread.
        public void Post(RemoteControl control, byte[] payload)
        {
            controls.Enqueue((control, payload));
            glfwPostEmptyEvent();
        }

        void Apply()
        {
            while (controls.TryDequeue(out var c))
            {
                try
                {
                    Apply(c.Control, c.Payload);
                }
                catch (Exception e) when (e is AggregateException or InvalidOperationException or ArgumentException)
                {
                    log?.Invoke($"sandbox: the game's {c.Control.Kind} not applied: {e.Message}");
                }
            }
            ime?.Apply();
            while (controlsActions.TryDequeue(out var a)) a();
            while (clipboardReads.TryDequeue(out var read))
            {
                try { read.Text = Glfw.Clipboard ?? ""; }
                catch (Exception) { read.Text = ""; }
                read.Done.Set();
            }
        }

        void Apply(RemoteControl c, byte[] payload)
        {
            switch (c.Kind)
            {
                case RemoteControlKind.CursorMode:
                {
                    var mode = c.A switch { 1 => GLFW_CURSOR_HIDDEN, 2 => GLFW_CURSOR_DISABLED, 3 => GLFW_CURSOR_CAPTURED, _ => GLFW_CURSOR_NORMAL };
                    window.SetCursorMode(mode);
                    cursorShown = mode is GLFW_CURSOR_NORMAL or GLFW_CURSOR_CAPTURED;
                    if (win32Cursor != null) win32Cursor.Shown = cursorShown;
                    break;
                }
                case RemoteControlKind.CursorImage:
                    SetCursorImage(payload, c.A, c.B, c.C, c.D);
                    if (cursorImages++ == 0) log?.Invoke($"sandbox: the game's cursor {c.A}x{c.B} (hotspot {c.C},{c.D}) on the launcher's window");
                    break;
                case RemoteControlKind.CursorDefault:
                    win32Cursor?.Clear();
                    glfwSetCursor(window.Handle, 0);
                    if (customCursor != 0) glfwDestroyCursor(customCursor);
                    customCursor = 0;
                    break;
                case RemoteControlKind.Ime:
                    if (imeWanted != (c.A == 1) && imeChanges++ < 20)
                        log?.Invoke($"sandbox: the launcher's IME {(c.A == 1 ? $"on for the game's text field, its windows at {c.B},{c.C}" : "off")}{(ime == null ? " (no IME on this system's window)" : "")}");
                    imeWanted = c.A == 1;
                    imeCaret = (c.B, c.C);
                    break;
                case RemoteControlKind.Geometry:
                    Geometry(c.A, c.B, c.C, c.D, c.E);
                    log?.Invoke($"sandbox: the game's window {c.C}x{c.D} at {c.A},{c.B} ({(GeometryFlags)c.E}): the launcher's window is now {window.Size.X}x{window.Size.Y}{(scale != 1f ? $" points ({scale}x)" : "")} at {window.Position.X},{window.Position.Y}");
                    break;
                case RemoteControlKind.Hide:
                case RemoteControlKind.PresentSelf:
                    // GLFW doesn't hide a window that has a monitor.
                    if (!window.Monitor.IsNull) window.SetWindowed(window.Position, window.Size);
                    window.Visible = false;
                    break;
                case RemoteControlKind.Show:
                    if (window.Visible) break;
                    window.Visible = true;
                    log?.Invoke("sandbox: the launcher's window shows the restarted game");
                    break;
                case RemoteControlKind.Title:
                    window.SetTitle(BlockText(System.Text.Encoding.UTF8.GetString(payload)));
                    break;
                case RemoteControlKind.ClipboardSet:
                    Glfw.Clipboard = System.Text.Encoding.UTF8.GetString(payload);
                    break;
            }
        }

        static string BlockText(string s)
        {
            var b = new System.Text.StringBuilder(s.Length);
            foreach (char ch in s) b.Append(char.IsControl(ch) ? ' ' : ch);
            return b.ToString();
        }

        unsafe void SetCursorImage(byte[] rgba, int width, int height, int hotX, int hotY)
        {
            if (OperatingSystem.IsWindows())
            {
                win32Cursor ??= new Win32Cursor(Hwnd) { Shown = cursorShown };
                if (customCursor != 0)
                {
                    glfwSetCursor(window.Handle, 0);
                    glfwDestroyCursor(customCursor);
                    customCursor = 0;
                }
                if (win32Cursor.Set(rgba, width, height, hotX, hotY)) return;
                win32Cursor.Clear();
            }
            var cursor = Glfw.CreateCursor(rgba, width, height, hotX, hotY);
            glfwSetCursor(window.Handle, cursor);
            if (customCursor != 0) glfwDestroyCursor(customCursor);
            customCursor = cursor;
        }

        /// The game's hidden window's place, size and mode, taken by this one (its client area
        /// at x, y, width x height).
        void Geometry(int x, int y, int width, int height, int flags)
        {
            var f = (GeometryFlags)flags;
            bool fullscreen = (f & GeometryFlags.Fullscreen) != 0;
            // Linux and macOS: the game has no display (GLFW's null platform), so its place and
            // its monitor are made up; the window keeps the size asked for within the launcher's
            // own monitor's work area, centered there, or the whole monitor when full screen.
            if (!OperatingSystem.IsWindows() && Glfw.PrimaryMonitor is var monitor && !monitor.IsNull)
            {
                var (areaAt, area) = monitor.WorkArea;
                if (fullscreen)
                {
                    var mode = monitor.VideoMode;
                    (x, y, width, height) = (monitor.Position.X, monitor.Position.Y, mode.Width, mode.Height);
                    // Linux: the window manager is asked for full screen, or it keeps the window
                    // out of the desktop's panels (#237; GlfwPlatform.WindowManagerFullscreen).
                    if (OperatingSystem.IsLinux())
                    {
                        if (window.IsMaximized) window.Restore();
                        window.SetAttribute(GLFW_DECORATED, GLFW_FALSE);
                        window.SetFullscreen(monitor, new Int2(width, height), mode.RefreshRate);
                        return;
                    }
                }
                else
                {
                    // macOS: the game's pixels as this window's points.
                    var points = GlfwPlatform.PixelsToPoints(new Int2(width, height), scale);
                    (width, height) = (points.X, points.Y);
                    width = Math.Min(width, area.X);
                    height = Math.Min(height, area.Y);
                    x = areaAt.X + (area.X - width) / 2;
                    y = areaAt.Y + (area.Y - height) / 2;
                }
            }
            if (window.IsMaximized && (f & GeometryFlags.Maximized) == 0) window.Restore();
            window.SetAttribute(GLFW_DECORATED, (f & GeometryFlags.Decorated) != 0 && !fullscreen ? GLFW_TRUE : GLFW_FALSE);
            // Not floating (GLFW's topmost): the game's own fullscreen window isn't either, and a
            // topmost one stayed over the window Alt+Tab switched to.
            if ((f & GeometryFlags.Maximized) != 0) window.Maximize();
            else window.SetWindowed(new Int2(x, y), new Int2(width, height));
        }

        public void Close()
        {
            closing = true;
            if (thread == null)
            {
                MainDispatcher.RemovePump(Apply);
                MainDispatcher.Invoke(() =>
                {
                    win32Cursor?.Dispose();
                    ime?.Dispose();
                    window.Dispose();
                });
                return;
            }
            glfwPostEmptyEvent();
            thread.Join(2000);
        }

        /// Runs `action` on the window's thread (macOS: the main thread) and waits for it.
        public void OnWindowThread(Action action)
        {
            if (thread == null) MainDispatcher.Invoke(action);
            else
            {
                using var done = new ManualResetEventSlim();
                Exception failure = null;
                controlsActions.Enqueue(() =>
                {
                    try { action(); }
                    catch (Exception e) { failure = e; }
                    finally { done.Set(); }
                });
                glfwPostEmptyEvent();
                done.Wait();
                if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            }
        }

        readonly ConcurrentQueue<Action> controlsActions = new();
    }

    /// PROTOTYPE, Linux (ONI_TEST_SANDBOX_PRESENT=probe): the launcher presents a window of its
    /// own with OpenGL (a color that changes each second, swapped at vsync), beside the
    /// sandboxed game's, to see whether Steam's overlay, preloaded into the launcher, hooks a
    /// launcher that presents, and takes Shift+Tab there. Keys the window still receives are
    /// logged (the overlay takes them while it is open).
    internal sealed unsafe class LauncherProbeWindow
    {
        readonly Thread thread;
        volatile bool closing;

        /// Test runs (the test hooks' ONI_TEST_SANDBOX_PRESENT_ACTIVATE): seconds after which the
        /// launcher opens the overlay itself; -1 never.
        public static int ActivateAfter = -1;

        public LauncherProbeWindow(int width, int height, Action<string> log)
        {
            thread = new Thread(() =>
            {
                try
                {
                    GlfwPlatform.Initialize();
                    glfwDefaultWindowHints();
                    glfwWindowHint(GLFW_CLIENT_API, GLFW_OPENGL_API);
                    glfwWindowHint(GLFW_CONTEXT_VERSION_MAJOR, 3);
                    glfwWindowHint(GLFW_CONTEXT_VERSION_MINOR, 3);
                    glfwWindowHint(GLFW_FOCUS_ON_SHOW, GLFW_TRUE);
                    var window = new GlfwWindow("Oxygen Not Included (launcher probe)", new Int2(width, height));
                    window.Position = new Int2(0, 0);
                    glfwMakeContextCurrent(window.Handle);
                    glfwSwapInterval(1);
                    var clearColor = (delegate* unmanaged<float, float, float, float, void>)Glfw.GetProcAddress("glClearColor"u8);
                    var clear = (delegate* unmanaged<uint, void>)Glfw.GetProcAddress("glClear"u8);
                    window.OnKey += (key, scancode, action, mods) => log($"sandbox: probe window: key {key} {action} mods {mods}");
                    window.OnFocus += focused => log($"sandbox: probe window: focus {focused}");
                    log($"sandbox: probe window {width}x{height} (OpenGL, launcher process {Environment.ProcessId}); LD_PRELOAD={Environment.GetEnvironmentVariable("LD_PRELOAD")}");
                    long frames = 0;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    // Test: the overlay opened as the game's ActivateGameOverlay would open it
                    // through the broker (Valve's library, already loaded and started here).
                    int activateAt = ActivateAfter;
                    while (!closing)
                    {
                        if (activateAt >= 0 && clock.ElapsedMilliseconds >= activateAt * 1000L)
                        {
                            activateAt = -1;
                            log("sandbox: probe window: " + ActivateOverlay());
                        }
                        int second = (int)(clock.ElapsedMilliseconds / 1000);
                        clearColor((second % 3) == 0 ? 0.8f : 0.1f, (second % 3) == 1 ? 0.8f : 0.1f, (second % 3) == 2 ? 0.8f : 0.1f, 1f);
                        clear(0x4000);
                        glfwSwapBuffers(window.Handle);
                        Glfw.PollEvents();
                        if (++frames % 600 == 0) log($"sandbox: probe window: {frames} swaps, {frames / clock.Elapsed.TotalSeconds:F1} a second");
                    }
                    window.Dispose();
                }
                catch (Exception e)
                {
                    log($"sandbox: probe window failed: {e.Message}");
                }
            })
            { IsBackground = true, Name = "Launcher probe window" };
            thread.Start();
        }

        public void Close()
        {
            closing = true;
            thread.Join(2000);
        }

        static string ActivateOverlay()
        {
            if (!System.Runtime.InteropServices.NativeLibrary.TryLoad("libsteam_api.so", out IntPtr lib)) return "no libsteam_api.so loaded";
            if (!System.Runtime.InteropServices.NativeLibrary.TryGetExport(lib, "SteamAPI_SteamFriends_v017", out IntPtr friendsFn)
                || !System.Runtime.InteropServices.NativeLibrary.TryGetExport(lib, "SteamAPI_ISteamFriends_ActivateGameOverlay", out IntPtr activate))
                return "no SteamAPI_SteamFriends_v017 or ActivateGameOverlay";
            IntPtr friends = ((delegate* unmanaged<IntPtr>)friendsFn)();
            if (friends == IntPtr.Zero) return "SteamFriends is null";
            var dialog = System.Text.Encoding.UTF8.GetBytes("Friends\0");
            fixed (byte* d = dialog) ((delegate* unmanaged<IntPtr, byte*, void>)activate)(friends, d);
            return "ActivateGameOverlay(\"Friends\") called in the launcher";
        }
    }
}
