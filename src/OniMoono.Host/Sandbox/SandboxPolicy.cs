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

    /// The sandbox's policy (docs/SANDBOX.md, "The policy file"): whether the game runs in the
    /// sandbox, the hosts it may reach through the launcher and open in the browser, and extra
    /// folders. It lives in `%LOCALAPPDATA%\oni-moono\sandbox\policy.json`, a folder the sandbox
    /// is never granted, so only what runs outside it (the launcher, the player, a text editor)
    /// changes it. The game's own settings file (PlayerSettings) is the game's to write, and
    /// so only asks: SandboxStart decides.
    ///
    ///     { "version": 1, "enabled": true, "useDefaults": true,
    ///       "hosts": [ "api.example.com", "https://example.org/files/" ],
    ///       "openHosts": [ "example.org" ],
    ///       "folders": [ { "path": "D:\\Music", "access": "read" } ] }
    internal sealed class SandboxPolicy
    {
        public const int FormatVersion = 1;
        public bool Enabled;
        /// The built-in list (Allowlist.DefaultFetch, DefaultOpen) applies too.
        public bool UseDefaults = true;
        public readonly List<string> Hosts = new();
        public readonly List<string> OpenHosts = new();
        public readonly List<PolicyFolder> Folders = new();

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
            if (root["enabled"] is JsonNode enabled) policy.Enabled = enabled.GetValue<bool>();
            if (root["useDefaults"] is JsonNode useDefaults) policy.UseDefaults = useDefaults.GetValue<bool>();
            foreach (var (key, list) in new[] { ("hosts", policy.Hosts), ("openHosts", policy.OpenHosts) })
                if (root[key] is JsonArray array)
                    foreach (var item in array)
                    {
                        var entry = item?.GetValue<string>()?.Trim() ?? throw new FormatException($"{key}: an entry is null");
                        if (Allowlist.EntryProblem(entry) is { } why) throw new FormatException($"{key}: \"{entry}\": {why}");
                        list.Add(entry);
                    }
            if (root["folders"] is JsonArray folders)
                foreach (var item in folders)
                {
                    if (item is not JsonObject folder) throw new FormatException("folders: an entry is not an object");
                    var path = folder["path"]?.GetValue<string>() ?? throw new FormatException("folders: an entry has no path");
                    var access = folder["access"]?.GetValue<string>() ?? "read";
                    if (access is not ("read" or "read-write")) throw new FormatException($"folders: \"{path}\": access \"{access}\" is not read or read-write");
                    if (!IsWindowsFullPath(path)) throw new FormatException($"folders: \"{path}\" is not a full path");
                    policy.Folders.Add(new PolicyFolder(path, access == "read-write"));
                }
            return policy;
        }

        /// A full Windows path (`D:\…` or `\\server\…`), checked the same on any system.
        public static bool IsWindowsFullPath(string path) =>
            path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' || path.StartsWith(@"\\", StringComparison.Ordinal);

        public string ToJson()
        {
            var root = new JsonObject { ["version"] = FormatVersion, ["enabled"] = Enabled, ["useDefaults"] = UseDefaults };
            root["hosts"] = new JsonArray(Hosts.Select(h => (JsonNode?)JsonValue.Create(h)).ToArray());
            root["openHosts"] = new JsonArray(OpenHosts.Select(h => (JsonNode?)JsonValue.Create(h)).ToArray());
            root["folders"] = new JsonArray(Folders.Select(f => (JsonNode?)new JsonObject { ["path"] = f.Path, ["access"] = f.Write ? "read-write" : "read" }).ToArray());
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        }

        /// The file written whole (a temporary file moved over it).
        public void Write(string path)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", ToJson(), new UTF8Encoding(false));
            File.Move(path + ".tmp", path, overwrite: true);
        }

        /// The entries the launcher fetches for the game: the built-in ones, then the policy's.
        public IEnumerable<string> FetchEntries() => Allowlist.BuiltInFetch.Concat(UseDefaults ? Allowlist.DefaultFetch : []).Concat(Hosts);

        /// The entries the launcher opens in the browser for the game.
        public IEnumerable<string> OpenEntries() => (UseDefaults ? Allowlist.DefaultOpen : []).Concat(OpenHosts);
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
            "store.steampowered.com",
            "steamcommunity.com",
            "store.epicgames.com",
            "www.wegame.com.cn",
        ];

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
