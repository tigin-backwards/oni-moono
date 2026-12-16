#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace OniMoono.Host.Launch
{
    /// The file system a move uses. Every call the move makes goes through here, so the tests
    /// put faults in (a full disk, a locked file, a file that reads back changed, a crash).
    internal class MoveFs
    {
        public virtual void MoveFolder(string from, string to) => Directory.Move(from, to);
        public virtual void MoveFile(string from, string to) => File.Move(from, to);
        public virtual Stream OpenRead(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        public virtual Stream Create(string path) => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.SequentialScan);
        public virtual void MakeFolder(string path) => Directory.CreateDirectory(path);
        public virtual void DeleteTree(string path)
        {
            if (Directory.Exists(path))
            {
                // Read-only files (a copy keeps the attribute) can't be deleted as they are.
                foreach (var f in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                    File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(path, recursive: true);
            }
            else if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        /// Bytes free for this user on the volume holding `folder` (an existing folder).
        public virtual long FreeBytes(string folder)
        {
            // Any folder (a mounted folder's volume too), not only a drive's root.
            if (OperatingSystem.IsWindows()) return GetDiskFreeSpaceExW(folder.EndsWith('\\') ? folder : folder + "\\", out var free, out _, out _) ? (long)free : new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace;
            return new DriveInfo(folder).AvailableFreeSpace;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        static extern bool GetDiskFreeSpaceExW(string folder, out ulong freeToCaller, out ulong total, out ulong totalFree);
        /// Whether a folder can be moved from `source`'s volume to `target`'s by a rename: a probe
        /// folder made in `target` (an existing folder) and moved beside `source`.
        public virtual bool SameVolume(string source, string target)
        {
            var name = ".moono-probe-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
            string made = Path.Combine(target, name), moved = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(source))!, name);
            try
            {
                Directory.CreateDirectory(made);
                try
                {
                    Directory.Move(made, moved);
                    Directory.Delete(moved);
                    return true;
                }
                catch (IOException) { Directory.Delete(made); return false; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        /// Whether a new file can be made in `folder` (an existing folder).
        public virtual string? Writable(string folder)
        {
            var probe = Path.Combine(folder, ".moono-write-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)));
            try
            {
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write)) { }
                File.Delete(probe);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
        }
        public virtual bool IsLink(string path)
        {
            var d = new DirectoryInfo(path);
            if (d.Exists) return d.LinkTarget != null;
            var f = new FileInfo(path);
            return f.Exists && f.LinkTarget != null;
        }
        public virtual void CopyTimes(string from, string to, bool folder)
        {
            if (folder)
            {
                Directory.SetCreationTimeUtc(to, Directory.GetCreationTimeUtc(from));
                Directory.SetLastWriteTimeUtc(to, Directory.GetLastWriteTimeUtc(from));
                return;
            }
            File.SetCreationTimeUtc(to, File.GetCreationTimeUtc(from));
            File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from));
            File.SetLastAccessTimeUtc(to, File.GetLastAccessTimeUtc(from));
            // Read-only and hidden stay; a cloud provider's (offline, recall) don't apply here.
            var keep = File.GetAttributes(from) & (FileAttributes.ReadOnly | FileAttributes.Hidden);
            if (keep != 0) File.SetAttributes(to, File.GetAttributes(to) | keep);
        }
        /// The file system's name when `folder`'s drive keeps no Windows permissions (exFAT,
        /// FAT32), which the sandbox needs; null otherwise or elsewhere. The launcher sets it.
        public Func<string, string?> NoPermissions = _ => null;
    }

    /// Moving the game's data folder (#210, docs/LAUNCHER.md, "The game data folder"). Only
    /// when the player presses Move, only while the game isn't running, and never merging:
    ///
    /// 1. A journal (DataFolder.JournalPath, outside both folders) is written before anything
    ///    changes, so a move cut short (a crash, a power loss, the launcher killed) is rolled back
    ///    or finished at the next start (Recover), before any game starts.
    /// 2. On one volume, each entry (or the whole folder) is renamed. Across volumes, or when
    ///    files are online only (OneDrive's Files On-Demand), every file is copied with its
    ///    times, then each copy read back and checked against the original's size and SHA-256.
    /// 3. Moving away from the default, Steam Cloud colonies become local ones, as the game's
    ///    Convert all to local does (LoadScreen.ConvertColonyToLocal: each colony folder moved
    ///    from cloud_save_files/STEAM_ID to save_files).
    /// 4. Only then the active folder is recorded (DataFolder.State). Any failure or cancel before
    ///    leaves the record as it was, removes the partial copy and leaves the source untouched.
    /// 5. After a copy the old entries are kept, renamed to `NAME.moved-DATE`, for the player to
    ///    delete; nothing is deleted by itself.
    internal sealed class DataFolderMove
    {
        public sealed record Problem(string Key, string[] Args, string English)
        {
            public override string ToString() => English;
        }

        static Problem P(string key, string english, params string[] args) => new(key, args, string.Format(english, args));

        /// What the pre-check found: a problem, or what the move will do.
        public sealed class Check
        {
            public Problem? Refused;
            /// The target holds the game's data already: Use this folder, never a merge.
            public bool TargetHasData;
            public bool Rename;
            public int Files;
            public long Bytes;
            /// Files stored online only (a cloud provider's placeholders), downloaded by the copy.
            public int OnlineOnly;
            public int CloudColonies;
            public long? FreeBytes;
            public List<string> Entries = new();
        }

        public sealed class Progress
        {
            public long Done, Total;
            public volatile string Step = "check";
            public volatile string? Current;
        }

        readonly MoveFs fs;
        readonly string moonoFolder;
        readonly Action<string> log;
        public bool Unix = DataFolder.Unix;
        /// The clock (the kept folder's date).
        public Func<DateTime> Now = () => DateTime.Now;
        /// Folders the data folder may not be in or hold (Moono's, the game's, the Workshop's).
        public IReadOnlyList<string> Forbidden = [];
        /// Whether the sandbox is on (the target's drive then needs permissions).
        public bool SandboxOn { get; set; }
        /// Windows' path limit for the game's files (MAX_PATH).
        public int MaxPath = OperatingSystem.IsWindows() ? 259 : int.MaxValue;

        public DataFolderMove(MoveFs fs, string moonoFolder, Action<string> log)
        {
            this.fs = fs;
            this.moonoFolder = moonoFolder;
            this.log = log;
        }

        // ----- The pre-check -----

        public Check PreCheck(string source, string target, CancellationToken cancel = default)
        {
            var c = new Check();
            source = DataFolder.Normal(source);
            target = DataFolder.Normal(target);
            Problem? Refuse(Problem p) { c.Refused = p; return p; }
            if (DataFolder.Same(source, target)) { Refuse(P("MOVE_SAME", "The game data is already in {0}.", target)); return c; }
            if (DataFolder.Inside(target, source)) { Refuse(P("MOVE_INSIDE", "{0} is inside the current game data folder.", target)); return c; }
            if (DataFolder.Inside(source, target)) { Refuse(P("MOVE_HOLDS", "{0} holds the current game data folder.", target)); return c; }
            foreach (var f in Forbidden)
                if (DataFolder.Inside(target, f) || DataFolder.Inside(f, target)) { Refuse(P("MOVE_FORBIDDEN", "{0} can't hold the game data: it's Moono's or the game's folder ({1}).", target, f)); return c; }
            // The folder and the Klei folder above it are never a link or junction: the sandbox
            // shares no folder through one.
            foreach (var p in new[] { target, Path.GetDirectoryName(target)! })
                if ((Directory.Exists(p) || File.Exists(p)) && fs.IsLink(p)) { Refuse(P("MOVE_LINK", "{0} is a link or junction. Choose another folder.", p)); return c; }
            if (File.Exists(target)) { Refuse(P("MOVE_NOT_EMPTY", "{0} isn't empty.", target)); return c; }
            if (Directory.Exists(target) && DataFolder.Movable(target, Unix).Count > 0)
            {
                if (DataFolder.HoldsGameData(target)) { c.TargetHasData = true; c.CloudColonies = DataFolder.CloudColonies(target).Count; return c; }
                Refuse(P("MOVE_NOT_EMPTY", "{0} isn't empty.", target));
                return c;
            }
            var existing = Existing(target);
            if (existing == null) { Refuse(P("MOVE_NO_DRIVE", "{0} can't be reached.", target)); return c; }
            if (fs.Writable(existing) is { } why) { Refuse(P("MOVE_NOT_WRITABLE", "Moono can't write to {0}: {1}", existing, why)); return c; }
            if (SandboxOn && fs.NoPermissions(existing) is { } fileSystem)
            {
                Refuse(P("MOVE_NO_PERMISSIONS", "{0} is on a drive with the {1} file system, which the sandbox can't use. Choose an NTFS drive.", target, fileSystem));
                return c;
            }
            if (!Directory.Exists(source)) return c;
            if (fs.IsLink(source)) { Refuse(P("MOVE_LINK", "{0} is a link or junction. Choose another folder.", source)); return c; }
            c.Entries = DataFolder.Movable(source, Unix);
            int longest = 0;
            foreach (var entry in c.Entries)
            {
                var path = Path.Combine(source, entry);
                if (fs.IsLink(path)) { Refuse(P("MOVE_HAS_LINK", "{0} is a link or junction. Move it by hand first.", path)); return c; }
                if (File.Exists(path)) { Count(c, new FileInfo(path)); longest = Math.Max(longest, entry.Length); continue; }
                foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (info.LinkTarget != null) { Refuse(P("MOVE_HAS_LINK", "{0} is a link or junction. Move it by hand first.", info.FullName)); return c; }
                    longest = Math.Max(longest, info.FullName.Length - source.Length);
                    if (info is FileInfo file) Count(c, file);
                }
            }
            if (target.Length + longest > MaxPath)
            {
                Refuse(P("MOVE_TOO_LONG", "{0} is too long a path for the game's files. Choose a shorter one.", target));
                return c;
            }
            c.CloudColonies = DataFolder.CloudColonies(source).Count;
            // A rename when both are on one volume and nothing is online only.
            c.Rename = c.OnlineOnly == 0 && fs.SameVolume(source, existing);
            if (!c.Rename)
            {
                c.FreeBytes = fs.FreeBytes(existing);
                // The copy and some room to spare (64 MB).
                if (c.FreeBytes < c.Bytes + 64_000_000)
                    Refuse(P("MOVE_NO_SPACE", "{0} needs {1} free, and its drive has {2}.", target, Size(c.Bytes + 64_000_000), Size(c.FreeBytes.Value)));
            }
            return c;
        }

        static void Count(Check c, FileInfo f)
        {
            c.Files++;
            c.Bytes += f.Length;
            // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS, RECALL_ON_OPEN, OFFLINE: a placeholder.
            if (((int)f.Attributes & (0x400000 | 0x40000 | 0x1000)) != 0) c.OnlineOnly++;
        }

        /// The nearest folder of `path` that exists (itself included), or null (no drive).
        static string? Existing(string path)
        {
            for (string? p = path; p != null; p = Path.GetDirectoryName(p))
                if (Directory.Exists(p)) return p;
            return null;
        }

        /// A size in KB, MB or GB (powers of 1,000).
        public static string Size(long bytes) => bytes switch
        {
            >= 1_000_000_000 => (bytes / 1e9).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB",
            >= 1_000_000 => (bytes / 1e6).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB",
            <= 0 => "0 KB",
            _ => ((bytes + 999) / 1000).ToString(System.Globalization.CultureInfo.InvariantCulture) + " KB",
        };

        // ----- The journal -----

        /// What a move in progress has done, written before each step that changes a folder.
        sealed class Journal
        {
            public string Source = "", Target = "", Mode = "copy", Phase = "moving";
            public bool TargetExisted, ToDefault, Convert;
            public string? KleiMade, Kept;
            public List<string> Entries = new();
            public List<(string From, string To)> Conversions = new();

            public JsonObject ToJson() => new()
            {
                ["source"] = Source, ["target"] = Target, ["mode"] = Mode, ["phase"] = Phase,
                ["targetExisted"] = TargetExisted, ["toDefault"] = ToDefault, ["convert"] = Convert,
                ["kleiMade"] = KleiMade, ["kept"] = Kept,
                ["entries"] = new JsonArray(Entries.Select(e => (JsonNode)e).ToArray()),
                ["conversions"] = new JsonArray(Conversions.Select(c => (JsonNode)new JsonArray(c.From, c.To)).ToArray()),
            };

            public static Journal Parse(JsonObject o)
            {
                var j = new Journal
                {
                    Source = o["source"]!.GetValue<string>(), Target = o["target"]!.GetValue<string>(), Mode = o["mode"]!.GetValue<string>(),
                    Phase = o["phase"]!.GetValue<string>(), TargetExisted = o["targetExisted"]!.GetValue<bool>(),
                    ToDefault = o["toDefault"]?.GetValue<bool>() ?? false, Convert = o["convert"]?.GetValue<bool>() ?? false,
                    KleiMade = o["kleiMade"]?.GetValue<string>(), Kept = o["kept"]?.GetValue<string>(),
                };
                foreach (var e in o["entries"]!.AsArray()) j.Entries.Add(e!.GetValue<string>());
                foreach (var c in o["conversions"]!.AsArray()) j.Conversions.Add((c![0]!.GetValue<string>(), c[1]!.GetValue<string>()));
                return j;
            }
        }

        string JournalFile => DataFolder.JournalPath(moonoFolder);
        string StateFile => DataFolder.StatePath(moonoFolder);
        void Save(Journal j) => DataFolder.WriteWhole(JournalFile, j.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");

        // ----- The move -----

        /// The outcome: null when moved (and recorded), else why not (nothing changed).
        public sealed record Result(Problem? Failed, bool Canceled, string? Kept, int Converted, string? Note);

        /// Moves `source`'s data to `target` and records `target` as active (`toDefault`: the
        /// game's default, recorded as none). `check` is PreCheck's for the same folders.
        public Result Run(string source, string target, bool toDefault, Check check, Progress progress, CancellationToken cancel)
        {
            source = DataFolder.Normal(source);
            target = DataFolder.Normal(target);
            if (check.Refused != null || check.TargetHasData) throw new InvalidOperationException("the pre-check refused this move");
            var j = new Journal
            {
                Source = source, Target = target, ToDefault = toDefault, Convert = !toDefault, TargetExisted = Directory.Exists(target),
                Entries = check.Entries.ToList(),
                Mode = check.Rename ? (!Directory.Exists(target) && DataFolder.Movable(source, Unix).Count == Directory.EnumerateFileSystemEntries(source).Count() ? "rename-folder" : "rename") : "copy",
            };
            if (!Directory.Exists(source)) j.Mode = "rename";
            var klei = Path.GetDirectoryName(target)!;
            if (!Directory.Exists(klei)) j.KleiMade = FirstMissing(klei);
            log($"data folder: moving {source} to {target} ({j.Mode}, {check.Files} files, {Size(check.Bytes)}{(check.OnlineOnly > 0 ? $", {check.OnlineOnly} online only" : "")})");
            Save(j);
            progress.Total = j.Mode == "copy" ? check.Bytes * 2 : Math.Max(1, check.Entries.Count);
            try
            {
                fs.MakeFolder(klei);
                progress.Step = "move";
                if (j.Mode == "rename-folder")
                {
                    try { fs.MoveFolder(source, target); }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException)
                    {
                        throw new MoveFailed(P("MOVE_LOCKED", "{0} is in use by another program. Close it and try again.", Locked(source) ?? source), x);
                    }
                }
                else if (j.Mode == "rename")
                {
                    fs.MakeFolder(target);
                    foreach (var e in j.Entries)
                    {
                        cancel.ThrowIfCancellationRequested();
                        progress.Current = e;
                        var from = Path.Combine(source, e);
                        try
                        {
                            if (Directory.Exists(from)) fs.MoveFolder(from, Path.Combine(target, e));
                            else fs.MoveFile(from, Path.Combine(target, e));
                        }
                        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
                        {
                            throw new MoveFailed(P("MOVE_LOCKED", "{0} is in use by another program. Close it and try again.", Locked(from) ?? from), x);
                        }
                        progress.Done++;
                    }
                }
                else Copy(source, target, j, progress, cancel);
                cancel.ThrowIfCancellationRequested();
                int converted = 0;
                if (j.Convert)
                {
                    progress.Step = "convert";
                    converted = ConvertCloud(target, j);
                }
                cancel.ThrowIfCancellationRequested();
                // The switch: from here the move is done, whatever comes after.
                progress.Step = "switch";
                j.Phase = "switched";
                Save(j);
                Record(toDefault ? null : target, null);
                var (kept, note) = Finish(j);
                File.Delete(JournalFile);
                log($"data folder: now {target}{(converted > 0 ? $"; {converted} Steam Cloud colonies made local" : "")}{(kept != null ? $"; the old folder kept as {kept}" : "")}{(note != null ? "; " + note : "")}");
                progress.Step = "done";
                return new Result(null, false, kept, converted, note);
            }
            catch (Exception e) when (e is OperationCanceledException or MoveFailed or IOException or UnauthorizedAccessException)
            {
                if (j.Phase == "switched") throw;
                var problem = e switch
                {
                    OperationCanceledException => null,
                    MoveFailed f => f.Problem,
                    _ => Explain(e, progress.Current),
                };
                log($"data folder: the move to {target} {(problem == null ? "was canceled" : "failed: " + problem.English + " (" + e.Message + ")")}; undoing it");
                progress.Step = "undo";
                RollBack(j);
                return new Result(problem, problem == null, null, 0, null);
            }
        }

        sealed class MoveFailed(Problem problem, Exception? inner = null) : Exception(problem.English, inner)
        {
            public readonly Problem Problem = problem;
        }

        static string? FirstMissing(string folder)
        {
            string? missing = null;
            for (string? p = folder; p != null && !Directory.Exists(p); p = Path.GetDirectoryName(p)) missing = p;
            return missing;
        }

        /// A failure in plain words, naming the file.
        static Problem Explain(Exception e, string? file)
        {
            int code = e.HResult & 0xFFFF;
            file ??= "";
            // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL; ENOSPC (.NET's Unix HResult carries errno 28).
            if (code is 0x70 or 0x27 || e.HResult == 28 || e.Message.Contains("No space left", StringComparison.Ordinal))
                return P("MOVE_DISK_FULL", "The drive filled up while copying {0}.", file);
            // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION.
            if (code is 0x20 or 0x21) return P("MOVE_LOCKED", "{0} is in use by another program. Close it and try again.", file);
            // ERROR_CLOUD_FILE_PROVIDER_NOT_RUNNING (362) and the other cloud file errors (358-400).
            if (code is >= 358 and <= 400) return P("MOVE_ONLINE", "{0} is stored online only and couldn't be downloaded. Start OneDrive (or your cloud app) and try again.", file);
            return P("MOVE_FAILED", "Couldn't copy {0}: {1}", file, e.Message);
        }

        /// The first file under `path` another program holds open, if one does.
        static string? Locked(string path)
        {
            try
            {
                var files = File.Exists(path) ? [path] : Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 });
                foreach (var f in files)
                {
                    try { using var _ = new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
                    catch (IOException) { return f; }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return null;
        }

        /// Every file copied with its times, then each copy read back and compared.
        void Copy(string source, string target, Journal j, Progress progress, CancellationToken cancel)
        {
            fs.MakeFolder(target);
            var hashes = new List<(string From, string To, long Length, byte[] Hash)>();
            var folders = new List<(string From, string To)>();
            var buffer = new byte[1 << 20];
            foreach (var e in j.Entries)
            {
                var from = Path.Combine(source, e);
                var files = File.Exists(from) ? [from] : Directory.EnumerateFiles(from, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).ToList();
                if (Directory.Exists(from))
                {
                    folders.Add((from, Path.Combine(target, e)));
                    fs.MakeFolder(Path.Combine(target, e));
                    foreach (var d in Directory.EnumerateDirectories(from, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                    {
                        var to = Path.Combine(target, Path.GetRelativePath(source, d));
                        fs.MakeFolder(to);
                        folders.Add((d, to));
                    }
                }
                foreach (var f in files)
                {
                    cancel.ThrowIfCancellationRequested();
                    var to = Path.Combine(target, Path.GetRelativePath(source, f));
                    progress.Current = f;
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long length = 0;
                    using (var input = fs.OpenRead(f))
                    using (var output = fs.Create(to))
                    {
                        int n;
                        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            sha.AppendData(buffer, 0, n);
                            output.Write(buffer, 0, n);
                            length += n;
                            Interlocked.Add(ref progress.Done, n);
                        }
                        output.Flush();
                        if (output is FileStream file) file.Flush(flushToDisk: true);
                    }
                    fs.CopyTimes(f, to, folder: false);
                    hashes.Add((f, to, length, sha.GetHashAndReset()));
                }
            }
            // Folders' times last: a file made in one changed its time.
            foreach (var (from, to) in folders) fs.CopyTimes(from, to, folder: true);
            progress.Step = "verify";
            foreach (var (from, to, length, hash) in hashes)
            {
                cancel.ThrowIfCancellationRequested();
                progress.Current = to;
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long read = 0;
                using (var input = fs.OpenRead(to))
                {
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        sha.AppendData(buffer, 0, n);
                        read += n;
                        Interlocked.Add(ref progress.Done, n);
                    }
                }
                if (read != length || !sha.GetHashAndReset().AsSpan().SequenceEqual(hash))
                    throw new MoveFailed(P("MOVE_VERIFY", "The copy of {0} doesn't match the original.", from));
            }
        }

        /// The game's Convert all to local, in the target: each cloud colony's folder moved to
        /// save_files (a name save_files has already gets " (cloud)"). Each move is journaled
        /// first, so a rollback can put it back.
        int ConvertCloud(string target, Journal j)
        {
            int n = 0;
            var saves = Path.Combine(target, "save_files");
            foreach (var (account, name) in DataFolder.CloudColonies(target))
            {
                var from = Path.Combine(target, "cloud_save_files", account, name);
                var to = Path.Combine(saves, name);
                for (int i = 1; Directory.Exists(to) || File.Exists(to); i++)
                    to = Path.Combine(saves, i == 1 ? name + " (cloud)" : $"{name} (cloud {i})");
                fs.MakeFolder(saves);
                j.Conversions.Add((from, to));
                Save(j);
                if (Directory.Exists(from)) fs.MoveFolder(from, to);
                else fs.MoveFile(from, to);
                log($"data folder: Steam Cloud colony {name} made local ({to})");
                n++;
            }
            return n;
        }

        /// After the switch: a copy's source entries kept as `NAME.moved-DATE` (renamed on its
        /// volume), and Default to cloud saves turned off in the new folder.
        (string? Kept, string? Note) Finish(Journal j)
        {
            string? kept = null, note = null;
            // (A copy of nothing, the old folder holding no game data: nothing to keep.)
            if (j.Mode == "copy" && Directory.Exists(j.Source) && j.Entries.Count > 0)
            {
                kept = j.Kept ?? KeptName(j.Source);
                j.Kept = kept;
                try
                {
                    Save(j);
                    if (DataFolder.Movable(j.Source, Unix).Count == Directory.EnumerateFileSystemEntries(j.Source).Count()) fs.MoveFolder(j.Source, kept);
                    else
                    {
                        fs.MakeFolder(kept);
                        foreach (var e in j.Entries)
                        {
                            var from = Path.Combine(j.Source, e);
                            if (Directory.Exists(from)) fs.MoveFolder(from, Path.Combine(kept, e));
                            else if (File.Exists(from)) fs.MoveFile(from, Path.Combine(kept, e));
                        }
                    }
                    Record(null, new DataFolder.State.Kept(kept, j.Source, Now()));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    note = $"the old folder could not be renamed ({e.Message}); it stays at {j.Source}";
                    if (Directory.Exists(kept) && !Directory.EnumerateFileSystemEntries(kept).Any()) Directory.Delete(kept);
                    else if (Directory.Exists(kept)) Record(null, new DataFolder.State.Kept(kept, j.Source, Now()));
                    kept = Directory.Exists(kept) ? kept : null;
                }
            }
            else if (j.Mode != "copy" && !DataFolder.Same(j.Source, j.Target) && Directory.Exists(j.Source) && !Directory.EnumerateFileSystemEntries(j.Source).Any())
            {
                // Every entry renamed away: the empty folder goes.
                try { Directory.Delete(j.Source); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (j.Convert)
            {
                var prefs = Path.Combine(j.Target, "kplayerprefs.yaml");
                try
                {
                    if (File.Exists(prefs) && DataFolder.CloudDefaultOff(File.ReadAllText(prefs)) is { } text && text != File.ReadAllText(prefs))
                    {
                        DataFolder.WriteWhole(prefs, text);
                        log("data folder: Default to cloud saves turned off (SavesDefaultToCloud: Disabled)");
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log($"data folder: Default to cloud saves could not be turned off: {e.Message}");
                }
            }
            return (kept, note);
        }

        string KeptName(string source)
        {
            var name = $"{source}.moved-{Now():yyyy-MM-dd}";
            for (int i = 2; Directory.Exists(name) || File.Exists(name); i++) name = $"{source}.moved-{Now():yyyy-MM-dd}-{i}";
            return name;
        }

        /// The state file with the active folder (and a kept folder added): read, changed, written.
        void Record(string? folder, DataFolder.State.Kept? kept)
        {
            var s = DataFolder.State.Read(StateFile, out _);
            if (kept == null) s.Folder = folder;
            else if (!s.Left.Any(k => DataFolder.Same(k.Path, kept.Path))) s.Left.Add(kept);
            s.Write(StateFile);
        }

        /// Undoes what a move did before its switch: conversions put back, renamed entries moved
        /// back, copies deleted. A copy is deleted only while its original is still in place,
        /// and an entry is moved back only to where nothing is, so an undo never loses data.
        void RollBack(Journal j)
        {
            for (int i = j.Conversions.Count - 1; i >= 0; i--)
            {
                var (from, to) = j.Conversions[i];
                if (Exists(from) || !Exists(to)) continue;
                Try(() => { if (Directory.Exists(to)) fs.MoveFolder(to, from); else fs.MoveFile(to, from); }, $"put {to} back to {from}");
            }
            if (j.Mode == "rename-folder")
            {
                if (!Exists(j.Source) && Directory.Exists(j.Target)) Try(() => fs.MoveFolder(j.Target, j.Source), $"move {j.Target} back to {j.Source}");
            }
            else if (j.Mode == "rename")
            {
                foreach (var e in j.Entries)
                {
                    string from = Path.Combine(j.Source, e), to = Path.Combine(j.Target, e);
                    if (Exists(from) || !Exists(to)) continue;
                    Try(() => { if (Directory.Exists(to)) fs.MoveFolder(to, from); else fs.MoveFile(to, from); }, $"move {to} back to {from}");
                }
            }
            else
            {
                foreach (var e in j.Entries)
                {
                    string from = Path.Combine(j.Source, e), to = Path.Combine(j.Target, e);
                    if (!Exists(from) || !Exists(to)) continue;
                    Try(() => fs.DeleteTree(to), $"delete the partial copy {to}");
                }
            }
            // The folders the move made, when empty.
            if (!j.TargetExisted) RemoveEmpty(j.Target);
            if (j.KleiMade != null)
                for (string? p = Path.GetDirectoryName(j.Target); p != null && DataFolder.Inside(p, j.KleiMade); p = Path.GetDirectoryName(p)) RemoveEmpty(p);
            try { File.Delete(JournalFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"data folder: the journal could not be removed: {e.Message}"); }
        }

        static bool Exists(string p) => Directory.Exists(p) || File.Exists(p);

        void RemoveEmpty(string folder)
        {
            try { if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        void Try(Action a, string what)
        {
            try { a(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"data folder: could not {what}: {e.Message}"); }
        }

        // ----- Recovery -----

        /// A move cut short at an earlier start: rolled back when its switch wasn't recorded,
        /// else finished (the old folder kept). Run before the game's folder is read, by the
        /// launcher and by the game outside the sandbox. A line for the log, or null.
        public string? Recover()
        {
            if (!File.Exists(JournalFile)) return null;
            Journal j;
            try { j = Journal.Parse(JsonNode.Parse(File.ReadAllText(JournalFile))!.AsObject()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or NullReferenceException or FormatException)
            {
                // Unreadable: nothing is undone blind; it is kept aside for a look.
                try { File.Move(JournalFile, JournalFile + ".unreadable", overwrite: true); } catch (IOException) { }
                return $"data folder: the move journal could not be read ({e.Message}); left as {JournalFile}.unreadable, nothing undone";
            }
            // The phase is journaled as switched before the record changes, so the record is never
            // ahead of the journal: before that point everything is undone.
            bool switched = j.Phase == "switched";
            if (switched)
            {
                Record(j.ToDefault ? null : j.Target, null);
                var (kept, note) = Finish(j);
                File.Delete(JournalFile);
                return $"data folder: a move to {j.Target} cut short after its switch was finished{(kept != null ? $"; the old folder kept as {kept}" : "")}{(note != null ? "; " + note : "")}";
            }
            RollBack(j);
            return $"data folder: a move to {j.Target} cut short was undone; the game data stays in {j.Source}";
        }

        // ----- Use this folder, and the kept folders -----

        /// Use a folder that holds the game's data already, without copying: its cloud colonies
        /// made local (away from the default), then recorded.
        public Result Use(string target, bool toDefault)
        {
            target = DataFolder.Normal(target);
            var j = new Journal { Source = target, Target = target, ToDefault = toDefault, Convert = !toDefault, TargetExisted = true, Mode = "rename" };
            Save(j);
            int converted = 0;
            try
            {
                if (j.Convert) converted = ConvertCloud(target, j);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                RollBack(j);
                return new Result(Explain(e, target), false, null, 0, null);
            }
            j.Phase = "switched";
            Save(j);
            Record(toDefault ? null : target, null);
            Finish(j);
            File.Delete(JournalFile);
            log($"data folder: now {target} (used as it was){(converted > 0 ? $"; {converted} Steam Cloud colonies made local" : "")}");
            return new Result(null, false, null, converted, null);
        }

        /// Deletes a kept folder (the player's Delete) and drops it from the record. Never the
        /// active folder, nor one not recorded as kept.
        public string? DeleteKept(string kept, string active)
        {
            var s = DataFolder.State.Read(StateFile, out _);
            if (!s.Left.Any(k => DataFolder.Same(k.Path, kept)) || DataFolder.Inside(active, kept) || DataFolder.Inside(kept, active)) return "not a kept folder";
            try { fs.DeleteTree(kept); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log($"data folder: {kept} could not be deleted: {e.Message}");
                return e.Message;
            }
            s.Left.RemoveAll(k => DataFolder.Same(k.Path, kept));
            s.Write(StateFile);
            log($"data folder: the kept folder {kept} deleted");
            return null;
        }

        /// The kept folders still there (one deleted by hand drops from the record).
        public List<DataFolder.State.Kept> Kept()
        {
            var s = DataFolder.State.Read(StateFile, out _);
            var there = s.Left.Where(k => Directory.Exists(k.Path)).ToList();
            if (there.Count != s.Left.Count)
            {
                s.Left.Clear();
                s.Left.AddRange(there);
                try { s.Write(StateFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return there;
        }

        /// A folder's size in bytes (for a kept folder's row).
        public static long SizeOf(string folder)
        {
            long n = 0;
            try
            {
                foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true }))
                    n += f.Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return n;
        }
    }
}
