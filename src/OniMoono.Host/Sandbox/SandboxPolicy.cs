#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Sandbox
{
    /// A folder the policy shares with the sandbox beyond the game's own (SandboxPlan).
    internal sealed record PolicyFolder(string Path, bool Write);

    /// How much the sandbox lets the game do (docs/SANDBOX.md, "The levels"), loosest first:
    /// off (no sandbox), relaxed (sandboxed, the internet open), standard (sandboxed, the game's
    /// sites, common mod sites and the policy's) and strict (sandboxed, the game's sites and the
    /// policy's).
    internal enum SandboxLevel { Off, Relaxed, Standard, Strict }

    internal static class SandboxLevels
    {
        public const string Off = "off", Relaxed = "relaxed", Standard = "standard", Strict = "strict";
        /// The names, loosest first (the Moono Tweaks row's choices, `--sandbox`, the policy's `level`).
        public static readonly string[] Names = [Off, Relaxed, Standard, Strict];

        public static string Name(SandboxLevel level) => Names[(int)level];

        public static SandboxLevel? Parse(string? name) => Array.IndexOf(Names, name) is int i and >= 0 ? (SandboxLevel)i : null;

        public static bool IsName(string? name) => Parse(name) != null;

        /// `to` lets the game do more than `from`: it needs the player's yes, outside the sandbox.
        public static bool Looser(SandboxLevel to, SandboxLevel from) => to < from;
    }

    /// The sandbox's policy (docs/SANDBOX.md, "The policy file"): the sandbox's level, the hosts
    /// the game may reach through the launcher and open in the browser, and extra folders. It
    /// lives in `%LOCALAPPDATA%\oni-moono\sandbox\policy.json`, a folder the sandbox is never
    /// granted, so only what runs outside it (the launcher, the player, a text editor) changes it.
    /// The game's own settings file (PlayerSettings) is the game's to write, and so only asks:
    /// SandboxStart decides.
    ///
    ///     { "version": 1, "level": "standard", "useDefaults": true,
    ///       "hosts": [ "api.example.com", "https://example.org/files/" ],
    ///       "openHosts": [ "example.org" ],
    ///       "folders": [ { "path": "D:\\Music", "access": "read" } ] }
    ///
    /// A file from before the levels has `"enabled": true|false` in place of `level`: true reads
    /// as strict (what it allowed: the game's sites and the policy's), false as off, and the
    /// launcher writes it back with `level` (Migrated).
    internal sealed class SandboxPolicy
    {
        public const int FormatVersion = 1;
        public SandboxLevel Level;
        /// Read from a file with `enabled` in place of `level`: the launcher writes it again.
        public bool Migrated;
        /// The built-in lists (Allowlist.DefaultFetch, DefaultOpen and, at standard and relaxed,
        /// ModFetch, ModOpen) apply too.
        public bool UseDefaults = true;
        public readonly List<string> Hosts = new();
        public readonly List<string> OpenHosts = new();
        public readonly List<PolicyFolder> Folders = new();
        /// Steam exports the table (steam-exports.json) doesn't list: refused (false, the
        /// default) or forwarded when the stand-in can carry them (`"steamUnknown": "forward"`).
        public bool SteamUnknownForward;
        /// Public multiplayer lobbies: off by default, when a lobby a mod makes public is made
        /// friends-only and the game joins only its friends' lobbies and those it was invited
        /// to; `"steamPublicLobbies": true` allows public lobbies and joining any (lobby browsers).
        public bool SteamPublicLobbies;

        public static string FolderIn(string localAppData) => Path.Combine(localAppData, "oni-moono", "sandbox");
        public static string PathIn(string localAppData) => Path.Combine(FolderIn(localAppData), "policy.json");

        /// The file, or the defaults (sandbox off) when there is none; a file that can't be read
        /// or parsed gives the defaults too, with the reason in `problem`, and is not overwritten
        /// until the launcher writes a change.
        public static SandboxPolicy Read(string path, out string? problem)
        {
            problem = null;
            if (!File.Exists(path)) return new SandboxPolicy();
            try
            {
                return Parse(File.ReadAllText(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                problem = e.Message;
                return new SandboxPolicy();
            }
        }

        public static SandboxPolicy Parse(string json)
        {
            var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                       ?? throw new FormatException("the policy is not a JSON object");
            var policy = new SandboxPolicy();
            if (root["version"] is JsonNode version && version.GetValue<int>() > FormatVersion)
                throw new FormatException($"the policy's version {version.GetValue<int>()} is newer than this Moono's ({FormatVersion})");
            if (root["level"] is JsonNode level)
            {
                var name = level.GetValue<string>();
                policy.Level = SandboxLevels.Parse(name) ?? throw new FormatException($"level \"{name}\" is not one of: {string.Join(", ", SandboxLevels.Names)}");
            }
            else if (root["enabled"] is JsonNode enabled)
            {
                policy.Level = enabled.GetValue<bool>() ? SandboxLevel.Strict : SandboxLevel.Off;
                policy.Migrated = true;
            }
            if (root["useDefaults"] is JsonNode useDefaults) policy.UseDefaults = useDefaults.GetValue<bool>();
            // "probation" (a level on trial, before the launcher chose the level): ignored, and
            // left out when the file is written again.
            foreach (var (key, list) in new[] { ("hosts", policy.Hosts), ("openHosts", policy.OpenHosts) })
                if (root[key] is JsonArray array)
                    foreach (var item in array)
                    {
                        var entry = item?.GetValue<string>()?.Trim() ?? throw new FormatException($"{key}: an entry is null");
                        if (Allowlist.EntryProblem(entry) is { } why) throw new FormatException($"{key}: \"{entry}\": {why}");
                        list.Add(entry);
                    }
            if (root["steamUnknown"] is JsonNode unknown)
            {
                var name = unknown.GetValue<string>();
                policy.SteamUnknownForward = name switch
                {
                    "refuse" => false,
                    "forward" => true,
                    _ => throw new FormatException($"steamUnknown \"{name}\" is not refuse or forward"),
                };
            }
            if (root["steamPublicLobbies"] is JsonNode lobbies) policy.SteamPublicLobbies = lobbies.GetValue<bool>();
            if (root["folders"] is JsonArray folders)
                foreach (var item in folders)
                {
                    if (item is not JsonObject folder) throw new FormatException("folders: an entry is not an object");
                    var path = folder["path"]?.GetValue<string>() ?? throw new FormatException("folders: an entry has no path");
                    var access = folder["access"]?.GetValue<string>() ?? "read";
                    if (access is not ("read" or "read-write")) throw new FormatException($"folders: \"{path}\": access \"{access}\" is not read or read-write");
                    if (!IsWindowsFullPath(path) && !(IsUnixFullPath(path) && !OperatingSystem.IsWindows())) throw new FormatException($"folders: \"{path}\" is not a full path");
                    policy.Folders.Add(new PolicyFolder(path, access == "read-write"));
                }
            return policy;
        }

        /// A full Linux path (`/…`): the policy's folders on Linux (a Windows one there is skipped
        /// by the launcher, with a line in the log).
        public static bool IsUnixFullPath(string path) => path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal);

        /// A full Windows path (`D:\…` or `\\server\…`), checked the same on any system.
        public static bool IsWindowsFullPath(string path) =>
            path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' || path.StartsWith(@"\\", StringComparison.Ordinal);

        public string ToJson()
        {
            var root = new JsonObject { ["version"] = FormatVersion, ["level"] = SandboxLevels.Name(Level), ["useDefaults"] = UseDefaults };
            root["hosts"] = new JsonArray(Hosts.Select(h => (JsonNode?)JsonValue.Create(h)).ToArray());
            root["openHosts"] = new JsonArray(OpenHosts.Select(h => (JsonNode?)JsonValue.Create(h)).ToArray());
            root["folders"] = new JsonArray(Folders.Select(f => (JsonNode?)new JsonObject { ["path"] = f.Path, ["access"] = f.Write ? "read-write" : "read" }).ToArray());
            if (SteamUnknownForward) root["steamUnknown"] = "forward";
            if (SteamPublicLobbies) root["steamPublicLobbies"] = true;
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        }

        /// The file written whole (a temporary file moved over it).
        /// A policy file that can't be read, kept beside its place (policy.json.unreadable) before
        /// a new one is written: the player's sites and folders are in it. The name it has now.
        public static string KeepUnreadable(string path)
        {
            var aside = path + ".unreadable";
            for (int i = 2; File.Exists(aside); i++) aside = $"{path}.unreadable-{i}";
            File.Move(path, aside);
            return aside;
        }

        public void Write(string path)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", ToJson(), new UTF8Encoding(false));
            File.Move(path + ".tmp", path, overwrite: true);
        }

        /// The entries the launcher fetches for the game at `level`: the built-in ones, the
        /// defaults (the game's sites; at standard and relaxed the mods' too), then the policy's.
        /// (At relaxed the game reaches the internet itself: these go unused.)
        public IEnumerable<string> FetchEntries(SandboxLevel level) =>
            Allowlist.BuiltInFetch.Concat(UseDefaults ? Allowlist.DefaultFetch.Concat(level is SandboxLevel.Standard or SandboxLevel.Relaxed ? Allowlist.ModFetch : []) : []).Concat(Hosts);

        /// The entries the launcher opens in the browser for the game at `level`.
        public IEnumerable<string> OpenEntries(SandboxLevel level) =>
            (UseDefaults ? Allowlist.DefaultOpen.Concat(level is SandboxLevel.Standard or SandboxLevel.Relaxed ? Allowlist.ModOpen : []) : []).Concat(OpenHosts);
    }

    /// Moono's own folders (its data folder, with the policy, the block log and the versioned
    /// installs, and its player's folder) against the policy's folders: whatever the policy
    /// says, the sandbox never writes them (docs/SANDBOX.md, "The policy file").
    internal static class OwnFolders
    {
        /// Moono's folder a policy folder shares, or null: one inside it (`Above`: the policy's
        /// folder holds it), or the policy's folder itself or one it is inside.
        public static (string Own, bool Above)? Overlap(string folder, IEnumerable<string> own, bool ignoreCase)
        {
            var f = Trim(folder);
            foreach (var o in own)
            {
                var m = Trim(o);
                if (Inside(m, f, ignoreCase)) return (o, true);
                if (Inside(f, m, ignoreCase) || string.Equals(f, m, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return (o, false);
            }
            return null;
        }

        /// What the log says of a policy folder shared for writing that shares Moono's folder.
        public static string Line(string folder, (string Own, bool Above) overlap, bool carvedOut) =>
            carvedOut
                ? $"sandbox: the policy's {folder} is shared to write but for Moono's folder {overlap.Own} in it, which stays read only: a mod could otherwise change Moono's policy, block log or programs"
                : $"sandbox: the policy's {folder} is shared to read only: it {(overlap.Above ? "holds" : "is in")} Moono's folder {overlap.Own}, which a mod could otherwise change (its policy, block log or programs)";

        static string Trim(string path)
        {
            var t = path.TrimEnd('/', '\\');
            return t.Length > 0 ? t : path[..Math.Min(1, path.Length)];
        }

        static bool Inside(string path, string folder, bool ignoreCase) =>
            path.Length > folder.Length && path.StartsWith(folder, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            && (path[folder.Length] is '/' or '\\' || folder[^1] is '/' or '\\');
    }

    /// Which URLs the sandboxed game may reach through the launcher (SandboxBroker), and open in
    /// the browser. An entry is a host name ("login.kleientertainment.com": https and http on
    /// their usual ports), a wildcard for the subdomains of one ("*.example.com", not the name
    /// itself), or a URL prefix ("https://example.org/files/": that scheme, host and port, and
    /// paths under that one, at a `/`).
    internal static class Allowlist
    {
        /// Always allowed: Moono's own update check (UpdateCheck), which the launcher fetches.
        public static readonly string[] BuiltInFetch = [UpdateCheck.ReleasesUrl];

        /// What the game itself reaches (each from its code, U60): the Klei account login
        /// (KleiAccount, ThreadedHttps), Klei items, the metrics the player agreed to, the main
        /// menu's news and its pictures (MotdDataFetchRequest), and the game's crash reports
        /// (KCrashReporter).
        public static readonly string[] DefaultFetch =
        [
            "login.kleientertainment.com",
            "items.kleientertainment.com",
            "oni.metrics.klei.com",
            "motd.klei.com",
            "klei-motd.klei.com",
            "games-feedback.klei.com",
        ];

        /// The pages the game opens in the browser (App.OpenWebURL, Application.OpenURL): Klei's
        /// forums, support and account pages, the DLC store pages, and the Workshop.
        public static readonly string[] DefaultOpen =
        [
            "forums.kleientertainment.com",
            "support.klei.com",
            "support.kleientertainment.com",
            "accounts.klei.com",
            "www.kleientertainment.com",
            // The DLC store pages, the Workshop's item pages and its browse pages (the mods,
            // language and scenario screens'), not the rest of Steam's sites (their link filter
            // goes on to any page).
            "https://store.steampowered.com/app",
            "https://steamcommunity.com/sharedfiles/filedetails",
            "https://steamcommunity.com/workshop/browse",
            "http://steamcommunity.com/workshop/browse",
            "store.epicgames.com",
            "www.wegame.com.cn",
        ];

        /// What common mods reach (from a scan of 2,860 Workshop mods, 2026-12): at standard and
        /// relaxed. GitHub's download hosts (files in repositories, gists, release downloads:
        /// version checks such as Sgt_Imalas's; they only serve content, and what is downloaded
        /// runs in the same sandbox), the Workshop's item details (mods that check for their own
        /// updates or list a collection), and the Workshop's pictures and downloads. GitHub's API,
        /// github.com and gist.github.com stay out: with a token in a mod they create gists, issues
        /// and files with the player's data.
        public static readonly string[] ModFetch =
        [
            "raw.githubusercontent.com",
            "gist.githubusercontent.com",
            "objects.githubusercontent.com",
            "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/",
            "cdn.steamusercontent.com",
            "images.steamusercontent.com",
        ];

        /// The pages common mods open in the browser (their source, their Discord, their
        /// Patreon), at standard and relaxed.
        public static readonly string[] ModOpen = ["github.com", "discord.gg", "www.patreon.com"];

        /// Why an entry can't be used; null when it can.
        public static string? EntryProblem(string entry)
        {
            if (entry.Length == 0) return "empty";
            if (entry.Contains("://", StringComparison.Ordinal))
            {
                if (!Uri.TryCreate(entry, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return "not an http or https URL";
                if (uri.Query.Length > 0 || uri.Fragment.Length > 0) return "a prefix has no query or fragment";
                return null;
            }
            var host = entry.StartsWith("*.", StringComparison.Ordinal) ? entry[2..] : entry;
            if (host.Contains('*')) return "a wildcard only as \"*.\" at the start";
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown) return "not a host name";
            return null;
        }

        /// The entry that allows `method` on `url` for the game's requests, or null: the entries
        /// as Match reads them, but Moono's own update check (BuiltInFetch) only for a GET or HEAD
        /// of its URL itself, as UpdateCheck asks it. Under it, GitHub's API takes a POST from any
        /// account (a reaction to a release), which would carry the game's data out.
        public static string? MatchFetch(Uri url, string method, IEnumerable<string> entries)
        {
            var list = entries as IReadOnlyCollection<string> ?? entries.ToList();
            if (Match(url, list.Where(e => Array.IndexOf(BuiltInFetch, e) < 0)) is { } entry) return entry;
            if (method is not ("GET" or "HEAD") || url.Query.Length > 0) return null;
            foreach (var builtIn in BuiltInFetch)
                if (list.Contains(builtIn) && Match(url, [builtIn]) != null && url.AbsolutePath == new Uri(builtIn).AbsolutePath) return builtIn;
            return null;
        }

        /// The entry that allows `url`, or null.
        public static string? Match(Uri url, IEnumerable<string> entries)
        {
            if (!url.IsAbsoluteUri || url.Scheme is not ("http" or "https") || url.UserInfo.Length > 0) return null;
            var host = url.IdnHost.TrimEnd('.').ToLowerInvariant();
            foreach (var entry in entries)
            {
                if (entry.Contains("://", StringComparison.Ordinal))
                {
                    if (!Uri.TryCreate(entry, UriKind.Absolute, out var prefix)) continue;
                    if (prefix.Scheme != url.Scheme || prefix.Port != url.Port || !string.Equals(prefix.IdnHost.TrimEnd('.'), host, StringComparison.OrdinalIgnoreCase)) continue;
                    var path = prefix.AbsolutePath;
                    var asked = url.AbsolutePath;
                    // A `/` or `\` written as %2F or %5C stays in the path, and servers read it as a
                    // separator: `PREFIX/..%2F..%2Fother` would reach any path of the host (Steam's
                    // link filter, from the Workshop's).
                    if (asked.Contains("%2F", StringComparison.OrdinalIgnoreCase) || asked.Contains("%5C", StringComparison.OrdinalIgnoreCase)) continue;
                    if (asked == path || path.EndsWith('/') && asked.StartsWith(path, StringComparison.Ordinal)
                        || !path.EndsWith('/') && asked.StartsWith(path + "/", StringComparison.Ordinal))
                        return entry;
                    continue;
                }
                if (!url.IsDefaultPort) continue;
                var name = entry.ToLowerInvariant();
                if (name.StartsWith("*.", StringComparison.Ordinal) ? host.EndsWith(name[1..], StringComparison.Ordinal) && host.Length > name.Length - 1 : host == name)
                    return entry;
            }
            return null;
        }
    }
}
