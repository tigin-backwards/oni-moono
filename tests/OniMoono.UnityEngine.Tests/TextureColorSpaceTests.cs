using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Xunit;

namespace OniMoono.Tests
{
    /// Texture.isDataSRGB as measured in the original (UnityProbe's apigaps "srgb", the game's
    /// gamma color space). All Duplicants is black!!! picks its copies' color space by it.
    public class TextureColorSpaceTests : EngineTest
    {
        /// The color space comes from the project's player settings, loaded here.
        public TextureColorSpaceTests()
        {
            OniMoono.Engine.Assets.AssetSystem.Initialize(GameInstall.DataDir);
            OniMoono.Engine.Assets.ProjectSettings.Load();
        }

        [Fact]
        public void AScriptsTextureIsSrgbUnlessMadeLinear()
        {
            Assert.Equal(ColorSpace.Gamma, QualitySettings.activeColorSpace);
            Assert.True(new Texture2D(4, 4).isDataSRGB);
            Assert.True(new Texture2D(4, 4, TextureFormat.RGBA32, false).isDataSRGB);
            Assert.True(new Texture2D(4, 4, TextureFormat.RGBA32, false, false).isDataSRGB);
            Assert.False(new Texture2D(4, 4, TextureFormat.RGBA32, false, true).isDataSRGB);
            Assert.False(new Texture2D(4, 4, TextureFormat.RGBA32, true, true).isDataSRGB);
            Assert.False(new Texture2D(4, 4, TextureFormat.RGB24, false, true).isDataSRGB);
            // Whatever the format holds.
            Assert.True(new Texture2D(4, 4, TextureFormat.RFloat, false, false).isDataSRGB);
            Assert.True(new Texture2D(4, 4, TextureFormat.Alpha8, false, false).isDataSRGB);
            Assert.True(new Texture2D(4, 4, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None).isDataSRGB);
            Assert.False(new Texture2D(4, 4, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None).isDataSRGB);
        }

        [Fact]
        public void ReinitializeKeepsIt()
        {
            var linear = new Texture2D(4, 4, TextureFormat.RGBA32, false, true);
            linear.Reinitialize(8, 8);
            Assert.False(linear.isDataSRGB);
            var srgb = new Texture2D(4, 4);
            srgb.Reinitialize(8, 8);
            Assert.True(srgb.isDataSRGB);
        }

        [Fact]
        public void ALoadedTextureHasItsFilesColorSpace()
        {
            Assert.True(TextureQualityTests.Asset(8, 8, TextureFormat.RGBA32, 1, readable: false, colorSpace: 1).isDataSRGB);
            Assert.False(TextureQualityTests.Asset(8, 8, TextureFormat.RGBA32, 1, readable: false, colorSpace: 0).isDataSRGB);
        }

        [Fact]
        public void ARenderTextureIsNeverSrgbInGammaSpace()
        {
            foreach (RenderTextureReadWrite rw in Enum.GetValues(typeof(RenderTextureReadWrite)))
            {
                var rt = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGB32, rw);
                Assert.False(rt.isDataSRGB);
                rt.Create();
                Assert.False(rt.isDataSRGB);
                rt.Release();
                var temporary = RenderTexture.GetTemporary(4, 4, 0, RenderTextureFormat.ARGB32, rw);
                Assert.False(temporary.isDataSRGB);
                RenderTexture.ReleaseTemporary(temporary);
            }
            Assert.False(new RenderTexture(4, 4, 0).isDataSRGB);
            Assert.False(new RenderTexture(4, 4, 0, GraphicsFormat.R8G8B8A8_SRGB).isDataSRGB);
        }

        /// UnityProbe apigaps "tempsrgb": a temporary asking for sRGB is UNorm and reports no
        /// sRGB, like the others, so a released one of any mode serves any other; a descriptor
        /// set to sRGB stays UNorm.
        [Fact]
        public void ATemporaryIsUnormWhateverItsReadWrite()
        {
            foreach (RenderTextureReadWrite rw in Enum.GetValues(typeof(RenderTextureReadWrite)))
            {
                var temporary = RenderTexture.GetTemporary(4, 4, 0, RenderTextureFormat.ARGB32, rw);
                Assert.Equal((false, GraphicsFormat.R8G8B8A8_UNorm, false, GraphicsFormat.R8G8B8A8_UNorm),
                    (temporary.sRGB, temporary.graphicsFormat, temporary.descriptor.sRGB, temporary.descriptor.graphicsFormat));
                RenderTexture.ReleaseTemporary(temporary);
                var half = RenderTexture.GetTemporary(4, 4, 0, RenderTextureFormat.ARGBHalf, rw);
                Assert.Equal((false, GraphicsFormat.R16G16B16A16_SFloat), (half.sRGB, half.graphicsFormat));
                RenderTexture.ReleaseTemporary(half);
            }
            var modes = new[] { RenderTextureReadWrite.sRGB, RenderTextureReadWrite.Linear, RenderTextureReadWrite.Default };
            foreach (var a in modes)
                foreach (var b in modes)
                {
                    var first = RenderTexture.GetTemporary(12, 12, 0, RenderTextureFormat.ARGB32, a);
                    RenderTexture.ReleaseTemporary(first);
                    var second = RenderTexture.GetTemporary(12, 12, 0, RenderTextureFormat.ARGB32, b);
                    Assert.Same(first, second);
                    RenderTexture.ReleaseTemporary(second);
                }
            var desc = new RenderTextureDescriptor(4, 4, RenderTextureFormat.ARGB32, 0) { sRGB = true };
            Assert.Equal((false, GraphicsFormat.R8G8B8A8_UNorm), (desc.sRGB, desc.graphicsFormat));
            var fromDesc = RenderTexture.GetTemporary(desc);
            Assert.Equal((false, GraphicsFormat.R8G8B8A8_UNorm), (fromDesc.sRGB, fromDesc.graphicsFormat));
            RenderTexture.ReleaseTemporary(fromDesc);
        }

        [Fact]
        public void ReadableFromAWorkerThreadNotOnceDestroyed()
        {
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false, true);
            bool? read = null;
            var thread = new Thread(() => read = t.isDataSRGB);
            thread.Start();
            thread.Join();
            Assert.False(read);
            UnityEngine.Object.DestroyImmediate(t);
            Assert.Throws<NullReferenceException>(() => t.isDataSRGB);
        }
    }
}
