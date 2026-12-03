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
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(10_000);
            using var registration = cancel.Register(() => pipe.Dispose());
            BrokerProtocol.Write(pipe, request, body);
            return BrokerProtocol.Read(pipe, BrokerProtocol.MostResponseBody);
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
                            catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException or ObjectDisposedException) { }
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
