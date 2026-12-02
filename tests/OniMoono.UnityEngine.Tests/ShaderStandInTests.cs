using OniMoono.Engine.Assets;
using OniMoono.Engine.Rendering;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// A mod's bundle can carry its own copy of a game shader built for Direct3D 11 alone (Proper
    /// Cyrillic Fonts' TextMeshPro/Distance Field, for its fonts' materials). A device that cannot
    /// draw that copy draws the game's shader of the same name in its place, rather than nothing.
    public class ShaderStandInTests : EngineTest
    {
        const string Name = "TextMeshPro/Distance Field";

        /// The game's shader, read again as a mod's bundle would bring it, with Direct3D 11
        /// programs only (the bundle's registers under the game's name, as loading it does).
        static ShaderNative ModCopy(ShaderNative game)
        {
            var copy = new ShaderNative();
            copy.Bind(game.Data, null);
            copy.Platforms = [ShaderNative.D3D11Platform];
            copy.HasOpenGLCorePrograms = false;
            return copy;
        }

        [Fact]
        public void AModCopyWithoutTheDevicesProgramsDrawsAsTheGamesShader()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            var game = (ShaderNative)Shader.Find(Name).NativeOrThrow;
            var copy = ModCopy(game);
            try
            {
                var device = new RecordingDevice();
                Assert.False(device.Supports(copy));
                Assert.Same(game, copy.DrawnBy(device));
                Assert.True(copy.TryDrawn(out var drawn));
                Assert.Same(game, drawn);
                // The game's own shader draws as itself.
                Assert.Same(game, game.DrawnBy(device));
            }
            finally
            {
                ShaderRegistry.Unregister(copy);
            }
        }

        [Fact]
        public void TheAnswerIsKnownOffTheMainThreadOnlyOnceAsked()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            var copy = ModCopy((ShaderNative)Shader.Find(Name).NativeOrThrow);
            try
            {
                Assert.False(copy.TryDrawn(out _));
            }
            finally
            {
                ShaderRegistry.Unregister(copy);
            }
        }

        /// A device that draws the mod's copy draws it (the Direct3D 11 device: a test device
        /// that reads OpenGL Core programs, given a copy that has them), as the original does.
        [Fact]
        public void ADeviceThatDrawsTheModCopyKeepsIt()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            var copy = ModCopy((ShaderNative)Shader.Find(Name).NativeOrThrow);
            try
            {
                copy.HasOpenGLCorePrograms = true;
                Assert.Same(copy, copy.DrawnBy(new RecordingDevice()));
            }
            finally
            {
                ShaderRegistry.Unregister(copy);
            }
        }

        /// A shader the game has no namesake for stays itself (and draws nothing).
        [Fact]
        public void AShaderWithoutANamesakeStaysItself()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            var copy = ModCopy((ShaderNative)Shader.Find(Name).NativeOrThrow);
            ShaderRegistry.Unregister(copy);
            copy.ShaderName = "Mod/Not A Game Shader";
            Assert.Same(copy, copy.DrawnBy(new RecordingDevice()));
        }
    }
}
