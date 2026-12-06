#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OniMoono.Host.Launch;
using OniMoono.Host.Sandbox;
using Xunit;

namespace OniMoono.Tests
{
    /// A refused path in the game's folder, told by the launcher (SandboxDenied, BrokerService's
    /// denied op): a link out of the folder named with its target, any other path with
    /// WriteDenied's message, a path outside the folder never told, and one message a run.
    public sealed class SandboxDeniedTests : IDisposable
    {
        readonly string top = Path.Combine(Path.GetTempPath(), "oni-sandbox-denied-" + Guid.NewGuid().ToString("N"));
        readonly string game, elsewhere;

        public SandboxDeniedTests()
        {
            game = Path.Combine(top, "Oxygen Not Included");
            elsewhere = Path.Combine(top, "other-drive", "auto_save");
            Directory.CreateDirectory(Path.Combine(game, "save_files", "colony"));
            Directory.CreateDirectory(Path.Combine(game, "save_files", "inside"));
            Directory.CreateDirectory(elsewhere);
        }

        public void Dispose() => Directory.Delete(top, true);

        [Fact]
        public void ALinkOutOfTheGameFolderIsNamedWithItsTarget()
        {
            if (OperatingSystem.IsWindows()) return;
            var link = Path.Combine(game, "save_files", "colony", "auto_save");
            Directory.CreateSymbolicLink(link, elsewhere);
            var message = SandboxDenied.Message(game, link);
            Assert.NotNull(message);
            Assert.Equal(StartText.SandboxLinkOutside, message!.Value.Name);
            Assert.Contains(link, message.Value.Text);
            Assert.Contains(elsewhere, message.Value.Text);
            // A file under the link: the link is what is named.
            Assert.Equal(StartText.SandboxLinkOutside, SandboxDenied.Message(game, Path.Combine(link, "a.sav"))!.Value.Name);
        }

        [Fact]
        public void ALinkInsideTheGameFolderOrNoLinkGetsTheGeneralMessage()
        {
            if (OperatingSystem.IsWindows()) return;
            var link = Path.Combine(game, "save_files", "colony", "auto_save");
            Directory.CreateSymbolicLink(link, Path.Combine(game, "save_files", "inside"));
            Assert.Equal(StartText.WriteDeniedOther, SandboxDenied.Message(game, link)!.Value.Name);
            Assert.Equal(StartText.WriteDeniedOther, SandboxDenied.Message(game, Path.Combine(game, "save_files", "testfile"))!.Value.Name);
        }

        [Fact]
        public void APathOutsideTheGameFolderIsNotTold()
        {
            Assert.Null(SandboxDenied.Message(game, elsewhere));
            Assert.Null(SandboxDenied.Message(game, Path.Combine(game, "..", "other-drive")));
            Assert.Null(SandboxDenied.Message(game, game + "-other"));
            Assert.Null(SandboxDenied.Message(game, "save_files/testfile"));
            Assert.Null(SandboxDenied.Message(game, ""));
        }

        [Fact]
        public void TheLauncherTellsOncePerRun()
        {
            if (OperatingSystem.IsWindows()) return;
            var link = Path.Combine(game, "save_files", "colony", "auto_save");
            Directory.CreateSymbolicLink(link, elsewhere);
            var log = new List<string>();
            var told = new List<string>();
            using var shown = new SemaphoreSlim(0);
            var service = new BrokerService(new Refuse(), () => [], () => [], new BlockLog(null), line => { lock (log) log.Add(line); shown.Release(); })
            {
                GameFolder = game,
                Tell = m => { lock (told) told.Add(m); return "a dialog"; },
            };
            Assert.False(service.Denied(new JsonObject { ["op"] = "denied", ["path"] = elsewhere })["ok"]!.GetValue<bool>());
            Assert.True(service.Denied(new JsonObject { ["op"] = "denied", ["path"] = link })["ok"]!.GetValue<bool>());
            Assert.True(service.Denied(new JsonObject { ["op"] = "denied", ["path"] = Path.Combine(game, "save_files", "testfile") })["ok"]!.GetValue<bool>());
            Assert.True(shown.Wait(10_000, TestContext.Current.CancellationToken));
            Assert.False(shown.Wait(300, TestContext.Current.CancellationToken));
            Assert.Single(told);
            Assert.Contains(elsewhere, told[0]);
            Assert.Contains(log, l => l.Contains(StartText.SandboxLinkOutside) && l.Contains("told the player in a dialog"));
        }

        SandboxLinks.Inputs Inputs() => new([game], IgnoreCase: false, e => SandboxLinks.RealPath(e));

        [Fact]
        public void LinksOutOfTheGameFolderAreFollowed()
        {
            // realpath: macOS's temporary folder is /private/var's, the test's paths aren't.
            if (!OperatingSystem.IsLinux()) return;
            var saves = Path.Combine(game, "save_files");
            var autoSave = Path.Combine(saves, "colony", "auto_save");
            Directory.CreateSymbolicLink(autoSave, elsewhere);
            Directory.CreateSymbolicLink(Path.Combine(saves, "colony", "again"), elsewhere);
            Directory.CreateSymbolicLink(Path.Combine(saves, "within"), Path.Combine(saves, "colony"));
            Directory.CreateSymbolicLink(Path.Combine(saves, "nowhere"), Path.Combine(top, "missing"));
            var found = SandboxLinks.Find(Inputs());
            Assert.Equal([(Path.Combine(saves, "colony", "again"), elsewhere, (string?)null), (autoSave, elsewhere, null)],
                found.Select(f => (f.Link, f.Target, f.Refused)).ToList());
            // One grant a target; a link inside the game's folder or to nothing needs none.
            Assert.Equal([elsewhere], SandboxLinks.Grants(found, ignoreCase: false).ToList());
            Assert.Contains(SandboxLinks.Lines(found), l => l == $"sandbox: following link {autoSave} → {elsewhere} (read and write)");
            // A followed link's target refused all the same: the general message; one made after
            // the start, not followed: named.
            var links = SandboxLinks.ByLink(found);
            Assert.Equal(StartText.WriteDeniedOther, SandboxDenied.Message(game, Path.Combine(autoSave, "a.sav"), links)!.Value.Name);
            var later = Path.Combine(saves, "later");
            Directory.CreateSymbolicLink(later, elsewhere);
            Assert.Equal(StartText.SandboxLinkOutside, SandboxDenied.Message(game, later, links)!.Value.Name);
            // What can't be shared (Windows: a drive without permissions) is told why.
            var refused = SandboxLinks.Find(Inputs() with { Unshareable = _ => "no permissions" });
            Assert.All(refused, f => Assert.Equal("no permissions", f.Refused));
            Assert.Empty(SandboxLinks.Grants(refused, ignoreCase: false));
        }

        [Fact]
        public void TheWalkIsBounded()
        {
            if (!OperatingSystem.IsLinux()) return;
            var deep = Path.Combine(game, "a", "b", "c");
            Directory.CreateDirectory(deep);
            Directory.CreateSymbolicLink(Path.Combine(deep, "link"), elsewhere);
            Assert.Single(SandboxLinks.Find(Inputs()));
            Assert.Empty(SandboxLinks.Find(Inputs() with { MostDepth = 3 }));
            for (int n = 0; n < 5; n++) Directory.CreateSymbolicLink(Path.Combine(game, "link" + n), elsewhere);
            Assert.Equal(3, SandboxLinks.Find(Inputs() with { MostLinks = 3 }).Count);
        }

        sealed class Refuse : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new InvalidOperationException();
        }
    }
}
