using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OniMoono.GameTweaks
{
    /// Measurements of the `fast-jobs` scheduler (ONI_FAST_JOBS_STATS=1; nothing is timed
    /// without it): per call site of JobManager.Run (the work items' type) the runs, items, the
    /// items' time, the main thread's time in Run and waiting for workers, and the gap from the
    /// end of the run before (within one frame or across frames); per worker wake the time from
    /// the wake to the worker's start (caught while spinning or after blocking), wakes that found
    /// no item left, and the workers' CPU time. Everything is kept per variant: the A/B switches'
    /// values when it happened (FastJobs.Variant), so an in-run A/B compares like with like.
    /// Lines (cumulative) every 600 frames of the main thread. Plain .NET (no game types): the
    /// unit tests compile it in.
    public sealed class FastJobsStats
    {
        public static readonly bool Enabled = Environment.GetEnvironmentVariable("ONI_FAST_JOBS_STATS") == "1";

        public const int Variants = 2;

        /// Histogram bounds, µs (the last bucket is the rest).
        public static readonly double[] GapBounds = { 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000 };
        public static readonly double[] WakeBounds = { 2, 5, 10, 20, 50, 100, 200, 500 };
        public static readonly int[] ItemBounds = { 1, 2, 4, 8, 16, 64, 256, 1024 };

        sealed class Site
        {
            public string Name;
            public long Runs, Items, Helpers, RunTicks, WaitTicks, ItemTicks, CallerItems;
            public long WithinCount, WithinTicks, AcrossCount, AcrossTicks;
            public readonly long[] Within = new long[GapBounds.Length + 1], Across = new long[GapBounds.Length + 1];
            public readonly long[] Sizes = new long[ItemBounds.Length + 1];
        }

        sealed class Variant
        {
            public readonly Dictionary<Type, Site> Sites = new Dictionary<Type, Site>();
            public long Frames, Runs, RunTicks, WaitTicks, OtherThreadRuns;
            // Worker side (Interlocked).
            public long Spun, SpunTicks, Blocked, BlockedTicks, Empty, Idle, CpuNs, Cycles;
            public readonly long[] SpunHist = new long[WakeBounds.Length + 1], BlockedHist = new long[WakeBounds.Length + 1];
            public long WithinCount, WithinTicks, AcrossCount, AcrossTicks;
            public readonly long[] Within = new long[GapBounds.Length + 1], Across = new long[GapBounds.Length + 1];
        }

        readonly Variant[] variants = new Variant[Variants];
        long lastEnd;
        int lastFrame = -1, frames;
        readonly Action<string> log;

        public FastJobsStats(Action<string> log)
        {
            this.log = log;
            for (int i = 0; i < Variants; i++) variants[i] = new Variant();
        }

        static double Us(long ticks) => ticks * 1e6 / Stopwatch.Frequency;

        static int Bucket(double[] bounds, double value)
        {
            int i = 0;
            while (i < bounds.Length && value >= bounds[i]) i++;
            return i;
        }

        static int SizeBucket(int items)
        {
            int i = 0;
            while (i < ItemBounds.Length && items > ItemBounds[i]) i++;
            return i;
        }

        /// A run on the main thread begins (`frame`: the game's frame count); its start time, and
        /// whether the run before it on the main thread ended in the same frame.
        public long RunStart(int variant, int frame, out bool sameFrame)
        {
            long now = Stopwatch.GetTimestamp();
            sameFrame = frame == lastFrame;
            if (!sameFrame)
            {
                if (lastFrame >= 0 && ++frames % 600 == 0) Report();
                lastFrame = frame;
                variants[variant].Frames++;
            }
            return now;
        }

        /// A run on the main thread ended. `items` the run's count, `helpers` the workers woken,
        /// `start` RunStart's time, `wait` the caller's wait for workers, `itemTicks` all its
        /// items' time on every thread, `callerItems` those the caller ran.
        public void RunEnd(int variant, Type site, int items, int helpers, long start, long wait, long itemTicks, int callerItems, bool sameFrame)
        {
            long end = Stopwatch.GetTimestamp();
            var v = variants[variant];
            if (!v.Sites.TryGetValue(site, out var s)) v.Sites[site] = s = new Site { Name = Describe(site) };
            s.Runs++;
            s.Items += items;
            s.Helpers += helpers;
            s.RunTicks += end - start;
            s.WaitTicks += wait;
            s.ItemTicks += itemTicks;
            s.CallerItems += callerItems;
            s.Sizes[SizeBucket(items)]++;
            v.Runs++;
            v.RunTicks += end - start;
            v.WaitTicks += wait;
            if (lastEnd != 0)
            {
                long gap = start - lastEnd;
                int b = Bucket(GapBounds, Us(gap));
                if (sameFrame)
                {
                    s.WithinCount++; s.WithinTicks += gap; s.Within[b]++;
                    v.WithinCount++; v.WithinTicks += gap; v.Within[b]++;
                }
                else
                {
                    s.AcrossCount++; s.AcrossTicks += gap; s.Across[b]++;
                    v.AcrossCount++; v.AcrossTicks += gap; v.Across[b]++;
                }
            }
            lastEnd = end;
        }

        public void OtherThreadRun(int variant) => Interlocked.Increment(ref variants[variant].OtherThreadRuns);

        /// A worker woke `latency` ticks after its wake, after blocking or while spinning.
        public void Woken(int variant, long latency, bool blocked)
        {
            var v = variants[variant];
            int b = Bucket(WakeBounds, Us(latency));
            if (blocked)
            {
                Interlocked.Increment(ref v.Blocked);
                Interlocked.Add(ref v.BlockedTicks, latency);
                Interlocked.Increment(ref v.BlockedHist[b]);
            }
            else
            {
                Interlocked.Increment(ref v.Spun);
                Interlocked.Add(ref v.SpunTicks, latency);
                Interlocked.Increment(ref v.SpunHist[b]);
            }
        }

        /// A wake with no batch behind it (a later run took its place, or a mode switch).
        public void EmptyWake(int variant) => Interlocked.Increment(ref variants[variant].Empty);

        /// A worker took its batch and found no item left.
        public void IdleWake(int variant) => Interlocked.Increment(ref variants[variant].Idle);

        /// A worker's CPU time (ns) and cycles since its previous sample.
        public void WorkerCpu(int variant, long ns, long cycles)
        {
            Interlocked.Add(ref variants[variant].CpuNs, ns);
            Interlocked.Add(ref variants[variant].Cycles, cycles);
        }

        static string Describe(Type t)
        {
            if (!t.IsGenericType) return t.Name;
            var args = t.GetGenericArguments();
            var names = new string[args.Length];
            for (int i = 0; i < args.Length; i++) names[i] = args[i].IsGenericType ? Describe(args[i]) : args[i].Name;
            string name = t.Name;
            int tick = name.IndexOf('`');
            return (tick > 0 ? name.Substring(0, tick) : name) + "<" + string.Join(",", names) + ">";
        }

        static string Hist(long[] h)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < h.Length; i++) sb.Append(i == 0 ? "" : "/").Append(h[i]);
            return sb.ToString();
        }

        /// The cumulative lines, per variant that ran.
        public void Report()
        {
            var c = CultureInfo.InvariantCulture;
            for (int i = 0; i < Variants; i++)
            {
                var v = variants[i];
                if (v.Frames == 0) continue;
                double f = v.Frames;
                log(string.Format(c,
                    "fast-jobs stats v{0}: frames {1} runs/frame {2:F2} run ms/frame {3:F3} wait ms/frame {4:F3} gap within n {5} mean {6:F1} us [{7}] across n {8} mean {9:F1} us [{10}] "
                    + "wakes spun {11} mean {12:F1} us [{13}] blocked {14} mean {15:F1} us [{16}] empty {17} idle {18} worker cpu ms/frame {19:F3} Mcycles/frame {20:F3} other-thread runs {21}",
                    i, v.Frames, v.Runs / f, Us(v.RunTicks) / 1000 / f, Us(v.WaitTicks) / 1000 / f,
                    v.WithinCount, v.WithinCount == 0 ? 0 : Us(v.WithinTicks) / v.WithinCount, Hist(v.Within),
                    v.AcrossCount, v.AcrossCount == 0 ? 0 : Us(v.AcrossTicks) / v.AcrossCount, Hist(v.Across),
                    v.Spun, v.Spun == 0 ? 0 : Us(v.SpunTicks) / v.Spun, Hist(v.SpunHist),
                    v.Blocked, v.Blocked == 0 ? 0 : Us(v.BlockedTicks) / v.Blocked, Hist(v.BlockedHist),
                    v.Empty, v.Idle, v.CpuNs / 1e6 / f, v.Cycles / 1e6 / f, v.OtherThreadRuns));
                var sites = new List<Site>(v.Sites.Values);
                sites.Sort((a, b) => b.RunTicks.CompareTo(a.RunTicks));
                foreach (var s in sites)
                    log(string.Format(c,
                        "fast-jobs site v{0} {1}: runs/frame {2:F2} items/run {3:F1} sizes [{4}] item us {5:F2} run us {6:F1} work us/run {7:F1} wait us/run {8:F1} helpers/run {9:F2} caller items {10:P0} "
                        + "gap within n {11} mean {12:F1} us [{13}] across n {14} mean {15:F1} us [{16}]",
                        i, s.Name, s.Runs / f, (double)s.Items / s.Runs, Hist(s.Sizes), s.Items == 0 ? 0 : Us(s.ItemTicks) / s.Items,
                        Us(s.RunTicks) / s.Runs, Us(s.ItemTicks) / s.Runs, Us(s.WaitTicks) / s.Runs, (double)s.Helpers / s.Runs,
                        s.Items == 0 ? 0 : (double)s.CallerItems / s.Items,
                        s.WithinCount, s.WithinCount == 0 ? 0 : Us(s.WithinTicks) / s.WithinCount, Hist(s.Within),
                        s.AcrossCount, s.AcrossCount == 0 ? 0 : Us(s.AcrossTicks) / s.AcrossCount, Hist(s.Across)));
            }
        }

        // ---- The calling thread's CPU time ----

        [StructLayout(LayoutKind.Sequential)]
        struct Timespec { public long Sec, Nsec; }

        [DllImport("libc", EntryPoint = "clock_gettime")]
        static extern int ClockGettime(int clock, out Timespec ts);

        [DllImport("kernel32")]
        static extern IntPtr GetCurrentThread();

        [DllImport("kernel32")]
        static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

        [DllImport("kernel32")]
        static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);

        static readonly bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        static readonly bool linux = RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

        /// This thread's CPU time in ns (Linux: CLOCK_THREAD_CPUTIME_ID; Windows: GetThreadTimes,
        /// whose count moves at the clock tick) and, on Windows, its cycles (QueryThreadCycleTime,
        /// exact); 0 where neither is read.
        public static void ThreadCpu(out long ns, out long cycles)
        {
            ns = cycles = 0;
            try
            {
                if (windows)
                {
                    var t = GetCurrentThread();
                    if (GetThreadTimes(t, out _, out _, out long k, out long u)) ns = (k + u) * 100;
                    if (QueryThreadCycleTime(t, out ulong cy)) cycles = (long)cy;
                }
                else if (linux && ClockGettime(3, out var ts) == 0) ns = ts.Sec * 1000000000L + ts.Nsec;
            }
            catch (Exception) { }
        }
    }
}
