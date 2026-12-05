#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;

namespace OniMoono.Host.Sandbox
{
    /// The PulseAudio protocol's commands the Linux sandbox's game may send its sound server
    /// (docs/SANDBOX-LINUX.md, "Sound"): play sound and ask what plays. Everything else is
    /// refused, each for a reason:
    ///  - LOAD_MODULE: a module's arguments name libraries the server loads
    ///    (`module-ladspa-sink plugin=PATH`), in PulseAudio and in PipeWire's pipewire-pulse alike;
    ///  - recording (CREATE_RECORD_STREAM): the microphone, and what other programs play;
    ///  - the sample cache, EXTENSION and SEND_OBJECT_MESSAGE: modules' own commands;
    ///  - the server's settings and other programs' streams (defaults, volumes, moves, kills,
    ///    suspends, profiles, ports).
    /// Property lists are filtered too: PulseAudio's module-filter-apply loads the module a
    /// stream's `filter.apply` names, with the arguments `filter.apply.NAME.parameters` give.
    internal static class PulseCommands
    {
        public const uint Error = 0, Reply = 2, CreatePlaybackStream = 3, DeletePlaybackStream = 4, Auth = 8, SetClientName = 9,
            GetServerInfo = 20, GetClientInfo = 27, GetSinkInputInfo = 29, LoadModule = 51, PlaybackStreamKilled = 60;

        /// The protocol's command names, by number (PulseAudio's native-common.h).
        static readonly string[] Names =
        [
            "ERROR", "TIMEOUT", "REPLY", "CREATE_PLAYBACK_STREAM", "DELETE_PLAYBACK_STREAM", "CREATE_RECORD_STREAM", "DELETE_RECORD_STREAM", "EXIT",
            "AUTH", "SET_CLIENT_NAME", "LOOKUP_SINK", "LOOKUP_SOURCE", "DRAIN_PLAYBACK_STREAM", "STAT", "GET_PLAYBACK_LATENCY", "CREATE_UPLOAD_STREAM",
            "DELETE_UPLOAD_STREAM", "FINISH_UPLOAD_STREAM", "PLAY_SAMPLE", "REMOVE_SAMPLE", "GET_SERVER_INFO", "GET_SINK_INFO", "GET_SINK_INFO_LIST",
            "GET_SOURCE_INFO", "GET_SOURCE_INFO_LIST", "GET_MODULE_INFO", "GET_MODULE_INFO_LIST", "GET_CLIENT_INFO", "GET_CLIENT_INFO_LIST",
            "GET_SINK_INPUT_INFO", "GET_SINK_INPUT_INFO_LIST", "GET_SOURCE_OUTPUT_INFO", "GET_SOURCE_OUTPUT_INFO_LIST", "GET_SAMPLE_INFO",
            "GET_SAMPLE_INFO_LIST", "SUBSCRIBE", "SET_SINK_VOLUME", "SET_SINK_INPUT_VOLUME", "SET_SOURCE_VOLUME", "SET_SINK_MUTE", "SET_SOURCE_MUTE",
            "CORK_PLAYBACK_STREAM", "FLUSH_PLAYBACK_STREAM", "TRIGGER_PLAYBACK_STREAM", "SET_DEFAULT_SINK", "SET_DEFAULT_SOURCE",
            "SET_PLAYBACK_STREAM_NAME", "SET_RECORD_STREAM_NAME", "KILL_CLIENT", "KILL_SINK_INPUT", "KILL_SOURCE_OUTPUT", "LOAD_MODULE",
            "UNLOAD_MODULE", "ADD_AUTOLOAD", "REMOVE_AUTOLOAD", "GET_AUTOLOAD_INFO", "GET_AUTOLOAD_INFO_LIST", "GET_RECORD_LATENCY",
            "CORK_RECORD_STREAM", "FLUSH_RECORD_STREAM", "PREBUF_PLAYBACK_STREAM", "REQUEST", "OVERFLOW", "UNDERFLOW", "PLAYBACK_STREAM_KILLED",
            "RECORD_STREAM_KILLED", "SUBSCRIBE_EVENT", "MOVE_SINK_INPUT", "MOVE_SOURCE_OUTPUT", "SET_SINK_INPUT_MUTE", "SUSPEND_SINK",
            "SUSPEND_SOURCE", "SET_PLAYBACK_STREAM_BUFFER_ATTR", "SET_RECORD_STREAM_BUFFER_ATTR", "UPDATE_PLAYBACK_STREAM_SAMPLE_RATE",
            "UPDATE_RECORD_STREAM_SAMPLE_RATE", "PLAYBACK_STREAM_SUSPENDED", "RECORD_STREAM_SUSPENDED", "PLAYBACK_STREAM_MOVED",
            "RECORD_STREAM_MOVED", "UPDATE_RECORD_STREAM_PROPLIST", "UPDATE_PLAYBACK_STREAM_PROPLIST", "UPDATE_CLIENT_PROPLIST",
            "REMOVE_RECORD_STREAM_PROPLIST", "REMOVE_PLAYBACK_STREAM_PROPLIST", "REMOVE_CLIENT_PROPLIST", "STARTED", "EXTENSION", "GET_CARD_INFO",
            "GET_CARD_INFO_LIST", "SET_CARD_PROFILE", "CLIENT_EVENT", "PLAYBACK_STREAM_EVENT", "RECORD_STREAM_EVENT", "PLAYBACK_BUFFER_ATTR_CHANGED",
            "RECORD_BUFFER_ATTR_CHANGED", "SET_SINK_PORT", "SET_SOURCE_PORT", "SET_SOURCE_OUTPUT_VOLUME", "SET_SOURCE_OUTPUT_MUTE",
            "SET_PORT_LATENCY_OFFSET", "ENABLE_SRBCHANNEL", "DISABLE_SRBCHANNEL", "REGISTER_MEMFD_SHMID", "SEND_OBJECT_MESSAGE",
        ];

        public static string Name(uint command) => command < Names.Length ? Names[command] : $"command {command}";

        /// What a client that plays sound sends: its name, its playback streams and their
        /// timing, and the server's, sinks', sources' and cards' descriptions.
        public static readonly HashSet<string> Allowed =
        [
            "AUTH", "SET_CLIENT_NAME", "UPDATE_CLIENT_PROPLIST", "REMOVE_CLIENT_PROPLIST", "GET_SERVER_INFO", "STAT", "SUBSCRIBE",
            "LOOKUP_SINK", "GET_SINK_INFO", "GET_SINK_INFO_LIST", "GET_SOURCE_INFO", "GET_SOURCE_INFO_LIST", "GET_CARD_INFO", "GET_CARD_INFO_LIST", "GET_CLIENT_INFO", "GET_SINK_INPUT_INFO",
            "CREATE_PLAYBACK_STREAM", "DELETE_PLAYBACK_STREAM", "DRAIN_PLAYBACK_STREAM", "GET_PLAYBACK_LATENCY", "CORK_PLAYBACK_STREAM",
            "FLUSH_PLAYBACK_STREAM", "TRIGGER_PLAYBACK_STREAM", "PREBUF_PLAYBACK_STREAM", "SET_PLAYBACK_STREAM_NAME",
            "SET_PLAYBACK_STREAM_BUFFER_ATTR", "UPDATE_PLAYBACK_STREAM_SAMPLE_RATE", "UPDATE_PLAYBACK_STREAM_PROPLIST",
            "REMOVE_PLAYBACK_STREAM_PROPLIST",
        ];

        /// The property names a client or stream may set: its own description (application.*,
        /// media.*, window.*) and a format's (format.*), never the ones a server or module acts
        /// on (filter.*, module-*, node.*, target.*, library.*, media.class, ...).
        public static bool AllowedProperty(string key) =>
            (key.StartsWith("application.", StringComparison.Ordinal) || key.StartsWith("media.", StringComparison.Ordinal)
             || key.StartsWith("window.", StringComparison.Ordinal) || key.StartsWith("format.", StringComparison.Ordinal))
            && key is not ("media.class" or "media.category" or "media.type");

        /// The roles (`media.role`) a stream may have. Not `phone`: PulseAudio's module-role-cork
        /// (in its default.pa) mutes other programs' music and video while a phone stream plays,
        /// module-role-ducking lowers them, module-filter-heuristics asks for echo cancellation.
        public static readonly HashSet<string> AllowedRoles = ["game", "music", "video", "event", "animation", "production", "test"];
    }

    /// One connection's filter: the game's frames to its sound server, checked one by one
    /// (PulseAudio's pstream framing, its tagstruct encoding), and of the server's answers what
    /// the checks need: AUTH's flags, the game's own client and streams.
    internal sealed class PulseFilter
    {
        public const int HeaderSize = 20;
        public const uint ControlChannel = 0xFFFFFFFF;
        /// The server's frames: PulseAudio's own most (pstream's FRAME_SIZE_MAX_ALLOW).
        public const int MostFrame = 16 * 1024 * 1024;
        /// The game's: libpulse sends audio in blocks of at most 64 KB and commands far smaller
        /// (a property's value is at most 64 KB). More ends the connection, so that one holds
        /// little of the launcher's memory.
        public const int MostGameFrame = 1024 * 1024;
        /// The commands awaiting the server's answer that the filter reads (AUTH, the client's
        /// name, a new stream); past them the connection ends. The game's streams it knows.
        public const int MostPending = 64, MostStreams = 256;
        /// The version word's flags: shared memory, memfd. Never passed on: the server and the
        /// game then share no memory and no descriptors, the audio goes over the socket.
        const uint ShmFlags = 0xFFFF0000;
        const uint PaErrAccess = 1;

        // The game's frames come on one thread, the server's on another.
        readonly object gate = new();
        /// The last command's tag. libpulse counts them up from 0; a tag used twice would make
        /// the server's answers ambiguous, and the filter reads some of them.
        uint? lastTag;
        /// Tag to command, for the commands whose answer the filter reads.
        readonly Dictionary<uint, uint> pending = new();
        /// The game's own client (SET_CLIENT_NAME's answer) and streams (channel to sink input,
        /// CREATE_PLAYBACK_STREAM's): the only ones whose details it may ask for.
        uint? clientIndex;
        readonly Dictionary<uint, uint> streams = new();

        /// What becomes of a frame from the game: sent to the server (rewritten), answered with
        /// an access error, or the connection closed.
        public readonly record struct Verdict(byte[]? ToServer, byte[]? ToGame, string? Refused, bool Close);

        /// A frame's header: length, channel, offset (two words), flags; big-endian.
        public static (int Length, uint Channel, uint Flags) Header(ReadOnlySpan<byte> h) =>
            ((int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(h), int.MaxValue), BinaryPrimitives.ReadUInt32BigEndian(h[4..]), BinaryPrimitives.ReadUInt32BigEndian(h[16..]));

        public static byte[] Frame(uint channel, uint offsetHigh, uint offsetLow, uint flags, ReadOnlySpan<byte> payload)
        {
            var frame = new byte[HeaderSize + payload.Length];
            BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)payload.Length);
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), channel);
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(8), offsetHigh);
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(12), offsetLow);
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(16), flags);
            payload.CopyTo(frame.AsSpan(HeaderSize));
            return frame;
        }

        /// The error a refused command gets: PA_ERR_ACCESS for its tag.
        public static byte[] AccessError(uint tag)
        {
            var t = new byte[15];
            t[0] = (byte)'L'; BinaryPrimitives.WriteUInt32BigEndian(t.AsSpan(1), PulseCommands.Error);
            t[5] = (byte)'L'; BinaryPrimitives.WriteUInt32BigEndian(t.AsSpan(6), tag);
            t[10] = (byte)'L'; BinaryPrimitives.WriteUInt32BigEndian(t.AsSpan(11), PaErrAccess);
            return Frame(ControlChannel, 0, 0, 0, t);
        }

        static Verdict Closed(string why) => new(null, null, why, true);

        /// A frame from the game (header and payload).
        public Verdict FromGame(byte[] header, byte[] payload)
        {
            var (_, channel, flags) = Header(header);
            // Audio for a stream: as it is, but never a reference to shared memory (which was
            // never agreed on). The server finds the channel among the client's own streams.
            if (channel != ControlChannel)
                return (flags & 0xFF000000) != 0 ? Closed("a frame in shared memory") : new(Concat(header, payload), null, null, false);
            if (flags != 0) return Closed("a control frame with flags");
            if (!Command(payload, out uint command, out uint tag)) return Closed("a malformed command");
            lock (gate)
            {
                if (lastTag is { } last && tag <= last) return Closed("a command with a tag used before");
                lastTag = tag;
                var name = PulseCommands.Name(command);
                if (!PulseCommands.Allowed.Contains(name)) return new(null, AccessError(tag), name, false);
                // Every command walked as the server reads it, its property lists filtered.
                if (FilterProplists(payload) is not { } body) return Closed($"a malformed {name}");
                switch (command)
                {
                    case PulseCommands.Auth:
                        // AUTH: version (with its flags), cookie. The flags dropped: no shared memory.
                        if (U32At(body, 10) is not { } version) return Closed("a malformed AUTH");
                        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(11), version & ~ShmFlags);
                        break;
                    case PulseCommands.GetClientInfo or PulseCommands.GetSinkInputInfo:
                        // By index: any client's or stream's, the game's own only.
                        if (U32At(body, 10) is not { } index) return Closed($"a malformed {name}");
                        if (command == PulseCommands.GetClientInfo ? clientIndex != index : !streams.ContainsValue(index))
                            return new(null, AccessError(tag), name + " (another program's)", false);
                        break;
                    case PulseCommands.DeletePlaybackStream:
                        if (U32At(body, 10) is { } deleted) streams.Remove(deleted);
                        break;
                    case PulseCommands.CreatePlaybackStream:
                        if (OnTheDefaultSink(body) is not { } played) return Closed("a malformed CREATE_PLAYBACK_STREAM");
                        body = played;
                        break;
                }
                if (command is PulseCommands.Auth or PulseCommands.SetClientName or PulseCommands.CreatePlaybackStream)
                {
                    if (pending.Count >= MostPending) return Closed("too many commands awaiting an answer");
                    pending[tag] = command;
                }
                return new(Frame(ControlChannel, 0, 0, 0, body), null, null, false);
            }
        }

        /// A frame from the server: as it is, but AUTH's reply without the shared memory flags;
        /// the game's client and streams noted from the answers to its commands.
        public byte[] FromServer(byte[] header, byte[] payload)
        {
            var (_, channel, _) = Header(header);
            if (channel == ControlChannel && Command(payload, out uint command, out uint tag))
                lock (gate)
                {
                    if (command is PulseCommands.Reply or PulseCommands.Error && pending.Remove(tag, out uint asked) && command == PulseCommands.Reply)
                        switch (asked)
                        {
                            case PulseCommands.Auth when U32At(payload, 10) is { } version:
                                payload = (byte[])payload.Clone();
                                BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(11), version & ~ShmFlags);
                                break;
                            // Protocol 13 and later: the client's index.
                            case PulseCommands.SetClientName when U32At(payload, 10) is { } index:
                                clientIndex = index;
                                break;
                            // The stream's channel, its sink input.
                            case PulseCommands.CreatePlaybackStream when U32At(payload, 10) is { } streamChannel && U32At(payload, 15) is { } sinkInput:
                                if (streams.Count < MostStreams || streams.ContainsKey(streamChannel)) streams[streamChannel] = sinkInput;
                                break;
                        }
                    else if (command == PulseCommands.PlaybackStreamKilled && U32At(payload, 10) is { } killed)
                        streams.Remove(killed);
                }
            return Concat(header, payload);
        }

        static bool Command(byte[] p, out uint command, out uint tag)
        {
            command = tag = 0;
            if (p.Length < 10 || p[0] != 'L' || p[5] != 'L') return false;
            command = BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(1));
            tag = BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(6));
            return true;
        }

        /// The number at `at` (its tag there), if there is one.
        static uint? U32At(byte[] p, int at) =>
            p.Length >= at + 5 && p[at] == 'L' ? BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(at + 1)) : null;

        /// A new stream's sink (its index and name, after its sample spec and channel map) left
        /// to the server: its default. pipewire-pulse makes either the stream's target, any node
        /// of that name or number, and WirePlumber linked the game's stream into another
        /// program's recording stream. Null when those values aren't there.
        static byte[]? OnTheDefaultSink(byte[] p)
        {
            int i = 10;
            if (i + 7 > p.Length || p[i] != 'a') return null;
            i += 7;
            if (i + 2 > p.Length || p[i] != 'm') return null;
            i += 2 + p[i + 1];
            if (i + 6 > p.Length || p[i] != 'L') return null;
            int index = i + 1;
            i += 5;
            int nameEnd;
            if (p[i] == 'N') nameEnd = i + 1;
            else if (p[i] == 't' && Array.IndexOf(p, (byte)0, i + 1) is >= 0 and var end) nameEnd = end + 1;
            else return null;
            var o = new byte[p.Length - (nameEnd - i) + 1];
            p.AsSpan(0, i).CopyTo(o);
            BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(index), uint.MaxValue);
            o[i] = (byte)'N';
            p.AsSpan(nameEnd).CopyTo(o.AsSpan(i + 1));
            return o;
        }

        static byte[] Concat(byte[] a, byte[] b)
        {
            var all = new byte[a.Length + b.Length];
            a.CopyTo(all, 0);
            b.CopyTo(all, a.Length);
            return all;
        }

        /// The command with its property lists filtered (PulseCommands.AllowedProperty), walking
        /// its values by their tags; null when it doesn't parse.
        public static byte[]? FilterProplists(byte[] p)
        {
            var o = new MemoryStream(p.Length);
            int i = 0;
            while (i < p.Length)
            {
                byte tag = p[i];
                int start = i++;
                int size;
                switch (tag)
                {
                    case (byte)'t': { int end = Array.IndexOf(p, (byte)0, i); if (end < 0) return null; size = end + 1 - i; break; }
                    case (byte)'N' or (byte)'1' or (byte)'0': size = 0; break;
                    case (byte)'L' or (byte)'V': size = 4; break;
                    case (byte)'B': size = 1; break;
                    case (byte)'R' or (byte)'r' or (byte)'T' or (byte)'U': size = 8; break;
                    case (byte)'a': size = 6; break;
                    case (byte)'x': { if (i + 4 > p.Length) return null; long n = BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(i)); if (n > p.Length) return null; size = 4 + (int)n; break; }
                    case (byte)'m': { if (i >= p.Length) return null; size = 1 + p[i]; break; }
                    case (byte)'v': { if (i >= p.Length) return null; size = 1 + 4 * p[i]; break; }
                    // A format: its encoding and its property list (format.*) follow as values.
                    case (byte)'f': size = 0; break;
                    case (byte)'P':
                    {
                        o.WriteByte(tag);
                        if (!CopyProplist(p, ref i, o)) return null;
                        continue;
                    }
                    default: return null;
                }
                if (i + size > p.Length) return null;
                o.Write(p, start, 1 + size);
                i += size;
            }
            return o.ToArray();
        }

        /// A property list's entries (key, length, value; ended by a null string), the allowed
        /// ones copied.
        static bool CopyProplist(byte[] p, ref int i, MemoryStream o)
        {
            while (true)
            {
                if (i >= p.Length) return false;
                if (p[i] == 'N') { o.WriteByte((byte)'N'); i++; return true; }
                if (p[i] != 't') return false;
                int keyEnd = Array.IndexOf(p, (byte)0, i + 1);
                if (keyEnd < 0) return false;
                var key = Encoding.UTF8.GetString(p, i + 1, keyEnd - i - 1);
                int at = keyEnd + 1;
                // 'L' length, then 'x' length and the bytes.
                if (at + 10 > p.Length || p[at] != 'L' || p[at + 5] != 'x') return false;
                long n = BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(at + 6));
                if (n > p.Length - (at + 10)) return false;
                int end = at + 10 + (int)n;
                if (PulseCommands.AllowedProperty(key) && (key != "media.role" || AllowedRole(p.AsSpan(at + 10, (int)n))))
                    o.Write(p, i, end - i);
                i = end;
            }
        }

        /// A role's value (a string with its terminator) one of PulseCommands.AllowedRoles.
        static bool AllowedRole(ReadOnlySpan<byte> value) =>
            value.Length > 1 && value[^1] == 0 && value[..^1].IndexOf((byte)0) < 0
            && PulseCommands.AllowedRoles.Contains(Encoding.UTF8.GetString(value[..^1]));
    }

    /// The Linux sandbox's sound server (docs/SANDBOX-LINUX.md, "Sound"): a socket of the
    /// launcher's in the broker's folder, the game's PULSE_SERVER, which passes each of the
    /// game's connections on to the real server (PulseAudio, or PipeWire's pipewire-pulse)
    /// through a PulseFilter. The game reaches no socket of the real server's.
    [SupportedOSPlatform("linux")]
    internal sealed class SandboxSoundFilter : IDisposable
    {
        readonly string path, upstream;
        readonly Func<Socket, bool> accepted;
        readonly Action<string, string> refused;
        readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        readonly List<Socket> open = new();
        volatile bool stopping;
        Thread? accepting;

        /// `accepted`: whether a connection is the game's (its process, the user's); `refused`:
        /// told each refusal (what, why).
        public SandboxSoundFilter(string path, string upstream, Func<Socket, bool> accepted, Action<string, string> refused)
        {
            this.path = path;
            this.upstream = upstream;
            this.accepted = accepted;
            this.refused = refused;
        }

        public string Path => path;

        /// The sockets open (two a connection: the game's, the server's).
        internal int Connections { get { lock (open) return open.Count; } }

        public void Start()
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(16);
            accepting = new Thread(Accept) { IsBackground = true, Name = "Sandbox sound" };
            accepting.Start();
        }

        /// The game's connections at once. libpulse makes one per context; PulseAudio and
        /// pipewire-pulse take 64 clients in all, and the rest stay the user's other programs'.
        public const int MostConnections = 16;

        void Accept()
        {
            while (!stopping)
            {
                Socket game;
                try { game = listener.Accept(); }
                catch (Exception e) when (e is SocketException or ObjectDisposedException) { if (stopping) return; Thread.Sleep(10); continue; }
                Socket? server = null;
                try
                {
                    if (!accepted(game)) { game.Dispose(); continue; }
                    bool full;
                    lock (open) full = open.Count >= 2 * MostConnections;
                    if (full)
                    {
                        Report("connect", $"more than {MostConnections} connections at once");
                        game.Dispose();
                        continue;
                    }
                    server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try { server.Connect(new UnixDomainSocketEndPoint(upstream)); }
                    catch (SocketException e)
                    {
                        Report("connect", $"the sound server {upstream} didn't answer: {e.Message}");
                        server.Dispose();
                        game.Dispose();
                        continue;
                    }
                    lock (open) { open.Add(game); open.Add(server); }
                    var filter = new PulseFilter();
                    var gameLock = new object();
                    var connected = server;
                    new Thread(() => Pump(game, connected, filter, gameLock, fromGame: true)) { IsBackground = true, Name = "Sandbox sound (game)" }.Start();
                    new Thread(() => Pump(connected, game, filter, gameLock, fromGame: false)) { IsBackground = true, Name = "Sandbox sound (server)" }.Start();
                }
                // Whatever else goes wrong (a thread that doesn't start) ends this connection,
                // never the launcher.
                catch (Exception e)
                {
                    Report("connect", $"the filter's error, the connection closed: {e.GetType().Name}");
                    if (server != null) Close(server);
                    Close(game);
                }
            }
        }

        void Report(string what, string why)
        {
            try { refused(what, why); }
            catch (Exception) { }
        }

        /// One direction of a connection, frame by frame; both sockets closed when it ends.
        /// `gameLock` keeps the server's frames and the filter's answers to the game whole.
        void Pump(Socket from, Socket to, PulseFilter filter, object gameLock, bool fromGame)
        {
            var header = new byte[PulseFilter.HeaderSize];
            try
            {
                while (true)
                {
                    if (!ReadAll(from, header)) break;
                    var (length, _, _) = PulseFilter.Header(header);
                    if (length > (fromGame ? PulseFilter.MostGameFrame : PulseFilter.MostFrame)) { if (fromGame) refused("frame", $"a frame of {length} bytes"); break; }
                    var payload = new byte[length];
                    if (!ReadAll(from, payload)) break;
                    if (fromGame)
                    {
                        var v = filter.FromGame(header, payload);
                        if (v.Refused != null) refused(v.Refused, v.Close ? "the connection closed" : "refused (access denied)");
                        if (v.Close) break;
                        if (v.ToGame != null) lock (gameLock) SendAll(from, v.ToGame);
                        if (v.ToServer != null) SendAll(to, v.ToServer);
                    }
                    else
                    {
                        var frame = filter.FromServer(header, payload);
                        lock (gameLock) SendAll(to, frame);
                    }
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException) { }
            // A bug of the filter's ends the connection, never the launcher.
            catch (Exception e) { Report("error", $"the filter's error, the connection closed: {e.GetType().Name}"); }
            finally
            {
                Close(from);
                Close(to);
            }
        }

        void Close(Socket s)
        {
            try { s.Shutdown(SocketShutdown.Both); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
            try { s.Dispose(); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
            lock (open) open.Remove(s);
        }

        static bool ReadAll(Socket s, byte[] buffer)
        {
            int at = 0;
            while (at < buffer.Length)
            {
                int n = s.Receive(buffer, at, buffer.Length - at, SocketFlags.None);
                if (n <= 0) return false;
                at += n;
            }
            return true;
        }

        static void SendAll(Socket s, byte[] buffer)
        {
            int at = 0;
            while (at < buffer.Length) at += s.Send(buffer, at, buffer.Length - at, SocketFlags.None);
        }

        public void Dispose()
        {
            stopping = true;
            try { listener.Dispose(); } catch (SocketException) { }
            accepting?.Join(2000);
            lock (open) foreach (var s in open.ToArray()) { try { s.Dispose(); } catch (ObjectDisposedException) { } }
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}
