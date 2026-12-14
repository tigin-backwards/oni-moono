#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OniMoono.Host.Sandbox.Steam
{
    /// How a Steam call crosses from the game to the broker and back (docs/SANDBOX.md, "Steam"),
    /// on the broker's pipe, each message its length (4 bytes) and its bytes:
    ///
    ///   request:  export (u16), then per parameter by its kind (ParamDef): a value or the
    ///             interface (u64; the broker puts its own interface there); what the broker reads
    ///             (a string, a struct, an array): present (u8), length (u32), bytes; what it
    ///             only writes: present (u8). An array's length is its count parameter's times
    ///             its element: the broker counts it again from the values and refuses a mismatch.
    ///   answer:   status (u8: 0 done, 1 refused, 2 failed), a refusal's or failure's reason
    ///             (length, UTF-8), the return (a value: u64; a struct: length, bytes; a string:
    ///             present, length, bytes), then each parameter Steam writes: present, length,
    ///             bytes (never more than the game's count).
    ///
    /// The broker never takes a pointer from the game: every pointer it passes Valve's library is
    /// to its own copy, sized by the counts it checked.
    internal static unsafe class SteamWire
    {
        public const int MostString = 64 * 1024, MostIn = 4 << 20, MostOut = 16 << 20, MostMessage = 24 << 20;
        /// Extra room after every buffer the broker gives Valve's library (a struct larger than
        /// Steamworks.NET's would still land in it).
        public const int Slack = 256;
        public const ushort Control = 0xFFFF;
        public const byte Done = 0, Refused = 1, Failed = 2;

        /// A parameter's count (elements) from the values in `a`, or -1 when it is negative or
        /// past what the stand-in carries.
        public static long CountOf(ExportDef e, int k, ulong* a)
        {
            var p = e.Params[k];
            if (p.Kind is ParamKind.InFixed or ParamKind.InOutFixed or ParamKind.OutFixed) return 1;
            if (p.Fixed > 0) return p.Fixed;
            if (p.Count < 0) return -1;
            long n = e.Params[p.Count].Abi switch
            {
                1 => *(byte*)(a + p.Count),
                2 => *(ushort*)(a + p.Count),
                8 => (long)a[p.Count],
                _ => *(int*)(a + p.Count),
            };
            return n;
        }

        /// The bytes parameter `k` covers, or -1 when it is past the stand-in's limits.
        public static long BytesOf(ExportDef e, int k, ulong* a)
        {
            var p = e.Params[k];
            if (p.Kind == ParamKind.InString) return 0;
            long count = CountOf(e, k, a);
            if (count < 0) return -1;
            long bytes = count * SteamExports.ElementSize(p);
            long most = p.Reads && !p.Writes ? MostIn : MostOut;
            return bytes > most ? -1 : bytes;
        }

        /// The game's request for `export` with the values and pointers in `a`; null with
        /// `why` when it can't be carried (too large, a string too long).
        public static byte[]? Request(int export, ulong* a, out string? why)
        {
            why = null;
            var e = SteamExports.All[export];
            var w = new Writer();
            w.U16((ushort)export);
            for (int k = 0; k < e.Params.Length; k++)
            {
                var p = e.Params[k];
                switch (p.Kind)
                {
                    case ParamKind.Value:
                    case ParamKind.Self:
                        w.U64(a[k]);
                        break;
                    case ParamKind.InString:
                    {
                        var s = (byte*)a[k];
                        if (s == null) { w.U8(0); break; }
                        int n = 0;
                        while (n < MostString && s[n] != 0) n++;
                        if (n == MostString) { why = $"{p.Name}: a string of more than {MostString} bytes"; return null; }
                        w.U8(1);
                        w.Blob(new ReadOnlySpan<byte>(s, n));
                        break;
                    }
                    case ParamKind.Unsupported:
                        why = $"{p.Name}: a pointer the stand-in can't carry";
                        return null;
                    default:
                    {
                        var at = (byte*)a[k];
                        if (at == null) { w.U8(0); break; }
                        long bytes = BytesOf(e, k, a);
                        if (bytes < 0) { why = $"{p.Name}: more than the stand-in carries (or a negative count)"; return null; }
                        w.U8(1);
                        if (p.Reads) w.Blob(new ReadOnlySpan<byte>(at, (int)bytes));
                        break;
                    }
                }
            }
            return w.ToArray();
        }

        /// The broker's side of one call: the values, and its own copy of each pointer.
        public sealed class Call : IDisposable
        {
            public readonly int Export;
            public readonly ExportDef Def;
            public readonly ulong* A;
            readonly IntPtr[] buffers;
            readonly long[] sizes;

            Call(int export)
            {
                Export = export;
                Def = SteamExports.All[export];
                A = (ulong*)NativeMemory.AllocZeroed((nuint)Math.Max(1, Def.Params.Length), 8);
                buffers = new IntPtr[Def.Params.Length];
                sizes = new long[Def.Params.Length];
            }

            /// The request read, or null with why (the game sent something that isn't one).
            public static Call? Read(ReadOnlySpan<byte> message, out string? why)
            {
                why = null;
                var r = new Reader(message);
                int export = r.U16();
                if (export >= SteamExports.All.Length) { why = $"no export {export}"; return null; }
                var call = new Call(export);
                try
                {
                    var e = call.Def;
                    // Values first: the counts of the arrays come from them.
                    var pending = new (bool Present, int At, int Length)[e.Params.Length];
                    for (int k = 0; k < e.Params.Length; k++)
                    {
                        var p = e.Params[k];
                        switch (p.Kind)
                        {
                            case ParamKind.Value:
                            case ParamKind.Self:
                                call.A[k] = r.U64();
                                break;
                            case ParamKind.Unsupported:
                                throw new InvalidDataException($"{p.Name}: a pointer the stand-in can't carry");
                            default:
                                bool present = r.U8() != 0;
                                if (present && p.Reads)
                                {
                                    int length = r.U32Length(p.Kind == ParamKind.InString ? MostString : MostIn);
                                    pending[k] = (true, r.Position, length);
                                    r.Skip(length);
                                }
                                else pending[k] = (present, 0, 0);
                                break;
                        }
                    }
                    if (!r.AtEnd) throw new InvalidDataException("bytes after the request");
                    for (int k = 0; k < e.Params.Length; k++)
                    {
                        var p = e.Params[k];
                        if (p.Kind is ParamKind.Value or ParamKind.Self) continue;
                        if (!pending[k].Present)
                        {
                            // A null array with a count: Valve's library would read or write it.
                            if (p.Count >= 0 && p.Fixed <= 0 && CountOf(e, k, call.A) != 0) throw new InvalidDataException($"{p.Name}: no buffer for a count of {CountOf(e, k, call.A)}");
                            continue;
                        }
                        long bytes;
                        if (p.Kind == ParamKind.InString) bytes = pending[k].Length + 1;
                        else
                        {
                            bytes = BytesOf(e, k, call.A);
                            if (bytes < 0) throw new InvalidDataException($"{p.Name}: more than the broker carries (or a negative count)");
                            if (p.Reads && pending[k].Length != bytes) throw new InvalidDataException($"{p.Name}: {pending[k].Length} bytes for a count of {bytes}");
                        }
                        var buffer = (byte*)NativeMemory.AllocZeroed((nuint)(bytes + Slack));
                        call.buffers[k] = (IntPtr)buffer;
                        call.sizes[k] = bytes;
                        if (p.Reads) message.Slice(pending[k].At, pending[k].Length).CopyTo(new Span<byte>(buffer, pending[k].Length));
                        call.A[k] = (ulong)buffer;
                    }
                    return call;
                }
                catch (InvalidDataException x)
                {
                    why = x.Message;
                    call.Dispose();
                    return null;
                }
            }

            /// For the broker's own calls (its checks' questions): `values` in the slots.
            public static Call Own(int export, params ulong[] values)
            {
                var call = new Call(export);
                for (int k = 0; k < values.Length && k < call.Def.Params.Length; k++) call.A[k] = values[k];
                return call;
            }

            /// A buffer of `bytes` (with the slack) at parameter `k` (the broker's own calls).
            public byte* Buffer(int k, long bytes)
            {
                if (buffers[k] != IntPtr.Zero) NativeMemory.Free((void*)buffers[k]);
                var buffer = (byte*)NativeMemory.AllocZeroed((nuint)(bytes + Slack));
                buffers[k] = (IntPtr)buffer;
                sizes[k] = bytes;
                A[k] = (ulong)buffer;
                return buffer;
            }

            public ulong Value(int k) => A[k];
            public int Int(int k) => *(int*)(A + k);
            public uint UInt(int k) => *(uint*)(A + k);
            public bool Bool(int k) => *(byte*)(A + k) != 0;
            public byte* Pointer(int k) => (byte*)buffers[k];
            public long Size(int k) => sizes[k];

            /// The string at parameter `k` (null for a null pointer).
            public string? String(int k) => buffers[k] == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(buffers[k]);

            /// The answer once Valve's export returned `ret`.
            public byte[] Answer(in SteamReturn ret)
            {
                var w = new Writer();
                w.U8(Done);
                w.U32(0);
                fixed (SteamReturn* r = &ret) WriteReturn(w, Def, r);
                for (int k = 0; k < Def.Params.Length; k++)
                {
                    var p = Def.Params[k];
                    if (!p.Writes) continue;
                    if (buffers[k] == IntPtr.Zero) { w.U8(0); continue; }
                    w.U8(1);
                    long n = sizes[k];
                    if (p.Kind == ParamKind.OutString)
                    {
                        // The text and its terminator, not the whole buffer.
                        var s = (byte*)buffers[k];
                        long end = 0;
                        while (end < n && s[end] != 0) end++;
                        n = Math.Min(n, end + 1);
                    }
                    w.Blob(new ReadOnlySpan<byte>((void*)buffers[k], (int)n));
                }
                return w.ToArray();
            }

            public void Dispose()
            {
                foreach (var b in buffers)
                    if (b != IntPtr.Zero) NativeMemory.Free((void*)b);
                Array.Clear(buffers);
                NativeMemory.Free(A);
            }
        }

        static void WriteReturn(Writer w, ExportDef e, SteamReturn* r)
        {
            switch (e.Ret)
            {
                case RetKind.Value:
                    w.U64(r->Value);
                    break;
                case RetKind.Struct:
                    w.Blob(new ReadOnlySpan<byte>(r, SteamExports.SizeOf(e.RetType!.Replace("Steamworks.", "", StringComparison.Ordinal))));
                    break;
                case RetKind.String:
                {
                    var s = (byte*)r->Value;
                    if (s == null) { w.U8(0); break; }
                    int n = 0;
                    while (n < MostString && s[n] != 0) n++;
                    w.U8(1);
                    w.Blob(new ReadOnlySpan<byte>(s, n));
                    break;
                }
            }
        }

        /// A refusal or failure: its status and reason, and (a refusal) what the game's call
        /// returns when not its "no" (a call handle whose result the broker made).
        public static byte[] Refusal(byte status, string why, ulong value = 0)
        {
            var w = new Writer();
            w.U8(status);
            w.Blob(Encoding.UTF8.GetBytes(why));
            if (value != 0) w.U64(value);
            return w.ToArray();
        }

        /// The game's side of an answer: the return into `ret` (a string's bytes into `text`),
        /// each written parameter copied to the game's pointer (at most what it asked for);
        /// a refusal's or failure's reason, or null (then `ret` holds what the call returns: its
        /// "no", or the value the refusal carries).
        public static string? Answer(int export, ReadOnlySpan<byte> answer, ulong* a, SteamReturn* ret, out byte status, out byte[]? text, out bool hasText)
        {
            var e = SteamExports.All[export];
            var r = new Reader(answer);
            status = r.U8();
            text = null;
            hasText = false;
            int whyLength = r.U32Length(MostString);
            if (status != Done)
            {
                var why = Encoding.UTF8.GetString(r.Bytes(whyLength));
                ret->Value = status == Refused && !r.AtEnd ? r.U64() : SteamExports.RefusedValue(export);
                return why;
            }
            r.Skip(whyLength);
            switch (e.Ret)
            {
                case RetKind.Value:
                    ret->Value = r.U64();
                    break;
                case RetKind.Struct:
                {
                    int n = r.U32Length(sizeof(SteamReturn));
                    r.Bytes(n).CopyTo(new Span<byte>(ret, n));
                    break;
                }
                case RetKind.String:
                    if (r.U8() != 0)
                    {
                        hasText = true;
                        text = r.Bytes(r.U32Length(MostString)).ToArray();
                    }
                    break;
            }
            for (int k = 0; k < e.Params.Length; k++)
            {
                var p = e.Params[k];
                if (!p.Writes) continue;
                if (r.U8() == 0) continue;
                long most = BytesOf(e, k, a);
                int n = r.U32Length(MostOut);
                var bytes = r.Bytes(n);
                var at = (byte*)a[k];
                if (at != null && most > 0) bytes[..(int)Math.Min(n, most)].CopyTo(new Span<byte>(at, (int)Math.Min(n, most)));
            }
            return null;
        }

        public sealed class Writer
        {
            readonly MemoryStream stream = new();
            public void U8(byte v) => stream.WriteByte(v);
            public void U16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); stream.Write(b); }
            public void U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); stream.Write(b); }
            public void U64(ulong v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, v); stream.Write(b); }
            public void Blob(ReadOnlySpan<byte> bytes) { U32((uint)bytes.Length); stream.Write(bytes); }
            public byte[] ToArray() => stream.ToArray();
        }

        public ref struct Reader(ReadOnlySpan<byte> bytes)
        {
            readonly ReadOnlySpan<byte> data = bytes;
            int at;
            public readonly int Position => at;
            public readonly bool AtEnd => at == data.Length;
            ReadOnlySpan<byte> Take(int n)
            {
                if (n < 0 || at + n > data.Length) throw new InvalidDataException("a message cut short");
                var s = data.Slice(at, n);
                at += n;
                return s;
            }
            public byte U8() => Take(1)[0];
            public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
            public ulong U64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
            public int U32Length(int most)
            {
                uint n = U32();
                if (n > most) throw new InvalidDataException($"a part of {n} bytes (at most {most})");
                return (int)n;
            }
            public ReadOnlySpan<byte> Bytes(int n) => Take(n);
            public void Skip(int n) => Take(n);
        }

        /// A message on the pipe: its length (u32) and its bytes.
        public static void Send(Stream stream, ReadOnlySpan<byte> message)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, message.Length);
            stream.Write(length);
            stream.Write(message);
            stream.Flush();
        }

        /// The next message, or null when the other side closed.
        public static byte[]? Receive(Stream stream)
        {
            Span<byte> length = stackalloc byte[4];
            int got = 0;
            while (got < 4)
            {
                int n = stream.Read(length[got..]);
                if (n == 0) return got == 0 ? null : throw new EndOfStreamException();
                got += n;
            }
            int size = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (size < 0 || size > MostMessage) throw new InvalidDataException($"a message of {size} bytes");
            var bytes = new byte[size];
            stream.ReadExactly(bytes);
            return bytes;
        }
    }
}
