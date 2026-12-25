using System.Collections.Generic;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// The launcher's selection across its read-only texts (Launcher/TextSelection.cs), and where
    /// Tab and the arrow keys go (UiRules).
    public class LauncherTextSelectionTests
    {
        static readonly TextSelection.Piece[] page =
        [
            new("sidebar", "name", "Moono", new Box(0, 0, 60, 20)),
            new("page", "title", "Blueprints", new Box(100, 0, 90, 20)),
            new("page", "when", "today", new Box(200, 2, 40, 16)),
            new("page", "text", "Größe: 5\nTwo", new Box(100, 30, 200, 40)),
            new("page", "end", "Last line", new Box(100, 80, 80, 20)),
        ];

        static TextSelection From(string id, int at)
        {
            var s = new TextSelection();
            s.Drawn(page);
            s.Set("page", id, at, at);
            return s;
        }

        [Fact]
        public void GoesOnIntoTheTextsBetween()
        {
            var s = From("title", 4);
            s.To("end", 4);
            Assert.Equal("prints today\nGröße: 5\nTwo\nLast", s.Copied());
            Assert.Equal((4, 10), s.Of("page", "title", 10));
            Assert.Equal((0, 5), s.Of("page", "when", 5));
            Assert.Null(s.Of("sidebar", "name", 5));
        }

        /// A text cut with an ellipsis copies whole, a part of it as what that part stands for.
        [Theory]
        [InlineData("Blue…", "Blueprints", 0, 5, "Blueprints")]
        [InlineData("Blue…", "Blueprints", 1, 3, "lu")]
        [InlineData("Blue…", "Blueprints", 2, 5, "ueprints")]
        [InlineData("/ho…/Mods", "/home/me/Mods", 0, 9, "/home/me/Mods")]
        [InlineData("/ho…/Mods", "/home/me/Mods", 5, 9, "Mods")]
        [InlineData("…/Mods", "/home/me/Mods", 0, 6, "/home/me/Mods")]
        [InlineData("a…b…", "a…b and c", 0, 4, "a…b and c")]
        [InlineData("a…b", "other", 0, 3, "a…b")]
        public void ACutTextCopiesWhole(string shown, string full, int from, int to, string copied) =>
            Assert.Equal(copied, TextSelection.Whole(shown, full, from, to));

        [Fact]
        public void UpwardIsTheSame()
        {
            var s = From("end", 4);
            s.To("title", 4);
            Assert.Equal("prints today\nGröße: 5\nTwo\nLast", s.Copied());
        }

        [Fact]
        public void WithinOneText()
        {
            // (Bytes: ö and ß are two each.)
            var s = From("text", 7);
            s.To("text", 0);
            Assert.Equal("Größe", s.Copied());
            Assert.Null(s.Of("page", "title", 10));
        }

        [Fact]
        public void AnEndGoneLetsItGo()
        {
            var s = From("title", 0);
            s.To("end", 4);
            s.Drawn(page[..4]);
            Assert.False(s.Any);
        }

        [Theory]
        [InlineData(120, 5, 1)]
        [InlineData(230, 5, 2)]
        // Over the sidebar: the page's nearest line.
        [InlineData(10, 90, 4)]
        [InlineData(120, 27, 3)]
        [InlineData(120, 500, 4)]
        public void ADragGoesToTheNearestText(float x, float y, int piece)
        {
            var s = From("title", 0);
            var seen = new List<Box>();
            foreach (var p in page) seen.Add(p.Box);
            Assert.Equal(piece, s.Nearest(seen, x, y));
        }

        // A search box, three rows of a list, two with a button of their own, and a button after it.
        static readonly (string, string, string)[] order =
            [("search", "", ""), ("a", "mods", ""), ("pause:a", "mods", "a"), ("b", "mods", ""), ("c", "mods", ""), ("pause:c", "mods", "c"), ("open", "", "")];

        [Theory]
        [InlineData(-1, false, 0)]
        [InlineData(0, false, 1)]
        [InlineData(1, false, 2)]
        [InlineData(2, false, 6)]
        [InlineData(3, false, 6)]
        [InlineData(6, false, 0)]
        [InlineData(6, true, 1)]
        [InlineData(5, true, 4)]
        [InlineData(4, true, 0)]
        public void TabTakesAListAsOneStop(int at, bool back, int to) => Assert.Equal(to, UiRules.TabTo(order, at, back));

        [Theory]
        [InlineData(1, true, false, 3)]
        [InlineData(2, true, false, 3)]
        [InlineData(2, false, false, 2)]
        [InlineData(5, false, false, 3)]
        [InlineData(4, true, false, 4)]
        [InlineData(1, true, true, 2)]
        [InlineData(2, false, true, 1)]
        [InlineData(3, true, true, 3)]
        public void ArrowsGoFromRowToRow(int at, bool forward, bool along, int to) => Assert.Equal(to, UiRules.ArrowTo(order, at, forward, along));
    }
}
