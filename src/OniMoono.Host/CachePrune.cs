using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using OniMoono.Engine;

namespace OniMoono.Host
{
    /// The on-disk caches in the player's cache folder (`oni-moono/conversions`, the game's
    /// rewritten images; `oni-moono/mod-type-probes`, the mods' probe verdicts) are keyed by this
    /// host's build, so each update, each mod update and each game build adds entries that later
    /// builds never read. After start-up reaches the menu, a background thread prunes them (the
    /// check tools, which never reach it, prune before they exit):
    /// entries of a cache format no build reads, entries of another host build unused for a day,
    /// this build's entries unused for 30 days, then the least recently used ones over each
    /// folder's cap. An entry used this session is never deleted. Use is recorded without I/O on
    /// the load path: a hit or write adds the entry's name to a set, and the prune sets the
    /// entry's time to now (one update per entry per session); an entry's time is its last use.
    [RunsRarely("at start-up")]
    internal static class CachePrune
    {
        /// This host build, as the caches' keys name it: the first 16 hex digits of its module
        /// version id (a deterministic build's id is a hash of its contents).
        internal static readonly string HostBuild = typeof(CachePrune).Module.ModuleVersionId.ToString("N")[..16];

        /// The cache entries read or written this session, by file name.
        static readonly ConcurrentDictionary<string, byte> used = new(StringComparer.OrdinalIgnoreCase);

        internal static readonly DateTime SessionStartUtc = DateTime.UtcNow;

        /// A cache entry was read or written: kept, and its time set to now, at the prune.
        internal static void Used(string file) => used.TryAdd(Path.GetFileName(file), 0);

        internal enum Kind { Current, OtherBuild, OldFormat }

        internal sealed record Policy(TimeSpan MaxAge, TimeSpan OtherBuildMaxAge, long Cap);

        internal sealed record Result(int OldFormat, int OtherBuilds, int Unused, int OverCap, int Temporary, long Freed, int Kept, long KeptBytes)
        {
            public int Pruned => OldFormat + OtherBuilds + Unused + OverCap + Temporary;
        }

        /// Default policies: the rewritten game images are megabytes each (Assembly-CSharp 15 MB),
        /// the probe verdicts a few bytes (a disk block each).
        internal static readonly Policy Conversions = new(TimeSpan.FromDays(30), TimeSpan.FromDays(1), 2_000_000_000);
        internal static readonly Policy Probes = new(TimeSpan.FromDays(30), TimeSpan.FromDays(1), 100_000_000);

        /// `<assembly>-<image hash: 32 upper-case hex><host build: 16 lower-case hex>[-flag...].dll`
        static readonly Regex ConversionName = new(@"-[0-9A-F]{32}(?<host>[0-9a-f]{16})(?:-[a-z]+)*\.dll$", RegexOptions.CultureInvariant);
        /// `<host build>-<key hash: 64 upper-case hex>.json`
        static readonly Regex ProbeName = new(@"^(?<host>[0-9a-f]{16})-[0-9A-F]{64}\.json$", RegexOptions.CultureInvariant);

        internal static Kind ClassifyConversion(string name, string hostBuild)
            => ConversionName.Match(name) is { Success: true } m ? (m.Groups["host"].Value == hostBuild ? Kind.Current : Kind.OtherBuild) : Kind.OldFormat;

        internal static Kind ClassifyProbe(string name, string hostBuild)
            => ProbeName.Match(name) is { Success: true } m ? (m.Groups["host"].Value == hostBuild ? Kind.Current : Kind.OtherBuild) : Kind.OldFormat;

        /// A file's room on disk: whole blocks (a probe verdict of 2 bytes takes 4 KB).
        static long OnDisk(long length) => (length + 4095) / 4096 * 4096;

        /// Prunes one cache folder (its files; subfolders are left alone). `inUse` names the
        /// entries this session used: kept, their time set to `nowUtc`. Entries written since
        /// `sessionStartUtc` (by this session or another one running) are kept too. Unfinished
        /// writes (`*.tmp`) an hour old are deleted.
        internal static Result Prune(string folder, Func<string, Kind> classify, ICollection<string> inUse, DateTime sessionStartUtc, DateTime nowUtc, Policy policy)
        {
            int oldFormat = 0, otherBuilds = 0, unused = 0, overCap = 0, temporary = 0, kept = 0;
            long freed = 0, total = 0;
            var candidates = new List<(FileInfo File, DateTime Time, long Size)>();
            IEnumerable<FileInfo> files;
            try { files = new DirectoryInfo(folder).EnumerateFiles(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(0, 0, 0, 0, 0, 0, 0, 0); }
            bool Delete(FileInfo file, long size)
            {
                try
                {
                    file.Delete();
                    freed += size;
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            }
            try
            {
                foreach (var file in files)
                {
                    long size = OnDisk(file.Length);
                    var time = file.LastWriteTimeUtc;
                    var name = file.Name;
                    if (inUse.Contains(name))
                    {
                        try { file.LastWriteTimeUtc = nowUtc; }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        kept++;
                        total += size;
                        continue;
                    }
                    if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    {
                        if (nowUtc - time > TimeSpan.FromHours(1) && Delete(file, size)) temporary++;
                        continue;  // an unfinished write: not an entry, not counted
                    }
                    if (time >= sessionStartUtc)
                    {
                        kept++;
                        total += size;
                        continue;
                    }
                    var age = nowUtc - time;
                    switch (classify(name))
                    {
                        case Kind.OldFormat:
                            if (Delete(file, size)) { oldFormat++; continue; }
                            break;
                        case Kind.OtherBuild when age > policy.OtherBuildMaxAge:
                            if (Delete(file, size)) { otherBuilds++; continue; }
                            break;
                        case Kind.Current when age > policy.MaxAge:
                            if (Delete(file, size)) { unused++; continue; }
                            break;
                    }
                    candidates.Add((file, time, size));
                    total += size;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The folder went away or turned unreadable midway: prune what was listed.
            }
            if (total > policy.Cap)
            {
                candidates.Sort((a, b) => a.Time.CompareTo(b.Time));
                foreach (var (file, _, size) in candidates)
                {
                    if (total <= policy.Cap) break;
                    if (Delete(file, size))
                    {
                        overCap++;
                        total -= size;
                    }
                }
            }
            return new(oldFormat, otherBuilds, unused, overCap, temporary, freed, kept + candidates.Count - overCap, total);
        }

        static int started;

        /// Starts the prune once per process, on a background thread (start-up has reached the menu).
        internal static void StartOnce()
        {
            if (Volatile.Read(ref started) != 0 || Interlocked.Exchange(ref started, 1) != 0) return;
            if (string.IsNullOrEmpty(EngineConfig.TemporaryCachePath)) return;
            var cacheFolder = EngineConfig.TemporaryCachePath;
            var thread = new Thread(() => Run(cacheFolder)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Moono cache prune" };
            thread.Start();
        }

        /// The prune, once per process, on this thread: for the check tools, which load the game's
        /// assemblies (their conversions written to the cache) and exit without reaching a menu.
        /// Without it the tools' entries, a host build's for each build of the game they check,
        /// stay until a player's start-up reaches the menu with the same cache folder.
        internal static int BeforeExit(int exitCode) => BeforeExit(exitCode, EngineConfig.TemporaryCachePath);

        internal static int BeforeExit(int exitCode, string cacheFolder)
        {
            if (Volatile.Read(ref started) == 0 && Interlocked.Exchange(ref started, 1) == 0 && !string.IsNullOrEmpty(cacheFolder)) Run(cacheFolder);
            return exitCode;
        }

        static void Run(string cacheFolder)
        {
            try
            {
                var root = Path.Combine(cacheFolder, "oni-moono");
                var now = DateTime.UtcNow;
                var inUse = new HashSet<string>(used.Keys, StringComparer.OrdinalIgnoreCase);
                var conversions = Prune(Path.Combine(root, "conversions"), n => ClassifyConversion(n, HostBuild), inUse, SessionStartUtc, now, Conversions);
                var probes = Prune(Path.Combine(root, "mod-type-probes"), n => ClassifyProbe(n, HostBuild), inUse, SessionStartUtc, now, Probes);
                // The folder of players from before the Moono name: its images name an older host build.
                try { Directory.Delete(Path.Combine(cacheFolder, "OniBrutal", "conversions"), recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (conversions.Pruned + probes.Pruned == 0) return;
                EngineLog.Engine($"cache: pruned {Describe("conversions", conversions)}; {Describe("mod-type-probes", probes)}");
            }
            catch (Exception e)
            {
                EngineLog.Engine($"cache: prune failed ({e.GetType().Name}: {e.Message})");
            }
        }

        static string Describe(string what, Result r)
        {
            static string Mb(long bytes) => (bytes / 1_000_000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MB";
            var parts = new List<string>();
            if (r.OldFormat > 0) parts.Add($"{r.OldFormat} old-format");
            if (r.OtherBuilds > 0) parts.Add($"{r.OtherBuilds} of other builds");
            if (r.Unused > 0) parts.Add($"{r.Unused} unused");
            if (r.OverCap > 0) parts.Add($"{r.OverCap} over the cap");
            if (r.Temporary > 0) parts.Add($"{r.Temporary} unfinished");
            return $"{what} {r.Pruned} ({Mb(r.Freed)}{(parts.Count > 0 ? ": " + string.Join(", ", parts) : "")}), kept {r.Kept} ({Mb(r.KeptBytes)})";
        }
    }
}
