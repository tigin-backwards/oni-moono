#nullable enable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using System.Threading;

namespace OniMoono.Host.Sandbox
{
    /// The game's side of the launcher's pipe (BrokerProtocol): one connection a request.
    internal static class BrokerClient
    {
        public static string? PipeName;

        /// The answer to a request; a failure to reach the launcher is an IOException.
        public static (JsonObject Header, byte[] Body) Call(JsonObject request, ReadOnlySpan<byte> body, CancellationToken cancel = default)
        {
            if (PipeName == null) throw new IOException("not in the sandbox");
            using var pipe = Connect(PipeName);
            using var registration = cancel.Register(() => pipe.Dispose());
            BrokerProtocol.Write(pipe, request, body);
            return BrokerProtocol.Read(pipe, BrokerProtocol.MostResponseBody);
        }

        /// Windows: the launcher's named pipe. macOS: its Unix socket (a full path).
        static Stream Connect(string name)
        {
            if (!name.StartsWith('/'))
            {
                var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None);
                pipe.Connect(10_000);
                return pipe;
            }
            var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            try
            {
                socket.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(name));
            }
            catch (System.Net.Sockets.SocketException e)
            {
                socket.Dispose();
                throw new IOException($"the launcher's socket: {e.Message}", e);
            }
            return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
        }

        public static JsonObject Call(JsonObject request) => Call(request, ReadOnlySpan<byte>.Empty).Header;

        static readonly BlockingCollection<JsonObject> queue = new(boundedCapacity: 256);
        static Thread? sender;

        /// A message sent on a thread of its own (block records): the caller never waits, and
        /// past 256 waiting the rest are dropped.
        public static void Post(JsonObject request)
        {
            if (PipeName == null) return;
            lock (queue)
            {
                if (sender == null)
                {
                    sender = new Thread(() =>
                    {
                        foreach (var message in queue.GetConsumingEnumerable())
                        {
                            try { Call(message); }
                            catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException or ObjectDisposedException or System.Net.Sockets.SocketException) { }
                        }
                    })
                    { IsBackground = true, Name = "Sandbox messages" };
                    sender.Start();
                }
            }
            queue.TryAdd(request);
        }
    }
}
