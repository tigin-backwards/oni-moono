#nullable enable
using System.Linq;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// Formatted text in the launcher (MarkedText): the Workshop's BBCode and change notes, and a
    /// release's Markdown, as blocks.
    public class MarkedTextTests
    {
        /// Each block as "kind:marker:text", an item's depth as leading dots.
        static string[] Shape(MarkedText t) => t.Blocks.Select(b => b.Kind switch
        {
            BlockKind.Heading => $"h{b.Level}:{b.Text.Plain}",
            BlockKind.Item => $"{new string('.', b.Indent)}{b.Marker}:{b.Text.Plain}",
            BlockKind.Paragraph => b.Text.Plain,
            _ => $"{b.Kind.ToString().ToLowerInvariant()}:{b.Text.Plain}",
        }).ToArray();

        static string[] Shape(string bbcode) => Shape(MarkedText.FromBBCode(bbcode, rich: true));

        static (string Text, RichStyle Style)[] Runs(RichString r) => r.Runs.Where(x => x.End > x.Start).Select(x => (r.Plain[x.Start..x.End], x.Style)).ToArray();

        [Fact]
        public void BlocksOfADescription()
        {
            Assert.Equal(["h1:Title", "First line\nsecond line", "Next paragraph", "rule:", "quote:said", "code:a [b]c[/b]\n  d", "end"],
                Shape("[h1]Title[/h1]\r\nFirst line\r\nsecond line\n\n\n\nNext paragraph\n[hr][/hr]\n[quote=me]said[/quote]\n[code]\na [b]c[/b]\n  d\n[/code]end"));
        }

        [Fact]
        public void Lists()
        {
            Assert.Equal(["•:one", "•:two", "1.:first", "2.:second", "after"], Shape("[list]\n[*] one\n[*]two\n[/list]\n[olist][*]first[*]second[/olist]\nafter"));
            Assert.Equal(["•:outer", ".•:inner", "•:last"], Shape("[list][*]outer\n[list][*]inner[/list]\n[*]last[/list]"));
            // Items without a list, and one left open.
            Assert.Equal(["•:one", "•:two", "text"], Shape("[*]one\n[*]two\ntext"));
        }

        [Fact]
        public void ListsWrittenOutAreItems()
        {
            Assert.Equal(["Changes:", "•:one", ".•:deeper", "•:two", "Not-a list - really", "-5 degrees"], Shape("Changes:\n- one\n  - deeper\n* two\nNot-a list - really\n\n-5 degrees"));
            Assert.Equal(["•:one", "•:two"], Shape("  - one\n  - two\n"));
        }

        [Fact]
        public void StylesNestAcrossTags()
        {
            var runs = Runs(MarkedText.FromBBCode("a [b]b [i]c[/i][/b] [u]d[/u] [strike]e[/strike]").Blocks[0].Text);
            Assert.Equal(("a ", default(RichStyle)), runs[0]);
            Assert.Equal(("b ", new RichStyle(true, false, null)), runs[1]);
            Assert.Equal(("c", new RichStyle(true, true, null)), runs[2]);
            Assert.Contains(("d", new RichStyle(false, false, null, Underline: true)), runs);
            Assert.Contains(("e", new RichStyle(false, false, null, Strike: true)), runs);
        }

        [Fact]
        public void TextMeshProTagsAreReadToo()
        {
            var rich = MarkedText.FromBBCode("<color=#FF0000>red</color> [b]bold[/b] a < b", rich: true).Blocks[0].Text;
            Assert.Equal("red bold a < b", rich.Plain);
            Assert.Equal(new Rgba(1, 0, 0), rich.Runs[0].Style.Color);
        }

        [Fact]
        public void BracketsThatAreNoTagStay()
        {
            Assert.Equal(["[WIP] Pipes [U59]", "a[0] = [not closed"], Shape("[WIP] Pipes [U59]\n\na[0] = [not closed"));
            Assert.Equal(["[b]x[/b]"], Shape("[noparse][b]x[/b][/noparse]"));
        }

        [Fact]
        public void PicturesAreLeftOutAndTablesAreText()
        {
            Assert.Equal(["before after"], Shape("before [img]https://x.com/a.png[/img][previewyoutube=abc;full][/previewyoutube]after"));
            Assert.Equal(["a  b \nc  d"], Shape("[table][tr][td]a[/td] [td]b[/td][/tr][tr][td]c[/td] [td]d[/td][/tr][/table]"));
        }

        [Fact]
        public void Links()
        {
            static (string, string?)[] Of(string s) => MarkedText.FromBBCode(s).Blocks.SelectMany(b => Runs(b.Text)).Where(r => r.Style.Link != null).Select(r => (r.Text, r.Style.Link)).ToArray();
            Assert.Equal([("here", "https://example.com/a?b=1")], Of("[url=https://example.com/a?b=1]here[/url]"));
            Assert.Equal([("https://example.com/x", "https://example.com/x")], Of("[url]https://example.com/x[/url]"));
            // Written out, without the punctuation around it.
            Assert.Equal([("https://example.com/x", "https://example.com/x")], Of("see (https://example.com/x)."));
            // The address is where it goes, whatever its text says.
            Assert.Equal([("https://good.com", "https://evil.com/")], Of("[url=https://evil.com]https://good.com[/url]"));
        }

        [Theory]
        [InlineData("https://example.com", "https://example.com/")]
        [InlineData("www.example.com/a", "https://www.example.com/a")]
        [InlineData("https://steamcommunity.com/linkfilter/?u=https%3A%2F%2Fgithub.com%2Fa%2Fb", "https://github.com/a/b")]
        [InlineData("https://steamcommunity.com/linkfilter/?u=file%3A%2F%2F%2Fetc%2Fpasswd", null)]
        [InlineData("https://ex\u0430mple.com/", "https://xn--exmple-4nf.com/")]
        [InlineData("javascript:alert(1)", null)]
        [InlineData("file:///C:/Windows/System32/calc.exe", null)]
        [InlineData("steam://run/457140", null)]
        [InlineData("\\\\host\\share", null)]
        [InlineData("/etc/passwd", null)]
        [InlineData("", null)]
        public void OnlyWebPagesOpen(string address, string? opened) => Assert.Equal(opened, MarkedText.Address(address));

        [Fact]
        public void TheWorkshopsPageBecomesItsBBCode()
        {
            var html = """<div class="bb_h2">New &amp; better</div><ul class="bb_ul"><li>one<br></li><li><b>two</b></li></ul>See <a class="bb_link" href="https://steamcommunity.com/linkfilter/?u=https%3A%2F%2Fgithub.com%2Fa" target="_blank" rel=" noopener" >the page</a><span class="bb_link_host">[github.com]</span>.<hr></hr><img src="x">1 &lt; 2""";
            var t = MarkedText.FromBBCode(MarkedText.BBCodeOf(html));
            Assert.Equal(["h2:New & better", "•:one", "•:two", "See the page.", "rule:", "1 < 2"], Shape(t));
            Assert.Equal("https://github.com/a", t.Blocks[3].Text.Runs[1].Style.Link);
        }

        [Fact]
        public void TheCutKeepsWholeBlocksAndNoLooseHeading()
        {
            var t = MarkedText.FromBBCode("12345\n\n[h1]678[/h1]\nabcdef ghi");
            Assert.Same(t, t.Cut(100));
            Assert.Equal(["12345", "h1:678", "abcd…"], Shape(t.Cut(12)));
            Assert.Equal(["12345"], Shape(t.Cut(8)));
            Assert.Empty(MarkedText.FromBBCode(" \n[b][/b]").Blocks);
        }

        [Fact]
        public void CopiedTextHasItsLinesAndMarkers()
        {
            var t = MarkedText.FromBBCode("[h1]Tïtle[/h1]\ntext\n[list][*]one[*]two[/list]");
            Assert.Equal("Tïtle\ntext\n\n• one\n• two", t.Plain);
            var bytes = System.Text.Encoding.UTF8.GetBytes(t.Plain);
            Assert.Equal("two", System.Text.Encoding.UTF8.GetString(bytes[t.Starts[3]..]));
        }

        [Fact]
        public void AReleasesNotes()
        {
            var t = MarkedText.FromMarkdown("Two fixes.\n\n## Fixes\n\n- The `Mods` page\n  is **faster**. See [#1](https://github.com/a/b/issues/1).\n- Two\n\n**New**\n\nBuilt by GitHub Actions from abc");
            Assert.Equal(["Two fixes.", "h3:Fixes", "•:The Mods page is faster. See #1.", "•:Two", "h3:New"], Shape(t));
            Assert.Contains(("faster", new RichStyle(true, false, null)), Runs(t.Blocks[2].Text));
            Assert.Contains(("#1", new RichStyle(false, false, null, Link: "https://github.com/a/b/issues/1")), Runs(t.Blocks[2].Text));
        }

        [Theory]
        [InlineData("description: plain text  # a comment", "plain text")]
        [InlineData("description: \"a\\nb \\\"c\\\"\"", "a\nb \"c\"")]
        [InlineData("description: 'it''s'", "it's")]
        [InlineData("description: \"Search Overlay\"  # set this to your mod's \"name\"", "Search Overlay")]
        [InlineData("description: 'a # b' # c", "a # b")]
        [InlineData("description: |\n  one\n\n    two\ntitle: x", "one\n\n  two")]
        [InlineData("description: >-\n  one\n  two\n\n  three", "one two\nthree")]
        [InlineData("description: one\n  two\ntitle: x", "one two")]
        [InlineData("title: x", null)]
        [InlineData("description:\ntitle: x", null)]
        public void AModYamlsDescription(string yaml, string? text) => Assert.Equal(text, ModFolder.Value(yaml, "description"));
    }
}
