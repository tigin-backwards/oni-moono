#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace OniMoono.Host.Launcher
{
    /// One installed mod as the Mods page shows it.
    internal sealed class ModRow
    {
        public required ModsFile.Entry Entry;
        public ulong WorkshopId;
        public string Title = "";
        public string? Version, Folder;
        public WorkshopItem? Item;
        public WorkshopDetails? Details;
        public ModReview? Review;
        public bool On;
        public bool Local => Entry.Platform != ModsFile.Steam;
        /// Steam has a newer upload than the one installed.
        public bool Outdated;
        /// Broken on this game version: onimaxxing found it broken by the update or not
        /// loading on this build.
        public bool Broken => Review is { } r && (r.Broken || r.NotLoading);
        /// onimaxxing hasn't reviewed the upload Steam has.
        public bool Unreviewed => !Local && (Review == null || !Review.Reviewed);
        /// For a local mod: the Workshop mod onimaxxing's catalog knows by the same static ID
        /// (mod.yaml's staticID), which a comparison of the files may match (Onimaxxing.CompareLocal).
        public ModReview? Candidate;
    }

    /// The Mods page's data (docs/LAUNCHER.md, "Mods"): the game's mods list (mods.json) with each
    /// mod's on/off for the DLC context the game's Mods screen sets, Steam's subscribed items
    /// (state, downloads, page details), onimaxxing's review, and the updates the player starts.
    internal sealed class ModsModel : IDisposable
    {
        readonly LauncherModel m;
        public readonly string GameSettings;
        public ModsFile? File;
        public string? Problem;
        public readonly string Dlc;
        public LauncherSteam? Steam;
        public List<ModRow> Rows = new();
        Dictionary<string, ModReview> reviews = new();
        /// Whether onimaxxing's catalog was read (false: no review is known, rather than none done).
        public bool? Reviews;
        Task<Dictionary<string, ModReview>>? reviewTask;
        readonly Dictionary<ulong, WorkshopDetails> details = new();
        /// The updates started here, in order, and whether the Play button waits for them.
        public readonly List<ulong> Updating = new();
        public bool PlayAfterUpdates;

        /// The copy's store (GameStore): only Steam's has the Workshop.
        public readonly string Store;
        /// Steam answers: the Workshop's parts (updates, previews, notes, its page) show.
        public bool Workshop => Steam is { Started: true } || sample != null;

        /// ONI_LAUNCHER_SAMPLE_WORKSHOP=ID,…: a made-up Workshop for screenshots and the docs
        /// (the runner and the test lanes have no signed-in Steam): every Steam mod subscribed and
        /// installed, those listed out of date, and an update that takes a few seconds. Never set
        /// by a player's start.
        readonly string? sample = Environment.GetEnvironmentVariable("ONI_LAUNCHER_SAMPLE_WORKSHOP");
        readonly Dictionary<ulong, long> sampleStarted = new();
        readonly HashSet<ulong> sampleDone = new();
        const long SampleTicks = 6000;
        const ulong SampleBytes = 5_400_000;
        bool SampleOutdated(ulong id) => sample != null && !sampleDone.Contains(id) && sample.Split(',').Contains(id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        public ModsModel(LauncherModel model, string gameSettings)
        {
            m = model;
            Store = GameStore.Of(model.C.GameDir, OperatingSystem.IsWindows());
            GameSettings = gameSettings;
            Dlc = ModsFile.ActiveDlc(gameSettings, model.C.DataDir);
            Reload();
        }

        bool started;

        /// Steam started (once the window shows: it takes a moment) and the details asked for.
        public void Start()
        {
            if (started) return;
            started = true;
            if (m.GameBuild is { } b) reviewTask = Onimaxxing.Load(m.C.PersistentDataPath, b, m.C.Log);
            else Reviews = false;
            if (sample != null) { m.C.Log("launcher: a sample Workshop (ONI_LAUNCHER_SAMPLE_WORKSHOP)"); Reload(); return; }
            // Not a Steam copy (Epic's): no Steam, so no Workshop; the mods are local.
            if (Store != GameStore.Steam)
            {
                m.C.Log($"launcher: {(Store.Length > 0 ? Store + "'s" : "not a Steam")} copy of the game: no Workshop, the mods are local");
                return;
            }
            var library = Sandbox.Steam.SteamRecord.GameLibrary(m.C.DataDir);
            if (m.C.Options.NativeOverrides.TryGetValue(OperatingSystem.IsWindows() ? "steam_api64" : "steam_api", out var testDouble)) library = testDouble;
            Steam = new LauncherSteam(library, m.C.Log);
            Check();
        }

        /// The subscribed items' state and page details again ("Check for updates").
        public void Check()
        {
            if (Steam is { Started: true } s)
            {
                var ids = Rows.Where(r => r.WorkshopId != 0).Select(r => r.WorkshopId).ToList();
                foreach (var d in s.Details(ids, TimeSpan.FromSeconds(8))) details[d.Id] = d;
            }
            Reload();
        }

        public void Reload()
        {
            File = ModsFile.Read(ModsFile.PathIn(GameSettings), out Problem);
            var rows = new List<ModRow>();
            if (File != null)
                foreach (var e in File.Entries)
                {
                    if (e.Status == 0) continue; // not installed
                    var row = new ModRow { Entry = e, Title = e.Title, On = e.OnFor(Dlc) };
                    if (e.Platform == ModsFile.Steam && ulong.TryParse(e.Id, out var id))
                    {
                        row.WorkshopId = id;
                        row.Item = Steam is { Started: true } s ? s.Item(id) : null;
                        // The game unpacks a Workshop mod into its mods/Steam folder (KMod.Steam).
                        var unpacked = Path.Combine(GameSettings, "mods", "Steam", e.Id);
                        row.Folder = Directory.Exists(unpacked) ? unpacked : row.Item?.Folder;
                        if (sample != null)
                        {
                            row.Item = new WorkshopItem(id, WorkshopItem.Subscribed | WorkshopItem.Installed | (SampleOutdated(id) ? WorkshopItem.NeedsUpdate : 0), row.Folder, 0, 0);
                            details[id] = new WorkshopDetails(id, e.Title, ModFolder.Description(row.Folder) ?? "", (uint)DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds(), null);
                        }
                        details.TryGetValue(id, out row.Details);
                        row.Outdated = row.Item is { } item && (item.Outdated || row.Details is { } d && item.InstalledAt != 0 && d.Updated > item.InstalledAt + 60);
                        reviews.TryGetValue(e.Id, out row.Review);
                    }
                    else row.Folder = Path.Combine(GameSettings, "mods", e.Platform == ModsFile.Dev ? "Dev" : "Local", e.Id);
                    row.Version = ModFolder.Version(row.Folder);
                    rows.Add(row);
                }
            Rows = rows.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            Match();
        }

        /// Each Workshop mod's review, and each local mod's candidate by static ID.
        void Match()
        {
            var byStatic = new Dictionary<string, ModReview>(StringComparer.Ordinal);
            foreach (var r in reviews.Values)
                if (r.StaticId.Length > 0) byStatic.TryAdd(r.StaticId, r);
            foreach (var row in Rows)
            {
                if (row.WorkshopId != 0) reviews.TryGetValue(row.Entry.Id, out row.Review);
                else
                {
                    var staticId = row.Entry.StaticId.Length > 0 ? row.Entry.StaticId : ModFolder.StaticId(row.Folder) ?? "";
                    row.Candidate = staticId.Length > 0 ? byStatic.GetValueOrDefault(staticId) : null;
                }
            }
        }

        readonly Dictionary<string, Task<(bool Same, string Why)>> comparisons = new();

        /// A local mod's files against its candidate's reviewed upload: null before the player
        /// asked (Compare), then the task.
        public Task<(bool Same, string Why)>? Comparison(ModRow row) => comparisons.GetValueOrDefault(row.Entry.Key);

        public void Compare(ModRow row)
        {
            if (row.Candidate is not { } c || row.Folder == null || comparisons.ContainsKey(row.Entry.Key)) return;
            var folder = row.Folder;
            m.C.Log($"launcher: comparing {row.Title} with onimaxxing's review of Workshop {c.Id}");
            comparisons[row.Entry.Key] = Task.Run(async () =>
            {
                try { return await Onimaxxing.CompareLocal(c.Id, Onimaxxing.LoadedBuild, folder); }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    return (false, "onimaxxing couldn't be reached");
                }
            });
        }

        /// Each frame: Steam's callbacks, onimaxxing's catalog once it came, and the updates'
        /// progress. True when something changed.
        public bool Tick()
        {
            Steam?.Pump();
            bool changed = false;
            if (reviewTask is { IsCompleted: true } t)
            {
                reviewTask = null;
                if (t.IsCompletedSuccessfully) reviews = t.Result;
                Reviews = reviews.Count > 0;
                Match();
                changed = true;
            }
            if (sample != null)
                foreach (var row in Rows.Where(r => Updating.Contains(r.WorkshopId) && r.Outdated))
                    if (Environment.TickCount64 - sampleStarted[row.WorkshopId] >= SampleTicks)
                    {
                        sampleDone.Add(row.WorkshopId);
                        row.Outdated = false;
                        changed = true;
                    }
            if (Updating.Count > 0 && Steam is { Started: true } s)
                foreach (var row in Rows.Where(r => Updating.Contains(r.WorkshopId)))
                {
                    var item = s.Item(row.WorkshopId);
                    if (row.Item?.State != item.State) changed = true;
                    row.Item = item;
                    if (!item.Outdated && !item.Busy && row.Outdated) { row.Outdated = false; changed = true; }
                }
            return changed;
        }

        public bool Loading => reviewTask != null;

        /// Updates still running, as "Updating mods · 1 of 2" counts them, and the current one's
        /// bytes.
        public (int Done, int All, ModRow? Current, ulong Bytes, ulong Total) UpdateProgress()
        {
            var rows = Rows.Where(r => Updating.Contains(r.WorkshopId)).ToList();
            int done = rows.Count(r => !r.Outdated);
            var current = rows.FirstOrDefault(r => r.Outdated);
            var (bytes, total) = current != null && Steam != null ? Steam.Progress(current.WorkshopId) : (0UL, 0UL);
            if (current != null && sample != null)
                (bytes, total) = ((ulong)(SampleBytes * Math.Clamp((Environment.TickCount64 - sampleStarted[current.WorkshopId]) / (double)SampleTicks, 0, 1)), SampleBytes);
            return (done, rows.Count, current, bytes, total);
        }

        public bool UpdatesRunning => Rows.Any(r => Updating.Contains(r.WorkshopId) && r.Outdated);

        public void Update(ModRow row)
        {
            if (sample != null && row.WorkshopId != 0)
            {
                // One after the other, as Steam downloads them.
                long after = Updating.Where(sampleStarted.ContainsKey).Select(id => sampleStarted[id] + SampleTicks).DefaultIfEmpty(Environment.TickCount64).Max();
                sampleStarted[row.WorkshopId] = Math.Max(after, Environment.TickCount64);
                if (!Updating.Contains(row.WorkshopId)) Updating.Add(row.WorkshopId);
                return;
            }
            if (Steam == null || row.WorkshopId == 0) return;
            if (Steam.Download(row.WorkshopId))
            {
                if (!Updating.Contains(row.WorkshopId)) Updating.Add(row.WorkshopId);
                m.C.Log($"launcher: updating {row.Title} ({row.WorkshopId})");
            }
            else m.C.Log($"launcher: Steam didn't start the update of {row.Title} ({row.WorkshopId})");
        }

        public void UpdateAll()
        {
            foreach (var row in Rows.Where(r => r.Outdated)) Update(row);
        }

        /// Whether the original game runs now: the mods list is then the
        /// game's, which writes it when it quits, so the launcher leaves it alone.
        public static bool GameRunning()
        {
            // Another Moono game can't run beside the launcher, which holds the single-instance
            // check (SingleInstance) for the game it starts; the original can.
            var found = Process.GetProcessesByName("OxygenNotIncluded");
            foreach (var p in found) p.Dispose();
            return found.Length > 0;
        }

        /// A mod on or off for the DLC context the game shows, written to mods.json at once.
        public string? SetOn(ModRow row, bool on)
        {
            if (File == null) return Problem;
            if (GameRunning()) return "The game is running. Close it to turn mods on or off here.";
            // Read again: what the game last wrote, with this one change.
            var fresh = ModsFile.Read(File.Path, out var problem);
            if (fresh == null) return problem;
            var entry = fresh.Entries.FirstOrDefault(e => e.Key == row.Entry.Key);
            if (entry == null) return "The mod is no longer in the game's mods list.";
            ModsFile.Set(entry, Dlc, on);
            try
            {
                fresh.Write();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
            m.C.Log($"launcher: {row.Title} {(on ? "on" : "off")}{(Dlc.Length > 0 ? " (" + Dlc + ")" : "")}");
            Reload();
            return null;
        }

        // ----- The side panel's pictures and notes -----

        readonly Dictionary<string, Task<byte[]?>> pictures = new();
        readonly Dictionary<ulong, Task<List<(DateTime When, string Text)>>> notes = new();
        static readonly HttpClient http = MakeHttp();

        static HttpClient MakeHttp()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (OniMoono launcher)");
            return h;
        }

        /// A mod's preview picture's bytes: its Workshop preview (cached in the oni-moono
        /// folder), else its folder's preview.png; null while loading or when it has none.
        public byte[]? Picture(ModRow row)
        {
            var key = row.Entry.Key;
            if (!pictures.TryGetValue(key, out var task))
            {
                var url = row.Details?.PreviewUrl;
                var local = ModFolder.Preview(row.Folder);
                var cache = row.WorkshopId != 0 ? Path.Combine(m.C.PersistentDataPath, "oni-moono", "previews", row.WorkshopId + ".img") : null;
                pictures[key] = task = Task.Run(async () =>
                {
                    try
                    {
                        if (cache != null && System.IO.File.Exists(cache) && row.Details is { } d && System.IO.File.GetLastWriteTimeUtc(cache) > DateTimeOffset.FromUnixTimeSeconds(d.Updated).UtcDateTime)
                            return await System.IO.File.ReadAllBytesAsync(cache);
                        if (url != null && Environment.GetEnvironmentVariable("ONI_LAUNCHER_OFFLINE") != "1")
                        {
                            var bytes = await http.GetByteArrayAsync(url);
                            if (bytes.Length > 8_000_000) return null;
                            Directory.CreateDirectory(Path.GetDirectoryName(cache!)!);
                            await System.IO.File.WriteAllBytesAsync(cache!, bytes);
                            return bytes;
                        }
                        if (local != null) return await System.IO.File.ReadAllBytesAsync(local);
                    }
                    catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException) { }
                    return null;
                });
            }
            return task.IsCompletedSuccessfully ? task.Result : null;
        }

        public void ForgetPicture(ModRow row) => pictures.Remove(row.Entry.Key);

        /// A Workshop mod's change notes, newest first (null while loading).
        public List<(DateTime When, string Text)>? Notes(ModRow row)
        {
            if (row.WorkshopId == 0) return [];
            if (sample != null) return [(DateTime.UtcNow.AddDays(-1), "Fixed copied buildings keeping their old rotation.\nWorks with the game's latest update.")];
            if (!notes.TryGetValue(row.WorkshopId, out var task))
            {
                var id = row.WorkshopId;
                notes[id] = task = Task.Run(async () =>
                {
                    if (Environment.GetEnvironmentVariable("ONI_LAUNCHER_OFFLINE") == "1") return new List<(DateTime, string)>();
                    try { return ChangeNotes.Parse(await http.GetStringAsync($"https://steamcommunity.com/sharedfiles/filedetails/changelog/{id}")); }
                    catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return new List<(DateTime, string)>(); }
                });
            }
            return task.IsCompleted ? task.Result : null;
        }

        public void Dispose() => Steam?.Dispose();
    }
}
