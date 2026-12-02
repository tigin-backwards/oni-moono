#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using OniMoono.Host;
using Xunit;

namespace OniMoono.Tests
{
    /// The main menu's "Updated" badge (src/OniMoono.Host/UpdatedNotice.cs, compiled in here):
    /// when it shows, how it goes, and the notes it lists, on the notes file the updated-badge
    /// specs use (tests/e2e/fixtures/update-notes.json).
    public class UpdatedNoticeTests
    {
        static string Fixture(string name, [CallerFilePath] string here = "") =>
            Path.Combine(Path.GetDirectoryName(here)!, "..", "e2e", "fixtures", name);

        static List<MoonoRelease> Notes() => UpdateCheck.Parse(File.ReadAllText(Fixture("update-notes.json")));

        /// Launches in a row: each one's badge, carrying the state from one to the next.
        static List<UpdatedNotice?> Run(ref UpdatedState? state, params string[] versions)
        {
            var shown = new List<UpdatedNotice?>();
            foreach (var v in versions)
            {
                var (next, show) = Updated.Decide(state, v);
                state = next;
                shown.Add(show);
            }
            return shown;
        }

        [Fact]
        public void AFreshInstallRecordsItsVersionAndShowsNothing()
        {
            UpdatedState? state = null;
            Assert.Equal([null, null], Run(ref state, "2026.11.20.01", "2026.11.20.01"));
            Assert.Equal(new UpdatedState("2026.11.20.01", null), state);
        }

        [Fact]
        public void AnUpgradeShowsOnTheNextThreeLaunchesThenStops()
        {
            UpdatedState? state = new("2026.11.20.01", null);
            var shown = Run(ref state, "2026.11.24.01", "2026.11.24.01", "2026.11.24.01", "2026.11.24.01", "2026.11.24.01");
            Assert.Equal([1, 2, 3], shown.Take(3).Select(s => s!.Launches));
            Assert.All(shown.Take(3), s => Assert.Equal(("2026.11.20.01", "2026.11.24.01"), (s!.From, s.To)));
            Assert.Equal([null, null], shown.Skip(3));
            Assert.Equal(new UpdatedState("2026.11.24.01", null), state);
        }

        /// Several updates skipped: the badge covers every version after the one last run.
        [Fact]
        public void SkippedVersionsAllShow()
        {
            UpdatedState? state = new("2026.11.20.01", null);
            var shown = Assert.Single(Run(ref state, "2026.11.26.01"))!;
            var badge = Updated.Badge(null, shown, "v2026.11.26.01", Notes(), beta: false)!;
            Assert.True(badge.Updated);
            Assert.Equal("v2026.11.26.01", badge.Tag);
            // No page: a click opens the notes in the game.
            Assert.Equal("", badge.Url);
            // Newest first; the one run before (11.20.01) and older ones left out.
            Assert.Equal(["v2026.11.26.01", "v2026.11.24.01", "v2026.11.22.02"], Updated.Since(Notes(), shown, beta: false).Select(r => r.Tag));
            Assert.True(badge.Notes.IndexOf("2026.11.26.01") < badge.Notes.IndexOf("2026.11.24.01"));
            Assert.DoesNotContain("2026.11.20.01", badge.Notes);

            // Updated again before the badge was seen: it still starts at the version last seen.
            UpdatedState? again = new("2026.11.22.02", new UpdatedNotice("2026.11.20.01", "2026.11.22.02", 1));
            Assert.Equal(new UpdatedNotice("2026.11.20.01", "2026.11.26.01", 1), Assert.Single(Run(ref again, "2026.11.26.01")));
        }

        [Fact]
        public void ADowngradeShowsNothingNorTheWayBackUp()
        {
            UpdatedState? state = new("2026.11.24.01", null);
            Assert.Equal([null, null, null], Run(ref state, "2026.11.20.01", "2026.11.22.02", "2026.11.24.01"));
            Assert.Equal(new UpdatedState("2026.11.24.01", null), state);
            // A version past the one run before shows, from that one.
            Assert.Equal(new UpdatedNotice("2026.11.24.01", "2026.11.26.01", 1), Assert.Single(Run(ref state, "2026.11.26.01")));
        }

        /// `--use-version` pinning an older version while a badge is due: nothing while pinned,
        /// and the badge is gone on the way back up.
        [Fact]
        public void APinnedOlderVersionShowsNothing()
        {
            UpdatedState? state = new("2026.11.20.01", null);
            Assert.NotNull(Assert.Single(Run(ref state, "2026.11.24.01")));
            Assert.Equal([null, null, null], Run(ref state, "2026.11.20.01", "2026.11.20.01", "2026.11.24.01"));
        }

        [Fact]
        public void OpeningTheNotesDismisses()
        {
            UpdatedState? state = new("2026.11.20.01", null);
            Assert.NotNull(Assert.Single(Run(ref state, "2026.11.24.01")));
            state = Updated.Dismiss(state!);
            Assert.Equal([null, null], Run(ref state, "2026.11.24.01", "2026.11.24.01"));
        }

        /// What the badge's click does on disk (Updated.Dismissed, which the dialog's opening
        /// calls): the state file loses the badge, so the next launch shows none, and a second
        /// click (the badge stays until the menu goes) changes nothing.
        [Fact]
        public void TheDialogsDismissalIsWritten()
        {
            var dir = Path.Combine(Path.GetTempPath(), "moono-updated-" + System.Guid.NewGuid().ToString("N"));
            var log = new List<string>();
            try
            {
                var path = Updated.StatePath(dir);
                Updated.Write(path, new UpdatedState("2026.11.20.01", null));
                Assert.Equal(new UpdatedNotice("2026.11.20.01", "2026.11.24.01", 1), Updated.Begin(dir, "v2026.11.24.01", log.Add));
                Updated.Dismissed(log.Add);
                Assert.Equal(new UpdatedState("2026.11.24.01", null), Updated.Read(path));
                Updated.Dismissed(log.Add);
                Assert.Single(log, l => l.Contains("seen; not shown again"));
                Assert.Null(Updated.Begin(dir, "v2026.11.24.01", log.Add));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        /// The dialog's notes are whole: every release since the version last run, past the
        /// tooltip's MaxLines that cuts the update badge's, with no "more on the release page".
        [Fact]
        public void TheUpdatedNotesAreWhole()
        {
            var notice = new UpdatedNotice("2026.11.20.01", "2026.11.26.01", 1);
            var badge = Updated.Badge(null, notice, "v2026.11.26.01", Notes(), beta: false)!;
            Assert.False(badge.Truncated);
            var since = Updated.Since(Notes(), notice, beta: false);
            UpdateCheck.Notes(since, out bool cut);
            Assert.True(cut, "the fixture's notes are longer than the tooltip's budget");
            Assert.Equal(UpdateCheck.Notes(since, out _, int.MaxValue), badge.Notes);
            Assert.Contains("Opening the codex is faster on large colonies.", badge.Notes);
            Assert.Contains("Pipes built over a liquid vent show their contents again.", badge.Notes);
            Assert.Equal(3, badge.Notes.Split('\n').Count(l => l.StartsWith("<size=125%><b>2026.11.", System.StringComparison.Ordinal)));
            Assert.DoesNotContain("github", badge.Notes, System.StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void UpdateAvailableWins()
        {
            var notice = new UpdatedNotice("2026.11.20.01", "2026.11.24.01", 1);
            var available = new UpdateFound("v2026.11.26.01", "https://example.invalid/26", "notes", false);
            var badge = Updated.Badge(available, notice, "v2026.11.24.01", Notes(), beta: false)!;
            Assert.False(badge.Updated);
            Assert.Equal(("v2026.11.26.01", "https://example.invalid/26", "notes"), (badge.Tag, badge.Url, badge.Notes));
            Assert.True(Updated.Badge(null, notice, "v2026.11.24.01", Notes(), beta: false)!.Updated);
            Assert.Null(Updated.Badge(null, null, "v2026.11.24.01", Notes(), beta: false));
        }

        /// No notes to read (a GitHub install with the check off): the label, no notes (the
        /// dialog then says so) and no page.
        [Fact]
        public void WithoutNotesTheBadgeLinksNowhere()
        {
            var notice = new UpdatedNotice("2026.11.20.01", "2026.11.24.01", 1);
            var badge = Updated.Badge(null, notice, "v2026.11.24.01", null, beta: false)!;
            Assert.Equal(("v2026.11.24.01", "", ""), (badge.Tag, badge.Notes, badge.Url));
            Assert.Equal("", Updated.Badge(null, notice, "v2026.11.24.01", [], beta: false)!.Url);
        }

        [Fact]
        public void TheStateFileRoundTrips()
        {
            var dir = Path.Combine(Path.GetTempPath(), "moono-updated-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                var path = Updated.StatePath(dir);
                Assert.EndsWith(Path.Combine("oni-moono", "last-version.json"), path);
                Assert.Null(Updated.Read(path));
                var state = new UpdatedState("2026.11.24.01", new UpdatedNotice("2026.11.20.01", "2026.11.24.01", 2));
                Updated.Write(path, state);
                Assert.Equal(state, Updated.Read(path));
                File.WriteAllText(path, "{ not json");
                Assert.Null(Updated.Read(path));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
