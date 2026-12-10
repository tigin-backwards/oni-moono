#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// The Play page's saves (SaveFiles): headers read as the game reads them, Continue picks the
    /// save the main menu's Resume would, and Load groups them by colony.
    public sealed class SaveFilesTests : IDisposable
    {
        readonly string dir = Directory.CreateTempSubdirectory("saves-").FullName;

        public void Dispose() => Directory.Delete(dir, true);

        /// A save's 16-byte prefix (build, header size, header version, compression) and its
        /// GameInfo's JSON, then a body the launcher never reads.
        static byte[] Save(uint build, string gameInfo)
        {
            var json = Encoding.UTF8.GetBytes(gameInfo);
            var b = new MemoryStream();
            b.Write(BitConverter.GetBytes(build));
            b.Write(BitConverter.GetBytes(json.Length));
            b.Write(BitConverter.GetBytes(1u));
            b.Write(BitConverter.GetBytes(1));
            b.Write(json);
            b.Write(new byte[64]);
            return b.ToArray();
        }

        static string Info(string name, int cycles, string dlcIds, int minor = 35, bool auto = false) =>
            $$"""{"numberOfCycles":{{cycles}},"numberOfDuplicants":8,"baseName":"{{name}}","isAutoSave":{{(auto ? "true" : "false")}},"saveMajorVersion":7,"saveMinorVersion":{{minor}},"dlcId":"","dlcIds":{{dlcIds}}}""";

        SaveInfo Write(string relative, uint build, string gameInfo, DateTime written)
        {
            var path = Path.Combine(dir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Save(build, gameInfo));
            File.SetLastWriteTimeUtc(path, written);
            using var f = File.OpenRead(path);
            return SaveFiles.Parse(path, written, f)!;
        }

        [Fact]
        public void TheHeaderIsReadAsTheGameReadsIt()
        {
            var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            var s = Write("save_files/Rocky/Rocky.sav", 766087, Info("Rocky", 124, """["EXPANSION1_ID","DLC2_ID"]"""), t);
            Assert.Equal(("Rocky", 125, 8, 766087u, 7, 35), (s.Colony, s.Cycle, s.Duplicants, s.Build, s.Major, s.Minor));
            Assert.Equal(["EXPANSION1_ID", "DLC2_ID"], s.DlcIds);
            Assert.True(s.SpacedOut);
            Assert.Null(s.Picture);
            // Before 7.34 the DLC is dlcId alone (and before 7.20 none).
            var old = Write("save_files/Old/Old.sav", 500000, Info("Old", 3, """["EXPANSION1_ID"]""", minor: 19), t);
            Assert.Equal([""], old.DlcIds);
            using var junk = new MemoryStream(new byte[] { 1, 2, 3 });
            Assert.Null(SaveFiles.Parse("x.sav", t, junk));
        }

        [Fact]
        public void ContinueIsTheNewestSaveTheActiveDlcFits()
        {
            var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            var spacedOut = Write("save_files/A/A.sav", 766087, Info("A", 10, """["EXPANSION1_ID"]"""), t);
            var baseGame = Write("save_files/B/B.sav", 766087, Info("B", 20, """[""]"""), t.AddHours(1));
            var newer = Write("save_files/C/C.sav", 999999, Info("C", 30, """["EXPANSION1_ID"]"""), t.AddHours(2));
            var newestFirst = new[] { newer, baseGame, spacedOut };
            var withSpacedOut = new HashSet<string> { "EXPANSION1_ID" };
            // The newest fitting save is from a newer game: Resume shows no button, nor does Continue.
            Assert.Null(SaveFiles.Continue(newestFirst, withSpacedOut, 766087));
            Assert.Equal("saved by a newer game", SaveFiles.CantLoad(newer, withSpacedOut, 766087));
            Assert.Same(spacedOut, SaveFiles.Continue(newestFirst[1..], withSpacedOut, 766087));
            // Base game only: the Spaced Out saves don't fit, the base-game one does.
            Assert.Same(baseGame, SaveFiles.Continue(newestFirst, [], 766087));
            Assert.Equal("needs DLC that isn't on", SaveFiles.CantLoad(spacedOut, [], 766087));
            Assert.Equal("a base-game colony (Spaced Out is on)", SaveFiles.CantLoad(baseGame, withSpacedOut, 766087));
        }

        [Fact]
        public void LoadGroupsTheSavesByColonyWithItsAutosaves()
        {
            var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            Write("save_files/A/A.sav", 766087, Info("A", 10, "[\"\"]"), t);
            Write("save_files/B/B.sav", 766087, Info("B", 5, "[\"\"]"), t.AddHours(1));
            Write("save_files/A/auto_save/A Cycle 11.sav", 766087, Info("A", 11, "[\"\"]", auto: true), t.AddHours(2));
            File.WriteAllBytes(Path.Combine(dir, "save_files/A/A.png"), [0x89]);
            var all = SaveFiles.All(dir);
            Assert.Equal(["A", "B", "A"], all.Select(s => s.Colony));
            var colonies = SaveFiles.Colonies(all);
            Assert.Equal(2, colonies.Count);
            Assert.Equal(Path.Combine(dir, "save_files", "A"), colonies[0].Folder);
            Assert.Equal([true, false], colonies[0].Saves.Select(s => s.AutoSave));
            Assert.NotNull(colonies[0].Saves[1].Picture);
        }

        /// The System page's Saves folder: where the game puts a new colony (cloud_save_files'
        /// user folder unless kplayerprefs.yaml's SavesDefaultToCloud is Disabled, else save_files).
        [Fact]
        public void NewColoniesGoWhereTheGamePutsThem()
        {
            var local = Path.Combine(dir, "save_files");
            Assert.Equal(local, SaveFiles.NewColonyFolder(dir));
            var user = Directory.CreateDirectory(Path.Combine(dir, "cloud_save_files", "76561198000000000")).FullName;
            Assert.Equal(user, SaveFiles.NewColonyFolder(dir));
            File.WriteAllText(Path.Combine(dir, "kplayerprefs.yaml"), "strings:\n  SavesDefaultToCloud: Disabled\nints:\n  ColorModeID_v2: 0\n");
            Assert.Equal(local, SaveFiles.NewColonyFolder(dir));
            File.WriteAllText(Path.Combine(dir, "kplayerprefs.yaml"), "strings:\n  SavesDefaultToCloud: Enabled\n");
            Assert.Equal(user, SaveFiles.NewColonyFolder(dir));
        }
    }
}
