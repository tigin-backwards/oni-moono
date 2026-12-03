#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Sandbox
{
    /// The messages between the sandboxed game and its launcher, over the launcher's pipe: one
    /// request and its answer a connection, each a JSON header and a body (bytes), each written
    /// as its length (4 bytes, little-endian) and its bytes.
    ///
    /// Requests (`op`): `http` (a request the launcher sends for the game: method, url, headers,
    /// redirects, timeoutMs, caller; the body), `open` (a page for the browser: url, caller),
    /// `dup` (one of the game's handles into Steam, for Steam's client: handle, access, options),
    /// `restart` (the game asks to be started again once it exits: App.Restart), `exiting`
    /// (the game is ending, so the launcher ends it if it hangs: why) and `block` (a
    /// refusal the game saw, for the launcher's block log: the record).
    internal static class BrokerProtocol
    {
        public const int MostHeader = 1 << 20;
        /// A request's body (an upload) and an answer's (a download).
        public const int MostRequestBody = 64 << 20, MostResponseBody = 256 << 20;

        public static void Write(Stream stream, JsonObject header, ReadOnlySpan<byte> body)
        {
            var head = Encoding.UTF8.GetBytes(header.ToJsonString());
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, head.Length);
            stream.Write(length);
            stream.Write(head);
            BinaryPrimitives.WriteInt32LittleEndian(length, body.Length);
            stream.Write(length);
            stream.Write(body);
            stream.Flush();
        }

        /// A message; `mostBody` refuses a larger body (InvalidDataException) before reading it.
        public static (JsonObject Header, byte[] Body) Read(Stream stream, int mostBody)
        {
            var head = Frame(stream, MostHeader);
            var header = JsonNode.Parse(head) as JsonObject ?? throw new InvalidDataException("the header is not a JSON object");
            return (header, Frame(stream, mostBody));
        }

        static byte[] Frame(Stream stream, int most)
        {
            Span<byte> length = stackalloc byte[4];
            stream.ReadExactly(length);
            int n = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (n < 0 || n > most) throw new InvalidDataException($"a message part of {n} bytes (at most {most})");
            var bytes = new byte[n];
            stream.ReadExactly(bytes);
            return bytes;
        }
    }
}
