using System.Runtime.CompilerServices;

namespace OniMoono.GameTweaks
{
    /// `x % y` for floats (C's fmodf, which .NET's `%` calls through the JIT's
    /// CORINFO_HELP_FLTREM on x64 and arm64) with the same bits for every input, without the
    /// call where that is cheap to do exactly. Plain .NET: the unit tests compile it in
    /// (FloatRemainderTests).
    ///
    /// The remainder is exact by definition (x - n*y with n = trunc(x/y), a value a float can
    /// hold), so any way of computing it without rounding gives fmodf's result. For |x| < |y|
    /// it is x. For |y| <= |x| <= 2^28 |y| (both finite, y != 0) it is computed in doubles:
    ///
    /// - q = trunc(|x|/|y|) from the rounded double quotient: the true quotient is at most 2^28,
    ///   so the rounding error is under 2^-25 and q is trunc of the true quotient or one more
    ///   (only when the true quotient lies just under an integer; an integer quotient divides
    ///   exactly).
    /// - q*|y| is exact: q has at most 29 bits and |y| 24, under double's 53.
    /// - |x| - q*|y| is exact: both are multiples of |y|'s last bit (|x| >= |y| has no finer
    ///   bits), and the difference is under |y| in size, so it has at most 24 bits; IEEE
    ///   subtraction returns a representable difference exactly. One more |y| when it came out
    ///   negative is exact for the same reason.
    /// - The result, a multiple of |y|'s last bit under |y|, has at most 24 bits and converts to
    ///   float exactly (subnormals included: a float's last bit is never finer than 2^-149).
    ///
    /// The sign is x's, as fmodf's (a zero remainder of a negative x is -0). Zero or NaN y,
    /// infinite or NaN x, and quotients over 2^28 take `%`.
    public static class FloatRemainder
    {
        /// 2^28: the largest quotient the double path takes.
        const float MaxQuotient = 268435456f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Rem(float x, float y)
        {
            float ax = System.Math.Abs(x), ay = System.Math.Abs(y);
            if (ax < ay) return x;
            if (ay > 0f && ax <= ay * MaxQuotient && ax <= float.MaxValue)
            {
                double dx = ax, dy = ay;
                double r = dx - (int)(dx / dy) * dy;
                if (r < 0d) r += dy;
                float f = (float)r;
                return x < 0f ? -f : f;
            }
            return x % y;
        }
    }
}
