#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using OniMoono.Host.Launch;

namespace OniMoono.Host.Launcher
{
    /// Workshop mods with files missing (docs/LAUNCHER.md, "Files may be missing"): Steam's
    /// "Verify integrity" doesn't cover Workshop items and keeps no per-file hashes, so this
    /// compares what is on disk with what Steam recorded, without the network:
    ///
    /// - Steam's install (`steamapps/workshop/content/457140/ID`) against
    ///   `appworkshop_457140.acf`'s WorkshopItemsInstalled `size`. That is the sum of the item's
    ///   file sizes, uncompressed, to the byte: a legacy item (`ugchandle`, manifest -1; every ONI
    ///   mod) holds one zip, `UGCHANDLE_legacy.bin`, of that size; a SteamPipe item (a manifest)
    ///   a folder of files that add up to it. Checked on 72 items on two machines, all exact.
    ///   A legacy file of another size that still opens as a whole zip is another upload (the
    ///   launcher's direct update replaces it, ModUpdates), not a damaged one.
    /// - The game's copy (`mods/Steam/ID`, which the game unpacks from Steam's install whole,
    ///   KMod.Mod.Install) against Steam's install, when mods.json's `label.version` says it was
    ///   made from the upload Steam has: every file of Steam's there, a DLL at its size. Files a
    ///   mod writes (its config) may differ in size and extra files are fine.
    /// - Structure: a copy that is missing or empty, Steam's folder missing or empty.
    ///
    /// Read only. One line per suspect mod goes to the log (Player.log). Plain .NET.
    internal static class WorkshopFiles
    {
        public const string StateFile = "appworkshop_457140.acf";
        const long MostState = 16 << 20;
        /// The names a line lists of the missing files.
        const int Named = 3;

        /// An item as appworkshop_457140.acf records it: the bytes on disk, the upload's time,
        /// its manifest ("-1" for a legacy item) and a legacy item's file handle (0 for others).
        public sealed record Installed(ulong Id, long Size, uint Updated, string? Manifest, ulong Handle)
        {
            public bool Legacy => Handle != 0 || Manifest == "-1";
            /// A legacy item's file name, as Steam names it.
            public string LegacyFile => Handle.ToString(CultureInfo.InvariantCulture) + "_legacy.bin";
        }

        /// One suspect mod: its ID, its title and why.
        public sealed record Suspect(ulong Id, string Title, string Why)
        {
            public string Line => $"mods: {Title} (Workshop {Id.ToString(CultureInfo.InvariantCulture)}): files may be missing: {Why}";
        }

        /// The Workshop folder of the library holding the game (LIBRARY/steamapps/workshop), or
        /// with ONI_MOONO_STEAM_ROOTS (test runs) the first made-up Steam's; null when not found.
        public static string? Folder(string gameDir, Func<string, string?> env)
        {
            // (SteamLibrary.RootsVariable, and SteamItem.LibraryOf's rule: kept apart for the tests.)
            string? library = env("ONI_MOONO_STEAM_ROOTS") is { Length: > 0 } test
                ? test.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()
                : LibraryOf(gameDir);
            if (library == null) return null;
            var folder = Path.Combine(library, "steamapps", "workshop");
            return File.Exists(Path.Combine(folder, StateFile)) ? folder : null;
        }

        /// The library a game folder is in (LIBRARY/steamapps/common/FOLDER), or null.
        static string? LibraryOf(string gameDir)
        {
            try
            {
                var common = Path.GetDirectoryName(Path.GetFullPath(gameDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var steamapps = Path.GetDirectoryName(common);
                if (!string.Equals(Path.GetFileName(common), "common", StringComparison.OrdinalIgnoreCase)) return null;
                if (!string.Equals(Path.GetFileName(steamapps), "steamapps", StringComparison.OrdinalIgnoreCase)) return null;
                return Path.GetDirectoryName(steamapps);
            }
            catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return null; }
        }

        /// appworkshop_457140.acf's WorkshopItemsInstalled; empty when it can't be read (or is
        /// larger than 16 MB).
        public static Dictionary<ulong, Installed> ReadState(string workshopFolder)
        {
            try
            {
                using var f = File.OpenRead(Path.Combine(workshopFolder, StateFile));
                if (f.Length > MostState) return new();
                using var r = new StreamReader(f, System.Text.Encoding.UTF8);
                return ParseState(r.ReadToEnd());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); }
        }

        public static Dictionary<ulong, Installed> ParseState(string text)
        {
            var found = new Dictionary<ulong, Installed>();
            var items = Vdf.Parse(text).Path("AppWorkshop", "WorkshopItemsInstalled");
            if (items == null) return found;
            foreach (var (key, _, block) in items.Entries)
            {
                if (block == null || !ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) continue;
                if (!long.TryParse(block.Value("size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size)) continue;
                uint.TryParse(block.Value("timeupdated"), NumberStyles.None, CultureInfo.InvariantCulture, out var updated);
                // (Steam writes the handle signed: the file's name is the unsigned value.)
                ulong handle = 0;
                if (block.Value("ugchandle") is { } h)
                {
                    if (long.TryParse(h, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var signed)) handle = unchecked((ulong)signed);
                    else ulong.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out handle);
                }
                found[id] = new Installed(id, size, updated, block.Value("manifest"), handle);
            }
            return found;
        }

        /// Steam's install of an item, by what Steam recorded: null when it looks whole, else why
        /// not. `zipOfUpload`: for a legacy item, whether its zip is the upload Steam recorded
        /// (its size Steam's), so the game's copy can be compared with it.
        public static string? SteamProblem(Installed item, string folder, out bool zipOfUpload)
        {
            zipOfUpload = false;
            if (!Directory.Exists(folder)) return "Steam's folder of it is missing";
            var files = Files(folder);
            if (files.Count == 0) return "Steam's folder of it is empty";
            if (item.Legacy)
            {
                var file = Path.Combine(folder, item.LegacyFile);
                if (!File.Exists(file)) file = files.FirstOrDefault(f => f.EndsWith("_legacy.bin", StringComparison.OrdinalIgnoreCase)) is { } any ? Path.Combine(folder, any) : "";
                if (file.Length == 0) return "Steam's file of it is missing";
                long size = new FileInfo(file).Length;
                if (size == item.Size)
                {
                    zipOfUpload = true;
                    return null;
                }
                // Another upload in its place (the launcher's direct update) opens as a whole zip;
                // a cut one doesn't (its directory is at the end).
                return OpensAsZip(file) ? null : $"Steam's file of it is {size} bytes, not the {item.Size} Steam recorded, and not a whole zip";
            }
            long total = files.Sum(f => Length(Path.Combine(folder, f)));
            return total < item.Size ? $"Steam's folder of it holds {total} bytes of the {item.Size} Steam recorded" : null;
        }

        /// The game's copy of an item against Steam's install it was made from (the zip of a
        /// legacy item, else the folder): null when every file of Steam's is there (a DLL at its
        /// size), else why not. `steam` null: only the copy's structure is checked.
        public static string? CopyProblem(string copy, string? steam)
        {
            if (!Directory.Exists(copy)) return "the game's copy of it is missing";
            var have = Files(copy);
            if (have.Count == 0) return "the game's copy of it is empty";
            if (steam == null) return null;
            List<(string Name, long Size)> expected;
            try { expected = Contents(steam); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
            var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var sizes = new Dictionary<string, long>(comparer);
            foreach (var name in have) sizes[name] = -1;
            var missing = new List<string>();
            foreach (var (name, size) in expected)
            {
                if (!sizes.ContainsKey(name)) { missing.Add(name); continue; }
                // (A mod rewrites its own config and templates; never its code.)
                if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && Length(Path.Combine(copy, name)) != size) missing.Add(name);
            }
            if (missing.Count == 0) return null;
            var names = string.Join(", ", missing.Take(Named)) + (missing.Count > Named ? ", …" : "");
            return $"the game's copy of it lacks {missing.Count} of Steam's {expected.Count} files or has them cut ({names})";
        }

        /// The launcher's record of the uploads it installed (mods-installed.json): each mod's time.
        public static Dictionary<ulong, uint> Recorded(string persistentDataPath) =>
            OniMoono.Mods.ModRecords.Read(OniMoono.Mods.ModRecords.PathIn(persistentDataPath)).ToDictionary(p => p.Key, p => p.Value.Updated);

        /// The game's start (outside the sandbox, whose launcher logs its own check): the mods
        /// checked off the main thread, a line each to `log`. Never throws.
        public static void LogInBackground(string gameDir, string gameSettings, string persistentDataPath, Action<string> log)
        {
            if (Folder(gameDir, Environment.GetEnvironmentVariable) is not { } workshop) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    foreach (var s in Check(gameSettings, workshop, Recorded(persistentDataPath))) log(s.Line);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { log($"mods: the Workshop mods' files not checked: {e.Message}"); }
            });
        }

        /// Every installed Workshop mod of mods.json (but Moono's own item and `skip`'s) checked.
        /// `records`: the upload time the launcher last installed for each (mods-installed.json),
        /// for a legacy file the launcher replaced with another upload.
        public static List<Suspect> Check(string gameSettings, string workshopFolder, IReadOnlyDictionary<ulong, uint>? records = null, Func<ulong, bool>? skip = null)
        {
            var found = new List<Suspect>();
            var file = ModsFile.Read(ModsFile.PathIn(gameSettings), out _);
            if (file == null) return found;
            var state = ReadState(workshopFolder);
            foreach (var e in file.Entries)
            {
                // Installed (1) Workshop mods only: the game handles the rest at its start.
                if (e.Platform != ModsFile.Steam || e.Status != 1 || !ulong.TryParse(e.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) continue;
                if (skip?.Invoke(id) == true || !state.TryGetValue(id, out var item)) continue;
                if (CheckOne(gameSettings, workshopFolder, item, e.Version, records?.GetValueOrDefault(id)) is { } why)
                    found.Add(new Suspect(id, e.Title.Length > 0 ? RichText.Strip(e.Title) : e.Id, why));
            }
            return found;
        }

        /// One mod: Steam's install, then the game's copy (compared with Steam's when its
        /// `label.version` is the upload Steam's install is of). Moono's own item is no mod.
        public static string? CheckOne(string gameSettings, string workshopFolder, Installed item, long labelVersion, uint? recorded)
        {
            string id = item.Id.ToString(CultureInfo.InvariantCulture);
            var steam = ItemFolder(workshopFolder, item.Id);
            var copy = Path.Combine(gameSettings, "mods", "Steam", id);
            if (OniMoono.GameTweaks.MoonoItemMarker.IsMoonoItem(steam) || OniMoono.GameTweaks.MoonoItemMarker.IsMoonoItem(copy)) return null;
            try
            {
                if (SteamProblem(item, steam, out bool zipOfUpload) is { } why) return why;
                // Which upload Steam's install holds: Steam's recorded one, or for a legacy file
                // of another size the one the launcher put there.
                uint? upload = !item.Legacy || zipOfUpload ? item.Updated : recorded;
                string? source = upload is { } u && u != 0 && u == labelVersion
                    ? item.Legacy ? LegacyZip(item, steam) : steam
                    : null;
                return CopyProblem(copy, source);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        /// Steam's install folder of an item.
        public static string ItemFolder(string workshopFolder, ulong id) => Path.Combine(workshopFolder, "content", "457140", id.ToString(CultureInfo.InvariantCulture));

        static string? LegacyZip(Installed item, string folder)
        {
            var file = Path.Combine(folder, item.LegacyFile);
            if (File.Exists(file)) return file;
            return Directory.EnumerateFiles(folder, "*_legacy.bin").FirstOrDefault();
        }

        /// A source's files and sizes: a zip's entries (their `\` made `/`, named as the game
        /// unpacks them; folders left out), or a folder's files.
        static List<(string Name, long Size)> Contents(string source)
        {
            if (File.Exists(source))
            {
                using var zip = ModArchive.OpenZip(source);
                return zip.Entries.Where(z => !z.FullName.EndsWith('/') && !z.FullName.EndsWith('\\'))
                    .Select(z => (Normal(z.FullName), z.Length)).ToList();
            }
            return Files(source).Select(f => (f, Length(Path.Combine(source, f)))).ToList();
        }

        static string Normal(string name) => name.Replace('\\', '/').TrimStart('/');

        /// A folder's files, as paths relative to it with `/`.
        static List<string> Files(string folder) =>
            Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
                .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).ToList();

        static long Length(string path)
        {
            try { return new FileInfo(path).Length; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return -1; }
        }

        static bool OpensAsZip(string path)
        {
            try
            {
                using var zip = ZipFile.OpenRead(path);
                return zip.Entries.Count > 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
        }
    }
}
