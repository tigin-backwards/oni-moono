using System;

namespace UnityEngine
{
    public struct FrustumPlanes
    {
        public float left;
        public float right;
        public float bottom;
        public float top;
        public float zNear;
        public float zFar;
    }

    public static class GeometryUtility
    {
        public static Plane[] CalculateFrustumPlanes(Camera camera)
        {
            var planes = new Plane[6];
            CalculateFrustumPlanes(camera, planes);
            return planes;
        }

        public static Plane[] CalculateFrustumPlanes(Matrix4x4 worldToProjectionMatrix)
        {
            var planes = new Plane[6];
            CalculateFrustumPlanes(worldToProjectionMatrix, planes);
            return planes;
        }

        public static void CalculateFrustumPlanes(Camera camera, Plane[] planes)
            => CalculateFrustumPlanes(camera.projectionMatrix * camera.worldToCameraMatrix, planes);

        /// Left, right, bottom, top, near, far, each facing in: the matrix's last row plus and minus the
        /// row of each axis.
        public static void CalculateFrustumPlanes(Matrix4x4 worldToProjectionMatrix, Plane[] planes)
        {
            if (planes == null) throw new ArgumentNullException(nameof(planes));
            if (planes.Length != 6) throw new ArgumentException("Planes array must be of length 6.", nameof(planes));
            Vector4 w = worldToProjectionMatrix.GetRow(3);
            for (int axis = 0; axis < 3; axis++)
            {
                Vector4 row = worldToProjectionMatrix.GetRow(axis);
                planes[axis * 2] = Facing(w + row);
                planes[axis * 2 + 1] = Facing(w - row);
            }

            static Plane Facing(Vector4 p)
            {
                var normal = new Vector3(p.x, p.y, p.z);
                float length = normal.magnitude;
                Plane plane = default;
                plane.normal = normal / length;
                plane.distance = p.w / length;
                return plane;
            }
        }

        /// False when the box lies outside of one of the planes.
        public static bool TestPlanesAABB(Plane[] planes, Bounds bounds)
        {
            Vector3 center = bounds.center, extents = bounds.extents;
            foreach (var plane in planes)
            {
                Vector3 n = plane.normal;
                float reach = Math.Abs(n.x) * extents.x + Math.Abs(n.y) * extents.y + Math.Abs(n.z) * extents.z;
                if (plane.GetDistanceToPoint(center) + reach < 0f) return false;
            }
            return true;
        }

        public static Bounds CalculateBounds(Vector3[] positions, Matrix4x4 transform)
        {
            if (positions == null) throw new ArgumentNullException(nameof(positions));
            if (positions.Length == 0) throw new ArgumentException("Zero-sized array is not allowed.", nameof(positions));
            Vector3 min = transform.MultiplyPoint3x4(positions[0]), max = min;
            foreach (var position in positions)
            {
                Vector3 p = transform.MultiplyPoint3x4(position);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
            var bounds = new Bounds();
            bounds.SetMinMax(min, max);
            return bounds;
        }

        /// The plane of a polygon of any number of corners (Newell's method); false when they have none.
        public static bool TryCreatePlaneFromPolygon(Vector3[] vertices, out Plane plane)
        {
            plane = new Plane(Vector3.up, 0f);
            if (vertices == null || vertices.Length < 3) return false;
            if (vertices.Length == 3)
            {
                plane = new Plane(vertices[0], vertices[1], vertices[2]);
                return plane.normal.sqrMagnitude > 0f;
            }
            Vector3 normal = default, sum = default;
            for (int i = 0, last = vertices.Length - 1; i < vertices.Length; last = i++)
            {
                Vector3 a = vertices[last], b = vertices[i];
                normal += new Vector3((a.y - b.y) * (a.z + b.z), (a.z - b.z) * (a.x + b.x), (a.x - b.x) * (a.y + b.y));
                sum += b;
            }
            plane = new Plane(normal, sum / vertices.Length);
            return plane.normal.sqrMagnitude > 0f;
        }
    }
}
