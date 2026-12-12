#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OniMoono.Host.Launcher
{
    /// Where one mod's update stands (ModUpdates).
    internal enum UpdatePhase { Queued, Downloading, Installing, WaitingForGame, Updated, Failed }

    /// One mod's update: its phase, the bytes downloaded, and why it failed.
    internal sealed class ModUpdate
    {
        public required ulong Id;
        public required string Title;
        public UpdatePhase Phase;
        /// For Failed: "offline", "Steam error 2", "not on the Workshop", ….
        public string? Failure;
        public ulong Bytes, Total;
        /// The Workshop's current upload: its update time, file handle and size.
        public uint Updated;
        public ulong File;
        public long FileSize;
        /// Steam's DownloadItem (Steam), then the upload's file directly (Direct).
        public bool Direct;
        public long StartedAt, ProgressAt;
        public int Tries;
        /// Steam's DownloadItemResult_t said OK.
        public bool SteamOk;
        /// Steam was asked to download its current install again, which lacked files (a SteamPipe
        /// item's: Steam checks its files then; a legacy item's it doesn't, WorkshopFiles).
        public bool SteamRepair;
        /// The verified zip (or folder) the game's copy is made from.
        public string? Source;
        /// The upload's details, asked for uncached before anything else.
        public WorkshopCheck? Details;
        /// Installing: the copy being made off the window's thread (FileWork), taken in by Tick.
        internal Task<InstallResult>? Work;
        /// An add dropped (ModUpdates.Forget) while its copy was being made: taken out once made.
        internal bool Dropped;
        /// A Workshop subscription the game hasn't listed yet (ModUpdates.Add): its first copy,
        /// made from Steam's install once Steam has downloaded it (never the direct path: the
        /// game takes a mod only from an installed item), with a new mods.json entry, off.
        public bool New;
        /// Still going: Play's Update before Play waits for these.
        public bool Active => Phase is UpdatePhase.Queued or UpdatePhase.Downloading or UpdatePhase.Installing;
        public bool Ended => !Active;
    }

    /// What an install off the window's thread did (ModUpdates.InstallJob): the game was running
    /// (nothing done), why it failed, and what to log.
    internal sealed record InstallResult(bool GameRunning, string? Problem, List<string> Lines);

    /// The launcher's disk work on the mods (the game's copies made, the sync, the records), off
    /// the window's thread and one job at a time, in the order asked: a copy of hundreds of MB
    /// takes seconds, and the window (and the screen reader's tree) must keep drawing meanwhile.
    /// Inline (the tests' default): each job runs in the caller's call.
    internal sealed class FileWork
    {
        readonly bool inline;
        readonly object gate = new();
        Task last = Task.CompletedTask;
        int pending;

        public FileWork(bool inline = false) => this.inline = inline;

        /// The inline work, for the tests and the sample Workshop.
        public static FileWork Inline => new(inline: true);

        /// A job queued or running.
        public bool Busy => Volatile.Read(ref pending) > 0;

        public Task<T> Run<T>(Func<T> job)
        {
            if (inline)
            {
                try { return Task.FromResult(job()); }
                catch (Exception e) { return Task.FromException<T>(e); }
            }
            lock (gate)
            {
                Interlocked.Increment(ref pending);
                var t = last.ContinueWith(_ =>
                {
                    try { return job(); }
                    finally { Interlocked.Decrement(ref pending); }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                last = t;
                return t;
            }
        }

        /// Waits for every job queued so far (Play, the launcher's end).
        public void Wait()
        {
            Task t;
            lock (gate) t = last;
            try { t.Wait(); }
            catch (AggregateException) { }
        }
    }

    /// The game's copies of Workshop mods (mods/Steam/ID and mods.json), which ModUpdates
    /// installs as the game does. Install, Record, Remove and TurnOff run on FileWork's thread.
    internal interface IGameCopy
    {
        bool GameRunning();
        /// Installs `source` (a zip, or a folder) as the item's copy with mods.json's
        /// label.version `updated`; null on success, else why not. `title`: a new subscription's,
        /// for the mods.json entry added when there is none (as KMod.Manager.Subscribe adds it).
        string? Install(ulong id, string source, uint updated, string? title = null);
        /// A Workshop mod's copy and entry removed as the game's Unsubscribe removes them; null
        /// on success, else why not.
        string? Remove(ulong id);
        /// A Workshop mod turned off in every DLC context; null on success, else why not.
        string? TurnOff(ulong id);
        /// The launcher's record of the install (OniMoono.Mods.ModRecords): the upload and its
        /// content's hash, from `source`; null on success, else why not.
        string? Record(ulong id, ulong file, uint updated, string source);
    }

    /// A check of the Workshop's details for many items (docs/LAUNCHER.md, "Mod updates"): one
    /// query per 50 items, one at a time, answered from Steam's cache up to MaxAge seconds old.
    /// Busy, Limit Exceeded or no answer in TimeoutMs asks again after 2, 5 and 15 seconds, then
    /// gives up (Failed); what came before stays found.
    internal sealed class WorkshopCheck
    {
        public const int Batch = 50;
        public const long TimeoutMs = 10_000;
        public static readonly long[] BackoffMs = [2_000, 5_000, 15_000];

        readonly IWorkshop steam;
        readonly Action<string> log;
        readonly List<ulong[]> batches = new();
        readonly bool longDescription;
        readonly long startedAt;
        int next, attempt;
        ulong call;
        long sentAt, retryAt;
        public readonly uint MaxAge;
        public readonly Dictionary<ulong, WorkshopDetails> Found = new();
        public bool Done, Failed;
        /// The last failure's words ("Steam error 25", "no answer").
        public string? Why;
        public int Batches => batches.Count;

        public WorkshopCheck(IWorkshop steam, IReadOnlyList<ulong> ids, uint maxAge, bool longDescription, long now, Action<string> log)
        {
            this.steam = steam;
            this.log = log;
            this.longDescription = longDescription;
            MaxAge = maxAge;
            startedAt = retryAt = now;
            for (int i = 0; i < ids.Count; i += Batch) batches.Add(ids.Skip(i).Take(Batch).ToArray());
            if (batches.Count == 0) Done = true;
        }

        public bool Ended => Done || Failed;

        /// Sends, polls and retries; true when it ended in this call.
        public bool Tick(long now)
        {
            if (Ended) return false;
            if (call == 0)
            {
                if (now < retryAt) return false;
                call = steam.QueryDetails(batches[next], MaxAge, longDescription);
                sentAt = now;
                if (call == 0) return Retry(now, "not sent");
            }
            var answer = steam.TakeDetails(call);
            if (answer == null) return now - sentAt > TimeoutMs && Retry(now, "no answer");
            if (answer.Result == 1)
            {
                foreach (var d in answer.Items) Found[d.Id] = d;
                (call, attempt) = (0, 0);
                if (++next < batches.Count) return false;
                Done = true;
                log($"launcher: the Workshop's details for {batches.Sum(b => b.Length)} mods: {batches.Count} queries, {now - startedAt} ms (cached up to {MaxAge} s)");
                return true;
            }
            return Retry(now, $"Steam error {answer.Result}");
        }

        bool Retry(long now, string why)
        {
            call = 0;
            Why = why;
            if (attempt >= BackoffMs.Length)
            {
                Failed = true;
                log($"launcher: the Workshop's details: {why}; gave up after {attempt + 1} tries");
                return true;
            }
            retryAt = now + BackoffMs[attempt++];
            log($"launcher: the Workshop's details: {why}; asking again in {BackoffMs[attempt - 1] / 1000} s");
            return false;
        }
    }

    /// The launcher's mod updates (docs/LAUNCHER.md, "Mod updates"). For each mod:
    ///
    /// 1. The Workshop's details, uncached: the upload's update time, file handle and size (a
    ///    removed or private item: "not on the Workshop").
    /// 2. Steam first: with Steam's state NeedsUpdate (not downloading or pending, which the game
    ///    and Mod Updater guard too) DownloadItem, and its DownloadItemResult_t, with a stall
    ///    watchdog: StallMs without bytes or the Downloading bit asks once more, then gives up on
    ///    Steam's path.
    /// 3. Steam's install verified: its timestamp no older than the upload's (less Margin) and,
    ///    for a legacy item's single file, its size the upload's.
    /// 4. Else the direct path: ISteamRemoteStorage::UGCDownloadToLocation of the upload's file
    ///    (the legacy items' path; the game's ForceDownloadContent and Mod Updater use it) to the
    ///    launcher's own folder, its size checked and opened as a zip.
    /// 5. Only while the game isn't running: after a direct download Steam's own legacy file
    ///    replaced with it (ReplaceFile, as the game's ForceDownloadContent), and the game's copy
    ///    installed from that zip as the game installs it (IGameCopy).
    ///
    /// Updated only when the game's copy is the upload's; else Failed with the reason. Nothing
    /// waits for ever: the overall limit and the watchdogs end each step.
    internal sealed class ModUpdates
    {
        /// The slack between the Workshop's update time and Steam's install time (Mod Updater's).
        public const uint Margin = 600;
        public const long StallMs = 30_000;
        /// A step's overall limit: 2 minutes, and a minute for each 6 MB (100 KB/s).
        public static long LimitMs(ulong bytes) => 120_000 + (long)(bytes / 100);

        /// Out of date: the game's copy (mods.json's label.version, the upload's rtimeUpdated
        /// the game unpacked) is older than the Workshop's upload; without that, Steam's state
        /// says so or its install is older than the upload (less ModUpdates.Margin).
        internal static bool OutOfDate(WorkshopItem? item, WorkshopDetails? d, long gameCopy, OniMoono.Mods.ModRecord? record = null) =>
            OutOfDate(item, d, gameCopy, record, out _);

        /// `recordStale`: the record is of another upload, but Steam and the game updated the mod
        /// since (Steam's install current, the game's copy unpacked from this upload): current,
        /// and the record to write again.
        internal static bool OutOfDate(WorkshopItem? item, WorkshopDetails? d, long gameCopy, OniMoono.Mods.ModRecord? record, out bool recordStale)
        {
            recordStale = false;
            bool steamCurrent = item != null && !item.Outdated && item.InstalledAt != 0 && d is { Updated: > 0 } && item.InstalledAt + Margin >= d.Updated;
            // The launcher's record decides when there is one (Steam's flags and dates are hints):
            // another upload than the one installed, or a game copy the game unpacked since.
            if (record != null && d is { Updated: > 0, File: > 0 })
            {
                if (record.Is(d.File, d.Updated)) return gameCopy > 1_000_000_000 && gameCopy != record.Updated;
                if (gameCopy == d.Updated && steamCurrent) { recordStale = true; return false; }
                return true;
            }
            if (item == null) return false;
            // (A Workshop mod's label.version is a time; a made-up list's may be 1.) The game's
            // copy current by its label, but Steam's install older than the upload: the game would
            // have unpacked Steam's stale file under the new label.
            if (gameCopy > 1_000_000_000 && d is { Updated: > 0 })
                return d.Updated > gameCopy || item.InstalledAt != 0 && item.InstalledAt + Margin < d.Updated;
            if (item.Outdated) return true;
            return d is { Updated: > 0 } && item.InstalledAt != 0 && d.Updated > item.InstalledAt + ModUpdates.Margin;
        }

        /// What Play does with Update before Play ticked (LauncherMods.PressPlay), by the details
        /// check and the updates it found.
        internal enum PlayStep { Play, WaitForCheck, CheckFailed, Update }

        /// The Play page's line when Update before Play couldn't finish: "Couldn't check for
        /// updates (Steam is offline)", "Couldn't update DGSM (Steam error 2)", "Couldn't update
        /// 3 mods: A (…), B (…) and 1 more".
        internal static string FailureLine(bool checkFailed, string? checkWhy, IReadOnlyList<(string Title, string Why)> failed)
        {
            if (checkFailed || failed.Count == 0) return checkWhy is { Length: > 0 } why ? LauncherText.T("CHECK_FAILED_WHY", why) : LauncherText.T("CHECK_FAILED");
            if (failed.Count == 1) return LauncherText.T("UPDATE_FAILED_ONE", failed[0].Title, failed[0].Why);
            return LauncherText.T("UPDATE_FAILED_MANY", failed.Count, LauncherText.List(failed.Select(f => $"{f.Title} ({f.Why})"), failed.Count, shown: 2));
        }

        internal static PlayStep OnPlay(bool updateBeforePlay, bool checking, bool checkFailed, int outdated) =>
            !updateBeforePlay ? PlayStep.Play
            : checking ? PlayStep.WaitForCheck
            : checkFailed ? PlayStep.CheckFailed
            : outdated > 0 ? PlayStep.Update
            : PlayStep.Play;

        readonly IWorkshop steam;
        readonly IGameCopy game;
        readonly string staging;
        readonly Action<string> log;
        readonly FileWork work;
        /// Steam's install of an item against what Steam recorded (WorkshopFiles.SteamProblem):
        /// why it lacks files, else null.
        readonly Func<ulong, string?> steamProblem;
        readonly List<ModUpdate> all = new();
        long gameCheckedAt = long.MinValue;
        bool gameRunning;
        bool droppedEnded;

        /// `work`: where the game's copies are made (default: inline, in Tick's call).
        public ModUpdates(IWorkshop steam, IGameCopy game, string staging, Action<string> log, FileWork? work = null, Func<ulong, string?>? steamProblem = null)
        {
            this.steamProblem = steamProblem ?? (_ => null);
            this.steam = steam;
            this.game = game;
            this.staging = staging;
            this.log = log;
            this.work = work ?? FileWork.Inline;
        }

        /// An add dropped while its copy was made has ended since the last call (its copy and
        /// entry may need the sync's removal).
        public bool TakeDroppedEnded()
        {
            bool was = droppedEnded;
            droppedEnded = false;
            return was;
        }

        public IReadOnlyList<ModUpdate> All => all;
        public ModUpdate? Of(ulong id) => all.FirstOrDefault(u => u.Id == id);
        public bool Running => all.Any(u => u.Active);

        /// Starts an update (again after an end: Retry); the running one when one runs.
        public ModUpdate Start(ulong id, string title, long now) => Start(id, title, now, isNew: false);

        /// A new subscription's first copy and mods.json entry (docs/LAUNCHER.md, "Mods"): the
        /// upload's details, Steam's download (asked for when Steam hasn't started it), then the
        /// game's copy made from Steam's install as the game makes it, so the game's next start
        /// finds it current and asks for no restart even when it was turned on.
        public ModUpdate Add(ulong id, string title, long now) => Start(id, title, now, isNew: true);

        /// A new subscription's add dropped (unsubscribed again, or to start over); true when its
        /// copy was made.
        public bool Forget(ulong id, out ModUpdate? dropped)
        {
            dropped = Of(id);
            if (dropped is not { New: true }) return false;
            // (Its copy being made: taken out once made, Tick.)
            if (dropped.Work != null)
            {
                if (!dropped.Dropped) log($"launcher: {dropped.Title} ({id}): its add dropped once its copy is made");
                dropped.Dropped = true;
                return false;
            }
            all.Remove(dropped);
            log($"launcher: {dropped.Title} ({id}): its add dropped");
            return dropped.Phase == UpdatePhase.Updated;
        }

        ModUpdate Start(ulong id, string title, long now, bool isNew)
        {
            if (Of(id) is { Active: true } running) return running;
            all.RemoveAll(u => u.Id == id);
            var u = new ModUpdate { Id = id, Title = title, StartedAt = now, ProgressAt = now, New = isNew };
            all.Add(u);
            log($"launcher: {(isNew ? "adding" : "updating")} {title} ({id})");
            if (!steam.LoggedOn) return Fail(u, "offline");
            u.Details = new WorkshopCheck(steam, [id], 0, false, now, log);
            Tick(now);
            return u;
        }

        /// The upload's details came: Steam's path, or straight to its install's check.
        void Begin(ModUpdate u, long now)
        {
            var check = u.Details!;
            u.Details = null;
            u.StartedAt = u.ProgressAt = now;
            ulong id = u.Id;
            string title = u.Title;
            if (check.Failed || !check.Found.TryGetValue(id, out var details)) { Fail(u, check.Failed ? LauncherText.T("WORKSHOP_NO_ANSWER") : LauncherText.T("NOT_ON_WORKSHOP")); return; }
            log($"launcher: {title} ({id}): the Workshop's upload of {details.Updated}, {details.FileSize} bytes (EResult {details.Result})");
            if (!details.OnWorkshop) { Fail(u, details.Result is 9 or 15 ? LauncherText.T("NOT_ON_WORKSHOP") : LauncherText.T("STEAM_ERROR", details.Result)); return; }
            (u.Updated, u.File, u.FileSize, u.Total) = (details.Updated, details.File, details.FileSize, (ulong)Math.Max(0, details.FileSize));
            var item = steam.Item(id);
            if (u.New && !item.Busy && !item.Outdated && (item.State & WorkshopItem.Installed) == 0)
            {
                // (Subscribed a moment ago: Steam hasn't queued its download yet.)
                u.Tries = 1;
                if (!steam.Download(id)) Fail(u, "Steam didn't start its download");
            }
            else if (item.Busy) { u.Tries = 1; log($"launcher: {title} ({id}): Steam is downloading it already"); }
            else if (item.Outdated)
            {
                u.Tries = 1;
                if (!steam.Download(id)) { log($"launcher: {title} ({id}): Steam didn't start its download"); Direct(u, now); }
            }
            else AfterSteam(u, item, now);
        }

        ModUpdate Fail(ModUpdate u, string why)
        {
            u.Phase = UpdatePhase.Failed;
            u.Failure = why;
            log($"launcher: {u.Title} ({u.Id}) couldn't update: {why}");
            return u;
        }

        /// The words for a failing EResult.
        public static string Describe(int result) => result switch
        {
            3 or 20 => LauncherText.T("OFFLINE"), // No Connection, Service Unavailable
            9 or 15 => LauncherText.T("NOT_ON_WORKSHOP"), // File Not Found, Access Denied (private)
            _ => LauncherText.T("STEAM_ERROR", result),
        };

        /// Steam's install is the upload: its time, and a single file's size.
        bool SteamCurrent(ModUpdate u, WorkshopItem item, out string why)
        {
            why = "";
            if (item.Folder == null) { why = "Steam has no install"; return false; }
            if (item.InstalledAt + Margin < u.Updated) { why = $"Steam's install is from {item.InstalledAt}, the upload from {u.Updated}"; return false; }
            if (System.IO.File.Exists(item.Folder) && u.FileSize > 0 && new FileInfo(item.Folder).Length != u.FileSize)
            {
                why = $"Steam's install is {new FileInfo(item.Folder).Length} bytes, the upload {u.FileSize}";
                return false;
            }
            if (!System.IO.File.Exists(item.Folder) && !Directory.Exists(item.Folder)) { why = "Steam's install is missing"; return false; }
            if (steamProblem(u.Id) is { } lacking) { why = lacking; return false; }
            return true;
        }

        /// Steam's path ended (or had nothing to do): its install if current, else the direct path.
        void AfterSteam(ModUpdate u, WorkshopItem item, long now)
        {
            if (SteamCurrent(u, item, out var why))
            {
                log($"launcher: {u.Title} ({u.Id}): Steam's install is current");
                Install(u, item.Folder!, now);
            }
            else if (u.New) Fail(u, why);
            // A SteamPipe item's folder lacking files: Steam checks its files on a DownloadItem
            // and fetches what is missing or cut (a legacy item's file it doesn't: the direct
            // path below puts it back). Asked once.
            else if (!u.SteamRepair && item.Folder != null && Directory.Exists(item.Folder) && steam.Download(u.Id))
            {
                log($"launcher: {u.Title} ({u.Id}): {why}; Steam asked to check and download its files");
                (u.SteamRepair, u.SteamOk, u.Phase, u.Tries) = (true, false, UpdatePhase.Queued, 1);
                u.StartedAt = u.ProgressAt = now;
            }
            else
            {
                log($"launcher: {u.Title} ({u.Id}): {why}; downloading the upload directly");
                Direct(u, now);
            }
        }

        string StagedPath(ulong id) => Path.Combine(staging, id + ".zip");

        void Direct(ModUpdate u, long now)
        {
            // A new subscription waits for Steam's install: the game takes a mod only from one
            // (KMod.Steam.MakeMod), and one it doesn't take it unsubscribes at its start.
            if (u.New) { Fail(u, "Steam's download didn't finish"); return; }
            u.Direct = true;
            u.Phase = UpdatePhase.Queued;
            u.StartedAt = u.ProgressAt = now;
            u.Bytes = 0;
            var path = StagedPath(u.Id);
            try
            {
                Directory.CreateDirectory(staging);
                System.IO.File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Fail(u, e.Message); return; }
            if (u.File == 0) { Fail(u, "the Workshop has no file for it"); return; }
            if (!steam.DownloadFile(u.File, path)) Fail(u, "Steam didn't start the download");
        }

        /// The staged download checked: the upload's size, and a zip.
        string? CheckStaged(ModUpdate u)
        {
            var path = StagedPath(u.Id);
            if (!System.IO.File.Exists(path)) return "the download is missing";
            long size = new FileInfo(path).Length;
            if (u.FileSize > 0 && size != u.FileSize) return $"the download is {size} bytes, not {u.FileSize}";
            try
            {
                using var zip = ZipFile.OpenRead(path);
                if (zip.Entries.Count == 0) return "the download is an empty zip";
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return "the download isn't a zip";
            }
            return null;
        }

        void Install(ModUpdate u, string source, long now)
        {
            u.Source = source;
            u.Phase = UpdatePhase.Installing;
            TryInstall(u, now);
        }

        void TryInstall(ModUpdate u, long now)
        {
            if (now - gameCheckedAt >= 1000 || u.Phase == UpdatePhase.Installing)
            {
                gameRunning = game.GameRunning();
                gameCheckedAt = now;
            }
            if (gameRunning)
            {
                WaitForGame(u);
                return;
            }
            // The copy made off the window's thread (FileWork; it can take seconds), Installing
            // until it is taken in (Tick), so Play waits for it as for a download.
            u.Phase = UpdatePhase.Installing;
            // (Steam's legacy file, asked of Steam here: Steam is the window thread's.)
            string? steamFile = u.Direct && steam.Item(u.Id) is { Folder: { } f } ? f : null;
            var job = (u.Id, u.Title, Source: u.Source!, u.Updated, u.File, u.Direct, u.New, Staged: StagedPath(u.Id), SteamFile: steamFile);
            u.Work = work.Run(() => InstallJob(game, job.Id, job.Source, job.Updated, job.File, job.New ? job.Title : null, job.Direct, job.Staged, job.SteamFile));
            if (u.Work.IsCompleted) Installed(u, now);
        }

        void WaitForGame(ModUpdate u)
        {
            if (u.Phase != UpdatePhase.WaitingForGame) log($"launcher: {u.Title} ({u.Id}): the game is running; installing once it closes");
            u.Phase = UpdatePhase.WaitingForGame;
        }

        /// The install's disk work, on FileWork's thread: the game checked again (it may have
        /// started since the window's check), Steam's legacy file replaced after a direct download,
        /// the game's copy made, its record written and the staged zip deleted.
        static InstallResult InstallJob(IGameCopy game, ulong id, string source, uint updated, ulong file, string? newTitle, bool direct, string staged, string? steamFile)
        {
            var lines = new List<string>();
            if (game.GameRunning()) return new InstallResult(true, null, lines);
            // The upload downloaded directly: Steam's own legacy file replaced with it too, so the
            // upload, Steam's copy and the game's agree and the game's start-up sync (which
            // re-copies from Steam's file when label.version differs, and downloads again when
            // Steam's is older) has nothing to undo.
            // (A legacy file gone, folder and all: Steam still names it, and never fetches it again.)
            if (direct && steamFile != null && (System.IO.File.Exists(steamFile) || !Directory.Exists(steamFile) && steamFile.EndsWith("_legacy.bin", StringComparison.OrdinalIgnoreCase)))
                lines.Add(ReplaceFile(source, steamFile) is { } why ? $"Steam's file not replaced: {why}" : $"Steam's file replaced with the upload ({new FileInfo(steamFile).Length} bytes)");
            if (game.Install(id, source, updated, newTitle) is { } problem) return new InstallResult(false, problem, lines);
            // What is installed now, for the out-of-date check and the game's verified-mod-updates.
            if (game.Record(id, file, updated, source) is { } unrecorded) lines.Add($"not recorded: {unrecorded}");
            if (direct) try { System.IO.File.Delete(staged); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return new InstallResult(false, null, lines);
        }

        /// The install's result taken in (on the window's thread).
        void Installed(ModUpdate u, long now)
        {
            var t = u.Work!;
            u.Work = null;
            if (!t.IsCompletedSuccessfully)
            {
                Fail(u, "couldn't install: " + (t.Exception?.InnerException?.Message ?? "canceled"));
                return;
            }
            var r = t.Result;
            if (r.GameRunning)
            {
                (gameRunning, gameCheckedAt) = (true, now);
                WaitForGame(u);
                return;
            }
            // (Steam's file's line first, with Steam's view of it now.)
            if (r.Lines.Count > 0 && r.Lines[0].StartsWith("Steam's file replaced", StringComparison.Ordinal))
            {
                var after = steam.Item(u.Id);
                r.Lines[0] += $"; Steam's install time now reads {after.InstalledAt}, its state {after.State}";
            }
            foreach (var line in r.Lines.Where(l => l.StartsWith("Steam's file", StringComparison.Ordinal))) log($"launcher: {u.Title} ({u.Id}): {line}");
            if (r.Problem != null) { Fail(u, "couldn't install: " + r.Problem); return; }
            u.Phase = UpdatePhase.Updated;
            log(u.New ? $"launcher: {u.Title} ({u.Id}) added from Steam's install of the upload of {u.Updated}"
                : $"launcher: {u.Title} ({u.Id}) updated to the upload of {u.Updated} ({(u.Direct ? "downloaded directly" : "Steam's install")})");
            foreach (var line in r.Lines.Where(l => !l.StartsWith("Steam's file", StringComparison.Ordinal))) log($"launcher: {u.Title} ({u.Id}): {line}");
        }

        /// `final` replaced by a copy of `source` as the game's SteamUGCService does it
        /// (ForceDownloadContent, SwapDownloadedFile): written beside it, then swapped in; null on
        /// success, else why not.
        internal static string? ReplaceFile(string source, string final)
        {
            string temporary = final + ".download", backup = final + ".bak";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(final)!);
                System.IO.File.Copy(source, temporary, true);
                if (System.IO.File.Exists(final))
                {
                    System.IO.File.Replace(temporary, final, backup, ignoreMetadataErrors: true);
                    System.IO.File.Delete(backup);
                }
                else System.IO.File.Move(temporary, final);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                try { System.IO.File.Delete(temporary); System.IO.File.Delete(backup); } catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
                return e.Message;
            }
        }

        /// Steam's results and each running update's state; true when something changed.
        public bool Tick(long now)
        {
            bool changed = false;
            foreach (var (id, result) in steam.TakeDownloadResults())
            {
                log($"launcher: Steam's download result for {id}: EResult {result}");
                if (Of(id) is not { Active: true, Direct: false } u) continue;
                if (result == 1) u.SteamOk = true;
                else { log($"launcher: {u.Title} ({id}): Steam's download failed ({Describe(result)}); downloading the upload directly"); Direct(u, now); }
                changed = true;
            }
            foreach (var (file, result) in steam.TakeFileResults())
            {
                log($"launcher: the direct download of file {file}: EResult {result}");
                if (all.FirstOrDefault(u => u.Active && u.Direct && u.File == file) is not { } u) continue;
                changed = true;
                if (result != 1) { Fail(u, Describe(result)); continue; }
                if (CheckStaged(u) is { } bad) { Fail(u, bad); continue; }
                Install(u, StagedPath(u.Id), now);
            }
            foreach (var u in all.ToList())
            {
                if (u.Work is { IsCompleted: true })
                {
                    Installed(u, now);
                    changed = true;
                    if (u.Dropped)
                    {
                        all.Remove(u);
                        droppedEnded = true;
                        log($"launcher: {u.Title} ({u.Id}): its add dropped");
                    }
                    continue;
                }
                if (u.Details is { } check)
                {
                    if (check.Tick(now) || check.Ended) { Begin(u, now); changed = true; }
                    continue;
                }
                if (u.Phase == UpdatePhase.WaitingForGame) { TryInstall(u, now); changed |= u.Phase != UpdatePhase.WaitingForGame; continue; }
                if (u.Phase is not (UpdatePhase.Queued or UpdatePhase.Downloading)) continue;
                var (done, total) = u.Direct ? steam.FileProgress(u.File) : steam.Progress(u.Id);
                if (done != u.Bytes) { u.Bytes = done; u.ProgressAt = now; changed = true; }
                if (total > 0) u.Total = total;
                if (u.Direct)
                {
                    var phase = done > 0 ? UpdatePhase.Downloading : UpdatePhase.Queued;
                    if (phase != u.Phase) { u.Phase = phase; changed = true; }
                    if (now - u.StartedAt > LimitMs((ulong)Math.Max(0, u.FileSize))) { Fail(u, "timed out"); changed = true; }
                    else if (now - u.ProgressAt > 2 * StallMs) { Fail(u, "the download stalled"); changed = true; }
                    continue;
                }
                var item = steam.Item(u.Id);
                bool downloading = (item.State & WorkshopItem.Downloading) != 0;
                var steamPhase = downloading || done > 0 ? UpdatePhase.Downloading : UpdatePhase.Queued;
                if (steamPhase != u.Phase) { u.Phase = steamPhase; changed = true; }
                // (A new subscription's: installed too, not only not downloading.)
                bool clean = !item.Outdated && !item.Busy && (!u.New || (item.State & WorkshopItem.Installed) != 0);
                if (u.SteamOk && clean) { AfterSteam(u, item, now); changed = true; }
                else if (now - u.StartedAt > LimitMs(Math.Max(u.Total, item.SizeOnDisk)))
                {
                    log($"launcher: {u.Title} ({u.Id}): Steam's download timed out; downloading the upload directly");
                    Direct(u, now);
                    changed = true;
                }
                else if (!downloading && now - u.ProgressAt > StallMs)
                {
                    changed = true;
                    // Clean without a result: Steam had nothing to download; its install decides.
                    if (clean) AfterSteam(u, item, now);
                    else if (u.Tries >= 2)
                    {
                        log($"launcher: {u.Title} ({u.Id}): Steam's download stalled; downloading the upload directly");
                        Direct(u, now);
                    }
                    else
                    {
                        log($"launcher: {u.Title} ({u.Id}): Steam's download stalled; asking Steam again");
                        u.ProgressAt = now;
                        u.Tries++;
                        if (!item.Busy && !steam.Download(u.Id)) Direct(u, now);
                    }
                }
            }
            return changed;
        }
    }

    /// The game's copies as the game makes them (KMod.Steam.MakeMod, KMod.Mod.Install,
    /// KMod.Manager.Subscribe, build 766087): mods/Steam/ID deleted and the upload's zip (or
    /// Steam's folder) copied in whole, with mods.json's label.version the upload's
    /// rtimeUpdated, so the game's next start sees its copy current and keeps it. The game
    /// deletes the folder, config files included, on its own reinstall; this carries a mod's
    /// config files over as GitHub updates do (ModVersions.CarryOver), unless they would change
    /// the kinds of content the game finds (then it would reinstall at its start). The new copy
    /// is made beside the old one and swapped in.
    internal sealed class GameModCopy : IGameCopy
    {
        readonly string gameSettings, records;
        readonly Func<bool> running;
        readonly Action<string> log;
        readonly Func<string, string?> kinds;

        /// `records`: the launcher's record file (OniMoono.Mods.ModRecords.PathIn). `kinds`: a
        /// copy's kinds of content (WorkshopSync.Kinds).
        public GameModCopy(string gameSettings, Func<bool> running, string records, Action<string>? log = null, Func<string, string?>? kinds = null)
        {
            this.gameSettings = gameSettings;
            this.running = running;
            this.records = records;
            this.log = log ?? (_ => { });
            this.kinds = kinds ?? WorkshopSync.Kinds;
        }

        public string? Record(ulong id, ulong file, uint updated, string source)
        {
            try
            {
                var record = new OniMoono.Mods.ModRecord
                {
                    Id = id, File = file, Updated = updated, Sha256 = OniMoono.Mods.ModRecords.ContentHash(source),
                    Written = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
                };
                lock (ModsFile.Gate)
                {
                    var all = OniMoono.Mods.ModRecords.Read(records);
                    all[id] = record;
                    OniMoono.Mods.ModRecords.Write(records, all);
                }
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return e.Message;
            }
        }

        public bool GameRunning() => running();

        public string? Install(ulong id, string source, uint updated, string? title = null)
        {
            // Moono's own Workshop item is no mod (OwnWorkshopItem, docs/INSTALL-MODES.md): the
            // game's copy of it is the original game's, which runs the item's loader mod from it.
            if (Directory.Exists(source) && OniMoono.GameTweaks.MoonoItemMarker.IsMoonoItem(source)) return "Moono's own Workshop item is not a mod";
            var mods = Path.Combine(gameSettings, "mods");
            var folder = Path.Combine(mods, "Steam", id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string fresh = folder + ".moono-new", old = folder + ".moono-old";
            try
            {
                if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
                // (A copy a lock kept last time.)
                DeleteBestEffort(old);
                Directory.CreateDirectory(fresh);
                // (As the game unpacks it: a Workshop zip's `\` names are folders on Linux and macOS too.)
                if (System.IO.File.Exists(source)) ModArchive.Extract(source, "", fresh);
                else if (Directory.Exists(source)) CopyFolder(source, fresh);
                else return "the source is missing";
                bool hadFolder = Directory.Exists(folder);
                if (hadFolder) CarryOver(id, folder, fresh);
                var list = ModsFile.Read(ModsFile.PathIn(gameSettings), out var problem);
                if (list == null)
                {
                    DeleteBestEffort(fresh);
                    return problem;
                }
                // The copy replaced is kept first (oni-moono/mod-versions), for Roll back.
                var key = "Steam/" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var mod = ModHistory.Read(records).GetValueOrDefault(key) ?? new InstalledMod { Key = key };
                if (hadFolder)
                    try { new ModVersions(Path.GetDirectoryName(Path.GetDirectoryName(records)!)!).KeepCurrent(mod, folder); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { mod = null; }
                if (hadFolder) Directory.Move(folder, old);
                try { Directory.Move(fresh, folder); }
                catch (Exception) when (hadFolder) { Directory.Move(old, folder); throw; }
                // The new copy's version before anything that can fail (a locked old file): the
                // content and label.version never disagree. (mods.json read again under the gate:
                // the window may have written it during the copy.)
                lock (ModsFile.Gate)
                {
                    list = ModsFile.Read(ModsFile.PathIn(gameSettings), out problem) ?? throw new IOException(problem);
                    if (list.Entries.FirstOrDefault(e => e.Platform == ModsFile.Steam && e.Id == id.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { } entry)
                    {
                        if (entry.Node["label"] is System.Text.Json.Nodes.JsonObject label) label["version"] = (long)updated;
                        entry.Node["status"] = 1; // Installed
                        entry.Node["reinstall_path"] = null;
                        list.Write();
                    }
                    else if (title != null)
                    {
                        // A new subscription: its entry as the game adds one (KMod.Manager.Subscribe,
                        // at the list's end; KMod.Steam.MakeMod's label with mod.yaml's title), off.
                        list.Add(NewEntry(id, ModFolder.Title(folder) ?? title, updated));
                        list.Write();
                    }
                }
                if (hadFolder) DeleteBestEffort(old);
                if (mod != null)
                {
                    var info = Path.Combine(folder, "mod_info.yaml");
                    string? text = System.IO.File.Exists(info) && new FileInfo(info).Length <= ModArchive.MaxYaml ? System.IO.File.ReadAllText(info) : null;
                    (mod.Version, mod.Installed, mod.Source, mod.RolledBack) = (ModArchive.Field(text, "version") ?? "", ModHistory.Now(), InstalledMod.Workshop, false);
                    mod.MinBuild = long.TryParse(ModArchive.Field(text, "minimumSupportedBuild"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var b) ? b : 0;
                    // (The upload as it came, as for a GitHub install: config files left out.)
                    mod.Sha256 = OniMoono.Mods.ModRecords.ContentHash(source);
                    ModHistory.Put(records, mod);
                }
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                try { if (Directory.Exists(fresh)) Directory.Delete(fresh, true); } catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
                return e.Message;
            }
        }

        /// The old copy's config files carried into `fresh` (the upload's copy), the upload's
        /// files winning. The game reinstalls a Workshop mod whose kinds of content differ from
        /// Steam's copy at its start (KMod.Manager.Subscribe's available_content); when the
        /// carried files would make them differ, or the kinds can't be read, none are kept.
        void CarryOver(ulong id, string folder, string fresh)
        {
            var before = kinds(fresh);
            var carried = ModVersions.CarryOver(folder, fresh);
            if (carried.Count == 0) return;
            var after = kinds(fresh);
            if (before != null && before == after) return;
            foreach (var file in carried) System.IO.File.Delete(file);
            log(before == null || after == null
                ? $"launcher: {id}: config files not kept: its kinds of content can't be read"
                : $"launcher: {id}: config files not kept: they would change its kinds of content from \"{before}\" to \"{after}\" (the game would reinstall it)");
        }

        /// A Steam mod's mods.json entry as the game writes one (KMod.Manager.PersistentData's
        /// KMod.Mod: label, status, enabled, enabledForDlc, crash_count, reinstall_path), installed
        /// and off.
        internal static System.Text.Json.Nodes.JsonObject NewEntry(ulong id, string title, uint updated) => new()
        {
            ["label"] = new System.Text.Json.Nodes.JsonObject
            {
                ["distribution_platform"] = ModsFile.Steam,
                ["id"] = id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["version"] = (long)updated,
                ["title"] = title,
            },
            ["status"] = 1,
            ["enabled"] = false,
            ["enabledForDlc"] = new System.Text.Json.Nodes.JsonArray(),
            ["crash_count"] = 0,
            ["reinstall_path"] = null,
        };

        /// As KMod.Manager.Unsubscribe: turned off, its folder deleted and its entry removed;
        /// when the folder can't be deleted (a file held), the entry stays UninstallPending (the
        /// game deletes it at its next start). The launcher's record and history of it go too.
        public string? Remove(ulong id)
        {
            if (running()) return LauncherText.T("GAME_IS_RUNNING");
            var key = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                var folder = Path.Combine(gameSettings, "mods", "Steam", key);
                // Moono's own Workshop item: its copy is the original game's (OwnWorkshopItem).
                if (OniMoono.GameTweaks.MoonoItemMarker.IsMoonoItem(folder)) return "Moono's own Workshop item is not a mod";
                if (ModsFile.Read(ModsFile.PathIn(gameSettings), out var unread) == null) return unread;
                // (The folder deleted outside the gate: it can take a while.)
                string? held = null;
                try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { held = e.Message; }
                lock (ModsFile.Gate)
                {
                    var list = ModsFile.Read(ModsFile.PathIn(gameSettings), out var problem);
                    if (list == null) return problem;
                    if (held != null)
                    {
                        foreach (var e in list.Entries.Where(e => e.Platform == ModsFile.Steam && e.Id == key))
                        {
                            e.Node["enabledForDlc"] = new System.Text.Json.Nodes.JsonArray();
                            e.Node["enabled"] = false;
                            e.Node["status"] = WorkshopSync.UninstallPending;
                        }
                        list.Write();
                        return held;
                    }
                    if (list.Remove(ModsFile.Steam, key)) list.Write();
                    var history = ModHistory.Read(records);
                    if (history.Remove("Steam/" + key)) ModHistory.Write(records, history);
                    var all = OniMoono.Mods.ModRecords.Read(records);
                    if (all.Remove(id)) OniMoono.Mods.ModRecords.Write(records, all);
                }
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return e.Message;
            }
        }

        /// A mod turned off (every DLC context), as the game leaves one it installed anew.
        public string? TurnOff(ulong id)
        {
            var key = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                lock (ModsFile.Gate)
                {
                    var list = ModsFile.Read(ModsFile.PathIn(gameSettings), out var problem);
                    if (list == null) return problem;
                    foreach (var e in list.Entries.Where(e => e.Platform == ModsFile.Steam && e.Id == key))
                    {
                        e.Node["enabledForDlc"] = new System.Text.Json.Nodes.JsonArray();
                        e.Node["enabled"] = false;
                    }
                    list.Write();
                    return null;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
        }

        /// The old copy deleted when it can be (a file a running program holds stays until the
        /// next install).
        static void DeleteBestEffort(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        static void CopyFolder(string from, string to)
        {
            foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
                System.IO.File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), true);
        }
    }
}
