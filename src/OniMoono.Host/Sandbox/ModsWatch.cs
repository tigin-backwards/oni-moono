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
    /// the sandbox can plant or change a program there, or enable a mod in mods.json, that runs
    /// without the sandbox later. The launcher lists such changes in the question before a looser
    /// level. The record is kept beside the policy, where the sandbox has no grant. Plain .NET.
    internal sealed class ModsManifest
    {
        /// A program file's size and SHA-256 (hex), by its path relative to the mods folder.
        public readonly Dictionary<string, (long Size, string Hash)> Programs = new(StringComparer.OrdinalIgnoreCase);
        /// The mods mods.json enables: "PLATFORM:ID" → its title.
        public readonly Dictionary<string, string> Enabled = new(StringComparer.Ordinal);
        /// More program files than MostPrograms: not all recorded.
        public bool Partial;
        public DateTime Taken;

        public const int MostPrograms = 20_000;
        const long MostModsJson = 16 << 20;

        public static string PathIn(string localAppData) => Path.Combine(SandboxPolicy.FolderIn(localAppData), "mods-manifest.json");

        /// The folder as it is now: its program files (ProgramFiles.IsProgram, none through a
        /// junction or link) and mods.json's enabled mods.
        public static ModsManifest Take(string modsFolder, DateTime now)
        {
            var m = new ModsManifest { Taken = now };
            if (!Directory.Exists(modsFolder)) return m;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsFolder));
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*", options))
                {
                    if (!ProgramFiles.IsProgram(file)) continue;
                    if (m.Programs.Count >= MostPrograms) { m.Partial = true; break; }
                    if (Hash(file) is { } h) m.Programs[Path.GetRelativePath(root, file)] = h;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { m.Partial = true; }
            foreach (var (key, title) in EnabledIn(Path.Combine(root, "mods.json"))) m.Enabled[key] = title;
            return m;
        }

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

        /// mods.json's enabled mods (KMod.Manager's file: `mods`, each with its `label`'s
        /// `distribution_platform`, `id` and `title`, and `enabledForDlc` or the older `enabled`).
        public static IEnumerable<(string Key, string Title)> EnabledIn(string modsJson)
        {
            JsonNode? root;
            try
            {
                var info = new FileInfo(modsJson);
                if (!info.Exists || info.Length > MostModsJson) yield break;
                root = JsonNode.Parse(File.ReadAllText(modsJson, Encoding.UTF8));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { yield break; }
            if (root?["mods"] is not JsonArray mods) yield break;
            foreach (var mod in mods.OfType<JsonObject>())
            {
                bool enabled = mod["enabledForDlc"] is JsonArray dlcs ? dlcs.Count > 0 : mod["enabled"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
                if (!enabled || mod["label"] is not JsonObject label) continue;
                var id = Text(label["id"]);
                if (id.Length == 0) continue;
                yield return ($"{Text(label["distribution_platform"])}:{id}", Text(label["title"]));
            }
        }

        static string Text(JsonNode? node) => node is JsonValue v ? v.ToString() : "";

        public JsonObject ToJson()
        {
            var programs = new JsonObject();
            foreach (var (path, (size, hash)) in Programs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                programs[path] = new JsonObject { ["size"] = size, ["sha256"] = hash };
            var enabled = new JsonObject();
            foreach (var (key, title) in Enabled.OrderBy(p => p.Key, StringComparer.Ordinal)) enabled[key] = title;
            return new JsonObject { ["taken"] = Taken.ToString("o"), ["partial"] = Partial, ["programs"] = programs, ["enabled"] = enabled };
        }

        public static ModsManifest? FromJson(JsonNode? node)
        {
            if (node is not JsonObject o || o["programs"] is not JsonObject programs) return null;
            var m = new ModsManifest { Partial = o["partial"]?.GetValue<bool>() ?? false };
            if (DateTime.TryParse(Text(o["taken"]), null, System.Globalization.DateTimeStyles.RoundtripKind, out var taken)) m.Taken = taken;
            foreach (var (path, value) in programs)
                if (value is JsonObject p && p["sha256"] is JsonValue h && p["size"] is JsonValue s)
                    m.Programs[path] = (s.GetValue<long>(), h.GetValue<string>());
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
            var root = new JsonObject { ["version"] = 1, ["start"] = start.ToJson() };
            if (end != null) root["end"] = end.ToJson();
            var temp = path + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }

        /// What changed from `before` to `now` that runs outside the sandbox: program files added
        /// or changed, and mods enabled. A file in a Workshop item's copy (`Steam\ID\...`) the
        /// same as Steam's own download of it (`workshopFile` gives its path in
        /// steamapps\workshop\content\457140, or null) is the original game's update of the
        /// copy, not listed. One line each, the path relative to the mods folder.
        public static List<string> Changes(ModsManifest before, ModsManifest now, Func<string, string?> workshopFile)
        {
            var changes = new List<string>();
            foreach (var (path, (size, hash)) in now.Programs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (before.Programs.TryGetValue(path, out var was) && was.Hash == hash) continue;
                if (IsWorkshopUpdate(path, hash, workshopFile)) continue;
                changes.Add((before.Programs.ContainsKey(path) ? "changed: " : "added: ") + path);
            }
            foreach (var (key, title) in now.Enabled.OrderBy(p => p.Key, StringComparer.Ordinal))
                if (!before.Enabled.ContainsKey(key)) changes.Add($"enabled: {(title.Length > 0 ? title + " " : "")}({key})");
            return changes;
        }

        /// `Steam\ID\REST` whose file in Steam's download of item ID has `hash`.
        static bool IsWorkshopUpdate(string path, string hash, Func<string, string?> workshopFile)
        {
            var parts = path.Split(Path.DirectorySeparatorChar, 3);
            if (parts.Length < 3 || !parts[0].Equals("Steam", StringComparison.OrdinalIgnoreCase) || parts[1].Length == 0 || !parts[1].All(char.IsAsciiDigit))
                return false;
            return workshopFile(Path.Combine(parts[1], parts[2])) is { } steamFile && Hash(steamFile) is { } h && h.Hash == hash;
        }

        /// The question's part on the changes: none, or up to `most` of them listed.
        public static string Describe(IReadOnlyList<string> changes, int most = 12)
        {
            if (changes.Count == 0) return "";
            var lines = new StringBuilder();
            foreach (var c in changes.Take(most)) lines.Append("\n  ").Append(c);
            if (changes.Count > most) lines.Append($"\n  …and {changes.Count - most} more (Player.log lists them all)");
            return lines.ToString();
        }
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
                    if ((File.GetAttributes(copy) & FileAttributes.ReparsePoint) != 0 || File.Exists(ours) && (File.GetAttributes(ours) & FileAttributes.ReparsePoint) != 0)
                    {
                        lines.Add($"sandbox: {ours} differs from Steam's copy and is a link; not restored");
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
