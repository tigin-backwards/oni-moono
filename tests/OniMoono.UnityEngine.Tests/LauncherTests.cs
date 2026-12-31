#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OniMoono.Host;
using OniMoono.Host.Launcher;
using OniMoono.Host.Sandbox;
using Xunit;

namespace OniMoono.Tests
{
    /// The Moono launcher's plain parts (docs/LAUNCHER.md): when it shows, the websites typed on
    /// its Sandbox page, the block log as it sums it up, the game's mods list, onimaxxing's
    /// catalog, Steam's details struct and the Workshop's change notes.
    public class LauncherTests
    {
        static Options Parse(params string[] args) => Options.Parse(["--game", "/g", .. args])!;
        static Func<string, string?> Env(params (string, string)[] vars) => name => vars.FirstOrDefault(v => v.Item1 == name).Item2;

        [Fact]
        public void ItShowsWhenChosenOrForTheSandbox()
        {
            var off = new PlayerSettings();
            var on = new PlayerSettings { Launcher = true };
            Assert.False(LauncherDecision.Decide(Parse(), off, SandboxLevel.Off, Env(), quiet: false).Show);
            Assert.True(LauncherDecision.Decide(Parse(), on, SandboxLevel.Off, Env(), quiet: false).Show);
            // The sandbox needs it, whatever the settings file says (a mod can write that file).
            Assert.True(LauncherDecision.Decide(Parse(), new PlayerSettings { Launcher = false }, SandboxLevel.Standard, Env(), quiet: false).Show);
            // The game data folder missing or its record unreadable (#210): shown to choose one.
            Assert.True(LauncherDecision.Decide(Parse(), off, SandboxLevel.Off, Env(), quiet: false, dataFolderProblem: true).Show);
            Assert.False(LauncherDecision.Decide(Parse("--launcher", "off"), off, SandboxLevel.Off, Env(), quiet: false, dataFolderProblem: true).Show);
            // The sandbox's policy file can't be read: shown to choose a level.
            Assert.True(LauncherDecision.Decide(Parse(), off, SandboxLevel.Off, Env(), quiet: false, policyUnreadable: true).Show);
            Assert.False(LauncherDecision.Decide(Parse("--launcher", "off"), off, SandboxLevel.Off, Env(), quiet: false, policyUnreadable: true).Show);
            // The command line wins for one start.
            Assert.False(LauncherDecision.Decide(Parse("--launcher", "off"), on, SandboxLevel.Strict, Env(), quiet: false).Show);
            Assert.True(LauncherDecision.Decide(Parse("--launcher", "on"), off, SandboxLevel.Off, Env(), quiet: true).Show);
            // The game it started, test runs and checks show none.
            Assert.False(LauncherDecision.Decide(Parse(), on, SandboxLevel.Off, Env((LauncherDecision.LaunchedVariable, "1")), quiet: false).Show);
            Assert.False(LauncherDecision.Decide(Parse(), on, SandboxLevel.Off, Env(), quiet: true).Show);
            Assert.False(LauncherDecision.Decide(Parse("--headless"), on, SandboxLevel.Off, Env(), quiet: false).Show);
            Assert.False(LauncherDecision.Decide(Parse("--frames", "60"), on, SandboxLevel.Off, Env(), quiet: false).Show);
            Assert.True(LauncherDecision.Decide(Parse("--frames", "60", "--launcher", "on"), off, SandboxLevel.Off, Env(), quiet: true).Show);
            Assert.False(LauncherDecision.Decide(Parse("--sandbox", "strict"), on, SandboxLevel.Off, Env(), quiet: false).Show);
        }

        [Fact]
        public void TheGameItStartsSkipsTheSingleInstanceCheck() =>
            Assert.NotNull(SingleInstance.WhyOff(Parse(), false, Env((LauncherDecision.LaunchedVariable, "1")), windows: true, linux: false));

        [Fact]
        public void TheStoreIsTheCopys()
        {
            var dir = Directory.CreateTempSubdirectory("launcher-store");
            try
            {
                Assert.Equal(GameStore.Other, GameStore.Of(dir.FullName, windows: true));
                Directory.CreateDirectory(Path.Combine(dir.FullName, ".egstore"));
                Assert.Equal(GameStore.Epic, GameStore.Of(dir.FullName, windows: true));
                File.WriteAllText(Path.Combine(dir.FullName, "steam_appid.txt"), "457140");
                Assert.Equal(GameStore.Steam, GameStore.Of(dir.FullName, windows: true));
            }
            finally
            {
                dir.Delete(true);
            }
        }

        [Theory]
        [InlineData("example.com", "example.com")]
        [InlineData("  Example.COM/ ", "example.com")]
        [InlineData("https://api.example.com/", "api.example.com")]
        [InlineData("https://example.org/files/", "https://example.org/files/")]
        [InlineData("*.cdn.example.net", "*.cdn.example.net")]
        public void ATypedWebsiteIsAPolicyEntry(string typed, string entry) => Assert.Equal(entry, SandboxData.Entry(typed, out _));

        [Theory]
        [InlineData("")]
        [InlineData("not a host")]
        [InlineData("ftp://example.org/")]
        public void NotAWebsiteSaysWhy(string typed)
        {
            Assert.Null(SandboxData.Entry(typed, out var problem));
            Assert.NotNull(problem);
        }

        [Theory]
        [InlineData("/home/me/Music", "/home/me/Music")]
        [InlineData("  \"/home/me/Music/\" ", "/home/me/Music")]
        [InlineData("/", "/")]
        public void ATypedFolderIsAPolicyEntryOnLinux(string typed, string entry) => Assert.Equal(entry, SandboxData.FolderEntry(typed, windows: false, _ => true, out _));

        [Theory]
        [InlineData(@"D:\Music\", @"D:\Music")]
        [InlineData("D:/Music/Rock", @"D:\Music\Rock")]
        [InlineData(@"""D:\Music""", @"D:\Music")]
        [InlineData(@"D:\", @"D:\")]
        [InlineData(@"\\server\share\", @"\\server\share")]
        public void ATypedFolderIsAPolicyEntryOnWindows(string typed, string entry) => Assert.Equal(entry, SandboxData.FolderEntry(typed, windows: true, _ => true, out _));

        [Theory]
        [InlineData("", false)]
        [InlineData("Music", false)]
        [InlineData(@"D:\Music", false)]
        [InlineData("/no/such/folder", true)]
        public void NotAFolderSaysWhy(string typed, bool full)
        {
            Assert.Null(SandboxData.FolderEntry(typed, windows: false, _ => false, out var problem));
            Assert.NotNull(problem);
            if (full) Assert.Contains("/no/such/folder", problem);
        }

        [Fact]
        public void AFolderOrFileRefusalNeedsItsFolder()
        {
            Refusal R(string kind, string target) => new("Mod", kind, target, 1, DateTime.UtcNow);
            bool NoFolder(string _) => false;
            Assert.Equal("/home/me/notes", SandboxData.FolderOf(R("file", "/home/me/notes/a.txt"), false, NoFolder));
            Assert.Equal("/home/me/notes", SandboxData.FolderOf(R("file", "/home/me/notes"), false, p => p == "/home/me/notes"));
            Assert.Equal("/home/me/notes", SandboxData.FolderOf(R("folder", "/home/me/notes/"), false, NoFolder));
            Assert.Equal("/", SandboxData.FolderOf(R("file", "/a.txt"), false, NoFolder));
            Assert.Equal(@"D:\Docs", SandboxData.FolderOf(R("file", @"D:\Docs\a.txt"), true, NoFolder));
            Assert.Equal(@"D:\", SandboxData.FolderOf(R("file", @"D:\a.txt"), true, NoFolder));
            Assert.Null(SandboxData.FolderOf(R("file", "(path not given)"), false, NoFolder));
            Assert.Null(SandboxData.FolderOf(R("file", @"D:\Docs\a.txt"), false, NoFolder));
            Assert.Null(SandboxData.FolderOf(R("network", "/home/me"), false, NoFolder));
        }

        [Theory]
        [InlineData(@"D:\", true, "Drive", "D:")]
        [InlineData(@"d:", true, "Narrow", "")]
        [InlineData(@"C:\Users\p", true, "Home", "")]
        [InlineData(@"C:\Users", true, "Home", "")]
        [InlineData(@"C:\Users\p\AppData\", true, "Broad", "AppData")]
        [InlineData(@"c:\users\p\documents", true, "Broad", "Documents")]
        [InlineData(@"C:\Users\p\Documents\Mods", true, "Narrow", "")]
        [InlineData("/", false, "Everything", "/")]
        [InlineData("/home", false, "Home", "")]
        [InlineData("/home/p/Downloads", false, "Broad", "Downloads")]
        [InlineData("/home/p/Music", false, "Narrow", "")]
        public void ABroadFolderIsNamedForItsWarning(string path, bool windows, string breadth, string name)
        {
            var (home, broad) = windows
                ? (@"C:\Users\p", new[] { @"C:\Users\p\Documents", @"C:\Users\p\AppData", @"C:\Users\p\AppData\Local" })
                : ("/home/p", new[] { "/home/p/Documents", "/home/p/Downloads" });
            Assert.Equal((Enum.Parse<SandboxData.Breadth>(breadth), name), SandboxData.HowBroad(path, windows, home, broad));
        }

        [Fact]
        public void AFolderIsSharedByItselfOrOneAboveIt()
        {
            PolicyFolder[] unix = [new("/home/me/Music", false)];
            Assert.NotNull(SandboxData.Sharing(unix, "/home/me/Music", false));
            Assert.NotNull(SandboxData.Sharing(unix, "/home/me/Music/Rock", false));
            Assert.Null(SandboxData.Sharing(unix, "/home/me/MusicOld", false));
            Assert.Null(SandboxData.Sharing(unix, "/home/me/music", false));
            PolicyFolder[] windows = [new(@"D:\Music", true), new(@"E:\", false)];
            Assert.True(SandboxData.Sharing(windows, @"d:\music\rock", true)?.Write);
            Assert.False(SandboxData.Sharing(windows, @"E:\Photos", true)?.Write);
            Assert.Null(SandboxData.Sharing(windows, @"D:\Musical", true));
        }

        [Fact]
        public void TheLaunchersFolderEditsKeepThePolicysOtherFields()
        {
            var policy = SandboxPolicy.Parse("""{"version":1,"level":"strict","hosts":["a.example"],"steamPublicLobbies":true,"folders":[{"path":"/home/me/Music","access":"read"}]}""");
            policy.Folders.Add(new PolicyFolder("/home/me/Shots", false));
            policy.Folders[0] = policy.Folders[0] with { Write = true };
            var again = SandboxPolicy.Parse(policy.ToJson());
            Assert.Equal(SandboxLevel.Strict, again.Level);
            Assert.Equal(new[] { "a.example" }, again.Hosts);
            Assert.True(again.SteamPublicLobbies);
            Assert.Equal(new[] { new PolicyFolder("/home/me/Music", true), new PolicyFolder("/home/me/Shots", false) }, again.Folders);
        }

        [Fact]
        public void TheBlockLogIsSummedUpByModKindAndTarget()
        {
            var dir = Directory.CreateTempSubdirectory("launcher-blocks");
            try
            {
                var path = Path.Combine(dir.FullName, "blocked.jsonl");
                var now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
                string T(double hoursAgo) => now.AddHours(-hoursAgo).ToString("o");
                File.WriteAllLines(path + ".1", [$"{{\"kind\":\"network\",\"target\":\"old.example\",\"mod\":\"Old\",\"time\":\"{T(24 * 9)}\"}}"]);
                File.WriteAllLines(path,
                [
                    $"{{\"kind\":\"network\",\"target\":\"a.example\",\"mod\":\"Updater\",\"time\":\"{T(3)}\"}}",
                    $"{{\"kind\":\"network\",\"target\":\"a.example\",\"repeated\":4,\"time\":\"{T(2)}\"}}",
                    $"{{\"kind\":\"process\",\"target\":\"cmd.exe\",\"who\":\"Shady\",\"time\":\"{T(1)}\"}}",
                    "not json",
                ]);
                var list = SandboxData.Refusals(path, now);
                Assert.Equal(2, list.Count);
                Assert.Equal(("Shady", "process", 1), (list[0].Who, list[0].Kind, list[0].Count));
                Assert.Equal(("Updater", "a.example", 5), (list[1].Who, list[1].Target, list[1].Count));
            }
            finally
            {
                dir.Delete(true);
            }
        }

        [Fact]
        public void AModIsTurnedOnAndOffForTheDlcTheModsScreenShows()
        {
            var dir = Directory.CreateTempSubdirectory("launcher-mods");
            try
            {
                var path = Path.Combine(dir.FullName, "mods", "mods.json");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, """
                    {"version":1,"mods":[{"label":{"distribution_platform":1,"id":"123","title":"A","version":5},"status":1,"enabled":false,
                      "enabledForDlc":["","EXPANSION1_ID"],"crash_count":0,"reinstall_path":null,"staticID":"a","extra":7}]}
                    """);
                var file = ModsFile.Read(path, out var problem)!;
                Assert.Null(problem);
                var entry = file.Entries.Single();
                Assert.Equal((ModsFile.Steam, "123", "A", "a"), (entry.Platform, entry.Id, entry.Title, entry.StaticId));
                Assert.True(entry.OnFor("EXPANSION1_ID"));
                ModsFile.Set(entry, "EXPANSION1_ID", false);
                file.Write();
                var again = ModsFile.Read(path, out _)!.Entries.Single();
                Assert.False(again.OnFor("EXPANSION1_ID"));
                Assert.True(again.OnFor(""));
                // What the launcher doesn't know stays.
                Assert.Contains("\"extra\": 7", File.ReadAllText(path));
                ModsFile.Set(again, "EXPANSION1_ID", true);
                ModsFile.Set(again, "EXPANSION1_ID", true);
                Assert.Equal(1, again.Node["enabledForDlc"]!.AsArray().Count(n => n!.GetValue<string>() == "EXPANSION1_ID"));
            }
            finally
            {
                dir.Delete(true);
            }
        }

        [Fact]
        public void TheActiveDlcIsSpacedOutsWhenInstalledAndOn()
        {
            var dir = Directory.CreateTempSubdirectory("launcher-dlc");
            try
            {
                var data = Path.Combine(dir.FullName, "data");
                var settings = Path.Combine(dir.FullName, "settings");
                Directory.CreateDirectory(settings);
                Assert.Equal("", ModsFile.ActiveDlc(settings, data));
                Directory.CreateDirectory(Path.Combine(data, "StreamingAssets", "dlc", "expansion1"));
                Assert.Equal("EXPANSION1_ID", ModsFile.ActiveDlc(settings, data));
                File.WriteAllText(Path.Combine(settings, "kplayerprefs.yaml"), "strings:\nints:\n  EXPANSION1_ID.ENABLED: 0\nfloats:\n");
                Assert.Equal("", ModsFile.ActiveDlc(settings, data));
            }
            finally
            {
                dir.Delete(true);
            }
        }

        [Fact]
        public void TheCatalogsColumnsAreReviews()
        {
            var json = """
                {"format":2,"cols":{"id":["1","2"],"title":["A","B"],"creatorName":["Ann",""],"creatorId":["76561198000000001","76561198000000002"],
                 "analysis":[{"level":4,"levelConfidence":"confirmed","traits":["harmony","nativeBinaries"],"reviewed":true,"version":"1.2","malware":false,
                   "credentials":false,"chatWebhook":true,"obfuscated":false,"notLoading":false,"brokenByUpdate":true},null]}}
                """;
            var catalog = Onimaxxing.Parse(json);
            var reviews = catalog.Reviews;
            Assert.Single(reviews);
            // The authors the catalog names (a mod without a name has none).
            Assert.Equal(new ModAuthor("Ann", 76561198000000001), Assert.Single(catalog.Authors).Value);
            Assert.Equal("https://steamcommunity.com/profiles/76561198000000001/myworkshopfiles/?appid=457140", catalog.Authors["1"].Page);
            Assert.Equal("Ann", Assert.Single(catalog.Owners).Value);
            // Emoji (no launcher font has them) are left out of the drawn name.
            Assert.Equal("Tai", ModAuthor.Drawable("\U0001F923 \U0001F449 Tai \U0001F975"));
            Assert.Equal("Sgt_Imalas", ModAuthor.Drawable("Sgt_Imalas"));
            Assert.Equal("\U0001F923", ModAuthor.Drawable("\U0001F923"));
            var a = reviews["1"];
            Assert.Equal((4, true, "1.2", true, true), (a.Level, a.Reviewed, a.Version, a.ChatWebhook, a.Broken));
            Assert.True(a.Flagged);
            Assert.Equal("Native binaries", ModReview.LevelText(4, false).Label);
            Assert.Empty(Onimaxxing.Parse("not json").Reviews);
        }

        [Fact]
        public void SteamsDetailsAreReadAtThisSystemsOffsets()
        {
            var d = new byte[10240];
            BitConverter.GetBytes(42UL).CopyTo(d, 0);
            System.Text.Encoding.UTF8.GetBytes("Title").CopyTo(d, 24);
            System.Text.Encoding.UTF8.GetBytes("About it").CopyTo(d, 24 + 129);
            int owner = OperatingSystem.IsWindows() ? 8160 : 8156;
            BitConverter.GetBytes(76561198000000001UL).CopyTo(d, owner);
            BitConverter.GetBytes(1_700_000_000U).CopyTo(d, owner + 12);
            var details = LauncherSteam.Parse(d, "https://images.example/p.png");
            Assert.Equal((42UL, "Title", "About it", 1_700_000_000U, 76561198000000001UL), (details.Id, details.Title, details.Description, details.Updated, details.Owner));
        }

        [Fact]
        public void TheWorkshopsChangeNotesAreReadNewestFirst()
        {
            var html = """
                <div class="changelog headline">Update: Oct 10</div><p id="1665435898">Fixed &amp; improved<br>Second line</p>
                <div class="changelog headline">Update: Sep 10</div><p id="1662814441"></p>
                """;
            var notes = ChangeNotes.Parse(html);
            Assert.Equal(2, notes.Count);
            Assert.Equal("Fixed & improved\nSecond line", notes[0].Text);
            Assert.Equal(new DateTime(2022, 10, 10, 21, 4, 58, DateTimeKind.Utc), notes[0].When);
            Assert.Equal("", notes[1].Text);
        }
    }
}
