using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;

namespace OniMoono.Engine
{
    /// The memory timeline in Player.log, always on: while a colony is loaded, a minute after
    /// the load and then every 10 minutes of real time, two lines, `memory:` (bytes, by where
    /// they are) and `memory counts:` (the runtime's, the engine's and the game's counts), so a
    /// crash zip after hours of play shows which part grew. The same two lines go before the
    /// line an OutOfMemoryException adds (LogTraces.EngineDetails).
    ///
    /// Each figure is a counter read: no heap walk, no collection, no object table scan. The
    /// process's figures are one /proc/self/status read on Linux (and /proc/self/fd's entries
    /// for the handle count), two calls on Windows; the system's are /proc/meminfo or
    /// GlobalMemoryStatusEx (MachineStats). The game's counts come from the host
    /// (OniMoono.GameTweaks' MemoryCounts), each a list's Count. The main thread checks a
    /// deadline once a frame and reads the time, the object table's counts and the game's; a
    /// pool thread reads the rest and writes the lines.
    internal static class MemoryLine
    {
        /// Real seconds after a load to the first line (the baseline), and between lines after it
        /// (ONI_MEMORY_LINE_EVERY=S for tests: S seconds for both).
        public static readonly double FirstSeconds = Seconds(60), EverySeconds = Seconds(600);

        static double Seconds(double otherwise) =>
            double.TryParse(Environment.GetEnvironmentVariable("ONI_MEMORY_LINE_EVERY"), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && s > 0 ? s : otherwise;

        /// When the lines are due: none without a colony; FirstSeconds after a load, then every
        /// EverySeconds. A late check (a long frame, a hitch) takes the line then, and the next
        /// one is EverySeconds from it, so lines never bunch up.
        internal struct Schedule
        {
            long next;
            public long LoadedAt;
            public int Loads;

            public readonly bool Colony => next != 0;

            public void Loaded(long now, long frequency)
            {
                LoadedAt = now;
                Loads++;
                next = Math.Max(1, now + (long)(FirstSeconds * frequency));
            }

            public void Unloaded() => next = 0;

            /// Whether a line is due at `now`; if so, the next one is scheduled.
            public bool Due(long now, long frequency)
            {
                if (next == 0 || now < next) return false;
                next = now + (long)(EverySeconds * frequency);
                return true;
            }
        }

        static Schedule schedule;
        /// When the engine started (Install, from PlayerLoop.Initialize): the line's "up".
        static long started = Stopwatch.GetTimestamp();
        static bool installed;

        /// The game's counts (set by the host, read on the main thread): their names, and what
        /// fills an array of that length (-1: unknown). "cycle" and "game seconds" go to the
        /// line's start, "fmod bytes" to the native part, the others to the counts line in order.
        public static string[] GameNames;
        public static Action<long[]> Game;

        public static void Install()
        {
            if (installed) return;
            installed = true;
            started = Stopwatch.GetTimestamp();
            PlayerLoop.FrameStart += Frame;
        }

        /// A colony has loaded (main thread: the host's Game.OnSpawn postfix).
        public static void Loaded() => schedule.Loaded(Stopwatch.GetTimestamp(), Stopwatch.Frequency);

        static void Frame()
        {
            long now = Stopwatch.GetTimestamp();
            if (!schedule.Due(now, Stopwatch.Frequency)) return;
            var sample = TakeMain(game: true);
            // Back at the main menu: the colony has gone, no line until the next load.
            if (sample.GameGone)
            {
                schedule.Unloaded();
                return;
            }
            // The rest (the /proc reads, the GC's figures) and the lines on a pool thread.
            double main = Stopwatch.GetElapsedTime(now).TotalMilliseconds;
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                long rest = Stopwatch.GetTimestamp();
                try
                {
                    TakeRest(sample);
                    var (memory, counts) = Format(sample);
                    var c = CultureInfo.InvariantCulture;
                    EngineLog.Engine(memory);
                    EngineLog.Engine($"{counts}; taken in {main.ToString("F2", c)} ms on the main thread, {Stopwatch.GetElapsedTime(rest).TotalMilliseconds.ToString("F2", c)} ms on a worker");
                }
                catch (Exception e)
                {
                    EngineLog.Engine($"memory line failed: {e.GetType().Name}: {e.Message}");
                }
            }, null);
        }

        /// The two lines now, for the OutOfMemoryException's report; the game's counts only on
        /// the main thread.
        public static string[] Lines()
        {
            var (memory, counts) = Format(Take(game: Threads.IsMainThread));
            return [memory, counts];
        }

        /// Every figure of a line; -1 (or null) where unknown.
        internal sealed class Sample
        {
            public double UpSeconds = -1, SinceLoadSeconds = -1;
            public int Loads;
            public long Cycle = -1;
            public double GameSeconds = -1;
            public bool GameGone;

            public long Private = -1, WorkingSet = -1, Handles = -1, Threads = -1;
            public long SystemCommitted = -1, CommitLimit = -1, RamAvailable = -1;

            public long HeapSize = -1, HeapCommitted = -1, Fragmented = -1;
            /// gen0, gen1, gen2, LOH, POH after the last collection.
            public long[] Generations;
            public long Gen0 = -1, Gen1 = -1, Gen2 = -1;
            public double PausedSeconds = -1;
            public long Allocated = -1;
            public int LastGeneration = -1;
            /// What the last collection promoted, and the last gen2 when it was an earlier one.
            public long LastPromoted = -1, FullPromoted = -1, Pinned = -1, FinalizationPending = -1;

            public long Texels = -1, NativeArrays = -1, Fmod = -1;
            public string Gpu;

            public long Objects = -1, GameObjects = -1;
            public (string Name, long Value)[] GameCounts = [];
        }

        internal static Sample Take(bool game)
        {
            var s = TakeMain(game);
            TakeRest(s);
            return s;
        }

        /// The process's, the runtime's, the native and the GPU figures: any thread.
        internal static void TakeRest(Sample s)
        {
            try
            {
                MachineStats.ProcessMemory(out s.Private, out s.WorkingSet, out s.Handles, out s.Threads);
                MachineStats.SystemMemory(out s.RamAvailable, out _, out s.SystemCommitted, out s.CommitLimit);
            }
            catch (Exception)
            {
                // Left out: the line still has the rest.
            }

            var gc = GC.GetGCMemoryInfo(GCKind.Any);
            s.HeapSize = gc.HeapSizeBytes;
            s.HeapCommitted = gc.TotalCommittedBytes;
            s.Fragmented = gc.FragmentedBytes;
            var generations = gc.GenerationInfo;
            s.Generations = new long[generations.Length];
            for (int i = 0; i < generations.Length; i++) s.Generations[i] = generations[i].SizeAfterBytes;
            s.LastGeneration = gc.Index > 0 ? gc.Generation : -1;
            s.LastPromoted = gc.Index > 0 ? gc.PromotedBytes : -1;
            s.Pinned = gc.PinnedObjectsCount;
            s.FinalizationPending = gc.FinalizationPendingCount;
            // The last gen2: blocking or background, whichever came later.
            var blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking);
            var background = GC.GetGCMemoryInfo(GCKind.Background);
            var full = background.Index > blocking.Index ? background : blocking;
            s.FullPromoted = full.Index > 0 && full.Index != gc.Index ? full.PromotedBytes : -1;
            s.Gen0 = GC.CollectionCount(0);
            s.Gen1 = GC.CollectionCount(1);
            s.Gen2 = GC.CollectionCount(2);
            s.PausedSeconds = GC.GetTotalPauseDuration().TotalSeconds;
            s.Allocated = GC.GetTotalAllocatedBytes(false);

            s.Texels = Rendering.PixelMemory.LiveBytes;
            s.NativeArrays = Interlocked.Read(ref NativeAllocations.ArrayBytes);
            try
            {
                s.Gpu = Rendering.GraphicsDevice.Current.MemoryLine();
            }
            catch (Exception)
            {
                s.Gpu = null;
            }
        }

        /// The time, the engine's objects and the game's counts: the main thread (the game's
        /// counts only with `game`).
        internal static Sample TakeMain(bool game)
        {
            long now = Stopwatch.GetTimestamp();
            var s = new Sample
            {
                UpSeconds = (now - started) / (double)Stopwatch.Frequency,
                Loads = schedule.Loads,
                SinceLoadSeconds = schedule.Loads > 0 ? (now - schedule.LoadedAt) / (double)Stopwatch.Frequency : -1,
            };
            s.Objects = ObjectTable.Count;
            s.GameObjects = ObjectTable.GameObjects;

            if (game && Game is { } fill && GameNames is { } names)
            {
                var values = new long[names.Length];
                Array.Fill(values, -1);
                try
                {
                    fill(values);
                }
                catch (Exception)
                {
                    // Each count is guarded where it is read; whatever is filled stays.
                }
                var counts = new System.Collections.Generic.List<(string, long)>(names.Length);
                for (int i = 0; i < names.Length; i++)
                {
                    switch (names[i])
                    {
                        case "cycle": s.Cycle = values[i]; break;
                        case "game seconds": s.GameSeconds = values[i]; break;
                        case "fmod bytes": s.Fmod = values[i]; break;
                        case "colony": s.GameGone = values[i] == 0; break;
                        default: counts.Add((names[i], values[i])); break;
                    }
                }
                s.GameCounts = counts.ToArray();
            }
            return s;
        }

        static readonly string[] GenerationNames = ["gen0", "gen1", "gen2", "LOH", "POH"];

        internal static (string Memory, string Counts) Format(Sample s)
        {
            var c = CultureInfo.InvariantCulture;
            var m = new StringBuilder("memory: ", 640);
            if (s.Cycle >= 0) m.Append("cycle ").Append(s.Cycle.ToString("N0", c)).Append(", ");
            if (s.GameSeconds >= 0) m.Append("game time ").Append(s.GameSeconds.ToString("N0", c)).Append(" s, ");
            m.Append("up ").Append(Duration(s.UpSeconds));
            if (s.SinceLoadSeconds >= 0) m.Append(", ").Append(Duration(s.SinceLoadSeconds)).Append(" since load ").Append(s.Loads);
            m.Append("; process private ").Append(Bytes(s.Private)).Append(", working set ").Append(Bytes(s.WorkingSet));
            if (s.SystemCommitted >= 0 && s.CommitLimit > 0)
                m.Append("; system committed ").Append(Bytes(s.SystemCommitted)).Append(" of ").Append(Bytes(s.CommitLimit));
            if (s.RamAvailable >= 0) m.Append(s.SystemCommitted >= 0 && s.CommitLimit > 0 ? ", RAM " : "; RAM ").Append(Bytes(s.RamAvailable)).Append(" free");
            m.Append("; managed heap ").Append(Bytes(s.HeapSize)).Append(" (committed ").Append(Bytes(s.HeapCommitted))
                .Append(", fragmented ").Append(Bytes(s.Fragmented));
            if (s.Generations != null)
                for (int i = 0; i < s.Generations.Length && i < GenerationNames.Length; i++)
                    m.Append(i == 0 ? "; " : ", ").Append(GenerationNames[i]).Append(' ').Append(Bytes(s.Generations[i]));
            m.Append(')');
            m.Append("; native: texels ").Append(Bytes(s.Texels)).Append(", native arrays ").Append(Bytes(s.NativeArrays));
            if (s.Fmod >= 0) m.Append(", FMOD ").Append(Bytes(s.Fmod));
            long other = Other(s);
            if (other != long.MinValue) m.Append("; other native (SimDLL, mods, drivers, code) ").Append(Bytes(other));
            if (s.Gpu != null) m.Append("; GPU ").Append(s.Gpu);

            var n = new StringBuilder("memory counts: ", 512);
            n.Append("collections ").Append(s.Gen0.ToString("N0", c)).Append('/').Append(s.Gen1.ToString("N0", c)).Append('/').Append(s.Gen2.ToString("N0", c));
            if (s.PausedSeconds >= 0) n.Append(", GC paused ").Append(s.PausedSeconds.ToString("N1", c)).Append(" s");
            if (s.Allocated >= 0) n.Append(", allocated ").Append(Bytes(s.Allocated));
            if (s.LastPromoted >= 0) n.Append("; last GC gen").Append(s.LastGeneration).Append(" promoted ").Append(Bytes(s.LastPromoted));
            if (s.FullPromoted >= 0) n.Append(s.LastPromoted >= 0 ? ", last gen2 promoted " : "; last gen2 promoted ").Append(Bytes(s.FullPromoted));
            n.Append("; finalizers pending ").Append(s.FinalizationPending.ToString("N0", c)).Append(", pinned ").Append(s.Pinned.ToString("N0", c));
            if (s.Handles >= 0) n.Append("; handles ").Append(s.Handles.ToString("N0", c));
            if (s.Threads >= 0) n.Append(s.Handles >= 0 ? ", threads " : "; threads ").Append(s.Threads.ToString("N0", c));
            n.Append("; engine objects ").Append(s.Objects.ToString("N0", c)).Append(", game objects ").Append(s.GameObjects.ToString("N0", c))
                .Append(", colony loads ").Append(s.Loads);
            string sep = "; ";
            foreach (var (name, value) in s.GameCounts)
            {
                if (value < 0) continue;
                n.Append(sep).Append(name).Append(' ').Append(value.ToString("N0", c));
                sep = ", ";
            }
            return (m.ToString(), n.ToString());
        }

        /// Private bytes not in the managed heap's commit or a native part counted here:
        /// long.MinValue when private bytes are unknown.
        internal static long Other(Sample s)
        {
            if (s.Private < 0) return long.MinValue;
            long other = s.Private - Math.Max(0, s.HeapCommitted) - Math.Max(0, s.Texels) - Math.Max(0, s.NativeArrays) - Math.Max(0, s.Fmod);
            return other;
        }

        /// KB below a megabyte, MB below a gigabyte, GB and TB with one decimal (powers of 1,000);
        /// "?" when unknown.
        internal static string Bytes(long bytes)
        {
            if (bytes == -1) return "?";
            var c = CultureInfo.InvariantCulture;
            long a = Math.Abs(bytes);
            if (a < 1_000_000) return (bytes / 1e3).ToString("N0", c) + " KB";
            if (a < 1_000_000_000) return (bytes / 1e6).ToString("N0", c) + " MB";
            if (a < 1_000_000_000_000) return (bytes / 1e9).ToString("N1", c) + " GB";
            return (bytes / 1e12).ToString("N1", c) + " TB";
        }

        /// Minutes below an hour, hours with one decimal above.
        internal static string Duration(double seconds)
        {
            var c = CultureInfo.InvariantCulture;
            if (seconds < 0) return "?";
            if (seconds < 3600) return (seconds / 60).ToString("N0", c) + " min";
            return (seconds / 3600).ToString("N1", c) + " h";
        }
    }

    /// Native memory the engine allocates for the game, in running totals for the memory line.
    internal static class NativeAllocations
    {
        /// Bytes of NativeArrays the engine allocated and their owner has not disposed.
        public static long ArrayBytes;
    }
}
