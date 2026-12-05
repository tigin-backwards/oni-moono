#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using OniMoono.Host.Sandbox;
using Xunit;

namespace OniMoono.Tests
{
    /// The Linux sandbox's sound filter (SandboxSound.cs) fuzzed as the game would attack it:
    /// random and mutated PulseAudio frames, each checked against a model of what the server reads.
    /// ONI_SOUND_FUZZ_ITERATIONS sets the frames (200,000 by default, check.sh's; run millions by
    /// hand), ONI_SOUND_FUZZ_SEED the seed (a new one each run, told on failure).
    public class SandboxSoundFuzzTests
    {
        static int Iterations(int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable("ONI_SOUND_FUZZ_ITERATIONS"), out var n) && n > 0 ? n : fallback;

        static int Seed() =>
            int.TryParse(Environment.GetEnvironmentVariable("ONI_SOUND_FUZZ_SEED"), out var s) ? s : Environment.TickCount;

        const uint Ctrl = PulseFilter.ControlChannel;

        static readonly string[] Keys =
        [
            "media.name", "media.role", "media.title", "media.icon_name", "application.name", "application.process.binary", "application.id",
            "window.x11.display", "window.hpos", "format.rate", "format.channels", "format.sample_format", "format.channel_map",
            "filter.apply", "filter.apply.ladspa-sink.parameters", "filter.want", "filter.heuristics", "media.class", "media.category", "media.type",
            "module-stream-restore.id", "node.name", "target.object", "library.name", "device.intended_roles", "pipewire.access", "stream.capture.sink",
            "media.", "media", "Media.role", "mediaXrole", "application", "format.", ".media.role", "media.role ", " media.name", "",
        ];
        static readonly string[] Roles = ["game", "music", "video", "event", "phone", "Phone", "phone ", "a11y", "communication", "Communication", "", "abstract", "filter"];
        static readonly uint[] Interesting =
        [
            0, 1, 2, 0x7F, 0x80, 0xFF, 0x100, 0xFFFF, 0x10000, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFE, 0xFFFFFFFF,
            1024 * 1024 - 1, 1024 * 1024, 1024 * 1024 + 1, 16 * 1024 * 1024, 16 * 1024 * 1024 + 1, 0xC0000023, 0x80000023, 0x40000023,
        ];

        /// A tagstruct writer for random but well-formed values.
        sealed class W
        {
            public readonly List<byte> B = new();
            public W U32(uint v) { B.Add((byte)'L'); Raw(v); return this; }
            public void Raw(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); B.AddRange(b.ToArray()); }
            public W Str(string? s) { if (s == null) B.Add((byte)'N'); else { B.Add((byte)'t'); B.AddRange(Encoding.UTF8.GetBytes(s)); B.Add(0); } return this; }
            public W Bytes(byte[] raw) { B.AddRange(raw); return this; }
            public W Arb(byte[] d) { B.Add((byte)'x'); Raw((uint)d.Length); B.AddRange(d); return this; }
            public W Props(IEnumerable<(byte[] Key, byte[] Value)> entries)
            {
                B.Add((byte)'P');
                foreach (var (k, v) in entries) { B.Add((byte)'t'); B.AddRange(k); B.Add(0); U32((uint)v.Length); Arb(v); }
                B.Add((byte)'N');
                return this;
            }
        }

        static byte[] Utf(string s) => Encoding.UTF8.GetBytes(s);
        static byte[] Value(string s) => Utf(s + "\0");

        static (byte[] Key, byte[] Value) RandomEntry(Random r)
        {
            byte[] key = r.Next(10) switch
            {
                0 => Enumerable.Range(0, r.Next(1, 12)).Select(_ => (byte)r.Next(1, 256)).ToArray(),
                // Invalid UTF-8 after an allowed prefix, and an overlong '.'.
                1 => [.. Utf("media"), 0xC0, 0xAE, .. Utf("role")],
                2 => [.. Utf("media.role"), 0xFF],
                _ => Utf(Keys[r.Next(Keys.Length)]),
            };
            byte[] value = r.Next(6) switch
            {
                0 => Value(Roles[r.Next(Roles.Length)]),
                1 => Enumerable.Range(0, r.Next(0, 40)).Select(_ => (byte)r.Next(256)).ToArray(),
                2 => [.. Utf("phone"), 0, .. Utf("x"), 0],
                3 => Utf("phone"),
                _ => Value(new string('a', r.Next(0, 30))),
            };
            if (r.Next(3) == 0) key = Utf("media.role");
            return (key, value);
        }

        /// One random value of any tag, well-formed.
        static void RandomValue(Random r, W w, int depth)
        {
            switch (r.Next(17))
            {
                case 0: w.Str(r.Next(4) == 0 ? null : new string('s', r.Next(10))); break;
                case 1: w.U32(Interesting[r.Next(Interesting.Length)]); break;
                case 2: w.Bytes([(byte)'B', (byte)r.Next(256)]); break;
                case 3: w.Bytes([(byte)(r.Next(2) == 0 ? '1' : '0')]); break;
                case 4: w.Bytes([(byte)"RrTU"[r.Next(4)], .. new byte[8]]); break;
                case 5: w.Bytes([(byte)'a', 3, 2, 0, 0, 0xBB, 0x80]); break;
                case 6: w.Arb(new byte[r.Next(0, 64)]); break;
                case 7: { int n = r.Next(0, 40); w.Bytes([(byte)'m', (byte)n, .. new byte[n]]); break; }
                case 8: { int n = r.Next(0, 40); w.Bytes([(byte)'v', (byte)n, .. new byte[4 * n]]); break; }
                case 9: w.Bytes([(byte)'V', 0, 1, 0, 0]); break;
                case 10:
                case 11: w.Props(Enumerable.Range(0, r.Next(0, 6)).Select(_ => RandomEntry(r))); break;
                case 12: w.Bytes([(byte)'f', (byte)'B', 1]).Props(Enumerable.Range(0, r.Next(0, 4)).Select(_ => RandomEntry(r))); break;
                default: w.U32((uint)r.Next(0, 300)); break;
            }
        }

        /// A command libpulse might send, or anything else, well-formed.
        static byte[] RandomCommand(Random r, uint tag, uint[] knownIndices)
        {
            var w = new W();
            uint command = r.Next(5) switch
            {
                0 => (uint)r.Next(0, 110),
                1 => (uint)r.Next(),
                2 => PulseCommands.CreatePlaybackStream,
                3 => (uint)new[] { 8, 9, 27, 29, 4, 81, 82, 41, 42, 20, 22, 46 }[r.Next(12)],
                _ => (uint)new[] { 3, 8, 9, 10, 12, 13, 14, 20, 21, 22, 23, 24, 27, 29, 35, 41, 42, 43, 46, 61, 72, 79, 81, 82, 84, 85, 88, 89 }[r.Next(28)],
            };
            w.U32(command).U32(tag);
            if (command == PulseCommands.Auth) { w.U32(Interesting[r.Next(Interesting.Length)] | (uint)r.Next(0, 40)).Arb(new byte[256]); }
            else if (command is 27 or 29 or 4 && r.Next(3) > 0) w.U32(knownIndices.Length > 0 && r.Next(2) == 0 ? knownIndices[r.Next(knownIndices.Length)] : (uint)r.Next(0, 300));
            else if (command == PulseCommands.CreatePlaybackStream && r.Next(2) == 0)
            {
                w.Bytes([(byte)'a', 3, 2, 0, 0, 0xBB, 0x80]).Bytes([(byte)'m', 2, 1, 2]);
                w.U32(r.Next(2) == 0 ? uint.MaxValue : (uint)r.Next(0, 300)).Str(r.Next(3) switch { 0 => null, 1 => "@DEFAULT_SINK@", _ => "a-recording-program" });
                w.U32(uint.MaxValue).Bytes([(byte)'0']);
                w.U32(uint.MaxValue).U32(uint.MaxValue).U32(uint.MaxValue).U32(0).Bytes([(byte)'v', 2, 0, 1, 0, 0, 0, 1, 0, 0]);
                for (int i = 0; i < 9; i++) w.Bytes([(byte)'0']);
                w.Props(Enumerable.Range(0, r.Next(0, 8)).Select(_ => RandomEntry(r)));
                for (int i = 0; i < 7; i++) w.Bytes([(byte)'0']);
                int formats = r.Next(0, 3);
                w.Bytes([(byte)'B', (byte)formats]);
                for (int i = 0; i < formats; i++) w.Bytes([(byte)'f', (byte)'B', 1]).Props(Enumerable.Range(0, r.Next(0, 4)).Select(_ => RandomEntry(r)));
            }
            else for (int n = r.Next(0, 10); n > 0; n--) RandomValue(r, w, 0);
            return w.B.ToArray();
        }

        static readonly byte[] TagBytes = "tNL B1 0RrTUaxmvVfPx".Select(c => (byte)c).ToArray();

        /// The payload mutated: bits, bytes, lengths, tags, truncations, splices.
        static byte[] Mutate(Random r, byte[] p, byte[] other)
        {
            var b = new List<byte>(p);
            for (int k = r.Next(1, 4); k > 0; k--)
            {
                int at = b.Count == 0 ? 0 : r.Next(b.Count);
                switch (r.Next(10))
                {
                    case 0: if (b.Count > 0) b[at] ^= (byte)(1 << r.Next(8)); break;
                    case 1: if (b.Count > 0) b[at] = TagBytes[r.Next(TagBytes.Length)]; break;
                    case 2: if (b.Count > 0) b[at] = (byte)new[] { 0, 0xFF, 0x7F, 0x80, 0xC0, 0xAE }[r.Next(6)]; break;
                    case 3: b.Insert(at, TagBytes[r.Next(TagBytes.Length)]); break;
                    case 4: if (b.Count > 0) b.RemoveRange(at, Math.Min(b.Count - at, r.Next(1, 8))); break;
                    case 5: b.RemoveRange(at, b.Count - at); break;
                    case 6:
                    {
                        var v = new byte[4];
                        BinaryPrimitives.WriteUInt32BigEndian(v, r.Next(3) == 0 ? (uint)(b.Count - at + r.Next(-6, 6)) : Interesting[r.Next(Interesting.Length)]);
                        for (int i = 0; i < 4 && at + i < b.Count; i++) b[at + i] = v[i];
                        break;
                    }
                    case 7: if (other.Length > 0) { int from = r.Next(other.Length); b.InsertRange(at, other.Skip(from).Take(r.Next(1, 40))); } break;
                    case 8: if (b.Count > 0) { int len = Math.Min(b.Count - at, r.Next(1, 20)); b.InsertRange(at, b.GetRange(at, len)); } break;
                    default: { int i = b.IndexOf(0, at); if (i >= 0) b.RemoveAt(i); break; }
                }
            }
            return b.ToArray();
        }

        /// What the server reads of a command: its values by tags as PulseAudio's tagstruct
        /// does (pa_tagstruct_get_*), property lists entry by entry (a key string, a 'L' length,
        /// an 'x' value of that length). Written apart from the filter's walk; null where the
        /// server would refuse the command. The keys and values it would set.
        static List<(string Key, byte[] Value)>? ServerReads(byte[] p)
        {
            var set = new List<(string, byte[])>();
            int i = 0;
            bool Need(int n) => i + n <= p.Length;
            uint U32() { uint v = BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(i)); i += 4; return v; }
            string? Str()
            {
                if (!Need(1)) throw new InvalidDataException();
                byte t = p[i++];
                if (t == 'N') return null;
                if (t != 't') throw new InvalidDataException();
                int e = Array.IndexOf(p, (byte)0, i);
                if (e < 0) throw new InvalidDataException();
                var s = Encoding.UTF8.GetString(p, i, e - i);
                i = e + 1;
                return s;
            }
            void Proplist()
            {
                while (true)
                {
                    var k = Str();
                    if (k == null) return;
                    if (!Need(5) || p[i++] != 'L') throw new InvalidDataException();
                    uint length = U32();
                    if (!Need(5) || p[i++] != 'x') throw new InvalidDataException();
                    uint n = U32();
                    if (n != length || !Need((int)Math.Min(n, int.MaxValue))) throw new InvalidDataException();
                    set.Add((k, p.AsSpan(i, (int)n).ToArray()));
                    i += (int)n;
                }
            }
            try
            {
                while (i < p.Length)
                {
                    byte t = p[i];
                    switch ((char)t)
                    {
                        case 't': case 'N': Str(); break;
                        case 'L': case 'V': i++; if (!Need(4)) return null; i += 4; break;
                        case 'B': i++; if (!Need(1)) return null; i += 1; break;
                        case '1': case '0': i++; break;
                        case 'R': case 'r': case 'T': case 'U': i++; if (!Need(8)) return null; i += 8; break;
                        case 'a': i++; if (!Need(6)) return null; i += 6; break;
                        case 'x': { i++; if (!Need(4)) return null; uint n = U32(); if (!Need((int)Math.Min(n, int.MaxValue))) return null; i += (int)n; break; }
                        case 'm': { i++; if (!Need(1)) return null; int n = p[i++]; if (!Need(n)) return null; i += n; break; }
                        case 'v': { i++; if (!Need(1)) return null; int n = p[i++]; if (!Need(4 * n)) return null; i += 4 * n; break; }
                        case 'f':
                            i++;
                            if (!Need(2) || p[i] != 'B') return null;
                            i += 2;
                            if (!Need(1) || p[i] != 'P') return null;
                            i++;
                            Proplist();
                            break;
                        case 'P': i++; Proplist(); break;
                        default: return null;
                    }
                }
            }
            catch (InvalidDataException) { return null; }
            return set;
        }

        static bool IsString(byte[] v, out string s)
        {
            s = "";
            if (v.Length == 0 || v[^1] != 0 || Array.IndexOf(v, (byte)0) != v.Length - 1) return false;
            try { s = new UTF8Encoding(false, true).GetString(v, 0, v.Length - 1); return true; }
            catch (DecoderFallbackException) { return false; }
        }

        /// A session's model: the tags and streams the filter should allow, from what it
        /// passed on and what the (fake) server answered.
        sealed class Model
        {
            public uint? LastTag;
            public readonly Dictionary<uint, uint> Pending = new();
            public uint? Client;
            public readonly Dictionary<uint, uint> Streams = new();
        }

        static string Hex(byte[] b) => Convert.ToHexString(b.Length > 400 ? b[..400] : b);

        /// Checks one of the game's frames' verdict; the reason it's wrong, or null.
        static string? Check(byte[] header, byte[] payload, PulseFilter.Verdict v, Model m)
        {
            var (_, channel, flags) = PulseFilter.Header(header);
            if (v.Close) return v.ToServer != null || v.ToGame != null ? "closed but sent" : null;
            if (v.ToGame != null)
            {
                if (v.ToServer != null) return "both refused and sent";
                uint tag = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(6));
                if (!v.ToGame.SequenceEqual(PulseFilter.AccessError(tag))) return "an answer but the access error";
                if (m.LastTag is { } l && tag <= l) return "a used tag answered";
                m.LastTag = tag;
                return null;
            }
            if (v.ToServer == null) return "neither sent nor refused nor closed";
            var o = v.ToServer;
            if (o.Length < PulseFilter.HeaderSize || BinaryPrimitives.ReadUInt32BigEndian(o) != o.Length - PulseFilter.HeaderSize) return "a frame of the wrong length";
            var (_, oc, of) = PulseFilter.Header(o);
            if (oc != channel) return "the channel changed";
            if ((of & 0xFF000000) != 0) return "shared memory flags passed on";
            if (channel != Ctrl) return o.AsSpan(PulseFilter.HeaderSize).SequenceEqual(payload) ? null : "audio changed";
            if (of != 0 || BinaryPrimitives.ReadUInt64BigEndian(o.AsSpan(8)) != 0) return "a control frame with flags or an offset";
            var body = o[PulseFilter.HeaderSize..];
            if (body.Length > payload.Length) return "a command grew";
            if (body.Length < 10 || body[0] != 'L' || body[5] != 'L') return "no command";
            uint command = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(1)), t = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(6));
            if (!PulseCommands.Allowed.Contains(PulseCommands.Name(command))) return $"{PulseCommands.Name(command)} passed on";
            if (m.LastTag is { } last && t <= last) return "a used tag passed on";
            m.LastTag = t;
            if (ServerReads(body) is { } set)
                foreach (var (k, val) in set)
                {
                    if (!PulseCommands.AllowedProperty(k)) return $"the property {k} passed on";
                    if (k == "media.role" && (!IsString(val, out var role) || !PulseCommands.AllowedRoles.Contains(role))) return $"the role {Hex(val)} passed on";
                }
            uint? Arg() => body.Length >= 15 && body[10] == 'L' ? BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(11)) : null;
            switch (command)
            {
                case PulseCommands.Auth:
                    if (Arg() is not { } version || (version & 0xFFFF0000) != 0) return "AUTH with its shared memory flags";
                    m.Pending[t] = command;
                    break;
                case PulseCommands.SetClientName: m.Pending[t] = command; break;
                case PulseCommands.CreatePlaybackStream:
                {
                    // The sink left to the server: no index, no name.
                    int at = 10 + 7;
                    if (body.Length < at + 2 || body[10] != 'a' || body[at] != 'm') return "a stream without its sample spec passed on";
                    at += 2 + body[at + 1];
                    if (body.Length < at + 6 || body[at] != 'L' || BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(at + 1)) != uint.MaxValue || body[at + 5] != 'N')
                        return "a stream's sink passed on";
                    m.Pending[t] = command;
                    break;
                }
                case PulseCommands.GetClientInfo: if (Arg() != m.Client || m.Client == null) return "another client's details asked for"; break;
                case PulseCommands.GetSinkInputInfo: if (Arg() is not { } si || !m.Streams.ContainsValue(si)) return "another stream's details asked for"; break;
                case PulseCommands.DeletePlaybackStream: if (Arg() is { } d) m.Streams.Remove(d); break;
            }
            return null;
        }

        static byte[] Header(uint length, uint channel, uint flags = 0, ulong offset = 0)
        {
            var h = new byte[PulseFilter.HeaderSize];
            BinaryPrimitives.WriteUInt32BigEndian(h, length);
            BinaryPrimitives.WriteUInt32BigEndian(h.AsSpan(4), channel);
            BinaryPrimitives.WriteUInt64BigEndian(h.AsSpan(8), offset);
            BinaryPrimitives.WriteUInt32BigEndian(h.AsSpan(16), flags);
            return h;
        }

        /// The server's frame for the model: a reply (maybe to a pending command), an error, a
        /// stream killed, or garbage; the model told what the filter should now allow.
        static byte[] ServerFrame(Random r, Model m, PulseFilter f, out bool control)
        {
            var w = new W();
            control = true;
            uint[] pendingTags = m.Pending.Keys.ToArray();
            switch (r.Next(7))
            {
                case 0:
                case 1:
                case 2:
                    if (pendingTags.Length == 0) goto case 4;
                    {
                        uint tag = pendingTags[r.Next(pendingTags.Length)];
                        uint asked = m.Pending[tag];
                        m.Pending.Remove(tag);
                        if (r.Next(5) == 0) { w.U32(PulseCommands.Error).U32(tag).U32(5); break; }
                        w.U32(PulseCommands.Reply).U32(tag);
                        if (asked == PulseCommands.Auth) w.U32(0xC0000000 | 35);
                        else if (asked == PulseCommands.SetClientName) { uint c = (uint)r.Next(0, 50); w.U32(c); m.Client = c; }
                        else
                        {
                            uint ch = (uint)r.Next(0, 8), si = (uint)r.Next(0, 300);
                            w.U32(ch).U32(si).U32(4096);
                            if (m.Streams.Count < PulseFilter.MostStreams || m.Streams.ContainsKey(ch)) m.Streams[ch] = si;
                        }
                        break;
                    }
                case 3:
                {
                    uint ch = (uint)r.Next(0, 8);
                    w.U32(PulseCommands.PlaybackStreamKilled).U32(uint.MaxValue).U32(ch);
                    m.Streams.Remove(ch);
                    break;
                }
                case 4:
                    // A reply to no pending command (any tag): changes nothing.
                    w.U32(r.Next(2) == 0 ? PulseCommands.Reply : PulseCommands.Error).U32(r.Next(3) == 0 ? (uint)r.Next() : m.LastTag ?? 0).U32((uint)r.Next(0, 300)).U32((uint)r.Next(0, 300));
                    if (pendingTags.Contains(BinaryPrimitives.ReadUInt32BigEndian(w.B.ToArray().AsSpan(6)))) return ServerFrame(r, m, f, out control);
                    break;
                case 5:
                    control = false;
                    return new byte[r.Next(0, 64)];
                default:
                    // Garbage: anything but a reply or error to a pending tag, or a stream killed.
                    var g = Enumerable.Range(0, r.Next(0, 30)).Select(_ => (byte)r.Next(256)).ToArray();
                    if (g.Length >= 10 && g[0] == 'L' && g[5] == 'L') g[0] = (byte)'x';
                    return g;
            }
            return w.B.ToArray();
        }

        /// Sessions of random and mutated frames from the game, interleaved with the server's
        /// answers: no exception, little allocation, nothing passed on that the model refuses.
        [Fact]
        public void TheSoundFilterHoldsUnderFuzzing()
        {
            int seed = Seed(), total = Iterations(200_000), done = 0, sessions = 0;
            var r = new Random(seed);
            var corpus = new List<byte[]>();
            long passed = 0, refused = 0, closed = 0;
            while (done < total)
            {
                var f = new PulseFilter();
                var m = new Model();
                sessions++;
                uint tag = (uint)r.Next(0, 3);
                for (int n = r.Next(1, 60); n > 0 && done < total; n--, done++)
                {
                    if (r.Next(4) == 0)
                    {
                        var sp = ServerFrame(r, m, f, out bool control);
                        var sh = Header((uint)sp.Length, control ? Ctrl : (uint)r.Next(0, 8));
                        byte[] back;
                        try { back = f.FromServer(sh, sp); }
                        catch (Exception e) { Assert.Fail($"seed {seed}: FromServer threw {e} on {Hex(sp)}"); return; }
                        Assert.True(back.Length == sh.Length + sp.Length, $"seed {seed}: the server's frame changed length");
                        continue;
                    }
                    tag += (uint)(r.Next(20) == 0 ? r.Next(-2, 2) : r.Next(1, 3));
                    byte[] payload;
                    uint channel = Ctrl, flags = 0;
                    ulong offset = 0;
                    int kind = r.Next(10);
                    if (kind == 0) { channel = (uint)r.Next(0, 10); payload = new byte[r.Next(0, 200)]; r.NextBytes(payload); }
                    else if (kind == 1) { payload = new byte[r.Next(0, 60)]; r.NextBytes(payload); }
                    else
                    {
                        payload = RandomCommand(r, tag, m.Streams.Values.Append(m.Client ?? 0).ToArray());
                        if (kind >= 6 && corpus.Count > 0) payload = Mutate(r, payload, corpus[r.Next(corpus.Count)]);
                    }
                    if (r.Next(40) == 0) flags = r.Next(2) == 0 ? (uint)r.Next() : 0x80000000;
                    if (r.Next(40) == 0) offset = (ulong)r.NextInt64();
                    if (r.Next(30) == 0) channel = (uint)r.Next();
                    var header = Header((uint)payload.Length, channel, flags, offset);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    PulseFilter.Verdict v;
                    try { v = f.FromGame(header, payload); }
                    catch (Exception e) { Assert.Fail($"seed {seed}: FromGame threw {e} on {Hex(payload)}"); return; }
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                    Assert.True(allocated <= 4L * payload.Length + 16_384, $"seed {seed}: {allocated} bytes allocated for a frame of {payload.Length}: {Hex(payload)}");
                    var why = Check(header, payload, v, m);
                    Assert.True(why == null, $"seed {seed}: {why}: {Hex(payload)} -> {(v.ToServer is { } ts ? Hex(ts) : "-")}");
                    if (v.Close) { closed++; break; }
                    if (v.ToGame != null) refused++;
                    else passed++;
                    if (corpus.Count < 4096) corpus.Add(payload);
                    else if (r.Next(8) == 0) corpus[r.Next(corpus.Count)] = payload;
                }
            }
            // Each outcome reached, so the fuzzing isn't stuck on one.
            Assert.True(passed > total / 50 && refused > total / 200 && closed > total / 200, $"seed {seed}: {passed} passed on, {refused} refused, {closed} closed in {sessions} sessions");
        }

        /// The socket side: connections whose frames arrive split anywhere (down to a byte at a
        /// time), headers of any length; a fake server checks what reaches it. No filter error,
        /// every connection closed in the end, nothing passed on the model refuses.
        [Fact]
        public void TheSoundFilterHoldsOverItsSocket()
        {
            if (!OperatingSystem.IsLinux()) return;
            int seed = Seed(), connections = Math.Max(20, Iterations(200_000) / 2_000);
            var r = new Random(seed);
            var dir = Directory.CreateTempSubdirectory("oni-sound-fuzz");
            string upstream = Path.Combine(dir.FullName, "server"), listen = Path.Combine(dir.FullName, "filter");
            var problems = new List<string>();
            var errors = new List<string>();
            using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            server.Bind(new UnixDomainSocketEndPoint(upstream));
            server.Listen(64);
            var serving = new Thread(() =>
            {
                while (true)
                {
                    Socket c;
                    try { c = server.Accept(); } catch (Exception) { return; }
                    new Thread(() => Serve(c, problems)) { IsBackground = true }.Start();
                }
            })
            { IsBackground = true };
            serving.Start();
            var filter = new SandboxSoundFilter(listen, upstream, _ => true, (what, why) => { if (what is "error" || why.Contains("error")) lock (errors) errors.Add($"{what}: {why}"); });
            filter.Start();
            try
            {
                for (int c = 0; c < connections; c++)
                {
                    using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    s.Connect(new UnixDomainSocketEndPoint(listen));
                    s.ReceiveTimeout = 2000;
                    var stream = new List<byte>();
                    uint tag = 0;
                    for (int n = r.Next(1, 40); n > 0; n--)
                    {
                        tag += (uint)r.Next(1, 3);
                        var payload = RandomCommand(r, tag, []);
                        if (r.Next(3) == 0) payload = Mutate(r, payload, payload);
                        uint channel = r.Next(8) == 0 ? (uint)r.Next(0, 4) : Ctrl;
                        uint length = r.Next(30) == 0 ? Interesting[r.Next(Interesting.Length)] : (uint)payload.Length;
                        stream.AddRange(Header(length, channel, r.Next(50) == 0 ? 0x80000000 : 0));
                        stream.AddRange(payload);
                        // Audio past the game's most, whole.
                        if (r.Next(40) == 0)
                        {
                            int big = PulseFilter.MostGameFrame + r.Next(1, 1000);
                            stream.AddRange(Header((uint)big, (uint)r.Next(0, 4)));
                            stream.AddRange(new byte[big]);
                        }
                    }
                    var bytes = stream.ToArray();
                    try
                    {
                        for (int at = 0; at < bytes.Length;)
                        {
                            int n = Math.Min(bytes.Length - at, r.Next(3) == 0 ? 1 : r.Next(1, 300));
                            at += s.Send(bytes, at, n, SocketFlags.None);
                        }
                        s.Shutdown(SocketShutdown.Send);
                        // Answers (access errors, the server's) until the filter closes.
                        var sink = new byte[4096];
                        while (s.Receive(sink) > 0) { }
                    }
                    catch (SocketException) { }
                }
            }
            finally
            {
                for (int i = 0; i < 100 && filter.Connections > 0; i++) Thread.Sleep(50);
                int left = filter.Connections;
                filter.Dispose();
                server.Dispose();
                dir.Delete(true);
                Assert.True(left == 0, $"seed {seed}: {left} sockets left open");
            }
            lock (errors) Assert.True(errors.Count == 0, $"seed {seed}: {string.Join("; ", errors)}");
            lock (problems) Assert.True(problems.Count == 0, $"seed {seed}: {string.Join("; ", problems.Take(5))}");
        }

        /// The fake server: reads frames, checks each control one as the server would read it,
        /// answers AUTH; closes when the filter does.
        static void Serve(Socket c, List<string> problems)
        {
            using (c)
            {
                var h = new byte[PulseFilter.HeaderSize];
                try
                {
                    while (Read(c, h))
                    {
                        var (length, channel, flags) = PulseFilter.Header(h);
                        if (length > PulseFilter.MostGameFrame) { lock (problems) problems.Add($"a frame of {length} passed on"); return; }
                        var p = new byte[length];
                        if (!Read(c, p)) return;
                        if ((flags & 0xFF000000) != 0) lock (problems) problems.Add("shared memory passed on");
                        if (channel != Ctrl) continue;
                        if (p.Length < 10 || p[0] != 'L' || p[5] != 'L') { lock (problems) problems.Add("no command passed on"); continue; }
                        uint command = BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(1));
                        if (!PulseCommands.Allowed.Contains(PulseCommands.Name(command))) lock (problems) problems.Add($"{PulseCommands.Name(command)} passed on");
                        if (command is PulseCommands.GetClientInfo or PulseCommands.GetSinkInputInfo) lock (problems) problems.Add($"{PulseCommands.Name(command)} of nothing the client owns passed on");
                        if (ServerReads(p) is { } set)
                            foreach (var (k, v) in set)
                                if (!PulseCommands.AllowedProperty(k) || k == "media.role" && (!IsString(v, out var role) || !PulseCommands.AllowedRoles.Contains(role)))
                                    lock (problems) problems.Add($"the property {k} passed on");
                        if (command == PulseCommands.Auth)
                        {
                            if (p.Length < 15 || (BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(11)) & 0xFFFF0000) != 0) lock (problems) problems.Add("AUTH's flags passed on");
                            var w = new W().U32(PulseCommands.Reply).U32(BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(6))).U32(0x80000000 | 35);
                            var reply = w.B.ToArray();
                            c.Send(Header((uint)reply.Length, Ctrl).Concat(reply).ToArray());
                        }
                    }
                }
                catch (SocketException) { }
            }
        }

        static bool Read(Socket s, byte[] b)
        {
            for (int at = 0; at < b.Length;)
            {
                int n = s.Receive(b, at, b.Length - at, SocketFlags.None);
                if (n <= 0) return false;
                at += n;
            }
            return true;
        }
    }
}
