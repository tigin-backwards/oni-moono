#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace OniMoono.Host.Launcher
{
    /// The game's start-up sync of its Workshop mods done by the launcher first, from what Steam
    /// already has on disk (docs/LAUNCHER.md, "Mods", Sync), so the game's own finds nothing to do
    /// and has no reason to ask for a restart. It decides as the game does (U60-766861):
    /// KMod.Steam.UpdateMods makes a mod of each installed subscribed item (KMod.Steam.MakeMod:
    /// label.version the upload's rtimeUpdated, Steam's folder or zip) and calls
    /// KMod.Manager.Subscribe, which reinstalls the mods.json entry from it when its
    /// label.version or its kinds of content differ or its status is NotInstalled,
    /// ReinstallPending or CannotInstall (an UninstallPending one is uninstalled first,
    /// KMod.Manager.LoadModDBAndInitialize, then installed again) — asking for a restart instead
    /// when the mod is on; KMod.Manager.Sanitize then unsubscribes every entry no item matched
    /// (KMod.Manager.Unsubscribe: off, its folder deleted, the entry removed; UninstallPending
    /// when the folder can't be deleted). Local and Dev mods: nothing (the game only marks them
    /// Installed). Steam's copy is used only when Steam says it is installed, not downloading or
    /// out of date, and its install is the upload the details name (ModUpdates.SteamCurrent's
    /// test), so label.version and the copy never disagree; newer uploads stay with Update.
    internal static class WorkshopSync
    {
        public const int NotInstalled = 0, Installed = 1, UninstallPending = 2, ReinstallPending = 3, CannotInstall = 4, Corrupted = 5;

        public enum Kind { None, Reinstall, Remove }

        /// One entry's step: what and why; for Reinstall the source (Steam's folder or zip) and
        /// the upload's details.
        /// `Off`: installed anew, as the game leaves one it uninstalled at its start, turned off.
        public readonly record struct Step(Kind Kind, string Why, string? Source = null, WorkshopDetails? Details = null, bool Off = false);

        /// The kinds of content the game finds in a copy (ModArchive.ContentKinds); null when it
        /// can't be read.
        public static string? Kinds(string path)
        {
            if (!Directory.Exists(path) && !File.Exists(path)) return "";
            try { return ModArchive.ContentKinds(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
        }

        /// The subscriptions to add (ModUpdates.Add) now: the rows not in mods.json yet (Pending)
        /// that no add has started for, with Update before Play on only.
        public static List<ulong> ToAdd(bool updateBeforePlay, IEnumerable<(ulong Id, bool Pending)> rows, ModUpdates updates) =>
            !updateBeforePlay ? [] : rows.Where(r => r.Pending && r.Id != 0 && updates.Of(r.Id) == null).Select(r => r.Id).ToList();

        /// What the game's start would do to a Workshop entry, done now: `subscribed` Steam's
        /// subscribed items, `item` and `details` the entry's, `installPath` its mods/Steam/ID.
        public static Step Decide(ModsFile.Entry e, IReadOnlySet<ulong> subscribed, WorkshopItem? item, WorkshopDetails? details, string installPath, Func<string, string?>? kinds = null)
        {
            kinds ??= Kinds;
            if (e.Platform != ModsFile.Steam || !ulong.TryParse(e.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return new(Kind.None, "not a Workshop mod");
            // Sanitize's Unsubscribe: an entry no subscribed item matches.
            if (!subscribed.Contains(id)) return new(Kind.Remove, "unsubscribed");
            if (e.Status == Corrupted) return new(Kind.None, "corrupt (the game downloads it again)");
            // MakeMod takes only an installed item; a download or update is Steam's and Update's.
            if (item == null || (item.State & WorkshopItem.Installed) == 0 || item.Busy || item.Outdated || item.Folder == null)
                return new(Kind.None, "Steam has no current install");
            if (!Directory.Exists(item.Folder) && !File.Exists(item.Folder)) return new(Kind.None, "Steam's install is missing");
            if (details is not { Updated: > 0, OnWorkshop: true } d) return new(Kind.None, "no details");
            if (item.InstalledAt + ModUpdates.Margin < d.Updated) return new(Kind.None, "Steam's install is older than the upload");
            // Subscribe's tests: label.version, then the status, then the kinds of content.
            // (UninstallPending: uninstalled and removed at the start, then added anew, off.)
            if (e.Status == UninstallPending) return new(Kind.Reinstall, "uninstall pending", item.Folder, d, Off: true);
            if (e.Version != d.Updated) return new(Kind.Reinstall, $"label.version {e.Version}, the upload's {d.Updated}", item.Folder, d);
            if (e.Status is NotInstalled or ReinstallPending or CannotInstall) return new(Kind.Reinstall, $"status {e.Status}", item.Folder, d);
            string? steams = kinds(item.Folder), ours = kinds(installPath);
            if (steams == null || ours == null) return new(Kind.None, "its files can't be read");
            if (steams != ours) return new(Kind.Reinstall, $"content \"{ours}\", Steam's \"{steams}\"", item.Folder, d);
            return new(Kind.None, "current");
        }

        /// The pass: each Workshop entry of mods.json decided and done (Reinstall: the update's
        /// install, GameModCopy.Install, and its record; Remove: GameModCopy.Remove), one log line
        /// a change. Skipped while the game runs, and for the items in `busy` (an update or an add
        /// running), and with Update before Play off (`updateBeforePlay`: the launcher then
        /// leaves it all to the game). True when something changed.
        public static bool Run(bool updateBeforePlay, string gameSettings, IGameCopy game, IWorkshop steam, IReadOnlySet<ulong> subscribed, IReadOnlyDictionary<ulong, WorkshopDetails> details, Func<ulong, bool> busy, Action<string> log) =>
            Run(updateBeforePlay, gameSettings, game, id => steam.Item(id), subscribed, details, busy, log);

        /// Moono's own Workshop item (docs/INSTALL-MODES.md), which is no mod: the game's mod
        /// manager leaves it out (OwnWorkshopItem), and so does the launcher. Told by its marker
        /// (MoonoItemMarker) in Steam's install, else in the game's copy (`gameCopy`); an item
        /// with neither on disk yet isn't known to be it.
        public static bool IsMoonoItem(WorkshopItem? item, string? gameCopy) =>
            item?.Folder is { } f && Directory.Exists(f) ? OniMoono.GameTweaks.MoonoItemMarker.IsMoonoItem(f)
            : gameCopy != null && OniMoono.GameTweaks.MoonoItemMarker.IsMoonoItem(gameCopy);

        /// The pass with Steam's items as `item` gives them (a snapshot taken on the window's
        /// thread, for a pass on FileWork's).
        public static bool Run(bool updateBeforePlay, string gameSettings, IGameCopy game, Func<ulong, WorkshopItem?> item, IReadOnlySet<ulong> subscribed, IReadOnlyDictionary<ulong, WorkshopDetails> details, Func<ulong, bool> busy, Action<string> log)
        {
            if (!updateBeforePlay || game.GameRunning()) return false;
            var list = ModsFile.Read(ModsFile.PathIn(gameSettings), out var problem);
            if (list == null)
            {
                log($"launcher: sync: mods.json not read: {problem}");
                return false;
            }
            bool changed = false;
            foreach (var e in list.Entries.ToList())
            {
                if (e.Platform != ModsFile.Steam || !ulong.TryParse(e.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || busy(id)) continue;
                var installPath = Path.Combine(gameSettings, "mods", "Steam", e.Id);
                var steamItem = item(id);
                // (Never added, copied or removed: the original game runs its loader from its copy.)
                if (IsMoonoItem(steamItem, installPath)) continue;
                var step = Decide(e, subscribed, steamItem, details.GetValueOrDefault(id), installPath);
                switch (step.Kind)
                {
                    case Kind.Reinstall:
                        if (game.Install(id, step.Source!, step.Details!.Updated) is { } why) { log($"launcher: sync: {RichText.Strip(e.Title)} ({id}) not reinstalled ({step.Why}): {why}"); continue; }
                        if (step.Off && game.TurnOff(id) is { } stillOn) log($"launcher: sync: {RichText.Strip(e.Title)} ({id}): not turned off: {stillOn}");
                        if (game.Record(id, step.Details.File, step.Details.Updated, step.Source!) is { } unrecorded) log($"launcher: sync: {RichText.Strip(e.Title)} ({id}): not recorded: {unrecorded}");
                        log($"launcher: sync: {RichText.Strip(e.Title)} ({id}) reinstalled from Steam's install ({step.Why})");
                        changed = true;
                        break;
                    case Kind.Remove:
                        if (game.Remove(id) is { } not) { log($"launcher: sync: {RichText.Strip(e.Title)} ({id}) not removed ({step.Why}): {not}"); continue; }
                        log($"launcher: sync: {RichText.Strip(e.Title)} ({id}) removed ({step.Why})");
                        changed = true;
                        break;
                }
            }
            return changed;
        }
    }
}
