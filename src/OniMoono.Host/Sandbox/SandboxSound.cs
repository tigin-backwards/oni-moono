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
        public const uint Error = 0, Reply = 2, CreatePlaybackStream = 3, Auth = 8, SetClientName = 9, LoadModule = 51,
            UpdatePlaybackStreamProplist = 81, UpdateClientProplist = 82;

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
    }

    /// One connection's filter: the game's frames to its sound server, checked one by one
    /// (PulseAudio's pstream framing, its tagstruct encoding).
    internal sealed class PulseFilter
    {
        public const int HeaderSize = 20;
        public const uint ControlChannel = 0xFFFFFFFF;
        /// PulseAudio's own most (pstream's FRAME_SIZE_MAX_ALLOW).
        public const int MostFrame = 16 * 1024 * 1024;
        /// The version word's flags: shared memory, memfd. Never passed on: the server and the
        /// game then share no memory and no descriptors, the audio goes over the socket.
        const uint ShmFlags = 0xFFFF0000;
        const uint PaErrAccess = 1;

        uint? authTag;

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

        /// A frame from the game (header and payload).
        public Verdict FromGame(byte[] header, byte[] payload)
        {
            var (_, channel, flags) = Header(header);
            // Audio for a stream: as it is, but never a reference to shared memory (which was
            // never agreed on).
            if (channel != ControlChannel)
                return (flags & 0xFF000000) != 0 ? new(null, null, "a frame in shared memory", true) : new(Concat(header, payload), null, null, false);
            if (flags != 0) return new(null, null, "a control frame with flags", true);
            if (!Command(payload, out uint command, out uint tag)) return new(null, null, "a malformed command", true);
            var name = PulseCommands.Name(command);
            if (!PulseCommands.Allowed.Contains(name)) return new(null, AccessError(tag), name, false);
            byte[] body = payload;
            if (command == PulseCommands.Auth)
            {
                // AUTH: version (with its flags), cookie. The flags dropped: no shared memory.
                if (payload.Length < 15 || payload[10] != 'L') return new(null, null, "a malformed AUTH", true);
                body = (byte[])payload.Clone();
                BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(11), BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(11)) & ~ShmFlags);
                authTag = tag;
            }
            else if (command is PulseCommands.SetClientName or PulseCommands.CreatePlaybackStream or PulseCommands.UpdateClientProplist or PulseCommands.UpdatePlaybackStreamProplist)
            {
                if (FilterProplists(payload) is not { } filtered) return new(null, null, $"a malformed {name}", true);
                body = filtered;
            }
            return new(body == payload ? Concat(header, payload) : Frame(ControlChannel, 0, 0, 0, body), null, null, false);
        }

        /// A frame from the server: as it is, but AUTH's reply without the shared memory flags.
        public byte[] FromServer(byte[] header, byte[] payload)
        {
            var (_, channel, _) = Header(header);
            if (channel == ControlChannel && authTag is { } at && Command(payload, out uint command, out uint tag) && command == PulseCommands.Reply && tag == at
                && payload.Length >= 15 && payload[10] == 'L')
            {
                authTag = null;
                payload = (byte[])payload.Clone();
                BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(11), BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(11)) & ~ShmFlags);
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
                if (PulseCommands.AllowedProperty(key)) o.Write(p, i, end - i);
                i = end;
            }
        }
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

        public void Start()
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(16);
            accepting = new Thread(Accept) { IsBackground = true, Name = "Sandbox sound" };
            accepting.Start();
        }

        void Accept()
        {
            while (!stopping)
            {
                Socket game;
                try { game = listener.Accept(); }
                catch (Exception e) when (e is SocketException or ObjectDisposedException) { if (stopping) return; continue; }
                if (!accepted(game)) { game.Dispose(); continue; }
                var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try { server.Connect(new UnixDomainSocketEndPoint(upstream)); }
                catch (SocketException e)
                {
                    refused("connect", $"the sound server {upstream} didn't answer: {e.Message}");
                    server.Dispose();
                    game.Dispose();
                    continue;
                }
                lock (open) { open.Add(game); open.Add(server); }
                var filter = new PulseFilter();
                var gameLock = new object();
                new Thread(() => Pump(game, server, filter, gameLock, fromGame: true)) { IsBackground = true, Name = "Sandbox sound (game)" }.Start();
                new Thread(() => Pump(server, game, filter, gameLock, fromGame: false)) { IsBackground = true, Name = "Sandbox sound (server)" }.Start();
            }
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
                    if (length > PulseFilter.MostFrame) { if (fromGame) refused("frame", $"a frame of {length} bytes"); break; }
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
            finally
            {
                Close(from);
                Close(to);
            }
        }

        void Close(Socket s)
        {
            try { s.Shutdown(SocketShutdown.Both); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
            s.Dispose();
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
