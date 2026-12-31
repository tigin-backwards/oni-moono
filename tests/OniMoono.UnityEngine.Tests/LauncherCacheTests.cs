#nullable enable
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// The launcher's kept copies of what it downloads: a damaged one (the disk was full, the
    /// launcher closed while writing) is fetched again, and one that can't be kept is still used.
    public sealed class LauncherCacheTests : IDisposable
    {
        const uint Build = 766087;
        const string Catalog = """{"format":2,"cols":{"id":["1"],"title":["A"],"creatorName":["Ann"],"creatorId":["76561198000000001"],"analysis":[{"level":4,"reviewed":true}]}}""";

        readonly string dir = Directory.CreateTempSubdirectory("launcher-cache-").FullName;

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("ONI_ONIMAXXING_CATALOG", null);
            Directory.Delete(dir, true);
        }

        /// The catalog read with `kept` as its kept copy and `answer` as onimaxxing's.
        async Task<ModCatalog> Load(string? kept, string? answer, TimeSpan age = default)
        {
            var cache = Onimaxxing.CachePath(dir, Build);
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            if (kept != null)
            {
                File.WriteAllText(cache, kept);
                File.SetLastWriteTimeUtc(cache, DateTime.UtcNow - age);
            }
            var served = Path.Combine(dir, "served.json");
            if (answer != null) File.WriteAllText(served, answer);
            Environment.SetEnvironmentVariable("ONI_ONIMAXXING_CATALOG", served);
            return await Onimaxxing.Load(dir, Build, _ => { });
        }

        [Theory]
        [InlineData("")]
        [InlineData("half")]
        [InlineData("[1]")]
        public async Task ADamagedCatalogIsFetchedAgain(string kept)
        {
            Assert.Single((await Load(kept == "half" ? Catalog[..60] : kept, Catalog)).Reviews);
            Assert.Equal(Catalog, File.ReadAllText(Onimaxxing.CachePath(dir, Build)));
        }

        [Fact]
        public async Task ACatalogThatCantBeKeptIsStillUsed()
        {
            // (A folder in the file's place: nothing can be written there.)
            Directory.CreateDirectory(Onimaxxing.CachePath(dir, Build));
            Assert.Single((await Load(null, Catalog)).Reviews);
        }

        [Fact]
        public async Task ADamagedAnswerKeepsTheKeptCatalog()
        {
            Assert.Single((await Load(Catalog, "<html>Blocked by your network</html>", TimeSpan.FromDays(2))).Reviews);
            Assert.Equal(Catalog, File.ReadAllText(Onimaxxing.CachePath(dir, Build)));
        }

        /// With no network, one ask: ten took 100 seconds where nothing answers.
        [Fact]
        public async Task AnUnreachableSiteIsAskedOnce()
        {
            var older = Onimaxxing.CachePath(dir, Onimaxxing.Builds[3]);
            Directory.CreateDirectory(Path.GetDirectoryName(older)!);
            File.WriteAllText(older, Catalog);
            File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddDays(-9));
            int asked = 0;
            var catalog = await Onimaxxing.Load(dir, Build, _ => { }, _ => { asked++; throw new HttpRequestException("no route"); });
            Assert.Equal(1, asked);
            Assert.Single(catalog.Reviews);
        }

        /// A build it has no catalog for (404) reads the one before.
        [Fact]
        public async Task AMissingCatalogReadsTheOneBefore()
        {
            int asked = 0;
            var catalog = await Onimaxxing.Load(dir, Build, _ => { }, _ => ++asked < 3 ? throw new HttpRequestException("404", null, HttpStatusCode.NotFound) : Task.FromResult(Catalog));
            Assert.Equal(3, asked);
            Assert.Single(catalog.Reviews);
        }

        static string? Decode(byte[] b) => Encoding.UTF8.GetString(b) is "picture" ? "picture" : null;
        static readonly DateTime Long = DateTime.UtcNow.AddDays(-30);

        [Fact]
        public async Task ADamagedPreviewIsFetchedAgain()
        {
            var cache = Path.Combine(dir, "previews", "1.img");
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            File.WriteAllText(cache, "pict");
            Assert.Equal("picture", await PreviewFile.Load(cache, Long, () => Task.FromResult("picture"u8.ToArray()), Decode));
            Assert.Equal("picture", File.ReadAllText(cache));
            // Kept: not fetched again.
            Assert.Equal("picture", await PreviewFile.Load(cache, Long, null, Decode));
        }

        [Fact]
        public async Task APreviewThatCantBeKeptStillShows()
        {
            var cache = Path.Combine(dir, "previews", "1.img");
            Directory.CreateDirectory(cache);
            Assert.Equal("picture", await PreviewFile.Load(cache, null, () => Task.FromResult("picture"u8.ToArray()), Decode));
        }

        [Fact]
        public async Task AnAnswerThatIsNoPictureIsntKept()
        {
            var cache = Path.Combine(dir, "previews", "1.img");
            Assert.Null(await PreviewFile.Load(cache, Long, () => Task.FromResult("<html>"u8.ToArray()), Decode));
            Assert.False(File.Exists(cache));
        }
    }
}
