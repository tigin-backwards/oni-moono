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
