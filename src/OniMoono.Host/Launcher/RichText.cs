#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace OniMoono.Host.Launcher
{
    /// A run's style: bold, italic, and a color (null: the text's own); underline, strikethrough
    /// and a link's address in formatted text (MarkedText).
    internal readonly record struct RichStyle(bool Bold, bool Italic, Rgba? Color, bool Underline = false, bool Strike = false, string? Link = null)
    {
        public bool Plain => !Bold && !Italic && Color == null && !Underline && !Strike && Link == null;
    }

    /// Text with TextMeshPro's rich-text tags read: the visible text (Plain) and its styled runs
    /// (char ranges of Plain, in order, covering it). Mod titles and descriptions come with tags,
    /// as the game's Mods screen draws them through TextMeshPro (ModsScreen.BuildDisplay: a LocText
    /// with rich text on).
    internal sealed class RichString
    {
        public readonly string Plain;
        public readonly (int Start, int End, RichStyle Style)[] Runs;
        /// Any run with a style: drawn run by run, else as plain text.
        public readonly bool Styled;

        public RichString(string plain, (int, int, RichStyle)[] runs)
        {
            Plain = plain;
            Runs = runs;
            foreach (var r in runs) if (!r.Item3.Plain) Styled = true;
        }

        /// The first `length` characters, an ellipsis after them in the last one's style (Gfx.Fit's
        /// cut of Plain).
        public RichString Cut(int length, string ellipsis = "…")
        {
            length = Math.Clamp(length, 0, Plain.Length);
            var runs = new List<(int, int, RichStyle)>();
            RichStyle last = default;
            foreach (var (s, e, st) in Runs)
            {
                if (s >= length) break;
                runs.Add((s, Math.Min(e, length), st));
                last = st;
            }
            if (runs.Count > 0 && runs[^1].Item3 == last) runs[^1] = (runs[^1].Item1, length + ellipsis.Length, last);
            else runs.Add((length, length + ellipsis.Length, last));
            return new RichString(Plain[..length] + ellipsis, runs.ToArray());
        }
    }

    /// TextMeshPro's rich text, as much of it as the launcher draws: <color> (and its <#RRGGBB>
    /// shorthand), <b> and <i>; every other tag TextMeshPro knows (<size>, <u>, <sprite>, ...) is
    /// dropped, <br> is a line break, <noparse> keeps what it holds as text. What isn't a tag (an
    /// unknown name, no closing '>', a color TextMeshPro can't read) stays text, as TextMeshPro
    /// shows it. Tags nest by count (<b>) or stack (<color>); a tag left open runs to the end, a
    /// closing tag with nothing open is dropped. Names are case-insensitive.
    internal static class RichText
    {
        /// The tags TextMeshPro knows (its MarkupTag names), dropped when not drawn.
        static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
        {
            "a", "action", "align", "allcaps", "alpha", "b", "br", "color", "cspace", "font", "font-weight", "gradient", "i", "indent",
            "line-height", "line-indent", "link", "lowercase", "margin", "margin-left", "margin-right", "mark", "material", "mspace",
            "nobr", "noparse", "page", "pos", "rotate", "s", "size", "smallcaps", "space", "sprite", "strikethrough", "style", "sub", "sup",
            "u", "underline", "uppercase", "voffset", "width", "zwsp",
        };

        /// TextMeshPro's named colors.
        static readonly Dictionary<string, uint> Named = new(StringComparer.OrdinalIgnoreCase)
        {
            ["red"] = 0xFF0000, ["lightblue"] = 0xADD8E6, ["blue"] = 0x0000FF, ["grey"] = 0x808080, ["black"] = 0x000000,
            ["green"] = 0x00FF00, ["white"] = 0xFFFFFF, ["orange"] = 0xFF8000, ["purple"] = 0xA020F0, ["yellow"] = 0xFFFF00,
        };

        // Parsed texts by their source: a frame draws the same titles each time.
        static readonly Dictionary<string, RichString> cache = new();
        static readonly object cacheLock = new();

        /// The visible text of `text`: its tags gone (search, sorting, a screen reader, logs).
        public static string Strip(string text) => text.IndexOf('<') < 0 ? text : Parse(text).Plain;

        public static RichString Parse(string text)
        {
            lock (cacheLock)
                if (cache.TryGetValue(text, out var have)) return have;
            var parsed = text.IndexOf('<') < 0 ? new RichString(text, [(0, text.Length, default)]) : ParseUncached(text);
            lock (cacheLock)
            {
                if (cache.Count >= 4000) cache.Clear();
                cache[text] = parsed;
            }
            return parsed;
        }

        static RichString ParseUncached(string text)
        {
            var plain = new StringBuilder(text.Length);
            var runs = new List<(int, int, RichStyle)>();
            int bold = 0, italic = 0;
            var colors = new List<Rgba>();
            bool noparse = false;
            RichStyle Current() => new(bold > 0, italic > 0, colors.Count > 0 ? colors[^1] : null);
            void Add(string s)
            {
                if (s.Length == 0) return;
                var style = Current();
                int at = plain.Length;
                plain.Append(s);
                if (runs.Count > 0 && runs[^1].Item3 == style && runs[^1].Item2 == at) runs[^1] = (runs[^1].Item1, plain.Length, style);
                else runs.Add((at, plain.Length, style));
            }
            int i = 0;
            while (i < text.Length)
            {
                int lt = text.IndexOf('<', i);
                if (lt < 0) { Add(text[i..]); break; }
                Add(text[i..lt]);
                // TextMeshPro reads a tag up to 128 characters long.
                int gt = text.IndexOf('>', lt + 1);
                if (gt < 0 || gt - lt > 128) { Add("<"); i = lt + 1; continue; }
                string tag = text[(lt + 1)..gt];
                if (noparse)
                {
                    if (tag.Equals("/noparse", StringComparison.OrdinalIgnoreCase)) { noparse = false; i = gt + 1; }
                    else { Add("<"); i = lt + 1; }
                    continue;
                }
                if (!Apply(tag, ref bold, ref italic, colors, ref noparse, out var insert)) { Add("<"); i = lt + 1; continue; }
                if (insert != null) Add(insert);
                i = gt + 1;
            }
            if (runs.Count == 0) runs.Add((0, 0, default));
            return new RichString(plain.ToString(), runs.ToArray());
        }

        /// One tag's effect; false when it isn't one TextMeshPro reads (left as text). `insert`: the
        /// text it stands for (<br>'s line break).
        internal static bool Apply(string tag, ref int bold, ref int italic, List<Rgba> colors, ref bool noparse, out string? insert)
        {
            insert = null;
            if (tag.Length == 0) return false;
            bool closing = tag[0] == '/';
            string body = closing ? tag[1..] : tag;
            if (!closing && body.StartsWith('#'))
            {
                if (Color(body) is not { } shorthand) return false;
                colors.Add(shorthand);
                return true;
            }
            int eq = body.IndexOfAny(['=', ' ']);
            string name = eq < 0 ? body : body[..eq];
            string? value = eq >= 0 && body[eq] == '=' ? body[(eq + 1)..].Trim().Trim('"', '\'') : null;
            if (!Known.Contains(name)) return false;
            switch (name.ToLowerInvariant())
            {
                case "b":
                    if (closing) bold = Math.Max(0, bold - 1);
                    else bold++;
                    return true;
                case "i":
                    if (closing) italic = Math.Max(0, italic - 1);
                    else italic++;
                    return true;
                case "color":
                    if (closing) { if (colors.Count > 0) colors.RemoveAt(colors.Count - 1); return true; }
                    if (value == null || Color(value) is not { } c) return false;
                    colors.Add(c);
                    return true;
                case "br":
                    insert = closing ? null : "\n";
                    return true;
                case "noparse":
                    if (!closing) noparse = true;
                    return true;
                default:
                    return true;
            }
        }

        /// A color as TextMeshPro reads it: #RGB, #RGBA, #RRGGBB, #RRGGBBAA or a name.
        public static Rgba? Color(string value)
        {
            if (Named.TryGetValue(value, out var named)) return Rgba.Hex(named);
            if (value.Length is not (4 or 5 or 7 or 9) || value[0] != '#') return null;
            var digits = new int[value.Length - 1];
            for (int i = 1; i < value.Length; i++)
            {
                if (!Uri.IsHexDigit(value[i])) return null;
                digits[i - 1] = Uri.FromHex(value[i]);
            }
            float C(int hi, int lo) => (hi * 16 + lo) / 255f;
            return digits.Length switch
            {
                3 => new Rgba(C(digits[0], digits[0]), C(digits[1], digits[1]), C(digits[2], digits[2])),
                4 => new Rgba(C(digits[0], digits[0]), C(digits[1], digits[1]), C(digits[2], digits[2]), C(digits[3], digits[3])),
                6 => new Rgba(C(digits[0], digits[1]), C(digits[2], digits[3]), C(digits[4], digits[5])),
                _ => new Rgba(C(digits[0], digits[1]), C(digits[2], digits[3]), C(digits[4], digits[5]), C(digits[6], digits[7])),
            };
        }

        /// WCAG 2's relative luminance and contrast ratio.
        public static double Luminance(Rgba c)
        {
            static double L(float v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
        }

        public static double Contrast(Rgba a, Rgba b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        /// A mod's color as the launcher draws it: as given (its alpha over the window), unless it
        /// falls under 4.5:1 against a surface text sits on (the theme's own rule for its text
        /// colors: the window, the sidebar, a panel, a hovered and a selected row); then mixed
        /// toward the theme's text color just far enough to reach it, so its hue still shows.
        public static Rgba Readable(Rgba c, Theme t)
        {
            var opaque = c.A < 1 ? c.Over(t.Window) : c;
            Rgba[] surfaces = [t.Window, t.Sidebar, t.Panel, t.Hover, t.Selected];
            double Worst(Rgba x)
            {
                double worst = double.MaxValue;
                foreach (var s in surfaces) worst = Math.Min(worst, Contrast(x, s));
                return worst;
            }
            if (Worst(opaque) >= 4.5) return opaque;
            for (int step = 1; step <= 20; step++)
            {
                var mixed = UiRules.Mix(opaque, t.Text, step / 20f);
                if (Worst(mixed) >= 4.5) return mixed;
            }
            return t.Text;
        }
    }
}
