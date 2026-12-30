#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace OniMoono.Host.Sandbox
{
    /// The launcher's side of the sandbox's network and browser (docs/SANDBOX.md, "The network
    /// broker"): the game's requests, sent by the launcher when the policy allows their URL, every
    /// redirect checked again; pages opened in the browser when the policy allows them; each
    /// refusal in the launcher's block log (BlockLog), with the caller the game names. TLS is the launcher's: the game sees
    /// the answer, never a connection. Plain .NET (the pipe is SandboxLauncher's), so the tests
    /// run it with a stand-in for the network.
    internal sealed class BrokerService
    {
        public const int DefaultTimeoutMs = 100_000, MostTimeoutMs = 600_000, MostRedirects = 32;

        static readonly HashSet<string> NotForwarded = new(StringComparer.OrdinalIgnoreCase)
        { "Host", "Connection", "Keep-Alive", "Proxy-Connection", "Transfer-Encoding", "Upgrade", "TE", "Content-Length", "Proxy-Authorization" };

        readonly HttpMessageInvoker http;
        readonly Func<IEnumerable<string>> fetchEntries, openEntries;
        readonly Action<string> log;
        readonly BlockLog blocks;

        /// Opens a page in the browser (outside the sandbox).
        public Action<string> OpenPage = url => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });

        /// The folders the game may open in Explorer (null: none).
        public FolderOpening? Folders;
        /// The GitHub install's updater (Install.UpdaterService), which serves the game's
        /// `update`, `use-version`, `update-cancel` and `update-status` requests here, outside
        /// the sandbox; null for any other install, which refuses them.
        public OniMoono.Host.Install.UpdaterService? Updater { get; set; }

        /// The ops the updater serves (docs/SANDBOX.md, "The launcher's pipe"): version names,
        /// never URLs, so the updater gives the game no network access.
        public static bool IsUpdaterOp(string? op) => op is "update" or "use-version" or "update-cancel" or "update-status";

        public JsonObject Update(JsonObject request) =>
            Updater?.Handle(request) ?? new JsonObject { ["ok"] = false, ["error"] = "no-updater", ["message"] = "not a GitHub install" };

        /// What opens them, for the log: Explorer, or the Linux desktop's file manager.
        public string FolderOpener = "Explorer";

        public BrokerService(HttpMessageHandler handler, Func<IEnumerable<string>> fetchEntries, Func<IEnumerable<string>> openEntries, BlockLog blocks, Action<string> log)
        {
            http = new HttpMessageInvoker(handler, disposeHandler: true);
            this.fetchEntries = fetchEntries;
            this.openEntries = openEntries;
            this.blocks = blocks;
            this.log = log;
        }

        /// The handler the launcher sends with: no redirects of its own (each is checked here), the
        /// usual decompression, no cookies (the game's handler keeps its own).
        public static HttpMessageHandler NetworkHandler() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };

        static JsonObject Error(string error, string message) => new() { ["ok"] = false, ["error"] = error, ["message"] = message };

        /// A refusal: the launcher's record of it (with the caller the game sent: `who`, `mod`,
        /// `stack`…), and the answer the game reports.
        JsonObject Block(string kind, Uri url, string why, JsonObject? caller) =>
            Block(kind, url.IsAbsoluteUri ? url.Host : url.ToString(), url.IsAbsoluteUri ? url.GetLeftPart(UriPartial.Path) : null, why, caller);

        JsonObject Block(string kind, string host, string? url, string why, JsonObject? caller)
        {
            // The caller is the game's to name (untrusted): sanitized as the block log keeps it.
            var record = caller != null ? BlockLog.Sanitize(caller) : new JsonObject();
            record["kind"] = kind;
            record["target"] = host;
            if (url != null) record["url"] = url;
            record["detail"] = why;
            if (blocks.Add(record)) log(BlockLog.Clean($"sandbox blocked: {kind} {url ?? host} by {record["who"]?.GetValue<string>() ?? "unknown"}: {why}", 2048));
            var answer = Error("blocked", $"Moono's sandbox refused {host}: {why}");
            answer["host"] = host;
            answer["why"] = why;
            return answer;
        }

        /// The request's headers, or null when one isn't a name and a value without a line break
        /// or NUL: the handler writes a value as it is, so a line break in one would add headers
        /// the policy keeps out (Host) or a second request after the first, to any path of the
        /// allowed host.
        static List<(string Name, string Value)>? Headers(JsonNode? node)
        {
            var headers = new List<(string, string)>();
            if (node == null) return headers;
            if (node is not JsonArray pairs) return null;
            foreach (var pair in pairs)
            {
                if (pair is not JsonArray { Count: 2 } p || p[0] is not JsonValue n || !n.TryGetValue<string>(out var name)
                    || p[1] is not JsonValue v || !v.TryGetValue<string>(out var value)) return null;
                if (name.Length == 0 || name.AsSpan().IndexOfAny("\r\n\0:") >= 0 || value.AsSpan().IndexOfAny("\r\n\0") >= 0) return null;
                if (!NotForwarded.Contains(name)) headers.Add((name, value));
            }
            return headers;
        }

        public async Task<(JsonObject Header, byte[] Body)> Http(JsonObject request, byte[] body, CancellationToken cancel = default)
        {
            HttpMethod method;
            try
            {
                method = request["method"] switch
                {
                    null => HttpMethod.Get,
                    JsonValue m when m.TryGetValue<string>(out var name) => new HttpMethod(name),
                    _ => throw new FormatException(),
                };
            }
            catch (Exception e) when (e is ArgumentException or FormatException)
            {
                return (Error("bad-request", "not an HTTP method"), []);
            }
            if (!Uri.TryCreate(request["url"] is JsonValue u && u.TryGetValue<string>(out var asked) ? asked : null, UriKind.Absolute, out var url))
                return (Error("bad-request", "no URL"), []);
            bool follow = request["redirects"]?.GetValue<bool>() ?? true;
            int most = Math.Clamp(request["maxRedirects"]?.GetValue<int>() ?? MostRedirects, 0, MostRedirects);
            int timeout = Math.Clamp(request["timeoutMs"]?.GetValue<int>() ?? DefaultTimeoutMs, 1000, MostTimeoutMs);
            var caller = request["caller"] as JsonObject;
            if (Headers(request["headers"]) is not { } headers) return (Error("bad-request", "a header that is not a name and a value on one line"), []);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timer.CancelAfter(timeout);
            Uri? from = null;
            for (int hop = 0; ; hop++)
            {
                var entry = Allowlist.MatchFetch(url, method.Method, fetchEntries());
                if (entry == null)
                    return (Block("network", url, from == null ? "not on the allowlist" : $"a redirect from {from.Host} to a host not on the allowlist", caller), []);
                using var message = new HttpRequestMessage(method, url);
                if (body.Length > 0 && method != HttpMethod.Get && method != HttpMethod.Head) message.Content = new ByteArrayContent(body);
                // Moono's update check goes without an account: requests with one would count in
                // what GitHub shows that account (its rate limit), a way to send something out.
                bool builtIn = Array.IndexOf(Allowlist.BuiltInFetch, entry) >= 0;
                foreach (var (name, value) in headers)
                {
                    if (builtIn && (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || name.Equals("Cookie", StringComparison.OrdinalIgnoreCase))) continue;
                    if (!message.Headers.TryAddWithoutValidation(name, value)) message.Content?.Headers.TryAddWithoutValidation(name, value);
                }
                HttpResponseMessage response;
                try
                {
                    response = await http.SendAsync(message, timer.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    return (Error("timeout", $"no answer from {url.Host} in {timeout / 1000} s"), []);
                }
                catch (HttpRequestException e)
                {
                    return (Error("network", e.Message), []);
                }
                using (response)
                {
                    int status = (int)response.StatusCode;
                    if (follow && status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                    {
                        if (hop >= most) return (Error("redirects", $"more than {most} redirects"), []);
                        var next = new Uri(url, location);
                        if (status == 303 || (status is 301 or 302 && method == HttpMethod.Post))
                        {
                            method = method == HttpMethod.Head ? HttpMethod.Head : HttpMethod.Get;
                            body = [];
                            headers.RemoveAll(h => h.Name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase));
                        }
                        if (!string.Equals(next.Host, url.Host, StringComparison.OrdinalIgnoreCase))
                            headers.RemoveAll(h => h.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || h.Name.Equals("Cookie", StringComparison.OrdinalIgnoreCase));
                        from = url;
                        url = next;
                        continue;
                    }
                    byte[] content;
                    try
                    {
                        content = await ReadAtMost(response.Content, BrokerProtocol.MostResponseBody, timer.Token).ConfigureAwait(false);
                    }
                    catch (InvalidDataException e)
                    {
                        return (Error("too-large", e.Message), []);
                    }
                    catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                    {
                        return (Error("timeout", $"{url.Host} took more than {timeout / 1000} s"), []);
                    }
                    var answer = new JsonObject
                    {
                        ["ok"] = true, ["status"] = status, ["reason"] = response.ReasonPhrase ?? "", ["url"] = url.ToString(),
                        ["version"] = response.Version.ToString(),
                        ["headers"] = Pairs(response.Headers),
                        ["contentHeaders"] = Pairs(response.Content.Headers.Where(h => !h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase)
                                                                                     && !h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))),
                    };
                    return (answer, content);
                }
            }
        }

        static JsonArray Pairs(IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers) =>
            new(headers.SelectMany(h => h.Value.Select(v => (JsonNode?)new JsonArray(h.Key, v))).ToArray());

        static async Task<byte[]> ReadAtMost(HttpContent content, int most, CancellationToken cancel)
        {
            if (content.Headers.ContentLength > most) throw new InvalidDataException($"an answer of {content.Headers.ContentLength} bytes (at most {most})");
            using var stream = await content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(chunk, cancel).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + n > most) throw new InvalidDataException($"an answer of more than {most} bytes");
                buffer.Write(chunk.AsSpan(0, n));
            }
            return buffer.ToArray();
        }

        /// A page for the browser: opened when the policy allows it.
        public JsonObject Open(JsonObject request)
        {
            if (!Uri.TryCreate(request["url"]?.GetValue<string>(), UriKind.Absolute, out var url)) return Error("bad-request", "no URL");
            var caller = request["caller"] as JsonObject;
            if (Allowlist.Match(url, openEntries()) == null) return Block("browser", url, "not on the list of pages the game may open", caller);
            try
            {
                OpenPage(url.AbsoluteUri);
                log($"sandbox: opened {url.GetLeftPart(UriPartial.Path)} in the browser for the game");
                return new JsonObject { ["ok"] = true };
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return Error("open", e.Message);
            }
        }

        /// A folder for Explorer (`path`, or with `select` the item to show in its folder):
        /// opened when FolderOpening allows it, refused and recorded otherwise.
        /// The game's folder, whose refused paths the launcher tells the player about (Denied);
        /// null: none told.
        public string? GameFolder;

        /// The links out of the game's folder SandboxLinks found at the start, each with why it
        /// was refused (null: followed).
        public IReadOnlyDictionary<string, string?>? Links { get; set; }

        /// Shows the player a message (the launcher's desktop dialog): the tool that showed it, or
        /// null when none did (a test run, no display).
        public Func<string, string?> Tell = _ => null;
        int deniedTold;

        /// A refused access in the game's folder (WriteDenied in the sandbox, Linux and macOS):
        /// the first one of the launcher's run told to the player (SandboxDenied).
        public JsonObject Denied(JsonObject request)
        {
            var asked = request["path"] is JsonValue v && v.TryGetValue<string>(out var p) ? p : "";
            if (GameFolder == null || SandboxDenied.Message(GameFolder, asked, Links) is not { } message)
                return new JsonObject { ["ok"] = false, ["error"] = "bad-request", ["message"] = "not a path in the game's folder" };
            if (Interlocked.Exchange(ref deniedTold, 1) != 0) return new JsonObject { ["ok"] = true };
            var path = BlockLog.Clean(asked, 1024);
            new Thread(() =>
            {
                string? tool = null;
                try { tool = Tell(message.Text); }
                catch (Exception e) when (e is not OutOfMemoryException) { }
                log($"sandbox: the game was refused {path} ({message.Name}): {(tool != null ? "told the player in " + tool : "no dialog shown")}");
            })
            { IsBackground = true, Name = "Sandbox denied message" }.Start();
            return new JsonObject { ["ok"] = true };
        }

        public JsonObject Folder(JsonObject request)
        {
            var asked = request["path"]?.GetValue<string>() ?? "";
            bool select = request["select"]?.GetValue<bool>() ?? false;
            var caller = request["caller"] as JsonObject;
            if (Folders == null) return Block("folder", asked, null, "the sandbox opens no folders here", caller);
            var (ok, why) = Folders.Check(asked, select);
            if (ok == null) return Block("folder", asked, null, why!, caller);
            TestHookSeam.FolderChecked?.Invoke(ok.Folder);
            try
            {
                Folders.Open(ok.Folder, ok.Item, ok.Root);
                log($"sandbox: opened {ok.Folder} in {FolderOpener} for the game{(ok.Item != null ? ", " + Path.GetFileName(ok.Item) + " selected" : "")}");
                return new JsonObject { ["ok"] = true };
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return Block("folder", asked, null, e.Message, caller);
            }
        }
    }
}
