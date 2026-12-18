#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using OniMoono.Engine.Platform;

namespace OniMoono.Host.Launch
{
    /// The game's files Moono reads at start (LaunchStep, once the game folder is known): its data
    /// folder, the serialized data's globalgamemanagers, ScriptingAssemblies.json and each
    /// assembly it lists in Managed/ (Assembly-CSharp, whose KleiVersion is the build the
    /// versioned install reads, Assembly-CSharp-firstpass and 0Harmony among them). An install
    /// Steam left incomplete, or one an antivirus took files from, would otherwise fail later
    /// with a .NET exception (a FileNotFoundException for 0Harmony); this tells the player to
    /// verify the game's files instead. The same on Windows, Linux and macOS (GameLayout).
    internal static class GameFiles
    {
        /// How long ReadAllBytes waits for a file another process holds.
        public static readonly TimeSpan InUseWait = TimeSpan.FromSeconds(10);

        /// A game file's bytes, opened with the widest sharing (another process may have it open to
        /// write or delete). A file another process holds without sharing it (Steam updating or
        /// verifying the game, an antivirus scanning it) is tried again with backoff for up to
        /// `wait` (InUseWait), with one line in `log` (the engine log) once it is read or given up; still held after that, a
        /// GameFileInUseException. Crash report #40: FMODUnityHaptics.dll in use as the game's
        /// assemblies preloaded.
        public static byte[] ReadAllBytes(string path, Action<string> log, TimeSpan? wait = null)
        {
            var limit = wait ?? InUseWait;
            long start = Stopwatch.GetTimestamp();
            int delay = 25, tries = 0;
            while (true)
            {
                try
                {
                    using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                    var bytes = new byte[file.Length];
                    file.ReadExactly(bytes);
                    if (tries > 0)
                        log($"game files: {path} was in use by another process; read after {tries} tries, {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms");
                    return bytes;
                }
                catch (IOException e) when (InUse(e))
                {
                    var left = limit - Stopwatch.GetElapsedTime(start);
                    if (left <= TimeSpan.Zero)
                    {
                        log($"game files: {path} is still in use by another process after {tries + 1} tries, {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms: {e.Message}");
                        throw new GameFileInUseException(path, e);
                    }
                    tries++;
                    Thread.Sleep(TimeSpan.FromMilliseconds(Math.Min(delay, Math.Max(1, left.TotalMilliseconds))));
                    delay = Math.Min(delay * 2, 1000);
                }
            }
        }

        /// A sharing or lock violation: another process holds the file. Windows: ERROR_SHARING_VIOLATION
        /// or ERROR_LOCK_VIOLATION (the runtime's FileLoadException for an assembly file carries them
        /// too; no other system gives these HRESULTs); Linux and macOS: flock's EWOULDBLOCK (EAGAIN: 11, 35).
        public static bool InUse(IOException e) =>
            e is not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException)
            && (e.HResult is SharingViolation or LockViolation
                || (!OperatingSystem.IsWindows() && e.HResult == (OperatingSystem.IsMacOS() ? 35 : 11)));

        internal const int SharingViolation = unchecked((int)0x80070020), LockViolation = unchecked((int)0x80070021);

        /// The waits between the tries of OpenShortly: 1.5 s in all.
        public static readonly TimeSpan[] ShortWaits = [TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(800)];

        /// `open()`, tried again after each of `waits` (ShortWaits) while another process holds
        /// `path` (InUse: an antivirus scanning a file Moono just read, crashes#46), with a line in
        /// `log` (the engine log) for each try that failed and for the one that worked after; still
        /// held after the last, its exception goes on. Any other failure goes on at once.
        public static T OpenShortly<T>(string path, Func<T> open, Action<string> log, IReadOnlyList<TimeSpan>? waits = null, Action<TimeSpan>? sleep = null)
        {
            waits ??= ShortWaits;
            sleep ??= Thread.Sleep;
            for (int tries = 0; ; tries++)
            {
                try
                {
                    var opened = open();
                    if (tries > 0) log($"files: {path} opened after {tries + 1} tries");
                    return opened;
                }
                catch (IOException e) when (InUse(e))
                {
                    bool last = tries >= waits.Count;
                    log($"files: {path} is in use by another process (try {tries + 1} of {waits.Count + 1}, 0x{e.HResult:X8})" + (last ? "; given up" : $"; again in {waits[tries].TotalMilliseconds:0} ms"));
                    if (last) throw;
                    sleep(waits[tries]);
                }
            }
        }

        /// The GameFileInUseException in `e` or the exceptions it wraps (the runtime wraps one
        /// thrown from the load context's resolver), else null.
        public static GameFileInUseException? FindInUse(Exception? e)
        {
            for (; e != null; e = e.InnerException)
                if (e is GameFileInUseException inUse) return inUse;
            return null;
        }

        /// The message for the player, in their language (StartText.GameFileInUse): the file by
        /// its path relative to `gameDir`.
        public static string InUseMessage(string gameDir, string path) =>
            StartText.Text(StartText.GameFileInUse, gameDir, Path.GetRelativePath(gameDir, path));

        /// Always needed, by path relative to the data folder, whatever ScriptingAssemblies.json lists.
        static readonly string[] required =
        [
            "globalgamemanagers", "ScriptingAssemblies.json",
            Path.Combine("Managed", "Assembly-CSharp.dll"), Path.Combine("Managed", "Assembly-CSharp-firstpass.dll"), Path.Combine("Managed", "0Harmony.dll"),
        ];

        /// The most files the message names; the log names them all.
        public const int Named = 5;

        /// The files missing or empty, by path relative to `gameDir`; empty when none is. No data
        /// folder (or bundle): that folder alone. A ScriptingAssemblies.json that can't be read
        /// counts as missing.
        public static List<string> Missing(string gameDir, bool mac)
        {
            var layout = GameLayout.Find(gameDir);
            if (layout == null) return [mac ? "OxygenNotIncluded.app" : GameLayout.DataFolderName];
            var data = layout.DataDir;
            var paths = new List<string>(required);
            bool unreadable = false;
            try
            {
                var listing = Path.Combine(data, "ScriptingAssemblies.json");
                if (File.Exists(listing))
                {
                    using var json = JsonDocument.Parse(File.ReadAllBytes(listing));
                    foreach (var entry in json.RootElement.GetProperty("names"u8).EnumerateArray())
                        if (entry.GetString() is { Length: > 0 } name)
                            paths.Add(Path.Combine("Managed", Path.GetFileName(name)));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                unreadable = true;
            }
            var missing = new List<string>();
            foreach (var path in paths.Distinct(StringComparer.Ordinal))
            {
                var full = Path.Combine(data, path);
                if ((unreadable && path == "ScriptingAssemblies.json") || new FileInfo(full) is not { Exists: true, Length: > 0 })
                    missing.Add(Path.GetRelativePath(gameDir, full));
            }
            return missing;
        }

        /// The files of Missing's list that exist but can't be opened to read (access denied: their
        /// permissions, an antivirus; in the sandbox, a file its launcher's check didn't make
        /// readable), by path relative to `gameDir`. Each is opened once, which the game's start
        /// does anyway: a few milliseconds.
        public static List<string> Unreadable(string gameDir)
        {
            var layout = GameLayout.Find(gameDir);
            var denied = new List<string>();
            if (layout == null) return denied;
            var paths = new List<string>(required);
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(layout.DataDir, "ScriptingAssemblies.json")));
                foreach (var entry in json.RootElement.GetProperty("names"u8).EnumerateArray())
                    if (entry.GetString() is { Length: > 0 } name)
                        paths.Add(Path.Combine("Managed", Path.GetFileName(name)));
            }
            catch (UnauthorizedAccessException)
            {
                // Named with the others below.
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                // Missing's to tell.
            }
            foreach (var path in paths.Distinct(StringComparer.Ordinal))
            {
                var full = Path.Combine(layout.DataDir, path);
                try
                {
                    using var handle = File.OpenHandle(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                }
                catch (UnauthorizedAccessException)
                {
                    denied.Add(Path.GetRelativePath(gameDir, full));
                }
                catch (IOException)
                {
                    // Missing, or in use: not this check's.
                }
            }
            return denied;
        }

        /// The message for the player when files can't be read (StartText.GameFilesUnreadable);
        /// else null. `denied`: Unreadable's list.
        public static string? UnreadableMessage(string gameDir, IReadOnlyList<string> denied) =>
            denied.Count == 0 ? null
                : StartText.Text(StartText.GameFilesUnreadable, gameDir, string.Join(", ", denied.Take(Named)) + (denied.Count > Named ? ", …" : ""));

        /// The message for the player, in their language (StartText.GameFilesMissing), when files
        /// are missing; else null. `missing`: Missing's list.
        public static string? Message(string gameDir, IReadOnlyList<string> missing) =>
            missing.Count == 0 ? null
                : StartText.Text(StartText.GameFilesMissing, gameDir, string.Join(", ", missing.Take(Named)) + (missing.Count > Named ? ", …" : ""));
    }

    /// A game file another process kept to itself for longer than GameFiles.ReadAllBytes waits.
    internal sealed class GameFileInUseException(string path, IOException inner)
        : IOException($"{path} is in use by another process: {inner.Message}", inner)
    {
        public string Path { get; } = path;
    }
}
