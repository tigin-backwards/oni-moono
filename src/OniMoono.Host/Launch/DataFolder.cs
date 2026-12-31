#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Launch
{
    /// The game's data folder (#210, docs/LAUNCHER.md, "The game data folder"): where
    /// Util.RootFolder points, with the saves, mods, kplayerprefs.yaml, key bindings, unlocks,
    /// retired colonies, blueprints and mods' config. The game's default is
    /// `Documents\Klei\OxygenNotIncluded` on Windows and Unity's persistent data folder on Linux
    /// and macOS (PlayerLanguage.SettingsFolder); the launcher's System page can move it to
    /// another folder's `Klei\OxygenNotIncluded` (DataFolderMove).
    ///
    /// The active folder is kept in `oni-moono/data-folder.json` in the local application data
    /// folder (beside the sandbox's policy folder), not in settings.json: the sandboxed game can
    /// write settings.json, and the sandbox shares the active folder for writing, so the choice
    /// lives where only the launcher writes. The game outside the sandbox reads it there; in the
    /// sandbox the launcher hands it over (SandboxChild.Handover.GameData).
    internal static class DataFolder
    {
        public const string StateName = "data-folder.json", JournalName = "data-folder-move.json", RecoveredName = "data-folder-recovered.json";

        /// Moono's folder for the state and the journal: `oni-moono` in the local application
        /// data folder (LauncherStart.SandboxFolder's), outside every data folder.
        public static string MoonoFolder(string localData) => Path.Combine(localData, "oni-moono");

        /// The local application data folder (a test run's under its run home), as
        /// Launcher.LauncherStart.SandboxFolder gives it: for code built without the launcher.
        public static string LocalData(string? runHome)
        {
            string? home = runHome != null ? Path.GetFullPath(runHome) : null;
            if (OperatingSystem.IsWindows()) return home != null ? Path.Combine(home, "AppData", "Local") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (OperatingSystem.IsMacOS()) return Path.Combine(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support");
            return home != null ? Path.Combine(home, "local", "share") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        }
        public static string StatePath(string moonoFolder) => Path.Combine(moonoFolder, StateName);
        public static string JournalPath(string moonoFolder) => Path.Combine(moonoFolder, JournalName);
        public static string RecoveredPath(string moonoFolder) => Path.Combine(moonoFolder, RecoveredName);

        /// The data folder under a chosen folder: `Klei\OxygenNotIncluded` in it, as in Documents.
        public static string Under(string chosen) => Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosen)), "Klei", "OxygenNotIncluded");

        /// The data folder for a folder the player picked as Custom: `Klei\OxygenNotIncluded` in
        /// it (Under), unless it is such a folder already, so none is nested in another: a
        /// `Klei\OxygenNotIncluded` (or Linux's and macOS's `Klei/Oxygen Not Included`) is used
        /// itself, a `Klei` folder gives its `OxygenNotIncluded` (the one there, if it has either),
        /// and a folder holding the game's settings (`kplayerprefs.yaml`) is used itself.
        public static string ForChosen(string chosen)
        {
            var full = Normal(chosen);
            var cmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            string name = Path.GetFileName(full), parent = Path.GetFileName(Path.GetDirectoryName(full) ?? "");
            bool Game(string n) => string.Equals(n, "OxygenNotIncluded", cmp) || string.Equals(n, "Oxygen Not Included", cmp);
            if (Game(name) && string.Equals(parent, "Klei", cmp)) return full;
            if (string.Equals(name, "Klei", cmp))
                return new[] { "OxygenNotIncluded", "Oxygen Not Included" }.Select(n => Path.Combine(full, n)).FirstOrDefault(Directory.Exists) ?? Path.Combine(full, "OxygenNotIncluded");
            if (File.Exists(Path.Combine(full, "kplayerprefs.yaml"))) return full;
            return Under(full);
        }

        /// Windows' Local app data choice (`%LOCALAPPDATA%\Klei\OxygenNotIncluded`), or the run
        /// home's in a test run; null on other systems.
        public static string? LocalAppDataChoice(string? runHome) =>
            !OperatingSystem.IsWindows() ? null
            : Under(runHome != null ? Path.Combine(Path.GetFullPath(runHome), "AppData", "Local") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

        /// What the launcher records: the active folder (null: the game's default) and the old
        /// folders kept after a move, each with where it came from and when.
        public sealed class State
        {
            public string? Folder;
            public readonly List<Kept> Left = new();

            /// `Kind`: "moved" (the old folder after a copy) or "replaced" (the target's files a
            /// merge displaced; `From`: the folder they were in).
            public sealed record Kept(string Path, string From, DateTime Moved, string Kind = "moved");

            public static State Read(string path, out string? problem)
            {
                problem = null;
                var s = new State();
                try
                {
                    if (!File.Exists(path)) return s;
                    if (JsonText.Parse(File.ReadAllText(path)) is not JsonObject root) throw new FormatException("not a JSON object");
                    if (root["folder"] is JsonNode f && f.GetValue<string>() is { Length: > 0 } folder)
                        s.Folder = Usable(folder) ? folder : throw new FormatException($"folder \"{folder}\" is not a full path");
                    if (root["kept"] is JsonArray kept)
                        foreach (var k in kept.OfType<JsonObject>())
                            if (k["path"]?.GetValue<string>() is { Length: > 0 } p && Usable(p))
                                s.Left.Add(new Kept(p, k["from"]?.GetValue<string>() ?? "", k["moved"]?.GetValue<DateTime>() ?? DateTime.MinValue, k["kind"]?.GetValue<string>() ?? "moved"));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
                {
                    problem = e.Message;
                }
                return s;
            }

            /// (Path.GetFullPath throws on a NUL, which IsPathFullyQualified takes.)
            static bool Usable(string path) => Path.IsPathFullyQualified(path) && !path.Contains('\0');

            /// Written whole through a temporary file beside it.
            public void Write(string path)
            {
                var root = new JsonObject();
                if (Folder != null) root["folder"] = Folder;
                if (Left.Count > 0)
                    root["kept"] = new JsonArray(Left.Select(k => (JsonNode)new JsonObject { ["path"] = k.Path, ["from"] = k.From, ["moved"] = k.Moved, ["kind"] = k.Kind }).ToArray());
                WriteWhole(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            }
        }

        /// A file written whole: a new temporary file beside it, flushed to the disk, then moved
        /// over it, so a crash or a power loss leaves the old file or the new one.
        public static void WriteWhole(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.Delete(temporary);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                file.Write(new UTF8Encoding(false).GetBytes(text));
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }

        /// The folder this start uses: the recorded one, else the default. `Missing`: the
        /// recorded folder isn't there (its drive unplugged, deleted): the game must not start
        /// with a new, empty one in its place. `Problem`: the record couldn't be read, so where the
        /// data is isn't known: the folder given is the default, and neither the game nor the
        /// launcher's Play starts until the player chooses one (the launcher's Use this folder).
        public static (string Folder, bool IsDefault, bool Missing, string? Problem) Resolve(string defaultFolder, string moonoFolder)
        {
            var state = State.Read(StatePath(moonoFolder), out var problem);
            if (state.Folder == null || Same(state.Folder, defaultFolder)) return (defaultFolder, true, false, problem);
            return (state.Folder, false, !Directory.Exists(state.Folder), problem);
        }

        /// Whether two paths name the same folder (case ignored on Windows and macOS).
        public static bool Same(string a, string b) =>
            string.Equals(Normal(a), Normal(b), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

        /// Whether `inner` is `outer` or inside it.
        public static bool Inside(string inner, string outer)
        {
            var cmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            string i = Normal(inner), o = Normal(outer);
            return string.Equals(i, o, cmp) || i.StartsWith(o.EndsWith(Path.DirectorySeparatorChar) ? o : o + Path.DirectorySeparatorChar, cmp);
        }

        public static string Normal(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

        /// What in a data folder is not the game's data and stays: on Linux and macOS the default
        /// folder is Unity's persistent data folder, which also holds Player.log, Unity's prefs,
        /// Klei's privacy Agreements (Util.GetKleiRootPath, which isn't moved), Moono's settings
        /// and crash reports. Windows keeps those elsewhere: nothing is left out there.
        public static bool Stays(string name, bool unix)
        {
            if (!unix) return false;
            return name is "prefs" or "oni-moono" or "oni-brutal" or "Agreements" or "cache" or "Unity"
                || name.StartsWith("Player", StringComparison.Ordinal) && name.EndsWith(".log", StringComparison.Ordinal)
                || name.StartsWith("crash-", StringComparison.Ordinal) || name.EndsWith(".dmp", StringComparison.Ordinal)
                || name.EndsWith(".tmp", StringComparison.Ordinal) && name.StartsWith("data-folder", StringComparison.Ordinal);
        }

        public static bool Unix => !OperatingSystem.IsWindows();

        /// The names in a data folder that move (all but those that stay), sorted; none when it
        /// doesn't exist.
        public static List<string> Movable(string folder, bool unix)
        {
            if (!Directory.Exists(folder)) return [];
            return Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).OfType<string>()
                .Where(n => !Stays(n, unix)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        /// Whether a folder holds the game's data: its settings, saves or mods.
        public static bool HoldsGameData(string folder) =>
            Directory.Exists(folder) && (File.Exists(Path.Combine(folder, "kplayerprefs.yaml")) || Directory.Exists(Path.Combine(folder, "save_files"))
                || Directory.Exists(Path.Combine(folder, "cloud_save_files")) || Directory.Exists(Path.Combine(folder, "mods")));

        /// The colonies in a data folder's Steam Cloud folder (`cloud_save_files/STEAM_ID/NAME`),
        /// every account's.
        public static List<(string Account, string Name)> CloudColonies(string folder)
        {
            var list = new List<(string, string)>();
            var cloud = Path.Combine(folder, "cloud_save_files");
            if (!Directory.Exists(cloud)) return list;
            foreach (var account in Directory.EnumerateDirectories(cloud).OrderBy(d => d, StringComparer.Ordinal))
                foreach (var colony in Directory.EnumerateFileSystemEntries(account).OrderBy(d => d, StringComparer.Ordinal))
                    list.Add((Path.GetFileName(account), Path.GetFileName(colony)));
            return list;
        }

        /// kplayerprefs.yaml's text with SavesDefaultToCloud set to Disabled (the game's Default to
        /// cloud saves off, as its Convert all to local sets it), or null when it has no
        /// `strings:` map to put it in. The file is the game's YamlIO: `strings:` then one
        /// indented `Key: Value` line a string.
        public static string? CloudDefaultOff(string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            int strings = lines.FindIndex(l => l.TrimEnd() == "strings:");
            if (strings < 0)
            {
                // `strings: {}`: an empty map, written inline.
                int inline = lines.FindIndex(l => l.TrimEnd() == "strings: {}");
                if (inline < 0) return null;
                lines[inline] = "strings:";
                lines.Insert(inline + 1, "  SavesDefaultToCloud: Disabled");
                return string.Join("\n", lines);
            }
            string indent = "  ";
            for (int i = strings + 1; i < lines.Count; i++)
            {
                var line = lines[i];
                if (line.Length == 0 || !char.IsWhiteSpace(line[0])) break;
                indent = line[..(line.Length - line.TrimStart().Length)];
                if (line.TrimStart().StartsWith("SavesDefaultToCloud:", StringComparison.Ordinal))
                {
                    lines[i] = indent + "SavesDefaultToCloud: Disabled";
                    return string.Join("\n", lines);
                }
            }
            lines.Insert(strings + 1, indent + "SavesDefaultToCloud: Disabled");
            return string.Join("\n", lines);
        }
    }
}
