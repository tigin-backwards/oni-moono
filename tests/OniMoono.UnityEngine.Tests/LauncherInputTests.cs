#nullable enable
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.UnityEngineTests
{
    /// The launcher's typing on a list (NameTyping), a finger's scrolling (TouchScroll) and a drag
    /// by whole words (TextEdit.Words).
    public class LauncherInputTests
    {
        static readonly string[] Names = ["Alpha", "Better Beds", "[Beta] Bigger Camera", "Mod Manager", "Moon", "zebra 2"];

        [Fact]
        public void TypingGoesToTheNameThatBeginsSo()
        {
            var t = new NameTyping();
            Assert.Equal(3, t.Next(Names, 0, 'm', 0));
            Assert.Equal(3, t.Next(Names, 3, 'o', 100));
            Assert.Equal(4, t.Next(Names, 3, 'o', 200));
            Assert.Equal(-1, t.Next(Names, 4, 'x', 300));
            // A pause starts over.
            Assert.Equal(5, t.Next(Names, 4, 'z', 5000));
        }

        [Fact]
        public void OneLetterAgainGoesThroughItsNames()
        {
            var t = new NameTyping();
            Assert.Equal(1, t.Next(Names, 0, 'b', 0));
            Assert.Equal(2, t.Next(Names, 1, 'b', 100));
            Assert.Equal(1, t.Next(Names, 2, 'b', 200));
        }

        [Fact]
        public void ANameWithASpaceIsTyped()
        {
            var t = new NameTyping();
            int at = 0;
            foreach (var c in "mod m") at = t.Next(Names, at, c, 0);
            Assert.Equal(3, at);
            Assert.True(t.Going(999));
            Assert.False(t.Going(1000));
        }

        [Fact]
        public void TypingInAnEmptyListGoesNowhere() => Assert.Equal(-1, new NameTyping().Next([], -1, 'a', 0));

        [Fact]
        public void AFingerMovedUpScrollsDownAndRunsOn()
        {
            var t = new TouchScroll();
            Assert.False(t.Press("list", 100, 300, 0));
            Assert.False(t.Move(100, 296, 0.01));
            float scrolled = 0;
            for (int i = 1; i <= 10; i++)
            {
                Assert.True(t.Move(100, 296 - 10 * i, 0.01 + 0.016 * i));
                scrolled += t.Step(0.01 + 0.016 * i);
            }
            Assert.Equal(104, scrolled, 2);
            t.Lift(0.175, run: true);
            Assert.True(t.Running);
            float ran = 0;
            for (double now = 0.19; t.Running && now < 5; now += 0.016) ran += t.Step(now);
            Assert.False(t.Running);
            Assert.InRange(ran, 100, 230);
        }

        [Fact]
        public void AFingerHeldBeforeItLiftsDoesNotRunOn()
        {
            var t = new TouchScroll();
            t.Press("list", 100, 300, 0);
            t.Move(100, 200, 0.05);
            t.Lift(0.5, run: true);
            Assert.False(t.Running);
        }

        [Fact]
        public void AFingerStopsWhatRunsOn()
        {
            var t = new TouchScroll();
            t.Press("list", 100, 300, 0);
            t.Move(100, 200, 0.05);
            t.Lift(0.06, run: true);
            Assert.True(t.Running);
            Assert.True(t.Press("list", 100, 300, 0.1));
            Assert.Equal(0, t.Step(0.12));
        }

        [Theory]
        [InlineData("list", 160, 305)] // across: a slider's, a field's
        [InlineData(null, 100, 200)]   // nothing that scrolls
        [InlineData("list", 104, 304)] // a tap
        public void AnotherMoveIsNoScroll(string? view, float x, float y)
        {
            var t = new TouchScroll();
            t.Press(view, 100, 300, 0);
            Assert.False(t.Move(x, y, 0.05));
            Assert.Equal(0, t.Step(0.06));
        }

        [Fact]
        public void AFingerHeldStillAsksForTheMenuOnce()
        {
            var t = new TouchScroll();
            t.Press(null, 100, 300, 0);
            Assert.False(t.HeldStill(0.3));
            Assert.True(t.HeldStill(0.6));
            Assert.False(t.HeldStill(0.7));
        }

        static PageHistory.Visit Page(string page, string? mod = null, float scroll = 0, bool add = false) => new(page, add, mod, "all", scroll);

        [Fact]
        public void BackAndForwardGoThroughThePagesAsTheyWereLeft()
        {
            var h = new PageHistory();
            h.Shows(Page("play"));
            Assert.Null(h.Go(-1));
            h.Shows(Page("mods", "a"));
            h.Shows(Page("mods", "b", 40));
            h.Shows(Page("mods", "b", 40, add: true));
            h.Shows(Page("sandbox"));
            Assert.True(h.Go(-1)!.Add);
            Assert.Equal(Page("mods", "b", 40), h.Go(-1));
            Assert.Equal("play", h.Go(-1)!.Page);
            Assert.False(h.CanGo(-1));
            Assert.Equal("mods", h.Go(1)!.Page);
            // Another page from here: the ones ahead go.
            h.Shows(Page("group:SYSTEM"));
            Assert.False(h.CanGo(1));
            Assert.Equal("mods", h.Go(-1)!.Page);
        }

        [Fact]
        public void ASearchEmptiedLeavesNoVisit()
        {
            var h = new PageHistory();
            h.Shows(Page("play"));
            Assert.Null(h.Drop());
            h.Shows(Page("mods", "a", 40));
            h.Shows(Page("search") with { Query = "c" });
            h.Shows(Page("search") with { Query = "critter" });
            Assert.Equal(Page("mods", "a", 40), h.Drop());
            Assert.False(h.CanGo(1));
            // Gone on from its results: Back has the last text.
            h.Shows(Page("search") with { Query = "critter" });
            h.Shows(Page("sandbox"));
            Assert.Equal("critter", h.Go(-1)!.Query);
        }

        [Theory]
        [InlineData("critter", 2)]
        [InlineData("CRITTERS more", 2)]     // any case, any order
        [InlineData("  critters\u3000think ", 1)] // one word in the title, one in the rest
        [InlineData("think", 1)]
        [InlineData("critters fly", 0)]      // every word has to be there
        [InlineData("  ", 0)]
        public void ASearchWantsEveryWord(string query, int rank) =>
            Assert.Equal(rank, SearchMatch.Rank(query, "More responsive critters", "They think more often."));

        [Fact]
        public void ASearchMarksItsWords()
        {
            Assert.Equal([(7, 11), (12, 18)], SearchMatch.Marks("SEARCH food", "Faster food searches"));
            // Overlapping words as one mark.
            Assert.Equal([(0, 6)], SearchMatch.Marks("fast aster", "Faster food searches"));
        }

        [Theory]
        [InlineData(6, 4, 7)]    // still in "two"
        [InlineData(9, 4, 13)]   // into "three": its end
        [InlineData(8, 4, 8)]    // at its start: not in it yet
        [InlineData(13, 4, 13)]
        [InlineData(1, 7, 0)]    // back into "one"
        [InlineData(3, 7, 3)]    // the space before "two"
        public void ADragAfterADoubleClickTakesWholeWords(int at, int anchor, int caret) =>
            Assert.Equal((anchor, caret), TextEdit.Words("one two three", 4, 7, at));
    }
}
