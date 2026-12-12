#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using OniMoono.Engine;

namespace OniMoono.Host.Sandbox
{
    /// The e2e tunnel (docs/SANDBOX.md, "Testing"): how scripts/e2e.py reaches OniMcp and
    /// E2eDriver in a sandboxed game, which can't listen on a port. A test hook only: a release's
    /// player has no hooks, so its launcher answers the tunnel's op as any unknown one.
    ///
    /// ONI_TEST_SANDBOX_TUNNEL=stdio makes the launcher take its standard input and output for the
    /// tunnel (its own lines go to standard error from then on). The runner owns both ends: no
    /// port, socket or file name is made for it. The game, in a test build, connects to the
    /// launcher's pipe (the broker's, which it uses anyway) twice: with the op `test-tunnel` for
    /// its frames to the runner, and `test-tunnel-down` for the runner's to it (one direction a
    /// connection: on Windows a pipe handle opened for synchronous I/O runs one call at a time, so
    /// a read waiting on it would hold up every write). The launcher passes frames between those
    /// connections and its standard streams. The sandbox's rules are the same with or without it.
    ///
    /// Frames (both ways): 'M' 'T', a type (1 byte), a channel (4 bytes) and a length (4 bytes,
    /// little-endian, at most MostPayload), then the payload. Types: Open (the runner: a new
    /// connection on the channel to the service its payload names, `onimcp` or `driver`), Data,
    /// Close, Hello (the game: it is attached), Listen (the game: the service its payload names
    /// takes connections now) and Gone (the launcher: the game's connection ended; every channel
    /// with it). The launcher writes `MOONO-TEST-TUNNEL 1` and a line break first, so the runner
    /// can tell the launcher's earlier output from the frames.
    internal static class TestTunnel
    {
        public const string Variable = "ONI_TEST_SANDBOX_TUNNEL";
        public const string Op = "test-tunnel", OpDown = "test-tunnel-down";
        public const string Sync = "MOONO-TEST-TUNNEL 1\n";
        public const int MostPayload = 1 << 20;
        public const byte Open = 1, Data = 2, Close = 3, Hello = 4, Listen = 5, Gone = 6;

        public static bool Asked => Environment.GetEnvironmentVariable(Variable) == "stdio";

        // ---------------------------------------------------------------- frames

        public static void Write(Stream stream, byte type, uint channel, ReadOnlySpan<byte> payload)
        {
            if (payload.Length > MostPayload) throw new ArgumentOutOfRangeException(nameof(payload));
            var frame = new byte[11 + payload.Length];
            frame[0] = (byte)'M';
            frame[1] = (byte)'T';
            frame[2] = type;
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(3), channel);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(7), payload.Length);
            payload.CopyTo(frame.AsSpan(11));
            stream.Write(frame);
            stream.Flush();
        }

        /// The next frame, or null at the stream's end. A frame that isn't one (no 'M' 'T', an
        /// unknown type, a payload over MostPayload) is InvalidDataException: the stream is out of
        /// step and is given up.
        public static (byte Type, uint Channel, byte[] Payload)? Read(Stream stream)
        {
            var head = new byte[11];
            int got = 0;
            while (got < head.Length)
            {
                int n = stream.Read(head, got, head.Length - got);
                if (n <= 0)
                {
                    if (got == 0) return null;
                    throw new EndOfStreamException("the tunnel ended inside a frame");
                }
                got += n;
            }
            if (head[0] != 'M' || head[1] != 'T') throw new InvalidDataException("not a tunnel frame");
            byte type = head[2];
            if (type is < Open or > Gone) throw new InvalidDataException($"a tunnel frame of type {type}");
            uint channel = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(3));
            int length = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(7));
            if (length < 0 || length > MostPayload) throw new InvalidDataException($"a tunnel frame of {length} bytes");
            var payload = new byte[length];
            stream.ReadExactly(payload);
            return (type, channel, payload);
        }

        // ---------------------------------------------------------------- the launcher's side

        static Stream? runnerIn, runnerOut;
        static readonly object runnerLock = new();
        static readonly object gameLock = new();
        static Stream? game;
        static int attached;
        static ManualResetEventSlim? upEnded;

        /// The launcher, at Main's start: its standard input and output become the tunnel's.
        public static void TakeStdio()
        {
            if (runnerOut != null) return;
            try
            {
                (runnerIn, runnerOut) = OperatingSystem.IsWindows() ? TakeWindows() : TakeUnix();
            }
            catch (Exception e) when (e is IOException or ExternalException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"test tunnel: the standard streams could not be taken ({e.Message})");
                return;
            }
            lock (runnerLock)
            {
                runnerOut.Write(Encoding.ASCII.GetBytes(Sync));
                runnerOut.Flush();
            }
            TestHookSeam.BrokerOp = Serve;
            new Thread(FromRunner) { IsBackground = true, Name = "Test tunnel (runner)" }.Start();
            Console.Error.WriteLine("test tunnel: the launcher's standard input and output carry the e2e tunnel");
        }

        /// A connection on the launcher's pipe with the tunnel's op: the game's end of the
        /// tunnel, served until it closes. One at a time (a second is closed at once).
        static bool Serve(string op, Stream stream)
        {
            if (op == OpDown) return ServeDown(stream);
            if (op != Op) return false;
            if (Interlocked.CompareExchange(ref attached, 1, 0) != 0) return true;
            var ended = new ManualResetEventSlim();
            Volatile.Write(ref upEnded, ended);
            try
            {
                while (Read(stream) is { } frame)
                {
                    // What the game sends is the game's: the runner reads it as a test's evidence.
                    if (frame.Type is Open or Gone) continue;
                    ToRunner(frame.Type, frame.Channel, frame.Payload);
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException) { }
            finally
            {
                ended.Set();
                ToRunner(Gone, 0, []);
                Volatile.Write(ref attached, 0);
            }
            return true;
        }

        /// The game's connection for the runner's frames, kept while its other one lasts. The
        /// launcher serves each connection on a thread of its own, so this one may come first.
        static bool ServeDown(Stream stream)
        {
            var deadline = Environment.TickCount64 + 10_000;
            ManualResetEventSlim? ended;
            while ((ended = Volatile.Read(ref upEnded)) == null || ended.IsSet)
            {
                if (Environment.TickCount64 > deadline) return true;
                Thread.Sleep(20);
            }
            lock (gameLock) game = stream;
            ended.Wait();
            lock (gameLock)
            {
                if (game == stream) game = null;
            }
            return true;
        }

        static void ToRunner(byte type, uint channel, ReadOnlySpan<byte> payload)
        {
            lock (runnerLock)
            {
                try { Write(runnerOut!, type, channel, payload); }
                catch (IOException) { }
            }
        }

        /// The runner's frames to the game while one is attached; an Open with none attached is
        /// closed at once.
        static void FromRunner()
        {
            try
            {
                while (Read(runnerIn!) is { } frame)
                {
                    if (frame.Type is not (Open or Data or Close)) continue;
                    bool sent = false;
                    lock (gameLock)
                    {
                        if (game != null)
                        {
                            try { Write(game, frame.Type, frame.Channel, frame.Payload); sent = true; }
                            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
                        }
                    }
                    if (!sent && frame.Type == Open) ToRunner(Close, frame.Channel, []);
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException)
            {
                Console.Error.WriteLine($"test tunnel: the runner's side ended ({e.Message})");
            }
        }

        [DllImport("libc", SetLastError = true)] static extern int fcntl(int fd, int cmd, int arg);
        [DllImport("libc", SetLastError = true)] static extern int dup2(int from, int to);
        [DllImport("libc", SetLastError = true)] static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
        [DllImport("libc", SetLastError = true)] static extern int close(int fd);

        /// Copies of fd 0 and 1 kept for the tunnel (close-on-exec: no program the launcher starts
        /// gets them); 1 becomes standard error's and 0 /dev/null, so nothing else writes into
        /// the tunnel and the game, started later, inherits neither.
        static (Stream, Stream) TakeUnix()
        {
            const int DupCloseOnExec = 1030; // F_DUPFD_CLOEXEC
            int input = fcntl(0, DupCloseOnExec, 3), output = fcntl(1, DupCloseOnExec, 3);
            if (input < 0 || output < 0) throw new IOException($"dup: errno {Marshal.GetLastPInvokeError()}");
            if (dup2(2, 1) < 0) throw new IOException($"dup2: errno {Marshal.GetLastPInvokeError()}");
            int nul = open("/dev/null", 0);
            if (nul >= 0)
            {
                dup2(nul, 0);
                close(nul);
            }
            return (new FileStream(new SafeFileHandle(input, true), FileAccess.Read, 1), new FileStream(new SafeFileHandle(output, true), FileAccess.Write, 1));
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GetStdHandle(int which);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetStdHandle(int which, IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

        /// The standard input and output handles kept for the tunnel, not inheritable; standard
        /// output becomes standard error's (the game, started later, gets that one).
        static (Stream, Stream) TakeWindows()
        {
            IntPtr input = GetStdHandle(-10), output = GetStdHandle(-11), error = GetStdHandle(-12);
            if (input == IntPtr.Zero || input == -1 || output == IntPtr.Zero || output == -1) throw new IOException("no standard input or output");
            SetHandleInformation(input, 1, 0);
            SetHandleInformation(output, 1, 0);
            SetStdHandle(-11, error);
            SetStdHandle(-10, IntPtr.Zero);
            return (new FileStream(new SafeFileHandle(input, true), FileAccess.Read, 1), new FileStream(new SafeFileHandle(output, true), FileAccess.Write, 1));
        }

        // ---------------------------------------------------------------- the game's side

        static readonly ConcurrentDictionary<uint, TunnelStream> channels = new();
        static readonly Dictionary<string, BlockingCollection<Stream>> services = new()
        {
            ["onimcp"] = new BlockingCollection<Stream>(),
            ["driver"] = new BlockingCollection<Stream>(),
        };
        static readonly object toLauncherLock = new();
        static Stream? launcher, fromLauncher;

        /// The next connection to SERVICE (`onimcp`, `driver`); the first call tells the runner
        /// the service listens.
        public static Stream Accept(string service)
        {
            var queue = services[service];
            if (listening.TryAdd(service, true)) ToLauncher(Listen, 0, Encoding.UTF8.GetBytes(service));
            return queue.Take();
        }

        static readonly ConcurrentDictionary<string, bool> listening = new();

        /// The sandboxed game, before mods load: the tunnel's connection to the launcher, and
        /// E2eDriver's way to it (the AppDomain's `OniMoono.TestTunnel.E2eDriver`, which it reads).
        public static void Connect(Action<string> log)
        {
            try
            {
                launcher = BrokerClient.Open();
                BrokerProtocol.Write(launcher, new JsonObject { ["op"] = Op }, ReadOnlySpan<byte>.Empty);
                fromLauncher = BrokerClient.Open();
                BrokerProtocol.Write(fromLauncher, new JsonObject { ["op"] = OpDown }, ReadOnlySpan<byte>.Empty);
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
            {
                log($"test tunnel: the launcher could not be reached ({e.Message})");
                return;
            }
            AppDomain.CurrentDomain.SetData("OniMoono.TestTunnel.E2eDriver", (Func<Stream>)(() => Accept("driver")));
            ToLauncher(Hello, 0, "game"u8);
            new Thread(FromLauncher) { IsBackground = true, Name = "Test tunnel (game)" }.Start();
            log("test tunnel: the game's end of the e2e tunnel is open (OniMcp and E2eDriver answer through it)");
        }

        internal static void ToLauncher(byte type, uint channel, ReadOnlySpan<byte> payload)
        {
            lock (toLauncherLock)
            {
                if (launcher == null) return;
                try { Write(launcher, type, channel, payload); }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            }
        }

        static void FromLauncher()
        {
            try
            {
                while (Read(fromLauncher!) is { } frame)
                {
                    switch (frame.Type)
                    {
                        case Open:
                            var service = Encoding.UTF8.GetString(frame.Payload);
                            if (!services.TryGetValue(service, out var queue))
                            {
                                ToLauncher(Close, frame.Channel, []);
                                break;
                            }
                            var stream = new TunnelStream(frame.Channel);
                            channels[frame.Channel] = stream;
                            queue.Add(stream);
                            break;
                        case Data:
                            if (channels.TryGetValue(frame.Channel, out var to)) to.Received(frame.Payload);
                            else ToLauncher(Close, frame.Channel, []);
                            break;
                        case Close:
                            if (channels.TryRemove(frame.Channel, out var closed)) closed.Received(null);
                            break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException) { }
            foreach (var stream in channels.Values) stream.Received(null);
            channels.Clear();
        }

        internal static void Closed(uint channel)
        {
            if (channels.TryRemove(channel, out _)) ToLauncher(Close, channel, []);
        }
    }

    /// One tunnel channel in the game: reads what the runner sent on it, writes Data frames.
    internal sealed class TunnelStream : Stream
    {
        readonly uint channel;
        readonly BlockingCollection<byte[]> incoming = new();
        byte[] current = [];
        int at;
        bool ended, closed;

        public TunnelStream(uint channel) => this.channel = channel;

        /// The runner's bytes; null: the runner closed the channel.
        internal void Received(byte[]? data)
        {
            try
            {
                if (data == null) incoming.CompleteAdding();
                else if (data.Length > 0) incoming.Add(data);
            }
            catch (InvalidOperationException) { }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            while (at == current.Length)
            {
                if (ended) return 0;
                if (!incoming.TryTake(out var next, Timeout.Infinite))
                {
                    ended = true;
                    return 0;
                }
                (current, at) = (next, 0);
            }
            int n = Math.Min(count, current.Length - at);
            Buffer.BlockCopy(current, at, buffer, offset, n);
            at += n;
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (closed) throw new ObjectDisposedException(nameof(TunnelStream));
            while (count > 0)
            {
                int n = Math.Min(count, TestTunnel.MostPayload);
                TestTunnel.ToLauncher(TestTunnel.Data, channel, buffer.AsSpan(offset, n));
                offset += n;
                count -= n;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (!closed)
            {
                closed = true;
                TestTunnel.Closed(channel);
                Received(null);
            }
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanWrite => !closed;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
