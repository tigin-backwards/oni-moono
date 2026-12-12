#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using OniMoono.Host.Sandbox;

namespace OniMoono.Host.Launcher
{
    /// A refusal the sandbox recorded (the block log), summed up by mod, kind and target.
    internal sealed record Refusal(string Who, string Kind, string Target, int Count, DateTime Last);

    /// The Sandbox page's reading of what the player types and of the block log. Plain .NET (the
    /// tests compile it in).
    internal static class SandboxData
    {
        /// What the player typed as a website, as a policy entry: a host name, `*.domain` or a
        /// URL prefix (`https://example.org/files/`); a full URL with nothing after its host is its
        /// host. Null with `problem` when it isn't one.
        public static string? Entry(string typed, out string? problem)
        {
            var entry = typed.Trim();
            problem = null;
            if (entry.Length == 0) { problem = LauncherText.T("TYPE_A_WEBSITE"); return null; }
            if (Uri.TryCreate(entry, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" && (url.AbsolutePath is "/" or "") && url.Query.Length == 0)
                entry = url.Host;
            entry = entry.TrimEnd('/') is var bare && !bare.Contains("://", StringComparison.Ordinal) ? bare.ToLowerInvariant() : entry;
            if (Allowlist.EntryProblem(entry) is { } why) { problem = LauncherText.T("NOT_A_WEBSITE", why); return null; }
            return entry;
        }

        /// What the player typed or chose as a folder, as a policy entry (`folders`): a full path
        /// of this system's kind (`D:\Music`, `\\server\share`; `/home/me/Music`), quotes around it
        /// dropped, without a separator at its end, of a folder that exists (`exists`). Null with
        /// `problem` when it isn't one.
        public static string? FolderEntry(string typed, bool windows, Func<string, bool> exists, out string? problem)
        {
            problem = null;
            var path = typed.Trim();
            // Explorer's Copy as path quotes it.
            if (path.Length >= 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1].Trim();
            if (path.Length == 0) { problem = LauncherText.T("TYPE_A_FOLDER"); return null; }
            if (!(windows ? SandboxPolicy.IsWindowsFullPath(path) : SandboxPolicy.IsUnixFullPath(path)))
            {
                problem = LauncherText.T("NOT_A_FULL_PATH", windows ? @"D:\Music" : "/home/me/Music");
                return null;
            }
            if (windows) path = path.Replace('/', '\\');
            if (windows == OperatingSystem.IsWindows())
            {
                try { path = Path.GetFullPath(path); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    problem = LauncherText.T("NOT_A_FULL_PATH", windows ? @"D:\Music" : "/home/me/Music");
                    return null;
                }
            }
            path = WithoutEndSeparator(path, windows);
            if (!exists(path)) { problem = LauncherText.T("NO_SUCH_FOLDER", path); return null; }
            return path;
        }

        static string WithoutEndSeparator(string path, bool windows)
        {
            int root = windows ? (path.StartsWith(@"\\", StringComparison.Ordinal) ? 2 : 3) : 1;
            while (path.Length > root && (path[^1] == (windows ? '\\' : '/'))) path = path[..^1];
            return path;
        }

        /// The folder a folder or file refusal (the block log's `folder` and `file` kinds) would
        /// need: the folder itself, or the one holding the file (`isFolder`: the target is a
        /// folder). Null for other kinds, and for a target that isn't a full path of this
        /// system's kind ("(path not given)").
        public static string? FolderOf(Refusal r, bool windows, Func<string, bool> isFolder)
        {
            if (r.Kind is not ("folder" or "file")) return null;
            var path = r.Target;
            if (!(windows ? SandboxPolicy.IsWindowsFullPath(path) : SandboxPolicy.IsUnixFullPath(path))) return null;
            if (windows) path = path.Replace('/', '\\');
            path = WithoutEndSeparator(path, windows);
            if (r.Kind == "folder" || isFolder(path)) return path;
            int cut = path.LastIndexOf(windows ? '\\' : '/');
            var parent = path[..cut];
            // The root: `D:\`, `/`.
            return windows ? (parent.Length == 2 && parent[1] == ':' ? parent + "\\" : parent) : parent.Length == 0 ? "/" : parent;
        }

        /// How much of the player's files a folder gives mods, for a warning (never a refusal):
        /// a whole drive (`D:\`) or everything (`/`), the user's folder or one holding it, or one
        /// of the broad folders (Documents, Desktop, Downloads, AppData...) or one holding it.
        public enum Breadth { Narrow, Everything, Drive, Home, Broad }

        /// The folder's breadth and what it names (the drive, the broad folder's name).
        public static (Breadth Breadth, string Name) HowBroad(string path, bool windows, string home, IEnumerable<string> broad)
        {
            var how = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            char sep = windows ? '\\' : '/';
            var p = WithoutEndSeparator(windows ? path.Replace('/', '\\') : path, windows);
            if (windows ? p.Length == 3 && p[1] == ':' : p == "/") return windows ? (Breadth.Drive, p[..2].ToUpperInvariant()) : (Breadth.Everything, p);
            bool Holds(string other)
            {
                var o = WithoutEndSeparator(other, windows);
                return string.Equals(o, p, how) || o.StartsWith(p.EndsWith(sep) ? p : p + sep, how);
            }
            if (home.Length > 0 && Holds(home)) return (Breadth.Home, "");
            foreach (var folder in broad)
                if (folder.Length > 0 && Holds(folder)) return (Breadth.Broad, folder[(WithoutEndSeparator(folder, windows).LastIndexOf(sep) + 1)..]);
            return (Breadth.Narrow, "");
        }

        /// The policy's folder that shares `path` (the same folder or one above it), or null.
        public static PolicyFolder? Sharing(IEnumerable<PolicyFolder> folders, string path, bool windows)
        {
            var how = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            char sep = windows ? '\\' : '/';
            foreach (var f in folders)
            {
                var folder = f.Path;
                if (string.Equals(folder, path, how)) return f;
                var above = folder.EndsWith(sep) ? folder : folder + sep;
                if (path.StartsWith(above, how)) return f;
            }
            return null;
        }

        public static readonly TimeSpan RecentFor = TimeSpan.FromDays(7);

        /// The refusals of the last week (RecentFor), newest first: from the block log and the one
        /// before it, by mod, kind and target, counting the records that only count (`repeated`).
        public static List<Refusal> Refusals(string path, DateTime now)
        {
            var sums = new Dictionary<(string, string, string), (int Count, DateTime Last)>();
            var whoOf = new Dictionary<(string, string), string>();
            foreach (var file in new[] { path + ".1", path })
            {
                IEnumerable<string> lines;
                try { lines = File.Exists(file) ? File.ReadLines(file) : []; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                foreach (var line in lines)
                {
                    JsonObject? r;
                    try { r = JsonNode.Parse(line) as JsonObject; }
                    catch (System.Text.Json.JsonException) { continue; }
                    if (r == null) continue;
                    static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                    var kind = Text(r["kind"]) ?? "other";
                    var target = Text(r["target"]) ?? "";
                    if (!DateTime.TryParse(Text(r["time"]), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time)) continue;
                    if (now - time > RecentFor) continue;
                    int count = r["repeated"] is JsonValue rep && rep.TryGetValue<int>(out var n) ? n : 1;
                    // A count names no mod: it is the mod the kind and target were last told with.
                    var who = Text(r["mod"]) is { Length: > 0 } mod ? mod : Text(r["who"]) is { Length: > 0 } w ? w : null;
                    if (who != null) whoOf[(kind, target)] = who;
                    else who = whoOf.GetValueOrDefault((kind, target)) ?? LauncherText.T("UNKNOWN_MOD");
                    var key = (who, kind, target);
                    var (c, last) = sums.GetValueOrDefault(key);
                    sums[key] = (c + count, time > last ? time : last);
                }
            }
            return sums.Select(s => new Refusal(s.Key.Item1, s.Key.Item2, s.Key.Item3, s.Value.Count, s.Value.Last)).OrderByDescending(r => r.Last).ToList();
        }

    }
}
