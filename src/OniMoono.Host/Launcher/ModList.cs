#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OniMoono.Host.Launcher
{
    /// The game's mods list, mods/mods.json (KMod.Manager's PersistentData): each installed mod's
    /// label (platform, id, title), whether it is on for each DLC context (enabledForDlc, as the
    /// game's Mods screen sets it), its status and crash count. Read and written as JSON nodes,
    /// so what the launcher does not know stays as it was.
    internal sealed class ModsFile
    {
        public const int Local = 0, Steam = 1, Dev = 4;
        /// Held around each read-change-write of mods.json and of the launcher's
        /// oni-moono/mods-installed.json (ModRecords, ModHistory): the window's thread and the
        /// launcher's file work (FileWork, GitHubMods, AddMods) write them, and a write made
        /// between another's read and write would be lost. Held only for the read and the write,
        /// never across a copy, so the window never waits on one.
        public static readonly object Gate = new();
        public readonly string Path;
        public readonly JsonObject Root;

        /// Version: label.version, for a Workshop mod the Workshop's update time of the copy the game
        /// unpacked (KMod.Steam.MakeMod).
        public sealed record Entry(JsonObject Node, int Platform, string Id, string Title, string StaticId, int Status, int Crashes, long Version = 0)
        {
            public bool OnFor(string dlc) => Node["enabledForDlc"] is JsonArray list && list.Any(n => n?.GetValue<string>() == dlc);
            public string Key => Platform + ":" + Id;
        }

        ModsFile(string path, JsonObject root)
        {
            Path = path;
            Root = root;
        }

        public static string PathIn(string gameSettings) => System.IO.Path.Combine(gameSettings, "mods", "mods.json");

        /// The file (an empty list when there is none); null with `problem` when it can't be read.
        public static ModsFile? Read(string path, out string? problem)
        {
            problem = null;
            try
            {
                if (!File.Exists(path)) return new ModsFile(path, new JsonObject { ["version"] = 1, ["mods"] = new JsonArray() });
                return new ModsFile(path, JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new FormatException("not a JSON object"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or FormatException)
            {
                problem = e.Message;
                return null;
            }
        }

        public IEnumerable<Entry> Entries
        {
            get
            {
                if (Root["mods"] is not JsonArray mods) yield break;
                foreach (var node in mods.OfType<JsonObject>())
                {
                    var label = node["label"] as JsonObject;
                    static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
                    static int I(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
                    static long L(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var l) ? l : 0;
                    yield return new Entry(node, I(label?["distribution_platform"]), S(label?["id"]), S(label?["title"]), S(node["staticID"]), I(node["status"]), I(node["crash_count"]), L(label?["version"]));
                }
            }
        }

        /// A mod on or off for a DLC context ("" the base game, EXPANSION1_ID Spaced Out), as the
        /// game's Mods screen sets it (KMod.Mod.SetEnabledForDlc).
        public static void Set(Entry entry, string dlc, bool on)
        {
            if (entry.Node["enabledForDlc"] is not JsonArray list) entry.Node["enabledForDlc"] = list = new JsonArray();
            var at = list.Select((n, i) => (n, i)).Where(x => x.n?.GetValue<string>() == dlc).Select(x => x.i).ToList();
            if (on && at.Count == 0) list.Add(dlc);
            if (!on) foreach (var i in at.OrderByDescending(i => i)) list.RemoveAt(i);
        }

        /// An entry added at the list's end, as the game adds a new mod.
        public void Add(JsonObject entry)
        {
            if (Root["mods"] is not JsonArray mods) Root["mods"] = mods = new JsonArray();
            mods.Add(entry);
        }

        /// The entries of a mod removed; true when there was one.
        public bool Remove(int platform, string id)
        {
            if (Root["mods"] is not JsonArray mods) return false;
            var gone = Entries.Where(e => e.Platform == platform && e.Id == id).Select(e => e.Node).ToList();
            foreach (var n in gone) mods.Remove(n);
            return gone.Count > 0;
        }

        /// The file written whole, as the game writes it (indented).
        public void Write()
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path + ".tmp", Root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(Path + ".tmp", Path, overwrite: true);
        }

        /// The DLC context the game's Mods screen sets mods for (DlcManager.GetHighestActiveDlcId):
        /// Spaced Out's when it is installed and not turned off on the main menu
        /// (kplayerprefs.yaml's EXPANSION1_ID.ENABLED), else the base game's.
        public static string ActiveDlc(string gameSettings, string dataDir)
        {
            bool installed = Directory.Exists(System.IO.Path.Combine(dataDir, "StreamingAssets", "dlc", "expansion1"));
            if (!installed) return "";
            try
            {
                var prefs = System.IO.Path.Combine(gameSettings, "kplayerprefs.yaml");
                if (File.Exists(prefs) && Regex.Match(File.ReadAllText(prefs), @"(?m)^\s+EXPANSION1_ID\.ENABLED:\s*(-?\d+)") is { Success: true } m && m.Groups[1].Value != "1")
                    return "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return "EXPANSION1_ID";
        }
    }

    /// A mod's own files: its mod.yaml (title, description) and mod_info.yaml (version).
    internal static class ModFolder
    {
        public static string? Version(string? folder) => Field(folder, "mod_info.yaml", "version");
        public static string? Description(string? folder) => Field(folder, "mod.yaml", "description");
        public static string? Title(string? folder) => Field(folder, "mod.yaml", "title");
        public static string? StaticId(string? folder) => Field(folder, "mod.yaml", "staticID");

        static string? Field(string? folder, string file, string key)
        {
            if (folder == null) return null;
            try
            {
                var path = Path.Combine(folder, file);
                if (!File.Exists(path) || new FileInfo(path).Length > 256_000) return null;
                return Value(File.ReadAllText(path), key);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        /// A top-level key's text in a YAML file, as the game reads it: plain, quoted ("\n" is a line
        /// break in double quotes) or a block (| and >), over more lines than one too. Null when the
        /// key isn't there or has none.
        internal static string? Value(string yaml, string key)
        {
            var lines = yaml.Replace("\r", "").Split('\n');
            int at = Array.FindIndex(lines, l => l.StartsWith(key, StringComparison.Ordinal) && l[key.Length..].TrimStart().StartsWith(':'));
            if (at < 0) return null;
            var first = lines[at][(lines[at].IndexOf(':') + 1)..].Trim();
            // What belongs to it: the indented (or empty) lines after it.
            var more = lines.Skip(at + 1).TakeWhile(l => l.Length == 0 || char.IsWhiteSpace(l[0])).ToList();
            while (more.Count > 0 && more[^1].Trim().Length == 0) more.RemoveAt(more.Count - 1);
            string Joined(IEnumerable<string> parts)
            {
                // Folded: a line break is a space, an empty line a line break.
                var text = new System.Text.StringBuilder();
                bool space = false;
                foreach (var part in parts)
                {
                    if (part.Length == 0) { text.Append('\n'); space = false; continue; }
                    if (space) text.Append(' ');
                    text.Append(part);
                    space = true;
                }
                return text.ToString();
            }
            if (Regex.IsMatch(first, @"^[|>][+-]?[0-9]?[+-]?(\s+#.*)?$"))
            {
                int indent = more.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
                var block = more.Select(l => l.Length >= indent ? l[indent..].TrimEnd() : "");
                var kept = first[0] == '|' ? string.Join("\n", block) : Joined(block);
                return kept.Length > 0 ? kept : null;
            }
            var value = Joined(more.Select(l => l.Trim()).Prepend(first)).Trim();
            // (A comment can follow the closing quote.)
            if (Regex.Match(value, @"^""((?:[^""\\]|\\.)*)""(\s+#.*)?$", RegexOptions.Singleline) is { Success: true } quoted)
                value = Regex.Replace(quoted.Groups[1].Value, @"\\(.)", e => e.Groups[1].Value switch { "n" => "\n", "t" => "\t", "r" => "", var c => c });
            else if (Regex.Match(value, @"^'((?:[^']|'')*)'(\s+#.*)?$", RegexOptions.Singleline) is { Success: true } single) value = single.Groups[1].Value.Replace("''", "'");
            else value = Regex.Replace(value, @"\s+#.*$", "");
            value = value.Trim();
            return value.Length > 0 ? value : null;
        }

        /// The preview picture beside a mod's files (preview.png, as the game shows), or null.
        public static string? Preview(string? folder)
        {
            if (folder == null) return null;
            foreach (var name in new[] { "preview.png", "Preview.png", "preview.jpg", "preview.PNG" })
                if (File.Exists(Path.Combine(folder, name))) return Path.Combine(folder, name);
            return null;
        }
    }

    /// The Workshop's change notes of an item (its changelog page: Steam has no API for them),
    /// newest first.
    internal static class ChangeNotes
    {
        public static List<(DateTime When, string Text)> Parse(string html)
        {
            var list = new List<(DateTime, string)>();
            foreach (Match m in Regex.Matches(html, @"<p id=""(\d+)"">(.*?)</p>", RegexOptions.Singleline))
            {
                var when = DateTimeOffset.FromUnixTimeSeconds(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).UtcDateTime;
                list.Add((when, MarkedText.BBCodeOf(m.Groups[2].Value)));
            }
            return list;
        }
    }
}
