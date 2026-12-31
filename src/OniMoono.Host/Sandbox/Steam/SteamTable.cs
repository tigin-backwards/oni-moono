#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Sandbox.Steam
{
    /// What the sandbox does with one Steam export (steam-exports.json, docs/SANDBOX.md "Steam").
    internal enum ExportClass : byte { Refuse, Forward, Check, Local }

    /// The reviewed table: each export's class and why, and the callbacks the broker passes on.
    /// An export the table doesn't list is refused, or with the policy's `"steamUnknown":
    /// "forward"` forwarded when the stand-in can carry it. An export whose signature changed since
    /// the stand-in was generated (SteamRecord) is refused whatever the table says. The broker
    /// decides with this table; the game gets the broker's classes.
    internal sealed class SteamTable
    {
        public readonly ExportClass[] Classes;
        public readonly string[] Why;
        public readonly HashSet<int> Callbacks;

        SteamTable(ExportClass[] classes, string[] why, HashSet<int> callbacks)
        {
            Classes = classes;
            Why = why;
            Callbacks = callbacks;
        }

        /// The table shipped in the host (steam-exports.json, an embedded resource).
        public static string Embedded()
        {
            using var stream = typeof(SteamTable).Assembly.GetManifestResourceStream("steam-exports.json")
                               ?? throw new InvalidOperationException("steam-exports.json is not in the host");
            return new StreamReader(stream).ReadToEnd();
        }

        public static ExportClass ParseClass(string name) => name switch
        {
            "forward" => ExportClass.Forward,
            "check" => ExportClass.Check,
            "local" => ExportClass.Local,
            "refuse" => ExportClass.Refuse,
            _ => throw new FormatException($"\"{name}\" is not forward, check, local or refuse"),
        };

        /// The rows of `json`: export -> (class, why).
        public static Dictionary<string, (ExportClass Class, string Why)> Rows(string json, out HashSet<int> callbacks)
        {
            var root = JsonText.Parse(json) as JsonObject ?? throw new FormatException("the Steam table is not a JSON object");
            var rows = new Dictionary<string, (ExportClass, string)>(StringComparer.Ordinal);
            foreach (var (name, value) in root["exports"] as JsonObject ?? throw new FormatException("the Steam table has no exports"))
            {
                if (value is not JsonArray row || row.Count != 2) throw new FormatException($"{name}: not [class, why]");
                rows[name] = (ParseClass(row[0]!.GetValue<string>()), row[1]!.GetValue<string>());
            }
            callbacks = new HashSet<int>();
            if (root["callbacks"] is JsonObject list)
                foreach (var (id, _) in list) callbacks.Add(int.Parse(id, System.Globalization.CultureInfo.InvariantCulture));
            return rows;
        }

        /// The classes for this start: the table's rows; `unknownForward` for those it doesn't
        /// list; `changed` (export -> why) refused; `missing` (exports Valve's library lacks)
        /// refused; and whatever the stand-in can't carry or answer refused.
        public static SteamTable Make(string json, bool unknownForward, IReadOnlyDictionary<string, string>? changed = null, ISet<string>? missing = null,
            Func<int, bool>? answeredInGame = null)
        {
            var rows = Rows(json, out var callbacks);
            int n = SteamExports.All.Length;
            var classes = new ExportClass[n];
            var why = new string[n];
            for (int i = 0; i < n; i++)
            {
                var e = SteamExports.All[i];
                if (rows.TryGetValue(e.Name, out var row)) (classes[i], why[i]) = row;
                else if (unknownForward) (classes[i], why[i]) = (ExportClass.Forward, "not in the table; forwarded (the policy's steamUnknown)");
                else (classes[i], why[i]) = (ExportClass.Refuse, "not in the table of Steam calls the sandbox allows");
                if (changed != null && changed.TryGetValue(e.Name, out var change))
                    (classes[i], why[i]) = (ExportClass.Refuse, "signature changed since the broker was generated: " + change);
                else if (classes[i] is ExportClass.Forward or ExportClass.Check && !e.Carried)
                    (classes[i], why[i]) = (ExportClass.Refuse, "the stand-in can't carry its pointers to the broker");
                else if (classes[i] is ExportClass.Forward or ExportClass.Check && missing != null && missing.Contains(e.Name))
                    (classes[i], why[i]) = (ExportClass.Refuse, "the game's steam_api64 doesn't have it");
                else if (classes[i] == ExportClass.Forward && Array.Exists(e.Params, p => p.Type == "SteamNetworkingConfigValue_t"))
                    (classes[i], why[i]) = (ExportClass.Refuse, "connection options, which can hold callbacks, pass only through the broker's checks");
                else if (classes[i] == ExportClass.Check && !SteamChecks.Has(e.Name))
                    (classes[i], why[i]) = (ExportClass.Refuse, "listed as checked, but the broker has no check for it");
                else if (classes[i] == ExportClass.Local && answeredInGame != null && !answeredInGame(i))
                    (classes[i], why[i]) = (ExportClass.Refuse, "listed as answered in the game, but the stand-in has no answer for it");
            }
            return new SteamTable(classes, why, callbacks);
        }

        /// The classes as bytes (the hand-over to the game), and back.
        [RunsRarely("at start-up")]
        public byte[] ClassBytes() => Classes.Select(c => (byte)c).ToArray();

        [RunsRarely("at start-up")]
        public static ExportClass[] FromBytes(byte[] bytes) =>
            bytes.Length == SteamExports.All.Length && bytes.All(b => b <= (byte)ExportClass.Local) ? bytes.Select(b => (ExportClass)b).ToArray()
                : throw new InvalidDataException($"{bytes.Length} classes for {SteamExports.All.Length} exports");

        [RunsRarely("at start-up")]
        public string Count() =>
            $"{Classes.Count(c => c == ExportClass.Forward)} forwarded, {Classes.Count(c => c == ExportClass.Check)} checked, "
            + $"{Classes.Count(c => c == ExportClass.Local)} answered in the game, {Classes.Count(c => c == ExportClass.Refuse)} refused";
    }
}
