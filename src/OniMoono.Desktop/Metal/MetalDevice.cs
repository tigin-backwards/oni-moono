using System;
using System.Collections.Generic;
using System.Globalization;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// What SystemInfo reports on the Metal device, as the original Mac player reports it on the
    /// macOS runner's paravirtual device (macos-metal.md §11): the device's own name, Apple as the
    /// vendor, the working set the device recommends as its memory, multithreaded, BGRA8 as the
    /// LDR format. Where ours still differs (compute, the ASTC, ETC, PVRTC and signed formats it
    /// does not upload) it says so in §11.
    internal sealed class MetalCaps(MetalDevice device) : GraphicsCaps
    {
        public override GraphicsDeviceType DeviceType => GraphicsDeviceType.Metal;
        public override string DeviceName => device.Name;
        public override string DeviceVendor => "Apple";
        public override string DeviceVersion => "Metal";
        public override int DeviceId => 0;
        public override int VendorId => 0;
        public override int MemorySizeMB => (int)(device.WorkingSet / (1024 * 1024));
        public override int ShaderLevel => 50;
        public override UnityEngine.Experimental.Rendering.GraphicsFormat DefaultDepthStencilFormat => UnityEngine.Experimental.Rendering.GraphicsFormat.D32_SFloat_S8_UInt;
        public override UnityEngine.Experimental.Rendering.GraphicsFormat DefaultLdrFormat => UnityEngine.Experimental.Rendering.GraphicsFormat.B8G8R8A8_UNorm;
        public override bool MultiThreaded => true;
        public override int MaxTextureSize => 16384;
        public override int MaxRenderTargets => 8;
        public override bool Supports2DArrayTextures => true;
        public override bool Supports3DTextures => true;
        public override bool SupportsInstancing => true;
        /// This device runs no compute (as Direct3D 11's): no game shader is a compute program.
        public override bool SupportsComputeShaders => false;

        /// A format MetalFormats.Of has without decoding on the CPU (block-compressed ones when
        /// the GPU samples BC), that the engine can encode or is block compressed.
        public override bool SupportsTexture(TextureFormat format)
        {
            try
            {
                var f = MetalFormats.Of(format);
                if (f.VkConversion == Vulkan.TexelConversion.Decode) return false;
                if (TextureFormats.IsBlockCompressed(format)) return device.BlockCompression;
                return TextureFormats.CanEncode(format);
            }
            catch (NotSupportedException)
            {
                return false;
            }
        }

        public override bool SupportsRenderTexture(RenderTextureFormat format)
        {
            try
            {
                var g = RenderTextureFormats.ToGraphicsFormat(format, false);
                if (g == UnityEngine.Experimental.Rendering.GraphicsFormat.None) return true;
                MetalFormats.Color(g);
                return true;
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
                return false;
            }
        }
    }

    /// The Metal render device (docs/PLAN.md M10 phase 2, docs/research/macos-metal.md): Unity's
    /// shipped Metal programs (shader platform 14, MSL compiled at run time) with Unity's Metal
    /// conventions, which are Direct3D 11's: reversed Z, render textures rendered upside down
    /// (`_ProjectionParams.x` -1, the projection's y negated into one), top-left viewports and
    /// texture origins, so RenderConventions(Vulkan: true, Flipped) as the Direct3D 11 device
    /// sets them. Metal's viewport, like Direct3D's, puts clip-space y = 1 at its top row, and
    /// "the origin of a texture's coordinate system is the top-left corner" (Metal Shading
    /// Language specification §2.9 and Metal's coordinate systems guide).
    ///
    /// Its main-thread side is the other devices': GlDrawRecorder records each draw and GlWorker
    /// hands frames to the device thread, which alone encodes into the device's one command
    /// queue (IResourceWork for the resources). Each frame is one command buffer, committed at
    /// Present; a readback commits it early and waits, and a frame of more passes than
    /// MetalEncoderBudget allows goes on in another. Uploads are blits in the command buffer's
    /// order, so a draw recorded before an upload reads the texture as it was (OpenGL's
    /// semantics, which Metal does not give a CPU write); a mesh upload is a new buffer (the
    /// command buffer keeps the old one while it runs). A draw's constant blocks that changed are
    /// copied into the frame's staging and bound by offset.
    ///
    /// Presentation: the window's CAMetalLayer (GLFW's Cocoa view takes it), the frame drawn into
    /// one of two screen textures of the device's own and stretched into the drawable.
    internal sealed unsafe partial class MetalDevice : RenderDevice, IResourceWork
    {
        /// `--vsync N`: the swap interval in place of QualitySettings.vSyncCount.
        public static int SwapIntervalOverride = -1;

        readonly GlfwPlatform platform;
        readonly MetalCaps caps;
        readonly GlWorker worker;
        readonly GlDrawRecorder recorder;
        internal readonly nint Device;
        readonly nint queue;
        CameraConstants camera;
        Material passMaterial;
        int passIndex;
        bool quitRequested;
        volatile string lost;
        long failedCommands;
        readonly HashSet<string> failuresLogged = new();
        /// What Metal refused to make (nil from a creation call), logged once per kind.
        readonly MetalRefusals refusals = MetalRefusals.FromHooks(EngineLog.Engine);

        public string Name { get; }
        public ulong WorkingSet { get; }
        public bool BlockCompression { get; }
        /// Whether the GPU filters 32-bit float textures (supports32BitFloatFiltering): without
        /// it they are sampled nearest (MetalFormats.Filter).
        public bool Float32Filtering { get; }

        /// The device without a window (platform null: offscreen, as the device scenes and the
        /// shader check draw), or presenting into the window's layer.
        public MetalDevice(GlfwPlatform platform)
        {
            if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Metal is macOS's");
            this.platform = platform;
            Device = Mtl.MTLCreateSystemDefaultDevice();
            if (Device == 0) throw new InvalidOperationException("MTLCreateSystemDefaultDevice returned no device");
            MetalPrograms.Refusals = refusals;
            using (Pool())
            {
                Name = ObjC.String(Send(Device, S.name)) ?? "Metal device";
                WorkingSet = SendU64(Device, S.recommendedMaxWorkingSetSize);
                // ONI_METAL_NO_BC=1: BC textures decoded on the CPU as on a GPU without BC support
                // (a diagnostic: the Mac runner's paravirtual device, research note §18).
                BlockCompression = Environment.GetEnvironmentVariable("ONI_METAL_NO_BC") != "1"
                    && Responds(Device, "supportsBCTextureCompression") && SendBool(Device, S.supportsBCTextureCompression);
                Float32Filtering = Responds(Device, "supports32BitFloatFiltering") && SendBool(Device, Sel("supports32BitFloatFiltering"));
            }
            queue = Send(Device, S.newCommandQueue);
            if (queue == 0) throw new InvalidOperationException("newCommandQueue returned no queue");
            caps = new MetalCaps(this);
            staging = new MetalStaging(NewSharedBuffer);
            framePool = PoolPush();
            try
            {
                NewCommandBuffer();
                Required(commandBuffer, "command buffer");
                CreateShared();
                CreatePresenter();
                if (!(platform != null ? EnsureScreen(CurrentScreen, platform.FramebufferWidth, platform.FramebufferHeight) : EnsureScreen(CurrentScreen, 64, 64)))
                    throw new InvalidOperationException("Metal gave no screen texture at start-up");
                SetTargetNow(lastTarget);
            }
            catch
            {
                // An encoder the pool releases unended aborts the process (Metal's assertion),
                // and the renderer would never fall back: the start-up's blits are ended first.
                EndEncoder();
                if (uploadsEncoder != 0) Call(uploadsEncoder, S.endEncoding);
                uploadsEncoder = 0;
                PoolPop(framePool);
                throw;
            }
            // The pool made here is this thread's; the device thread makes its own from its first
            // frame on (PresentFrame).
            Commit(wait: true, next: false);
            PoolPop(framePool);
            framePool = 0;
            EngineLog.Engine($"metal: {Name}, BC textures {(BlockCompression ? "yes" : "no")}, 32-bit float filtering {(Float32Filtering ? "yes" : "no")}, recommended working set {WorkingSet / 1_000_000} MB{(platform == null ? ", offscreen" : "")}");
            worker = new GlWorker("Metal", Enter, Exit, CommandFailed) { Resources = this };
            recorder = new GlDrawRecorder(worker, DefaultTexture, RunDraw)
            {
                PlatformOf = MetalPrograms.PlatformOf,
                SelectStages = MetalPrograms.Select,
                Conventions = new RenderConventions(Vulkan: true, Flipped: false),
            };
            if (platform != null) platform.Closing += Shutdown;
            if (RemotePresent.On && mapHudPipeline != 0)
            {
                worker.HasIdleWork = () => RemoteMapWait() == 0;
                worker.IdleWaitMs = RemoteMapWait;
                worker.IdleWork = RepeatRemoteMap;
            }
            GlBackgroundUploads.Start(worker, this);
            refusals.Started = true;
        }

        /// Short-lived bytes for the GPU (texture uploads, GL.Begin): MetalStaging.
        readonly MetalStaging staging;

        /// A new shared buffer (+1), counted in the frame stats; 0 when Metal gives none.
        nint NewSharedBuffer(long length)
        {
            MetalTimings.Buffer(length);
            return Created(Send(Device, S.newBufferWithLength, (nint)length, Mtl.ResourceSharedUntracked), MetalRefusals.Buffer, true, () => $"newBufferWithLength, {length} bytes");
        }

        /// The device thread's autorelease pool: one per frame (popped and pushed again at each
        /// present), so what Metal autoreleases (command buffers, encoders, pass descriptors,
        /// drawables) goes with its frame.
        nint framePool;

        void Enter()
        {
            framePool = PoolPush();
            NewCommandBuffer();
        }

        void Exit()
        {
            try
            {
                Commit(wait: true);
            }
            finally
            {
                if (framePool != 0) PoolPop(framePool);
                framePool = 0;
            }
        }

        public override GraphicsCaps Caps => caps;
        public override bool RendersFrames => true;
        public override bool Supports(ShaderNative shader) => shader.HasProgramsFor(ShaderNative.MetalPlatform);

        /// As Direct3D 11's: cameras to the screen draw into a screen-sized render texture, so the
        /// programs read a render texture's projection there (Klei/BatchedAnimation's light
        /// buffer lookup needs it, and Unity's Metal programs are compiled as its DXBC are).
        public override bool CameraPassesOffscreen => true;

        /// Unity's Metal programs cannot take CaptureTiles' changes (as Direct3D 11's).
        public override bool CaptureTileShaders => false;

        public override long FailedCommands => System.Threading.Interlocked.Read(ref failedCommands) + refusals.Failures + (lost != null ? 1 : 0);

        /// What a creation call gave: `made`, or 0 when Metal gave nil or the fault injection
        /// refuses it (what was made then released when `owned`, +1), the refusal noted
        /// (MetalRefusals).
        nint Created(nint made, string kind, bool owned, Func<string> detail)
        {
            if (made != 0 && refusals.Inject(kind))
            {
                // An encoder dropped open would leave its command buffer encoding (Metal aborts
                // at the next encoder or the commit): ended first.
                if (kind == MetalRefusals.RenderPass) Call(made, S.endEncoding);
                if (owned) ObjC.Release(ref made);
                made = 0;
            }
            return refusals.Check(made, kind, () => $"{detail()}; {MemoryText()}");
        }

        /// The device's memory in use against its recommended working set, for the refusals' log.
        string MemoryText()
        {
            string allocated = Responds(Device, "currentAllocatedSize") ? $"{SendU64(Device, Sel("currentAllocatedSize")) / 1_000_000} MB" : "an unknown size";
            return $"the device has {allocated} allocated, its recommended working set is {WorkingSet / 1_000_000} MB";
        }

        /// What start-up needs: `made`, or the device fails to start (another renderer, or the
        /// crash window, takes over).
        static nint Required(nint made, string what) => made != 0 ? made : throw new InvalidOperationException($"Metal gave no {what} at start-up");

        /// A recorded command threw (device thread): logged once per kind of failure.
        void CommandFailed(Exception e)
        {
            System.Threading.Interlocked.Increment(ref failedCommands);
            if (lost != null) return;
            if (failuresLogged.Add($"{e.GetType().FullName}: {e.Message}")) Debug.LogException(e);
        }

        // ----- Targets, viewport, clears (main thread records) -----

        internal sealed record BoundTarget(DeviceTexture[] Colors, DeviceTexture Depth, int Level, bool ScreenRows, string Name)
        {
            public string Label => Colors == null ? "the back buffer" : $"'{Name}'";
        }

        Action<BoundTarget> setTarget;
        Action<Rect> setViewportNow;
        Action<Rect?> setScissorNow;
        Action<(bool Color, bool Depth, Color Background, float DepthValue)> clearNow;

        public override void SetRenderTarget(in RenderTargetBinding binding)
        {
            DeviceTexture[] colors = null;
            DeviceTexture depth = null;
            if (binding.Colors != null && binding.Colors.Length > 0 && binding.Colors[0] != null)
            {
                colors = new DeviceTexture[binding.Colors.Length];
                for (int i = 0; i < colors.Length; i++) colors[i] = binding.Colors[i] == null ? null : GlTextures.Prepare(worker, binding.Colors[i]);
                if (binding.Depth != null) depth = binding.Depth == binding.Colors[0] ? colors[0] : GlTextures.Prepare(worker, binding.Depth);
            }
            bool screenRows = colors != null && binding.Colors[0].ScreenRows;
            recorder.Conventions = new RenderConventions(Vulkan: true, Flipped: colors != null && !screenRows);
            worker.Post(worker.Arena.Command(setTarget ??= SetTarget, new BoundTarget(colors, depth, binding.MipLevel, screenRows, colors == null ? null : binding.Colors[0].Name)));
        }

        public override void SetViewport(Rect pixels) => worker.Post(worker.Arena.Command(setViewportNow ??= SetViewportNow, pixels));

        public override void SetScissor(Rect? pixels) => worker.Post(worker.Arena.Command(setScissorNow ??= SetScissorNow, pixels));

        public override void Clear(bool color, bool depth, Color backgroundColor, float depthValue)
            => worker.Post(worker.Arena.Command(clearNow ??= c => ClearNow(c.Color, c.Depth, c.Background, c.DepthValue), (color, depth, backgroundColor, depthValue)));

        protected override void ApplyCamera(in CameraConstants c)
        {
            camera = c;
            recorder.Camera = c;
        }

        // ----- Drawing -----

        public override void Draw(in DrawRequest draw) => recorder.Draw(draw);

        public override void DrawQueue(List<DrawItem> items) => recorder.DrawQueue(items);

        public override bool SetPass(Material material, int pass)
        {
            passMaterial = material;
            passIndex = pass;
            return true;
        }

        ProgramInputs RecordPass(Matrix4x4 objectToWorld, Matrix4x4 view, Matrix4x4 projection)
        {
            if (!passMaterial) return null;
            var material = (MaterialNative)passMaterial.NativeOrThrow;
            if (!material.Shader) return null;
            var shader = ((ShaderNative)material.Shader.NativeOrThrow).DrawnBy(this);
            var sub = shader.ActiveSubShader;
            if (sub == null || passIndex >= sub.Passes.Length) return null;
            var pass = sub.Passes[passIndex];
            if (MetalPrograms.PlatformOf(shader) == 0) return null;
            int key = recorder.Variant(material, shader, pass, null);
            if (key < 0) return null;
            var program = recorder.Program(shader, key);
            if (program.Id == 0) return null;
            var inputs = new DrawInputs
            {
                ObjectToWorld = objectToWorld,
                Camera = camera with { View = view, Projection = projection },
                Conventions = recorder.Conventions,
                Material = material,
                Shader = shader,
            };
            return recorder.Record(program, recorder.StateOf(pass), inputs, worker.Arena);
        }

        /// GL.Begin geometry, interleaved as VkDevice.DrawImmediate writes it (position, color,
        /// eight texture coordinates), quads as two triangles each.
        public override void DrawImmediate(ImmediatePrimitive primitive, ReadOnlySpan<ImmediateVertex> vertices, Matrix4x4 modelView, Matrix4x4 projection)
        {
            if (vertices.Length == 0) return;
            var recorded = RecordPass(modelView, Matrix4x4.identity, projection);
            if (recorded == null) return;
            const int floats = Vulkan.VkPipelines.ImmediateStride / 4;
            var data = new float[vertices.Length * floats];
            for (int i = 0; i < vertices.Length; i++)
            {
                var v = vertices[i];
                int o = i * floats;
                data[o] = v.Position.x; data[o + 1] = v.Position.y; data[o + 2] = v.Position.z;
                data[o + 3] = v.Color.r; data[o + 4] = v.Color.g; data[o + 5] = v.Color.b; data[o + 6] = v.Color.a;
                Uv(data, o, 0, v.Uv0); Uv(data, o, 1, v.Uv1); Uv(data, o, 2, v.Uv2); Uv(data, o, 3, v.Uv3);
                Uv(data, o, 4, v.Uv4); Uv(data, o, 5, v.Uv5); Uv(data, o, 6, v.Uv6); Uv(data, o, 7, v.Uv7);
            }
            int[] indices = null;
            if (primitive == ImmediatePrimitive.Quads)
            {
                int quads = vertices.Length / 4;
                if (quads == 0) return;
                indices = new int[quads * 6];
                for (int q = 0; q < quads; q++)
                {
                    int b = q * 4;
                    indices.AsSpan(q * 6, 6).SetValues(b, b + 1, b + 2, b, b + 2, b + 3);
                }
            }
            int count = vertices.Length;
            worker.Post(() => ExecuteImmediate(recorded, primitive, data, count, indices));
        }

        static void Uv(float[] data, int vertex, int set, Vector4 uv)
        {
            int at = vertex + 7 + set * 4;
            data[at] = uv.x;
            data[at + 1] = uv.y;
            data[at + 2] = uv.z;
            data[at + 3] = uv.w;
        }

        public override void DrawMeshNow(MeshNative mesh, int subMesh, Matrix4x4 objectToWorld, Matrix4x4 view, Matrix4x4 projection)
        {
            int count = mesh.SubMeshes.Count;
            if (count == 0 || subMesh >= count) return;
            int first = subMesh < 0 ? 0 : subMesh, last = subMesh < 0 ? count - 1 : subMesh;
            var device = GlMeshes.Prepare(worker, mesh);
            for (int s = first; s <= last; s++)
            {
                var recorded = RecordPass(objectToWorld, view, projection);
                if (recorded == null) return;
                recorded.Mesh = device;
                recorded.Layout = device.Layout;
                recorded.SubMesh = device.SubMeshes[s];
                worker.Post(recorded.RunDraw);
            }
        }

        // ----- Read-back and resources -----

        public override void ReadPixels(RenderTextureNative source, RectInt rect, Texture2DNative destination, int destX, int destY)
        {
            int w = Math.Min(rect.width, destination.Width - destX), h = Math.Min(rect.height, destination.Height - destY);
            if (w <= 0 || h <= 0 || !TextureFormats.CanEncode(destination.Format) || destination.Memory == null) return;
            var device = source != null ? GlTextures.Prepare(worker, source) : null;
            bool autoMips = source?.AutoGenerateMips ?? false, screenRows = source?.ScreenRows ?? false;
            int band = Math.Clamp((1 << 20) / w, 1, h);
            for (int y0 = 0; y0 < h; y0 += band)
            {
                int rows = Math.Min(band, h - y0), bandY = y0;
                var pixels = worker.Call(() =>
                {
                    try
                    {
                        return ReadNow(device, autoMips, screenRows, rect.x, rect.y + bandY, w, rows);
                    }
                    catch (Exception e)
                    {
                        CommandFailed(e);
                        return null;
                    }
                });
                if (pixels == null) return;
                var mip = destination.Memory.Slice(destination.MipOffset(0), destination.MipSize(0));
                for (int y = 0; y < rows; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int o = (y * w + x) * 4;
                        TextureFormats.Encode(destination.Format, mip, destination.Width, destX + x, destY + y0 + y, new Color(pixels[o], pixels[o + 1], pixels[o + 2], pixels[o + 3]));
                    }
            }
        }

        public override void ReadPixelsRgba8(RenderTextureNative source, RectInt rect, byte[] destination, int offset, int stride)
        {
            if (rect.width <= 0 || rect.height <= 0) return;
            if (stride % 4 != 0 || offset < 0 || (long)offset + (long)stride * (rect.height - 1) + rect.width * 4L > destination.Length)
                throw new ArgumentOutOfRangeException(nameof(stride));
            var device = source != null ? GlTextures.Prepare(worker, source) : null;
            bool autoMips = source?.AutoGenerateMips ?? false, screenRows = source?.ScreenRows ?? false;
            int w = rect.width, h = rect.height;
            worker.TryCall(() =>
            {
                float[] pixels;
                try
                {
                    pixels = ReadNow(device, autoMips, screenRows, rect.x, rect.y, w, h);
                }
                catch (Exception e)
                {
                    CommandFailed(e);
                    return 0;
                }
                for (int y = 0; y < h; y++)
                {
                    var row = destination.AsSpan(offset + y * stride, w * 4);
                    for (int i = 0; i < row.Length; i++) row[i] = (byte)Math.Clamp((int)MathF.Round(pixels[y * w * 4 + i] * 255f), 0, 255);
                }
                return 0;
            }, out _);
        }

        public override void Upload(TextureNative texture) => GlTextures.Prepare(worker, texture);

        public override void ReleaseResource(object gpu)
        {
            switch (gpu)
            {
                case DeviceTexture t:
                    if (t.Background != null) GlBackgroundUploads.Claim(t, null);
                    worker.Post(() => ReleaseTexture(t));
                    break;
                case DeviceMesh m: worker.Post(() => ReleaseMesh(m)); break;
                case DeviceProgramSet p: worker.Post(() => ReleasePrograms(p)); break;
            }
        }

        public override void FlushRecorded() => worker.Submit();

        /// Loaded textures go up in the background (main thread, as they load).
        public override bool UploadInBackground(TextureNative texture) => GlBackgroundUploads.Queue(texture);

        // ----- Present -----

        public override void Present()
        {
            if (lost != null && !quitRequested)
            {
                quitRequested = true;
                string error = $"Metal stopped working: {lost}, so the game quits. The log is {EngineLog.FilePath ?? Application.consoleLogPath}.";
                Debug.LogError(error);
                PlayerLoop.RequestQuit(1, error);
            }
            int interval = SwapIntervalOverride >= 0 ? SwapIntervalOverride : QualitySettings.vSyncCount;
            int width = platform?.WindowFramebufferWidth ?? 64, height = platform?.WindowFramebufferHeight ?? 64;
            int renderWidth = platform?.FramebufferWidth ?? 64, renderHeight = platform?.FramebufferHeight ?? 64;
            int frame = Time.frameCount;
            // The window's state, read on the main thread (AppKit's).
            ulong occlusion = WindowOcclusion();
            FollowContentScale();
            worker.Post(() => PresentNow(frame, interval, width, height, renderWidth, renderHeight, occlusion));
            worker.Submit();
        }

        // ----- Diagnostics and shutdown -----

        public override string TakeQueueCounters(int frames) => GlDrawRecorder.TakeCounters(frames);

        public override string TakeFrameCounters(int n) => worker.Call(() =>
        {
            string text = MetalTimings.Take(n) + string.Create(CultureInfo.InvariantCulture, $"; metal: draws {draws / n}, render passes {passes / n}, blit passes {blits / n}, passes broken by uploads {uploadBreaks / n}, "
                          + $"constant blocks set {boundBytes.Set / n}, unchanged {boundBytes.Unchanged / n}, pipelines {pipelinesMade}, programs {livePrograms.Count}, "
                          + $"textures {liveTextures.Count}, meshes {liveMeshes.Count}, texture uploads of changed rows {partialUploads / (double)n:F1}, unchanged {unchangedUploads / (double)n:F1}, ")
                          + traffic.Take(n) + string.Create(CultureInfo.InvariantCulture, $", multisampled textures {MultisampledTextures()}, passes kept for the same target {passesKept / (double)n:F1}, depth clears drawn {clearsDrawn / (double)n:F1}; since start: libraries compiled {MetalPrograms.Compiled} "
                          + $"({MetalPrograms.CompileTicks * 1000 / System.Diagnostics.Stopwatch.Frequency} ms), pipelines made {pipelinesMade} ({MetalTimings.PipelineTicksTotal * 1000 / System.Diagnostics.Stopwatch.Frequency} ms), "
                          + $"most passes in a frame {encoderBudget.MostInFrame}, in one command buffer {encoderBudget.MostInBuffer}, command buffers committed full {encoderBudget.Splits}");
            draws = passes = blits = uploadBreaks = passesKept = clearsDrawn = 0;
            boundBytes.Set = boundBytes.Unchanged = 0;
            partialUploads = unchangedUploads = 0;
            return text;
        });

        int MultisampledTextures()
        {
            int n = 0;
            foreach (var t in liveTextures)
                if (t.Multisampled != 0) n++;
            return n;
        }

        public override double TakeGpuFrameMilliseconds() => worker.Call(MetalTimings.TakeGpuMilliseconds);

        public override void StopForQuit()
        {
            worker.Dispose();
        }

        bool shutDown;

        void Shutdown()
        {
            if (shutDown) return;
            shutDown = true;
            worker.Dispose();
            using var pool = Pool();
            ReleasePresenter();
            ReleaseShared();
            MetalPrograms.ReleaseLibraries();
            var q = queue;
            ObjC.Release(ref q);
        }

        /// The offscreen device's end (the scenes and the check, which have no window to close).
        public void Close() => Shutdown();
    }
}
