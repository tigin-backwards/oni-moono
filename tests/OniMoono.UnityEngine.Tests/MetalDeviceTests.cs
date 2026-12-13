using System;
using System.Collections.Generic;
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
        public void EncoderBudgetSplitsAFrameIntoFullCommandBuffers()
        {
            // #207: a frame of 300 passes with a budget of 128 goes into command buffers of 128,
            // 128 and 44; a commit for another reason (a readback) starts the count again.
            var budget = new MetalEncoderBudget(128);
            int buffers = 1;
            var sizes = new List<int>();
            int inBuffer = 0;
            for (int pass = 0; pass < 300; pass++)
            {
                if (budget.Full)
                {
                    budget.Committed(full: true);
                    sizes.Add(inBuffer);
                    inBuffer = 0;
                    buffers++;
                }
                budget.Started();
                inBuffer++;
            }
            sizes.Add(inBuffer);
            Assert.Equal([128, 128, 44], sizes);
            Assert.Equal(3, buffers);
            Assert.Equal(2, budget.Splits);
            Assert.Equal(128, budget.MostInBuffer);
            Assert.Equal(300, budget.MostInFrame);

            budget.Committed();
            budget.FrameEnded();
            for (int pass = 0; pass < 100; pass++) budget.Started();
            budget.Committed();
            Assert.False(budget.Full);
            for (int pass = 0; pass < 100; pass++) budget.Started();
            Assert.False(budget.Full);
            Assert.Equal(2, budget.Splits);
            Assert.Equal(300, budget.MostInFrame);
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
            // Frame stats' Metal thread line: the drawable, in-flight and covered waits are left out
            // of busy and of present, and the GPU's time is per frame presented.
            long ms = System.Diagnostics.Stopwatch.Frequency / 1000;
            OniMoono.Desktop.Gl.GlTimings.Busy = 10 * ms;
            MetalTimings.Present = 6 * ms;
            MetalTimings.DrawableWait = 3 * ms;
            MetalTimings.InFlightWait = 1 * ms;
            MetalTimings.Covered = 2 * ms;
            MetalTimings.CoveredFrames = 3;
            OniMoono.Desktop.Gl.GlTimings.Busy += 2 * ms;
            MetalTimings.Present += 2 * ms;
            MetalTimings.Draws = 2 * ms;
            MetalTimings.Buffers = 6;
            MetalTimings.BufferBytes = 4000;
            string text = MetalTimings.Take(2);
            Assert.StartsWith("metal thread busy 3.00: draws 1.00 ", text);
            Assert.Contains(", present 1.00, ", text);
            Assert.Contains("waits: drawable 1.50, frames in flight 0.50, covered 1.00 (3 frames); buffers made 3.0 (2 KB)", text);
            Assert.Equal((0L, 0L, 0L), (MetalTimings.Present, MetalTimings.Buffers, OniMoono.Desktop.Gl.GlTimings.Busy));
            MetalTimings.GpuSeconds = 0.012;
            MetalTimings.GpuBuffers = 3;
            MetalTimings.Presents = 2;
            Assert.Equal(6.0, MetalTimings.TakeGpuMilliseconds(), 6);
            Assert.Equal(-1, MetalTimings.TakeGpuMilliseconds());
        }

        [Fact]
        public void MeshUploadsShareOneBufferAndReuseSpares()
        {
            // Channels 16-byte aligned, then the indices, in one buffer.
            var upload = new OniMoono.Desktop.Gl.MeshUpload { VertexCount = 3, Indices = [0, 1, 2], IndexCount = 3 };
            upload.Channels[(int)OniMoono.Desktop.Gl.Channel.Position] = new Vector3[3];
            upload.Channels[(int)OniMoono.Desktop.Gl.Channel.Color] = new Color32[3];
            var offsets = MetalDevice.MeshBufferLayout(upload, upload.Channels.Length, out long indexOffset, out long size);
            Assert.Equal(0, offsets[(int)OniMoono.Desktop.Gl.Channel.Position]);
            Assert.Equal(48, offsets[(int)OniMoono.Desktop.Gl.Channel.Color]);
            Assert.Equal(-1, offsets[(int)OniMoono.Desktop.Gl.Channel.Normal]);
            Assert.Equal((64L, 76L), (indexOffset, size));
            // A spare goes to an upload it holds, the smallest first; two are kept.
            var mesh = new MetalMesh();
            Assert.True(mesh.AddSpare(10, 512));
            Assert.True(mesh.AddSpare(11, 256));
            Assert.False(mesh.AddSpare(12, 1024));
            Assert.Equal(((nint)0, 0L), mesh.TakeSpare(600));
            Assert.Equal(((nint)11, 256L), mesh.TakeSpare(200));
            Assert.Equal(((nint)10, 512L), mesh.TakeSpare(200));
            Assert.Equal(0, mesh.Spares);
            Assert.Equal(1024 + 128 + 128, MetalMesh.Capacity(1024));
        }

        [Fact]
        public unsafe void StagingTakesPiecesOfChunksAndReusesFinishedOnes()
        {
            var memory = new Dictionary<nint, IntPtr>();
            nint next = 100;
            var staging = new MetalStaging(length =>
            {
                memory[++next] = System.Runtime.InteropServices.Marshal.AllocHGlobal((nint)length);
                return next;
            })
            { ContentsOf = b => memory[b] };
            try
            {
                // Pieces of one chunk, 256 bytes apart at least, for command buffer 1.
                var a = staging.Take(10, 1);
                var b = staging.Take(300, 1);
                Assert.Equal((a.Buffer, 0L, false), (b.Buffer, a.Offset, b.Own));
                Assert.Equal(256L, b.Offset);
                Assert.Equal(memory[a.Buffer] + 256, b.Pointer);
                // A large piece is its own buffer.
                var large = staging.Take(MetalStaging.ChunkBytes / 2, 1);
                Assert.True(large.Own);
                Assert.NotEqual(a.Buffer, large.Buffer);
                // Filling the chunk in command buffer 2 retires it with 2 and starts another.
                for (int i = 0; i < 4; i++) staging.Take(MetalStaging.ChunkBytes / 4, 2);
                var c = staging.Take(MetalStaging.ChunkBytes / 4, 3);
                Assert.NotEqual(a.Buffer, c.Buffer);
                Assert.Equal(2, staging.ChunksMade);
                // Command buffer 1 finished: not enough. 2 finished: its chunk comes back.
                staging.Completed(1);
                for (int i = 0; i < 3; i++) staging.Take(MetalStaging.ChunkBytes / 4, 3);
                Assert.Equal(3, staging.ChunksMade);
                staging.Completed(3);
                for (int i = 0; i < 8; i++) staging.Take(MetalStaging.ChunkBytes / 4, 4);
                Assert.Equal(3, staging.ChunksMade);
            }
            finally
            {
                staging.Release();
                foreach (var m in memory.Values) System.Runtime.InteropServices.Marshal.FreeHGlobal(m);
            }
        }

        [Fact]
        public unsafe void StagingWithoutABufferGivesNoneAndRetiresEachChunkOnce()
        {
            // The runner's paravirtual device refused buffers when short of memory (macos-metal.md
            // §18): a full chunk was retired, the next refused, and the same chunk retired again
            // at the next Take, so it came back twice and was released twice (a crash in
            // objc_release).
            var memory = new Dictionary<nint, IntPtr>();
            var released = new List<nint>();
            nint next = 100;
            bool refuse = false;
            var staging = new MetalStaging(length =>
            {
                if (refuse) return 0;
                memory[++next] = System.Runtime.InteropServices.Marshal.AllocHGlobal((nint)length);
                return next;
            })
            { ContentsOf = b => memory[b] };
            try
            {
                var first = staging.Take(MetalStaging.ChunkBytes / 4, 1);
                for (int i = 0; i < 3; i++) staging.Take(MetalStaging.ChunkBytes / 4, 1);
                refuse = true;
                // The chunk is full and no other comes: nothing, twice, and no buffer of its own.
                Assert.Equal((nint)0, staging.Take(MetalStaging.ChunkBytes / 4, 2).Buffer);
                Assert.Equal((nint)0, staging.Take(MetalStaging.ChunkBytes / 4, 2).Buffer);
                Assert.Equal((nint)0, staging.Take(MetalStaging.ChunkBytes, 2).Buffer);
                refuse = false;
                // Command buffer 2 finished: the first chunk comes back once, used by one Take
                // and then a new chunk by the next.
                staging.Completed(2);
                var again = staging.Take(MetalStaging.ChunkBytes / 4, 3);
                Assert.Equal(first.Buffer, again.Buffer);
                for (int i = 0; i < 3; i++) staging.Take(MetalStaging.ChunkBytes / 4, 3);
                Assert.NotEqual(first.Buffer, staging.Take(MetalStaging.ChunkBytes / 4, 3).Buffer);
                Assert.Equal(2, staging.ChunksMade);
            }
            finally
            {
                staging.Release();
                foreach (var m in memory.Values) System.Runtime.InteropServices.Marshal.FreeHGlobal(m);
            }
        }

        [Fact]
        public void RefusalsAreLoggedOncePerKindAndInjectedEveryNth()
        {
            var lines = new List<string>();
            var refusals = new MetalRefusals("texture-every:3, depth-every:1, drawable-every:2, unknown-every:2, buffer-every:x", lines.Add);
            // Nothing refused before the device has started.
            Assert.False(refusals.Inject(MetalRefusals.DepthStencil));
            refusals.Started = true;
            // Every third texture, every depth-stencil state; nothing else injected.
            var injected = new bool[6];
            for (int i = 0; i < injected.Length; i++) injected[i] = refusals.Inject(MetalRefusals.Texture);
            Assert.Equal(new[] { false, false, true, false, false, true }, injected);
            Assert.True(refusals.Inject(MetalRefusals.DepthStencil));
            Assert.False(refusals.Inject(MetalRefusals.Buffer));
            Assert.False(refusals.Inject(MetalRefusals.Pipeline));
            // A handle passes; nil is a refusal, logged the first time of its kind only, its
            // detail made only then.
            int details = 0;
            Assert.Equal((nint)5, refusals.Check(5, MetalRefusals.Texture, () => $"d{++details}"));
            Assert.Equal((nint)0, refusals.Check(0, MetalRefusals.Texture, () => $"d{++details}"));
            Assert.Equal((nint)0, refusals.Check(0, MetalRefusals.Texture, () => $"d{++details}"));
            refusals.Note(MetalRefusals.DepthStencil, () => "state");
            refusals.Note(MetalRefusals.Drawable, () => "drawable");
            Assert.Equal(1, details);
            Assert.Equal(3, lines.Count);
            Assert.StartsWith("metal: the device gave no texture (d1); the texture keeps the storage it had", lines[0]);
            Assert.Contains("depth-stencil state (state); the draw is left out", lines[1]);
            Assert.Equal((4L, 2L, 3L), (refusals.Total, refusals.Of(MetalRefusals.Texture), refusals.Failures));
            // No faults asked for: nothing injected.
            var none = new MetalRefusals(null, null) { Started = true };
            Assert.False(none.Inject(MetalRefusals.Texture));
            none.Note(MetalRefusals.Buffer, null);
            Assert.Equal(1L, none.Total);
        }

        [Fact]
        public void ConstantBlocksAreSetOnlyWhenTheyChange()
        {
            var bound = new MetalBoundBytes();
            byte[] a = [1, 2, 3, 4], b = [1, 2, 3, 5];
            Assert.True(bound.Changed(0, 1, a));
            Assert.False(bound.Changed(0, 1, a));
            // Another stage, another slot, other bytes, another length: each set.
            Assert.True(bound.Changed(1, 1, a));
            Assert.True(bound.Changed(0, 2, a));
            Assert.True(bound.Changed(0, 1, b));
            Assert.True(bound.Changed(0, 1, b.AsSpan(0, 3)));
            Assert.False(bound.Changed(0, 1, a.AsSpan(0, 3)));
            // A new encoder holds nothing; slots past the cache always set.
            bound.Forget();
            Assert.True(bound.Changed(0, 1, a.AsSpan(0, 3)));
            Assert.True(bound.Changed(0, MetalBoundBytes.Slots, a));
            Assert.True(bound.Changed(0, MetalBoundBytes.Slots, a));
            Assert.Equal((8L, 2L), (bound.Set, bound.Unchanged));
        }

        [Fact]
        public void PassTrafficCountsWhatTileMemoryLoadsAndStores()
        {
            var t = new MetalPassTraffic();
            // A cleared pass with depth 7 that tests depth: stores 100 color and 50 depth.
            t.Started(100, true, 0, 7, 50, true, false);
            t.Draw(true);
            t.Ended();
            Assert.Equal((0L, 150L), (t.Loaded, t.Stored));
            // The next pass loads it: depth read, nothing wasted. Its draws leave depth alone.
            t.Started(100, false, 0, 7, 50, false, false);
            t.Draw(false);
            t.EndedByClear();
            t.Ended();
            Assert.Equal((150L, 300L, 0L), (t.Loaded, t.Stored, t.DepthNeverRead));
            Assert.Equal((1L, 100L, 1L), (t.DepthUnusedPasses, t.DepthUnusedBytes, t.EndedByClears));
            // Cleared again before anything read it: the last store was for nothing.
            t.Started(0, true, 0, 7, 50, true, false);
            t.Ended();
            Assert.Equal(50L, t.DepthNeverRead);
            // Sampled in between: read.
            t.Read(7);
            t.Started(0, true, 0, 7, 50, true, true);
            Assert.Equal((50L, 1L, 4L), (t.DepthNeverRead, t.Multisampled, t.Passes));
            Assert.StartsWith("attachments loaded 0 KB", t.Take(1));
            Assert.Equal(0L, t.Passes);
        }

        [Fact]
        public void BuffersAreBoundByOffsetWhenTheBufferIsBound()
        {
            var bound = new MetalBoundBuffers();
            Assert.Equal(BufferBind.Buffer, bound.Bind(0, 1, 7, 0));
            Assert.Equal(BufferBind.None, bound.Bind(0, 1, 7, 0));
            // The same buffer at another offset: the offset alone.
            Assert.Equal(BufferBind.Offset, bound.Bind(0, 1, 7, 256));
            Assert.Equal(BufferBind.None, bound.Bind(0, 1, 7, 256));
            // Another stage or slot holds nothing yet; another buffer is set.
            Assert.Equal(BufferBind.Buffer, bound.Bind(1, 1, 7, 256));
            Assert.Equal(BufferBind.Buffer, bound.Bind(0, 2, 7, 256));
            Assert.Equal(BufferBind.Buffer, bound.Bind(0, 1, 8, 256));
            // A slot let go of, and a new encoder: the buffer is set again.
            bound.Forget(0, 1);
            Assert.Equal(BufferBind.Buffer, bound.Bind(0, 1, 8, 256));
            bound.Forget();
            Assert.Equal(BufferBind.Buffer, bound.Bind(0, 1, 8, 256));
            Assert.Equal(BufferBind.Buffer, bound.Bind(1, 1, 7, 256));
        }

        [Fact]
        public void ACoveredWindowSkipsItsDrawableOnceItWasVisible()
        {
            bool seen = false;
            // Not yet on screen: reported occluded, but the first frames still ask for drawables.
            Assert.False(MetalOcclusion.Skip(0, ref seen));
            Assert.False(MetalOcclusion.Skip(MetalOcclusion.Visible, ref seen));
            Assert.True(seen);
            // Covered or minimized: skipped; other bits of the state change nothing.
            Assert.True(MetalOcclusion.Skip(0, ref seen));
            Assert.True(MetalOcclusion.Skip(~MetalOcclusion.Visible, ref seen));
            Assert.False(MetalOcclusion.Skip(MetalOcclusion.Visible | 1, ref seen));
        }

        /// The display kept awake as Klei's player keeps it: pmset lists the assertion, of its type
        /// and name, while it is held, and not after it is let go.
        [Fact]
        public void TheDisplayAssertionIsListedAsTheOriginals()
        {
            if (!OperatingSystem.IsMacOS()) Assert.Skip("macOS only (IOKit's power assertions)");
            Assert.True(MetalDevice.IOKit.Load());
            uint id = MetalDevice.IOKit.Create(ObjC.NSString(MetalOcclusion.DisplayAssertionType), ObjC.NSString(MetalOcclusion.DisplayAssertionName));
            Assert.NotEqual(0u, id);
            string ours = $"pid {Environment.ProcessId}(";
            bool Listed() => Array.Exists(Pmset().Split('\n'), l => l.Contains(ours) && l.Contains(MetalOcclusion.DisplayAssertionType) && l.Contains($"named: \"{MetalOcclusion.DisplayAssertionName}\""));
            try
            {
                Assert.True(Listed(), Pmset());
            }
            finally
            {
                MetalDevice.IOKit.Release(id);
            }
            Assert.False(Listed());
        }

        static string Pmset()
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("pmset", "-g assertions") { RedirectStandardOutput = true })!;
            string text = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return text;
        }

        [Fact]
        public void SkippedFramesArePacedAPeriodApart()
        {
            // The first goes at once; the next a period after it, whatever its work took.
            Assert.Equal((0L, 1000L), MetalOcclusion.Pace(1000, 0, 100));
            Assert.Equal((70L, 1100L), MetalOcclusion.Pace(1030, 1000, 100));
            Assert.Equal((1L, 1200L), MetalOcclusion.Pace(1199, 1100, 100));
            // Late: at once, and the pace starts again from it.
            Assert.Equal((0L, 1350L), MetalOcclusion.Pace(1350, 1200, 100));
            // A clock behind the last present (never more than a period's sleep), and no pace.
            Assert.Equal((0L, 500L), MetalOcclusion.Pace(500, 1350, 100));
            Assert.Equal((0L, 1400L), MetalOcclusion.Pace(1400, 1350, 0));
        }

        [Fact]
        public void ADrawableLateByTheLimitLeavesTheFrameWithoutAPicture()
        {
            // The layer's nextDrawable stands in: held until the test lets it answer.
            using var answer = new System.Threading.SemaphoreSlim(0);
            var released = new List<nint>();
            nint next = 41;
            var fetch = new MetalDrawableFetch(() =>
            {
                answer.Wait();
                return next++;
            }, d => released.Add(d), "test drawables");
            try
            {
                // Not in time: not done, the request stays open.
                Assert.Equal((false, (nint)0), fetch.Take(TimeSpan.FromMilliseconds(30)));
                Assert.Equal((false, (nint)0), fetch.Take(TimeSpan.FromMilliseconds(10)));
                // The answer comes: the next frame takes it at once, the only fetch so far.
                answer.Release();
                Assert.Equal((true, (nint)41), fetch.Take(TimeSpan.FromSeconds(5)));
                Assert.Equal(1L, fetch.Fetches);
                // In time: asked and taken in one call.
                answer.Release();
                Assert.Equal((true, (nint)42), fetch.Take(TimeSpan.FromSeconds(5)));
                // The layer gives none: done, with no drawable.
                next = 0;
                answer.Release();
                Assert.Equal((true, (nint)0), fetch.Take(TimeSpan.FromSeconds(5)));
                // One answered while nobody waits is let go of at the end.
                next = 43;
                Assert.False(fetch.Take(TimeSpan.Zero).Done);
                answer.Release();
                System.Threading.SpinWait.SpinUntil(() => fetch.Fetches == 4, 5000);
            }
            finally
            {
                fetch.Dispose();
            }
            Assert.Equal([(nint)43], released);
        }

        [Fact]
        public void FloatTexturesAreSampledNearestWhereTheGpuCannotFilterThem()
        {
            foreach (var f in new[] { Mtl.R32Float, Mtl.RG32Float, Mtl.RGBA32Float })
            {
                Assert.Equal(FilterMode.Point, MetalFormats.Filter(FilterMode.Bilinear, f, float32Filtering: false));
                Assert.Equal(FilterMode.Point, MetalFormats.Filter(FilterMode.Trilinear, f, float32Filtering: false));
                Assert.Equal(FilterMode.Bilinear, MetalFormats.Filter(FilterMode.Bilinear, f, float32Filtering: true));
            }
            // Half floats and the 8-bit formats filter on every Mac GPU.
            Assert.Equal(FilterMode.Bilinear, MetalFormats.Filter(FilterMode.Bilinear, Mtl.RGBA16Float, float32Filtering: false));
            Assert.Equal(FilterMode.Trilinear, MetalFormats.Filter(FilterMode.Trilinear, Mtl.RGBA8Unorm, float32Filtering: false));
        }

        [Fact]
        public void APassIsKeptOnlyForTheSameAttachments()
        {
            nint[] colors = [11, 12, 0, 0, 0, 0, 0, 0], resolves = new nint[8];
            int[] levels = new int[8];
            bool Same(int count, nint[] c, nint[] r, int[] l, nint depth, int samples = 1, int w = 3840, int h = 2160, bool topFirst = false)
                => MetalPassMerge.SameAttachments(2, colors, resolves, levels, 20, 1, 3840, 2160, false, count, c, r, l, depth, samples, w, h, topFirst);
            Assert.True(Same(2, (nint[])colors.Clone(), new nint[8], new int[8], 20));
            // Another texture, level, resolve target, depth, sample count, size or row order: a new pass.
            Assert.False(Same(2, [11, 13, 0, 0, 0, 0, 0, 0], new nint[8], new int[8], 20));
            Assert.False(Same(1, [11, 0, 0, 0, 0, 0, 0, 0], new nint[8], new int[8], 20));
            Assert.False(Same(2, (nint[])colors.Clone(), new nint[8], [0, 1, 0, 0, 0, 0, 0, 0], 20));
            Assert.False(Same(2, (nint[])colors.Clone(), [0, 30, 0, 0, 0, 0, 0, 0], new int[8], 20));
            Assert.False(Same(2, (nint[])colors.Clone(), new nint[8], new int[8], 21));
            Assert.False(Same(2, (nint[])colors.Clone(), new nint[8], new int[8], 0));
            Assert.False(Same(2, (nint[])colors.Clone(), new nint[8], new int[8], 20, samples: 4));
            Assert.False(Same(2, (nint[])colors.Clone(), new nint[8], new int[8], 20, w: 1920, h: 1080));
            Assert.False(Same(2, (nint[])colors.Clone(), new nint[8], new int[8], 20, topFirst: true));
            // A target whose storage Metal refused has no pass to keep.
            Assert.False(MetalPassMerge.SameAttachments(1, new nint[8], new nint[8], new int[8], 0, 1, 64, 64, true, 1, new nint[8], new nint[8], new int[8], 0, 1, 64, 64, true));
        }

        [Fact]
        public void OnlyAFloatDepthClearIsDrawnIntoAnOpenPass()
        {
            Assert.True(MetalPassMerge.ClearByDraw(color: false, depth: true, colorCount: 1, depthTexture: 5, Mtl.Depth32FloatStencil8));
            Assert.True(MetalPassMerge.ClearByDraw(color: false, depth: true, colorCount: 0, depthTexture: 5, Mtl.Depth32Float));
            // A color clear (of a target with colors) ends the pass: its load action clears exactly.
            Assert.False(MetalPassMerge.ClearByDraw(color: true, depth: true, colorCount: 1, depthTexture: 5, Mtl.Depth32FloatStencil8));
            Assert.True(MetalPassMerge.ClearByDraw(color: true, depth: true, colorCount: 0, depthTexture: 5, Mtl.Depth32FloatStencil8));
            // No depth asked for or attached, or a 16-bit unorm depth the rasterizer would round.
            Assert.False(MetalPassMerge.ClearByDraw(color: false, depth: false, colorCount: 1, depthTexture: 5, Mtl.Depth32FloatStencil8));
            Assert.False(MetalPassMerge.ClearByDraw(color: false, depth: true, colorCount: 1, depthTexture: 0, 0));
            Assert.False(MetalPassMerge.ClearByDraw(color: false, depth: true, colorCount: 1, depthTexture: 5, Mtl.Depth16Unorm));
        }
    }
}
