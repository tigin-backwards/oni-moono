using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using TMPro;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    // Whole texts as Unity's player lays them out: TestData/tmp-measured.tsv.gz, recorded with
    // PROBE_SCENARIO=random (UnityProbe's text groups: every tag with odd values, tags within tags,
    // and random mixes of what the game and mods write) on game build 766861. Each row is a text, its
    // settings, and what the player made of it. tools/UnityProbe/README.md says how to record it.
    public class TmpMeasuredTests : EngineTest
    {
        static readonly string[] s_Fields = { "chars", "size", "line", "origin", "advance", "baseline", "quad", "drawn", "links", "preferred" };

        static IEnumerable<string[]> Rows(string group)
        {
            using var r = new StreamReader(new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "TestData", "tmp-measured.tsv.gz")), CompressionMode.Decompress));
            while (r.ReadLine() is { } line)
                if (line.Split('\t') is var row && row[0] == group) yield return row;
        }

        [Theory]
        [InlineData("tags", 500)]      // tags within tags, and odd forms
        [InlineData("values", 200)]    // each tag with each form of value
        [InlineData("one", 300)]       // one tag around a few words, wrapped, cut and aligned
        [InlineData("common", 300)]    // mixes
        public void TextsAreLaidOutAsUnitysPlayerDoes(string group, int atLeast)
        {
            var wrong = new List<string>();
            int rows = 0;
            foreach (var row in Rows(group))
            {
                rows++;
                var t = Set(row[1], row[2].Split(','));
                var told = Tell(t);
                for (int f = 0; f < s_Fields.Length; f++)
                    if (!Same(row[3 + f], told[f]))
                    {
                        wrong.Add($"{row[1]} [{row[2]}] {s_Fields[f]}\n  player {row[3 + f]}\n  ours   {told[f]}");
                        break;
                    }
                UnityEngine.Object.DestroyImmediate(t.transform.root.gameObject);
            }
            Assert.True(rows >= atLeast, $"{rows} rows in {group}");
            Assert.True(wrong.Count == 0, $"{wrong.Count} of {rows} differ:\n" + string.Join("\n", wrong.Take(12)));
        }

        // What the game's own strings found: where a line with a minus sign breaks, an empty line in a
        // <size>, and leading spaces larger than the text after them (UnityProbe textgame).
        [Theory]
        [InlineData("<link=\"CAVIAR\">Caviar</link>: +{0} Morale, -{1}% Stress", "NotoSans-Regular,18,180,600,Normal,Overflow,Top", "0 21", 48.99f)]
        [InlineData("Dylan Timbre\\n<size=11>Principal\\n\\nBrighthall Science Academy\\n<i>Virtutem Doctrina Parat</i></size>\\n------------------\\n", "GRAYSTROKE REGULAR SDF,12,180,600,Normal,Overflow,TopLeft", "0 13 23 24 51 75", 71.33f)]
        [InlineData("\\n-Director Stern\\n<size=11>\\nThe Gravitas Facility</size>\\n------------------\\n", "GRAYSTROKE REGULAR SDF,18,420,600,Normal,Overflow,Top", "0 1 17 18 40", 79.72f)]
        public void GameStringsWithMinusSignsAndEmptyLines(string text, string setup, string starts, float height)
        {
            var t = Set(text, setup.Split(','));
            Assert.Equal(starts, string.Join(" ", t.textInfo.lineInfo.Take(t.textInfo.lineCount).Select(l => l.firstCharacterIndex)));
            Assert.Equal(height, t.preferredHeight, 0.02f);
        }

        static TextMeshProUGUI Set(string text, string[] setup)
        {
            float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
            var root = new GameObject("Measured", typeof(RectTransform));
            root.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var go = new GameObject("text", typeof(RectTransform));
            go.transform.SetParent(root.transform, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            t.font = TmpTestSupport.FindAsset<TMP_FontAsset>(setup[0]);
            t.fontSize = F(setup[1]);
            t.rectTransform.sizeDelta = new Vector2(F(setup[2]), F(setup[3]));
            t.textWrappingMode = Enum.Parse<TextWrappingModes>(setup[4]);
            t.overflowMode = Enum.Parse<TextOverflowModes>(setup[5]);
            t.alignment = Enum.Parse<TextAlignmentOptions>(setup[6]);
            foreach (var extra in setup.Skip(7))
            {
                var (name, value) = (extra.Split('=')[0], extra.Split('=')[1]);
                switch (name)
                {
                    case "auto":
                        t.enableAutoSizing = true;
                        t.fontSizeMin = F(value.Split('-')[0]);
                        t.fontSizeMax = F(value.Split('-')[1]);
                        break;
                    case "lineSpacing": t.lineSpacing = F(value); break;
                    case "characterSpacing": t.characterSpacing = F(value); break;
                    case "paragraphSpacing": t.paragraphSpacing = F(value); break;
                    case "style": t.fontStyle = (FontStyles)int.Parse(value); break;
                    case "margin":
                        var m = value.Split('/').Select(F).ToArray();
                        t.margin = new Vector4(m[0], m[1], m[2], m[3]);
                        break;
                    case "characters": t.maxVisibleCharacters = int.Parse(value); break;
                    case "words": t.maxVisibleWords = int.Parse(value); break;
                    case "alpha": t.color = new Color32(255, 255, 255, byte.Parse(value)); break;
                    default: throw new InvalidDataException(extra);
                }
            }
            t.text = text.Replace("\\n", "\n").Replace("\\r", "\r");
            t.ForceMeshUpdate();
            return t;
        }

        static string[] Tell(TMP_Text t)
        {
            static string N(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);
            var i = t.textInfo;
            var c = i.characterInfo.Take(i.characterCount).ToArray();
            string All(Func<TMP_CharacterInfo, string> of) => string.Join(" ", c.Select(of));
            return new[]
            {
                All(x => ((int)x.character).ToString("x")), All(x => N(x.pointSize)), All(x => x.lineNumber.ToString()),
                All(x => N(x.origin)), All(x => N(x.xAdvance)), All(x => N(x.baseLine)),
                All(x => x.isVisible ? $"{N(x.bottomLeft.x)},{N(x.bottomLeft.y)},{N(x.topRight.x)},{N(x.topRight.y)}" : "-"),
                All(x => x.isVisible ? ColorUtility.ToHtmlStringRGBA(x.vertex_TL.color) : "-"),
                string.Join(" ", i.linkInfo.Take(i.linkCount).Select(l => $"{l.GetLinkID()}:{l.linkTextfirstCharacterIndex}+{l.linkTextLength}")),
                N(t.preferredWidth) + " " + N(t.preferredHeight),
            };
        }

        // The same but for the last digit of its numbers.
        static bool Same(string a, string b)
        {
            if (a == b) return true;
            var x = a.Split(' ', ',');
            var y = b.Split(' ', ',');
            if (x.Length != y.Length) return false;
            for (int k = 0; k < x.Length; k++)
            {
                if (x[k] == y[k]) continue;
                if (!float.TryParse(x[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float p) || !float.TryParse(y[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float q)) return false;
                if (Math.Abs(p - q) > Math.Max(0.004f, 2e-5f * Math.Abs(p))) return false;
            }
            return true;
        }
    }
}
