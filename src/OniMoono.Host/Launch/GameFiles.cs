#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OniMoono.Engine.Platform;

namespace OniMoono.Host.Launch
{
    /// The game's files Moono reads at start (LaunchStep, once the game folder is known): its data
    /// folder, the serialized data's globalgamemanagers, ScriptingAssemblies.json and each
    /// assembly it lists in Managed/ (Assembly-CSharp, whose KleiVersion is the build the
    /// versioned install reads, Assembly-CSharp-firstpass and 0Harmony among them). An install
    /// Steam left incomplete, or one an antivirus took files from, would otherwise fail later
    /// with a .NET exception (a FileNotFoundException for 0Harmony); this tells the player to
    /// verify the game's files instead. The same on Windows, Linux and macOS (GameLayout).
    internal static class GameFiles
    {
        /// Always needed, by path relative to the data folder, whatever ScriptingAssemblies.json lists.
        static readonly string[] required =
        [
            "globalgamemanagers", "ScriptingAssemblies.json",
            Path.Combine("Managed", "Assembly-CSharp.dll"), Path.Combine("Managed", "Assembly-CSharp-firstpass.dll"), Path.Combine("Managed", "0Harmony.dll"),
        ];

        /// The most files the message names; the log names them all.
        public const int Named = 5;

        /// The files missing or empty, by path relative to `gameDir`; empty when none is. No data
        /// folder (or bundle): that folder alone. A ScriptingAssemblies.json that can't be read
        /// counts as missing.
        public static List<string> Missing(string gameDir, bool mac)
        {
            var layout = GameLayout.Find(gameDir);
            if (layout == null) return [mac ? "OxygenNotIncluded.app" : GameLayout.DataFolderName];
            var data = layout.DataDir;
            var paths = new List<string>(required);
            bool unreadable = false;
            try
            {
                var listing = Path.Combine(data, "ScriptingAssemblies.json");
                if (File.Exists(listing))
                {
                    using var json = JsonDocument.Parse(File.ReadAllBytes(listing));
                    foreach (var entry in json.RootElement.GetProperty("names"u8).EnumerateArray())
                        if (entry.GetString() is { Length: > 0 } name)
                            paths.Add(Path.Combine("Managed", Path.GetFileName(name)));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                unreadable = true;
            }
            var missing = new List<string>();
            foreach (var path in paths.Distinct(StringComparer.Ordinal))
            {
                var full = Path.Combine(data, path);
                if ((unreadable && path == "ScriptingAssemblies.json") || new FileInfo(full) is not { Exists: true, Length: > 0 })
                    missing.Add(Path.GetRelativePath(gameDir, full));
            }
            return missing;
        }

        /// The files of Missing's list that exist but can't be opened to read (access denied: their
        /// permissions, an antivirus; in the sandbox, a file its launcher's check didn't make
        /// readable), by path relative to `gameDir`. Each is opened once, which the game's start
        /// does anyway: a few milliseconds.
        public static List<string> Unreadable(string gameDir)
        {
            var layout = GameLayout.Find(gameDir);
            var denied = new List<string>();
            if (layout == null) return denied;
            var paths = new List<string>(required);
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(layout.DataDir, "ScriptingAssemblies.json")));
                foreach (var entry in json.RootElement.GetProperty("names"u8).EnumerateArray())
                    if (entry.GetString() is { Length: > 0 } name)
                        paths.Add(Path.Combine("Managed", Path.GetFileName(name)));
            }
            catch (UnauthorizedAccessException)
            {
                // Named with the others below.
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                // Missing's to tell.
            }
            foreach (var path in paths.Distinct(StringComparer.Ordinal))
            {
                var full = Path.Combine(layout.DataDir, path);
                try
                {
                    using var handle = File.OpenHandle(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                }
                catch (UnauthorizedAccessException)
                {
                    denied.Add(Path.GetRelativePath(gameDir, full));
                }
                catch (IOException)
                {
                    // Missing, or in use: not this check's.
                }
            }
            return denied;
        }

        /// The message for the player when files can't be read (StartText.GameFilesUnreadable);
        /// else null. `denied`: Unreadable's list.
        public static string? UnreadableMessage(string gameDir, IReadOnlyList<string> denied) =>
            denied.Count == 0 ? null
                : StartText.Text(StartText.GameFilesUnreadable, gameDir, string.Join(", ", denied.Take(Named)) + (denied.Count > Named ? ", …" : ""));

        /// The message for the player, in their language (StartText.GameFilesMissing), when files
        /// are missing; else null. `missing`: Missing's list.
        public static string? Message(string gameDir, IReadOnlyList<string> missing) =>
            missing.Count == 0 ? null
                : StartText.Text(StartText.GameFilesMissing, gameDir, string.Join(", ", missing.Take(Named)) + (missing.Count > Named ? ", …" : ""));
    }
}
