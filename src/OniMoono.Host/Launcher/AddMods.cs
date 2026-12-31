#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OniMoono.Host.Launcher
{
    /// What a GitHub link holds: an update manifest's mods, or the zips of its recent releases.
    internal sealed record FoundOnGitHub(GitHubRepo Repo, string? ManifestUrl, List<ManifestEntry>? Manifest, bool ManifestVerified,
        List<(GitHubRelease Release, ReleaseAsset Asset)> Zips, Dictionary<string, GitHubRelease> Tags);

    /// A zip or folder opened for adding: its mods, unpacked into a staging folder (Staged),
    /// and where it came from (a GitHub release, or files: all their mods as one bundle).
    internal sealed record OpenedMods(string Staged, List<FoundMod> Mods, string Kind, GitHubRepo? Repo, ReleaseAsset? Asset, GitHubRelease? Release, string? Manifest)
    {
        /// The files that could not be opened with the others, a line each with why.
        public string? Problem { get; init; }
    }

    /// Add mod (docs/LAUNCHER.md, "Adding a mod"): a zip or a folder from the disk, or a mod from a
    /// GitHub link, installed into mods/Local with its source recorded, so Update and Versions
    /// work at once. One step at a time; each runs off the window's thread.
    internal sealed class AddMods
    {
        readonly GitHubMods github;
        readonly string gameSettings, staging;
        readonly Action<string> log;
        public Task<FoundOnGitHub>? Finding;
        public Task<OpenedMods>? Opening;
        public Task<List<string>>? Installing;
        public FoundOnGitHub? Found;
        public OpenedMods? Opened;
        /// The picked mods of a bundle (their roots).
        public readonly HashSet<string> Picked = new(StringComparer.Ordinal);
        public string? Problem;
        public GitHubException? GitHubProblem;
        /// Files given while a step was running: opened when it ends.
        List<string>? waiting;
        /// The installed mods' folders, after Install.
        public List<string>? Installed;

        public AddMods(GitHubMods github, string persistent, string gameSettings, Action<string> log)
        {
            this.github = github;
            this.gameSettings = gameSettings;
            this.log = log;
            staging = Path.Combine(persistent, "oni-moono", "mod-staging");
        }

        public bool Busy => Finding != null || Opening != null || Installing != null;

        public void Reset()
        {
            Found = null;
            ClearOpened();
            Problem = null;
            GitHubProblem = null;
            Installed = null;
            waiting = null;
        }

        void ClearOpened()
        {
            if (Opened != null) ModVersions.DeleteBestEffort(Opened.Staged);
            Opened = null;
            Picked.Clear();
        }

        /// Find mods: the link's repository (a mirror's link resolved back to github.com), then
        /// its newest manifest, else its releases' zips (a release link: that release's).
        public void Find(string link)
        {
            if (Busy) return;
            Reset();
            if (GitHubLinks.Resolve(link) is not { } repo) { Problem = LauncherText.T("NOT_A_GITHUB_LINK"); return; }
            log($"launcher: finding mods in {repo.Full}{(repo.Tag != null ? " " + repo.Tag : "")}");
            if (Sample(repo) is { } sample) { Finding = Task.FromResult(sample); return; }
            Finding = Task.Run(async () =>
            {
                using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                var tags = new Dictionary<string, GitHubRelease>(StringComparer.OrdinalIgnoreCase);
                var releases = repo.Tag != null ? new List<GitHubRelease> { await github.Api.Release(repo, repo.Tag, cancel.Token) } : await github.Api.Releases(repo, cancel.Token);
                foreach (var r in releases) tags[repo.Full + "@" + r.Tag] = r;
                // The newest release with a manifest lists the mods (Sgt_Imalas's).
                foreach (var r in releases.Where(r => !r.Prerelease || repo.Tag != null))
                    if (r.Assets.FirstOrDefault(a => ModManifest.IsManifestName(a.Name)) is { } m)
                    {
                        var (entries, verified) = await github.Manifest(m.Url, tags, cancel.Token);
                        if (entries is { Count: > 0 }) return new FoundOnGitHub(repo, m.Url, entries.OrderBy(e => RichText.Strip(e.Name), StringComparer.CurrentCultureIgnoreCase).ToList(), verified, [], tags);
                    }
                var zips = releases.Where(r => !r.Prerelease || repo.Tag != null)
                    .SelectMany(r => r.Assets.Where(a => AssetNames.IsZip(a.Name) && (repo.Asset == null || a.Name == repo.Asset)).Select(a => (r, a))).ToList();
                return new FoundOnGitHub(repo, null, null, false, zips, tags);
            });
        }

        /// A manifest's mod picked: its zip from the release its link names, opened.
        public void OpenEntry(ManifestEntry entry)
        {
            if (Busy || Found is not { } found) return;
            ClearOpened();
            Problem = null;
            if (found.ManifestUrl == SampleManifest)
            {
                // (Its source recorded as a made-up release's zip.)
                var release = new GitHubRelease("v" + entry.Version, entry.Version, DateTime.UtcNow, false, []);
                var asset = new ReleaseAsset(entry.StaticId + ".zip", $"https://github.com/{found.Repo.Full}/releases/download/v{entry.Version}/{entry.StaticId}.zip", 1, new string('0', 64));
                Opening = Task.Run(() => Stage(SampleMod(entry), InstalledMod.FromManifest, found.Repo, asset, release, found.ManifestUrl));
                return;
            }
            if (entry.DownloadUrl == null || GitHubLinks.Asset(entry.DownloadUrl) is not { } at || !found.ManifestVerified)
            {
                Problem = LauncherText.T("NO_DOWNLOAD");
                return;
            }
            Opening = Task.Run(async () =>
            {
                using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(30));
                var key = at.Full + "@" + at.Tag;
                if (!found.Tags.TryGetValue(key, out var rel)) found.Tags[key] = rel = await github.Api.Release(at, at.Tag!, cancel.Token);
                var asset = rel.AssetNamed(at.Asset!) ?? throw new GitHubException(OniMoono.Host.Launcher.GitHubProblem.NotFound, $"{at.Tag} has no {at.Asset}");
                return await OpenAsset(at with { Tag = null, Asset = null }, rel, asset, found.ManifestUrl, entry.StaticId, cancel.Token);
            });
        }

        /// A release's zip picked: downloaded (checked against its SHA-256) and opened.
        public void OpenZip(GitHubRelease release, ReleaseAsset asset)
        {
            if (Busy || Found is not { } found) return;
            ClearOpened();
            Problem = null;
            Opening = Task.Run(async () =>
            {
                using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(30));
                return await OpenAsset(found.Repo with { Tag = null, Asset = null }, release, asset, null, null, cancel.Token);
            });
        }

        async Task<OpenedMods> OpenAsset(GitHubRepo repo, GitHubRelease release, ReleaseAsset asset, string? manifest, string? staticId, CancellationToken cancel)
        {
            var zip = Path.Combine(staging, "downloads", (asset.Sha256 ?? "x") + ".zip");
            if (!File.Exists(zip)) await github.Api.Download(asset, zip, ModArchive.MaxZip, null, cancel);
            var opened = Stage(zip, manifest != null ? InstalledMod.FromManifest : InstalledMod.FromGitHub, repo, asset, release, manifest);
            try { File.Delete(zip); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            // A manifest's mod: the one with its static ID.
            if (staticId != null && opened.Mods.Where(m => m.GameStaticId == staticId).ToList() is { Count: > 0 } mine) return opened with { Mods = mine };
            return opened;
        }

        const string SampleManifest = "sample:manifest";

        /// ONI_LAUNCHER_SAMPLE_GITHUB=N (the launcher's checks, offline): any GitHub link finds a
        /// manifest of N mods, the first ones' names in rich text, and a mod picked opens from a
        /// folder made for it (its name its title), with no download.
        FoundOnGitHub? Sample(GitHubRepo repo)
        {
            if (!int.TryParse(Environment.GetEnvironmentVariable("ONI_LAUNCHER_SAMPLE_GITHUB"), out var count) || count <= 0) return null;
            string[] rich = ["<color=#C7ADFF>Universal Electrolyzer</color>", "<b>Bold</b> Pipes", "<i>Italic</i> Vents", "<color=#1A1A1A>Dim</color> Lamps"];
            var entries = Enumerable.Range(0, count).Select(i => new ManifestEntry("sample.mod" + i.ToString("00", CultureInfo.InvariantCulture), "1.0." + i.ToString(CultureInfo.InvariantCulture), 1,
                i < rich.Length ? rich[i] : "Sample Mod " + i.ToString("00", CultureInfo.InvariantCulture), "A sample <color=#FF6060>mod</color>.", null)).ToList();
            return new FoundOnGitHub(repo, SampleManifest, entries.OrderBy(e => RichText.Strip(e.Name), StringComparer.CurrentCultureIgnoreCase).ToList(), true, [], new());
        }

        string SampleMod(ManifestEntry entry)
        {
            var dir = Path.Combine(staging, "sample", entry.StaticId);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "mod.yaml"), $"title: '{entry.Name.Replace("'", "''", StringComparison.Ordinal)}'\ndescription: '{entry.Description}'\nstaticID: {entry.StaticId}\n");
            File.WriteAllText(Path.Combine(dir, "mod_info.yaml"), $"version: {entry.Version}\nminimumSupportedBuild: 1\n");
            return dir;
        }

        /// Zips and folders from the disk (Choose zip or folder, or dropped on the window), their
        /// mods opened together. One that can't be opened is named, and the others still open.
        public void OpenFiles(IReadOnlyList<string> paths)
        {
            if (paths.Count == 0) return;
            if (Busy) { (waiting ??= []).AddRange(paths); return; }
            Reset();
            foreach (var path in paths) log($"launcher: adding a mod from {path}");
            Opening = Task.Run(() => paths.Count == 1 ? Stage(paths[0], InstalledMod.FromFile, null, null, null, null) : StageAll(paths));
        }

        OpenedMods StageAll(IReadOnlyList<string> paths)
        {
            var dir = NewStage();
            var all = new List<FoundMod>();
            var problems = new List<string>();
            for (int i = 0; i < paths.Count; i++)
            {
                try
                {
                    var mods = ModArchive.Scan(paths[i]);
                    if (mods.Count == 0) throw new InvalidDataException(LauncherText.T("NO_MOD_IN_ZIP"));
                    // (Each file's mods in a folder of their own: two zips may have the same paths.)
                    foreach (var mod in mods)
                    {
                        var root = i.ToString(CultureInfo.InvariantCulture) + "/" + mod.Root;
                        ModArchive.Extract(paths[i], mod.Root, Path.Combine(dir, root.TrimEnd('/')));
                        all.Add(mod with { Root = root });
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    log($"launcher: add mod: {paths[i]}: {e.GetType().Name}: {e.Message}");
                    problems.Add(Path.GetFileName(paths[i].TrimEnd('/', '\\')) + ": " + Why(e));
                }
            }
            return new OpenedMods(dir, all, InstalledMod.FromFile, null, null, null, null) { Problem = problems.Count > 0 ? string.Join("\n", problems) : null };
        }

        string NewStage() => Path.Combine(staging, Guid.NewGuid().ToString("N")[..12]);

        /// Whether another of the opened mods installs into the same folder (two versions of one
        /// mod): only one of them can be picked.
        public bool HasTwin(FoundMod mod) => Opened?.Mods.Any(o => o.Root != mod.Root && SameFolder(o, mod)) == true;

        static bool SameFolder(FoundMod a, FoundMod b) => a.InstallFolder.Equals(b.InstallFolder, StringComparison.OrdinalIgnoreCase);

        public void Pick(FoundMod mod)
        {
            foreach (var other in Opened!.Mods) if (SameFolder(other, mod)) Picked.Remove(other.Root);
            Picked.Add(mod.Root);
        }

        /// All of them, and of several versions of a mod the newest (the last, when the versions
        /// don't tell).
        void PickAll(List<FoundMod> mods)
        {
            Picked.Clear();
            foreach (var same in mods.GroupBy(m => m.InstallFolder, StringComparer.OrdinalIgnoreCase))
                Picked.Add(same.Aggregate((a, b) => Version.TryParse(a.Version, out var va) && Version.TryParse(b.Version, out var vb) && va > vb ? a : b).Root);
        }

        OpenedMods Stage(string source, string kind, GitHubRepo? repo, ReleaseAsset? asset, GitHubRelease? release, string? manifest)
        {
            var mods = ModArchive.Scan(source);
            if (mods.Count == 0) throw new InvalidDataException(LauncherText.T("NO_MOD_IN_ZIP"));
            var dir = NewStage();
            foreach (var mod in mods) ModArchive.Extract(source, mod.Root, Path.Combine(dir, mod.Root.TrimEnd('/')));
            return new OpenedMods(dir, mods, kind, repo, asset, release, manifest);
        }

        /// Install: each picked mod (a single mod: it) into mods/Local, its source recorded, off
        /// in mods.json until it is turned on. Refused while the game runs, and into a folder
        /// that holds another mod.
        public void Install(IReadOnlyList<FoundMod> mods, Func<bool> gameRunning)
        {
            if (Busy || Opened is not { } opened || mods.Count == 0) return;
            Problem = null;
            Installing = Task.Run(() =>
            {
                if (gameRunning()) throw new InvalidOperationException(LauncherText.T("GAME_IS_RUNNING"));
                var done = new List<string>();
                foreach (var mod in mods)
                {
                    var folderName = mod.InstallFolder;
                    var folder = github.LocalFolder(folderName);
                    if (Directory.Exists(folder))
                    {
                        var there = ModFolder.StaticId(folder) is { Length: > 0 } s ? s : folderName + ".Local";
                        if (there != mod.GameStaticId) throw new IOException(LauncherText.T("FOLDER_TAKEN", "mods/Local/" + folderName));
                    }
                    GitHubOrigin? origin = opened.Repo is { } repo ? new GitHubOrigin
                    {
                        Repo = repo.Full, Asset = AssetNames.Stem(opened.Asset!.Name), Root = mod.Root, Tag = opened.Release!.Tag,
                        Date = opened.Release.Published.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), StaticId = mod.GameStaticId, Manifest = opened.Manifest ?? "",
                    } : null;
                    var staged = Path.Combine(opened.Staged, mod.Root.TrimEnd('/'));
                    github.Install("Local/" + folderName, folder, staged, mod with { Root = "" }, opened.Kind, origin);
                    ModVersions.AddToModsFile(gameSettings, folderName, mod.Title, mod.GameStaticId);
                    log($"launcher: {RichText.Strip(mod.Title)} {mod.Version} installed into mods/Local/{folderName} ({opened.Kind})");
                    done.Add(folderName);
                }
                return done;
            });
        }

        /// The steps' results taken in (on the window's thread); true when one ended. `reload`:
        /// mods were installed.
        public bool Tick(out bool reload)
        {
            reload = false;
            if (!Busy && waiting is { } files)
            {
                waiting = null;
                OpenFiles(files);
                return true;
            }
            if (Finding is { IsCompleted: true } f)
            {
                Finding = null;
                if (f.IsCompletedSuccessfully)
                {
                    Found = f.Result;
                    if (Found.Manifest == null && Found.Zips.Count == 0) Problem = LauncherText.T("NO_ZIPS");
                    // A download link, or a release with one zip: opened at once.
                    else if (Found.Manifest == null && Found.Zips.Count == 1) OpenZip(Found.Zips[0].Release, Found.Zips[0].Asset);
                }
                else Fail(f.Exception);
                return true;
            }
            if (Opening is { IsCompleted: true } o)
            {
                Opening = null;
                if (o.IsCompletedSuccessfully)
                {
                    Problem = o.Result.Problem;
                    if (o.Result.Mods.Count > 0) PickAll((Opened = o.Result).Mods);
                    else ModVersions.DeleteBestEffort(o.Result.Staged);
                }
                else Fail(o.Exception);
                return true;
            }
            if (Installing is { IsCompleted: true } i)
            {
                Installing = null;
                // (A failure too: the mods before it are installed.)
                reload = true;
                if (i.IsCompletedSuccessfully)
                {
                    Installed = i.Result;
                    ClearOpened();
                }
                else Fail(i.Exception);
                return true;
            }
            return false;
        }

        void Fail(AggregateException? e)
        {
            var inner = e?.InnerException;
            GitHubProblem = inner as GitHubException;
            Problem = Why(inner);
            log($"launcher: add mod: {inner?.GetType().Name}: {inner?.Message}");
        }

        static string Why(Exception? inner) =>
            inner switch
            {
                GitHubException { Kind: Launcher.GitHubProblem.RateLimited, Until: { } until } => LauncherText.T("GITHUB_LIMIT_UNTIL", until.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)),
                GitHubException { Kind: Launcher.GitHubProblem.RateLimited } => LauncherText.T("GITHUB_LIMIT"),
                GitHubException { Kind: Launcher.GitHubProblem.Unreachable } => LauncherText.T("GITHUB_UNREACHABLE"),
                GitHubException { Kind: Launcher.GitHubProblem.NotFound } => LauncherText.T("GITHUB_NOT_FOUND"),
                GitHubException { Kind: Launcher.GitHubProblem.Damaged } g when g.Message.Contains("SHA-256", StringComparison.Ordinal) => LauncherText.T("HASH_MISMATCH"),
                GitHubException g => g.Message,
                InvalidDataException d when d.Message == LauncherText.T("NO_MOD_IN_ZIP") => d.Message,
                InvalidDataException d => LauncherText.T("NOT_A_MOD_ZIP", d.Message),
                null => "",
                _ => inner.Message,
            };
    }
}
