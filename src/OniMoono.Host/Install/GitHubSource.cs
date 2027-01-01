#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OniMoono.Host.Install
{
    /// Why an update or a switch failed, as the game's dialog advises on it (the loader's reasons,
    /// ItemInstall.FailureKind, and GitHub's).
    internal enum UpdateFailure
    {
        /// GitHub couldn't be reached, or its answer ended early or stalled.
        Unreachable,
        /// GitHub answered 429, or 403 from github.com: the back-off holds the next try for an hour.
        Busy,
        /// A file, the manifest or moono-release.json didn't match, or the zip was malformed twice.
        Damaged,
        /// Windows said an antivirus blocked a file.
        Antivirus,
        /// The install folder can't be written to.
        Permission,
        /// The disk is full.
        DiskFull,
        /// The request was refused: not newer, for another game build, a bad version name.
        Refused,
        /// The version predates the launcher's game data folder, which isn't the default
        /// (DataFolderGate): it would use the default folder.
        DataFolder,
        /// Canceled by the player.
        Canceled,
        /// Anything else.
        Other,
    }

    internal sealed class UpdateException(UpdateFailure kind, string message, Exception? inner = null) : Exception(message, inner)
    {
        public UpdateFailure Kind { get; } = kind;
    }

    /// Where the updater goes: GitHub's web host and repository, and the hosts its release assets
    /// redirect to. A constant in a release; a test build's hooks (TestHookSeam.GitHub) can give
    /// a local server instead.
    internal sealed record GitHubEndpoints(string Web, string Repository, IReadOnlyList<string> AssetHosts, bool PlainHttp = false)
    {
        public static readonly GitHubEndpoints Real = new("https://github.com", "tigin-backwards/oni-moono",
            ["release-assets.githubusercontent.com", "objects.githubusercontent.com"]);

        /// The endpoints for this process: the test hooks', else Real.
        public static GitHubEndpoints ForThisProcess() => TestHookSeam.GitHub?.Invoke() ?? Real;
    }

    /// A release's moono-release.json (scripts/release-json.py), for this platform.
    internal sealed record ReleaseFile(string Version, string Tag, long MinimumSupportedBuild, string Archive, long ArchiveSize, string ArchiveSha256,
        string Manifest, string ManifestSha256);

    /// Updates a GitHub install (docs/INSTALL-MODES.md, "GitHub install") from GitHub releases:
    /// resolves the latest release itself, reads its moono-release.json and manifest, and
    /// installs the version into a new player folder through the same steps as an install from
    /// the Workshop item (PlayerFiles: hashed as written into `.incoming-…`, then renamed into
    /// place). Files an installed version already has (by their hash) are copied locally, never
    /// hardlinked: the Windows sandbox's grants are per folder, and a hardlink shares one access
    /// list. The rest come from the release's zip: its central directory and then each changed
    /// entry, by Range requests (one explicit range each, up to 4 at once, near ranges merged),
    /// or the whole zip when GitHub's asset host doesn't answer a range as asked. Trust: HTTPS
    /// to GitHub, and the hashes chain from moono-release.json to the manifest to each file; no
    /// signature (docs/INSTALL-MODES.md).
    internal sealed class GitHubSource : IDisposable
    {
        public const string ReleaseFileName = "moono-release.json", StateFile = "github.json";
        public const long MaxReleaseFile = 64 << 10, MaxManifest = VersionedInstall.MaxManifest;
        /// Ranges closer than this are fetched as one.
        public const long MergeGap = 256 << 10;
        public const int ParallelRanges = 4;
        public static readonly TimeSpan BusyFor = TimeSpan.FromHours(1);
        /// How long GitHub may send nothing before a job gives up (a test's shorter).
        public TimeSpan Stall { get; init; } = TimeSpan.FromSeconds(30);
        static readonly Regex VersionForm = new(@"^\d{4}\.\d{2}\.\d{2}\.\d{2}$", RegexOptions.CultureInvariant);

        readonly VersionedInstall install;
        readonly string platform;
        readonly GitHubEndpoints endpoints;
        readonly HttpClient http;
        readonly Action<string> log;
        /// Bytes fetched, and to fetch.
        long fetched, toFetch;
        /// What the job does now, for the game's progress dialog (StepProgress), and the bytes
        /// that step has done and has in all, outside the download (0 in all: not known).
        volatile string step = "checking";
        long stepDone, stepTotal;

        /// `handler`: tests' own (null: the system proxy, as HttpClient has by default; no
        /// cookies, no redirects followed).
        public GitHubSource(VersionedInstall install, string platform, Action<string> log, GitHubEndpoints? endpoints = null, HttpMessageHandler? handler = null)
        {
            this.install = install;
            this.platform = platform;
            this.log = log;
            this.endpoints = endpoints ?? GitHubEndpoints.ForThisProcess();
            http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None }) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OniMoono-updater");
        }

        public void Dispose() => http.Dispose();

        /// The download's progress: bytes fetched and to fetch.
        public (long Done, long Total) Progress => (Interlocked.Read(ref fetched), Interlocked.Read(ref toFetch));

        /// The step running and its bytes done and in all (0: not known yet): `checking` (Latest,
        /// moono-release.json, the manifest), `copying` (files an installed version has),
        /// `downloading` (the zip's bytes as they arrive, Progress), `unpacking` (the whole zip's
        /// files, after its download) and `installing` (the folder renamed into place). Read by
        /// another thread: each count is atomic; the step and its counts may be one poll apart.
        public (string Step, long Done, long Total) StepProgress
        {
            get
            {
                var now = step;
                return now == "downloading" ? (now, Interlocked.Read(ref fetched), Interlocked.Read(ref toFetch))
                    : (now, Interlocked.Read(ref stepDone), Interlocked.Read(ref stepTotal));
            }
        }

        /// A new step, with its size in bytes (0: not known).
        internal void Begin(string name, long total)
        {
            Interlocked.Exchange(ref stepDone, 0);
            Interlocked.Exchange(ref stepTotal, total);
            step = name;
        }

        void Counted(int n) => Interlocked.Add(ref stepDone, n);

        /// A version name as releases have it: YYYY.MM.DD.NN.
        public static bool IsReleaseVersion(string? version) => version != null && VersionForm.IsMatch(version);

        string Base => endpoints.Web.TrimEnd('/') + "/" + endpoints.Repository;

        // ---- github.com: Latest, and the assets' redirects ----

        /// The version GitHub marks Latest: its releases/latest page's redirect, not followed.
        public string ResolveLatest(CancellationToken cancel)
        {
            CheckBusy();
            using var answer = Send(new HttpRequestMessage(HttpMethod.Get, Base + "/releases/latest"), cancel, web: true);
            if (answer.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.MovedPermanently or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect)
                || answer.Headers.Location is not { } location)
                throw new UpdateException(UpdateFailure.Unreachable, $"releases/latest answered {(int)answer.StatusCode}, not a redirect");
            var to = location.IsAbsoluteUri ? location : new Uri(new Uri(endpoints.Web), location);
            var web = new Uri(endpoints.Web);
            var match = Regex.Match(to.AbsolutePath, "^/" + Regex.Escape(endpoints.Repository) + @"/releases/tag/v(\d{4}\.\d{2}\.\d{2}\.\d{2})$", RegexOptions.CultureInvariant);
            if (to.Scheme != web.Scheme || !string.Equals(to.Host, web.Host, StringComparison.OrdinalIgnoreCase) || to.Port != web.Port || !match.Success || to.Query.Length > 0)
                throw new UpdateException(UpdateFailure.Refused, $"releases/latest redirected to {to}, not a release tag of {endpoints.Repository}");
            return match.Groups[1].Value;
        }

        /// The asset's address on the asset host: github.com's redirect for it, checked.
        Uri AssetUrl(string version, string name, CancellationToken cancel)
        {
            CheckBusy();
            using var answer = Send(new HttpRequestMessage(HttpMethod.Get, $"{Base}/releases/download/v{version}/{Uri.EscapeDataString(name)}"), cancel, web: true);
            if (answer.StatusCode == HttpStatusCode.NotFound)
                throw new UpdateException(UpdateFailure.Refused, $"release v{version} has no {name}");
            if ((int)answer.StatusCode / 100 != 3 || answer.Headers.Location is not { IsAbsoluteUri: true } to)
                throw new UpdateException(UpdateFailure.Unreachable, $"{name} of v{version} answered {(int)answer.StatusCode}, not a redirect");
            if (!(to.Scheme == Uri.UriSchemeHttps || (endpoints.PlainHttp && to.Scheme == Uri.UriSchemeHttp))
                || !endpoints.AssetHosts.Any(h => string.Equals(h, to.Host, StringComparison.OrdinalIgnoreCase)))
                throw new UpdateException(UpdateFailure.Refused, $"{name} of v{version} redirected to {to.Scheme}://{to.Host}, not GitHub's asset host");
            return to;
        }

        HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancel, bool web)
        {
            HttpResponseMessage answer;
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            stall.CancelAfter(Stall);
            try { answer = http.Send(request, HttpCompletionOption.ResponseHeadersRead, stall.Token); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
            {
                throw new UpdateException(UpdateFailure.Unreachable, $"{request.RequestUri?.Host}: {e.Message}", e);
            }
            if (answer.StatusCode == (HttpStatusCode)429 || (web && answer.StatusCode == HttpStatusCode.Forbidden))
            {
                answer.Dispose();
                WriteBusy(DateTime.UtcNow + BusyFor);
                throw new UpdateException(UpdateFailure.Busy, $"{request.RequestUri?.Host} answered {(int)answer.StatusCode}");
            }
            return answer;
        }

        /// A small asset whole, at most `max` bytes.
        byte[] Small(string version, string name, long max, CancellationToken cancel)
        {
            var url = AssetUrl(version, name, cancel);
            using var answer = Send(new HttpRequestMessage(HttpMethod.Get, url), cancel, web: false);
            if (answer.StatusCode != HttpStatusCode.OK) throw new UpdateException(UpdateFailure.Unreachable, $"{name} answered {(int)answer.StatusCode}");
            if (answer.Content.Headers.ContentLength > max) throw new UpdateException(UpdateFailure.Damaged, $"{name} is larger than {max} bytes");
            using var body = Body(answer, cancel);
            var buffer = new MemoryStream();
            var block = new byte[1 << 15];
            int n;
            while ((n = body.Read(block, 0, block.Length)) > 0)
            {
                if (buffer.Length + n > max) throw new UpdateException(UpdateFailure.Damaged, $"{name} is larger than {max} bytes");
                buffer.Write(block, 0, n);
            }
            return buffer.ToArray();
        }

        AnswerBody Body(HttpResponseMessage answer, CancellationToken cancel) => new AnswerBody(answer.Content.ReadAsStream(cancel), Stall, cancel);

        /// An answer's bytes, every read of which ends: on Cancel, once nothing has come for
        /// Stall (`patience`), and when the connection breaks (Unreachable both). A plain Read of an answer
        /// waits for as long as the server is silent, whatever becomes of the token.
        sealed class AnswerBody(Stream inner, TimeSpan patience, CancellationToken cancel) : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                stall.CancelAfter(patience);
                try { return inner.ReadAsync(buffer.AsMemory(offset, count), stall.Token).AsTask().GetAwaiter().GetResult(); }
                catch (Exception e) when (cancel.IsCancellationRequested && e is OperationCanceledException or IOException or ObjectDisposedException)
                {
                    throw new OperationCanceledException(cancel);
                }
                catch (Exception) when (stall.IsCancellationRequested)
                {
                    throw new UpdateException(UpdateFailure.Unreachable, $"no data from GitHub for {patience.TotalSeconds:0} s");
                }
                catch (IOException e) { throw new UpdateException(UpdateFailure.Unreachable, $"the answer broke off: {e.Message}", e); }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) inner.Dispose();
                base.Dispose(disposing);
            }
        }

        // ---- moono-release.json ----

        /// Version `version`'s moono-release.json, from its tag (or the cache: releases are
        /// immutable), checked: its version is the tag's, and it has this platform.
        public ReleaseFile Release(string version, CancellationToken cancel)
        {
            if (!IsReleaseVersion(version)) throw new UpdateException(UpdateFailure.Refused, $"{version} is not a release's version");
            var cached = CachedRelease(version);
            var bytes = cached ?? Small(version, ReleaseFileName, MaxReleaseFile, cancel);
            var release = ParseRelease(bytes, version, platform);
            if (cached == null) CacheRelease(version, bytes);
            return release;
        }

        /// moono-release.json's entry for `platform`; UpdateException(Damaged) when it is malformed
        /// or names another version, Refused when it has no player for the platform.
        public static ReleaseFile ParseRelease(byte[] json, string version, string platform)
        {
            JsonObject root;
            try { root = JsonText.Parse(json) as JsonObject ?? throw new FormatException("not an object"); }
            catch (Exception e) when (e is JsonException or FormatException) { throw new UpdateException(UpdateFailure.Damaged, $"{ReleaseFileName} of {version} is malformed: {e.Message}"); }
            try
            {
                if ((string?)root["version"] != version || (string?)root["tag"] != "v" + version)
                    throw new UpdateException(UpdateFailure.Damaged, $"{ReleaseFileName} of v{version} names another version");
                long minimum = (long)root["minimumSupportedBuild"]!;
                if (root["platforms"]?[platform] is not JsonObject p) throw new UpdateException(UpdateFailure.Refused, $"version {version} has no {platform} player");
                string archive = (string)p["archive"]!, manifest = (string)p["manifest"]!;
                string archiveSha = ((string)p["archiveSha256"]!).ToLowerInvariant(), manifestSha = ((string)p["manifestSha256"]!).ToLowerInvariant();
                long size = (long)p["archiveSize"]!;
                if (archive != $"oni-moono-{version}-{platform}.zip" || manifest != $"oni-moono-{version}-{platform}.SHA256SUMS" || !IsSha(archiveSha) || !IsSha(manifestSha) || size <= 0)
                    throw new UpdateException(UpdateFailure.Damaged, $"{ReleaseFileName} of v{version} names unexpected assets");
                return new ReleaseFile(version, "v" + version, minimum, archive, size, archiveSha, manifest, manifestSha);
            }
            catch (Exception e) when (e is InvalidOperationException or NullReferenceException or FormatException or InvalidCastException)
            {
                throw new UpdateException(UpdateFailure.Damaged, $"{ReleaseFileName} of v{version} is malformed: {e.Message}");
            }
        }

        static bool IsSha(string s) => s.Length == 64 && s.All(Uri.IsHexDigit);

        // ---- state/github.json: the cache and the back-off ----

        string StatePath => Path.Combine(install.StateDir, StateFile);

        JsonObject ReadState() => ReadState(install);

        static JsonObject ReadState(VersionedInstall install)
        {
            var path = Path.Combine(install.StateDir, StateFile);
            try { return File.Exists(path) && JsonText.Parse(VersionedInstall.ReadCapped(path, 4 << 20)) is JsonObject o ? o : new JsonObject(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new JsonObject(); }
        }

        void WriteState(JsonObject state)
        {
            try
            {
                Directory.CreateDirectory(install.StateDir);
                File.WriteAllText(StatePath + ".tmp", state.ToJsonString(), new UTF8Encoding(false));
                File.Move(StatePath + ".tmp", StatePath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"github: {StatePath} not written: {e.Message}"); }
        }

        byte[]? CachedRelease(string version) => ReadState()["releases"]?[version] is JsonValue v && v.TryGetValue<string>(out var text) ? Encoding.UTF8.GetBytes(text) : null;

        void CacheRelease(string version, byte[] json)
        {
            var state = ReadState();
            var releases = state["releases"] as JsonObject ?? new JsonObject();
            releases[version] = Encoding.UTF8.GetString(json);
            // The newest 40 kept.
            foreach (var old in releases.Select(r => r.Key).OrderByDescending(k => k, StringComparer.Ordinal).Skip(40).ToList()) releases.Remove(old);
            state["releases"] = releases.DeepClone();
            WriteState(state);
        }

        /// The releases' moono-release.json this install read before.
        public static IReadOnlyList<ReleaseFile> CachedReleases(VersionedInstall install, string platform)
        {
            var found = new List<ReleaseFile>();
            if (ReadState(install)["releases"] is not JsonObject releases) return found;
            foreach (var (version, value) in releases)
            {
                try { if (value is JsonValue v && v.TryGetValue<string>(out var text)) found.Add(ParseRelease(Encoding.UTF8.GetBytes(text), version, platform)); }
                catch (UpdateException) { }
            }
            return found;
        }

        void CheckBusy()
        {
            if (ReadState()["busyUntil"] is JsonValue v && v.TryGetValue<DateTime>(out var until) && until.ToUniversalTime() > DateTime.UtcNow)
                throw new UpdateException(UpdateFailure.Busy, $"GitHub was busy; trying again after {until.ToUniversalTime():HH:mm} UTC");
        }

        void WriteBusy(DateTime until)
        {
            var state = ReadState();
            state["busyUntil"] = until;
            WriteState(state);
        }

        // ---- the install ----

        /// One file of the version: its manifest path and hash, and where it comes from: an
        /// installed version's copy, or the zip's entry.
        sealed record Needed(string Path, string Hash, string? LocalCopy)
        {
            public ZipRanges.Entry? Entry { get; set; }
        }

        /// Installs `release` into player/VERSION (a no-op when it is there): every file of its
        /// manifest checked. UpdateException on any failure, with nothing installed.
        public void Install(ReleaseFile release, CancellationToken cancel)
        {
            var target = Path.Combine(install.PlayerDir, release.Version);
            if (Directory.Exists(target)) return;
            var manifest = Manifest(release, cancel);
            var lines = PlayerFiles.ParseManifest(manifest) ?? throw new UpdateException(UpdateFailure.Damaged, $"{release.Manifest} is malformed");
            var player = lines.Where(l => l.Path.StartsWith("player/", StringComparison.Ordinal)).ToList();
            if (player.Count == 0 || player.Any(l => !PlayerFiles.IsPlainRelative(l.Path)) || !player.Any(l => l.Path == "player/" + (platform.StartsWith("windows", StringComparison.Ordinal) ? "OniMoono.exe" : "OniMoono")))
                throw new UpdateException(UpdateFailure.Damaged, $"{release.Manifest} lists no player, or a path outside it");

            // Each hash an installed version has, from its saved manifest (and the file there).
            var local = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var v in install.InstalledVersions())
            {
                try
                {
                    var saved = Path.Combine(v.Dir, PlayerFiles.SavedManifestFile);
                    if (!File.Exists(saved) || PlayerFiles.ParseManifest(VersionedInstall.ReadCapped(saved, MaxManifest)) is not { } had) continue;
                    foreach (var (hash, path) in had)
                        if (path.StartsWith("player/", StringComparison.Ordinal) && PlayerFiles.IsPlainRelative(path) && !local.ContainsKey(hash))
                        {
                            var file = Path.Combine(v.Dir, path["player/".Length..].Replace('/', Path.DirectorySeparatorChar));
                            if (File.Exists(file)) local[hash] = file;
                        }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            var needed = player.Select(l => new Needed(l.Path, l.Hash, local.GetValueOrDefault(l.Hash))).ToList();
            var fetch = needed.Where(n => n.LocalCopy == null).ToList();
            log($"github: version {release.Version}: {needed.Count - fetch.Count} of {needed.Count} files copied from installed versions, {fetch.Count} fetched");

            var incoming = Path.Combine(install.PlayerDir, $"{VersionedInstall.IncomingPrefix}{release.Version}-{Environment.ProcessId}");
            try
            {
                Directory.CreateDirectory(install.PlayerDir);
                if (Directory.Exists(incoming)) Directory.Delete(incoming, recursive: true);
                Directory.CreateDirectory(incoming);
                var copies = needed.Where(n => n.LocalCopy != null).ToList();
                if (copies.Count > 0) Begin("copying", copies.Sum(n => SizeOf(n.LocalCopy!)));
                foreach (var n in copies)
                {
                    cancel.ThrowIfCancellationRequested();
                    using var from = File.OpenRead(n.LocalCopy!);
                    Write(incoming, n, from, cancel, Counted);
                }
                if (fetch.Count > 0) Fetch(release, fetch, incoming, cancel);
                Begin("installing", 0);
                // What choosing among installed versions reads, beside the player.
                PlayerFiles.WriteFlushed(Path.Combine(incoming, PlayerFiles.ModInfoFile), ModInfoFor(release));
                PlayerFiles.WriteFlushed(Path.Combine(incoming, PlayerFiles.MarkerFile), MarkerFor(release, platform));
                PlayerFiles.WriteFlushed(Path.Combine(incoming, PlayerFiles.SavedManifestFile), manifest);
                Directory.Move(incoming, target);
                incoming = "";
                log($"github: version {release.Version} installed in {target}");
            }
            catch (OperationCanceledException) { throw new UpdateException(UpdateFailure.Canceled, "canceled"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                var kind = PlayerFiles.IsVirusError(e) ? UpdateFailure.Antivirus : e is UnauthorizedAccessException ? UpdateFailure.Permission
                    : IsDiskFull(e.HResult) ? UpdateFailure.DiskFull : UpdateFailure.Other;
                throw new UpdateException(kind, e.Message, e);
            }
            finally
            {
                if (incoming.Length > 0)
                {
                    try { Directory.Delete(incoming, recursive: true); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
        }

        static long SizeOf(string path)
        {
            try { return new FileInfo(path).Length; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
        }

        /// The release's manifest, checked against moono-release.json.
        public byte[] Manifest(ReleaseFile release, CancellationToken cancel)
        {
            var manifest = Small(release.Version, release.Manifest, MaxManifest, cancel);
            if (Convert.ToHexStringLower(SHA256.HashData(manifest)) != release.ManifestSha256)
                throw new UpdateException(UpdateFailure.Damaged, $"{release.Manifest} doesn't match {ReleaseFileName}");
            return manifest;
        }

        /// A full disk's HResult: Windows' ERROR_DISK_FULL or ERROR_HANDLE_DISK_FULL, or ENOSPC.
        public static bool IsDiskFull(int hresult) =>
            hresult == unchecked((int)0x80070070) || hresult == unchecked((int)0x80070027) || hresult == 28;

        /// mod_info.yaml for an installed version, as the Workshop item's (scripts/workshop-item.py).
        public static byte[] ModInfoFor(ReleaseFile release) => Encoding.UTF8.GetBytes(
            $"# Moono {release.Version}, installed from GitHub.\nminimumSupportedBuild: {release.MinimumSupportedBuild}\nAPIVersion: 2\nrequiredDlcIds: []\nforbiddenDlcIds: []\nversion: \"{release.Version}\"\n");

        /// moono.json for an installed version, as the Workshop item's.
        public static byte[] MarkerFor(ReleaseFile release, string platform) => Encoding.UTF8.GetBytes(new JsonObject
        {
            ["workshopItem"] = OniMoono.GameTweaks.MoonoItemMarker.Item,
            ["version"] = release.Version,
            ["tag"] = release.Tag,
            ["source"] = "github",
            ["platforms"] = new JsonObject { [platform] = new JsonObject { ["folder"] = platform, ["manifest"] = release.Manifest } },
        }.ToJsonString() + "\n");

        /// Writes one file of the version into `incoming` from `data`, hashing it; Damaged when it
        /// doesn't match the manifest.
        void Write(string incoming, Needed n, Stream data, CancellationToken cancel, Action<int>? counted = null)
        {
            var to = Path.Combine(incoming, n.Path["player/".Length..].Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            string got;
            using (var output = File.Create(to))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var block = new byte[1 << 16];
                int k;
                while ((k = data.Read(block, 0, block.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    sha.AppendData(block, 0, k);
                    output.Write(block, 0, k);
                    counted?.Invoke(k);
                }
                got = Convert.ToHexStringLower(sha.GetHashAndReset());
                output.Flush(flushToDisk: true); // on the disk before the folder moves (PlayerFiles.WriteFlushed)
            }
            if (got != n.Hash) throw new UpdateException(UpdateFailure.Damaged, $"{n.Path} doesn't match the manifest");
            if (!OperatingSystem.IsWindows() && PlayerFiles.IsExecutable(to))
                File.SetUnixFileMode(to, File.GetUnixFileMode(to) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }

        /// The files not installed yet, from the zip: by ranges, else the whole zip.
        void Fetch(ReleaseFile release, List<Needed> fetch, string incoming, CancellationToken cancel)
        {
            Interlocked.Exchange(ref fetched, 0);
            Interlocked.Exchange(ref toFetch, 0);
            Begin("downloading", 0);
            string? whyWhole = null;
            try { FetchRanges(release, fetch, incoming, cancel); }
            catch (RangesRefused e) { whyWhole = e.Message; }
            if (whyWhole != null)
            {
                log($"github: the whole zip instead of ranges: {whyWhole}");
                FetchWhole(release, fetch, incoming, cancel);
            }
        }

        /// The asset host didn't answer a range as asked, or the zip's directory is malformed: the whole zip.
        sealed class RangesRefused(string why) : Exception(why);

        void Got(int n) => Interlocked.Add(ref fetched, n);

        /// The zip's asset URL on the asset host, resolved again after a 403 (its signature expired).
        sealed class Asset(GitHubSource source, ReleaseFile release, CancellationToken cancel)
        {
            Uri? url;
            public Uri Url { get { lock (this) return url ??= source.AssetUrl(release.Version, release.Archive, cancel); } }
            public void Expired(Uri was) { lock (this) if (url == was) url = null; }
        }

        /// One explicit range of the zip, as a stream; RangesRefused unless the answer is 206 with
        /// that range.
        HttpResponseMessage Range(Asset asset, long from, long to, long size, CancellationToken cancel)
        {
            for (int attempt = 0; ; attempt++)
            {
                var url = asset.Url;
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, to);
                var answer = Send(request, cancel, web: false);
                if (answer.StatusCode == HttpStatusCode.Forbidden && attempt == 0)
                {
                    answer.Dispose();
                    asset.Expired(url);
                    continue;
                }
                if (answer.StatusCode == HttpStatusCode.PartialContent)
                {
                    var range = answer.Content.Headers.ContentRange;
                    if (range is { From: { } f, To: { } t, Length: { } l } && f == from && t == to && l == size) return answer;
                    answer.Dispose();
                    throw new RangesRefused($"asked for bytes {from}-{to}/{size}, got {range}");
                }
                var status = (int)answer.StatusCode;
                answer.Dispose();
                if (status is 200 or 416 or 501) throw new RangesRefused($"a range request answered {status}");
                throw new UpdateException(UpdateFailure.Unreachable, $"the zip answered {status}");
            }
        }

        byte[] RangeBytes(Asset asset, long from, long to, long size, CancellationToken cancel)
        {
            using var answer = Range(asset, from, to, size, cancel);
            using var body = Body(answer, cancel);
            var bytes = new byte[to - from + 1];
            int at = 0;
            while (at < bytes.Length)
            {
                cancel.ThrowIfCancellationRequested();
                int n = body.Read(bytes, at, bytes.Length - at);
                if (n <= 0) throw new UpdateException(UpdateFailure.Unreachable, "the answer ended early");
                at += n;
                Got(n);
            }
            return bytes;
        }

        void FetchRanges(ReleaseFile release, List<Needed> fetch, string incoming, CancellationToken cancel)
        {
            var asset = new Asset(this, release, cancel);
            long size = release.ArchiveSize;
            // No size shown before the directory says what is fetched (the delta, below).
            Interlocked.Exchange(ref toFetch, 0);
            // The size, and whether ranges are answered at all.
            RangeBytes(asset, 0, 0, size, cancel);
            List<ZipRanges.Entry> entries;
            long directoryAt;
            try
            {
                int tailLength = (int)Math.Min(size, ZipRanges.TailSize);
                var tail = RangeBytes(asset, size - tailLength, size - 1, size, cancel);
                var directory = ZipRanges.FindDirectory(tail, size);
                if (directory.Zip64At > 0)
                    directory = ZipRanges.FindDirectory(tail, size, RangeBytes(asset, directory.Zip64At, Math.Min(size - 1, directory.Zip64At + 55), size, cancel));
                long tailStart = size - tailLength;
                var bytes = directory.Offset >= tailStart
                    ? tail.AsSpan((int)(directory.Offset - tailStart), (int)directory.Size).ToArray()
                    : RangeBytes(asset, directory.Offset, directory.Offset + directory.Size - 1, size, cancel);
                entries = ZipRanges.ReadDirectory(bytes, directory.Entries, size);
                directoryAt = directory.Offset;
            }
            catch (FormatException e) { throw new RangesRefused($"the zip's directory: {e.Message}"); }

            var byName = new Dictionary<string, ZipRanges.Entry>(StringComparer.Ordinal);
            foreach (var e in entries) byName.TryAdd(e.Name, e);
            foreach (var n in fetch)
            {
                if (!byName.TryGetValue("oni-moono/" + n.Path, out var e)) throw new RangesRefused($"the zip has no oni-moono/{n.Path}");
                if (!ZipRanges.Readable(e)) throw new UpdateException(UpdateFailure.Damaged, $"oni-moono/{n.Path} is encrypted or compressed in a way Moono doesn't read");
                n.Entry = e;
            }
            // Each entry's bytes end where the next one (by offset) starts, or at the directory.
            var offsets = entries.Select(e => e.Offset).Append(directoryAt).Distinct().Order().ToArray();
            long End(ZipRanges.Entry e) => offsets[Array.BinarySearch(offsets, e.Offset) + 1];
            var ordered = fetch.OrderBy(n => n.Entry!.Offset).ToList();
            var groups = new List<List<Needed>>();
            foreach (var n in ordered)
            {
                if (groups.Count > 0 && n.Entry!.Offset - End(groups[^1][^1].Entry!) < MergeGap) groups[^1].Add(n);
                else groups.Add([n]);
            }
            long total = Interlocked.Read(ref fetched) + groups.Sum(g => End(g[^1].Entry!) - g[0].Entry!.Offset);
            Interlocked.Exchange(ref toFetch, total);
            log($"github: {fetch.Count} entries in {groups.Count} ranges, {total} bytes of the {size}-byte zip");

            var errors = new List<Exception>();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            RunEach(groups, group =>
            {
                try { FetchGroup(asset, group, End, size, incoming, stop.Token); }
                catch (Exception e)
                {
                    lock (errors) errors.Add(e);
                    stop.Cancel();
                }
            });
            if (errors.Count > 0)
            {
                // The first that isn't the others' cancellation.
                var first = errors.FirstOrDefault(e => e is not OperationCanceledException) ?? errors[0];
                if (first is RangesRefused or UpdateException or OperationCanceledException) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
                if (first is FormatException) throw new RangesRefused(first.Message);
                if (first is InvalidDataException) throw new UpdateException(UpdateFailure.Damaged, $"a zip entry doesn't inflate: {first.Message}", first);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
            }
        }

        static void RunEach<T>(List<T> items, Action<T> each)
        {
            int next = -1;
            var threads = Enumerable.Range(0, Math.Min(ParallelRanges, items.Count)).Select(_ => new Thread(() =>
            {
                int i;
                while ((i = Interlocked.Increment(ref next)) < items.Count) each(items[i]);
            })
            { IsBackground = true, Name = "Moono updater" }).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());
        }

        /// One merged range: each entry's local header, then its data, inflated and hashed.
        void FetchGroup(Asset asset, List<Needed> group, Func<ZipRanges.Entry, long> end, long size, string incoming, CancellationToken cancel)
        {
            long from = group[0].Entry!.Offset, to = end(group[^1].Entry!) - 1;
            using var answer = Range(asset, from, to, size, cancel);
            using var body = Body(answer, cancel);
            long at = from;
            var head = new byte[30];
            foreach (var n in group)
            {
                var e = n.Entry!;
                new ZipRanges.Slice(body, e.Offset - at, Got).Drain();
                at = e.Offset;
                ReadExactly(body, head, cancel);
                int headerLength = ZipRanges.LocalHeaderLength(head);
                new ZipRanges.Slice(body, headerLength - 30, Got).Drain();
                Got(30);
                var data = new ZipRanges.Slice(body, e.CompressedSize, Got);
                using (var content = e.Method == ZipRanges.Deflate ? (Stream)new DeflateStream(data, CompressionMode.Decompress, leaveOpen: true) : data)
                    Write(incoming, n, content, cancel);
                data.Drain();
                at = e.Offset + headerLength + e.CompressedSize;
            }
            new ZipRanges.Slice(body, to + 1 - at, Got).Drain();
        }

        void ReadExactly(Stream s, byte[] into, CancellationToken cancel)
        {
            int at = 0;
            while (at < into.Length)
            {
                cancel.ThrowIfCancellationRequested();
                int n = s.Read(into, at, into.Length - at);
                if (n <= 0) throw new UpdateException(UpdateFailure.Unreachable, "the answer ended early");
                at += n;
            }
        }

        /// The whole zip, streamed once into the incoming folder and checked against
        /// moono-release.json, then the files taken from it.
        void FetchWhole(ReleaseFile release, List<Needed> fetch, string incoming, CancellationToken cancel)
        {
            Interlocked.Exchange(ref fetched, 0);
            Interlocked.Exchange(ref toFetch, release.ArchiveSize);
            var asset = new Asset(this, release, cancel);
            var path = Path.Combine(incoming, ".archive.zip");
            for (int attempt = 0; ; attempt++)
            {
                var url = asset.Url;
                using var answer = Send(new HttpRequestMessage(HttpMethod.Get, url), cancel, web: false);
                if (answer.StatusCode == HttpStatusCode.Forbidden && attempt == 0) { asset.Expired(url); continue; }
                if (answer.StatusCode != HttpStatusCode.OK) throw new UpdateException(UpdateFailure.Unreachable, $"the zip answered {(int)answer.StatusCode}");
                using var body = Body(answer, cancel);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long length = 0;
                using (var output = File.Create(path))
                {
                    var block = new byte[1 << 16];
                    int n;
                    while ((n = body.Read(block, 0, block.Length)) > 0)
                    {
                        length += n;
                        if (length > release.ArchiveSize) throw new UpdateException(UpdateFailure.Damaged, $"{release.Archive} is larger than {ReleaseFileName} says");
                        sha.AppendData(block, 0, n);
                        output.Write(block, 0, n);
                        Got(n);
                    }
                }
                if (length != release.ArchiveSize || Convert.ToHexStringLower(sha.GetHashAndReset()) != release.ArchiveSha256)
                    throw new UpdateException(UpdateFailure.Damaged, $"{release.Archive} doesn't match {ReleaseFileName}");
                break;
            }
            try
            {
                using var zip = ZipFile.OpenRead(path);
                var entries = fetch.Select(n => (n, zip.GetEntry("oni-moono/" + n.Path) ?? throw new UpdateException(UpdateFailure.Damaged, $"{release.Archive} has no oni-moono/{n.Path}"))).ToList();
                Begin("unpacking", entries.Sum(x => x.Item2.Length));
                foreach (var (n, entry) in entries)
                {
                    using var data = entry.Open();
                    Write(incoming, n, data, cancel, Counted);
                }
            }
            catch (InvalidDataException e) { throw new UpdateException(UpdateFailure.Damaged, $"{release.Archive} can't be read: {e.Message}", e); }
            finally { File.Delete(path); }
        }
    }
}
