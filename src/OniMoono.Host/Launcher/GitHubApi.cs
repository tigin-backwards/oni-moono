#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace OniMoono.Host.Launcher
{
    /// A release asset as api.github.com lists it: its github.com download link, size and SHA-256
    /// (the asset's "digest", "sha256:…"; null when GitHub gives none).
    internal sealed record ReleaseAsset(string Name, string Url, long Size, string? Sha256);

    internal sealed record GitHubRelease(string Tag, string Title, DateTime Published, bool Prerelease, List<ReleaseAsset> Assets)
    {
        public ReleaseAsset? AssetNamed(string name) => Assets.FirstOrDefault(a => a.Name == name);
    }

    internal enum GitHubProblem { Unreachable, RateLimited, NotFound, Damaged, Refused }

    internal sealed class GitHubException(GitHubProblem kind, string message, Exception? inner = null) : Exception(message, inner)
    {
        public GitHubProblem Kind { get; } = kind;
        /// For RateLimited: when GitHub takes requests again.
        public DateTime? Until { get; init; }
    }

    /// GitHub for mods (docs/LAUNCHER.md, "GitHub mods"): releases listed through api.github.com
    /// (60 requests an hour without a login: asked only on Check for updates and Add, each a
    /// conditional request with the last answer's ETag, whose 304 doesn't count, the answer kept
    /// in oni-moono/github/), and release files downloaded through github.com or the player's
    /// mirror, each checked against the SHA-256 the API gives before anything reads it. The
    /// launcher's HTTP client (the system's proxy); no login, no cookies.
    internal sealed class GitHubApi
    {
        public const string Api = "https://api.github.com";
        /// The most an API answer may be.
        public const long MaxAnswer = 16_000_000;
        /// How long an answer or a download may bring nothing (tests: shorter).
        public TimeSpan Stall { get; init; } = TimeSpan.FromSeconds(30);

        readonly HttpClient http;
        readonly string cache;
        readonly Func<string?> mirror;
        readonly Action<string> log;
        readonly string api;

        /// `cache`: the folder of kept answers. `mirror`: the "Download through" setting.
        /// `api`: tests' own server.
        public GitHubApi(HttpClient http, string cache, Func<string?> mirror, Action<string> log, string api = Api)
        {
            this.http = http;
            this.cache = cache;
            this.mirror = mirror;
            this.log = log;
            this.api = api.TrimEnd('/');
        }

        /// The repository's newest releases (drafts aside), newest first by publication.
        public async Task<List<GitHubRelease>> Releases(GitHubRepo repo, CancellationToken cancel)
        {
            var json = await Get($"{api}/repos/{Uri.EscapeDataString(repo.Owner)}/{Uri.EscapeDataString(repo.Name)}/releases?per_page=30", cancel);
            var list = json as JsonArray ?? throw new GitHubException(GitHubProblem.Damaged, "GitHub's release list isn't a list");
            return list.OfType<JsonObject>().Select(ParseRelease).Where(r => r != null).Select(r => r!).OrderByDescending(r => r.Published).ToList();
        }

        /// One release by its tag.
        public async Task<GitHubRelease> Release(GitHubRepo repo, string tag, CancellationToken cancel)
        {
            var json = await Get($"{api}/repos/{Uri.EscapeDataString(repo.Owner)}/{Uri.EscapeDataString(repo.Name)}/releases/tags/{Uri.EscapeDataString(tag)}", cancel);
            return (json is JsonObject o ? ParseRelease(o) : null) ?? throw new GitHubException(GitHubProblem.NotFound, $"no release {tag}");
        }

        internal static GitHubRelease? ParseRelease(JsonObject o)
        {
            if (o["draft"] is JsonValue d && d.TryGetValue<bool>(out var draft) && draft) return null;
            string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
            var tag = S(o["tag_name"]);
            if (tag.Length == 0) return null;
            DateTime.TryParse(S(o["published_at"]) is { Length: > 0 } p ? p : S(o["created_at"]), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var published);
            var assets = new List<ReleaseAsset>();
            if (o["assets"] is JsonArray a)
                foreach (var x in a.OfType<JsonObject>())
                {
                    var digest = S(x["digest"]);
                    string? sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && digest.Length == 71 && digest[7..].All(Uri.IsHexDigit) ? digest[7..].ToLowerInvariant() : null;
                    long size = x["size"] is JsonValue sv && sv.TryGetValue<long>(out var sz) ? sz : 0;
                    var url = S(x["browser_download_url"]);
                    if (S(x["name"]) is { Length: > 0 } name && url.Length > 0) assets.Add(new ReleaseAsset(name, url, size, sha));
                }
            bool pre = o["prerelease"] is JsonValue pv && pv.TryGetValue<bool>(out var pr) && pr;
            return new GitHubRelease(tag, S(o["name"]) is { Length: > 0 } t ? t : tag, published, pre, assets);
        }

        /// ONI_LAUNCHER_OFFLINE=1 (the launcher's checks): GitHub is never asked.
        static void Offline()
        {
            if (Environment.GetEnvironmentVariable("ONI_LAUNCHER_OFFLINE") == "1") throw new GitHubException(GitHubProblem.Unreachable, "offline (ONI_LAUNCHER_OFFLINE)");
        }

        /// An API answer: the kept one when GitHub answers 304 to its ETag. An answer that isn't
        /// JSON isn't GitHub's (a network's login page): Unreachable, and not kept.
        async Task<JsonNode?> Get(string url, CancellationToken cancel)
        {
            Offline();
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..24].ToLowerInvariant();
            var kept = Path.Combine(cache, key + ".json");
            string? etag = null;
            JsonNode? body = null;
            try
            {
                if (File.Exists(kept) && JsonText.Parse(await File.ReadAllTextAsync(kept, cancel)) is JsonObject k)
                    (etag, body) = (k["etag"]?.GetValue<string>(), k["body"]?.GetValue<string>() is { } b ? JsonText.Parse(b) : null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            if (etag != null && body != null) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            HttpResponseMessage answer;
            try { answer = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel); }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !cancel.IsCancellationRequested)
            {
                throw new GitHubException(GitHubProblem.Unreachable, "api.github.com: " + e.Message, e);
            }
            using (answer)
            {
                int status = (int)answer.StatusCode;
                string remaining = answer.Headers.TryGetValues("X-RateLimit-Remaining", out var r) ? r.FirstOrDefault() ?? "" : "";
                log($"launcher: GitHub {new Uri(url).PathAndQuery}: {status}{(remaining.Length > 0 ? $" ({remaining} requests left this hour)" : "")}");
                if (answer.StatusCode == HttpStatusCode.NotModified && body != null) return body;
                if (status is 403 or 429 && (remaining == "0" || status == 429))
                {
                    DateTime? until = answer.Headers.TryGetValues("X-RateLimit-Reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out var at)
                        ? DateTimeOffset.FromUnixTimeSeconds(at).UtcDateTime : null;
                    throw new GitHubException(GitHubProblem.RateLimited, "GitHub's limit of 60 requests an hour is used up") { Until = until };
                }
                if (answer.StatusCode == HttpStatusCode.NotFound) throw new GitHubException(GitHubProblem.NotFound, "GitHub has no such repository or release");
                if (status != 200) throw new GitHubException(GitHubProblem.Unreachable, $"api.github.com answered {status}");
                var text = Encoding.UTF8.GetString(await ReadAll(answer, MaxAnswer, cancel));
                JsonNode? json;
                try { json = JsonText.Parse(text); }
                catch (JsonException e) { throw new GitHubException(GitHubProblem.Unreachable, $"api.github.com's answer isn't JSON: {e.Message}", e); }
                var newTag = answer.Headers.ETag?.ToString();
                if (newTag != null)
                    try
                    {
                        Directory.CreateDirectory(cache);
                        await File.WriteAllTextAsync(kept + ".tmp", new JsonObject { ["url"] = url, ["etag"] = newTag, ["body"] = text }.ToJsonString(), cancel);
                        File.Move(kept + ".tmp", kept, overwrite: true);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return json;
            }
        }

        /// An answer's whole body, at most `max` bytes. HttpClient's timeout ends with the headers:
        /// a body that brings nothing for `Stall`, or breaks off, is Unreachable.
        async Task<byte[]> ReadAll(HttpResponseMessage answer, long max, CancellationToken cancel)
        {
            if (answer.Content.Headers.ContentLength > max) throw new GitHubException(GitHubProblem.Damaged, $"the answer is larger than {max / 1_000_000} MB");
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            using var body = await answer.Content.ReadAsStreamAsync(cancel);
            var buffer = new MemoryStream();
            var block = new byte[1 << 15];
            while (true)
            {
                stall.CancelAfter(Stall);
                int n;
                try { n = await body.ReadAsync(block, stall.Token); }
                catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException && !cancel.IsCancellationRequested)
                {
                    throw new GitHubException(GitHubProblem.Unreachable, $"the answer broke off: {e.Message}", e);
                }
                if (n == 0) break;
                if (buffer.Length + n > max) throw new GitHubException(GitHubProblem.Damaged, $"the answer is larger than {max / 1_000_000} MB");
                buffer.Write(block.AsSpan(0, n));
            }
            return buffer.ToArray();
        }

        /// `asset` downloaded to `path` (through the mirror when one is set) and checked: its
        /// SHA-256 must be the one api.github.com gave, its size at most `max`. Nothing is left at
        /// `path` when it fails. `progress`: bytes so far.
        public async Task Download(ReleaseAsset asset, string path, long max, Action<long>? progress, CancellationToken cancel)
        {
            Offline();
            if (asset.Sha256 == null) throw new GitHubException(GitHubProblem.Refused, $"GitHub gives no SHA-256 for {asset.Name}");
            if (asset.Size > max) throw new GitHubException(GitHubProblem.Refused, $"{asset.Name} is larger than {max / 1_000_000} MB");
            if (!Uri.TryCreate(asset.Url, UriKind.Absolute, out var direct) || direct.Scheme != "https")
                throw new GitHubException(GitHubProblem.Refused, $"{asset.Name} isn't on https");
            var url = GitHubLinks.Download(asset.Url, mirror());
            var temporary = path + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                stall.CancelAfter(Stall);
                HttpResponseMessage answer;
                try { answer = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token); }
                catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !cancel.IsCancellationRequested)
                {
                    throw new GitHubException(GitHubProblem.Unreachable, $"{new Uri(url).Host}: {e.Message}", e);
                }
                using (answer)
                {
                    if (answer.StatusCode != HttpStatusCode.OK) throw new GitHubException(GitHubProblem.Unreachable, $"{new Uri(url).Host} answered {(int)answer.StatusCode}");
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long got = 0;
                    await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                    await using (var body = await answer.Content.ReadAsStreamAsync(stall.Token))
                    {
                        var block = new byte[1 << 16];
                        while (true)
                        {
                            stall.CancelAfter(Stall);
                            int n;
                            try { n = await body.ReadAsync(block, stall.Token); }
                            catch (Exception e) when (e is IOException or TaskCanceledException or HttpRequestException && !cancel.IsCancellationRequested)
                            {
                                throw new GitHubException(GitHubProblem.Unreachable, $"the download broke off: {e.Message}", e);
                            }
                            if (n == 0) break;
                            got += n;
                            if (got > max || asset.Size > 0 && got > asset.Size) throw new GitHubException(GitHubProblem.Damaged, $"{asset.Name} is larger than GitHub says");
                            sha.AppendData(block, 0, n);
                            await output.WriteAsync(block.AsMemory(0, n), cancel);
                            progress?.Invoke(got);
                        }
                    }
                    var hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                    if (hash != asset.Sha256)
                    {
                        log($"launcher: {asset.Name} from {new Uri(url).Host}: SHA-256 {hash}, GitHub's {asset.Sha256}: rejected");
                        throw new GitHubException(GitHubProblem.Damaged, $"{asset.Name} doesn't match GitHub's SHA-256");
                    }
                }
                File.Move(temporary, path, overwrite: true);
            }
            catch
            {
                try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                throw;
            }
        }

        /// A small file from a link that isn't a GitHub release asset (a manifest hosted
        /// elsewhere): https only, at most `max` bytes, not checked against anything; its
        /// contents are only shown.
        public async Task<string> Unverified(string url, long max, CancellationToken cancel)
        {
            Offline();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https") throw new GitHubException(GitHubProblem.Refused, "not an https link");
            HttpResponseMessage answer;
            try { answer = await http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, cancel); }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !cancel.IsCancellationRequested)
            {
                throw new GitHubException(GitHubProblem.Unreachable, $"{u.Host}: {e.Message}", e);
            }
            using (answer)
            {
                if (answer.StatusCode != HttpStatusCode.OK) throw new GitHubException(GitHubProblem.Unreachable, $"{u.Host} answered {(int)answer.StatusCode}");
                return Encoding.UTF8.GetString(await ReadAll(answer, max, cancel));
            }
        }
    }
}
