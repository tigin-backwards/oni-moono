#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using OniMoono.Desktop.Gl;

namespace OniMoono.Host.Sandbox
{
    /// PROTOTYPE (docs/research/sandbox-overlay.md): the launcher presents the sandboxed game's
    /// pictures and owns its visible window, so that Steam's overlay, loaded into the launcher,
    /// hooks a swap chain and a window there. On with ONI_TEST_SANDBOX_PRESENT=launcher (Windows,
    /// Vulkan through DXGI). Three ways over the launcher's pipe:
    /// - `present-window` (JSON): the game's hidden window's place, size and title; the launcher
    ///   opens its own window there.
    /// - `present-input` (a lasting connection, launcher to game): GLFW's events of that window,
    ///   40-byte RemoteInput records.
    /// - `present` (a lasting connection, the game's presenter thread): binary requests, a shared
    ///   texture (op 2: LUID, width, height; the answer an NT handle duplicated into the game) and
    ///   a picture to present (op 3: width, height, sync interval; the answer the refresh period
    ///   and the wait after the present).
    internal static class SandboxPresent
    {
        /// The launcher's word to the game it starts (and to its own later starts).
        public const string Variable = "ONI_MOONO_SANDBOX_PRESENT";

        /// Test runs: the test hooks' ONI_TEST_SANDBOX_PRESENT ("game": as --sandbox-present-game;
        /// on Linux "probe": the launcher's own probe window, docs/research/sandbox-overlay.md);
        /// null otherwise.
        public static string? TestSetting;

        /// Test runs: the camera trace's file (the test hooks' ONI_TEST_CAMERA_TRACE), where the
        /// launcher traces the game's pictures it presents with the smooth camera off; else null.
        public static string? TracePath;

        /// `--sandbox-present-game` (Options): the game presents its pictures itself in the
        /// sandbox, as before the launcher did (diagnosis; docs/SANDBOX.md).
        public static bool GameOption;

        /// The game: its launcher presents (the launcher's word in its environment).
        public static bool InGame => (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            && Environment.GetEnvironmentVariable(Variable) == "launcher";

        /// The launcher: whether it may present at all (not turned off).
        public static bool Allowed => !GameOption && TestSetting != "game";

        /// The launcher, before it starts the game: null when it presents the game's pictures,
        /// else why the game presents them itself. The renderer is known only as chosen: the game
        /// may still fall back to OpenGL on Windows (Gl.RemotePresent.GiveUp). On Linux and macOS
        /// the game then has no display, so what it would draw with is checked here.
        public static string? WhyNot(Options options, PlayerSettings settings)
        {
            if (GameOption) return "--sandbox-present-game";
            if (TestSetting == "game") return "a test run's setting";
            string renderer = options.Renderer ?? settings.Renderer ?? OniMoono.Desktop.Renderers.Auto;
            if (renderer == OniMoono.Desktop.Renderers.OpenGl) return "OpenGL draws to the game's own window";
            if (OperatingSystem.IsMacOS() && renderer is not (OniMoono.Desktop.Renderers.Auto or OniMoono.Desktop.Renderers.Metal))
                return $"the launcher presents Metal's pictures on macOS, and {renderer} was chosen";
            if (OperatingSystem.IsLinux())
                return OniMoono.Desktop.Vulkan.LauncherVkPresenter.Probe(softwareAllowed: renderer == OniMoono.Desktop.Renderers.Vulkan);
            return null;
        }

        public const int MostSide = 16384;
    }

    /// The game's side.
    internal sealed class SandboxPresentClient : IRemotePresenter
    {
        Stream? present;
        readonly byte[] buffer = new byte[64];

        public string? WindowMade(IntPtr handle, int x, int y, int width, int height, int flags, string title, Action<RemoteInput> input)
        {
            try
            {
                var answer = BrokerClient.Call(new JsonObject
                {
                    ["op"] = "present-window", ["handle"] = (long)handle, ["x"] = x, ["y"] = y, ["width"] = width, ["height"] = height, ["flags"] = flags, ["title"] = title,
                });
                if (answer["ok"]?.GetValue<bool>() != true) return answer["message"]?.GetValue<string>() ?? "refused";
                var stream = BrokerClient.Open();
                BrokerProtocol.Write(stream, new JsonObject { ["op"] = "present-input" }, ReadOnlySpan<byte>.Empty);
                new Thread(() =>
                {
                    var record = new byte[RemoteInput.Size];
                    try
                    {
                        while (true)
                        {
                            stream.ReadExactly(record);
                            var e = RemoteInput.Read(record);
                            if (e.E is < 0 or > RemotePresent.MostComposition * 2) return;
                            if (e.E > 0)
                            {
                                var text = new byte[e.E];
                                stream.ReadExactly(text);
                                e.Text = Encoding.Unicode.GetString(text);
                            }
                            else if (e.Kind == RemoteKind.Composition) e.Text = "";
                            input(e);
                        }
                    }
                    catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException) { }
                })
                { IsBackground = true, Name = "Launcher window input" }.Start();
                return null;
            }
            catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException)
            {
                return e.Message;
            }
        }

        readonly BlockingCollection<(RemoteControl, byte[]?)> controls = new(1024);
        Thread? controlSender;

        /// Sent in order on a thread of its own; past 1,024 waiting, the rest are dropped.
        public void Control(RemoteControl control, byte[]? payload = null)
        {
            lock (controls)
            {
                if (controlSender == null)
                {
                    controlSender = new Thread(() =>
                    {
                        try
                        {
                            using var stream = BrokerClient.Open();
                            BrokerProtocol.Write(stream, new JsonObject { ["op"] = "present-control" }, ReadOnlySpan<byte>.Empty);
                            var head = new byte[RemoteControl.Size];
                            foreach (var (c, p) in controls.GetConsumingEnumerable())
                            {
                                c.Write(head);
                                stream.Write(head);
                                if (p != null) stream.Write(p, 0, c.PayloadLength());
                                stream.Flush();
                            }
                        }
                        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
                    })
                    { IsBackground = true, Name = "Launcher window requests" };
                    controlSender.Start();
                }
            }
            if (control.PayloadLength() is var n && (n < 0 || n > 0 && (payload == null || payload.Length < n))) return;
            controls.TryAdd((control, payload));
        }

        System.Net.Sockets.Socket? presentSocket;

        Stream Present()
        {
            if (present != null) return present;
            if (BrokerClient.PipeName is { } name && name.StartsWith('/'))
            {
                presentSocket = BrokerClient.Socket(name);
                present = new System.Net.Sockets.NetworkStream(presentSocket, ownsSocket: true);
            }
            else present = BrokerClient.Open();
            BrokerProtocol.Write(present, new JsonObject { ["op"] = "present" }, ReadOnlySpan<byte>.Empty);
            return present;
        }

        public IntPtr Texture(long luid, int width, int height, out string reason)
        {
            reason = "";
            try
            {
                var s = Present();
                var b = buffer.AsSpan();
                b[0] = 2;
                BinaryPrimitives.WriteInt64LittleEndian(b[1..], luid);
                BinaryPrimitives.WriteInt32LittleEndian(b[9..], width);
                BinaryPrimitives.WriteInt32LittleEndian(b[13..], height);
                s.Write(b[..17]);
                s.Flush();
                if (!Status(s, out reason)) return IntPtr.Zero;
                s.ReadExactly(b[..8]);
                return (IntPtr)BinaryPrimitives.ReadInt64LittleEndian(b);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException)
            {
                reason = e.Message;
                return IntPtr.Zero;
            }
        }

        public string ClipboardGet()
        {
            try
            {
                var (answer, body) = BrokerClient.Call(new JsonObject { ["op"] = "present-clipboard" }, ReadOnlySpan<byte>.Empty);
                return answer["ok"]?.GetValue<bool>() == true && body.Length <= RemotePresent.MostClipboard ? Encoding.UTF8.GetString(body) : "";
            }
            catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException)
            {
                return "";
            }
        }

        public RemoteDisplay? Display()
        {
            try
            {
                var answer = BrokerClient.Call(new JsonObject { ["op"] = "present-display" });
                return answer["ok"]?.GetValue<bool>() == true ? RemoteDisplay.FromJson(answer["display"] as JsonObject) : null;
            }
            catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException or InvalidOperationException or FormatException)
            {
                return null;
            }
        }

        public bool TextureShm(int width, int height, out int fd, out int bytesPerRow, out long length, out string reason)
        {
            fd = -1;
            bytesPerRow = 0;
            length = 0;
            reason = "";
            try
            {
                var s = Present();
                if (presentSocket == null) { reason = "not a socket"; return false; }
                var b = new byte[16];
                b[0] = 5;
                BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(1), width);
                BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(5), height);
                s.Write(b, 0, 9);
                s.Flush();
                if (!Status(s, out reason)) return false;
                s.ReadExactly(b.AsSpan(0, 12));
                bytesPerRow = BinaryPrimitives.ReadInt32LittleEndian(b);
                length = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(4));
                fd = (int)Steam.UnixDescriptors.Receive(presentSocket);
                if (fd < 0) { reason = "the launcher's descriptor did not arrive"; return false; }
                if (bytesPerRow < width * 4 || length < (long)bytesPerRow * height) { reason = "the launcher's memory is too small"; return false; }
                return true;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException or System.Net.Sockets.SocketException)
            {
                reason = e.Message;
                return false;
            }
        }

        public bool TextureFd(byte[] deviceUuid, byte[] driverUuid, int width, int height, bool semaphores, out RemoteFdTexture texture, out string reason)
        {
            texture = new RemoteFdTexture { MemoryFd = -1, ReadyFd = -1, FreeFd = -1, MemoryType = -1 };
            reason = "";
            try
            {
                var s = Present();
                if (presentSocket == null) { reason = "not a socket"; return false; }
                var b = new byte[42];
                b[0] = 4;
                b[41] = (byte)(semaphores ? 1 : 0);
                deviceUuid.AsSpan(0, 16).CopyTo(b.AsSpan(1));
                driverUuid.AsSpan(0, 16).CopyTo(b.AsSpan(17));
                BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(33), width);
                BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(37), height);
                s.Write(b);
                s.Flush();
                if (!Status(s, out reason)) return false;
                s.ReadExactly(b.AsSpan(0, 13));
                texture.Size = (ulong)BinaryPrimitives.ReadInt64LittleEndian(b);
                texture.MemoryType = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(8));
                bool withSemaphores = b[12] != 0;
                texture.MemoryFd = (int)Steam.UnixDescriptors.Receive(presentSocket);
                if (withSemaphores)
                {
                    texture.ReadyFd = (int)Steam.UnixDescriptors.Receive(presentSocket);
                    texture.FreeFd = (int)Steam.UnixDescriptors.Receive(presentSocket);
                }
                if (texture.MemoryFd < 0 || withSemaphores && (texture.ReadyFd < 0 || texture.FreeFd < 0)) { reason = "the launcher's descriptors did not arrive"; return false; }
                return true;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException or System.Net.Sockets.SocketException)
            {
                reason = e.Message;
                return false;
            }
        }

        public bool Show(int width, int height, int interval, out long period, out long lastWait, out string failure)
        {
            period = lastWait = 0;
            try
            {
                var s = Present();
                var b = buffer.AsSpan();
                b[0] = 3;
                BinaryPrimitives.WriteInt32LittleEndian(b[1..], width);
                BinaryPrimitives.WriteInt32LittleEndian(b[5..], height);
                BinaryPrimitives.WriteInt32LittleEndian(b[9..], interval);
                s.Write(b[..13]);
                s.Flush();
                if (!Status(s, out failure)) return false;
                s.ReadExactly(b[..16]);
                period = BinaryPrimitives.ReadInt64LittleEndian(b);
                lastWait = BinaryPrimitives.ReadInt64LittleEndian(b[8..]);
                return true;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException)
            {
                failure = e.Message;
                return false;
            }
        }

        public bool CameraStart(int width, int height, out string reason)
        {
            try
            {
                var s = Present();
                var b = buffer.AsSpan();
                b[0] = 6;
                BinaryPrimitives.WriteInt32LittleEndian(b[1..], width);
                BinaryPrimitives.WriteInt32LittleEndian(b[5..], height);
                s.Write(b[..9]);
                s.Flush();
                return Status(s, out reason);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException)
            {
                reason = e.Message;
                return false;
            }
        }

        byte[]? frameBytes;
        int sentBindings = -1;

        public int? CameraHandOver(in OniMoono.Desktop.Vulkan.NativeAsyncCamera.Frame frame, uint timeout, out string failure)
        {
            TestHookSeam.CameraHandingOver?.Invoke();
            try
            {
                var s = Present();
                // The camera bindings, when they changed: the launcher reads them before the frame.
                if (OniMoono.Engine.Rendering.AsyncCamera.CameraBindings?.Invoke() is { Length: > 1 } bindings && bindings[0] != sentBindings)
                {
                    var head = new byte[5 + 4 * (bindings.Length - 1)];
                    head[0] = 13;
                    BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(1), bindings.Length - 1);
                    for (int i = 1; i < bindings.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(1 + 4 * i), bindings[i]);
                    s.Write(head);
                    sentBindings = bindings[0];
                }
                int size = System.Runtime.CompilerServices.Unsafe.SizeOf<OniMoono.Desktop.Vulkan.NativeAsyncCamera.Frame>();
                frameBytes ??= new byte[5 + size];
                frameBytes[0] = 7;
                BinaryPrimitives.WriteUInt32LittleEndian(frameBytes.AsSpan(1), timeout);
                System.Runtime.InteropServices.MemoryMarshal.Write(frameBytes.AsSpan(5), in frame);
                s.Write(frameBytes);
                s.Flush();
                if (!Status(s, out failure)) return null;
                var b = buffer.AsSpan();
                s.ReadExactly(b[..4]);
                return BinaryPrimitives.ReadInt32LittleEndian(b);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException)
            {
                failure = e.Message;
                return null;
            }
        }

        public bool CameraImage(int kind, byte[] pixels, int width, int height)
        {
            try
            {
                var s = Present();
                if (pixels == null || (long)width * height * 4 > pixels.Length) width = height = 0;
                var b = buffer.AsSpan();
                b[0] = 8;
                BinaryPrimitives.WriteInt32LittleEndian(b[1..], kind);
                BinaryPrimitives.WriteInt32LittleEndian(b[5..], width);
                BinaryPrimitives.WriteInt32LittleEndian(b[9..], height);
                s.Write(b[..13]);
                if (width * height > 0) s.Write(pixels!, 0, width * height * 4);
                s.Flush();
                return Status(s, out _);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException)
            {
                return false;
            }
        }

        public bool CameraStats(out OniMoono.Desktop.Vulkan.NativeAsyncCamera.Stats stats, out OniMoono.Desktop.Vulkan.CameraMotionReport motion)
        {
            stats = default;
            motion = default;
            try
            {
                var s = Present();
                buffer[0] = 9;
                s.Write(buffer, 0, 1);
                s.Flush();
                if (!Status(s, out _)) return false;
                int statsSize = System.Runtime.CompilerServices.Unsafe.SizeOf<OniMoono.Desktop.Vulkan.NativeAsyncCamera.Stats>();
                var answer = new byte[statsSize + System.Runtime.CompilerServices.Unsafe.SizeOf<OniMoono.Desktop.Vulkan.CameraMotionReport>()];
                s.ReadExactly(answer);
                stats = System.Runtime.InteropServices.MemoryMarshal.Read<OniMoono.Desktop.Vulkan.NativeAsyncCamera.Stats>(answer);
                motion = System.Runtime.InteropServices.MemoryMarshal.Read<OniMoono.Desktop.Vulkan.CameraMotionReport>(answer.AsSpan(statsSize));
                return true;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException)
            {
                return false;
            }
        }

        public bool CameraTarget(int width, int height, out OniMoono.Desktop.Vulkan.CameraTarget target, out string reason)
        {
            target = new() { Fd = -1 };
            try
            {
                var s = Present();
                if (presentSocket == null) { reason = "not a socket"; return false; }
                var b = buffer.AsSpan();
                b[0] = 11;
                BinaryPrimitives.WriteInt32LittleEndian(b[1..], width);
                BinaryPrimitives.WriteInt32LittleEndian(b[5..], height);
                s.Write(b[..9]);
                s.Flush();
                if (!Status(s, out reason)) return false;
                s.ReadExactly(b[..25]);
                target.Width = BinaryPrimitives.ReadInt32LittleEndian(b);
                target.Height = BinaryPrimitives.ReadInt32LittleEndian(b[4..]);
                target.MemoryType = BinaryPrimitives.ReadInt32LittleEndian(b[8..]);
                target.AllocationSize = BinaryPrimitives.ReadUInt64LittleEndian(b[12..]);
                target.Serial = BinaryPrimitives.ReadInt32LittleEndian(b[20..]);
                if (b[24] == 1)
                {
                    target.Fd = (int)Steam.UnixDescriptors.Receive(presentSocket);
                    if (target.Fd < 0) { reason = "the launcher's descriptor did not arrive"; return false; }
                }
                return true;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException or System.Net.Sockets.SocketException)
            {
                reason = e.Message;
                return false;
            }
        }

        public bool CameraAcquire()
        {
            try
            {
                var s = Present();
                buffer[0] = 12;
                s.Write(buffer, 0, 1);
                s.Flush();
                return Status(s, out _);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException)
            {
                return false;
            }
        }

        public void CameraStop()
        {
            try
            {
                var s = Present();
                buffer[0] = 10;
                s.Write(buffer, 0, 1);
                s.Flush();
                Status(s, out _);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException) { }
        }

        bool Status(Stream s, out string reason)
        {
            var b = buffer.AsSpan();
            s.ReadExactly(b[..4]);
            int n = BinaryPrimitives.ReadInt32LittleEndian(b);
            reason = "";
            if (n == 0) return true;
            var text = new byte[Math.Clamp(n, 0, 4096)];
            s.ReadExactly(text);
            reason = Encoding.UTF8.GetString(text);
            return false;
        }
    }

    /// The launcher's side (Windows): its window, its D3D11 device and swap chain, the shared
    /// texture. Everything the game sends is a few integers, each bounded here.
    internal sealed unsafe class SandboxPresentServer : IDisposable
    {
        const uint MutexTimeoutMilliseconds = 1000;

        readonly bool noFocus;
        readonly Action<string> log;
        LauncherWindow? window;
        readonly BlockingCollection<RemoteInput> events = new(4096);
        DxgiSwapChain? chain;
        void* shared, keyedMutex;
        int capacityWidth, capacityHeight, shows;
        // Show's own times (Stopwatch ticks): AcquireSync, the copy and present, the wait.
        long acquireTicks, presentTicks;

        /// macOS: where the shared memory's file is made (and at once deleted).
        public string? PrivateFolder;
        OniMoono.Desktop.Metal.LauncherMetalPresenter? metal;
        Steam.SteamMemory? metalMemory;

        public SandboxPresentServer(bool noFocus, Action<string> log)
        {
            this.noFocus = noFocus;
            this.log = log;

        }

        /// The game's hidden window (checked: the running game's), for the hang check at close.
        IntPtr gameWindow;
        IntPtr child;
        int childPid;

        public void SetChild(IntPtr process, int pid)
        {
            child = process;
            childPid = pid;
            gameWindow = IntPtr.Zero;
        }

        public JsonObject Window(JsonObject request)
        {
            int Int(string name, int min, int max) => request[name] is JsonValue v && v.TryGetValue<int>(out int i) ? Math.Clamp(i, min, max) : min;
            int x = Int("x", -32768, 32767), y = Int("y", -32768, 32767), w = Int("width", 1, SandboxPresent.MostSide), h = Int("height", 1, SandboxPresent.MostSide);
            int flags = Int("flags", 0, 7);
            string title = request["title"] is JsonValue t && t.TryGetValue<string>(out var s) ? BlockLog.Clean(s, 100) : "Oxygen Not Included";
            // The game's hidden window, kept only when it is the running game's.
            if (OperatingSystem.IsWindows() && request["handle"] is JsonValue hv && hv.TryGetValue<long>(out long handle) && handle != 0
                && GetWindowThreadProcessId((IntPtr)handle, out int owner) != 0 && owner == childPid)
                gameWindow = (IntPtr)handle;
            // A restarted game finds the window of its earlier start, which takes its place again
            // and shows (its earlier start hid it as it quit).
            if (window != null)
            {
                window.Post(new RemoteControl { Kind = RemoteControlKind.Geometry, A = x, B = y, C = w, D = h, E = flags }, []);
                window.Post(new RemoteControl { Kind = RemoteControlKind.Show }, []);
                return new JsonObject { ["ok"] = true };
            }
            try
            {
                window = new LauncherWindow(x, y, w, h, flags, title, noFocus, Forward, log) { CloseHung = CloseHung };
            }
            catch (InvalidOperationException e)
            {
                return new JsonObject { ["ok"] = false, ["error"] = "window", ["message"] = e.Message };
            }
            return new JsonObject { ["ok"] = true };
        }

        /// `present-display` (Linux and macOS): the launcher's monitor, which the game, without a
        /// display, takes for its own. Read on the window's thread once it has one; before (the
        /// game asks before its window), on macOS on the main thread, which GLFW's Cocoa platform
        /// requires (MainDispatcher), elsewhere on the caller's, which is then the only one using
        /// GLFW.
        public JsonObject Display()
        {
            RemoteDisplay? display = null;
            try
            {
                if (window != null) window.OnWindowThread(() => display = RemoteDisplay.Read());
                else if (OperatingSystem.IsMacOS())
                {
                    if (MainDispatcher.Active)
                        MainDispatcher.Invoke(() =>
                        {
                            display = RemoteDisplay.Read();
                            MainDispatcher.GlfwStarted();
                        });
                }
                else lock (displayLock) display = RemoteDisplay.Read();
            }
            catch (InvalidOperationException e)
            {
                log($"sandbox: the launcher's monitor could not be read: {e.Message}");
            }
            return display == null ? new JsonObject { ["ok"] = false } : new JsonObject { ["ok"] = true, ["display"] = display.ToJson() };
        }

        readonly object displayLock = new();

        /// `present-clipboard`: the launcher's clipboard text, for the game without a display.
        public (JsonObject, byte[]) Clipboard()
        {
            if (window == null) return (new JsonObject { ["ok"] = false }, []);
            var bytes = Encoding.UTF8.GetBytes(window.ReadClipboard());
            return bytes.Length <= RemotePresent.MostClipboard ? (new JsonObject { ["ok"] = true }, bytes) : (new JsonObject { ["ok"] = false }, []);
        }

        /// The close button while the game's window does not answer Windows (as Windows' "not
        /// responding" ghost would offer): the player may end the game. True when handled here.
        bool CloseHung()
        {
            if (!OperatingSystem.IsWindows() || gameWindow == IntPtr.Zero || !IsHungAppWindow(gameWindow)) return false;
            bool end = Environment.GetEnvironmentVariable(OniMoono.Host.Launch.DesktopDialog.NoDialogVariable) == "1"
                || MessageBoxW(window?.Hwnd ?? IntPtr.Zero, "Oxygen Not Included is not responding.\n\nEnd it now? Anything not saved is lost.", "Oxygen Not Included", 0x4 | 0x30 | 0x100) == 6;
            log($"sandbox: closed while the game did not answer Windows; {(end ? "the game was ended (0xCFFFFFFF)" : "the player waits")}");
            if (end && child != IntPtr.Zero) TerminateProcess(child, 0xCFFFFFFF);
            return true;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr window);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int pid);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint code);

        /// `present-control`: the game's requests of the window, each checked (RemoteControl.PayloadLength)
        /// before anything more is read; one out of range ends the connection.
        public void ServeControl(Stream stream)
        {
            var head = new byte[RemoteControl.Size];
            while (true)
            {
                try { stream.ReadExactly(head); }
                catch (EndOfStreamException) { return; }
                var c = RemoteControl.Read(head);
                int n = c.PayloadLength();
                if (n < 0)
                {
                    log($"sandbox: the game sent a window request out of range ({(int)c.Kind}); its requests are no longer read");
                    return;
                }
                var payload = new byte[n];
                stream.ReadExactly(payload);
                window?.Post(c, payload);
            }
        }

        /// A window event to the game; a pointer button goes after the view the async camera's
        /// display thread shows at that moment, which the game picks and grips in.
        void Forward(RemoteInput e)
        {
            // Not the pointer's moves: the display thread reads the system's pointer (GetCursorPos),
            // not the window's messages. Held each 8 ms move of a posted drag woke an idle thread
            // late again and froze the test pointer 100 to 185 ms, a drag freeze no player sees.
            if (TestHookSeam.SandboxInputTaking is { } taking && e.Kind is RemoteKind.Key or RemoteKind.Button or RemoteKind.Scroll) taking();
            // A pan button's press grips the view shown: the display holds it there until the
            // steer is in, so no picture drawn meanwhile goes past it (CameraSteer.Button).
            bool grips = e.Kind == RemoteKind.Button && e.B == 1 && e.A is 1 or 2 && camera != IntPtr.Zero;
            var shown = grips ? Grip() : e.Kind == RemoteKind.Button ? ShownView() : default;
            try { Steer(e, shown); }
            finally { if (grips) ReleaseGrip(); }
        }

        void Steer(RemoteInput e, (int Generation, OniMoono.Engine.Rendering.AsyncCamera.Area View) shown)
        {
            if (e.Kind == RemoteKind.Button && camera != IntPtr.Zero) events.TryAdd(RemotePresent.CameraViewRecord(shown.Generation, shown.View.Left, shown.View.Bottom, shown.View.Width, shown.View.Height));
            // Pan keys and the wheel move the view here at once (CameraSteer); the game
            // still gets them, numbered, and each frame says which it took.
            double now = (double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;
            if (e.Kind is RemoteKind.Key or RemoteKind.Button or RemoteKind.Scroll) now = steer.Ordered(now);
            bool steers = false;
            switch (e.Kind)
            {
                case RemoteKind.Key:
                    // A pan key's up can count from the picture drawn last (CameraSteer.Key).
                    double at = now;
                    steers = steer.Key((int)(e.KeyCode ?? OniMoono.Desktop.KeyMap.ToUnity((OniMoono.Desktop.Glfw.GlfwKey)e.A)), e.C, ref at, out ushort key, e.C == 0 ? DrawnFor() : 0);
                    (e.X, e.Y) = (at, key);
                    break;
                case RemoteKind.Button:
                    steers = steer.Button(e.A, e.B, now, camera != IntPtr.Zero ? shown.View : default, out ushort button, shown.Generation);
                    (e.X, e.Y) = (now, button);
                    break;
                case RemoteKind.Scroll:
                    steers = steer.Scroll(e.Y, now, out ushort turn);
                    e.A = turn;
                    e.ScrollTime = now;
                    break;
                case RemoteKind.CursorPos when window is { Width: > 0, Height: > 0 } w:
                    steers = steer.Pointer(e.X / w.Width, e.Y / w.Height);
                    TestHookSeam.SandboxPointer?.Invoke(-1, 0, e.X / w.Width, e.Y / w.Height);
                    break;
            }
            if (e.Kind == RemoteKind.Button) TestHookSeam.SandboxPointer?.Invoke(e.A, e.B, 0, 0);
            events.TryAdd(e);
            if (steers) SteerCamera(now);
        }

        readonly OniMoono.Desktop.CameraSteer steer = new();
        // The display thread's last frame as the game sent it, and the handovers so far
        // (camera_steer's check that the frame is the one shown); under steerGate, as `camera`
        // is when it changes.
        readonly object steerGate = new();
        OniMoono.Desktop.Vulkan.NativeAsyncCamera.Frame steerFrame;
        bool steerReady;
        uint handovers;

        /// The thread's trajectory again from the last frame and the events it did not take
        /// (`time`: the event's, for the latency count; 0 after a handover).
        void SteerCamera(double time)
        {
            lock (steerGate)
            {
                if (camera == IntPtr.Zero || !steerReady) return;
                var f = steer.Steer(steerFrame, out bool changed, out _);
                if (!changed && time > 0) return;
                if (OperatingSystem.IsLinux()) OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.Steer(camera, handovers, f, time);
                else if (OperatingSystem.IsWindows()) OniMoono.Desktop.Vulkan.NativeAsyncCamera.camera_steer(camera, handovers, f, time);
            }
        }

        /// `present-input`: the window's events to the game until it closes the connection.
        public void ServeInput(Stream stream)
        {
            var record = new byte[RemoteInput.Size];
            foreach (var e in events.GetConsumingEnumerable())
            {
                e.Write(record);
                stream.Write(record);
                if (e.E > 0) stream.Write(Encoding.Unicode.GetBytes(e.Text!));
                stream.Flush();
            }
        }

        /// `present`: the presenter thread's requests until the game closes the connection. The
        /// display thread stops with it: on its own it would go on panning by the last frame's
        /// keys and the launcher's, with no game frame to correct it.
        public void ServePresent(Stream stream, IntPtr child, System.Net.Sockets.Socket? socket = null)
        {
            try { ServePresentRequests(stream, child, socket); }
            finally { StopCamera(); }
        }

        void ServePresentRequests(Stream stream, IntPtr child, System.Net.Sockets.Socket? socket)
        {
            var b = new byte[32];
            while (true)
            {
                try { stream.ReadExactly(b.AsSpan(0, 1)); }
                catch (EndOfStreamException) { return; }
                switch (b[0])
                {
                    case 2 when OperatingSystem.IsWindows():
                    {
                        stream.ReadExactly(b.AsSpan(0, 16));
                        long luid = BinaryPrimitives.ReadInt64LittleEndian(b);
                        int w = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(8)), h = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(12));
                        if (w < 1 || h < 1 || w > SandboxPresent.MostSide || h > SandboxPresent.MostSide) { Fail(stream, "bad size"); return; }
                        string? why = MakeShared(luid, w, h, child, out IntPtr handle);
                        if (why != null) { Fail(stream, why); continue; }
                        BinaryPrimitives.WriteInt32LittleEndian(b, 0);
                        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(4), (long)handle);
                        stream.Write(b, 0, 12);
                        stream.Flush();
                        break;
                    }
                    case 3:
                    {
                        stream.ReadExactly(b.AsSpan(0, 12));
                        int w = BinaryPrimitives.ReadInt32LittleEndian(b), h = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4)), interval = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(8));
                        if (w < 1 || h < 1 || w > capacityWidth || h > capacityHeight || interval is < 0 or > 4) { Fail(stream, "bad picture"); return; }
                        long period = 0, lastWait = 0;
                        string? why;
                        StopCamera();
                        if (OperatingSystem.IsWindows())
                        {
                            why = Show(w, h, interval);
                            if (why == null) (period, lastWait) = (chain!.RefreshPeriod, chain.LastWait);
                        }
                        else if (OperatingSystem.IsMacOS() && metal != null)
                        {
                            long t0 = Stopwatch.GetTimestamp();
                            why = metal.Show(w, h, interval);
                            Count(0, Stopwatch.GetTimestamp() - t0);
                        }
                        else if (OperatingSystem.IsLinux() && vulkan != null)
                        {
                            long t0 = Stopwatch.GetTimestamp();
                            why = vulkan.Show(w, h, interval);
                            Count(0, Stopwatch.GetTimestamp() - t0);
                        }
                        else why = "no presenter";
                        if (why != null) { Fail(stream, why); continue; }
                        BinaryPrimitives.WriteInt32LittleEndian(b, 0);
                        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(4), period);
                        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(12), lastWait);
                        stream.Write(b, 0, 20);
                        stream.Flush();
                        break;
                    }
                    // Linux: the image and its semaphores, made by the launcher on the game's GPU
                    // (its device and driver UUIDs), sent as descriptors after the answer.
                    case 4 when OperatingSystem.IsLinux() && socket != null:
                    {
                        stream.ReadExactly(b.AsSpan(0, 32));
                        var deviceUuid = b.AsSpan(0, 16).ToArray();
                        var driverUuid = b.AsSpan(16, 16).ToArray();
                        stream.ReadExactly(b.AsSpan(0, 9));
                        int w = BinaryPrimitives.ReadInt32LittleEndian(b), h = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4));
                        bool semaphores = b[8] == 1;
                        if (w < 1 || h < 1 || w > SandboxPresent.MostSide || h > SandboxPresent.MostSide) { Fail(stream, "bad size"); return; }
                        if (window == null) { Fail(stream, "no window"); continue; }
                        if (vulkan == null)
                        {
                            vulkan = OniMoono.Desktop.Vulkan.LauncherVkPresenter.Create(window.Native, () => (window.Width, window.Height), deviceUuid, driverUuid, out string reason);
                            if (vulkan == null) { Fail(stream, reason); continue; }
                            log($"sandbox: the launcher presents with Vulkan on {vulkan.Description}");
                        }
                        string? why = vulkan.MakeShared(w, h, semaphores, out var texture);
                        if (why != null) { Fail(stream, why); continue; }
                        capacityWidth = w;
                        capacityHeight = h;
                        BinaryPrimitives.WriteInt32LittleEndian(b, 0);
                        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(4), (long)texture.Size);
                        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12), texture.MemoryType);
                        b[16] = (byte)(texture.ReadyFd >= 0 ? 1 : 0);
                        stream.Write(b, 0, 17);
                        stream.Flush();
                        foreach (int fd in new[] { texture.MemoryFd, texture.ReadyFd, texture.FreeFd })
                        {
                            if (fd < 0) continue;
                            Steam.UnixDescriptors.Send(socket, fd);
                            CloseFd(fd);
                        }
                        break;
                    }
                    // macOS: memory the launcher shares for the pictures, sent as a descriptor.
                    case 5 when OperatingSystem.IsMacOS() && socket != null:
                    {
                        stream.ReadExactly(b.AsSpan(0, 8));
                        int w = BinaryPrimitives.ReadInt32LittleEndian(b), h = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4));
                        if (w < 1 || h < 1 || w > SandboxPresent.MostSide || h > SandboxPresent.MostSide) { Fail(stream, "bad size"); return; }
                        if (window == null) { Fail(stream, "no window"); continue; }
                        if (metal == null)
                        {
                            metal = OniMoono.Desktop.Metal.LauncherMetalPresenter.Create(window, out string reason);
                            if (metal == null) { Fail(stream, reason); continue; }
                            log($"sandbox: the launcher presents with Metal on {metal.Description}");
                        }
                        Steam.SteamMemory? made = null;
                        string? why = metal.MakeShared(w, h, length =>
                        {
                            made = Steam.SteamMemory.Create((int)length, gameWrites: true, PrivateFolder);
                            return (made.GameHandle, (nint)made.View);
                        }, out int fd, out int rowBytes, out long size);
                        if (why != null) { Fail(stream, why); continue; }
                        metalMemory = made;
                        capacityWidth = w;
                        capacityHeight = h;
                        BinaryPrimitives.WriteInt32LittleEndian(b, 0);
                        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), rowBytes);
                        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(8), size);
                        stream.Write(b, 0, 16);
                        stream.Flush();
                        Steam.UnixDescriptors.Send(socket, fd);
                        break;
                    }
                    // The async camera's display thread (docs/tweaks/smooth-camera.md, "In the
                    // sandbox"): start it on the window, at the picture size.
                    case 6:
                    {
                        stream.ReadExactly(b.AsSpan(0, 8));
                        int w = BinaryPrimitives.ReadInt32LittleEndian(b), h = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4));
                        if (w < 1 || h < 1 || w > SandboxPresent.MostSide || h > SandboxPresent.MostSide) { Fail(stream, "bad size"); return; }
                        string? why = StartCamera(w, h);
                        if (why != null) { Fail(stream, why); continue; }
                        Ok(stream, b, 0);
                        break;
                    }
                    // A frame's layers (in the texture) and its camera data, to the display thread.
                    case 7:
                    {
                        var frame = new byte[4 + CameraFrameSize];
                        stream.ReadExactly(frame);
                        uint timeout = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(frame), MutexTimeoutMilliseconds);
                        var f = System.Runtime.InteropServices.MemoryMarshal.Read<OniMoono.Desktop.Vulkan.NativeAsyncCamera.Frame>(frame.AsSpan(4));
                        string? why = CameraFrameProblem(f);
                        // The frame was read whole, so the requests after it stay in step: refused, the
                        // game restarts its presentation, which needs this pipe.
                        if (why != null) { log($"sandbox: the game's camera frame was refused: {why}"); Fail(stream, why); continue; }
                        if (!HandOverCamera(f, timeout, out int result, out why)) { Fail(stream, why!); continue; }
                        BinaryPrimitives.WriteInt32LittleEndian(b, 0);
                        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), result);
                        stream.Write(b, 0, 8);
                        stream.Flush();
                        break;
                    }
                    // The border's pattern (0) or the world's photograph (1): RGBA rows.
                    case 8:
                    {
                        stream.ReadExactly(b.AsSpan(0, 12));
                        int kind = BinaryPrimitives.ReadInt32LittleEndian(b), w = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4)), h = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(8));
                        if (kind is < 0 or > 1 || w < 0 || h < 0 || w > SandboxPresent.MostSide || h > SandboxPresent.MostSide || (long)w * h * 4 > MostCameraImage)
                        { Fail(stream, "bad image"); return; }
                        var pixels = w * h == 0 ? null : new byte[w * h * 4];
                        if (pixels != null) stream.ReadExactly(pixels);
                        CameraImage(kind, pixels, w, h);
                        Ok(stream, b, 0);
                        break;
                    }
                    // --frame-stats: the display thread's counts since the last ask.
                    case 9:
                    {
                        var answer = new byte[CameraStatsSize];
                        CameraStats(answer);
                        BinaryPrimitives.WriteInt32LittleEndian(b, 0);
                        stream.Write(b, 0, 4);
                        stream.Write(answer);
                        stream.Flush();
                        break;
                    }
                    case 10:
                        StopCamera();
                        Ok(stream, b, 0);
                        break;
                    // Linux: the display thread's handover image, its memory sent as a descriptor.
                    case 11 when OperatingSystem.IsLinux() && socket != null:
                    {
                        stream.ReadExactly(b.AsSpan(0, 8));
                        int w = BinaryPrimitives.ReadInt32LittleEndian(b), h = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4));
                        if (w < 1 || h < 1 || w > SandboxPresent.MostSide || h > SandboxPresent.MostSide) { Fail(stream, "bad size"); return; }
                        if (camera == IntPtr.Zero || !OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.Target(camera, w, h, out var t)) { Fail(stream, "no handover image"); continue; }
                        (cameraTextureWidth, cameraTextureHeight) = (t.Width, t.Height);
                        BinaryPrimitives.WriteInt32LittleEndian(b, 0);
                        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), t.Width);
                        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(8), t.Height);
                        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12), t.MemoryType);
                        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(16), t.AllocationSize);
                        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(24), t.Serial);
                        b[28] = (byte)(t.Fd >= 0 ? 1 : 0);
                        stream.Write(b, 0, 29);
                        stream.Flush();
                        if (t.Fd >= 0)
                        {
                            Steam.UnixDescriptors.Send(socket, t.Fd);
                            CloseFd(t.Fd);
                        }
                        break;
                    }
                    // The game's camera bindings and zoom limits (at the start and when they change):
                    // what keys and wheel turns the launcher's display thread follows. No answer.
                    case 13:
                    {
                        stream.ReadExactly(b.AsSpan(0, 4));
                        int n = BinaryPrimitives.ReadInt32LittleEndian(b);
                        if (n is < 5 or > 5 + 3 * OniMoono.Desktop.CameraSteer.MostBindings) { log("sandbox: the game's camera bindings were refused: a list out of range"); return; }
                        var bytes = new byte[4 * n];
                        stream.ReadExactly(bytes);
                        var data = new int[n];
                        for (int i = 0; i < n; i++) data[i] = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4 * i));
                        string? why = steer.SetBindings(data);
                        if (why != null) { log($"sandbox: the game's camera bindings were refused: {why}"); return; }
                        break;
                    }
                    case 12 when OperatingSystem.IsLinux():
                        if (camera == IntPtr.Zero || !OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.Acquire(camera)) { Fail(stream, "the display thread failed"); continue; }
                        Ok(stream, b, 0);
                        break;
                    default:
                        return;
                }
            }
        }

        static void Ok(Stream stream, byte[] b, int extra)
        {
            BinaryPrimitives.WriteInt32LittleEndian(b, 0);
            stream.Write(b, 0, 4 + extra);
            stream.Flush();
        }

        static readonly int CameraFrameSize = System.Runtime.CompilerServices.Unsafe.SizeOf<OniMoono.Desktop.Vulkan.NativeAsyncCamera.Frame>();
        static readonly int CameraStatsSize = System.Runtime.CompilerServices.Unsafe.SizeOf<OniMoono.Desktop.Vulkan.NativeAsyncCamera.Stats>() +
            System.Runtime.CompilerServices.Unsafe.SizeOf<OniMoono.Desktop.Vulkan.CameraMotionReport>();
        /// The largest border pattern or world photograph taken (RGBA bytes).
        const long MostCameraImage = 256L << 20;

        // The display thread (Windows: OniMoonoAsyncCamera.dll on the launcher's swap chain).
        IntPtr camera;
        int cameraWidth, cameraHeight;
        // Linux: the thread's handover image (its own, not the presenter's).
        int cameraTextureWidth, cameraTextureHeight;

        string? CameraFrameProblem(in OniMoono.Desktop.Vulkan.NativeAsyncCamera.Frame f) =>
            camera == IntPtr.Zero ? "no display thread" :
            // Linux: the thread sizes its swapchain from the window and the frame itself.
            OperatingSystem.IsLinux() ? SandboxCameraFrame.Problem(f, 0, 0, cameraTextureWidth, cameraTextureHeight) : SandboxCameraFrame.Problem(f, cameraWidth, cameraHeight, capacityWidth, capacityHeight);

        // The refresh the display thread's last picture was drawn for; 0 before one.
        double DrawnFor()
        {
            lock (steerGate)
            {
                if (camera == IntPtr.Zero) return 0;
                return OperatingSystem.IsWindows() ? OniMoono.Desktop.Vulkan.NativeAsyncCamera.camera_drawn_for(camera)
                    : OperatingSystem.IsLinux() ? OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.DrawnFor(camera) : 0;
            }
        }

        (int Generation, OniMoono.Engine.Rendering.AsyncCamera.Area View) Grip() =>
            OperatingSystem.IsWindows() ? OniMoono.Desktop.Vulkan.NativeAsyncCamera.Grip()
            : OperatingSystem.IsLinux() ? OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.Grip() : default;

        static void ReleaseGrip()
        {
            if (OperatingSystem.IsWindows()) OniMoono.Desktop.Vulkan.NativeAsyncCamera.Release();
            else if (OperatingSystem.IsLinux()) OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.Release();
        }

        (int Generation, OniMoono.Engine.Rendering.AsyncCamera.Area View) ShownView()
        {
            if (camera == IntPtr.Zero) return default;
            var (generation, view, _) = OperatingSystem.IsWindows() ? OniMoono.Desktop.Vulkan.NativeAsyncCamera.ReadView()
                : OperatingSystem.IsLinux() ? OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.ReadView() : default;
            return (generation, view);
        }

        string? StartCamera(int w, int h)
        {
            lock (steerGate)
            {
                StopCameraLocked();
                steer.Reset();
                return StartCameraLocked(w, h);
            }
        }

        string? StartCameraLocked(int w, int h)
        {
            if (OperatingSystem.IsLinux())
            {
                if (vulkan == null || window == null) return "no presentation yet";
                var (instance, physical, surface, family) = vulkan.GiveSurface();
                camera = OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.Start(instance, physical, surface, window.X11Window, family, out string why);
                if (camera == IntPtr.Zero) { vulkan.TakeSurface(); return why; }
                (cameraWidth, cameraHeight) = (w, h);
                cameraTextureWidth = cameraTextureHeight = 0;
                log($"sandbox: the smooth camera's display thread shows the map ({w}x{h})");
                return null;
            }
            if (!OperatingSystem.IsWindows()) return "no display thread on this system";
            if (chain == null || window == null) return "no presentation yet";
            if (!chain.Resize(w, h)) return chain.Failure;
            camera = OniMoono.Desktop.Vulkan.NativeAsyncCamera.StartIn(window.Hwnd, chain.Device, chain.SwapChain, chain.LatencyWaitable, log);
            if (camera == IntPtr.Zero) return "the display thread could not start";
            if (terrain != IntPtr.Zero) OniMoono.Desktop.Vulkan.NativeAsyncCamera.camera_bind_background(camera, terrain);
            (cameraWidth, cameraHeight) = (w, h);
            log($"sandbox: the smooth camera's display thread shows the map ({w}x{h})");
            return null;
        }

        bool HandOverCamera(in OniMoono.Desktop.Vulkan.NativeAsyncCamera.Frame sent, uint timeout, out int result, out string? why)
        {
            result = 0;
            why = null;
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) { why = "no display thread on this system"; return false; }
            if (OperatingSystem.IsWindows() && keyedMutex == null) { why = "no texture"; return false; }
            // The keys and wheel turns the frame did not take move it as they moved the view.
            var f = sent;
            int version;
            lock (steerGate)
            {
                (steerFrame, steerReady) = (sent, true);
                handovers++;
                f = steer.Steer(sent, out _, out version);
            }
            if (OperatingSystem.IsLinux())
            {
                result = OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.HandOver(camera, in f) ? 0 : -1;
                if (result != 0) StopCamera();
            }
            else
            {
                result = OniMoono.Desktop.Vulkan.NativeAsyncCamera.camera_handover(camera, shared, keyedMutex, timeout, in f);
                if (result != Dxgi.S_OK && result != Dxgi.WaitTimedOut) StopCamera();
            }
            // An event while it was handed over was steered against the thread's frame before.
            if (camera != IntPtr.Zero && steer.Version != version) SteerCamera(0);
            return true;
        }

        void CameraImage(int kind, byte[]? pixels, int w, int h)
        {
            if (OperatingSystem.IsWindows() && kind == 1)
            {
                // The display thread borrows the photograph; it stays here through the thread's
                // restarts (menus, resizes) until the game sends another, or none (the colony went).
                ReleaseTerrain();
                if (camera == IntPtr.Zero) return;
                if (pixels != null) fixed (byte* p = pixels) terrain = OniMoono.Desktop.Vulkan.NativeAsyncCamera.camera_create_background(camera, p, w, h);
                OniMoono.Desktop.Vulkan.NativeAsyncCamera.camera_bind_background(camera, terrain);
                return;
            }
            if (camera == IntPtr.Zero) return;
            if (OperatingSystem.IsLinux())
            {
                fixed (byte* p = pixels) OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.Image(camera, kind, p, w, h);
                return;
            }
            if (!OperatingSystem.IsWindows()) return;
            fixed (byte* p = pixels) OniMoono.Desktop.Vulkan.NativeAsyncCamera.camera_warning(camera, p, w, h);
        }

        // Windows: the world's photograph on the launcher's device (camera_create_background).
        IntPtr terrain;

        void ReleaseTerrain()
        {
            if (!OperatingSystem.IsWindows() || terrain == IntPtr.Zero) return;
            OniMoono.Desktop.Vulkan.NativeAsyncCamera.camera_release_background(terrain);
            terrain = IntPtr.Zero;
        }

        void CameraStats(byte[] answer)
        {
            OniMoono.Desktop.Vulkan.NativeAsyncCamera.Stats s = default;
            OniMoono.Desktop.Vulkan.CameraMotionReport m = default;
            if (camera != IntPtr.Zero && OperatingSystem.IsLinux()) OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.Stats(camera, out s, out m);
            else if (camera != IntPtr.Zero && OperatingSystem.IsWindows())
            {
                OniMoono.Desktop.Vulkan.NativeAsyncCamera.camera_stats(camera, out s);
                OniMoono.Desktop.Vulkan.NativeAsyncCamera.camera_motion(camera, out m);
            }
            System.Runtime.InteropServices.MemoryMarshal.Write(answer, in s);
            System.Runtime.InteropServices.MemoryMarshal.Write(answer.AsSpan(System.Runtime.CompilerServices.Unsafe.SizeOf<OniMoono.Desktop.Vulkan.NativeAsyncCamera.Stats>()), in m);
        }

        void StopCamera()
        {
            lock (steerGate) StopCameraLocked();
        }

        void StopCameraLocked()
        {
            steerReady = false;
            if (camera == IntPtr.Zero) return;
            if (OperatingSystem.IsWindows())
            {
                OniMoono.Desktop.Vulkan.NativeAsyncCamera.camera_stop(camera);
                chain?.ResumeAfterMap();
            }
            else if (OperatingSystem.IsLinux())
            {
                OniMoono.Desktop.Vulkan.VkNativeCamera.InLauncher.Stop(camera);
                vulkan?.TakeSurface();
            }
            camera = IntPtr.Zero;
        }

        OniMoono.Desktop.Vulkan.LauncherVkPresenter? vulkan;
        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "close")] static extern int CloseFd(int fd);

        void Count(long acquire, long present)
        {
            shows++;
            acquireTicks += acquire;
            presentTicks += present;
            if (shows % 600 == 0)
            {
                double ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency / 600;
                log($"sandbox: pictures {shows - 599}-{shows}: the launcher's wait for the game's picture {ms(acquireTicks):F3} ms, copy+present+wait {ms(presentTicks):F3} ms a picture on average");
                acquireTicks = presentTicks = 0;
            }
        }

        static void Fail(Stream stream, string why)
        {
            var text = Encoding.UTF8.GetBytes(why);
            var n = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(n, text.Length);
            stream.Write(n);
            stream.Write(text);
            stream.Flush();
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        string? MakeShared(long luid, int w, int h, IntPtr child, out IntPtr handleInGame)
        {
            handleInGame = IntPtr.Zero;
            if (window == null) return "no window";
            if (chain == null)
            {
                chain = DxgiSwapChain.Open(luid, out string reason);
                if (chain == null) return reason;
                chain.Sharing = "the sandboxed game renders into a texture of the launcher's (NT handle, keyed mutex)";
                reason = chain.AttachWindow(window.Hwnd, Math.Max(1, window.Width), Math.Max(1, window.Height));
                if (reason != null) return reason;
                log($"sandbox: {chain.Describe("the game's adapter LUID", "the game's pictures, from a texture shared with the sandbox")}");
            }
            else if (chain.AdapterLuid != luid) return "another adapter";
            Dxgi.Release(ref keyedMutex);
            Dxgi.Release(ref shared);
            capacityWidth = w;
            capacityHeight = h;
            var desc = new Dxgi.Texture2DDesc
            {
                Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = Dxgi.FormatR8G8B8A8Unorm,
                SampleCount = 1, BindFlags = Dxgi.BindRenderTarget | Dxgi.BindShaderResource,
                MiscFlags = Dxgi.MiscSharedNtHandle | Dxgi.MiscSharedKeyedMutex,
            };
            void* t;
            int hr = Dxgi.CreateTexture2D(chain.Device, &desc, &t);
            if (Dxgi.Failed(hr)) return $"CreateTexture2D {w}x{h} (shared) failed ({Dxgi.Hr(hr)})";
            shared = t;
            void* m;
            hr = Dxgi.QueryInterface(shared, Dxgi.IIDKeyedMutex, &m);
            if (Dxgi.Failed(hr)) return $"no IDXGIKeyedMutex ({Dxgi.Hr(hr)})";
            keyedMutex = m;
            void* resource1;
            hr = Dxgi.QueryInterface(shared, Dxgi.IIDResource1, &resource1);
            if (Dxgi.Failed(hr)) return $"no IDXGIResource1 ({Dxgi.Hr(hr)})";
            IntPtr handle = IntPtr.Zero;
            hr = Dxgi.CreateSharedHandle(resource1, Dxgi.SharedResourceRead | Dxgi.SharedResourceWrite, &handle);
            Dxgi.Release(ref resource1);
            if (Dxgi.Failed(hr)) return $"CreateSharedHandle failed ({Dxgi.Hr(hr)})";
            // Into the game, closed here (DUPLICATE_CLOSE_SOURCE | DUPLICATE_SAME_ACCESS).
            bool dup = SandboxWindows.DuplicateHandle((IntPtr)(-1), handle, child, out handleInGame, 0, false, 3);
            if (!dup) return $"DuplicateHandle into the game failed ({System.Runtime.InteropServices.Marshal.GetLastPInvokeError()})";
            return null;
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        string? Show(int w, int h, int interval)
        {
            if (chain == null || keyedMutex == null) return "no texture";
            long t0 = Stopwatch.GetTimestamp();
            if (!chain.Resize(w, h)) return chain.Failure;
            int hr = Dxgi.AcquireSync(keyedMutex, 1, MutexTimeoutMilliseconds);
            if (hr != Dxgi.S_OK) return $"AcquireSync(1) failed ({(hr == Dxgi.WaitTimedOut ? "timed out" : Dxgi.Hr(hr))})";
            long t1 = Stopwatch.GetTimestamp();
            chain.CopyToBackBuffer(shared);
            hr = Dxgi.ReleaseSync(keyedMutex, 0);
            if (Dxgi.Failed(hr)) return $"ReleaseSync(0) failed ({Dxgi.Hr(hr)})";
            if (!chain.PresentCopied(interval)) return chain.Failure;
            Count(t1 - t0, Stopwatch.GetTimestamp() - t1);
            TracePicture();
            return null;
        }

        // The camera trace (SandboxPresent.TracePath; scripts/camera-smoothness.py) of
        // the game's pictures this window presents, with the smooth camera off: an `O` line per
        // picture (its DXGI present count, the time Present returned on the Stopwatch clock, and
        // how DXGI presented the latest picture shown: 1 composed by DWM, 2 an overlay plane, 0
        // neither, -1 unknown) and DXGI's statistics as `R` lines, as the display thread writes
        // them. The script puts each game frame (`camera trace: G`, logged after its present) on
        // the refresh its present reached the screen at, as it does the display thread's pictures.
        StreamWriter? trace;
        void* traceMedia, traceMediaFor;
        uint traceStats;
        int traceLines;

        void TracePicture()
        {
            if (SandboxPresent.TracePath is not { } path || chain == null || chain.SwapChain == null) return;
            try
            {
                trace ??= new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite));
                if (traceMediaFor != chain.SwapChain)
                {
                    Dxgi.Release(ref traceMedia);
                    traceMediaFor = chain.SwapChain;
                    void* m = null;
                    if (!Dxgi.Failed(Dxgi.QueryInterface(chain.SwapChain, Dxgi.IIDSwapChainMedia, &m))) traceMedia = m;
                }
                uint present = 0;
                if (Dxgi.Failed(Dxgi.GetLastPresentCount(chain.SwapChain, &present))) return;
                double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
                Dxgi.FrameStatisticsMedia s = default;
                int mode = -1;
                if (traceMedia != null && !Dxgi.Failed(Dxgi.GetFrameStatisticsMedia(traceMedia, &s)) && s.PresentCount > traceStats)
                {
                    traceStats = s.PresentCount;
                    mode = s.CompositionMode switch { 0 => 1, 1 => 2, _ => 0 };
                    trace.Write(FormattableString.Invariant($"R {s.PresentCount} {s.PresentRefreshCount} {s.SyncRefreshCount} {(double)s.SyncQPCTime.QuadPart / Stopwatch.Frequency:0.000000}\n"));
                }
                trace.Write(FormattableString.Invariant($"O {present} {now:0.000000} {mode}\n"));
                if (++traceLines % 60 == 0) trace.Flush();
            }
            catch (IOException) { }
        }

        bool disposed;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            events.CompleteAdding();
            StopCamera();
            ReleaseTerrain();
            try { trace?.Dispose(); } catch (IOException) { }
            if (OperatingSystem.IsWindows())
            {
                Dxgi.Release(ref traceMedia);
                Dxgi.Release(ref keyedMutex);
                Dxgi.Release(ref shared);
                chain?.Dispose();
            }
            vulkan?.Dispose();
            metal?.Dispose();
            window?.Close();
        }
    }
}
