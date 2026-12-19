using System;
using System.Collections.Generic;
using OniMoono.Engine;
using OniMoono.Engine.Assets;

namespace UnityEngine.SceneManagement
{
    public partial struct Scene
    {
        // Unity's field: the scene handle.
        private SceneHandle m_Handle;

        internal Scene(SceneRecord record) => m_Handle = new SceneHandle(record?.Handle ?? 0);

        /// Unity's internal name lookup by handle; Unity Explorer calls it by reflection with the
        /// DontDestroyOnLoad scene's handle (-12).
        internal static string GetNameInternal(SceneHandle sceneHandle) => new Scene { m_Handle = sceneHandle }.name;

        internal SceneRecord Record
        {
            get
            {
                int h = m_Handle.m_Value;
                if (h == Scenes.DontDestroyOnLoadScene.Handle) return Scenes.DontDestroyOnLoadScene;
                foreach (var s in Scenes.Loaded) if (s.Handle == h) return s;
                return null;
            }
        }

        public SceneHandle handle => m_Handle;
        public bool IsValid() => Record != null;
        public string name => Record?.Name;
        public string path => Record?.Path;
        public int buildIndex => Record?.BuildIndex ?? -1;
        public bool isLoaded => Record?.IsLoaded ?? false;
        public int rootCount => Record?.Roots.Count ?? 0;

        public GameObject[] GetRootGameObjects()
        {
            var list = new List<GameObject>();
            GetRootGameObjects(list);
            return list.ToArray();
        }

        public void GetRootGameObjects(List<GameObject> rootGameObjects)
        {
            var record = Record;
            if (record == null) throw new ArgumentException("The scene is invalid.");
            if (!record.IsLoaded) throw new ArgumentException("The scene is not loaded.");
            rootGameObjects.Clear();
            foreach (var go in record.Roots) rootGameObjects.Add((GameObject)go.Managed);
        }

        public static bool operator ==(Scene lhs, Scene rhs) => lhs.handle == rhs.handle;
        public static bool operator !=(Scene lhs, Scene rhs) => lhs.handle != rhs.handle;
        public override bool Equals(object other) => other is Scene s && s.handle == handle;
        public override int GetHashCode() => m_Handle.GetHashCode();
    }

    public partial class SceneManager
    {
        public static int sceneCount => Scenes.Loaded.Count;

        /// The scenes in the player's build settings (Unity Explorer lists them by index): 3 in
        /// the game (launchscene, frontend, backend), from any thread (UnityProbe apigaps "scenes").
        public static int sceneCountInBuildSettings => ProjectSettings.BuildScenes.Count;

        public static event Events.UnityAction<Scene, LoadSceneMode> sceneLoaded;
        public static event Events.UnityAction<Scene> sceneUnloaded;
        public static event Events.UnityAction<Scene, Scene> activeSceneChanged;

        // As measured in the original player, in one frame: sceneUnloaded for the scene a single
        // load replaces (still valid while it runs), activeSceneChanged from it (no longer valid) to
        // the new scene (loaded), then sceneLoaded. Unity calls them from native code, which logs a
        // handler's exception and goes on.
        internal static void RaiseSceneUnloaded(SceneRecord scene) => Raise(() => sceneUnloaded?.Invoke(new Scene(scene)));

        internal static void RaiseActiveSceneChanged(Scene previous, SceneRecord scene) => Raise(() => activeSceneChanged?.Invoke(previous, new Scene(scene)));

        internal static void RaiseSceneLoaded(SceneRecord scene) => Raise(() => sceneLoaded?.Invoke(new Scene(scene), LoadSceneMode.Single));

        static void Raise(Action raise)
        {
            try { raise(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        public static Scene GetActiveScene() => new(Scenes.Active);

        /// The loaded scene of a build index, an invalid scene when it is not loaded. Measured in
        /// the original (UnityProbe apigaps "scenes"): an index outside the build settings throws.
        public static Scene GetSceneByBuildIndex(int buildIndex)
        {
            if (buildIndex < 0 || buildIndex >= ProjectSettings.BuildScenes.Count)
                throw new ArgumentException($"GetSceneByBuildIndex: Invalid build index: {buildIndex}\nTo add a scene to the build settings use the menu File->Build Settings...");
            foreach (var s in Scenes.Loaded) if (s.BuildIndex == buildIndex) return new(s);
            return default;
        }

        /// A loaded scene by its place among them. Out of range, the original player throws
        /// IndexOutOfRangeException with this message (UnityProbe's frametiming).
        public static Scene GetSceneAt(int index)
        {
            if (index < 0 || index >= Scenes.Loaded.Count) throw new IndexOutOfRangeException($"Scene index \"{index}\" is out of range.");
            return new(Scenes.Loaded[index]);
        }

        /// Single-mode load; completes at the start of the next frame.
        public static void LoadScene(string sceneName)
        {
            Threads.AssertMainThread("LoadScene");
            int index = SceneLoader.BuildIndexOf(sceneName);
            if (index < 0)
            {
                Debug.LogError($"Scene '{sceneName}' couldn't be loaded because it has not been added to the build settings or the AssetBundle has not been loaded.");
                return;
            }
            SceneLoader.Request(index);
        }

        public static void LoadScene(int sceneBuildIndex)
        {
            Threads.AssertMainThread("LoadScene");
            SceneLoader.Request(sceneBuildIndex);
        }
    }

    /// Build settings lookups. Unity Explorer finds the type by name and lists each build
    /// scene's path.
    public static partial class SceneUtility
    {
        /// The build scene's path, "" for an index outside the build settings.
        public static string GetScenePathByBuildIndex(int buildIndex)
        {
            var scenes = ProjectSettings.BuildScenes;
            return buildIndex >= 0 && buildIndex < scenes.Count ? scenes[buildIndex] : "";
        }

        /// The build index of the scene at `scenePath` or of that name, -1 when no build scene has
        /// it (null and "" included).
        public static int GetBuildIndexByScenePath(string scenePath) => SceneLoader.BuildIndexOf(scenePath);
    }
}
