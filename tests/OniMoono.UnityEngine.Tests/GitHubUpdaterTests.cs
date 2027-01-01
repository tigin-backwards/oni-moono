#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OniMoono.Host;
using OniMoono.Host.Install;
using Xunit;

namespace OniMoono.Tests
{
    /// The GitHub install's updater (src/OniMoono.Host/Install/GitHubSource.cs, UpdaterService,
    /// InstallCommand) against a local release server: GitHub's releases/latest and download
    /// redirects, and an asset host that answers Range requests (or not, as GitHub's could),
    /// serving zips laid out as scripts/release.sh writes them.
    public sealed class GitHubUpdaterTests : IDisposable
    {
        const string Platform = "linux-x64";
        const long Build = 766087;
        readonly string dir = Path.Combine(Path.GetTempPath(), "oni-moono-github-" + Guid.NewGuid().ToString("N"));
        readonly List<string> log = new();
        readonly ReleaseServer server = new();
        string Root => Path.Combine(dir, "github");
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        public GitHubUpdaterTests() => Directory.CreateDirectory(dir);

        public void Dispose()
        {
            server.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        VersionedInstall Install() => new(Root, Platform, log.Add);
        GitHubSource Source() => new(Install(), Platform, log.Add, server.Endpoints);

        /// A release's files (paths in its oni-moono folder): a player of `files` files, each
        /// 20 KB of noise seeded by its name and `changed`'s marks.
        static Dictionary<string, byte[]> Files(int files, params string[] changed)
        {
            var all = new Dictionary<string, byte[]> { ["setup.sh"] = Encoding.UTF8.GetBytes("#!/bin/sh\necho setup\n"), ["README.md"] = Encoding.UTF8.GetBytes("readme") };
            all["player/" + VersionedInstall.EntryFileInPlayer] = Encoding.UTF8.GetBytes("#!/bin/sh\necho player\n");
            for (int i = 0; i < files; i++)
            {
                var name = $"player/lib{i:D2}.dll";
                var bytes = new byte[20 << 10];
                new Random(name.GetHashCode(StringComparison.Ordinal) ^ (changed.Contains(name) ? 7 : 0)).NextBytes(bytes);
                // Half of it compresses, as real files do.
                Array.Clear(bytes, 0, bytes.Length / 2);
                all[name] = bytes;
            }
            return all;
        }

        /// The player installed at `version` must hold exactly `files`' player files.
        void AssertInstalled(string version, Dictionary<string, byte[]> files)
        {
            var folder = Path.Combine(Root, "player", version);
            Assert.True(Directory.Exists(folder), string.Join("\n", log));
            foreach (var (path, bytes) in files.Where(f => f.Key.StartsWith("player/", StringComparison.Ordinal)))
                Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(folder, path["player/".Length..])));
            Assert.Contains("minimumSupportedBuild: 763796", File.ReadAllText(Path.Combine(folder, "mod_info.yaml")));
            Assert.True(File.Exists(Path.Combine(folder, "SHA256SUMS")));
            Assert.Empty(Directory.GetDirectories(Path.Combine(Root, "player"), ".incoming-*"));
            if (!OperatingSystem.IsWindows())
                Assert.True((File.GetUnixFileMode(Path.Combine(folder, VersionedInstall.EntryFileInPlayer)) & UnixFileMode.UserExecute) != 0);
        }

        [Fact]
        public void ADeltaFetchesOnlyTheChangedEntries()
        {
            var v1 = Files(30);
            server.Add("2026.12.04.01", v1);
            using (var s = Source()) s.Install(s.Release("2026.12.04.01", Ct), Ct);
            AssertInstalled("2026.12.04.01", v1);

            var v2 = Files(30, "player/lib07.dll");
            server.Add("2026.12.05.01", v2);
            server.Requests.Clear();
            using (var s = Source()) s.Install(s.Release("2026.12.05.01", Ct), Ct);
            AssertInstalled("2026.12.05.01", v2);

            // The probe, the zip's end (its central directory) and the one changed entry, by
            // explicit ranges: nothing else of the zip.
            var zip = server.Zip("2026.12.05.01");
            var ranges = server.Requests.Where(r => r.Path.StartsWith("/assets/", StringComparison.Ordinal) && r.Path.EndsWith(".zip", StringComparison.Ordinal)).Select(r => r.Range).ToList();
            Assert.All(ranges, r => Assert.NotNull(r));
            var entry = zip.Entries["oni-moono/player/lib07.dll"];
            Assert.Contains((entry.Offset, entry.End - 1), ranges.Select(r => r!.Value));
            long fetched = ranges.Sum(r => r!.Value.To - r.Value.From + 1);
            long tail = Math.Min(zip.Bytes.Length, 64 << 10);
            Assert.Equal(1 + tail + (entry.End - entry.Offset), fetched);
            Assert.Contains(log, l => l.Contains("30 of 31 files copied from installed versions, 1 fetched", StringComparison.Ordinal));
        }

        [Fact]
        public void A200ToARangeFallsBackToTheWholeZip()
        {
            var v1 = Files(10);
            server.Add("2026.12.04.01", v1);
            server.Ranges = false;
            using (var s = Source()) s.Install(s.Release("2026.12.04.01", Ct), Ct);
            AssertInstalled("2026.12.04.01", v1);
            Assert.Contains(log, l => l.Contains("the whole zip instead of ranges: a range request answered 200", StringComparison.Ordinal));
        }

        [Fact]
        public void AMalformedDirectoryFallsBackToTheWholeZip()
        {
            var v1 = Files(10);
            server.Add("2026.12.04.01", v1, damageDirectory: true);
            using (var s = Source())
            {
                var e = Assert.Throws<UpdateException>(() => s.Install(s.Release("2026.12.04.01", Ct), Ct));
                // The whole zip then fails its digest: the directory was changed in it.
                Assert.Equal(UpdateFailure.Damaged, e.Kind);
            }
            Assert.Contains(log, l => l.Contains("the whole zip instead of ranges", StringComparison.Ordinal));
            Assert.False(Directory.Exists(Path.Combine(Root, "player", "2026.12.04.01")));
        }

        [Fact]
        public void OneHashMismatchInstallsNothing()
        {
            var v1 = Files(10);
            server.Add("2026.12.04.01", v1, tamper: "player/lib03.dll");
            using var s = Source();
            var e = Assert.Throws<UpdateException>(() => s.Install(s.Release("2026.12.04.01", Ct), Ct));
            Assert.Equal(UpdateFailure.Damaged, e.Kind);
            Assert.Contains("player/lib03.dll doesn't match the manifest", e.Message);
            Assert.Empty(Directory.GetDirectories(Path.Combine(Root, "player")));
        }

        /// The zip's answer breaks off in a file's data: GitHub's connection, not "something else".
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AnAnswerThatBreaksOffIsUnreachable(bool ranges)
        {
            server.Add("2026.12.04.01", Files(10));
            server.Ranges = ranges;
            server.StopAfter = 40_000;
            if (ranges) server.StopFrom = 2; // the size and the directory; then the files
            using var s = Source();
            var e = Assert.Throws<UpdateException>(() => s.Install(s.Release("2026.12.04.01", Ct), Ct));
            Assert.Equal(UpdateFailure.Unreachable, e.Kind);
            Assert.Empty(Directory.GetDirectories(Path.Combine(Root, "player")));
        }

        /// The zip's answer stays open and silent: Cancel ends it at once.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ASilentAnswerCanBeCanceled(bool ranges)
        {
            server.Add("2026.12.04.01", Files(10));
            server.Ranges = ranges;
            server.StopAfter = 40_000;
            if (ranges) server.StopFrom = 2; // the size and the directory; then the files
            server.Hangs = true;
            using var s = Source();
            var release = s.Release("2026.12.04.01", Ct);
            using var cancel = new CancellationTokenSource();
            var install = Task.Run(() => s.Install(release, cancel.Token), Ct);
            for (int i = 0; i < 200 && s.Progress.Done < (ranges ? server.Zip("2026.12.04.01").Bytes.Length + 20_000 : 20_000); i++) await Task.Delay(50, Ct);
            await cancel.CancelAsync();
            Assert.Same(install, await Task.WhenAny(install, Task.Delay(10_000, Ct)));
            var e = await Assert.ThrowsAsync<UpdateException>(() => install);
            Assert.Equal(UpdateFailure.Canceled, e.Kind);
        }

        /// ... and ends by itself after Stall, in the small files before the zip too.
        [Theory]
        [InlineData("zip")]
        [InlineData("manifest")]
        public async Task ASilentAnswerEndsByItself(string silent)
        {
            server.Add("2026.12.04.01", Files(10));
            server.StopAfter = silent == "zip" ? 40_000 : -1;
            server.StopFrom = 2;
            server.Hangs = true;
            using var s = new GitHubSource(Install(), Platform, log.Add, server.Endpoints) { Stall = TimeSpan.FromSeconds(1) };
            var release = s.Release("2026.12.04.01", Ct);
            server.SilentManifest = silent == "manifest";
            var install = Task.Run(() => s.Install(release, Ct), Ct);
            Assert.Same(install, await Task.WhenAny(install, Task.Delay(20_000, Ct)));
            var e = await Assert.ThrowsAsync<UpdateException>(() => install);
            Assert.Equal(UpdateFailure.Unreachable, e.Kind);
            Assert.Contains("no data from GitHub", e.Message);
        }

        [Fact]
        public void ARedirectToAnotherHostIsRefused()
        {
            server.Add("2026.12.04.01", Files(3));
            server.AssetHost = "http://localhost.invalid:1/assets";
            using var s = Source();
            var e = Assert.Throws<UpdateException>(() => s.Release("2026.12.04.01", Ct));
            Assert.Equal(UpdateFailure.Refused, e.Kind);
            Assert.Contains("not GitHub's asset host", e.Message);
        }

        [Fact]
        public void ABadTagFormIsRefused()
        {
            server.Latest = "2026.12.04.01-evil";
            using var s = Source();
            var e = Assert.Throws<UpdateException>(() => s.ResolveLatest(Ct));
            Assert.Equal(UpdateFailure.Refused, e.Kind);
            server.Latest = "2026.12.04.01";
            Assert.Equal("2026.12.04.01", s.ResolveLatest(Ct));
            // A version name that is no release's is refused before any request.
            Assert.Equal(UpdateFailure.Refused, Assert.Throws<UpdateException>(() => s.Release("../2026.12.04.01", Ct)).Kind);
        }

        /// The updater's job to its end.
        static JsonObject Finish(UpdaterService updater, JsonObject started)
        {
            Assert.True((bool)started["ok"]!, started.ToJsonString());
            var until = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < until)
            {
                var status = updater.Status();
                if ((string?)status["phase"] != "running") return status;
                Thread.Sleep(20);
            }
            throw new TimeoutException();
        }

        UpdaterService Updater(string running) => new(Install(), Build, running, log.Add, server.Endpoints, platform: Platform);

        [Fact]
        public void UpdateInstallsLatestUnpinsAndSwitches()
        {
            server.Add("2026.12.04.01", Files(5));
            using (var s = Source()) s.Install(s.Release("2026.12.04.01", Ct), Ct);
            server.Add("2026.12.05.01", Files(5, "player/lib01.dll"));
            server.Latest = "2026.12.05.01";
            Install().WriteState("pin", "2026.12.04.01");
            var updater = Updater("2026.12.04.01");
            var status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "update" }));
            Assert.Equal("done", (string?)status["phase"]);
            Assert.Equal("2026.12.05.01", updater.SwitchTo);
            Assert.Null(Install().ReadState("pin"));
            // A state that can't be written (a full disk): this version plays on.
            Directory.CreateDirectory(Path.Combine(Root, "state", "current.tmp"));
            Assert.Null(updater.StartAfterLauncher());
            Assert.False(updater.RestartInto());
            Assert.Null(Install().ReadState("switch"));
            Directory.Delete(Path.Combine(Root, "state", "current.tmp"));
            Assert.True(updater.RestartInto());
            Assert.Equal("2026.12.05.01", Install().ReadState("switch"));
            Assert.Equal("2026.12.05.01", Install().ReadState("current"));
        }

        /// The launcher's Play after a finished job: state/current names the version and the
        /// install's entry point is what Play starts; nothing before a job finished, or when it
        /// leaves the running version playing.
        [Fact]
        public void PlayAfterALauncherSwitchStartsTheEntryPoint()
        {
            server.Add("2026.12.04.01", Files(5));
            server.Add("2026.12.05.01", Files(5, "player/lib02.dll"));
            using (var s = Source()) s.Install(s.Release("2026.12.05.01", Ct), Ct);
            var updater = Updater("2026.12.05.01");
            Assert.Null(updater.StartAfterLauncher());
            Finish(updater, updater.Handle(new JsonObject { ["op"] = "use-version", ["version"] = "latest" }));
            Assert.Null(updater.StartAfterLauncher());
            Finish(updater, updater.Handle(new JsonObject { ["op"] = "use-version", ["version"] = "2026.12.04.01" }));
            Assert.Equal(Entry.PathIn(Root), updater.StartAfterLauncher());
            Assert.Equal("2026.12.04.01", Install().ReadState("current"));
            Assert.Equal("2026.12.04.01", Install().ReadState("pin"));
            Assert.Null(Install().ReadState("switch"));
        }

        [Fact]
        public void LatestNotNewerInstallsNothing()
        {
            server.Add("2026.12.04.01", Files(5));
            server.Latest = "2026.12.04.01";
            var updater = Updater("2026.12.05.01");
            var status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "update" }));
            Assert.Equal(("failed", "Refused"), ((string?)status["phase"], (string?)status["failure"]));
            Assert.Null(updater.SwitchTo);
            Assert.False(Directory.Exists(Path.Combine(Root, "player")));
        }

        [Fact]
        public void AReleaseForAnotherGameBuildIsRefused()
        {
            server.Add("2026.12.20.01", Files(5), minimumBuild: Build + 1);
            server.Latest = "2026.12.20.01";
            var updater = Updater("2026.12.05.01");
            var status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "update" }));
            Assert.Equal(("failed", "Refused"), ((string?)status["phase"], (string?)status["failure"]));
            Assert.Contains("for game build 766088", (string?)status["message"]);
            // A switch to it too.
            status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "use-version", ["version"] = "2026.12.20.01" }));
            Assert.Equal(("failed", "Refused"), ((string?)status["phase"], (string?)status["failure"]));
            Assert.False(Directory.Exists(Path.Combine(Root, "player", "2026.12.20.01")));
        }

        [Fact]
        public void UseVersionPinsAnOlderVersionAndLatestUnpins()
        {
            server.Add("2026.12.04.01", Files(5));
            server.Add("2026.12.05.01", Files(5, "player/lib02.dll"));
            using (var s = Source()) s.Install(s.Release("2026.12.05.01", Ct), Ct);
            var updater = Updater("2026.12.05.01");
            // A bad name is refused at once, with nothing started.
            var bad = updater.Handle(new JsonObject { ["op"] = "use-version", ["version"] = "../../x" });
            Assert.Equal((false, "bad-version"), ((bool)bad["ok"]!, (string?)bad["error"]));
            var status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "use-version", ["version"] = "2026.12.04.01" }));
            Assert.Equal("done", (string?)status["phase"]);
            Assert.Equal("2026.12.04.01", Install().ReadState("pin"));
            Assert.True(Directory.Exists(Path.Combine(Root, "player", "2026.12.04.01")));
            status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "use-version", ["version"] = "latest" }));
            Assert.Equal(("done", "2026.12.05.01"), ((string?)status["phase"], updater.SwitchTo));
            Assert.Null(Install().ReadState("pin"));
            // Switching to the newest for the build by name doesn't pin it.
            Finish(updater, updater.Handle(new JsonObject { ["op"] = "use-version", ["version"] = "2026.12.05.01" }));
            Assert.Null(Install().ReadState("pin"));
        }

        /// While a custom game data folder is set (#210), a switch to a version older than the
        /// setting (DataFolderGate.LastWithout or before) is refused before its archive is
        /// downloaded, an installed one too; its row is grayed and says why. A version switched to
        /// before the folder was set doesn't start. Back to Default, it can be used.
        [Fact]
        public void ACustomDataFolderRefusesVersionsOlderThanTheSetting()
        {
            const string old = DataFolderGate.LastWithout, newer = "2026.12.16.01", now = "2026.12.17.01";
            server.Add(old, Files(5));
            server.Add(newer, Files(5, "player/lib02.dll"));
            server.Add(now, Files(5, "player/lib03.dll"));
            using (var s = Source()) s.Install(s.Release(now, Ct), Ct);
            string? custom = Path.Combine(dir, "data");
            var updater = new UpdaterService(Install(), Build, now, log.Add, server.Endpoints, platform: Platform, dataFolder: () => custom);

            var status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "use-version", ["version"] = old }));
            Assert.Equal(("failed", "DataFolder"), ((string?)status["phase"], (string?)status["failure"]));
            Assert.Contains("predates the game data folder setting", (string?)status["message"]);
            Assert.False(Directory.Exists(Path.Combine(Root, "player", old)));
            Assert.Null(Install().ReadState("pin"));
            // A newer version is used as before.
            status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "use-version", ["version"] = newer }));
            Assert.Equal("done", (string?)status["phase"]);

            // The rows: the older release is grayed with its reason, by its version alone.
            static MoonoRelease Release(string version) => new("v" + version, version, false, "https://example.invalid/" + version, "",
                [("moono-release.json", 1), ($"oni-moono-{version}-{Platform}.zip", 46_000_000)], "2026-12-13T16:00:00Z");
            MoonoRelease[] listed = [Release(now), Release(newer), Release(old), Release("2026.12.10.01")];
            var rows = VersionRows.Rows(updater.Status(), null, listed, Platform);
            Assert.Equal(["", "", "data-folder", "data-folder"], rows.Select(r => r[7]).ToArray());
            Assert.Equal(["1", "1", "0", "0"], rows.Select(r => r[5]).ToArray());

            // Back to Default: the same switch installs it.
            custom = null;
            Assert.All(VersionRows.Rows(updater.Status(), null, listed, Platform), r => Assert.Equal("", r[7]));
            status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "use-version", ["version"] = old }));
            Assert.Equal("done", (string?)status["phase"]);
            Assert.Equal(old, Install().ReadState("pin"));
            // A folder set after the switch, before Play: it doesn't start.
            custom = Path.Combine(dir, "data");
            Assert.Null(updater.StartAfterLauncher());
            Assert.False(updater.RestartInto());
            Assert.Null(Install().ReadState("switch"));
            Assert.Contains(log, l => l.Contains($"Moono {old} predates the game data folder setting") && l.Contains("doesn't start"));
            // The installed one is grayed too; back to latest is not refused.
            Assert.Equal("data-folder", VersionRows.Rows(updater.Status(), null, listed, Platform).Single(r => r[0] == old)[7]);
            status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "use-version", ["version"] = "latest" }));
            Assert.Equal(("done", now), ((string?)status["phase"], updater.SwitchTo));
        }

        [Fact]
        public void PruneKeepsCurrentPreviousPinAndLatest()
        {
            var install = Install();
            foreach (var v in new[] { "2026.12.01.01", "2026.12.02.01", "2026.12.03.01", "2026.12.04.01", "2026.12.05.01" })
            {
                var folder = Path.Combine(Root, "player", v);
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "mod_info.yaml"), $"minimumSupportedBuild: 763796\nAPIVersion: 2\nversion: \"{v}\"\n");
                File.WriteAllText(Path.Combine(folder, VersionedInstall.EntryFileInPlayer), "x");
            }
            install.WriteState("pin", "2026.12.02.01");
            var kept = install.Kept("2026.12.02.01", Build, new HashSet<string>());
            // Current (the pin), previous (the newest other) and the newest for the build: three.
            Assert.Equal(new[] { "2026.12.02.01", "2026.12.05.01" }, kept.Order().ToArray());
            install.WriteState("pin", null);
            Assert.Equal(new[] { "2026.12.04.01", "2026.12.05.01" }, install.Kept("2026.12.05.01", Build, new HashSet<string>()).Order().ToArray());
            install.WriteState("pin", "2026.12.01.01");
            Assert.Equal(new[] { "2026.12.01.01", "2026.12.03.01", "2026.12.05.01" }, install.Kept("2026.12.03.01", Build, new HashSet<string>()).Order().ToArray());
            install.Prune("2026.12.03.01", Build, new HashSet<string>());
            Assert.Equal(new[] { "2026.12.01.01", "2026.12.03.01", "2026.12.05.01" }, Directory.GetDirectories(Path.Combine(Root, "player")).Select(Path.GetFileName).Order().ToArray());
        }

        [Fact]
        public void InstallCommandMakesAGitHubInstallFromTheRelease()
        {
            var files = Files(5);
            server.Add("2026.12.05.01", files);
            // The release as extracted: its oni-moono folder.
            var release = Path.Combine(dir, "download", "oni-moono");
            foreach (var (path, bytes) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(release, path))!);
                File.WriteAllBytes(Path.Combine(release, path), bytes);
            }
            var said = new List<string>();
            int code = InstallCommand.Run(Root, "2026.12.05.01", Path.Combine(release, "player"), Platform, server.Endpoints, said.Add, said.Add);
            Assert.True(code == 0, string.Join("\n", said));
            AssertInstalled("2026.12.05.01", files);
            Assert.Equal(VersionedStart.GitHubOrigin, Install().ReadState("origin"));
            Assert.Equal("2026.12.05.01", Install().ReadState("current"));
            Assert.Equal("entry: " + Entry.PathIn(Path.GetFullPath(Root)), said[^1]);
            // Nothing is downloaded but moono-release.json and the manifest.
            Assert.DoesNotContain(server.Requests, r => r.Path.EndsWith(".zip", StringComparison.Ordinal));
            // A changed file of the release installs nothing.
            File.WriteAllText(Path.Combine(release, "player", "lib01.dll"), "changed");
            Directory.Delete(Path.Combine(Root, "player", "2026.12.05.01"), true);
            Assert.Equal(1, InstallCommand.Run(Root, "2026.12.05.01", Path.Combine(release, "player"), Platform, server.Endpoints, said.Add, said.Add));
            Assert.False(Directory.Exists(Path.Combine(Root, "player", "2026.12.05.01")));
        }

        /// A release's files as extracted into `folder` (its oni-moono folder); its player folder.
        string Extract(string folder, Dictionary<string, byte[]> files)
        {
            var release = Path.Combine(dir, folder, "oni-moono");
            foreach (var (path, bytes) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(release, path))!);
                File.WriteAllBytes(Path.Combine(release, path), bytes);
            }
            return Path.Combine(release, "player");
        }

        /// A release's player (PlainPlayer): the first Update copies the running version from
        /// its folder into a new GitHub install (nothing of it downloaded), records the folder,
        /// installs Latest by delta and restarts through the entry point. From then on that folder
        /// forwards to the GitHub install; a second copy whose Update was never pressed plays
        /// itself, until it presses Update too.
        [Fact]
        public void APlainPlayersFirstUpdateMakesTheGitHubInstallAndItsFolderForwards()
        {
            var files = Files(5);
            server.Add("2026.12.05.01", files);
            server.Add("2026.12.20.01", Files(5, "player/lib02.dll"));
            server.Latest = "2026.12.20.01";
            var plain = Extract("download", files);
            var other = Extract("copy", files);
            Assert.Null(PlainPlayer.ForwardTarget(Root, plain));

            var updater = new UpdaterService(Install(), Build, "2026.12.05.01", log.Add, server.Endpoints, platform: Platform, plainDir: plain);
            var status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "update" }));
            Assert.True((string?)status["phase"] == "done", string.Join("\n", log));
            AssertInstalled("2026.12.05.01", files);
            Assert.True(Directory.Exists(Path.Combine(Root, "player", "2026.12.20.01")));
            Assert.Equal(VersionedStart.GitHubOrigin, Install().ReadState("origin"));
            Assert.True(File.Exists(Entry.PathIn(Install().Root)));
            // The running version's zip is never fetched; the new one's by delta.
            Assert.DoesNotContain(server.Requests, r => r.Path.EndsWith("2026.12.05.01-" + Platform + ".zip", StringComparison.Ordinal));
            Assert.True(updater.RestartInto());
            Assert.Equal("2026.12.20.01", Install().ReadState("current"));
            Assert.Null(Install().ReadState("switch"));
            Assert.Equal(Entry.PathIn(Install().Root), PlainPlayer.Pending);
            PlainPlayer.Pending = null;

            Assert.Equal(Entry.PathIn(Install().Root), PlainPlayer.ForwardTarget(Root, plain));
            Assert.Equal(Entry.PathIn(Install().Root), PlainPlayer.ForwardTarget(Root, plain + Path.DirectorySeparatorChar));
            Assert.Null(PlainPlayer.ForwardTarget(Root, other));
            // A newer release downloaded by hand over the folder (setup run again) plays itself:
            // forwarding would play the GitHub install's older version. Not newer: it forwards.
            Assert.Equal(Entry.PathIn(Install().Root), PlainPlayer.ForwardTarget(Root, plain, "2026.12.05.01"));
            Assert.Equal(Entry.PathIn(Install().Root), PlainPlayer.ForwardTarget(Root, plain, "2026.12.20.01"));
            Assert.Null(PlainPlayer.ForwardTarget(Root, plain, "2026.12.21.01"));

            // The second copy presses Update: the install is reused, and it forwards too.
            var second = new UpdaterService(Install(), Build, "2026.12.05.01", log.Add, server.Endpoints, platform: Platform, plainDir: other);
            Finish(second, second.Handle(new JsonObject { ["op"] = "use-version", ["version"] = "2026.12.20.01" }));
            Assert.Equal(Entry.PathIn(Install().Root), PlainPlayer.ForwardTarget(Root, other));
            Assert.Equal(2, PlainPlayer.Folders(Install()).Count);
            PlainPlayer.Pending = null;

            // A moved or deleted folder starts nothing; a GitHub install without its entry point
            // takes no forward.
            Assert.Null(PlainPlayer.ForwardTarget(Root, Path.Combine(dir, "moved", "oni-moono", "player")));
            File.Delete(Entry.PathIn(Install().Root));
            Assert.Null(PlainPlayer.ForwardTarget(Root, plain));
        }

        /// The versions dialog's rows: a version playing that the releases list doesn't hold yet
        /// (out since the list was read, downloaded by hand) is shown, playing and latest.
        [Fact]
        public void TheVersionPlayingShowsWhenTheListLacksIt()
        {
            static MoonoRelease Release(string version) => new("v" + version, version, false, "https://example.invalid/" + version, "",
                [("moono-release.json", 1), ($"oni-moono-{version}-{Platform}.zip", 46_000_000)], "2026-12-13T16:00:00Z");
            var status = new JsonObject
            {
                ["running"] = "2026.12.14.01", ["build"] = Build, ["pin"] = "",
                ["installed"] = new JsonArray(new JsonObject { ["name"] = "2026.12.13.01", ["minimumSupportedBuild"] = 763796 },
                    new JsonObject { ["name"] = "2026.12.12.01", ["minimumSupportedBuild"] = 763796 }),
            };
            MoonoRelease[] listed = [Release("2026.12.13.01"), Release("2026.12.12.01"), Release("2026.12.10.01")];
            var rows = VersionRows.Rows(status, null, listed, Platform);
            Assert.Equal(["2026.12.14.01", "2026.12.13.01", "2026.12.12.01", "2026.12.10.01"], rows.Select(r => r[0]).ToArray());
            Assert.Equal(["playing,latest", "installed", "installed", ""], rows.Select(r => r[2]).ToArray());
            Assert.Equal(["", "", "", "46"], rows.Select(r => r[4]).ToArray());
            // With the list holding it, as before.
            rows = VersionRows.Rows(status, null, [Release("2026.12.14.01"), .. listed], Platform);
            Assert.Equal("playing,latest", rows[0][2]);
            Assert.Equal("2026-12-13", rows[0][1]);
            // No list read (the check is off): the version playing is no "latest".
            rows = VersionRows.Rows(status, null, null, Platform);
            Assert.Equal(["playing", "installed", "installed"], rows.Select(r => r[2]).ToArray());
        }

        /// A changed file in the release's player folder makes no GitHub install and forwards nothing.
        [Fact]
        public void APlainPlayerWithAChangedFileMakesNoGitHubInstall()
        {
            var files = Files(3);
            server.Add("2026.12.05.01", files);
            server.Add("2026.12.20.01", Files(3, "player/lib01.dll"));
            server.Latest = "2026.12.20.01";
            var plain = Extract("download", files);
            File.WriteAllText(Path.Combine(plain, "lib00.dll"), "changed");
            var updater = new UpdaterService(Install(), Build, "2026.12.05.01", log.Add, server.Endpoints, platform: Platform, plainDir: plain);
            var status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "update" }));
            Assert.Equal("failed", (string?)status["phase"]);
            Assert.Equal("Damaged", (string?)status["failure"]);
            Assert.False(Directory.Exists(Path.Combine(Root, "player", "2026.12.05.01")));
            Assert.Null(PlainPlayer.ForwardTarget(Root, plain));
        }

        /// The Range delta against GitHub's real assets (ONI_TEST_REAL_GITHUB=1; not in check.sh):
        /// Latest resolved from github.com, then two published Windows zips (from before
        /// moono-release.json, so their entries are made up from the API's sizes and the real
        /// manifests): the older one installed whole by ranges, the newer one by delta.
        [Fact]
        public void RealGitHubDelta()
        {
            if (Environment.GetEnvironmentVariable("ONI_TEST_REAL_GITHUB") != "1") Assert.Skip("ONI_TEST_REAL_GITHUB=1 runs it (downloads about 55 MB from GitHub)");
            const string platform = "windows-x64";
            var older = Environment.GetEnvironmentVariable("ONI_TEST_REAL_FROM") ?? "2026.12.04.01";
            var newer = Environment.GetEnvironmentVariable("ONI_TEST_REAL_TO") ?? "2026.12.05.01";
            var install = new VersionedInstall(Root, platform, log.Add);
            using var s = new GitHubSource(install, platform, log.Add, GitHubEndpoints.Real);
            log.Add("latest: " + s.ResolveLatest(Ct));
            ReleaseFile Made(string version)
            {
                using var http = new System.Net.Http.HttpClient();
                http.DefaultRequestHeaders.UserAgent.ParseAdd("OniMoono-updater-test");
                var assets = JsonNode.Parse(http.GetStringAsync($"https://api.github.com/repos/tigin-backwards/oni-moono/releases/tags/v{version}", Ct).Result)!["assets"]!.AsArray();
                var archive = $"oni-moono-{version}-{platform}.zip";
                long size = (long)assets.First(a => (string?)a!["name"] == archive)!["size"]!;
                var sums = $"oni-moono-{version}-{platform}.SHA256SUMS";
                var manifest = http.GetByteArrayAsync($"https://github.com/tigin-backwards/oni-moono/releases/download/v{version}/{sums}", Ct).Result;
                return new ReleaseFile(version, "v" + version, 763796, archive, size, new string('0', 64), sums, Convert.ToHexStringLower(SHA256.HashData(manifest)));
            }
            var first = Made(older);
            s.Install(first, Ct);
            // A Windows player on this OS: the entry file InstalledVersions looks for.
            File.WriteAllText(Path.Combine(Root, "player", older, VersionedInstall.EntryFileInPlayer), "");
            var whole = s.Progress.Done;
            s.Install(Made(newer), Ct);
            var delta = s.Progress.Done;
            Console.WriteLine(string.Join("\n", log));
            Console.WriteLine($"real GitHub: {older} {whole} bytes by ranges, then {newer} by delta: {delta} bytes");
            Assert.True(delta < whole / 2, $"the delta fetched {delta} bytes of {whole}");
            Assert.True(File.Exists(Path.Combine(Root, "player", newer, "OniMoono.exe")));
        }

        [Fact]
        public void ZipDirectoryReadsZip64Fields()
        {
            // An entry whose sizes and offset are in Zip64's extra field.
            var name = Encoding.UTF8.GetBytes("oni-moono/player/big.dll");
            var extra = new byte[4 + 24];
            BitConverter.TryWriteBytes(extra.AsSpan(0), (ushort)1);
            BitConverter.TryWriteBytes(extra.AsSpan(2), (ushort)24);
            BitConverter.TryWriteBytes(extra.AsSpan(4), 5_000_000_000L);
            BitConverter.TryWriteBytes(extra.AsSpan(12), 4_900_000_000L);
            BitConverter.TryWriteBytes(extra.AsSpan(20), 4_000_000_000L);
            var entry = new byte[46 + name.Length + extra.Length];
            BitConverter.TryWriteBytes(entry.AsSpan(0), 0x02014b50u);
            BitConverter.TryWriteBytes(entry.AsSpan(10), (ushort)8);
            BitConverter.TryWriteBytes(entry.AsSpan(20), 0xFFFFFFFFu);
            BitConverter.TryWriteBytes(entry.AsSpan(24), 0xFFFFFFFFu);
            BitConverter.TryWriteBytes(entry.AsSpan(28), (ushort)name.Length);
            BitConverter.TryWriteBytes(entry.AsSpan(30), (ushort)extra.Length);
            BitConverter.TryWriteBytes(entry.AsSpan(42), 0xFFFFFFFFu);
            name.CopyTo(entry, 46);
            extra.CopyTo(entry, 46 + name.Length);
            var read = Assert.Single(ZipRanges.ReadDirectory(entry, 1, 10_000_000_000L));
            Assert.Equal((5_000_000_000L, 4_900_000_000L, 4_000_000_000L), (read.Size, read.CompressedSize, read.Offset));
            Assert.Throws<FormatException>(() => ZipRanges.ReadDirectory(entry, 1, 8_000_000_000L));
        }

        // ---- the download's progress (#197) ----

        /// The steps' progress as a watcher sees it (the game's dialog polls the same numbers),
        /// sampled every millisecond while `run` runs.
        static List<(string Step, long Done, long Total)> Watch(GitHubSource s, Action run)
        {
            var samples = new List<(string, long, long)>();
            bool stop = false;
            var watcher = new Thread(() =>
            {
                while (!Volatile.Read(ref stop))
                {
                    samples.Add(s.StepProgress);
                    Thread.Sleep(1);
                }
            });
            watcher.Start();
            try { run(); }
            finally
            {
                Volatile.Write(ref stop, true);
                watcher.Join();
            }
            return samples;
        }

        /// Steps only in their order, and each download sample within what is known.
        static void AssertSane(List<(string Step, long Done, long Total)> samples)
        {
            string[] order = ["checking", "copying", "downloading", "unpacking", "installing"];
            var seen = samples.Select(x => x.Step).Distinct().Select(x => Array.IndexOf(order, x)).ToList();
            Assert.DoesNotContain(-1, seen);
            Assert.Equal(seen.Order().ToList(), seen);
            foreach (var (step, done, total) in samples)
                Assert.True(done >= 0 && (total == 0 || done <= total), $"{step}: {done} of {total}");
        }

        [Fact]
        public void ProgressCountsTheStreamedBytesOfAKnownSize()
        {
            var v1 = Files(30);
            server.Add("2026.12.04.01", v1);
            server.ChunkDelayMs = 3;
            using var s = Source();
            var release = s.Release("2026.12.04.01", Ct);
            var samples = Watch(s, () => s.Install(release, Ct));
            AssertInstalled("2026.12.04.01", v1);
            AssertSane(samples);
            // Everything the zip's answers carried, and nothing else: the total is the probe,
            // the directory's tail and the ranges.
            var zip = server.Zip("2026.12.04.01");
            long served = server.Requests.Where(r => r.Path.EndsWith(".zip", StringComparison.Ordinal) && r.Range != null).Sum(r => r.Range!.Value.To - r.Range.Value.From + 1);
            Assert.Equal((served, served), s.Progress);
            var downloading = samples.Where(x => x.Step == "downloading").ToList();
            // Before the zip's directory says what is fetched, the size is unknown: only the
            // probe and the tail are counted then.
            Assert.All(downloading.Where(x => x.Total == 0), x => Assert.True(x.Done <= 1 + Math.Min(zip.Bytes.Length, 64 << 10)));
            var known = downloading.Where(x => x.Total > 0).ToList();
            Assert.NotEmpty(known);
            Assert.All(known, x => Assert.Equal(served, x.Total));
            Assert.Contains(known, x => x.Done > 0 && x.Done < x.Total);
            // Never backwards.
            for (int i = 1; i < downloading.Count; i++) Assert.True(downloading[i].Done >= downloading[i - 1].Done);
        }

        [Fact]
        public void ProgressOfTheWholeZipThenItsUnpacking()
        {
            var v1 = Files(30);
            server.Add("2026.12.04.01", v1);
            server.Ranges = false;
            server.ChunkDelayMs = 3;
            using var s = Source();
            var release = s.Release("2026.12.04.01", Ct);
            var samples = Watch(s, () => s.Install(release, Ct));
            AssertInstalled("2026.12.04.01", v1);
            AssertSane(samples);
            long size = server.Zip("2026.12.04.01").Bytes.Length;
            // The range probe's answer (a 200) is the whole zip, not read: the whole zip's
            // download counts from zero against the zip's size.
            Assert.Equal((size, size), s.Progress);
            Assert.Contains(samples, x => x.Step == "downloading" && x.Total == size && x.Done > 0 && x.Done < size);
            long unpacked = v1.Where(f => f.Key.StartsWith("player/", StringComparison.Ordinal)).Sum(f => (long)f.Value.Length);
            Assert.All(samples.Where(x => x.Step == "unpacking"), x => Assert.Equal(unpacked, x.Total));
        }

        [Fact]
        public void ProgressOfADeltaCountsTheCopiesApart()
        {
            var v1 = Files(30);
            server.Add("2026.12.04.01", v1);
            using (var s = Source()) s.Install(s.Release("2026.12.04.01", Ct), Ct);
            server.Add("2026.12.05.01", Files(30, "player/lib07.dll"));
            using var s2 = Source();
            var release = s2.Release("2026.12.05.01", Ct);
            var samples = Watch(s2, () => s2.Install(release, Ct));
            AssertSane(samples);
            // 30 files copied from the installed version: their bytes are the copy's, not the download's.
            long copied = v1.Where(f => f.Key.StartsWith("player/", StringComparison.Ordinal) && f.Key != "player/lib07.dll").Sum(f => (long)f.Value.Length);
            Assert.All(samples.Where(x => x.Step == "copying"), x => Assert.Equal(copied, x.Total));
            var entry = server.Zip("2026.12.05.01").Entries["oni-moono/player/lib07.dll"];
            Assert.Equal(1 + Math.Min(server.Zip("2026.12.05.01").Bytes.Length, 64 << 10) + entry.End - entry.Offset, s2.Progress.Total);
        }

        [Fact]
        public void ProgressAfterAnExpiredRedirectCountsOnlyTheZipsBytes()
        {
            var v1 = Files(10);
            server.Add("2026.12.04.01", v1);
            // The asset host's link expired once (403, with a body): the redirect is resolved
            // again, and the refused answer's bytes aren't counted.
            server.ExpireZipOnce = true;
            using var s = Source();
            s.Install(s.Release("2026.12.04.01", Ct), Ct);
            AssertInstalled("2026.12.04.01", v1);
            Assert.Equal(2, server.Requests.Count(r => r.Path.EndsWith(".zip", StringComparison.Ordinal) && r.Path.Contains("/releases/download/", StringComparison.Ordinal)));
            long served = server.Requests.Where(r => r.Path.EndsWith(".zip", StringComparison.Ordinal) && r.Range != null).Sum(r => r.Range!.Value.To - r.Range.Value.From + 1);
            Assert.Equal((served, served), s.Progress);
        }

        [Fact]
        public void TheStatusCarriesTheStep()
        {
            server.Add("2026.12.04.01", Files(5));
            using (var s = Source()) s.Install(s.Release("2026.12.04.01", Ct), Ct);
            server.Add("2026.12.05.01", Files(5, "player/lib01.dll"));
            server.Latest = "2026.12.05.01";
            var updater = Updater("2026.12.04.01");
            Assert.Equal("", (string?)updater.Status()["step"]);
            var status = Finish(updater, updater.Handle(new JsonObject { ["op"] = "update" }));
            Assert.Equal("done", (string?)status["phase"]);
            Assert.Equal("", (string?)status["step"]);
        }

        [Theory]
        [InlineData(0, "0 KB")]
        [InlineData(999, "1 KB")]
        [InlineData(64_000, "64 KB")]
        [InlineData(999_499, "999 KB")]
        [InlineData(999_500, "1.0 MB")]
        [InlineData(7_600_000, "7.6 MB")]
        [InlineData(999_960_000, "1.00 GB")]
        [InlineData(1_234_000_000, "1.23 GB")]
        public void SizesArePowersOfAThousand(long bytes, string shown)
        {
            Assert.Equal(shown, OniMoono.GameTweaks.DownloadSize.Format(bytes, "{0} KB", "{0} MB", "{0} GB", System.Globalization.CultureInfo.InvariantCulture));
        }

        [Fact]
        public void TheBarsFractionKnowsAnUnknownSize()
        {
            Assert.Null(OniMoono.GameTweaks.DownloadSize.Fraction(5_000, 0));
            Assert.Equal(0.5f, OniMoono.GameTweaks.DownloadSize.Fraction(5, 10));
            Assert.Equal(1f, OniMoono.GameTweaks.DownloadSize.Fraction(12, 10));
            Assert.Equal(0f, OniMoono.GameTweaks.DownloadSize.Fraction(-1, 10));
        }

        /// GitHub as the updater sees it, on 127.0.0.1: releases/latest and the download links
        /// redirect (the latter to /assets/, the asset host), and assets answer one explicit
        /// range with 206 (or 200 with Ranges off).
        sealed class ReleaseServer : IDisposable
        {
            readonly HttpListener listener = new();
            readonly string url;
            readonly Dictionary<string, (byte[] Bytes, string Type)> assets = new();
            readonly Dictionary<string, BuiltZip> zips = new();
            public readonly ConcurrentQueue<(string Path, (long From, long To)? Range)> Requests = new();
            public string Latest = "2026.12.04.01";
            public bool Ranges = true;
            public string? AssetHost;
            /// Milliseconds between the zip's 16 KB chunks (0: at once).
            public int ChunkDelayMs;
            /// The zip's first request answers 403, as an expired link does.
            public bool ExpireZipOnce;
            /// The zip's answers stop after this many bytes (-1: never), from its StopFrom-th request
            /// on: the connection breaks, or with Hangs stays open and silent.
            public int StopAfter = -1, StopFrom;
            int zipAnswers;
            public bool Hangs;
            /// The manifest's answer stops in the middle and stays open.
            public bool SilentManifest;
            readonly ManualResetEventSlim closed = new();
            public GitHubEndpoints Endpoints { get; }

            public sealed record BuiltZip(byte[] Bytes, Dictionary<string, (long Offset, long End)> Entries);

            public ReleaseServer()
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                url = $"http://127.0.0.1:{port}";
                listener.Prefixes.Add(url + "/");
                listener.Start();
                Endpoints = new GitHubEndpoints(url, "tigin-backwards/oni-moono", ["127.0.0.1"], PlainHttp: true);
                Task.Run(async () =>
                {
                    while (listener.IsListening)
                    {
                        HttpListenerContext ctx;
                        try { ctx = await listener.GetContextAsync(); }
                        catch { return; }
                        _ = Task.Run(() =>
                        {
                            try { Serve(ctx); }
                            catch { try { ctx.Response.Abort(); } catch { } }
                            finally { try { ctx.Response.Close(); } catch { } }
                        });
                    }
                });
            }

            public void Dispose() { closed.Set(); listener.Close(); }

            public BuiltZip Zip(string version) => zips[version];

            /// A release: its zip (as release.sh writes it), manifest and moono-release.json.
            /// `tamper`: that file differs in the zip from the manifest; `damageDirectory`: the
            /// zip's directory is broken after its digest was taken.
            public void Add(string version, Dictionary<string, byte[]> files, string? tamper = null, bool damageDirectory = false, long minimumBuild = 763796)
            {
                var manifest = Encoding.UTF8.GetBytes(string.Concat(files.OrderBy(f => f.Key, StringComparer.Ordinal)
                    .Select(f => $"{Convert.ToHexStringLower(SHA256.HashData(f.Value))}  {f.Key}\n")));
                var zipped = new MemoryStream();
                using (var zip = new ZipArchive(zipped, ZipArchiveMode.Create, leaveOpen: true))
                    foreach (var (path, bytes) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
                    {
                        using var s = zip.CreateEntry("oni-moono/" + path, CompressionLevel.Optimal).Open();
                        s.Write(path == tamper ? Encoding.UTF8.GetBytes("tampered") : bytes);
                    }
                var zipBytes = zipped.ToArray();
                var entries = new Dictionary<string, (long, long)>();
                var all = ZipRanges.ReadDirectory(zipBytes.AsSpan((int)ZipRanges.FindDirectory(zipBytes, zipBytes.Length).Offset), files.Count, zipBytes.Length);
                var directory = ZipRanges.FindDirectory(zipBytes, zipBytes.Length);
                var offsets = all.Select(e => e.Offset).Append(directory.Offset).Order().ToArray();
                foreach (var e in all) entries[e.Name] = (e.Offset, offsets[Array.IndexOf(offsets, e.Offset) + 1]);
                var archive = $"oni-moono-{version}-{Platform}.zip";
                var sums = $"oni-moono-{version}-{Platform}.SHA256SUMS";
                var json = new JsonObject
                {
                    ["version"] = version,
                    ["tag"] = "v" + version,
                    ["minimumSupportedBuild"] = minimumBuild,
                    ["platforms"] = new JsonObject
                    {
                        [Platform] = new JsonObject
                        {
                            ["archive"] = archive,
                            ["archiveSize"] = zipBytes.Length,
                            ["archiveSha256"] = Convert.ToHexStringLower(SHA256.HashData(zipBytes)),
                            ["manifest"] = sums,
                            ["manifestSha256"] = Convert.ToHexStringLower(SHA256.HashData(manifest)),
                        },
                    },
                };
                if (damageDirectory) zipBytes[directory.Offset] ^= 0xFF;
                zips[version] = new BuiltZip(zipBytes, entries);
                assets[$"v{version}/{archive}"] = (zipBytes, "application/zip");
                assets[$"v{version}/{sums}"] = (manifest, "text/plain");
                assets[$"v{version}/{GitHubSource.ReleaseFileName}"] = (Encoding.UTF8.GetBytes(json.ToJsonString()), "application/json");
            }

            void Serve(HttpListenerContext ctx)
            {
                var path = ctx.Request.Url!.AbsolutePath;
                var response = ctx.Response;
                const string repo = "/tigin-backwards/oni-moono";
                if (path == repo + "/releases/latest")
                {
                    Requests.Enqueue((path, null));
                    response.StatusCode = 302;
                    response.RedirectLocation = $"{url}{repo}/releases/tag/v{Latest}";
                    return;
                }
                if (path.StartsWith(repo + "/releases/download/", StringComparison.Ordinal))
                {
                    Requests.Enqueue((path, null));
                    var asset = path[(repo + "/releases/download/").Length..];
                    if (!assets.ContainsKey(asset)) { response.StatusCode = 404; return; }
                    response.StatusCode = 302;
                    response.RedirectLocation = $"{AssetHost ?? url + "/assets"}/{asset}";
                    return;
                }
                if (path.StartsWith("/assets/", StringComparison.Ordinal) && assets.TryGetValue(path["/assets/".Length..], out var found))
                {
                    var bytes = found.Bytes;
                    bool zip = path.EndsWith(".zip", StringComparison.Ordinal);
                    if (zip && ExpireZipOnce)
                    {
                        ExpireZipOnce = false;
                        Requests.Enqueue((path, null));
                        response.StatusCode = 403;
                        var expired = Encoding.UTF8.GetBytes(new string('x', 4000));
                        response.ContentLength64 = expired.Length;
                        response.OutputStream.Write(expired);
                        return;
                    }
                    response.ContentType = found.Type;
                    var range = ctx.Request.Headers["Range"];
                    if (Ranges && range != null && System.Text.RegularExpressions.Regex.Match(range, @"^bytes=(\d+)-(\d+)$") is { Success: true } m)
                    {
                        long from = long.Parse(m.Groups[1].Value), to = Math.Min(long.Parse(m.Groups[2].Value), bytes.Length - 1);
                        Requests.Enqueue((path, (from, to)));
                        response.StatusCode = 206;
                        response.AddHeader("Content-Range", $"bytes {from}-{to}/{bytes.Length}");
                        response.ContentLength64 = to - from + 1;
                        Write(response.OutputStream, bytes, (int)from, (int)(to - from + 1), zip);
                        return;
                    }
                    Requests.Enqueue((path, null));
                    response.StatusCode = 200;
                    response.ContentLength64 = bytes.Length;
                    if (SilentManifest && path.EndsWith(".SHA256SUMS", StringComparison.Ordinal))
                    {
                        response.OutputStream.Write(bytes, 0, 100);
                        response.OutputStream.Flush();
                        closed.Wait();
                    }
                    Write(response.OutputStream, bytes, 0, bytes.Length, zip);
                    return;
                }
                response.StatusCode = 404;
            }

            void Write(Stream to, byte[] bytes, int from, int count, bool slow)
            {
                if (slow && Interlocked.Increment(ref zipAnswers) > StopFrom && StopAfter >= 0 && count > StopAfter)
                {
                    to.Write(bytes, from, StopAfter);
                    to.Flush();
                    if (Hangs) closed.Wait();
                    throw new IOException("the test's server stops here");
                }
                if (!slow || ChunkDelayMs == 0) { to.Write(bytes, from, count); return; }
                for (int at = 0; at < count; at += 16 << 10)
                {
                    to.Write(bytes, from + at, Math.Min(16 << 10, count - at));
                    to.Flush();
                    Thread.Sleep(ChunkDelayMs);
                }
            }
        }
    }
}
