#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace OniMoono.Host.Launcher
{
    /// onimaxxing's review of a mod, as its public catalog has it for a game build: how far the
    /// mod reaches (level 0 to 5 and its traits), whether its current upload was reviewed, and the
    /// flags (malware, login data, a chat webhook, obfuscation, not loading, broken by the update).
    internal sealed record ModReview(int Level, bool Possible, string[] Traits, bool Reviewed, string? Version, bool Malware, bool Credentials,
        bool ChatWebhook, bool Obfuscated, bool NotLoading, bool Broken, string Id = "", string StaticId = "", string Title = "")
    {
        public bool Flagged => Malware || Credentials || ChatWebhook || Obfuscated;

        /// The level's wording, as onimaxxing.com words it (src/mods/level.ts).
        public static (string Label, string Detail) LevelText(int level, bool possible) => level switch
        {
            0 => ("No code", "Only data files: worldgen, translations, art or settings."),
            1 => ("Harmony patches", "Changes game methods at runtime through conventional Harmony patches."),
            2 => ("MonoMod hooks", "Hooks game methods with MonoMod instead of Harmony."),
            3 => ("Native calls", "Calls into native C or C++ libraries."),
            4 => ("Native binaries", "Ships native libraries or programs, which run outside .NET."),
            _ => possible ? ("May modify game files", "Names game folder paths and writes files; whether those writes reach the game folder is unconfirmed.")
                : ("Modifies game files", "Writes into the game's install folder. Unsubscribing doesn't undo it; verifying game files in Steam does."),
        };
    }

    /// A Workshop mod's author: the uploader's Steam ID and persona name.
    internal readonly record struct ModAuthor(string Name, ulong SteamId)
    {
        /// Their Workshop page: the mods they uploaded for the game.
        public string Page => $"https://steamcommunity.com/profiles/{SteamId}/myworkshopfiles/?appid=457140";

        /// The name as the launcher's fonts can draw it: emoji and pictographs (no font of the
        /// launcher's has them) left out, spaces collapsed; the name as it was when nothing is left.
        public static string Drawable(string name)
        {
            var b = new System.Text.StringBuilder(name.Length);
            foreach (var r in name.EnumerateRunes())
            {
                int v = r.Value;
                if (v >= 0x1F000 || v is >= 0x2600 and <= 0x27BF or 0x200D or 0xFE0E or 0xFE0F) continue;
                if (System.Text.Rune.IsWhiteSpace(r) && (b.Length == 0 || b[^1] == ' ')) continue;
                b.Append(System.Text.Rune.IsWhiteSpace(r) ? " " : r.ToString());
            }
            var drawn = b.ToString().Trim();
            return drawn.Length > 0 ? drawn : name;
        }
    }

    /// The catalog as the launcher reads it: the reviews, and every mod's author (the catalog
    /// names them, resolved on onimaxxing's side, so the launcher asks Steam only for the rest).
    /// Names, by Steam ID, of everyone who uploaded a mod in the catalog: a mod the catalog lacks
    /// is most often by one of them.
    internal sealed record ModCatalog(Dictionary<string, ModReview> Reviews, Dictionary<string, ModAuthor> Authors, Dictionary<ulong, string> Owners)
    {
        public static ModCatalog Empty => new(new(StringComparer.Ordinal), new(StringComparer.Ordinal), new());
    }

    /// onimaxxing's catalog of Workshop mods for a game build (https://cdn.onimaxxing.com/mods-data/
    /// BUILD/catalog.json): one public file for every mod, fetched whole, so the request names no
    /// mod of the player's. Kept a day in the oni-moono folder. Only the catalog is read: a mod's
    /// own analysis (mod/ID/...) would tell the site which mods the player has.
    internal static class Onimaxxing
    {
        public const string Data = "https://cdn.onimaxxing.com/mods-data";
        public static readonly TimeSpan KeepFor = TimeSpan.FromDays(1);
        public static string Page(string id) => $"https://onimaxxing.com/mods/{id}";

        public static string CachePath(string persistentDataPath, uint build) => Path.Combine(persistentDataPath, "oni-moono", "onimaxxing", $"catalog-{build}.json");

        /// The builds onimaxxing publishes catalogs for, newest first (scripts/mod-gate.py's
        /// REVIEWED_BUILDS): a game build it has none for yet reads the newest one before it.
        public static readonly uint[] Builds = [766087, 764961, 764025, 763796, 763023, 761654, 761211, 761015, 744825];

        /// The build whose catalog was read (0: none).
        public static uint LoadedBuild { get; private set; }

        /// The catalog for the game's build, else the newest one before it (Builds).
        public static async Task<ModCatalog> Load(string persistentDataPath, uint build, Action<string> log)
        {
            foreach (var b in Builds.Where(b => b < build).Prepend(build).Distinct())
            {
                var catalog = await LoadBuild(persistentDataPath, b, log);
                if (catalog.Reviews.Count > 0) { LoadedBuild = b; return catalog; }
                if (Environment.GetEnvironmentVariable("ONI_ONIMAXXING_CATALOG") != null) break;
            }
            return ModCatalog.Empty;
        }

        /// One build's catalog by Workshop ID: the cached copy when young enough, else fetched
        /// (the cached copy, however old, when that fails). Empty when there is neither.
        static async Task<ModCatalog> LoadBuild(string persistentDataPath, uint build, Action<string> log)
        {
            var cache = CachePath(persistentDataPath, build);
            string? json = null;
            try
            {
                if (File.Exists(cache) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cache) < KeepFor) json = await File.ReadAllTextAsync(cache);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (json == null && Environment.GetEnvironmentVariable("ONI_ONIMAXXING") != "off")
            {
                var url = Environment.GetEnvironmentVariable("ONI_ONIMAXXING_CATALOG") ?? $"{Data}/{build}/catalog.json";
                try
                {
                    if (url.StartsWith("http", StringComparison.Ordinal))
                    {
                        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                        http.DefaultRequestHeaders.UserAgent.ParseAdd("OniMoono-launcher");
                        json = await http.GetStringAsync(url);
                    }
                    else json = await File.ReadAllTextAsync(url);
                    Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                    await File.WriteAllTextAsync(cache, json);
                    log($"launcher: onimaxxing's catalog for build {build} read ({json.Length / 1000} KB)");
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
                {
                    log($"launcher: onimaxxing's catalog for build {build} not read: {e.Message}");
                    try { if (File.Exists(cache)) json = await File.ReadAllTextAsync(cache); }
                    catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException) { }
                }
            }
            return json == null ? ModCatalog.Empty : Parse(json);
        }

        /// The catalog's columns (`cols`: one array per field, one entry per mod) as reviews, and
        /// the authors (creatorName, creatorId) of every mod it lists.
        public static ModCatalog Parse(string json)
        {
            var catalog = ModCatalog.Empty;
            var reviews = catalog.Reviews;
            try
            {
                if (JsonNode.Parse(json)?["cols"] is not JsonObject cols || cols["id"] is not JsonArray ids) return catalog;
                static string? T(JsonArray? col, int at) => col != null && at < col.Count ? col[at]?.ToString() : null;
                var names = cols["creatorName"] as JsonArray;
                var owners = cols["creatorId"] as JsonArray;
                for (int i = 0; i < ids.Count; i++)
                    if (ids[i]?.ToString() is { Length: > 0 } id && T(names, i) is { Length: > 0 } name && ulong.TryParse(T(owners, i), out var owner) && owner != 0)
                    {
                        catalog.Authors[id] = new ModAuthor(name, owner);
                        catalog.Owners[owner] = name;
                    }
                if (cols["analysis"] is not JsonArray analyses) return catalog;
                for (int i = 0; i < ids.Count && i < analyses.Count; i++)
                {
                    if (analyses[i] is not JsonObject a || ids[i]?.ToString() is not { Length: > 0 } id) continue;
                    static bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
                    reviews[id] = new ModReview(
                        a["level"] is JsonValue l && l.TryGetValue<int>(out var level) ? level : 0,
                        a["levelConfidence"]?.ToString() == "possible",
                        a["traits"] is JsonArray t ? t.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToArray() : [],
                        B(a["reviewed"]), a["version"]?.ToString(), B(a["malware"]), B(a["credentials"]), B(a["chatWebhook"]), B(a["obfuscated"]),
                        B(a["notLoading"]), B(a["brokenByUpdate"]), id, a["staticId"]?.ToString() ?? "", T(cols["title"] as JsonArray, i) ?? "");
                }
            }
            catch (System.Text.Json.JsonException) { }
            return catalog;
        }

        /// A local copy of a Workshop mod (an Epic player's, or one copied by hand) checked against
        /// onimaxxing's review of that mod's current upload, by content: the SHA-256 of every DLL in
        /// `folder` (old versions in archived_versions aside) against the DLLs the review's facts
        /// list (mod/ID/index.json, then mod/ID/FILE.json, as scripts/mod-gate.py reads them). These
        /// requests name the mod, so they are made only when the player asks. True: the same files.
        public static async Task<(bool Same, string Why)> CompareLocal(string id, uint build, string folder)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OniMoono-launcher");
            var index = JsonNode.Parse(await http.GetStringAsync($"{Data}/{build}/mod/{id}/index.json"));
            var file = index?["current"]?.ToString();
            if (string.IsNullOrEmpty(file) || !file.All(char.IsAsciiDigit)) return (false, "onimaxxing has no upload of it to compare with");
            var reviewed = index?["versions"] is JsonArray versions && versions.Any(v => v?["file"]?.ToString() == file && v?["reviewed"]?.GetValue<bool>() == true);
            var facts = JsonNode.Parse(await http.GetStringAsync($"{Data}/{build}/mod/{id}/{file}.json"));
            var theirs = (facts?["managed"] as JsonArray ?? []).Select(m => m?["sha256"]?.ToString()?.ToLowerInvariant()).OfType<string>().ToHashSet();
            var ours = new HashSet<string>();
            foreach (var dll in Directory.EnumerateFiles(folder, "*.dll", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6 }))
            {
                if (Path.GetRelativePath(folder, dll).Replace('\\', '/').StartsWith("archived_versions/", StringComparison.OrdinalIgnoreCase)) continue;
                using var stream = File.OpenRead(dll);
                ours.Add(Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream)).ToLowerInvariant());
            }
            if (!ours.SetEquals(theirs)) return (false, "its files differ from the Workshop upload onimaxxing reviewed");
            return reviewed ? (true, "") : (false, "onimaxxing hasn't reviewed the Workshop upload with these files yet");
        }
    }
}
