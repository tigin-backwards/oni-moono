using System.Collections.Generic;
using OniMoono.Engine.Assets;
using OniMoono.Engine.Rendering;
using UnityEngine;
using Xunit;
using Object = UnityEngine.Object;

namespace OniMoono.Tests
{
    /// Resources.UnloadAsset: a texture's texels are freed, the object stays valid, and its next
    /// use reads it from the asset file again.
    public class UnloadAssetTests : EngineTest
    {
        // resources.assets: the first vista's outline (U60's VistaLayers loads and unloads these).
        static Texture2D LoadVistaTexture()
        {
            var id = TmpTestSupport.FindId("resources.assets", "outline_0", typeof(Texture2D));
            return (Texture2D)ObjectLoader.Load(AssetSystem.Get("resources.assets"), id);
        }

        static TexelTextureNative NativeOf(Texture2D t) => (TexelTextureNative)t.Native;

        [Fact]
        public void TexelsAreFreedAndReadAgainOnNextUse()
        {
            var texture = LoadVistaTexture();
            var native = NativeOf(texture);
            byte[] before = native.Memory.Span.ToArray();
            int id = texture.GetInstanceID();
            long live = PixelMemory.LiveBytes;

            Resources.UnloadAsset(texture);

            Assert.True(native.Unloaded);
            Assert.True(PixelMemory.LiveBytes <= live - before.Length);
            // The object stays valid, with its id and description.
            Assert.True(texture != null);
            Assert.Equal(id, texture.GetInstanceID());
            Assert.True(texture.width > 0);
            Assert.Equal(before, native.Memory.Span.ToArray());
            Assert.False(native.Unloaded);
        }

        [Fact]
        public void LoadingAgainGivesTheSameObject()
        {
            var texture = LoadVistaTexture();
            Resources.UnloadAsset(texture);
            Assert.Same(texture, LoadVistaTexture());
            Assert.True(NativeOf(texture).HasTexels);
        }

        [Fact]
        public void ReloadBringsBackTheFilesSettings()
        {
            var texture = LoadVistaTexture();
            var mode = texture.filterMode;
            var changed = mode == FilterMode.Point ? FilterMode.Bilinear : FilterMode.Point;
            texture.filterMode = changed;
            Resources.UnloadAsset(texture);
            _ = NativeOf(texture).Memory;
            Assert.Equal(mode, texture.filterMode);
        }

        [Fact]
        public void TexelsHandedToAnUploadComeFromTheFile()
        {
            GameInstall.RequirePayloads();
            var texture = LoadVistaTexture();
            var native = NativeOf(texture);
            byte[] before = native.Memory.Span.ToArray();
            Resources.UnloadAsset(texture);
            Assert.True(native.TexelsUnread);
            var (memory, source) = native.DetachTexels();
            var bytes = memory != null ? memory.Span.ToArray() : source.Value.Read();
            Assert.Equal(before, bytes);
            // The texture is shared with the other tests (the loader hands out one object per
            // asset): unloaded again, its next use reads the file instead of finding no texels.
            Resources.UnloadAsset(texture);
            Assert.Equal(before, native.Memory.Span.ToArray());
        }

        [Fact]
        public void TexturesMadeAtRunTimeKeepTheirTexels()
        {
            var texture = new Texture2D(4, 4);
            texture.SetPixel(1, 1, Color.red);
            texture.Apply();
            Resources.UnloadAsset(texture);
            Assert.False(NativeOf(texture).Unloaded);
            Assert.Equal(Color.red, texture.GetPixel(1, 1));
            Object.DestroyImmediate(texture);
        }

        [Fact]
        public void ADestroyedUnloadedTextureIsNotReadAgain()
        {
            var texture = LoadVistaTexture();
            var native = NativeOf(texture);
            Resources.UnloadAsset(texture);
            Object.DestroyImmediate(texture, true);
            Assert.False(native.Unloaded);
            Assert.False(native.HasTexels);
        }

        const string NotAsset = "UnloadAsset can only be used on assets;";
        const string NotIndividual = "UnloadAsset may only be used on individual assets and can not be used on GameObject's / Components / AssetBundles or GameManagers";

        static List<(string Message, LogType Type)> LogsOf(Object o)
        {
            var logs = new List<(string, LogType)>();
            void OnLog(string message, string trace, LogType type) => logs.Add((message, type));
            Application.logMessageReceived += OnLog;
            try { Resources.UnloadAsset(o); }
            finally { Application.logMessageReceived -= OnLog; }
            return logs;
        }

        /// Measured in the original (UnityProbe apigaps, part unload): logged, not thrown, and
        /// the object lives on.
        [Fact]
        public void ObjectsMadeAtRunTimeAreRefusedWithAnError()
        {
            var texture = new Texture2D(4, 4);
            var sprite = Sprite.Create(texture, new Rect(0, 0, 4, 4), Vector2.zero);
            var go = new GameObject("not an asset");
            var clone = Object.Instantiate(LoadVistaTexture());
            foreach (var o in new Object[] { sprite, texture, go, go.transform, clone, ScriptableObject.CreateInstance<ScriptableObject>() })
            {
                Assert.Equal((NotAsset, LogType.Error), Assert.Single(LogsOf(o)));
                Assert.True(o != null);
            }
            Object.DestroyImmediate(go);
            Object.DestroyImmediate(sprite);
            Object.DestroyImmediate(texture);
            Object.DestroyImmediate(clone);
        }

        [Fact]
        public void NullDestroyedObjectsAndAssetsLogNothing()
        {
            Assert.Empty(LogsOf(null));
            var gone = new Texture2D(4, 4);
            Object.DestroyImmediate(gone);
            Assert.Empty(LogsOf(gone));
            Assert.Empty(LogsOf(LoadVistaTexture()));
            var id = TmpTestSupport.FindId("resources.assets", "outline_0", typeof(Sprite));
            Assert.Empty(LogsOf(ObjectLoader.Load(AssetSystem.Get("resources.assets"), id)));
        }

        [Fact]
        public void PrefabsAndTheirComponentsAreNotIndividualAssets()
        {
            TmpTestSupport.LoadGameData();
            var file = AssetSystem.Get("resources.assets");
            GameObject prefab = null;
            foreach (var info in file.Objects)
                if (file.TypeOf(info).ClassId == 1 && ObjectLoader.Load(file, info.PathId) is GameObject { name: not "" } go) { prefab = go; break; }
            Assert.NotNull(prefab);
            Assert.Equal((NotIndividual, LogType.Error), Assert.Single(LogsOf(prefab)));
            Assert.Equal((NotIndividual, LogType.Error), Assert.Single(LogsOf(prefab.transform)));
        }
    }
}
