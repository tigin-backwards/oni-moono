using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OniMoono.Host;
using Xunit;

namespace OniMoono.Tests
{
    /// The caches' prune (CachePrune): entries of an old format go at once, another build's after
    /// a day unused, this build's after the policy's age, then the least recently used over the
    /// cap; entries used this session or written since it started stay.
    public class CachePruneTests : IDisposable
    {
        const string Host = "0123456789abcdef", Other = "fedcba9876543210";
        static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        static readonly DateTime SessionStart = Now.AddMinutes(-5);
        static readonly CachePrune.Policy Policy = new(TimeSpan.FromDays(30), TimeSpan.FromDays(1), 1_000_000);

        readonly string folder = Path.Combine(Path.GetTempPath(), "oni-moono-cache-prune-" + Guid.NewGuid().ToString("N"));

        public CachePruneTests() => Directory.CreateDirectory(folder);

        public void Dispose()
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
        }

        static string Image(char c) => new string(c, 32);
        static string Conversion(string assembly, char image, string host, string flags = "-links-pages") => $"{assembly}-{Image(image)}{host}{flags}.dll";

        string Entry(string name, DateTime time, int bytes = 1)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllBytes(path, new byte[bytes]);
            File.SetLastWriteTimeUtc(path, time);
            return name;
        }

        CachePrune.Result Prune(ICollection<string> inUse = null, CachePrune.Policy policy = null)
            => CachePrune.Prune(folder, n => CachePrune.ClassifyConversion(n, Host), inUse ?? new HashSet<string>(), SessionStart, Now, policy ?? Policy);

        bool Exists(string name) => File.Exists(Path.Combine(folder, name));

        [Fact]
        public void NamesAreClassifiedByTheirHostBuild()
        {
            Assert.Equal(CachePrune.Kind.Current, CachePrune.ClassifyConversion(Conversion("Assembly-CSharp", 'A', Host, "-links-pages-wide"), Host));
            Assert.Equal(CachePrune.Kind.Current, CachePrune.ClassifyConversion(Conversion("Assembly-CSharp-firstpass", 'B', Host, ""), Host));
            Assert.Equal(CachePrune.Kind.OtherBuild, CachePrune.ClassifyConversion(Conversion("0Harmony", 'C', Other), Host));
            Assert.Equal(CachePrune.Kind.OldFormat, CachePrune.ClassifyConversion("Assembly-CSharp-1234.dll", Host));
            Assert.Equal(CachePrune.Kind.Current, CachePrune.ClassifyProbe(Host + "-" + new string('D', 64) + ".json", Host));
            Assert.Equal(CachePrune.Kind.OtherBuild, CachePrune.ClassifyProbe(Other + "-" + new string('D', 64) + ".json", Host));
            // Verdicts from before the host build led the name.
            Assert.Equal(CachePrune.Kind.OldFormat, CachePrune.ClassifyProbe(new string('D', 64) + ".json", Host));
        }

        [Fact]
        public void ThisBuildsEntriesGoAfterTheirAgeUnused()
        {
            var fresh = Entry(Conversion("A", 'A', Host), Now.AddDays(-29));
            var stale = Entry(Conversion("B", 'B', Host), Now.AddDays(-31));
            var result = Prune();
            Assert.True(Exists(fresh));
            Assert.False(Exists(stale));
            Assert.Equal(1, result.Unused);
            Assert.Equal(1, result.Pruned);
            Assert.Equal(1, result.Kept);
        }

        [Fact]
        public void OtherBuildsEntriesGoAfterADayUnusedAndOldFormatsAtOnce()
        {
            var recent = Entry(Conversion("A", 'A', Other), Now.AddHours(-20));
            var old = Entry(Conversion("B", 'B', Other), Now.AddDays(-2));
            var legacy = Entry("Assembly-CSharp-legacy.dll", Now.AddHours(-1));
            var result = Prune();
            Assert.True(Exists(recent));
            Assert.False(Exists(old));
            Assert.False(Exists(legacy));
            Assert.Equal(1, result.OtherBuilds);
            Assert.Equal(1, result.OldFormat);
        }

        [Fact]
        public void TheLeastRecentlyUsedGoOverTheCap()
        {
            // 4 KB blocks: 100 blocks of room, five entries of 30 blocks.
            var policy = Policy with { Cap = 100 * 4096 };
            var names = Enumerable.Range(0, 5).Select(i => Entry(Conversion("A", (char)('A' + i), Host), Now.AddDays(-10 + i), 30 * 4096)).ToArray();
            var result = Prune(policy: policy);
            Assert.Equal(2, result.OverCap);
            Assert.False(Exists(names[0]));
            Assert.False(Exists(names[1]));
            Assert.True(Exists(names[2]) && Exists(names[3]) && Exists(names[4]));
            Assert.Equal(90 * 4096, result.KeptBytes);
            Assert.Equal(60 * 4096, result.Freed);
        }

        [Fact]
        public void EntriesInUseStayAndTheirTimeIsNow()
        {
            var policy = Policy with { Cap = 10 * 4096 };
            var used = Entry(Conversion("A", 'A', Host), Now.AddDays(-40), 20 * 4096);
            var otherUsed = Entry(Conversion("B", 'B', Other), Now.AddDays(-5));
            var legacyUsed = Entry("legacy.dll", Now.AddDays(-5));
            var result = Prune(new HashSet<string> { used, otherUsed, legacyUsed }, policy);
            Assert.Equal(0, result.Pruned);
            Assert.Equal(3, result.Kept);
            Assert.Equal(Now, File.GetLastWriteTimeUtc(Path.Combine(folder, used)));
            // Over the cap with only entries in use: nothing else to evict, nothing evicted.
            var unused = Entry(Conversion("C", 'C', Host), Now.AddDays(-1));
            result = Prune(new HashSet<string> { used, otherUsed, legacyUsed }, policy);
            Assert.False(Exists(unused));
            Assert.True(Exists(used));
            Assert.Equal(1, result.OverCap);
        }

        [Fact]
        public void EntriesWrittenThisSessionStay()
        {
            // Written after the session started, by it or by another process running: kept
            // whatever their kind, and before the cap evicts anything else.
            var policy = Policy with { Cap = 1 };
            var legacy = Entry("written-by-another-build.dll", SessionStart.AddMinutes(1));
            var other = Entry(Conversion("B", 'B', Other), SessionStart.AddMinutes(1));
            var result = Prune(policy: policy);
            Assert.True(Exists(legacy) && Exists(other));
            Assert.Equal(0, result.Pruned);
        }

        [Fact]
        public void UnfinishedWritesGoAfterAnHour()
        {
            var name = Conversion("A", 'A', Host);
            var fresh = Entry(name + ".123.tmp", Now.AddMinutes(-10));
            var stale = Entry(name + ".456.tmp", Now.AddHours(-2));
            var result = Prune();
            Assert.True(Exists(fresh));
            Assert.False(Exists(stale));
            Assert.Equal(1, result.Temporary);
        }

        [Fact]
        public void TheCheckToolsPruneOnceBeforeTheyExit()
        {
            // The check tools load the game's assemblies, so write conversions, but never reach
            // the menu where the player starts the prune: they prune on their way out.
            var conversions = Path.Combine(folder, "oni-moono", "conversions");
            var probes = Path.Combine(folder, "oni-moono", "mod-type-probes");
            Directory.CreateDirectory(conversions);
            Directory.CreateDirectory(probes);
            string At(string dir, string name, DateTime time)
            {
                var path = Path.Combine(dir, name);
                File.WriteAllBytes(path, new byte[1]);
                File.SetLastWriteTimeUtc(path, time);
                return path;
            }
            var stale = DateTime.UtcNow.AddDays(-2);
            var otherBuild = At(conversions, Conversion("Assembly-CSharp", 'A', Other), stale);
            var thisBuild = At(conversions, Conversion("Assembly-CSharp", 'B', CachePrune.HostBuild), stale);
            var otherProbe = At(probes, Other + "-" + new string('D', 64) + ".json", stale);
            Assert.Equal(3, CachePrune.BeforeExit(3, folder));
            Assert.False(File.Exists(otherBuild) || File.Exists(otherProbe));
            Assert.True(File.Exists(thisBuild));
            // Once per process: a later exit path (or the menu) prunes nothing more.
            var later = At(conversions, Conversion("Assembly-CSharp", 'C', Other), stale);
            Assert.Equal(0, CachePrune.BeforeExit(0, folder));
            Assert.True(File.Exists(later));
        }

        [Fact]
        public void AMissingFolderPrunesNothing()
        {
            var result = CachePrune.Prune(Path.Combine(folder, "absent"), n => CachePrune.Kind.OldFormat, new HashSet<string>(), SessionStart, Now, Policy);
            Assert.Equal(0, result.Pruned);
        }
    }
}
