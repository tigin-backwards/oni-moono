#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
        /// Its title as mods.json or the Workshop has it: rich text, drawn styled (RichText).
        public string Title = "";
        /// The title's visible text, its tags gone: search, sorting, screen readers, logs.
        public string Name => RichText.Strip(Title);
        public string? Version, Folder;
        public WorkshopItem? Item;
        public WorkshopDetails? Details;
        public ModReview? Review;
        /// Who uploaded it (a Workshop mod's; null while unknown, and for local mods).
        public ModAuthor? Author;
        public bool On;
        public bool Local => Entry.Platform != ModsFile.Steam;
        /// Steam has a newer upload than the one installed.
        public bool Outdated;
        /// When it was added (a Workshop mod: subscribed, from Steam; a local one: its folder made)
        /// and last updated (the Workshop's upload, or the folder's last write), for the sorts.
        public DateTime? Added, Updated;
        /// Its place in the game's mods.json (the game adds new mods at the end).
        public int ListIndex;
        /// Subscribed on Steam but not in the game's mods.json yet: with Update before Play on the
        /// launcher adds it (off) once Steam has installed it (ModUpdates.Add), else the game does
        /// at its start; it can't be turned on until then.
        public bool Pending;
        /// Steam answered for the item that it is gone from the Workshop or private.
        public bool Gone => Details is { OnWorkshop: false };
        /// Broken on this game version: onimaxxing found it broken by the update or not
        /// loading on this build.
        public bool Broken => Review is { } r && (r.Broken || r.NotLoading);
        /// onimaxxing hasn't reviewed the upload Steam has.
        public bool Unreviewed => !Local && (Review == null || !Review.Reviewed);
        /// What the launcher knows of its versions (ModHistory), and a local mod's GitHub source.
        public InstalledMod? History;
        public ModSource? Source;
        /// Steam's install or the game's copy lacks files Steam recorded (WorkshopFiles): why,
        /// for the log; null when whole or not checked.
        public string? FilesMissing;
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
        List<ModRow> rows = new();
        /// The mods (none until the background's first read is in: ListReady).
        public List<ModRow> Rows => rows;
        Dictionary<string, ModReview> reviews = new();
        /// The authors onimaxxing's catalog names, by Workshop ID.
        Dictionary<string, ModAuthor> catalogAuthors = new();
        /// Every uploader the catalog names, by Steam ID (ModCatalog.Owners).
        Dictionary<ulong, string> catalogOwners = new();
        /// Whether onimaxxing's catalog was read (false: no review is known, rather than none done).
        public bool? Reviews;
        Task<ModCatalog>? reviewTask;
        readonly Dictionary<ulong, WorkshopDetails> details = new();
        /// The updates started here (null without the Workshop), and whether the Play button
        /// waits for them.
        public ModUpdates? Updates;
        GameModCopy? gameCopy;
        /// The disk work on the mods (the game's copies, the sync, the records), off the window's
        /// thread one job at a time.
        readonly FileWork files = new();
        /// The adds (ModUpdates.Add) the list was read again for, once each.
        readonly HashSet<ModUpdate> addsRead = new();
        public bool PlayAfterUpdates;

        /// The copy's store (GameStore): only Steam's has the Workshop.
        public readonly string Store;
        /// Steam answers: the Workshop's parts (updates, previews, notes, its page) show.
        public bool Workshop => Steam is { Started: true } || sample != null;

        /// ONI_LAUNCHER_SAMPLE_WORKSHOP=ID,…: a made-up Workshop for screenshots and the docs
        /// (the runner and the test lanes have no signed-in Steam): every Steam mod subscribed and
        /// installed, those listed out of date, and an update that takes a few seconds
        /// (SampleWorkshop). Never set by a player's start.
        readonly string? sample = Environment.GetEnvironmentVariable("ONI_LAUNCHER_SAMPLE_WORKSHOP");
        SampleWorkshop? sampleSteam;
        IWorkshop? Source => Steam is { Started: true } s ? s : sampleSteam;
        /// Where direct downloads land before the game's copy is made from them.
        string Staging => Path.Combine(m.C.PersistentDataPath, "oni-moono", "mod-updates");

        public ModsModel(LauncherModel model, string gameSettings)
        {
            m = model;
            Store = GameStore.Of(model.C.GameDir, OperatingSystem.IsWindows());
            GameSettings = gameSettings;
            LauncherState.Read(model.C.PersistentDataPath);
            Sort = LauncherState.ModSort;
            Dlc = ModsFile.ActiveDlc(gameSettings, model.C.DataDir);
            // The Workshop mods' files against Steam's record (WorkshopFiles), off the window's thread.
            workshopFolder = WorkshopFiles.Folder(model.C.GameDir, Environment.GetEnvironmentVariable);
            if (workshopFolder is { } wf)
            {
                var (settings, data) = (gameSettings, model.C.PersistentDataPath);
                filesTask = Task.Run(() => WorkshopFiles.Check(settings, wf, WorkshopFiles.Recorded(data)));
            }
            // The list (mods.json, each mod's folder: tens of ms) is read off the window's thread;
            // the sample's at once, for the screenshots.
            if (sample != null) Reload();
            else
            {
                var sw = Stopwatch.StartNew();
                listTask = Task.Run(() =>
                {
                    var read = Build(null, null, null);
                    m.C.Log($"launcher: the mods list read ({read.Rows.Count} mods, {sw.Elapsed.TotalMilliseconds:F0} ms, in the background)");
                    return read;
                });
            }
        }

        /// The list's first read, then Steam's start (its SteamAPI_Init can take seconds) with a
        /// read that has Steam's items, off the window's thread; taken in by Tick (Loaded).
        Task<ListRead>? listTask;
        /// The Workshop folder of the game's library (null: none, then nothing is checked), the
        /// first check of the mods' files, the mods found lacking files (replaced whole, so a
        /// background read sees one or the other), and the checks again after an update.
        readonly string? workshopFolder;
        Task<List<WorkshopFiles.Suspect>>? filesTask;
        Dictionary<ulong, string> filesMissing = new();
        readonly Dictionary<ulong, Task<string?>> filesRechecks = new();
        readonly HashSet<ModUpdate> filesRechecked = new();
        Task<(LauncherSteam Steam, HashSet<ulong> Subscribed, ListRead Read, int Generation)>? steamTask;
        /// The list is in (the page shows it loading until then).
        public bool ListReady => listTask == null;
        /// The list and Steam are in: checks and updates can start.
        public bool Ready => listTask == null && steamTask == null;

        /// Takes the background's work in, once done (on the window's thread). True when
        /// something came.
        bool Loaded()
        {
            bool came = false;
            if (filesTask is { IsCompleted: true } checkedFiles)
            {
                filesTask = null;
                if (checkedFiles.IsCompletedSuccessfully)
                {
                    foreach (var s in checkedFiles.Result) m.C.Log(s.Line);
                    filesMissing = checkedFiles.Result.ToDictionary(s => s.Id, s => s.Why);
                    foreach (var row in rows) row.FilesMissing = row.WorkshopId != 0 && !row.Pending ? filesMissing.GetValueOrDefault(row.WorkshopId) : null;
                }
                else m.C.Log($"launcher: the Workshop mods' files not checked: {checkedFiles.Exception?.InnerException?.Message}");
                came = true;
            }
            if (listTask is { IsCompleted: true } list)
            {
                listTask = null;
                if (list.IsCompletedSuccessfully) Apply(list.Result);
                else m.C.Log($"launcher: the mods list not read: {list.Exception?.InnerException?.Message}");
                came = true;
            }
            if (listTask == null && steamTask is { IsCompleted: true } start)
            {
                steamTask = null;
                if (start.IsCompletedSuccessfully)
                {
                    var (steam, subs, read, at) = start.Result;
                    Steam = steam;
                    if (steam.Started) subscribed = subs;
                    if (steam.Started) Updates = new ModUpdates(steam, gameCopy = new GameModCopy(GameSettings, GameRunning, OniMoono.Mods.ModRecords.PathIn(m.C.PersistentDataPath), m.C.Log), Staging, m.C.Log, files, SteamProblem);
                    if (steam.Started) ForgetMoonoItem(steam, subs);
                    // A change on the page meanwhile (a mod turned off): read again instead.
                    if (at == generation) Apply(read);
                    else Reload();
                }
                else m.C.Log($"launcher: Steam's start failed: {start.Exception?.InnerException?.Message}");
                Check(OpenMaxAge, reload: false);
                came = true;
            }
            return came;
        }

        bool started;

        /// Steam started (once the window shows: it takes a moment) and the details asked for.
        public void Start()
        {
            if (started) return;
            started = true;
            if (m.GameBuild is { } b) reviewTask = Onimaxxing.Load(m.C.PersistentDataPath, b, m.C.Log);
            else Reviews = false;
            if (sample != null)
            {
                m.C.Log("launcher: a sample Workshop (ONI_LAUNCHER_SAMPLE_WORKSHOP)");
                sampleSteam = new SampleWorkshop(sample.Split(',').Select(id => ulong.TryParse(id, out var n) ? n : 0));
                Updates = new ModUpdates(sampleSteam, new SampleGameCopy(), Staging, m.C.Log, files);
                Reload();
                return;
            }
            // Not a Steam copy (Epic's): no Steam, so no Workshop; the mods are local.
            if (Store != GameStore.Steam)
            {
                m.C.Log($"launcher: {(Store.Length > 0 ? Store + "'s" : "not a Steam")} copy of the game: no Workshop, the mods are local");
                return;
            }
            // (The tests' switch: whichever page asks, the user's Steam isn't reached.)
            if (Environment.GetEnvironmentVariable("ONI_LAUNCHER_STEAM") == "off") return;
            var library = Sandbox.Steam.SteamRecord.GameLibrary(m.C.DataDir);
            if (m.C.Options.NativeOverrides.TryGetValue(OperatingSystem.IsWindows() ? "steam_api64" : "steam_api", out var testDouble)) library = testDouble;
            // Steam's start and a read with its items, in the background; the first check of the
            // details once they're in (Loaded).
            int at = generation;
            steamTask = Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var steam = new LauncherSteam(library, m.C.Log);
                m.C.Log($"launcher: Steam's start took {sw.Elapsed.TotalMilliseconds:F0} ms (in the background)");
                var subs = steam.SubscribedIds();
                return (steam, subs, Build(steam.Started ? steam : null, steam.Started ? subs : null, null), at);
            });
        }

        /// The details on the launcher's start: from the Workshop itself, then kept for the
        /// launcher's session (until Check for updates).
        public const uint OpenMaxAge = 0;
        /// Check for updates asks the Workshop itself, at most once a minute.
        public const long CheckEveryMs = 60_000;
        /// The running check of the Workshop's details, and whether the last one failed (the rows
        /// then keep what they last knew).
        public WorkshopCheck? Checking;
        public bool CheckFailed;
        long lastCheck = long.MinValue / 2;

        /// The subscribed items' state and page details again: Steam's cache up to `maxAge`
        /// seconds old. False when "Check for updates" came again within a minute.
        public bool Check(uint maxAge = 0, bool force = false, bool reload = true)
        {
            if (!Ready) return false;
            long now = Environment.TickCount64;
            if (maxAge == 0 && !force && now - lastCheck < CheckEveryMs) return false;
            if (maxAge == 0) lastCheck = now;
            if (Steam is { Started: true } s && Checking is not { Ended: false })
            {
                var ids = rows.Where(r => r.WorkshopId != 0).Select(r => r.WorkshopId).ToList();
                Checking = new WorkshopCheck(s, ids, maxAge, false, now, m.C.Log);
                CheckFailed = false;
            }
            if (reload) Reload();
            return true;
        }

        readonly Dictionary<ulong, WorkshopCheck> descriptions = new();
        readonly Dictionary<ulong, string> longDescriptions = new();

        /// A Workshop mod's full description, asked for once when its panel shows (the checks
        /// leave it out); null until it came.
        public string? LongDescription(ModRow row)
        {
            if (row.WorkshopId == 0 || Steam is not { Started: true } s) return null;
            if (longDescriptions.TryGetValue(row.WorkshopId, out var text)) return text;
            if (!descriptions.ContainsKey(row.WorkshopId))
                descriptions[row.WorkshopId] = new WorkshopCheck(s, [row.WorkshopId], 3600, true, Environment.TickCount64, m.C.Log);
            return null;
        }

        /// The list read again, on the window's thread.
        public void Reload()
        {
            generation++;
            Apply(Build(Source, subscribed, left));
        }

        /// A read of the list (Build), to take into the model (Apply).
        sealed record ListRead(Dictionary<ulong, OniMoono.Mods.ModRecord> Records, ModsFile? File, string? Problem, List<ModRow> Rows,
            List<(ulong Id, ulong File, uint Updated, string Source)> Stale);

        /// Counts the window thread's reads: a background read that began before one is stale.
        int generation;

        /// Reads mods.json, the launcher's records and each mod's folder (tens of ms), with
        /// `source`'s items: on any thread, writing nothing of the model's. `subs`: Steam's
        /// subscribed items, those not in mods.json listed as Pending; `gone`: the Workshop mods
        /// unsubscribed while the launcher is open, left out (the game drops them on its next start).
        ListRead Build(IWorkshop? source, IReadOnlySet<ulong>? subs, IReadOnlySet<ulong>? gone)
        {
            var records = OniMoono.Mods.ModRecords.Read(OniMoono.Mods.ModRecords.PathIn(m.C.PersistentDataPath));
            var history = ModHistory.Read(OniMoono.Mods.ModRecords.PathIn(m.C.PersistentDataPath));
            var staleRecords = new List<(ulong Id, ulong File, uint Updated, string Source)>();
            var file = ModsFile.Read(ModsFile.PathIn(GameSettings), out var problem);
            var read = new List<ModRow>();
            if (file != null)
                foreach (var e in file.Entries)
                {
                    if (e.Status == 0) continue; // not installed
                    if (e.Platform == ModsFile.Steam && gone != null && ulong.TryParse(e.Id, out var goneId) && gone.Contains(goneId)) continue;
                    // Moono's own Workshop item is no mod (WorkshopSync.IsMoonoItem).
                    if (e.Platform == ModsFile.Steam && ulong.TryParse(e.Id, out var ownId) && WorkshopSync.IsMoonoItem(source?.Item(ownId), Path.Combine(GameSettings, "mods", "Steam", e.Id))) continue;
                    var row = new ModRow { Entry = e, Title = e.Title, On = e.OnFor(Dlc), History = history.GetValueOrDefault(InstalledMod.KeyOf(e)) };
                    if (e.Platform == ModsFile.Steam && ulong.TryParse(e.Id, out var id))
                    {
                        row.WorkshopId = id;
                        row.Item = source?.Item(id);
                        // The game unpacks a Workshop mod into its mods/Steam folder (KMod.Steam).
                        var unpacked = Path.Combine(GameSettings, "mods", "Steam", e.Id);
                        row.Folder = Directory.Exists(unpacked) ? unpacked : row.Item?.Folder;
                        if (sampleSteam != null)
                            details[id] = new WorkshopDetails(id, e.Title, ModFolder.Description(row.Folder) ?? "", sampleSteam.Updated, null);
                        details.TryGetValue(id, out row.Details);
                        bool outOfDate = ModUpdates.OutOfDate(row.Item, row.Details, e.Version, records.GetValueOrDefault(id), out bool stale);
                        // Rolled back to a kept copy: the upload is offered again.
                        if (row.History is { RolledBack: true } && row.Details is { Updated: > 0 }) (outOfDate, stale) = (true, false);
                        row.Outdated = !row.Gone && Updates?.Of(id)?.Phase != UpdatePhase.Updated && outOfDate;
                        // Steam and the game updated it since the launcher did: recorded as it is now.
                        if (stale && row.Details is { } now && row.Item?.Folder is { } steamCopy) staleRecords.Add((id, now.File, now.Updated, steamCopy));
                        reviews.TryGetValue(e.Id, out row.Review);
                        row.FilesMissing = filesMissing.GetValueOrDefault(id);
                    }
                    else row.Folder = Path.Combine(GameSettings, "mods", e.Platform == ModsFile.Dev ? "Dev" : "Local", e.Id);
                    row.Version = ModFolder.Version(row.Folder);
                    row.Source = GitHubMods.SourceOf(row, row.History);
                    read.Add(row);
                }
            if (subs != null)
            {
                var listed = read.Where(r => r.WorkshopId != 0).Select(r => r.WorkshopId).ToHashSet();
                foreach (var id in subs.Where(id => !listed.Contains(id)).Order())
                {
                    var item = source?.Item(id);
                    if (WorkshopSync.IsMoonoItem(item, Path.Combine(GameSettings, "mods", "Steam", id.ToString(CultureInfo.InvariantCulture)))) continue;
                    details.TryGetValue(id, out var d);
                    var title = d is { Title.Length: > 0 } ? d.Title : ModFolder.Title(item?.Folder) ?? id.ToString(CultureInfo.InvariantCulture);
                    var entry = new ModsFile.Entry(new System.Text.Json.Nodes.JsonObject(), ModsFile.Steam, id.ToString(CultureInfo.InvariantCulture), title, "", 1, 0);
                    var row = new ModRow { Entry = entry, Title = title, WorkshopId = id, Item = item, Folder = item?.Folder, Details = d, Pending = true };
                    row.Version = ModFolder.Version(row.Folder);
                    reviews.TryGetValue(entry.Id, out row.Review);
                    read.Add(row);
                }
            }
            for (int i = 0; i < read.Count; i++)
            {
                var row = read[i];
                row.ListIndex = i;
                if (row.WorkshopId != 0)
                {
                    row.Added = subscribedAt.TryGetValue(row.WorkshopId, out var at) ? DateTimeOffset.FromUnixTimeSeconds(at).UtcDateTime : null;
                    row.Updated = row.Details is { Updated: > 0 } d ? DateTimeOffset.FromUnixTimeSeconds(d.Updated).UtcDateTime : null;
                }
                else if (row.Folder != null && Directory.Exists(row.Folder))
                {
                    try { row.Added = Directory.GetCreationTimeUtc(row.Folder); row.Updated = Directory.GetLastWriteTimeUtc(row.Folder); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
            return new ListRead(records, file, problem, Sorted(read, Sort), staleRecords);
        }

        /// Takes a read into the model (on the window's thread).
        void Apply(ListRead r)
        {
            (File, Problem, rows) = (r.File, r.Problem, r.Rows);
            if (r.Stale.Count > 0) RewriteRecords(r.Stale);
            Match();
        }

        /// Records of uploads Steam and the game installed since the launcher's: written again from
        /// Steam's current install (dropped when it can't be read), on FileWork's thread (a hash
        /// of each copy).
        void RewriteRecords(List<(ulong Id, ulong File, uint Updated, string Source)> stale)
        {
            var path = OniMoono.Mods.ModRecords.PathIn(m.C.PersistentDataPath);
            var log = m.C.Log;
            files.Run(() =>
            {
                var made = new Dictionary<ulong, OniMoono.Mods.ModRecord?>();
                foreach (var (id, file, updated, source) in stale)
                {
                    try
                    {
                        made[id] = new OniMoono.Mods.ModRecord
                        {
                            Id = id, File = file, Updated = updated, Sha256 = OniMoono.Mods.ModRecords.ContentHash(source),
                            Written = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
                        };
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        made[id] = null;
                    }
                    log($"launcher: Workshop {id}: updated by Steam and the game since the launcher's install; recorded as it is now");
                }
                try
                {
                    lock (ModsFile.Gate)
                    {
                        var all = OniMoono.Mods.ModRecords.Read(path);
                        foreach (var (id, r) in made)
                            if (r != null) all[id] = r;
                            else all.Remove(id);
                        OniMoono.Mods.ModRecords.Write(path, all);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"launcher: the mods' record not written: {e.Message}"); }
                return true;
            });
        }

        /// Moono's own Workshop item among the subscriptions (WorkshopSync.IsMoonoItem): what
        /// earlier launchers recorded of it when they installed it as a mod (its record, its
        /// history and the copies kept in oni-moono/mod-versions) dropped, on FileWork's thread.
        /// Its entry in mods.json and the game's copy stay: they are the original game's, which
        /// runs the item's loader mod from that copy (Moono's game leaves both alone too).
        void ForgetMoonoItem(LauncherSteam steam, IReadOnlySet<ulong> subs)
        {
            var path = OniMoono.Mods.ModRecords.PathIn(m.C.PersistentDataPath);
            var versions = new ModVersions(m.C.PersistentDataPath);
            var items = subs.Select(id => steam.Item(id)).ToList();
            var log = m.C.Log;
            files.Run(() =>
            {
                foreach (var item in items)
                {
                    if (item.Folder is not { } f || !Directory.Exists(f) || !OniMoono.GameTweaks.MoonoItemMarker.IsMoonoItem(f)) continue;
                    var key = "Steam/" + item.Id.ToString(CultureInfo.InvariantCulture);
                    try
                    {
                        bool had = ModHistory.Drop(path, key);
                        lock (ModsFile.Gate)
                        {
                            var all = OniMoono.Mods.ModRecords.Read(path);
                            if (all.Remove(item.Id)) { OniMoono.Mods.ModRecords.Write(path, all); had = true; }
                        }
                        var kept = versions.FolderOf(key);
                        if (Directory.Exists(kept)) { ModVersions.DeleteBestEffort(kept); had = true; }
                        if (had) log($"launcher: Workshop {item.Id} is Moono's own item, not a mod: the launcher's record and kept copies of it dropped");
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"launcher: Workshop {item.Id} (Moono's own item): its record not dropped: {e.Message}"); }
                }
                return true;
            });
        }

        /// The list's order (the Mods page's sort control, kept in LauncherState).
        public enum ModSort { NameAscending, NameDescending, Added, Updated, Enabled }
        public ModSort Sort = LauncherState.ModSort;

        /// The rows in an order: by name (either way); newest added first (Workshop mods by
        /// when they were subscribed, local ones by when their folder was made; without Steam's
        /// times, mods.json's order, newest last there); most recently updated first; the ones on first,
        /// by name. Rows keep their place when a mod is turned on or off, until the list is read again.
        internal static List<ModRow> Sorted(IEnumerable<ModRow> rows, ModSort sort)
        {
            var byName = StringComparer.CurrentCultureIgnoreCase;
            return sort switch
            {
                ModSort.NameDescending => rows.OrderByDescending(r => r.Name, byName).ToList(),
                ModSort.Added => rows.OrderByDescending(r => r.Added ?? DateTime.MinValue).ThenByDescending(r => r.ListIndex).ToList(),
                ModSort.Updated => rows.OrderByDescending(r => r.Updated ?? DateTime.MinValue).ThenBy(r => r.Name, byName).ToList(),
                ModSort.Enabled => rows.OrderByDescending(r => r.On).ThenBy(r => r.Name, byName).ToList(),
                _ => rows.OrderBy(r => r.Name, byName).ToList(),
            };
        }

        public void SetSort(ModSort sort)
        {
            Sort = sort;
            LauncherState.ModSort = sort;
            LauncherState.Save(m.C.PersistentDataPath);
            rows = Sorted(rows, sort);
        }

        // ----- Subscriptions made while the launcher is open (Steam's callbacks, the window's focus) -----

        /// Steam's subscribed items as the list last read them (null: Steam not started).
        HashSet<ulong>? subscribed;
        /// Workshop mods unsubscribed while the launcher is open: left out of the list.
        readonly HashSet<ulong> left = new();
        /// After a subscription callback the list is read again once they stop for this long (a
        /// collection's subscribe sends one an item), at most this long after the first.
        public const long SubscriptionSettleMs = 500, SubscriptionMostMs = 3000;
        long subscriptionsDue, subscriptionsFirst;
        /// New items' page details, asked for together once a burst settled.
        readonly HashSet<ulong> detailsWanted = new();
        WorkshopCheck? newDetails;

        bool SubscriptionsTick(long now)
        {
            if (Steam is not { Started: true } s || subscribed == null || !Ready) return false;
            bool changed = false;
            foreach (var (callback, id) in s.TakeSubscriptionChanges())
            {
                m.C.Log($"launcher: Steam: Workshop {id} {callback switch { 1321 => "subscribed", 1322 => "unsubscribed", _ => "installed" }}");
                // Installed after its add gave up (a download queued behind others): added again.
                if (callback == 3405 && Updates?.Of(id) is { New: true, Phase: UpdatePhase.Failed }) Updates.Forget(id, out _);
                if (subscriptionsDue == 0) subscriptionsFirst = now;
                subscriptionsDue = Math.Min(now + SubscriptionSettleMs, subscriptionsFirst + SubscriptionMostMs);
            }
            if (subscriptionsDue != 0 && now >= subscriptionsDue)
            {
                subscriptionsDue = 0;
                changed = Subscriptions(s, always: true);
            }
            if (newDetails == null && detailsWanted.Count > 0)
            {
                newDetails = new WorkshopCheck(s, detailsWanted.ToList(), 0, false, now, m.C.Log);
                detailsWanted.Clear();
            }
            if (newDetails is { } check && (check.Tick(now) || check.Ended))
            {
                foreach (var d in check.Found.Values) details[d.Id] = d;
                newDetails = null;
                Reload();
                Sync("details");
                changed = true;
            }
            return changed;
        }

        /// Steam's subscribed items read again (GetSubscribedItems: local, no request) and the list
        /// with them; `always`: read the list even when the items are the same (an item installed).
        /// True when the list was read.
        bool Subscriptions(LauncherSteam s, bool always)
        {
            var now = s.SubscribedIds();
            var added = now.Where(id => !subscribed!.Contains(id)).ToList();
            var gone = subscribed!.Where(id => !now.Contains(id)).ToList();
            if (!always && added.Count == 0 && gone.Count == 0) return false;
            if (added.Count + gone.Count > 0) m.C.Log($"launcher: Workshop subscriptions changed: {added.Count} added, {gone.Count} removed");
            left.UnionWith(gone);
            left.ExceptWith(now);
            // An add of one unsubscribed again is dropped; its copy and entry, as any unsubscribed
            // mod's, go in the sync below (the game's Unsubscribe at its start).
            foreach (var id in gone) Updates?.Forget(id, out _);
            subscribed = now;
            if (gone.Count > 0) Sync("unsubscribed");
            uint at = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var id in added)
            {
                subscribedAt.TryAdd(id, at);
                if (!details.ContainsKey(id)) detailsWanted.Add(id);
            }
            Reload();
            return true;
        }

        /// The launcher's window took the focus: a subscription made meanwhile (in a browser, in
        /// Steam) shows, should Steam not have told the launcher. True when the list changed.
        public bool FocusGained() => Ready && Steam is { Started: true } s && subscribed != null && Subscriptions(s, always: false);

        // ----- When Workshop mods were subscribed (EnumerateUserSubscribedFiles, 50 a page) -----

        readonly Dictionary<ulong, uint> subscribedAt = new();
        ulong subscribedCall;
        uint subscribedNext;
        long subscribedSent;
        bool subscribedDone;

        void SubscribedTick(long now)
        {
            if (subscribedDone || Steam is not { Started: true } s) return;
            if (subscribedCall == 0)
            {
                subscribedCall = s.EnumerateSubscribed(subscribedNext);
                subscribedSent = now;
                if (subscribedCall == 0) { subscribedDone = true; m.C.Log("launcher: Steam gave no subscription times; Date added follows mods.json's order"); }
                return;
            }
            if (s.TakeSubscribed(subscribedCall) is not { } page)
            {
                if (now - subscribedSent > 10_000) { subscribedDone = true; m.C.Log("launcher: Steam's subscription times didn't come; Date added follows mods.json's order"); }
                return;
            }
            subscribedCall = 0;
            if (page.Result != 1) { subscribedDone = true; m.C.Log($"launcher: Steam's subscription times failed (EResult {page.Result}); Date added follows mods.json's order"); return; }
            foreach (var (id, at) in page.Items) subscribedAt[id] = at;
            subscribedNext += (uint)page.Returned;
            if (page.Returned == 0 || subscribedNext >= page.Total)
            {
                subscribedDone = true;
                m.C.Log($"launcher: subscription times of {subscribedAt.Count} Workshop mods ({page.Total} subscribed)");
                Reload();
            }
        }

        /// Each Workshop mod's review.
        void Match()
        {
            foreach (var row in rows)
                if (row.WorkshopId != 0)
                {
                    reviews.TryGetValue(row.Entry.Id, out row.Review);
                    row.Author = AuthorOf(row);
                }
        }

        // ----- Authors: onimaxxing's catalog (the mod's, else its owner's other mods'), else the
        // owner's Steam persona name -----

        /// Persona names by Steam ID: Steam's answers, kept on disk (oni-moono/authors.json) so
        /// they show at once next time; asked of Steam again each session.
        Dictionary<ulong, string>? authorNames;
        readonly HashSet<ulong> namesAsked = new();
        string AuthorsPath => Path.Combine(m.C.PersistentDataPath, "oni-moono", "authors.json");

        ModAuthor? AuthorOf(ModRow row)
        {
            if (catalogAuthors.TryGetValue(row.Entry.Id, out var a)) return a with { Name = ModAuthor.Drawable(a.Name) };
            if (row.Details is not { Owner: not 0 } d) return null;
            if (catalogOwners.TryGetValue(d.Owner, out var known)) return new ModAuthor(ModAuthor.Drawable(known), d.Owner);
            authorNames ??= ReadNames();
            return authorNames.TryGetValue(d.Owner, out var name) ? new ModAuthor(ModAuthor.Drawable(name), d.Owner) : null;
        }

        Dictionary<ulong, string> ReadNames()
        {
            try
            {
                if (System.IO.File.Exists(AuthorsPath)
                    && System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(AuthorsPath)) is System.Text.Json.Nodes.JsonObject o)
                    return o.Where(p => ulong.TryParse(p.Key, out _) && p.Value?.ToString() is { Length: > 0 })
                        .ToDictionary(p => ulong.Parse(p.Key), p => p.Value!.ToString());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
            return new();
        }

        void WriteNames()
        {
            try
            {
                var o = new System.Text.Json.Nodes.JsonObject();
                foreach (var (id, name) in authorNames!) o[id.ToString()] = name;
                Directory.CreateDirectory(Path.GetDirectoryName(AuthorsPath)!);
                System.IO.File.WriteAllText(AuthorsPath, o.ToJsonString());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { m.C.Log($"launcher: the authors' names not written: {e.Message}"); }
        }

        /// Asks Steam, all at once, for the names of the Workshop mods' owners the catalog doesn't
        /// name, neither for the mod nor for another of theirs (once each a session), and takes the names that came. Never waits for them.
        bool NamesTick()
        {
            if (Steam is not { Started: true } s || reviewTask != null) return false;
            authorNames ??= ReadNames();
            bool changed = false;
            void Got(ulong id, string? name)
            {
                if (name == null || authorNames.GetValueOrDefault(id) == name) return;
                authorNames[id] = name;
                changed = true;
            }
            foreach (var row in rows)
                if (row.Details is { Owner: not 0 } d && !catalogAuthors.ContainsKey(row.Entry.Id) && !catalogOwners.ContainsKey(d.Owner) && namesAsked.Add(d.Owner) && !s.RequestName(d.Owner))
                    Got(d.Owner, s.Name(d.Owner));
            foreach (var id in s.NamesCame())
                if (namesAsked.Contains(id)) Got(id, s.Name(id));
            if (!changed) return false;
            WriteNames();
            foreach (var row in rows)
                if (row.WorkshopId != 0) row.Author = AuthorOf(row);
            return true;
        }

        /// Each frame: Steam's callbacks, onimaxxing's catalog once it came, and the updates'
        /// progress. True when something changed.
        public bool Tick()
        {
            bool changed = Loaded();
            if (!ListReady) return changed;
            Steam?.Pump();
            if (reviewTask is { IsCompleted: true } t)
            {
                reviewTask = null;
                if (t.IsCompletedSuccessfully) (reviews, catalogAuthors, catalogOwners) = (t.Result.Reviews, t.Result.Authors, t.Result.Owners);
                Reviews = reviews.Count > 0;
                Match();
                changed = true;
            }
            long now = Environment.TickCount64;
            SubscribedTick(now);
            if (SubscriptionsTick(now)) changed = true;
            if (NamesTick()) changed = true;
            if (notesStore != null && notesStore.Tick(now)) changed = true;
            if (Checking is { } check && check.Tick(now))
            {
                foreach (var d in check.Found.Values) details[d.Id] = d;
                CheckFailed = check.Failed;
                Reload();
                Sync("details");
                changed = true;
            }
            foreach (var (id, c) in descriptions.ToList())
                if (c.Tick(now) || c.Ended)
                {
                    descriptions.Remove(id);
                    longDescriptions[id] = c.Found.TryGetValue(id, out var d) ? d.Description : "";
                    changed = true;
                }
            if (GitHub.Tick(out bool filesChanged) | Add.Tick(out bool added)) changed = true;
            if (filesChanged || added) Reload();
            if (Updates is { } updates && Source is { } steam)
            {
                sampleSteam?.Tick(Environment.TickCount64);
                if (updates.Tick(Environment.TickCount64)) changed = true;
                if (SyncEnded()) changed = true;
                // (An add dropped while its copy was made: its copy and entry go as any
                // unsubscribed mod's.)
                if (updates.TakeDroppedEnded()) Sync("unsubscribed");
                // New subscriptions: each added once Steam has it (Pending until then); the list
                // read again when one is in mods.json.
                bool listed = false;
                // (Update before Play turned off: adds not finished are dropped, the game's again.)
                if (!SyncOn)
                    foreach (var u in updates.All.Where(u => u.New && u.Phase != UpdatePhase.Updated).ToList()) updates.Forget(u.Id, out _);
                if (Steam is { Started: true })
                    foreach (var id in WorkshopSync.ToAdd(SyncOn, rows.Select(r => (r.WorkshopId, r.Pending)), updates)) updates.Add(id, rows.First(r => r.WorkshopId == id).Name, Environment.TickCount64);
                foreach (var row in rows)
                    if (row.Pending && updates.Of(row.WorkshopId) is { New: true, Phase: UpdatePhase.Updated } a && addsRead.Add(a)) listed = true;
                if (listed) { Reload(); changed = true; }
                foreach (var row in rows)
                    if (updates.Of(row.WorkshopId) is { } u)
                    {
                        row.Item = steam.Item(row.WorkshopId);
                        if (u.Phase == UpdatePhase.Updated && row.Outdated) { row.Outdated = false; changed = true; }
                    }
                if (FilesTick(updates)) changed = true;
                // (The fresh details each update read, for the rows' notes and dates.)
            }
            return changed;
        }

        /// Steam's install of a Workshop mod against what Steam recorded (WorkshopFiles): why it
        /// lacks files, else null (and without the record).
        string? SteamProblem(ulong id)
        {
            if (workshopFolder is not { } wf || !WorkshopFiles.ReadState(wf).TryGetValue(id, out var item)) return null;
            try { return WorkshopFiles.SteamProblem(item, WorkshopFiles.ItemFolder(wf, id), out _); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        /// A mod whose files were missing checked again once its update ended (on FileWork's
        /// thread, after the install), its row then as found. True when one came.
        bool FilesTick(ModUpdates updates)
        {
            if (workshopFolder is not { } wf) return false;
            foreach (var row in rows)
                if (row.FilesMissing != null && updates.Of(row.WorkshopId) is { Phase: UpdatePhase.Updated } u && filesRechecked.Add(u) && !filesRechecks.ContainsKey(row.WorkshopId))
                {
                    var (id, settings, data, label) = (row.WorkshopId, GameSettings, m.C.PersistentDataPath, u.Updated);
                    filesRechecks[id] = files.Run(() => WorkshopFiles.ReadState(wf).TryGetValue(id, out var item)
                        ? WorkshopFiles.CheckOne(settings, wf, item, ModsFile.Read(ModsFile.PathIn(settings), out _)?.Entries.FirstOrDefault(e => e.Platform == ModsFile.Steam && e.Id == id.ToString(CultureInfo.InvariantCulture))?.Version ?? label,
                            WorkshopFiles.Recorded(data).TryGetValue(id, out var r) ? r : null)
                        : null);
                }
            bool came = false;
            foreach (var (id, t) in filesRechecks.Where(p => p.Value.IsCompleted).ToList())
            {
                filesRechecks.Remove(id);
                var why = t.IsCompletedSuccessfully ? t.Result : null;
                var name = rows.FirstOrDefault(r => r.WorkshopId == id)?.Name ?? id.ToString(CultureInfo.InvariantCulture);
                m.C.Log(why == null ? $"mods: {name} (Workshop {id}): its files are whole again" : new WorkshopFiles.Suspect(id, name, why).Line);
                var next = new Dictionary<ulong, string>(filesMissing);
                if (why == null) next.Remove(id);
                else next[id] = why;
                filesMissing = next;
                foreach (var row in rows.Where(r => r.WorkshopId == id)) row.FilesMissing = why;
                came = true;
            }
            return came;
        }

        public bool Loading => reviewTask != null || !Ready;

        /// Updates started here, as "Updating mods · 1 of 2" counts them, and the current one
        /// with its bytes.
        public (int Done, int All, ModUpdate? Current) UpdateProgress()
        {
            var all = Updates?.All ?? [];
            return (all.Count(u => u.Ended), all.Count, all.FirstOrDefault(u => u.Phase == UpdatePhase.Downloading) ?? all.FirstOrDefault(u => u.Active));
        }

        public bool UpdatesRunning => Updates is { Running: true };

        /// The updates that ended without one (failed, or waiting for the game to close).
        /// (A new subscription's add isn't one: the game adds the mod itself, off, at its start.)
        public List<ModUpdate> FailedUpdates => Updates?.All.Where(u => !u.New && u.Phase is UpdatePhase.Failed or UpdatePhase.WaitingForGame).ToList() ?? [];

        /// Update before Play: the player's "the launcher updates the mods", which the sync and
        /// the adds of new subscriptions belong to; off, the launcher leaves them to the game.
        public bool SyncOn => Mode == ModHolds.Mode.BeforePlay;

        /// The Updates mode (ModHolds): In game, Before Play or Manual.
        public ModHolds.Mode Mode => ModHolds.ModeOf(m.Settings);
        /// The Workshop mods the player paused (shown outside Manual only: ShowsPaused).
        public IReadOnlySet<ulong> Paused => m.Settings.PausedMods;
        /// The row shows as paused: a paused Workshop mod, outside Manual.
        public bool ShowsPaused(ModRow row) => ModHolds.ShowsPaused(Mode, Paused, row.WorkshopId);
        /// Out of date as the page counts it (the Out of date tab, Update all, the Play page):
        /// a newer upload, a paused mod's aside (outside Manual).
        public bool OutOfDate(ModRow row) => ModHolds.OutOfDate(Mode, Paused, row.WorkshopId, row.Outdated);

        /// Steam's download of a subscribed item it hasn't installed yet (Pending): its bytes, or
        /// null when none runs.
        public (ulong Done, ulong Total)? SteamDownload(ModRow row)
        {
            if (Steam is not { Started: true } s || row.WorkshopId == 0) return null;
            var item = s.Item(row.WorkshopId);
            return item.Busy ? s.Progress(row.WorkshopId) : null;
        }

        /// The game's start-up sync of its Workshop mods done now, from Steam's installs
        /// (WorkshopSync), with Update before Play on: when Steam's items or their details were
        /// read again, when the setting is turned on, and before Play.
        /// Never while the game runs, nor for a mod an update or add is busy with. True when
        /// mods.json changed (the list is read again).
        public bool Sync(string why)
        {
            if (Steam is not { Started: true } s || subscribed == null || gameCopy == null || Updates is not { } updates || !Ready) return false;
            if (!SyncOn) return false;
            // One pass at a time; asked again meanwhile: once more after it.
            if (syncTask != null) { syncAgain ??= why; return false; }
            m.C.Log($"launcher: sync ({why})");
            // What the pass needs of the window's state, taken now: Steam's items (Steam is the
            // window thread's), the details, and the mods an update or add is busy with.
            var subs = subscribed.ToHashSet();
            var known = new Dictionary<ulong, WorkshopDetails>(details);
            var items = new Dictionary<ulong, WorkshopItem>();
            foreach (var id in subs.Concat(rows.Select(r => r.WorkshopId)).Where(id => id != 0)) items[id] = s.Item(id);
            var busy = updates.All.Where(u => u.Active || u.Phase == UpdatePhase.WaitingForGame).Select(u => u.Id).ToHashSet();
            // (A paused mod is held at its copy: the sync leaves it as it is.)
            busy.UnionWith(Paused);
            bool on = SyncOn;
            var copy = gameCopy;
            var log = m.C.Log;
            syncTask = files.Run(() => WorkshopSync.Run(on, GameSettings, copy, id => items.GetValueOrDefault(id), subs, known, busy.Contains, log));
            SyncEnded();
            return true;
        }

        Task<bool>? syncTask;
        string? syncAgain;

        /// The sync's pass taken in once done: the list read again when mods.json changed.
        bool SyncEnded()
        {
            if (syncTask is not { IsCompleted: true } t) return false;
            syncTask = null;
            if (t.IsCompletedSuccessfully && t.Result) Reload();
            else if (!t.IsCompletedSuccessfully) m.C.Log($"launcher: sync failed: {t.Exception?.InnerException?.Message}");
            if (syncAgain is { } again)
            {
                syncAgain = null;
                Sync(again);
            }
            return true;
        }

        /// The launcher's disk work on the mods is queued or running (FileWork).
        public bool FilesBusy => files.Busy;

        /// Waits for the disk work queued so far (Play: the game starts after it), the sync's
        /// passes taken in. (No update is started here: Play without updating leaves them.)
        public void WaitForFiles()
        {
            do
            {
                files.Wait();
                SyncEnded();
            } while (syncTask != null);
        }

        /// New subscriptions being added (Steam downloading them): Play waits for them.
        public bool Adding => SyncOn && Updates?.All.Any(u => u.New && u.Active) == true;

        public ModUpdate? UpdateOf(ModRow row) => row.WorkshopId == 0 ? null : Updates?.Of(row.WorkshopId);

        /// Update (and Retry): Steam downloads it now.
        public void Update(ModRow row)
        {
            if (Updates == null || row.WorkshopId == 0) return;
            Updates.Start(row.WorkshopId, row.Name, Environment.TickCount64);
            Reload();
        }

        public void UpdateAll()
        {
            if (!Ready) return;
            foreach (var row in rows.Where(r => OutOfDate(r) && UpdateOf(r) is not { Active: true })) Update(row);
        }

        /// Whether the original game runs now: the mods list is then the
        /// game's, which writes it when it quits, so the launcher leaves it alone.
        public static bool GameRunning()
        {
            // Another Moono game can't run beside the launcher, which holds the single-instance
            // check (SingleInstance) for the game it starts; the original can. The launcher's
            // tests (ONI_LAUNCHER_NO_GAME=1) share the machine with other tests' original games.
            if (Environment.GetEnvironmentVariable("ONI_LAUNCHER_NO_GAME") == "1") return false;
            var found = Process.GetProcessesByName("OxygenNotIncluded");
            foreach (var p in found) p.Dispose();
            return found.Length > 0;
        }

        /// A mod on or off for the DLC context the game shows, written to mods.json at once.
        public string? SetOn(ModRow row, bool on)
        {
            if (File == null) return Problem;
            if (GameRunning()) return LauncherText.T("GAME_IS_RUNNING");
            // Read again: what the game last wrote, with this one change. (Under the gate: a copy
            // being made writes mods.json too.)
            lock (ModsFile.Gate)
            {
                var fresh = ModsFile.Read(File.Path, out var problem);
                if (fresh == null) return problem;
                var entry = fresh.Entries.FirstOrDefault(e => e.Key == row.Entry.Key);
                if (entry == null) return LauncherText.T("MOD_GONE");
                ModsFile.Set(entry, Dlc, on);
                try
                {
                    fresh.Write();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return e.Message;
                }
            }
            m.C.Log($"launcher: {row.Name} {(on ? "on" : "off")}{(Dlc.Length > 0 ? " (" + Dlc + ")" : "")}");
            Reload();
            return null;
        }

        // ----- The side panel's pictures and notes -----

        readonly Dictionary<string, Task<DecodedPicture?>> pictures = new();
        /// The launcher's HTTP client (the system's proxy), for previews, GitHub and onimaxxing.
        internal static readonly HttpClient http = MakeHttp();

        GitHubMods? github;
        AddMods? add;
        /// Local mods' GitHub updates, kept versions and roll backs; Add mod.
        public GitHubMods GitHub => github ??= new GitHubMods(m.C.PersistentDataPath, GameSettings, () => m.Settings.GitHubMirror, () => m.GameBuild, http, m.C.Log);
        public AddMods Add => add ??= new AddMods(GitHub, m.C.PersistentDataPath, GameSettings, m.C.Log);

        /// The mods' downloads and installs for the taskbar's progress (TaskbarProgress): the
        /// Workshop's updates and adds, GitHub's updates and roll backs, and Add mod's download
        /// and install (not known how far along).
        public List<ProgressItem> ProgressItems()
        {
            var items = new List<ProgressItem>();
            foreach (var u in Updates?.All ?? [])
                items.Add(ProgressItem.Of("workshop:" + u.Id, u.Phase, (long)Math.Min(u.Bytes, long.MaxValue), (long)Math.Min(u.Total, long.MaxValue)));
            if (github != null)
                foreach (var (key, c) in github.Changes)
                    items.Add(ProgressItem.Of("github:" + key, c.Phase, c.Bytes, c.Total));
            if (add != null)
                items.Add(new ProgressItem("add", add.Opening != null || add.Installing != null, add.Problem != null, null));
            return items;
        }

        static HttpClient MakeHttp()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (OniMoono launcher)");
            return h;
        }

        /// A mod's preview picture, decoded (with its thumbnail) off the launcher's thread: its
        /// Workshop preview (cached in the oni-moono folder), else its folder's preview.png; null
        /// while loading or when it has none.
        public DecodedPicture? Picture(ModRow row)
        {
            var key = row.Entry.Key;
            if (!pictures.TryGetValue(key, out var task))
            {
                var url = row.Details?.PreviewUrl;
                var local = ModFolder.Preview(row.Folder);
                var cache = row.WorkshopId != 0 ? Path.Combine(m.C.PersistentDataPath, "oni-moono", "previews", row.WorkshopId + ".img") : null;
                pictures[key] = task = Task.Run(async () => DecodedPicture.From(await Bytes()));
                async Task<byte[]?> Bytes()
                {
                    // ONI_LAUNCHER_SLOW_PREVIEWS=MS (captures of the loading state): each preview later.
                    if (int.TryParse(Environment.GetEnvironmentVariable("ONI_LAUNCHER_SLOW_PREVIEWS"), out var slow)) await Task.Delay(slow);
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
                }
            }
            return task.IsCompletedSuccessfully ? task.Result : null;
        }

        public void ForgetPicture(ModRow row) => pictures.Remove(row.Entry.Key);

        /// The mod's preview is still being fetched or read.
        public bool PictureLoading(ModRow row) => pictures.TryGetValue(row.Entry.Key, out var task) && !task.IsCompleted;

        /// The mod's full description is still being asked for (LongDescription).
        public bool DescriptionLoading(ModRow row) => row.WorkshopId != 0 && descriptions.ContainsKey(row.WorkshopId);

        ReleaseNotesStore? notesStore;
        ReleaseNotesStore NotesStore => notesStore ??= new ReleaseNotesStore(ReleaseNotesStore.DefaultHandler(), Path.Combine(m.C.PersistentDataPath, "oni-moono", "notes"), m.C.Log);

        /// A Workshop mod's change notes, newest first, and whether they are loading or failed
        /// (ReleaseNotesStore: the selected mod's only, debounced, one request at a time, kept on
        /// disk by its upload).
        public (NotesState State, List<(DateTime When, string Text)>? Notes, string? Why) Notes(ModRow row)
        {
            if (row.WorkshopId == 0) return (NotesState.Loaded, [], null);
            if (sample != null) return (NotesState.Loaded, [(DateTime.UtcNow.AddDays(-1), "Fixed copied buildings keeping their old rotation.\nWorks with the game's latest update.")], null);
            if (Environment.GetEnvironmentVariable("ONI_LAUNCHER_OFFLINE") == "1") return (NotesState.Loaded, [], null);
            return NotesStore.Get(row.WorkshopId, row.Details?.Updated ?? 0, Environment.TickCount64);
        }

        public void RetryNotes(ModRow row) => NotesStore.Retry(row.WorkshopId, row.Details?.Updated ?? 0, Environment.TickCount64);

        public void Dispose()
        {
            // (A copy being made ends first: the process's end would cut it.)
            files.Wait();
            // (Play during Steam's start: it ends first, then lets Steam go.)
            try { steamTask?.Wait(); }
            catch (AggregateException) { }
            if (steamTask is { IsCompletedSuccessfully: true } t && Steam == null) Steam = t.Result.Steam;
            Steam?.Dispose();
        }
    }

    /// The sample Workshop's Steam (ONI_LAUNCHER_SAMPLE_WORKSHOP): the listed items out of date
    /// until an update, which downloads 5.4 MB in 6 seconds, one after the other.
    internal sealed class SampleWorkshop : IWorkshop
    {
        const long Ms = 6000;
        const ulong Bytes = 5_400_000;
        readonly HashSet<ulong> outdated;
        readonly Dictionary<ulong, long> starts = new();
        readonly Dictionary<ulong, uint> done = new();
        readonly List<(ulong, int)> results = new();
        long now = Environment.TickCount64;
        /// The Workshop's last update of every item: a day ago.
        public readonly uint Updated = (uint)DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();

        /// ONI_LAUNCHER_SAMPLE_FAIL=ID,…: the sample's items whose first update fails (Steam error 2;
        /// Retry then finds Steam's copy current).
        readonly HashSet<ulong> failing = (Environment.GetEnvironmentVariable("ONI_LAUNCHER_SAMPLE_FAIL") ?? "").Split(',')
            .Select(id => ulong.TryParse(id, out var n) ? n : 0).Where(n => n != 0).ToHashSet();

        public SampleWorkshop(IEnumerable<ulong> outdated) => this.outdated = outdated.ToHashSet();

        public bool LoggedOn => true;

        public WorkshopItem Item(ulong id)
        {
            uint state = WorkshopItem.Subscribed | WorkshopItem.Installed;
            bool old = outdated.Contains(id) && !done.ContainsKey(id);
            if (old) state |= WorkshopItem.NeedsUpdate;
            if (old && starts.TryGetValue(id, out var at)) state |= now >= at ? WorkshopItem.Downloading : WorkshopItem.DownloadPending;
            uint installed = done.TryGetValue(id, out var when) ? when : old ? Updated - 30 * 86400 : Updated + 3600;
            return new WorkshopItem(id, state, Path.GetTempPath(), Bytes, installed);
        }

        public (ulong Done, ulong Total) Progress(ulong id) =>
            starts.TryGetValue(id, out var at) && !done.ContainsKey(id) && now >= at ? ((ulong)(Bytes * Math.Clamp((now - at) / (double)Ms, 0, 1)), Bytes) : (0, 0);

        public bool Download(ulong id)
        {
            if (!outdated.Contains(id) || done.ContainsKey(id)) { results.Add((id, 1)); return true; }
            long after = starts.Values.Select(at => at + Ms).DefaultIfEmpty(now).Max();
            starts[id] = Math.Max(after, now);
            return true;
        }

        public void Tick(long time)
        {
            now = time;
            foreach (var (id, at) in starts)
                if (!done.ContainsKey(id) && now - at >= Ms)
                {
                    done[id] = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    results.Add((id, failing.Contains(id) ? 2 : 1));
                }
        }

        public List<(ulong Id, int Result)> TakeDownloadResults()
        {
            var list = new List<(ulong, int)>(results);
            results.Clear();
            return list;
        }

        readonly Dictionary<ulong, DetailsAnswer> answers = new();
        ulong calls;

        public ulong QueryDetails(IReadOnlyList<ulong> ids, uint maxAge, bool longDescription)
        {
            answers[++calls] = new DetailsAnswer(1, ids.Select(id => new WorkshopDetails(id, "", "", Updated, null, 1, id, (long)Bytes)).ToList());
            return calls;
        }

        public DetailsAnswer? TakeDetails(ulong call) => answers.Remove(call, out var a) ? a : null;
        readonly List<(ulong, int)> fileResults = new();

        /// The direct download of a failing item ends in Steam error 2 (ONI_LAUNCHER_SAMPLE_FAIL).
        public bool DownloadFile(ulong file, string path)
        {
            if (!failing.Contains(file)) return false;
            fileResults.Add((file, 2));
            return true;
        }

        public (ulong Done, ulong Total) FileProgress(ulong file) => (0, 0);

        public List<(ulong File, int Result)> TakeFileResults()
        {
            var list = new List<(ulong, int)>(fileResults);
            fileResults.Clear();
            return list;
        }
    }

    /// The sample Workshop's game copies: installed without touching a file.
    /// ONI_LAUNCHER_SAMPLE_SLOW_INSTALL=MS: each install takes that long (as a large mod's copy),
    /// for the check that the window keeps drawing meanwhile.
    internal sealed class SampleGameCopy : IGameCopy
    {
        readonly int slow = int.TryParse(Environment.GetEnvironmentVariable("ONI_LAUNCHER_SAMPLE_SLOW_INSTALL"), out var ms) ? ms : 0;
        public bool GameRunning() => false;
        public string? Install(ulong id, string source, uint updated, string? title = null)
        {
            if (slow > 0) System.Threading.Thread.Sleep(slow);
            return null;
        }
        public string? Remove(ulong id) => null;
        public string? TurnOff(ulong id) => null;
        public string? Record(ulong id, ulong file, uint updated, string source) => null;
    }
}
