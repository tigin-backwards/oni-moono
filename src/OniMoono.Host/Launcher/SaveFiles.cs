#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Launcher
{
    /// One save as the launcher shows it: its file, its header's GameInfo (the colony, its cycle,
    /// its DLC), when it was written and the colony picture the game writes beside it.
    internal sealed record SaveInfo(string Path, DateTime Written, uint Build, string Colony, int Cycles, int Duplicants, bool AutoSave,
        int Major, int Minor, IReadOnlyList<string> DlcIds, string? Picture)
    {
        /// "Cycle 125": the game's Resume button counts from 1 (numberOfCycles + 1).
        public int Cycle => Cycles + 1;
        public bool SpacedOut => DlcIds.Contains("EXPANSION1_ID");
    }

    /// The game's saves read as the game reads them, headers only (SaveLoader.LoadHeader,
    /// SaveGame.GetHeader: a 16-byte prefix, then the GameInfo's JSON), from save_files and
    /// cloud_save_files/USER (SaveLoader.GetAllFiles), newest first. Continue picks the save the
    /// main menu's Resume would (SaveLoader.GetLatestSaveForCurrentDLC: the newest whose header
    /// reads, major version 7 or more, and whose DLC fits the active ones; then
    /// MainMenu.RefreshResumeButton's checks: not from a newer build, major version 7). Headers
    /// are kept by file and write time.
    internal static class SaveFiles
    {
        static readonly Dictionary<string, (DateTime Written, SaveInfo? Info)> cache = new();

        /// The DLC whose ids a save can name (DlcManager.IsDlcId): Spaced Out and the packs.
        static readonly Dictionary<string, string> Folders = new()
        {
            ["EXPANSION1_ID"] = "expansion1", ["DLC2_ID"] = "dlc2", ["DLC3_ID"] = "dlc3", ["DLC4_ID"] = "dlc4", ["DLC5_ID"] = "dlc5",
            ["COSMETIC1_ID"] = "cosmetic1", ["COSMETIC2_ID"] = "cosmetic2",
        };

        /// Every save under the game's settings folder, newest first.
        public static List<SaveInfo> All(string gameSettings)
        {
            var files = new List<(string Path, DateTime Written)>();
            foreach (var dir in SaveFolders(gameSettings))
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    // (FileInfo's time comes with the listing on Windows: no call per file.)
                    foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.sav", SearchOption.AllDirectories))
                        if (!f.Name.StartsWith("._", StringComparison.Ordinal)) files.Add((f.FullName, f.LastWriteTimeUtc));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            // The headers on a few threads (5,000 saves: about 4 times faster than one by one).
            var sorted = files.OrderByDescending(f => f.Written).ToArray();
            var read = new SaveInfo?[sorted.Length];
            System.Threading.Tasks.Parallel.For(0, sorted.Length, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) },
                i => read[i] = Read(sorted[i].Path, sorted[i].Written));
            var list = new List<SaveInfo>(sorted.Length);
            foreach (var info in read)
                if (info != null) list.Add(info);
            return list;
        }

        /// Whether the newest save has a colony picture beside it: from the listing alone, no
        /// header read.
        public static bool NewestHasPicture(string gameSettings)
        {
            try
            {
                var newest = SaveFolders(gameSettings).Where(Directory.Exists)
                    .SelectMany(dir => new DirectoryInfo(dir).EnumerateFiles("*.sav", SearchOption.AllDirectories))
                    .Where(f => !f.Name.StartsWith("._", StringComparison.Ordinal)).MaxBy(f => f.LastWriteTimeUtc);
                return newest != null && File.Exists(System.IO.Path.ChangeExtension(newest.FullName, ".png"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        /// save_files, and each cloud_save_files/USER (the signed-in user's is the one there).
        static IEnumerable<string> SaveFolders(string gameSettings)
        {
            yield return Path.Combine(gameSettings, "save_files");
            var cloud = Path.Combine(gameSettings, "cloud_save_files");
            if (Directory.Exists(cloud))
                foreach (var user in Directory.EnumerateDirectories(cloud)) yield return user;
        }

        /// Where the game puts a new colony's saves (SaveLoader: cloud_save_files/STEAM_ID while
        /// "Default to cloud saves", kplayerprefs.yaml's SavesDefaultToCloud, isn't Disabled and
        /// a user is signed in, else save_files). The signed-in user's folder is the one there,
        /// the newest when there are several.
        public static string NewColonyFolder(string gameSettings)
        {
            var local = Path.Combine(gameSettings, "save_files");
            try
            {
                var prefs = Path.Combine(gameSettings, "kplayerprefs.yaml");
                if (File.Exists(prefs) && System.Text.RegularExpressions.Regex.Match(File.ReadAllText(prefs), @"(?m)^\s+SavesDefaultToCloud:\s*(\S+)") is { Success: true } m && m.Groups[1].Value == "Disabled")
                    return local;
                var cloud = Path.Combine(gameSettings, "cloud_save_files");
                if (Directory.Exists(cloud) && new DirectoryInfo(cloud).EnumerateDirectories().OrderByDescending(d => d.LastWriteTimeUtc).FirstOrDefault() is { } user)
                    return user.FullName;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return local;
        }

        static SaveInfo? Read(string path, DateTime written)
        {
            lock (cache)
                if (cache.TryGetValue(path, out var c) && c.Written == written) return c.Info;
            SaveInfo? info = null;
            try
            {
                using var f = File.OpenRead(path);
                info = Parse(path, written, f);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or FormatException or InvalidOperationException or ArgumentException) { }
            lock (cache) cache[path] = (written, info);
            return info;
        }

        /// The header of a save in `s` (SaveGame.GetHeader), or null when it isn't one.
        internal static SaveInfo? Parse(string path, DateTime written, Stream s)
        {
            var prefix = new byte[16];
            if (s.Read(prefix, 0, 16) < 12) return null;
            uint build = BitConverter.ToUInt32(prefix, 0);
            int size = BitConverter.ToInt32(prefix, 4);
            uint version = BitConverter.ToUInt32(prefix, 8);
            if (size <= 0 || size > 1 << 20) return null;
            s.Position = version >= 1 ? 16 : 12;
            var json = new byte[size];
            if (s.Read(json, 0, size) != size) return null;
            if (JsonNode.Parse(Encoding.UTF8.GetString(json)) is not JsonObject g) return null;
            int I(string k) => g[k] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
            string S(string k) => g[k] is JsonValue v && v.TryGetValue<string>(out var t) ? t : "";
            int major = I("saveMajorVersion"), minor = I("saveMinorVersion");
            // GetHeader: before 7.20 no dlcId; before 7.34 dlcIds is [dlcId].
            bool older(int a, int b) => major < a || major == a && minor < b;
            string dlcId = older(7, 20) ? "" : S("dlcId");
            var dlcIds = older(7, 34) ? new List<string> { dlcId }
                : g["dlcIds"] is JsonArray a ? a.Select(n => n is JsonValue v && v.TryGetValue<string>(out var t) ? t : "").ToList() : new List<string>();
            var picture = System.IO.Path.ChangeExtension(path, ".png");
            return new SaveInfo(path, written, build, S("baseName"), I("numberOfCycles"), I("numberOfDuplicants"), g["isAutoSave"] is JsonValue au && au.TryGetValue<bool>(out var auto) && auto,
                major, minor, dlcIds, File.Exists(picture) ? picture : null);
        }

        /// The DLC this copy has active: installed (its folder; the platform's ownership is not
        /// asked here) and not turned off on the main menu (kplayerprefs.yaml's ID.ENABLED).
        public static HashSet<string> ActiveDlc(string dataDir, string gameSettings)
        {
            var active = new HashSet<string>();
            string prefs = "";
            try { var p = Path.Combine(gameSettings, "kplayerprefs.yaml"); if (File.Exists(p)) prefs = File.ReadAllText(p); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            foreach (var (id, folder) in Folders)
            {
                if (!Directory.Exists(Path.Combine(dataDir, "StreamingAssets", "dlc", folder))) continue;
                var m = System.Text.RegularExpressions.Regex.Match(prefs, @"(?m)^\s+" + id + @"\.ENABLED:\s*(-?\d+)");
                if (m.Success && m.Groups[1].Value != "1") continue;
                active.Add(id);
            }
            return active;
        }

        /// The save's DLC fits the active ones (SaveGame.GameInfo.IsCompatableWithCurrentDlcConfiguration):
        /// every DLC it names is active (or it names an unknown one: no), and it isn't a base-game
        /// save while Spaced Out is on.
        public static bool Fits(SaveInfo s, HashSet<string> active)
        {
            foreach (var id in s.DlcIds)
                if (id.Length > 0 && (!Folders.ContainsKey(id) || !active.Contains(id))) return false;
            return s.SpacedOut || !active.Contains("EXPANSION1_ID");
        }

        /// Why the game wouldn't load it now (null: it would): Resume's checks.
        public static string? CantLoad(SaveInfo s, HashSet<string> active, uint gameBuild)
        {
            if (s.Major < 7) return LauncherText.T("SAVE_OLDER");
            if (gameBuild > 0 && s.Build > gameBuild) return LauncherText.T("SAVE_NEWER");
            if (!Fits(s, active))
                return s.DlcIds.Any(id => id.Length > 0 && !active.Contains(id)) ? LauncherText.T("SAVE_NEEDS_DLC") : LauncherText.T("SAVE_BASE_GAME");
            return null;
        }

        /// The save the main menu's Resume loads, or null (no button there).
        public static SaveInfo? Continue(IEnumerable<SaveInfo> newestFirst, HashSet<string> active, uint gameBuild)
        {
            var latest = newestFirst.FirstOrDefault(s => s.Major >= 7 && Fits(s, active));
            return latest != null && CantLoad(latest, active, gameBuild) == null && latest.Major == 7 ? latest : null;
        }

        /// The colonies as the Load screen groups them: by colony folder (the save's folder, an
        /// autosave's its parent), each with its saves newest first.
        public static List<(string Folder, List<SaveInfo> Saves)> Colonies(IEnumerable<SaveInfo> newestFirst)
        {
            static string ColonyOf(string path)
            {
                var dir = Path.GetDirectoryName(path) ?? "";
                return Path.GetFileName(dir) == "auto_save" ? Path.GetDirectoryName(dir) ?? dir : dir;
            }
            return newestFirst.GroupBy(s => ColonyOf(s.Path)).Select(g => (g.Key, g.ToList())).ToList();
        }
    }
}
