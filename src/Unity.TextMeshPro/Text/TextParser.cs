using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace TMPro
{
    // Turns a text's source into parsed elements: rich-text tags applied as states, styles
    // expanded, escape sequences decoded, case conversions applied, and each character resolved
    // to a glyph of a font asset (fallbacks searched) or to a sprite, with its material.
    internal sealed class TextParser
    {
        // A tag's brackets are at most this far apart (measured on the shipped package: a link with an
        // ID of 120 characters is a tag, one of 121 is shown as text).
        const int MaxTagLength = 128;

        TMP_Text m_Text;
        ParsedText m_Out;
        TextState m_State;
        readonly List<TextState> m_ColorStack = new();
        readonly List<TextState> m_SizeStack = new();
        readonly List<(string Name, TextState State)> m_Stacks = new();
        readonly Stack<TMP_Style> m_StyleStack = new();
        // The size and offset before each open <sup> and <sub>; a closing one of either kind goes back
        // to the last (measured on the shipped package: in "<sup><sub>X</sup>Y" the "Y" stands where
        // a superscript does).
        readonly List<TextState> m_ScriptStack = new();
        int m_StyleDepth;
        int m_Bold, m_Italic, m_Underline, m_Strike, m_Superscript, m_Subscript, m_Highlight, m_SmallCaps, m_Lower, m_Upper, m_NoBreak;
        bool m_RichText, m_Escapes;
        int m_SourceBase;

        static readonly HashSet<uint> s_ReportedMissing = new();

        // The last parse had a sprite or font tag whose asset nothing provided: the shipped
        // package asks again at each layout (OnSpriteAssetRequest is raised each time), so the
        // text is parsed again at its next layout rather than kept.
        public bool MissedAsset { get; private set; }

        public void Parse(TMP_Text text, string source, ParsedText output)
        {
            m_Text = text;
            m_Out = output;
            output.Clear();
            MissedAsset = false;
            m_RichText = text.richText;
            m_Escapes = text.parseCtrlCharacters;
            m_Bold = m_Italic = m_Underline = m_Strike = m_Superscript = m_Subscript = m_Highlight = m_SmallCaps = m_Lower = m_Upper = m_NoBreak = 0;
            m_Stacks.Clear();
            m_StyleStack.Clear();
            m_StyleDepth = 0;
            m_Link = null;

            var primary = text.font;
            // A dynamic font asset gets "…" and "_" before the text's own characters, whatever
            // the overflow mode.
            if (primary != null && primary.atlasPopulationMode != AtlasPopulationMode.Static)
            {
                primary.TryGetLocalCharacter(0x2026, out _);
                primary.TryGetLocalCharacter('_', out _);
            }
            output.Materials.Add(new MaterialSlot { Material = text.fontSharedMaterial, Asset = primary });

            var s = new TextState
            {
                Font = primary,
                Color = text.color,
                UnderlineColor = text.color,
                StrikethroughColor = text.color,
                Highlight = new HighlightState(new Color32(255, 255, 0, 64), TMP_Offset.zero),
            };
            var style = text.fontStyle;
            s.Style = style & (FontStyles.Bold | FontStyles.Italic | FontStyles.Underline | FontStyles.Strikethrough | FontStyles.Superscript | FontStyles.Subscript | FontStyles.Highlight | FontStyles.LowerCase | FontStyles.UpperCase | FontStyles.SmallCaps);
            s.Weight = text.fontWeight;
            m_State = s;
            m_ColorStack.Clear();
            m_SizeStack.Clear();
            m_ScriptStack.Clear();
            if ((s.Style & FontStyles.Superscript) != 0) OpenScript(s, true);
            else if ((s.Style & FontStyles.Subscript) != 0) OpenScript(s, false);

            // The ellipsis of the Ellipsis overflow mode is resolved up front (its material
            // takes a slot whether or not the text overflows).
            if (text.overflowMode == TextOverflowModes.Ellipsis) ResolveEllipsis(s);
            if (source == null) source = "";
            // The text's default style (TMP_Text.textStyle) wraps the source.
            var textStyle = text.textStyle;
            if (textStyle != null && m_RichText && !IsNormalStyle(textStyle))
            {
                ParseRange(textStyle.styleOpeningDefinition ?? "", 0, true, 0);
                ParseRange(source, 0, false, 0);
                ParseRange(textStyle.styleClosingDefinition ?? "", source.Length, true, 0);
            }
            else ParseRange(source, 0, false, 0);
        }

        static bool IsNormalStyle(TMP_Style style) =>
            string.IsNullOrEmpty(style.styleOpeningDefinition) && string.IsNullOrEmpty(style.styleClosingDefinition);

        // Parses `s`. Inserted text (a style definition) maps every element to source index
        // `insertedAt` with no length.
        void ParseRange(string s, int insertedAt, bool inserted, int depth)
        {
            int i = 0;
            bool noParse = false;
            while (i < s.Length)
            {
                char c = s[i];
                int start = i;
                if (c == '<' && m_RichText)
                {
                    if (noParse)
                    {
                        if (MatchesClose(s, i, "noparse", out int end))
                        {
                            noParse = false;
                            i = end;
                            continue;
                        }
                    }
                    else if (TryTag(s, i, inserted ? insertedAt : i, inserted, depth, out int end))
                    {
                        if (end < 0)
                        {
                            noParse = true;
                            i = -end;
                        }
                        else i = end;
                        continue;
                    }
                }
                uint unicode = c;
                int length = 1;
                if (c == '\\' && m_Escapes && i + 1 < s.Length)
                {
                    char n = s[i + 1];
                    switch (n)
                    {
                        case 'n': unicode = 10; length = 2; break;
                        case 'r': unicode = 13; length = 2; break;
                        case 't': unicode = 9; length = 2; break;
                        case 'v': unicode = 11; length = 2; break;
                        case 'u':
                            if (i + 5 < s.Length && TryHex(s, i + 2, 4, out uint u4)) { unicode = u4; length = 6; }
                            break;
                        case 'U':
                            if (i + 9 < s.Length && TryHex(s, i + 2, 8, out uint u8)) { unicode = u8; length = 10; }
                            break;
                    }
                }
                if (length == 1 && char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    unicode = (uint)char.ConvertToUtf32(c, s[i + 1]);
                    length = 2;
                }
                AddCharacter(unicode, inserted ? insertedAt : start, inserted ? 0 : length);
                i += length;
            }
        }

        static bool TryHex(string s, int at, int digits, out uint value)
        {
            value = 0;
            for (int k = 0; k < digits; k++)
            {
                int d = HexDigit(s[at + k]);
                if (d < 0) return false;
                value = value << 4 | (uint)d;
            }
            return true;
        }

        static int HexDigit(char c) => c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1,
        };

        static bool MatchesClose(string s, int i, string name, out int end)
        {
            end = i;
            int after = i + name.Length + 2;
            if (after >= s.Length || s[i + 1] != '/' || s[after] is not ('>' or ' ' or '=')) return false;
            if (string.Compare(s, i + 2, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
            end = s.IndexOf('>', after) + 1;
            return end > 0;
        }

        // ----- Characters -----

        void AddCharacter(uint unicode, int sourceIndex, int sourceLength)
        {
            var state = m_State;
            uint shown = unicode;
            float caseScale = 1f;
            var style = state.Style;
            if ((style & FontStyles.UpperCase) != 0) shown = ToUpper(unicode);
            else if ((style & FontStyles.LowerCase) != 0) shown = ToLower(unicode);
            else if ((style & FontStyles.SmallCaps) != 0)
            {
                uint upper = ToUpper(unicode);
                if (upper != unicode)
                {
                    shown = upper;
                    caseScale = 0.8f;
                }
            }

            ref var e = ref m_Out.Add();
            e.Kind = ElementKind.Character;
            e.Unicode = shown;
            e.SourceUnicode = unicode;
            e.SourceIndex = sourceIndex;
            e.SourceLength = sourceLength;
            e.State = state;
            e.CaseScale = caseScale;

            // Line feeds and other controls need no glyph.
            if (shown == 10 || shown == 11 || shown == 0x2028 || shown == 0x2029 || shown == 3)
            {
                e.MaterialIndex = 0;
                return;
            }
            // CR is an ordinary character of its line, not visible, as wide as the text font's
            // glyph for it, or of no width when that font has none; no fallback is looked in
            // (measured on the shipped package: 7.146 in NotoSans 14 pt, 0 in GRAYSTROKE 12 pt).
            if (shown == 13)
            {
                if ((state.Font ?? m_Text.font) is { } crFont)
                {
                    e.Element = crFont.TryGetLocalCharacter(13, out var cr) ? cr : EmptyCharacter(crFont);
                    e.Asset = crFont;
                    e.MaterialIndex = MaterialFor(crFont, state, false, AtlasOf(e.Element));
                }
                return;
            }
            // A zero-width space the text's font does not have is an empty glyph of that font,
            // not a fallback's (measured on the shipped package).
            if (shown == 0x200B && (state.Font ?? m_Text.font) is { } zwFont && !zwFont.TryGetLocalCharacter(shown, out _))
            {
                e.Element = EmptyCharacter(zwFont);
                e.Asset = zwFont;
                e.MaterialIndex = MaterialFor(zwFont, state, false);
                return;
            }
            if (!ResolveGlyph(shown, state, out var character, out var asset, out bool alternate))
            {
                // A tab the fonts do not have is not replaced: it stays a tab, not visible, of
                // the text's font (measured on the shipped package: "\t" in NotoSans is
                // character 9, not visible, and one line of the font high). Its width comes from
                // the font's space.
                if (shown == 9 && (state.Font ?? m_Text.font) is { } tabFont)
                {
                    e.Element = tabFont.TryGetLocalCharacter(32, out var space) ? space : EmptyCharacter(tabFont);
                    e.Asset = tabFont;
                    e.MaterialIndex = MaterialFor(tabFont, state, false);
                    return;
                }
                // Emoji and other characters may come from the sprite assets.
                if (ResolveSpriteByUnicode(shown, ref e)) return;
                uint missing = (uint)TMP_Settings.missingGlyphCharacter;
                if (missing == 0) missing = 0x25A1;
                if (!TMP_Settings.warningsDisabled && s_ReportedMissing.Add(shown))
                    // A code point past the BMP is written \U and eight digits (\U0001F600), as
                    // the shipped package writes it.
                    Debug.LogWarning($"The character with Unicode value {(shown > 0xFFFF ? $"\\U{shown:X8}" : $"\\u{shown:X4}")} was not found in the [{state.Font?.name}] font asset or any potential fallbacks. It was replaced by Unicode character \\u{missing:X4} in text object [{m_Text.name}].", m_Text);
                if (!ResolveGlyph(missing, state, out character, out asset, out alternate))
                {
                    // Nothing to draw: the element still takes its place as an empty character.
                    e.MaterialIndex = 0;
                    return;
                }
                e.Unicode = missing;
            }
            e.Element = character;
            e.Asset = asset;
            e.AlternateTypeface = alternate;
            e.MaterialIndex = MaterialFor(asset, state, false, AtlasOf(character));
        }

        static readonly Dictionary<int, TMP_Character> s_EmptyCharacters = new();

        static TMP_Character EmptyCharacter(TMP_FontAsset font)
        {
            int id = font.GetInstanceID();
            if (!s_EmptyCharacters.TryGetValue(id, out var c))
                s_EmptyCharacters[id] = c = new TMP_Character(0x200B, font, new UnityEngine.TextCore.Glyph(0, new UnityEngine.TextCore.GlyphMetrics(0f, 0f, 0f, 0f, 0f), new UnityEngine.TextCore.GlyphRect(0, 0, 0, 0)));
            return c;
        }

        void ResolveEllipsis(TextState state)
        {
            ref var e = ref m_Out.Ellipsis;
            e = default;
            e.CaseScale = 1f;
            e.Kind = ElementKind.Character;
            e.Unicode = e.SourceUnicode = 0x2026;
            e.State = state;
            // In a style the text's font has no typeface for, the ellipsis comes from the first
            // typeface for that style among the fonts a missing character is looked for in
            // (measured on the shipped package: "The ellipsis glyph in Bold and Italic texts").
            var primary = state.Font ?? m_Text.font;
            if (primary != null && NeedsTypeface(state) && TypefaceFor(primary, state) == null
                && FindStyledEllipsis(primary, state, out var styled, out var styledFont))
            {
                e.Element = styled;
                e.Asset = styledFont;
                e.AlternateTypeface = true;
                e.MaterialIndex = MaterialFor(styledFont, state, false, AtlasOf(styled));
                return;
            }
            if (!ResolveGlyph(0x2026, state, out var character, out var asset, out bool alternate)) return;
            e.Element = character;
            e.Asset = asset;
            e.AlternateTypeface = alternate;
            e.MaterialIndex = MaterialFor(asset, state, false, AtlasOf(character));
        }

        // Whether the state's style asks for a typeface of a font's weight table.
        static bool NeedsTypeface(TextState state) =>
            (state.Style & (FontStyles.Bold | FontStyles.Italic)) != 0 || state.Weight != FontWeight.Regular;

        // The typeface of a font's weight table for the state's style (null: none).
        static TMP_FontAsset TypefaceFor(TMP_FontAsset font, TextState state)
        {
            bool bold = (state.Style & FontStyles.Bold) != 0;
            bool italic = (state.Style & FontStyles.Italic) != 0;
            int weight = bold ? 7 : (int)state.Weight / 100;
            var weights = font.fontWeightTable;
            if (weights == null || weight < 0 || weight >= weights.Length) return null;
            return italic ? weights[weight].italicTypeface : weights[weight].regularTypeface;
        }

        // The ellipsis of the first typeface for the state's style in the primary font's
        // fallbacks (depth-first), the global fallbacks and the default font asset.
        static bool FindStyledEllipsis(TMP_FontAsset primary, TextState state, out TMP_Character character, out TMP_FontAsset typeface)
        {
            character = null;
            typeface = null;
            var visited = new HashSet<int> { primary.GetInstanceID() };
            if (StyledEllipsisIn(primary.fallbackFontAssetTable, state, visited, out character, out typeface)) return true;
            var global = TMP_Settings.fallbackFontAssets;
            if (global != null && StyledEllipsisIn(global, state, visited, out character, out typeface)) return true;
            var fallback = TMP_Settings.defaultFontAsset;
            return fallback != null && StyledEllipsisIn(new List<TMP_FontAsset> { fallback }, state, visited, out character, out typeface);
        }

        static bool StyledEllipsisIn(List<TMP_FontAsset> fonts, TextState state, HashSet<int> visited, out TMP_Character character, out TMP_FontAsset typeface)
        {
            character = null;
            typeface = null;
            if (fonts == null) return false;
            foreach (var f in fonts)
            {
                if (f == null || !visited.Add(f.GetInstanceID())) continue;
                typeface = TypefaceFor(f, state);
                if (typeface != null && typeface.TryGetLocalCharacter(0x2026, out character)) return true;
                if (StyledEllipsisIn(f.fallbackFontAssetTable, state, visited, out character, out typeface)) return true;
            }
            return false;
        }

        static uint ToUpper(uint u) => u < 0x10000 ? char.ToUpperInvariant((char)u) : u;

        static uint ToLower(uint u) => u < 0x10000 ? char.ToLowerInvariant((char)u) : u;

        // The glyph of a character in the state's font (or its bold/italic typeface), its
        // fallbacks depth-first, the global fallbacks and the default font asset.
        bool ResolveGlyph(uint unicode, TextState state, out TMP_TextElement character, out TMP_Asset asset, out bool alternate)
        {
            character = null;
            asset = null;
            alternate = false;
            var primary = state.Font ?? m_Text.font;
            if (primary == null) return false;
            var font = primary;
            bool bold = (state.Style & FontStyles.Bold) != 0;
            bool italic = (state.Style & FontStyles.Italic) != 0;
            int weight = bold ? 7 : (int)state.Weight / 100;
            var weights = primary.fontWeightTable;
            if (weights != null && weight >= 0 && weight < weights.Length && (bold || italic || state.Weight != FontWeight.Regular))
            {
                var pair = weights[weight];
                var typeface = italic ? pair.italicTypeface : pair.regularTypeface;
                if (typeface != null)
                {
                    font = typeface;
                    alternate = true;
                }
            }
            if (font.TryGetLocalCharacter(unicode, out var found))
            {
                character = found;
                asset = font;
                return true;
            }
            alternate = false;
            var visited = new HashSet<int> { font.GetInstanceID() };
            if (font != primary && primary.TryGetLocalCharacter(unicode, out found) && visited.Add(primary.GetInstanceID()))
            {
                character = found;
                asset = primary;
                return true;
            }
            if (SearchFallbacks(primary, unicode, visited, out found, out var owner)
                || (font != primary && SearchFallbacks(font, unicode, visited, out found, out owner)))
            {
                character = found;
                asset = owner;
                return true;
            }
            var global = TMP_Settings.fallbackFontAssets;
            if (global != null)
                foreach (var f in global)
                {
                    if (f == null || !visited.Add(f.GetInstanceID())) continue;
                    if (f.TryGetLocalCharacter(unicode, out found) || SearchFallbacks(f, unicode, visited, out found, out _))
                    {
                        character = found;
                        asset = found.textAsset ?? f;
                        return true;
                    }
                }
            var fallback = TMP_Settings.defaultFontAsset;
            if (fallback != null && visited.Add(fallback.GetInstanceID()))
            {
                if (fallback.TryGetLocalCharacter(unicode, out found) || SearchFallbacks(fallback, unicode, visited, out found, out _))
                {
                    character = found;
                    asset = found.textAsset ?? fallback;
                    return true;
                }
            }
            return false;
        }

        static bool SearchFallbacks(TMP_FontAsset font, uint unicode, HashSet<int> visited, out TMP_Character character, out TMP_FontAsset owner)
        {
            character = null;
            owner = null;
            var list = font.fallbackFontAssetTable;
            if (list == null) return false;
            foreach (var f in list)
            {
                if (f == null || !visited.Add(f.GetInstanceID())) continue;
                if (f.TryGetLocalCharacter(unicode, out character))
                {
                    owner = f;
                    return true;
                }
                if (SearchFallbacks(f, unicode, visited, out character, out owner)) return true;
            }
            return false;
        }

        bool ResolveSpriteByUnicode(uint unicode, ref ParsedElement e)
        {
            if (!TMP_Settings.enableEmojiSupport) return false;
            var sprites = m_Text.spriteAsset ?? TMP_Settings.defaultSpriteAsset;
            var asset = TMP_SpriteAsset.SearchForSpriteByUnicode(sprites, unicode, true, out int index);
            if (asset == null && sprites != TMP_Settings.defaultSpriteAsset)
                asset = TMP_SpriteAsset.SearchForSpriteByUnicode(TMP_Settings.defaultSpriteAsset, unicode, true, out index);
            if (asset == null) return false;
            e.Kind = ElementKind.Sprite;
            e.Element = asset.spriteCharacterTable[index];
            e.Asset = asset;
            e.MaterialIndex = MaterialFor(asset, e.State, true);
            return true;
        }

        // The atlas a character's glyph is drawn from.
        static int AtlasOf(TMP_TextElement character) => character?.glyph != null ? character.glyph.atlasIndex : 0;

        int MaterialFor(TMP_Asset asset, TextState state, bool sprite, int atlas = 0)
        {
            Material material;
            if (sprite) material = asset.material;
            else if (state.Material != null && asset == state.Font) material = state.Material;
            else if (asset == m_Text.font && atlas == 0) return 0;
            else if (asset == m_Text.font) material = m_Text.fontSharedMaterial;
            else if (asset == state.Font) material = asset.material;
            // A fallback font draws with the text's material on its own atlas (match material
            // presets) or with its own material.
            else material = TMP_Settings.matchMaterialPreset ? FallbackMaterials.Get(m_Text.fontSharedMaterial, (TMP_FontAsset)asset) : asset.material;
            // A glyph in a later atlas of its font draws with that material on its atlas, in a
            // sub-mesh of its own (measured on the shipped package).
            if (atlas > 0 && asset is TMP_FontAsset font && font.atlasTextures != null && atlas < font.atlasTextures.Length && font.atlasTextures[atlas] != null)
                material = FallbackMaterials.ForAtlas(material, font.atlasTextures[atlas]);
            var slots = m_Out.Materials;
            for (int i = 0; i < slots.Count; i++)
                if (slots[i].Material == material && slots[i].Asset == asset) return i;
            slots.Add(new MaterialSlot { Material = material, Asset = asset, IsSprite = sprite, IsFallback = !sprite && asset != state.Font });
            return slots.Count - 1;
        }

        // ----- Tags -----

        // Applies the tag at `i` when it is a known rich-text tag. `end` is the index after it,
        // or minus that for <noparse>.
        bool TryTag(string s, int i, int sourceIndex, bool inserted, int depth, out int end)
        {
            end = i;
            int close = s.IndexOf('>', i + 1);
            if (close < 0 || close - i > MaxTagLength) return false;
            var tag = new TagReader(s, i + 1, close);
            if (!tag.Valid) return false;
            end = close + 1;
            int tagLength = inserted ? 0 : end - i;
            string name = tag.Name;
            bool closing = tag.Closing;
            switch (name)
            {
                case "b": return Flag(ref m_Bold, closing, FontStyles.Bold);
                case "i": return Flag(ref m_Italic, closing, FontStyles.Italic);
                case "u": return Flag(ref m_Underline, closing, FontStyles.Underline, underline: true);
                case "s": return Flag(ref m_Strike, closing, FontStyles.Strikethrough, strike: true);
                case "sup": return Script(ref m_Superscript, closing, FontStyles.Superscript);
                case "sub": return Script(ref m_Subscript, closing, FontStyles.Subscript);
                case "lowercase": return Flag(ref m_Lower, closing, FontStyles.LowerCase);
                case "uppercase": case "allcaps": return Flag(ref m_Upper, closing, FontStyles.UpperCase);
                case "smallcaps":
                    // One closing tag ends them all (measured on the shipped package).
                    if (closing) m_SmallCaps = 0;
                    return Flag(ref m_SmallCaps, closing, FontStyles.SmallCaps);
                case "mark":
                    if (closing) return Flag(ref m_Highlight, true, FontStyles.Highlight);
                    {
                        bool padded = tag.TryAttribute("padding", out var pad);
                        TMP_Offset offset = default;
                        bool valid = !padded || TryPadding(pad.Text, out offset);
                        var st = Push("mark");
                        if (tag.HasValue && TryColor(tag.Value, out var mc)) st.Highlight = new HighlightState(mc, st.Highlight.padding);
                        if (tag.TryAttribute("color", out var colorText) && TryColor(colorText.Text, out var mc2)) st.Highlight = new HighlightState(mc2, st.Highlight.padding);
                        if (padded && valid) st.Highlight = new HighlightState(st.Highlight.color, offset);
                        m_Highlight++;
                        st.Style |= FontStyles.Highlight;
                        // With a padding that is not four numbers the tag is shown, highlighted too
                        // (measured on the shipped package).
                        return valid;
                    }
                case "font-weight":
                    if (closing) return Pop("font-weight");
                    if (!TryMeasure(tag, out var weight)) return false;
                    // A weight that is none is the regular one (measured on the shipped package).
                    int w = (int)weight.Value;
                    Push("font-weight").Weight = w is >= 100 and <= 900 && w % 100 == 0 ? (FontWeight)w : FontWeight.Regular;
                    return true;
                case "color":
                    if (closing) return PopColor();
                    if (!TryColor(tag.Quoted ? tag.Value : tag.UnquotedValueToEnd, out var color) || (tag.Quoted && tag.Value.StartsWith('#'))) return false;
                    PushColor(color);
                    return true;
                case "alpha":
                {
                    // It changes the current color: the next color tag, opened or closed, ends it,
                    // and it has no closing tag. Its value has three characters, of which the last
                    // two are the alpha (measured on the shipped package).
                    if (closing || tag.Value == null || (StartsNumber(tag.Value) ? IdOf(tag) : tag.Value).Length != 3) return false;
                    string digits = tag.Quoted ? "\"" + tag.Value : tag.Value;
                    var stA = Modify();
                    stA.AlphaOverride = (byte)(HexOrF(digits[1]) << 4 | HexOrF(digits[2]));
                    stA.HasAlphaOverride = true;
                    return true;
                }
                case "font":
                    if (closing) return Pop("font");
                    {
                        var font = FindFont(tag.Value);
                        if (font == null) return false;
                        var stF = Push("font");
                        stF.Font = font;
                        stF.Material = null;
                        if (tag.TryAttribute("material", out var matName)) stF.Material = FindMaterial(matName.Text, font);
                        return true;
                    }
                case "material":
                    if (closing) return Pop("material");
                    {
                        var material = FindMaterial(tag.Value, m_State.Font ?? m_Text.font);
                        if (material == null) return false;
                        Push("material").Material = material;
                        return true;
                    }
                case "gradient":
                    if (closing) return Pop("gradient");
                    {
                        if (!MaterialReferenceManager.TryGetColorGradientPreset(TMP_TextUtilities.GetHashCode(tag.Value), out var gradient) || gradient == null)
                            gradient = Resources.Load<TMP_ColorGradient>((TMP_Settings.defaultColorGradientPresetsPath ?? "") + tag.Value);
                        if (gradient == null) return false;
                        Push("gradient").Gradient = gradient;
                        return true;
                    }
                case "size":
                    if (closing) return PopSize();
                    return PushSize(tag);
                case "cspace":
                    if (closing)
                    {
                        // The pen goes back by the tag's spacing (measured on the shipped package:
                        // "<cspace=2>é</cspace>" advances as "é", and a line that starts right after
                        // the tag starts 2 to the left).
                        for (int k = m_Out.Count - 1; k >= 0 && !m_State.CharacterSpacing.IsZero; k--)
                        {
                            if (m_Out.Elements[k].Kind > ElementKind.Sprite) continue;
                            m_Out.Elements[k].SpacingBack = m_State.CharacterSpacing;
                            break;
                        }
                        return Close("cspace");
                    }
                    { if (!TryMeasure(tag, out var m) || m.Unit == MeasureUnit.Percent) return false; Push("cspace").CharacterSpacing = m; return true; }
                case "mspace":
                    if (closing) return Close("mspace");
                    { if (!TryMeasure(tag, out var m) || m.Unit == MeasureUnit.Percent) return false; var st = Push("mspace"); st.Monospace = m; st.HalfPunctuation = tag.TryAttribute("duospace", out var duo) && duo.Text != "0"; return true; }
                case "voffset":
                    if (closing) return Close("voffset");
                    { if (!TryMeasure(tag, out var m) || m.Unit == MeasureUnit.Percent) return false; Modify().ScriptRise = m.Unit == MeasureUnit.Em ? default(Rise).Plus(m.Value, m_State) : new Rise { Pixels = m.Value }; return true; }
                case "indent":
                    if (closing) return Pop("indent");
                    {
                        if (!TryMeasure(tag, out var m)) return false;
                        Push("indent").Indent = m;
                        // An indent opened part-way along a line moves the pen to it, ahead or
                        // back; one closed leaves the pen where it is (measured on the shipped
                        // package).
                        AddInstruction(ElementKind.Indent, m, sourceIndex, tagLength);
                        return true;
                    }
                case "line-indent":
                    if (closing) return Close("line-indent");
                    {
                        if (!TryMeasure(tag, out var m)) return false;
                        Push("line-indent").LineIndent = m;
                        // It moves the pen where it opens, and every line begun by a line feed
                        // while it is open (measured on the shipped package).
                        AddInstruction(ElementKind.Space, m, sourceIndex, tagLength);
                        return true;
                    }
                case "margin":
                    if (closing) return Close("margin");
                    {
                        // <margin=10>, or its sides as attributes; not both, and no quotes round the
                        // number (measured on the shipped package).
                        Measure both = default, left = default, right = default;
                        bool value = !string.IsNullOrEmpty(tag.Value);
                        if (value && (tag.Quoted || !StartsNumber(tag.Value) || !TryMeasure(tag, out both))) return false;
                        var st = Push("margin");
                        if (value) st.MarginLeft = st.MarginRight = AtLeastZero(both);
                        else
                        {
                            if (tag.TryAttribute("left", out var l) && TryMeasure(l, out left)) st.MarginLeft = AtLeastZero(left);
                            if (tag.TryAttribute("right", out var r) && TryMeasure(r, out right)) st.MarginRight = AtLeastZero(right);
                        }
                        return true;
                    }
                case "margin-left":
                    if (closing) return false;
                    { if (!TryMeasure(tag, out var m)) return false; Push("margin-left").MarginLeft = AtLeastZero(m); return true; }
                case "margin-right":
                    if (closing) return false;
                    { if (!TryMeasure(tag, out var m)) return false; Push("margin-right").MarginRight = AtLeastZero(m); return true; }
                case "line-height":
                    if (closing) return Close("line-height");
                    {
                        if (!TryMeasure(tag, out var m)) return false;
                        var at = m_State;
                        var st = Push("line-height");
                        st.LineHeightAt = at;
                        st.LineHeight = m;
                        st.HasLineHeight = true;
                        return true;
                    }
                case "width":
                    if (closing) return Pop("width");
                    {
                        if (!TryMeasure(tag, out var m) || m.Unit == MeasureUnit.Em) return false;
                        var st = Push("width");
                        st.Width = m;
                        st.HasWidth = true;
                        return true;
                    }
                case "align":
                    if (closing) return Pop("align");
                    {
                        HorizontalAlignmentOptions a;
                        switch (tag.Value?.ToLowerInvariant())
                        {
                            case "left": a = HorizontalAlignmentOptions.Left; break;
                            case "center": a = HorizontalAlignmentOptions.Center; break;
                            case "right": a = HorizontalAlignmentOptions.Right; break;
                            case "justified": a = HorizontalAlignmentOptions.Justified; break;
                            case "flush": a = HorizontalAlignmentOptions.Flush; break;
                            default: return false;
                        }
                        Push("align").Align = a;
                        return true;
                    }
                case "rotate":
                    if (closing) return Close("rotate");
                    {
                        if (!TryMeasure(tag, out var degrees)) return false;
                        Push("rotate").Rotation = degrees.Value;
                        return true;
                    }
                case "scale":
                    // How wide characters are, in their own widths (measured on the shipped package).
                    if (closing) return Close("scale");
                    {
                        if (!TryMeasure(tag, out var wide)) return false;
                        Modify().XScale = wide.Value;
                        return true;
                    }
                case "action": return true;
                case "nobr":
                    if (closing)
                    {
                        if (m_NoBreak == 0) return true;
                        m_NoBreak--;
                        if (m_NoBreak == 0) Modify().NoBreak = false;
                        return true;
                    }
                    m_NoBreak++;
                    Modify().NoBreak = true;
                    return true;
                case "noparse":
                    if (closing) return true;
                    end = -end;
                    return true;
                case "space":
                    if (closing) return false;
                    {
                        if (!TryMeasure(tag, out var m) || m.Unit == MeasureUnit.Percent) return false;
                        AddInstruction(ElementKind.Space, m, sourceIndex, tagLength);
                        return true;
                    }
                case "pos":
                    if (closing) return true;
                    {
                        if (!TryMeasure(tag, out var m)) return false;
                        AddInstruction(ElementKind.Position, m, sourceIndex, tagLength);
                        return true;
                    }
                case "page":
                    if (closing) return false;
                    AddInstruction(ElementKind.PageBreak, default, sourceIndex, tagLength);
                    return true;
                // These end one character after their names: the rest of a longer tag is text (measured
                // on the shipped package: "<br />" is a line feed and "/>").
                case "br": return Inserted(10, closing, i, sourceIndex, inserted, name, out end);
                case "cr": return Inserted(13, closing, i, sourceIndex, inserted, name, out end);
                case "zwsp": return Inserted(0x200B, closing, i, sourceIndex, inserted, name, out end);
                case "zwj": return Inserted(0x200D, closing, i, sourceIndex, inserted, name, out end);
                case "nbsp": return Inserted(0xA0, closing, i, sourceIndex, inserted, name, out end);
                case "shy": return Inserted(0xAD, closing, i, sourceIndex, inserted, name, out end);
                case "sprite":
                    if (closing) return false;
                    return AddSprite(tag, sourceIndex, tagLength);
                case "link":
                    if (closing)
                    {
                        CloseLink();
                        return true;
                    }
                    {
                        // A link opened in another replaces it. An unquoted ID goes to the tag's end, a
                        // number's without what follows it (measured on the shipped package).
                        string id = tag.Value == null ? "" : IdOf(tag);
                        m_Link = new LinkRecord { Id = id, IdSourceIndex = inserted ? sourceIndex : i + 1 + tag.ValueStart, IdLength = inserted ? 0 : id.Length, Start = m_Out.Count };
                        return true;
                    }
                case "style":
                    if (closing)
                    {
                        end = i + name.Length + 3;
                        if (m_StyleStack.Count == 0) return true;
                        var popped = m_StyleStack.Pop();
                        if (!string.IsNullOrEmpty(popped.styleClosingDefinition) && depth < 8)
                            ParseRange(popped.styleClosingDefinition, sourceIndex, true, depth + 1);
                        return true;
                    }
                    {
                        var sheet = m_Text.styleSheet ?? TMP_StyleSheet.instance;
                        var style = sheet?.GetStyle(tag.Value);
                        if (style == null && sheet != TMP_StyleSheet.instance) style = TMP_StyleSheet.instance?.GetStyle(tag.Value);
                        if (style == null) return false;
                        m_StyleStack.Push(style);
                        if (!string.IsNullOrEmpty(style.styleOpeningDefinition) && depth < 8)
                            ParseRange(style.styleOpeningDefinition, sourceIndex, true, depth + 1);
                        return true;
                    }
            }
            // Shorthand color: <#RRGGBB>.
            if (s[i + 1] == '#' && TryColor(s.Substring(i + 1, close - i - 1), out var shorthand))
            {
                PushColor(shorthand);
                return true;
            }
            end = i;
            return false;
        }

        LinkRecord m_Link;

        // A link is one once it is closed (measured on the shipped package: one that is not, at the
        // text's end or where the text is cut, is no link).
        void CloseLink()
        {
            if (m_Link == null) return;
            m_Link.End = m_Out.Count;
            m_Out.Links.Add(m_Link);
            m_Link = null;
        }

        // A quoted value, or one that goes to the tag's end, less quotes in it; a number without what
        // follows it.
        static string IdOf(in TagReader tag)
        {
            if (tag.Quoted) return tag.Value;
            string value = tag.UnquotedValueToEnd;
            if (!StartsNumber(value)) return value.Replace("\"", "");
            int n = 1;
            while (n < value.Length && value[n] is not (' ' or '%' or 'p' or 'e')) n++;
            return value.Substring(0, n);
        }

        bool Inserted(uint unicode, bool closing, int at, int sourceIndex, bool inserted, string name, out int end)
        {
            end = at;
            if (closing) return false;
            end = at + name.Length + 2;
            AddCharacter(unicode, sourceIndex, inserted ? 0 : end - at);
            return true;
        }

        void AddInstruction(ElementKind kind, Measure amount, int sourceIndex, int sourceLength)
        {
            ref var e = ref m_Out.Add();
            e.Kind = kind;
            e.SourceIndex = sourceIndex;
            e.SourceLength = sourceLength;
            e.State = m_State;
            e.Amount = amount;
            e.MaterialIndex = 0;
        }

        bool AddSprite(TagReader tag, int sourceIndex, int sourceLength)
        {
            var defaultSprites = m_Text.spriteAsset ?? TMP_Settings.defaultSpriteAsset;
            TMP_SpriteAsset asset = null;
            int index = -1;
            // An unquoted name runs to the tag's end (measured: <sprite=a index=0> names "a
            // index=0").
            bool numbered = !tag.Quoted && tag.HasValue && StartsNumber(tag.Value);
            string assetName = tag.HasValue && !numbered ? tag.UnquotedValueToEnd ?? tag.Value : null;
            if (assetName != null)
            {
                asset = FindSpriteAsset(assetName);
                if (asset == null) return false;
            }
            else asset = defaultSprites;
            if (asset == null) return false;
            if (numbered && TryMeasure(tag, out var number)) index = number.Unit == MeasureUnit.Percent ? -1 : (int)number.Value;
            if (tag.TryAttribute("index", out var indexText) && int.TryParse(indexText.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)) index = idx;
            if (tag.TryAttribute("name", out var spriteName))
            {
                var found = TMP_SpriteAsset.SearchForSpriteByName(asset, spriteName.Text, true, out index);
                if (found != null) asset = found;
                // In an asset the tag names, a name it lacks gives sprite 0; in the default
                // sprite asset the tag stays as text (measured).
                else if (assetName != null) index = 0;
                else return false;
            }
            if (index < 0 || index >= asset.spriteCharacterTable.Count) return false;
            ref var e = ref m_Out.Add();
            e.Kind = ElementKind.Sprite;
            // The same character whichever sprite (measured on the shipped package).
            e.Unicode = 0xE000;
            e.SourceUnicode = e.Unicode;
            e.SourceIndex = sourceIndex;
            e.SourceLength = sourceLength;
            e.State = m_State;
            e.Element = asset.spriteCharacterTable[index];
            e.Asset = asset;
            e.MaterialIndex = MaterialFor(asset, m_State, true);
            if (tag.TryAttribute("tint", out var tint)) e.SpriteTint = tint.Text == "1";
            if (tag.TryAttribute("color", out var colorText) && TryColor(colorText.Text, out var c))
            {
                e.HasSpriteColor = true;
                e.SpriteColor = c;
            }
            return true;
        }

        // A <font="NAME"> tag's asset: "default" is the text's font; otherwise the font
        // MaterialReferenceManager holds under GetHashCode(NAME), whatever case NAME is in. A font
        // that is not registered is not found by its name (measured: not even the text's own).
        // Then TMP_Text.OnFontAssetRequest is raised, and then the font is looked for under the
        // Resources path for font assets, where the game's one font tag finds Bangers SDF; what
        // either finds is registered under that hash (measured).
        TMP_FontAsset FindFont(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (name.Equals("default", StringComparison.OrdinalIgnoreCase)) return m_Text.font;
            int hash = TMP_TextUtilities.GetHashCode(name);
            if (MaterialReferenceManager.TryGetFontAsset(hash, out var font) && font != null) return font;
            font = TMP_Text.RequestFontAsset(hash, name);
            if (font == null) font = FromResources<TMP_FontAsset>(s_FontMisses, hash, (TMP_Settings.defaultFontAssetPath ?? DefaultFontPath) + name);
            if (font != null) MaterialReferenceManager.AddRequestedFont(hash, font);
            else MissedAsset = true;
            return font;
        }

        const string DefaultFontPath = "Fonts & Materials/";

        // Names (by hash) that Resources does not hold, so that a tag naming one does not search
        // the resources again at every layout.
        static readonly HashSet<int> s_FontMisses = new();
        static readonly HashSet<int> s_SpriteMisses = new();
        static readonly HashSet<int> s_MaterialMisses = new();

        static T FromResources<T>(HashSet<int> misses, int hash, string path) where T : UnityEngine.Object
        {
            if (misses.Contains(hash)) return null;
            var asset = Resources.Load<T>(path);
            if (asset == null) misses.Add(hash);
            return asset;
        }

        // A material named in a tag: the registry's under the name's hash, the font's own by name,
        // or the one under the Resources path for font materials, which is then registered under
        // that hash (measured: "Bangers SDF - Drop Shadow").
        static Material FindMaterial(string name, TMP_FontAsset font)
        {
            if (string.IsNullOrEmpty(name)) return null;
            int hash = TMP_TextUtilities.GetHashCode(name);
            if (MaterialReferenceManager.TryGetMaterial(hash, out var material) && material != null) return material;
            if (font != null && font.material != null && font.material.name == name) return font.material;
            material = FromResources<Material>(s_MaterialMisses, hash, (TMP_Settings.defaultFontAssetPath ?? DefaultFontPath) + name);
            if (material != null) MaterialReferenceManager.AddFontMaterial(hash, material);
            return material;
        }

        // A <sprite="NAME"> tag's asset: the one MaterialReferenceManager holds under
        // GetHashCode(NAME). Not the text's own sprite asset or any other loaded one by its name
        // (measured). Then TMP_Text.OnSpriteAssetRequest is raised (its last handler's result
        // counts), and then the asset is looked for under the Resources path for sprite assets,
        // where the game's tags find oni_sprite_assets; what either finds is registered under
        // that hash. With neither, the event is raised again at the next layout (measured).
        TMP_SpriteAsset FindSpriteAsset(string name)
        {
            int hash = TMP_TextUtilities.GetHashCode(name);
            if (MaterialReferenceManager.TryGetSpriteAsset(hash, out var asset) && asset != null) return asset;
            asset = TMP_Text.RequestSpriteAsset(hash, name);
            if (asset == null) asset = FromResources<TMP_SpriteAsset>(s_SpriteMisses, hash, (TMP_Settings.defaultSpriteAssetPath ?? "") + name);
            if (asset != null) MaterialReferenceManager.AddSpriteAsset(hash, asset);
            else MissedAsset = true;
            return asset;
        }

        // ----- State changes -----

        // A copy of the current state that becomes current.
        TextState Modify()
        {
            m_State = m_State.Clone();
            return m_State;
        }

        TextState Push(string name)
        {
            m_Stacks.Add((name, m_State));
            return Modify();
        }

        // Restores the property of the latest tag of this name to its value before that tag;
        // other properties keep their current values (tags may close out of order).
        bool Pop(string name)
        {
            for (int k = m_Stacks.Count - 1; k >= 0; k--)
            {
                if (m_Stacks[k].Name != name) continue;
                var saved = m_Stacks[k].State;
                m_Stacks.RemoveAt(k);
                CopyProperty(name, saved, Modify());
                return true;
            }
            return true;
        }

        static void CopyProperty(string name, TextState from, TextState to)
        {
            switch (name)
            {
                case "mark": to.Highlight = from.Highlight; break;
                case "font-weight": to.Weight = from.Weight; break;
                case "font": to.Font = from.Font; to.Material = from.Material; break;
                case "material": to.Material = from.Material; break;
                case "gradient": to.Gradient = from.Gradient; break;
                case "cspace": to.CharacterSpacing = from.CharacterSpacing; break;
                case "mspace": to.Monospace = from.Monospace; to.HalfPunctuation = from.HalfPunctuation; break;
                case "voffset": to.ScriptRise = from.ScriptRise; break;
                case "indent": to.Indent = from.Indent; break;
                case "line-indent": to.LineIndent = from.LineIndent; break;
                case "margin": to.MarginLeft = from.MarginLeft; to.MarginRight = from.MarginRight; break;
                case "margin-left": to.MarginLeft = from.MarginLeft; break;
                case "margin-right": to.MarginRight = from.MarginRight; break;
                case "line-height": to.LineHeight = from.LineHeight; to.LineHeightAt = from.LineHeightAt; to.HasLineHeight = from.HasLineHeight; break;
                case "width": to.Width = from.Width; to.HasWidth = from.HasWidth; break;
                case "align": to.Align = from.Align; break;
                case "rotate": to.Rotation = from.Rotation; break;
                case "scale": to.XScale = from.XScale; break;
            }
        }

        bool Flag(ref int counter, bool closing, FontStyles flag, bool underline = false, bool strike = false)
        {
            if (closing)
            {
                if (counter > 0) counter--;
                // The text's own style keeps the flag on.
                if (counter == 0 && (m_Text.fontStyle & flag) == 0) Modify().Style &= ~flag;
                if (flag == FontStyles.Highlight) Pop("mark");
                return true;
            }
            counter++;
            var s = Modify();
            s.Style |= flag;
            if (underline) s.UnderlineColor = s.Color;
            if (strike) s.StrikethroughColor = s.Color;
            return true;
        }

        bool Script(ref int counter, bool closing, FontStyles flag)
        {
            if (!closing)
            {
                m_ScriptStack.Add(m_State);
                Flag(ref counter, false, flag);
                OpenScript(m_State, flag == FontStyles.Superscript);
                return true;
            }
            bool open = counter > 0;
            Flag(ref counter, true, flag);
            if (!open || m_ScriptStack.Count == 0) return true;
            var before = m_ScriptStack[^1];
            m_ScriptStack.RemoveAt(m_ScriptStack.Count - 1);
            var st = Modify();
            st.Script = before.Script;
            st.ScriptRise = before.ScriptRise;
            return true;
        }

        // A superscript's or subscript's size and offset are the text's own font's, whatever font its
        // glyphs come from; one in another is smaller again and offset from it. The offset is of the
        // size open at the tag, at its reduced size (measured on the shipped package, with CJK
        // fallbacks, and UnityProbe suptext: NotoSans 14 pt, superscriptOffset 25.625 and size 0.5 of
        // a 24 pt face, raise the baseline 7.47 = 25.625 x 7 / 24; subscriptOffset -2.40 lowers it
        // 0.70; a <size=150%> inside a <sup> stays at its height).
        void OpenScript(TextState s, bool super)
        {
            var font = s.Font ?? m_Text.font;
            if (font == null) return;
            var face = font.faceInfo;
            float size = super ? face.superscriptSize : face.subscriptSize;
            if (size > 0f) s.Script *= size;
            float rise = (super ? face.superscriptOffset : face.subscriptOffset) * (s.Script / face.pointSize * face.scale);
            s.ScriptRise = s.ScriptRise.Plus(rise, s);
        }

        // A closing tag that ends every open one of its kind, back to none (measured on the shipped
        // package: in "<voffset=5>A<voffset=-5>B</voffset>C" the "C" is not raised).
        bool Close(string name)
        {
            for (int k = m_Stacks.Count - 1; k >= 0; k--)
                if (m_Stacks[k].Name == name) m_Stacks.RemoveAt(k);
            CopyProperty(name, s_Plain, Modify());
            return true;
        }

        static readonly TextState s_Plain = new();

        void PushColor(Color32 color)
        {
            m_ColorStack.Add(m_State);
            var st = Modify();
            st.Color = color;
            st.ColorFromTag = true;
            st.HasAlphaOverride = false;
        }

        bool PopColor()
        {
            var st = Modify();
            st.HasAlphaOverride = false;
            if (m_ColorStack.Count == 0) return true;
            var previous = m_ColorStack[^1];
            m_ColorStack.RemoveAt(m_ColorStack.Count - 1);
            st.Color = previous.Color;
            st.ColorFromTag = previous.ColorFromTag;
            return true;
        }

        // Every size is of the text's own, whatever size is open (measured on the shipped package: a
        // <size=50%> in another is as large).
        bool PushSize(in TagReader tag)
        {
            if (!TryMeasure(tag, out var m)) return false;
            float scale = 0f, offset = 0f;
            if (m.Unit == MeasureUnit.Percent) scale = m.Value / 100f;
            else if (m.Unit == MeasureUnit.Em) scale = m.Value;
            else
            {
                offset = m.Value;
                if (!tag.Quoted && tag.Value.TrimStart() is ['+' or '-', ..]) scale = 1f;
            }
            m_SizeStack.Add(m_State);
            var st = Modify();
            st.SizeScale = scale;
            st.SizeOffset = offset;
            return true;
        }

        bool PopSize()
        {
            if (m_SizeStack.Count == 0) return true;
            var previous = m_SizeStack[^1];
            m_SizeStack.RemoveAt(m_SizeStack.Count - 1);
            var st = Modify();
            st.SizeScale = previous.SizeScale;
            st.SizeOffset = previous.SizeOffset;
            return true;
        }

        // ----- Values -----

        static bool StartsNumber(string s) => s.Length > 0 && s[0] is (>= '0' and <= '9') or '+' or '-' or '.';

        static Measure AtLeastZero(Measure m) => m.Value < 0f ? default : m;

        static bool TryMeasure((string Text, bool Quoted) attribute, out Measure measure)
        {
            if (!TryMeasure(attribute.Text, out measure)) return false;
            if (attribute.Quoted) measure = new Measure(measure.Value, MeasureUnit.Pixels);
            return true;
        }

        // A quoted number has no unit (measured on the shipped package: <size="150%"> is 150 high).
        static bool TryMeasure(in TagReader tag, out Measure measure)
        {
            measure = default;
            if (tag.Quoted && tag.Value.Length == 0) return true;
            if (!TryMeasure(tag.Quoted ? tag.Value : tag.UnquotedValueToEnd, out measure)) return false;
            if (tag.Quoted) measure = new Measure(measure.Value, MeasureUnit.Pixels);
            return true;
        }

        // The first number in the value, and the unit right after it: "%", "em" (its "e" is enough,
        // a capital one is none) or pixels. A value without a number is 0; only an empty one is none (measured on the
        // shipped package, UnityProbe texttags).
        static bool TryMeasure(string s, out Measure measure)
        {
            measure = default;
            if (string.IsNullOrEmpty(s)) return false;
            int from = 0;
            while (from < s.Length && !char.IsAsciiDigit(s[from])) from++;
            if (from == s.Length) return true;
            int to = from;
            while (to < s.Length && (char.IsAsciiDigit(s[to]) || s[to] == '.')) to++;
            int second = s.IndexOf('.', from, to - from);
            if (second >= 0 && (second = s.IndexOf('.', second + 1, to - second - 1)) >= 0) to = second;
            if (from > 0 && s[from - 1] == '.') from--;
            if (!float.TryParse(s.AsSpan(from, to - from), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) return true;
            if (from > 0 && s[from - 1] == '-') v = -v;
            var unit = to == s.Length ? MeasureUnit.Pixels : s[to] switch { '%' => MeasureUnit.Percent, 'e' => MeasureUnit.Em, _ => MeasureUnit.Pixels };
            measure = new Measure(v, unit);
            return true;
        }

        static bool TryPadding(string s, out TMP_Offset offset)
        {
            offset = default;
            var parts = s.Split(',');
            var values = new float[4];
            if (parts.Length != 4) return false;
            for (int k = 0; k < parts.Length; k++)
            {
                if (!TryMeasure(parts[k], out var m)) return false;
                values[k] = m.Value;
            }
            offset = new TMP_Offset(values[0], values[1], values[2], values[3]);
            return true;
        }

        // A character that is no hexadecimal digit counts as F (measured on the shipped package:
        // <#red> is #FED).
        static int HexOrF(char c) => HexDigit(c) is var d && d < 0 ? 15 : d;

        // Named colors and #RGB, #RGBA, #RRGGBB, #RRGGBBAA.
        internal static bool TryColor(string s, out Color32 color)
        {
            color = default;
            if (string.IsNullOrEmpty(s)) return false;
            if (s[0] == '#')
            {
                int n = s.Length - 1;
                if (n is not (3 or 4 or 6 or 8)) return false;
                var d = new int[n];
                for (int k = 0; k < n; k++) d[k] = HexOrF(s[k + 1]);
                switch (n)
                {
                    case 3: color = new Color32((byte)(d[0] * 17), (byte)(d[1] * 17), (byte)(d[2] * 17), 255); return true;
                    case 4: color = new Color32((byte)(d[0] * 17), (byte)(d[1] * 17), (byte)(d[2] * 17), (byte)(d[3] * 17)); return true;
                    case 6: color = new Color32((byte)(d[0] << 4 | d[1]), (byte)(d[2] << 4 | d[3]), (byte)(d[4] << 4 | d[5]), 255); return true;
                    case 8: color = new Color32((byte)(d[0] << 4 | d[1]), (byte)(d[2] << 4 | d[3]), (byte)(d[4] << 4 | d[5]), (byte)(d[6] << 4 | d[7])); return true;
                    default: return false;
                }
            }
            switch (s.ToLowerInvariant())
            {
                case "red": color = new Color32(255, 0, 0, 255); return true;
                case "lightblue": color = new Color32(173, 216, 230, 255); return true;
                case "blue": color = new Color32(0, 0, 255, 255); return true;
                case "grey": color = new Color32(128, 128, 128, 255); return true;
                case "black": color = new Color32(0, 0, 0, 255); return true;
                case "green": color = new Color32(0, 255, 0, 255); return true;
                case "white": color = new Color32(255, 255, 255, 255); return true;
                case "orange": color = new Color32(255, 128, 0, 255); return true;
                case "purple": color = new Color32(160, 32, 240, 255); return true;
                case "yellow": color = new Color32(255, 235, 4, 255); return true;
            }
            return false;
        }

        // A tag's name, its value (after '=') and its attributes (name=value pairs).
        readonly struct TagReader
        {
            public readonly bool Valid;
            public readonly bool Closing;
            public readonly string Name;
            public readonly string RawName;
            public readonly string Value;
            public readonly int ValueStart;
            public readonly int ValueLength;
            // An unquoted value with everything after it to the tag's end ("a index=0" in
            // <sprite=a index=0>); null for a quoted one.
            public readonly string UnquotedValueToEnd;
            readonly List<(string, string, bool)> m_Attributes;

            public readonly bool Quoted;

            public bool HasValue => Value != null;

            public TagReader(string s, int from, int to)
            {
                this = default;
                int i = from;
                if (i < to && s[i] == '/')
                {
                    Closing = true;
                    i++;
                }
                int nameStart = i;
                while (i < to && s[i] != '=' && s[i] != ' ' && s[i] != '\t') i++;
                if (i == nameStart) return;
                RawName = s.Substring(nameStart, i - nameStart);
                Name = RawName.ToLowerInvariant();
                if (i < to && s[i] == '=')
                {
                    i++;
                    Quoted = i < to && s[i] == '"';
                    ReadValue(s, ref i, to, out Value, out ValueStart, out ValueLength);
                    if (!Quoted) UnquotedValueToEnd = s.Substring(ValueStart, to - ValueStart);
                    ValueStart -= from;
                }
                m_Attributes = null;
                while (i < to)
                {
                    while (i < to && (s[i] == ' ' || s[i] == '\t')) i++;
                    if (i >= to) break;
                    int a = i;
                    while (i < to && s[i] != '=' && s[i] != ' ') i++;
                    var attr = s.Substring(a, i - a).ToLowerInvariant();
                    string value = "";
                    bool valueQuoted = false;
                    if (i < to && s[i] == '=')
                    {
                        i++;
                        valueQuoted = i < to && s[i] == '"';
                        ReadValue(s, ref i, to, out value, out _, out _);
                    }
                    (m_Attributes ??= new List<(string, string, bool)>()).Add((attr, value, valueQuoted));
                }
                if (Closing && Value != null) return;
                Valid = true;
            }

            // A value in double quotes, which may lack the closing one, or one up to a space. A tag
            // ends at its first ">", in quotes too (measured on the shipped package).
            static void ReadValue(string s, ref int i, int to, out string value, out int start, out int length)
            {
                int quote = i < to && s[i] == '"' ? 1 : 0;
                start = i + quote;
                int end = start;
                while (end < to && s[end] != (quote > 0 ? '"' : ' ')) end++;
                length = end - start;
                value = s.Substring(start, length);
                i = end < to ? end + quote : to;
            }

            public bool TryAttribute(string name, out (string Text, bool Quoted) value)
            {
                value = default;
                if (m_Attributes == null) return false;
                foreach (var (n, v, quoted) in m_Attributes)
                    if (n == name)
                    {
                        value = (v, quoted);
                        return true;
                    }
                return false;
            }
        }
    }
}
