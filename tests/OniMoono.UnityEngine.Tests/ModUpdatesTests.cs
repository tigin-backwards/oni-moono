#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// The launcher's mod updates (ModUpdates) against a made-up Steam: each path from Steam's
    /// download to the game's copy, and each way it fails without waiting for ever.
    public sealed class ModUpdatesTests : IDisposable
    {
        const ulong Id = 1234, File = 99;
        const uint Upload = 1_800_000_000;
        readonly string dir = Directory.CreateTempSubdirectory("mod-updates-").FullName;
        readonly FakeSteam steam = new();
        readonly FakeGame game = new();
        readonly List<string> log = new();
        readonly ModUpdates updates;
        long now = 1_000_000;

        public ModUpdatesTests()
        {
            updates = new ModUpdates(steam, game, Path.Combine(dir, "staging"), log.Add);
            steam.Zip = MakeZip(Path.Combine(dir, "steam", "mod.zip"), "new");
            steam.Details = new WorkshopDetails(Id, "Mod", "", Upload, null, 1, File, new FileInfo(steam.Zip).Length);
            steam.State = WorkshopItem.Subscribed | WorkshopItem.Installed | WorkshopItem.NeedsUpdate;
            steam.InstalledAt = Upload - 86400;
        }

        public void Dispose() => Directory.Delete(dir, true);

        static string MakeZip(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.Delete(path);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using (var w = new StreamWriter(zip.CreateEntry("mod_info.yaml").Open())) w.Write("version: " + text);
            return path;
        }

        ModUpdate Run(int seconds = 1)
        {
            for (int i = 0; i < seconds * 10; i++)
            {
                now += 100;
                steam.Step(now);
                updates.Tick(now);
            }
            return updates.Of(Id)!;
        }

        /// Steam downloads it: its install, now current, becomes the game's copy.
        void SteamFinishes(uint installedAt)
        {
            steam.State = WorkshopItem.Subscribed | WorkshopItem.Installed;
            steam.InstalledAt = installedAt;
            steam.DownloadResults.Add((Id, 1));
        }

        [Fact]
        public void SteamsDownloadBecomesTheGamesCopy()
        {
            var u = updates.Start(Id, "Mod", now);
            Assert.Equal(1, steam.Downloads);
            SteamFinishes(Upload + 5);
            Run();
            Assert.Equal(UpdatePhase.Updated, u.Phase);
            Assert.Equal((steam.Zip, Upload), (game.Source, game.Version));
            Assert.Equal(0, steam.FileDownloads);
        }

        [Fact]
        public void SteamOkButStillOldDownloadsTheUploadDirectly()
        {
            var u = updates.Start(Id, "Mod", now);
            SteamFinishes(Upload - 86400);
            Run();
            Assert.Equal(1, steam.FileDownloads);
            Assert.True(u.Direct);
            System.IO.File.WriteAllText(steam.Zip!, "Steam's stale copy");
            steam.FinishFile(1, from: MakeZip(Path.Combine(dir, "upload.zip"), "new"));
            Run();
            Assert.Equal(UpdatePhase.Updated, u.Phase);
            Assert.EndsWith(Id + ".zip", game.Source);
            Assert.Equal(Upload, game.Version);
            // Steam's legacy file is the upload now, swapped in with nothing left beside it.
            Assert.Equal(System.IO.File.ReadAllBytes(Path.Combine(dir, "upload.zip")), System.IO.File.ReadAllBytes(steam.Zip!));
            Assert.False(System.IO.File.Exists(steam.Zip + ".download") || System.IO.File.Exists(steam.Zip + ".bak"));
        }

        /// Files may be missing (WorkshopFiles): a legacy item's file gone, its folder too. Steam
        /// still names it and never fetches it again (DownloadItem answers OK, downloading
        /// nothing), so the upload is downloaded directly and put back as Steam's file.
        [Fact]
        public void ALegacyFileGoneIsDownloadedAndPutBack()
        {
            steam.State = WorkshopItem.Subscribed | WorkshopItem.Installed;
            steam.InstalledAt = Upload;
            var upload = MakeZip(Path.Combine(dir, "upload.zip"), "new");
            steam.Zip = Path.Combine(dir, "steam", "item", "15193439501614940278_legacy.bin");
            var u = updates.Start(Id, "Mod", now);
            Assert.True(u.Direct);
            Assert.Contains(log, l => l.Contains("Steam's install is missing"));
            steam.FinishFile(1, from: upload);
            Run();
            Assert.Equal(UpdatePhase.Updated, u.Phase);
            Assert.Equal(System.IO.File.ReadAllBytes(upload), System.IO.File.ReadAllBytes(steam.Zip!));
        }

        /// A SteamPipe item's folder lacking files: Steam checks and fetches them on a
        /// DownloadItem, asked once; then its install becomes the game's copy. Still lacking
        /// after that: the direct path.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ASteamPipeFolderLackingFilesAsksSteamOnce(bool steamFetches)
        {
            bool whole = false;
            var folder = Path.Combine(dir, "steam", "pipe");
            Directory.CreateDirectory(folder);
            steam.Zip = folder;
            steam.State = WorkshopItem.Subscribed | WorkshopItem.Installed;
            steam.InstalledAt = Upload;
            var repairing = new ModUpdates(steam, game, Path.Combine(dir, "staging"), log.Add, steamProblem: id => whole ? null : "Steam's folder of it holds 10 bytes of the 20 Steam recorded");
            var u = repairing.Start(Id, "Mod", now);
            Assert.Equal(1, steam.Downloads);
            Assert.False(u.Direct);
            Assert.Contains(log, l => l.Contains("Steam asked to check and download its files"));
            whole = steamFetches;
            steam.DownloadResults.Add((Id, 1));
            for (int i = 0; i < 10; i++) repairing.Tick(now += 100);
            Assert.Equal(1, steam.Downloads);
            if (steamFetches)
            {
                Assert.Equal(UpdatePhase.Updated, u.Phase);
                Assert.Equal(folder, game.Source);
            }
            else Assert.True(u.Direct);
        }

        [Fact]
        public void SteamsErrorDownloadsTheUploadDirectly()
        {
            var u = updates.Start(Id, "Mod", now);
            steam.DownloadResults.Add((Id, 2));
            Run();
            Assert.True(u.Direct);
            Assert.Contains(log, l => l.Contains("EResult 2"));
            steam.FinishFile(1);
            Assert.Equal(UpdatePhase.Updated, Run().Phase);
        }

        [Fact]
        public void SteamHavingNothingToDoWithAnOldInstallDownloadsDirectly()
        {
            steam.State = WorkshopItem.Subscribed | WorkshopItem.Installed;
            var u = updates.Start(Id, "Mod", now);
            Assert.Equal(0, steam.Downloads);
            Assert.True(u.Direct);
        }

        [Fact]
        public void OfflineFailsAtOnce()
        {
            steam.Online = false;
            var u = updates.Start(Id, "Mod", now);
            Assert.Equal((UpdatePhase.Failed, "offline"), (u.Phase, u.Failure));
            Assert.Equal(0, steam.Downloads);
        }

        [Fact]
        public void ARemovedItemIsNotOnTheWorkshop()
        {
            steam.Details = steam.Details! with { Result = 9 };
            var u = updates.Start(Id, "Mod", now);
            Assert.Equal((UpdatePhase.Failed, "not on the Workshop"), (u.Phase, u.Failure));
        }

        [Fact]
        public void AStallAsksSteamOnceMoreThenDownloadsDirectly()
        {
            var u = updates.Start(Id, "Mod", now);
            Run(31);
            Assert.Equal(2, steam.Downloads);
            Assert.False(u.Direct);
            Run(31);
            Assert.Equal(2, steam.Downloads);
            Assert.True(u.Direct);
            // The direct download stalls too: it fails rather than waits.
            Run(61);
            Assert.Equal(UpdatePhase.Failed, u.Phase);
            Assert.False(updates.Running);
        }

        [Fact]
        public void ABusyItemIsNotAskedForAgain()
        {
            steam.State |= WorkshopItem.Downloading;
            updates.Start(Id, "Mod", now);
            Assert.Equal(0, steam.Downloads);
        }

        [Fact]
        public void ADownloadOfTheWrongSizeFails()
        {
            var u = updates.Start(Id, "Mod", now);
            steam.DownloadResults.Add((Id, 2));
            Run();
            steam.FinishFile(1, extra: true);
            Run();
            Assert.Equal(UpdatePhase.Failed, u.Phase);
            Assert.Contains("bytes", u.Failure);
        }

        [Fact]
        public void ADownloadThatIsNotAZipFails()
        {
            var u = updates.Start(Id, "Mod", now);
            steam.DownloadResults.Add((Id, 2));
            Run();
            steam.FinishFile(1, garbage: true);
            Run();
            Assert.Equal((UpdatePhase.Failed, "the download isn't a zip"), (u.Phase, u.Failure));
        }

        [Fact]
        public void TheDirectDownloadsErrorFails()
        {
            var u = updates.Start(Id, "Mod", now);
            steam.DownloadResults.Add((Id, 2));
            Run();
            steam.FileResults.Add((File, 3));
            Assert.Equal((UpdatePhase.Failed, "offline"), (Run().Phase, u.Failure));
        }

        [Fact]
        public void SteamsFileIsLeftAloneWhenItsInstallWasCurrent()
        {
            var before = System.IO.File.ReadAllBytes(steam.Zip!);
            updates.Start(Id, "Mod", now);
            SteamFinishes(Upload + 5);
            Run();
            Assert.Equal(before, System.IO.File.ReadAllBytes(steam.Zip!));
            Assert.DoesNotContain(log, l => l.Contains("Steam's file replaced"));
        }

        [Fact]
        public void TheGameRunningDefersTheInstall()
        {
            game.Running = true;
            var u = updates.Start(Id, "Mod", now);
            SteamFinishes(Upload + 5);
            Run();
            Assert.Equal(UpdatePhase.WaitingForGame, u.Phase);
            Assert.False(updates.Running); // Play doesn't wait for it.
            Assert.Null(game.Source);
            game.Running = false;
            Run(2);
            Assert.Equal(UpdatePhase.Updated, u.Phase);
        }

        [Fact]
        public void ACopyNotTheGamesIsOutOfDateByItsLabelVersion()
        {
            var item = new WorkshopItem(Id, WorkshopItem.Subscribed | WorkshopItem.Installed, null, 0, Upload + 5);
            var details = new WorkshopDetails(Id, "Mod", "", Upload, null);
            Assert.True(ModUpdates.OutOfDate(item, details, Upload - 100));
            Assert.False(ModUpdates.OutOfDate(item, details, Upload));
            // Without the game's label version: Steam's install decides.
            Assert.False(ModUpdates.OutOfDate(item, details, 1));
            Assert.True(ModUpdates.OutOfDate(item with { InstalledAt = Upload - 3600 }, details, 1));
        }

        [Fact]
        public void AnInstallIsRecordedWithItsUpload()
        {
            updates.Start(Id, "Mod", now);
            SteamFinishes(Upload + 5);
            Run();
            Assert.Equal((Id, File, Upload, steam.Zip), game.Records.Single());
        }

        [Fact]
        public void TheRecordDecidesOutOfDate()
        {
            var item = new WorkshopItem(Id, WorkshopItem.Subscribed | WorkshopItem.Installed | WorkshopItem.NeedsUpdate, null, 0, Upload - 86400);
            var details = new WorkshopDetails(Id, "Mod", "", Upload, null, 1, File, 10);
            var record = new OniMoono.Mods.ModRecord { Id = Id, File = File, Updated = Upload };
            // Steam's flag and its old date are hints: the record says this upload is installed.
            Assert.False(ModUpdates.OutOfDate(item, details, Upload, record));
            // Another upload, or a game copy unpacked since by the game.
            Assert.True(ModUpdates.OutOfDate(item, details with { File = File + 1 }, Upload, record));
            Assert.True(ModUpdates.OutOfDate(item, details with { Updated = Upload + 60 }, Upload, record));
            Assert.True(ModUpdates.OutOfDate(item, details, Upload - 100, record));
            // No record: as before (here Steam's flag, without the game's label version).
            Assert.True(ModUpdates.OutOfDate(item, details, 1, null));
        }

        [Fact]
        public void ARecordOfAnOlderUploadIsStaleWhenSteamAndTheGameUpdatedTheMod()
        {
            var steamCurrent = new WorkshopItem(Id, WorkshopItem.Subscribed | WorkshopItem.Installed, null, 0, Upload + 5);
            var details = new WorkshopDetails(Id, "Mod", "", Upload, null, 1, File + 1, 10);
            var record = new OniMoono.Mods.ModRecord { Id = Id, File = File, Updated = Upload - 86400 };
            Assert.False(ModUpdates.OutOfDate(steamCurrent, details, Upload, record, out bool stale));
            Assert.True(stale);
            // Steam's install older, or the game's copy older: out of date, the record kept.
            Assert.True(ModUpdates.OutOfDate(steamCurrent with { InstalledAt = Upload - 86400 }, details, Upload, record, out stale));
            Assert.False(stale);
            Assert.True(ModUpdates.OutOfDate(steamCurrent, details, Upload - 86400, record, out stale));
            Assert.False(stale);
        }

        [Fact]
        public void WithoutARecordAGameCopyOverAStaleSteamInstallIsOutOfDate()
        {
            // The game unpacked Steam's old file under the new label.version.
            var stale = new WorkshopItem(Id, WorkshopItem.Subscribed | WorkshopItem.Installed, null, 0, Upload - 86400);
            var details = new WorkshopDetails(Id, "Mod", "", Upload, null, 1, File, 10);
            Assert.True(ModUpdates.OutOfDate(stale, details, Upload));
            Assert.False(ModUpdates.OutOfDate(stale with { InstalledAt = Upload + 5 }, details, Upload));
        }

        [Fact]
        public void PlayWaitsForTheCheckBeforeDecidingOnUpdates()
        {
            Assert.Equal(ModUpdates.PlayStep.Play, ModUpdates.OnPlay(false, checking: true, false, 3));
            Assert.Equal(ModUpdates.PlayStep.WaitForCheck, ModUpdates.OnPlay(true, checking: true, false, 0));
            Assert.Equal(ModUpdates.PlayStep.CheckFailed, ModUpdates.OnPlay(true, false, checkFailed: true, 3));
            Assert.Equal(ModUpdates.PlayStep.Update, ModUpdates.OnPlay(true, false, false, 2));
            Assert.Equal(ModUpdates.PlayStep.Play, ModUpdates.OnPlay(true, false, false, 0));
        }

        [Fact]
        public void AFailureSaysWhatAndWhy()
        {
            Assert.Equal("Couldn't check for updates (Steam is offline)", ModUpdates.FailureLine(true, "Steam is offline", []));
            Assert.Equal("Couldn't check for updates", ModUpdates.FailureLine(true, null, []));
            Assert.Equal("Couldn't update DGSM (Steam error 2)", ModUpdates.FailureLine(false, null, [("DGSM", "Steam error 2")]));
            Assert.Equal("Couldn't update 3 mods: A (offline), B (timed out) and 1 more",
                ModUpdates.FailureLine(false, null, [("A", "offline"), ("B", "timed out"), ("C", "not on the Workshop")]));
        }

        [Fact]
        public void ALockedOldCopyLeavesTheNewCopyWithItsVersion()
        {
            if (OperatingSystem.IsWindows()) return; // (a held file blocks the move there: the install fails whole)
            var settings = Path.Combine(dir, "locked");
            var folder = Path.Combine(settings, "mods", "Steam", Id.ToString());
            var held = Path.Combine(folder, "held");
            Directory.CreateDirectory(held);
            System.IO.File.WriteAllText(Path.Combine(held, "x.dll"), "old");
            System.IO.File.WriteAllText(Path.Combine(settings, "mods", "mods.json"), $$"""
                {"version":1,"mods":[{"label":{"distribution_platform":1,"id":"{{Id}}","title":"Mod","version":1700000000},"status":1,"enabled":false,"enabledForDlc":[""],"crash_count":0,"reinstall_path":null,"staticID":"m"}]}
                """);
            // Its old files can't be deleted (as a program holding them on Windows).
            System.IO.File.SetUnixFileMode(held, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                Assert.Null(new GameModCopy(settings, () => false, Path.Combine(dir, "records.json")).Install(Id, steam.Zip!, Upload));
                Assert.Equal("version: new", System.IO.File.ReadAllText(Path.Combine(folder, "mod_info.yaml")));
                var entry = JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(settings, "mods", "mods.json")))!["mods"]![0]!;
                Assert.Equal((long)Upload, entry["label"]!["version"]!.GetValue<long>());
                Assert.True(Directory.Exists(folder + ".moono-old"));
            }
            finally
            {
                System.IO.File.SetUnixFileMode(Path.Combine(folder + ".moono-old", "held"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        [Fact]
        public void RecordsAreWrittenWholeAndReadBack()
        {
            var path = Path.Combine(dir, "oni-moono", OniMoono.Mods.ModRecords.FileName);
            var all = new Dictionary<ulong, OniMoono.Mods.ModRecord>
            {
                [Id] = new() { Id = Id, File = File, Updated = Upload, Sha256 = new string('a', 64), Written = "2026-12-08T00:00:00Z" },
                [7] = new() { Id = 7, File = 8, Updated = 9, Sha256 = new string('b', 64), Written = "x" },
            };
            OniMoono.Mods.ModRecords.Write(path, all);
            OniMoono.Mods.ModRecords.Write(path, all);
            var back = OniMoono.Mods.ModRecords.Read(path);
            Assert.Equal(2, back.Count);
            Assert.Equal((File, Upload, new string('a', 64)), (back[Id].File, back[Id].Updated, back[Id].Sha256));
            Assert.False(System.IO.File.Exists(path + ".tmp"));
            Assert.Empty(OniMoono.Mods.ModRecords.Read(Path.Combine(dir, "none.json")));
        }

        [Fact]
        public void AZipAndItsUnpackedFolderHashTheSame()
        {
            var zip = Path.Combine(dir, "content.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry("mod_info.yaml").Open())) w.Write("version: 1");
                using (var w = new StreamWriter(z.CreateEntry("archived_versions/old/mod.dll").Open())) w.Write("old");
                z.CreateEntry("empty/");
            }
            var folder = Path.Combine(dir, "unpacked");
            ZipFile.ExtractToDirectory(zip, folder);
            var hash = OniMoono.Mods.ModRecords.ContentHash(zip);
            Assert.Equal(hash, OniMoono.Mods.ModRecords.ContentHash(folder));
            System.IO.File.WriteAllText(Path.Combine(folder, "mod_info.yaml"), "version: 2");
            Assert.NotEqual(hash, OniMoono.Mods.ModRecords.ContentHash(folder));
        }

        /// A game folder whose Workshop copy of the mod has `files`, with its mods.json entry.
        string GameWith(params (string Name, string Text)[] files)
        {
            var settings = Path.Combine(dir, "game");
            var folder = Path.Combine(settings, "mods", "Steam", Id.ToString());
            foreach (var (name, text) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, name))!);
                System.IO.File.WriteAllText(Path.Combine(folder, name), text);
            }
            System.IO.File.WriteAllText(Path.Combine(settings, "mods", "mods.json"), $$"""
                {"version":1,"mods":[{"label":{"distribution_platform":1,"id":"{{Id}}","title":"Mod","version":1700000000},"status":1,"enabled":true,"enabledForDlc":[""],"crash_count":0,"reinstall_path":null,"staticID":"m"}]}
                """);
            return folder;
        }

        /// Steam's folder of the upload: code, a content folder, its yaml and a file of the old
        /// copy's name.
        string UploadFolder()
        {
            var steamDir = Path.Combine(dir, "steam", "upload");
            foreach (var (name, text) in new[] { ("mod_info.yaml", "version: 2\n"), ("Mod.dll", "new"), ("anim/new/a.png", "png"), ("shared.json", "upload's") })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(steamDir, name))!);
                System.IO.File.WriteAllText(Path.Combine(steamDir, name), text);
            }
            return steamDir;
        }

        static List<string> FilesOf(string folder) =>
            Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();

        /// A Workshop upload's zip names its folders with `\` (Windows' zip tools): unpacked into
        /// folders on every system, as the game does, never into files named `a\b`.
        [Fact]
        public void AZipsBackslashNamesAreFolders()
        {
            var upload = Path.Combine(dir, "upload_legacy.bin");
            using (var zip = ZipFile.Open(upload, ZipArchiveMode.Create))
                foreach (var name in new[] { "mod.yaml", @"translations\de.po", @"archived_versions\U57\Mod.dll" })
                    using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write(name);
            Assert.Null(new GameModCopy(Path.Combine(dir, "game"), () => false, Path.Combine(dir, "records.json")).Install(Id, upload, Upload));
            Assert.Equal(["archived_versions/U57/Mod.dll", "mod.yaml", "translations/de.po"], FilesOf(Path.Combine(dir, "game", "mods", "Steam", Id.ToString())));
        }

        [Fact]
        public void AnUpdateKeepsTheModsConfigFilesButNoOldCodeOrContent()
        {
            var folder = GameWith(("mod.yaml", "title: Old\n"), ("mod_info.yaml", "version: 1\n"), ("Old.dll", "old"), ("Mod.dll", "old"),
                ("config.json", "{\"mine\":1}"), ("Settings/user.xml", "<mine/>"), ("shared.json", "mine"),
                ("anim/old/a.png", "old"), ("strings/de.po", "old"), ("de.po", "old"), ("worldgen/x.yaml", "old"),
                ("archived_versions/v1/Mod.dll", "old"), ("archived_versions/v1/config.json", "old"));
            var upload = UploadFolder();
            Assert.Null(new GameModCopy(Path.Combine(dir, "game"), () => false, Path.Combine(dir, "records.json")).Install(Id, upload, Upload));
            Assert.Equal(["Mod.dll", "Settings/user.xml", "anim/new/a.png", "config.json", "mod_info.yaml", "shared.json"], FilesOf(folder));
            // The upload's files win; the mod's own are kept.
            Assert.Equal(("new", "version: 2\n", "upload's"), (System.IO.File.ReadAllText(Path.Combine(folder, "Mod.dll")), System.IO.File.ReadAllText(Path.Combine(folder, "mod_info.yaml")), System.IO.File.ReadAllText(Path.Combine(folder, "shared.json"))));
            Assert.Equal(("{\"mine\":1}", "<mine/>"), (System.IO.File.ReadAllText(Path.Combine(folder, "config.json")), System.IO.File.ReadAllText(Path.Combine(folder, "Settings", "user.xml"))));
            // The game finds Steam's kinds of content (no reinstall at its start).
            Assert.Equal(WorkshopSync.Kinds(upload), WorkshopSync.Kinds(folder));
            Assert.False(Directory.Exists(folder + ".moono-new") || Directory.Exists(folder + ".moono-old"));
        }

        [Fact]
        public void ConfigFilesThatWouldChangeTheKindsOfContentAreNotKept()
        {
            var folder = GameWith(("mod_info.yaml", "version: 1\n"), ("config.json", "mine"), ("other.txt", "mine"));
            var log = new List<string>();
            // (A kind the game would find in a carried file: none of CarriesOver's today.)
            string? Kinds(string path) => WorkshopSync.Kinds(path) + (System.IO.File.Exists(Path.Combine(path, "config.json")) ? ";made-up" : "");
            var upload = UploadFolder();
            Assert.Null(new GameModCopy(Path.Combine(dir, "game"), () => false, Path.Combine(dir, "records.json"), log.Add, Kinds).Install(Id, upload, Upload));
            Assert.Equal(["Mod.dll", "anim/new/a.png", "mod_info.yaml", "shared.json"], FilesOf(folder));
            Assert.Equal(Kinds(upload), Kinds(folder));
            Assert.Single(log, l => l.Contains("config files not kept") && l.Contains("made-up"));
        }

        [Fact]
        public void AFailedUpdateLeavesTheOldCopyAsItWas()
        {
            var folder = GameWith(("mod_info.yaml", "version: 1\n"), ("Mod.dll", "old"), ("config.json", "mine"));
            var before = OniMoono.Mods.ModRecords.ContentHash(folder);
            // mods.json unreadable: found after the new copy is made and the config carried over.
            System.IO.File.WriteAllText(Path.Combine(dir, "game", "mods", "mods.json"), "{ not json");
            Assert.NotNull(new GameModCopy(Path.Combine(dir, "game"), () => false, Path.Combine(dir, "records.json")).Install(Id, UploadFolder(), Upload));
            Assert.Equal(before, OniMoono.Mods.ModRecords.ContentHash(folder));
            Assert.False(Directory.Exists(folder + ".moono-new") || Directory.Exists(folder + ".moono-old"));
        }

        [Fact]
        public void TheGamesCopyIsReplacedWholeWithTheUploadsVersion()
        {
            var settings = Path.Combine(dir, "game");
            var folder = Path.Combine(settings, "mods", "Steam", Id.ToString());
            Directory.CreateDirectory(folder);
            System.IO.File.WriteAllText(Path.Combine(folder, "old.dll"), "old");
            System.IO.File.WriteAllText(Path.Combine(settings, "mods", "mods.json"), $$"""
                {"version":1,"mods":[{"label":{"distribution_platform":1,"id":"{{Id}}","title":"Mod","version":1700000000},"status":3,"enabled":false,"enabledForDlc":[""],"crash_count":0,"reinstall_path":"x","staticID":"m"}]}
                """);
            Assert.Null(new GameModCopy(settings, () => false, Path.Combine(dir, "records.json")).Install(Id, steam.Zip!, Upload));
            Assert.False(System.IO.File.Exists(Path.Combine(folder, "old.dll")));
            Assert.Equal("version: new", System.IO.File.ReadAllText(Path.Combine(folder, "mod_info.yaml")));
            var entry = JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(settings, "mods", "mods.json")))!["mods"]![0]!;
            Assert.Equal((long)Upload, entry["label"]!["version"]!.GetValue<long>());
            Assert.Equal(1, entry["status"]!.GetValue<int>());
            Assert.Null(entry["reinstall_path"]);
            Assert.False(Directory.Exists(folder + ".moono-new") || Directory.Exists(folder + ".moono-old"));
        }

        [Fact]
        public void SteamsDownloadResultIsReadAtThisSystemsOffsets()
        {
            var p = new byte[24];
            BitConverter.GetBytes(457140U).CopyTo(p, 0);
            int at = OperatingSystem.IsWindows() ? 8 : 4;
            BitConverter.GetBytes(Id).CopyTo(p, at);
            BitConverter.GetBytes(15).CopyTo(p, at + 8);
            Assert.Equal((Id, 15), LauncherSteam.DownloadResult(p));
            BitConverter.GetBytes(1U).CopyTo(p, 0);
            Assert.Null(LauncherSteam.DownloadResult(p));
        }

        [Fact]
        public void SteamsSubscriptionChangesAreReadAtThisSystemsOffsets()
        {
            // RemoteStoragePublishedFileSubscribed_t / …Unsubscribed_t: the item, then the app
            // (12 bytes packed by 4, 16 by 8).
            var p = new byte[OperatingSystem.IsWindows() ? 16 : 12];
            BitConverter.GetBytes(Id).CopyTo(p, 0);
            BitConverter.GetBytes(457140U).CopyTo(p, 8);
            Assert.Equal(Id, LauncherSteam.SubscriptionChange(1321, p));
            Assert.Equal(Id, LauncherSteam.SubscriptionChange(1322, p));
            BitConverter.GetBytes(1U).CopyTo(p, 8);
            Assert.Null(LauncherSteam.SubscriptionChange(1321, p));
            Assert.Null(LauncherSteam.SubscriptionChange(1321, p.AsSpan(0, 8)));
            // ItemInstalled_t: the app, then the item (as DownloadItemResult_t).
            var installed = new byte[16];
            BitConverter.GetBytes(457140U).CopyTo(installed, 0);
            BitConverter.GetBytes(Id).CopyTo(installed, OperatingSystem.IsWindows() ? 8 : 4);
            Assert.Equal(Id, LauncherSteam.SubscriptionChange(3405, installed));
            BitConverter.GetBytes(1U).CopyTo(installed, 0);
            Assert.Null(LauncherSteam.SubscriptionChange(3405, installed));
        }

        [Fact]
        public void TheUploadsFileAndSizeAreReadAtThisSystemsOffsets()
        {
            var d = new byte[10240];
            BitConverter.GetBytes(Id).CopyTo(d, 0);
            BitConverter.GetBytes(9).CopyTo(d, 8);
            int file = OperatingSystem.IsWindows() ? 9216 : 9208;
            BitConverter.GetBytes(0xABCDUL).CopyTo(d, file);
            BitConverter.GetBytes(123456).CopyTo(d, file + 276);
            var details = LauncherSteam.Parse(d, null);
            Assert.Equal((9, 0xABCDUL, 123456L, false), (details.Result, details.File, details.FileSize, details.OnWorkshop));
        }

        [Fact]
        public void AnUpdateAsksTheWorkshopUncachedFirst()
        {
            updates.Start(Id, "Mod", now);
            Assert.Equal(new[] { Id }, steam.Queries[0].Ids);
            Assert.Equal((0U, false), (steam.Queries[0].MaxAge, steam.Queries[0].Long));
        }

        [Fact]
        public void ACheckOf320ModsIsSevenQueries()
        {
            var ids = Enumerable.Range(1, 320).Select(i => (ulong)i).ToList();
            var check = new WorkshopCheck(steam, ids, 300, false, now, log.Add);
            while (!check.Ended) { now += 100; check.Tick(now); }
            Assert.True(check.Done);
            Assert.Equal(7, steam.Queries.Count);
            Assert.All(steam.Queries, q => Assert.Equal((300U, false), (q.MaxAge, q.Long)));
            Assert.Equal(320, check.Found.Count);
            Assert.Equal(20, steam.Queries[6].Ids.Length);
            Assert.Contains(log, l => l.Contains("7 queries"));
        }

        [Fact]
        public void LimitExceededBacksOffThenGivesUpKeepingWhatCame()
        {
            var ids = Enumerable.Range(1, 60).Select(i => (ulong)i).ToList();
            foreach (var r in new[] { 1, 25, 10, 25, 25 }) steam.QueryResults.Enqueue(r);
            var check = new WorkshopCheck(steam, ids, 0, false, now, log.Add);
            var sentAt = new List<long>();
            int sent = 0;
            while (!check.Ended)
            {
                check.Tick(now);
                if (steam.Queries.Count > sent) { sent = steam.Queries.Count; sentAt.Add(now); }
                now += 100;
            }
            Assert.True(check.Failed);
            Assert.Equal(5, steam.Queries.Count);
            // The second batch: at once, then after 2, 5 and 15 seconds.
            Assert.Equal(new long[] { 2000, 5000, 15000 }, sentAt.Skip(1).Zip(sentAt.Skip(2), (a, b) => b - a).Select(d => d / 100 * 100));
            Assert.Equal(50, check.Found.Count);
        }

        [Fact]
        public void NoAnswerCountsAsATryAndUpdatesFailWithoutWaitingForEver()
        {
            steam.Silent = true;
            var u = updates.Start(Id, "Mod", now);
            Run(80);
            Assert.Equal((UpdatePhase.Failed, "the Workshop didn't answer"), (u.Phase, u.Failure));
            Assert.Equal(4, steam.Queries.Count);
        }

        /// Steam's state just after a subscribe: subscribed, nothing installed yet.
        void JustSubscribed() => (steam.State, steam.InstalledAt) = (WorkshopItem.Subscribed, 0);

        [Fact]
        public void ANewSubscriptionIsAddedFromSteamsInstallOnceSteamHasIt()
        {
            JustSubscribed();
            var u = updates.Add(Id, "Mod", now);
            Assert.True(u.New);
            Assert.Equal(1, steam.Downloads); // (Steam hadn't queued it yet.)
            steam.State = WorkshopItem.Subscribed | WorkshopItem.Downloading;
            Run();
            Assert.Equal(UpdatePhase.Downloading, u.Phase);
            Assert.True(updates.Running); // Play waits for it.
            Assert.Null(game.Source);
            SteamFinishes(Upload + 5);
            Run();
            Assert.Equal(UpdatePhase.Updated, u.Phase);
            Assert.Equal((steam.Zip, Upload, "Mod"), (game.Source, game.Version, game.Title));
            Assert.Equal(0, steam.FileDownloads);
        }

        [Fact]
        public void ANewSubscriptionNeverTakesTheDirectPath()
        {
            JustSubscribed();
            var u = updates.Add(Id, "Mod", now);
            // Steam's download stalls: asked once more, then the add gives up (the game adds the
            // mod itself at its start) instead of downloading the upload beside Steam.
            Run(31);
            Assert.Equal(2, steam.Downloads);
            Run(31);
            Assert.Equal(UpdatePhase.Failed, u.Phase);
            Assert.Equal(0, steam.FileDownloads);
            Assert.Null(game.Source);
            // Steam's error too.
            Assert.True(updates.Forget(Id, out _) == false && updates.Of(Id) == null);
            var again = updates.Add(Id, "Mod", now);
            steam.DownloadResults.Add((Id, 2));
            Run();
            Assert.Equal((UpdatePhase.Failed, 0), (again.Phase, steam.FileDownloads));
        }

        [Fact]
        public void ANewSubscriptionWaitsForTheGameToClose()
        {
            JustSubscribed();
            game.Running = true;
            var u = updates.Add(Id, "Mod", now);
            SteamFinishes(Upload + 5);
            Run();
            Assert.Equal(UpdatePhase.WaitingForGame, u.Phase);
            Assert.Null(game.Source);
            game.Running = false;
            Run(2);
            Assert.Equal(UpdatePhase.Updated, u.Phase);
        }

        [Fact]
        public void ANewSubscriptionUnsubscribedIsForgottenWithItsCopy()
        {
            JustSubscribed();
            updates.Add(Id, "Mod", now);
            SteamFinishes(Upload + 5);
            Run();
            Assert.True(updates.Forget(Id, out var dropped));
            Assert.Equal(UpdatePhase.Updated, dropped!.Phase);
            Assert.Null(updates.Of(Id));
            // An update (not an add) isn't forgotten.
            updates.Start(Id, "Mod", now);
            Assert.False(updates.Forget(Id, out _));
            Assert.NotNull(updates.Of(Id));
        }

        /// Steam's install of a new subscription, a folder (as most items are).
        string SteamFolder()
        {
            var steamDir = Path.Combine(dir, "steam", Id.ToString());
            Directory.CreateDirectory(Path.Combine(steamDir, "anim"));
            System.IO.File.WriteAllText(Path.Combine(steamDir, "mod.yaml"), "title: Mod From Yaml\nstaticID: m\n");
            System.IO.File.WriteAllText(Path.Combine(steamDir, "mod_info.yaml"), "version: 1.2\nminimumSupportedBuild: 766861\n");
            System.IO.File.WriteAllText(Path.Combine(steamDir, "Mod.dll"), "dll");
            System.IO.File.WriteAllText(Path.Combine(steamDir, "anim", "a.png"), "png");
            return steamDir;
        }

        [Fact]
        public void ANewSubscriptionsEntryIsTheGamesAndTheGameFindsItCurrent()
        {
            var settings = Path.Combine(dir, "game");
            var records = Path.Combine(dir, "oni-moono", "records.json");
            Directory.CreateDirectory(Path.Combine(settings, "mods"));
            System.IO.File.WriteAllText(Path.Combine(settings, "mods", "mods.json"), """
                {"version":1,"mods":[{"label":{"distribution_platform":1,"id":"42","version":1700000000,"title":"Other"},"status":1,"enabled":true,"enabledForDlc":["EXPANSION1_ID"],"crash_count":0,"reinstall_path":null}]}
                """);
            var source = SteamFolder();
            var copy = new GameModCopy(settings, () => false, records);
            Assert.Null(copy.Install(Id, source, Upload, "Mod"));
            var path = ModsFile.PathIn(settings);
            var list = ModsFile.Read(path, out _)!;
            var entries = list.Entries.ToList();
            Assert.Equal(["42", Id.ToString()], entries.Select(e => e.Id));
            // The shape the game writes for a Steam mod, field for field, off.
            var node = entries[1].Node;
            Assert.Equal(["label", "status", "enabled", "enabledForDlc", "crash_count", "reinstall_path"], node.Select(kv => kv.Key));
            Assert.Equal(["distribution_platform", "id", "version", "title"], node["label"]!.AsObject().Select(kv => kv.Key));
            Assert.Equal((ModsFile.Steam, Id.ToString(), (long)Upload, "Mod From Yaml", 1), (entries[1].Platform, entries[1].Id, entries[1].Version, entries[1].Title, entries[1].Status));
            Assert.False(node["enabled"]!.GetValue<bool>());
            Assert.Empty(node["enabledForDlc"]!.AsArray());
            Assert.Null(node["reinstall_path"]);
            // KMod.Mod.Install's copy: label.install_path (mods/Steam/ID) holds Steam's folder whole,
            // so the game's content scan finds what it finds in Steam's (available_content equal).
            var installPath = Path.Combine(settings, "mods", "Steam", Id.ToString());
            Assert.Equal(OniMoono.Mods.ModRecords.ContentHash(source), OniMoono.Mods.ModRecords.ContentHash(installPath));
            // Turned on (as ModsModel.SetOn does it): only enabledForDlc changes; the copy stays.
            var fresh = ModsFile.Read(path, out _)!;
            ModsFile.Set(fresh.Entries.Single(e => e.Id == Id.ToString()), "EXPANSION1_ID", true);
            fresh.Write();
            var on = ModsFile.Read(path, out _)!.Entries.Single(e => e.Id == Id.ToString());
            Assert.True(on.OnFor("EXPANSION1_ID"));
            Assert.Equal((1, (long)Upload), (on.Status, on.Version));
            Assert.True(System.IO.File.Exists(Path.Combine(installPath, "Mod.dll")));
            // KMod.Manager.Subscribe's restart test for the game's next start, by what Steam then
            // reports (label.version the upload's rtimeUpdated, the same content): no restart.
            Assert.False(GameAsksForRestart(on, Upload, OniMoono.Mods.ModRecords.ContentHash(source) == OniMoono.Mods.ModRecords.ContentHash(installPath)));
            // Installed again (an update or an add retried): still one entry.
            Assert.Null(copy.Install(Id, source, Upload + 10, "Mod"));
            Assert.Single(ModsFile.Read(path, out _)!.Entries, e => e.Id == Id.ToString());
            // Unsubscribed before the game saw it: copy and entry go, the other mod stays.
            Assert.Null(copy.Remove(Id));
            Assert.Equal(["42"], ModsFile.Read(path, out _)!.Entries.Select(e => e.Id));
            Assert.False(Directory.Exists(installPath));
            Assert.DoesNotContain("Steam/" + Id, ModHistory.Read(records).Keys);
        }

        /// KMod.Manager.Subscribe (U60-766861) with mods.json's entry as mod2 and Steam's item:
        /// a restart is asked for when the entry is on and its version or content differs, or its
        /// status is ReinstallPending (3), CannotInstall (4) or NotInstalled (0).
        static bool GameAsksForRestart(ModsFile.Entry entry, uint steamsUpdated, bool sameContent) =>
            entry.Node["enabledForDlc"]!.AsArray().Count > 0
            && (entry.Version != steamsUpdated || !sameContent || entry.Status is 0 or 3 or 4);

        [Fact]
        public void AModTheGameListsAlreadyIsNotAddedTwice()
        {
            var settings = Path.Combine(dir, "known");
            Directory.CreateDirectory(Path.Combine(settings, "mods"));
            // Listed but not installed (status 0): the launcher's install makes it Installed.
            System.IO.File.WriteAllText(Path.Combine(settings, "mods", "mods.json"), $$"""
                {"version":1,"mods":[{"label":{"distribution_platform":1,"id":"{{Id}}","version":1700000000,"title":"Mod"},"status":0,"enabled":false,"enabledForDlc":[""],"crash_count":0,"reinstall_path":null}]}
                """);
            Assert.Null(new GameModCopy(settings, () => false, Path.Combine(dir, "records.json")).Install(Id, SteamFolder(), Upload, "Mod"));
            var entry = ModsFile.Read(ModsFile.PathIn(settings), out _)!.Entries.Single();
            Assert.Equal((1, (long)Upload), (entry.Status, entry.Version));
            Assert.True(entry.OnFor(""));
        }

        [Fact]
        public void TheFirstAddWritesTheListWhenTheGameHasNone()
        {
            var settings = Path.Combine(dir, "none");
            Assert.Null(new GameModCopy(settings, () => false, Path.Combine(dir, "records.json")).Install(Id, SteamFolder(), Upload, "Mod"));
            var list = ModsFile.Read(ModsFile.PathIn(settings), out _)!;
            Assert.Equal(1, list.Root["version"]!.GetValue<int>());
            Assert.Equal(Id.ToString(), list.Entries.Single().Id);
        }

        /// The game's copy made off the window's thread (FileWork): a slow copy (a mod of hundreds
        /// of MB) leaves Tick prompt, the update Installing (Play waits) until the copy is taken
        /// in, then Updated.
        [Fact]
        public void ASlowInstallLeavesTickPromptAndStaysInstallingUntilDone()
        {
            using var gate = new System.Threading.ManualResetEventSlim();
            var slow = new FakeGame { Hold = gate };
            var background = new ModUpdates(steam, slow, Path.Combine(dir, "staging"), log.Add, new FileWork());
            var u = background.Start(Id, "Mod", now);
            SteamFinishes(Upload + 5);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 10; i++)
            {
                now += 100;
                background.Tick(now);
            }
            Assert.True(sw.ElapsedMilliseconds < 2000, $"ticks took {sw.ElapsedMilliseconds} ms");
            Assert.Equal(UpdatePhase.Installing, u.Phase);
            Assert.True(u.Active);
            Assert.True(background.Running);
            // (Asked again meanwhile: the running one, never a second install.)
            Assert.Same(u, background.Start(Id, "Mod", now));
            gate.Set();
            var until = DateTime.UtcNow.AddSeconds(10);
            while (u.Phase == UpdatePhase.Installing && DateTime.UtcNow < until)
            {
                System.Threading.Thread.Sleep(10);
                now += 100;
                background.Tick(now);
            }
            Assert.Equal(UpdatePhase.Updated, u.Phase);
            Assert.Equal(1, slow.Installs);
            Assert.Equal((steam.Zip, Upload), (slow.Source, slow.Version));
            Assert.Single(slow.Records);
        }

        /// A game started while the copy waited its turn: nothing installed, WaitingForGame.
        [Fact]
        public void TheGameStartedBeforeTheCopyWaitsForIt()
        {
            using var gate = new System.Threading.ManualResetEventSlim();
            var slow = new FakeGame { Hold = gate };
            var background = new ModUpdates(steam, slow, Path.Combine(dir, "staging"), log.Add, new FileWork());
            var u = background.Start(Id, "Mod", now);
            SteamFinishes(Upload + 5);
            now += 100;
            background.Tick(now);
            Assert.Equal(UpdatePhase.Installing, u.Phase);
            slow.RunningInJob = true;
            gate.Set();
            var until = DateTime.UtcNow.AddSeconds(10);
            while (u.Phase == UpdatePhase.Installing && DateTime.UtcNow < until)
            {
                System.Threading.Thread.Sleep(10);
                background.Tick(now);
            }
            Assert.Equal(UpdatePhase.WaitingForGame, u.Phase);
            Assert.Equal(0, slow.Installs);
        }

        [Fact]
        public void ARemoveWaitsForTheGame()
        {
            Assert.NotNull(new GameModCopy(dir, () => true, Path.Combine(dir, "records.json")).Remove(Id));
        }

        sealed class FakeGame : IGameCopy
        {
            public bool Running;
            public string? Source;
            public uint Version;
            /// Hold: each install waits for it (a slow copy). RunningInJob: the game runs as
            /// FileWork's thread asks (it started after the window's check).
            public System.Threading.ManualResetEventSlim? Hold;
            public volatile bool RunningInJob;
            public int Installs;
            public bool GameRunning()
            {
                if (Hold != null && !Hold.IsSet && Environment.CurrentManagedThreadId != mainThread) Hold.Wait();
                return Running || RunningInJob && Environment.CurrentManagedThreadId != mainThread;
            }
            readonly int mainThread = Environment.CurrentManagedThreadId;
            public string? Title;
            public List<ulong> Removed = new();
            public string? Install(ulong id, string source, uint updated, string? title = null)
            {
                if (Hold != null && Environment.CurrentManagedThreadId != mainThread) Hold.Wait();
                Installs++;
                (Source, Version, Title) = (source, updated, title);
                return null;
            }
            public string? Remove(ulong id)
            {
                Removed.Add(id);
                return null;
            }
            public string? TurnOff(ulong id) => null;
            public List<(ulong Id, ulong File, uint Updated, string Source)> Records = new();
            public string? Record(ulong id, ulong file, uint updated, string source)
            {
                Records.Add((id, file, updated, source));
                return null;
            }
        }

        sealed class FakeSteam : IWorkshop
        {
            public bool Online = true;
            public uint State, InstalledAt;
            public string? Zip;
            public WorkshopDetails? Details;
            public int Downloads, FileDownloads;
            public string? FilePath;
            public readonly List<(ulong, int)> DownloadResults = new(), FileResults = new();

            public bool LoggedOn => Online;
            public WorkshopItem Item(ulong id) => new(id, State, Zip, 0, InstalledAt);
            public (ulong Done, ulong Total) Progress(ulong id) => (0, 0);
            public bool Download(ulong id)
            {
                Downloads++;
                return true;
            }
            public List<(ulong Id, int Result)> TakeDownloadResults() => Take(DownloadResults);
            /// Each query's ids, cache age and long description; the EResults to answer with
            /// (then OK); Silent: no answer.
            public readonly List<(ulong[] Ids, uint MaxAge, bool Long)> Queries = new();
            public readonly Queue<int> QueryResults = new();
            public bool Silent;
            readonly Dictionary<ulong, DetailsAnswer> answers = new();

            public ulong QueryDetails(IReadOnlyList<ulong> ids, uint maxAge, bool longDescription)
            {
                Queries.Add((ids.ToArray(), maxAge, longDescription));
                int result = QueryResults.Count > 0 ? QueryResults.Dequeue() : 1;
                if (!Silent)
                    answers[(ulong)Queries.Count] = new DetailsAnswer(result, result != 1 ? [] : ids.Select(id => id == Id && Details != null ? Details : new WorkshopDetails(id, "", "", Upload, null)).ToList());
                return (ulong)Queries.Count;
            }

            public DetailsAnswer? TakeDetails(ulong call) => answers.Remove(call, out var a) ? a : null;
            public bool DownloadFile(ulong file, string path)
            {
                FileDownloads++;
                FilePath = path;
                return true;
            }
            public (ulong Done, ulong Total) FileProgress(ulong file) => (0, 0);
            public List<(ulong File, int Result)> TakeFileResults() => Take(FileResults);
            public void Step(long now) { }

            /// The direct download lands: the upload, or one too long, or not a zip.
            public void FinishFile(int result, bool extra = false, bool garbage = false, string? from = null)
            {
                if (garbage) System.IO.File.WriteAllBytes(FilePath!, new byte[Details!.FileSize]);
                else
                {
                    System.IO.File.Copy(from ?? Zip!, FilePath!, true);
                    if (extra) System.IO.File.AppendAllText(FilePath!, "x");
                }
                FileResults.Add((File, result));
            }

            static List<(ulong, int)> Take(List<(ulong, int)> list)
            {
                var taken = list.ToList();
                list.Clear();
                return taken;
            }
        }
    }
}
