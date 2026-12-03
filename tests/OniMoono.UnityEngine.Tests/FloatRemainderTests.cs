using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using OniMoono.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// The fast-anim-frames game tweak's remainder (src/OniMoono.GameTweaks/FloatRemainder.cs):
    /// the same bits as `x % y` (the C runtime's fmodf) for every input. The exhaustive run over
    /// all 2^32 x for seven y, and 2 billion random pairs, is in docs/research/perf-wins.md; these
    /// cover the same ground in seconds.
    public class FloatRemainderTests
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        static float Game(float x, float y) => x % y;

        static void Same(float x, float y)
        {
            float game = Game(x, y), ours = FloatRemainder.Rem(x, y);
            if (float.IsNaN(game) && float.IsNaN(ours)) return;
            if (BitConverter.SingleToInt32Bits(game) != BitConverter.SingleToInt32Bits(ours))
                Assert.Fail($"{x:R} % {y:R} ({BitConverter.SingleToInt32Bits(x):x8} % {BitConverter.SingleToInt32Bits(y):x8}): {game:R} ({BitConverter.SingleToInt32Bits(game):x8}), ours {ours:R} ({BitConverter.SingleToInt32Bits(ours):x8})");
        }

        static float F(int bits) => BitConverter.Int32BitsToSingle(bits);

        [Fact]
        public void SpecialValuesMatch()
        {
            float[] v =
            {
                0f, -0f, float.Epsilon, -float.Epsilon, 1.17549435e-38f, 1.1754942e-38f, float.MaxValue, -float.MaxValue,
                float.PositiveInfinity, float.NegativeInfinity, float.NaN, -float.NaN, 1f, -1f, 0.5f, 3f, -3f, 6f, -6f,
                268435456f, 268435440f, 268435472f, 536870912f, 16777216f, 16777218f, 0.1f, 1f / 30, 33.333332f, 1e30f, 1e-30f,
            };
            foreach (var x in v)
                foreach (var y in v)
                    Same(x, y);
        }

        /// Every x bit pattern's top 22 bits (all exponents, both signs) and a strided sweep against animation lengths of 1 to
        /// 600 frames at 30 fps and a few others.
        [Fact]
        public void StridedXAgainstAnimationLengthsMatch()
        {
            float[] ys = { 1f / 30, 2f / 30, 7f / 30, 1f, 74f / 30, 20f, 600f / 30, -220f / 30, 0.1f, F(1), F(0x7F7FFFFF) };
            Parallel.ForEach(ys, y =>
            {
                for (long b = 0; b < 1L << 32; b += 64 * 1021) // a prime stride covers every low-bit pattern
                    Same(F((int)b), y);
                for (int b = 0; b < 1 << 22; b++)
                    Same(F(b << 10 | (b * 37 & 0x3FF)), y);
            });
        }

        /// Quotients next to integers and next to the 2^28 limit, where the double quotient can
        /// round up to the next integer.
        [Fact]
        public void NearIntegerQuotientsMatch()
        {
            var r = new Random(7);
            for (int i = 0; i < 2_000_000; i++)
            {
                float y = (float)(r.NextDouble() * 100 + 1e-3);
                int m = i % 4 == 0 ? r.Next(1 << 27, 1 << 29) : r.Next(1, 1 << 29);
                float x = F(BitConverter.SingleToInt32Bits((float)((double)m * y)) + r.Next(-2, 3));
                Same(x, y);
                Same(-x, y);
                Same(x, -y);
            }
        }

        /// Random bit patterns, pairs of close exponents, and elapsed times as a colony has them.
        [Fact]
        public void RandomPairsMatch()
        {
            var r = new Random(1234);
            for (int i = 0; i < 3_000_000; i++)
            {
                Same(F(r.Next() ^ r.Next() << 1), F(r.Next() ^ r.Next() << 1));
                int e = r.Next(0, 255);
                Same(F(r.Next(2) << 31 | Math.Clamp(e + r.Next(-2, 31), 0, 255) << 23 | r.Next(1 << 23)), F(r.Next(2) << 31 | e << 23 | r.Next(1 << 23)));
                Same((float)(r.NextDouble() * Math.Pow(10, r.Next(-3, 8))), r.Next(1, 600) / 30f);
            }
        }
    }
}
