#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OniMoono.Host
{
    /// One release of Moono, as GitHub's releases API lists it.
    /// `Assets`: its assets' names and sizes (the GitHub updater installs only a release with
    /// moono-release.json); `Published`: when it was published (ISO 8601), "" when not known.
    [RunsRarely("once, for the update check")]
    internal sealed record MoonoRelease(string Tag, string Title, bool Prerelease, string Url, string Body, IReadOnlyList<(string Name, long Size)>? Assets = null,
        string Published = "")
    {
        /// Whether the GitHub updater can install it: its assets name moono-release.json.
        public bool HasReleaseFile => Assets?.Any(a => a.Name == "moono-release.json") == true;

        /// The size of its zip for `platform`, 0 when it has none.
        public long ArchiveSize(string platform) => Assets?.FirstOrDefault(a => a.Name.EndsWith($"-{platform}.zip", StringComparison.Ordinal)).Size ?? 0;
    }

    /// What the main menu's update badge shows: the newest release's tag and page, and the notes
    /// of every release newer than this build (TMP rich text, newest first); `Truncated` when
    /// the notes were cut to their line budget.
    internal sealed record UpdateFound(string Tag, string Url, string Notes, bool Truncated);

    /// "Check for updates" (on by default, Moono Tweaks' General section): one background request
    /// for Moono's releases list, kept for CacheFor in the oni-moono data folder, and the badge
    /// on the main menu when a newer release of this build's channel is out
    /// (OniMoono.GameTweaks.UpdateBadge). A build knows its release from the `MoonoRelease`
    /// assembly metadata (scripts/release.sh stamps the tag); a build without one (a developer's)
    /// checks nothing. A build for the current game looks at normal releases only, a build for a
    /// Steam beta (StartText.Updates) at pre-releases only; releases marked "Superseded" are
    /// skipped. Builds from before the U60 cut-over (docs/RELEASES.md) matched the same way, with
    /// U60 the beta: their U60 builds see only pre-releases, their U59 builds normal releases. An install
    /// from the Workshop item (a versioned install, docs/INSTALL-MODES.md) checks nothing: Steam
    /// updates the item and Moono installs from it at the next start. Failure of any kind shows
    /// no badge and logs one line. Plain .NET with no game types (the tests compile it in).
    ///
    /// ONI_UPDATE_RELEASES_URL: the releases list from elsewhere (`file://` path, plain path or
    /// http(s) URL; `none` checks nothing), never cached: scripts/run.sh sets `none`, test specs a
    /// fixture. ONI_UPDATE_TAG: the release this build counts as (tests).
    ///
    /// The list it read also gives the "Updated" badge its notes (UpdatedNotice), on GitHub
    /// installs, the first launches after Moono updated.
    [RunsRarely("once, for the update check")]
    internal static class UpdateCheck
    {
        public const string ReleasesUrl = "https://api.github.com/repos/tigin-backwards/oni-moono/releases";
        public static readonly TimeSpan CacheFor = TimeSpan.FromHours(6);
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
        /// The tooltip's budget in lines (a long bullet counts as the lines it wraps to, at
        /// about WrapAt characters).
        public const int MaxLines = 25, WrapAt = 60;

        /// `-u60`: an earlier form of the U60 beta's tags (they never shipped with it).
        static readonly Regex TagForm = new(@"^v?(\d{4}\.\d{2}\.\d{2}\.\d{2})(-u60)?$", RegexOptions.CultureInvariant);

        /// A tag's version, "2026.11.02.03", which compares as text; null for another form.
        public static string? Version(string tag) => TagForm.Match(tag.Trim()) is { Success: true } m ? m.Groups[1].Value : null;

        public static string CachePath(string persistentDataPath) => Path.Combine(persistentDataPath, "oni-moono", "update-check.json");

        public static List<MoonoRelease> Parse(string json)
        {
            var list = new List<MoonoRelease>();
            if (JsonText.Parse(json) is not JsonArray releases) throw new FormatException("the releases list is not a JSON array");
            foreach (var node in releases)
            {
                if (node is not JsonObject r) continue;
                if (r["draft"]?.GetValue<bool>() == true) continue;
                var tag = r["tag_name"]?.GetValue<string>();
                var url = r["html_url"]?.GetValue<string>();
                if (tag == null || url == null) continue;
                var assets = new List<(string, long)>();
                if (r["assets"] is JsonArray listed)
                    foreach (var a in listed)
                        if (a?["name"] is JsonValue name && name.TryGetValue<string>(out var n))
                            assets.Add((n, a["size"] is JsonValue size && size.TryGetValue<long>(out var bytes) ? bytes : 0));
                list.Add(new MoonoRelease(tag, r["name"]?.GetValue<string>() ?? tag, r["prerelease"]?.GetValue<bool>() ?? false, url,
                    r["body"]?.GetValue<string>() ?? "", assets, r["published_at"] is JsonValue p && p.TryGetValue<string>(out var published) ? published : ""));
            }
            return list;
        }

        /// The releases of this build's channel newer than `current`, newest first.
        public static List<MoonoRelease> Newer(IEnumerable<MoonoRelease> releases, string current, bool beta)
        {
            var ours = Version(current);
            if (ours == null) return [];
            return releases
                .Where(r => r.Prerelease == beta && Version(r.Tag) is { } v && string.CompareOrdinal(v, ours) > 0)
                .Where(r => !Superseded(r))
                .OrderByDescending(r => Version(r.Tag), StringComparer.Ordinal)
                .ToList();
        }

        /// A release marked superseded: in its title, or by its notes' first words
        /// ("**Superseded:** get the latest U60 build", as older U60 builds are marked). A mention
        /// further on ("replaces a superseded build") does not count.
        public static bool Superseded(MoonoRelease r) =>
            r.Title.Contains("Superseded", StringComparison.OrdinalIgnoreCase)
            || r.Body.TrimStart().TrimStart('*', '#', '>', ' ').StartsWith("Superseded", StringComparison.OrdinalIgnoreCase);

        public static UpdateFound? Find(IEnumerable<MoonoRelease> releases, string current, bool beta)
        {
            var newer = Newer(releases, current, beta);
            if (newer.Count == 0) return null;
            var notes = Notes(newer, out bool truncated);
            return new UpdateFound(newer[0].Tag, newer[0].Url, notes, truncated);
        }

        static readonly Regex Heading = new(@"^(?:\*\*(?<h>[^*]+)\*\*|#{1,6}\s+(?<h>.+?))\s*:?\s*$", RegexOptions.CultureInvariant);
        static readonly Regex Bullet = new(@"^(?<indent>\s*)[-*+]\s+(?<text>.+)$", RegexOptions.CultureInvariant);
        static readonly Regex Link = new(@"!?\[(?<text>[^\]]*)\]\([^)]*\)", RegexOptions.CultureInvariant);
        static readonly Regex Bold = new(@"\*\*(?<text>.+?)\*\*|__(?<text>.+?)__", RegexOptions.CultureInvariant);
        static readonly Regex Code = new(@"`(?<text>[^`]*)`", RegexOptions.CultureInvariant);

        /// The releases' notes as TMP rich text: each release's title in bold, then its sections
        /// (a line that is all bold, or a Markdown heading) and their bullets, nested bullets
        /// indented. Every other paragraph (who the build is for, how to install) is left out.
        /// Bold stays bold, links become their text, code its text. Cut after `maxLines` (the
        /// tooltip's MaxLines; int.MaxValue for the "Updated" dialog's, which shows them whole).
        public static string Notes(IReadOnlyList<MoonoRelease> releases, out bool truncated, int maxLines = MaxLines)
        {
            // Each line with its visible length (a release's title, a section, a bullet).
            var all = new List<(string Text, int Length)>();
            foreach (var release in releases)
            {
                if (all.Count > 0) all.Add(("", 0));
                all.Add(($"<size=125%><b>{Escape(release.Title)}</b></size>", release.Title.Length));
                foreach (var raw in release.Body.ReplaceLineEndings("\n").Split('\n'))
                {
                    var line = raw.TrimEnd();
                    // release.yml's build line starts the footer: it and the install steps after it
                    // are for the release page, not for what changed (as workshop-upload.py cuts it).
                    if (line.StartsWith("Built by GitHub Actions", StringComparison.Ordinal)) break;
                    if (Heading.Match(line) is { Success: true } h)
                        all.Add(($"<b>{Inline(h.Groups["h"].Value.Trim(), out int length)}</b>", length));
                    else if (Bullet.Match(line) is { Success: true } b)
                    {
                        bool nested = b.Groups["indent"].Value.Replace("\t", "  ").Length >= 2;
                        var body = Inline(b.Groups["text"].Value, out int length);
                        // Hanging indents: an indent part-way along the line moves the pen to it,
                        // so the text and its wrapped lines start there, not under the bullet.
                        all.Add(nested ? ($"<indent=1em>–<indent=2em>{body}</indent></indent>", length + 4)
                            : ($"•<indent=1em>{body}</indent>", length + 2));
                    }
                }
            }
            int kept = 0, lines = 0;
            for (; kept < all.Count; kept++)
            {
                int cost = Math.Max(1, (all[kept].Length + WrapAt - 1) / WrapAt);
                if (lines + cost > maxLines) break;
                lines += cost;
            }
            truncated = kept < all.Count;
            // A cut leaves no heading, blank line or bullet that introduces a list ("Text:")
            // hanging at the end.
            if (truncated)
                while (kept > 0 && (all[kept - 1].Length == 0 || all[kept - 1].Text.StartsWith("<b>", StringComparison.Ordinal)
                                    || all[kept - 1].Text.StartsWith("<size", StringComparison.Ordinal)
                                    || all[kept - 1].Text.EndsWith(":</indent>", StringComparison.Ordinal)))
                    kept--;
            return string.Join("\n", all.Take(kept).Select(l => l.Text));
        }

        /// A line's Markdown as TMP rich text; `length`: its visible characters.
        static string Inline(string markdown, out int length)
        {
            var plain = Code.Replace(Link.Replace(markdown, "${text}"), "${text}");
            length = Bold.Replace(plain, "${text}").Length;
            var parts = new StringBuilder();
            int at = 0;
            foreach (Match m in Bold.Matches(plain))
            {
                parts.Append(Escape(plain[at..m.Index])).Append("<b>").Append(Escape(m.Groups["text"].Value)).Append("</b>");
                at = m.Index + m.Length;
            }
            parts.Append(Escape(plain[at..]));
            return parts.ToString();
        }

        /// Text with no tags of its own: a `<` is shown as itself.
        static string Escape(string text) => text.Replace("<", "<noparse><</noparse>");

        /// This build's release tag: ONI_UPDATE_TAG, else the `MoonoRelease` assembly metadata;
        /// null for a build that is no release.
        public static string? CurrentTag()
        {
            var forced = Environment.GetEnvironmentVariable("ONI_UPDATE_TAG");
            if (!string.IsNullOrEmpty(forced)) return forced;
            foreach (var a in typeof(UpdateCheck).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false))
                if (a is System.Reflection.AssemblyMetadataAttribute { Key: "MoonoRelease", Value: { Length: > 0 } value }) return value;
            return null;
        }

        /// The Moono Tweaks screen's version label: "Moono " and the release's name as GitHub
        /// titles it (the tag without its `v` and an old `-u60`); for a build that is no release, its
        /// short commit (9 characters of the one the SDK stamps after `+` in the informational
        /// version); null with neither.
        public static string? VersionLabel(string? tag, string? informationalVersion)
        {
            if (!string.IsNullOrWhiteSpace(tag))
            {
                tag = tag.Trim();
                return "Moono " + (Version(tag) ?? (tag.StartsWith('v') ? tag[1..] : tag));
            }
            int plus = informationalVersion?.IndexOf('+') ?? -1;
            if (plus < 0 || plus + 1 >= informationalVersion!.Length) return null;
            var commit = informationalVersion[(plus + 1)..];
            return "Moono " + commit[..Math.Min(9, commit.Length)];
        }

        static UpdateFound? result;
        static List<MoonoRelease>? listed;
        static int done;

        /// The check's result: null while it runs, or when there is no newer release.
        public static UpdateFound? Result => Volatile.Read(ref result);
        /// The releases list the check read: null while it runs, or when it read none.
        public static List<MoonoRelease>? Listed => Volatile.Read(ref listed);
        public static bool Done => Volatile.Read(ref done) != 0;

        /// Starts the check on a background thread (once). `workshopSource`: the Workshop item a
        /// versioned install updates from (Install.VersionedStart.UpdatesFrom); Steam brings its
        /// updates, so nothing is checked. `updated`: Moono just updated (UpdatedNotice), so a
        /// cached list that lacks this build's release is fetched again, for its notes.
        public static void Start(string persistentDataPath, bool beta, Action<string> log, string? workshopSource, bool updated = false) =>
            Start(persistentDataPath, beta, log, workshopSource, CurrentTag(), Environment.GetEnvironmentVariable("ONI_UPDATE_RELEASES_URL"), updated);

        internal static void Start(string persistentDataPath, bool beta, Action<string> log, string? workshopSource, string? current, string? url,
            bool updated = false)
        {
            Volatile.Write(ref result, null);
            Volatile.Write(ref listed, null);
            Volatile.Write(ref done, 0);
            bool overridden = !string.IsNullOrEmpty(url);
            if (current == null || url == "none")
            {
                Volatile.Write(ref done, 1);
                return;
            }
            if (!string.IsNullOrEmpty(workshopSource))
            {
                log($"update check: not done, Steam updates this install from the Workshop item ({workshopSource})");
                Volatile.Write(ref done, 1);
                return;
            }
            Task.Run(async () =>
            {
                try
                {
                    var releases = await Releases(overridden ? url! : ReleasesUrl, overridden ? null : CachePath(persistentDataPath), DateTime.UtcNow,
                        updated ? Version(current) : null, Version(current));
                    Volatile.Write(ref listed, releases);
                    var found = Find(releases, current, beta);
                    Volatile.Write(ref result, found);
                    log(found == null ? $"update check: {current} is the newest" : $"update check: {found.Tag} is out (this build is {current})");
                }
                catch (Exception e)
                {
                    // Offline, rate-limited, a changed format: no badge, one line.
                    log($"update check: no answer ({e.GetType().Name}: {e.Message})");
                }
                finally
                {
                    Volatile.Write(ref done, 1);
                }
            });
        }

        /// The releases list for the launcher's What's new, whatever the check's setting: from
        /// the cache when it is young enough, else fetched (ONI_UPDATE_RELEASES_URL as above).
        public static Task<List<MoonoRelease>> ForNotes(string persistentDataPath)
        {
            var url = Environment.GetEnvironmentVariable("ONI_UPDATE_RELEASES_URL");
            if (url == "none") return Task.FromResult(new List<MoonoRelease>());
            bool overridden = !string.IsNullOrEmpty(url);
            return Releases(overridden ? url! : ReleasesUrl, overridden ? null : CachePath(persistentDataPath), DateTime.UtcNow, null,
                Version(CurrentTag() ?? ""));
        }

        /// The releases list: from the cache when it is younger than CacheFor (`cache` null: never
        /// cached) and Covers this build, else fetched (and cached).
        internal static async Task<List<MoonoRelease>> Releases(string url, string? cache, DateTime now, string? holding, string? running)
        {
            if (cache != null && ReadCache(cache, now) is { } cached && Covers(cached, holding, running)) return cached;
            string json;
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                using var http = new HttpClient { Timeout = Timeout };
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd("OniMoono-update-check");
                using var response = await http.SendAsync(request);
                response.EnsureSuccessStatusCode();
                json = await response.Content.ReadAsStringAsync();
            }
            else json = await File.ReadAllTextAsync(uri is { IsFile: true } ? uri.LocalPath : url);
            var releases = Parse(json);
            if (cache != null) WriteCache(cache, now, releases);
            return releases;
        }

        /// Whether a cached list is good for this build: it lists `holding` (a version; null: no
        /// need), and some release in it is no older than `running` (this build's version; null:
        /// none), so a release published after the list was read, then downloaded and started,
        /// is fetched for (once: the new list holds it). An older build missing from the list
        /// (GitHub's first page holds the newest 30) keeps the cache.
        internal static bool Covers(IReadOnlyList<MoonoRelease> cached, string? holding, string? running) =>
            (holding == null || cached.Any(r => Version(r.Tag) == holding))
            && (running == null || cached.Any(r => Version(r.Tag) is { } v && string.CompareOrdinal(v, running) >= 0));

        static List<MoonoRelease>? ReadCache(string path, DateTime now)
        {
            try
            {
                if (JsonText.Parse(File.ReadAllText(path)) is not JsonObject root) return null;
                var checkedAt = root["checked"]!.GetValue<DateTime>().ToUniversalTime();
                if (now - checkedAt > CacheFor || checkedAt > now) return null;
                return Parse(root["releases"]!.ToJsonString());
            }
            catch (Exception)
            {
                return null;
            }
        }

        static void WriteCache(string path, DateTime now, List<MoonoRelease> releases)
        {
            try
            {
                var list = new JsonArray();
                foreach (var r in releases)
                {
                    var assets = new JsonArray();
                    foreach (var (name, size) in r.Assets ?? []) assets.Add(new JsonObject { ["name"] = name, ["size"] = size });
                    list.Add(new JsonObject
                    {
                        ["tag_name"] = r.Tag, ["name"] = r.Title, ["prerelease"] = r.Prerelease, ["html_url"] = r.Url, ["body"] = r.Body,
                        ["published_at"] = r.Published, ["assets"] = assets
                    });
                }
                var root = new JsonObject { ["checked"] = now.ToUniversalTime(), ["releases"] = list };
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", root.ToJsonString(), new UTF8Encoding(false));
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
