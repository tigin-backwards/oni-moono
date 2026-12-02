using System.Runtime.Intrinsics;
using UnityEngine;

namespace OniMoono.Engine.Rendering
{
    /// The six clip planes of a view-projection matrix (Gribb-Hartmann; normals point inwards),
    /// held in the struct itself: a camera makes one for every cull.
    internal readonly struct Frustum
    {
        readonly Vector4 p0, p1, p2, p3, p4, p5;
        /// The four side planes (p0..p3) by component, one plane a lane, and their components'
        /// magnitudes: Intersects tests them at once.
        readonly Vector128<float> x, y, z, w, ax, ay, az;

        public Frustum(Matrix4x4 m)
        {
            Vector4 Row(int i) => new(m[i, 0], m[i, 1], m[i, 2], m[i, 3]);
            var r0 = Row(0);
            var r1 = Row(1);
            var r2 = Row(2);
            var r3 = Row(3);
            p0 = r3 + r0;
            p1 = r3 - r0;
            p2 = r3 + r1;
            p3 = r3 - r1;
            p4 = r3 + r2;
            p5 = r3 - r2;
            x = Vector128.Create(p0.x, p1.x, p2.x, p3.x);
            y = Vector128.Create(p0.y, p1.y, p2.y, p3.y);
            z = Vector128.Create(p0.z, p1.z, p2.z, p3.z);
            w = Vector128.Create(p0.w, p1.w, p2.w, p3.w);
            ax = Vector128.Abs(x);
            ay = Vector128.Abs(y);
            az = Vector128.Abs(z);
        }

        /// False only when the box lies entirely outside one plane. The side planes are tested
        /// together, each lane with Outside's operations in Outside's order (no fused
        /// multiply-add; the ordered compare, false for NaN, as the scalar `<`); the tests read
        /// nothing they change, so testing them at once answers as testing them one by one.
        public bool Intersects(Bounds b)
        {
            var c = b.center;
            var e = b.extents;
            var distance = x * Vector128.Create(c.x) + y * Vector128.Create(c.y) + z * Vector128.Create(c.z) + w;
            var radius = ax * Vector128.Create(e.x) + ay * Vector128.Create(e.y) + az * Vector128.Create(e.z);
            if (Vector128.LessThan(distance + radius, Vector128<float>.Zero) != Vector128<float>.Zero) return false;
            return !Outside(p4, c, e) && !Outside(p5, c, e);
        }

        /// The planes one at a time, in the order above (the reference Intersects matches).
        internal bool IntersectsScalar(Bounds b)
        {
            var c = b.center;
            var e = b.extents;
            return !Outside(p0, c, e) && !Outside(p1, c, e) && !Outside(p2, c, e) && !Outside(p3, c, e) && !Outside(p4, c, e) && !Outside(p5, c, e);
        }

        static bool Outside(in Vector4 p, in Vector3 c, in Vector3 e)
        {
            float distance = p.x * c.x + p.y * c.y + p.z * c.z + p.w;
            float radius = Mathf.Abs(p.x) * e.x + Mathf.Abs(p.y) * e.y + Mathf.Abs(p.z) * e.z;
            return distance + radius < 0f;
        }
    }
}
