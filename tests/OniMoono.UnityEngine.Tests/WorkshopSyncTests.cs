#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// The launcher's run of the game's start-up sync of its Workshop mods (WorkshopSync): each of
    /// KMod.Manager's rules (U60-766861) on a made-up game folder and Steam, and that it does
    /// nothing with Update before Play off.
    public sealed class WorkshopSyncTests : IDisposable
    {
        const ulong Id = 1960996649, Other = 42;
        const uint Upload = 1_800_000_000;
        readonly string dir = Directory.CreateTempSubdirectory("workshop-sync-").FullName;
        readonly string settings, steamFolder, records;
        readonly Steam steam = new();
        readonly List<string> log = new();

        public WorkshopSyncTests()
        {
            settings = Path.Combine(dir, "game");
            records = Path.Combine(dir, "oni-moono", "records.json");
            steamFolder = Path.Combine(dir, "steam", Id.ToString());
            Write(steamFolder, "mod.yaml", "title: Show Building Ranges\nstaticID: PeterHan.ShowRange\n");
            Write(steamFolder, "mod_info.yaml", "version: 3.7\nminimumSupportedBuild: 766861\nAPIVersion: 2\n");
            Write(steamFolder, "ShowRange.dll", "new");
            steam.Items[Id] = new WorkshopItem(Id, WorkshopItem.Subscribed | WorkshopItem.Installed, steamFolder, 0, Upload + 5);
        }

        public void Dispose()
        {
            if (!OperatingSystem.IsWindows())
                foreach (var d in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories))
                    File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(dir, true);
        }

        static void Write(string folder, string name, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, name))!);
            File.WriteAllText(Path.Combine(folder, name), text);
        }

        string InstallPath(ulong id) => Path.Combine(settings, "mods", "Steam", id.ToString());

        /// mods.json with the Workshop entry (and the game's copy, a whole copy of Steam's unless
        /// `copy` says otherwise), a Local mod and another Workshop one.
        void Game(long version = Upload, int status = WorkshopSync.Installed, string? copy = "same", bool on = true)
        {
            Directory.CreateDirectory(Path.Combine(settings, "mods", "Local", "MyMod"));
            if (copy != null)
            {
                foreach (var f in Directory.EnumerateFiles(steamFolder)) Write(InstallPath(Id), Path.GetFileName(f), File.ReadAllText(f));
                if (copy == "rolled back") Write(InstallPath(Id), "ShowRange.dll", "older, same kinds");
                if (copy == "strings too") Write(InstallPath(Id), "strings/en.po", "x");
            }
            var dlc = on ? "[\"\",\"EXPANSION1_ID\"]" : "[]";
            File.WriteAllText(ModsFile.PathIn(settings), $$"""
                {"version":1,"mods":[
                 {"label":{"distribution_platform":0,"id":"MyMod","version":12345,"title":"My Mod"},"status":1,"enabled":false,"enabledForDlc":[""],"crash_count":0,"reinstall_path":null,"staticID":"me"},
                 {"label":{"distribution_platform":1,"id":"{{Id}}","version":{{version}},"title":"Show Building Ranges"},"status":{{status}},"enabled":false,"enabledForDlc":{{dlc}},"crash_count":0,"reinstall_path":null}
                ]}
                """);
        }

        ModsFile.Entry Entry(ulong id = Id) => ModsFile.Read(ModsFile.PathIn(settings), out _)!.Entries.Single(e => e.Id == id.ToString());

        Dictionary<ulong, WorkshopDetails> Details() => new() { [Id] = new WorkshopDetails(Id, "Show Building Ranges", "", Upload, null, 1, 7, 100) };

        WorkshopSync.Step Decide(ulong[]? subscribed = null) =>
            WorkshopSync.Decide(Entry(), (subscribed ?? [Id]).ToHashSet(), steam.Item(Id), Details().GetValueOrDefault(Id), InstallPath(Id));

        bool Run(bool updateBeforePlay = true, bool running = false, ulong[]? subscribed = null) =>
            WorkshopSync.Run(updateBeforePlay, settings, new GameModCopy(settings, () => running, records), steam, (subscribed ?? [Id]).ToHashSet(), Details(), _ => false, log.Add);

        /// KMod.Manager.Subscribe's restart test at the game's next start, from mods.json's entry
        /// and Steam's item (the upload's time, Steam's files).
        bool GameAsksForRestart(ModsFile.Entry e) =>
            e.OnFor("EXPANSION1_ID")
            && (e.Version != Upload || WorkshopSync.Kinds(steamFolder) != WorkshopSync.Kinds(InstallPath(Id)) || e.Status is 0 or 3 or 4);

        [Fact]
        public void ACurrentEntryIsLeftAsItIs()
        {
            Game();
            Assert.Equal(WorkshopSync.Kind.None, Decide().Kind);
            var before = File.ReadAllText(ModsFile.PathIn(settings));
            Assert.False(Run());
            Assert.Equal(before, File.ReadAllText(ModsFile.PathIn(settings)));
            Assert.Empty(log);
        }

        [Fact]
        public void AnotherVersionIsReinstalledFromSteamsInstallAndStaysOn()
        {
            Game(version: Upload - 1000, copy: "rolled back");
            Assert.True(GameAsksForRestart(Entry()));
            Assert.Equal(WorkshopSync.Kind.Reinstall, Decide().Kind);
            Assert.True(Run());
            var e = Entry();
            Assert.Equal(((long)Upload, WorkshopSync.Installed), (e.Version, e.Status));
            Assert.True(e.OnFor("EXPANSION1_ID"));
            Assert.Equal("new", File.ReadAllText(Path.Combine(InstallPath(Id), "ShowRange.dll")));
            Assert.False(GameAsksForRestart(e));
            Assert.Single(log, l => l.Contains("reinstalled from Steam's install (label.version"));
            // The launcher's record of what is installed.
            Assert.Equal(7UL, OniMoono.Mods.ModRecords.Read(records)[Id].File);
        }

        [Fact]
        public void AReinstallKeepsTheModsConfigFiles()
        {
            Game(version: Upload - 1000, copy: "rolled back");
            Write(InstallPath(Id), "config.json", "{\"mine\":1}");
            Write(InstallPath(Id), "mod_info.yaml", "version: 3.6\n");
            Assert.True(Run());
            Assert.Equal("{\"mine\":1}", File.ReadAllText(Path.Combine(InstallPath(Id), "config.json")));
            // Steam's files win.
            Assert.Equal("new", File.ReadAllText(Path.Combine(InstallPath(Id), "ShowRange.dll")));
            Assert.StartsWith("version: 3.7", File.ReadAllText(Path.Combine(InstallPath(Id), "mod_info.yaml")));
            Assert.False(GameAsksForRestart(Entry()));
            Assert.Equal(WorkshopSync.Kind.None, Decide().Kind);
        }

        [Theory]
        [InlineData(WorkshopSync.NotInstalled)]
        [InlineData(WorkshopSync.ReinstallPending)]
        [InlineData(WorkshopSync.CannotInstall)]
        public void AStatusTheGameReinstallsIsReinstalled(int status)
        {
            Game(status: status, copy: null);
            Assert.True(GameAsksForRestart(Entry()));
            Assert.True(Run());
            var e = Entry();
            Assert.Equal(WorkshopSync.Installed, e.Status);
            Assert.Null(e.Node["reinstall_path"]);
            Assert.False(GameAsksForRestart(e));
        }

        [Fact]
        public void UninstallPendingIsInstalledAnewTurnedOff()
        {
            // (The game uninstalls and drops it first, then adds Steam's item anew, off.)
            Game(status: WorkshopSync.UninstallPending);
            Assert.True(Decide() is { Kind: WorkshopSync.Kind.Reinstall, Off: true });
            Assert.True(Run());
            var e = Entry();
            Assert.Equal(WorkshopSync.Installed, e.Status);
            Assert.False(e.OnFor("") || e.OnFor("EXPANSION1_ID"));
        }

        [Fact]
        public void OtherKindsOfContentAreReinstalled()
        {
            Game(copy: "strings too");
            Assert.True(GameAsksForRestart(Entry()));
            Assert.True(Decide() is { Kind: WorkshopSync.Kind.Reinstall } s && s.Why.StartsWith("content"));
            Assert.True(Run());
            Assert.False(File.Exists(Path.Combine(InstallPath(Id), "strings", "en.po")));
            Assert.False(GameAsksForRestart(Entry()));
        }

        [Fact]
        public void ARollBackIsKept()
        {
            // Rolled back: label.version the upload's, other files of the same kinds. The game
            // keeps it, and so does the sync.
            Game(copy: "rolled back");
            Assert.False(GameAsksForRestart(Entry()));
            Assert.Equal(WorkshopSync.Kind.None, Decide().Kind);
            Assert.False(Run());
            Assert.Equal("older, same kinds", File.ReadAllText(Path.Combine(InstallPath(Id), "ShowRange.dll")));
        }

        [Fact]
        public void OnlyACurrentInstallOfSteamsIsUsed()
        {
            Game(version: Upload - 1000);
            foreach (var state in new[] { WorkshopItem.Subscribed, WorkshopItem.Subscribed | WorkshopItem.Installed | WorkshopItem.Downloading, WorkshopItem.Subscribed | WorkshopItem.Installed | WorkshopItem.NeedsUpdate })
            {
                steam.Items[Id] = steam.Items[Id] with { State = state };
                Assert.Equal(WorkshopSync.Kind.None, Decide().Kind);
            }
            // Installed, but older than the upload the details name: left to Update.
            steam.Items[Id] = new WorkshopItem(Id, WorkshopItem.Subscribed | WorkshopItem.Installed, steamFolder, 0, Upload - 86400);
            Assert.Equal(WorkshopSync.Kind.None, Decide().Kind);
            Assert.False(Run());
        }

        [Fact]
        public void UnsubscribedIsRemovedAsTheGameRemovesIt()
        {
            Game();
            Assert.Equal(WorkshopSync.Kind.Remove, Decide(subscribed: []).Kind);
            Assert.True(Run(subscribed: []));
            Assert.Equal(["MyMod"], ModsFile.Read(ModsFile.PathIn(settings), out _)!.Entries.Select(e => e.Id));
            Assert.False(Directory.Exists(InstallPath(Id)));
            // Never a Local mod's folder.
            Assert.True(Directory.Exists(Path.Combine(settings, "mods", "Local", "MyMod")));
            Assert.Single(log, l => l.Contains("removed (unsubscribed)"));
        }

        [Fact]
        public void UnsubscribedWithAHeldFolderIsUninstallPending()
        {
            if (OperatingSystem.IsWindows()) return;
            Game();
            Write(InstallPath(Id), "held/x.dll", "x");
            File.SetUnixFileMode(Path.Combine(InstallPath(Id), "held"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.False(Run(subscribed: []));
            var e = Entry();
            Assert.Equal(WorkshopSync.UninstallPending, e.Status);
            Assert.False(e.OnFor("EXPANSION1_ID"));
        }

        [Fact]
        public void LocalAndCorruptEntriesAreLeftAlone()
        {
            Game(status: WorkshopSync.Corrupted, version: 1);
            Assert.Equal(WorkshopSync.Kind.None, Decide().Kind);
            var local = ModsFile.Read(ModsFile.PathIn(settings), out _)!.Entries.Single(e => e.Id == "MyMod");
            Assert.Equal(WorkshopSync.Kind.None, WorkshopSync.Decide(local, new HashSet<ulong>(), null, null, "").Kind);
        }

        [Fact]
        public void UpdateBeforePlayOffWritesNothing()
        {
            Game(version: Upload - 1000, status: WorkshopSync.ReinstallPending);
            var before = File.ReadAllText(ModsFile.PathIn(settings));
            Assert.False(Run(updateBeforePlay: false));
            Assert.False(Run(updateBeforePlay: false, subscribed: []));
            Assert.Equal(before, File.ReadAllText(ModsFile.PathIn(settings)));
            Assert.True(Directory.Exists(InstallPath(Id)));
            Assert.Empty(log);
            // On, the same folder is synced.
            Assert.True(Run(updateBeforePlay: true));
        }

        [Fact]
        public void TheGameRunningWritesNothing()
        {
            Game(version: Upload - 1000);
            var before = File.ReadAllText(ModsFile.PathIn(settings));
            Assert.False(Run(running: true));
            Assert.False(Run(running: true, subscribed: []));
            Assert.Equal(before, File.ReadAllText(ModsFile.PathIn(settings)));
        }

        /// Moono's own Workshop item (its moono.json marker) is never a mod: the sync neither
        /// reinstalls it from Steam's install nor removes the game's copy (the original game's,
        /// which runs its loader), and GameModCopy refuses to install it.
        [Fact]
        public void MoonosOwnItemIsNeverSynced()
        {
            Game(version: Upload - 1000, copy: "rolled back");
            Write(steamFolder, "moono.json", "{\"workshopItem\": \"oni-moono\"}");
            Write(InstallPath(Id), "moono.json", "{\"workshopItem\": \"oni-moono\"}");
            Assert.True(WorkshopSync.IsMoonoItem(steam.Item(Id), InstallPath(Id)));
            var before = File.ReadAllText(ModsFile.PathIn(settings));
            Assert.False(Run());
            // Unsubscribed, with Steam's install gone: the game's copy still tells it.
            steam.Items.Remove(Id);
            Assert.True(WorkshopSync.IsMoonoItem(steam.Item(Id), InstallPath(Id)));
            Assert.False(Run(subscribed: []));
            Assert.Equal(before, File.ReadAllText(ModsFile.PathIn(settings)));
            Assert.Equal("older, same kinds", File.ReadAllText(Path.Combine(InstallPath(Id), "ShowRange.dll")));
            Assert.Empty(log);
            Assert.NotNull(new GameModCopy(settings, () => false, records).Install(Id, steamFolder, Upload, "Moono"));
            Assert.NotNull(new GameModCopy(settings, () => false, records).Remove(Id));
            Assert.Equal(before, File.ReadAllText(ModsFile.PathIn(settings)));
            // Any other item: not Moono's, the marker missing or another item's.
            Write(steamFolder, "moono.json", "{\"workshopItem\": \"something-else\"}");
            Assert.False(WorkshopSync.IsMoonoItem(new WorkshopItem(Id, WorkshopItem.Installed, steamFolder, 0, 0), null));
            Assert.False(WorkshopSync.IsMoonoItem(new WorkshopItem(Id, 0, null, 0, 0), null));
        }

        [Fact]
        public void NewSubscriptionsAreAddedWithUpdateBeforePlayOnly()
        {
            var updates = new ModUpdates(steam, new GameModCopy(settings, () => false, records), Path.Combine(dir, "staging"), log.Add);
            var rows = new List<(ulong, bool)> { (Id, true), (Other, false) };
            Assert.Empty(WorkshopSync.ToAdd(false, rows, updates));
            Assert.Equal([Id], WorkshopSync.ToAdd(true, rows, updates));
            updates.Add(Id, "A", 0);
            Assert.Empty(WorkshopSync.ToAdd(true, rows, updates));
        }

        sealed class Steam : IWorkshop
        {
            public readonly Dictionary<ulong, WorkshopItem> Items = new();
            public bool LoggedOn => true;
            public WorkshopItem Item(ulong id) => Items.TryGetValue(id, out var i) ? i : new WorkshopItem(id, 0, null, 0, 0);
            public (ulong Done, ulong Total) Progress(ulong id) => (0, 0);
            public bool Download(ulong id) => true;
            public List<(ulong Id, int Result)> TakeDownloadResults() => [];
            public ulong QueryDetails(IReadOnlyList<ulong> ids, uint maxAge, bool longDescription) => 0;
            public DetailsAnswer? TakeDetails(ulong call) => null;
            public bool DownloadFile(ulong file, string path) => false;
            public (ulong Done, ulong Total) FileProgress(ulong file) => (0, 0);
            public List<(ulong File, int Result)> TakeFileResults() => [];
        }
    }
}
