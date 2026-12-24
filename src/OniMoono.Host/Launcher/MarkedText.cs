#nullable enable
using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace OniMoono.Host.Launcher
{
    /// What a block of formatted text is drawn as.
    internal enum BlockKind { Paragraph, Heading, Item, Quote, Code, Rule }

    /// One block: a paragraph, a heading (Level 1 to 3), a list item (its Marker, "•" or "2.", and
    /// how deep its list is), a quote, code, or a rule (no text).
    internal sealed record TextBlock(BlockKind Kind, RichString Text, int Level = 0, string Marker = "", int Indent = 0);

    /// Text with block formatting, for the mod panel and What's new: a Workshop description's BBCode
    /// (with TextMeshPro's tags, as mod.yaml descriptions have), the Workshop's change notes (its
    /// page's HTML, made BBCode first) and a Moono release's Markdown. Only what the launcher draws
    /// is kept: headings, bold, italic, underline, strikethrough, lists, quotes, code, rules and
    /// links to web pages. Pictures and videos are left out, tables and spoilers are plain text, and
    /// brackets that are no Workshop tag ("[WIP]") stay as written.
    internal sealed class MarkedText
    {
        public readonly IReadOnlyList<TextBlock> Blocks;
        /// The whole text as it is copied and read: a line per block, items after their markers.
        public readonly string Plain;
        /// Where each block's text starts in Plain, in UTF-8 bytes (as Gfx.OffsetAt counts).
        public readonly int[] Starts;

        public MarkedText(IReadOnlyList<TextBlock> blocks)
        {
            Blocks = blocks;
            Starts = new int[blocks.Count];
            var all = new StringBuilder();
            for (int i = 0; i < blocks.Count; i++)
            {
                if (i > 0) all.Append(Together(blocks[i - 1], blocks[i]) ? "\n" : "\n\n");
                if (blocks[i].Marker.Length > 0) all.Append(' ', 2 * blocks[i].Indent).Append(blocks[i].Marker).Append(' ');
                Starts[i] = Encoding.UTF8.GetByteCount(all.ToString());
                all.Append(blocks[i].Text.Plain);
            }
            Plain = all.ToString();
        }

        /// Two blocks that belong together (a list's items, a heading and its text): less space.
        public static bool Together(TextBlock above, TextBlock below) =>
            above.Kind == BlockKind.Heading || above.Kind == BlockKind.Item && below.Kind == BlockKind.Item;

        /// The first blocks, up to `length` characters of text; the last one cut with an ellipsis. No
        /// heading or rule is left at the end with nothing under it.
        public MarkedText Cut(int length)
        {
            int left = length;
            var kept = new List<TextBlock>();
            foreach (var b in Blocks)
            {
                if (b.Text.Plain.Length <= left) { kept.Add(b); left -= b.Text.Plain.Length; continue; }
                var text = b.Text.Plain[..left].TrimEnd();
                if (text.Length > 0 && char.IsHighSurrogate(text[^1])) text = text[..^1];
                if (text.Length > 0) kept.Add(b with { Text = b.Text.Cut(text.Length) });
                while (kept.Count > 0 && kept[^1].Kind is BlockKind.Heading or BlockKind.Rule) kept.RemoveAt(kept.Count - 1);
                return new MarkedText(kept);
            }
            return this;
        }

        // ----- Links -----

        /// A link's address as the browser gets it, or null when it is no web page's (only http and
        /// https open). Steam's own redirect page is taken off, so the address shown is where the
        /// link goes; a host in another script shows in its ASCII form.
        public static string? Address(string? address)
        {
            if (address == null) return null;
            address = address.Trim().Trim('"', '\'');
            if (Regex.IsMatch(address, @"^[\w-]+(\.[\w-]+)+(/|$)")) address = "https://" + address;
            for (int i = 0; ; i++)
            {
                if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp || uri.Host.Length == 0) return null;
                if (i == 0 && uri.Host == "steamcommunity.com" && uri.AbsolutePath.TrimEnd('/') == "/linkfilter"
                    && Regex.Match(uri.Query, @"^\?(?:u|url)=([^&]+)$") is { Success: true } to)
                {
                    address = Uri.UnescapeDataString(to.Groups[1].Value);
                    continue;
                }
                return uri.IdnHost == uri.Host ? uri.AbsoluteUri : new UriBuilder(uri) { Host = uri.IdnHost }.Uri.AbsoluteUri;
            }
        }

        // ----- BBCode -----

        /// The Workshop's tags that are left out, what they hold kept as text.
        static readonly HashSet<string> Dropped = new(StringComparer.Ordinal)
        {
            "table", "tr", "th", "td", "spoiler", "center", "left", "right", "color", "size", "font", "p", "c", "section", "expand", "emoticon", "sticker", "noparse", "code",
        };

        /// The Workshop's tags left out with what they hold (a picture's address, a video's id).
        static readonly HashSet<string> Media = new(StringComparer.Ordinal) { "img", "previewyoutube", "youtube", "video", "previewimg", "previewicon" };

        static readonly Regex Tag = new(@"\G\[(/?)([a-zA-Z][a-zA-Z0-9]*|\*)(?:\s*=\s*([^\]\n]*)|\s+[^\]\n]*)?\]", RegexOptions.CultureInvariant);
        static readonly Regex Bare = new(@"\Ghttps?://[^\s<>\[\]""]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// A description's or change note's text. `rich`: TextMeshPro's tags are read too (RichText).
        public static MarkedText FromBBCode(string source, bool rich = false)
        {
            source = source.Replace("\r", "");
            var b = new Builder();
            int at = 0, text = 0;
            void Flush(int to) { if (to > text) b.Add(source[text..to]); }
            while (at < source.Length)
            {
                char c = source[at];
                if (c == '[' && Tag.Match(source, at) is { Success: true } m)
                {
                    bool closing = m.Groups[1].Length > 0;
                    string name = m.Groups[2].Value.ToLowerInvariant(), value = m.Groups[3].Value;
                    int end = at + m.Length;
                    if (name is "noparse" or "code" && !closing)
                    {
                        // What it holds is text, tags too.
                        int close = source.IndexOf("[/" + name + "]", end, StringComparison.OrdinalIgnoreCase);
                        int stop = close < 0 ? source.Length : close;
                        Flush(at);
                        if (name == "code") b.Code(source[end..stop]);
                        else b.Add(source[end..stop]);
                        at = text = close < 0 ? source.Length : close + name.Length + 3;
                        continue;
                    }
                    if (Media.Contains(name))
                    {
                        Flush(at);
                        int close = closing ? -1 : source.IndexOf("[/" + name + "]", end, StringComparison.OrdinalIgnoreCase);
                        at = text = close < 0 ? end : close + name.Length + 3;
                        continue;
                    }
                    if (name == "url" && !closing && value.Length == 0)
                    {
                        // [url]address[/url]: its text is its address.
                        int close = source.IndexOf("[/url]", end, StringComparison.OrdinalIgnoreCase);
                        if (close > 0) value = source[end..close];
                    }
                    Flush(at);
                    text = at;
                    if (b.Apply(name, closing, value) || Dropped.Contains(name)) text = end;
                    if (text == end && name is "td" or "th" && closing) b.Add(" ");
                    if (text == end && name is "tr" && closing) b.Add("\n");
                    at = end;
                    continue;
                }
                if (rich && c == '<' && source.IndexOf('>', at) is var gt && gt > at && gt - at <= 128)
                {
                    Flush(at);
                    text = at;
                    if (b.ApplyRich(source[(at + 1)..gt], out var insert))
                    {
                        if (insert != null) b.Add(insert);
                        at = text = gt + 1;
                        continue;
                    }
                }
                if ((c is 'h' or 'H') && !b.InLink && Bare.Match(source, at) is { Success: true } url)
                {
                    // An address written out: a link, without the punctuation after it.
                    var written = url.Value.TrimEnd('.', ',', ';', ':', '!', '?', '\'', '*');
                    if (written.EndsWith(')') && !written.Contains('(')) written = written.TrimEnd(')');
                    if (Address(written) is { } to)
                    {
                        Flush(at);
                        b.Link = to;
                        b.Add(written);
                        b.Link = null;
                        at = text = at + written.Length;
                        continue;
                    }
                }
                at++;
            }
            Flush(source.Length);
            return b.Done();
        }

        // ----- The Workshop's page -----

        /// A change note's HTML, as Steam's changelog page has it, as the BBCode it was written in
        /// (kept on disk like that: a plain note is the same either way).
        public static string BBCodeOf(string html)
        {
            const RegexOptions O = RegexOptions.Singleline | RegexOptions.IgnoreCase;
            var t = html.Replace("\r", "").Replace("\n", "");
            t = Regex.Replace(t, @"<br\s*/?>", "\n", O);
            t = Regex.Replace(t, @"<span class=""bb_link_host"">.*?</span>", "", O);
            t = Regex.Replace(t, @"<div class=""bb_(h[123])"">(.*?)</div>", "[$1]$2[/$1]", O);
            t = Regex.Replace(t, @"<div class=""bb_code"">(.*?)</div>", "[code]$1[/code]", O);
            t = Regex.Replace(t, @"<span class=""bb_strike"">(.*?)</span>", "[strike]$1[/strike]", O);
            t = Regex.Replace(t, @"<a\s[^>]*?href=""([^""\]]*)""[^>]*>(.*?)</a>", "[url=$1]$2[/url]", O);
            t = Regex.Replace(t, @"<blockquote[^>]*>", "[quote]", O);
            t = Regex.Replace(t, @"</blockquote>", "[/quote]", O);
            t = Regex.Replace(t, @"<(/?)ul\b[^>]*>", "[$1list]", O);
            t = Regex.Replace(t, @"<(/?)ol\b[^>]*>", "[$1olist]", O);
            t = Regex.Replace(t, @"<li\b[^>]*>", "[*]", O);
            t = Regex.Replace(t, @"<hr\b[^>]*>", "[hr][/hr]", O);
            t = Regex.Replace(t, @"<(/?)([biu])>", "[$1$2]", O);
            t = Regex.Replace(t, @"</(td|th)>", " ", O);
            t = Regex.Replace(t, @"</tr>", "\n", O);
            t = Regex.Replace(t, "<[^>]+>", "", O);
            return WebUtility.HtmlDecode(t).Trim();
        }

        // ----- Markdown -----

        /// A Moono release's notes: headings ("## Fixes", "**Fixes**"), items and paragraphs, up to the
        /// build's provenance that closes them (not news).
        public static MarkedText FromMarkdown(string body)
        {
            var blocks = new List<(BlockKind Kind, int Level, int Indent, string Text)>();
            bool open = false; // the last block goes on in the next line
            foreach (var raw in body.Replace("\r", "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) { open = false; continue; }
                if (line.StartsWith("<!--", StringComparison.Ordinal)) continue;
                if (line.StartsWith("Built by GitHub Actions", StringComparison.Ordinal)) break;
                int indent = raw.Length - raw.TrimStart().Length;
                if (Regex.Match(line, @"^(#{1,6})\s+(.+)$") is { Success: true } h) { blocks.Add((BlockKind.Heading, 3, 0, h.Groups[2].Value)); open = false; }
                else if (Regex.IsMatch(line, @"^\*\*[^*]+\*\*$")) { blocks.Add((BlockKind.Heading, 3, 0, line[2..^2].Trim())); open = false; }
                else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
                {
                    blocks.Add((BlockKind.Item, 0, Math.Min(4, indent / 2), line[2..].Trim()));
                    open = true;
                }
                else if (open && (blocks[^1].Kind == BlockKind.Paragraph || indent >= 2)) blocks[^1] = blocks[^1] with { Text = blocks[^1].Text + " " + line };
                else { blocks.Add((BlockKind.Paragraph, 0, 0, line)); open = true; }
            }
            return new MarkedText(blocks.ConvertAll(b => new TextBlock(b.Kind, Markdown(b.Text), b.Level, b.Kind == BlockKind.Item ? "•" : "", b.Indent)));
        }

        /// A line of a Moono release's notes: **bold**, `code` (as written, without its marks) and
        /// [links](https://…).
        public static RichString Markdown(string line)
        {
            var b = new Builder();
            int at = 0;
            foreach (Match m in Regex.Matches(line, @"\*\*(.+?)\*\*|`([^`]+)`|\[([^\]]+)\]\(([^)\s]+)\)"))
            {
                b.Raw(line[at..m.Index]);
                at = m.Index + m.Length;
                if (m.Groups[1].Success)
                {
                    b.Apply("b", false, "");
                    b.Raw(m.Groups[1].Value.Replace("`", ""));
                    b.Apply("b", true, "");
                }
                else if (m.Groups[2].Success) b.Raw(m.Groups[2].Value);
                else
                {
                    b.Link = Address(m.Groups[4].Value);
                    b.Raw(m.Groups[3].Value);
                    b.Link = null;
                }
            }
            b.Raw(line[at..]);
            return b.Line();
        }

        // ----- Building -----

        /// The blocks as the tags come: text gathers in the open block, block tags close it.
        sealed class Builder
        {
            readonly List<TextBlock> blocks = new();
            readonly StringBuilder plain = new();
            readonly List<(int, int, RichStyle)> runs = new();
            readonly List<Rgba> colors = new();
            /// The open lists: each one's last number, or -1 for bullets.
            readonly List<int> lists = new();
            int bold, italic, underline, strike, quote, heading;
            bool noparse;
            string? item;
            public string? Link;
            public bool InLink => Link != null;

            public void Raw(string s)
            {
                if (s.Length == 0) return;
                var style = new RichStyle(bold > 0, italic > 0, colors.Count > 0 ? colors[^1] : null, underline > 0, strike > 0, Link);
                int at = plain.Length;
                plain.Append(s);
                if (runs.Count > 0 && runs[^1].Item3 == style) runs[^1] = (runs[^1].Item1, plain.Length, style);
                else runs.Add((at, plain.Length, style));
            }

            /// Text with its line breaks: an empty line starts a new paragraph; a line written as a
            /// list's ("- like this") is an item.
            public void Add(string s)
            {
                var lines = s.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    if (i > 0) Break();
                    Raw(lines[i]);
                }
            }

            void Break()
            {
                if (item != null && lists.Count == 0) { Close(); return; }
                if (plain.Length == 0) return;
                if (plain[^1] == '\n')
                {
                    if (heading == 0 && item == null) Close();
                    return;
                }
                Raw("\n");
            }

            public void Code(string s)
            {
                Close();
                s = s.Trim('\n');
                if (s.Trim().Length > 0) blocks.Add(new TextBlock(BlockKind.Code, new RichString(s, [(0, s.Length, default)])));
            }

            /// A tag's effect; false for one this doesn't know.
            public bool Apply(string name, bool closing, string value)
            {
                static void Count(ref int n, bool closing) => n = closing ? Math.Max(0, n - 1) : n + 1;
                switch (name)
                {
                    case "b": Count(ref bold, closing); return true;
                    case "i": Count(ref italic, closing); return true;
                    case "u": Count(ref underline, closing); return true;
                    case "s" or "strike": Count(ref strike, closing); return true;
                    case "url" or "dynamiclink": Link = closing ? null : Address(value); return true;
                    case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                        Close();
                        heading = closing ? 0 : Math.Min(3, name[1] - '0');
                        return true;
                    case "quote": Close(); Count(ref quote, closing); return true;
                    case "hr":
                        Close();
                        if (!closing && (blocks.Count == 0 || blocks[^1].Kind != BlockKind.Rule)) blocks.Add(new TextBlock(BlockKind.Rule, new RichString("", [(0, 0, default)])));
                        return true;
                    case "list" or "olist" or "ul" or "ol":
                        Close();
                        item = null;
                        if (!closing) lists.Add(name[0] == 'o' ? 0 : -1);
                        else if (lists.Count > 0) lists.RemoveAt(lists.Count - 1);
                        return true;
                    case "*" or "li":
                        Close();
                        item = null;
                        if (closing) return true;
                        if (lists.Count > 0 && lists[^1] >= 0) item = ++lists[^1] + ".";
                        else item = "•";
                        return true;
                    default: return false;
                }
            }

            public bool ApplyRich(string tag, out string? insert)
            {
                insert = null;
                if (noparse && !tag.Equals("/noparse", StringComparison.OrdinalIgnoreCase)) return false;
                if (tag.Equals("/noparse", StringComparison.OrdinalIgnoreCase)) { noparse = false; return true; }
                return RichText.Apply(tag, ref bold, ref italic, colors, ref noparse, out insert);
            }

            RichString Take(int from, int to)
            {
                var cut = new List<(int, int, RichStyle)>();
                foreach (var (s, e, style) in runs)
                    if (Math.Max(s, from) < Math.Min(e, to)) cut.Add((Math.Max(s, from) - from, Math.Min(e, to) - from, style));
                if (cut.Count == 0) cut.Add((0, 0, default));
                return new RichString(plain.ToString(from, to - from), cut.ToArray());
            }

            public RichString Line() => Take(0, plain.Length);

            (int From, int To) Trim(int from, int to)
            {
                while (from < to && char.IsWhiteSpace(plain[from])) from++;
                while (to > from && char.IsWhiteSpace(plain[to - 1])) to--;
                return (from, to);
            }

            /// The open block's end: its text without the space around it, if any is left.
            void Close()
            {
                var (from, to) = Trim(0, plain.Length);
                if (to > from)
                {
                    if (heading > 0) blocks.Add(new TextBlock(BlockKind.Heading, Take(from, to), heading));
                    else if (item != null) blocks.Add(new TextBlock(BlockKind.Item, Take(from, to), 0, item, Math.Clamp(lists.Count - 1, 0, 4)));
                    else if (quote > 0) blocks.Add(new TextBlock(BlockKind.Quote, Take(from, to)));
                    else Paragraph(0, to);
                    // (What follows in the same item has no marker of its own.)
                    if (item != null) item = lists.Count > 0 ? "" : null;
                }
                plain.Clear();
                runs.Clear();
            }

            /// A line's own bullet ("- ", "* ", "• " after any indent) at `at`: its indent's length and
            /// where its text starts; null for an ordinary line.
            (int Indent, int Text)? Written(int at)
            {
                int i = at, width = 0;
                while (i < plain.Length && plain[i] is ' ' or '\t') width += plain[i++] == '\t' ? 4 : 1;
                if (i + 2 >= plain.Length || plain[i] is not ('-' or '*' or '•') || plain[i + 1] != ' ') return null;
                return (width, i + 2);
            }

            /// A paragraph's lines, those written as a list's made items.
            void Paragraph(int from, int to)
            {
                int start = from;
                int listIndent = -1;
                void Rest(int end)
                {
                    var (s, e) = Trim(start, end);
                    if (e > s) blocks.Add(new TextBlock(BlockKind.Paragraph, Take(s, e)));
                }
                for (int at = from; at < to;)
                {
                    int end = at;
                    while (end < to && plain[end] != '\n') end++;
                    if (Written(at) is { } w && w.Text < end)
                    {
                        Rest(at);
                        if (listIndent < 0) listIndent = w.Indent;
                        var (s, e) = Trim(w.Text, end);
                        if (e > s) blocks.Add(new TextBlock(BlockKind.Item, Take(s, e), 0, "•", Math.Clamp((w.Indent - listIndent + 1) / 2, 0, 4)));
                        start = Math.Min(to, end + 1);
                    }
                    at = end + 1;
                }
                Rest(to);
            }

            public MarkedText Done()
            {
                Close();
                while (blocks.Count > 0 && blocks[^1].Kind == BlockKind.Rule) blocks.RemoveAt(blocks.Count - 1);
                return new MarkedText(blocks);
            }
        }
    }
}
