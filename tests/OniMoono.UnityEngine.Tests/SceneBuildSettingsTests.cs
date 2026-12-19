using System;
using UnityEngine.SceneManagement;
using Xunit;

namespace OniMoono.Tests
{
    /// The build settings' scenes as measured in the original (UnityProbe apigaps "scenes"):
    /// Unity Explorer lists SceneUtility.GetScenePathByBuildIndex for each of
    /// SceneManager.sceneCountInBuildSettings.
    public class SceneBuildSettingsTests : EngineTest
    {
        public SceneBuildSettingsTests()
        {
            OniMoono.Engine.Assets.AssetSystem.Initialize(GameInstall.DataDir);
            OniMoono.Engine.Assets.ProjectSettings.Load();
        }

        [Fact]
        public void TheGamesThreeBuildScenes()
        {
            Assert.Equal(3, SceneManager.sceneCountInBuildSettings);
            Assert.Equal("Assets/scenes/launchscene.unity", SceneUtility.GetScenePathByBuildIndex(0));
            Assert.Equal("Assets/scenes/frontend.unity", SceneUtility.GetScenePathByBuildIndex(1));
            Assert.Equal("Assets/scenes/backend.unity", SceneUtility.GetScenePathByBuildIndex(2));
            Assert.Equal("", SceneUtility.GetScenePathByBuildIndex(3));
            Assert.Equal("", SceneUtility.GetScenePathByBuildIndex(-1));
            Assert.Equal(1, SceneUtility.GetBuildIndexByScenePath("Assets/scenes/frontend.unity"));
            Assert.Equal(1, SceneUtility.GetBuildIndexByScenePath("frontend"));
            Assert.Equal(-1, SceneUtility.GetBuildIndexByScenePath("Assets/scenes/nope.unity"));
            Assert.Equal(-1, SceneUtility.GetBuildIndexByScenePath(""));
            Assert.Equal(-1, SceneUtility.GetBuildIndexByScenePath(null));
        }

        [Fact]
        public void GetSceneByBuildIndexOfAnUnloadedOrUnknownScene()
        {
            Assert.False(SceneManager.GetSceneByBuildIndex(2).IsValid());
            Assert.Equal(-1, SceneManager.GetSceneByBuildIndex(2).buildIndex);
            var e = Assert.Throws<ArgumentException>(() => SceneManager.GetSceneByBuildIndex(3));
            Assert.Equal("GetSceneByBuildIndex: Invalid build index: 3\nTo add a scene to the build settings use the menu File->Build Settings...", e.Message);
        }
    }
}
