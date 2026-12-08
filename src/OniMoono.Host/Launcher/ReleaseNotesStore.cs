#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace OniMoono.Host.Launcher
{
    /// Where a mod's release notes stand (ReleaseNotesStore).
    internal enum NotesState { Loading, Loaded, Failed }

    /// The Workshop mods' release notes (their changelog pages, which Steam's API doesn't give),
    /// politely: only the selected mod's, after it stayed selected DebounceMs, one request at a
    /// time; a failure is not an empty list and isn't kept (429's Retry-After, else 2, 5 and 15
    /// seconds, then "Couldn't load" with Retry); what loaded is kept on disk by the mod and its
    /// upload (oni-moono/notes/ID-UPDATED.json), so a mod's notes are fetched once an upload.
    internal sealed class ReleaseNotesStore
    {
        public const long DebounceMs = 300;
        public static readonly long[] BackoffMs = [2_000, 5_000, 15_000];

        readonly HttpClient http;
        readonly string folder;
        readonly Func<ulong, string> url;
        readonly Action<string> log;
        readonly Dictionary<(ulong, uint), List<(DateTime When, string Text)>> loaded = new();
        readonly Dictionary<(ulong, uint), (string Why, int Tries, long RetryAt, bool GaveUp)> failures = new();
        (ulong Id, uint Updated, long Since)? wanted;
        (ulong Id, uint Updated, Task<(List<(DateTime, string)>? Notes, string? Why, long RetryAfterMs)> Task)? running;

        public ReleaseNotesStore(HttpMessageHandler handler, string folder, Action<string> log, Func<ulong, string>? url = null)
        {
            http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (OniMoono launcher)");
            this.folder = folder;
            this.log = log;
            this.url = url ?? (id => $"https://steamcommunity.com/sharedfiles/filedetails/changelog/{id}");
        }

        /// The handler the launcher uses: compressed pages (about a tenth of their size).
        public static HttpMessageHandler DefaultHandler() => new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli };

        string PathOf(ulong id, uint updated) => Path.Combine(folder, $"{id}-{updated}.json");

        /// The selected mod's notes, asked for (null: loading), and its state; `why` on failure.
        public (NotesState State, List<(DateTime When, string Text)>? Notes, string? Why) Get(ulong id, uint updated, long now)
        {
            var key = (id, updated);
            if (loaded.TryGetValue(key, out var have)) return (NotesState.Loaded, have, null);
            if (ReadDisk(id, updated) is { } disk) { loaded[key] = disk; return (NotesState.Loaded, disk, null); }
            if (failures.TryGetValue(key, out var f) && f.GaveUp) return (NotesState.Failed, null, f.Why);
            if (wanted is not { } w || w.Id != id || w.Updated != updated) wanted = (id, updated, now);
            return (NotesState.Loading, null, null);
        }

        /// Retry after a failure (the link).
        public void Retry(ulong id, uint updated, long now)
        {
            failures.Remove((id, updated));
            wanted = (id, updated, now - DebounceMs);
        }

        /// Each frame: the request for the selected mod once it stayed selected, one at a time,
        /// and the answer of the one running. True when something changed.
        public bool Tick(long now)
        {
            if (running is { } r)
            {
                if (!r.Task.IsCompleted) return false;
                running = null;
                var key = (r.Id, r.Updated);
                var (notes, why, retryAfter) = r.Task.Result;
                if (notes != null)
                {
                    loaded[key] = notes;
                    failures.Remove(key);
                    WriteDisk(r.Id, r.Updated, notes);
                    log($"launcher: release notes of {r.Id}: {notes.Count} entries");
                    return true;
                }
                failures.TryGetValue(key, out var f);
                int tries = f.Tries + 1;
                bool gaveUp = tries > BackoffMs.Length;
                long wait = retryAfter > 0 ? Math.Min(retryAfter, 60_000) : gaveUp ? 0 : BackoffMs[tries - 1];
                failures[key] = (why ?? "no answer", tries, now + wait, gaveUp);
                log($"launcher: release notes of {r.Id}: {why}" + (gaveUp ? "; gave up" : $"; again in {wait / 1000.0:0.#} s"));
                return true;
            }
            if (wanted is not { } w || now - w.Since < DebounceMs) return false;
            var k = (w.Id, w.Updated);
            if (loaded.ContainsKey(k)) return false;
            if (failures.TryGetValue(k, out var fail) && (fail.GaveUp || now < fail.RetryAt)) return false;
            running = (w.Id, w.Updated, Fetch(w.Id));
            return false;
        }

        async Task<(List<(DateTime, string)>?, string?, long)> Fetch(ulong id)
        {
            try
            {
                using var response = await http.GetAsync(url(id));
                if (response.StatusCode == (HttpStatusCode)429)
                {
                    long after = response.Headers.RetryAfter is { } ra ? (long)(ra.Delta?.TotalMilliseconds ?? (ra.Date is { } d ? (d - DateTimeOffset.UtcNow).TotalMilliseconds : 0)) : 0;
                    return (null, "Steam asked to wait (429)", Math.Max(0, after));
                }
                if (!response.IsSuccessStatusCode) return (null, $"HTTP {(int)response.StatusCode}", 0);
                return (ChangeNotes.Parse(await response.Content.ReadAsStringAsync()), null, 0);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                return (null, e is TaskCanceledException ? "timed out" : "no connection", 0);
            }
        }

        List<(DateTime When, string Text)>? ReadDisk(ulong id, uint updated)
        {
            try
            {
                var path = PathOf(id, updated);
                if (!File.Exists(path)) return null;
                var items = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path));
                return items?.Select(e => (DateTimeOffset.FromUnixTimeSeconds(e.When).UtcDateTime, e.Text ?? "")).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }

        void WriteDisk(ulong id, uint updated, List<(DateTime When, string Text)> notes)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var path = PathOf(id, updated);
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(notes.Select(n => new Entry { When = new DateTimeOffset(DateTime.SpecifyKind(n.When, DateTimeKind.Utc)).ToUnixTimeSeconds(), Text = n.Text }).ToList()));
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        sealed class Entry
        {
            public long When { get; set; }
            public string? Text { get; set; }
        }
    }
}
