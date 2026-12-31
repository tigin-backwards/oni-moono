#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Sandbox
{
    /// What the mods folder (Documents\Klei\OxygenNotIncluded\mods) runs, as the launcher records
    /// it at each sandboxed start and end (docs/SANDBOX.md, "Mods written in the sandbox"). The
    /// folder is shared with the original game and with Moono outside the sandbox, so a mod in
    /// the sandbox can plant, change or remove a program there, put a junction or link in it, or
    /// enable a mod in mods.json, that runs without the sandbox later. The launcher lists such
    /// changes in the question before a looser level. The record is kept beside the policy, where
    /// the sandbox has no grant. Recording reads at most the first MostHashed bytes of each
    /// program, and none of a cloud file that is online-only (it would download it). Plain .NET.
    internal sealed class ModsManifest
    {
        /// A program file as recorded: its size, the SHA-256 (hex) of its first MostHashed bytes
        /// ("" for an online-only cloud file, not read), its file ID (0 where unknown), its last
        /// write time (UTC ticks) and its update sequence number in the volume's change journal
        /// (NTFS; 0 where unknown), which changes with every write and, unlike the write and
        /// change times, can't be set back.
        public readonly record struct Entry(long Size, string Hash, ulong Id, long Written, long Usn = 0);

        /// The program files, by their paths relative to the mods folder.
        public readonly Dictionary<string, Entry> Programs = new(StringComparer.OrdinalIgnoreCase);
        /// Junctions, symbolic links and other reparse points (not followed): their targets.
        public readonly Dictionary<string, string> Links = new(StringComparer.OrdinalIgnoreCase);
        /// The mods mods.json enables: "PLATFORM:ID" → its title (both cleaned, Clean).
        public readonly Dictionary<string, string> Enabled = new(StringComparer.Ordinal);
        /// More entries than MostEntries or MostPrograms, or a folder that could not be read:
        /// not all recorded.
        public bool Partial;
        public DateTime Taken;

        public const int MostPrograms = 20_000, MostEntries = 200_000;
        public const long MostHashed = 16 << 20;
        const long MostModsJson = 16 << 20;
        /// FILE_ATTRIBUTE_OFFLINE, RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS: a cloud file whose data
        /// is not on this computer (OneDrive's online-only files).
        const FileAttributes OnlineOnly = (FileAttributes)0x1000 | (FileAttributes)0x40000 | (FileAttributes)0x400000;

        public static string PathIn(string localAppData) => Path.Combine(SandboxPolicy.FolderIn(localAppData), "mods-manifest.json");

        /// The changes sandboxed runs made (Changes, one line each), kept until the player says
        /// yes to a looser level: each run's are added, none is lost to the next run's record.
        public static string PendingPathIn(string localAppData) => Path.Combine(SandboxPolicy.FolderIn(localAppData), "mods-pending.json");

        public const int MostPending = 1000;

        /// The part of a question that lowers the sandbox's level on what sandboxed runs changed and
        /// will run without it: the pending changes, those since the last sandboxed start (the
        /// record in `localAppData` against `modsFolder` now; `workshopFile` as for Changes), and
        /// the game's Workshop subscriptions (SandboxSubscriptions); "" when none, each logged to
        /// `log`. Every platform's launcher.
        public static string Question(string localAppData, string modsFolder, Func<string, string?> workshopFile, List<string> log)
        {
            var changes = ReadPending(PendingPathIn(localAppData));
            foreach (var change in changes) log.Add($"sandbox: during an earlier sandboxed run, the mods folder: {change}");
            var (start, _) = Read(PathIn(localAppData));
            if (start != null)
                foreach (var change in Changes(start, Take(modsFolder, DateTime.UtcNow), workshopFile))
                {
                    if (changes.Contains(change)) continue;
                    changes.Add(change);
                    log.Add($"sandbox: since the last start in the sandbox ({start.Taken:u}), the mods folder: {change}");
                }
            var subscribed = SandboxSubscriptions.Lines(SandboxSubscriptions.Read(SandboxSubscriptions.PathIn(localAppData))).ToList();
            foreach (var line in subscribed) log.Add("sandbox: " + line);
            changes.AddRange(subscribed);
            if (changes.Count == 0) return "";
            return "\n\n――――――――\n\nIn sandboxed runs, these programs, links and mods changed in the game's mods folder (not by Steam's Workshop), "
                   + "or the game subscribed to them. They will run without the sandbox:" + Describe(changes);
        }

        /// The player said yes to lowering the level after the question listed what sandboxed runs
        /// changed (Question): the pending changes and subscriptions are not listed again. Lines
        /// for the log when a record could not be removed.
        public static List<string> Seen(string localAppData)
        {
            var lines = new List<string>();
            foreach (var path in new[] { SandboxSubscriptions.PathIn(localAppData), PendingPathIn(localAppData) })
            {
                try { File.Delete(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { lines.Add($"sandbox: {path} could not be removed: {e.Message}"); }
            }
            return lines;
        }

        /// The pending changes, oldest first (none when there is no file or it is damaged).
        public static List<string> ReadPending(string path)
        {
            try
            {
                if (!File.Exists(path)) return [];
                return (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))?["changes"] as JsonArray ?? [])
                    .Select(n => n is JsonValue v && v.TryGetValue<string>(out var line) ? line : null).OfType<string>().ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                return [];
            }
        }

        /// `changes` added to the pending ones (once each; the newest MostPending kept).
        public static void AddPending(string path, IEnumerable<string> changes)
        {
            var all = ReadPending(path);
            foreach (var line in changes) if (!all.Contains(line)) all.Add(line);
            if (all.Count > MostPending) all.RemoveRange(0, all.Count - MostPending);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, new JsonObject { ["version"] = 1, ["changes"] = new JsonArray(all.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()) }
                .ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }

        /// The folder as it is now: its program files (ProgramFiles.IsProgram; on macOS also
        /// MacProfile.IsProgram: libraries, scripts, bundles' files, executables), its junctions and
        /// links (recorded, not followed), and mods.json's enabled mods.
        public static ModsManifest Take(string modsFolder, DateTime now)
        {
            var m = new ModsManifest { Taken = now };
            if (!Directory.Exists(modsFolder)) return m;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsFolder));
            var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = 0 };
            var folders = new Stack<DirectoryInfo>();
            folders.Push(new DirectoryInfo(root));
            int entries = 0;
            while (folders.Count > 0 && !m.Partial)
            {
                try
                {
                    foreach (var entry in folders.Pop().EnumerateFileSystemInfos("*", options))
                    {
                        if (++entries > MostEntries) { m.Partial = true; break; }
                        var rel = Path.GetRelativePath(root, entry.FullName);
                        var attributes = entry.Attributes;
                        if ((attributes & FileAttributes.ReparsePoint) != 0 && (attributes & OnlineOnly) == 0)
                        {
                            m.Links[rel] = LinkTarget(entry);
                            continue;
                        }
                        if (entry is DirectoryInfo folder) folders.Push(folder);
                        else if (ProgramFiles.IsProgram(entry.FullName) || OperatingSystem.IsMacOS() && MacProfile.IsProgram(entry.FullName))
                        {
                            if (m.Programs.Count >= MostPrograms) { m.Partial = true; break; }
                            if (Record((FileInfo)entry) is { } e) m.Programs[rel] = e;
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { m.Partial = true; }
            }
            foreach (var (key, title) in EnabledIn(Path.Combine(root, "mods.json"))) m.Enabled[key] = title;
            return m;
        }

        static string LinkTarget(FileSystemInfo entry)
        {
            try { return entry.LinkTarget is { } target ? Clean(target, 300) : "a reparse point"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "a reparse point"; }
        }

        /// One program file's entry; an online-only cloud file is not opened (its size and time
        /// only). Null when it can't be read.
        public static Entry? Record(FileInfo file)
        {
            try
            {
                if ((file.Attributes & OnlineOnly) != 0) return new Entry(file.Length, "", 0, file.LastWriteTimeUtc.Ticks);
                using var s = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 16];
                long left = MostHashed;
                int n;
                while (left > 0 && (n = s.Read(buffer, 0, (int)Math.Min(buffer.Length, left))) > 0)
                {
                    sha.AppendData(buffer, 0, n);
                    left -= n;
                }
                return new Entry(s.Length, Convert.ToHexString(sha.GetHashAndReset()), FileId(s.SafeFileHandle), file.LastWriteTimeUtc.Ticks, Usn(s.SafeFileHandle));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// A whole file's size and SHA-256 (hex), for the loader mod's check.
        public static (long Size, string Hash)? Hash(string file)
        {
            try
            {
                using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
                return (s.Length, Convert.ToHexString(SHA256.HashData(s)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        static ulong FileId(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
        {
            if (!OperatingSystem.IsWindows()) return 0;
            return GetFileInformationByHandle(handle, out var info) ? (ulong)info.IndexHigh << 32 | info.IndexLow : 0;
        }

        /// The file's USN (FSCTL_READ_FILE_USN_DATA), 0 where there is none (no change journal, not
        /// NTFS, not Windows).
        static unsafe long Usn(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
        {
            if (!OperatingSystem.IsWindows()) return 0;
            var record = stackalloc byte[512];
            if (!DeviceIoControl(handle, 0x000900eb, null, 0, record, 512, out _, 0)) return 0;
            ushort major = *(ushort*)(record + 4);
            return major == 2 ? *(long*)(record + 24) : major == 3 ? *(long*)(record + 40) : 0;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern unsafe bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle file, uint code, void* input, uint inputSize, void* output, uint outputSize, out uint returned, nint overlapped);

        /// BY_HANDLE_FILE_INFORMATION (Pack: its times are pairs of 32-bit halves).
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 4)]
        internal struct FileInformation
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out FileInformation info);

        /// The same program: the same size and, for both read, the same bytes (beyond MostHashed
        /// the same file ID, write time and USN too); with one online-only, the same write time
        /// and file ID (reading it in changes its USN).
        internal static bool Same(Entry a, Entry b)
        {
            if (a.Size != b.Size) return false;
            bool idsDiffer = a.Id != 0 && b.Id != 0 && a.Id != b.Id;
            bool usnsDiffer = a.Usn != 0 && b.Usn != 0 && a.Usn != b.Usn;
            if (a.Hash.Length > 0 && b.Hash.Length > 0)
                return a.Hash == b.Hash && (a.Size <= MostHashed || !idsDiffer && !usnsDiffer && a.Written == b.Written);
            return !idsDiffer && a.Written == b.Written;
        }

        /// Text from a mod or a path for the question: no control, format (bidirectional
        /// overrides) or line and paragraph separator characters (U+2028, U+2029), at most
        /// `most` characters.
        public static string Clean(string text, int most = 80)
        {
            var b = new StringBuilder(Math.Min(text.Length, most + 1));
            foreach (var ch in text)
                b.Append(char.GetUnicodeCategory(ch) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                    or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator ? ' ' : ch);
            var clean = b.ToString().Trim();
            return clean.Length <= most ? clean : clean[..(char.IsHighSurrogate(clean[most - 1]) ? most - 1 : most)] + "…";
        }

        /// mods.json's enabled mods (KMod.Manager's file: `mods`, each with its `label`'s
        /// `distribution_platform`, `id` and `title`, and `enabledForDlc` or the older `enabled`).
        public static List<(string Key, string Title)> EnabledIn(string modsJson)
        {
            var found = new List<(string, string)>();
            try
            {
                var info = new FileInfo(modsJson);
                if (!info.Exists || info.Length > MostModsJson) return found;
                if (JsonNode.Parse(File.ReadAllText(modsJson, Encoding.UTF8)) is not JsonObject root || root["mods"] is not JsonArray mods) return found;
                foreach (var mod in mods.OfType<JsonObject>())
                {
                    bool enabled = mod["enabledForDlc"] is JsonArray dlcs ? dlcs.Count > 0 : mod["enabled"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
                    if (!enabled || mod["label"] is not JsonObject label) continue;
                    var id = Clean(Text(label["id"]));
                    if (id.Length == 0) continue;
                    found.Add(($"{Clean(Text(label["distribution_platform"]), 8)}:{id}", Clean(Text(label["title"]))));
                }
            }
            // (ArgumentException: a key twice in one object, found when the object is first read.)
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
            return found;
        }

        static string Text(JsonNode? node) => node is JsonValue v ? v.ToString() : "";

        public JsonObject ToJson()
        {
            var programs = new JsonObject();
            foreach (var (path, e) in Programs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                programs[path] = new JsonObject { ["size"] = e.Size, ["sha256"] = e.Hash, ["fileId"] = e.Id, ["written"] = e.Written, ["usn"] = e.Usn };
            var links = new JsonObject();
            foreach (var (path, target) in Links.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)) links[path] = target;
            var enabled = new JsonObject();
            foreach (var (key, title) in Enabled.OrderBy(p => p.Key, StringComparer.Ordinal)) enabled[key] = title;
            return new JsonObject { ["taken"] = Taken.ToString("o"), ["partial"] = Partial, ["programs"] = programs, ["links"] = links, ["enabled"] = enabled };
        }

        public static ModsManifest? FromJson(JsonNode? node)
        {
            if (node is not JsonObject o || o["programs"] is not JsonObject programs) return null;
            var m = new ModsManifest { Partial = o["partial"]?.GetValue<bool>() ?? false };
            if (DateTime.TryParse(Text(o["taken"]), null, System.Globalization.DateTimeStyles.RoundtripKind, out var taken)) m.Taken = taken;
            foreach (var (path, value) in programs)
                if (value is JsonObject p && p["sha256"] is JsonValue h && p["size"] is JsonValue s)
                    m.Programs[path] = new Entry(s.GetValue<long>(), h.GetValue<string>(), p["fileId"]?.GetValue<ulong>() ?? 0, p["written"]?.GetValue<long>() ?? 0, p["usn"]?.GetValue<long>() ?? 0);
            if (o["links"] is JsonObject links)
                foreach (var (path, target) in links) m.Links[path] = Text(target);
            if (o["enabled"] is JsonObject enabled)
                foreach (var (key, title) in enabled) m.Enabled[key] = Text(title);
            return m;
        }

        /// The record's two manifests: the last sandboxed start's and that run's end (null when
        /// none, or the file is damaged).
        public static (ModsManifest? Start, ModsManifest? End) Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return (null, null);
                var root = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8));
                return (FromJson(root?["start"]), FromJson(root?["end"]));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                return (null, null);
            }
        }

        public static void Write(string path, ModsManifest start, ModsManifest? end)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var root = new JsonObject { ["version"] = 2, ["start"] = start.ToJson() };
            if (end != null) root["end"] = end.ToJson();
            var temp = path + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }

        /// What changed from `before` to `now` that runs outside the sandbox: program files added,
        /// changed or removed, junctions and links added, changed or removed, and mods enabled. A
        /// file in a Workshop item's copy (`Steam\ID\...`) the same as Steam's own download of it
        /// (`workshopFile` gives its path in steamapps\workshop\content\457140, or null), or
        /// removed where Steam's download has none, is the original game's update of the copy,
        /// not listed. One line each, the path relative to the mods folder.
        public static List<string> Changes(ModsManifest before, ModsManifest now, Func<string, string?> workshopFile)
        {
            var changes = new List<string>();
            foreach (var (path, entry) in now.Programs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (before.Programs.TryGetValue(path, out var was) && Same(was, entry)) continue;
                if (IsWorkshopUpdate(path, entry, workshopFile)) continue;
                changes.Add((before.Programs.ContainsKey(path) ? "changed: " : "added: ") + path);
            }
            if (!now.Partial)
                foreach (var path in before.Programs.Keys.Where(p => !now.Programs.ContainsKey(p)).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    if (!IsWorkshopRemoval(path, workshopFile)) changes.Add("removed: " + path);
            foreach (var (path, target) in now.Links.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                if (!before.Links.TryGetValue(path, out var was) || was != target)
                    changes.Add($"{(before.Links.ContainsKey(path) ? "link changed" : "link added")}: {path} → {target}");
            if (!now.Partial)
                foreach (var path in before.Links.Keys.Where(p => !now.Links.ContainsKey(p)).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    changes.Add("link removed: " + path);
            foreach (var (key, title) in now.Enabled.OrderBy(p => p.Key, StringComparer.Ordinal))
                if (!before.Enabled.ContainsKey(key)) changes.Add($"enabled: {(title.Length > 0 ? title + " " : "")}({key})");
            return changes;
        }

        /// `Steam\ID\REST`: item ID and REST, or null.
        static (string Id, string File)? InWorkshopCopy(string path)
        {
            var parts = path.Split(Path.DirectorySeparatorChar, 3);
            if (parts.Length < 3 || !parts[0].Equals("Steam", StringComparison.OrdinalIgnoreCase) || parts[1].Length == 0 || !parts[1].All(char.IsAsciiDigit))
                return null;
            return (parts[1], parts[2]);
        }

        /// `Steam\ID\REST` whose file in Steam's download of item ID has the same bytes.
        static bool IsWorkshopUpdate(string path, Entry entry, Func<string, string?> workshopFile) =>
            entry.Hash.Length > 0 && InWorkshopCopy(path) is { } at && workshopFile(Path.Combine(at.Id, at.File)) is { } steamFile
            && Record(new FileInfo(steamFile)) is { } steam && steam.Hash == entry.Hash && steam.Size == entry.Size;

        /// `Steam\ID\REST` gone where Steam's download of item ID is there without it.
        static bool IsWorkshopRemoval(string path, Func<string, string?> workshopFile) =>
            InWorkshopCopy(path) is { } at && workshopFile(at.Id) is { } item && Directory.Exists(item) && workshopFile(Path.Combine(at.Id, at.File)) is { } steamFile && !File.Exists(steamFile);

        /// The question's part on the changes: none, or up to `most` of them listed, each cleaned
        /// (Clean) and at most 160 characters.
        public static string Describe(IReadOnlyList<string> changes, int most = 12)
        {
            if (changes.Count == 0) return "";
            var lines = new StringBuilder();
            foreach (var c in changes.Take(most)) lines.Append("\n  ").Append(Clean(c, 160));
            if (changes.Count > most) lines.Append($"\n  …and {changes.Count - most} more (Player.log lists them all)");
            return lines.ToString();
        }
    }

    /// The Workshop items the game subscribed to during sandboxed runs (the Steam broker allows
    /// it, at most 10 a minute), kept beside the policy until the player said yes to a looser
    /// level, whose question lists them: a subscribed item lands in the mods folder and runs
    /// without the sandbox once enabled. Plain .NET.
    internal static class SandboxSubscriptions
    {
        public const int Most = 200;

        public static string PathIn(string localAppData) => Path.Combine(SandboxPolicy.FolderIn(localAppData), "subscriptions.json");

        /// The items listed, oldest first (none when there is no file or it is damaged).
        public static List<ulong> Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return [];
                return (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))?["items"] as JsonArray ?? [])
                    .Select(n => n is JsonValue v && v.TryGetValue<ulong>(out var id) ? id : 0).Where(id => id != 0).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                return [];
            }
        }

        /// `items` added (once each; the newest Most kept).
        public static void Add(string path, IEnumerable<ulong> items)
        {
            var all = Read(path);
            foreach (var id in items) if (!all.Contains(id)) all.Add(id);
            if (all.Count > Most) all.RemoveRange(0, all.Count - Most);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, new JsonObject { ["version"] = 1, ["items"] = new JsonArray(all.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) }
                .ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }

        /// The question's lines for them.
        public static IEnumerable<string> Lines(IEnumerable<ulong> items) => items.Select(id => $"subscribed during sandboxed runs: Workshop item {id}");
    }

    /// Moono's own Workshop item in the mods folder (the original game's copy, `mods\Steam\ID`,
    /// which the loader mod runs from in the original game): its MoonoLoader.dll compared with
    /// Steam's download of the same item version and put back when it differs, as a mod in the
    /// sandbox could have changed it.
    internal static class LoaderCopy
    {
        public const string Loader = "MoonoLoader.dll";

        /// Lines for the log: each copy checked, restored or left. A copy of another item version
        /// than Steam's is the original game's to refresh, and left when its loader is as
        /// `recorded` (the last sandboxed start's manifest) has it; changed since, it is
        /// restored too.
        public static List<string> Check(string modsFolder, string? workshopContent, ModsManifest? recorded = null)
        {
            var lines = new List<string>();
            var steamCopies = Path.Combine(modsFolder, "Steam");
            if (workshopContent == null || !Directory.Exists(steamCopies)) return lines;
            var gameFolder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsFolder)))!;
            try
            {
                foreach (var copy in Directory.EnumerateDirectories(steamCopies))
                {
                    var id = Path.GetFileName(copy);
                    var steam = Path.Combine(workshopContent, id);
                    if (!OniMoono.GameTweaks.MoonoItemMarker.IsMoonoItem(steam)) continue;
                    var ours = Path.Combine(copy, Loader);
                    var theirs = Path.Combine(steam, Loader);
                    if (!File.Exists(theirs)) continue;
                    var have = File.Exists(ours) ? ModsManifest.Hash(ours) : null;
                    var want = ModsManifest.Hash(theirs);
                    if (want == null || have?.Hash == want.Value.Hash) continue;
                    // Only the same item version: an older copy is the original game's to refresh.
                    bool asRecorded = have != null && recorded != null
                        && recorded.Programs.TryGetValue(Path.Combine("Steam", id, Loader), out var was) && was.Hash == have.Value.Hash;
                    if (!SameFile(Path.Combine(copy, "moono.json"), Path.Combine(steam, "moono.json")) && (recorded == null || asRecorded))
                    {
                        lines.Add($"sandbox: the game's copy of Moono's Workshop item ({copy}) is not Steam's version; its {Loader} is left for the original game to refresh");
                        continue;
                    }
                    // No junction or link from the game's folder down to the copy (mods, mods/Steam,
                    // the item's folder, the loader): the game could have made one, and the copy is
                    // written through it.
                    if (GrantedPaths.Check(Path.GetFullPath(ours), [gameFolder]) is { Full: null, Why: var why })
                    {
                        lines.Add($"sandbox: {ours} differs from Steam's copy; not restored: {why}");
                        continue;
                    }
                    File.Copy(theirs, ours, overwrite: true);
                    lines.Add($"sandbox: {ours} differed from Steam's copy ({(have == null ? "missing" : "changed")}); restored from {theirs}");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                lines.Add($"sandbox: the loader mod's copy could not be checked: {e.Message}");
            }
            return lines;
        }

        static bool SameFile(string a, string b) =>
            File.Exists(a) && File.Exists(b) && ModsManifest.Hash(a) is { } x && ModsManifest.Hash(b) is { } y && x.Hash == y.Hash;
    }
}
