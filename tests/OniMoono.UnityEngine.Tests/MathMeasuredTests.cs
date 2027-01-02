using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SemanticsProbe;
using Xunit;

namespace OniMoono.Tests
{
    // UnityProbe's random math (RandomMath.cs) as Unity's player answers it: TestData/math-measured.tsv.gz,
    // recorded with PROBE_RANDOM_ONLY on game build 766861 (tools/UnityProbe/README.md).
    public class MathMeasuredTests : EngineTest
    {
        public static IEnumerable<object[]> Groups => RandomCalls.MathCalls().Select(c => new object[] { c.Name });

        [Theory]
        [MemberData(nameof(Groups))]
        public void TheAnswersAreUnitysPlayers(string group)
        {
            var call = RandomCalls.MathCalls().First(c => c.Name == group).Call;
            var wrong = new List<string>();
            int seen = 0;
            foreach (var (seed, player) in Rows(group))
            {
                seen++;
                string ours;
                try { ours = call(new RandomCalls.Dice(seed)); }
                catch (Exception e) { ours = "THROWS " + e.GetType().Name; }
                if (Differ(player, ours, group == "gradient-mode" ? 1.01f / 255f : 0f) is { } at) wrong.Add($"{group} {seed} {at}");
            }
            Assert.True(seen >= 60, $"{seen} rows of {group}");
            Assert.True(wrong.Count == 0, $"{wrong.Count} of {seen} differ:\n" + string.Join("\n", wrong.Take(Shown)));
        }

        static readonly int Shown = int.TryParse(Environment.GetEnvironmentVariable("MATH_SHOWN"), out int n) ? n : 8;

        static IEnumerable<(int, string)> Rows(string group)
        {
            using var r = new StreamReader(new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "TestData", "math-measured.tsv.gz")), CompressionMode.Decompress));
            while (r.ReadLine() is { } line)
                if (line.Split('\t') is var row && row[0] == group) yield return (int.Parse(row[1], CultureInfo.InvariantCulture), row[2]);
        }

        // Null when every number is the player's but for its last digits (or a step of its 8 bits); else the first part that is not.
        static string Differ(string player, string ours, float step)
        {
            var a = player.Split(" , ");
            var b = ours.Split(" , ");
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                string x = i < a.Length ? a[i] : "(none)", y = i < b.Length ? b[i] : "(none)";
                var p = x.Split(' ');
                var q = y.Split(' ');
                bool same = p.Length == q.Length;
                float size = same ? p.Concat(q).Select(t => Number(t, out float v) && float.IsFinite(v) ? Math.Abs(v) : 0f).Max() : 0f;
                for (int k = 0; same && k < p.Length; k++)
                    same = p[k] == q[k] || Number(p[k], out float m) && Number(q[k], out float n) && (m == n || Math.Abs(m - n) <= Math.Max(step, 2e-4f * Math.Max(0.01f, size)));
                if (!same) return $"part {i}\n  player {x}\n  ours   {y}";
            }
            return null;
        }

        static bool Number(string s, out float f) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f);
    }
}
