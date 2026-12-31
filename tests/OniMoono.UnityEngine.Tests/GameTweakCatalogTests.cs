using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using OniMoono.Host.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// The Moono Tweaks catalog (src/OniMoono.Host/GameTweaks/GameTweakNames.cs, compiled in
    /// here): every row complete, and docs/TWEAKS.md's list generated from it.
    public class GameTweakCatalogTests
    {
        [Fact]
        public void EveryRowHasAGroupTitleAndEffect()
        {
            Assert.NotEmpty(GameTweakNames.Rows);
            foreach (var row in GameTweakNames.Rows)
            {
                Assert.False(string.IsNullOrWhiteSpace(row.Id));
                Assert.Contains(row.Group, GameTweakNames.Groups);
                Assert.False(string.IsNullOrWhiteSpace(row.Title), $"{row.Id} has no title");
                Assert.False(string.IsNullOrWhiteSpace(row.Effect), $"{row.Id} has no one-liner");
                // Sentence case: a capital first letter, and no capital after it but in a name.
                Assert.True(char.IsUpper(row.Title[0]), $"{row.Id}: '{row.Title}' should start with a capital");
                // (Mod Safe Mode is the feature's name, f and all.)
                bool name = row.Id == GameTweakNames.ModSafeModeRow;
                foreach (var word in row.Title.Split(' ').Skip(1))
                    Assert.True(name || !char.IsUpper(word[0]) || word is "Gassy" or "Moo" or "Duplicant" or "Bionic" or "Direct3D" or "Windows" or "Load" or "FPS" or "HDR" or "Moono" or "Sweepy's", $"{row.Id}: '{row.Title}' is not in sentence case ('{word}')");
                // The screen's font (the Mods screen's) draws a lowercase f as a capital F, which in
                // a title reads as a stray capital ("No Forced cleanup"): titles do without.
                Assert.True(name || !row.Title.Contains('f'), $"{row.Id}: '{row.Title}' has a lowercase f, which the screen's font draws as a capital");
                Assert.True(row.Effect.EndsWith('.'), $"{row.Id}: the one-liner should be a sentence");
                Assert.True(row.Effect.Length <= 100, $"{row.Id}: the one-liner is {row.Effect.Length} characters, more than one short line");
            }
            Assert.Equal(GameTweakNames.Rows.Length, GameTweakNames.Rows.Select(r => r.Id).Distinct().Count());
        }

        [Fact]
        public void GainsNameTheirSource()
        {
            var gains = GameTweakNames.Rows.Select(r => r.Gain).Concat(GameTweakNames.Groups.Select(g => g.Gain)).Where(g => g != null);
            Assert.NotEmpty(gains);
            foreach (var g in gains)
                Assert.All(new[] { g!.Effect, g.Colony, g.Platform, g.Measured, g.Source }, f => Assert.False(string.IsNullOrWhiteSpace(f)));
        }

        [Fact]
        public void RowsComeInGroupsWithBugFixesLast()
        {
            // Each group's rows together, in the order of Groups.
            var order = GameTweakNames.Rows.Select(r => Array.IndexOf(GameTweakNames.Groups, r.Group)).ToArray();
            Assert.Equal(order.OrderBy(i => i), order);
            Assert.Same(GameTweakNames.BugFixes, GameTweakNames.Groups[^1]);
            Assert.Same(GameTweakNames.ChangesGameplay, GameTweakNames.Groups[^2]);
            Assert.Equal(new[] { "CHANGES_GAMEPLAY", "BUG_FIXES" }, GameTweakNames.Groups.Where(g => g.ChangesGameplay).Select(g => g.Key));
            Assert.Equal(new[] { "brain-rate", "critter-needs-first", "direct-rail-bridges", "fetch-by-cell", "fix-bagged-critter-crash", "fix-crash-blame", "fix-destroyed-item-memory", "fix-duplicant-atlases", "fix-load-screen-clicks", "fix-old-colony-memory", "fix-saved-twice-crash", "fix-sound-piles", "fix-sweepy-dock-crash", "fix-table-scroll", "fix-timelapse-snapshots", "instant-reachability", "keep-mods-after-crash", "lazy-table-refresh", "low-fps-timing", "more-critter-turns", "off-screen-conveyors", "off-world-fallers", "partitioner-slot-quarantine", "path-probe-repair", "sim-step-pace" }, GameTweakNames.ChangingBehaviour.Order());
            // path-probe-repair, instant-reachability, fix-load-screen-clicks, fix-sound-piles, fix-timelapse-snapshots, fix-table-scroll, partitioner-slot-quarantine, fix-old-colony-memory, fix-destroyed-item-memory, fix-bagged-critter-crash, fix-sweepy-dock-crash, fix-saved-twice-crash, fix-duplicant-atlases and fix-crash-blame change behavior
            // (out of `exact`, in the Changes gameplay and Bug fixes groups) but are on by default
            // (the player's choice); the others are off.
            Assert.Equal(GameTweakNames.ChangingBehaviour.Where(n => n is not ("path-probe-repair" or "instant-reachability" or "fix-load-screen-clicks" or "fix-sound-piles" or "fix-timelapse-snapshots" or "fix-table-scroll" or "lazy-table-refresh" or "direct-rail-bridges" or "partitioner-slot-quarantine" or "fix-old-colony-memory" or "fix-destroyed-item-memory" or "fix-bagged-critter-crash" or "fix-sweepy-dock-crash" or "fix-saved-twice-crash" or "fix-duplicant-atlases" or "fix-crash-blame")).Order(),
                GameTweakNames.OffByDefault.Order());
            Assert.Same(GameTweakNames.ChangesGameplay, GameTweakNames.Rows.Single(r => r.Id == "path-probe-repair").Group);
            Assert.Equal(new[] { "critter-needs-first", "off-world-fallers", "fix-load-screen-clicks", "fix-sound-piles", "fix-timelapse-snapshots", "fix-table-scroll", "partitioner-slot-quarantine", "fix-old-colony-memory", "fix-destroyed-item-memory", "fix-bagged-critter-crash", "fix-sweepy-dock-crash", "fix-saved-twice-crash", "fix-duplicant-atlases", "fix-crash-blame" },
                GameTweakNames.Rows.Where(r => r.Group == GameTweakNames.BugFixes).Select(r => r.Id));
            Assert.DoesNotContain("off-world-fallers", GameTweakNames.Rows.Where(r => r.OnByDefault).Select(r => r.Id));
            // Every typed tweak is a row; the options that aren't tweaks aren't `--game-tweak` names.
            Assert.All(GameTweakNames.Typed, n => Assert.Contains(n, GameTweakNames.All));
            Assert.DoesNotContain(GameTweakNames.SplashRow, GameTweakNames.All);
            Assert.DoesNotContain(GameTweakNames.FrameStatsRow, GameTweakNames.All);
        }

        /// docs/TWEAKS.md's list between its markers is GameTweakNames.Markdown(), with each row
        /// that has a docs/tweaks/ID.md linked to it; `ONI_UPDATE_DOCS=1` rewrites it there
        /// instead of failing.
        [Fact]
        public void TweaksDocMatchesTheCatalog()
        {
            var path = Path.Combine(RepoRoot(), "docs", "TWEAKS.md");
            var notes = Path.Combine(RepoRoot(), "docs", "tweaks");
            var doc = File.ReadAllText(path).ReplaceLineEndings("\n");
            int begin = doc.IndexOf("<!-- tweaks:begin", StringComparison.Ordinal);
            const string endMarker = "<!-- tweaks:end -->";
            int end = doc.IndexOf(endMarker, StringComparison.Ordinal);
            Assert.True(begin >= 0 && end > begin, "docs/TWEAKS.md has no <!-- tweaks:begin --> ... <!-- tweaks:end --> block");
            var current = doc[begin..(end + endMarker.Length)];
            var expected = GameTweakNames.Markdown(id => File.Exists(Path.Combine(notes, id + ".md")));
            if (current != expected && Environment.GetEnvironmentVariable("ONI_UPDATE_DOCS") == "1")
            {
                File.WriteAllText(path, doc[..begin] + expected + doc[(end + endMarker.Length)..]);
                return;
            }
            Assert.True(current == expected, "docs/TWEAKS.md's list differs from GameTweakNames.Rows; run the unit tests with ONI_UPDATE_DOCS=1 to regenerate it");
        }

        /// Each docs/tweaks/ID.md but the README is named after a tweak: a row, a retired one or
        /// an always-on one.
        [Fact]
        public void EveryNotesFileNamesATweak()
        {
            var files = Directory.GetFiles(Path.Combine(RepoRoot(), "docs", "tweaks"), "*.md")
                .Select(Path.GetFileNameWithoutExtension).Where(n => n != "README").ToArray();
            Assert.NotEmpty(files);
            foreach (var id in files)
                Assert.True(GameTweakNames.Rows.Any(r => r.Id == id) || GameTweakNames.Retired.Any(r => r.Old == id) || GameTweakNames.AlwaysOn.Contains(id) || GameTweakNames.Gated.Contains(id),
                    $"docs/tweaks/{id}.md names no tweak");
        }

        static string RepoRoot([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
    }
}
