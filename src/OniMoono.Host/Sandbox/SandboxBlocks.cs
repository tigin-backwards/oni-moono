#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Sandbox
{
    /// One managed frame, as SandboxBlocks reads it: its method, its assembly's name and file.
    internal sealed record BlockFrame(string Method, string Assembly, string? Location);

    /// How often a refusal of one kind and target is told: in full 5 times, then counted, the
    /// count told at most every 10 minutes, so a mod that loops can't flood a log.
    internal sealed class BlockLimiter
    {
        public const int FullReports = 5;
        public static readonly TimeSpan CountEvery = TimeSpan.FromMinutes(10);

        public enum Telling { Full, Count, Quiet }

        /// Kinds and targets told apart; past them, new ones of a kind are counted together
        /// (`KIND (more targets)`), so a mod that loops over new targets can't grow the list or
        /// flood the logs.
        public const int MostKeys = 2_000;
        /// A key's length kept (a target can be a long URL or command line).
        public const int MostKeyLength = 512;

        sealed class Seen { public int Count; public int Untold; public DateTime LastTold; }
        readonly Dictionary<string, Seen> seen = new(StringComparer.Ordinal);

        /// What to do with one more refusal of `key` ("KIND TARGET"), and for Count how many went
        /// untold.
        public (Telling How, int Untold) Decide(string key, DateTime now)
        {
            if (key.Length > MostKeyLength) key = key[..MostKeyLength];
            lock (seen)
            {
                if (!seen.TryGetValue(key, out var s))
                {
                    if (seen.Count >= MostKeys)
                    {
                        int space = key.IndexOf(' ');
                        key = (space > 0 ? key[..space] : key) + " (more targets)";
                        if (!seen.TryGetValue(key, out s)) seen[key] = s = new Seen();
                    }
                    else seen[key] = s = new Seen();
                }
                s.Count++;
                if (s.Count <= FullReports)
                {
                    s.LastTold = now;
                    return (Telling.Full, 0);
                }
                s.Untold++;
                if (now - s.LastTold < CountEvery) return (Telling.Quiet, s.Untold);
                int untold = s.Untold;
                s.Untold = 0;
                s.LastTold = now;
                return (Telling.Count, untold);
            }
        }
    }

    /// The launcher's block log (docs/SANDBOX.md, "The block log"): `blocked.jsonl` beside the
    /// policy, where the sandbox has no grant. One JSON object a line: every refusal the
    /// launcher's broker made, and those the game reports over the pipe (SandboxBlocks), limited
    /// as BlockLimiter says. At 1 MB the file becomes `blocked.jsonl.1` (one kept).
    internal sealed class BlockLog
    {
        public const long MostBytes = 1_000_000;
        readonly string? path;
        readonly BlockLimiter limiter = new();
        public Func<DateTime> Now = () => DateTime.UtcNow;

        public BlockLog(string? path) => this.path = path;

        public static string PathIn(string localAppData) => Path.Combine(SandboxPolicy.FolderIn(localAppData), "blocked.jsonl");

        /// A record (kind and target needed); false when the limiter kept it out.
        public bool Add(JsonObject record)
        {
            var kind = record["kind"]?.GetValue<string>() ?? "?";
            var target = record["target"]?.GetValue<string>() ?? "?";
            var (how, untold) = limiter.Decide(kind + " " + target, Now());
            if (how == BlockLimiter.Telling.Quiet) return false;
            if (how == BlockLimiter.Telling.Count) record = new JsonObject { ["kind"] = kind, ["target"] = target, ["repeated"] = untold };
            record["time"] = Now().ToString("o");
            if (path == null) return true;
            lock (limiter)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > MostBytes) File.Move(path, path + ".1", overwrite: true);
                    File.AppendAllText(path, record.ToJsonString() + "\n", new UTF8Encoding(false));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
            return true;
        }
    }

    /// Inside the sandbox: who tried what the sandbox refused (docs/SANDBOX.md, "What the log
    /// says"). Each refusal is a line in Player.log, `sandbox blocked: KIND TARGET by WHO` with
    /// the first frames from the mod's under it, and a record sent to the launcher's block log
    /// (BlockLog). Telling never changes what the refused call does.
    internal static class SandboxBlocks
    {
        public const int Frames = 8;

        public static Action<string> Log = _ => { };
        /// Sends a record to the launcher (queued; null: none).
        public static Action<JsonObject>? Send;
        /// Folders whose code is the game's, Moono's or .NET's, not a mod's.
        public static string[] OwnFolders { get; set; } = [];
        /// The mods' folder (`Documents\Klei\OxygenNotIncluded\mods`).
        public static string? ModsFolder { get; set; }
        public static Func<DateTime> Now = () => DateTime.UtcNow;
        /// The launcher's block log, named once on each kind's first line.
        public static string? BlockLogPath { get; set; }

        static BlockLimiter limiter = new();
        static readonly HashSet<string> pointed = new(StringComparer.Ordinal);
        [ThreadStatic] static bool reporting;

        internal static void Reset()
        {
            limiter = new BlockLimiter();
            lock (pointed) pointed.Clear();
        }

        /// The frames of the current stack, without `skip` of the caller's own.
        public static List<BlockFrame> CurrentFrames(int skip)
        {
            var frames = new List<BlockFrame>();
            foreach (var f in new StackTrace(skip + 1, false).GetFrames())
            {
                var m = f.GetMethod();
                if (m == null) continue;
                // The telling's own frames (the exception watch) are not the caller.
                if (frames.Count == 0 && m.DeclaringType?.FullName == "System.Runtime.EH") continue;
                if (frames.Count == 0 && m.DeclaringType?.Namespace == typeof(SandboxBlocks).Namespace && m.DeclaringType?.FullName?.StartsWith("OniMoono.Host.Sandbox.TestSandboxProbe", StringComparison.Ordinal) != true) continue;
                var assembly = m.DeclaringType?.Assembly ?? m.Module.Assembly;
                // Harmony's replacement of a patched method: the patches it calls are frames of
                // their own.
                if (assembly.IsDynamic || m.DeclaringType == null) continue;
                string? location = null;
                try { location = assembly.IsDynamic ? null : assembly.Location; } catch (NotSupportedException) { }
                frames.Add(new BlockFrame($"{m.DeclaringType?.FullName ?? "?"}.{m.Name}", assembly.GetName().Name ?? "?", string.IsNullOrEmpty(location) ? null : location));
            }
            return frames;
        }

        /// The first frame of a mod: an assembly loaded from the mods' folder, else one from none of
        /// the game's, Moono's or .NET's folders (a mod loaded from bytes). -1 when none.
        internal static int FirstModFrame(IReadOnlyList<BlockFrame> frames, string? modsFolder, IReadOnlyList<string> ownFolders)
        {
            for (int i = 0; i < frames.Count; i++)
            {
                var location = frames[i].Location;
                if (location == null)
                {
                    // Harmony's and MonoMod's generated methods, the runtime's own: not a mod's.
                    var name = frames[i].Assembly;
                    if (name.Length == 0 || name is "?" or "System.Private.CoreLib" || name.StartsWith("HarmonySharedState", StringComparison.Ordinal)
                        || name.StartsWith("DMD", StringComparison.Ordinal) || name.StartsWith("MonoMod", StringComparison.Ordinal)) continue;
                    return i;
                }
                if (modsFolder != null && location.StartsWith(modsFolder, StringComparison.OrdinalIgnoreCase)) return i;
                if (!ownFolders.Any(f => location.StartsWith(f, StringComparison.OrdinalIgnoreCase))) return i;
            }
            return -1;
        }

        /// The mod a file belongs to: its title (mod.yaml's `title:`, else its folder's name) and
        /// Workshop ID when it is under mods\Steam\ID.
        internal static (string Name, string? WorkshopId) ModOf(string location, string? modsFolder)
        {
            if (modsFolder == null || !location.StartsWith(modsFolder, StringComparison.OrdinalIgnoreCase)) return (Path.GetFileNameWithoutExtension(location), null);
            var rest = location[modsFolder.Length..].TrimStart('\\', '/').Split('\\', '/');
            if (rest.Length < 3) return (Path.GetFileNameWithoutExtension(location), null);
            var root = Path.Combine(modsFolder, rest[0], rest[1]);
            string? workshop = rest[0].Equals("Steam", StringComparison.OrdinalIgnoreCase) && rest[1].All(char.IsAsciiDigit) ? rest[1] : null;
            return (TitleIn(root) ?? rest[1], workshop);
        }

        static readonly Dictionary<string, string?> titles = new(StringComparer.OrdinalIgnoreCase);

        static string? TitleIn(string root)
        {
            lock (titles)
            {
                if (titles.TryGetValue(root, out var cached)) return cached;
                string? title = null;
                try
                {
                    var yaml = Path.Combine(root, "mod.yaml");
                    if (File.Exists(yaml))
                        foreach (var line in File.ReadLines(yaml))
                            if (line.StartsWith("title:", StringComparison.Ordinal)) { title = line[6..].Trim().Trim('"', '\''); break; }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
                return titles[root] = title;
            }
        }

        /// Who the frames name: "MOD (Workshop ID, ASSEMBLY)", "the game or Moono (no mod's code
        /// on the stack)", or without managed frames "unknown (no managed caller)"; and the frames
        /// to show, from the mod's first.
        internal static (string Who, string? Mod, string? Assembly, string? WorkshopId, IReadOnlyList<string> Trace) Attribute(IReadOnlyList<BlockFrame>? frames, string? modsFolder, IReadOnlyList<string> ownFolders)
        {
            if (frames == null || frames.Count == 0) return ("unknown (no managed caller)", null, null, null, []);
            int first = FirstModFrame(frames, modsFolder, ownFolders);
            var shown = frames.Skip(Math.Max(0, first)).Take(Frames).Select(f => $"at {f.Method} ({f.Assembly})").ToList();
            if (first < 0) return ("the game or Moono (no mod's code on the stack)", null, null, null, shown);
            var frame = frames[first];
            var (name, workshop) = frame.Location != null ? ModOf(frame.Location, modsFolder) : (frame.Assembly, null);
            return ($"{name} ({(workshop != null ? "Workshop " + workshop + ", " : "")}{frame.Assembly})", name, frame.Assembly, workshop, shown);
        }

        /// The caller as the network broker's request carries it (who and the frames shown).
        public static (string Who, JsonObject Record) Caller(int skip)
        {
            var (who, mod, assembly, workshop, trace) = Attribute(CurrentFrames(skip + 1), ModsFolder, OwnFolders);
            return (who, Record("", "", "", null, who, mod, assembly, workshop, trace));
        }

        static JsonObject Record(string kind, string target, string detail, string? error, string who, string? mod, string? assembly, string? workshop, IReadOnlyList<string> trace) => new()
        {
            ["kind"] = kind, ["target"] = target, ["detail"] = detail, ["error"] = error, ["who"] = who, ["mod"] = mod,
            ["assembly"] = assembly, ["workshopId"] = workshop, ["stack"] = new JsonArray(trace.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
        };

        /// One refusal: its line (and trace) in Player.log and its record to the launcher, as the
        /// limiter says. `frames` null: the stack here (none when `managed` is false: a refusal seen
        /// without a managed caller). `error`: the Windows error or exception, as seen.
        /// `toLauncher` false: the launcher saw and recorded it itself (the network's).
        /// `caller`: the caller as Caller took it earlier (an async request's).
        public static void Report(string kind, string target, string detail, IReadOnlyList<BlockFrame>? frames = null, string? error = null,
            bool managed = true, bool toLauncher = true, JsonObject? caller = null)
        {
            if (reporting) return;
            reporting = true;
            try
            {
                var (how, untold) = limiter.Decide(kind + " " + target, Now());
                if (how == BlockLimiter.Telling.Quiet) return;
                if (how == BlockLimiter.Telling.Count)
                {
                    Log($"sandbox blocked: {kind} {target}: {untold} more times since the last line");
                    return;
                }
                var (who, mod, assembly, workshop, trace) = caller != null
                    ? (caller["who"]?.GetValue<string>() ?? "?", caller["mod"]?.GetValue<string>(), caller["assembly"]?.GetValue<string>(), caller["workshopId"]?.GetValue<string>(),
                        (IReadOnlyList<string>)(caller["stack"] as JsonArray ?? new JsonArray()).Select(n => n?.GetValue<string>() ?? "").ToList())
                    : Attribute(frames ?? (managed ? CurrentFrames(1) : null), ModsFolder, OwnFolders);
                bool first;
                lock (pointed) first = pointed.Add(kind);
                Log(Line(kind, target, who, detail, error, trace) + (first && BlockLogPath != null ? $"\n    (all blocks: {BlockLogPath})" : ""));
                if (toLauncher) Send?.Invoke(Record(kind, target, detail, error, who, mod, assembly, workshop, trace));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Telling must never change what the refused call does.
            }
            finally
            {
                reporting = false;
            }
        }

        internal static string Line(string kind, string target, string who, string detail, string? error, IEnumerable<string> trace)
        {
            var line = new StringBuilder($"sandbox blocked: {kind} {target} by {who}");
            if (detail.Length > 0) line.Append(": ").Append(detail);
            if (error != null) line.Append(" (").Append(error).Append(')');
            foreach (var t in trace) line.Append("\n    ").Append(t);
            return line.ToString();
        }

        /// The refusals .NET reports as exceptions, seen as they are thrown (AppDomain's
        /// FirstChanceException), on the thread that threw: a file or folder denied, a COM class
        /// refused, a socket refused. (A registry key's refusal names no key: SandboxChild tells
        /// those at RegistryKey's calls.) The exception goes on as it would.
        public static void WatchExceptions()
        {
            AppDomain.CurrentDomain.FirstChanceException += (_, args) =>
            {
                if (reporting) return;
                var (kind, target, error) = Classify(args.Exception);
                if (kind != null) Report(kind, target!, "", error: error);
            };
        }

        static readonly System.Text.RegularExpressions.Regex Quoted = new("'([^']+)'", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// What a refusal exception is about: (kind, target, error), or nulls for any other.
        internal static (string? Kind, string? Target, string? Error) Classify(Exception e)
        {
            static string Name(Exception x) => $"{x.GetType().Name}: {x.Message}";
            static string? QuotedIn(string message) => Quoted.Match(message) is { Success: true } m ? m.Groups[1].Value : null;
            switch (e)
            {
                case UnauthorizedAccessException u:
                {
                    var target = QuotedIn(u.Message);
                    // A registry key's: told at RegistryKey's call (SandboxChild).
                    if (u.Message.Contains("registry", StringComparison.OrdinalIgnoreCase) || target?.StartsWith("HKEY_", StringComparison.Ordinal) == true) return (null, null, null);
                    return ("file", target ?? "(path not given)", Name(u));
                }
                case System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AccessDenied } so:
                {
                    // Linux: a Unix socket's refusal names its path (or @name), a program's socket the sandbox doesn't share.
                    int at = so.Message.IndexOf(" /", StringComparison.Ordinal) is int slash and >= 0 ? slash : so.Message.IndexOf(" @", StringComparison.Ordinal);
                    if (at >= 0) return ("socket", so.Message[(at + 1)..], Name(so) + "; the sandbox shares only the display's, the sound server's and the launcher's sockets");
                    return ("network", "a socket", Name(so) + "; only HTTP through .NET's handlers reaches the network");
                }
                case System.Runtime.InteropServices.COMException c when (uint)c.HResult is 0x80070005 or 0x80004015:
                    return ("com", "a COM class", $"0x{(uint)c.HResult:x8}: {c.Message}");
                default:
                    return (null, null, null);
            }
        }
    }
}
