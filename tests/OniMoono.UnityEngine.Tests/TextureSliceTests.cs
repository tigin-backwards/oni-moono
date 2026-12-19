using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Xunit;

namespace OniMoono.Tests
{
    /// Texture2DArray, Cubemap and a Texture2D's Instantiate as measured in the original
    /// (UnityProbe apigaps "texarray", "cubemap" and "texclone", the game's gamma color space).
    public class TextureSliceTests : EngineTest
    {
        public TextureSliceTests()
        {
            OniMoono.Engine.Assets.AssetSystem.Initialize(GameInstall.DataDir);
            OniMoono.Engine.Assets.ProjectSettings.Load();
        }

        static List<(string Message, LogType Type)> Logged(Action action)
        {
            var logged = new List<(string, LogType)>();
            Application.LogCallback main = (m, s, t) => logged.Add((m, t));
            Application.logMessageReceived += main;
            try { action(); }
            finally { Application.logMessageReceived -= main; }
            return logged;
        }

        static void Throws<T>(string message, Action action) where T : Exception
            => Assert.Equal(message, Assert.Throws<T>(action).Message);

        [Fact]
        public void ArrayConstructorsDescribeTheTexture()
        {
            var a = new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, true);
            Assert.Equal((4, 4, 2, 3, TextureFormat.RGBA32, true, true), (a.width, a.height, a.depth, a.mipmapCount, a.format, a.isReadable, a.isDataSRGB));
            Assert.Equal(TextureDimension.Tex2DArray, a.dimension);
            Assert.Equal((TextureWrapMode.Repeat, FilterMode.Bilinear), (a.wrapModeU, a.filterMode));
            Assert.Equal(1, new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, false).mipmapCount);
            Assert.False(new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, false, true).isDataSRGB);
            var rgb = new Texture2DArray(8, 4, 3, TextureFormat.RGB24, 2, true);
            Assert.Equal((8, 4, 3, 2, TextureFormat.RGB24, false), (rgb.width, rgb.height, rgb.depth, rgb.mipmapCount, rgb.format, rgb.isDataSRGB));
            var srgb = new Texture2DArray(4, 4, 2, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None);
            Assert.Equal((true, 1), (srgb.isDataSRGB, srgb.mipmapCount));
            Assert.Equal(1, new Texture2DArray(4, 4, 2, DefaultFormat.HDR, TextureCreationFlags.None).mipmapCount);
            var unorm = new Texture2DArray(4, 4, 2, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.MipChain);
            Assert.Equal((3, false, TextureFormat.RGBA32), (unorm.mipmapCount, unorm.isDataSRGB, unorm.format));
            Assert.Equal(2, new Texture2DArray(4, 4, 2, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.MipChain, 2).mipmapCount);
            Assert.False(new Texture2DArray(4, 4, 2, DefaultFormat.LDR, TextureCreationFlags.None).isDataSRGB);
            Assert.Equal(TextureFormat.RGBAHalf, new Texture2DArray(4, 4, 2, DefaultFormat.HDR, TextureCreationFlags.None).format);
            Assert.True(new Texture2DArray(4, 4, 2, TextureFormat.RFloat, false).isDataSRGB);
            Assert.Equal(3, new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, 9, false).mipmapCount);
            Assert.Equal(-1, Texture2DArray.allSlices);
        }

        [Fact]
        public void ArrayOfNoSizeLogsAndThrows()
        {
            const string failed = "Failed to create 2D array texture because of invalid parameters.";
            Assert.Equal([("Texture is 2D array but arrayLength is 0 or less.", LogType.Error)],
                Logged(() => Throws<UnityException>(failed, () => new Texture2DArray(4, 4, 0, TextureFormat.RGBA32, false))));
            Assert.Equal([("Texture must have width greater than 0.", LogType.Error)],
                Logged(() => Throws<UnityException>(failed, () => new Texture2DArray(0, 4, 2, TextureFormat.RGBA32, false))));
            Assert.Equal([("Texture must have width greater than 0.", LogType.Error)],
                Logged(() => Throws<UnityException>(failed, () => new Texture2DArray(-1, 4, 2, TextureFormat.RGBA32, false))));
        }

        [Fact]
        public void ArrayTexelsByElementAndMip()
        {
            var a = new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, true) { name = "arr" };
            Assert.All(a.GetPixels(0), c => Assert.Equal(Color.white, c));
            Assert.All(a.GetPixels32(1, 1), c => Assert.Equal(new Color32(255, 255, 255, 255), c));
            Assert.Equal(16, a.GetPixels(0).Length);
            var red = Enumerable.Repeat(Color.red, 16).ToArray();
            a.SetPixels(red, 0);
            a.SetPixels32(Enumerable.Repeat(new Color32(0, 0, 255, 128), 16).ToArray(), 1);
            Assert.All(a.GetPixels(0), c => Assert.Equal(Color.red, c));
            Assert.All(a.GetPixels32(1), c => Assert.Equal(new Color32(0, 0, 255, 128), c));
            Assert.All(a.GetPixels(0, 1), c => Assert.Equal(Color.white, c));
            a.Apply();
            Assert.All(a.GetPixels(0, 1), c => Assert.Equal(Color.red, c));
            Assert.Equal([new Color32(0, 0, 255, 128)], a.GetPixels32(1, 2));
            a.SetPixels(Enumerable.Repeat(Color.green, 4).ToArray(), 1, 1);
            Assert.All(a.GetPixels32(1, 1), c => Assert.Equal(new Color32(0, 255, 0, 255), c));
            a.SetPixels(red, 1);
            a.Apply(false);
            Assert.All(a.GetPixels32(1, 1), c => Assert.Equal(new Color32(0, 255, 0, 255), c));
            a.SetPixels(new Color[20], 0);
            Assert.All(a.GetPixels32(0), c => Assert.Equal(new Color32(0, 0, 0, 0), c));
            var f = new Texture2DArray(2, 2, 1, TextureFormat.RFloat, false);
            f.SetPixels(Enumerable.Repeat(new Color(0.25f, 0.5f, 0.75f, 0.5f), 4).ToArray(), 0);
            Assert.All(f.GetPixels(0), c => Assert.Equal(new Color(0.25f, 1f, 1f, 1f), c));
        }

        [Fact]
        public void ArrayErrorsNameTheMemberAndTexture()
        {
            var a = new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, true) { name = "arr" };
            Throws<ArgumentException>("Texture2DArray.SetPixels: size of data to be filled was larger than the size of data available in the source array. (Texture 'arr')", () => a.SetPixels(new Color[3], 0));
            Throws<ArgumentException>("Texture2DArray.SetPixels32: size of data to be filled was larger than the size of data available in the source array. (Texture 'arr')", () => a.SetPixels32(new Color32[3], 0));
            Throws<ArgumentException>("Texture2DArray.SetPixels: one of the arguments is not valid. (Texture 'arr')", () => a.SetPixels(null, 0));
            foreach (int element in new[] { 2, -1 })
            {
                Throws<ArgumentException>("Texture2DArray.GetPixels: invalid array element. (Texture 'arr')", () => a.GetPixels(element));
                Throws<ArgumentException>("Texture2DArray.SetPixels: invalid array element. (Texture 'arr')", () => a.SetPixels(new Color[16], element));
            }
            Throws<ArgumentException>("Texture2DArray.GetPixels: invalid mipmap level. (Texture 'arr')", () => a.GetPixels(0, 3));
            Throws<ArgumentException>("Texture2DArray.SetPixels: invalid mipmap level. (Texture 'arr')", () => a.SetPixels(new Color[16], 0, 3));
            Throws<ArgumentException>("Texture2DArray.SetPixels: texture uses an unsupported format. (Texture '')",
                () => new Texture2DArray(4, 4, 1, TextureFormat.DXT5, false).SetPixels(new Color[16], 0));
            a.Apply(false, true);
            Assert.False(a.isReadable);
            Throws<ArgumentException>("Texture2DArray.GetPixels: texture data is either not readable, corrupted or does not exist. (Texture 'arr')", () => a.GetPixels(0));
            Throws<ArgumentException>("Texture2DArray.SetPixels: texture data is either not readable, corrupted or does not exist. (Texture 'arr')", () => a.SetPixels(new Color[16], 0));
            Throws<UnityException>("Texture 'arr' is not readable, the texture memory can not be accessed from scripts. You can make the texture readable in the Texture Import Settings.", () => a.Apply());
            UnityEngine.Object.DestroyImmediate(a);
            Assert.Throws<NullReferenceException>(() => a.depth);
        }

        [Fact]
        public void ArrayInstantiateCopiesSettingsAndTexels()
        {
            var a = new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, true) { name = "arr", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point };
            a.SetPixels(Enumerable.Repeat(Color.red, 16).ToArray(), 1);
            var copy = UnityEngine.Object.Instantiate(a);
            Assert.Equal(("arr(Clone)", 4, 4, 2, 3, true, true), (copy.name, copy.width, copy.height, copy.depth, copy.mipmapCount, copy.isReadable, copy.isDataSRGB));
            Assert.Equal((TextureWrapMode.Clamp, FilterMode.Point), (copy.wrapModeV, copy.filterMode));
            Assert.All(copy.GetPixels(1), c => Assert.Equal(Color.red, c));
            copy.SetPixels(new Color[16], 1);
            Assert.All(a.GetPixels(1), c => Assert.Equal(Color.red, c));
        }

        [Fact]
        public void CubemapConstructorsDescribeTheTexture()
        {
            var c = new Cubemap(4, TextureFormat.RGBA32, true);
            Assert.Equal((4, 4, 3, TextureFormat.RGBA32, true, false), (c.width, c.height, c.mipmapCount, c.format, c.isReadable, c.isDataSRGB));
            Assert.Equal(TextureDimension.Cube, c.dimension);
            Assert.Equal((TextureWrapMode.Clamp, TextureWrapMode.Clamp, FilterMode.Bilinear), (c.wrapModeU, c.wrapModeW, c.filterMode));
            Assert.Equal(1, new Cubemap(4, TextureFormat.RGBA32, false).mipmapCount);
            Assert.Equal(2, new Cubemap(4, TextureFormat.RGBA32, 2).mipmapCount);
            Assert.Equal(TextureFormat.RGB24, new Cubemap(4, TextureFormat.RGB24, 1, true).format);
            var srgb = new Cubemap(4, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None);
            Assert.Equal((true, 1), (srgb.isDataSRGB, srgb.mipmapCount));
            Assert.Equal(3, new Cubemap(4, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.MipChain).mipmapCount);
            Assert.Equal(2, new Cubemap(4, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.MipChain, 2).mipmapCount);
            Assert.False(new Cubemap(4, DefaultFormat.LDR, TextureCreationFlags.None, 1).isDataSRGB);
            Assert.False(new Cubemap(4, TextureFormat.RFloat, false).isDataSRGB);
            Assert.Equal(3, new Cubemap(6, TextureFormat.RGBA32, true).mipmapCount);
            Assert.Equal([("Texture must have width greater than 0.", LogType.Error)],
                Logged(() => Throws<UnityException>("Failed to create texture because of invalid parameters.", () => new Cubemap(0, TextureFormat.RGBA32, false))));
        }

        [Fact]
        public void CubemapTexelsByFaceAndMip()
        {
            var c = new Cubemap(4, TextureFormat.RGBA32, true) { name = "cube" };
            var fill = new Color(205 / 255f, 205 / 255f, 205 / 255f, 205 / 255f);
            Assert.Equal(fill, c.GetPixel(CubemapFace.PositiveX, 0, 0));
            c.SetPixel(CubemapFace.NegativeX, 1, 2, Color.red);
            Assert.Equal(Color.red, c.GetPixel(CubemapFace.NegativeX, 1, 2));
            Assert.Equal(fill, c.GetPixel(CubemapFace.PositiveX, 1, 2));
            var blue = Enumerable.Repeat(new Color(0f, 0f, 1f, 0.5f), 16).ToArray();
            c.SetPixels(blue, CubemapFace.PositiveY);
            Assert.All(c.GetPixels(CubemapFace.PositiveY), p => Assert.Equal((Color)new Color32(0, 0, 255, 128), p));
            Assert.All(c.GetPixels(CubemapFace.PositiveY, 1), p => Assert.Equal(fill, p));
            c.Apply();
            Assert.All(c.GetPixels(CubemapFace.PositiveY, 1), p => Assert.Equal((Color)new Color32(0, 0, 255, 128), p));
            Assert.Equal((Color)new Color32(208, 192, 192, 208), c.GetPixel(CubemapFace.NegativeX, 0, 0, 2));
            c.SetPixel(CubemapFace.PositiveZ, 1, 1, Color.white, 1);
            Assert.Equal(Color.white, c.GetPixel(CubemapFace.PositiveZ, 1, 1, 1));
            // Clamped coordinates.
            Assert.Equal(fill, c.GetPixel(CubemapFace.NegativeX, 5, -1));
            Assert.Equal(Color.red, c.GetPixel(CubemapFace.NegativeX, 1, 2));
            Assert.Equal([("GetPixel called on an undefined image (valid values are 0 - 5", LogType.Error)],
                Logged(() => Assert.Equal(Color.white, c.GetPixel(CubemapFace.Unknown, 0, 0))));
            Assert.Equal([("GetPixel called on an undefined mip (valid values are 0 - 2", LogType.Error)],
                Logged(() => Assert.Equal(Color.white, c.GetPixel(CubemapFace.PositiveX, 0, 0, 3))));
            var f = new Cubemap(2, TextureFormat.RFloat, false);
            f.SetPixel(CubemapFace.PositiveX, 0, 0, new Color(0.25f, 0.5f, 0.75f, 0.5f));
            Assert.Equal(new Color(0.25f, 1f, 1f, 1f), f.GetPixel(CubemapFace.PositiveX, 0, 0));
        }

        [Fact]
        public void CubemapErrorsNameTheMemberAndTexture()
        {
            var c = new Cubemap(4, TextureFormat.RGBA32, true) { name = "cube" };
            Throws<ArgumentException>("Cubemap.GetPixels: invalid cubemap face. (Texture 'cube')", () => c.GetPixels(CubemapFace.Unknown));
            Throws<ArgumentException>("Cubemap.GetPixels: invalid cubemap face. (Texture 'cube')", () => c.GetPixels((CubemapFace)6));
            Throws<ArgumentException>("Cubemap.SetPixels: invalid cubemap face. (Texture 'cube')", () => c.SetPixels(new Color[16], CubemapFace.Unknown));
            Throws<ArgumentException>("Cubemap.GetPixels: invalid mipmap level. (Texture 'cube')", () => c.GetPixels(CubemapFace.PositiveX, 3));
            Throws<ArgumentException>("Cubemap.SetPixels: invalid mipmap level. (Texture 'cube')", () => c.SetPixels(new Color[16], CubemapFace.PositiveX, 3));
            const string small = "Cubemap.SetPixels: size of data to be filled was larger than the size of data available in the source array. (Texture 'cube')";
            Throws<ArgumentException>(small, () => c.SetPixels(new Color[3], CubemapFace.PositiveX));
            Throws<ArgumentException>(small, () => c.SetPixels(null, CubemapFace.PositiveX));
            var copy = UnityEngine.Object.Instantiate(c);
            Assert.Equal(("cube(Clone)", 4, 3, TextureDimension.Cube), (copy.name, copy.width, copy.mipmapCount, copy.dimension));
            c.Apply(false, true);
            const string notReadable = "Texture 'cube' is not readable, the texture memory can not be accessed from scripts. You can make the texture readable in the Texture Import Settings.";
            Throws<UnityException>(notReadable, () => c.GetPixel(CubemapFace.PositiveX, 0, 0));
            Throws<UnityException>(notReadable, () => c.SetPixel(CubemapFace.PositiveX, 0, 0, Color.red));
            Throws<UnityException>(notReadable, () => c.Apply());
            Throws<ArgumentException>("Cubemap.GetPixels: texture data is either not readable, corrupted or does not exist. (Texture 'cube')", () => c.GetPixels(CubemapFace.PositiveX));
            Throws<ArgumentException>("Cubemap.SetPixels: texture data is either not readable, corrupted or does not exist. (Texture 'cube')", () => c.SetPixels(new Color[16], CubemapFace.PositiveX));
        }

        [Fact]
        public void Texture2DInstantiateCopiesTheTexture()
        {
            var src = new Texture2D(4, 4, TextureFormat.RGBA32, true, true) { name = "src", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, anisoLevel = 3, mipMapBias = 0.5f };
            src.wrapModeV = TextureWrapMode.Mirror;
            src.SetPixels32(Enumerable.Repeat(new Color32(200, 120, 60, 255), 16).ToArray());
            src.SetPixel(1, 1, new Color32(30, 90, 150, 128));
            src.Apply();
            src.SetPixel(2, 2, new Color32(10, 20, 30, 40));
            var clone = UnityEngine.Object.Instantiate(src);
            Assert.NotSame(src, clone);
            Assert.Equal(("src(Clone)", 4, 4, 3, TextureFormat.RGBA32, true, false), (clone.name, clone.width, clone.height, clone.mipmapCount, clone.format, clone.isReadable, clone.isDataSRGB));
            Assert.Equal((FilterMode.Point, TextureWrapMode.Clamp, TextureWrapMode.Mirror, TextureWrapMode.Clamp, 3, 0.5f), (clone.filterMode, clone.wrapModeU, clone.wrapModeV, clone.wrapModeW, clone.anisoLevel, clone.mipMapBias));
            Assert.Equal((HideFlags.None, 0u, true), (clone.hideFlags, clone.updateCount, clone.ignoreMipmapLimit));
            Assert.Equal(new Color32(30, 90, 150, 128), (Color32)clone.GetPixel(1, 1));
            Assert.Equal(new Color32(10, 20, 30, 40), (Color32)clone.GetPixel(2, 2));
            // The levels Apply built (the original's box filter truncates, 157,112,82,223 here;
            // ours rounds, a byte more in three channels).
            Assert.Equal(src.GetPixel(0, 0, 1), clone.GetPixel(0, 0, 1));
            Assert.Equal(84, clone.GetRawTextureData().Length);
            clone.SetPixel(1, 1, Color.red);
            Assert.Equal(new Color32(30, 90, 150, 128), (Color32)src.GetPixel(1, 1));
            src.SetPixel(0, 0, Color.green);
            Assert.Equal(new Color32(200, 120, 60, 255), (Color32)clone.GetPixel(0, 0));
            Assert.Equal("src(Clone)(Clone)", UnityEngine.Object.Instantiate(clone).name);
            Assert.True(UnityEngine.Object.Instantiate(new Texture2D(2, 2) { name = "srgb" }).isDataSRGB);
            Assert.Equal("(Clone)", UnityEngine.Object.Instantiate(new Texture2D(2, 2, TextureFormat.RGB24, false)).name);
            Assert.False(UnityEngine.Object.Instantiate(new Texture2D(2, 2, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None)).isDataSRGB);
        }

        [Fact]
        public void ANonReadableTexturesCloneHasNoTexels()
        {
            var locked = new Texture2D(4, 4, TextureFormat.RGBA32, false, false) { name = "locked" };
            locked.SetPixels32(Enumerable.Repeat(new Color32(30, 90, 150, 128), 16).ToArray());
            locked.Apply(false, true);
            Texture2D clone = null;
            Assert.Empty(Logged(() => clone = UnityEngine.Object.Instantiate(locked)));
            Assert.Equal(("locked(Clone)", false, true), (clone.name, clone.isReadable, clone.isDataSRGB));
            Assert.Throws<UnityException>(() => clone.GetPixel(1, 1));
            var texels = ((OniMoono.Engine.Rendering.Texture2DNative)clone.NativeOrThrow).Texels.Span.ToArray();
            Assert.Equal(Enumerable.Range(0, 64).Select(i => i % 4 == 3 ? (byte)255 : (byte)0), texels);
        }
    }
}
