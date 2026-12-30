#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OniMoono.Host.Launcher;

namespace OniMoono.Host
{
    /// The launcher's Updates (docs/LAUNCHER.md, "Mod updates" and "Paused mods and Manual"):
    /// - In game: the original game's own updating (its start-up sync).
    /// - Before Play: the launcher updates the mods before the game starts (its sync, the
    ///   verified-mod-updates tweak).
    /// - Manual: nothing updates a Workshop mod but the player's Update.
    /// A Workshop mod can also be paused (In game and Before Play): it is held at its installed
    /// copy. A held mod is held against every updater through the Steamworks.NET port
    /// (Steamworks.MoonoModHolds), which the game and every mod use.
    [RunsRarely("at start-up")]
    internal static class ModHolds
    {
        public enum Mode { InGame, BeforePlay, Manual }

        public const string InGameName = "in-game", BeforePlayName = "before-play", ManualName = "manual";
        public static readonly string[] Names = [InGameName, BeforePlayName, ManualName];
        public static bool IsName(string value) => Names.Contains(value);

        /// The settings file's mode: `modUpdates`, else the older `updateModsBeforePlay` (true:
        /// Before Play; false or missing: In game).
        public static Mode ModeOf(PlayerSettings s) => s.ModUpdates switch
        {
            BeforePlayName => Mode.BeforePlay,
            ManualName => Mode.Manual,
            InGameName => Mode.InGame,
            _ => s.UpdateModsBeforePlay == true ? Mode.BeforePlay : Mode.InGame,
        };

        /// Sets the mode in `s`: `modUpdates` (none for In game), and `updateModsBeforePlay` true
        /// for Before Play only, which an older Moono reads the same way.
        public static void SetMode(PlayerSettings s, Mode mode)
        {
            s.ModUpdates = mode switch { Mode.BeforePlay => BeforePlayName, Mode.Manual => ManualName, _ => null };
            s.UpdateModsBeforePlay = mode == Mode.BeforePlay ? true : null;
        }

        /// A Workshop mod is held: every one in Manual, the paused ones otherwise.
        public static bool Held(Mode mode, IReadOnlySet<ulong> paused, ulong id) => id != 0 && (mode == Mode.Manual || paused.Contains(id));

        /// A pause shows (its row's button, its status, the Paused tab) outside Manual only: in
        /// Manual every mod is held, and the pauses come back when the player leaves it.
        public static bool ShowsPaused(Mode mode, IReadOnlySet<ulong> paused, ulong id) => mode != Mode.Manual && id != 0 && paused.Contains(id);

        /// The launcher updates a mod with a newer upload by itself (Before Play): not when held.
        public static bool UpdatesBeforePlay(Mode mode, IReadOnlySet<ulong> paused, ulong id) => mode == Mode.BeforePlay && !Held(mode, paused, id);

        /// Out of date as the Mods page counts it: a newer upload that the mode would take, or
        /// that the player takes in Manual. A paused mod (outside Manual) is listed as Paused.
        public static bool OutOfDate(Mode mode, IReadOnlySet<ulong> paused, ulong id, bool newerUpload) => newerUpload && !ShowsPaused(mode, paused, id);

        /// One held mod: its Workshop ID, its name, its installed copy's upload time
        /// (label.version) and the game's copy's folder.
        public sealed record Hold(ulong Id, string Name, uint Version, string Folder);

        /// The mods held at this start: mods.json's Workshop entries that are installed (status
        /// Installed, with an upload time), held by the mode and the pauses. Moono's own Workshop
        /// item (`isMoonoItem`, by the game's copy's folder) is no mod and never held. An entry
        /// with another status (one the game reinstalls, installs or removes at its start) isn't
        /// held: its copy is no settled one.
        public static List<Hold> Compute(Mode mode, IReadOnlySet<ulong> paused, ModsFile? list, string gameSettings, Func<string, bool> isMoonoItem)
        {
            var held = new List<Hold>();
            if (list == null) return held;
            foreach (var e in list.Entries)
            {
                if (e.Platform != ModsFile.Steam || !ulong.TryParse(e.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) continue;
                if (!Held(mode, paused, id) || e.Status != 1 || e.Version <= 0 || e.Version > uint.MaxValue) continue;
                var folder = Path.Combine(gameSettings, "mods", "Steam", e.Id);
                if (isMoonoItem(folder)) continue;
                held.Add(new Hold(id, RichText.Strip(e.Title), (uint)e.Version, folder));
            }
            return held;
        }

        /// The Player.log line at the start: the mode, and each paused mod with its kept copy's
        /// upload time (the newest upload follows in a line of its own once a query names it).
        public static string Line(Mode mode, IReadOnlySet<ulong> paused, IReadOnlyList<Hold> held)
        {
            string name = mode switch { Mode.BeforePlay => "Before Play", Mode.Manual => "Manual", _ => "In game" };
            if (mode == Mode.Manual) return $"mods: updates {name}: {held.Count} Workshop mods held at their installed copies";
            var shown = held.Where(h => paused.Contains(h.Id)).ToList();
            if (shown.Count == 0) return $"mods: updates {name}, none paused" + (paused.Count > 0 ? $" ({paused.Count} paused, none installed)" : "");
            return $"mods: updates {name}, {shown.Count} paused: " + string.Join("; ", shown.Select(h => $"{h.Name} (Workshop {h.Id}) kept {Date(h.Version)}"));
        }

        public static string Date(uint unix) => DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
    }
}
