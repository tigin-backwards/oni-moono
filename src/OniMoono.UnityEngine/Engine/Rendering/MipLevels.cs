using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace OniMoono.Engine.Rendering
{
    /// A mip level from the one above, as Texture2D.Apply makes it in the original player
    /// (tools/UnityProbe `random`, tex-mips): a bilinear sample at each texel's center, across
    /// first and then down. Integer channels round down after each of the two, to the bit for
    /// even sizes; for odd ones nine in ten match, the others come out one higher.
    internal static class MipLevels
    {
        public static void Build(TextureFormat format, ReadOnlySpan<byte> src, int sw, int sh, Span<byte> dst, int dw, int dh)
        {
            switch (format)
            {
                case TextureFormat.Alpha8 or TextureFormat.R8:
                    Channels(src, sw, sh, dst, dw, dh, 1);
                    return;
                case TextureFormat.RG16:
                    Channels(src, sw, sh, dst, dw, dh, 2);
                    return;
                case TextureFormat.RGB24:
                    Channels(src, sw, sh, dst, dw, dh, 3);
                    return;
                case TextureFormat.RGBA32 or TextureFormat.ARGB32 or TextureFormat.BGRA32:
                    Channels(src, sw, sh, dst, dw, dh, 4);
                    return;
                case TextureFormat.R16:
                    Channels(Words(src), sw, sh, Words(dst), dw, dh, 1);
                    return;
                case TextureFormat.RG32:
                    Channels(Words(src), sw, sh, Words(dst), dw, dh, 2);
                    return;
                case TextureFormat.RGB48:
                    Channels(Words(src), sw, sh, Words(dst), dw, dh, 3);
                    return;
                case TextureFormat.RGBA64:
                    Channels(Words(src), sw, sh, Words(dst), dw, dh, 4);
                    return;
                case TextureFormat.RGB565:
                    Packed(Words(src), sw, sh, Words(dst), dw, dh, 5, 6, 5, 0);
                    return;
                case TextureFormat.ARGB4444 or TextureFormat.RGBA4444:
                    Packed(Words(src), sw, sh, Words(dst), dw, dh, 4, 4, 4, 4);
                    return;
                default:
                    Colors(format, src, sw, sh, dst, dw, dh);
                    return;
            }
        }

        static ReadOnlySpan<ushort> Words(ReadOnlySpan<byte> bytes) => MemoryMarshal.Cast<byte, ushort>(bytes);
        static Span<ushort> Words(Span<byte> bytes) => MemoryMarshal.Cast<byte, ushort>(bytes);

        /// The two texels of a row or column around texel i's center, and the second's weight in
        /// 256ths. An even size halves: texels 2i and 2i + 1, 128.
        static (int First, int Second, int Weight) Around(int i, int from, int to)
        {
            int at = (2 * i + 1) * from - to, first = at / (2 * to);
            return (first, Math.Min(first + 1, from - 1), at % (2 * to) * 128 / to);
        }

        static int Mix(int a, int b, int weight) => (a * (256 - weight) + b * weight) >> 8;

        static void Channels(ReadOnlySpan<byte> src, int sw, int sh, Span<byte> dst, int dw, int dh, int channels)
        {
            for (int y = 0; y < dh; y++)
            {
                var (y0, y1, wy) = Around(y, sh, dh);
                var low = src.Slice(y0 * sw * channels, sw * channels);
                var high = src.Slice(y1 * sw * channels, sw * channels);
                var to = dst.Slice(y * dw * channels, dw * channels);
                for (int x = 0; x < dw; x++)
                {
                    var (x0, x1, wx) = Around(x, sw, dw);
                    for (int c = 0; c < channels; c++)
                    {
                        int a = x0 * channels + c, b = x1 * channels + c;
                        to[x * channels + c] = (byte)Mix(Mix(low[a], low[b], wx), Mix(high[a], high[b], wx), wy);
                    }
                }
            }
        }

        static void Channels(ReadOnlySpan<ushort> src, int sw, int sh, Span<ushort> dst, int dw, int dh, int channels)
        {
            for (int y = 0; y < dh; y++)
            {
                var (y0, y1, wy) = Around(y, sh, dh);
                var low = src.Slice(y0 * sw * channels, sw * channels);
                var high = src.Slice(y1 * sw * channels, sw * channels);
                var to = dst.Slice(y * dw * channels, dw * channels);
                for (int x = 0; x < dw; x++)
                {
                    var (x0, x1, wx) = Around(x, sw, dw);
                    for (int c = 0; c < channels; c++)
                    {
                        int a = x0 * channels + c, b = x1 * channels + c;
                        to[x * channels + c] = (ushort)Mix(Mix(low[a], low[b], wx), Mix(high[a], high[b], wx), wy);
                    }
                }
            }
        }

        /// 16-bit texels of up to four channels, their widths from the high bits down.
        static void Packed(ReadOnlySpan<ushort> src, int sw, int sh, Span<ushort> dst, int dw, int dh, int bits0, int bits1, int bits2, int bits3)
        {
            ReadOnlySpan<int> widths = [bits0, bits1, bits2, bits3];
            for (int y = 0; y < dh; y++)
            {
                var (y0, y1, wy) = Around(y, sh, dh);
                for (int x = 0; x < dw; x++)
                {
                    var (x0, x1, wx) = Around(x, sw, dw);
                    int a = src[y0 * sw + x0], b = src[y0 * sw + x1], c = src[y1 * sw + x0], d = src[y1 * sw + x1];
                    int texel = 0, shift = 16;
                    foreach (int bits in widths)
                    {
                        shift -= bits;
                        int mask = (1 << bits) - 1;
                        texel |= Mix(Mix(a >> shift & mask, b >> shift & mask, wx), Mix(c >> shift & mask, d >> shift & mask, wx), wy) << shift;
                    }
                    dst[y * dw + x] = (ushort)texel;
                }
            }
        }

        static void Colors(TextureFormat format, ReadOnlySpan<byte> src, int sw, int sh, Span<byte> dst, int dw, int dh)
        {
            for (int y = 0; y < dh; y++)
            {
                var (y0, y1, _) = Around(y, sh, dh);
                float fy = (y + 0.5f) * sh / dh - 0.5f - y0;
                for (int x = 0; x < dw; x++)
                {
                    var (x0, x1, _) = Around(x, sw, dw);
                    float fx = (x + 0.5f) * sw / dw - 0.5f - x0;
                    var low = Color.LerpUnclamped(TextureFormats.Decode(format, src, sw, x0, y0), TextureFormats.Decode(format, src, sw, x1, y0), fx);
                    var high = Color.LerpUnclamped(TextureFormats.Decode(format, src, sw, x0, y1), TextureFormats.Decode(format, src, sw, x1, y1), fx);
                    TextureFormats.Encode(format, dst, dw, x, y, Color.LerpUnclamped(low, high, fy));
                }
            }
        }
    }
}
