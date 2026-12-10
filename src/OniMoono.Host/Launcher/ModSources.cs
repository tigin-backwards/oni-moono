#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OniMoono.Host.Launcher
{
    /// One mod of an update manifest (docs/LAUNCHER.md, "GitHub mods"): Sgt_Imalas's
    /// `_ReleaseVersionInfoData.json`, the same format Romen's ONI-ModLauncher reads as its update
    /// index. DownloadUrl is null for an entry that names the version only.
    internal sealed record ManifestEntry(string StaticId, string Version, long MinBuild, string Name, string Description, string? DownloadUrl);

    /// A local mod's LauncherMetadata.json: where its update manifest is (IndexUrl), the
    /// manifest's name ("Mods by Sgt_Imalas"), the repository and the author. Two formats: Sgt_Imalas's
    /// flat one (UpdateIndexName, UpdateIndexURL, BugReportURL, RepoURL, Author) and Romen's
    /// ONI-ModLauncher's (ModStaticId, SteamWorkshopId, Version, Authors[], Updates.UpdateIndexUrl).
    internal sealed record LauncherMetadata(string? IndexUrl, string? IndexName, string? RepoUrl, string? Author, string? StaticId)
    {
        public const string FileName = "LauncherMetadata.json";

        /// Null when the text isn't a JSON object. Names are matched ignoring case; a trailing
        /// comma or a comment doesn't stop it.
        public static LauncherMetadata? Parse(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json, Lenient);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                var root = doc.RootElement;
                string? index = Str(root, "UpdateIndexURL"), name = Str(root, "UpdateIndexName"), repo = Str(root, "RepoURL"), author = Str(root, "Author");
                if (Prop(root, "Updates") is { ValueKind: JsonValueKind.Object } updates) index ??= Str(updates, "UpdateIndexUrl");
                if (Prop(root, "Authors") is { ValueKind: JsonValueKind.Array } authors)
                    foreach (var a in authors.EnumerateArray())
                        if (a.ValueKind == JsonValueKind.Object && Str(a, "Name") is { } n)
                        {
                            author ??= n;
                            repo ??= Str(a, "RepoUrl");
                            break;
                        }
                return new LauncherMetadata(index, name, repo, author, Str(root, "ModStaticId"));
            }
            catch (JsonException) { return null; }
        }

        internal static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 16 };

        internal static JsonElement? Prop(JsonElement o, string name)
        {
            foreach (var p in o.EnumerateObject())
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
            return null;
        }

        internal static string? Str(JsonElement o, string name) => Prop(o, name) is { } v ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() is { Length: > 0 } s ? s.Trim() : null,
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;
    }

    /// An update manifest: {"mods":[{staticID, version, minimumSupportedBuild, modName, modDesc,
    /// downloadURL}]}, read leniently (Sgt_Imalas's has a trailing comma after its last mod).
    internal static class ModManifest
    {
        /// At most this many bytes are read.
        public const long MaxBytes = 4_000_000;

        /// The entries with a static ID and a version; null when it isn't a manifest.
        public static List<ManifestEntry>? Parse(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json, LauncherMetadata.Lenient);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || LauncherMetadata.Prop(doc.RootElement, "mods") is not { ValueKind: JsonValueKind.Array } mods) return null;
                var list = new List<ManifestEntry>();
                foreach (var e in mods.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    var id = LauncherMetadata.Str(e, "staticID");
                    var version = LauncherMetadata.Str(e, "version");
                    if (id == null || version == null) continue;
                    long.TryParse(LauncherMetadata.Str(e, "minimumSupportedBuild"), NumberStyles.None, CultureInfo.InvariantCulture, out var build);
                    var url = LauncherMetadata.Str(e, "downloadURL");
                    if (url != null && !Uri.TryCreate(url, UriKind.Absolute, out _)) url = null;
                    list.Add(new ManifestEntry(id, version, build, LauncherMetadata.Str(e, "modName") ?? id, LauncherMetadata.Str(e, "modDesc") ?? "", url));
                }
                return list;
            }
            catch (JsonException) { return null; }
        }

        /// A release asset that is a manifest by its name (Sgt_Imalas's `_ReleaseVersionInfoData.json`).
        public static bool IsManifestName(string assetName) =>
            assetName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && assetName.Contains("VersionInfo", StringComparison.OrdinalIgnoreCase);
    }

    /// A GitHub repository, and a release of it when the link named one.
    internal sealed record GitHubRepo(string Owner, string Name, string? Tag = null, string? Asset = null)
    {
        public string Full => Owner + "/" + Name;
        public string Page => $"https://github.com/{Owner}/{Name}/releases" + (Tag != null ? "/tag/" + Uri.EscapeDataString(Tag) : "");
    }

    /// GitHub links as players paste them, and the download mirror (docs/LAUNCHER.md, "Mirrors").
    internal static class GitHubLinks
    {
        static readonly Regex Part = new(@"^[A-Za-z0-9_.-]{1,100}$", RegexOptions.CultureInvariant);

        /// owner/repo (and the tag, and the asset of a download link) from a pasted link: a
        /// github.com link of the repository, its releases, a release or an asset; `owner/repo`;
        /// api.github.com's /repos/owner/repo; a prefix mirror's link that embeds a github.com
        /// link (`https://proxy.example/https://github.com/o/r/…`); or a host mirror's that keeps
        /// GitHub's path (`https://kkgithub.com/o/r/releases`). Null when it names no repository.
        public static GitHubRepo? Resolve(string? pasted)
        {
            var text = (pasted ?? "").Trim().Trim('<', '>', '"', '\'');
            if (text.Length == 0 || text.Length > 2000) return null;
            // A prefix mirror: the github.com link inside it (the last one).
            int at = text.LastIndexOf("github.com/", StringComparison.OrdinalIgnoreCase);
            string path;
            if (at >= 0 && (at == 0 || text[at - 1] is '/' or '.' or ':'))
            {
                bool api = at >= 4 && text.Substring(at - 4, 4).Equals("api.", StringComparison.OrdinalIgnoreCase);
                path = text[(at + "github.com/".Length)..];
                if (api)
                {
                    if (!path.StartsWith("repos/", StringComparison.OrdinalIgnoreCase)) return null;
                    path = path[6..];
                }
            }
            else if (!text.Contains("://", StringComparison.Ordinal) && !text.Contains('.', StringComparison.Ordinal) || Regex.IsMatch(text, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/?$"))
                path = text; // owner/repo
            else if (Uri.TryCreate(text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                path = u.AbsolutePath.TrimStart('/'); // a host mirror: GitHub's path on another host
            else return null;
            int cut = path.IndexOfAny(['?', '#']);
            if (cut >= 0) path = path[..cut];
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
            if (parts.Length < 2 || !Part.IsMatch(parts[0]) || !Part.IsMatch(parts[1])) return null;
            string owner = parts[0], name = parts[1];
            if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (name.Length == 0 || owner is "." or ".." || name is "." or "..") return null;
            string? tag = null, asset = null;
            if (parts.Length >= 4 && parts[2] == "releases" && parts[3] == "tag" && parts.Length >= 5) tag = parts[4];
            else if (parts.Length >= 6 && parts[2] == "releases" && parts[3] == "download") (tag, asset) = (parts[4], parts[5]);
            else if (parts.Length >= 5 && parts[2] == "releases" && parts[3] == "tags") tag = parts[4]; // the API's /releases/tags/T
            return new GitHubRepo(owner, name, tag, asset);
        }

        /// A github.com release asset's link (https://github.com/o/r/releases/download/T/NAME), else null.
        public static GitHubRepo? Asset(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && Resolve(url) is { Tag: not null, Asset: not null } r ? r : null;

        /// The mirror setting checked: an http(s) address without a query, its trailing '/' kept
        /// off; null when empty or not an address.
        public static string? MirrorPrefix(string? setting)
        {
            var s = (setting ?? "").Trim();
            if (s.Length == 0) return null;
            if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Query.Length > 0 || u.Fragment.Length > 0 || u.Host.Length == 0) return null;
            return s.TrimEnd('/');
        }

        /// Where a github.com download is fetched: through the mirror (its prefix, '/', the
        /// github.com link) when one is set, else the link itself. Only file bytes go through
        /// it; their SHA-256 comes from api.github.com.
        public static string Download(string url, string? mirror) => MirrorPrefix(mirror) is { } prefix ? prefix + "/" + url : url;
    }

    /// Release assets by name across versions: "SurvivalNotRequired_1.2.6.zip" and
    /// "SurvivalNotRequired_1.2.5.zip" are the same mod's.
    internal static class AssetNames
    {
        static readonly Regex Versionish = new(@"^(v|ver|version|u|build|b|r|rev)?\d+[a-z]?$", RegexOptions.CultureInvariant);

        /// The name in lower case without its extension and the parts that are version or build
        /// numbers ("v1", "1.2.6", "U57", "build763796", "2026-11-21"); "" when nothing is left.
        public static string Stem(string name)
        {
            var s = name.ToLowerInvariant();
            foreach (var ext in new[] { ".tar.gz", ".tgz", ".zip" })
                if (s.EndsWith(ext, StringComparison.Ordinal)) { s = s[..^ext.Length]; break; }
            var kept = s.Split(['-', '_', '.', ' ', '+', '(', ')', '[', ']'], StringSplitOptions.RemoveEmptyEntries).Where(p => !Versionish.IsMatch(p));
            return string.Join("-", kept);
        }

        public static bool Same(string assetName, string stem) => stem.Length > 0 && Stem(assetName) == stem;

        /// Release assets a mod can come in (.tar.gz is not read).
        public static bool IsZip(string name) => name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    }
}
