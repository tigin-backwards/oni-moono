#nullable enable
using System.Linq;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// Mod titles' rich text as TextMeshPro reads it (RichText): the visible text, and each run's
    /// color, bold and italic.
    public class RichTextTests
    {
        static (string Text, RichStyle Style)[] Runs(string source)
        {
            var r = RichText.Parse(source);
            return r.Runs.Where(x => x.End > x.Start).Select(x => (r.Plain[x.Start..x.End], x.Style)).ToArray();
        }

        static readonly Rgba Purple = new(0xC7 / 255f, 0xAD / 255f, 1f);

        [Fact]
        public void PlainTextIsOneUnstyledRun()
        {
            var r = RichText.Parse("Blueprints Expanded");
            Assert.Equal("Blueprints Expanded", r.Plain);
            Assert.False(r.Styled);
            Assert.Equal("a < b > c", RichText.Strip("a < b > c"));
        }

        [Fact]
        public void AColorTagColorsItsText()
        {
            Assert.Equal([("Universal Electrolyzer", new RichStyle(false, false, Purple))], Runs("<color=#C7ADFF>Universal Electrolyzer</color>"));
            Assert.Equal("Universal Electrolyzer", RichText.Strip("<color=#C7ADFF>Universal Electrolyzer</color>"));
            // The shorthand, quotes, short and upper-case forms.
            Assert.Equal(Purple, Runs("<#C7ADFF>x")[0].Style.Color);
            Assert.Equal(Purple, Runs("<color=\"#c7adff\">x</color>")[0].Style.Color);
            Assert.Equal(new Rgba(1, 0, 0), Runs("<COLOR=#F00>x</COLOR>")[0].Style.Color);
        }

        [Fact]
        public void AlphaColors()
        {
            Assert.Equal(new Rgba(1, 0, 0, 0x80 / 255f), Runs("<color=#FF000080>x")[0].Style.Color);
            Assert.Equal(new Rgba(1, 0, 0, 0x88 / 255f), Runs("<color=#F008>x")[0].Style.Color);
        }

        [Fact]
        public void NamedColors()
        {
            Assert.Equal(new Rgba(1, 0, 0), Runs("<color=red>x</color>")[0].Style.Color);
            Assert.Equal(Rgba.Hex(0xFF8000), Runs("<color=Orange>x</color>")[0].Style.Color);
            // Not a color TextMeshPro knows: the tag stays text (its closing tag, a valid one, goes).
            Assert.Equal("<color=teal>x", RichText.Strip("<color=teal>x</color>"));
            Assert.Equal("<color=#12345>x", RichText.Strip("<color=#12345>x"));
        }

        [Fact]
        public void TagsNest()
        {
            var runs = Runs("<b>a<i>b<color=red>c</color>d</i>e</b>f");
            Assert.Equal([
                ("a", new RichStyle(true, false, null)),
                ("b", new RichStyle(true, true, null)),
                ("c", new RichStyle(true, true, new Rgba(1, 0, 0))),
                ("d", new RichStyle(true, true, null)),
                ("e", new RichStyle(true, false, null)),
                ("f", default),
            ], runs);
            // Colors stack: closing the inner one goes back to the outer.
            Assert.Equal([("a", new Rgba(1, 0, 0)), ("b", new Rgba(0, 0, 1)), ("c", new Rgba(1, 0, 0))],
                Runs("<color=red>a<color=blue>b</color>c</color>").Select(r => (r.Text, r.Style.Color!.Value)).ToArray());
            // <b> counts: one </b> of two leaves it bold.
            Assert.True(Runs("<b><b>a</b>b")[^1].Style.Bold);
        }

        [Fact]
        public void UnclosedAndStrayTags()
        {
            // Open to the end.
            Assert.Equal([("Bold", new RichStyle(true, false, null))], Runs("<b>Bold"));
            // A closing tag with nothing open is dropped.
            Assert.Equal("ab", RichText.Strip("a</b></color>b"));
            // No '>': text.
            Assert.Equal("a <b b", RichText.Strip("a <b b"));
            Assert.Equal("x<", RichText.Strip("x<"));
        }

        [Fact]
        public void OtherTagsAreDroppedUnknownOnesStay()
        {
            Assert.Equal("big under struck", RichText.Strip("<size=20>big</size> <u>under</u> <s>struck</s>"));
            Assert.Equal("ab", RichText.Strip("a<sprite=3>b"));
            Assert.Equal("a\nb", RichText.Strip("a<br>b"));
            Assert.False(RichText.Parse("<size=20>big</size>").Styled);
            // Not TextMeshPro's: shown as written (a version, a heart).
            Assert.Equal("<3 mods <v2>", RichText.Strip("<3 mods <v2>"));
            Assert.Equal("<b>raw</b>", RichText.Strip("<noparse><b>raw</b></noparse>"));
        }

        [Fact]
        public void ACutKeepsTheStyles()
        {
            var r = RichText.Parse("<color=red>Universal</color> Electrolyzer");
            var cut = r.Cut(12);
            Assert.Equal("Universal El…", cut.Plain);
            Assert.Equal([("Universal", new RichStyle(false, false, new Rgba(1, 0, 0))), (" El…", default)],
                cut.Runs.Select(x => (cut.Plain[x.Start..x.End], x.Style)).ToArray());
            var inside = r.Cut(4);
            Assert.Equal("Univ…", inside.Plain);
            Assert.Single(inside.Runs);
        }

        [Fact]
        public void ColorsStayReadable()
        {
            foreach (var dark in new[] { true, false })
            {
                var t = Theme.For(dark);
                foreach (var c in new[] { Rgba.Hex(0xC7ADFF), Rgba.Hex(0x1A1A1A), Rgba.Hex(0xFFFF00), Rgba.Hex(0x0000FF), new Rgba(1, 0, 0, 0.2f) })
                {
                    var drawn = RichText.Readable(c, t);
                    foreach (var s in new[] { t.Window, t.Sidebar, t.Panel, t.Hover, t.Selected })
                        Assert.True(RichText.Contrast(drawn, s) >= 4.5, $"{c} on {(dark ? "dark" : "light")}: {RichText.Contrast(drawn, s):0.00}");
                }
            }
            // A readable color is drawn as given.
            Assert.Equal(Rgba.Hex(0xC7ADFF), RichText.Readable(Rgba.Hex(0xC7ADFF), Theme.For(true)));
        }
    }
}
