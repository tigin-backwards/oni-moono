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

        /// The catalog for the game's build, else the newest one before it (Builds). Once the site
        /// can't be reached, the older builds' kept copies are read without asking: on a network
        /// that drops everything, each ask took 10 seconds. `fetch`: the tests' own.
        public static async Task<ModCatalog> Load(string persistentDataPath, uint build, Action<string> log, Func<string, Task<string>>? fetch = null)
        {
            bool ask = Environment.GetEnvironmentVariable("ONI_ONIMAXXING") != "off";
            foreach (var b in Builds.Where(b => b < build).Prepend(build).Distinct())
            {
                (var catalog, ask) = await LoadBuild(persistentDataPath, b, log, ask, fetch ?? Fetch);
                if (catalog.Reviews.Count > 0) return catalog;
                if (Environment.GetEnvironmentVariable("ONI_ONIMAXXING_CATALOG") != null) break;
            }
            return ModCatalog.Empty;
        }

        /// One build's catalog by Workshop ID: the cached copy when young enough, else fetched
        /// (the cached copy, however old, when that fails or `ask` is false). Empty when there is
        /// neither. And whether to ask for the next one: not after no answer at all.
        static async Task<(ModCatalog Catalog, bool Ask)> LoadBuild(string persistentDataPath, uint build, Action<string> log, bool ask, Func<string, Task<string>> fetch)
        {
            var cache = CachePath(persistentDataPath, build);
            var (kept, young) = await ReadKept(cache);
            if (young || !ask) return (kept ?? ModCatalog.Empty, ask);
            var url = Environment.GetEnvironmentVariable("ONI_ONIMAXXING_CATALOG") ?? $"{Data}/{build}/catalog.json";
            string json;
            try { json = await fetch(url); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
            {
                log($"launcher: onimaxxing's catalog for build {build} not read: {e.Message}");
                return (kept ?? ModCatalog.Empty, e is not (TaskCanceledException or HttpRequestException { StatusCode: null }));
            }
            var catalog = Parse(json);
            if (catalog.Reviews.Count == 0)
            {
                log($"launcher: onimaxxing's catalog for build {build} is damaged ({json.Length / 1000} KB)");
                return (kept ?? catalog, true);
            }
            log($"launcher: onimaxxing's catalog for build {build} read ({json.Length / 1000} KB)");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                await File.WriteAllTextAsync(cache + ".tmp", json);
                File.Move(cache + ".tmp", cache, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log($"launcher: onimaxxing's catalog for build {build} not kept: {e.Message}");
            }
            return (catalog, true);
        }

        static async Task<string> Fetch(string url)
        {
            if (!url.StartsWith("http", StringComparison.Ordinal)) return await File.ReadAllTextAsync(url);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OniMoono-launcher");
            return await http.GetStringAsync(url);
        }

        /// The kept catalog (null: none, or a damaged one, such as one a full disk cut short), and
        /// whether it is young enough to use without asking.
        static async Task<(ModCatalog? Catalog, bool Young)> ReadKept(string cache)
        {
            try
            {
                if (!File.Exists(cache)) return default;
                var kept = Parse(await File.ReadAllTextAsync(cache));
                return kept.Reviews.Count == 0 ? default : (kept, DateTime.UtcNow - File.GetLastWriteTimeUtc(cache) < KeepFor);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return default; }
        }

        /// The catalog's columns (`cols`: one array per field, one entry per mod) as reviews, and
        /// the authors (creatorName, creatorId) of every mod it lists.
        public static ModCatalog Parse(string json)
        {
            var catalog = ModCatalog.Empty;
            var reviews = catalog.Reviews;
            try
            {
                if ((JsonText.Parse(json) as JsonObject)?["cols"] is not JsonObject cols || cols["id"] is not JsonArray ids) return catalog;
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
    }
}
