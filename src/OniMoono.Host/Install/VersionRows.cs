#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Install
{
    /// The versions dialog's rows (GitHubUpdate.Versions, the launcher's Versions), from the
    /// updater's `update-status` answer (UpdaterService.Status). Plain .NET with no game types.
    internal static class VersionRows
    {
        /// Newest first: the installed versions, the one playing, and the releases of the update
        /// check's list that the updater can install (with moono-release.json). Each:
        /// [version, date (yyyy-MM-dd, "" when unknown), labels (playing, installed, pinned, latest;
        /// comma-separated), the game update it is for ("" when unknown), download size in MB ("" when
        /// installed), "1" when it can be chosen, its notes (TMP rich text), why it can't be chosen
        /// ("game": for another game update; "data-folder": it predates the launcher's game data
        /// folder, which isn't the default (DataFolderGate); "" when it can)].
        /// `fallbackRunning`: the version playing when the status names none.
        public static string[][] Rows(JsonObject status, string? fallbackRunning, IReadOnlyList<MoonoRelease>? releases, string platform)
        {
            var running = Text(status["running"]) is { Length: > 0 } r ? r : fallbackRunning ?? "";
            var pin = Text(status["pin"]);
            long build = long.TryParse(Text(status["build"]), out var b) ? b : 0;
            var minimum = new Dictionary<string, long>(StringComparer.Ordinal);
            var installed = new HashSet<string>(StringComparer.Ordinal);
            if (status["installed"] is JsonArray list)
                foreach (var v in list)
                    if (Text(v?["name"]) is { Length: > 0 } name)
                    {
                        installed.Add(name);
                        if (long.TryParse(Text(v!["minimumSupportedBuild"]), out var m)) minimum[name] = m;
                    }
            // While the game data folder isn't the default: what each version known here declares.
            var custom = Text(status["dataFolder"]).Length > 0;
            var capable = new Dictionary<string, bool>(StringComparer.Ordinal);
            if (status["gameDataFolder"] is JsonObject declared)
                foreach (var (name, value) in declared)
                    if (value is JsonValue v && v.TryGetValue<bool>(out var has)) capable[name] = has;
            // A release not read yet: one older than a version known to lack it lacks it too
            // (the capability came once); any other may have it, and the switch reads its
            // moono-release.json before downloading anything.
            bool Supports(string version) => capable.TryGetValue(version, out var has)
                ? has : !capable.Any(c => !c.Value && VersionedInstall.CompareVersions(version, c.Key) < 0);
            if (status["releases"] is JsonObject known)
                foreach (var (name, value) in known)
                    if (long.TryParse(Text(value), out var m)) minimum.TryAdd(name, m);
            var usable = (releases ?? []).Where(x => !x.Prerelease && x.HasReleaseFile && UpdateCheck.Version(x.Tag) != null)
                .GroupBy(x => UpdateCheck.Version(x.Tag)!).ToDictionary(g => g.Key, g => g.First());
            var shown = installed.Union(usable.Keys).ToHashSet(StringComparer.Ordinal);
            if (UpdateCheck.Version(running) != null) shown.Add(running);
            // With a list read, a version playing that is newer than all of it (out since) is the latest.
            var latest = usable.Keys.Append(releases != null && UpdateCheck.Version(running) != null ? running : "").Max(StringComparer.Ordinal) ?? "";
            // The game's rule among what is known: the highest minimumSupportedBuild at or below the build.
            long best = minimum.Values.Where(m => m <= build).DefaultIfEmpty(-1).Max();
            var rows = new List<string[]>();
            foreach (var version in shown.OrderByDescending(v => v, Comparer<string>.Create(VersionedInstall.CompareVersions)))
            {
                usable.TryGetValue(version, out var release);
                var labels = new List<string>();
                if (version == running) labels.Add("playing");
                if (installed.Contains(version)) labels.Add("installed");
                if (version == pin) labels.Add("pinned");
                if (version == latest) labels.Add("latest");
                bool knownBuild = minimum.TryGetValue(version, out var forBuild);
                var why = build == 0 || !knownBuild || (forBuild <= build && forBuild == best) ? custom && !Supports(version) ? "data-folder" : "" : "game";
                bool choosable = why.Length == 0;
                var date = release != null && DateTime.TryParse(release.Published, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var when)
                    ? when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
                var size = installed.Contains(version) || version == running || release == null || release.ArchiveSize(platform) <= 0 ? ""
                    : Math.Max(1, (int)Math.Round(release.ArchiveSize(platform) / 1e6)).ToString(CultureInfo.InvariantCulture);
                rows.Add([version, date, string.Join(",", labels), knownBuild ? GameUpdate(forBuild) : "", size, choosable ? "1" : "0",
                    release != null ? UpdateCheck.Notes([release], out _, int.MaxValue) : "", why]);
            }
            return rows.ToArray();
        }

        static string Text(JsonNode? n) => n is JsonValue v ? v.ToString() : "";

        /// The game update a minimumSupportedBuild is for, as players know it.
        public static string GameUpdate(long build) => build switch
        {
            >= 762230 => "U60",
            >= 744825 => "U59",
            _ => $"build {build}",
        };
    }
}
