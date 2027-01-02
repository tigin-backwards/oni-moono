using System;
using UnityEngine;

namespace OniMoono.Engine
{
    /// The rotation closest to a matrix's upper 3 × 3, M = U Σ Vᵀ giving U Vᵀ with both of them rotations
    /// (so that of a mirrored matrix the axis of the smallest scale is the one turned back). V comes from
    /// Jacobi's eigenvalue method on MᵀM.
    internal static class ClosestRotation
    {
        public static Quaternion Of(in Matrix4x4 from)
        {
            var m = new double[3, 3];
            for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) m[r, c] = from[r, c];
            var s = new double[3, 3];
            for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) s[r, c] = m[0, r] * m[0, c] + m[1, r] * m[1, c] + m[2, r] * m[2, c];
            var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            for (int sweep = 0; sweep < 12; sweep++)
                for (int p = 0; p < 2; p++)
                    for (int q = p + 1; q < 3; q++) Turn(s, v, p, q);

            // The axes by their scale, largest first; the third follows from the other two.
            Span<int> order = [0, 1, 2];
            for (int i = 0; i < 2; i++) for (int k = i + 1; k < 3; k++) if (s[order[k], order[k]] > s[order[i], order[i]]) (order[i], order[k]) = (order[k], order[i]);
            var v0 = Column(v, order[0]);
            var v1 = Column(v, order[1]);
            var v2 = Cross(v0, v1);
            var u0 = Unit(Times(m, v0), (1, 0, 0));
            var b1 = Times(m, v1);
            double along = u0.X * b1.X + u0.Y * b1.Y + u0.Z * b1.Z;
            var u1 = Unit((b1.X - u0.X * along, b1.Y - u0.Y * along, b1.Z - u0.Z * along), Math.Abs(u0.X) < 0.9 ? Unit(Cross(u0, (1, 0, 0)), default) : Unit(Cross(u0, (0, 1, 0)), default));
            var u2 = Cross(u0, u1);
            Vector3 Axis(double x0, double x1, double x2) => new((float)(u0.X * x0 + u1.X * x1 + u2.X * x2), (float)(u0.Y * x0 + u1.Y * x1 + u2.Y * x2), (float)(u0.Z * x0 + u1.Z * x1 + u2.Z * x2));
            return Quaternion.FromBasis(Axis(v0.X, v1.X, v2.X), Axis(v0.Y, v1.Y, v2.Y), Axis(v0.Z, v1.Z, v2.Z));
        }

        /// One Jacobi rotation: s[p, q] becomes 0.
        static void Turn(double[,] s, double[,] v, int p, int q)
        {
            if (s[p, q] == 0) return;
            double theta = (s[q, q] - s[p, p]) / (2 * s[p, q]);
            double t = (theta >= 0 ? 1 : -1) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
            double c = 1 / Math.Sqrt(t * t + 1), n = t * c;
            for (int k = 0; k < 3; k++) (s[k, p], s[k, q]) = (c * s[k, p] - n * s[k, q], n * s[k, p] + c * s[k, q]);
            for (int k = 0; k < 3; k++) (s[p, k], s[q, k]) = (c * s[p, k] - n * s[q, k], n * s[p, k] + c * s[q, k]);
            for (int k = 0; k < 3; k++) (v[k, p], v[k, q]) = (c * v[k, p] - n * v[k, q], n * v[k, p] + c * v[k, q]);
        }

        static (double X, double Y, double Z) Column(double[,] m, int c) => (m[0, c], m[1, c], m[2, c]);

        static (double X, double Y, double Z) Times(double[,] m, (double X, double Y, double Z) v)
            => (m[0, 0] * v.X + m[0, 1] * v.Y + m[0, 2] * v.Z, m[1, 0] * v.X + m[1, 1] * v.Y + m[1, 2] * v.Z, m[2, 0] * v.X + m[2, 1] * v.Y + m[2, 2] * v.Z);

        static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b)
            => (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        static (double X, double Y, double Z) Unit((double X, double Y, double Z) v, (double X, double Y, double Z) orElse)
        {
            double length = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            return length > 1e-12 ? (v.X / length, v.Y / length, v.Z / length) : orElse;
        }
    }
}
