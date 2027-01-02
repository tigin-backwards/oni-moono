using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SemanticsProbe;
using TMPro;
using Xunit;

namespace OniMoono.Tests
{
    // UnityProbe's random UI (RandomUi.cs) as Unity's player lays it out: TestData/ui-measured.tsv.gz,
    // recorded with PROBE_RANDOM_ONLY on game build 766861 (tools/UnityProbe/README.md).
    public class UiMeasuredTests : EngineTest
    {
        [Theory]
        [InlineData("panels", 600)]  // layout groups, fitters, texts and pictures in each other, then changed
        [InlineData("grids", 96)]    // grids of fixed columns or rows, 0 to 13 children
        [InlineData("driven", 140)]  // a layout's child whose rect is set from code
        [InlineData("sizes", 300)]   // a label's font size through auto-size going on and off
        [InlineData("breaks", 80)]   // whether a line may break, for every pair of 80 characters
        public void TheUiIsLaidOutAsUnitysPlayerDoes(string group, int rows)
        {
            TmpTestSupport.LoadGameData();
            TmpTestSupport.FindAsset<TMP_FontAsset>("NotoSans-Regular");
            TmpTestSupport.FindAsset<TMP_FontAsset>("NotoSansCJKsc-Regular");
            var call = RandomCalls.LayoutCalls().First(c => c.Name == group).Call;
            var wrong = new List<string>();
            int seen = 0;
            foreach (var (seed, player) in Rows(group))
            {
                seen++;
                string ours = call(new RandomCalls.Dice(seed));
                if (Same(player, ours) is { } at) wrong.Add($"{group} {seed}\n  player {at.Item1}\n  ours   {at.Item2}");
            }
            Assert.Equal(rows, seen);
            Assert.True(wrong.Count == 0, $"{wrong.Count} of {seen} differ:\n" + string.Join("\n", wrong.Take(8)));
        }

        static IEnumerable<(int, string)> Rows(string group)
        {
            using var r = new StreamReader(new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "TestData", "ui-measured.tsv.gz")), CompressionMode.Decompress));
            while (r.ReadLine() is { } line)
                if (line.Split('\t') is var row && row[0] == group) yield return (int.Parse(row[1], CultureInfo.InvariantCulture), row[2]);
        }

        // Null when they are the same but for the last digit of their numbers; else the first step that differs.
        static (string, string)? Same(string player, string ours)
        {
            var a = player.Split(" ; ");
            var b = ours.Split(" ; ");
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                string x = i < a.Length ? a[i] : "", y = i < b.Length ? b[i] : "";
                var p = x.Split(' ');
                var q = y.Split(' ');
                if (p.Length != q.Length) return (x, y);
                for (int k = 0; k < p.Length; k++)
                    if (p[k] != q[k] && !(float.TryParse(p[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float m) && float.TryParse(q[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && Math.Abs(m - n) <= 0.03f))
                        return (x, y);
            }
            return null;
        }
    }
}
