using System;
using OniMoono.Desktop.Vulkan;
using OniMoono.Engine.Rendering;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace OniMoono.Desktop.Metal
{
    /// How texels are converted before they go into a Metal texture: VkFormats.Convert's
    /// conversions, Unity's ARGB32 byte order (as Direct3D 11's views, Metal's take no swizzle the
    /// device relies on), and RGB565 widened to RGBA8 (Metal's packed 16-bit formats are not on
    /// every Mac GPU family).
    internal enum MetalConversion { None, Vk, ArgbToRgba, Rgb565ToRgba }

    /// A texture format on the Metal device: the pixel format, the conversion, and the block size
    /// and bytes per block (1 and bytes per texel when not block-compressed).
    internal readonly record struct MetalTextureFormat(nint Format, MetalConversion Conversion, TexelConversion VkConversion, int BlockBytes, int BlockSize);

    /// Texture formats as the Direct3D 11 device has them (D3d11Formats, the same Unity
    /// conventions), in Metal's terms.
    internal static class MetalFormats
    {
        public static MetalTextureFormat Of(TextureFormat f)
        {
            switch (f)
            {
                case TextureFormat.Alpha8: return new(Mtl.A8Unorm, MetalConversion.None, TexelConversion.None, 1, 1);
                case TextureFormat.R8: return new(Mtl.R8Unorm, MetalConversion.None, TexelConversion.None, 1, 1);
                case TextureFormat.RG16: return new(Mtl.RG8Unorm, MetalConversion.None, TexelConversion.None, 2, 1);
                case TextureFormat.RGB24: return new(Mtl.RGBA8Unorm, MetalConversion.Vk, TexelConversion.Rgb24ToRgba32, 4, 1);
                case TextureFormat.RGBA32: return new(Mtl.RGBA8Unorm, MetalConversion.None, TexelConversion.None, 4, 1);
                case TextureFormat.ARGB32: return new(Mtl.RGBA8Unorm, MetalConversion.ArgbToRgba, TexelConversion.None, 4, 1);
                case TextureFormat.BGRA32: return new(Mtl.BGRA8Unorm, MetalConversion.None, TexelConversion.None, 4, 1);
                case TextureFormat.ARGB4444: return new(Mtl.RGBA8Unorm, MetalConversion.Vk, TexelConversion.Argb4444ToRgba32, 4, 1);
                case TextureFormat.RGBA4444: return new(Mtl.RGBA8Unorm, MetalConversion.Vk, TexelConversion.Rgba4444ToRgba32, 4, 1);
                case TextureFormat.RGB565: return new(Mtl.RGBA8Unorm, MetalConversion.Rgb565ToRgba, TexelConversion.None, 4, 1);
                case TextureFormat.R16: return new(Mtl.R16Unorm, MetalConversion.None, TexelConversion.None, 2, 1);
                case TextureFormat.RG32: return new(Mtl.RG16Unorm, MetalConversion.None, TexelConversion.None, 4, 1);
                case TextureFormat.RGB48: return new(Mtl.RGBA16Unorm, MetalConversion.Vk, TexelConversion.Rgb48ToRgba64, 8, 1);
                case TextureFormat.RGBA64: return new(Mtl.RGBA16Unorm, MetalConversion.None, TexelConversion.None, 8, 1);
                case TextureFormat.RHalf: return new(Mtl.R16Float, MetalConversion.None, TexelConversion.None, 2, 1);
                case TextureFormat.RGHalf: return new(Mtl.RG16Float, MetalConversion.None, TexelConversion.None, 4, 1);
                case TextureFormat.RGBAHalf: return new(Mtl.RGBA16Float, MetalConversion.None, TexelConversion.None, 8, 1);
                case TextureFormat.RFloat: return new(Mtl.R32Float, MetalConversion.None, TexelConversion.None, 4, 1);
                case TextureFormat.RGFloat: return new(Mtl.RG32Float, MetalConversion.None, TexelConversion.None, 8, 1);
                case TextureFormat.RGBAFloat: return new(Mtl.RGBA32Float, MetalConversion.None, TexelConversion.None, 16, 1);
                case TextureFormat.DXT1: return new(Mtl.BC1, MetalConversion.None, TexelConversion.None, 8, 4);
                case TextureFormat.DXT5: return new(Mtl.BC3, MetalConversion.None, TexelConversion.None, 16, 4);
                case TextureFormat.BC4: return new(Mtl.BC4, MetalConversion.None, TexelConversion.None, 8, 4);
                case TextureFormat.BC5: return new(Mtl.BC5, MetalConversion.None, TexelConversion.None, 16, 4);
                case TextureFormat.BC6H: return new(Mtl.BC6HUfloat, MetalConversion.None, TexelConversion.None, 16, 4);
                case TextureFormat.BC7: return new(Mtl.BC7, MetalConversion.None, TexelConversion.None, 16, 4);
            }
            if (TextureFormats.IsBlockCompressed(f) && TextureFormats.CanDecode(f)) return Decoded(f);
            throw new NotSupportedException($"Texture format {f} has no Metal equivalent in this device.");
        }

        /// A block-compressed format decoded on the CPU (TextureFormats.DecodeLevel): to RGBA8,
        /// BC6H to half floats. Also BC textures on a GPU without BC support, and one whose level 0
        /// is no whole number of blocks (as on Direct3D 11).
        public static MetalTextureFormat Decoded(TextureFormat f) => f == TextureFormat.BC6H
            ? new(Mtl.RGBA16Float, MetalConversion.Vk, TexelConversion.Decode, 8, 1)
            : new(Mtl.RGBA8Unorm, MetalConversion.Vk, TexelConversion.Decode, 4, 1);

        /// A render texture's color format, as D3d11Formats.Color.
        public static nint Color(GraphicsFormat f) => f switch
        {
            GraphicsFormat.R8G8B8A8_UNorm or GraphicsFormat.R8G8B8A8_SRGB or GraphicsFormat.B8G8R8A8_UNorm or GraphicsFormat.B8G8R8A8_SRGB => Mtl.RGBA8Unorm,
            GraphicsFormat.R16G16B16A16_SFloat => Mtl.RGBA16Float,
            GraphicsFormat.R32G32B32A32_SFloat => Mtl.RGBA32Float,
            GraphicsFormat.R32G32_SFloat => Mtl.RG32Float,
            GraphicsFormat.R16G16_SFloat => Mtl.RG16Float,
            GraphicsFormat.R32_SFloat => Mtl.R32Float,
            GraphicsFormat.R16_SFloat => Mtl.R16Float,
            GraphicsFormat.R8_UNorm => Mtl.R8Unorm,
            GraphicsFormat.R8G8_UNorm => Mtl.RG8Unorm,
            GraphicsFormat.R16_UNorm => Mtl.R16Unorm,
            GraphicsFormat.R16G16_UNorm => Mtl.RG16Unorm,
            GraphicsFormat.R16G16B16A16_UNorm => Mtl.RGBA16Unorm,
            // The packed 16-bit formats as RGBA8 (D3D11's ARGB4444 is too; values read the same).
            GraphicsFormat.B5G6R5_UNormPack16 or GraphicsFormat.B4G4R4A4_UNormPack16 or GraphicsFormat.B5G5R5A1_UNormPack16 => Mtl.RGBA8Unorm,
            GraphicsFormat.A2B10G10R10_UNormPack32 => Mtl.RGB10A2Unorm,
            GraphicsFormat.B10G11R11_UFloatPack32 => Mtl.RG11B10Float,
            _ => throw new NotSupportedException($"Render texture format {f} has no Metal equivalent in this device."),
        };

        /// A depth surface: its pixel format and whether it has stencil. More than 16 bits is
        /// Depth32Float_Stencil8, which every Mac GPU has (Depth24Unorm_Stencil8 is not on Apple
        /// GPUs), as D3D11's D32_FLOAT_S8X24; 16 bits and less Depth16Unorm.
        public static (nint Format, bool Stencil) Depth(int bits) => bits > 16 ? (Mtl.Depth32FloatStencil8, true) : (Mtl.Depth16Unorm, false);

        /// The filter a sampler of `format` gets: `mode`, or Point for a 32-bit float format when
        /// the GPU does not filter them (`float32Filtering`, supports32BitFloatFiltering; a
        /// linear sampler on such a texture is invalid use). Unity's Metal player names the same
        /// query, and samples RGBAFloat textures nearest where the GPU cannot filter them (Unity
        /// issue 755344, "By Design").
        public static UnityEngine.FilterMode Filter(UnityEngine.FilterMode mode, nint format, bool float32Filtering)
            => !float32Filtering && format is Mtl.R32Float or Mtl.RG32Float or Mtl.RGBA32Float ? UnityEngine.FilterMode.Point : mode;

        /// Bytes per texel of the formats render textures use (readbacks).
        /// A depth (and stencil) format's bytes a texel (Depth32Float_Stencil8 as its two planes).
        public static int DepthBytes(nint f) => f switch
        {
            Mtl.Depth16Unorm => 2,
            Mtl.Depth32FloatStencil8 => 5,
            _ => 4,
        };

        public static int TexelBytes(nint f) => f switch
        {
            Mtl.R8Unorm or Mtl.A8Unorm => 1,
            Mtl.RG8Unorm or Mtl.R16Unorm or Mtl.R16Float => 2,
            Mtl.RGBA16Unorm or Mtl.RGBA16Float or Mtl.RG32Float => 8,
            Mtl.RGBA32Float => 16,
            _ => 4,
        };

        /// Converts one level's texels; returns the bytes to copy (the input itself when nothing
        /// changes).
        public static unsafe ReadOnlySpan<byte> Convert(in MetalTextureFormat f, TextureFormat source, byte* texels, long length, int width, int height, ref byte[] scratch)
        {
            switch (f.Conversion)
            {
                case MetalConversion.Vk:
                    return VkFormats.Convert(f.VkConversion, source, texels, length, width, height, ref scratch);
                case MetalConversion.ArgbToRgba:
                {
                    long pixels = Math.Min(length / 4, (long)width * height);
                    if (scratch == null || scratch.Length < pixels * 4) scratch = new byte[pixels * 4];
                    fixed (byte* o = scratch)
                        for (long i = 0; i < pixels; i++)
                        {
                            o[i * 4] = texels[i * 4 + 1];
                            o[i * 4 + 1] = texels[i * 4 + 2];
                            o[i * 4 + 2] = texels[i * 4 + 3];
                            o[i * 4 + 3] = texels[i * 4];
                        }
                    return new ReadOnlySpan<byte>(scratch, 0, (int)(pixels * 4));
                }
                case MetalConversion.Rgb565ToRgba:
                {
                    // Red in the top five bits (Unity's RGB565, OpenGL's UNSIGNED_SHORT_5_6_5),
                    // widened as OpenGL widens normalized values (v / 31 rounded to bytes).
                    long pixels = Math.Min(length / 2, (long)width * height);
                    if (scratch == null || scratch.Length < pixels * 4) scratch = new byte[pixels * 4];
                    fixed (byte* o = scratch)
                        for (long i = 0; i < pixels; i++)
                        {
                            int v = ((ushort*)texels)[i];
                            o[i * 4] = (byte)(((v >> 11) * 255 + 15) / 31);
                            o[i * 4 + 1] = (byte)(((v >> 5 & 63) * 255 + 31) / 63);
                            o[i * 4 + 2] = (byte)(((v & 31) * 255 + 15) / 31);
                            o[i * 4 + 3] = 255;
                        }
                    return new ReadOnlySpan<byte>(scratch, 0, (int)(pixels * 4));
                }
                default:
                    return new ReadOnlySpan<byte>(texels, (int)Math.Min(length, int.MaxValue));
            }
        }

        /// One texel of a readback in OpenGL's ReadPixels(RGBA, FLOAT) terms: missing green and
        /// blue read 0, missing alpha 1.
        public static unsafe Color ReadTexel(nint format, byte* p)
        {
            static float U8(byte v) => v / 255f;
            static float U16(ushort v) => v / 65535f;
            static float H(ushort v) => (float)BitConverter.UInt16BitsToHalf(v);
            static float Small(uint bits, int mantissa) => H((ushort)(bits << (10 - mantissa)));
            switch (format)
            {
                case Mtl.RGBA8Unorm: return new(U8(p[0]), U8(p[1]), U8(p[2]), U8(p[3]));
                case Mtl.BGRA8Unorm: return new(U8(p[2]), U8(p[1]), U8(p[0]), U8(p[3]));
                case Mtl.R8Unorm: return new(U8(p[0]), 0, 0, 1);
                case Mtl.A8Unorm: return new(0, 0, 0, U8(p[0]));
                case Mtl.RG8Unorm: return new(U8(p[0]), U8(p[1]), 0, 1);
                case Mtl.R16Unorm: return new(U16(((ushort*)p)[0]), 0, 0, 1);
                case Mtl.RG16Unorm: return new(U16(((ushort*)p)[0]), U16(((ushort*)p)[1]), 0, 1);
                case Mtl.RGBA16Unorm: { var s = (ushort*)p; return new(U16(s[0]), U16(s[1]), U16(s[2]), U16(s[3])); }
                case Mtl.R16Float: return new(H(((ushort*)p)[0]), 0, 0, 1);
                case Mtl.RG16Float: return new(H(((ushort*)p)[0]), H(((ushort*)p)[1]), 0, 1);
                case Mtl.RGBA16Float: { var s = (ushort*)p; return new(H(s[0]), H(s[1]), H(s[2]), H(s[3])); }
                case Mtl.R32Float: return new(((float*)p)[0], 0, 0, 1);
                case Mtl.RG32Float: return new(((float*)p)[0], ((float*)p)[1], 0, 1);
                case Mtl.RGBA32Float: { var s = (float*)p; return new(s[0], s[1], s[2], s[3]); }
                case Mtl.RGB10A2Unorm: { uint v = ((uint*)p)[0]; return new((v & 1023) / 1023f, (v >> 10 & 1023) / 1023f, (v >> 20 & 1023) / 1023f, (v >> 30) / 3f); }
                case Mtl.RG11B10Float: { uint v = ((uint*)p)[0]; return new(Small(v & 0x7FF, 6), Small(v >> 11 & 0x7FF, 6), Small(v >> 22, 5), 1); }
                default: throw new NotSupportedException($"reading back Metal pixel format {format}");
            }
        }
    }
}
