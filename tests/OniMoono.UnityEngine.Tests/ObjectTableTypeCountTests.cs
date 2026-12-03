using System;
using System.Linq;
using System.Runtime.CompilerServices;
using OniMoono.Engine;
using UnityEngine;
using Xunit;
using Object = UnityEngine.Object;

namespace OniMoono.Tests
{
    /// The object table's counts by type (ObjectTable.CountsByType), which the memory line names
    /// the largest and fastest-growing of: kept as objects are registered, destroyed and unloaded.
    public class ObjectTableTypeCountTests : EngineTest
    {
        // Types of this class only, so tests running beside it change none of their counts.
        sealed class CountedBehaviour : MonoBehaviour
        {
        }

        sealed class CountedAsset : ScriptableObject
        {
        }

        static int CountOf(Type type) => ObjectTable.CountsByType().Where(c => c.Type == type).Select(c => c.Count).SingleOrDefault();

        [Fact]
        public void CountsFollowCreationAndDestruction()
        {
            var go = new GameObject("counted");
            var components = Enumerable.Range(0, 3).Select(_ => go.AddComponent<CountedBehaviour>()).ToArray();
            Assert.Equal(3, CountOf(typeof(CountedBehaviour)));
            Object.DestroyImmediate(components[0]);
            Assert.Equal(2, CountOf(typeof(CountedBehaviour)));
            Object.DestroyImmediate(go);
            Assert.Equal(0, CountOf(typeof(CountedBehaviour)));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void CreateAndDrop()
        {
            for (int i = 0; i < 4; i++) ScriptableObject.CreateInstance<CountedAsset>();
        }

        [Fact]
        public void UnloadedObjectsLeaveTheCounts()
        {
            CreateAndDrop();
            Assert.Equal(4, CountOf(typeof(CountedAsset)));
            Resources.UnloadUnusedAssets();
            Assert.Equal(0, CountOf(typeof(CountedAsset)));
        }
    }
}
