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
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// The launcher's local mods from GitHub (docs/LAUNCHER.md, "GitHub mods", "Kept versions and
    /// roll back", "Adding a mod"): manifests, links, zips, digests, kept copies and swaps.
    public sealed class ModSourcesTests : IDisposable
    {
        readonly string dir = Directory.CreateTempSubdirectory("mod-sources-").FullName;

        public void Dispose() => Directory.Delete(dir, true);

        // ----- Manifests and LauncherMetadata.json -----

        [Fact]
        public void SgtImalasManifestWithItsTrailingCommaReads()
        {
            const string json = """
                {"mods":[
                {"staticID":"AkisSnowThings","version":"1.6.1","minimumSupportedBuild":"763796","modName":"Decor Pack S - Winters Delight","modDesc":"Snow", "downloadURL":"https://github.com/Sgt-Imalas/Sgt_Imalas-Oni-Mods/releases/download/AllMods_Automated_Build_FullRelease/AkisSnowThings.zip"},
                {"staticID":"NoDownload","version":"v3","minimumSupportedBuild":700000,"modName":"Maps"},
                {"version":"1.0"},
                ]}
                """;
            var entries = ModManifest.Parse(json)!;
            Assert.Equal(2, entries.Count);
            Assert.Equal(("AkisSnowThings", "1.6.1", 763796L, "Decor Pack S - Winters Delight"), (entries[0].StaticId, entries[0].Version, entries[0].MinBuild, entries[0].Name));
            Assert.StartsWith("https://github.com/", entries[0].DownloadUrl);
            Assert.Equal(("v3", 700000L), (entries[1].Version, entries[1].MinBuild));
            Assert.Null(entries[1].DownloadUrl);
            Assert.Null(ModManifest.Parse("[1,2]"));
            Assert.Null(ModManifest.Parse("not json"));
            Assert.True(ModManifest.IsManifestName("_ReleaseVersionInfoData.json"));
            Assert.False(ModManifest.IsManifestName("AkisSnowThings.zip"));
        }

        [Fact]
        public void BothLauncherMetadataFormatsRead()
        {
            var flat = LauncherMetadata.Parse("""
                {
                "UpdateIndexName":"Mods by Sgt_Imalas",
                "UpdateIndexURL":"https://github.com/Sgt-Imalas/Sgt_Imalas-Oni-Mods/releases/download/AllMods_Automated_Build_FullRelease/_ReleaseVersionInfoData.json",
                "BugReportURL":"https://github.com/Sgt-Imalas/Sgt_Imalas-Oni-Mods/issues/new/choose",
                "RepoURL":"https://github.com/Sgt-Imalas/Sgt_Imalas-Oni-Mods",
                "Author":"Aki & Sgt_Imalas",
                }
                """)!;
            Assert.Equal("Mods by Sgt_Imalas", flat.IndexName);
            Assert.EndsWith("_ReleaseVersionInfoData.json", flat.IndexUrl);
            Assert.Equal(("https://github.com/Sgt-Imalas/Sgt_Imalas-Oni-Mods", "Aki & Sgt_Imalas"), (flat.RepoUrl, flat.Author));
            var nested = LauncherMetadata.Parse("""
                { "ModStaticId": "romen.mod", "SteamWorkshopId": 123, "Version": "1.2.3",
                  "Authors": [ { "Name": "romen", "RepoUrl": "https://github.com/romen-h/ONI-Mods" } ],
                  "Updates": { "UpdateIndexUrl": "https://github.com/romen-h/ONI-Mods/releases/download/index/index.json", "PreservedFiles": ["config.json"] } }
                """)!;
            Assert.Equal(("romen.mod", "romen", "https://github.com/romen-h/ONI-Mods"), (nested.StaticId, nested.Author, nested.RepoUrl));
            Assert.Equal("https://github.com/romen-h/ONI-Mods/releases/download/index/index.json", nested.IndexUrl);
            Assert.Null(LauncherMetadata.Parse("[]"));
            Assert.Null(LauncherMetadata.Parse("{"));
        }

        // ----- Links and the mirror -----

        [Theory]
        [InlineData("https://github.com/sungaila/SurvivalNotRequired", "sungaila", "SurvivalNotRequired", null, null)]
        [InlineData("github.com/Sgt-Imalas/Sgt_Imalas-Oni-Mods/releases", "Sgt-Imalas", "Sgt_Imalas-Oni-Mods", null, null)]
        [InlineData("https://github.com/o/r/releases/tag/v1.2.6", "o", "r", "v1.2.6", null)]
        [InlineData("https://github.com/o/r/releases/download/v1.2.6/Mod_1.2.6.zip", "o", "r", "v1.2.6", "Mod_1.2.6.zip")]
        [InlineData("https://github.com/o/r.git", "o", "r", null, null)]
        [InlineData("o/r", "o", "r", null, null)]
        [InlineData("https://api.github.com/repos/o/r/releases/tags/v2", "o", "r", "v2", null)]
        // A prefix mirror embeds the github.com link; a host mirror keeps GitHub's path.
        [InlineData("https://ghproxy.example/https://github.com/o/r/releases/download/v1/a.zip", "o", "r", "v1", "a.zip")]
        [InlineData("https://mirror.example/github.com/o/r/releases/tag/v1", "o", "r", "v1", null)]
        [InlineData("https://kkgithub.com/o/r/releases", "o", "r", null, null)]
        [InlineData("https://github.com/o/r/releases?page=2#x", "o", "r", null, null)]
        public void PastedLinksResolveToTheGitHubRepository(string link, string owner, string name, string? tag, string? asset)
        {
            var repo = GitHubLinks.Resolve(link)!;
            Assert.Equal((owner, name, tag, asset), (repo.Owner, repo.Name, repo.Tag, repo.Asset));
        }

        [Theory]
        [InlineData("")]
        [InlineData("not a link")]
        [InlineData("https://github.com/onlyowner")]
        [InlineData("https://github.com/../x")]
        [InlineData("https://api.github.com/users/o/r")]
        public void OtherTextIsNoRepository(string text) => Assert.Null(GitHubLinks.Resolve(text));

        [Fact]
        public void TheMirrorTakesTheGitHubLinkAfterItsAddress()
        {
            const string url = "https://github.com/o/r/releases/download/v1/a.zip";
            Assert.Equal(url, GitHubLinks.Download(url, null));
            Assert.Equal(url, GitHubLinks.Download(url, "  "));
            Assert.Equal("https://mirror.example/" + url, GitHubLinks.Download(url, "https://mirror.example/"));
            Assert.Equal("https://mirror.example/gh/" + url, GitHubLinks.Download(url, "https://mirror.example/gh"));
            // Not an address: GitHub directly.
            Assert.Equal(url, GitHubLinks.Download(url, "mirror.example"));
            Assert.Equal(url, GitHubLinks.Download(url, "ftp://mirror.example/"));
            Assert.Null(GitHubLinks.MirrorPrefix("https://m.example/?u="));
            Assert.NotNull(GitHubLinks.Asset(url));
            Assert.Null(GitHubLinks.Asset("https://mirror.example/" + url));
            Assert.Null(GitHubLinks.Asset("https://github.com/o/r/releases/tag/v1"));
        }

        // ----- Asset names -----

        [Theory]
        [InlineData("SurvivalNotRequired_1.2.6.zip", "SurvivalNotRequired_1.2.5.zip")]
        [InlineData("MyMod-v3.zip", "MyMod-v12.zip")]
        [InlineData("MyMod_U57-build763796.zip", "MyMod_U58-build766861.zip")]
        [InlineData("Cool.Mod.2026.11.21.zip", "Cool.Mod.2026.12.01.zip")]
        [InlineData("mod 1.0.36.0.zip", "Mod 1.0.37.0.zip")]
        public void AnAssetsNameMatchesAcrossVersions(string a, string b)
        {
            Assert.NotEqual("", AssetNames.Stem(a));
            Assert.True(AssetNames.Same(b, AssetNames.Stem(a)));
        }

        [Fact]
        public void OtherModsAssetsDontMatch()
        {
            Assert.False(AssetNames.Same("OtherMod_1.2.6.zip", AssetNames.Stem("SurvivalNotRequired_1.2.6.zip")));
            Assert.False(AssetNames.Same("SurvivalNotRequired-Extras_1.2.6.zip", AssetNames.Stem("SurvivalNotRequired_1.2.6.zip")));
            // A name of version numbers only has no stem: it matches nothing.
            Assert.Equal("", AssetNames.Stem("1.2.6.zip"));
            Assert.False(AssetNames.Same("1.2.7.zip", AssetNames.Stem("1.2.6.zip")));
        }

        // ----- Zips -----

        string Zip(string name, params (string Path, string Text)[] files) => ZipWith(name, files.Select(f => (f.Path, f.Text, 0)).ToArray());

        string ZipWith(string name, (string Path, string Text, int UnixMode)[] files)
        {
            var path = Path.Combine(dir, name);
            using var z = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (p, text, mode) in files)
            {
                var e = z.CreateEntry(p);
                if (mode != 0) e.ExternalAttributes = mode << 16;
                using var w = new StreamWriter(e.Open());
                w.Write(text);
            }
            return path;
        }

        const string ModYaml = "title: 'Snow'\nstaticID: AkisSnowThings\n", InfoYaml = "minimumSupportedBuild: 763796\nversion: 1.6.1\nAPIVersion: 2\n";

        [Fact]
        public void AModAtTheZipsTop()
        {
            var zip = Zip("AkisSnowThings.zip", ("mod.yaml", ModYaml), ("mod_info.yaml", InfoYaml), ("Snow.dll", "x"), ("anim/a.png", "p"),
                ("archived_versions/old/mod.yaml", "staticID: AkisSnowThings\n"), ("archived_versions/old/Snow.dll", "o"));
            var mod = Assert.Single(ModArchive.Scan(zip));
            Assert.Equal(("", "AkisSnowThings", "Snow", "1.6.1", 763796L), (mod.Root, mod.StaticId, mod.Title, mod.Version, mod.MinBuild));
            Assert.Equal("AkisSnowThings", mod.InstallFolder);
        }

        [Fact]
        public void AModInOneTopFolder()
        {
            var zip = Zip("release.zip", ("SurvivalNotRequired/mod.yaml", "title: SNR\n"), ("SurvivalNotRequired/mod_info.yaml", "version: 1.2.6\n"), ("SurvivalNotRequired/a.dll", "x"));
            var mod = Assert.Single(ModArchive.Scan(zip));
            Assert.Equal(("SurvivalNotRequired/", "SurvivalNotRequired", null), (mod.Root, mod.FolderName, mod.StaticId));
            // No static ID: the game's default is the folder's name + ".Local", so the folder's name stays.
            Assert.Equal(("SurvivalNotRequired", "SurvivalNotRequired.Local"), (mod.InstallFolder, mod.GameStaticId));
        }

        [Fact]
        public void AZipsVersionIsntPartOfItsModsFolder()
        {
            var zip = Zip("SurvivalNotRequired_1.2.6.zip", ("mod.yaml", "title: SNR\n"), ("mod_info.yaml", "version: 1.2.6\n"));
            Assert.Equal("SurvivalNotRequired", Assert.Single(ModArchive.Scan(zip)).InstallFolder);
        }

        [Fact]
        public void ABundleListsEachMod()
        {
            var zip = Zip("bundle.zip", ("A/mod.yaml", "staticID: a\n"), ("A/archived_versions/x/mod.yaml", "staticID: a\n"), ("B/mod.yaml", "staticID: b\n"),
                ("B/sub/mod.yaml", "staticID: inner\n"), ("readme.txt", "hi"));
            var mods = ModArchive.Scan(zip);
            Assert.Equal(["A/", "B/"], mods.Select(m => m.Root));
            Assert.Equal(["a", "b"], mods.Select(m => m.StaticId));
        }

        /// Comments after a value, as in the mod template many mods start from, block and quoted text,
        /// and a file name in other letter case (as Windows reads it).
        [Fact]
        public void AnAddedModsYamlReadsAsTheGameReadsIt()
        {
            var zip = Zip("comments.zip", ("M/Mod.yaml", "title: \"Say \\\"hi\\\"\"  # its name\ndescription: |-\n  one\n  two\nstaticID: me.mod # never change it\n"),
                ("M/mod_info.yaml", "minimumSupportedBuild: 471531 # the lowest game version that will load the mod\nversion: 2.0.0 # version of your mod\n"), ("M/m.dll", "x"));
            var mod = Assert.Single(ModArchive.Scan(zip));
            Assert.Equal(("me.mod", "Say \"hi\"", "one\ntwo", "2.0.0", 471531L), (mod.StaticId, mod.Title, mod.Description, mod.Version, mod.MinBuild));
        }

        [Fact]
        public void ModInfoAloneMarksAModAndNothingIsNone()
        {
            Assert.Single(ModArchive.Scan(Zip("info.zip", ("M/mod_info.yaml", "version: 1\n"), ("M/m.dll", "x"))));
            Assert.Empty(ModArchive.Scan(Zip("none.zip", ("readme.txt", "no mod"))));
            Assert.Throws<InvalidDataException>(() => ModArchive.Scan(Path.Combine(dir, "readme.txt").Also(p => File.WriteAllText(p, "not a zip"))));
        }

        [Fact]
        public void AFolderScansAsItsZip()
        {
            var folder = Path.Combine(dir, "MyFolderMod");
            Directory.CreateDirectory(Path.Combine(folder, "archived_versions", "v1"));
            File.WriteAllText(Path.Combine(folder, "mod.yaml"), ModYaml);
            File.WriteAllText(Path.Combine(folder, "mod_info.yaml"), InfoYaml);
            File.WriteAllText(Path.Combine(folder, "archived_versions", "v1", "mod.yaml"), ModYaml);
            var mod = Assert.Single(ModArchive.Scan(folder));
            Assert.Equal(("", "MyFolderMod", "1.6.1"), (mod.Root, mod.FolderName, mod.Version));
        }

        [Theory]
        [InlineData("../evil.dll")]
        [InlineData("/abs/evil.dll")]
        [InlineData("M/../../evil.dll")]
        [InlineData("C:/evil.dll")]
        [InlineData("M/file.txt:stream")]
        public void UnsafePathsAreRefused(string entry)
        {
            var zip = Zip("evil.zip", ("M/mod.yaml", "staticID: m\n"), (entry, "x"));
            Assert.Throws<InvalidDataException>(() => ModArchive.Scan(zip));
            Assert.Throws<InvalidDataException>(() => ModArchive.Extract(zip, "M/", Path.Combine(dir, "out")));
            Assert.False(File.Exists(Path.Combine(dir, "evil.dll")));
        }

        [Fact]
        public void LinksInAZipAreRefused()
        {
            // A Unix symbolic link (mode 0120777) pointing out of the folder.
            var zip = ZipWith("link.zip", [("M/mod.yaml", "staticID: m\n", 0), ("M/link", "/etc/passwd", 0xA1FF)]);
            Assert.Throws<InvalidDataException>(() => ModArchive.Scan(zip));
        }

        [Fact]
        public void ExtractWritesOnlyTheModsFiles()
        {
            var zip = Zip("two.zip", ("A/mod.yaml", "staticID: a\n"), ("A/sub/x.txt", "x"), ("B/mod.yaml", "staticID: b\n"));
            var target = Path.Combine(dir, "A-out");
            ModArchive.Extract(zip, "A/", target);
            Assert.Equal(["mod.yaml", "sub/x.txt"], Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(target, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        }

        [Fact]
        public void ContentKindsFollowWhatTheGameLoads()
        {
            var a = Zip("a.zip", ("mod.yaml", ""), ("A.dll", "x"), ("anim/x/a.png", "p"));
            var b = Zip("b.zip", ("mod.yaml", ""), ("B.dll", "y"), ("anim/y/b.png", "q"), ("config.json", "{}"));
            var c = Zip("c.zip", ("mod.yaml", ""), ("C.dll", "z"), ("strings/en.po", "s"));
            Assert.Equal(ModArchive.ContentKinds(a), ModArchive.ContentKinds(b));
            Assert.NotEqual(ModArchive.ContentKinds(a), ModArchive.ContentKinds(c));
        }

        // ----- Updates and adding (GitHubMods, AddMods) -----

        static async Task Until(Func<bool> done)
        {
            for (int i = 0; i < 500; i++)
            {
                if (done()) return;
                await Task.Delay(20);
            }
            Assert.Fail("not done in 10 s");
        }

        [Fact]
        public async Task TwoModsOfOneZipUpdateTogether()
        {
            var bytes = File.ReadAllBytes(Zip("both.zip", ("A/mod.yaml", "staticID: a\n"), ("A/mod_info.yaml", "version: 2\n"), ("A/big.dll", new string('x', 3_000_000)),
                ("B/mod.yaml", "staticID: b\n"), ("B/mod_info.yaml", "version: 2\n")));
            string settings = Path.Combine(dir, "settings"), url = "https://github.com/o/r/releases/download/v2/both.zip";
            var asset = new ReleaseAsset("both.zip", url, bytes.Length, Sha(bytes));
            var remote = new JsonObject();
            var rows = new List<ModRow>();
            foreach (var id in new[] { "a", "b" })
            {
                var folder = Path.Combine(settings, "mods", "Local", id);
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "mod.yaml"), $"staticID: {id}\n");
                File.WriteAllText(Path.Combine(folder, "mod_info.yaml"), "version: 1\n");
                remote["Local/" + id] = new JsonObject { ["kind"] = "Available", ["version"] = "2", ["asset"] = new JsonObject { ["name"] = asset.Name, ["url"] = url, ["size"] = asset.Size, ["sha256"] = asset.Sha256 } };
                rows.Add(LocalRow(id, folder));
            }
            Directory.CreateDirectory(Path.Combine(dir, "oni-moono"));
            File.WriteAllText(Path.Combine(dir, "oni-moono", "github-updates.json"), remote.ToJsonString());
            var fake = new FakeGitHub();
            fake.Answers[url] = (HttpStatusCode.OK, bytes, null);
            var mods = new GitHubMods(dir, settings, () => null, () => null, new HttpClient(fake), _ => { });
            foreach (var row in rows) mods.Update(row, () => false);
            await Until(() => !mods.Busy);
            Assert.All(rows, r => Assert.Null(mods.ChangeOf(r)!.Failure));
            Assert.All(rows, r => Assert.Contains("version: 2", File.ReadAllText(Path.Combine(r.Folder!, "mod_info.yaml"))));
            Assert.Single(fake.Requests);
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(dir, "oni-moono", "mod-updates", "github")));
        }

        static ModRow LocalRow(string id, string folder)
        {
            var entry = new ModsFile.Entry(new JsonObject(), ModsFile.Local, id, id, id, 1, 0);
            return new ModRow { Entry = entry, Title = id, Folder = folder, Source = new ModSource(InstalledMod.KeyOf(entry), id, null, new GitHubOrigin { Repo = "o/r", Asset = "both" }, null) };
        }

        [Fact]
        public async Task ABundleThatStopsHalfwayStillShowsWhatItInstalled()
        {
            var settings = Path.Combine(dir, "settings");
            var taken = Path.Combine(settings, "mods", "Local", "b");
            Directory.CreateDirectory(taken);
            File.WriteAllText(Path.Combine(taken, "mod.yaml"), "staticID: other\n");
            var zip = Zip("two.zip", ("A/mod.yaml", "staticID: a\n"), ("B/mod.yaml", "staticID: b\n"));
            var add = new AddMods(new GitHubMods(dir, settings, () => null, () => null, new HttpClient(new FakeGitHub()), _ => { }), dir, settings, _ => { });
            add.OpenFiles([zip]);
            await Until(() => add.Tick(out _) && add.Opened != null);
            add.Install(add.Opened!.Mods, () => false);
            bool reload = false;
            await Until(() => add.Tick(out reload));
            Assert.NotNull(add.Problem);
            Assert.True(Directory.Exists(Path.Combine(settings, "mods", "Local", "a")));
            Assert.True(reload);
        }

        // ----- Digests (GitHubApi) -----

        sealed class FakeGitHub : HttpMessageHandler
        {
            public readonly Dictionary<string, (HttpStatusCode Status, byte[] Body, string? ETag)> Answers = new();
            public readonly List<HttpRequestMessage> Requests = new();

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                Requests.Add(request);
                var url = request.RequestUri!.ToString();
                if (!Answers.TryGetValue(url, out var a)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                var tag = request.Headers.TryGetValues("If-None-Match", out var v) ? v.FirstOrDefault() : null;
                if (tag != null && tag == a.ETag) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
                var r = new HttpResponseMessage(a.Status) { Content = new ByteArrayContent(a.Body) };
                if (a.ETag != null) r.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(a.ETag);
                return Task.FromResult(r);
            }
        }

        static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

        [Fact]
        public async Task ADownloadMustMatchGitHubsSha256()
        {
            var fake = new FakeGitHub();
            var bytes = Encoding.UTF8.GetBytes("the mod's zip");
            const string url = "https://github.com/o/r/releases/download/v1/a.zip";
            fake.Answers[url] = (HttpStatusCode.OK, bytes, null);
            var api = new GitHubApi(new HttpClient(fake), Path.Combine(dir, "cache"), () => null, _ => { });
            var path = Path.Combine(dir, "dl", "a.zip");
            await api.Download(new ReleaseAsset("a.zip", url, bytes.Length, Sha(bytes)), path, 1000, null, CancellationToken.None);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            File.Delete(path);
            var bad = await Assert.ThrowsAsync<GitHubException>(() => api.Download(new ReleaseAsset("a.zip", url, bytes.Length, new string('0', 64)), path, 1000, null, CancellationToken.None));
            Assert.Equal(GitHubProblem.Damaged, bad.Kind);
            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + ".part"));
            // No digest from the API: nothing is fetched.
            var none = await Assert.ThrowsAsync<GitHubException>(() => api.Download(new ReleaseAsset("a.zip", url, bytes.Length, null), path, 1000, null, CancellationToken.None));
            Assert.Equal(GitHubProblem.Refused, none.Kind);
            // Larger than GitHub says.
            await Assert.ThrowsAsync<GitHubException>(() => api.Download(new ReleaseAsset("a.zip", url, 3, Sha(bytes)), path, 1000, null, CancellationToken.None));
        }

        /// A body that ends early: it stalls (never answers again) or its connection breaks.
        sealed class CutBody(byte[] start, bool stalls) : HttpContent
        {
            protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => throw new NotSupportedException();
            protected override bool TryComputeLength(out long length) { length = 0; return false; }
            protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new Cut(start, stalls));

            sealed class Cut(byte[] start, bool stalls) : MemoryStream(start)
            {
                public override async ValueTask<int> ReadAsync(Memory<byte> into, CancellationToken cancel = default)
                {
                    if (Position < Length) return Read(into.Span);
                    if (stalls) await Task.Delay(Timeout.Infinite, cancel);
                    throw new IOException("The response ended prematurely.");
                }
            }
        }

        sealed class CutGitHub(bool stalls) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new CutBody("[{\"tag_name\":"u8.ToArray(), stalls) });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AnAnswerThatStopsPartwayIsGitHubUnreachable(bool stalls)
        {
            var api = new GitHubApi(new HttpClient(new CutGitHub(stalls)), Path.Combine(dir, "cache"), () => null, _ => { }) { Stall = TimeSpan.FromMilliseconds(200) };
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var list = await Assert.ThrowsAsync<GitHubException>(() => api.Releases(new GitHubRepo("o", "r"), cancel.Token));
            Assert.Equal(GitHubProblem.Unreachable, list.Kind);
            var manifest = await Assert.ThrowsAsync<GitHubException>(() => api.Unverified("https://example.org/m.json", 1000, cancel.Token));
            Assert.Equal(GitHubProblem.Unreachable, manifest.Kind);
            var zip = await Assert.ThrowsAsync<GitHubException>(() => api.Download(new ReleaseAsset("a.zip", "https://github.com/o/r/releases/download/v1/a.zip", 0, new string('0', 64)), Path.Combine(dir, "a.zip"), 1000, null, cancel.Token));
            Assert.Equal(GitHubProblem.Unreachable, zip.Kind);
            Assert.False(cancel.IsCancellationRequested);
        }

        /// A network's login page answers 200 with HTML.
        [Fact]
        public async Task ALoginPageInsteadOfGitHubIsGitHubUnreachable()
        {
            var fake = new FakeGitHub();
            foreach (var u in new[] { "releases?per_page=30", "releases/tags/v1" })
                fake.Answers["https://api.example/repos/o/r/" + u] = (HttpStatusCode.OK, "<!DOCTYPE html><title>Log in to the Wi-Fi</title>"u8.ToArray(), "\"x\"");
            var api = new GitHubApi(new HttpClient(fake), Path.Combine(dir, "cache"), () => null, _ => { }, "https://api.example");
            Assert.Equal(GitHubProblem.Unreachable, (await Assert.ThrowsAsync<GitHubException>(() => api.Releases(new GitHubRepo("o", "r"), CancellationToken.None))).Kind);
            Assert.Equal(GitHubProblem.Unreachable, (await Assert.ThrowsAsync<GitHubException>(() => api.Release(new GitHubRepo("o", "r"), "v1", CancellationToken.None))).Kind);
            // Not kept as GitHub's answer.
            Assert.False(Directory.Exists(Path.Combine(dir, "cache")) && Directory.EnumerateFiles(Path.Combine(dir, "cache")).Any());
        }

        [Fact]
        public async Task AMirrorCanServeTheBytesButNotSwapThem()
        {
            var fake = new FakeGitHub();
            var good = Encoding.UTF8.GetBytes("good");
            const string url = "https://github.com/o/r/releases/download/v1/a.zip";
            fake.Answers["https://mirror.example/" + url] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes("swapped"), null);
            var api = new GitHubApi(new HttpClient(fake), Path.Combine(dir, "cache"), () => "https://mirror.example/", _ => { });
            var e = await Assert.ThrowsAsync<GitHubException>(() => api.Download(new ReleaseAsset("a.zip", url, 0, Sha(good)), Path.Combine(dir, "a.zip"), 1000, null, CancellationToken.None));
            Assert.Equal(GitHubProblem.Damaged, e.Kind);
            Assert.Equal("https://mirror.example/" + url, fake.Requests.Single().RequestUri!.ToString());
            fake.Answers["https://mirror.example/" + url] = (HttpStatusCode.OK, good, null);
            await api.Download(new ReleaseAsset("a.zip", url, 0, Sha(good)), Path.Combine(dir, "a.zip"), 1000, null, CancellationToken.None);
        }

        [Fact]
        public async Task ReleasesAreAskedWithTheLastETagAndADigestPerAsset()
        {
            var fake = new FakeGitHub();
            const string list = "https://api.example/repos/o/r/releases?per_page=30";
            var json = """
                [{"tag_name":"v2","name":"Two","draft":false,"prerelease":false,"published_at":"2026-11-25T09:14:08Z",
                  "assets":[{"name":"Mod_2.zip","size":4,"digest":"sha256:4b21e3b1eb61b3d2587eb6d2586145756f155ad9a4feeb8b18cfd6feda8b3df3","browser_download_url":"https://github.com/o/r/releases/download/v2/Mod_2.zip"}]},
                 {"tag_name":"draft","draft":true,"assets":[]},
                 {"tag_name":"v1","prerelease":false,"published_at":"2026-04-01T07:43:09Z","assets":[{"name":"Mod_1.zip","size":4,"browser_download_url":"https://github.com/o/r/releases/download/v1/Mod_1.zip"}]}]
                """;
            fake.Answers[list] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(json), "\"abc\"");
            var api = new GitHubApi(new HttpClient(fake), Path.Combine(dir, "cache"), () => null, _ => { }, "https://api.example");
            var first = await api.Releases(new GitHubRepo("o", "r"), CancellationToken.None);
            Assert.Equal(["v2", "v1"], first.Select(r => r.Tag));
            Assert.Equal("4b21e3b1eb61b3d2587eb6d2586145756f155ad9a4feeb8b18cfd6feda8b3df3", first[0].Assets[0].Sha256);
            Assert.Null(first[1].Assets[0].Sha256);
            var second = await api.Releases(new GitHubRepo("o", "r"), CancellationToken.None);
            Assert.Equal("\"abc\"", fake.Requests[1].Headers.GetValues("If-None-Match").Single());
            Assert.Equal(first.Select(r => r.Tag), second.Select(r => r.Tag));
        }

        // ----- Kept versions, swaps, the history -----

        string ModFolderWith(string name, params (string Path, string Text)[] files)
        {
            var folder = Path.Combine(dir, "mods", "Local", name);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            foreach (var (p, text) in files)
            {
                var f = Path.Combine(folder, p);
                Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                File.WriteAllText(f, text);
            }
            return folder;
        }

        [Fact]
        public void TheLastThreeCopiesAreKept()
        {
            var versions = new ModVersions(dir);
            var mod = new InstalledMod { Key = "Local/M" };
            var shas = new List<string>();
            for (int v = 1; v <= 5; v++)
            {
                var folder = ModFolderWith("M", ("mod_info.yaml", $"version: 1.{v}\n"), ("M.dll", "code " + v));
                (mod.Version, mod.Installed) = ($"1.{v}", "2026-12-0" + v + "T00:00:00Z");
                versions.KeepCurrent(mod, folder);
                shas.Add(mod.Kept[0].Sha256);
            }
            Assert.Equal(["1.5", "1.4", "1.3"], mod.Kept.Select(k => k.Version));
            Assert.Equal(3, Directory.GetFiles(versions.FolderOf("Local/M"), "*.zip").Length);
            Assert.False(File.Exists(versions.ZipOf("Local/M", shas[0])));
            Assert.True(File.Exists(versions.ZipOf("Local/M", shas[4])));
            // The same copy again: kept once, moved first.
            versions.Rotate(mod, mod.Kept[2]);
            Assert.Equal(["1.3", "1.5", "1.4"], mod.Kept.Select(k => k.Version));
            // Outside the mods folder: the game never loads them.
            Assert.DoesNotContain(Path.Combine(dir, "mods"), versions.Root);
        }

        [Theory]
        [InlineData(0, "1.4,1.2,1.1")]
        [InlineData(1, "1.4,1.3,1.1")]
        [InlineData(2, "1.4,1.3,1.2")]
        public void ARollBackDropsNoOtherKeptCopy(int to, string left)
        {
            var versions = new ModVersions(dir);
            var mod = new InstalledMod { Key = "Local/M" };
            string At(int v)
            {
                mod.Version = "1." + v;
                return ModFolderWith("M", ("mod_info.yaml", $"version: 1.{v}\n"), ("M.dll", "code " + v));
            }
            for (int v = 1; v <= 3; v++) versions.KeepCurrent(mod, At(v));
            var folder = At(4);
            // One that fails (a zip that can't be read) leaves every zip.
            var zip = versions.ZipOf("Local/M", mod.Kept[to].Sha256);
            var bytes = File.ReadAllBytes(zip);
            File.WriteAllText(zip, "no zip");
            var before = mod.Kept.ToList();
            Assert.NotNull(versions.SwapKept(mod, folder, mod.Kept[to]));
            Assert.All(before, k => Assert.True(File.Exists(versions.ZipOf("Local/M", k.Sha256))));
            File.WriteAllBytes(zip, bytes);
            mod.Kept.Clear();
            mod.Kept.AddRange(before);

            Assert.Null(versions.SwapKept(mod, folder, mod.Kept[to]));
            Assert.Equal("code " + (3 - to), File.ReadAllText(Path.Combine(folder, "M.dll")));
            Assert.Equal(left.Split(','), mod.Kept.Select(k => k.Version));
            Assert.All(mod.Kept, k => Assert.True(File.Exists(versions.ZipOf("Local/M", k.Sha256))));
            Assert.Equal(3, Directory.GetFiles(versions.FolderOf("Local/M"), "*.zip").Length);
        }

        [Fact]
        public void AKeptCopyIsDeletedWithItsEntry()
        {
            var versions = new ModVersions(dir);
            var mod = new InstalledMod { Key = "Local/M", Version = "1.4" };
            for (int v = 1; v <= 3; v++)
            {
                mod.Version = "1." + v;
                versions.KeepCurrent(mod, ModFolderWith("M", ("M.dll", "code " + v)));
            }
            ModHistory.Put(versions.RecordsPath, mod);
            var gone = mod.Kept[1].Sha256;
            Assert.Null(versions.DeleteKept("Local/M", gone));
            Assert.False(File.Exists(versions.ZipOf("Local/M", gone)));
            Assert.Equal(["1.3", "1.1"], ModHistory.Read(versions.RecordsPath)["Local/M"].Kept.Select(k => k.Version));
            // A zip deleted by hand: its entry goes too.
            var byHand = mod.Kept[2].Sha256;
            File.Delete(versions.ZipOf("Local/M", byHand));
            Assert.Null(versions.DeleteKept("Local/M", byHand));
            Assert.Equal(["1.3"], ModHistory.Read(versions.RecordsPath)["Local/M"].Kept.Select(k => k.Version));
        }

        [Fact]
        public void AModsLogsDontMakeAnotherKeptCopy()
        {
            var versions = new ModVersions(dir);
            var mod = new InstalledMod { Key = "Local/M" };
            foreach (var log in new[] { "one", "two", "three" })
                versions.KeepCurrent(mod, ModFolderWith("M", ("mod_info.yaml", "version: 1.1\n"), ("M.dll", "code"), ("config.json", "{}"), ("M.log", log), ("logs/a.txt", log), ("Log.txt", log)));
            var kept = Assert.Single(mod.Kept);
            var zip = Assert.Single(Directory.GetFiles(versions.FolderOf("Local/M"), "*.zip"));
            Assert.Equal(kept.Sha256, OniMoono.Mods.ModRecords.ContentHash(zip));
            using (var z = System.IO.Compression.ZipFile.OpenRead(zip))
                Assert.Equal(["M.dll", "config.json", "mod_info.yaml"], z.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
            // A changed setting or DLL is another copy.
            versions.KeepCurrent(mod, ModFolderWith("M", ("mod_info.yaml", "version: 1.1\n"), ("M.dll", "code"), ("config.json", "{ }")));
            versions.KeepCurrent(mod, ModFolderWith("M", ("mod_info.yaml", "version: 1.1\n"), ("M.dll", "code 2"), ("config.json", "{ }")));
            Assert.Equal(3, mod.Kept.Count);
            // What the game loads is never a log.
            Assert.False(ModVersions.IsLog("logs/M.dll"));
            Assert.False(ModVersions.IsLog("strings/logs/a.txt"));
            Assert.False(ModVersions.IsLog("changelog.txt"));
        }

        [Fact]
        public void ASwapCarriesOverConfigFilesButNoOldCode()
        {
            var folder = ModFolderWith("M", ("mod.yaml", "staticID: m\n"), ("mod_info.yaml", "version: 1\n"), ("Old.dll", "old"), ("config.json", "{\"mine\":1}"),
                ("Settings/user.yaml", "a: 1"), ("strings/old.po", "x"), ("archived_versions/v/Old.dll", "o"), ("shared.txt", "old text"));
            var zip = Zip("new.zip", ("M/mod.yaml", "staticID: m\n"), ("M/mod_info.yaml", "version: 2\n"), ("M/New.dll", "new"), ("M/shared.txt", "new text"));
            Assert.Null(ModVersions.Swap(folder, zip, "M/", carryOver: true));
            var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(["New.dll", "Settings/user.yaml", "config.json", "mod.yaml", "mod_info.yaml", "shared.txt"], files);
            Assert.Equal("new text", File.ReadAllText(Path.Combine(folder, "shared.txt")));
            Assert.Equal("{\"mine\":1}", File.ReadAllText(Path.Combine(folder, "config.json")));
            Assert.False(Directory.Exists(folder + ".moono-new"));
            Assert.False(Directory.Exists(folder + ".moono-old"));
            // Without carry-over (the game's own reinstall): the new copy whole.
            Assert.Null(ModVersions.Swap(folder, zip, "M/", carryOver: false));
            Assert.False(File.Exists(Path.Combine(folder, "config.json")));
        }

        [Fact]
        public void AFailedSwapLeavesTheCurrentCopy()
        {
            var folder = ModFolderWith("M", ("mod.yaml", "staticID: m\n"), ("M.dll", "current"));
            var evil = Zip("evil2.zip", ("M/mod.yaml", "x"), ("M/../../x.dll", "y"));
            Assert.NotNull(ModVersions.Swap(folder, evil, "M/", carryOver: true));
            Assert.Equal("current", File.ReadAllText(Path.Combine(folder, "M.dll")));
            Assert.False(Directory.Exists(folder + ".moono-new"));
        }

        [Fact]
        public void TheHistoryAndTheWorkshopRecordsShareTheFileWithoutLosingEachOther()
        {
            var path = OniMoono.Mods.ModRecords.PathIn(dir);
            OniMoono.Mods.ModRecords.Write(path, new Dictionary<ulong, OniMoono.Mods.ModRecord>
            {
                [5] = new() { Id = 5, File = 6, Updated = 7, Sha256 = new string('a', 64), Written = "w" },
            });
            ModHistory.Update(path, "Local/M", m =>
            {
                (m.Version, m.Source, m.MinBuild, m.Installed) = ("1.6.0", InstalledMod.FromGitHub, 763796, "2026-12-04T00:00:00Z");
                m.GitHub = new GitHubOrigin { Repo = "o/r", Asset = "mod", Tag = "v1", StaticId = "m" };
                m.Kept.Add(new KeptVersion { Sha256 = new string('b', 64), Version = "1.5.2", Installed = "2026-11-20T00:00:00Z" });
            });
            Assert.Equal(7u, OniMoono.Mods.ModRecords.Read(path)[5].Updated);
            OniMoono.Mods.ModRecords.Write(path, OniMoono.Mods.ModRecords.Read(path));
            var back = ModHistory.Read(path)["Local/M"];
            Assert.Equal(("1.6.0", "github", 763796L, "o/r", "1.5.2"), (back.Version, back.Source, back.MinBuild, back.GitHub!.Repo, back.Kept.Single().Version));
            Assert.Single(OniMoono.Mods.ModRecords.Read(path));
        }

        [Fact]
        public void AnAddedModGoesIntoModsJsonOffWithTheGamesStamp()
        {
            var settings = Path.Combine(dir, "game");
            Directory.CreateDirectory(Path.Combine(settings, "mods"));
            File.WriteAllText(ModsFile.PathIn(settings), """{"version":1,"mods":[]}""");
            ModVersions.AddToModsFile(settings, "AkisSnowThings", "Snow", "AkisSnowThings");
            ModVersions.AddToModsFile(settings, "AkisSnowThings", "Snow", "AkisSnowThings");
            var entry = Assert.Single(ModsFile.Read(ModsFile.PathIn(settings), out _)!.Entries);
            Assert.Equal((ModsFile.Local, "AkisSnowThings", "AkisSnowThings", 1), (entry.Platform, entry.Id, entry.StaticId, entry.Status));
            Assert.Equal(OniMoono.Engine.MonoStringHash.Compute("AkisSnowThings"), entry.Version);
            Assert.False(entry.OnFor(""));
            Assert.False(entry.OnFor("EXPANSION1_ID"));
        }
    }

    static class TestExtensions
    {
        public static T Also<T>(this T value, Action<T> act)
        {
            act(value);
            return value;
        }
    }
}
