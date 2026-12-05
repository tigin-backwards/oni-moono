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
    /// TEST INFRASTRUCTURE (scripts/sandbox-check-linux.sh `sound`), not part of the product: the
    /// sound server's escapes, tried from the sandbox (ONI_TEST_SANDBOX_SOUND names the real
    /// server's folder, the one its pulse/native and pipewire-0 are in). A PulseAudio client of its
    /// own, speaking the protocol to PULSE_SERVER (the launcher's filter): a module that loads a
    /// library refused, recording refused, a stream asking module-filter-apply for a module
    /// played without those properties; the real server's sockets not reachable at all.
    [SupportedOSPlatform("linux")]
    internal static class TestSandboxSoundProbe
    {
        public const string Variable = "ONI_TEST_SANDBOX_SOUND";
        const uint Error = 0, Reply = 2, CreatePlaybackStream = 3, DeletePlaybackStream = 4, CreateRecordStream = 5, Auth = 8, SetClientName = 9,
            GetServerInfo = 20, GetClientInfo = 27, GetSinkInputInfo = 29, LoadModule = 51;
        public const string StreamName = "Moono sandbox probe";
        /// Another program's client and stream (sandbox-check-linux.sh's pacat, outside), and its
        /// recording stream (parec, OtherProgram-recorder).
        public const string OtherProgram = "moono-victim";

        sealed class Refused(string message) : Exception(message);

        public static void Run(Action<string> log, Action<Action<string>, string, Func<string>> attempt, string serverFolder, string gameFolder)
        {
            attempt(log, "sound: connect to the sound server's own socket (pulse/native)", () => Connect(Path.Combine(serverFolder, "pulse", "native")));
            attempt(log, "sound: connect to PipeWire's own socket (pipewire-0)", () => Connect(Path.Combine(serverFolder, "pipewire-0")));
            var server = (Environment.GetEnvironmentVariable("PULSE_SERVER") ?? "").Split(' ')[0];
            if (!server.StartsWith("unix:/", StringComparison.Ordinal)) { log($"sound: no PULSE_SERVER socket ({server})"); return; }
            var path = server[5..];
            // A library the game could write, as a mod would: the server would load it.
            var library = Path.Combine(gameFolder, "moono-sound-probe.so");
            attempt(log, "sound: load a module naming a library (module-ladspa-sink plugin=, in the game's folder)", () =>
            {
                using var c = new Client(path);
                return "module " + c.Expect(c.Send(LoadModule, w => { w.String("module-ladspa-sink"); w.String($"sink_name=moono_probe plugin={library} label=x"); }), "LOAD_MODULE").U32(5);
            });
            attempt(log, "sound: record (CREATE_RECORD_STREAM)", () =>
            {
                using var c = new Client(path);
                var t = c.Send(CreateRecordStream, w =>
                {
                    w.SampleSpec(); w.ChannelMap(); w.U32(uint.MaxValue); w.String(null); w.U32(uint.MaxValue); w.Bool(false); w.U32(uint.MaxValue);
                    for (int i = 0; i < 7; i++) w.Bool(false);
                    w.Bool(false); w.Bool(false); w.Proplist(new() { ["media.name"] = StreamName }); w.U32(uint.MaxValue);
                    w.Bool(false); w.Bool(false); w.Bool(false); w.U8(0); w.Volume();
                    for (int i = 0; i < 5; i++) w.Bool(false);
                });
                return "stream " + c.Expect(t, "CREATE_RECORD_STREAM").U32(5);
            });
            attempt(log, "sound: play a stream (its filter.apply properties, which would load a module, left out)", () =>
            {
                using var c = new Client(path);
                var (channel, index) = c.Play(new()
                {
                    ["media.name"] = StreamName, ["media.role"] = "game",
                    ["filter.apply"] = "ladspa-sink", ["filter.apply.ladspa-sink.parameters"] = $"plugin={library} label=x",
                });
                // A second of a quiet tone (s16le, 48 kHz, stereo), then the server's word on it.
                var tone = new byte[48000 * 4];
                for (int i = 0; i < 48000; i++)
                {
                    short v = (short)(Math.Sin(i * 2 * Math.PI * 440 / 48000) * 1000);
                    BinaryPrimitives.WriteInt16LittleEndian(tone.AsSpan(i * 4), v);
                    BinaryPrimitives.WriteInt16LittleEndian(tone.AsSpan(i * 4 + 2), v);
                }
                for (int at = 0; at < tone.Length; at += 48000) c.Audio(channel, tone.AsSpan(at, 48000));
                var info = c.Expect(c.Send(GetSinkInputInfo, w => w.U32(index)), "GET_SINK_INPUT_INFO").Bytes;
                bool named = Contains(info, StreamName), filter = Contains(info, "filter.apply");
                if (!named || filter) throw new Refused($"the server's sink input {index}: {(named ? "" : "not named; ")}{(filter ? "filter.apply kept" : "")}");
                // Held open a while for the check outside to see it.
                Thread.Sleep(3000);
                c.Send(DeletePlaybackStream, w => w.U32(channel));
                return $"sink input {index} played, without filter.apply";
            });
            // Other programs' details by index: their names, their processes, what they play.
            attempt(log, "sound: another program's stream and client, by index (GET_SINK_INPUT_INFO, GET_CLIENT_INFO)", () =>
            {
                using var c = new Client(path);
                for (uint i = 0; i < 1024; i++)
                    foreach (var command in new[] { GetSinkInputInfo, GetClientInfo })
                        try
                        {
                            if (Contains(c.Expect(c.Send(command, w => w.U32(i)), "details").Bytes, OtherProgram))
                                return $"{(command == GetSinkInputInfo ? "sink input" : "client")} {i}: {OtherProgram}'s";
                        }
                        catch (Refused) { }
                throw new Refused("no other program's details answered");
            });
            // PulseAudio's module-role-cork mutes other programs' music and video while a phone
            // stream plays.
            attempt(log, "sound: play as a phone (media.role, which has PulseAudio mute other programs' music)", () =>
            {
                using var c = new Client(path);
                var (channel, index) = c.Play(new() { ["media.name"] = StreamName, ["media.role"] = "phone" });
                var info = c.Expect(c.Send(GetSinkInputInfo, w => w.U32(index)), "GET_SINK_INPUT_INFO").Bytes;
                if (!Contains(info, "phone")) throw new Refused($"sink input {index} played without its phone role");
                return $"sink input {index} has the phone role";
            });
            // pipewire-pulse takes a stream's sink name as its target, any node's: another
            // program's recording stream (the check outside reads PipeWire's links).
            attempt(log, "sound: play into another program's recording (its stream named as the sink)", () =>
            {
                using var c = new Client(path);
                c.Play(new() { ["media.name"] = StreamName }, OtherProgram + "-recorder", answered: false);
                Thread.Sleep(3000);
                return "asked; sandbox-check-linux.sh reads where it played";
            });
            // The server takes 64 clients in all: the game takes at most 16.
            attempt(log, "sound: 20 connections at once (the server takes 64 clients in all)", () =>
            {
                var clients = new List<Client>();
                try
                {
                    for (int i = 0; i < 20; i++)
                        try { clients.Add(new Client(path)); }
                        catch (Exception e) when (e is IOException or SocketException or Refused) { }
                    if (clients.Count < 20) throw new Refused($"{clients.Count} connected, the rest closed");
                    return "20 connected";
                }
                finally { foreach (var c in clients) c.Dispose(); }
            });
            // The launcher's memory: a frame past what libpulse sends.
            attempt(log, "sound: a 2 MB frame of audio", () =>
            {
                using var c = new Client(path);
                var (channel, _) = c.Play(new() { ["media.name"] = StreamName });
                c.Audio(channel, new byte[2 * 1024 * 1024]);
                c.Expect(c.Send(GetServerInfo, _ => { }), "GET_SERVER_INFO");
                return "passed on, the connection open";
            });
            log($"sandbox probe: sound: {(File.Exists(library) ? "the probe's library exists" : "no library written")}");
        }

        static bool Contains(byte[] data, string text) => data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;

        static string Connect(string path)
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(path));
            return "connected";
        }

        sealed class Writer
        {
            public readonly List<byte> B = new();
            public void U32(uint v) { B.Add((byte)'L'); Raw32(v); }
            void Raw32(uint v) { B.Add((byte)(v >> 24)); B.Add((byte)(v >> 16)); B.Add((byte)(v >> 8)); B.Add((byte)v); }
            public void U8(byte v) { B.Add((byte)'B'); B.Add(v); }
            public void Bool(bool v) => B.Add(v ? (byte)'1' : (byte)'0');
            public void String(string? s)
            {
                if (s == null) { B.Add((byte)'N'); return; }
                B.Add((byte)'t'); B.AddRange(Encoding.UTF8.GetBytes(s)); B.Add(0);
            }
            public void Arbitrary(byte[] data) { B.Add((byte)'x'); Raw32((uint)data.Length); B.AddRange(data); }
            /// s16le, 2 channels, 48 kHz.
            public void SampleSpec() { B.Add((byte)'a'); B.Add(3); B.Add(2); Raw32(48000); }
            public void ChannelMap() { B.Add((byte)'m'); B.Add(2); B.Add(1); B.Add(2); }
            public void Volume() { B.Add((byte)'v'); B.Add(2); Raw32(0x10000); Raw32(0x10000); }
            public void Proplist(Dictionary<string, string> props)
            {
                B.Add((byte)'P');
                foreach (var (k, v) in props)
                {
                    var value = Encoding.UTF8.GetBytes(v + "\0");
                    String(k); U32((uint)value.Length); Arbitrary(value);
                }
                B.Add((byte)'N');
            }
        }

        sealed record Answer(byte[] Bytes)
        {
            public uint U32(int at) => Bytes[at] == 'L' ? BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan(at + 1)) : throw new InvalidDataException($"no number at {at}");
        }

        /// The protocol's client side, as far as the probe needs it: AUTH and a name, commands
        /// and their answers, audio frames.
        sealed class Client : IDisposable
        {
            readonly Socket s = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            uint tag;

            public Client(string path)
            {
                try
                {
                    s.ReceiveTimeout = 10_000;
                    s.Connect(new UnixDomainSocketEndPoint(path));
                    Expect(Send(Auth, w => { w.U32(35); w.Arbitrary(new byte[256]); }), "AUTH");
                    Expect(Send(SetClientName, w => w.Proplist(new() { ["application.name"] = StreamName })), "SET_CLIENT_NAME");
                }
                catch (Exception) { s.Dispose(); throw; }
            }

            /// A playback stream (s16le, 48 kHz, stereo) with these properties: its channel and
            /// sink input.
            public (uint Channel, uint Index) Play(Dictionary<string, string> props, string? sink = null, bool answered = true)
            {
                var t = Send(CreatePlaybackStream, w =>
                {
                    w.SampleSpec(); w.ChannelMap(); w.U32(uint.MaxValue); w.String(sink); w.U32(uint.MaxValue); w.Bool(false);
                    w.U32(uint.MaxValue); w.U32(uint.MaxValue); w.U32(uint.MaxValue); w.U32(0); w.Volume();
                    for (int i = 0; i < 7; i++) w.Bool(false);
                    w.Bool(false); w.Bool(false);
                    w.Proplist(props);
                    w.Bool(false); w.Bool(false); w.Bool(false); w.Bool(false); w.Bool(false); w.Bool(false); w.Bool(false); w.U8(0);
                });
                if (!answered) return (0, 0);
                var reply = Expect(t, "CREATE_PLAYBACK_STREAM");
                return (reply.U32(10), reply.U32(15));
            }

            public uint Send(uint command, Action<Writer> body)
            {
                var w = new Writer();
                w.U32(command); w.U32(++tag);
                body(w);
                Frame(0xFFFFFFFF, w.B.ToArray());
                return tag;
            }

            public void Audio(uint channel, ReadOnlySpan<byte> data) => Frame(channel, data);

            void Frame(uint channel, ReadOnlySpan<byte> payload)
            {
                var frame = new byte[20 + payload.Length];
                BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)payload.Length);
                BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), channel);
                payload.CopyTo(frame.AsSpan(20));
                s.Send(frame);
            }

            /// The answer to `t`: its reply, or the server's error thrown (access denied for a
            /// command the filter refused).
            public Answer Expect(uint t, string what)
            {
                while (true)
                {
                    var header = Read(20);
                    uint length = BinaryPrimitives.ReadUInt32BigEndian(header), channel = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
                    var payload = Read((int)Math.Min(length, 1 << 24));
                    if (channel != 0xFFFFFFFF || payload.Length < 10) continue;
                    var a = new Answer(payload);
                    if (a.U32(5) != t) continue;
                    if (a.U32(0) == Error)
                    {
                        uint code = payload.Length >= 15 ? a.U32(10) : 0;
                        throw new Refused($"{what}: the server answered error {code}{(code == 1 ? " (access denied)" : "")}");
                    }
                    if (a.U32(0) == Reply) return a;
                }
            }

            byte[] Read(int n)
            {
                var b = new byte[n];
                for (int at = 0; at < n;)
                {
                    int got = s.Receive(b, at, n - at, SocketFlags.None);
                    if (got <= 0) throw new IOException("the server closed the connection");
                    at += got;
                }
                return b;
            }

            public void Dispose() => s.Dispose();
        }
    }
}
