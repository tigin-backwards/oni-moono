using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OniMoono.Host.Launch;
using Xunit;

namespace OniMoono.Tests
{
    /// The game data folder's move (src/OniMoono.Host/Launch/DataFolderMove.cs, #210): the
    /// pre-check's refusals, the rename and copy paths, the Steam Cloud conversion, and faults put
    /// in at each step (a full disk, a locked file, a copy that reads back changed, a cancel, a
    /// crash before and after the switch, recovered at the next start). After each failure the
    /// source is whole, the record unchanged and nothing is left of the copy.
    public sealed class DataFolderTests : IDisposable
    {
        readonly string root, moono, source, chosen, target;
        readonly List<string> log = new();

        public DataFolderTests()
        {
            root = Path.Combine(Path.GetTempPath(), "moono-datafolder-" + Guid.NewGuid().ToString("N"));
            moono = Path.Combine(root, "local", "oni-moono");
            source = Path.Combine(root, "Documents", "Klei", "OxygenNotIncluded");
            chosen = Path.Combine(root, "elsewhere");
            target = DataFolder.Under(chosen);
            Directory.CreateDirectory(moono);
            Directory.CreateDirectory(chosen);
            Write("kplayerprefs.yaml", "strings:\n  SavesDefaultToCloud: Enabled\n  SelectedLanguageType: None\nints: {}\n");
            Write("save_files/Colony A/Colony A.sav", new string('a', 300_000));
            Write("save_files/Colony A/auto_save/Colony A Cycle 1.sav", new string('b', 70_000));
            Write("mods/mods.json", "{\"mods\":[]}");
            Write("mods/Local/Thing/mod.yaml", "title: Thing");
            Write("cloud_save_files/76561190000000001/Sky Colony/Sky Colony.sav", new string('c', 5_000));
            Write("cloud_save_files/76561190000000001/Colony A/Colony A.sav", new string('d', 5_000));
            Write("keybindings.json", "[]");
            File.SetLastWriteTimeUtc(Path.Combine(source, "keybindings.json"), new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc));
        }

        public void Dispose()
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }

        void Write(string rel, string text)
        {
            var p = Path.Combine(source, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, text);
        }

        static CancellationToken T => TestContext.Current.CancellationToken;

        DataFolderMove Move(MoveFs fs = null) => new(fs ?? new MoveFs(), moono, log.Add) { Unix = false, MaxPath = int.MaxValue, Now = () => new DateTime(2026, 12, 15) };

        static Dictionary<string, string> Snapshot(string folder) =>
            Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllText);

        DataFolder.State State() => DataFolder.State.Read(DataFolder.StatePath(moono), out _);

        /// The copy path whatever the volumes (the test's folders share one).
        class CopyFs : MoveFs
        {
            public override bool SameVolume(string source, string target) => false;
            public override long FreeBytes(string folder) => long.MaxValue / 4;
        }

        void AssertUntouched(Dictionary<string, string> before)
        {
            Assert.Equal(before, Snapshot(source));
            Assert.Null(State().Folder);
            Assert.False(Directory.Exists(target), "the partial copy is gone");
            Assert.False(Directory.Exists(Path.Combine(chosen, "Klei")), "the folder the move made is gone");
            Assert.False(File.Exists(DataFolder.JournalPath(moono)));
        }

        // ----- The pre-check -----

        [Fact]
        public void TheTargetInsideTheSourceOrHoldingItIsRefused()
        {
            Assert.Equal("MOVE_INSIDE", Move().PreCheck(source, Path.Combine(source, "mods", "x"), T).Refused?.Key);
            Assert.Equal("MOVE_HOLDS", Move().PreCheck(source, Path.Combine(root, "Documents"), T).Refused?.Key);
            Assert.Equal("MOVE_SAME", Move().PreCheck(source, source + Path.DirectorySeparatorChar, T).Refused?.Key);
            var m = Move();
            m.Forbidden = [Path.Combine(root, "local", "oni-moono")];
            Assert.Equal("MOVE_FORBIDDEN", m.PreCheck(source, DataFolder.Under(Path.Combine(root, "local", "oni-moono", "x")), T).Refused?.Key);
        }

        [Fact]
        public void ATargetWithOtherFilesIsRefusedAndOneWithGameDataIsOfferedForUse()
        {
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "notes.txt"), "mine");
            Assert.Equal("MOVE_NOT_EMPTY", Move().PreCheck(source, target, T).Refused?.Key);
            File.Delete(Path.Combine(target, "notes.txt"));
            File.WriteAllText(Path.Combine(target, "kplayerprefs.yaml"), "strings: {}\n");
            var c = Move().PreCheck(source, target, T);
            Assert.Null(c.Refused);
            Assert.True(c.TargetHasData);
            // Use this folder: no copy, the record switched, its prefs' cloud default off.
            var before = Snapshot(source);
            Assert.Null(Move().Use(target, toDefault: false).Failed);
            Assert.Equal(DataFolder.Normal(target), State().Folder);
            Assert.Equal(before, Snapshot(source));
            Assert.Contains("SavesDefaultToCloud: Disabled", File.ReadAllText(Path.Combine(target, "kplayerprefs.yaml")));
        }

        [Fact]
        public void TooLittleFreeSpaceIsRefused()
        {
            var fs = new SmallDisk();
            var c = Move(fs).PreCheck(source, target, T);
            Assert.Equal("MOVE_NO_SPACE", c.Refused?.Key);
        }

        class SmallDisk : CopyFs
        {
            public override long FreeBytes(string folder) => 1_000_000;
        }

        [Fact]
        public void APathTooLongForWindowsIsRefused()
        {
            var m = Move();
            m.MaxPath = target.Length + 10;
            Assert.Equal("MOVE_TOO_LONG", m.PreCheck(source, target, T).Refused?.Key);
        }

        // ----- The moves -----

        [Fact]
        public void OnOneVolumeTheFolderIsRenamedAndCloudColoniesBecomeLocal()
        {
            var before = Snapshot(source);
            var m = Move();
            var c = m.PreCheck(source, target, T);
            Assert.Null(c.Refused);
            Assert.True(c.Rename);
            Assert.Equal(2, c.CloudColonies);
            var r = m.Run(source, target, false, c, new DataFolderMove.Progress(), T);
            Assert.Null(r.Failed);
            Assert.Equal(2, r.Converted);
            Assert.Null(r.Kept);
            Assert.False(Directory.Exists(source));
            Assert.Equal(DataFolder.Normal(target), State().Folder);
            var after = Snapshot(target);
            // The game's Convert all to local: the cloud colonies' folders in save_files, a name
            // already there with " (cloud)".
            Assert.Equal(before["cloud_save_files/76561190000000001/Sky Colony/Sky Colony.sav"], after["save_files/Sky Colony/Sky Colony.sav"]);
            Assert.Equal(before["cloud_save_files/76561190000000001/Colony A/Colony A.sav"], after["save_files/Colony A (cloud)/Colony A.sav"]);
            Assert.Equal(before["save_files/Colony A/Colony A.sav"], after["save_files/Colony A/Colony A.sav"]);
            Assert.Contains("SavesDefaultToCloud: Disabled", after["kplayerprefs.yaml"]);
            Assert.Contains("SelectedLanguageType: None", after["kplayerprefs.yaml"]);
            Assert.False(File.Exists(DataFolder.JournalPath(moono)));
        }

        [Fact]
        public void AcrossVolumesEveryFileIsCopiedWithItsTimesAndTheOldFolderKept()
        {
            var before = Snapshot(source);
            var m = Move(new CopyFs());
            var c = m.PreCheck(source, target, T);
            Assert.False(c.Rename);
            var p = new DataFolderMove.Progress();
            var r = m.Run(source, target, false, c, p, T);
            Assert.Null(r.Failed);
            Assert.Equal(p.Total, p.Done);
            var kept = source + ".moved-2026-12-15";
            Assert.Equal(kept, r.Kept);
            Assert.False(Directory.Exists(source));
            Assert.Equal(before, Snapshot(kept));
            Assert.Equal(new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc), File.GetLastWriteTimeUtc(Path.Combine(target, "keybindings.json")));
            Assert.Equal(before["mods/Local/Thing/mod.yaml"], Snapshot(target)["mods/Local/Thing/mod.yaml"]);
            Assert.Single(m.Kept());
            // Delete removes it and its record; never the active folder.
            Assert.NotNull(m.DeleteKept(target, target));
            Assert.Null(m.DeleteKept(kept, target));
            Assert.False(Directory.Exists(kept));
            Assert.Empty(m.Kept());
        }

        [Fact]
        public void BackToTheDefaultFromAMissingFolderKeepsNothingAndSaysZeroBytes()
        {
            // The custom folder's drive unplugged: Default is chosen again with nothing to copy.
            var m = Move(new CopyFs());
            Assert.Null(m.Run(source, target, false, m.PreCheck(source, target, T), new DataFolderMove.Progress(), T).Failed);
            Directory.Delete(source + ".moved-2026-12-15", true);
            Directory.Delete(target, true);
            var back = m.PreCheck(target, source, T);
            Assert.Null(back.Refused);
            Assert.Equal(0, back.Files);
            Assert.Empty(back.Entries);
            Assert.Equal("0 KB", DataFolderMove.Size(back.Bytes));
            var r = m.Run(target, source, true, back, new DataFolderMove.Progress(), T);
            Assert.Null(r.Failed);
            Assert.Null(r.Kept);
            Assert.Null(State().Folder);
            Assert.Empty(m.Kept());
        }

        [Fact]
        public void MovingBackToTheDefaultRecordsNoFolderAndConvertsNothing()
        {
            var m = Move(new CopyFs());
            Assert.Null(m.Run(source, target, false, m.PreCheck(source, target, T), new DataFolderMove.Progress(), T).Failed);
            var kept = source + ".moved-2026-12-15";
            Directory.Delete(kept, true);
            // A new cloud colony made by hand there stays a cloud colony on the way back.
            File.WriteAllText(Path.Combine(target, "save_files", "x.sav"), "x");
            var back = m.PreCheck(target, source, T);
            Assert.Null(back.Refused);
            var r = m.Run(target, source, true, back, new DataFolderMove.Progress(), T);
            Assert.Null(r.Failed);
            Assert.Equal(0, r.Converted);
            Assert.Null(State().Folder);
            Assert.True(File.Exists(Path.Combine(source, "save_files", "x.sav")));
            Assert.Equal(DataFolder.Normal(target) + ".moved-2026-12-15", r.Kept);
        }

        [Fact]
        public void OnLinuxAndMacTheLogsPrefsAndMoonosSettingsStay()
        {
            Write("Player.log", "log");
            Write("Player-prev.log", "log");
            Write("prefs", "<unity_prefs/>");
            Write("oni-moono/settings.json", "{}");
            Write("Agreements/OxygenNotIncluded/agreements.yaml", "x");
            Write("crash-12.dmp", "dump");
            var m = Move(new CopyFs());
            m.Unix = true;
            var c = m.PreCheck(source, target, T);
            Assert.DoesNotContain("Player.log", c.Entries);
            var r = m.Run(source, target, false, c, new DataFolderMove.Progress(), T);
            Assert.Null(r.Failed);
            foreach (var stays in new[] { "Player.log", "Player-prev.log", "prefs", "oni-moono/settings.json", "Agreements/OxygenNotIncluded/agreements.yaml", "crash-12.dmp" })
            {
                Assert.True(File.Exists(Path.Combine(source, stays)), stays + " stays");
                Assert.False(File.Exists(Path.Combine(target, stays)), stays + " isn't copied");
            }
            Assert.False(Directory.Exists(Path.Combine(source, "save_files")));
            Assert.True(Directory.Exists(Path.Combine(r.Kept!, "save_files")));
            // Back to the default folder, which holds what stayed: not "not empty".
            Directory.Delete(r.Kept!, true);
            var back = m.PreCheck(target, source, T);
            Assert.Null(back.Refused);
            Assert.False(back.TargetHasData);
        }

        // ----- Faults -----

        /// A file system that fails as told.
        sealed class FaultFs : CopyFs
        {
            public Func<string, Stream, Stream> WrapCreate = (_, s) => s;
            public Func<string, Stream, Stream> WrapRead = (_, s) => s;
            public Action<string, string> BeforeMoveFolder = (_, _) => { };
            public override Stream Create(string path) => WrapCreate(path, base.Create(path));
            public override Stream OpenRead(string path) => WrapRead(path, base.OpenRead(path));
            public override void MoveFolder(string from, string to)
            {
                BeforeMoveFolder(from, to);
                base.MoveFolder(from, to);
            }
        }

        /// A stream that throws after `limit` bytes written.
        sealed class Failing(Stream inner, long limit, Func<Exception> fault) : Stream
        {
            long written;
            public override void Write(byte[] buffer, int offset, int count)
            {
                if (written + count > limit) throw fault();
                written += count;
                inner.Write(buffer, offset, count);
            }
            public override void Flush() => inner.Flush();
            protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => inner.Length;
            public override long Position { get => written; set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        DataFolderMove.Result RunWith(FaultFs fs, CancellationToken? cancel = null)
        {
            var m = Move(fs);
            return m.Run(source, target, false, m.PreCheck(source, target, T), new DataFolderMove.Progress(), cancel ?? T);
        }

        [Fact]
        public void ADiskFullMidCopyUndoesTheCopy()
        {
            var before = Snapshot(source);
            // The disk fills up 1 KB into the auto-save's copy.
            var fs = new FaultFs { WrapCreate = (p, s) => p.EndsWith("Cycle 1.sav", StringComparison.Ordinal) ? new Failing(s, 1000, () => new IOException("There is not enough space on the disk.", unchecked((int)0x80070070))) : s };
            var r = RunWith(fs);
            Assert.Equal("MOVE_DISK_FULL", r.Failed?.Key);
            AssertUntouched(before);
        }

        [Fact]
        public void ALockedFileIsNamedAndNothingSwitches()
        {
            var before = Snapshot(source);
            var locked = Path.Combine(source, "mods", "mods.json");
            var fs = new FaultFs { WrapRead = (p, s) => p == locked ? throw new IOException("The process cannot access the file because it is being used by another process.", unchecked((int)0x80070020)) : s };
            var r = RunWith(fs);
            Assert.Equal("MOVE_LOCKED", r.Failed?.Key);
            Assert.Equal(locked, r.Failed!.Args[0]);
            AssertUntouched(before);
        }

        /// A file another program holds open fails a rename on Windows (a sharing violation).
        sealed class LockedRenameFs : MoveFs
        {
            public override void MoveFolder(string from, string to) => throw new IOException("Access to the path is denied.", unchecked((int)0x80070005));
        }

        [Fact]
        public void ARenameRefusedByALockedFileChangesNothing()
        {
            var before = Snapshot(source);
            var m = Move(new LockedRenameFs());
            var c = m.PreCheck(source, target, T);
            Assert.True(c.Rename);
            var r = m.Run(source, target, false, c, new DataFolderMove.Progress(), T);
            Assert.Equal("MOVE_LOCKED", r.Failed?.Key);
            AssertUntouched(before);
        }

        [Fact]
        public void AnOnlineOnlyFileWhoseProviderIsntRunningFailsCleanly()
        {
            var before = Snapshot(source);
            var online = Path.Combine(source, "keybindings.json");
            var fs = new FaultFs { WrapRead = (p, s) => p == online ? throw new IOException("The cloud file provider is not running.", unchecked((int)0x8007016A)) : s };
            Assert.Equal("MOVE_ONLINE", RunWith(fs).Failed?.Key);
            AssertUntouched(before);
        }

        [Fact]
        public void ACopyThatReadsBackChangedFailsTheVerify()
        {
            var before = Snapshot(source);
            var fs = new FaultFs
            {
                WrapRead = (p, s) =>
                {
                    if (!p.StartsWith(target, StringComparison.Ordinal) || !p.EndsWith("Colony A.sav", StringComparison.Ordinal)) return s;
                    var bytes = new MemoryStream();
                    s.CopyTo(bytes);
                    s.Dispose();
                    var b = bytes.ToArray();
                    b[b.Length / 2] ^= 1;
                    return new MemoryStream(b);
                },
            };
            Assert.Equal("MOVE_VERIFY", RunWith(fs).Failed?.Key);
            AssertUntouched(before);
        }

        [Fact]
        public void CancelUndoesTheCopy()
        {
            var before = Snapshot(source);
            using var cancel = new CancellationTokenSource();
            int files = 0;
            var fs = new FaultFs { WrapCreate = (p, s) => { if (++files == 3) cancel.Cancel(); return s; } };
            var r = RunWith(fs, cancel.Token);
            Assert.True(r.Canceled);
            Assert.Null(r.Failed);
            AssertUntouched(before);
        }

        sealed class Crash : Exception;

        [Fact]
        public void AMoveCutShortBeforeItsSwitchIsUndoneAtTheNextStart()
        {
            var before = Snapshot(source);
            int files = 0;
            var fs = new FaultFs { WrapCreate = (p, s) => ++files == 5 ? throw new Crash() : s };
            Assert.Throws<Crash>(() => RunWith(fs));
            Assert.True(File.Exists(DataFolder.JournalPath(moono)));
            Assert.True(Directory.Exists(target));
            var line = Move().Recover();
            Assert.Contains("undone", line);
            AssertUntouched(before);
            Assert.Null(Move().Recover());
        }

        [Fact]
        public void ARenameCutShortBeforeItsSwitchIsMovedBack()
        {
            var before = Snapshot(source);
            // A crash while converting the cloud colonies, after the folder was renamed.
            var fs = new FaultFs { BeforeMoveFolder = (from, to) => { if (from.Contains("cloud_save_files") && from.EndsWith("Colony A", StringComparison.Ordinal)) throw new Crash(); } };
            var m = new DataFolderMove(fs, moono, log.Add) { Unix = false, MaxPath = int.MaxValue };
            var c = Move().PreCheck(source, target, T);
            Assert.True(c.Rename);
            Assert.Throws<Crash>(() => m.Run(source, target, false, c, new DataFolderMove.Progress(), T));
            Assert.False(Directory.Exists(source));
            Assert.Contains("undone", Move().Recover());
            AssertUntouched(before);
        }

        [Fact]
        public void AMoveCutShortAfterItsSwitchIsFinishedAtTheNextStart()
        {
            var before = Snapshot(source);
            // A crash as the old folder is renamed to the kept name (after the switch).
            var fs = new FaultFs { BeforeMoveFolder = (from, to) => { if (to.Contains(".moved-")) throw new Crash(); } };
            Assert.Throws<Crash>(() => RunWith(fs));
            Assert.Equal(DataFolder.Normal(target), State().Folder);
            Assert.Contains("finished", Move().Recover());
            Assert.Equal(before, Snapshot(source + ".moved-2026-12-15"));
            Assert.False(File.Exists(DataFolder.JournalPath(moono)));
            Assert.Equal(DataFolder.Normal(target), State().Folder);
        }

        [Fact]
        public void AnUnreadableJournalUndoesNothing()
        {
            File.WriteAllText(DataFolder.JournalPath(moono), "{ not json");
            Assert.Contains("nothing undone", Move().Recover());
            Assert.True(File.Exists(DataFolder.JournalPath(moono) + ".unreadable"));
            Assert.True(File.Exists(Path.Combine(source, "kplayerprefs.yaml")));
        }

        // ----- Resolve and the prefs -----

        [Fact]
        public void ResolveGivesTheRecordedFolderAndSaysWhenItIsMissing()
        {
            Assert.Equal((source, true, false), Strip(DataFolder.Resolve(source, moono)));
            var s = new DataFolder.State { Folder = target };
            s.Write(DataFolder.StatePath(moono));
            Assert.Equal((target, false, true), Strip(DataFolder.Resolve(source, moono)));
            Directory.CreateDirectory(target);
            Assert.Equal((target, false, false), Strip(DataFolder.Resolve(source, moono)));
            static (string, bool, bool) Strip((string F, bool D, bool M, string P) r) => (r.F, r.D, r.M);
        }

        [Fact]
        public void TheCloudDefaultIsTurnedOffInThePrefsText()
        {
            Assert.Equal("strings:\n  A: b\n  SavesDefaultToCloud: Disabled\nints: {}", DataFolder.CloudDefaultOff("strings:\n  A: b\n  SavesDefaultToCloud: Enabled\nints: {}"));
            Assert.Equal("strings:\n  SavesDefaultToCloud: Disabled\n  A: b", DataFolder.CloudDefaultOff("strings:\n  A: b"));
            Assert.Equal("strings:\n  SavesDefaultToCloud: Disabled\nints: {}", DataFolder.CloudDefaultOff("strings: {}\nints: {}"));
            Assert.Null(DataFolder.CloudDefaultOff("ints: {}"));
        }
    }
}
