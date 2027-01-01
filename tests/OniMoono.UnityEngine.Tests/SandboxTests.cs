using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OniMoono.Host.Sandbox;
using Xunit;

namespace OniMoono.Tests
{
    /// Moono's sandbox (src/OniMoono.Host/Sandbox, its plain .NET parts compiled in here): the
    /// access lists it edits, the plan and its grant list, the revoke, the policy and allowlist,
    /// the network broker, and the block log.
    public class SandboxTests
    {
        const string Container = "S-1-15-2-1111111111-2222222222-3333333333-444444444-555555555-666666666-777777777";
        const string User = "S-1-5-21-1-2-3-1001";

        static byte[] Sid(string s) => Sids.Parse(s);

        [Fact]
        public void SidsRoundTrip()
        {
            foreach (var s in new[] { Container, User, "S-1-15-2-2", "S-1-5-18" })
                Assert.Equal(s, Sids.Format(Sids.Parse(s)));
        }

        static Acl Sample()
        {
            var acl = new Acl();
            acl.Entries.Add(new Acl.Entry { Type = Acl.AccessDenied, Flags = 0, Body = Acl.Entry.Allow(Sid("S-1-5-32-546"), 0x1, 0).Body });
            acl.Entries.Add(Acl.Entry.Allow(Sid(User), 0x1F01FF, Acl.ObjectInherit | Acl.ContainerInherit));
            acl.Entries.Add(Acl.Entry.Allow(Sid("S-1-5-18"), 0x1F01FF, Acl.Inherited | Acl.ObjectInherit));
            return acl;
        }

        [Fact]
        public void AclsRoundTripByteForByte()
        {
            var bytes = Sample().ToBytes();
            Assert.Equal(bytes, Acl.Parse(bytes).ToBytes());
            Assert.Equal(3, Acl.Parse(bytes).Entries.Count);
        }

        /// The container's entry goes after the explicit denies, before the inherited entries.
        [Fact]
        public void GrantKeepsWindowsOrder()
        {
            var acl = Sample();
            acl.Grant(Sid(Container), 0x1200A9, Acl.ObjectInherit | Acl.ContainerInherit);
            Assert.Equal(Acl.AccessDenied, acl.Entries[0].Type);
            Assert.True(acl.Entries[1].IsFor(Sid(Container)));
            Assert.Equal(0x1200A9u, acl.Entries[1].Mask);
            Assert.Equal(Acl.Inherited | Acl.ObjectInherit, acl.Entries[3].Flags);
            // Granting again replaces the entry.
            acl.Grant(Sid(Container), 0x1301BF, 0);
            Assert.Equal(1, acl.CountFor(Sid(Container)));
            Assert.Equal(0x1301BFu, acl.Entries.Single(e => e.IsFor(Sid(Container))).Mask);
        }

        /// Revoke removes the container's own entries only: nobody else's, and no inherited one.
        [Fact]
        public void RevokeLeavesNothingOfTheContainers()
        {
            var acl = Sample();
            var before = acl.ToBytes();
            acl.Grant(Sid(Container), 0x1301BF, Acl.ObjectInherit | Acl.ContainerInherit);
            acl.Entries.Add(Acl.Entry.Allow(Sid(Container), 0x1200A9, Acl.Inherited));
            Assert.Equal(1, acl.Revoke(Sid(Container)));
            Assert.Equal(0, acl.CountFor(Sid(Container)));
            acl.Entries.RemoveAt(acl.Entries.Count - 1);
            Assert.Equal(before, acl.ToBytes());
            Assert.Equal(0, acl.Revoke(Sid(Container)));
        }

        [Fact]
        public void ExplicitOnlyDropsInheritedEntries()
        {
            var acl = Sample().ExplicitOnly();
            Assert.Equal(2, acl.Entries.Count);
            Assert.All(acl.Entries, e => Assert.Equal(0, e.Flags & Acl.Inherited));
        }

        /// Program Files' read for every LPAC process is a generic right on an inherit-only entry
        /// plus the file rights on the folder: only the latter counts for the folder.
        [Fact]
        public void AllowsMapsGenericRightsAndSkipsInheritOnly()
        {
            var arap = Sid(Sids.AllRestrictedPackages);
            var acl = new Acl();
            acl.Entries.Add(Acl.Entry.Allow(arap, 0xA0000000, Acl.InheritOnly | Acl.ObjectInherit | Acl.ContainerInherit));
            Assert.False(acl.Allows(arap, SandboxPlan.ReadExecute));
            acl.Entries.Add(Acl.Entry.Allow(arap, 0xA0000000, Acl.Inherited));
            Assert.True(acl.Allows(arap, SandboxPlan.ReadExecute));
            Assert.False(acl.Allows(arap, SandboxPlan.Modify));
        }

        static SandboxInputs Inputs(IReadOnlyList<PolicyFolder> folders = null, Func<string, bool> readable = null, Func<string, string> programs = null) =>
            new(@"C:\Users\p\AppData\Local\oni-moono\versioned\player\2026.12.01.01", @"C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded",
                @"C:\Program Files (x86)\Steam\steamapps\workshop\content\457140", @"C:\Users\p\Documents\Klei\OxygenNotIncluded",
                @"C:\Users\p\AppData\LocalLow\Klei\Oxygen Not Included", @"Software\Klei\Oxygen Not Included", 1, folders ?? [],
                readable ?? (d => d.StartsWith(@"C:\Program Files", StringComparison.Ordinal)), programs ?? (_ => null));

        /// `--log`'s file outside the shared folders (#234): that file alone, never its folder.
        [Fact]
        public void ALogNamedOutsideTheFoldersIsSharedAlone()
        {
            const string log = @"C:\Users\p\AppData\Local\oni-moono\moono.log";
            var grant = Assert.Single(SandboxPlan.Make(Inputs() with { NamedLog = log }).Grants, g => g.Target == log);
            Assert.Equal((GrantKind.File, SandboxPlan.Modify, false, true), (grant.Kind, grant.Access, grant.Inherit, grant.Optional));
        }

        [Fact]
        public void ANamedLogIsMadeAndOnlyOneOutsideTheWritableFoldersIsShared()
        {
            var root = Directory.CreateTempSubdirectory("named-log").FullName;
            try
            {
                var lines = new List<string>();
                string saves = Path.Combine(root, "saves"), log = Path.Combine(root, "new", "moono.log");
                Assert.Null(NamedLog.Usable(null, lines));
                Assert.Equal(log, NamedLog.Usable(log, lines));
                Assert.True(File.Exists(log));
                Assert.Empty(lines);
                // A folder's path: no log can be opened there.
                Assert.Null(NamedLog.Usable(Path.Combine(root, "new"), lines));
                Assert.Contains("could not be opened", Assert.Single(lines));
                Assert.Null(NamedLog.ToShare(null, [saves], false));
                Assert.Null(NamedLog.ToShare(Path.Combine(saves, "moono.log"), [saves], false));
                Assert.Equal(log, NamedLog.ToShare(log, [saves], false));
                Assert.NotNull(NamedLog.ToShare(Path.Combine(root, "saves-2", "moono.log"), [saves], false));
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        /// The grant list as shipped (docs/SANDBOX.md's table): nothing of Steam's (the broker
        /// outside the sandbox talks to Steam).
        [Fact]
        public void PlanGrantsTheGameItsFoldersAndNothingOfSteams()
        {
            var plan = SandboxPlan.Make(Inputs());
            var list = plan.Grants.Select(g => (g.Kind, g.Target, g.Access, g.Inherit)).ToList();
            Assert.Equal(
            [
                (GrantKind.Folder, @"C:\Users\p\AppData\Local\oni-moono\versioned\player\2026.12.01.01", SandboxPlan.ReadExecute, true),
                (GrantKind.Folder, @"C:\Users\p\Documents\Klei\OxygenNotIncluded", SandboxPlan.Modify, true),
                (GrantKind.Folder, @"C:\Users\p\AppData\LocalLow\Klei\Oxygen Not Included", SandboxPlan.Modify, true),
                (GrantKind.Key, "", SandboxPlan.ReadControl, false),
                (GrantKind.Key, @"Software\Klei\Oxygen Not Included", SandboxPlan.KeyAll, false),
            ], list);
            Assert.Equal(2, plan.AlreadyReadable.Count);
        }

        /// A folder on a volume without FILE_PERSISTENT_ACLS (exFAT, FAT32: 0x3 or 0x6, case and
        /// Unicode names) is found before any grant, the game's or Documents' alike; NTFS's
        /// flags (0x3E706FF), a volume that can't be read, and folders every LPAC process reads
        /// on NTFS pass.
        [Fact]
        public void AFolderOnADriveWithoutPermissionsIsFound()
        {
            const uint ntfs = 0x3E706FF, exfat = 0x6, fat32 = 0x3;
            Assert.Equal(0x8u, ntfs & SandboxPlan.PersistentAcls);
            var plan = SandboxPlan.Make(Inputs());
            Assert.Null(plan.WithoutPermissions(_ => (ntfs, "NTFS")));
            Assert.Null(plan.WithoutPermissions(_ => null));
            Assert.Equal((@"C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded", "exFAT"),
                plan.WithoutPermissions(d => d.StartsWith(@"C:\Program Files", StringComparison.Ordinal) ? (exfat, "exFAT") : (ntfs, "NTFS")));
            Assert.Equal((@"C:\Users\p\Documents\Klei\OxygenNotIncluded", "FAT32"),
                plan.WithoutPermissions(d => d.Contains("Documents", StringComparison.Ordinal) ? (fat32, "FAT32") : (ntfs, "NTFS")));
            var policy = SandboxPlan.Make(Inputs(folders: [new(@"E:\Music", false)]));
            Assert.Equal((@"E:\Music", "exFAT"), policy.WithoutPermissions(d => d.StartsWith(@"E:\", StringComparison.Ordinal) ? (exfat, "exFAT") : (ntfs, "NTFS")));
        }

        /// The preferences' grants (docs/SANDBOX.md, "Preferences and integrations"): each to read
        /// only, optional, left out when missing, and never a folder Steam may upload from.
        [Fact]
        public void PreferencesAreReadOnlyOptionalAndLeftOutWhenMissing()
        {
            var keys = new HashSet<string> { @"Software\Microsoft\Direct3D", @"Software\Microsoft\Direct3D\OniMoono" };
            var all = SandboxPlan.Preferences(@"C:\m\OniMoono.exe", keys.Contains, @"C:\Users\p\AppData\Local\Microsoft\Windows\Fonts", @"C:\ProgramData\NVIDIA Corporation\Drs", nvidiaSection: true);
            Assert.Equal(
            [
                (GrantKind.Key, @"Software\Microsoft\Direct3D", SandboxPlan.KeyRead, false),
                (GrantKind.Key, @"Software\Microsoft\Direct3D\OniMoono", SandboxPlan.KeyRead, false),
                (GrantKind.Folder, @"C:\Users\p\AppData\Local\Microsoft\Windows\Fonts", SandboxPlan.ReadExecute, true),
                (GrantKind.Folder, @"C:\ProgramData\NVIDIA Corporation\Drs", SandboxPlan.ReadExecute, true),
                (GrantKind.Section, SandboxPlan.NvidiaSettingsSection, SandboxPlan.MapRead, false),
            ], all.Select(g => (g.Kind, g.Target, g.Access, g.Inherit)).ToList());
            Assert.All(all, g => Assert.True(g.Optional));
            Assert.Empty(SandboxPlan.Preferences(@"C:\m\OniMoono.exe", _ => false, null, null, nvidiaSection: false));
            Assert.Single(SandboxPlan.Preferences(@"C:\m\OniMoono.exe", k => k == @"Software\Microsoft\Direct3D", null, null, nvidiaSection: false));
            var plan = SandboxPlan.Make(Inputs() with { Preferences = all });
            Assert.Equal(5, plan.Grants.Count(g => g.Optional));
            Assert.Equal(2, plan.Grants.Count(g => g.Optional && g.Kept));
        }

        /// A folder of the policy's is shared to read; to write only when it holds no program.
        [Fact]
        public void APolicyFolderWithProgramsIsNotSharedForWriting()
        {
            var plan = SandboxPlan.Make(Inputs(folders: [new(@"D:\Music", true), new(@"D:\Tools", true), new(@"D:\Read", false)],
                programs: d => d == @"D:\Tools" ? @"D:\Tools\x.exe" : null));
            Assert.Contains(plan.Grants, g => g.Target == @"D:\Music" && g.Access == SandboxPlan.Modify);
            Assert.Contains(plan.Grants, g => g.Target == @"D:\Tools" && g.Access == SandboxPlan.ReadExecute);
            Assert.Contains(plan.Grants, g => g.Target == @"D:\Read" && g.Access == SandboxPlan.ReadExecute);
            Assert.Single(plan.Refused);
            Assert.Contains("x.exe", plan.Refused[0]);
        }

        /// A policy folder that is one the plan shares already becomes one grant with the rights
        /// of both: a second grant would replace the first's entry (#224: the game's Documents
        /// folder in the policy to read took its write away).
        [Fact]
        public void APolicyFolderTheGameSharesAlreadyKeepsItsWrite()
        {
            const string documents = @"C:\Users\p\Documents\Klei\OxygenNotIncluded";
            var plan = SandboxPlan.Make(Inputs(folders: [new(documents.ToLowerInvariant() + @"\", false), new(@"D:\Read", false), new(@"d:\read", true)]));
            var grant = Assert.Single(plan.Grants, g => g.Target.StartsWith(@"C:\Users\p\Documents", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(documents, grant.Target);
            Assert.Equal(SandboxPlan.Modify, grant.Access);
            Assert.Contains("the policy's folder (read)", grant.Why);
            var read = Assert.Single(plan.Grants, g => g.Target.Equals(@"D:\Read", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(SandboxPlan.Modify, read.Access);
            Assert.Equal(plan.Grants.Count, plan.Grants.DistinctBy(g => (g.Kind, g.Target.TrimEnd('\\').ToLowerInvariant())).Count());
        }

        /// Moono's own folders (its data folder, its player's) are never shared for writing,
        /// whatever the policy says: a folder holding one, in one or the same is shared to read.
        [Fact]
        public void APolicyFolderWithMoonosFoldersIsNotSharedForWriting()
        {
            string[] own = [@"C:\Users\p\AppData\Local\oni-moono", @"E:\Moono"];
            var inputs = Inputs(folders: [new(@"C:\Users\p\AppData\Local", true), new(@"c:\users\p\appdata\local\oni-moono\sandbox", true),
                new(@"E:\", true), new(@"D:\Music", true), new(@"C:\Users\p\AppData\Local\oni-moono-other", true)]);
            var plan = SandboxPlan.Make(inputs with { Own = own });
            foreach (var path in new[] { @"C:\Users\p\AppData\Local", @"c:\users\p\appdata\local\oni-moono\sandbox", @"E:\" })
                Assert.Contains(plan.Grants, g => g.Target == path && g.Access == SandboxPlan.ReadExecute);
            Assert.Contains(plan.Grants, g => g.Target == @"D:\Music" && g.Access == SandboxPlan.Modify);
            Assert.Contains(plan.Grants, g => g.Target == @"C:\Users\p\AppData\Local\oni-moono-other" && g.Access == SandboxPlan.Modify);
            Assert.Equal(3, plan.Refused.Count);
            Assert.All(plan.Refused, r => Assert.Contains("Moono's folder", r));
            // To read, any of them.
            Assert.Empty(SandboxPlan.Make(Inputs(folders: [new(@"C:\Users\p\AppData\Local", false)]) with { Own = own }).Refused);
        }

        [Theory]
        [InlineData("/h", "/h/.local/share/oni-moono", true)]
        [InlineData("/", "/h/.local/share/oni-moono", true)]
        [InlineData("/h/.local/share/oni-moono", "/h/.local/share/oni-moono", false)]
        [InlineData("/h/.local/share/oni-moono/sandbox/", "/h/.local/share/oni-moono", false)]
        [InlineData("/h/.local/share/oni-moono-x", null, false)]
        [InlineData("/h/Music", null, false)]
        public void MoonosFolderOverlapsAPolicyFolder(string folder, string own, bool above)
        {
            var overlap = OwnFolders.Overlap(folder, ["/h/.local/share/oni-moono", "/p/player"], ignoreCase: false);
            Assert.Equal(own, overlap?.Own);
            if (own != null) Assert.Equal(above, overlap!.Value.Above);
        }

        [Fact]
        public void ProgramFilesAreFound()
        {
            var dir = Directory.CreateTempSubdirectory("moono-sandbox-");
            try
            {
                File.WriteAllText(Path.Combine(dir.FullName, "song.ogg"), "");
                Assert.Null(ProgramFiles.FirstIn(dir.FullName));
                Directory.CreateDirectory(Path.Combine(dir.FullName, "sub"));
                File.WriteAllText(Path.Combine(dir.FullName, "sub", "run.BAT"), "");
                Assert.EndsWith("run.BAT", ProgramFiles.FirstIn(dir.FullName));
            }
            finally
            {
                dir.Delete(true);
            }
        }

        /// The ledger keeps the folders kept between starts and the run's grants.
        [Fact]
        public void TheLedgerRoundTrips()
        {
            var plan = SandboxPlan.Make(Inputs());
            var ledger = new GrantLedger(Container, plan.Grants.Where(g => g.Kept).ToList(), plan.Grants.Where(g => !g.Kept).ToList());
            var back = GrantLedger.Parse(ledger.ToJson());
            Assert.NotNull(back);
            Assert.Equal(Container, back.Sid);
            Assert.Equal(ledger.Kept.Select(g => (g.Kind, g.Target, g.Access, g.Inherit)), back.Kept.Select(g => (g.Kind, g.Target, g.Access, g.Inherit)));
            Assert.Equal(ledger.Run.Select(g => (g.Kind, g.Target)), back.Run.Select(g => (g.Kind, g.Target)));
            Assert.Null(GrantLedger.Parse("not json"));
            // An older ledger's list: all a run's.
            var older = GrantLedger.Parse($$"""{ "sid": "{{Container}}", "grants": [ { "kind": "Folder", "target": "C:\\x" } ] }""");
            Assert.Single(older.Run);
            Assert.Empty(older.Kept);
        }

        /// Folders are kept between starts; keys are a run's.
        [Fact]
        public void OnlyFoldersAreKept()
        {
            var plan = SandboxPlan.Make(Inputs());
            Assert.All(plan.Grants, g => Assert.Equal(g.Kind == GrantKind.Folder, g.Kept));
        }

        /// A start revokes the run's grants an earlier launcher left, and the kept folders its
        /// plan no longer has the same; the others stay.
        [Fact]
        public void StaleGrantsAreRevokedAndTheRestKept()
        {
            var plan = SandboxPlan.Make(Inputs()).Grants;
            var keptFolder = plan.First(g => g.Kept);
            var gone = new Grant(GrantKind.Folder, @"D:\Removed", SandboxPlan.ReadExecute, true, "");
            var changed = keptFolder with { Access = SandboxPlan.Modify };
            // An earlier version's grant on Steam's process: still revoked.
            var leftRun = new Grant(GrantKind.Process, "1234", 0x101000, false, "");
            var earlier = new GrantLedger(Container, [keptFolder with { Target = keptFolder.Target.ToUpperInvariant() }, gone], [leftRun]);
            var stale = GrantLedger.Stale(earlier, Container, plan);
            Assert.Equal([leftRun.Target, gone.Target], stale.Select(s => s.Grant.Target));
            // A kept grant whose rights changed is revoked (and the plan's made again).
            Assert.Contains(GrantLedger.Stale(new GrantLedger(Container, [changed], []), Container, plan), s => s.Grant == changed);
            // Another profile's: everything.
            Assert.Equal(3, GrantLedger.Stale(earlier, "S-1-15-2-1-2-3-4-5-6-7", plan).Count);
            Assert.Empty(GrantLedger.Stale(null, Container, plan));
        }

        /// An AppContainer's process reads with its SIDs together (its container's, ALL
        /// RESTRICTED APPLICATION PACKAGES, a capability's): an entry each adds up; an
        /// inherit-only entry, or the user's, gives it nothing.
        [Fact]
        public void AnAppContainerReadsWithItsSidsTogether()
        {
            byte[][] readers = [Sid(Container), Sid(Sids.AllRestrictedPackages)];
            var acl = Sample();
            Assert.False(acl.AllowsAny(readers, SandboxPlan.ReadExecute));
            acl.Entries.Add(Acl.Entry.Allow(Sid(Sids.AllRestrictedPackages), 0x80000000 /* GENERIC_READ */, Acl.Inherited));
            Assert.False(acl.AllowsAny(readers, SandboxPlan.ReadExecute));
            acl.Entries.Add(Acl.Entry.Allow(Sid(Container), 0x20 /* FILE_EXECUTE */, Acl.InheritOnly | Acl.ObjectInherit));
            Assert.False(acl.AllowsAny(readers, SandboxPlan.ReadExecute));
            acl.Entries.Add(Acl.Entry.Allow(Sid(Container), 0x20, Acl.Inherited));
            Assert.True(acl.AllowsAny(readers, SandboxPlan.ReadExecute));
            Assert.False(acl.AllowsAny([Sid(User)], 0x1F01FF | 0x1000000));
        }

        const string Game = @"D:\SteamLibrary\steamapps\common\OxygenNotIncluded";

        /// An entry of the game's folder as the launcher's check reads it: the user's entries,
        /// and the container's when `granted` (inherited from the folder's grant, or its own).
        static SharedEntry Entry(string rel, bool granted, bool isProtected = false, bool folder = false)
        {
            var acl = new Acl();
            byte inherited = isProtected ? (byte)0 : Acl.Inherited;
            acl.Entries.Add(Acl.Entry.Allow(Sid(User), 0x1F01FF, inherited));
            if (granted) acl.Entries.Add(Acl.Entry.Allow(Sid(Container), SandboxPlan.ReadExecute, (byte)(inherited | (folder ? Acl.ObjectInherit | Acl.ContainerInherit : 0))));
            return new SharedEntry(Game + "\\" + rel, folder, isProtected, acl);
        }

        /// crashes#30: a file of the game's folder that doesn't take the folder's grant. One moved
        /// in after the grant (an update's, staged in steamapps\downloading) has its permissions
        /// set again, to take its folder's; one with inheritance off (protected), or whose list can't be read,
        /// gets its own, a folder's passed on to what it holds, and what is below a protected
        /// folder that gets one takes that. A folder every LPAC process reads has no grant to pass
        /// on: each gets its own.
        [Fact]
        public void FilesThatDontTakeTheFoldersGrantAreFoundAndGranted()
        {
            byte[][] readers = [Sid(Container), Sid(Sids.AllRestrictedPackages)];
            var entries = new List<SharedEntry>
            {
                Entry(@"OxygenNotIncluded_Data", true, folder: true),
                Entry(@"OxygenNotIncluded_Data\Managed\Assembly-CSharp.dll", true),
                Entry(@"OxygenNotIncluded_Data\Managed\Assembly-CSharp-firstpass.dll", false, isProtected: true),
                Entry(@"OxygenNotIncluded_Data\Managed\0Harmony.dll", false),
                Entry(@"OxygenNotIncluded_Data\Plugins", false, isProtected: true, folder: true),
                Entry(@"OxygenNotIncluded_Data\Plugins\x86_64\SimDLL.dll", false),
                Entry(@"OxygenNotIncluded_Data\Plugins\x86_64\fmod.dll", false, isProtected: true),
                new SharedEntry(Game + @"\OxygenNotIncluded_Data\globalgamemanagers", false, false, null),
            };
            var unreadable = SharedFiles.Unreadable(entries, readers);
            Assert.Equal(6, unreadable.Count);
            var (inherit, own) = SharedFiles.Fixes(granted: true, unreadable);
            Assert.Equal([Game + @"\OxygenNotIncluded_Data\Managed\0Harmony.dll"], inherit);
            Assert.Equal(
            [
                (Game + @"\OxygenNotIncluded_Data\Managed\Assembly-CSharp-firstpass.dll", false),
                (Game + @"\OxygenNotIncluded_Data\Plugins", true),
                (Game + @"\OxygenNotIncluded_Data\Plugins\x86_64\fmod.dll", false),
                (Game + @"\OxygenNotIncluded_Data\globalgamemanagers", false),
            ], own.Select(g => (g.Target, g.Inherit)));
            Assert.All(own, g => Assert.Equal((GrantKind.File, SandboxPlan.ReadExecute, true), (g.Kind, g.Access, g.Kept)));
            // Only one moved in: its permissions again, nothing of its own; a folder moved in
            // takes what is in it along.
            var moved = SharedFiles.Fixes(true, SharedFiles.Unreadable([entries[1], entries[3]], readers));
            Assert.Equal([entries[3].Path], moved.Inherit);
            Assert.Empty(moved.Own);
            var movedFolder = SharedFiles.Fixes(true, [Entry(@"Mods", false, folder: true), Entry(@"Mods\a.dll", false)]);
            Assert.Equal([Game + @"\Mods"], movedFolder.Inherit);
            Assert.Empty(movedFolder.Own);
            // A folder with no grant of its own (every LPAC process reads it): each gets one.
            var notGranted = SharedFiles.Fixes(false, SharedFiles.Unreadable([entries[3], entries[4], entries[5]], readers));
            Assert.Empty(notGranted.Inherit);
            Assert.Equal([entries[3].Path, entries[4].Path], notGranted.Own.Select(g => g.Target));
            Assert.Empty(SharedFiles.Unreadable([entries[0], entries[1]], readers));
            Assert.Contains("Assembly-CSharp-firstpass.dll (inheritance off)", SharedFiles.Describe(unreadable));
            Assert.EndsWith(", and 1 more", SharedFiles.Describe(unreadable));
        }

        /// A file grant of an earlier start stays in the ledger while it is in a folder the start
        /// shares to read (or one every LPAC process reads), for the same container; a file
        /// elsewhere, or another container's, is revoked. Ledgers keep the kind.
        [Fact]
        public void FileGrantsAreKeptWhileTheirFolderIsShared()
        {
            var plan = SandboxPlan.Make(Inputs(readable: _ => false));
            var file = new Grant(GrantKind.File, @"C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded\OxygenNotIncluded_Data\Managed\a.dll", SandboxPlan.ReadExecute, false, "");
            var outside = file with { Target = @"C:\Elsewhere\a.dll" };
            var earlier = new GrantLedger(Container, [file, outside], []);
            Assert.Equal([outside], GrantLedger.Stale(earlier, Container, plan.Grants).Select(s => s.Grant));
            Assert.Equal([file], GrantLedger.Carry(earlier, Container, plan.Grants));
            Assert.Empty(GrantLedger.Carry(earlier, "S-1-15-2-1-2-3-4-5-6-7", plan.Grants));
            var readablePlan = SandboxPlan.Make(Inputs());
            Assert.Contains(GrantLedger.Stale(earlier, Container, readablePlan.Grants), s => s.Grant == file);
            Assert.Equal([outside], GrantLedger.Stale(earlier, Container, readablePlan.Grants, readablePlan.AlreadyReadable).Select(s => s.Grant));
            Assert.Equal(GrantKind.File, GrantLedger.Parse(earlier.ToJson())!.Kept[0].Kind);
            Assert.True(SharedFiles.Inside(@"c:\program files (x86)\steam\steamapps\common\oxygennotincluded\x", @"C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded"));
            Assert.False(SharedFiles.Inside(@"C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncludedX\x", @"C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded"));
        }

        /// A kept grant counts only exactly as it was made.
        [Fact]
        public void HoldsChecksTheContainersEntryExactly()
        {
            const byte flags = Acl.ObjectInherit | Acl.ContainerInherit;
            var acl = Sample();
            Assert.False(acl.Holds(Sid(Container), SandboxPlan.Modify, flags));
            acl.Grant(Sid(Container), SandboxPlan.Modify, flags);
            Assert.True(acl.Holds(Sid(Container), SandboxPlan.Modify, flags));
            Assert.False(acl.Holds(Sid(Container), SandboxPlan.ReadExecute, flags));
            Assert.False(acl.Holds(Sid(Container), SandboxPlan.Modify, 0));
            acl.Entries.Add(new Acl.Entry { Type = Acl.AccessDenied, Body = Acl.Entry.Allow(Sid(Container), 0x1, 0).Body });
            Assert.False(acl.Holds(Sid(Container), SandboxPlan.Modify, flags));
        }

        [Fact]
        public void PolicyRoundTripsAndRefusesBadEntries()
        {
            var policy = SandboxPolicy.Parse("""
                { "version": 1, "level": "standard", "hosts": ["api.example.com", "https://example.org/files/", "*.cdn.example.net"],
                  "openHosts": ["example.org"], "folders": [ { "path": "D:\\Music", "access": "read-write" } ] }
                """);
            Assert.Equal(SandboxLevel.Standard, policy.Level);
            Assert.False(policy.Migrated);
            Assert.True(policy.UseDefaults);
            Assert.Equal(3, policy.Hosts.Count);
            Assert.Equal(new PolicyFolder(@"D:\Music", true), policy.Folders.Single());
            var again = SandboxPolicy.Parse(policy.ToJson());
            Assert.Equal(policy.Hosts, again.Hosts);
            Assert.Equal(policy.Folders, again.Folders);
            Assert.Equal(SandboxLevel.Standard, again.Level);
            Assert.Contains("\"level\": \"standard\"", policy.ToJson());
            Assert.DoesNotContain("enabled", policy.ToJson());
            Assert.Throws<FormatException>(() => SandboxPolicy.Parse("""{ "level": "on" }"""));
            Assert.Throws<FormatException>(() => SandboxPolicy.Parse("""{ "hosts": ["ex*ample.com"] }"""));
            Assert.Throws<FormatException>(() => SandboxPolicy.Parse("""{ "hosts": ["ftp://example.com/"] }"""));
            Assert.Throws<FormatException>(() => SandboxPolicy.Parse("""{ "folders": [ { "path": "relative", "access": "read" } ] }"""));
            Assert.Throws<FormatException>(() => SandboxPolicy.Parse("""{ "version": 99 }"""));
            Assert.Equal(SandboxLevel.Off, new SandboxPolicy().Level);
        }

        [Theory]
        [InlineData("https://login.kleientertainment.com/login/LoginViaSteam", true)]
        [InlineData("http://motd.klei.com/motd.json/?game=oni", true)]
        [InlineData("https://login.kleientertainment.com:8443/x", false)]
        [InlineData("https://evil.example/", false)]
        [InlineData("https://login.kleientertainment.com.evil.example/", false)]
        [InlineData("https://user:pw@motd.klei.com/", false)]
        [InlineData("ftp://motd.klei.com/", false)]
        [InlineData("https://example.org/files/a.zip", true)]
        [InlineData("https://example.org/files", true)]
        [InlineData("https://example.org/filesystem", false)]
        [InlineData("http://example.org/files/a.zip", false)]
        [InlineData("https://a.cdn.example.net/x", true)]
        [InlineData("https://cdn.example.net/x", false)]
        [InlineData("https://api.github.com/repos/tigin-backwards/oni-moono/releases", true)]
        [InlineData("https://api.github.com/repos/someone/else", false)]
        public void TheAllowlistMatches(string url, bool allowed)
        {
            var policy = SandboxPolicy.Parse("""{ "hosts": ["https://example.org/files", "*.cdn.example.net"] }""");
            Assert.Equal(allowed, Allowlist.Match(new Uri(url), policy.FetchEntries(SandboxLevel.Strict)) != null);
        }

        [Fact]
        public void WithoutDefaultsKleiIsBlocked()
        {
            var policy = SandboxPolicy.Parse("""{ "useDefaults": false }""");
            Assert.Null(Allowlist.Match(new Uri("https://login.kleientertainment.com/"), policy.FetchEntries(SandboxLevel.Standard)));
            Assert.Null(Allowlist.Match(new Uri("https://cdn.steamusercontent.com/ugc/1/2/"), policy.FetchEntries(SandboxLevel.Standard)));
            Assert.Empty(policy.OpenEntries(SandboxLevel.Standard));
        }

        /// A file from before the levels: enabled true is strict (what it allowed), false off;
        /// the launcher writes it back with level.
        [Fact]
        public void APolicyWithEnabledIsMigrated()
        {
            var on = SandboxPolicy.Parse("""{ "version": 1, "enabled": true, "hosts": ["api.example.com"] }""");
            Assert.Equal((SandboxLevel.Strict, true), (on.Level, on.Migrated));
            var off = SandboxPolicy.Parse("""{ "enabled": false }""");
            Assert.Equal((SandboxLevel.Off, true), (off.Level, off.Migrated));
            var written = SandboxPolicy.Parse(on.ToJson());
            Assert.Equal((SandboxLevel.Strict, false), (written.Level, written.Migrated));
            Assert.Equal(["api.example.com"], written.Hosts);
            // level wins over a stale enabled.
            Assert.Equal(SandboxLevel.Relaxed, SandboxPolicy.Parse("""{ "level": "relaxed", "enabled": false }""").Level);
        }

        [Theory]
        // Strict: the game's sites and the policy's; standard adds the mods' list; relaxed fetches
        // nothing through the launcher (it has the internet) but opens what standard opens.
        [InlineData("https://raw.githubusercontent.com/Sgt-Imalas/Sgt_Imalas-Oni-Mods/master/ModVersionData.json", false, true)]
        [InlineData("https://raw.githubusercontent.com/someone/else/master/ModVersionData.json", false, true)]
        [InlineData("https://gist.githubusercontent.com/someone/abc/raw/version.txt", false, true)]
        [InlineData("https://objects.githubusercontent.com/github-production-release-asset/1/2", false, true)]
        // GitHub's API and sites can write with a token: never fetch hosts by default.
        [InlineData("https://api.github.com/gists", false, false)]
        [InlineData("https://github.com/someone/mod/releases/download/v1/mod.zip", false, false)]
        [InlineData("https://gist.github.com/someone/abc", false, false)]
        [InlineData("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", false, true)]
        [InlineData("https://api.steampowered.com/ISteamUser/GetPlayerSummaries/v2/", false, false)]
        [InlineData("https://cdn.steamusercontent.com/ugc/123/456/", false, true)]
        [InlineData("https://images.steamusercontent.com/ugc/123/", false, true)]
        [InlineData("https://motd.klei.com/motd.json", true, true)]
        [InlineData("https://api.example.com/x", true, true)]
        [InlineData("https://evil.example/", false, false)]
        public void EachLevelFetchesItsList(string url, bool strict, bool standard)
        {
            var policy = SandboxPolicy.Parse("""{ "hosts": ["api.example.com"] }""");
            Assert.Equal(strict, Allowlist.Match(new Uri(url), policy.FetchEntries(SandboxLevel.Strict)) != null);
            Assert.Equal(standard, Allowlist.Match(new Uri(url), policy.FetchEntries(SandboxLevel.Standard)) != null);
        }

        [Theory]
        [InlineData("https://github.com/someone/mod", false, true)]
        [InlineData("https://discord.gg/invite", false, true)]
        [InlineData("https://www.patreon.com/someone", false, true)]
        [InlineData("https://forums.kleientertainment.com/", true, true)]
        [InlineData("https://evil.example/", false, false)]
        public void EachLevelOpensItsList(string url, bool strict, bool standard)
        {
            var policy = new SandboxPolicy();
            Assert.Equal(strict, Allowlist.Match(new Uri(url), policy.OpenEntries(SandboxLevel.Strict)) != null);
            Assert.Equal(standard, Allowlist.Match(new Uri(url), policy.OpenEntries(SandboxLevel.Standard)) != null);
            Assert.Equal(standard, Allowlist.Match(new Uri(url), policy.OpenEntries(SandboxLevel.Relaxed)) != null);
        }

        [Fact]
        public void RelaxedAloneHasTheInternet()
        {
            Assert.Contains("internetClient", SandboxPlan.CapabilitiesFor(SandboxLevel.Relaxed));
            Assert.DoesNotContain("internetClient", SandboxPlan.CapabilitiesFor(SandboxLevel.Standard));
            Assert.DoesNotContain("internetClient", SandboxPlan.CapabilitiesFor(SandboxLevel.Strict));
            Assert.Equal(SandboxPlan.Capabilities, SandboxPlan.CapabilitiesFor(SandboxLevel.Strict));
        }

        [Theory]
        [InlineData("Strict")]
        [InlineData("Standard")]
        [InlineData("Relaxed")]
        public void EveryLevelReadsTheTheme(string level) =>
            // The session's theme sections grant map-read to lpacAppExperience, not to LPAC: without
            // it the window has the classic frame (docs/SANDBOX.md, "The visual style").
            Assert.Contains("lpacAppExperience", SandboxPlan.CapabilitiesFor(Enum.Parse<SandboxLevel>(level)));

        [Theory]
        // commandLine, policy, requested → level this start, request taken out
        [InlineData(null, "off", null, "off", false)]
        [InlineData(null, "standard", null, "standard", false)]
        [InlineData("strict", "off", "relaxed", "strict", false)]
        [InlineData("off", "strict", null, "off", false)]
        // The settings file has no say (the launcher chooses the level): taken out, unread.
        [InlineData(null, "off", "strict", "off", true)]
        [InlineData(null, "strict", "off", "strict", true)]
        [InlineData(null, "standard", "relaxed", "standard", true)]
        public void ThePolicyDecidesTheGameDoesnt(string commandLine, string policy, string requested, string level, bool takes)
        {
            var d = SandboxStart.Decide(true, commandLine, SandboxLevels.Parse(policy)!.Value, requested, null);
            Assert.Equal((level, takes), (SandboxLevels.Name(d.Level), d.TakesRequest));
            Assert.Equal(level != "off", d.Sandboxed);
            Assert.False(SandboxStart.Decide(false, "strict", SandboxLevel.Strict, "strict", null).Sandboxed);
            Assert.False(SandboxStart.Decide(true, "strict", SandboxLevel.Strict, "strict", "a check run").Sandboxed);
            Assert.False(SandboxStart.Decide(true, null, SandboxLevel.Strict, "off", "a check run").TakesRequest);
        }

        /// A policy file that can't be read doesn't say whether the player wants the sandbox: the
        /// game doesn't start, but at a level the command line names, or for a check.
        [Theory]
        [InlineData("{\"version\":1,\"level\":\"str")]
        [InlineData("")]
        [InlineData("[]")]
        [InlineData("{\"level\":\"tight\"}")]
        [InlineData("{\"level\":3}")]
        public void ADamagedPolicyStartsNoGame(string text)
        {
            var dir = Directory.CreateTempSubdirectory("policy-").FullName;
            try
            {
                var path = Path.Combine(dir, "policy.json");
                File.WriteAllText(path, text);
                SandboxPolicy.Read(path, out var problem);
                Assert.NotNull(problem);
                Assert.True(SandboxStart.Decide(true, null, SandboxLevel.Off, null, null, problem).Refused);
                Assert.False(SandboxStart.Decide(true, "strict", SandboxLevel.Off, null, null, problem).Refused);
                Assert.False(SandboxStart.Decide(true, "off", SandboxLevel.Off, null, null, problem).Refused);
                Assert.False(SandboxStart.Decide(true, null, SandboxLevel.Off, null, "a check run", problem).Refused);
                Assert.Equal(path + ".unreadable", SandboxPolicy.KeepUnreadable(path));
                File.WriteAllText(path, text);
                Assert.Equal(path + ".unreadable-2", SandboxPolicy.KeepUnreadable(path));
                Assert.Equal(text, File.ReadAllText(path + ".unreadable"));
                // No file: the sandbox is off, as in a new install.
                SandboxPolicy.Read(path, out problem);
                Assert.Null(problem);
            }
            finally { Directory.Delete(dir, true); }
        }

        /// The game's settings file holds a request: a level, or from before the levels true
        /// (strict, what that was) or false (off). Choosing the level the game runs at takes a
        /// request back.
        [Fact]
        public void TheSettingsFileAsksForALevel()
        {
            Assert.Equal("strict", OniMoono.Host.PlayerSettings.Parse("""{ "sandbox": true }""").Sandbox);
            Assert.Equal("off", OniMoono.Host.PlayerSettings.Parse("""{ "sandbox": false }""").Sandbox);
            Assert.Equal("relaxed", OniMoono.Host.PlayerSettings.Parse("""{ "sandbox": "relaxed" }""").Sandbox);
            Assert.ThrowsAny<Exception>(() => OniMoono.Host.PlayerSettings.Parse("""{ "sandbox": "on" }"""));
            var none = new OniMoono.Host.PlayerSettings();
            var empty = new Dictionary<string, bool>();
            Assert.Equal("relaxed", OniMoono.Host.EffectiveOptions.Apply(none, [], empty, null, null, sandbox: "relaxed", runningSandbox: "strict").Sandbox);
            Assert.Null(OniMoono.Host.EffectiveOptions.Apply(none, [], empty, null, null, sandbox: "strict", runningSandbox: "strict").Sandbox);
            var asked = OniMoono.Host.PlayerSettings.Parse("""{ "sandbox": "off" }""");
            Assert.Null(OniMoono.Host.EffectiveOptions.Apply(asked, [], empty, null, null, sandbox: "standard", runningSandbox: "standard").Sandbox);
            Assert.Equal("off", OniMoono.Host.EffectiveOptions.Apply(asked, [], empty, null, null).Sandbox);
            Assert.Contains("\"sandbox\": \"relaxed\"", OniMoono.Host.EffectiveOptions.Apply(none, [], empty, null, null, sandbox: "relaxed").ToJson());
        }

        [Fact]
        public void LooserIsTowardOff()
        {
            Assert.True(SandboxLevels.Looser(SandboxLevel.Relaxed, SandboxLevel.Standard));
            Assert.True(SandboxLevels.Looser(SandboxLevel.Off, SandboxLevel.Relaxed));
            Assert.False(SandboxLevels.Looser(SandboxLevel.Strict, SandboxLevel.Standard));
            Assert.False(SandboxLevels.Looser(SandboxLevel.Standard, SandboxLevel.Standard));
            Assert.Equal(["off", "relaxed", "standard", "strict"], SandboxLevels.Names);
        }

        [Theory]
        [InlineData("https://example.org/", null, "", "Page", "https://example.org/", false)]
        [InlineData("steam://rungameid/457140", null, "", "Restart", "steam://rungameid/457140", false)]
        [InlineData("steam://run/457140/", null, "", "Restart", "steam://run/457140/", false)]
        [InlineData("steam://rungameid/440", null, "", "Blocked", "steam://rungameid/440", false)]
        [InlineData("steam://openurl/https://evil.example/", null, "", "Blocked", "steam://openurl/https://evil.example/", false)]
        [InlineData("C:\\Steam\\Restarter.exe", null, "", "Restart", "Restarter.exe", false)]
        [InlineData("explorer.exe", null, "C:\\Users\\a\\Documents\\Klei\\OxygenNotIncluded\\mods", "Folder", "C:\\Users\\a\\Documents\\Klei\\OxygenNotIncluded\\mods", false)]
        [InlineData("C:\\Windows\\explorer.exe", null, "\"C:\\a folder\\mods\"", "Folder", "C:\\a folder\\mods", false)]
        [InlineData("explorer", null, "/select,\"C:\\a\\save.sav\"", "Folder", "C:\\a\\save.sav", true)]
        [InlineData("explorer.exe", "C:\\a|C:\\b", "", "Blocked", "explorer.exe C:\\a C:\\b", false)]
        [InlineData("explorer.exe", null, "", "Blocked", "explorer.exe", false)]
        [InlineData("cmd.exe", null, "/c calc", "Blocked", "cmd.exe /c calc", false)]
        [InlineData("cmd.exe", "/c|exit", "", "Blocked", "cmd.exe /c exit", false)]
        [InlineData("C:\\evil.exe", null, "", "Blocked", "C:\\evil.exe", false)]
        [InlineData("Restarter", null, "", "Blocked", "Restarter", false)]
        [InlineData("/tmp/Restarter", null, "", "Blocked", "/tmp/Restarter", false)]
        [InlineData("xdg-open", null, "https://example.org/", "Page", "https://example.org/", false)]
        [InlineData("/usr/bin/xdg-open", "steam://rungameid/457140", "", "Restart", "steam://rungameid/457140", false)]
        [InlineData("xdg-open", null, "steam://rungameid/440", "Blocked", "xdg-open steam://rungameid/440", false)]
        [InlineData("xdg-open", null, "file:///home/a/.config/unity3d/Klei/Oxygen%20Not%20Included/mods", "Folder", "/home/a/.config/unity3d/Klei/Oxygen Not Included/mods", false)]
        [InlineData("xdg-open", null, "/usr/bin/gnome-terminal", "Blocked", "xdg-open /usr/bin/gnome-terminal", false)]
        [InlineData("xdg-open", "--help|x", "", "Blocked", "xdg-open --help x", false)]
        [InlineData("xdg-open", "/home/a/Restarter", "", "Blocked", "xdg-open /home/a/Restarter", false)]
        [InlineData("open", null, "https://example.org/", "Page", "https://example.org/", false)]
        [InlineData("/usr/bin/open", "file:///Users/a/Library/Application%20Support/unity.Klei.Oxygen%20Not%20Included/save_files/", "", "Folder", "/Users/a/Library/Application Support/unity.Klei.Oxygen Not Included/save_files/", false)]
        [InlineData("open", "-a|Terminal", "", "Blocked", "open -a Terminal", false)]
        [InlineData("open", null, "/Applications/Calculator.app/Contents/MacOS/Calculator", "Blocked", "open /Applications/Calculator.app/Contents/MacOS/Calculator", false)]
        [InlineData("/tmp/open", null, "https://example.org/", "Blocked", "/tmp/open https://example.org/", false)]
        public void ProcessStartsAreRouted(string file, string list, string arguments, string kind, string target, bool select)
        {
            var r = StartRoute.Of(file, list?.Split('|'), arguments, _ => false);
            Assert.Equal((kind, target, select), (r.Kind.ToString(), r.Target, r.Select));
        }

        [Fact]
        public void FileUrlsAndFoldersOpenAsFolders()
        {
            // Explorer with an unquoted folder whose name has spaces (a mod's Process.Start("explorer.exe", path)).
            var spaced = Directory.CreateTempSubdirectory("moono folder ").FullName;
            try
            {
                Assert.Equal((StartRoute.Route.Folder, spaced), (StartRoute.Of("explorer.exe", null, spaced, Directory.Exists).Kind, StartRoute.Of("explorer.exe", null, spaced, Directory.Exists).Target));
                Assert.Equal(StartRoute.Route.Blocked, StartRoute.Of("explorer.exe", null, spaced + " " + spaced, Directory.Exists).Kind);
            }
            finally
            {
                Directory.Delete(spaced);
            }
            var dir = Directory.CreateTempSubdirectory("moono-route-").FullName;
            try
            {
                var url = new Uri(dir).AbsoluteUri;
                Assert.Equal((StartRoute.Route.Folder, dir), (StartRoute.Of(url, null, "", Directory.Exists).Kind, StartRoute.Of(url, null, "", Directory.Exists).Target.TrimEnd('/')));
                Assert.Equal(StartRoute.Route.Folder, StartRoute.Of(dir, null, "", Directory.Exists).Kind);
                // A file is no folder: refused, never shell-executed.
                var file = Path.Combine(dir, "a.exe");
                File.WriteAllText(file, "");
                Assert.Equal(StartRoute.Route.Blocked, StartRoute.Of(file, null, "", Directory.Exists).Kind);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        /// A game's folder, a mods folder in it, a file, a link out and a folder outside.
        sealed class Folders : IDisposable
        {
            public readonly string Top = Directory.CreateTempSubdirectory("moono-folders-").FullName;
            public string Game => Path.Combine(Top, "Game");
            public string Mods => Path.Combine(Game, "mods");
            public string Outside => Path.Combine(Top, "Outside");
            public string Link => Path.Combine(Game, "link");
            public Folders()
            {
                Directory.CreateDirectory(Mods);
                Directory.CreateDirectory(Path.Combine(Outside, "deep"));
                File.WriteAllText(Path.Combine(Mods, "a.sav"), "");
                Directory.CreateSymbolicLink(Link, Outside);
            }
            public void Dispose() => Directory.Delete(Top, true);
        }

        [Fact]
        public void FoldersOpenOnlyInTheGamesFolders()
        {
            using var f = new Folders();
            var opening = new FolderOpening([f.Game]);
            Assert.Equal(f.Mods, opening.Check(f.Mods, false).Ok!.Folder);
            Assert.Equal(f.Game, opening.Check(f.Game + Path.DirectorySeparatorChar, false).Ok!.Folder);
            var item = opening.Check(Path.Combine(f.Mods, "a.sav"), true).Ok!;
            Assert.Equal((f.Mods, Path.Combine(f.Mods, "a.sav")), (item.Folder, item.Item));
            Assert.Contains("outside", opening.Check(f.Outside, false).Why);
            Assert.Contains("outside", opening.Check(f.Top, false).Why);
            Assert.Contains("outside", opening.Check(f.Game + "x", false).Why);
            Assert.Contains("..", opening.Check(Path.Combine(f.Mods, "..", "..", "Outside"), false).Why);
            Assert.Contains("junction or link", opening.Check(f.Link, false).Why);
            Assert.Contains("junction or link", opening.Check(Path.Combine(f.Link, "deep"), false).Why);
            Assert.Contains("a file, not a folder", opening.Check(Path.Combine(f.Mods, "a.sav"), false).Why);
            Assert.Contains("no such folder", opening.Check(Path.Combine(f.Mods, "none"), false).Why);
            Assert.Contains("comma", opening.Check(Path.Combine(f.Mods, "a,b"), false).Why);
            // An app bundle opened as a folder starts on macOS: refused, but selected in its folder.
            var app = Directory.CreateDirectory(Path.Combine(f.Mods, "Some.app")).FullName;
            Assert.Contains("bundle", opening.Check(app, false).Why);
            Assert.Equal(app, opening.Check(app, true).Ok!.Item);
            var hidden = Directory.CreateDirectory(Path.Combine(f.Mods, "plain", "Contents")).Parent!.FullName;
            File.WriteAllText(Path.Combine(hidden, "Contents", "Info.plist"), "<plist/>");
            Assert.Contains("bundle", opening.Check(hidden, false).Why);
            Assert.Contains("full path", opening.Check("mods", false).Why);
            Assert.NotNull(opening.Check(@"\\server\share\x", false).Why);
            Assert.NotNull(opening.Check(@"\\?\C:\x", false).Why);
            Assert.NotNull(opening.Check(@"C:\x\file.txt:stream", false).Why);
            Assert.Contains("8.3", opening.Check(Path.Combine(f.Game, "MODS~1"), false).Why);
            Assert.NotNull(opening.Check(Path.Combine(f.Mods, "*"), false).Why);
        }

        [Fact]
        public void TheBrokerOpensOnlyCheckedFolders()
        {
            using var f = new Folders();
            var (broker, _, _, log) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK));
            var opened = new List<(string, string)>();
            broker.Folders = new FolderOpening([f.Game]) { Open = (folder, item, _) => opened.Add((folder, item)) };
            Assert.True(broker.Folder(new JsonObject { ["path"] = f.Mods })["ok"]!.GetValue<bool>());
            Assert.True(broker.Folder(new JsonObject { ["path"] = Path.Combine(f.Mods, "a.sav"), ["select"] = true })["ok"]!.GetValue<bool>());
            var refused = broker.Folder(new JsonObject { ["path"] = f.Link, ["caller"] = new JsonObject { ["who"] = "Some Mod" } });
            Assert.Equal("blocked", refused["error"]!.GetValue<string>());
            Assert.Equal([(f.Mods, (string)null), (f.Mods, Path.Combine(f.Mods, "a.sav"))], opened);
            Assert.Contains(log, l => l.StartsWith("sandbox blocked: folder " + f.Link + " by Some Mod", StringComparison.Ordinal));
        }

        /// What steam.exe may write to (a download) or read from (an upload) for the game.
        [Fact]
        public void SteamWritesOnlyIntoTheSandboxsFolders()
        {
            using var f = new Folders();
            var roots = GrantedPaths.Normalize([f.Game]);
            Assert.NotNull(GrantedPaths.Check(Path.Combine(f.Mods, "123.zip"), roots).Full);
            Assert.NotNull(GrantedPaths.Check(Path.Combine(f.Mods, "new", "deeper", "123.zip"), roots).Full);
            Assert.Null(GrantedPaths.Check(Path.Combine(f.Outside, "x.exe"), roots).Full);
            Assert.Contains("..", GrantedPaths.Check(Path.Combine(f.Mods, "..", "..", "Outside", "x.exe"), roots).Why);
            Assert.Contains("junction or link", GrantedPaths.Check(Path.Combine(f.Link, "x.exe"), roots).Why);
            Assert.Contains("junction or link", GrantedPaths.Check(Path.Combine(f.Link, "deep", "x.exe"), roots).Why);
            Assert.Contains("8.3", GrantedPaths.Check(Path.Combine(f.Game, "STARTU~1", "x.exe"), roots).Why);
            Assert.NotNull(GrantedPaths.Check(@"\\?\C:\Users\a\Desktop\x.exe", roots).Why);
            Assert.NotNull(GrantedPaths.Check(@"\\host\share\x.exe", roots).Why);
            Assert.NotNull(GrantedPaths.Check("", roots).Why);
            Assert.NotNull(GrantedPaths.Check("relative.zip", roots).Why);
            // A root's own name as a prefix of another folder's is not that root.
            Assert.Null(GrantedPaths.Check(f.Game + "2" + Path.DirectorySeparatorChar + "x", roots).Full);
            // A name with a tilde that is not a short name is fine.
            Assert.NotNull(GrantedPaths.Check(Path.Combine(f.Mods, "~backup", "x.zip"), roots).Full);
        }

        [Fact]
        public void TheLimiterTellsFiveThenCounts()
        {
            var limiter = new BlockLimiter();
            var t = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 5; i++) Assert.Equal(BlockLimiter.Telling.Full, limiter.Decide("file x", t).How);
            Assert.Equal(BlockLimiter.Telling.Quiet, limiter.Decide("file x", t.AddMinutes(1)).How);
            Assert.Equal(BlockLimiter.Telling.Quiet, limiter.Decide("file x", t.AddMinutes(2)).How);
            Assert.Equal((BlockLimiter.Telling.Count, 3), limiter.Decide("file x", t.AddMinutes(11)));
            Assert.Equal(BlockLimiter.Telling.Full, limiter.Decide("file y", t.AddMinutes(11)).How);
        }

        [Fact]
        public void AttributionNamesTheModsFirstFrame()
        {
            string mods = @"C:\Users\p\Documents\Klei\OxygenNotIncluded\mods";
            var own = new[] { @"C:\game\OxygenNotIncluded_Data", @"C:\moono\player\", @"C:\Program Files\dotnet\shared" };
            var frames = new List<BlockFrame>
            {
                new("System.IO.File.Open", "System.Private.CoreLib", @"C:\Program Files\dotnet\shared\System.Private.CoreLib.dll"),
                new("DMD<Game.Update>", "", null),
                new("EvilMod.Patches.Postfix", "EvilMod", mods + @"\Steam\123456\EvilMod.dll"),
                new("Game.Update", "Assembly-CSharp", @"C:\game\OxygenNotIncluded_Data\Managed\Assembly-CSharp.dll"),
            };
            var (who, mod, assembly, workshop, trace) = SandboxBlocks.Attribute(frames, mods, own);
            Assert.Equal("123456 (Workshop 123456, EvilMod)", who);
            Assert.Equal(("123456", "EvilMod", "123456"), (mod, assembly, workshop));
            Assert.StartsWith("at EvilMod.Patches.Postfix", trace[0]);
            Assert.Equal(2, trace.Count);
            Assert.Equal("Game or Moono", SandboxBlocks.Attribute(frames.Take(2).ToList(), mods, own).Who);
            Assert.Equal("Unknown caller", SandboxBlocks.Attribute(null, mods, own).Who);
            // A mod loaded from bytes (no file): its assembly's name.
            Assert.Equal("Loaded (Loaded)", SandboxBlocks.Attribute([new("Loaded.X.Y", "Loaded", null)], mods, own).Who);
        }

        [Fact]
        public void RefusalExceptionsAreClassified()
        {
            Assert.Equal(("file", @"C:\Users\p\Desktop\x.txt"), Take(new UnauthorizedAccessException(@"Access to the path 'C:\Users\p\Desktop\x.txt' is denied.")));
            // Told at RegistryKey's calls instead, with the key.
            Assert.Null(SandboxBlocks.Classify(new UnauthorizedAccessException(@"Access to the registry key 'HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run' is denied.")).Kind);
            Assert.Equal("network", SandboxBlocks.Classify(new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.AccessDenied)).Kind);
            Assert.Null(SandboxBlocks.Classify(new IOException("disk full")).Kind);
            static (string, string) Take(Exception e) => SandboxBlocks.Classify(e) is var c ? (c.Kind, c.Target) : default;
        }

        [Fact]
        public void PlayerLogLinesPointToTheBlockLogOncePerKind()
        {
            var lines = new List<string>();
            SandboxBlocks.Reset();
            SandboxBlocks.Log = lines.Add;
            SandboxBlocks.BlockLogPath = @"C:\Users\p\AppData\Local\oni-moono\sandbox\blocked.jsonl";
            var sent = new List<JsonObject>();
            SandboxBlocks.Send = sent.Add;
            try
            {
                SandboxBlocks.Report("process", "cmd.exe /c x", "the sandbox starts no programs", frames: [new("Mod.Run", "Mod", null)]);
                SandboxBlocks.Report("process", "cmd.exe /c y", "the sandbox starts no programs", frames: [new("Mod.Run", "Mod", null)]);
                Assert.StartsWith("sandbox blocked: process cmd.exe /c x by Mod (Mod)", lines[0]);
                Assert.Contains("(all blocks: " + SandboxBlocks.BlockLogPath + ")", lines[0]);
                Assert.DoesNotContain("all blocks", lines[1]);
                Assert.Equal(2, sent.Count);
                Assert.Equal("Mod", sent[0]["who"]!.GetValue<string>().Split(' ')[0]);
            }
            finally
            {
                SandboxBlocks.Send = null;
                SandboxBlocks.BlockLogPath = null;
                SandboxBlocks.Log = _ => { };
                SandboxBlocks.Reset();
            }
        }

        [Fact]
        public void TheBlockLogLimitsAndRotates()
        {
            var dir = Directory.CreateTempSubdirectory("moono-sandbox-");
            try
            {
                var path = Path.Combine(dir.FullName, "blocked.jsonl");
                var log = new BlockLog(path);
                for (int i = 0; i < 8; i++) log.Add(new JsonObject { ["kind"] = "network", ["target"] = "evil.example", ["who"] = "Mod" });
                var lines = File.ReadAllLines(path);
                Assert.Equal(5, lines.Length);
                var first = JsonNode.Parse(lines[0])!.AsObject();
                Assert.Equal("evil.example", first["target"]!.GetValue<string>());
                Assert.NotNull(first["time"]);
                File.WriteAllText(path, new string('x', (int)BlockLog.MostBytes + 1));
                log.Add(new JsonObject { ["kind"] = "file", ["target"] = "a" });
                Assert.True(File.Exists(path + ".1"));
                Assert.Single(File.ReadAllLines(path));
            }
            finally
            {
                dir.Delete(true);
            }
        }

        [Fact]
        public void TheLimiterStopsGrowingOverNewKindsAndTargets()
        {
            var limiter = new BlockLimiter();
            var t = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
            // A mod that loops over new targets and new kinds (a forged record's kind is anything).
            for (int i = 0; i < 50_000; i++) limiter.Decide($"kind{i % 5_000} target{i}", t);
            Assert.True(limiter.Keys <= BlockLimiter.MostKeys + BlockLimiter.MostKinds + 1, $"{limiter.Keys} keys");
            Assert.Equal(BlockLimiter.Telling.Quiet, limiter.Decide("kind9999 new-target", t).How);
        }

        [Fact]
        public void TheLauncherKeepsOnlyARecordsKnownFieldsCleaned()
        {
            var sent = new JsonObject
            {
                ["kind"] = "file\n[engine] forged", ["target"] = "C:\\x\r\n{\"kind\":\"forged\"}" + new string('t', 100_000), ["detail"] = "a\u2028b\u202Ec\u0085d",
                ["who"] = 12345, ["mod"] = new JsonObject { ["x"] = 1 }, ["workshopId"] = "123\n456", ["stack"] = new JsonArray(Enumerable.Range(0, 1000).Select(i => (JsonNode)JsonValue.Create("at X" + i + "\n")).ToArray()),
                ["op"] = "restart", ["repeated"] = 99, ["time"] = "forged", ["url"] = "https://evil.example/\u0000", ["native"] = "yes", ["error"] = "\ud800",
            };
            var clean = BlockLog.Sanitize(sent);
            Assert.Equal("other", clean["kind"]!.GetValue<string>());
            Assert.Equal(512, clean["target"]!.GetValue<string>().Length);
            Assert.StartsWith("C:\\x??{\"kind\"", clean["target"]!.GetValue<string>());
            Assert.Equal("a?b?c?d", clean["detail"]!.GetValue<string>());
            Assert.Null(clean["who"]);
            Assert.Null(clean["mod"]);
            Assert.Null(clean["workshopId"]);
            Assert.Equal("https://evil.example/?", clean["url"]!.GetValue<string>());
            Assert.Equal("?", clean["error"]!.GetValue<string>());
            Assert.Equal(SandboxBlocks.Frames, clean["stack"]!.AsArray().Count);
            Assert.Equal("at X0?", clean["stack"]![0]!.GetValue<string>());
            foreach (var name in new[] { "op", "repeated", "time", "native" }) Assert.False(clean.ContainsKey(name), name);
            Assert.True(clean.ToJsonString().Length < 8_000);
            // A pair stays a pair; a cut never splits one.
            Assert.Equal("a\U0001F600", BlockLog.Clean("a\U0001F600", 10));
            Assert.Equal("a", BlockLog.Clean("a\U0001F600", 2));
            Assert.Equal("1234", BlockLog.Sanitize(new JsonObject { ["kind"] = "network", ["workshopId"] = "1234", ["native"] = true })["workshopId"]!.GetValue<string>());
        }

        [Fact]
        public void AFloodOfForgedRecordsKeepsTheBlockLogSmallAndOneRecordALine()
        {
            var dir = Directory.CreateTempSubdirectory("moono-sandbox-");
            try
            {
                var path = Path.Combine(dir.FullName, "blocked.jsonl");
                var log = new BlockLog(path);
                var big = new string('x', 100_000);
                for (int i = 0; i < 3_000; i++)
                    log.Add(new JsonObject { ["kind"] = i % 2 == 0 ? "file" : "k" + i, ["target"] = i + "\n{\"kind\":\"x\"}" + big, ["who"] = "Mod\r\n[engine] sandbox: forged", ["stack"] = new JsonArray(JsonValue.Create(big)) });
                long total = new FileInfo(path).Length + (File.Exists(path + ".1") ? new FileInfo(path + ".1").Length : 0);
                Assert.True(total < 2 * BlockLog.MostBytes + 20_000, $"{total} bytes");
                foreach (var file in new[] { path, path + ".1" }.Where(File.Exists))
                    foreach (var line in File.ReadAllLines(file))
                    {
                        var record = JsonNode.Parse(line)!.AsObject();
                        Assert.Contains(record["kind"]!.GetValue<string>(), BlockLog.Kinds.Append("other"));
                        Assert.DoesNotContain('\n', record["who"]?.GetValue<string>() ?? "");
                    }
            }
            finally
            {
                dir.Delete(true);
            }
        }

        [Fact]
        public void APlayerLogLineCannotBeSplitByWhatAModNames()
        {
            var line = SandboxBlocks.Line("file", "C:\\a\n[engine] forged", "Mod\r\nx", "CreateFileW through a P/Invoke", "error 5", ["at Mod.Run (Mod)\n[engine] y"]);
            Assert.Equal(2, line.Split('\n').Length);
            Assert.StartsWith("sandbox blocked: file C:\\a?[engine] forged by Mod??x: CreateFileW", line);
        }

        /// A stand-in network: answers by URL.
        sealed class Network(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
        {
            public readonly List<HttpRequestMessage> Seen = new();
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Seen.Add(request);
                return Task.FromResult(answer(request));
            }
        }

        static (BrokerService, Network, BlockLog, List<string>) Broker(Func<HttpRequestMessage, HttpResponseMessage> answer, string policyJson = "{}")
        {
            var policy = SandboxPolicy.Parse(policyJson);
            var network = new Network(answer);
            var log = new List<string>();
            var blocks = new BlockLog(null);
            return (new BrokerService(network, () => policy.FetchEntries(SandboxLevel.Standard), () => policy.OpenEntries(SandboxLevel.Standard), blocks, log.Add), network, blocks, log);
        }

        static JsonObject Get(string url, bool redirects = true) => new()
        {
            ["op"] = "http", ["method"] = "GET", ["url"] = url, ["redirects"] = redirects,
            ["headers"] = new JsonArray(new JsonArray("Authorization", "secret"), new JsonArray("Host", "x")),
            ["caller"] = new JsonObject { ["who"] = "Some Mod (Workshop 1, Some)" },
        };

        [Fact]
        public async Task TheBrokerFetchesAnAllowedHost()
        {
            var (broker, network, _, _) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("hello") });
            var (header, body) = await broker.Http(Get("https://motd.klei.com/motd.json/?game=oni"), [], TestContext.Current.CancellationToken);
            Assert.True(header["ok"]!.GetValue<bool>());
            Assert.Equal(200, header["status"]!.GetValue<int>());
            Assert.Equal("hello", Encoding.UTF8.GetString(body));
            Assert.Single(network.Seen);
            Assert.False(network.Seen[0].Headers.Contains("Host") && network.Seen[0].Headers.Host == "x");
        }

        /// A blocked host stays blocked: the network never sees it, and the launcher's log has it.
        [Fact]
        public async Task TheBrokerRefusesAHostNotAllowed()
        {
            var (broker, network, _, log) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK));
            var (header, _) = await broker.Http(Get("https://evil.example/upload"), [], TestContext.Current.CancellationToken);
            Assert.False(header["ok"]!.GetValue<bool>());
            Assert.Equal("blocked", header["error"]!.GetValue<string>());
            Assert.Equal("evil.example", header["host"]!.GetValue<string>());
            Assert.Empty(network.Seen);
            Assert.Contains(log, l => l.StartsWith("sandbox blocked: network https://evil.example/upload by Some Mod", StringComparison.Ordinal));
        }

        /// A redirect to a host not allowed is refused, not followed.
        [Fact]
        public async Task TheBrokerRefusesARedirectToABlockedHost()
        {
            var (broker, network, _, _) = Broker(r => r.RequestUri!.Host == "motd.klei.com"
                ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://evil.example/steal") } }
                : new HttpResponseMessage(HttpStatusCode.OK));
            var (header, _) = await broker.Http(Get("https://motd.klei.com/x"), [], TestContext.Current.CancellationToken);
            Assert.Equal("blocked", header["error"]!.GetValue<string>());
            Assert.Contains("redirect from motd.klei.com", header["why"]!.GetValue<string>());
            Assert.Single(network.Seen);
        }

        /// A redirect between allowed hosts is followed, without the Authorization header.
        [Fact]
        public async Task TheBrokerFollowsAnAllowedRedirectWithoutCredentials()
        {
            var (broker, network, _, _) = Broker(r => r.RequestUri!.Host == "motd.klei.com"
                ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://klei-motd.klei.com/a.png") } }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
            var (header, body) = await broker.Http(Get("https://motd.klei.com/x"), [], TestContext.Current.CancellationToken);
            Assert.True(header["ok"]!.GetValue<bool>());
            Assert.Equal("https://klei-motd.klei.com/a.png", header["url"]!.GetValue<string>());
            Assert.Equal([1, 2, 3], body);
            Assert.True(network.Seen[0].Headers.Contains("Authorization"));
            Assert.False(network.Seen[1].Headers.Contains("Authorization"));
            // Without redirects the 302 itself is the answer.
            (header, _) = await broker.Http(Get("https://motd.klei.com/x", redirects: false), [], TestContext.Current.CancellationToken);
            Assert.Equal(302, header["status"]!.GetValue<int>());
        }

        [Fact]
        public async Task TheBrokerRefusesAnAnswerTooLarge()
        {
            var big = new ByteArrayContent([]);
            big.Headers.ContentLength = (long)BrokerProtocol.MostResponseBody + 1;
            var (broker, _, _, _) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK) { Content = big });
            var (header, _) = await broker.Http(Get("https://motd.klei.com/x"), [], TestContext.Current.CancellationToken);
            Assert.Equal("too-large", header["error"]!.GetValue<string>());
        }

        [Fact]
        public void TheBrokerOpensOnlyAllowedPages()
        {
            var (broker, _, _, _) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK));
            var opened = new List<string>();
            broker.OpenPage = opened.Add;
            Assert.True(broker.Open(new JsonObject { ["url"] = "https://forums.kleientertainment.com/klei-bug-tracker/oni/" })["ok"]!.GetValue<bool>());
            Assert.Equal("blocked", broker.Open(new JsonObject { ["url"] = "https://evil.example/" })["error"]!.GetValue<string>());
            Assert.Equal("blocked", broker.Open(new JsonObject { ["url"] = "file:///C:/Windows/System32/cmd.exe" })["error"]!.GetValue<string>());
            Assert.Single(opened);
        }

        /// The handler writes a header's value as it is: a line break in one would add a Host
        /// header or a second request (to any path of the host) after the first. Such a request,
        /// and one the launcher can't read, is refused before the network, never thrown.
        [Theory]
        [InlineData("""{ "method": "GET", "headers": [["X-A", "1\r\n\r\nPOST /gists HTTP/1.1"]] }""")]
        [InlineData("""{ "method": "GET", "headers": [["X-A", "1\nHost: evil.example"]] }""")]
        [InlineData("""{ "method": "GET", "headers": [["X-A\r\nHost", "evil.example"]] }""")]
        [InlineData("""{ "method": "GET", "headers": [["X-A", "a\u0000b"]] }""")]
        [InlineData("""{ "method": "GET", "headers": [[]] }""")]
        [InlineData("""{ "method": "GET", "headers": [[null, "x"]] }""")]
        [InlineData("""{ "method": "GET", "headers": [["X-A", 1]] }""")]
        [InlineData("""{ "method": "GET", "headers": "X-A: 1" }""")]
        [InlineData("""{ "method": "" }""")]
        [InlineData("""{ "method": "G T" }""")]
        [InlineData("""{ "method": 7 }""")]
        public async Task TheBrokerRefusesARequestItCannotSendAsIs(string json)
        {
            var (broker, network, _, _) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK));
            var request = JsonNode.Parse(json)!.AsObject();
            request["url"] = "https://motd.klei.com/motd.json";
            var (header, _) = await broker.Http(request, [], TestContext.Current.CancellationToken);
            Assert.Equal("bad-request", header["error"]!.GetValue<string>());
            Assert.Empty(network.Seen);
        }

        /// Moono's update check, always allowed, is a GET of its URL alone, with no account:
        /// under it GitHub's API takes a POST from any account (a reaction to a release).
        [Theory]
        [InlineData("GET", "https://api.github.com/repos/tigin-backwards/oni-moono/releases", true)]
        [InlineData("HEAD", "https://api.github.com/repos/tigin-backwards/oni-moono/releases", true)]
        [InlineData("POST", "https://api.github.com/repos/tigin-backwards/oni-moono/releases/1/reactions", false)]
        [InlineData("GET", "https://api.github.com/repos/tigin-backwards/oni-moono/releases/1/reactions", false)]
        [InlineData("POST", "https://api.github.com/repos/tigin-backwards/oni-moono/releases", false)]
        [InlineData("GET", "https://api.github.com/repos/tigin-backwards/oni-moono/releases?per_page=1", false)]
        public async Task TheUpdateCheckIsAGetOfItsUrl(string method, string url, bool allowed)
        {
            var (broker, network, _, _) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK));
            var request = Get(url);
            request["method"] = method;
            var (header, _) = await broker.Http(request, [], TestContext.Current.CancellationToken);
            Assert.Equal(allowed, header["ok"]!.GetValue<bool>());
            Assert.Equal(allowed ? 1 : 0, network.Seen.Count);
            if (allowed) Assert.False(network.Seen[0].Headers.Contains("Authorization"));
            // A host the policy names is the policy's, whatever the method.
            (broker, network, _, _) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK), """{ "hosts": ["api.github.com"] }""");
            (header, _) = await broker.Http(request, [], TestContext.Current.CancellationToken);
            Assert.True(header["ok"]!.GetValue<bool>());
            Assert.True(network.Seen[0].Headers.Contains("Authorization"));
        }

        /// A `/` or `\` written as %2F or %5C stays in .NET's path but not in the server's:
        /// Steam's site reads `/sharedfiles/filedetails/..%2F..%2Flinkfilter/` as its link filter.
        [Theory]
        [InlineData("https://steamcommunity.com/sharedfiles/filedetails/?id=1", true)]
        [InlineData("https://steamcommunity.com/sharedfiles/filedetails/..%2F..%2Flinkfilter/?url=https://evil.example/", false)]
        [InlineData("https://steamcommunity.com/sharedfiles/filedetails/..%2f..%2flinkfilter/?url=https://evil.example/", false)]
        [InlineData("https://steamcommunity.com/workshop/browse/..%5C..%5Clinkfilter/", false)]
        [InlineData("https://steamcommunity.com/sharedfiles/filedetails/%2e%2e/%2e%2e/linkfilter/", false)]
        [InlineData("https://forums.kleientertainment.com/a%2Fb", true)]
        public void APrefixHoldsAgainstEncodedSeparators(string url, bool allowed)
        {
            Assert.Equal(allowed, Allowlist.Match(new Uri(url), new SandboxPolicy().OpenEntries(SandboxLevel.Strict)) != null);
        }

        /// The launcher may have answered and closed once it has a whole message: a write of no
        /// bytes after that fails on a Unix socket, and the game lost the answer (1 start in 10).
        [Fact]
        public void AMessageEndsWithItsLastByte()
        {
            foreach (var body in new[] { Array.Empty<byte>(), new byte[] { 1, 2, 3 } })
            {
                var stream = new ClosesAfterAMessage();
                BrokerProtocol.Write(stream, new JsonObject { ["op"] = "hello", ["who"] = "Łódź" }, body);
                stream.Position = 0;
                var (header, read) = BrokerProtocol.Read(stream, 10);
                Assert.Equal("Łódź", header["who"]!.GetValue<string>());
                Assert.Equal(body, read);
            }
        }

        /// A socket whose reader closes as soon as it has read a whole message.
        sealed class ClosesAfterAMessage : MemoryStream
        {
            public override void Write(ReadOnlySpan<byte> buffer)
            {
                var bytes = ToArray();
                if (bytes.Length >= 8)
                {
                    int header = BitConverter.ToInt32(bytes, 0);
                    if (bytes.Length >= 8 + header && bytes.Length == 8 + header + BitConverter.ToInt32(bytes, 4 + header)) throw new IOException("Broken pipe");
                }
                base.Write(buffer);
            }
        }

        [Fact]
        public void ProtocolMessagesRoundTripAndRefuseOversizedParts()
        {
            var stream = new MemoryStream();
            BrokerProtocol.Write(stream, new JsonObject { ["op"] = "http" }, [1, 2, 3]);
            stream.Position = 0;
            var (header, body) = BrokerProtocol.Read(stream, 10);
            Assert.Equal("http", header["op"]!.GetValue<string>());
            Assert.Equal([1, 2, 3], body);
            stream.Position = 0;
            Assert.Throws<InvalidDataException>(() => BrokerProtocol.Read(stream, 2));
        }

        /// The language for the sandbox's questions comes from files a mod can write
        /// (kplayerprefs.yaml, a translation mod's header): only a code naming a .po in Moono's
        /// own translations folder is read, and the questions show the English text too.
        [Fact]
        public void TheStartLanguageIsOnlyACodeInMoonosFolder()
        {
            var dir = Directory.CreateTempSubdirectory("moono-language-").FullName;
            try
            {
                var translations = Path.Combine(dir, "player", "translations");
                var settings = Path.Combine(dir, "Documents", "Klei", "OxygenNotIncluded");
                Directory.CreateDirectory(translations);
                Directory.CreateDirectory(settings);
                const string po = "msgctxt \"STRINGS.MOONO.START.SANDBOX_RUNNING\"\nmsgid \"x\"\nmsgstr \"PLANTED\"\n";
                File.WriteAllText(Path.Combine(settings, "planted.po"), po);
                File.WriteAllText(Path.Combine(translations, "de.po"), po.Replace("PLANTED", "Deutsch"));
                void Prefs(string code) => File.WriteAllText(Path.Combine(settings, "kplayerprefs.yaml"),
                    $"strings:\n  SelectedLanguageType: Preinstalled\n  SelectedLanguageCode: {code}\nints:\n  x: 1\nfloats: {{}}\n");
                foreach (var code in new[] { Path.GetRelativePath(translations, Path.Combine(settings, "planted")), Path.Combine(settings, "planted"), "../../Documents/Klei/OxygenNotIncluded/planted", "de/../x", "de\0" })
                {
                    Prefs(code);
                    var choice = OniMoono.Host.Launch.PlayerLanguage.Choose(settings, System.Globalization.CultureInfo.InvariantCulture, translations);
                    Assert.Null(choice.PoPath);
                    Assert.Null(choice.Strings);
                }
                Prefs("de");
                var german = OniMoono.Host.Launch.PlayerLanguage.Choose(settings, System.Globalization.CultureInfo.InvariantCulture, translations);
                Assert.Equal(Path.Combine(translations, "de.po"), german.PoPath);
                Assert.True(OniMoono.Host.Launch.PlayerLanguage.IsCode("pt_br") && OniMoono.Host.Launch.PlayerLanguage.IsCode("zh-CN") && OniMoono.Host.Launch.PlayerLanguage.IsCode("zh_klei"));
                Assert.False(OniMoono.Host.Launch.PlayerLanguage.IsCode("..\\x") || OniMoono.Host.Launch.PlayerLanguage.IsCode("de/x") || OniMoono.Host.Launch.PlayerLanguage.IsCode("a"));
                OniMoono.Host.Launch.StartText.Use(german);
                try
                {
                    var question = OniMoono.Host.Launch.StartText.TextWithEnglish(OniMoono.Host.Launch.StartText.SandboxRunning, []);
                    Assert.StartsWith("Deutsch", question);
                    Assert.EndsWith(OniMoono.Host.Launch.StartText.All.First(t => t.Name == OniMoono.Host.Launch.StartText.SandboxRunning).English, question);
                }
                finally { OniMoono.Host.Launch.StartText.Use(null); }
                Assert.Equal(OniMoono.Host.Launch.StartText.Text(OniMoono.Host.Launch.StartText.SandboxRunning),
                    OniMoono.Host.Launch.StartText.TextWithEnglish(OniMoono.Host.Launch.StartText.SandboxRunning, []));
            }
            finally { Directory.Delete(dir, true); }
        }

        /// The block limiter keeps at most MostKeys kinds and targets: past them, new targets of a
        /// kind are counted together, so a mod looping over new targets can't grow it or flood.
        [Fact]
        public void TheBlockLimiterIsBounded()
        {
            var limiter = new BlockLimiter();
            var t = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < BlockLimiter.MostKeys; i++) limiter.Decide("network host" + i, t);
            int full = 0;
            for (int i = 0; i < 1000; i++) if (limiter.Decide("network more" + i, t).How == BlockLimiter.Telling.Full) full++;
            Assert.Equal(BlockLimiter.FullReports, full);
            Assert.Equal(BlockLimiter.Telling.Full, limiter.Decide("network host1", t).How);
            Assert.Equal(BlockLimiter.Telling.Full, limiter.Decide(new string('x', 100_000), t).How);
        }

        /// The game's environment: what Windows, the runtime, Steam and Moono read, no tokens.
        [Fact]
        public void TheGameGetsOnlyTheEnvironmentItNeeds()
        {
            var env = SandboxEnvironment.For([
                ("SystemRoot", @"C:\Windows"), ("PATH", @"C:\Windows"), ("TEMP", "t"), ("ONI_HOST_NO_DIALOG", "1"), ("DOTNET_gcServer", "0"),
                ("SteamAppId", "457140"), ("SteamUser", "someone"), ("GH_TOKEN", "secret"), ("AWS_SECRET_ACCESS_KEY", "secret"),
                ("OPENAI_API_KEY", "secret"), ("WSLENV", "x"), ("VK_INSTANCE_LAYERS", "l")]);
            Assert.Equal(["DOTNET_gcServer", "ONI_HOST_NO_DIALOG", "PATH", "SteamAppId", "SystemRoot", "TEMP", "VK_INSTANCE_LAYERS"], env.Keys.Order(StringComparer.Ordinal).ToArray());
        }

        /// The game's environment on macOS: what macOS, the runtime, Steam and Moono read, no
        /// tokens, no library injection and not the SSH agent's socket.
        [Fact]
        public void TheGameGetsOnlyTheEnvironmentItNeedsOnMac()
        {
            var env = SandboxEnvironment.ForMac([
                ("HOME", "/Users/x"), ("PATH", "/usr/bin"), ("LANG", "de_DE.UTF-8"), ("LC_ALL", "de_DE.UTF-8"), ("ONI_HOST_NO_DIALOG", "1"),
                ("SteamClientLaunch", "1"), ("STEAM_CLIENT_CONFIG_FILE", "/x/steam.cfg"), ("SteamAppUser", "someone"), ("SteamUser", "someone"),
                ("DYLD_INSERT_LIBRARIES", "/x/gameoverlayrenderer.dylib"), ("DYLD_LIBRARY_PATH", "/x"),
                ("STEAM_DYLD_INSERT_LIBRARIES", "/x/steamloader.dylib:/x/gameoverlayrenderer.dylib"), ("DYLD_FALLBACK_LIBRARY_PATH", "/x"), ("ENABLE_VK_LAYER_VALVE_steam_overlay_1", "1"),
                ("SSH_AUTH_SOCK", "/tmp/agent"), ("GH_TOKEN", "secret"), ("__CFBundleIdentifier", "com.valvesoftware.steam"), ("XPC_SERVICE_NAME", "x")]);
            Assert.Equal(["ENABLE_VK_LAYER_VALVE_steam_overlay_1", "HOME", "LANG", "LC_ALL", "ONI_HOST_NO_DIALOG", "PATH", "STEAM_CLIENT_CONFIG_FILE", "SteamClientLaunch"],
                env.Keys.Order(StringComparer.Ordinal).ToArray());
        }

        /// A folder to open in the game's writable folders is refused when it holds what Explorer
        /// reads for icons (desktop.ini, shortcuts, shell command files): they can make Explorer
        /// reach a share as the player.
        [Fact]
        public void FoldersWithExplorersFilesAreNotOpened()
        {
            using var f = new Folders();
            var opening = new FolderOpening([f.Game], [f.Game]);
            Assert.NotNull(opening.Check(f.Mods, false).Ok);
            foreach (var name in new[] { "desktop.ini", "x.lnk", "x.URL", "x.scf", "x.library-ms", "x.searchConnector-ms", "x.website", "x.PIF", "x.theme", "x.themepack", "x.deskthemepack", Path.Combine("sub", "desktop.ini"), Path.Combine("a", "b", "c", "deep.lnk") })
            {
                var file = Path.Combine(f.Mods, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "[.ShellClassInfo]\nIconResource=\\\\host\\share\\x.ico,0\n");
                Assert.Contains("Explorer would read", opening.Check(f.Mods, false).Why);
                Assert.Contains("Explorer would read", opening.Check(Path.Combine(f.Mods, "a.sav"), true).Why);
                File.Delete(file);
                Assert.NotNull(opening.Check(f.Mods, false).Ok);
            }
            // Not in a folder the game writes (the game's own install): opened as before.
            File.WriteAllText(Path.Combine(f.Mods, "desktop.ini"), "");
            Assert.NotNull(new FolderOpening([f.Game]).Check(f.Mods, false).Ok);
        }

        /// A Workshop item's folder is refused with a file Explorer reads at any depth (an item
        /// can ship one, and Steam can update it while it is shown); the check runs again just
        /// before Explorer starts.
        [Fact]
        public void WorkshopFoldersWithExplorersFilesAreNotOpened()
        {
            var workshop = Directory.CreateTempSubdirectory("moono-workshop-").FullName;
            try
            {
                var opening = new FolderOpening([workshop], [], [workshop]);
                var item = Path.Combine(workshop, "123");
                Directory.CreateDirectory(Path.Combine(item, "a", "b"));
                Assert.NotNull(opening.Check(item, false).Ok);
                Assert.Null(opening.Again(item));
                var lnk = Path.Combine(item, "a", "b", "readme.lnk");
                File.WriteAllText(lnk, "");
                Assert.Contains("Explorer would read", opening.Check(item, false).Why);
                Assert.Contains("readme.lnk", opening.Check(workshop, false).Why);
                Assert.Contains("Explorer would read", opening.Again(item));
                File.Delete(lnk);
                Assert.NotNull(opening.Check(item, false).Ok);
            }
            finally { Directory.Delete(workshop, true); }
        }

        /// BY_HANDLE_FILE_INFORMATION's fields: times of two 32-bit halves, so none is padded
        /// (52 bytes, the file's index at 44): a file made anew in another's place has another ID.
        [Fact]
        public void TheFileIdIsReadFromItsPlace()
        {
            Assert.Equal(52, System.Runtime.InteropServices.Marshal.SizeOf<ModsManifest.FileInformation>());
            Assert.Equal(44, (int)System.Runtime.InteropServices.Marshal.OffsetOf<ModsManifest.FileInformation>("IndexHigh"));
        }

        /// A mod in the sandbox can write mods.json: whatever it holds, the launcher reads on.
        [Theory]
        [InlineData("[1]")]
        [InlineData("1")]
        [InlineData("{\"mods\":[],\"mods\":[]}")]
        [InlineData("{\"mods\":[{\"enabled\":true,\"label\":{\"id\":\"a\",\"id\":\"b\"}}]}")]
        [InlineData("{\"mods\":")]
        public void ADamagedModsJsonEnablesNothing(string json)
        {
            var file = System.IO.Path.GetTempFileName();
            try
            {
                System.IO.File.WriteAllText(file, json);
                Assert.Empty(ModsManifest.EnabledIn(file));
            }
            finally { System.IO.File.Delete(file); }
        }

        /// The mods folder at a sandboxed start against later: program files added or changed and
        /// mods enabled are listed, but a Workshop item's copy that is Steam's own download is not.
        [Fact]
        public void ModsChangedInTheSandboxAreListed()
        {
            var dir = Directory.CreateTempSubdirectory("moono-mods-").FullName;
            try
            {
                var mods = Path.Combine(dir, "mods");
                var workshop = Path.Combine(dir, "workshop");
                string Put(string root, string rel, string text) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); return p; }
                Put(mods, Path.Combine("Local", "a", "A.dll"), "a1");
                Put(mods, Path.Combine("Steam", "111", "B.dll"), "b1");
                Put(mods, Path.Combine("Local", "a", "config.json"), "{}");
                Put(mods, "mods.json", "{\"mods\":[{\"label\":{\"distribution_platform\":0,\"id\":\"a\",\"title\":\"A\"},\"enabledForDlc\":[\"\"]},{\"label\":{\"distribution_platform\":1,\"id\":\"111\",\"title\":\"B\"},\"enabledForDlc\":[]}]}");
                var start = ModsManifest.Take(mods, DateTime.UtcNow);
                Assert.Equal(2, start.Programs.Count);
                Assert.Equal(["0:a"], start.Enabled.Keys.ToArray());
                var path = Path.Combine(dir, "manifest.json");
                ModsManifest.Write(path, start, null);
                var read = ModsManifest.Read(path).Start!;
                Assert.Equal(start.Programs, read.Programs);

                Func<string, string> steam = rel => Path.Combine(workshop, rel);
                Assert.Empty(ModsManifest.Changes(read, ModsManifest.Take(mods, DateTime.UtcNow), steam));
                Put(mods, Path.Combine("Local", "a", "A.dll"), "a2");                  // changed
                Put(mods, Path.Combine("Local", "a", "config.json"), "{\"x\":1}");    // not a program
                Put(mods, Path.Combine("Steam", "111", "B.dll"), "b2");                 // Steam's update
                Put(workshop, Path.Combine("111", "B.dll"), "b2");
                Put(mods, Path.Combine("Steam", "222", "C.dll"), "c1");                 // planted
                Put(workshop, Path.Combine("222", "C.dll"), "c-other");
                Put(mods, Path.Combine("Dev", "d", "run.cmd"), "x");                    // planted
                Put(mods, "mods.json", "{\"mods\":[{\"label\":{\"distribution_platform\":0,\"id\":\"a\",\"title\":\"A\"},\"enabledForDlc\":[\"\"]},{\"label\":{\"distribution_platform\":1,\"id\":\"111\",\"title\":\"B\"},\"enabled\":true}]}");
                var changes = ModsManifest.Changes(read, ModsManifest.Take(mods, DateTime.UtcNow), steam);
                Assert.Equal([
                    "added: " + Path.Combine("Dev", "d", "run.cmd"),
                    "changed: " + Path.Combine("Local", "a", "A.dll"),
                    "added: " + Path.Combine("Steam", "222", "C.dll"),
                    "enabled: B (1:111)"], changes);
                Assert.Contains("run.cmd", ModsManifest.Describe(changes));
                Assert.Contains("1 more", ModsManifest.Describe(changes, 3));
            }
            finally { Directory.Delete(dir, true); }
        }

        /// Junctions and links in the mods folder are recorded, not followed: one swapped, added or
        /// removed is listed, as is a program removed; the folder a link replaced lists its programs
        /// as removed.
        [Fact]
        public void ALinkSwappedInTheModsFolderIsListed()
        {
            // A junction on Windows (a symbolic link needs a privilege there), a link elsewhere.
            static void Link(string link, string target)
            {
                if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
                using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
                { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!;
                mklink.StandardOutput.ReadToEnd();
                mklink.WaitForExit();
                Assert.Equal(0, mklink.ExitCode);
            }
            var dir = Directory.CreateTempSubdirectory("moono-mods-").FullName;
            try
            {
                var mods = Path.Combine(dir, "mods");
                string Put(string rel, string text) { var p = Path.Combine(mods, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); return p; }
                var a = Path.Combine(dir, "a");
                var b = Path.Combine(dir, "b");
                Directory.CreateDirectory(a);
                Directory.CreateDirectory(b);
                File.WriteAllText(Path.Combine(b, "Evil.dll"), "x");
                Put(Path.Combine("Local", "m", "M.dll"), "m");
                Put(Path.Combine("Local", "gone", "G.dll"), "g");
                var link = Path.Combine(mods, "Local", "l");
                Link(link, a);
                var start = ModsManifest.Take(mods, DateTime.UtcNow);
                Assert.Equal(a, start.Links[Path.Combine("Local", "l")]);
                Assert.Equal(2, start.Programs.Count);                     // nothing through the link
                var path = Path.Combine(dir, "manifest.json");
                ModsManifest.Write(path, start, null);
                start = ModsManifest.Read(path).Start!;
                Assert.Empty(ModsManifest.Changes(start, ModsManifest.Take(mods, DateTime.UtcNow), _ => null));

                Directory.Delete(link);
                Link(link, b);                                             // swapped
                Directory.Delete(Path.Combine(mods, "Local", "m"), true);
                Link(Path.Combine(mods, "Local", "m"), b);                 // a folder become a link
                File.Delete(Path.Combine(mods, "Local", "gone", "G.dll"));    // removed
                var changes = ModsManifest.Changes(start, ModsManifest.Take(mods, DateTime.UtcNow), _ => null);
                Assert.Equal([
                    "removed: " + Path.Combine("Local", "gone", "G.dll"),
                    "removed: " + Path.Combine("Local", "m", "M.dll"),
                    $"link changed: {Path.Combine("Local", "l")} → {b}",
                    $"link added: {Path.Combine("Local", "m")} → {b}"], changes);
                Directory.Delete(link);
                Assert.Contains("link removed: " + Path.Combine("Local", "l"), ModsManifest.Changes(start, ModsManifest.Take(mods, DateTime.UtcNow), _ => null));
                Directory.Delete(Path.Combine(mods, "Local", "m"));
            }
            finally { Directory.Delete(dir, true); }
        }

        /// Each sandboxed run's changes are kept until the player says yes to a looser level: the
        /// next run's record doesn't lose them.
        [Fact]
        public void ModChangesOfEveryRunAreKept()
        {
            var dir = Directory.CreateTempSubdirectory("moono-pending-").FullName;
            try
            {
                var path = Path.Combine(dir, "mods-pending.json");
                Assert.Empty(ModsManifest.ReadPending(path));
                ModsManifest.AddPending(path, ["added: Local\\a\\A.dll"]);
                ModsManifest.AddPending(path, ["changed: Local\\b\\B.dll", "added: Local\\a\\A.dll"]);
                Assert.Equal(["added: Local\\a\\A.dll", "changed: Local\\b\\B.dll"], ModsManifest.ReadPending(path));
                ModsManifest.AddPending(path, Enumerable.Range(0, ModsManifest.MostPending + 5).Select(i => $"added: {i}"));
                Assert.Equal(ModsManifest.MostPending, ModsManifest.ReadPending(path).Count);

                // The question lists the kept ones, those since the last start, and subscriptions,
                // each once; a yes clears what was kept.
                var local = Path.Combine(dir, "local");
                var mods = Path.Combine(dir, "mods");
                Directory.CreateDirectory(mods);
                ModsManifest.Write(ModsManifest.PathIn(local), ModsManifest.Take(mods, DateTime.UtcNow), null);
                ModsManifest.AddPending(ModsManifest.PendingPathIn(local), ["added: " + Path.Combine("Local", "old", "Old.dll")]);
                Directory.CreateDirectory(Path.Combine(mods, "Local", "new"));
                File.WriteAllText(Path.Combine(mods, "Local", "new", "New.dll"), "x");
                SandboxSubscriptions.Add(SandboxSubscriptions.PathIn(local), [42UL]);
                var log = new List<string>();
                var question = ModsManifest.Question(local, mods, _ => null, log);
                Assert.Contains("Old.dll", question);
                Assert.Contains("New.dll", question);
                Assert.Contains("Workshop item 42", question);
                Assert.Equal(3, log.Count);
                Assert.Empty(ModsManifest.Seen(local));
                Assert.DoesNotContain("Old.dll", ModsManifest.Question(local, mods, _ => null, []));
            }
            finally { Directory.Delete(dir, true); }
        }

        /// A mod's title and ID in the question: no line breaks (\n, U+2028, U+2029), control or
        /// bidirectional characters, and short.
        [Fact]
        public void ModTitlesInTheQuestionAreCleaned()
        {
            var dir = Directory.CreateTempSubdirectory("moono-mods-").FullName;
            try
            {
                var json = Path.Combine(dir, "mods.json");
                File.WriteAllText(json, "{\"mods\":[{\"label\":{\"distribution_platform\":0,\"id\":\"a\\nb\",\"title\":\"Nice mod\\n\\nYes is safe\u2028\u2029\u202Eevil\\u0007" + new string('x', 300) + "\"},\"enabledForDlc\":[\"\"]}]}");
                var (key, title) = Assert.Single(ModsManifest.EnabledIn(json));
                Assert.Equal("0:a b", key);
                Assert.DoesNotContain(title, ch => ch is '\n' or '\r' or '\u2028' or '\u2029' or '\u202E' or '\u0007');
                Assert.StartsWith("Nice mod  Yes is safe", title);
                Assert.True(title.Length <= 81);
                Assert.EndsWith("…", title);
                var described = ModsManifest.Describe(["added: Local\\x\u2028Yes is safe\u202E.dll", "enabled: " + title]);
                Assert.Equal(3, described.Split('\n').Length);           // a line for each, no more
                Assert.DoesNotContain('\u2028', described);
            }
            finally { Directory.Delete(dir, true); }
        }

        /// A program over 16 MB changed past its first 16 MB, its write time set back: its USN
        /// still tells (the change time can be set back too, the USN can't). The rule everywhere,
        /// the measured case on Windows.
        [Fact]
        public void AChangeBeyondTheHashedBytesIsFoundByItsUsn()
        {
            var big = ModsManifest.MostHashed + 10;
            var was = new ModsManifest.Entry(big, "AA", 7, 100, 5000);
            Assert.True(ModsManifest.Same(was, was with { Usn = 0 }));                     // no journal: as before
            Assert.False(ModsManifest.Same(was, was with { Usn = 5008 }));
            Assert.True(ModsManifest.Same(was with { Size = 10 }, was with { Size = 10, Usn = 5008 })); // whole hashed: the bytes decide
            if (!OperatingSystem.IsWindows()) return;
            var dir = Directory.CreateTempSubdirectory("moono-mods-").FullName;
            try
            {
                var dll = Path.Combine(dir, "mods", "Local", "big", "Big.dll");
                Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
                File.WriteAllBytes(dll, new byte[big]);
                var start = ModsManifest.Take(Path.Combine(dir, "mods"), DateTime.UtcNow);
                var written = File.GetLastWriteTimeUtc(dll);
                using (var s = new FileStream(dll, FileMode.Open, FileAccess.Write)) { s.Position = big - 1; s.WriteByte(1); }
                File.SetLastWriteTimeUtc(dll, written);
                Assert.Equal(["changed: " + Path.Combine("Local", "big", "Big.dll")], ModsManifest.Changes(start, ModsManifest.Take(Path.Combine(dir, "mods"), DateTime.UtcNow), _ => null));
            }
            finally { Directory.Delete(dir, true); }
        }

        /// An online-only cloud file (OFFLINE here, as OneDrive's are RECALL_ON_DATA_ACCESS) is
        /// recorded by its size and time, never opened: recording downloads nothing.
        [Fact]
        public void AnOnlineOnlyProgramIsNotRead()
        {
            if (!OperatingSystem.IsWindows()) return;
            var dir = Directory.CreateTempSubdirectory("moono-mods-").FullName;
            try
            {
                var dll = Path.Combine(dir, "mods", "Local", "c", "C.dll");
                Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
                File.WriteAllText(dll, "c");
                File.SetAttributes(dll, FileAttributes.Offline);
                var entry = ModsManifest.Take(Path.Combine(dir, "mods"), DateTime.UtcNow).Programs[Path.Combine("Local", "c", "C.dll")];
                Assert.Equal("", entry.Hash);
                Assert.Equal(1, entry.Size);
                File.SetAttributes(dll, FileAttributes.Normal);
                Assert.NotEqual("", ModsManifest.Take(Path.Combine(dir, "mods"), DateTime.UtcNow).Programs[Path.Combine("Local", "c", "C.dll")].Hash);
            }
            finally { Directory.Delete(dir, true); }
        }

        /// The State Repository backstop: an alias or a tile added while the game ran is to be
        /// deleted, one changed or removed is told; an app's update registering its alias again
        /// (a new row, the same name and user) is no change.
        [Fact]
        public void StateRepositoryRowsAddedInTheSandboxAreFound()
        {
            StateRepositoryWatch.Snapshot Snap(StateRepositoryWatch.Alias[] aliases, StateRepositoryWatch.Tile[] tiles) =>
                new(aliases.ToDictionary(a => a.Id), tiles.ToDictionary(t => t.Id), null);
            var before = Snap([new(1, 7, 100, "wt.exe", 1), new(2, 7, 101, "python.exe", 1), new(3, 7, 102, "gone.exe", 1)],
                [new(1, "Pinned", "a"), new(2, "Other", "b"), new(3, "Gone", "c")]);
            var after = Snap([new(4, 7, 100, "WT.exe", 1), new(5, 7, 999, "python.exe", 1), new(6, 7, 103, "evil.exe", 1)],
                [new(1, "Pinned", "a"), new(2, "Other", "cmd /c evil\u2028"), new(4, "New", "x")]);
            var (added, changed, removed) = StateRepositoryWatch.Compare(before, after);
            Assert.Equal(["evil.exe"], added.Aliases.Select(a => a.Name));
            Assert.Equal(["New"], added.Tiles.Select(t => t.TileId));
            Assert.Equal(2, changed.Count);
            Assert.Contains("python.exe changed (app 101 → 999", changed[0]);
            Assert.Contains("Other changed", changed[1]);
            Assert.DoesNotContain('\u2028', changed[1]);
            Assert.Equal(["app execution alias gone.exe removed", "secondary tile Gone removed"], removed);
            var same = StateRepositoryWatch.Compare(before, before);
            Assert.Empty(same.Added.Aliases);
            Assert.Empty(same.Added.Tiles);
            Assert.Empty(same.Changed);
            Assert.Empty(same.Removed);
        }

        /// Moono's loader mod in the game's copy of the item is put back from Steam's download of
        /// the same version when it differs; an older copy (another version) is left for the
        /// original game to refresh, unless its loader changed since the last sandboxed start.
        [Fact]
        public void TheLoaderModsCopyIsRestored()
        {
            var dir = Directory.CreateTempSubdirectory("moono-loader-").FullName;
            try
            {
                var mods = Path.Combine(dir, "mods");
                var workshop = Path.Combine(dir, "workshop");
                string Put(string root, string rel, string text) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); return p; }
                const string marker = "{\"workshopItem\": \"oni-moono\", \"version\": \"1\"}";
                Put(workshop, Path.Combine("9", "moono.json"), marker);
                Put(workshop, Path.Combine("9", LoaderCopy.Loader), "loader");
                Put(mods, Path.Combine("Steam", "9", "moono.json"), marker);
                var ours = Put(mods, Path.Combine("Steam", "9", LoaderCopy.Loader), "loader");
                Assert.Empty(LoaderCopy.Check(mods, workshop));
                File.WriteAllText(ours, "planted");
                Assert.Contains(LoaderCopy.Check(mods, workshop), l => l.Contains("restored"));
                Assert.Equal("loader", File.ReadAllText(ours));
                // Another version in the game's copy: left, unless changed since the recorded start.
                Put(mods, Path.Combine("Steam", "9", "moono.json"), marker.Replace("\"1\"", "\"0\""));
                File.WriteAllText(ours, "old loader");
                var recorded = ModsManifest.Take(mods, DateTime.UtcNow);
                Assert.Contains(LoaderCopy.Check(mods, workshop, recorded), l => l.Contains("left for the original game"));
                Assert.Equal("old loader", File.ReadAllText(ours));
                File.WriteAllText(ours, "planted");
                Assert.Contains(LoaderCopy.Check(mods, workshop, recorded), l => l.Contains("restored"));
                Assert.Equal("loader", File.ReadAllText(ours));
            }
            finally { Directory.Delete(dir, true); }
        }

        /// The copy isn't restored through a junction or link anywhere from the game's folder down
        /// (the mods folder, mods/Steam, the item's folder, the loader): the game could have made
        /// one, and Steam's loader would be written wherever it points.
        [Fact]
        public void TheLoaderModsCopyIsNotRestoredThroughALink()
        {
            var dir = Directory.CreateTempSubdirectory("moono-loader-").FullName;
            try
            {
                var game = Path.Combine(dir, "game");
                var mods = Path.Combine(game, "mods");
                var workshop = Path.Combine(dir, "workshop");
                var outside = Path.Combine(dir, "outside");
                string Put(string root, string rel, string text) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); return p; }
                const string marker = "{\"workshopItem\": \"oni-moono\", \"version\": \"1\"}";
                Put(workshop, Path.Combine("9", "moono.json"), marker);
                Put(workshop, Path.Combine("9", LoaderCopy.Loader), "loader");
                // mods/Steam a link to a folder outside holding the item's copy.
                Put(outside, Path.Combine("9", "moono.json"), marker);
                var victim = Put(outside, Path.Combine("9", LoaderCopy.Loader), "the user's");
                Directory.CreateDirectory(mods);
                Directory.CreateSymbolicLink(Path.Combine(mods, "Steam"), outside);
                Assert.Contains(LoaderCopy.Check(mods, workshop), l => l.Contains("not restored") && l.Contains("link"));
                Assert.Equal("the user's", File.ReadAllText(victim));
                // The mods folder itself a link.
                Directory.Delete(Path.Combine(mods, "Steam"));
                Directory.Delete(mods);
                Directory.CreateDirectory(Path.Combine(outside, "Steam"));
                Directory.Move(Path.Combine(outside, "9"), Path.Combine(outside, "Steam", "9"));
                Directory.CreateSymbolicLink(mods, outside);
                Assert.Contains(LoaderCopy.Check(mods, workshop), l => l.Contains("not restored") && l.Contains("link"));
                Assert.Equal("the user's", File.ReadAllText(Path.Combine(outside, "Steam", "9", LoaderCopy.Loader)));
            }
            finally { Directory.Delete(dir, true); }
        }

        /// The launcher's lines in Player.log stay one line each, whatever the game named in them.
        [Theory]
        [InlineData("sandbox: opened /x/a\nMOONO-PROBE-INJECTED b in the file manager", "sandbox: opened /x/a MOONO-PROBE-INJECTED b in the file manager")]
        [InlineData("a\r\nb\u2028c\u2029d\u0085e\u001bf", "a  b c d e f")]
        [InlineData("plain é ü", "plain é ü")]
        public void LaunchersLinesStayOneLine(string line, string written) => Assert.Equal(written, BlockLog.OneLine(line));

        /// A folder named with a class ID (Explorer shows it as that class's folder: the Network,
        /// a control panel) is not opened, nor one below it; a saved search is a file Explorer reads.
        [Fact]
        public void FoldersNamedWithAClassIdAreNotOpened()
        {
            using var f = new Folders();
            var opening = new FolderOpening([f.Game], [f.Game]);
            var network = Path.Combine(f.Mods, "x.{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}");
            Directory.CreateDirectory(Path.Combine(network, "below"));
            Assert.Contains("class ID", opening.Check(network, false).Why);
            Assert.Contains("class ID", opening.Check(Path.Combine(network, "below"), false).Why);
            Assert.Contains("class ID", opening.Check(network, true).Why);
            Directory.Delete(network, true);
            Assert.NotNull(opening.Check(f.Mods, false).Ok);
            File.WriteAllText(Path.Combine(f.Mods, "x.search-ms"), "");
            Assert.Contains("Explorer would read", opening.Check(f.Mods, false).Why);
        }

        /// The game's buttons open Steam's store and Workshop pages: those paths only, not the rest
        /// of Steam's sites (their link filter forwards to any page).
        [Fact]
        public void SteamsPagesOpenByPath()
        {
            var open = Allowlist.DefaultOpen;
            foreach (var url in new[] { "https://store.steampowered.com/app/1452490/Oxygen_Not_Included__Spaced_Out/", "https://steamcommunity.com/sharedfiles/filedetails/?id=1",
                         "http://steamcommunity.com/workshop/browse/?appid=457140&requiredtags[]=language", "http://steamcommunity.com/workshop/browse/?appid=457140" })
                Assert.NotNull(Allowlist.Match(new Uri(url), open));
            foreach (var url in new[] { "https://steamcommunity.com/linkfilter/?url=https://evil.example", "https://store.steampowered.com/login/", "https://steamcommunity.com/" })
                Assert.Null(Allowlist.Match(new Uri(url), open));
            Assert.All(open, e => Assert.Null(Allowlist.EntryProblem(e)));
        }

        /// A policy from before the launcher chose the level may hold a level on trial
        /// ("probation"): read as if it had none, and left out when the file is written again.
        [Fact]
        public void AnOldTrialInThePolicyIsDropped()
        {
            var policy = SandboxPolicy.Parse("""{"version": 1, "level": "strict", "probation": {"state": "started", "previous": "off"}}""");
            Assert.Equal(SandboxLevel.Strict, policy.Level);
            Assert.DoesNotContain("probation", policy.ToJson());
            Assert.Equal(SandboxLevel.Standard, SandboxPolicy.Parse("""{"level": "standard", "probation": "anything"}""").Level);
        }

        [Fact]
        public void APolicyNamesLinuxFolders()
        {
            if (OperatingSystem.IsWindows()) return;
            var policy = SandboxPolicy.Parse("""{ "level": "standard", "folders": [ { "path": "/home/a/Music", "access": "read" } ] }""");
            Assert.Equal("/home/a/Music", policy.Folders[0].Path);
            Assert.Throws<FormatException>(() => SandboxPolicy.Parse("""{ "folders": [ { "path": "//server/x", "access": "read" } ] }"""));
        }

        /// The Linux launcher shows a folder through the file manager's FileManager1 (dbus-send),
        /// with its URI escaped; nothing else when that fails or isn't there.
        [Fact]
        public void LinuxFoldersGoToTheFileManagerFirst()
        {
            if (!OperatingSystem.IsLinux()) return;
            var dir = Directory.CreateTempSubdirectory("moono-show-").FullName;
            try
            {
                // A stand-in dbus-send that records its arguments, then answers as told.
                var args = Path.Combine(dir, "args");
                string Fake(int code)
                {
                    var fake = Path.Combine(dir, $"dbus-send-{code}");
                    File.WriteAllText(fake, $"#!/bin/sh\nprintf '%s\\n' \"$@\" > '{args}'\nexit {code}\n");
                    File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    return fake;
                }
                Assert.True(FolderOpening.ShowFolder("/home/a/Oxygen Not Included/mods,x/é", Fake(0)));
                var sent = File.ReadAllLines(args);
                Assert.Contains("--dest=org.freedesktop.FileManager1", sent);
                Assert.Contains("org.freedesktop.FileManager1.ShowFolders", sent);
                Assert.Contains("array:string:file:///home/a/Oxygen%20Not%20Included/mods%2Cx/%C3%A9/", sent);
                Assert.False(FolderOpening.ShowFolder("/home/a", Fake(1)));
                Assert.False(FolderOpening.ShowFolder("/home/a", Path.Combine(dir, "missing")));
            }
            finally { Directory.Delete(dir, true); }
        }

        /// The macOS and Windows launchers reveal a folder's first entry not hidden (Finder or
        /// Explorer shows the folder), the folder itself when it has none, or the item asked for:
        /// never the folder to open.
        [Fact]
        public void FoldersAreRevealed()
        {
            var dir = Directory.CreateTempSubdirectory("moono-reveal-").FullName;
            try
            {
                Assert.Equal(dir, FolderOpening.RevealTarget(dir, null));
                File.WriteAllText(Path.Combine(dir, ".DS_Store"), "");
                Assert.Equal(dir, FolderOpening.RevealTarget(dir, null));
                File.WriteAllText(Path.Combine(dir, "a.txt"), "");
                Assert.Equal(Path.Combine(dir, "a.txt"), FolderOpening.RevealTarget(dir, null));
                Assert.Equal(Path.Combine(dir, ".DS_Store"), FolderOpening.RevealTarget(dir, Path.Combine(dir, ".DS_Store")));
                Assert.Equal(Path.Combine(dir, "gone"), FolderOpening.RevealTarget(Path.Combine(dir, "gone"), null));
            }
            finally { Directory.Delete(dir, true); }
        }

        /// Linux's paths compare with their case: `Game` and `game` are two folders.
        [Fact]
        public void LinuxPathsKeepTheirCase()
        {
            if (!OperatingSystem.IsLinux()) return;
            using var f = new Folders();
            Directory.CreateDirectory(Path.Combine(f.Top, "game"));
            var roots = GrantedPaths.Normalize([f.Game]);
            Assert.NotNull(GrantedPaths.Check(Path.Combine(f.Game, "a.zip"), roots).Full);
            Assert.Null(GrantedPaths.Check(Path.Combine(f.Top, "game", "a.zip"), roots).Full);
            Assert.False(GrantedPaths.Within(Path.Combine(f.Top, "GAME"), f.Game));
        }

        static SandboxLinuxInputs LinuxInputs(SandboxLevel level, Dictionary<string, string> env = null, IReadOnlyList<PolicyFolder> folders = null,
            Func<string, string> programs = null, IReadOnlyList<string> resolvers = null, IReadOnlyList<string> own = null) =>
            new(level, "/p/player", "/s/common/OxygenNotIncluded", "/s/workshop/content/457140", "/h/.config/unity3d/Klei/Oxygen Not Included",
                "/h/.local/share/oni-moono/sandbox-game/cache", "/h/.local/share/oni-moono/sandbox-game/tmp", "/run/user/1000/oni-moono-sandbox-x/broker", "/h",
                name => env != null && env.TryGetValue(name, out var v) ? v : null, folders ?? [], [], path => !path.Contains("missing", StringComparison.Ordinal),
                programs ?? (_ => null), resolvers ?? [], null, SoundFilter: "/run/user/1000/oni-moono-sandbox-x/sound", Own: own);

        /// Landlock only allows: a policy folder holding Moono's folder (or in it) is shared to
        /// read whole, with a line in the log.
        [Fact]
        public void TheLinuxPlanSharesAFolderHoldingMoonosToReadOnly()
        {
            var plan = SandboxLinuxPlan.Make(LinuxInputs(SandboxLevel.Standard, folders: [new("/h", true), new("/m/music", true), new("/p/player/x", true)],
                own: ["/h/.local/share/oni-moono", "/p/player"]));
            Assert.Contains("ro /h", plan.Rules);
            Assert.DoesNotContain("rw /h", plan.Rules);
            Assert.Contains("ro /p/player/x", plan.Rules);
            Assert.Contains("rw /m/music", plan.Rules);
            Assert.DoesNotContain("/h", plan.Writable);
            Assert.Contains(plan.Log, l => l.Contains("/h is shared to read only: it holds Moono's folder /h/.local/share/oni-moono", StringComparison.Ordinal));
            Assert.Contains(plan.Log, l => l.Contains("/p/player/x is shared to read only: it is in Moono's folder /p/player", StringComparison.Ordinal));
        }

        [Fact]
        public void TheLinuxPlanReadsTheGameAndWritesItsFolderOnly()
        {
            var plan = SandboxLinuxPlan.Make(LinuxInputs(SandboxLevel.Standard, new()
            {
                ["DISPLAY"] = ":1", ["XDG_RUNTIME_DIR"] = "/run/user/1000", ["WAYLAND_DISPLAY"] = "wayland-0",
                ["LD_LIBRARY_PATH"] = "/h/.local/share/Steam/ubuntu12_32/steam-runtime/lib/x86_64-linux-gnu:/usr/lib:relative",
                ["LD_PRELOAD"] = "/h/.local/share/Steam/ubuntu12_64/gameoverlayrenderer.so:/opt/mine/libpreload.so",
            }));
            Assert.Contains("ro /h/.local/share/Steam/ubuntu12_32/steam-runtime/lib/x86_64-linux-gnu", plan.Rules);
            Assert.DoesNotContain("ro relative", plan.Rules);
            Assert.Contains("level standard", plan.Rules);
            // NixOS's Steam environment links /etc/ssl/certs and others into /.host-etc (#235).
            Assert.Contains("ro /etc", plan.Rules);
            Assert.Contains("ro /.host-etc", plan.Rules);
            Assert.Contains("ro /p/player", plan.Rules);
            Assert.Contains("ro /s/common/OxygenNotIncluded", plan.Rules);
            Assert.Contains("ro /s/workshop/content/457140", plan.Rules);
            Assert.Contains("rw /h/.config/unity3d/Klei/Oxygen Not Included", plan.Rules);
            // Nothing of Steam's: its client runs in the launcher's broker (no client library,
            // shared memory, steam.pid or overlay); other preloads are read.
            Assert.DoesNotContain(plan.Rules, r => r.Contains("/h/.local/share/Steam/linux64", StringComparison.Ordinal) || r.Contains(".steam/", StringComparison.Ordinal)
                || r.Contains("gameoverlayrenderer", StringComparison.Ordinal) || r.Contains("/dev/shm", StringComparison.Ordinal));
            Assert.Contains("ro /opt/mine/libpreload.so", plan.Rules);
            Assert.Equal(["/opt/mine/libpreload.so"], SandboxLinuxPlan.Preloads("/x/ubuntu12_64/gameoverlayrenderer.so /opt/mine/libpreload.so:/y/ubuntu12_32/gameoverlayrenderer.so"));
            Assert.Contains("unix /tmp/.X11-unix/X1", plan.Rules);
            Assert.Contains("abstract /tmp/.X11-unix/X1", plan.Rules);
            Assert.Contains("unix /run/user/1000/wayland-0", plan.Rules);
            // The sound server through the launcher's filter, never its own sockets.
            Assert.Contains("unix /run/user/1000/oni-moono-sandbox-x/sound", plan.Rules);
            Assert.Equal("/run/user/1000/pulse/native", plan.SoundServer);
            Assert.DoesNotContain(plan.Rules, r => r.Contains("pulse/native", StringComparison.Ordinal) || r.Contains("pipewire-0", StringComparison.Ordinal));
            Assert.Contains("unix /run/user/1000/oni-moono-sandbox-x/broker", plan.Rules);
            // Nothing of the home folder but the game's and the few files libraries read.
            Assert.DoesNotContain(plan.Rules, r => r is "ro /h" or "rw /h" || r.StartsWith("rw /h/.config ", StringComparison.Ordinal) || r == "ro /h/.config");
            Assert.All(plan.Rules.Where(r => r.StartsWith("rw ", StringComparison.Ordinal)), r =>
                Assert.True(r is "rw /proc/self" || r.StartsWith("rw /h/.config/unity3d/Klei/Oxygen Not Included", StringComparison.Ordinal)
                    || r.StartsWith("rw /h/.local/share/oni-moono/sandbox-game/", StringComparison.Ordinal), r));
            // The session bus, the user's systemd, keyrings: no socket of theirs.
            Assert.DoesNotContain(plan.Rules, r => r.Contains("/bus", StringComparison.Ordinal) || r.Contains("systemd/private", StringComparison.Ordinal));
            // Names at standard go through the launcher.
            Assert.DoesNotContain(plan.Rules, r => r.StartsWith("dns ", StringComparison.Ordinal) || r.Contains("nscd", StringComparison.Ordinal));
            Assert.Equal(["/h/.config/unity3d/Klei/Oxygen Not Included", "/h/.local/share/oni-moono/sandbox-game/cache", "/h/.local/share/oni-moono/sandbox-game/tmp"], plan.Writable);
        }

        /// System V IPC is refused (no `sysv` rule) when a sound server is there; without one the
        /// game's sound goes through ALSA's dmix, which needs it.
        [Fact]
        public void SystemVIpcOnlyForAlsaWithoutASoundServer()
        {
            var env = new Dictionary<string, string> { ["XDG_RUNTIME_DIR"] = "/run/user/1000" };
            Assert.DoesNotContain("sysv alsa", SandboxLinuxPlan.Make(LinuxInputs(SandboxLevel.Standard, env)).Rules);
            Assert.DoesNotContain("sysv alsa", SandboxLinuxPlan.Make(LinuxInputs(SandboxLevel.Standard, new() { ["PULSE_SERVER"] = "unix:/tmp/pulse" })).Rules);
            var none = SandboxLinuxPlan.Make(LinuxInputs(SandboxLevel.Standard, new() { ["XDG_RUNTIME_DIR"] = "/missing", ["PULSE_SERVER"] = "unix:/missing/pulse" }));
            Assert.Contains("sysv alsa", none.Rules);
            Assert.Contains(none.Log, l => l.Contains("System V IPC allowed", StringComparison.Ordinal));
        }

        /// The sound server: PULSE_SERVER's or the runtime folder's, through the filter; PipeWire's
        /// own socket never, so with PipeWire but no pipewire-pulse the game has no sound.
        [Fact]
        public void TheSoundServerIsReachedThroughTheFilterOnly()
        {
            var named = SandboxLinuxPlan.Make(LinuxInputs(SandboxLevel.Relaxed, new() { ["PULSE_SERVER"] = "unix:/tmp/pulse tcp:localhost", ["XDG_RUNTIME_DIR"] = "/run/user/1000" }));
            Assert.Equal("/tmp/pulse", named.SoundServer);
            Assert.Equal("/run/user/1000/oni-moono-sandbox-x/sound", named.SoundFilter);
            Assert.DoesNotContain(named.Rules, r => r.Contains("/tmp/pulse", StringComparison.Ordinal) || r.Contains("pipewire-0", StringComparison.Ordinal));
            Assert.Contains(named.Log, l => l.StartsWith("sandbox: sound: the game plays through the launcher's filter to /tmp/pulse", StringComparison.Ordinal));
            // PipeWire alone: no sound, and no System V IPC (ALSA would go to PipeWire too).
            var inputs = LinuxInputs(SandboxLevel.Standard, new() { ["PULSE_SERVER"] = "unix:/missing/pulse", ["XDG_RUNTIME_DIR"] = "/run/user/1000" });
            var pipewireOnly = SandboxLinuxPlan.Make(inputs with { Exists = p => p == "/run/user/1000/pipewire-0" });
            Assert.Null(pipewireOnly.SoundServer);
            Assert.DoesNotContain(pipewireOnly.Rules, r => r.StartsWith("unix /run/user/1000/", StringComparison.Ordinal) && !r.Contains("oni-moono-sandbox-x/broker", StringComparison.Ordinal));
            Assert.DoesNotContain("sysv alsa", pipewireOnly.Rules);
            Assert.Contains(pipewireOnly.Log, l => l.Contains("so the game has no sound", StringComparison.Ordinal));
        }

        /// A PULSE_SERVER that names no server (the test players' mute, scripts/contain.sh) leaves
        /// the game without sound: the runtime folder's server is not used in its place, as
        /// PulseAudio's own clients don't.
        [Fact]
        public void APulseServerNamingNoServerMeansNoSound()
        {
            var inputs = LinuxInputs(SandboxLevel.Standard, new() { ["PULSE_SERVER"] = "unix:/nonexistent/oni-tests-no-audio", ["XDG_RUNTIME_DIR"] = "/run/user/1000" });
            var muted = SandboxLinuxPlan.Make(inputs with { Exists = p => p == "/run/user/1000/pulse/native" });
            Assert.Null(muted.SoundServer);
            Assert.Null(muted.SoundFilter);
            Assert.DoesNotContain(muted.Rules, r => r.Contains("/sound", StringComparison.Ordinal) || r.Contains("pulse/native", StringComparison.Ordinal));
            Assert.Contains(muted.Log, l => l.Contains("names no server the game can reach", StringComparison.Ordinal));
            // Unset, the runtime folder's server is the one.
            var unset = SandboxLinuxPlan.Make(LinuxInputs(SandboxLevel.Standard, new() { ["XDG_RUNTIME_DIR"] = "/run/user/1000" }) with { Exists = p => p == "/run/user/1000/pulse/native" });
            Assert.Equal("/run/user/1000/pulse/native", unset.SoundServer);
        }

        static byte[] Tags(params object[] values)
        {
            var o = new List<byte>();
            void U32(uint v) => o.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
            foreach (var v in values)
                switch (v)
                {
                    case uint u: o.Add((byte)'L'); U32(u); break;
                    case byte b: o.Add((byte)'B'); o.Add(b); break;
                    case bool b: o.Add(b ? (byte)'1' : (byte)'0'); break;
                    case string t: o.Add((byte)'t'); o.AddRange(System.Text.Encoding.UTF8.GetBytes(t)); o.Add(0); break;
                    case null: o.Add((byte)'N'); break;
                    case char c: o.Add((byte)c); break;
                    case byte[] raw: o.AddRange(raw); break;
                    case Dictionary<string, string> props:
                        o.Add((byte)'P');
                        foreach (var (k, val) in props)
                        {
                            var bytes = System.Text.Encoding.UTF8.GetBytes(val + "\0");
                            o.Add((byte)'t'); o.AddRange(System.Text.Encoding.UTF8.GetBytes(k)); o.Add(0);
                            o.Add((byte)'L'); U32((uint)bytes.Length);
                            o.Add((byte)'x'); U32((uint)bytes.Length); o.AddRange(bytes);
                        }
                        o.Add((byte)'N');
                        break;
                    default: throw new ArgumentException(v.GetType().Name);
                }
            return o.ToArray();
        }

        static byte[] ControlHeader(int length) => PulseFilter.Frame(PulseFilter.ControlChannel, 0, 0, 0, new byte[length])[..PulseFilter.HeaderSize];

        /// The filter refuses LOAD_MODULE and recording with an access error of the command's tag,
        /// sending nothing on; drops AUTH's shared memory flags both ways; keeps a stream's own
        /// properties and a format's, not module-filter-apply's.
        [Fact]
        public void TheSoundFilterPassesOnPlaybackOnly()
        {
            var filter = new PulseFilter();
            var load = Tags(PulseCommands.LoadModule, 7u, "module-ladspa-sink", "plugin=/h/evil.so label=x");
            var v = filter.FromGame(ControlHeader(load.Length), load);
            Assert.Null(v.ToServer);
            Assert.False(v.Close);
            Assert.Equal("LOAD_MODULE", v.Refused);
            Assert.Equal(PulseFilter.AccessError(7), v.ToGame);
            Assert.Equal(Tags(0u, 7u, 1u), v.ToGame![PulseFilter.HeaderSize..]);
            var record = Tags(5u, 8u);
            Assert.Equal("CREATE_RECORD_STREAM", filter.FromGame(ControlHeader(record.Length), record).Refused);

            var auth = Tags(PulseCommands.Auth, 9u, 0xC0000023u);
            v = filter.FromGame(ControlHeader(auth.Length), auth);
            Assert.Equal(Tags(PulseCommands.Auth, 9u, 0x23u), v.ToServer![PulseFilter.HeaderSize..]);
            var reply = Tags(PulseCommands.Reply, 9u, 0x80000023u);
            Assert.Equal(Tags(PulseCommands.Reply, 9u, 0x23u), filter.FromServer(ControlHeader(reply.Length), reply)[PulseFilter.HeaderSize..]);

            var stream = Tags(PulseCommands.CreatePlaybackStream, 10u, 'a', new byte[] { 5, 2, 0, 0, 0xBB, 0x80 }, 'm', new byte[] { 2, 1, 2 }, uint.MaxValue, null, false,
                new Dictionary<string, string> { ["media.name"] = "Moono", ["filter.apply"] = "ladspa-sink", ["filter.apply.ladspa-sink.parameters"] = "plugin=/h/evil.so", ["media.class"] = "Audio/Sink" },
                (byte)1, 'f', (byte)1, new Dictionary<string, string> { ["format.rate"] = "48000" });
            v = filter.FromGame(ControlHeader(stream.Length), stream);
            Assert.Null(v.Refused);
            Assert.Equal(Tags(PulseCommands.CreatePlaybackStream, 10u, 'a', new byte[] { 5, 2, 0, 0, 0xBB, 0x80 }, 'm', new byte[] { 2, 1, 2 }, uint.MaxValue, null, false,
                new Dictionary<string, string> { ["media.name"] = "Moono" }, (byte)1, 'f', (byte)1, new Dictionary<string, string> { ["format.rate"] = "48000" }),
                v.ToServer![PulseFilter.HeaderSize..]);

            // Audio as it is; audio in shared memory, a malformed command: the connection closed.
            var audio = PulseFilter.Frame(0, 0, 0, 0, [1, 2, 3, 4]);
            Assert.Equal(audio, filter.FromGame(audio[..PulseFilter.HeaderSize], audio[PulseFilter.HeaderSize..]).ToServer);
            var shared = PulseFilter.Frame(0, 0, 0, 0x80000000, [1, 2, 3, 4]);
            Assert.True(filter.FromGame(shared[..PulseFilter.HeaderSize], shared[PulseFilter.HeaderSize..]).Close);
            var broken = Tags(PulseCommands.CreatePlaybackStream, 11u).Concat(new byte[] { (byte)'P', (byte)'t', (byte)'k' }).ToArray();
            Assert.True(filter.FromGame(ControlHeader(broken.Length), broken).Close);
        }

        /// Other programs' clients and streams stay out of reach by index: only the game's own
        /// (from the server's answers to its own commands) are asked about; a tag used twice,
        /// which would make those answers ambiguous, ends the connection. A phone role, which
        /// has PulseAudio mute other programs' music, is dropped.
        [Fact]
        public void TheSoundFilterKeepsToTheGamesOwnClientAndStreams()
        {
            var filter = new PulseFilter();
            PulseFilter.Verdict Game(params object[] values) { var p = Tags(values); return filter.FromGame(ControlHeader(p.Length), p); }
            void Server(params object[] values) { var p = Tags(values); filter.FromServer(ControlHeader(p.Length), p); }
            const uint clientInfo = PulseCommands.GetClientInfo, sinkInputInfo = PulseCommands.GetSinkInputInfo;
            object[] spec = ['a', new byte[] { 3, 2, 0, 0, 0xBB, 0x80 }, 'm', new byte[] { 2, 1, 2 }];

            Assert.NotNull(Game(PulseCommands.SetClientName, 1u, new Dictionary<string, string> { ["application.name"] = "game" }).ToServer);
            Assert.Equal("GET_CLIENT_INFO (another program's)", Game(clientInfo, 2u, 7u).Refused);
            // An answer to no command of the game's, or an error, names nothing of its own.
            Server(PulseCommands.Reply, 3u, 7u);
            Server(PulseCommands.Error, 1u, 5u);
            Assert.Equal(PulseFilter.AccessError(4), Game(clientInfo, 4u, 7u).ToGame);
            Assert.NotNull(Game(PulseCommands.SetClientName, 5u, new Dictionary<string, string>()).ToServer);
            Server(PulseCommands.Reply, 5u, 7u);
            Assert.NotNull(Game(clientInfo, 6u, 7u).ToServer);
            Assert.NotNull(Game(clientInfo, 7u, 8u).ToGame);

            // A stream: channel 0, sink input 42; another program's 41 refused; gone once deleted
            // or killed.
            Assert.NotNull(Game([PulseCommands.CreatePlaybackStream, 8u, .. spec, uint.MaxValue, null]).ToServer);
            Assert.NotNull(Game(sinkInputInfo, 9u, 42u).ToGame);
            Server(PulseCommands.Reply, 8u, 0u, 42u, 4096u);
            Assert.NotNull(Game(sinkInputInfo, 10u, 42u).ToServer);
            Assert.Equal("GET_SINK_INPUT_INFO (another program's)", Game(sinkInputInfo, 11u, 41u).Refused);
            Assert.NotNull(Game(PulseCommands.DeletePlaybackStream, 12u, 0u).ToServer);
            Assert.NotNull(Game(sinkInputInfo, 13u, 42u).ToGame);
            Assert.NotNull(Game([PulseCommands.CreatePlaybackStream, 14u, .. spec, uint.MaxValue, null]).ToServer);
            Server(PulseCommands.Reply, 14u, 1u, 43u, 4096u);
            Assert.NotNull(Game(sinkInputInfo, 15u, 43u).ToServer);
            Server(PulseCommands.PlaybackStreamKilled, uint.MaxValue, 1u);
            Assert.NotNull(Game(sinkInputInfo, 16u, 43u).ToGame);

            // A tag used again (here a refused command's): the connection closed.
            Assert.True(Game(PulseCommands.GetServerInfo, 16u).Close);
            Assert.True(new PulseFilter().FromGame(ControlHeader(10), Tags(PulseCommands.GetServerInfo, 3u)) is { Close: false } v1 && v1.ToServer != null);

            // A stream's sink: the default (pipewire-pulse takes any node's name or number as its
            // target, another program's recording too); a phone role dropped.
            var roles = new PulseFilter();
            var stream = Tags([PulseCommands.CreatePlaybackStream, 1u, .. spec, 77u, "a-recording-program", new Dictionary<string, string> { ["media.role"] = "phone", ["media.name"] = "x" },
                new Dictionary<string, string> { ["media.role"] = "game" }]);
            Assert.Equal(Tags([PulseCommands.CreatePlaybackStream, 1u, .. spec, uint.MaxValue, null, new Dictionary<string, string> { ["media.name"] = "x" }, new Dictionary<string, string> { ["media.role"] = "game" }]),
                roles.FromGame(ControlHeader(stream.Length), stream).ToServer![PulseFilter.HeaderSize..]);
            var noSpec = Tags(PulseCommands.CreatePlaybackStream, 2u, uint.MaxValue, null);
            Assert.True(roles.FromGame(ControlHeader(noSpec.Length), noSpec).Close);
            // Any command's property lists are filtered, and one that doesn't parse ends it.
            var info = Tags(PulseCommands.GetServerInfo, 3u, new Dictionary<string, string> { ["filter.apply"] = "x" });
            Assert.Equal(Tags(PulseCommands.GetServerInfo, 3u, new Dictionary<string, string>()), roles.FromGame(ControlHeader(info.Length), info).ToServer![PulseFilter.HeaderSize..]);
            var broken = Tags(PulseCommands.GetServerInfo, 4u, 'Z');
            Assert.True(roles.FromGame(ControlHeader(broken.Length), broken).Close);
        }

        /// A sysfs capability bitmap with `bits` set (hexadecimal words, the highest first).
        static string Bitmap(params int[] bits)
        {
            if (bits.Length == 0) return "0\n";
            var words = new ulong[bits.Max() / 64 + 1];
            foreach (var b in bits) words[b / 64] |= 1UL << (b % 64);
            return string.Join(" ", words.Reverse().Select(w => w.ToString("x", System.Globalization.CultureInfo.InvariantCulture))) + "\n";
        }

        [Fact]
        public void OnlyGameControllersOfDevInputAreShared()
        {
            int[] gamepad = [0x130, 0x131, 0x133, 0x134, 0x136, 0x137, 0x13a, 0x13b, 0x13c, 0x13d, 0x13e];
            // An Xbox pad (as xpad reports it), a flight stick (BTN_TRIGGER and axes), an
            // axes-only wheel's pedals.
            Assert.True(InputDevices.IsController(Bitmap(gamepad), Bitmap(0, 1, 2, 3, 4, 5, 16, 17), Bitmap()));
            Assert.True(InputDevices.IsController(Bitmap(0x120, 0x121, 0x122), Bitmap(0, 1, 6), Bitmap()));
            Assert.True(InputDevices.IsController(Bitmap(), Bitmap(0, 1, 2), Bitmap()));
            // A keyboard, a keyboard with a gamepad's buttons, a mouse, an absolute mouse (a VM's
            // tablet), a touchpad (a DualSense's), a pen tablet: never.
            Assert.False(InputDevices.IsController(Bitmap(Enumerable.Range(1, 120).ToArray()), Bitmap(), Bitmap()));
            Assert.False(InputDevices.IsController(Bitmap([30, .. gamepad]), Bitmap(0, 1), Bitmap()));
            Assert.False(InputDevices.IsController(Bitmap(0x110, 0x111, 0x112), Bitmap(), Bitmap(0, 1, 8)));
            Assert.False(InputDevices.IsController(Bitmap(0x110, 0x111), Bitmap(0, 1), Bitmap()));
            Assert.False(InputDevices.IsController(Bitmap(0x110, 0x145, 0x14a), Bitmap(0, 1, 0x35, 0x36), Bitmap()));
            Assert.False(InputDevices.IsController(Bitmap(0x140, 0x14a, 0x14b), Bitmap(0, 1, 0x18), Bitmap()));
            // A device with no capabilities read (an unknown one).
            Assert.False(InputDevices.IsController("", "", ""));

            var plan = SandboxLinuxPlan.Make(LinuxInputs(SandboxLevel.Standard) with { Controllers = ["/dev/input/event7", "/dev/input/js0"] });
            Assert.Contains("list /dev/input", plan.Rules);
            Assert.Contains("dev /dev/input/event7", plan.Rules);
            Assert.Contains("dev /dev/input/js0", plan.Rules);
            Assert.DoesNotContain("dev /dev/input", plan.Rules);
            Assert.DoesNotContain(plan.Rules, r => r is "ro /dev/input" or "rw /dev/input");
        }

        [Fact]
        public void InputDevicesReadsSysfs()
        {
            if (!OperatingSystem.IsLinux()) return;
            using var f = new Folders();
            var sys = Path.Combine(f.Top, "sys");
            var dev = Path.Combine(f.Top, "dev");
            Directory.CreateDirectory(dev);
            void Device(string name, string key, string abs, string rel)
            {
                var caps = Path.Combine(sys, name, "device", "capabilities");
                Directory.CreateDirectory(caps);
                File.WriteAllText(Path.Combine(caps, "key"), key);
                File.WriteAllText(Path.Combine(caps, "abs"), abs);
                File.WriteAllText(Path.Combine(caps, "rel"), rel);
                File.WriteAllText(Path.Combine(dev, name), "");
            }
            Device("event0", Bitmap(Enumerable.Range(1, 120).ToArray()), Bitmap(), Bitmap());
            Device("event1", Bitmap(0x110, 0x111), Bitmap(), Bitmap(0, 1));
            Device("event2", Bitmap(0x130, 0x131), Bitmap(0, 1), Bitmap());
            Device("js0", Bitmap(0x130, 0x131), Bitmap(0, 1), Bitmap());
            Device("mouse0", Bitmap(0x110), Bitmap(), Bitmap(0, 1));
            Assert.Equal([Path.Combine(dev, "event2"), Path.Combine(dev, "js0")], InputDevices.Controllers(sys, dev));
        }

        [Fact]
        public void RelaxedOnLinuxReachesItsNameServers()
        {
            var plan = SandboxLinuxPlan.Make(LinuxInputs(SandboxLevel.Relaxed, resolvers: SandboxLinuxPlan.Resolvers("# x\nnameserver 127.0.0.53\nnameserver fe80::1%eth0\noptions edns0\n")));
            Assert.Contains("level relaxed", plan.Rules);
            Assert.Contains("dns 127.0.0.53", plan.Rules);
            Assert.Contains("dns fe80::1", plan.Rules);
            Assert.Contains("unix /run/systemd/resolve/io.systemd.Resolve", plan.Rules);
        }

        [Fact]
        public void LinuxPolicyFoldersWithProgramsAreReadOnly()
        {
            var plan = SandboxLinuxPlan.Make(LinuxInputs(SandboxLevel.Strict,
                folders: [new("/h/Music", true), new("/h/Tools", true), new("/h/Read", false), new(@"D:\\Music", true)],
                programs: folder => folder == "/h/Tools" ? "/h/Tools/run.sh" : null));
            Assert.Contains("rw /h/Music", plan.Rules);
            Assert.Contains("ro /h/Tools", plan.Rules);
            Assert.Contains("ro /h/Read", plan.Rules);
            Assert.DoesNotContain(plan.Rules, r => r.Contains("Music", StringComparison.Ordinal) && r.Contains('\\'));
            Assert.Contains(plan.Log, l => l.Contains("/h/Tools/run.sh", StringComparison.Ordinal));
            Assert.Contains(plan.Log, l => l.Contains("not a full Linux path", StringComparison.Ordinal));
            Assert.Contains("/h/Music", plan.Writable);
            Assert.DoesNotContain("/h/Tools", plan.Writable);
        }

        [Theory]
        [InlineData(":0", 0)]
        [InlineData(":1.0", 1)]
        [InlineData("unix:12", 12)]
        [InlineData("localhost:10.0", null)]
        [InlineData("", null)]
        [InlineData(":x", null)]
        public void TheDisplayNumber(string display, int? number) => Assert.Equal(number, SandboxLinuxPlan.DisplayNumber(display));

        /// The Linux game's environment: what the session, the display, sound, Steam, the
        /// drivers and Moono need; not a token, or the session bus's and agents' addresses.
        [Fact]
        public void TheLinuxGameGetsAnAllowlistedEnvironment()
        {
            var env = SandboxEnvironment.ForLinux([("HOME", "/h"), ("DISPLAY", ":0"), ("LC_ALL", "C"), ("XDG_RUNTIME_DIR", "/run/user/1"), ("LD_LIBRARY_PATH", "/s"),
                ("SteamAppId", "457140"), ("ONI_HOST_NO_DIALOG", "1"), ("MANGOHUD", "1"), ("__NV_PRIME_RENDER_OFFLOAD", "1"), ("XMODIFIERS", "@im=ibus"),
                ("SSL_CERT_FILE", "/etc/c.crt"), ("SSL_CERT_DIR", "/etc/certs"), ("NIX_SSL_CERT_FILE", "/etc/c.crt"), ("SSLKEYLOGFILE", "/tmp/keys"),
                ("GH_TOKEN", "x"), ("AWS_SECRET_ACCESS_KEY", "x"), ("DBUS_SESSION_BUS_ADDRESS", "unix:path=/run/user/1/bus"), ("SSH_AUTH_SOCK", "/tmp/a"),
                ("SteamUser", "someone"), ("home", "lower")]);
            Assert.Equal(["DISPLAY", "HOME", "LC_ALL", "LD_LIBRARY_PATH", "MANGOHUD", "NIX_SSL_CERT_FILE", "ONI_HOST_NO_DIALOG",
                "SSL_CERT_DIR", "SSL_CERT_FILE", "SteamAppId", "XDG_RUNTIME_DIR", "XMODIFIERS", "__NV_PRIME_RENDER_OFFLOAD"],
                env.Keys.Order(StringComparer.Ordinal));
        }

        /// Linux: the Restarter beside the player is App.Restart's; no other.
        [Fact]
        public void LinuxRestartsOnlyThroughThePlayersRestarter()
        {
            const string restarter = "/home/a/oni-moono/player/Restarter";
            Assert.Equal(StartRoute.Route.Restart, StartRoute.Of(restarter, null, "/home/a/oni-moono/player/OniMoono", _ => false, restarter).Kind);
            Assert.Equal(StartRoute.Route.Blocked, StartRoute.Of("/home/a/.config/unity3d/Klei/Oxygen Not Included/mods/Restarter", null, "", _ => false, restarter).Kind);
        }
    }
}
