using System.Linq;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    public class HideFlagsMarker : MonoBehaviour { }

    /// FindObjectsByType and its kin with hideFlags set, as measured in the original player (each
    /// HideFlags bit on a Canvas and on its GameObject, read back through FindObjectsByType): an
    /// object with DontSaveInEditor is not found, nor a component of a GameObject with it; the
    /// other bits change nothing. UniverseLib (Unity Explorer) marks its canvases HideAndDontSave.
    public class FindObjectsHideFlagsTests : EngineTest
    {
        static HideFlagsMarker Make(string name)
        {
            var go = new GameObject(name);
            return go.AddComponent<HideFlagsMarker>();
        }

        static string Markers() => string.Join(" ", Object.FindObjectsByType<HideFlagsMarker>(FindObjectsSortMode.InstanceID).Select(m => m.name));

        static bool Found(GameObject go) => Object.FindObjectsByType<GameObject>(FindObjectsSortMode.None).Contains(go);

        [Theory]
        [InlineData(HideFlags.HideInHierarchy)]
        [InlineData(HideFlags.HideInInspector)]
        [InlineData(HideFlags.NotEditable)]
        [InlineData(HideFlags.DontSaveInBuild)]
        [InlineData(HideFlags.DontUnloadUnusedAsset)]
        public void OtherBitsAreFound(HideFlags flags)
        {
            var marker = Make("A");
            marker.hideFlags = flags;
            marker.gameObject.hideFlags = flags;
            Assert.Equal("A", Markers());
            Assert.True(Found(marker.gameObject));
        }

        [Theory]
        [InlineData(HideFlags.DontSaveInEditor)]
        [InlineData(HideFlags.DontSave)]
        [InlineData(HideFlags.HideAndDontSave)]
        public void UnsavedComponentIsNotFound(HideFlags flags)
        {
            Make("A");
            var b = Make("B");
            b.hideFlags = flags;
            Assert.Equal("A", Markers());
            Assert.True(Found(b.gameObject));
            Assert.Equal("A", Object.FindFirstObjectByType<HideFlagsMarker>().name);
        }

        [Fact]
        public void ComponentsOfAnUnsavedGameObjectAreNotFound()
        {
            var a = Make("A");
            a.gameObject.hideFlags = HideFlags.HideAndDontSave;
            var child = Make("Child");
            child.transform.SetParent(a.transform);
            Assert.Equal("Child", Markers());
            Assert.False(Found(a.gameObject));
            Assert.True(Found(child.gameObject));
            Assert.Same(child, Object.FindAnyObjectByType<HideFlagsMarker>());
        }

        [Fact]
        public void FindObjectsOfTypeAllStillFindsThem()
        {
            var a = Make("A");
            a.hideFlags = HideFlags.HideAndDontSave;
            a.gameObject.hideFlags = HideFlags.HideAndDontSave;
            Assert.Contains(a, Resources.FindObjectsOfTypeAll<HideFlagsMarker>());
        }
    }
}
