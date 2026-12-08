#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// The mods' release notes (ReleaseNotesStore): a rate limit is not "no notes", it waits as
    /// asked and tries again; one request at a time for the selected mod only; kept on disk.
    public sealed class ReleaseNotesStoreTests : IDisposable
    {
        const string Page = """<div class="changelog headline">Update: Oct 10</div><p id="1665435898">Fixed things</p>""";
        readonly string dir = Directory.CreateTempSubdirectory("notes-").FullName;
        readonly Queue<HttpResponseMessage> answers = new();
        readonly List<string> asked = new();

        public void Dispose() => Directory.Delete(dir, true);

        sealed class Handler(ReleaseNotesStoreTests t) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                t.asked.Add(request.RequestUri!.ToString());
                return Task.FromResult(t.answers.Count > 0 ? t.answers.Dequeue() : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Page) });
            }
        }

        ReleaseNotesStore Store() => new(new Handler(this), dir, _ => { }, id => $"https://notes.test/{id}");

        static void Settle(ReleaseNotesStore s, ref long now)
        {
            for (int i = 0; i < 50; i++) { s.Tick(now); Thread.Sleep(2); }
        }

        [Fact]
        public void ATooManyRequestsWaitsAsAskedThenLoads()
        {
            var limited = new HttpResponseMessage((HttpStatusCode)429);
            limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            answers.Enqueue(limited);
            var s = Store();
            long now = 1000;
            Assert.Equal(NotesState.Loading, s.Get(1, 100, now).State);
            now += ReleaseNotesStore.DebounceMs;
            Settle(s, ref now);
            // Still loading (not "no notes"), and nothing asked again before Retry-After.
            Assert.Equal(NotesState.Loading, s.Get(1, 100, now).State);
            now += 6_000;
            Settle(s, ref now);
            Assert.Single(asked);
            now += 1_100;
            Settle(s, ref now);
            var (state, notes, _) = s.Get(1, 100, now);
            Assert.Equal(NotesState.Loaded, state);
            Assert.Equal("Fixed things", notes![0].Text);
            Assert.Equal(2, asked.Count);
        }

        [Fact]
        public void FailuresBackOffThenSayCouldntLoadWithRetry()
        {
            for (int i = 0; i < 4; i++) answers.Enqueue(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            var s = Store();
            long now = 0;
            s.Get(2, 5, now);
            foreach (var wait in new long[] { ReleaseNotesStore.DebounceMs, 2_000, 5_000, 15_000 }) { now += wait; Settle(s, ref now); }
            var (state, _, why) = s.Get(2, 5, now);
            Assert.Equal((NotesState.Failed, "HTTP 500"), (state, why));
            Assert.Equal(4, asked.Count);
            s.Retry(2, 5, now);
            Settle(s, ref now);
            Assert.Equal(NotesState.Loaded, s.Get(2, 5, now).State);
        }

        [Fact]
        public void OnlyTheModThatStaysSelectedIsAskedForAndItIsKeptOnDisk()
        {
            var s = Store();
            long now = 0;
            // Clicking through three mods quickly: only the last one is fetched.
            s.Get(1, 1, now); now += 100; s.Get(2, 1, now); now += 100; s.Get(3, 1, now);
            s.Tick(now);
            now += ReleaseNotesStore.DebounceMs;
            Settle(s, ref now);
            Assert.Equal(["https://notes.test/3"], asked);
            // A new store (the next launch) reads it from disk without asking.
            var again = Store();
            Assert.Equal(NotesState.Loaded, again.Get(3, 1, 0).State);
            Assert.Single(asked);
            // Another upload of the same mod is asked for.
            Assert.Equal(NotesState.Loading, again.Get(3, 2, 0).State);
        }
    }
}
