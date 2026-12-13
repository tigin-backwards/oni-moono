#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// Workshop mods with files missing (WorkshopFiles): appworkshop_457140.acf read as Steam
    /// writes it, and made-up Steam installs and game copies, legacy (one zip) and SteamPipe (a
    /// folder), whole and with files gone.
    public sealed class WorkshopFilesTests : IDisposable
    {
        const ulong Legacy = 2018291283, Pipe = 3600000001;
        const uint Upload = 1_719_616_041;
        /// Steam's handle, as the acf writes it (signed) and as the file is named (unsigned).
        const long Signed = -1654656050162821501;
        const ulong Handle = 16792088023546730115;
        readonly string dir = Directory.CreateTempSubdirectory("workshop-files-").FullName;
        readonly string settings, workshop;
        long zipSize, pipeSize;

        public WorkshopFilesTests()
        {
            settings = Path.Combine(dir, "game");
            workshop = Path.Combine(dir, "library", "steamapps", "workshop");
        }

        public void Dispose() => Directory.Delete(dir, true);

        static readonly (string Name, string Text)[] ModFiles =
        [
            ("mod.yaml", "title: Rooms Expanded\n"),
            ("mod_info.yaml", "minimumSupportedBuild: 766861\nAPIVersion: 2\n"),
            ("RoomsExpanded.dll", new string('d', 4000)),
            (@"translations\de.po", "msgid \"\"\n"),
            (@"archived_versions\U57\RoomsExpanded.dll", new string('o', 3000)),
        ];

        string SteamFolder(ulong id) => Path.Combine(workshop, "content", "457140", id.ToString());
        string Copy(ulong id) => Path.Combine(settings, "mods", "Steam", id.ToString());
        string Zip => Path.Combine(SteamFolder(Legacy), Handle + "_legacy.bin");

        static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        /// Steam's installs (the legacy zip, with `\` in its names as the Workshop's uploads have
        /// them, and the SteamPipe folder), the acf recording them, the game's whole copies and
        /// mods.json.
        void Make(long label = Upload)
        {
            Directory.CreateDirectory(SteamFolder(Legacy));
            using (var zip = ZipFile.Open(Zip, ZipArchiveMode.Create))
                foreach (var (name, text) in ModFiles)
                {
                    using var w = new StreamWriter(zip.CreateEntry(name).Open());
                    w.Write(text);
                }
            zipSize = new FileInfo(Zip).Length;
            foreach (var (name, text) in ModFiles)
            {
                Write(Path.Combine(Copy(Legacy), name.Replace('\\', '/')), text);
                Write(Path.Combine(SteamFolder(Pipe), name.Replace('\\', '/')), text);
                Write(Path.Combine(Copy(Pipe), name.Replace('\\', '/')), text);
            }
            pipeSize = ModFiles.Sum(f => (long)f.Text.Length);
            Acf();
            Write(Path.Combine(settings, "mods", "mods.json"), $$"""
                {"version":1,"mods":[
                 {"label":{"distribution_platform":1,"id":"{{Legacy}}","title":"<b>Rooms</b> Expanded","version":{{label}}},"status":1,"enabledForDlc":[""],"crash_count":0,"staticID":"a"},
                 {"label":{"distribution_platform":1,"id":"{{Pipe}}","title":"Pipe Mod","version":{{label}}},"status":1,"enabledForDlc":[""],"crash_count":0,"staticID":"b"},
                 {"label":{"distribution_platform":0,"id":"Mine","title":"Mine","version":1},"status":1,"enabledForDlc":[""],"crash_count":0,"staticID":"c"}]}
                """);
        }

        void Acf(long? legacySize = null)
        {
            Write(Path.Combine(workshop, WorkshopFiles.StateFile), $$"""
                "AppWorkshop"
                {
                	"appid"		"457140"
                	"SizeOnDisk"		"{{zipSize + pipeSize}}"
                	"WorkshopItemsInstalled"
                	{
                		"{{Legacy}}"
                		{
                			"size"		"{{legacySize ?? zipSize}}"
                			"timeupdated"		"{{Upload}}"
                			"manifest"		"-1"
                			"ugchandle"		"{{Signed}}"
                		}
                		"{{Pipe}}"
                		{
                			"size"		"{{pipeSize}}"
                			"timeupdated"		"{{Upload}}"
                			"manifest"		"584821761007420620"
                		}
                	}
                	"WorkshopItemDetails"
                	{
                		"{{Legacy}}"
                		{
                			"manifest"		"-1"
                			"timeupdated"		"{{Upload}}"
                		}
                	}
                }
                """);
        }

        List<WorkshopFiles.Suspect> Check(IReadOnlyDictionary<ulong, uint>? records = null) => WorkshopFiles.Check(settings, workshop, records);

        [Fact]
        public void TheAcfIsReadAsSteamWritesIt()
        {
            Make();
            var state = WorkshopFiles.ReadState(workshop);
            Assert.Equal(2, state.Count);
            var legacy = state[Legacy];
            Assert.True(legacy.Legacy);
            Assert.Equal(zipSize, legacy.Size);
            Assert.Equal(Upload, legacy.Updated);
            // The signed handle read as the file's name has it.
            Assert.Equal(Handle + "_legacy.bin", legacy.LegacyFile);
            Assert.False(state[Pipe].Legacy);
            Assert.Equal(pipeSize, state[Pipe].Size);
        }

        [Fact]
        public void AnUnreadableAcfChecksNothing()
        {
            Assert.Empty(WorkshopFiles.ReadState(workshop));
            Assert.Empty(WorkshopFiles.ParseState("\"AppWorkshop\" { \"WorkshopItemsInstalled\" { \"x\" { \"size\" \"1\" } \"5\" { } } }"));
        }

        [Fact]
        public void WholeModsAreFine()
        {
            Make();
            // (A config the mod rewrote, and files of its own, are fine.)
            Write(Path.Combine(Copy(Legacy), "translations", "de.po"), "rewritten by the mod, longer than before");
            Write(Path.Combine(Copy(Legacy), "config.json"), "{}");
            Assert.Empty(Check());
        }

        [Fact]
        public void AFileGoneFromTheGamesCopy()
        {
            Make();
            File.Delete(Path.Combine(Copy(Legacy), "translations", "de.po"));
            File.Delete(Path.Combine(Copy(Pipe), "mod.yaml"));
            var found = Check();
            Assert.Equal(2, found.Count);
            var legacy = found.Single(s => s.Id == Legacy);
            Assert.Contains("lacks 1 of Steam's 5 files", legacy.Why);
            Assert.Contains("translations/de.po", legacy.Why);
            // The log's line names the mod by its visible title.
            Assert.Equal($"mods: Rooms Expanded (Workshop {Legacy}): files may be missing: {legacy.Why}", legacy.Line);
            Assert.Contains("mod.yaml", found.Single(s => s.Id == Pipe).Why);
        }

        [Fact]
        public void NamesInAnotherCodePageAreReadAsTheGameUnpacksThem()
        {
            // A Chinese mod's zip names its DLL in GBK, without the UTF-8 flag; the game's
            // Ionic.Zip reads such names as IBM437 and unpacks the file under that name.
            Make();
            var gbk = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(936)!;
            using (var zip = ZipFile.Open(Zip, ZipArchiveMode.Update, gbk))
            using (var w = new StreamWriter(zip.CreateEntry("高倍缩放.dll").Open()))
                w.Write(new string('c', 2000));
            zipSize = new FileInfo(Zip).Length;
            Acf();
            const string Unpacked = "╕▀▒╢╦⌡╖┼.dll";
            Write(Path.Combine(Copy(Legacy), Unpacked), new string('c', 2000));
            Assert.Empty(Check());
            // The launcher's install unpacks it as the game does, and hashes the zip and the
            // folder alike.
            var unpacked = Path.Combine(dir, "unpacked");
            ModArchive.Extract(Zip, "", unpacked);
            Assert.True(File.Exists(Path.Combine(unpacked, Unpacked)));
            Assert.Equal(OniMoono.Mods.ModRecords.ContentHash(Zip), OniMoono.Mods.ModRecords.ContentHash(unpacked));
        }

        [Fact]
        public void ACutDll()
        {
            Make();
            File.WriteAllText(Path.Combine(Copy(Legacy), "RoomsExpanded.dll"), "cut");
            Assert.Contains("RoomsExpanded.dll", Assert.Single(Check()).Why);
        }

        [Fact]
        public void TheGamesCopyMissingOrEmpty()
        {
            Make();
            Directory.Delete(Copy(Legacy), true);
            Directory.Delete(Copy(Pipe), true);
            Directory.CreateDirectory(Copy(Pipe));
            var found = Check();
            Assert.Equal("the game's copy of it is missing", found.Single(s => s.Id == Legacy).Why);
            Assert.Equal("the game's copy of it is empty", found.Single(s => s.Id == Pipe).Why);
        }

        [Fact]
        public void SteamsLegacyFileGoneOrCut()
        {
            Make();
            var bytes = File.ReadAllBytes(Zip);
            File.WriteAllBytes(Zip, bytes[..(bytes.Length / 2)]);
            Assert.Contains("not a whole zip", Assert.Single(Check()).Why);
            File.Delete(Zip);
            Assert.Equal("Steam's folder of it is empty", Assert.Single(Check()).Why);
            File.WriteAllText(Path.Combine(SteamFolder(Legacy), "other.txt"), "x");
            Assert.Equal("Steam's file of it is missing", Assert.Single(Check()).Why);
            Directory.Delete(SteamFolder(Legacy), true);
            Assert.Equal("Steam's folder of it is missing", Assert.Single(Check()).Why);
        }

        [Fact]
        public void SteamsSteamPipeFolderShort()
        {
            Make();
            File.Delete(Path.Combine(SteamFolder(Pipe), "RoomsExpanded.dll"));
            Assert.Equal($"Steam's folder of it holds {pipeSize - 4000} bytes of the {pipeSize} Steam recorded", Assert.Single(Check()).Why);
        }

        [Fact]
        public void AnotherWholeUploadInSteamsPlaceIsFine()
        {
            // The launcher's direct update replaced Steam's legacy file with a newer upload: its
            // size isn't the one Steam recorded, but it is a whole zip.
            Make();
            Acf(legacySize: zipSize + 100);
            Assert.Empty(Check());
            // The game's copy is then compared with it when the launcher's record says it
            // installed that upload, and not when it doesn't (another upload's files).
            File.Delete(Path.Combine(Copy(Legacy), "mod.yaml"));
            Assert.Empty(Check());
            Assert.Contains("mod.yaml", Assert.Single(Check(new Dictionary<ulong, uint> { [Legacy] = Upload })).Why);
        }

        [Fact]
        public void AnOlderCopyIsNotComparedWithANewerUpload()
        {
            // The game's copy is of an older upload (an update the game or the launcher makes):
            // its files may differ from Steam's; only its structure is checked.
            Make(label: Upload - 1000);
            File.Delete(Path.Combine(Copy(Legacy), "mod.yaml"));
            Assert.Empty(Check());
            Directory.Delete(Copy(Legacy), true);
            Assert.Equal("the game's copy of it is missing", Assert.Single(Check()).Why);
        }

        [Fact]
        public void ModsNotInstalledOrNotRecordedAreLeftOut()
        {
            Make();
            Directory.Delete(Copy(Legacy), true);
            // Not in the acf (Steam hasn't installed it), or Moono's own item.
            Acf();
            File.WriteAllText(Path.Combine(workshop, WorkshopFiles.StateFile), File.ReadAllText(Path.Combine(workshop, WorkshopFiles.StateFile)).Replace($"\"{Legacy}\"", "\"1\""));
            Assert.Empty(Check());
            Acf();
            File.WriteAllText(Path.Combine(SteamFolder(Legacy), "moono.json"), "{\"workshopItem\": \"oni-moono\"}");
            Assert.Empty(Check());
        }

        [Fact]
        public void TheWorkshopFolderOfTheGamesLibrary()
        {
            Make();
            var game = Path.Combine(dir, "library", "steamapps", "common", "OxygenNotIncluded");
            Assert.Equal(workshop, WorkshopFiles.Folder(game, _ => null));
            Assert.Null(WorkshopFiles.Folder(Path.Combine(dir, "elsewhere", "OxygenNotIncluded"), _ => null));
            // Test runs: the made-up Steam's.
            Assert.Equal(workshop, WorkshopFiles.Folder("/nowhere", n => n == "ONI_MOONO_STEAM_ROOTS" ? Path.Combine(dir, "library") : null));
        }
    }
}
