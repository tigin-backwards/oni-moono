using System;
using System.Collections;
using OniMoono.Engine;

namespace UnityEngine
{
    public partial class Transform
    {
        protected Transform() { }

        static Transform Wrap(Transform t) => t;

        // ---- Local and world TRS ----

        public Vector3 localPosition
        {
            get => TransformNative.LocalPosition;
            set
            {
                var t = TransformNative;
                t.SetLocalPositionInternal(value);
            }
        }

        public Quaternion localRotation
        {
            get => TransformNative.LocalRotation;
            set
            {
                var t = TransformNative;
                var rotation = HierarchyMath.Normalize(value);
                if (t.KeepsEqual(rotation)) return;
                bool moved = rotation != t.LocalRotation;
                t.LocalRotation = rotation;
                t.MarkDirty(moved);
            }
        }

        public Vector3 localScale
        {
            get => TransformNative.LocalScale;
            set
            {
                var t = TransformNative;
                if (t.KeepsEqualScale(value)) return;
                bool moved = value != t.LocalScale;
                t.LocalScale = value;
                t.MarkDirty(moved);
            }
        }

        public Vector3 position
        {
            get => Hierarchy.Position(TransformNative);
            set
            {
                var t = TransformNative;
                if (t.Parent is null) t.SetLocalPositionInternal(value);
                else t.SetLocalPositionInternal(Hierarchy.LocalPosition(t.Parent, value));
            }
        }

        public Quaternion rotation
        {
            get => TransformNative.WorldRotation;
            set
            {
                var t = TransformNative;
                var rotation = Quaternion.Normalize(t.Parent is null ? value : Hierarchy.LocalRotation(t.Parent, value));
                if (t.KeepsEqual(rotation)) return;
                bool moved = rotation != t.LocalRotation;
                t.LocalRotation = rotation;
                t.MarkDirty(moved);
            }
        }

        public Vector3 eulerAngles
        {
            get => rotation.eulerAngles;
            set => rotation = Quaternion.Euler(value);
        }

        public Vector3 localEulerAngles
        {
            get => localRotation.eulerAngles;
            set => localRotation = Quaternion.Euler(value);
        }

        public Vector3 lossyScale => Hierarchy.LossyScale(TransformNative);

        public Vector3 right
        {
            get => rotation * Vector3.right;
            set => rotation = Quaternion.FromToRotation(Vector3.right, value);
        }

        public Vector3 up
        {
            get => rotation * Vector3.up;
            set => rotation = Quaternion.FromToRotation(Vector3.up, value);
        }

        public Vector3 forward
        {
            get => rotation * Vector3.forward;
            set => rotation = Quaternion.LookRotation(value);
        }

        public Matrix4x4 localToWorldMatrix => TransformNative.LocalToWorld;
        public Matrix4x4 worldToLocalMatrix => TransformNative.WorldToLocal;

        public void SetPositionAndRotation(Vector3 position, Quaternion rotation)
        {
            this.position = position;
            this.rotation = rotation;
        }

        public void SetLocalPositionAndRotation(Vector3 localPosition, Quaternion localRotation)
        {
            this.localPosition = localPosition;
            this.localRotation = localRotation;
        }

        public void GetPositionAndRotation(out Vector3 position, out Quaternion rotation)
        {
            position = this.position;
            rotation = this.rotation;
        }

        public void GetLocalPositionAndRotation(out Vector3 localPosition, out Quaternion localRotation)
        {
            localPosition = this.localPosition;
            localRotation = this.localRotation;
        }

        public bool hasChanged
        {
            get => TransformNative.HasChanged;
            set => TransformNative.HasChanged = value;
        }

        // ---- Space conversions ----

        public Vector3 TransformPoint(Vector3 position) => TransformNative.LocalToWorld.MultiplyPoint3x4(position);
        public Vector3 TransformPoint(float x, float y, float z) => TransformPoint(new Vector3(x, y, z));
        /// Without rotations in the chain, the original's per-level form (Hierarchy.
        /// TryInverseTransformPoint); with them, the worldToLocalMatrix product.
        public Vector3 InverseTransformPoint(Vector3 position)
            => Hierarchy.TryInverseTransformPoint(TransformNative, position, out var local) ? local : TransformNative.WorldToLocal.MultiplyPoint3x4(position);
        public Vector3 InverseTransformPoint(float x, float y, float z) => InverseTransformPoint(new Vector3(x, y, z));

        /// Rotation only, mirrored by the parents' negative scales; lengths stay.
        public Vector3 TransformDirection(Vector3 direction) => Hierarchy.Direction(TransformNative, direction);
        public Vector3 TransformDirection(float x, float y, float z) => TransformDirection(new Vector3(x, y, z));
        public Vector3 InverseTransformDirection(Vector3 direction) => Hierarchy.InverseDirection(TransformNative, direction);
        public Vector3 InverseTransformDirection(float x, float y, float z) => InverseTransformDirection(new Vector3(x, y, z));

        /// Rotation and scale, no translation.
        public Vector3 TransformVector(Vector3 vector) => TransformNative.LocalToWorld.MultiplyVector(vector);
        public Vector3 TransformVector(float x, float y, float z) => TransformVector(new Vector3(x, y, z));
        public Vector3 InverseTransformVector(Vector3 vector) => TransformNative.WorldToLocal.MultiplyVector(vector);
        public Vector3 InverseTransformVector(float x, float y, float z) => InverseTransformVector(new Vector3(x, y, z));

        // Many at once, in place or into another span of that length.
        public void TransformPoints(Span<Vector3> positions) => TransformPoints(positions, positions);
        public void TransformPoints(ReadOnlySpan<Vector3> positions, Span<Vector3> transformedPositions) { Fits(positions, transformedPositions, nameof(TransformPoints)); for (int i = 0; i < positions.Length; i++) transformedPositions[i] = TransformPoint(positions[i]); }
        public void InverseTransformPoints(Span<Vector3> positions) => InverseTransformPoints(positions, positions);
        public void InverseTransformPoints(ReadOnlySpan<Vector3> positions, Span<Vector3> transformedPositions) { Fits(positions, transformedPositions, nameof(InverseTransformPoints)); for (int i = 0; i < positions.Length; i++) transformedPositions[i] = InverseTransformPoint(positions[i]); }
        public void TransformDirections(Span<Vector3> directions) => TransformDirections(directions, directions);
        public void TransformDirections(ReadOnlySpan<Vector3> directions, Span<Vector3> transformedDirections) { Fits(directions, transformedDirections, nameof(TransformDirections)); for (int i = 0; i < directions.Length; i++) transformedDirections[i] = TransformDirection(directions[i]); }
        public void InverseTransformDirections(Span<Vector3> directions) => InverseTransformDirections(directions, directions);
        public void InverseTransformDirections(ReadOnlySpan<Vector3> directions, Span<Vector3> transformedDirections) { Fits(directions, transformedDirections, nameof(InverseTransformDirections)); for (int i = 0; i < directions.Length; i++) transformedDirections[i] = InverseTransformDirection(directions[i]); }
        public void TransformVectors(Span<Vector3> vectors) => TransformVectors(vectors, vectors);
        public void TransformVectors(ReadOnlySpan<Vector3> vectors, Span<Vector3> transformedVectors) { Fits(vectors, transformedVectors, nameof(TransformVectors)); for (int i = 0; i < vectors.Length; i++) transformedVectors[i] = TransformVector(vectors[i]); }
        public void InverseTransformVectors(Span<Vector3> vectors) => InverseTransformVectors(vectors, vectors);
        public void InverseTransformVectors(ReadOnlySpan<Vector3> vectors, Span<Vector3> transformedVectors) { Fits(vectors, transformedVectors, nameof(InverseTransformVectors)); for (int i = 0; i < vectors.Length; i++) transformedVectors[i] = InverseTransformVector(vectors[i]); }

        static void Fits(ReadOnlySpan<Vector3> from, Span<Vector3> to, string method)
        {
            if (from.Length != to.Length) throw new InvalidOperationException($"Both spans passed to Transform.{method}() must be the same length");
        }

        // ---- Movement ----

        public void Translate(Vector3 translation) => Translate(translation, Space.Self);

        public void Translate(Vector3 translation, Space relativeTo)
            => position += relativeTo == Space.World ? translation : TransformDirection(translation);

        public void Translate(float x, float y, float z) => Translate(new Vector3(x, y, z), Space.Self);
        public void Translate(float x, float y, float z, Space relativeTo) => Translate(new Vector3(x, y, z), relativeTo);

        public void Translate(float x, float y, float z, Transform relativeTo) => Translate(new Vector3(x, y, z), relativeTo);

        public void Translate(Vector3 translation, Transform relativeTo)
            => position += relativeTo != null ? relativeTo.TransformDirection(translation) : translation;

        public void Rotate(Vector3 eulers) => Rotate(eulers, Space.Self);

        public void Rotate(Vector3 eulers, Space relativeTo)
        {
            var eulerRot = Quaternion.Euler(eulers.x, eulers.y, eulers.z);
            if (relativeTo == Space.Self) localRotation = localRotation * eulerRot;
            else rotation = eulerRot * rotation;
        }

        public void Rotate(float xAngle, float yAngle, float zAngle) => Rotate(new Vector3(xAngle, yAngle, zAngle), Space.Self);
        public void Rotate(float xAngle, float yAngle, float zAngle, Space relativeTo) => Rotate(new Vector3(xAngle, yAngle, zAngle), relativeTo);

        public void Rotate(Vector3 axis, float angle) => Rotate(axis, angle, Space.Self);

        public void Rotate(Vector3 axis, float angle, Space relativeTo)
        {
            if (relativeTo == Space.Self) RotateAroundWorld(TransformDirection(axis), angle);
            else RotateAroundWorld(axis, angle);
        }

        void RotateAroundWorld(Vector3 worldAxis, float angleDegrees)
            => rotation = Quaternion.AngleAxis(angleDegrees, worldAxis) * rotation;

        public void RotateAround(Vector3 point, Vector3 axis, float angle)
        {
            var q = Quaternion.AngleAxis(angle, axis);
            position = point + q * (position - point);
            RotateAroundWorld(axis, angle);
        }

        public void LookAt(Transform target) => LookAt(target, Vector3.up);

        public void LookAt(Transform target, Vector3 worldUp)
        {
            if (target != null) LookAt(target.position, worldUp);
        }

        public void LookAt(Vector3 worldPosition) => LookAt(worldPosition, Vector3.up);

        public void LookAt(Vector3 worldPosition, Vector3 worldUp)
        {
            var forwardDir = worldPosition - position;
            if (forwardDir.sqrMagnitude < Vector3.kEpsilon * Vector3.kEpsilon) return;
            rotation = Quaternion.LookRotation(forwardDir, worldUp);
        }

        // ---- Hierarchy ----

        public Transform parent
        {
            get => Wrap(TransformNative.Parent);
            set => SetParent(value, true);
        }

        public void SetParent(Transform p) => SetParent(p, true);

        public void SetParent(Transform parent, bool worldPositionStays)
        {
            Threads.AssertMainThread("SetParent");
            Hierarchy.SetParent(TransformNative, parent == null ? null : parent.TransformNative, worldPositionStays);
        }

        public Transform root
        {
            get
            {
                var t = TransformNative;
                while (t.Parent is not null) t = t.Parent;
                return Wrap(t);
            }
        }

        public int childCount => TransformNative.Children.Length;

        public Transform GetChild(int index)
        {
            var children = TransformNative.Children;
            if ((uint)index >= (uint)children.Length) throw new UnityException("Transform child out of bounds");
            return Wrap(children[index]);
        }

        public void DetachChildren()
        {
            foreach (var child in TransformNative.Children) Hierarchy.SetParent(child, null, true);
        }

        public bool IsChildOf(Transform parent)
            => parent != null && Hierarchy.IsAncestorOrSelf(parent.TransformNative, TransformNative);

        /// Finds a descendant by '/'-separated path of child names. As measured in the original
        /// (tools/UnityProbe): an empty path is the transform itself, one trailing '/' is ignored,
        /// and any other empty name ("/a", "a//b", "/") finds nothing, even under a child named "".
        public Transform Find(string n)
        {
            if (n == null) throw new ArgumentNullException("Name cannot be null");
            if (n.Length == 0) return this;
            var parts = (n[^1] == '/' ? n[..^1] : n).Split('/');
            if (Array.IndexOf(parts, "") >= 0) return null;
            return Wrap(Finder.FindPath(TransformNative, parts, 0));
        }

        public int GetSiblingIndex() => Hierarchy.GetSiblingIndex(TransformNative);

        public void SetSiblingIndex(int index)
        {
            Threads.AssertMainThread("SetSiblingIndex");
            Hierarchy.SetSiblingIndex(TransformNative, index);
        }

        public void SetAsFirstSibling() => SetSiblingIndex(0);
        public void SetAsLastSibling() => SetSiblingIndex(int.MaxValue);

        public int hierarchyCount
        {
            get
            {
                var t = TransformNative;
                while (t.Parent is not null) t = t.Parent;
                return Count(t);
                static int Count(Transform x)
                {
                    int n = 1;
                    foreach (var c in x.Children) n += Count(c);
                    return n;
                }
            }
        }

        /// Enumerates the children by index, re-reading the child list at each step.
        public IEnumerator GetEnumerator() => new Enumerator(this);

        sealed class Enumerator(Transform outer) : IEnumerator
        {
            int currentIndex = -1;
            public object Current => outer.GetChild(currentIndex);
            public bool MoveNext() => ++currentIndex < outer.childCount;
            public void Reset() => currentIndex = -1;
        }
    }
}

namespace UnityEngine
{
    public partial class Transform
    {
        /// Sets the local position (RectTransforms also update their anchored position).
        internal virtual void SetLocalPositionInternal(UnityEngine.Vector3 value)
        {
            if (KeepsEqualPosition(value)) return;
            bool moved = value != LocalPosition;
            LocalPosition = value;
            MarkDirty(moved);
        }

        // A local position, rotation or scale set to a value equal to the one held, component by
        // component in float ==, changes nothing the original player reports: hasChanged stays as
        // it was on the transform and below it (tools/UnityProbe `haschanged`, position,
        // localPosition, rotation, localRotation, localScale and eulerAngles; a NaN never equals
        // and always counts as a change). The value is still stored, so a -0 for a +0 reads back
        // as -0; the caches made from its bits go stale then, and nothing else.
        // True when the set is done.

        internal bool KeepsEqualPosition(UnityEngine.Vector3 value)
        {
            var held = LocalPosition;
            if (value.x != held.x || value.y != held.y || value.z != held.z) return false;
            LocalPosition = value;
            if (!SameBits(value, held)) MarkDirty(false, changed: false);
            return true;
        }

        internal bool KeepsEqualScale(UnityEngine.Vector3 value)
        {
            var held = LocalScale;
            if (value.x != held.x || value.y != held.y || value.z != held.z) return false;
            LocalScale = value;
            if (!SameBits(value, held)) MarkDirty(false, changed: false);
            return true;
        }

        internal bool KeepsEqual(UnityEngine.Quaternion value)
        {
            var held = LocalRotation;
            if (value.x != held.x || value.y != held.y || value.z != held.z || value.w != held.w) return false;
            LocalRotation = value;
            if (!SameBits(value.x, held.x) || !SameBits(value.y, held.y) || !SameBits(value.z, held.z) || !SameBits(value.w, held.w))
                MarkDirty(false, changed: false);
            return true;
        }

        static bool SameBits(float a, float b) => System.BitConverter.SingleToInt32Bits(a) == System.BitConverter.SingleToInt32Bits(b);
        static bool SameBits(UnityEngine.Vector3 a, UnityEngine.Vector3 b) => SameBits(a.x, b.x) && SameBits(a.y, b.y) && SameBits(a.z, b.z);
    }
}
