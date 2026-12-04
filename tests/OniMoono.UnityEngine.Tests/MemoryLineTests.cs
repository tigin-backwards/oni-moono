using System;
using System.Diagnostics;
using System.Linq;
using OniMoono.Engine;
using Xunit;

namespace OniMoono.Tests
{
    /// The memory line (MemoryLine): when it is due, how its figures read, and the process's
    /// figures as /proc reports them.
    public class MemoryLineTests
    {
        const long F = 1000; // ticks a second

        [Fact]
        public void NoLineWithoutAColony()
        {
            var s = new MemoryLine.Schedule();
            Assert.False(s.Colony);
            Assert.False(s.Due(0, F));
            Assert.False(s.Due(long.MaxValue / 2, F));
        }

        [Fact]
        public void FirstLineAMinuteAfterTheLoadThenEveryTenMinutes()
        {
            var s = new MemoryLine.Schedule();
            s.Loaded(5_000, F);
            Assert.Equal(1, s.Loads);
            Assert.False(s.Due(5_000 + 59_999, F));
            Assert.True(s.Due(5_000 + 60_000, F));
            Assert.False(s.Due(5_000 + 60_001, F));
            Assert.False(s.Due(5_000 + 659_999, F));
            Assert.True(s.Due(5_000 + 660_000, F));
            Assert.True(s.Due(5_000 + 1_260_000, F));
        }

        [Fact]
        public void ALateCheckTakesOneLineAndTheNextIsTenMinutesOn()
        {
            var s = new MemoryLine.Schedule();
            s.Loaded(0, F);
            // An hour without a check (a stall): one line, not six.
            Assert.True(s.Due(3_600_000, F));
            Assert.False(s.Due(3_600_000 + 1, F));
            Assert.False(s.Due(3_600_000 + 599_999, F));
            Assert.True(s.Due(3_600_000 + 600_000, F));
        }

        [Fact]
        public void AnotherLoadStartsOverAndAnUnloadStops()
        {
            var s = new MemoryLine.Schedule();
            s.Loaded(0, F);
            Assert.True(s.Due(60_000, F));
            s.Loaded(100_000, F);
            Assert.Equal(2, s.Loads);
            Assert.Equal(100_000, s.LoadedAt);
            Assert.False(s.Due(159_999, F));
            Assert.True(s.Due(160_000, F));
            s.Unloaded();
            Assert.False(s.Colony);
            Assert.False(s.Due(10_000_000, F));
        }

        [Theory]
        [InlineData(-1L, "?")]
        [InlineData(0L, "0 KB")]
        [InlineData(999_499L, "999 KB")]
        [InlineData(1_000_000L, "1 MB")]
        [InlineData(812_400_000L, "812 MB")]
        [InlineData(18_800_000_000L, "18.8 GB")]
        [InlineData(-2_500_000_000L, "-2.5 GB")]
        [InlineData(9_900_000_000_000L, "9.9 TB")]
        public void BytesInPowersOfAThousand(long bytes, string text) => Assert.Equal(text, MemoryLine.Bytes(bytes));

        [Theory]
        [InlineData(0.0, "0 min")]
        [InlineData(61.0, "1 min")]
        [InlineData(3599.0, "60 min")]
        [InlineData(16_200.0, "4.5 h")]
        public void Durations(double seconds, string text) => Assert.Equal(text, MemoryLine.Duration(seconds));

        static MemoryLine.Sample Example() => new()
        {
            UpSeconds = 16_200, SinceLoadSeconds = 11_520, Loads = 2, Cycle = 123, GameSeconds = 73_512,
            Private = 29_600_000_000, WorkingSet = 25_100_000_000, Handles = 1_234, Threads = 88,
            SystemCommitted = 41_200_000_000, CommitLimit = 64_000_000_000, RamAvailable = 3_100_000_000,
            HeapSize = 18_800_000_000, HeapCommitted = 19_400_000_000, Fragmented = 1_200_000_000,
            Generations = [12_000_000, 40_000_000, 17_900_000_000, 800_000_000, 2_000_000],
            Gen0 = 1_234, Gen1 = 456, Gen2 = 12, PausedSeconds = 45.21, Allocated = 9_900_000_000_000,
            LastGeneration = 1, LastPromoted = 40_000_000, FullPromoted = 1_200_000_000, Pinned = 120, FinalizationPending = 0,
            Texels = 1_400_000_000, NativeArrays = 0, Fmod = 120_000_000, Gpu = "asked for 2.1 GB (textures 1.6 GB)",
            Objects = 1_234_567, GameObjects = 345_678,
            GameCounts = [("duplicants", 30), ("other brains", 120), ("entombed", -1), ("falling", 12)],
        };

        [Fact]
        public void TheLines()
        {
            var (memory, counts) = MemoryLine.Format(Example());
            Assert.Equal("memory: cycle 123, game time 73,512 s, up 4.5 h, 3.2 h since load 2; process private 29.6 GB, working set 25.1 GB; "
                + "system committed 41.2 GB of 64.0 GB, RAM 3.1 GB free; managed heap 18.8 GB (committed 19.4 GB, fragmented 1.2 GB; "
                + "gen0 12 MB, gen1 40 MB, gen2 17.9 GB, LOH 800 MB, POH 2 MB); native: texels 1.4 GB, native arrays 0 KB, FMOD 120 MB; "
                + "other native (SimDLL, mods, drivers, code) 8.7 GB; GPU asked for 2.1 GB (textures 1.6 GB)", memory);
            // An unknown count (entombed) is left out.
            Assert.Equal("memory counts: collections 1,234/456/12, GC paused 45.2 s, allocated 9.9 TB; last GC gen1 promoted 40 MB, "
                + "last gen2 promoted 1.2 GB; finalizers pending 0, pinned 120; handles 1,234, threads 88; "
                + "engine objects 1,234,567, game objects 345,678, colony loads 2; duplicants 30, other brains 120, falling 12", counts);
        }

        [Fact]
        public void UnknownPartsAreLeftOut()
        {
            var s = Example();
            s.Cycle = -1;
            s.GameSeconds = -1;
            s.SinceLoadSeconds = -1;
            s.SystemCommitted = s.CommitLimit = -1;
            s.Fmod = -1;
            s.Gpu = null;
            s.Threads = -1;
            s.Private = -1;
            var (memory, counts) = MemoryLine.Format(s);
            Assert.StartsWith("memory: up 4.5 h; process private ?, working set 25.1 GB; RAM 3.1 GB free; managed heap", memory);
            Assert.DoesNotContain("FMOD", memory);
            Assert.DoesNotContain("other native", memory);
            Assert.DoesNotContain("GPU", memory);
            Assert.Contains("; handles 1,234; engine objects", counts);
        }

        [Fact]
        public void OtherNativeIsWhatPrivateBytesLeave()
        {
            var s = Example();
            Assert.Equal(29_600_000_000 - 19_400_000_000 - 1_400_000_000 - 120_000_000, MemoryLine.Other(s));
            s.Fmod = -1;
            Assert.Equal(29_600_000_000 - 19_400_000_000 - 1_400_000_000, MemoryLine.Other(s));
            s.Private = -1;
            Assert.Equal(long.MinValue, MemoryLine.Other(s));
        }

        [Fact]
        public void ProcStatus()
        {
            var status = MachineStats.ParseStatus("Name:\tOniMoono\nVmPeak:\t 9000 kB\nFDSize:\t512\nVmData:\t 29000000 kB\nVmRSS:\t  2500 kB\nThreads:\t88\nXVmData:\t1 kB\n"u8);
            Assert.Equal(29_000_000L * 1024, status.Data);
            Assert.Equal(2500L * 1024, status.Rss);
            Assert.Equal(88, status.Threads);
            Assert.Equal(512, status.FdSize);
            Assert.Equal(new MachineStats.ProcStatus(-1, -1, -1, -1), MachineStats.ParseStatus("Name:\tx\n"u8));
        }

        [Fact]
        public void ProcFieldsAtALinesStartOnly()
        {
            var text = "SwapCommitted_AS: 5 kB\nCommitted_AS:   123456 kB\nCommitLimit:\t9 kB\nEmpty:\nLast: 7"u8;
            Assert.Equal(123456, MachineStats.Field(text, "Committed_AS:"u8));
            Assert.Equal(9, MachineStats.Field(text, "CommitLimit:"u8));
            Assert.Equal(-1, MachineStats.Field(text, "Empty:"u8));
            Assert.Equal(-1, MachineStats.Field(text, "Missing:"u8));
            Assert.Equal(7, MachineStats.Field(text, "Last:"u8));
        }

        [Fact]
        public void TheLargestTypesThenTheFastestGrowing()
        {
            Type[] types = [typeof(byte), typeof(short), typeof(int), typeof(long), typeof(float), typeof(double), typeof(char), typeof(bool), typeof(decimal), typeof(string), typeof(object), typeof(Uri)];
            (Type, int)[] Counts(params int[] n) => types.Select((t, i) => (t, n[i])).ToArray();
            // No earlier counts: the eight largest, with no change; an empty type is left out.
            var first = MemoryLine.TopTypes(Counts(900, 800, 700, 600, 500, 400, 300, 0, 50, 40, 30, 20), remember: true);
            Assert.Equal(["Byte", "Int16", "Int32", "Int64", "Single", "Double", "Char", "Decimal"], first.Select(t => t.Item1));
            Assert.All(first, t => Assert.Equal(long.MinValue, t.Item3));
            // Then: the eight largest with their changes, and the three others that grew most.
            var second = MemoryLine.TopTypes(Counts(900, 810, 700, 600, 500, 400, 300, 0, 50, 140, 31, 120), remember: false);
            Assert.Equal(["Byte", "Int16", "Int32", "Int64", "Single", "Double", "Char", "String", "Uri", "Object"], second.Select(t => t.Item1));
            Assert.Equal(10, second.Single(t => t.Item1 == "Int16").Item3);
            Assert.Equal(1, second.Single(t => t.Item1 == "Object").Item3);
            // Not remembered: the next changes are still against the first.
            Assert.Equal(100, MemoryLine.TopTypes(Counts(900, 800, 700, 600, 500, 400, 300, 0, 50, 140, 30, 20), remember: false).Single(t => t.Item1 == "String").Item3);
        }

        [Fact]
        public void TheTypesEndTheCountsLine()
        {
            var s = Example();
            s.Types = [("Transform", 120_000, long.MinValue), ("Material", 4_000_000, 1_234_567), ("Mesh", 2_000, -12)];
            Assert.EndsWith("falling 12; engine objects by type: Transform 120,000, Material 4,000,000 (+1,234,567), Mesh 2,000 (-12)", MemoryLine.Format(s).Counts);
        }

        [Fact]
        public void WindowsAddsKernelPoolsGuiObjectsAndTheLargestOtherProcesses()
        {
            var s = Example();
            s.Threads = -1;
            s.Gdi = 412;
            s.User = 230;
            s.PagedPool = 1_200_000_000;
            s.NonpagedPool = 420_000_000;
            s.Others = new MachineStats.OtherProcesses
            {
                Seen = 442, Readable = 289, Milliseconds = 1.046,
                Top = [(null, 12_400_000_000), ("dwm.exe", 2_100_000_000), ("svchost.exe", 380_000_000)],
            };
            var (memory, counts) = MemoryLine.Format(s);
            Assert.Contains("; system committed 41.2 GB of 64.0 GB, RAM 3.1 GB free, kernel pool 1.2 GB paged / 420 MB nonpaged; "
                + "most commit besides ours: another program 12.4 GB, dwm.exe 2.1 GB, svchost.exe 380 MB (289 of 442 processes readable, 1.05 ms); "
                + "managed heap", memory);
            Assert.Contains("; handles 1,234, GDI objects 412, USER objects 230; engine objects", counts);
        }

        [Fact]
        public void OtherProcessesLeftOutWhenNoneIsReadableOrTheWalkIsSlow()
        {
            var s = Example();
            // The sandbox: no other process opens.
            s.Others = new MachineStats.OtherProcesses { Seen = 300, Readable = 0 };
            var (memory, _) = MemoryLine.Format(s);
            Assert.DoesNotContain("most commit", memory);
            Assert.DoesNotContain("other processes", memory);
            s.Others = new MachineStats.OtherProcesses { Seen = 300, OverBudget = true, Milliseconds = 5.2 };
            Assert.Contains("; other processes left out (their walk passed 5 ms); managed heap", MemoryLine.Format(s).Memory);
        }

        [Theory]
        [InlineData(@"C:\Windows\System32\DWM.EXE", "dwm.exe")]
        [InlineData(@"C:\Windows\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x\Display.NvContainer\NVDisplay.Container.exe", "NVDisplay.Container.exe")]
        [InlineData("svchost.exe", "svchost.exe")]
        [InlineData(@"C:\Users\someone\AppData\Local\Discord\app-1.0\Discord.exe", null)]
        [InlineData(@"C:\Program Files\Mozilla Firefox\firefox.exe", null)]
        [InlineData(@"C:\Windows\System32\", null)]
        public void OnlySystemAndGraphicsProcessesAreNamed(string path, string name) =>
            Assert.Equal(name, MachineStats.SystemProcessName(MachineStats.FileName(path)));

        [Fact]
        public void TheOtherProcessesOfThisMachine()
        {
            var others = MachineStats.TopCommit(MemoryLine.OtherProcessCount, 1000);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Null(others);
                return;
            }
            Assert.NotNull(others);
            Assert.False(others.OverBudget);
            Assert.True(others.Seen > 10 && others.Readable > 0 && others.Readable <= others.Seen, $"{others.Readable} of {others.Seen}");
            Assert.Equal(MemoryLine.OtherProcessCount, others.Top.Length);
            for (int i = 1; i < others.Top.Length; i++) Assert.True(others.Top[i - 1].Private >= others.Top[i].Private);
            Assert.All(others.Top, t => Assert.True(t.Name == null || MachineStats.SystemProcesses.Contains(t.Name)));
        }

        [Fact]
        public void LinuxNamesTheFdTable()
        {
            var s = Example();
            s.FdTable = true;
            Assert.Contains("; fd table 1,234, threads 88;", MemoryLine.Format(s).Counts);
        }

        [Fact]
        public void ASampleOfThisProcessIsPlausible()
        {
            var s = MemoryLine.Take(game: false);
            Assert.True(s.HeapCommitted > 0);
            Assert.Equal(5, s.Generations.Length);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
            {
                Assert.True(s.Private >= s.HeapCommitted, $"private {s.Private}, managed committed {s.HeapCommitted}");
                Assert.True(s.WorkingSet > 0);
                Assert.True(s.Handles > 0);
                Assert.True(s.RamAvailable > 0);
            }
            if (OperatingSystem.IsLinux())
            {
                Assert.True(s.Threads > 0);
                Assert.True(s.FdTable);
            }
            var (memory, counts) = MemoryLine.Format(s);
            Assert.StartsWith("memory: up ", memory);
            Assert.StartsWith("memory counts: collections ", counts);
        }

        [Fact]
        public void ASampleTakesWellUnderAMillisecond()
        {
            for (int i = 0; i < 20; i++) MemoryLine.Format(MemoryLine.Take(game: false));
            var clock = Stopwatch.StartNew();
            const int n = 200;
            for (int i = 0; i < n; i++) MemoryLine.Format(MemoryLine.Take(game: false));
            double ms = clock.Elapsed.TotalMilliseconds / n;
            // Well under 1 ms alone; the bound leaves room for the other tests running beside it.
            Assert.True(ms < 5, $"{ms:F3} ms a line");
        }

        [Fact]
        public void NativeArraysAreCounted()
        {
            // Other tests' arrays come and go meanwhile: one of a few tries sees only this one.
            bool exact = false;
            for (int attempt = 0; attempt < 10 && !exact; attempt++)
            {
                long before = System.Threading.Interlocked.Read(ref NativeAllocations.ArrayBytes);
                var array = new Unity.Collections.NativeArray<int>(250_000, Unity.Collections.Allocator.Persistent);
                long during = System.Threading.Interlocked.Read(ref NativeAllocations.ArrayBytes);
                array.Dispose();
                long after = System.Threading.Interlocked.Read(ref NativeAllocations.ArrayBytes);
                exact = during - before == 1_000_000 && after == before;
            }
            Assert.True(exact);
        }
    }
}
