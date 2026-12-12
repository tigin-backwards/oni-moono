#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using OniMoono.Host.Sandbox;
using Cecil = Mono.Cecil;

namespace OniMoono.TestHooks.TunnelHttp
{
    /// OniMcp in the sandbox (TestTunnel): its HttpListener can't listen there, so its assembly
    /// loads with its references to System.Net's HttpListener, HttpListenerContext,
    /// HttpListenerRequest, HttpListenerResponse and HttpListenerPrefixCollection pointed at the
    /// classes below, which take the tunnel's `onimcp` connections instead of a port: one HTTP/1.1
    /// request a connection, answered whole (Content-Length) when OniMcp closes its response.
    /// Only the members OniMcp uses (at scripts/onimcp.py's commit) are here; a member it starts
    /// to use fails to bind (MissingMethodException) and is added then. Its file and its code are
    /// unchanged: the copy is in memory, in a test's sandboxed game only.
    internal static class Retarget
    {
        static readonly string[] Types = ["HttpListener", "HttpListenerContext", "HttpListenerRequest", "HttpListenerResponse", "HttpListenerPrefixCollection"];
        static readonly HashSet<string> Assemblies = new(StringComparer.OrdinalIgnoreCase) { "OniMcp" };

        /// TestHookSeam.ModImage: OniMcp's image with its listener's types ours; null for any
        /// other file (or an OniMcp that names none of them: its bootstrap).
        public static byte[]? Image(string path)
        {
            if (!Assemblies.Contains(Path.GetFileNameWithoutExtension(path))) return null;
            // Writing it can need its references (attribute arguments of their enum types): its
            // folder's, the game's and the engine facades.
            using var resolver = new Cecil.DefaultAssemblyResolver();
            resolver.AddSearchDirectory(Path.GetDirectoryName(path)!);
            resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!);
            foreach (var dir in OniMoono.Host.AssemblyPolicy.ReferenceDirectories) resolver.AddSearchDirectory(dir);
            using var module = Cecil.ModuleDefinition.ReadModule(path, new Cecil.ReaderParameters { InMemory = true, AssemblyResolver = resolver });
            var self = new Cecil.AssemblyNameReference(typeof(Retarget).Assembly.GetName().Name, typeof(Retarget).Assembly.GetName().Version);
            int changed = 0;
            foreach (var type in module.GetTypeReferences())
            {
                if (type.Namespace != "System.Net" || Array.IndexOf(Types, type.Name) < 0 || type.Scope is not Cecil.AssemblyNameReference) continue;
                type.Namespace = typeof(Retarget).Namespace;
                type.Scope = self;
                changed++;
            }
            if (changed == 0) return null;
            module.AssemblyReferences.Add(self);
            using var image = new MemoryStream();
            module.Write(image);
            OniMoono.Engine.EngineLog.Engine($"test tunnel: {Path.GetFileName(path)} loads with its HttpListener on the tunnel ({changed} types)");
            return image.ToArray();
        }
    }

    public sealed class HttpListenerPrefixCollection
    {
        readonly List<string> prefixes = new();
        public void Add(string uriPrefix) => prefixes.Add(uriPrefix);
    }

    public sealed class HttpListener : IDisposable
    {
        volatile bool listening, closed;

        public HttpListenerPrefixCollection Prefixes { get; } = new();

        public void Start()
        {
            if (closed) throw new ObjectDisposedException(nameof(HttpListener));
            listening = true;
            Current = this;
        }

        /// The listener taking the tunnel's connections now (a restart makes a new one).
        static volatile HttpListener? Current;

        public void Stop() => listening = false;

        public void Close()
        {
            listening = false;
            closed = true;
        }

        void IDisposable.Dispose() => Close();

        /// The next request. A request that isn't HTTP is answered 400 and skipped. Once this
        /// listener is stopped (or another started), HttpListenerException, as the real one's.
        public HttpListenerContext GetContext()
        {
            while (true)
            {
                if (!listening || Current != this) throw new System.Net.HttpListenerException(995, "The listener is stopped");
                var stream = TestTunnel.Accept("onimcp");
                if (!listening || Current != this)
                {
                    stream.Dispose();
                    throw new System.Net.HttpListenerException(995, "The listener is stopped");
                }
                try
                {
                    return new HttpListenerContext(HttpListenerRequest.Read(stream), new HttpListenerResponse(stream));
                }
                catch (Exception e) when (e is InvalidDataException or IOException or FormatException or UriFormatException)
                {
                    try
                    {
                        var bad = Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        stream.Write(bad, 0, bad.Length);
                    }
                    catch (Exception) { }
                    stream.Dispose();
                }
            }
        }
    }

    public sealed class HttpListenerContext
    {
        internal HttpListenerContext(HttpListenerRequest request, HttpListenerResponse response) => (Request, Response) = (request, response);
        public HttpListenerRequest Request { get; }
        public HttpListenerResponse Response { get; }
    }

    public sealed class HttpListenerRequest
    {
        public string HttpMethod { get; private set; } = "GET";
        public Uri? Url { get; private set; }
        public NameValueCollection Headers { get; } = new();
        public NameValueCollection QueryString { get; private set; } = new();
        public long ContentLength64 { get; private set; }
        public Encoding ContentEncoding { get; private set; } = Encoding.UTF8;
        public Stream InputStream { get; private set; } = Stream.Null;
        /// The Content-Type header (OniMcp's Workshop build reads it).
        public string? ContentType => Headers["Content-Type"];
        /// The runner, on the machine itself (OniMcp's settings page asks).
        public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 0);

        const int MostHead = 64 << 10, MostBody = 64 << 20;

        internal static HttpListenerRequest Read(Stream stream)
        {
            var head = new MemoryStream();
            int matched = 0;
            while (matched < 4)
            {
                int b = stream.ReadByte();
                if (b < 0) throw new InvalidDataException("the request ended in its head");
                head.WriteByte((byte)b);
                if (head.Length > MostHead) throw new InvalidDataException("a request head over 64 KB");
                matched = b == (matched % 2 == 0 ? '\r' : '\n') ? matched + 1 : b == '\r' ? 1 : 0;
            }
            var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) throw new InvalidDataException("not an HTTP request line");
            var request = new HttpListenerRequest { HttpMethod = first[0] };
            foreach (var line in lines.Skip(1))
            {
                if (line.Length == 0) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) throw new InvalidDataException("a header without a name");
                request.Headers.Add(line[..colon].Trim(), line[(colon + 1)..].Trim());
            }
            var host = request.Headers["Host"] is { Length: > 0 } h ? h : "127.0.0.1";
            request.Url = new Uri("http://" + host + first[1]);
            request.QueryString = System.Web.HttpUtility.ParseQueryString(request.Url.Query);
            if (request.Headers["Transfer-Encoding"] is { } coding && !coding.Equals("identity", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("a request body in chunks");
            long length = long.TryParse(request.Headers["Content-Length"], out var n) ? n : 0;
            if (length < 0 || length > MostBody) throw new InvalidDataException("a request body over 64 MB");
            var body = new byte[length];
            stream.ReadExactly(body);
            request.ContentLength64 = length;
            request.InputStream = new MemoryStream(body, writable: false);
            if (request.Headers["Content-Type"] is { } type && type.IndexOf("charset=", StringComparison.OrdinalIgnoreCase) is int at and >= 0)
            {
                try { request.ContentEncoding = Encoding.GetEncoding(type[(at + 8)..].Split(';')[0].Trim().Trim('"')); }
                catch (ArgumentException) { }
            }
            return request;
        }
    }

    public sealed class HttpListenerResponse
    {
        readonly Stream connection;
        readonly Body body = new();

        /// OniMcp may close the stream before the response: kept open for Close.
        sealed class Body : MemoryStream
        {
            protected override void Dispose(bool disposing) { }
        }
        int closed;

        internal HttpListenerResponse(Stream connection) => this.connection = connection;

        public int StatusCode { get; set; } = 200;
        public WebHeaderCollection Headers { get; } = new();
        public string? ContentType { get; set; }
        public long ContentLength64 { get; set; } = -1;
        public bool KeepAlive { get; set; }
        public bool SendChunked { get; set; }
        /// Kept until Close, then sent whole: the runner reads each answer whole.
        public Stream OutputStream => body;

        public void Close()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            var head = new StringBuilder();
            head.Append("HTTP/1.1 ").Append(StatusCode).Append(' ').Append(Reason(StatusCode)).Append("\r\n");
            foreach (string name in Headers)
            {
                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || name.Equals("Connection", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) || name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var value in Headers.GetValues(name) ?? []) head.Append(name).Append(": ").Append(value).Append("\r\n");
            }
            var type = ContentType ?? Headers["Content-Type"];
            if (type != null) head.Append("Content-Type: ").Append(type).Append("\r\n");
            head.Append("Content-Length: ").Append(body.Length).Append("\r\nConnection: close\r\n\r\n");
            try
            {
                var bytes = Encoding.ASCII.GetBytes(head.ToString());
                connection.Write(bytes, 0, bytes.Length);
                if (body.Length > 0) connection.Write(body.GetBuffer(), 0, (int)body.Length);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            connection.Dispose();
        }

        static string Reason(int status) => status switch
        {
            200 => "OK",
            202 => "Accepted",
            204 => "No Content",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            406 => "Not Acceptable",
            409 => "Conflict",
            413 => "Payload Too Large",
            429 => "Too Many Requests",
            500 => "Internal Server Error",
            503 => "Service Unavailable",
            _ => "Status",
        };
    }
}
