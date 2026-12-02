using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using UnityEngine;
using Xunit;
using Random = System.Random;

namespace OniMoono.Tests
{
    /// Matrix4x4's products (vectorized with AVX2) against the scalar arithmetic they had when they
    /// were made to round as the original's do (each element's sum of products in double, left to
    /// right, rounded to float once; MathTests.MatrixProductsRoundOnceAsUnitysDo), for random
    /// matrices and vectors mixing every class of float: the same bits, and NaN where it gave NaN.
    /// A NaN's payload, when two NaN operands meet, is the one of the operand the JIT puts first,
    /// which changes with optimization (the two agreed on every payload in a debug build and not
    /// in a release one), so NaNs compare as NaN.
    /// The arm64 path (two rows at a time in Vector128<double>, the products fused into the sums
    /// with fmla) runs on the macOS runner's unit tests; on x64 the same code multiplies and adds
    /// unfused, and is called directly (the Pair methods) beside the AVX2 path and the scalar one.
    public class MatrixProductTests(ITestOutputHelper output)
    {
        // ----- The scalar arithmetic, as it was -----

        static float Dot(float a0, float b0, float a1, float b1, float a2, float b2, float a3, float b3)
            => (float)((double)a0 * b0 + (double)a1 * b1 + (double)a2 * b2 + (double)a3 * b3);

        static float Dot(float a0, float b0, float a1, float b1, float a2, float b2)
            => (float)((double)a0 * b0 + (double)a1 * b1 + (double)a2 * b2);

        static float Affine(float a0, float b0, float a1, float b1, float a2, float b2, float a3)
            => (float)((double)a0 * b0 + (double)a1 * b1 + (double)a2 * b2 + a3);

        static Matrix4x4 Mul(Matrix4x4 lhs, Matrix4x4 rhs)
        {
            Matrix4x4 r;
            r.m00 = Dot(lhs.m00, rhs.m00, lhs.m01, rhs.m10, lhs.m02, rhs.m20, lhs.m03, rhs.m30);
            r.m01 = Dot(lhs.m00, rhs.m01, lhs.m01, rhs.m11, lhs.m02, rhs.m21, lhs.m03, rhs.m31);
            r.m02 = Dot(lhs.m00, rhs.m02, lhs.m01, rhs.m12, lhs.m02, rhs.m22, lhs.m03, rhs.m32);
            r.m03 = Dot(lhs.m00, rhs.m03, lhs.m01, rhs.m13, lhs.m02, rhs.m23, lhs.m03, rhs.m33);
            r.m10 = Dot(lhs.m10, rhs.m00, lhs.m11, rhs.m10, lhs.m12, rhs.m20, lhs.m13, rhs.m30);
            r.m11 = Dot(lhs.m10, rhs.m01, lhs.m11, rhs.m11, lhs.m12, rhs.m21, lhs.m13, rhs.m31);
            r.m12 = Dot(lhs.m10, rhs.m02, lhs.m11, rhs.m12, lhs.m12, rhs.m22, lhs.m13, rhs.m32);
            r.m13 = Dot(lhs.m10, rhs.m03, lhs.m11, rhs.m13, lhs.m12, rhs.m23, lhs.m13, rhs.m33);
            r.m20 = Dot(lhs.m20, rhs.m00, lhs.m21, rhs.m10, lhs.m22, rhs.m20, lhs.m23, rhs.m30);
            r.m21 = Dot(lhs.m20, rhs.m01, lhs.m21, rhs.m11, lhs.m22, rhs.m21, lhs.m23, rhs.m31);
            r.m22 = Dot(lhs.m20, rhs.m02, lhs.m21, rhs.m12, lhs.m22, rhs.m22, lhs.m23, rhs.m32);
            r.m23 = Dot(lhs.m20, rhs.m03, lhs.m21, rhs.m13, lhs.m22, rhs.m23, lhs.m23, rhs.m33);
            r.m30 = Dot(lhs.m30, rhs.m00, lhs.m31, rhs.m10, lhs.m32, rhs.m20, lhs.m33, rhs.m30);
            r.m31 = Dot(lhs.m30, rhs.m01, lhs.m31, rhs.m11, lhs.m32, rhs.m21, lhs.m33, rhs.m31);
            r.m32 = Dot(lhs.m30, rhs.m02, lhs.m31, rhs.m12, lhs.m32, rhs.m22, lhs.m33, rhs.m32);
            r.m33 = Dot(lhs.m30, rhs.m03, lhs.m31, rhs.m13, lhs.m32, rhs.m23, lhs.m33, rhs.m33);
            return r;
        }

        static Vector4 Mul(Matrix4x4 lhs, Vector4 v) => new Vector4(
            Dot(lhs.m00, v.x, lhs.m01, v.y, lhs.m02, v.z, lhs.m03, v.w),
            Dot(lhs.m10, v.x, lhs.m11, v.y, lhs.m12, v.z, lhs.m13, v.w),
            Dot(lhs.m20, v.x, lhs.m21, v.y, lhs.m22, v.z, lhs.m23, v.w),
            Dot(lhs.m30, v.x, lhs.m31, v.y, lhs.m32, v.z, lhs.m33, v.w));

        static Vector3 MultiplyPoint(Matrix4x4 m, Vector3 point)
        {
            float x = Affine(m.m00, point.x, m.m01, point.y, m.m02, point.z, m.m03);
            float y = Affine(m.m10, point.x, m.m11, point.y, m.m12, point.z, m.m13);
            float z = Affine(m.m20, point.x, m.m21, point.y, m.m22, point.z, m.m23);
            float w = 1f / Affine(m.m30, point.x, m.m31, point.y, m.m32, point.z, m.m33);
            return new Vector3(x * w, y * w, z * w);
        }

        static Vector3 MultiplyPoint3x4(Matrix4x4 m, Vector3 point) => new Vector3(
            Affine(m.m00, point.x, m.m01, point.y, m.m02, point.z, m.m03),
            Affine(m.m10, point.x, m.m11, point.y, m.m12, point.z, m.m13),
            Affine(m.m20, point.x, m.m21, point.y, m.m22, point.z, m.m23));

        static Vector3 MultiplyVector(Matrix4x4 m, Vector3 vector) => new Vector3(
            Dot(m.m00, vector.x, m.m01, vector.y, m.m02, vector.z),
            Dot(m.m10, vector.x, m.m11, vector.y, m.m12, vector.z),
            Dot(m.m20, vector.x, m.m21, vector.y, m.m22, vector.z));

        // ----- Inputs -----

        static readonly float[] Specials =
        [
            0f, -0f, 1f, -1f, 0.5f, 2f, float.PositiveInfinity, float.NegativeInfinity, float.NaN,
            BitConverter.Int32BitsToSingle(0x7fc00001), BitConverter.Int32BitsToSingle(unchecked((int)0xffc12345)),
            BitConverter.Int32BitsToSingle(0x7f800001), BitConverter.Int32BitsToSingle(0x7fa5a5a5), // signaling NaNs
            float.Epsilon, -float.Epsilon, BitConverter.Int32BitsToSingle(0x007fffff), BitConverter.Int32BitsToSingle(unchecked((int)0x807fffff)),
            BitConverter.Int32BitsToSingle(0x00800000), float.MaxValue, float.MinValue, 1e30f, -1e30f, 1e-30f, 3.4e38f / 3f,
        ];

        /// A float of one class: UI-like (a mix of magnitudes and fractions, as tools/UnityProbe
        /// draws them), any bit pattern (NaNs with payloads, subnormals, infinities), special
        /// values, huge or tiny (overflow and underflow in the sums), or a subnormal.
        static float Draw(Random rng)
        {
            switch (rng.Next(10))
            {
                case 0:
                case 1:
                case 2:
                case 3:
                    return (float)((rng.NextDouble() * 2 - 1) * Math.Pow(10, rng.Next(-2, 4)));
                case 4:
                case 5:
                    return BitConverter.Int32BitsToSingle(rng.Next() ^ (rng.Next(2) << 31));
                case 6:
                case 7:
                    return Specials[rng.Next(Specials.Length)];
                case 8:
                    return (float)((rng.NextDouble() * 2 - 1) * Math.Pow(10, rng.Next(-45, 39)));
                default:
                    return BitConverter.Int32BitsToSingle(rng.Next(0x00800000) | (rng.Next(2) << 31));
            }
        }

        static Matrix4x4 DrawMatrix(Random rng)
        {
            var m = new Matrix4x4();
            for (int i = 0; i < 16; i++) m[i] = Draw(rng);
            // Most UI matrices are affine.
            if (rng.Next(3) == 0)
            {
                m.m30 = m.m31 = m.m32 = 0f;
                m.m33 = 1f;
            }
            return m;
        }

        static string Bits(params float[] values) => string.Join(",", Array.ConvertAll(values, f => float.IsNaN(f) ? "nan" : BitConverter.SingleToInt32Bits(f).ToString("x8")));
        static string Bits(Matrix4x4 m) { var v = new float[16]; for (int i = 0; i < 16; i++) v[i] = m[i]; return Bits(v); }
        static string Bits(Vector4 v) => Bits(v.x, v.y, v.z, v.w);
        static string Bits(Vector3 v) => Bits(v.x, v.y, v.z);

        const int Cases = 200_000;

        [Fact]
        public void ProductsHaveTheScalarArithmeticsBits()
        {
            var rng = new Random(20261031);
            int wrong = 0;
            string first = null;
            void Check(string what, string expected, string actual, Matrix4x4 m)
            {
                if (expected == actual) return;
                wrong++;
                first ??= $"{what}: {Bits(m)}: expected {expected}, got {actual}";
            }
            for (int i = 0; i < Cases; i++)
            {
                var a = DrawMatrix(rng);
                var b = DrawMatrix(rng);
                var p = new Vector3(Draw(rng), Draw(rng), Draw(rng));
                var q = new Vector4(Draw(rng), Draw(rng), Draw(rng), Draw(rng));
                Check("matrix", Bits(Mul(a, b)), Bits(a * b), a);
                Check("vector4", Bits(Mul(a, q)), Bits(a * q), a);
                Check("MultiplyPoint", Bits(MultiplyPoint(a, p)), Bits(a.MultiplyPoint(p)), a);
                Check("MultiplyPoint3x4", Bits(MultiplyPoint3x4(a, p)), Bits(a.MultiplyPoint3x4(p)), a);
                Check("MultiplyVector", Bits(MultiplyVector(a, p)), Bits(a.MultiplyVector(p)), a);
            }
            Assert.True(wrong == 0, $"{wrong} of {5 * Cases} differ; first {first}");
        }

        /// Every path the process can run (scalar, two rows at a time, and the public methods,
        /// which take AVX2 on x64 and the pair on arm64), each against the scalar arithmetic, on
        /// random matrices and points, then on every pairing of the special values: each special
        /// across a whole matrix, and in one element against each special in the point.
        [Fact]
        public void EveryPathHasTheScalarArithmeticsBits()
        {
            Assert.True(Vector128.IsHardwareAccelerated);
            int wrong = 0, checks = 0;
            string first = null;
            void Check(string what, string expected, string actual, Matrix4x4 m, string input)
            {
                checks++;
                if (expected == actual) return;
                wrong++;
                first ??= $"{what}: {Bits(m)} by {input}: expected {expected}, got {actual}";
            }
            void All(Matrix4x4 a, Matrix4x4 b, Vector3 p, Vector4 q)
            {
                string mm = Bits(Mul(a, b)), mv = Bits(Mul(a, q)), mp = Bits(MultiplyPoint(a, p)), m34 = Bits(MultiplyPoint3x4(a, p)), mvec = Bits(MultiplyVector(a, p));
                string ps = Bits(p), qs = Bits(q);
                Check("matrix scalar", mm, Bits(Matrix4x4.MultiplyScalar(a, b)), a, Bits(b));
                Check("matrix pair", mm, Bits(Matrix4x4.MultiplyPair(a, b)), a, Bits(b));
                Check("matrix", mm, Bits(a * b), a, Bits(b));
                Check("vector4 scalar", mv, Bits(Matrix4x4.MultiplyScalar(a, q)), a, qs);
                Check("vector4 pair", mv, Bits(Matrix4x4.MultiplyPair(a, q)), a, qs);
                Check("vector4", mv, Bits(a * q), a, qs);
                Check("MultiplyPoint scalar", mp, Bits(a.MultiplyPointScalar(p)), a, ps);
                Check("MultiplyPoint pair", mp, Bits(a.MultiplyPointPair(p)), a, ps);
                Check("MultiplyPoint", mp, Bits(a.MultiplyPoint(p)), a, ps);
                Check("MultiplyPoint3x4 scalar", m34, Bits(a.MultiplyPoint3x4Scalar(p)), a, ps);
                Check("MultiplyPoint3x4 pair", m34, Bits(a.MultiplyPoint3x4Pair(p)), a, ps);
                Check("MultiplyPoint3x4", m34, Bits(a.MultiplyPoint3x4(p)), a, ps);
                Check("MultiplyVector scalar", mvec, Bits(a.MultiplyVectorScalar(p)), a, ps);
                Check("MultiplyVector pair", mvec, Bits(a.MultiplyVectorPair(p)), a, ps);
                Check("MultiplyVector", mvec, Bits(a.MultiplyVector(p)), a, ps);
                var points = new[] { p, new Vector3(q.x, q.y, q.z) };
                var mapped = new Vector3[2];
                a.MultiplyPoints3x4Pair(points, mapped);
                Check("MultiplyPoints3x4 pair", m34 + "|" + Bits(MultiplyPoint3x4(a, points[1])), Bits(mapped[0]) + "|" + Bits(mapped[1]), a, ps);
            }
            var rng = new Random(20261201);
            for (int i = 0; i < Cases / 2; i++)
                All(DrawMatrix(rng), DrawMatrix(rng), new Vector3(Draw(rng), Draw(rng), Draw(rng)), new Vector4(Draw(rng), Draw(rng), Draw(rng), Draw(rng)));
            foreach (float s in Specials)
            {
                var whole = new Matrix4x4();
                for (int k = 0; k < 16; k++) whole[k] = s;
                foreach (float t in Specials)
                {
                    All(whole, whole, new Vector3(t, s, t), new Vector4(t, t, s, t));
                    for (int k = 0; k < 16; k++)
                    {
                        var m = DrawMatrix(rng);
                        m[k] = s;
                        var other = DrawMatrix(rng);
                        other[15 - k] = t;
                        All(m, other, new Vector3(t, Draw(rng), t), new Vector4(Draw(rng), t, Draw(rng), t));
                    }
                }
            }
            output.WriteLine($"{checks} checks; AVX2 {Avx2.IsSupported}, AdvSimd.Arm64 {AdvSimd.Arm64.IsSupported}");
            Assert.True(wrong == 0, $"{wrong} of {checks} differ; first {first}");
        }

        /// ONI_MATRIX_BENCH=FILE: each path's time per call, appended to FILE. Meaningful only in a
        /// Release build (the Debug build's JIT does not optimize); it says which.
        [Fact]
        public void Bench()
        {
            var file = Environment.GetEnvironmentVariable("ONI_MATRIX_BENCH");
            if (string.IsNullOrEmpty(file)) Assert.Skip("ONI_MATRIX_BENCH=FILE runs it");
            var rng = new Random(7);
            const int N = 1024;
            var ms = new Matrix4x4[N];
            var ps = new Vector3[N];
            var qs = new Vector4[N];
            for (int i = 0; i < N; i++)
            {
                // UI- and sprite-like: finite, mostly affine.
                var m = new Matrix4x4();
                for (int k = 0; k < 16; k++) m[k] = (float)((rng.NextDouble() * 2 - 1) * 100);
                if (i % 3 != 0) { m.m30 = m.m31 = m.m32 = 0f; m.m33 = 1f; }
                ms[i] = m;
                ps[i] = new Vector3((float)rng.NextDouble() * 50, (float)rng.NextDouble() * 50, (float)rng.NextDouble());
                qs[i] = new Vector4(ps[i].x, ps[i].y, ps[i].z, 1f);
            }
            var mesh = new Vector3[64];
            var mapped = new Vector3[64];
            Array.Copy(ps, mesh, 64);
            var ds = new double[N];
            for (int i = 0; i < N; i++) ds[i] = (rng.NextDouble() * 2 - 1) * 1e5;
            bool optimized = typeof(Matrix4x4).Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled != true;
            var lines = new System.Collections.Generic.List<string>
            {
                $"matrix bench: {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} CPUs, " +
                $"AVX2 {Avx2.IsSupported}, AdvSimd.Arm64 {AdvSimd.Arm64.IsSupported}, {(optimized ? "optimized" : "DEBUG BUILD, NOT OPTIMIZED")}; ns a call, best of 7",
            };
            float sink = 0;
            void Time(string name, Func<int, float> body, int perIteration = 1)
            {
                const int Reps = 200_000;
                body(Reps / 10);
                double best = double.MaxValue;
                for (int r = 0; r < 7; r++)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    sink += body(Reps);
                    best = Math.Min(best, (Stopwatch.GetTimestamp() - t0) * 1e9 / Stopwatch.Frequency / Reps / perIteration);
                }
                lines.Add($"  {name,-34} {best,7:F2}");
            }
            Time("MultiplyPoint3x4 scalar", n => { float s = 0; for (int i = 0; i < n; i++) s += ms[i & (N - 1)].MultiplyPoint3x4Scalar(ps[i & (N - 1)]).x; return s; });
            Time("MultiplyPoint3x4 pair", n => { float s = 0; for (int i = 0; i < n; i++) s += ms[i & (N - 1)].MultiplyPoint3x4Pair(ps[i & (N - 1)]).x; return s; });
            Time("MultiplyPoint3x4 public", n => { float s = 0; for (int i = 0; i < n; i++) s += ms[i & (N - 1)].MultiplyPoint3x4(ps[i & (N - 1)]).x; return s; });
            Time("MultiplyPoint scalar", n => { float s = 0; for (int i = 0; i < n; i++) s += ms[i & (N - 1)].MultiplyPointScalar(ps[i & (N - 1)]).x; return s; });
            Time("MultiplyPoint pair", n => { float s = 0; for (int i = 0; i < n; i++) s += ms[i & (N - 1)].MultiplyPointPair(ps[i & (N - 1)]).x; return s; });
            Time("MultiplyVector scalar", n => { float s = 0; for (int i = 0; i < n; i++) s += ms[i & (N - 1)].MultiplyVectorScalar(ps[i & (N - 1)]).x; return s; });
            Time("MultiplyVector pair", n => { float s = 0; for (int i = 0; i < n; i++) s += ms[i & (N - 1)].MultiplyVectorPair(ps[i & (N - 1)]).x; return s; });
            Time("matrix * vector4 scalar", n => { float s = 0; for (int i = 0; i < n; i++) s += Matrix4x4.MultiplyScalar(ms[i & (N - 1)], qs[i & (N - 1)]).x; return s; });
            Time("matrix * vector4 pair", n => { float s = 0; for (int i = 0; i < n; i++) s += Matrix4x4.MultiplyPair(ms[i & (N - 1)], qs[i & (N - 1)]).x; return s; });
            Time("matrix * vector4 public", n => { float s = 0; for (int i = 0; i < n; i++) s += (ms[i & (N - 1)] * qs[i & (N - 1)]).x; return s; });
            Time("matrix * matrix scalar", n => { float s = 0; for (int i = 0; i < n; i++) s += Matrix4x4.MultiplyScalar(ms[i & (N - 1)], ms[(i + 1) & (N - 1)]).m03; return s; });
            Time("matrix * matrix pair", n => { float s = 0; for (int i = 0; i < n; i++) s += Matrix4x4.MultiplyPair(ms[i & (N - 1)], ms[(i + 1) & (N - 1)]).m03; return s; });
            Time("matrix * matrix public", n => { float s = 0; for (int i = 0; i < n; i++) s += (ms[i & (N - 1)] * ms[(i + 1) & (N - 1)]).m03; return s; });
            Time("64 points scalar (per point)", n =>
            {
                float s = 0;
                for (int i = 0; i < n / 64; i++)
                {
                    var m = ms[i & (N - 1)];
                    for (int j = 0; j < 64; j++) mapped[j] = m.MultiplyPoint3x4Scalar(mesh[j]);
                    s += mapped[63].x;
                }
                return s;
            }, 1);
            Time("64 points pair (per point)", n => { float s = 0; for (int i = 0; i < n / 64; i++) { ms[i & (N - 1)].MultiplyPoints3x4Pair(mesh, mapped); s += mapped[63].x; } return s; }, 1);
            Time("64 points public (per point)", n => { float s = 0; for (int i = 0; i < n / 64; i++) { ms[i & (N - 1)].MultiplyPoints3x4(mesh, mapped); s += mapped[63].x; } return s; }, 1);
            Time("MonoConvert.ToInt32 two compares", n => { int s = 0; for (int i = 0; i < n; i++) s += ToInt32TwoCompares(ds[i & (N - 1)]); return s; });
            Time("MonoConvert.ToInt32Portable", n => { int s = 0; for (int i = 0; i < n; i++) s += OniMoono.Engine.MonoConvert.ToInt32Portable(ds[i & (N - 1)]); return s; });
            Time("MonoConvert.ToInt32", n => { int s = 0; for (int i = 0; i < n; i++) s += OniMoono.Engine.MonoConvert.ToInt32(ds[i & (N - 1)]); return s; });
            lines.Add($"  (sink {sink})");
            foreach (var l in lines) output.WriteLine(l);
            File.AppendAllLines(file, lines);
        }

        /// MonoConvert.ToInt32Portable as it was, for the bench.
        static int ToInt32TwoCompares(double x) => x > -2147483648.0 - 1.0 && x < 2147483648.0 ? (int)x : int.MinValue;

        /// The canvas's vertex loop: each point as MultiplyPoint3x4 maps it.
        [Fact]
        public void MultiplyPoints3x4IsMultiplyPoint3x4OfEach()
        {
            var rng = new Random(31);
            for (int i = 0; i < 2000; i++)
            {
                var m = DrawMatrix(rng);
                var points = new Vector3[rng.Next(0, 9)];
                for (int j = 0; j < points.Length; j++) points[j] = new Vector3(Draw(rng), Draw(rng), Draw(rng));
                var mapped = new Vector3[points.Length];
                m.MultiplyPoints3x4(points, mapped);
                for (int j = 0; j < points.Length; j++) Assert.Equal(Bits(MultiplyPoint3x4(m, points[j])), Bits(mapped[j]));
            }
        }
    }
}
