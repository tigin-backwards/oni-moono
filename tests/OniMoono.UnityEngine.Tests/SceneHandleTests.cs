using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;
using Xunit;

namespace OniMoono.Tests
{
    // Scene.handle is a SceneHandle, as in Unity 6.3, which converts to and from int and uint; mods
    // built against the game's assemblies call these (Unity Explorer's scene list). Unity Explorer
    // also finds the DontDestroyOnLoad scene through the internal Scene.GetNameInternal.
    public class SceneHandleTests : EngineTest
    {
        [Fact]
        public void HandleConvertsToAndFromIntegers()
        {
            var go = new GameObject("kept");
            Object.DontDestroyOnLoad(go);
            Scene kept = go.scene;
            Assert.True(kept.handle == (SceneHandle)(-12));
            Assert.Equal(-12, (int)kept.handle);
            Assert.Equal(unchecked((uint)-12), (uint)kept.handle);
            Assert.True(SceneManager.GetActiveScene().handle != kept.handle);
            Assert.Equal(0, (int)SceneHandle.None);
            Assert.Equal(kept.handle.GetHashCode(), kept.GetHashCode());
        }

        [Fact]
        public void GetNameInternalNamesAScene()
        {
            var method = typeof(Scene).GetMethod("GetNameInternal", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(method);
            Assert.Equal("DontDestroyOnLoad", method.Invoke(null, [(SceneHandle)(-12)]));
            Assert.Equal(SceneManager.GetActiveScene().name, method.Invoke(null, [SceneManager.GetActiveScene().handle]));
        }
    }
}
