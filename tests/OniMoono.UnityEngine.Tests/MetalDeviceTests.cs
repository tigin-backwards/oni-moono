using System.Runtime.CompilerServices;
using OniMoono.Assets.Shaders;
using OniMoono.Desktop.Metal;
using UnityEngine;
using Xunit;
using static OniMoono.Desktop.Gl.GlConst;

namespace OniMoono.Tests
{
    /// The Metal device's pieces that run anywhere: the structs passed by value against Apple's
    /// layouts, constants at their MSL places, and texel conversions. Drawing is checked on macOS
    /// (the host's --device-scenes in .github/workflows/macos.yml).
    public class MetalDeviceTests
    {
        [Fact]
        public void CapsAnswerAsTheOriginalOnMetal()
        {
            // The original Mac player on the runner's Metal device (macos-metal.md §11).
            var caps = new MetalCaps(null);
            Assert.Equal(UnityEngine.Experimental.Rendering.GraphicsFormat.B8G8R8A8_UNorm, caps.DefaultLdrFormat);
            Assert.True(caps.MultiThreaded);
            Assert.Equal(UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm, new OniMoono.Engine.Rendering.NullCaps().DefaultLdrFormat);
            Assert.False(new OniMoono.Engine.Rendering.NullCaps().MultiThreaded);
        }

        [Fact]
        public void StructsHaveApplesLayouts()
        {
            // MTLTypes.h, MTLRenderCommandEncoder.h, MTLRenderPass.h: NSUInteger and double fields.
            Assert.Equal(24, Unsafe.SizeOf<MTLOrigin>());
            Assert.Equal(24, Unsafe.SizeOf<MTLSize>());
            Assert.Equal(48, Unsafe.SizeOf<MTLViewport>());
            Assert.Equal(32, Unsafe.SizeOf<MTLScissorRect>());
            Assert.Equal(32, Unsafe.SizeOf<MTLClearColor>());
            Assert.Equal(16, Unsafe.SizeOf<CGSize>());
        }

        [Fact]
        public void ConstantsTakeMslStrides()
        {
            // A float array is tight, a float2 array 8 bytes apart, float3 and float4 arrays 16;
            // a matrix four 16-byte columns; ints and uints as Metal's blob types them.
            var floats = MetalPrograms.Uniform(new ShaderConstant("_Weights", 0, 1, 1, false, 8, 32), 1);
            Assert.Equal((FloatType, 8, 4, 32, 1), (floats.Type, floats.Size, floats.ArrayStride, floats.Offset, floats.Block));
            var pairs = MetalPrograms.Uniform(new ShaderConstant("_Pairs", 0, 1, 2, false, 4, 0), 0);
            Assert.Equal((FloatVec2, 8), (pairs.Type, pairs.ArrayStride));
            var triples = MetalPrograms.Uniform(new ShaderConstant("_Triples", 0, 1, 3, false, 2, 0), 0);
            Assert.Equal((FloatVec3, 16), (triples.Type, triples.ArrayStride));
            var single = MetalPrograms.Uniform(new ShaderConstant("_Color", 0, 1, 4, false, 0, 16), 0);
            Assert.Equal((FloatVec4, 1, 0), (single.Type, single.Size, single.ArrayStride));
            var matrix = MetalPrograms.Uniform(new ShaderConstant("unity_ObjectToWorld", 0, 4, 4, true, 0, 0), 0);
            Assert.True(matrix.IsMatrix);
            Assert.Equal((4, 16), (matrix.Size, matrix.ArrayStride));
            Assert.Equal(IntVec4, MetalPrograms.Uniform(new ShaderConstant("_I", 1, 1, 4, false, 0, 0), 0).Type);
            Assert.Equal(UnsignedIntType, MetalPrograms.Uniform(new ShaderConstant("_U", 5, 1, 1, false, 0, 0), 0).Type);
        }

        [Fact]
        public unsafe void TexelsConvertAsOpenGlReadsThem()
        {
            byte[] scratch = null;
            // ARGB32's bytes (a, r, g, b) as RGBA8.
            var argb = new byte[] { 40, 10, 20, 30 };
            fixed (byte* p = argb)
                Assert.Equal(new byte[] { 10, 20, 30, 40 }, MetalFormats.Convert(MetalFormats.Of(TextureFormat.ARGB32), TextureFormat.ARGB32, p, 4, 1, 1, ref scratch).ToArray());
            // RGB565, red in the top five bits: pure red, green and blue, and white.
            var rgb565 = new ushort[] { 0xF800, 0x07E0, 0x001F, 0xFFFF };
            fixed (ushort* p = rgb565)
                Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255 },
                    MetalFormats.Convert(MetalFormats.Of(TextureFormat.RGB565), TextureFormat.RGB565, (byte*)p, 8, 4, 1, ref scratch).ToArray());
            Assert.Equal((Mtl.BC1, 8, 4), (MetalFormats.Of(TextureFormat.DXT1).Format, MetalFormats.Of(TextureFormat.DXT1).BlockBytes, MetalFormats.Of(TextureFormat.DXT1).BlockSize));
            Assert.Equal(Mtl.RGBA8Unorm, MetalFormats.Decoded(TextureFormat.DXT5).Format);
            Assert.Equal((Mtl.Depth32FloatStencil8, true), MetalFormats.Depth(24));
            Assert.Equal((Mtl.Depth16Unorm, false), MetalFormats.Depth(16));
        }

        [Fact]
        public unsafe void ReadbackTexelsAreOpenGlsFloats()
        {
            var bgra = new byte[] { 30, 20, 10, 255 };
            fixed (byte* p = bgra) Assert.Equal(new Color(10 / 255f, 20 / 255f, 30 / 255f, 1f), MetalFormats.ReadTexel(Mtl.BGRA8Unorm, p));
            var r8 = new byte[] { 51 };
            fixed (byte* p = r8) Assert.Equal(new Color(0.2f, 0f, 0f, 1f), MetalFormats.ReadTexel(Mtl.R8Unorm, p));
        }

        [Fact]
        public void TimingsNameTheWaitsApartFromTheWork()
        {
            // Frame stats' Metal thread line: the drawable and in-flight waits are left out of busy
            // and of present, and the GPU's time is per frame presented.
            long ms = System.Diagnostics.Stopwatch.Frequency / 1000;
            OniMoono.Desktop.Gl.GlTimings.Busy = 10 * ms;
            MetalTimings.Present = 6 * ms;
            MetalTimings.DrawableWait = 3 * ms;
            MetalTimings.InFlightWait = 1 * ms;
            MetalTimings.Draws = 2 * ms;
            MetalTimings.Buffers = 6;
            MetalTimings.BufferBytes = 4000;
            string text = MetalTimings.Take(2);
            Assert.StartsWith("metal thread busy 3.00: draws 1.00 ", text);
            Assert.Contains(", present 1.00, ", text);
            Assert.Contains("waits: drawable 1.50, frames in flight 0.50; buffers made 3.0 (2 KB)", text);
            Assert.Equal((0L, 0L, 0L), (MetalTimings.Present, MetalTimings.Buffers, OniMoono.Desktop.Gl.GlTimings.Busy));
            MetalTimings.GpuSeconds = 0.012;
            MetalTimings.GpuBuffers = 3;
            MetalTimings.Presents = 2;
            Assert.Equal(6.0, MetalTimings.TakeGpuMilliseconds(), 6);
            Assert.Equal(-1, MetalTimings.TakeGpuMilliseconds());
        }
    }
}
