#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace OniMoono.Host.Launcher
{
    /// Where a local mod's updates come from: an update manifest (its LauncherMetadata.json's,
    /// or the one it was added from), or the GitHub releases it was added from.
    internal sealed record ModSource(string Key, string StaticId, string? Manifest, GitHubOrigin? Origin, string? Author)
    {
        public GitHubRepo? Repo => Origin is { Repo.Length: > 0 } o ? GitHubLinks.Resolve(o.Repo) : Manifest != null ? GitHubLinks.Resolve(Manifest) : null;
    }

    /// What the last check found for a local mod on GitHub.
    internal enum RemoteKind { Current, Available, NeedsNewerGame, VersionOnly, Lost, NoMatch }

    internal sealed class RemoteState
    {
        public RemoteKind Kind;
        public string Version = "";
        public long MinBuild;
        public ReleaseAsset? Asset;
        public string Tag = "";
        public DateTime Date;
        /// The release's (or the repository's) page.
        public string Page = "";

        public bool Offered => Kind == RemoteKind.Available && Asset != null;
    }

    /// A local mod's update or roll back while it runs (UpdatePhase's Queued, Downloading,
    /// Installing, Updated, Failed).
    internal sealed class LocalChange
    {
        public UpdatePhase Phase = UpdatePhase.Queued;
        public long Bytes, Total;
        public string? Failure;
        /// A failure GitHub caused (unreachable, its limit, a damaged download): the release
        /// page and its link are offered.
        public GitHubException? GitHub;
        /// What the check knows once it ended (taken in on the window's thread); Forget: what it
        /// knew is dropped.
        public RemoteState? After;
        public bool IsRollBack;
        public bool Forget;
        public bool Active => Phase is UpdatePhase.Queued or UpdatePhase.Downloading or UpdatePhase.Installing;
    }

    /// The local mods' GitHub updates, kept versions and roll backs (docs/LAUNCHER.md, "GitHub
    /// mods", "Kept versions and roll back"). Updates are the player's: the row says Update
    /// available and Update installs it; nothing updates by itself. The work runs off the
    /// window's thread; Tick takes its results in.
    internal sealed class GitHubMods
    {
        readonly string persistent, gameSettings;
        readonly Func<long?> gameBuild;
        readonly Action<string> log;
        public readonly GitHubApi Api;
        public readonly ModVersions Versions;
        readonly Dictionary<string, RemoteState> remote = new(StringComparer.Ordinal);
        readonly Dictionary<string, LocalChange> changes = new(StringComparer.Ordinal);
        readonly List<Task> running = new();
        string RemotePath => Path.Combine(persistent, "oni-moono", "github-updates.json");
        string Downloads => Path.Combine(persistent, "oni-moono", "mod-updates", "github");

        public GitHubMods(string persistent, string gameSettings, Func<string?> mirror, Func<long?> gameBuild, HttpClient http, Action<string> log)
        {
            this.persistent = persistent;
            this.gameSettings = gameSettings;
            this.gameBuild = gameBuild;
            this.log = log;
            Api = new GitHubApi(http, Path.Combine(persistent, "oni-moono", "github"), mirror, log);
            Versions = new ModVersions(persistent);
            ReadRemote();
        }

        public string LocalFolder(string folder) => Path.Combine(gameSettings, "mods", "Local", folder);

        // ----- Sources -----

        /// A local mod's source: the history's (added from GitHub), else its LauncherMetadata.json's
        /// manifest. Only mods/Local: never mods/Dev or other loaders' folders.
        public static ModSource? SourceOf(ModRow row, InstalledMod? history)
        {
            if (row.Entry.Platform != ModsFile.Local || row.Folder == null) return null;
            var staticId = StaticIdOf(row);
            LauncherMetadata? meta = null;
            try
            {
                var path = Path.Combine(row.Folder, LauncherMetadata.FileName);
                if (File.Exists(path) && new FileInfo(path).Length < 64_000) meta = LauncherMetadata.Parse(File.ReadAllText(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (history?.GitHub is { } origin)
                return new ModSource(InstalledMod.KeyOf(row.Entry), staticId, origin.Manifest.Length > 0 ? origin.Manifest : null, origin, meta?.Author ?? GitHubLinks.Resolve(origin.Repo)?.Owner);
            if (meta?.IndexUrl is { } index && Uri.TryCreate(index, UriKind.Absolute, out var u) && u.Scheme == "https")
                return new ModSource(InstalledMod.KeyOf(row.Entry), staticId, index, null, meta.Author ?? GitHubLinks.Resolve(index)?.Owner);
            return null;
        }

        /// The static ID the game gives a local mod: mod.yaml's, else "<folder>.Local".
        public static string StaticIdOf(ModRow row) =>
            row.Entry.StaticId.Length > 0 ? row.Entry.StaticId : ModFolder.StaticId(row.Folder) is { Length: > 0 } s ? s : row.Entry.Id + ".Local";

        public RemoteState? StateOf(ModRow row) => row.Source != null && remote.TryGetValue(row.Source.Key, out var s) ? s : null;
        public LocalChange? ChangeOf(ModRow row) => changes.GetValueOrDefault(InstalledMod.KeyOf(row.Entry));
        /// Every update and roll back, by the mod's key (ended ones too).
        public IReadOnlyDictionary<string, LocalChange> Changes => changes;
        public bool Busy => running.Any(t => !t.IsCompleted);

        // ----- Check for updates -----

        Task<(Dictionary<string, RemoteState> Found, GitHubException? Problem)>? checking;
        public bool Checking => checking != null;
        /// The last check's problem (GitHub unreachable, its limit used up).
        public GitHubException? CheckProblem;
        long lastCheck = long.MinValue / 2;
        public const long CheckEveryMs = 60_000;

        /// Asks GitHub about every local mod with a source: one release list per repository and
        /// one release per manifest (conditional requests). False when there is nothing to ask or
        /// a check runs.
        public bool Check(IReadOnlyList<ModRow> rows)
        {
            var sources = rows.Where(r => r.Source != null).Select(r => (r.Source!, r.Version)).ToList();
            long now = Environment.TickCount64;
            if (sources.Count == 0 || checking != null || now - lastCheck < CheckEveryMs) return false;
            lastCheck = now;
            CheckProblem = null;
            long? build = gameBuild();
            log($"launcher: checking GitHub for {sources.Count} local mods");
            checking = Task.Run(() => CheckAll(sources, build));
            return true;
        }

        async Task<(Dictionary<string, RemoteState>, GitHubException?)> CheckAll(List<(ModSource Source, string? Version)> sources, long? build)
        {
            var found = new Dictionary<string, RemoteState>(StringComparer.Ordinal);
            var manifests = new Dictionary<string, (List<ManifestEntry>? Entries, bool Verified)>(StringComparer.Ordinal);
            var releases = new Dictionary<string, List<GitHubRelease>>(StringComparer.OrdinalIgnoreCase);
            var tags = new Dictionary<string, GitHubRelease>(StringComparer.OrdinalIgnoreCase);
            GitHubException? problem = null;
            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            foreach (var (source, version) in sources)
            {
                try
                {
                    var state = source.Manifest != null
                        ? await CheckManifest(source, version, build, manifests, tags, cancel.Token)
                        : await CheckReleases(source, version, build, releases, cancel.Token);
                    if (state != null) found[source.Key] = state;
                }
                catch (GitHubException e)
                {
                    log($"launcher: GitHub check of {source.Key}: {e.Message}");
                    problem ??= e;
                    if (e.Kind is GitHubProblem.RateLimited or GitHubProblem.Unreachable) break;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or OperationCanceledException)
                {
                    log($"launcher: GitHub check of {source.Key}: {e.Message}");
                }
            }
            return (found, problem);
        }

        async Task<GitHubRelease> ReleaseOf(GitHubRepo repo, Dictionary<string, GitHubRelease> tags, CancellationToken cancel)
        {
            var key = repo.Full + "@" + repo.Tag;
            if (!tags.TryGetValue(key, out var rel)) tags[key] = rel = await Api.Release(repo, repo.Tag!, cancel);
            return rel;
        }

        /// A manifest whole: from a GitHub release (checked against its SHA-256), else from its
        /// own host (shown only: its downloads aren't offered).
        public async Task<(List<ManifestEntry>? Entries, bool Verified)> Manifest(string url, Dictionary<string, GitHubRelease> tags, CancellationToken cancel)
        {
            if (GitHubLinks.Asset(url) is { } at)
            {
                var rel = await ReleaseOf(at, tags, cancel);
                var asset = rel.AssetNamed(at.Asset!) ?? throw new GitHubException(GitHubProblem.NotFound, $"{at.Full} {at.Tag} has no {at.Asset}");
                var path = Path.Combine(Downloads, "manifest-" + (asset.Sha256 ?? "x") + ".json");
                if (!File.Exists(path)) await Api.Download(asset, path, ModManifest.MaxBytes, null, cancel);
                return (ModManifest.Parse(await File.ReadAllTextAsync(path, cancel)), true);
            }
            return (ModManifest.Parse(await Api.Unverified(url, ModManifest.MaxBytes, cancel)), false);
        }

        async Task<RemoteState?> CheckManifest(ModSource source, string? version, long? build, Dictionary<string, (List<ManifestEntry>?, bool)> manifests,
            Dictionary<string, GitHubRelease> tags, CancellationToken cancel)
        {
            if (!manifests.TryGetValue(source.Manifest!, out var manifest)) manifests[source.Manifest!] = manifest = await Manifest(source.Manifest!, tags, cancel);
            var (entries, verified) = manifest;
            // (A copy of the build in another repository points at a manifest without its ID:
            // nothing is offered.)
            if (entries?.FirstOrDefault(e => e.StaticId == source.StaticId) is not { } entry) return new RemoteState { Kind = RemoteKind.NoMatch };
            var state = new RemoteState { Version = entry.Version, MinBuild = entry.MinBuild, Page = source.Repo is { } r ? r.Page : source.Manifest! };
            if (entry.Version == version) { state.Kind = RemoteKind.Current; return state; }
            if (build is { } b && entry.MinBuild > b) { state.Kind = RemoteKind.NeedsNewerGame; return state; }
            if (!verified || entry.DownloadUrl == null || GitHubLinks.Asset(entry.DownloadUrl) is not { } at) { state.Kind = RemoteKind.VersionOnly; return state; }
            var rel = await ReleaseOf(at, tags, cancel);
            state.Asset = rel.AssetNamed(at.Asset!);
            state.Tag = rel.Tag;
            state.Date = rel.Published;
            state.Page = at.Page;
            state.Kind = state.Asset != null ? RemoteKind.Available : RemoteKind.VersionOnly;
            return state;
        }

        /// The newest release (not a prerelease) whose zip has the recorded asset name and, opened,
        /// the mod's static ID; a name match without it is skipped. Lost when no release has the
        /// name any more.
        async Task<RemoteState?> CheckReleases(ModSource source, string? version, long? build, Dictionary<string, List<GitHubRelease>> releases, CancellationToken cancel)
        {
            var origin = source.Origin!;
            if (GitHubLinks.Resolve(origin.Repo) is not { } repo) return null;
            if (!releases.TryGetValue(repo.Full, out var list)) releases[repo.Full] = list = await Api.Releases(repo, cancel);
            DateTime.TryParse(origin.Date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var installedDate);
            var matching = list.Where(r => !r.Prerelease).SelectMany(r => r.Assets.Where(a => AssetNames.IsZip(a.Name) && AssetNames.Same(a.Name, origin.Asset)).Select(a => (Release: r, Asset: a))).ToList();
            if (matching.Count == 0) return new RemoteState { Kind = RemoteKind.Lost, Page = repo.Page };
            RemoteState? tooNew = null;
            foreach (var (rel, asset) in matching)
            {
                if (rel.Tag == origin.Tag || rel.Published <= installedDate) break;
                var zip = await Fetch(asset, null, cancel);
                List<FoundMod> mods;
                try { mods = ModArchive.Scan(zip); }
                catch (InvalidDataException e) { log($"launcher: {repo.Full} {rel.Tag} {asset.Name}: {e.Message}; skipped"); continue; }
                if (mods.FirstOrDefault(m => m.GameStaticId == source.StaticId) is not { } mod)
                {
                    log($"launcher: {repo.Full} {rel.Tag} {asset.Name}: no mod with the static ID {source.StaticId}; skipped");
                    continue;
                }
                var state = new RemoteState { Version = mod.Version ?? rel.Tag, MinBuild = mod.MinBuild, Asset = asset, Tag = rel.Tag, Date = rel.Published, Page = (repo with { Tag = rel.Tag }).Page };
                if (build is { } b && mod.MinBuild > b) { state.Kind = RemoteKind.NeedsNewerGame; tooNew ??= state; continue; }
                state.Kind = mod.Version != null && mod.Version == version ? RemoteKind.Current : RemoteKind.Available;
                return state;
            }
            return tooNew ?? new RemoteState { Kind = RemoteKind.Current, Version = version ?? "", Page = repo.Page };
        }

        /// A release file, downloaded once (kept by its SHA-256 until it is installed): one
        /// download at a time, so mods of one zip, updated together, share it.
        async Task<string> Fetch(ReleaseAsset asset, Action<long>? progress, CancellationToken cancel)
        {
            var path = ZipPath(asset);
            var gate = fetching.GetOrAdd(path, _ => new SemaphoreSlim(1));
            await gate.WaitAsync(cancel);
            try
            {
                if (asset.Sha256 == null || !File.Exists(path)) await Api.Download(asset, path, ModArchive.MaxZip, progress, cancel);
                return path;
            }
            finally { gate.Release(); }
        }

        string ZipPath(ReleaseAsset asset) => Path.Combine(Downloads, (asset.Sha256 ?? "x") + ".zip");
        readonly ConcurrentDictionary<string, SemaphoreSlim> fetching = new(StringComparer.Ordinal);
        /// How many updates still need each zip: the last one deletes it.
        readonly ConcurrentDictionary<string, int> needed = new(StringComparer.Ordinal);

        // ----- Update -----

        /// Update: the release's zip downloaded, checked and opened; the mod with this static ID
        /// in it installed over the current copy, which is kept first.
        public void Update(ModRow row, Func<bool> gameRunning)
        {
            if (row.Source is not { } source || StateOf(row) is not { Offered: true } state || ChangeOf(row) is { Active: true }) return;
            var key = source.Key;
            var change = changes[key] = new LocalChange { Total = state.Asset!.Size };
            string folder = row.Folder!, title = row.Name;
            var shared = ZipPath(state.Asset);
            needed.AddOrUpdate(shared, 1, (_, n) => n + 1);
            log($"launcher: updating {title} from GitHub ({state.Asset.Url})");
            running.Add(Task.Run(async () =>
            {
                try
                {
                    change.Phase = UpdatePhase.Downloading;
                    using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(30));
                    var zip = await Fetch(state.Asset, b => change.Bytes = b, cancel.Token);
                    change.Phase = UpdatePhase.Installing;
                    var mods = ModArchive.Scan(zip);
                    if (mods.FirstOrDefault(m => m.GameStaticId == source.StaticId) is not { } mod)
                        throw new InvalidDataException(LauncherText.T("NO_SUCH_MOD_IN_ZIP", source.StaticId));
                    if (gameRunning()) throw new InvalidOperationException(LauncherText.T("GAME_IS_RUNNING"));
                    var origin = source.Origin is { } o ? Copy(o) : null;
                    if (origin != null) (origin.Tag, origin.Date, origin.Root) = (state.Tag, state.Date.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), mod.Root);
                    Install(key, folder, zip, mod, source.Manifest != null ? InstalledMod.FromManifest : InstalledMod.FromGitHub, origin);
                    change.After = new RemoteState { Kind = RemoteKind.Current, Version = mod.Version ?? state.Version, MinBuild = state.MinBuild, Asset = state.Asset, Tag = state.Tag, Date = state.Date, Page = state.Page };
                    change.Phase = UpdatePhase.Updated;
                    log($"launcher: {title} updated to {mod.Version} from GitHub");
                }
                catch (Exception e) when (e is GitHubException or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or OperationCanceledException or JsonException)
                {
                    change.Failure = e.Message;
                    change.GitHub = e as GitHubException;
                    change.Phase = UpdatePhase.Failed;
                    log($"launcher: {title} couldn't update from GitHub: {e.Message}");
                }
                finally
                {
                    // (Kept after a failure: the next try needs no download.)
                    if (needed.AddOrUpdate(shared, 0, (_, n) => n - 1) == 0 && change.Phase == UpdatePhase.Updated) TryDelete(shared);
                }
            }));
        }

        static GitHubOrigin Copy(GitHubOrigin o) => new() { Repo = o.Repo, Asset = o.Asset, Root = o.Root, Tag = o.Tag, Date = o.Date, StaticId = o.StaticId, Manifest = o.Manifest };

        /// `mod` at its root in `source` installed into mods/Local's `folder` (a path): the
        /// current copy kept and replaced, files only it has carried over; the history written.
        public void Install(string key, string folder, string source, FoundMod mod, string kind, GitHubOrigin? origin)
        {
            var path = Versions.RecordsPath;
            var all = ModHistory.Read(path);
            if (!all.TryGetValue(key, out var history)) all[key] = history = new InstalledMod { Key = key };
            if (Directory.Exists(folder)) Versions.KeepCurrent(history, folder);
            if (ModVersions.Swap(folder, source, mod.Root, carryOver: true) is { } why) throw new IOException(why);
            (history.Version, history.MinBuild, history.Installed, history.Source, history.RolledBack) = (mod.Version ?? "", mod.MinBuild, ModHistory.Now(), kind, false);
            history.Sha256 = PackageHash(source, mod.Root);
            if (origin != null) history.GitHub = origin;
            ModHistory.Put(path, history);
        }

        /// The SHA-256 of the mod as it came (ModRecords.ContentHash of its folder in the source).
        static string PackageHash(string source, string root)
        {
            var tmp = Path.Combine(Path.GetTempPath(), "moono-hash-" + Guid.NewGuid().ToString("N"));
            try
            {
                ModArchive.Extract(source, root, tmp);
                return OniMoono.Mods.ModRecords.ContentHash(tmp);
            }
            finally { ModVersions.DeleteBestEffort(tmp); }
        }

        // ----- Roll back -----

        /// Roll back: the kept copy swapped in the way the game installs a mod, the current one
        /// kept first, files only it has carried over. A Workshop mod's mods.json label.version
        /// stays the upload's, so the game's start-up sync keeps the copy; its history says
        /// rolled back, so Update is offered. `upload`: for a Workshop mod, Steam's copy of the
        /// upload, whose kinds of content the kept one must have (else the game reinstalls it at
        /// start-up).
        public void RollBack(ModRow row, KeptVersion kept, string? upload, Func<bool> gameRunning)
        {
            var key = InstalledMod.KeyOf(row.Entry);
            if (ChangeOf(row) is { Active: true } || row.Folder == null) return;
            var change = changes[key] = new LocalChange { Phase = UpdatePhase.Installing, IsRollBack = true };
            string folder = row.Folder, title = row.Name;
            bool workshop = row.WorkshopId != 0;
            log($"launcher: rolling {title} back to {kept.Version} ({kept.Sha256[..12]})");
            running.Add(Task.Run(() =>
            {
                try
                {
                    var zip = Versions.ZipOf(key, kept.Sha256);
                    if (!File.Exists(zip)) throw new IOException(LauncherText.T("KEPT_COPY_GONE"));
                    if (workshop && upload != null && ModArchive.ContentKinds(zip) != ModArchive.ContentKinds(upload))
                        throw new InvalidDataException(LauncherText.T("ROLL_BACK_CONTENT_DIFFERS"));
                    if (gameRunning()) throw new InvalidOperationException(LauncherText.T("GAME_IS_RUNNING"));
                    var path = Versions.RecordsPath;
                    var all = ModHistory.Read(path);
                    if (!all.TryGetValue(key, out var history)) all[key] = history = new InstalledMod { Key = key };
                    if (Versions.SwapKept(history, folder, kept) is { } why) throw new IOException(why);
                    (history.Version, history.MinBuild, history.Installed, history.Sha256) = (kept.Version, kept.MinBuild, ModHistory.Now(), kept.Sha256);
                    if (kept.Source.Length > 0) history.Source = kept.Source;
                    history.RolledBack = workshop;
                    ModHistory.Put(path, history);
                    // A local mod: the next check offers the newer one again.
                    change.Forget = !workshop;
                    change.Phase = UpdatePhase.Updated;
                    log($"launcher: {title} rolled back to {kept.Version}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
                {
                    change.Failure = e.Message;
                    change.Phase = UpdatePhase.Failed;
                    log($"launcher: {title} couldn't roll back: {e.Message}");
                }
            }));
        }

        /// A kept copy deleted: its zip and its entry in the history. Null, or why not.
        public string? DeleteKept(ModRow row, KeptVersion kept)
        {
            var key = InstalledMod.KeyOf(row.Entry);
            if (ChangeOf(row) is { Active: true }) return null;
            if (Versions.DeleteKept(key, kept.Sha256) is { } problem)
            {
                log($"launcher: {row.Name}'s kept copy {kept.Version} ({kept.Sha256[..12]}) couldn't be deleted: {problem}");
                return problem;
            }
            log($"launcher: deleted {row.Name}'s kept copy {kept.Version} ({kept.Sha256[..12]})");
            // (Tick reads the list again once a task has ended.)
            running.Add(Task.CompletedTask);
            return null;
        }

        static void TryDelete(string path)
        {
            try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        /// The check's and the changes' results taken in (on the window's thread). `reload`: a
        /// mod's files changed (the list is read again).
        public bool Tick(out bool reload)
        {
            reload = false;
            bool changed = false;
            if (checking is { IsCompleted: true } t)
            {
                checking = null;
                changed = true;
                if (t.IsCompletedSuccessfully)
                {
                    foreach (var (key, state) in t.Result.Found) remote[key] = state;
                    CheckProblem = t.Result.Problem;
                    WriteRemote();
                    log($"launcher: GitHub check: {t.Result.Found.Count(f => f.Value.Offered)} updates{(t.Result.Problem != null ? ", " + t.Result.Problem.Message : "")}");
                }
            }
            int before = running.Count;
            running.RemoveAll(x => x.IsCompleted);
            if (running.Count != before)
            {
                foreach (var (key, c) in changes)
                {
                    if (c.After != null) remote[key] = c.After;
                    // Rolled back: the newer one GitHub has is offered again.
                    if (c.Forget && remote.TryGetValue(key, out var r) && r.Kind == RemoteKind.Current) r.Kind = r.Asset != null ? RemoteKind.Available : RemoteKind.VersionOnly;
                    (c.After, c.Forget) = (null, false);
                }
                changed = true;
                reload = true;
                WriteRemote();
            }
            if (changes.Values.Any(c => c.Phase == UpdatePhase.Downloading)) changed = true;
            return changed;
        }

        // ----- The last check's results, kept (oni-moono/github-updates.json) -----

        void ReadRemote()
        {
            try
            {
                if (!File.Exists(RemotePath) || JsonNode.Parse(File.ReadAllText(RemotePath)) is not JsonObject o) return;
                foreach (var (key, node) in o)
                {
                    if (node is not JsonObject s || !Enum.TryParse<RemoteKind>(s["kind"]?.GetValue<string>(), out var kind)) continue;
                    var state = new RemoteState
                    {
                        Kind = kind, Version = s["version"]?.GetValue<string>() ?? "", MinBuild = s["minBuild"]?.GetValue<long>() ?? 0,
                        Tag = s["tag"]?.GetValue<string>() ?? "", Page = s["page"]?.GetValue<string>() ?? "",
                    };
                    if (s["date"]?.GetValue<string>() is { } d) DateTime.TryParse(d, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out state.Date);
                    if (s["asset"] is JsonObject a && a["sha256"]?.GetValue<string>() is { Length: 64 } sha)
                        state.Asset = new ReleaseAsset(a["name"]?.GetValue<string>() ?? "", a["url"]?.GetValue<string>() ?? "", a["size"]?.GetValue<long>() ?? 0, sha);
                    remote[key] = state;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { }
        }

        void WriteRemote()
        {
            try
            {
                var o = new JsonObject();
                foreach (var (key, s) in remote)
                {
                    var n = new JsonObject
                    {
                        ["kind"] = s.Kind.ToString(),
                        ["version"] = s.Version,
                        ["minBuild"] = s.MinBuild,
                        ["tag"] = s.Tag,
                        ["page"] = s.Page,
                        ["date"] = s.Date.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    };
                    if (s.Asset is { } a) n["asset"] = new JsonObject { ["name"] = a.Name, ["url"] = a.Url, ["size"] = a.Size, ["sha256"] = a.Sha256 };
                    o[key] = n;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(RemotePath)!);
                File.WriteAllText(RemotePath + ".tmp", o.ToJsonString());
                File.Move(RemotePath + ".tmp", RemotePath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
