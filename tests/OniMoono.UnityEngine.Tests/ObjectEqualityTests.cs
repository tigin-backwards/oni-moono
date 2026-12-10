using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using Xunit;
using Object = UnityEngine.Object;

namespace OniMoono.Tests
{
    /// UnityEngine.Object's ==, !=, Equals and GetHashCode, as measured in the original player
    /// (tools/UnityProbe/ObjectEquality.cs, PROBE_SCENARIO=objequality, U60 766861 Linux): an
    /// object equals C# null when it is not alive; two objects are equal only when they are the
    /// same object, alive or not, so a destroyed object equals itself but no other destroyed
    /// object, and two objects that never had a native object are not equal. Destroy leaves an
    /// object alive until it is carried out. GetHashCode is the reference's hash, not the
    /// instance id, and does not change on destruction.
    public class ObjectEqualityTests : EngineTest
    {
        public class Plain : MonoBehaviour { }

        static void Equal(Object x, Object y)
        {
            Assert.True(x == y);
            Assert.False(x != y);
            if ((object)x != null) Assert.True(x.Equals(y));
            if ((object)y != null) Assert.True(y.Equals(x));
        }

        static void NotEqual(Object x, Object y)
        {
            Assert.False(x == y);
            Assert.True(x != y);
            if ((object)x != null) Assert.False(x.Equals(y));
            if ((object)y != null) Assert.False(y.Equals(x));
        }

        static (GameObject A, GameObject B) TwoDead(bool immediate)
        {
            var a = new GameObject("a");
            var b = new GameObject("b");
            if (immediate)
            {
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
            }
            else
            {
                Object.Destroy(a);
                Object.Destroy(b);
                Frame();
            }
            Assert.False(a);
            Assert.False(b);
            return (a, b);
        }

        [Fact]
        public void BothCSharpNullAreEqual()
        {
            GameObject x = null;
            Object y = null;
            Assert.True(x == y);
            Assert.False(x != y);
        }

        [Fact]
        public void LiveObjects()
        {
            var a = new GameObject("a");
            var b = new GameObject("b");
            GameObject none = null;
            Equal(a, a);
            NotEqual(a, b);
            NotEqual(a, none);
            NotEqual(none, a);
            Assert.False(a.Equals(null));
            Assert.False(a.Equals("a"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DestroyedObjects(bool immediate)
        {
            var (a, b) = TwoDead(immediate);
            var live = new GameObject("live");
            GameObject none = null;
            Equal(a, a);
            Equal(a, none);
            Equal(none, a);
            NotEqual(a, b);
            NotEqual(a, live);
            NotEqual(live, a);
            Assert.True(a.Equals(null));
            Assert.False(a.Equals("a"));
            Assert.False(a.Equals(new object()));
        }

        [Fact]
        public void DestroyedComponentsAndTheirGameObjects()
        {
            var a = new GameObject("a");
            var b = new GameObject("b");
            var ca = a.AddComponent<Plain>();
            var cb = b.AddComponent<Plain>();
            Object.DestroyImmediate(a);
            Object.DestroyImmediate(b);
            Assert.False(ca);
            Equal(ca, ca);
            NotEqual(ca, cb);
            NotEqual(ca, a);
            Equal(ca, (Object)null);
        }

        [Fact]
        public void PendingDestroyIsAliveUntilTheEndOfTheFrame()
        {
            var a = new GameObject("a");
            var b = new GameObject("b");
            GameObject none = null;
            Object.Destroy(a);
            Object.Destroy(b);
            Assert.True(a);
            NotEqual(a, none);
            NotEqual(a, b);
            Equal(a, a);
            Frame();
            Equal(a, none);
            NotEqual(a, b);
            Equal(a, a);
        }

        [Fact]
        public void ObjectsWithoutANativeObjectAreEqualOnlyToThemselvesAndNull()
        {
            var n1 = new Plain();
            var n2 = new Plain();
            var live = new GameObject("live");
            var (dead, _) = TwoDead(true);
            Assert.Equal(0, n1.GetInstanceID());
            NotEqual(n1, n2);
            Equal(n1, n1);
            Equal(n1, (Object)null);
            NotEqual(n1, live);
            NotEqual(n1, dead);
            Assert.Equal(RuntimeHelpers.GetHashCode(n1), n1.GetHashCode());
        }

        [Fact]
        public void HashCodeIsTheReferencesAliveOrNot()
        {
            var a = new GameObject("a");
            int hash = a.GetHashCode();
            Assert.Equal(RuntimeHelpers.GetHashCode(a), hash);
            Object.DestroyImmediate(a);
            Assert.Equal(hash, a.GetHashCode());
            Assert.Equal(0, a.GetInstanceID());
        }

        [Fact]
        public void ListSearchesFindTheSameDestroyedObject()
        {
            var (a, b) = TwoDead(false);
            var live = new GameObject("live");
            var list = new List<GameObject> { a, b, null, live, b };
            Assert.Equal(1, list.IndexOf(b));
            Assert.Equal(0, list.IndexOf(a));
            Assert.Equal(2, list.IndexOf(null));
            // The collections' own searches (Assert.Contains would use xunit's comparer).
            bool has = list.Contains(a);
            Assert.True(has);
            Assert.True(list.Remove(b));
            Assert.Equal(4, list.Count);
            Assert.Same(a, list[0]);
            Assert.Same(b, list[3]);
            Assert.True(list.Remove(a));
            has = list.Contains(a);
            Assert.False(has);
            Assert.Same(b, list[2]);
        }

        [Fact]
        public void HashedCollectionsKeepDestroyedObjectsApart()
        {
            var (a, b) = TwoDead(false);
            var set = new HashSet<GameObject> { a };
            bool hasA = set.Contains(a), hasB = set.Contains(b);
            Assert.True(hasA);
            Assert.False(hasB);
            Assert.True(set.Add(b));
            Assert.Equal(2, set.Count);
            var dict = new Dictionary<Object, int> { [a] = 1 };
            Assert.True(dict.ContainsKey(a));
            Assert.False(dict.ContainsKey(b));
            Assert.True(set.Remove(a));
            hasB = set.Contains(b);
            Assert.True(hasB);
        }
    }
}
