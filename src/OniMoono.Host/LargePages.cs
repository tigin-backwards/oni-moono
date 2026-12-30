#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using OniMoono.Engine;

namespace OniMoono.Host
{
    /// Linux, the `large-pages` option (off by default): once a colony has loaded, a background
    /// thread has the kernel put the player's memory on 2 MB pages (transparent huge pages), so
    /// that the CPU misses its address translations less often (docs/research/large-pages.md).
    ///
    /// Memory asked for in large pages up front mostly isn't given them, as the runtime takes it
    /// piece by piece; so each 2 MB block in use is merged after the load (MADV_COLLAPSE, Linux
    /// 6.1), one at a time. The kernel copies a block in about a millisecond, in which a thread
    /// that needs memory mapped waits; the thread rests RestRatio times as long between blocks,
    /// so the game keeps its frame rate meanwhile. The garbage collector's whole reservation is
    /// advised too (MADV_HUGEPAGE): what it takes later is large from its first use where the
    /// system allows. Only how memory is mapped changes, never what is in it, so ranges that
    /// went or changed since they were listed do no harm: the call fails, or merges what is there.
    [RunsRarely("at start-up")]
    internal static unsafe class LargePages
    {
        [DllImport("libc", SetLastError = true)] static extern int madvise(nint address, nuint size, int advice);
        const int HugePage = 14, Collapse = 25;
        const int EINVAL = 22;

        public const long Block = 2 << 20;
        const string SystemSetting = "/sys/kernel/mm/transparent_hugepage/enabled";
        /// The rest after a block, in times what the block took: a fifth of a core's time or so.
        const int RestRatio = 4;
        /// The load is over once this many frames came within a second; then the wait before the
        /// first block (post-load-gc's collections, the first frames' work).
        const int PlayingFrames = 10, SettleSeconds = 5;

        /// A writable private anonymous mapping, a thread's stack left out.
        internal readonly record struct Range(long Start, long End);

        static readonly AutoResetEvent loaded = new(false);
        static volatile int loads;

        /// For specs: passes ended, and the last one's blocks that are large now.
        public static volatile int Passes, LastLarge;

        public static void Start()
        {
            if (!OperatingSystem.IsLinux()) return;
            string setting;
            try { setting = File.ReadAllText(SystemSetting).Trim(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { setting = "unknown"; }
            EngineLog.Engine($"large pages: on; memory is merged after each colony's load (the system's setting: {setting})");
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, _) =>
            {
                if (scene.name != "backend") return;
                loads++;
                loaded.Set();
            };
            new Thread(Run) { IsBackground = true, Name = "large pages" }.Start();
        }

        static void Run()
        {
            while (true)
            {
                loaded.WaitOne();
                int load = loads;
                try
                {
                    if (WaitForPlay(load)) Merge(load);
                }
                catch (Exception e)
                {
                    EngineLog.Engine($"large pages: stopped: {e.Message}");
                    return;
                }
            }
        }

        /// False when another load began.
        static bool WaitForPlay(int load)
        {
            while (true)
            {
                int frame = UnityEngine.Time.frameCount;
                Thread.Sleep(1000);
                if (load != loads) return false;
                if (UnityEngine.Time.frameCount - frame >= PlayingFrames) break;
            }
            Thread.Sleep(SettleSeconds * 1000);
            return load == loads;
        }

        static void Merge(int load)
        {
            var watch = Stopwatch.StartNew();
            var maps = File.ReadAllLines("/proc/self/maps");
            if (HeapReservation(maps) is { } heap) madvise((nint)heap.Start, (nuint)(heap.End - heap.Start), HugePage);
            int large = 0, failed = 0;
            double busy = 0, rest = 0, longest = 0;
            var errors = new SortedDictionary<int, int>();
            foreach (var r in Mergeable(maps))
            {
                madvise((nint)r.Start, (nuint)(r.End - r.Start), HugePage);
                for (long b = (r.Start + Block - 1) & -Block; b + Block <= r.End; b += Block)
                {
                    if (load != loads) return;
                    long t = Stopwatch.GetTimestamp();
                    int result = madvise((nint)b, (nuint)Block, Collapse);
                    int error = result == 0 ? 0 : Marshal.GetLastPInvokeError();
                    double ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                    busy += ms;
                    longest = Math.Max(longest, ms);
                    if (result == 0) large++;
                    else
                    {
                        failed++;
                        errors[error] = errors.GetValueOrDefault(error) + 1;
                    }
                    // A kernel before 6.1 knows no MADV_COLLAPSE: its own background merging,
                    // slower, takes the memory advised above.
                    if (large == 0 && failed == 64 && errors.GetValueOrDefault(EINVAL) == failed && Environment.OSVersion.Version < new Version(6, 1))
                    {
                        AdviseRest(maps);
                        EngineLog.Engine($"large pages: Linux {Environment.OSVersion.Version} can't merge memory on request (6.1 can); left to the kernel's own merging");
                        Passes++;
                        return;
                    }
                    rest += ms * RestRatio;
                    if (rest < 2) continue;
                    Thread.Sleep((int)rest);
                    rest = 0;
                }
            }
            LastLarge = large;
            Passes++;
            EngineLog.Engine(string.Create(CultureInfo.InvariantCulture, $"large pages: {large * (double)Block / 1e9:F1} GB on 2 MB pages after {watch.Elapsed.TotalSeconds:F0} s in the background ({busy:F0} ms of work, {longest:F1} ms the longest block)")
                + (failed == 0 ? "" : $"; {failed} blocks not ({string.Join(", ", errors.Select(e => $"errno {e.Key}: {e.Value}"))})"));
        }

        static void AdviseRest(string[] maps)
        {
            foreach (var r in Mergeable(maps)) madvise((nint)r.Start, (nuint)(r.End - r.Start), HugePage);
        }

        /// The run of adjacent anonymous mappings that holds the garbage collector's heap (one
        /// reservation, in use here and there), found by an object in it.
        static Range? HeapReservation(string[] maps)
        {
            var anchor = GCHandle.Alloc(new byte[64], GCHandleType.Pinned);
            try { return RunHolding(maps, anchor.AddrOfPinnedObject()); }
            finally { anchor.Free(); }
        }

        internal static Range? RunHolding(IEnumerable<string> maps, long address)
        {
            long start = 0, end = 0;
            foreach (var line in maps)
            {
                if (!Parse(line, out long s, out long e, out _, out bool anonymous)) continue;
                if (!anonymous || s != end)
                {
                    if (address >= start && address < end) break;
                    start = s;
                }
                end = anonymous ? e : 0;
            }
            return address >= start && address < end ? new Range(start, end) : null;
        }

        /// The mappings worth merging: writable, private, anonymous, a block or more; not those
        /// behind a small guard mapping, which are threads' stacks.
        internal static List<Range> Mergeable(IEnumerable<string> maps)
        {
            var list = new List<Range>();
            long guard = 0;
            foreach (var line in maps)
            {
                if (!Parse(line, out long s, out long e, out string access, out bool anonymous)) continue;
                if (access == "---p" && e - s <= 65536) guard = e;
                else if (anonymous && access == "rw-p" && s != guard && e - s >= Block) list.Add(new Range(s, e));
            }
            return list;
        }

        /// A line of /proc/self/maps: "start-end access offset device inode  name".
        static bool Parse(string line, out long start, out long end, out string access, out bool anonymous)
        {
            (start, end, access, anonymous) = (0, 0, "", false);
            var f = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 5 || f[0].IndexOf('-') is var dash && dash < 0) return false;
            // The kernel's own page at the top of the address space doesn't fit a long: left out.
            if (!long.TryParse(f[0].AsSpan(0, dash), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out start)
                || !long.TryParse(f[0].AsSpan(dash + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out end) || start < 0) return false;
            access = f[1];
            string name = f.Length > 5 ? f[5].Trim() : "";
            anonymous = f[4] == "0" && (name.Length == 0 || name == "[heap]" || name.StartsWith("[anon", StringComparison.Ordinal));
            return true;
        }
    }
}
