// Moono's addition to the port (PORT.md, "Mod holds"): not upstream code.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;

namespace Steamworks {
	/// Workshop items whose installed copy is held (docs/LAUNCHER.md, "Paused mods and Manual"):
	/// a mod the player paused, or every mod in Manual. The game and every mod reach Steam's
	/// Workshop through this library, so the hold is kept here, for them all (the launcher talks
	/// to Steam on its own and still sees the newest upload):
	/// - a query's result gives the held copy's upload time as the item's last update
	///   (m_rtimeUpdated), so the game's sync and Mod Updater find nothing newer;
	/// - the item's state never says Needs Update;
	/// - its install info gives the held copy's time, and the held copy's folder (the game's own
	///   copy, so the game's scan of its kinds of content finds the copy it has);
	/// - DownloadItem, and UGCDownload or UGCDownloadToLocation of the item's file, are refused.
	/// The host sets the holds before the game starts (OniMoono.Host.ModHolds); without them
	/// nothing changes.
	internal static class MoonoModHolds {
		/// A held item: the installed copy's upload time (mods.json's label.version), the game's
		/// copy's folder (null: Steam's install stays named) and the mod's name, for the log.
		internal sealed class Hold {
			public readonly uint Version;
			public readonly string Folder;
			public readonly string Name;
			public Hold(uint version, string folder, string name) { Version = version; Folder = folder; Name = name; }
		}

		static volatile Dictionary<ulong, Hold> holds = new Dictionary<ulong, Hold>();
		/// The upload files of held items a query named (m_hFile): what UGCDownload* refuses.
		static readonly ConcurrentDictionary<ulong, ulong> files = new ConcurrentDictionary<ulong, ulong>();
		/// The newest upload time each held item's queries gave, logged once a value.
		static readonly ConcurrentDictionary<ulong, uint> newest = new ConcurrentDictionary<ulong, uint>();

		/// Where the hold's lines go (the host's log).
		internal static Action<string> Log = _ => { };

		internal static int Count => holds.Count;

		/// The held items, replacing any before.
		internal static void Set(IDictionary<ulong, Hold> held) {
			holds = new Dictionary<ulong, Hold>(held);
			files.Clear();
			newest.Clear();
		}

		internal static bool IsHeld(ulong item) => holds.ContainsKey(item);

		/// A query's result for `item` (GetQueryUGCResult): a held item's `rtimeUpdated` becomes
		/// the held copy's when the upload is newer, and its `file` is remembered as one to refuse.
		internal static void OnQueryResult(ulong item, ulong file, ref uint rtimeUpdated) {
			if (!holds.TryGetValue(item, out var hold)) return;
			if (file != 0) files[file] = item;
			if (rtimeUpdated > hold.Version) {
				if (!newest.TryGetValue(item, out var seen) || seen != rtimeUpdated) {
					newest[item] = rtimeUpdated;
					Log($"mods: {hold.Name} (Workshop {item}) held: kept {Date(hold.Version)}, newest upload {Date(rtimeUpdated)}");
				}
				rtimeUpdated = hold.Version;
			}
		}

		/// GetItemState's flags: a held item's without Needs Update (8).
		internal static uint OnItemState(ulong item, uint state) =>
			(state & 8u) != 0 && holds.ContainsKey(item) ? state & ~8u : state;

		/// GetItemInstallInfo's answer for an installed item: a held one's time is the held copy's,
		/// and its folder the game's copy while it is there.
		internal static void OnInstallInfo(ulong item, ref string folder, ref uint timeStamp) {
			if (!holds.TryGetValue(item, out var hold)) return;
			timeStamp = hold.Version;
			if (hold.Folder != null && Directory.Exists(hold.Folder)) folder = hold.Folder;
		}

		/// DownloadItem of a held item: refused (true), with a line.
		internal static bool RefuseItem(ulong item) {
			if (!holds.TryGetValue(item, out var hold)) return false;
			Log($"mods: {hold.Name} (Workshop {item}) held: its download refused");
			return true;
		}

		/// UGCDownload or UGCDownloadToLocation of a held item's file: refused (true), with a line.
		internal static bool RefuseFile(ulong file) {
			if (file == 0 || !files.TryGetValue(file, out var item) || !holds.TryGetValue(item, out var hold)) return false;
			Log($"mods: {hold.Name} (Workshop {item}) held: the download of its file refused");
			return true;
		}

		static string Date(uint unix) => DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture);
	}
}
