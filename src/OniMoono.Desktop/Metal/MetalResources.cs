using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using static OniMoono.Desktop.Gl.GlConst;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// A texture or render texture on Metal (DeviceTexture.Mtl), device thread only. Every texture
    /// is in private storage, written by blits in the command buffer's order.
    /// - A texture: one MTLTexture (2D, 2D array, 3D or cube), its levels.
    /// - A render texture: its color texture (shader read and render target), a multisampled
    ///   texture when it has samples (resolved into the color one at the end of every pass that
    ///   draws into it), and a depth texture (DepthOnly: the texture is the depth texture).
    internal sealed class MetalTexture
    {
        public nint Texture, Multisampled, DepthTexture;
        public nint Format, DepthFormat;
        public int Width, Height, Depth = 1, Levels = 1, Layers = 1, Samples = 1;
        public uint Target = TexTarget2D;
        public bool RenderTarget, DepthOnly, HasStencil, Dirty;
        public TextureFormat StorageFormat = (TextureFormat)(-1);
        /// The sampler its settings select (owned by the device's cache).
        public nint Sampler;
        public byte[] UploadedTexels;
        /// The serial of the last command buffer that used it (sampled it, drew into it, read it
        /// back): an upload while that one is being encoded comes at its point of the frame
        /// (MetalDevice.UploadEncoder).
        public long UsedIn = -1;

        public void Release()
        {
            ObjC.Release(ref Multisampled);
            ObjC.Release(ref DepthTexture);
            ObjC.Release(ref Texture);
            Sampler = 0;
        }
    }

    /// A mesh's buffer on Metal (DeviceMesh.Mtl): every channel at its own offset, then the
    /// indices (32-bit), in one shared buffer. An upload never writes a buffer that command buffers
    /// not yet finished may read: it goes into a spare, one of the mesh's earlier buffers that the
    /// GPU is done with (MetalDevice.RetireMeshBuffer), or else a new buffer with room to grow, as
    /// VkMesh's. Draws recorded before the upload read the old buffer, which their command buffer
    /// keeps.
    internal sealed class MetalMesh
    {
        public nint Buffer;
        public long Size;
        public readonly long[] ChannelOffsets = new long[(int)Channel.Count];
        public long IndexOffset;
        /// Released by the game: its buffers the GPU is done with are released, not kept.
        public bool Released;

        public const int MaxSpares = 2;
        readonly (nint Buffer, long Size)[] spares = new (nint, long)[MaxSpares];

        /// The size a buffer is made with for a mesh that has changed (VkMesh.Capacity).
        public static long Capacity(long size) => Vulkan.VkMesh.Capacity(size);

        /// A spare of at least `size` bytes (the smallest), or (0, 0).
        public (nint Buffer, long Size) TakeSpare(long size)
        {
            int best = -1;
            for (int i = 0; i < MaxSpares; i++)
                if (spares[i].Buffer != 0 && spares[i].Size >= size && (best < 0 || spares[i].Size < spares[best].Size)) best = i;
            if (best < 0) return (0, 0);
            var taken = spares[best];
            spares[best] = (0, 0);
            return taken;
        }

        /// Keeps a buffer the GPU is done with; false when there is no room (the caller releases it).
        public bool AddSpare(nint buffer, long size)
        {
            for (int i = 0; i < MaxSpares; i++)
                if (spares[i].Buffer == 0)
                {
                    spares[i] = (buffer, size);
                    return true;
                }
            return false;
        }

        public int Spares
        {
            get
            {
                int n = 0;
                foreach (var s in spares) n += s.Buffer != 0 ? 1 : 0;
                return n;
            }
        }

        public void Release()
        {
            ObjC.Release(ref Buffer);
            for (int i = 0; i < MaxSpares; i++) ObjC.Release(ref spares[i].Buffer);
        }
    }

    internal sealed unsafe partial class MetalDevice
    {
        readonly HashSet<MetalTexture> liveTextures = new();
        readonly HashSet<MetalMesh> liveMeshes = new();
        readonly HashSet<MetalShaders> livePrograms = new();
        readonly Dictionary<(GlTextures.SamplerSettings, bool, bool), nint> samplers = new();
        readonly Dictionary<string, DeviceTexture> defaults = new();
        nint defaultSampler;
        /// What vertex inputs no mesh channel feeds read: zeros, white, (0, 0, 0, 1) as floats,
        /// (0, 0, 0, 1) as integers (16 bytes each).
        nint constants;
        byte[] conversionScratch;
        long unchangedUploads, partialUploads;

        void CreateShared()
        {
            var values = stackalloc uint[16];
            var f = (float*)values;
            for (int i = 0; i < 16; i++) values[i] = 0;
            f[4] = f[5] = f[6] = f[7] = 1f;
            f[11] = 1f;
            values[15] = 1;
            constants = Required(Send(Device, S.newBufferWithBytes, (nint)values, 64, Mtl.ResourceSharedUntracked), "constants buffer");
            defaultSampler = Required(Sampler(new GlTextures.SamplerSettings(FilterMode.Bilinear, TextureWrapMode.Repeat, TextureWrapMode.Repeat, TextureWrapMode.Repeat, 0, 1), false, false), "default sampler");
            foreach (var (name, r, g, bl, a) in DefaultTextures.Colors) MakeDefault(name, r, g, bl, a);
        }

        /// A 1x1 texture of a color for each sampler kind (as GlDevice's defaults).
        void MakeDefault(string name, byte r, byte g, byte b, byte a)
        {
            uint texel = (uint)(r | g << 8 | b << 16 | a << 24);
            var texels = stackalloc uint[6] { texel, texel, texel, texel, texel, texel };
            void Make(string key, uint target)
            {
                var t = new MetalTexture { Target = target, Width = 1, Height = 1, Format = Mtl.RGBA8Unorm, Sampler = defaultSampler };
                t.Layers = target == TexTargetCubeMap ? 6 : 1;
                t.Texture = Required(NewTexture(Type(target), Mtl.RGBA8Unorm, 1, 1, 1, 1, 1, 1, Mtl.UsageShaderRead), "default texture");
                var staging = Required(Send(Device, S.newBufferWithBytes, (nint)texels, 24, Mtl.ResourceStorageModeShared), "staging buffer");
                var blit = Required(BlitEncoder(), "blit encoder");
                for (int face = 0; face < t.Layers; face++)
                    Mtl.CopyBufferToTexture(blit, staging, (nuint)(face * 4), 4, 4, new MTLSize(1, 1, 1), t.Texture, (nuint)face, 0, default);
                ObjC.Release(ref staging);
                defaults[key] = new DeviceTexture { Target = target, RecordedTarget = target, Width = 1, Height = 1, Mtl = t };
            }
            Make(name, TexTarget2D);
            Make("array:" + name, TexTarget2DArray);
            Make("3d:" + name, TexTarget3D);
            Make("cube:" + name, TexTargetCubeMap);
        }

        DeviceTexture DefaultTexture(string name, uint target)
        {
            name ??= "";
            string prefix = target == TexTarget2DArray ? "array:" : target == TexTarget3D ? "3d:" : target == TexTargetCubeMap ? "cube:" : "";
            return defaults.TryGetValue(prefix + name, out var t) ? t : defaults[prefix + DefaultTextures.Unnamed];
        }

        static nint Type(uint target) => target switch
        {
            TexTarget2DArray => Mtl.Texture2DArray,
            TexTarget3D => Mtl.Texture3D,
            TexTargetCubeMap => Mtl.TextureCube,
            _ => Mtl.Texture2D,
        };

        /// A new private texture (+1), or 0 when Metal gives none (MetalRefusals).
        nint NewTexture(nint type, nint format, int width, int height, int depth, int levels, int layers, int samples, nint usage)
        {
            var d = New("MTLTextureDescriptor");
            if (d == 0) throw new InvalidOperationException("no MTLTextureDescriptor");
            try
            {
                Call(d, S.setTextureType, type);
                Call(d, S.setPixelFormat, format);
                Call(d, S.setWidth, Math.Max(1, width));
                Call(d, S.setHeight, Math.Max(1, height));
                Call(d, S.setDepth, Math.Max(1, depth));
                Call(d, S.setMipmapLevelCount, Math.Max(1, levels));
                if (type == Mtl.Texture2DArray) Call(d, S.setArrayLength, Math.Max(1, layers));
                if (samples > 1) Call(d, S.setSampleCount, samples);
                Call(d, S.setUsage, usage);
                Call(d, S.setStorageMode, Mtl.StoragePrivate);
                return Created(Send(Device, S.newTextureWithDescriptor, d), MetalRefusals.Texture, true,
                    () => $"newTextureWithDescriptor, {width}x{height}x{depth}, format {format}, {levels} levels, {layers} layers, {samples} samples");
            }
            finally
            {
                ObjC.Release(ref d);
            }
        }

        // ----- IResourceWork (device thread) -----

        public DeviceProgram Program(ShaderNative shader, int key)
        {
            var p = MetalPrograms.Get(Device, shader, key);
            if (p.Mtl != null) livePrograms.Add(p.Mtl);
            return p;
        }

        /// New render surfaces start cleared, as Unity's: color (0, 0, 0, 0), depth at the far
        /// plane (0, reversed), stencil 0.
        public void CreateRenderTexture(DeviceTexture g, RenderShape shape, string name)
        {
            var t = g.Mtl ??= new MetalTexture();
            liveTextures.Add(t);
            bool wasTarget = Unbind(t);
            t.Release();
            MakeRenderTexture(t, shape, name);
            if (wasTarget) SetTargetNow(lastTarget);
        }

        readonly HashSet<(nint, int)> fewerSamples = new();

        void MakeRenderTexture(MetalTexture t, RenderShape shape, string name)
        {
            t.RenderTarget = true;
            t.DepthOnly = shape.ColorFormat == GraphicsFormat.None;
            t.Dirty = false;
            t.Width = Math.Max(1, shape.Width);
            t.Height = Math.Max(1, shape.Height);
            t.Levels = Math.Max(1, shape.Levels);
            t.Samples = Math.Max(1, shape.Samples);
            t.Target = TexTarget2D;
            t.StorageFormat = (TextureFormat)(-1);
            t.Sampler = defaultSampler;
            t.Layers = t.Depth = 1;
            if (t.DepthOnly)
            {
                t.Samples = 1;
                t.Levels = 1;
                MakeDepth(t, Math.Max(shape.DepthBits, 16), 1, sampled: true);
                if (t.DepthTexture == 0) return;
                t.Texture = Retain(t.DepthTexture);
                t.Format = t.DepthFormat;
                ClearNew(t);
                return;
            }
            t.Format = MetalFormats.Color(shape.ColorFormat);
            t.Sampler = DefaultSamplerFor(t.Format);
            if (t.Samples > 1)
            {
                int asked = t.Samples;
                while (t.Samples > 1 && !SendBool(Device, S.supportsTextureSampleCount, t.Samples)) t.Samples /= 2;
                if (t.Samples != asked && fewerSamples.Add((t.Format, asked)))
                    EngineLog.Engine($"metal: {asked} samples are not supported on this device; render texture '{name}' gets {t.Samples}");
            }
            // Storage Metal refuses (MetalRefusals) is left out: without its color texture the
            // render texture has none (draws into it are left out, it samples as unbound, as a
            // texture that failed to load), without its multisampled one it is drawn without
            // multisampling, without depth it is drawn without depth.
            t.Texture = NewTexture(Mtl.Texture2D, t.Format, t.Width, t.Height, 1, t.Levels, 1, 1, Mtl.UsageShaderRead | Mtl.UsageRenderTarget);
            if (t.Texture == 0) return;
            if (t.Samples > 1) t.Multisampled = NewTexture(Mtl.Texture2DMultisample, t.Format, t.Width, t.Height, 1, 1, 1, t.Samples, Mtl.UsageRenderTarget);
            if (t.Multisampled == 0) t.Samples = 1;
            if (shape.DepthBits > 0) MakeDepth(t, shape.DepthBits, t.Samples, sampled: false);
            ClearNew(t);
        }

        void MakeDepth(MetalTexture t, int bits, int samples, bool sampled)
        {
            var (format, stencil) = MetalFormats.Depth(bits);
            t.DepthTexture = NewTexture(samples > 1 ? Mtl.Texture2DMultisample : Mtl.Texture2D, format, t.Width, t.Height, 1, 1, 1, samples,
                Mtl.UsageRenderTarget | (sampled ? Mtl.UsageShaderRead : 0));
            t.DepthFormat = t.DepthTexture != 0 ? format : 0;
            t.HasStencil = t.DepthTexture != 0 && stencil;
        }

        /// A new render texture's surfaces cleared, every level of its color, in a pass each.
        void ClearNew(MetalTexture t)
        {
            EndEncoder();
            for (int level = 0; level < (t.DepthOnly ? 1 : t.Levels); level++)
            {
                var rpd = Send(Class("MTLRenderPassDescriptor"), S.renderPassDescriptor);
                if (!t.DepthOnly)
                {
                    var color = Index(Send(rpd, S.colorAttachments), 0);
                    bool ms = t.Multisampled != 0 && level == 0;
                    Call(color, S.setTexture, ms ? t.Multisampled : t.Texture);
                    Call(color, S.setLevel, ms ? 0 : level);
                    Call(color, S.setLoadAction, Mtl.LoadClear);
                    Mtl.SetClearColor(color, new MTLClearColor(0, 0, 0, 0));
                    if (ms)
                    {
                        Call(color, S.setResolveTexture, t.Texture);
                        Call(color, S.setStoreAction, Mtl.StoreStoreAndMultisampleResolve);
                    }
                    else Call(color, S.setStoreAction, Mtl.StoreStore);
                }
                if (t.DepthTexture != 0 && level == 0) DepthAttachments(rpd, t.DepthTexture, t.HasStencil, clear: true, 0f);
                if (t.DepthTexture != 0 && level == 0) traffic.Read(t.DepthTexture);
                ClearPass(rpd, "a new render texture's clear");
            }
        }

        /// A pass that only loads and stores (its load actions clear), when the queue gives a
        /// command buffer and Metal an encoder (MetalRefusals).
        void ClearPass(nint rpd, string what)
        {
            var buffer = CommandBuffer();
            if (buffer == 0) return;
            var encoder = Created(Send(buffer, S.renderCommandEncoderWithDescriptor, rpd), MetalRefusals.RenderPass, false, () => $"renderCommandEncoderWithDescriptor, {what}");
            if (encoder == 0) return;
            if (MetalPassLog.On)
            {
                passLog.Started(encoder, what, () => "clear only");
                passLog.Ended();
            }
            Call(encoder, S.endEncoding);
            passes++;
        }

        /// The pass's depth (and stencil) attachments: loaded or cleared (to `depth`, stencil 0),
        /// and stored.
        static void DepthAttachments(nint rpd, nint texture, bool stencil, bool clear, float depth)
        {
            var d = Send(rpd, S.depthAttachment);
            Call(d, S.setTexture, texture);
            Call(d, S.setLoadAction, clear ? Mtl.LoadClear : Mtl.LoadLoad);
            Call(d, S.setStoreAction, Mtl.StoreStore);
            CallDouble(d, S.setClearDepth, depth);
            if (!stencil) return;
            var s = Send(rpd, S.stencilAttachment);
            Call(s, S.setTexture, texture);
            Call(s, S.setLoadAction, clear ? Mtl.LoadClear : Mtl.LoadLoad);
            Call(s, S.setStoreAction, Mtl.StoreStore);
            Call(s, S.setClearStencil, 0);
        }

        /// Before a render texture is read: mips rebuilt (multisampling is resolved at the end of
        /// every pass, by its store action).
        void PrepareForSampling(MetalTexture t, bool autoGenerateMips)
        {
            if (!t.Dirty || !t.RenderTarget || t.DepthOnly) return;
            t.Dirty = false;
            if (t.Levels > 1 && autoGenerateMips && BlitEncoder() is var blit and not 0) Call(blit, S.generateMipmapsForTexture, t.Texture);
        }

        public void UploadTexture(DeviceTexture g, TexelUpload u)
        {
            u.Copying.Wait();
            long started = MetalTimings.Start();
            try
            {
                Upload(g, u);
            }
            finally
            {
                MetalTimings.Add(ref MetalTimings.TextureUploads, started);
                if (u.Pooled) { if (u.Memory != null) UploadBuffers.Return(u.Memory); }
                else u.Memory?.Free();
                u.Memory = null;
            }
        }

        /// Storage is made once per size, format and shape; the texels go in by a blit from a
        /// shared staging buffer, in the command buffer's order.
        void Upload(DeviceTexture g, TexelUpload u)
        {
            var f = MetalFormats.Of(u.Format);
            if (f.BlockSize > 1 && (!BlockCompression || u.Width % f.BlockSize != 0 || u.Height % f.BlockSize != 0)) f = MetalFormats.Decoded(u.Format);
            int levels = Math.Max(1, u.MipCount);
            uint target = u.Target == TexTarget2DArray ? TexTarget2DArray : u.Target == TexTarget3D ? TexTarget3D : TexTarget2D;
            int layers = target == TexTarget2DArray ? Math.Max(1, u.Depth) : 1, depth = target == TexTarget3D ? Math.Max(1, u.Depth) : 1;
            var t = g.Mtl ??= new MetalTexture();
            liveTextures.Add(t);
            bool same = t.Texture != 0 && !t.RenderTarget && t.StorageFormat == u.Format && t.Target == target && t.Width == u.Width && t.Height == u.Height
                        && t.Levels == levels && t.Layers == layers && t.Depth == depth && t.Format == f.Format;
            if (same && u.Memory != null && target == TexTarget2D && UploadChanged(t, u, f, levels)) return;
            // Each level's place in one staging buffer.
            var places = new (long Offset, int Pitch, int Image, int W, int H, int D, int Slice, int Level)[levels * layers];
            long total = 0;
            for (int s = 0; s < layers; s++)
                for (int m = 0; m < levels; m++)
                {
                    int w = Math.Max(1, u.Width >> m), h = Math.Max(1, u.Height >> m), d = Math.Max(1, depth >> m);
                    int blocksWide = (w + f.BlockSize - 1) / f.BlockSize, blocksHigh = (h + f.BlockSize - 1) / f.BlockSize;
                    int pitch = blocksWide * f.BlockBytes, image = pitch * blocksHigh;
                    places[s * levels + m] = (total, pitch, image, w, h, d, s, m);
                    total = (total + (long)image * d + 15) & ~15L;
                }
            var (staging, stagingOffset, stagingBytes, own) = this.staging.Take(Math.Max(16, total), encodingSerial);
            if (staging == 0)
            {
                // No staging (MetalRefusals): the texture stays as it was.
                pendingTexels = null;
                return;
            }
            try
            {
                var into = (byte*)stagingBytes;
                foreach (var p in places)
                {
                    long bytes = (long)p.Image * p.D;
                    if (u.Memory == null)
                    {
                        new Span<byte>(into + p.Offset, (int)bytes).Clear();
                        continue;
                    }
                    long offset = target == TexTarget2DArray ? p.Slice * u.SliceBytes + u.MipOffset(p.Level) : u.MipOffset(p.Level);
                    long length = target == TexTarget3D ? u.MipSize(p.Level) : TextureFormats.MipSize(u.Format, p.W, p.H);
                    var data = MetalFormats.Convert(f, u.Format, u.Memory.Pointer + offset, length, p.W, p.H * p.D, ref conversionScratch);
                    data[..(int)Math.Min(data.Length, bytes)].CopyTo(new Span<byte>(into + p.Offset, (int)bytes));
                }
                if (!same)
                {
                    // Made before the old storage goes: when Metal gives none (MetalRefusals), the
                    // texture keeps what it had, or, new, samples as unbound.
                    var made = NewTexture(Type(target), f.Format, u.Width, u.Height, depth, levels, layers, 1, Mtl.UsageShaderRead);
                    if (made == 0)
                    {
                        pendingTexels = null;
                        return;
                    }
                    Unbind(t);
                    t.Release();
                    t.Texture = made;
                    // A new texture: no command buffer has used it yet.
                    t.UsedIn = -1;
                    t.Format = f.Format;
                    t.Target = target;
                    t.Width = u.Width;
                    t.Height = u.Height;
                    t.Levels = levels;
                    t.Layers = layers;
                    t.Depth = depth;
                    t.RenderTarget = t.DepthOnly = false;
                    t.StorageFormat = u.Format;
                    t.Sampler = DefaultSamplerFor(f.Format);
                }
                var blit = UploadEncoder(t);
                // No command buffer (MetalRefusals): the texels are not copied in, and none are
                // kept to compare the next upload with.
                t.UploadedTexels = blit != 0 ? pendingTexels : null;
                pendingTexels = null;
                if (blit == 0) return;
                foreach (var p in places)
                    Mtl.CopyBufferToTexture(blit, staging, (nuint)(stagingOffset + p.Offset), (nuint)p.Pitch, (nuint)(target == TexTarget3D ? p.Image : 0),
                        new MTLSize((nuint)p.W, (nuint)p.H, (nuint)p.D), t.Texture, (nuint)p.Slice, (nuint)p.Level, default);
            }
            finally
            {
                if (own) ObjC.Release(ref staging);
            }
        }

        const long UploadedTexelsLimit = 4 << 20;

        /// GlTextures.UploadChanged, as the Direct3D 11 device's: a re-upload into the same
        /// storage sends only the rows between the first and the last that changed, or none.
        bool UploadChanged(MetalTexture t, TexelUpload u, in MetalTextureFormat f, int levels)
        {
            long length = u.MipSize(0);
            if (levels != 1 || f.Conversion != MetalConversion.None || f.BlockSize > 1 || length > UploadedTexelsLimit || length % u.Height != 0) return false;
            var now = new ReadOnlySpan<byte>(u.Memory.Pointer + u.Base, (int)length);
            var before = t.UploadedTexels;
            if (before == null || before.Length != length)
            {
                // Kept after this upload (Upload clears it, so set it after).
                pendingTexels = now.ToArray();
                return false;
            }
            int rowBytes = (int)(length / u.Height), first = 0, last = u.Height - 1;
            while (first < u.Height && now.Slice(first * rowBytes, rowBytes).SequenceEqual(before.AsSpan(first * rowBytes, rowBytes))) first++;
            if (first >= u.Height)
            {
                unchangedUploads++;
                return true;
            }
            while (now.Slice(last * rowBytes, rowBytes).SequenceEqual(before.AsSpan(last * rowBytes, rowBytes))) last--;
            var changed = now.Slice(first * rowBytes, (last - first + 1) * rowBytes);
            var (staging, offset, bytes, own) = this.staging.Take(changed.Length, encodingSerial);
            // No staging (MetalRefusals): the texture keeps its texels, and the copy it is
            // compared with stays theirs.
            if (staging == 0) return true;
            changed.CopyTo(new Span<byte>((byte*)bytes, changed.Length));
            var blit = UploadEncoder(t);
            if (blit != 0)
                Mtl.CopyBufferToTexture(blit, staging, (nuint)offset, (nuint)rowBytes, 0, new MTLSize((nuint)u.Width, (nuint)(last - first + 1), 1), t.Texture, 0, 0, new MTLOrigin(0, (nuint)first, 0));
            if (own) ObjC.Release(ref staging);
            if (blit == 0) return true;
            changed.CopyTo(before.AsSpan(first * rowBytes));
            partialUploads++;
            return true;
        }

        byte[] pendingTexels;

        /// Point: nearest; Bilinear: linear within a level, nearest level; Trilinear: linear
        /// across levels; anisotropy above 1 with a filter other than Point (as the Direct3D 11
        /// device's samplers). Metal's sampler has no LOD bias: a bias is left out.
        public void ApplySampler(DeviceTexture g, GlTextures.SamplerSettings s)
        {
            var t = g.Mtl;
            if (t == null || t.Texture == 0) return;
            t.Sampler = Sampler(s with { FilterMode = MetalFormats.Filter(s.FilterMode, t.Format, Float32Filtering) }, t.Levels > 1, t.Target == TexTarget3D);
        }

        /// The default sampler (bilinear, repeat), nearest for a format the GPU does not filter.
        nint DefaultSamplerFor(nint format)
            => MetalFormats.Filter(FilterMode.Bilinear, format, Float32Filtering) == FilterMode.Bilinear ? defaultSampler
                : Sampler(new GlTextures.SamplerSettings(FilterMode.Point, TextureWrapMode.Repeat, TextureWrapMode.Repeat, TextureWrapMode.Repeat, 0, 1), false, false);

        /// The sampler of the settings (made once and kept), or 0 when Metal gives none: a draw
        /// then binds the default sampler (MetalRefusals), and the next use asks again.
        nint Sampler(GlTextures.SamplerSettings s, bool mips, bool volume)
        {
            var key = (s, mips, volume);
            if (samplers.TryGetValue(key, out var known)) return known;
            var d = New("MTLSamplerDescriptor");
            if (d == 0) return refusals.Check(0, MetalRefusals.Sampler, () => "no MTLSamplerDescriptor");
            try
            {
                bool point = s.FilterMode == FilterMode.Point;
                Call(d, S.setMinFilter, point ? Mtl.FilterNearest : Mtl.FilterLinear);
                Call(d, S.setMagFilter, point ? Mtl.FilterNearest : Mtl.FilterLinear);
                Call(d, S.setMipFilter, !mips ? Mtl.MipNotMipmapped : point || s.FilterMode == FilterMode.Bilinear ? Mtl.MipNearest : Mtl.MipLinear);
                int anisotropy = Math.Clamp(s.Aniso, 1, 16);
                if (!point && anisotropy > 1) Call(d, S.setMaxAnisotropy, anisotropy);
                Call(d, S.setSAddressMode, Address(s.WrapU));
                Call(d, S.setTAddressMode, Address(s.WrapV));
                Call(d, S.setRAddressMode, volume ? Address(s.WrapW) : Mtl.AddressRepeat);
                var state = Created(Send(Device, S.newSamplerStateWithDescriptor, d), MetalRefusals.Sampler, true, () => $"newSamplerStateWithDescriptor, {s.FilterMode}");
                if (state != 0) samplers[key] = state;
                return state;
            }
            finally
            {
                ObjC.Release(ref d);
            }
        }

        static nint Address(TextureWrapMode m) => m switch
        {
            TextureWrapMode.Clamp => Mtl.AddressClampToEdge,
            TextureWrapMode.Mirror => Mtl.AddressMirrorRepeat,
            TextureWrapMode.MirrorOnce => Mtl.AddressMirrorClampToEdge,
            _ => Mtl.AddressRepeat,
        };

        public void UploadMesh(DeviceMesh d, MeshUpload upload)
        {
            long started = MetalTimings.Start();
            try
            {
                if (MeshNative.VerifyReuse) MeshReuseVerify.Uploading(upload);
                CopyMesh(d, upload);
            }
            finally
            {
                MetalTimings.Add(ref MetalTimings.MeshUploads, started);
                upload.Ran();
            }
        }

        void CopyMesh(DeviceMesh d, MeshUpload upload)
        {
            var m = d.Mtl ??= new MetalMesh();
            liveMeshes.Add(m);
            var layout = MeshBufferLayout(upload, m.ChannelOffsets.Length, out long indexOffset, out long size);
            var (buffer, capacity) = m.TakeSpare(size);
            if (buffer == 0)
            {
                capacity = m.Buffer != 0 ? MetalMesh.Capacity(size) : size;
                // When Metal gives none (MetalRefusals) the mesh keeps its earlier buffer and
                // contents, or, new, is not drawn.
                buffer = NewSharedBuffer(capacity);
                if (buffer == 0) return;
            }
            var into = new Span<byte>((byte*)Send(buffer, S.contents), (int)capacity);
            for (int c = 0; c < upload.Channels.Length; c++)
                if (upload.Channels[c] is { } array) AsBytes(array, upload.VertexCount).CopyTo(into[(int)layout[c]..]);
            if (upload.Indices != null) MemoryMarshal.AsBytes(upload.Indices.AsSpan(0, upload.IndexCount)).CopyTo(into[(int)indexOffset..]);
            if (m.Buffer != 0) RetireMeshBuffer(m, m.Buffer, m.Size);
            m.Buffer = buffer;
            m.Size = capacity;
            m.IndexOffset = indexOffset;
            layout.CopyTo(m.ChannelOffsets);
        }

        /// Where an upload's channels go in its mesh buffer (16-byte aligned; -1: absent), where
        /// its indices go, and the bytes it needs.
        internal static long[] MeshBufferLayout(MeshUpload upload, int channels, out long indexOffset, out long size)
        {
            var offsets = new long[channels];
            long total = 0;
            for (int c = 0; c < channels; c++)
            {
                offsets[c] = -1;
                if (c >= upload.Channels.Length || upload.Channels[c] is not { } array) continue;
                offsets[c] = total;
                total = (total + AsBytes(array, upload.VertexCount).Length + 15) / 16 * 16;
            }
            indexOffset = total;
            size = Math.Max(16, total + (long)(upload.Indices != null ? upload.IndexCount : 0) * 4);
            return offsets;
        }

        static ReadOnlySpan<byte> AsBytes(Array a, int count) => a switch
        {
            Vector3[] v => MemoryMarshal.AsBytes(v.AsSpan(0, Math.Min(count, v.Length))),
            Vector4[] v => MemoryMarshal.AsBytes(v.AsSpan(0, Math.Min(count, v.Length))),
            Color[] v => MemoryMarshal.AsBytes(v.AsSpan(0, Math.Min(count, v.Length))),
            Color32[] v => MemoryMarshal.AsBytes(v.AsSpan(0, Math.Min(count, v.Length))),
            _ => throw new NotSupportedException(a.GetType().Name),
        };

        // ----- Releases (device thread) -----

        void ReleaseTexture(DeviceTexture g)
        {
            var t = g.Mtl;
            if (t == null) return;
            g.Mtl = null;
            liveTextures.Remove(t);
            Unbind(t);
            t.Release();
        }

        void ReleaseMesh(DeviceMesh d)
        {
            var m = d.Mtl;
            if (m == null) return;
            d.Mtl = null;
            liveMeshes.Remove(m);
            m.Released = true;
            m.Release();
        }

        void ReleasePrograms(DeviceProgramSet set)
        {
            foreach (var p in set.Programs.Values)
                if (p.Mtl != null)
                {
                    livePrograms.Remove(p.Mtl);
                    if (lastPipelineProgram == p.Mtl) lastPipelineProgram = null;
                    p.Mtl.Release();
                    p.Mtl = null;
                }
            set.Programs.Clear();
        }

        void ReleaseShared()
        {
            staging.Release();
            foreach (var t in liveTextures) t.Release();
            liveTextures.Clear();
            foreach (var m in liveMeshes) m.Release();
            liveMeshes.Clear();
            while (retiredMeshBuffers.Count > 0)
            {
                var r = retiredMeshBuffers.Dequeue();
                ObjC.Release(ref r.Buffer);
            }
            foreach (var p in livePrograms) p.Release();
            livePrograms.Clear();
            lastPipelineProgram = null;
            foreach (var t in defaults.Values) t.Mtl?.Release();
            defaults.Clear();
            foreach (var key in new List<(GlTextures.SamplerSettings, bool, bool)>(samplers.Keys))
            {
                var s = samplers[key];
                ObjC.Release(ref s);
            }
            samplers.Clear();
            defaultSampler = 0;
            ObjC.Release(ref constants);
            foreach (var state in new List<nint>(depthStates.Values))
            {
                var s = state;
                ObjC.Release(ref s);
            }
            depthStates.Clear();
            lastDepthState = 0;
            ReleaseClears();
            ReleaseScreens();
        }
    }
}
