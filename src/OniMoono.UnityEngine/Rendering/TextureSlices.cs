using System;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine
{
    /// Texture2DArray as scripts make it, measured in the original (UnityProbe apigaps
    /// "texarray"): sRGB unless made linear or of a UNorm GraphicsFormat, texels initialized to
    /// white (0xFF bytes), Repeat wrapping, Bilinear filtering. The texels are kept on the CPU side
    /// as a run of 2D mip chains, one per element (TexelTextureNative).
    public partial class Texture2DArray
    {
        public Texture2DArray(int width, int height, int depth, DefaultFormat format, TextureCreationFlags flags)
            : this(width, height, depth, SystemInfo.GetGraphicsFormat(format), flags) { }

        public Texture2DArray(int width, int height, int depth, DefaultFormat format, TextureCreationFlags flags, int mipCount)
            : this(width, height, depth, SystemInfo.GetGraphicsFormat(format), flags, mipCount) { }

        public Texture2DArray(int width, int height, int depth, GraphicsFormat format, TextureCreationFlags flags)
            : this(width, height, depth, format, flags, GenerateAllMips) { }

        public Texture2DArray(int width, int height, int depth, GraphicsFormat format, TextureCreationFlags flags, int mipCount)
        {
            var textureFormat = TextureSlices.ValidateFormat(this, format);
            if (textureFormat == 0) return;
            Create(width, height, depth, textureFormat, TextureFormats.IsSrgb(format), TextureSlices.MipCount(flags, mipCount), (flags & TextureCreationFlags.DontInitializePixels) == 0);
        }

        public Texture2DArray(int width, int height, int depth, TextureFormat textureFormat, int mipCount, bool linear, bool createUninitialized)
        {
            if (!ValidateFormat(textureFormat)) return;
            Create(width, height, depth, textureFormat, !linear, mipCount, !createUninitialized);
        }

        public Texture2DArray(int width, int height, int depth, TextureFormat textureFormat, int mipCount, bool linear)
            : this(width, height, depth, textureFormat, mipCount, linear, false) { }

        public Texture2DArray(int width, int height, int depth, TextureFormat textureFormat, bool mipChain, bool linear, bool createUninitialized)
            : this(width, height, depth, textureFormat, mipChain ? GenerateAllMips : 1, linear, createUninitialized) { }

        public Texture2DArray(int width, int height, int depth, TextureFormat textureFormat, bool mipChain, bool linear)
            : this(width, height, depth, textureFormat, mipChain ? GenerateAllMips : 1, linear) { }

        public Texture2DArray(int width, int height, int depth, TextureFormat textureFormat, bool mipChain)
            : this(width, height, depth, textureFormat, mipChain ? GenerateAllMips : 1, false) { }

        void Create(int width, int height, int depth, TextureFormat format, bool srgb, int mipCount, bool initialize)
        {
            if (TextureSlices.InvalidSize(width, height) || depth <= 0)
            {
                if (depth <= 0 && width > 0 && height > 0) Debug.LogError("Texture is 2D array but arrayLength is 0 or less.");
                throw new UnityException("Failed to create 2D array texture because of invalid parameters.");
            }
            var t = new Texture2DArrayNative
            {
                Width = width,
                Height = height,
                Depth = depth,
                Format = format,
                Srgb = srgb,
                Dimension = TextureKind.Tex2DArray,
                MipCount = TextureFormats.ResolveMipCount(mipCount, width, height),
                Readable = true,
            };
            t.Allocate(t.SliceSize * depth, initialize ? (byte)0xFF : (byte)0);
            Bind(t);
        }

        /// Every element at once, where a member takes an element (CopyTexture, render targets).
        public static int allSlices => -1;

        Texture2DArrayNative Data => (Texture2DArrayNative)NativeOrThrow;

        internal override Object EngineCloneAsset()
        {
            var t = new Texture2DArrayNative();
            Data.CopyInto(t);
            var clone = OniMoono.Engine.Assets.ObjectLoader.CreateNative<Texture2DArray>(typeof(Texture2DArray), t);
            return clone;
        }

        public int depth => Data.Depth;

        public TextureFormat format => Data.Format;

        public override bool isReadable => Data.Readable;

        const string Kind = "Texture2DArray";

        public Color[] GetPixels(int arrayElement, int miplevel) => TextureSlices.GetPixels(this, Data, Kind + ".GetPixels", arrayElement, miplevel);

        public Color[] GetPixels(int arrayElement) => GetPixels(arrayElement, 0);

        public Color32[] GetPixels32(int arrayElement, int miplevel) => TextureSlices.ToColor32(TextureSlices.GetPixels(this, Data, Kind + ".GetPixels32", arrayElement, miplevel));

        public Color32[] GetPixels32(int arrayElement) => GetPixels32(arrayElement, 0);

        public void SetPixels(Color[] colors, int arrayElement, int miplevel)
            => TextureSlices.SetPixels(this, Data, Kind + ".SetPixels", arrayElement, miplevel, colors == null ? -1 : colors.Length, (mip, w, i, x, y) => TextureFormats.Encode(Data.Format, mip, w, x, y, colors[i]));

        public void SetPixels(Color[] colors, int arrayElement) => SetPixels(colors, arrayElement, 0);

        public void SetPixels32(Color32[] colors, int arrayElement, int miplevel)
            => TextureSlices.SetPixels(this, Data, Kind + ".SetPixels32", arrayElement, miplevel, colors == null ? -1 : colors.Length, (mip, w, i, x, y) => TextureFormats.Encode(Data.Format, mip, w, x, y, colors[i]));

        public void SetPixels32(Color32[] colors, int arrayElement) => SetPixels32(colors, arrayElement, 0);

        public void Apply(bool updateMipmaps, bool makeNoLongerReadable) => TextureSlices.Apply(this, Data, updateMipmaps, makeNoLongerReadable);

        public void Apply(bool updateMipmaps) => Apply(updateMipmaps, false);

        public void Apply() => Apply(true, false);
    }

    /// Cubemap as scripts make it, measured in the original (UnityProbe apigaps "cubemap"):
    /// linear when made from a TextureFormat, by format from a GraphicsFormat; texels
    /// initialized to 0xCD bytes, Clamp wrapping. Six faces, each a 2D mip chain, in CubemapFace
    /// order; the devices draw no cubemap (CubemapNative).
    public sealed partial class Cubemap
    {
        public Cubemap(int width, DefaultFormat format, TextureCreationFlags flags)
            : this(width, SystemInfo.GetGraphicsFormat(format), flags) { }

        public Cubemap(int width, DefaultFormat format, TextureCreationFlags flags, int mipCount)
            : this(width, SystemInfo.GetGraphicsFormat(format), flags, mipCount) { }

        public Cubemap(int width, GraphicsFormat format, TextureCreationFlags flags)
            : this(width, format, flags, GenerateAllMips) { }

        public Cubemap(int width, GraphicsFormat format, TextureCreationFlags flags, int mipCount)
        {
            var textureFormat = TextureSlices.ValidateFormat(this, format);
            if (textureFormat == 0) return;
            Create(width, textureFormat, TextureFormats.IsSrgb(format), TextureSlices.MipCount(flags, mipCount), (flags & TextureCreationFlags.DontInitializePixels) == 0);
        }

        /// A TextureFormat makes a linear cubemap, whatever the format (as Unity's constructor).
        public Cubemap(int width, TextureFormat textureFormat, bool mipChain)
            : this(width, textureFormat, mipChain ? GenerateAllMips : 1, false) { }

        public Cubemap(int width, TextureFormat textureFormat, bool mipChain, bool createUninitialized)
            : this(width, textureFormat, mipChain ? GenerateAllMips : 1, createUninitialized) { }

        public Cubemap(int width, TextureFormat format, int mipCount)
            : this(width, format, mipCount, false) { }

        public Cubemap(int width, TextureFormat format, int mipCount, bool createUninitialized)
        {
            if (!ValidateFormat(format)) return;
            Create(width, format, false, mipCount, !createUninitialized);
        }

        void Create(int width, TextureFormat format, bool srgb, int mipCount, bool initialize)
        {
            if (TextureSlices.InvalidSize(width, width)) throw new UnityException("Failed to create texture because of invalid parameters.");
            var t = new CubemapNative
            {
                Width = width,
                Height = width,
                Format = format,
                Srgb = srgb,
                MipCount = TextureFormats.ResolveMipCount(mipCount, width, width),
                Readable = true,
                WrapU = TextureWrapMode.Clamp,
                WrapV = TextureWrapMode.Clamp,
                WrapW = TextureWrapMode.Clamp,
            };
            t.Allocate(t.SliceSize * 6, initialize ? (byte)0xCD : (byte)0);
            Bind(t);
        }

        CubemapNative Data => (CubemapNative)NativeOrThrow;

        internal override Object EngineCloneAsset()
        {
            var t = new CubemapNative();
            Data.CopyInto(t);
            return OniMoono.Engine.Assets.ObjectLoader.CreateNative<Cubemap>(typeof(Cubemap), t);
        }

        public TextureFormat format => Data.Format;

        public override bool isReadable => Data.Readable;

        public Color GetPixel(CubemapFace face, int x, int y) => GetPixel(face, x, y, 0);

        const string Kind = "Cubemap";

        /// An undefined face or mip level logs an error and reads white (measured).
        public Color GetPixel(CubemapFace face, int x, int y, int mip) => TextureSlices.GetPixel(this, Data, (int)face, mip, x, y);

        public void SetPixel(CubemapFace face, int x, int y, Color color) => SetPixel(face, x, y, color, 0);

        public void SetPixel(CubemapFace face, int x, int y, Color color, int mip) => TextureSlices.SetPixel(this, Data, (int)face, mip, x, y, color);

        public Color[] GetPixels(CubemapFace face, int miplevel) => TextureSlices.GetPixels(this, Data, Kind + ".GetPixels", (int)face, miplevel);

        public Color[] GetPixels(CubemapFace face) => GetPixels(face, 0);

        public void SetPixels(Color[] colors, CubemapFace face, int miplevel)
            => TextureSlices.SetPixels(this, Data, Kind + ".SetPixels", (int)face, miplevel, colors?.Length ?? 0, (mip, w, i, x, y) => TextureFormats.Encode(Data.Format, mip, w, x, y, colors[i]));

        public void SetPixels(Color[] colors, CubemapFace face) => SetPixels(colors, face, 0);

        public void Apply(bool updateMipmaps, bool makeNoLongerReadable) => TextureSlices.Apply(this, Data, updateMipmaps, makeNoLongerReadable);

        public void Apply(bool updateMipmaps) => Apply(updateMipmaps, false);

        public void Apply() => Apply(true, false);
    }
}

namespace OniMoono.Engine.Rendering
{
    using UnityEngine;

    /// The texel access Texture2DArray and Cubemap share: element or face `slice` of `t`, each
    /// a 2D mip chain laid out as Texture2D's. Messages as the original's (UnityProbe apigaps
    /// "texarray", "cubemap").
    internal static class TextureSlices
    {
        public delegate void TexelWriter(Span<byte> mip, int mipWidth, int index, int x, int y);

        /// The TextureFormat of a GraphicsFormat a script asks for, 0 (after the original's error)
        /// when the engine has none for it.
        public static TextureFormat ValidateFormat(Texture texture, GraphicsFormat format)
        {
            var textureFormat = TextureFormats.ToTextureFormat(format);
            if (textureFormat == 0)
                Debug.LogError($"Texture creation failed. '{format}' is not supported for Sample usage on this platform. Use 'SystemInfo.IsFormatSupported' C# API to check format support.", texture);
            return textureFormat;
        }

        /// A GraphicsFormat constructor's mip count: one level without the MipChain flag,
        /// whatever it asks for (measured).
        public static int MipCount(TextureCreationFlags flags, int mipCount)
            => (flags & TextureCreationFlags.MipChain) == 0 ? 1 : mipCount;

        /// A width or height of 0 or less, after the original's error.
        public static bool InvalidSize(int width, int height)
        {
            if (width <= 0) Debug.LogError("Texture must have width greater than 0.");
            else if (height <= 0) Debug.LogError("Texture must have height greater than 0.");
            else return false;
            return true;
        }

        static ArgumentException Invalid(string member, Texture texture, string what) => new($"{member}: {what}. (Texture '{texture.name}')");

        static int Width(TexelTextureNative t, int mip) => Math.Max(1, t.Width >> mip);
        static int Height(TexelTextureNative t, int mip) => Math.Max(1, t.Height >> mip);

        static Span<byte> Level(TexelTextureNative t, int slice, int mip, bool write)
        {
            var memory = (write ? t.Memory : t.Texels) ?? throw new UnityException("Texture '" + t.Name + "' has no data.");
            return memory.Slice(slice * t.SliceSize + TextureFormats.MipOffset(t.Format, t.Width, t.Height, mip), TextureFormats.MipSize(t.Format, Width(t, mip), Height(t, mip)));
        }

        /// As TextureFormats.Decode, except that RFloat reads (r, 1, 1, 1) here (measured).
        static Color Decode(TextureFormat format, ReadOnlySpan<byte> level, int width, int x, int y)
        {
            var c = TextureFormats.Decode(format, level, width, x, y);
            return format == TextureFormat.RFloat ? new Color(c.r, 1f, 1f, 1f) : c;
        }

        /// Cubemap.GetPixel: coordinates clamp or wrap by the wrap modes; an undefined face or mip
        /// level logs an error and reads white.
        public static Color GetPixel(Texture texture, TexelTextureNative t, int slice, int mip, int x, int y)
        {
            if (!t.Readable) throw texture.CreateNonReadableException(texture);
            if (slice < 0 || slice >= t.Depth)
            {
                Debug.LogError($"GetPixel called on an undefined image (valid values are 0 - {t.Depth - 1}");
                return Color.white;
            }
            if (mip < 0 || mip >= t.MipCount)
            {
                Debug.LogError($"GetPixel called on an undefined mip (valid values are 0 - {t.MipCount - 1}");
                return Color.white;
            }
            if (!TextureFormats.CanDecode(t.Format)) throw TextureFormats.UnsupportedFormat(t.Format);
            int w = Width(t, mip), h = Height(t, mip);
            return Decode(t.Format, Level(t, slice, mip, false), w, TexelAddressing.Wrap(x, w, t.WrapU), TexelAddressing.Wrap(y, h, t.WrapV));
        }

        /// Cubemap.SetPixel: coordinates clamp or wrap by the wrap modes; an undefined face or
        /// mip level writes nothing.
        public static void SetPixel(Texture texture, TexelTextureNative t, int slice, int mip, int x, int y, Color color)
        {
            if (!t.Readable) throw texture.CreateNonReadableException(texture);
            if (slice < 0 || slice >= t.Depth || mip < 0 || mip >= t.MipCount) return;
            if (!TextureFormats.CanEncode(t.Format)) throw TextureFormats.UnsupportedFormat(t.Format);
            int w = Width(t, mip), h = Height(t, mip);
            TextureFormats.Encode(t.Format, Level(t, slice, mip, true), w, TexelAddressing.Wrap(x, w, t.WrapU), TexelAddressing.Wrap(y, h, t.WrapV), color);
        }

        static void Check(Texture texture, TexelTextureNative t, string member, int slice, int mip)
        {
            if (!t.Readable) throw Invalid(member, texture, "texture data is either not readable, corrupted or does not exist");
            if (slice < 0 || slice >= t.Depth) throw Invalid(member, texture, t is CubemapNative ? "invalid cubemap face" : "invalid array element");
            if (mip < 0 || mip >= t.MipCount) throw Invalid(member, texture, "invalid mipmap level");
        }

        public static Color[] GetPixels(Texture texture, TexelTextureNative t, string member, int slice, int mip)
        {
            Check(texture, t, member, slice, mip);
            if (!TextureFormats.CanDecode(t.Format)) throw Invalid(member, texture, "texture uses an unsupported format");
            int w = Width(t, mip), h = Height(t, mip);
            var level = Level(t, slice, mip, false);
            var result = new Color[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    result[y * w + x] = Decode(t.Format, level, w, x, y);
            return result;
        }

        public static Color32[] ToColor32(Color[] colors)
        {
            var result = new Color32[colors.Length];
            for (int i = 0; i < colors.Length; i++) result[i] = colors[i];
            return result;
        }

        /// `count` -1: no array (a Texture2DArray's message for it differs from Cubemap's, which
        /// passes 0).
        public static void SetPixels(Texture texture, TexelTextureNative t, string member, int slice, int mip, int count, TexelWriter write)
        {
            Check(texture, t, member, slice, mip);
            if (count < 0) throw Invalid(member, texture, "one of the arguments is not valid");
            if (!TextureFormats.CanEncode(t.Format)) throw Invalid(member, texture, "texture uses an unsupported format");
            int w = Width(t, mip), h = Height(t, mip);
            if (count < w * h) throw Invalid(member, texture, "size of data to be filled was larger than the size of data available in the source array");
            var level = Level(t, slice, mip, true);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    write(level, w, y * w + x, x, y);
        }

        /// Rebuilds each slice's mip levels from its level 0 when asked, marks the texels for
        /// upload and, when asked, drops the CPU copy once uploaded.
        public static void Apply(Texture texture, TexelTextureNative t, bool updateMipmaps, bool makeNoLongerReadable)
        {
            if (!t.Readable) throw texture.CreateNonReadableException(texture);
            if (updateMipmaps)
                for (int s = 0; s < t.Depth; s++) TexelAddressing.BuildMips(t, s);
            if (makeNoLongerReadable) t.Readable = false;
            t.ContentChanged();
            if (Threads.IsMainThread) GraphicsDevice.Current.Applied(t);
        }
    }
}
