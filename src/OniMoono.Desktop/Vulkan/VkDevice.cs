using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Vma;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace OniMoono.Desktop.Vulkan
{
    internal sealed class VkCaps : GraphicsCaps
    {
        public string Name = "", Vendor = "", VersionString = "";
        public int MaxTexture = 16384, MaxTargets = 8, MemoryMB, Device, VendorNumber;
        public bool Bc;
        public Func<VkFormat, VkFormatFeatureFlags> Features = _ => 0;

        /// The game sees the Vulkan player it runs the programs of: this device executes Unity's
        /// Vulkan programs with Unity's Vulkan conventions (reversed depth, render textures
        /// rendered flipped), so code that branches on the device type sees the conventions it
        /// renders with (ARCHITECTURE D54).
        public override GraphicsDeviceType DeviceType => GraphicsDeviceType.Vulkan;
        public override string DeviceName => Name;
        public override string DeviceVendor => Vendor;
        public override string DeviceVersion => VersionString;
        public override int DeviceId => Device;
        public override int VendorId => VendorNumber;
        public override int MemorySizeMB => MemoryMB;
        public override int ShaderLevel => 50;
        public override int MaxTextureSize => MaxTexture;
        public override int MaxRenderTargets => MaxTargets;
        public override bool Supports2DArrayTextures => true;
        public override bool Supports3DTextures => true;
        public override bool SupportsInstancing => true;
        public override bool SupportsComputeShaders => false;

        public override bool SupportsTexture(TextureFormat format)
        {
            // As GlCaps: compressed formats when the device samples them, others when the
            // engine can encode them.
            try
            {
                var f = VkFormats.Of(format, Bc);
                if (f.Conversion == TexelConversion.Decode) return false;
                bool sampled = (Features(f.Format) & VkFormatFeatureFlags.SampledImageBit) != 0;
                return sampled && (TextureFormats.IsBlockCompressed(format) || TextureFormats.CanEncode(format));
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
                return (Features(VkFormats.Color(g)) & VkFormatFeatureFlags.ColorAttachmentBit) != 0;
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
                return false;
            }
        }
    }

    /// The Vulkan device (ARCHITECTURE §3.5, Vulkan): Unity's shipped Vulkan programs (shader
    /// platform 18) executed with Unity's Vulkan conventions, rendering the pixels the OpenGL
    /// device renders. Its main-thread side is the OpenGL device's: GlDrawRecorder records each
    /// draw (program variant, resolved state, uniform values, textures, mesh) and GlWorker
    /// hands frames to the device thread, whose resource work is this device's (IResourceWork).
    /// The device thread records Vulkan command buffers and submits each frame; VkPresenter
    /// presents from its own thread.
    internal sealed unsafe partial class VkDevice : RenderDevice, IResourceWork
    {
        /// Diagnostics (--vsync-count N): the swap interval whatever QualitySettings says.
        public static int SwapIntervalOverride = -1;

        readonly GlfwPlatform platform;
        readonly VkContext vk;
        readonly VkCaps caps = new();
        readonly GlWorker worker;
        readonly GlDrawRecorder recorder;
        readonly VkPresenter presenter;
        readonly VkFrames frames;
        readonly VkPrograms programs;
        readonly VkPipelines pipelines;
        readonly VkDescriptorCache descriptorCache;
        readonly VkSurfaceKHR surface;
        readonly Dictionary<string, DeviceTexture> defaults = new();
        readonly VkStartGuard guard;
        int presented;
        CameraConstants camera;
        Material passMaterial;
        int passIndex;

        /// Makes the device for a window created without a GL context (WindowSettings.Api
        /// Vulkan); throws VulkanUnavailableException with the reason, having released what it
        /// made, so the caller can open an OpenGL window instead. `guard` (VkStartGuard) is cleared
        /// once the first frames are on screen.
        public VkDevice(GlfwPlatform platform, VkContext vk, string cacheDirectory, VkStartGuard guard = null)
        {
            this.platform = platform;
            this.vk = vk;
            this.guard = guard;
            VkSplash splash = null;
            try
            {
                // PROTOTYPE (Gl.RemotePresent, Linux): the launcher presents; the game has no surface.
                if (!(OperatingSystem.IsLinux() && Gl.RemotePresent.On))
                {
                    if (Glfw.CreateWindowSurface(vk.Instance.Handle.VkHandle, platform.Window, out ulong rawSurface) != 0)
                        throw new VulkanUnavailableException("no Vulkan surface for the window");
                    surface = new VkSurfaceKHR((nint)rawSurface);
                }
                FillCaps();
                // Before any program is built. The changed program's samplers are combined image
                // samplers that both stages see, each counted as a sampler and a sampled image.
                var limits = vk.Limits;
                HumanAtlases.Decide(limits.MaxPerStageDescriptorSamplers >= HumanAtlases.ProgramSamplers && limits.MaxPerStageDescriptorSampledImages >= HumanAtlases.ProgramSamplers,
                    $"maxPerStageDescriptorSamplers {limits.MaxPerStageDescriptorSamplers}, maxPerStageDescriptorSampledImages {limits.MaxPerStageDescriptorSampledImages}");
                frames = new VkFrames(vk);
                programs = new VkPrograms(vk);
                pipelines = new VkPipelines(vk);
                descriptorCache = new VkDescriptorCache(vk);
                // A descriptor pool needed with no spare and no room: idle textures evicted first.
                frames.RelievePools = descriptorCache.Relieve = programs.Relieve = RelieveForPools;
                splash = GlDevice.Splash != null ? new VkSplash(vk, programs, GlDevice.Splash) : null;
                VkContext.FailAt("device");
                presenter = new VkPresenter(vk, platform.Window, surface, splash, platform.WindowFramebufferWidth, platform.WindowFramebufferHeight, depthFormat, programs);
                annotationDraws = AsyncCamera.Supported;
                CreateShared();
                VkContext.FailAt("presenter");
            }
            catch (Exception e)
            {
                // The presenter owns the splash once made; before that it is released here.
                if (presenter == null) splash?.Dispose();
                ReleaseAll();
                if (e is VulkanUnavailableException) throw;
                throw new VulkanUnavailableException($"{e.GetType().Name}: {e.Message}", e);
            }
            platform.ContentsDamaged += presenter.Refresh;
            LoadingScreen.Changed = presenter.Poke;
            worker = new GlWorker("Vulkan", () => { }, () => { }, CommandFailed) { Resources = this };
            recorder = new GlDrawRecorder(worker, DefaultTexture, RunDraw)
            {
                PlatformOf = VkPrograms.PlatformOf,
                Conventions = new RenderConventions(Vulkan: true, Flipped: false),
            };
            GlBackgroundUploads.Start(worker, this);
            platform.Closing += Shutdown;
            EngineLog.Engine($"vulkan: device ready ({caps.Name}, depth {depthFormat}, swapchain {presenter.SwapchainFormat})");
        }

        void FillCaps()
        {
            var p = vk.Properties;
            caps.Name = vk.DeviceName;
            caps.VendorNumber = p.VendorID;
            caps.Device = p.DeviceID;
            caps.Vendor = p.VendorID switch { 0x10DE => "NVIDIA Corporation", 0x1002 => "ATI Technologies Inc.", 0x8086 => "Intel", 0x10005 => "Mesa", _ => $"0x{p.VendorID:X4}" };
            caps.VersionString = vk.DriverInfo;
            caps.MaxTexture = p.Limits.MaxImageDimension2D;
            caps.MaxTargets = Math.Min(8, p.Limits.MaxColorAttachments);
            caps.Bc = vk.TextureCompressionBC;
            var features = new Dictionary<VkFormat, VkFormatFeatureFlags>();
            caps.Features = f =>
            {
                lock (features)
                {
                    if (!features.TryGetValue(f, out var v)) features[f] = v = vk.Physical.GetFormatProperties(f).OptimalTilingFeatures;
                    return v;
                }
            };
            var memory = vk.Physical.GetMemoryProperties();
            long deviceLocal = 0;
            for (int i = 0; i < memory.MemoryHeapCount; i++)
                if ((memory.MemoryHeaps[i].Flags & VkMemoryHeapFlags.DeviceLocalBit) != 0) deviceLocal = Math.Max(deviceLocal, (long)memory.MemoryHeaps[i].Size.Value);
            caps.MemoryMB = (int)(deviceLocal >> 20);
            // The heaps and the types in each, which tell where the game's textures can go when
            // the device runs out of memory (#114).
            var heaps = new System.Text.StringBuilder();
            for (int i = 0; i < memory.MemoryHeapCount; i++)
            {
                var types = new List<string>();
                for (int t = 0; t < memory.MemoryTypeCount; t++)
                    if (memory.MemoryTypes[t].HeapIndex == i) types.Add($"{t} ({memory.MemoryTypes[t].PropertyFlags})");
                heaps.Append(i == 0 ? "" : "; ").Append($"heap {i} {(long)memory.MemoryHeaps[i].Size.Value / 1_000_000} MB {memory.MemoryHeaps[i].Flags}, types ")
                     .Append(string.Join(", ", types));
            }
            EngineLog.Engine($"vulkan: memory: {heaps}; {ResizableBar(memory)}");
            maxAnisotropy = vk.SamplerAnisotropy ? p.Limits.MaxSamplerAnisotropy : 1f;
            anisotropyAsTrilinear = vk.Identity.DriverId == NvidiaProprietary;
            maxLodBias = p.Limits.MaxSamplerLodBias;
            depthFormat = (caps.Features(VkFormat.D24UNormS8UInt) & VkFormatFeatureFlags.DepthStencilAttachmentBit) != 0 ? VkFormat.D24UNormS8UInt : VkFormat.D32SFloatS8UInt;
            VkFormats.Sampled = f => (caps.Features(f) & (VkFormatFeatureFlags.SampledImageBit | VkFormatFeatureFlags.TransferDstBit)) == (VkFormatFeatureFlags.SampledImageBit | VkFormatFeatureFlags.TransferDstBit);
        }

        /// Whether the CPU can map all of the device's memory (resizable BAR) or a 256 MB window
        /// of it (#115): the largest heap with a device-local, host-visible type.
        static string ResizableBar(in VkPhysicalDeviceMemoryProperties memory)
        {
            long mappable = 0;
            for (int t = 0; t < memory.MemoryTypeCount; t++)
            {
                var f = memory.MemoryTypes[t].PropertyFlags;
                if ((f & VkMemoryPropertyFlags.DeviceLocalBit) != 0 && (f & VkMemoryPropertyFlags.HostVisibleBit) != 0)
                    mappable = Math.Max(mappable, (long)memory.MemoryHeaps[(int)memory.MemoryTypes[t].HeapIndex].Size.Value);
            }
            if (mappable == 0) return "no device memory the CPU can map";
            return $"resizable BAR {(mappable > 300_000_000 ? "on" : "off")} ({mappable / 1_000_000} MB of device memory the CPU can map)";
        }

        public override GraphicsCaps Caps => caps;
        public override bool RendersFrames => true;
        public override bool Supports(ShaderNative shader) => VkPrograms.PlatformOf(shader) != 0;

        /// Unity's Vulkan programs, which this device draws with, cannot take CaptureTiles'
        /// changes, and its GLCore programs compiled for a capture read the world's property
        /// textures (drawn by Unity's Vulkan programs) turned over.
        public override bool CaptureTileShaders => false;

        public override int MaxHumanAtlases => HumanAtlases.Enabled ? HumanAtlases.Count : base.MaxHumanAtlases;

        public static bool IsDeviceLost(Exception e)
            => e is VkResultError { Result: VkResult.ErrorDeviceLost } || e.InnerException is VkResultError { Result: VkResult.ErrorDeviceLost };

        readonly HashSet<string> failuresLogged = new();

        long failedCommands;
        bool outOfMemoryNoted;

        /// Commands that failed (CommandFailed), a lost device's included: a capture that saw
        /// one writes nothing (FrameRenderer.Capture).
        public override long FailedCommands => System.Threading.Interlocked.Read(ref failedCommands) + (deviceLost ? 1 : 0);

        /// A recorded command threw (device thread): logged once per kind of failure, the open
        /// pass ended, and the frame goes on; a lost device ends the game (see DeviceLost).
        void CommandFailed(Exception e)
        {
            if (!NoteFailure(e)) return;
            if (rendering && frames.MainOpen)
            {
                try
                {
                    frames.Main.EndRendering();
                }
                catch (Exception end) when (!IsDeviceLost(end))
                {
                }
            }
            rendering = false;
            ready.PassEnded();
            boundPipeline = default;
        }

        /// A failure counted and logged (CommandFailed, a background upload's); false for a lost
        /// device, which ends the game.
        bool NoteFailure(Exception e)
        {
            System.Threading.Interlocked.Increment(ref failedCommands);
            if (IsDeviceLost(e))
            {
                if (deviceLost) return false;
                deviceLost = true;
                EngineLog.Engine($"vulkan: the device was lost ({caps.Name}, {vk.DriverInfo}): {e.Message}\n{e.StackTrace}");
                EngineLog.Engine("vulkan: the driver's fault report: " + (vk.DeviceFault ? VkDeviceFault.Query(vk.Device) : "none (no VK_EXT_device_fault)"));
                return false;
            }
            if (failuresLogged.Add($"{e.GetType().FullName}: {e.Message}")) Debug.LogException(e);
            NoteOutOfMemory(e);
            return true;
        }

        /// VMA has tried every memory type the resource allows (and eviction found no room):
        /// the game cannot keep its textures in this device's memory (#114: a 1.9 GB heap). The
        /// next start under auto uses OpenGL, whose driver places and moves allocations itself.
        void NoteOutOfMemory(Exception e)
        {
            if (!outOfMemoryNoted && (e is VkResultError { Result: VkResult.ErrorOutOfDeviceMemory } || e.InnerException is VkResultError { Result: VkResult.ErrorOutOfDeviceMemory }))
            {
                outOfMemoryNoted = true;
                guard?.RanOutOfMemory();
                EngineLog.Engine($"vulkan: out of video memory ({caps.Name}, {vk.DriverInfo}): {e.Message}; {HeapUsage()}; "
                                 + (guard != null ? "the next start under the auto renderer goes without Vulkan" : "start with --renderer opengl if it keeps happening"));
            }
        }

        /// Set on the device thread when the device is lost: no more work is recorded, and the
        /// main thread ends the game at its next present with an error, as Unity's player does
        /// when its graphics device is removed. A device that is lost cannot be recovered in
        /// place (every texture, mesh and program would have to be made again, and the game holds
        /// no copy of the non-readable textures), and switching to OpenGL mid-game would need the
        /// same. Nothing is recorded for the next start: the error says how to choose OpenGL.
        volatile bool deviceLost;
        /// What ended the device ("was lost", or presenting failed for good).
        string lostWhat = "was lost";

        /// Presenting ended for good (VkPresenter.Failure: a lost surface, a swapchain that
        /// could not be made again): the game quits with the error, as for a lost device, rather
        /// than running on with a black window.
        void PresenterFailed(Exception e)
        {
            if (deviceLost) return;
            lostWhat = "could no longer present to the window";
            deviceLost = true;
            EngineLog.Engine($"vulkan: presenting failed ({caps.Name}, {vk.DriverInfo}): {e.GetType().Name}: {e.Message}");
        }

        /// A presented frame (device thread): the start-up guard is cleared once the first
        /// VkStartGuard.FramesToClear are on screen; ONI_VULKAN_FAIL=crash-at:N ends the process
        /// at frame N as a crash would (no shutdown, the guard left in place).
        void Presented()
        {
            presented++;
            if (VkDrawVerify.On) VkDrawVerify.Presented(presented);
            if (presented == crashAt)
            {
                EngineLog.Engine($"vulkan: ONI_VULKAN_FAIL=crash-at:{crashAt}: the process ends as a crash would");
                EngineLog.Close();
                Environment.Exit(70);
            }
            if (presented == VkStartGuard.FramesToClear && VkFault.Has("fault-report"))
                EngineLog.Engine("vulkan: ONI_VULKAN_FAIL=fault-report: " + (vk.DeviceFault ? VkDeviceFault.Query(vk.Device) : "no VK_EXT_device_fault"));
            if (presented == VkStartGuard.FramesToClear && guard != null)
            {
                guard.Clear();
                EngineLog.Engine($"vulkan: the first {VkStartGuard.FramesToClear} frames are on screen; start-up guard cleared");
            }
        }

        static readonly int crashAt = VkFault.Number("crash-at");

        /// Test hooks (VkFault): presenting fails for good at frame N (present-after:N), or the
        /// swapchain runs out of memory three times from frame N (present-oom-after:N).
        static readonly int failPresentAt = VkFault.Number("present-after"), presentOomAt = VkFault.Number("present-oom-after");

        // ----- Targets, viewport, clears (main thread records) -----

        sealed record BoundTarget(DeviceTexture[] Colors, DeviceTexture Depth, int BackBufferWidth, int BackBufferHeight, bool ScreenRows = false, bool CameraPasses = false);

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
            // Unity's Vulkan programs render into render textures upside down (RenderConventions),
            // but for one rendered as the back buffer is (ScreenRows). A camera's passes to the
            // back buffer take a render texture's projection, as the original renders them into a
            // render texture (RenderTargetBinding.CameraBackBuffer); the viewport turns them
            // over again (ApplyViewport), so the pixels land where the back buffer's would.
            bool screenRows = colors != null && binding.Colors[0].ScreenRows;
            bool cameraPasses = colors == null && binding.Camera;
            var bound = new BoundTarget(colors, depth, platform.FramebufferWidth, platform.FramebufferHeight, screenRows, cameraPasses);
            recorder.Conventions = new RenderConventions(Vulkan: true, Flipped: (colors != null && !screenRows) || cameraPasses);
            worker.Post(worker.Arena.Command(setTarget ??= SetTarget, bound));
        }

        // The target, viewport, scissor and clear work (device thread), recorded as
        // StateCommands with these delegates, made once.
        Action<BoundTarget> setTarget;
        Action<UnityEngine.Rect> setViewportNow;
        Action<Rect?> setScissorNow;
        Action<(bool Color, bool Depth, Color Background, float DepthValue)> clearNow;

        public override void SetViewport(UnityEngine.Rect pixels) => worker.Post(worker.Arena.Command(setViewportNow ??= SetViewportNow, pixels));

        public override void SetScissor(Rect? pixels) => worker.Post(worker.Arena.Command(setScissorNow ??= SetScissorNow, pixels));

        public override void Clear(bool color, bool depth, Color backgroundColor, float depthValue)
            => worker.Post(worker.Arena.Command(clearNow ??= c => ClearNow(c.Color, c.Depth, c.Background, c.DepthValue), (color, depth, backgroundColor, depthValue)));

        protected override void ApplyCamera(in CameraConstants c)
        {
            camera = c;
            recorder.Camera = c;
        }

        // ----- Drawing -----

        /// The async camera runs on this device (its presenter supports it and it was asked for):
        /// draws may also go to its world annotation reference. Off, draws skip that check.
        static bool annotationDraws;

        public override void Draw(in DrawRequest draw)
        {
            if (!annotationDraws)
            {
                recorder.Draw(draw);
                return;
            }
            var reference = PrepareAnnotationDraw();
            recorder.Draw(draw);
            if (reference is not null)
            {
                SetRenderTarget(RenderTargetBinding.Of((RenderTextureNative)reference.NativeOrThrow));
                try { recorder.Draw(draw); }
                finally { SetRenderTarget(FrameRenderer.WorldAnnotationPass.Live); }
            }
        }

        public override void DrawQueue(List<DrawItem> items) => recorder.DrawQueue(items);

        public override bool SetPass(Material material, int pass)
        {
            passMaterial = material;
            passIndex = pass;
            return true;
        }

        /// Records the pass set by SetPass for one immediate draw (as GlDevice.RecordPass).
        ProgramInputs RecordPass(Matrix4x4 objectToWorld, Matrix4x4 view, Matrix4x4 projection, out ShaderNative shader)
        {
            shader = null;
            if (!passMaterial) return null;
            var material = (MaterialNative)passMaterial.NativeOrThrow;
            if (!material.Shader) return null;
            shader = ((ShaderNative)material.Shader.NativeOrThrow).DrawnBy(this);
            var sub = shader.ActiveSubShader;
            if (sub == null || passIndex >= sub.Passes.Length) return null;
            var pass = sub.Passes[passIndex];
            int blob = recorder.Variant(material, shader, pass, null);
            if (blob < 0) return null;
            var program = recorder.Program(shader, blob);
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

        public override void DrawImmediate(ImmediatePrimitive primitive, ReadOnlySpan<float> data, bool compact, Matrix4x4 modelView, Matrix4x4 projection)
        {
            int count = data.Length / (compact ? ImmediateVertex.CompactFloats : ImmediateVertex.Floats);
            if (count == 0) return;
            var recorded = RecordPass(modelView, Matrix4x4.identity, projection, out _);
            if (recorded == null) return;
            // The frame's arena: the worker reads it until the frame has run. Widened to the
            // pipeline's interleaved layout as it is streamed (ExecuteImmediate).
            var (array, at) = worker.Arena.Floats(data.Length);
            data.CopyTo(array.AsSpan(at, data.Length));
            int[] indices = null;
            if (primitive == ImmediatePrimitive.Quads)
            {
                int quads = count / 4;
                indices = new int[quads * 6];
                for (int q = 0; q < quads; q++)
                {
                    int b = q * 4;
                    indices.AsSpan(q * 6, 6).SetValues(b, b + 1, b + 2, b, b + 2, b + 3);
                }
            }
            PostImmediate(() => ExecuteImmediate(recorded, primitive, array, at, compact, count, indices));
        }

        // The immutable vertex data, material and pass are already recorded for this game
        // frame. Both same-sized render textures use the same rasterization conventions.
        void PostImmediate(Action draw)
        {
            if (!annotationDraws)
            {
                worker.Post(draw);
                return;
            }
            var reference = PrepareAnnotationDraw();
            worker.Post(draw);
            if (reference is null) return;
            SetRenderTarget(RenderTargetBinding.Of((RenderTextureNative)reference.NativeOrThrow));
            worker.Post(draw);
            SetRenderTarget(FrameRenderer.WorldAnnotationPass.Live);
        }

        (int Generation, int Overlay, AsyncCamera.Area Bounds, float Aspect, int Sky, int W, int H) lastAnnotationKey;
        AsyncCamera.Pose lastAnnotationPose;
        double lastAnnotationTime;

        RenderTexture PrepareAnnotationDraw()
        {
            ref readonly var pass = ref FrameRenderer.WorldAnnotationPass;
            var reference = pass.RecordDraw(out bool first);
            if (first && pass.TryGetColorSource(out var world)) SampleAnnotationHistory(world, reference);
            return reference;
        }

        void SampleAnnotationHistory(RenderTextureNative world, RenderTexture reference)
        {
            if (!AsyncCamera.HistoryReady) { lastAnnotationPose = default; return; }
            ref readonly var scene = ref AsyncCamera.RenderedScene;
            int generation = AsyncCamera.RenderGeneration;
            int sky = reference is null ? 0 : scene.Overlay == 0 ? 1 : AsyncCamera.SkyHasMaterialMask ? 3 : 2;
            var key = (generation, scene.Overlay, scene.Bounds, scene.Aspect, sky,
                world?.Width ?? platform.FramebufferWidth, world?.Height ?? platform.FramebufferHeight);
            var pose = scene.Camera;
            var prior = lastAnnotationPose;
            if (lastAnnotationKey == key && prior.Size > 0 && Math.Abs(pose.X - prior.X) < .30f * prior.Size &&
                Math.Abs(pose.Y - prior.Y) < .30f * prior.Size && pose.Size < 1.25f * prior.Size &&
                prior.Size < 1.25f * pose.Size && scene.SampleTime - lastAnnotationTime < 2)
                return;
            lastAnnotationKey = key;
            lastAnnotationPose = pose;
            lastAnnotationTime = scene.SampleTime;
            PostAnnotationHistory(world, reference, scene, generation, sky);
        }

        void PostAnnotationHistory(RenderTextureNative world, RenderTexture reference, AsyncCamera.Scene scene, int generation, int sky)
        {
            int frame = Time.frameCount;
            var baseColor = world == null ? null : GlTextures.Prepare(worker, world);
            var cleanReference = reference is null ? null : GlTextures.Prepare(worker, (RenderTextureNative)reference.NativeOrThrow);
            bool flip = world != null && !world.ScreenRows;
            worker.Post(() =>
            {
                if (deviceLost || (cleanReference != null && cleanReference.Vk is null)) return;
                var cb = OutsideRendering();
                VkImageResource source;
                if (baseColor is null)
                {
                    // Vulkan renders ordinary camera passes into the current back buffer.
                    // Its color is already in display row order and is complete up to this draw.
                    if (target is not { Colors: null }) return;
                    source = presenter.ReadBuffer(target.BackBufferWidth, target.BackBufferHeight, frames).Color;
                }
                else
                {
                    if (baseColor.Vk is not { } color) return;
                    PrepareForSampling(cb, color, autoGenerateMips: false);
                    source = color.Image;
                }
                var white = cleanReference?.Vk;
                if (white != null) PrepareForSampling(cb, white, autoGenerateMips: false);
                presenter.CaptureCleanMap(cb, frames, scene, generation, frame, sky, source, white?.Image, flip);
            });
        }

        public override void DrawMeshNow(MeshNative mesh, int subMesh, Matrix4x4 objectToWorld, Matrix4x4 view, Matrix4x4 projection)
        {
            int count = mesh.SubMeshes.Count;
            if (count == 0 || subMesh >= count) return;
            int first = subMesh < 0 ? 0 : subMesh, last = subMesh < 0 ? count - 1 : subMesh;
            var device = GlMeshes.Prepare(worker, mesh);
            for (int s = first; s <= last; s++)
            {
                var recorded = RecordPass(objectToWorld, view, projection, out _);
                if (recorded == null) return;
                recorded.Mesh = device;
                recorded.Layout = device.Layout;
                recorded.SubMesh = device.SubMeshes[s];
                PostImmediate(recorded.RunDraw);
            }
        }

        // ----- Read-back, resources, presentation -----

        public override void ReadPixels(RenderTextureNative source, RectInt rect, Texture2DNative destination, int destX, int destY)
        {
            int w = Math.Min(rect.width, destination.Width - destX), h = Math.Min(rect.height, destination.Height - destY);
            if (w <= 0 || h <= 0 || !TextureFormats.CanEncode(destination.Format) || destination.Memory == null) return;
            var device = source != null ? GlTextures.Prepare(worker, source) : null;
            bool autoMips = source?.AutoGenerateMips ?? false;
            int fbWidth = platform.FramebufferWidth, fbHeight = platform.FramebufferHeight;
            // An 8-bit image into an 8-bit texture (the Timelapser's freeze frame: the screen into
            // an ARGB32 texture, at every save): its bytes as they are, as GlDevice reads them.
            // The texels are the same as through floats (b / 255f rounds back to b); the floats
            // cost a 16-byte array entry, a Color and an Encode for every pixel of the screen.
            // (The present trace logs the screen's reads from the float path.)
            if (TextureFormats.ReadPixelsBytes(destination.Format) && (source == null ? !PresentTrace.Enabled : GlReadback.EightBit(source))
                && ReadPixelsBytes(device, autoMips, rect, w, h, destination, destX, destY, fbWidth, fbHeight)) return;
            // A band of rows at a time (about a million pixels, as GlDevice reads), so a large
            // read needs no float array of its size.
            int band = Math.Clamp((1 << 20) / w, 1, h);
            for (int y0 = 0; y0 < h; y0 += band)
            {
                int rows = Math.Min(band, h - y0), bandY = y0;
                var pixels = worker.Call(() => ReadNow(device, autoMips, rect.x, rect.y + bandY, w, rows, fbWidth, fbHeight));
                var mip = destination.Memory.Slice(destination.MipOffset(0), destination.MipSize(0));
                for (int y = 0; y < rows; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int o = (y * w + x) * 4;
                        TextureFormats.Encode(destination.Format, mip, destination.Width, destX + x, destY + y0 + y,
                            new Color(pixels[o], pixels[o + 1], pixels[o + 2], pixels[o + 3]));
                    }
            }
        }

        /// ReadPixels by bytes, a band of rows at a time (four million pixels: 720p in one
        /// submit, 4K in three). False when the image is not 8-bit RGBA or BGRA (nothing was
        /// stored: the float path reads it).
        bool ReadPixelsBytes(DeviceTexture device, bool autoMips, RectInt rect, int w, int h, Texture2DNative destination, int destX, int destY, int fbWidth, int fbHeight)
        {
            int band = Math.Clamp((1 << 22) / w, 1, h);
            var bytes = (byte*)NativeMemory.Alloc((nuint)((long)w * band * 4));
            try
            {
                for (int y0 = 0; y0 < h; y0 += band)
                {
                    int rows = Math.Min(band, h - y0), bandY = y0;
                    // Texels outside the image read as zeros, as the float path's do.
                    NativeMemory.Clear(bytes, (nuint)((long)w * rows * 4));
                    nint at = (nint)bytes;
                    if (!worker.Call(() => ReadBytesNow(device, autoMips, rect.x, rect.y + bandY, w, rows, fbWidth, fbHeight, (byte*)at, w * 4L))) return false;
                    TextureFormats.StoreRgba8(destination.Format, destination.Memory.Slice(destination.MipOffset(0), destination.MipSize(0)), destination.Width,
                        destX, destY + y0, new ReadOnlySpan<byte>(bytes, w * rows * 4), w, rows);
                }
                return true;
            }
            finally
            {
                NativeMemory.Free(bytes);
            }
        }

        /// Reads as 8-bit RGBA straight into the array (a capture's band): a read that fails on
        /// the device thread (memory for its buffer) counts as a failed command.
        public override void ReadPixelsRgba8(RenderTextureNative source, RectInt rect, byte[] destination, int offset, int stride)
        {
            if (rect.width <= 0 || rect.height <= 0) return;
            if (stride % 4 != 0 || offset < 0 || (long)offset + (long)stride * (rect.height - 1) + rect.width * 4L > destination.Length)
                throw new ArgumentOutOfRangeException(nameof(stride));
            var device = source != null ? GlTextures.Prepare(worker, source) : null;
            bool autoMips = source?.AutoGenerateMips ?? false;
            int fbWidth = platform.FramebufferWidth, fbHeight = platform.FramebufferHeight;
            int w = rect.width, h = rect.height;
            worker.TryCall(() =>
            {
                float[] pixels;
                try
                {
                    // An 8-bit image (a capture's target): its bytes as they are, the rows at
                    // the array's stride. The float path converted every channel of every pixel
                    // (seconds for a large capture's billions).
                    for (int y = 0; y < h; y++) destination.AsSpan(offset + y * stride, w * 4).Clear();
                    fixed (byte* into = destination)
                        if (ReadBytesNow(device, autoMips, rect.x, rect.y, w, h, fbWidth, fbHeight, into + offset, stride)) return 0;
                    pixels = ReadNow(device, autoMips, rect.x, rect.y, w, h, fbWidth, fbHeight);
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
                    // Still queued for the background uploads: dropped.
                    if (t.Background != null) GlBackgroundUploads.Claim(t, null);
                    worker.Post(() => ReleaseTexture(t));
                    break;
                case DeviceMesh m: worker.Post(() => ReleaseMesh(m)); break;
                case DeviceProgramSet p: worker.Post(() => ReleasePrograms(p)); break;
            }
        }

        /// --check-shaders: the warm-up also makes each program's pipeline for its pass's state
        /// (with no material), immediate geometry and the back buffer's formats.
        public static bool CheckPipelines;

        /// Programs that could not be built and pipelines the driver refused (--check-shaders).
        public static int CheckFailures => VkPrograms.Failures + VkPipelines.Refused;

        /// Builds every variant of every loaded shader (Shader.WarmupAllShaders), as
        /// GlDevice.WarmupShaders.
        public override void WarmupShaders()
        {
            var shaders = new List<ShaderNative>();
            foreach (var native in ObjectTable.Snapshot())
                if (native is ShaderNative shader && VkPrograms.PlatformOf(shader) != 0) shaders.Add(shader);
            var work = new List<(ShaderNative Shader, int Blob, ResolvedState State)>();
            foreach (var shader in shaders)
                foreach (var sub in shader.SubShaders)
                    foreach (var pass in sub.Passes)
                    {
                        if (pass.Type != 0) continue;
                        var state = CheckPipelines ? ResolvedState.Of(recorder.StateOf(pass), new DrawInputs { Shader = shader }, null) : default;
                        foreach (var variant in recorder.VariantsOf(shader, pass))
                            if (!GlDevice.StereoOnly(variant.Keywords)) work.Add((shader, variant.BlobIndex, state));
                    }
            worker.Call(() =>
            {
                var formats = VkTargetFormats.Of([VkFormat.R8G8B8A8UNorm], depthFormat, depthFormat, 1, flipped: false);
                foreach (var (shader, blob, state) in work)
                    if (Program(shader, blob) is { Vk: { } program } && CheckPipelines)
                        pipelines.Get(new VkPipelineKey(program, state, VkPipelines.ImmediateLayout, VkPrimitiveTopology.TriangleList, formats), null);
            });
        }

        public override void FlushRecorded() => worker.Submit();

        public override bool ComposesAsyncCameraHud => true;

        public override void MapPointerTarget(bool active, Rect bounds = default) =>
            worker.Post(worker.Arena.Command(switchMapPointer ??= SwitchMapPointer, (active, bounds)));
        Action<(bool Active, Rect Bounds)> switchMapPointer;
        void SwitchMapPointer((bool Active, Rect Bounds) layer)
        {
            if (!deviceLost && presenter.WritingMapHud)
                presenter.SwitchMapPointer(OutsideRendering(), frames, layer.Active, layer.Bounds);
        }

        public override void CaptureMapWorld(AsyncCamera.Scene scene, int generation)
        {
            int frame = UnityEngine.Time.frameCount;
            bool worldAnnotations = FrameRenderer.WorldAnnotationsDrawn;
            bool historyReady = AsyncCamera.HistoryReady;
            var mouse = UnityEngine.Input.mousePosition;
            var background = AsyncCamera.CurrentBackground(scene);
            var layer = AsyncCamera.SkyLayer;
            bool skyHasMaterial = AsyncCamera.SkyHasMaterialMask;
            var sky = AsyncCamera.SkyFrame == frame && layer
                ? GlTextures.Prepare(worker, (RenderTextureNative)layer.NativeOrThrow) : null;
            var white = sky == null ? null : GlTextures.Prepare(worker, (RenderTextureNative)AsyncCamera.WhiteLayer.NativeOrThrow);
            var warning = sky != null && AsyncCamera.BorderParameters != null ? AsyncCamera.BorderParameters() : default;
            var guard = sky == null ? default : AsyncCamera.Guard;
            var guardDark = guard.Revision == 0 ? null : GlTextures.Prepare(worker, (RenderTextureNative)AsyncCamera.GuardDark.NativeOrThrow);
            var guardSky = guard.Revision == 0 || scene.Overlay == 0 ? null : GlTextures.Prepare(worker, (RenderTextureNative)AsyncCamera.GuardSky.NativeOrThrow);
            var guardLight = guard.Revision == 0 ? null : GlTextures.Prepare(worker, (RenderTextureNative)AsyncCamera.GuardLight.NativeOrThrow);
            var lead = AsyncCamera.Lead.Frame == frame && AsyncCamera.LeadDark && AsyncCamera.LeadLight ? AsyncCamera.Lead : default;
            var grip = AsyncCamera.FrameGrip(generation);
            var leadDark = lead.Frame == 0 ? null : GlTextures.Prepare(worker, (RenderTextureNative)AsyncCamera.LeadDark.NativeOrThrow);
            var leadLight = lead.Frame == 0 ? null : GlTextures.Prepare(worker, (RenderTextureNative)AsyncCamera.LeadLight.NativeOrThrow);
            worker.Post(() =>
            {
                if (deviceLost) return;
                var cb = OutsideRendering();
                var reference = white?.Vk;
                if (reference != null) PrepareForSampling(cb, reference, autoGenerateMips: false);
                var texture = sky?.Vk;
                if (texture != null) PrepareForSampling(cb, texture, autoGenerateMips: false);
                var dark = guardDark?.Vk;
                var isolated = guardSky?.Vk;
                if (isolated != null) PrepareForSampling(cb, isolated, autoGenerateMips: false);
                var light = guardLight?.Vk;
                if (dark != null) PrepareForSampling(cb, dark, autoGenerateMips: false);
                if (light != null) PrepareForSampling(cb, light, autoGenerateMips: false);
                var aheadDark = leadDark?.Vk;
                var aheadLight = leadLight?.Vk;
                if (aheadDark != null) PrepareForSampling(cb, aheadDark, autoGenerateMips: false);
                if (aheadLight != null) PrepareForSampling(cb, aheadLight, autoGenerateMips: false);
                presenter.CaptureMap(cb, frames, scene, generation, frame, worldAnnotations, mouse, background, texture?.Image, reference?.Image,
                    guard, dark?.Image, light?.Image, isolated?.Image, warning, skyHasMaterial, historyReady, grip,
                    aheadDark == null || aheadLight == null ? default : lead, aheadDark?.Image, aheadLight?.Image);
            });
        }

        public override bool AnimatesLoading => true;

        public override bool CopiesTargetRects => true;

        public override void CopyTargetRect(RenderTextureNative source, RectInt from, RenderTextureNative target, Vector2Int to)
        {
            if (source.ScreenRows != target.ScreenRows) throw new ArgumentException("the textures are rendered the other way round from each other");
            var src = GlTextures.Prepare(worker, source);
            var dst = GlTextures.Prepare(worker, target);
            worker.Post(() =>
            {
                var s = src.Vk;
                var d = dst.Vk;
                if (deviceLost || s?.Image == null || d?.Image == null || s.DepthOnly || d.DepthOnly) return;
                var cb = OutsideRendering();
                PrepareForSampling(cb, s, autoGenerateMips: false);
                s.Image.ForTransferRead(cb);
                d.Image.ForTransferWrite(cb);
                // Rows from the bottom as stored: turned over in a texture stored top first.
                int sy = source.ScreenRows ? s.Image.Height - (from.y + from.height) : from.y;
                int dy = target.ScreenRows ? d.Image.Height - (to.y + from.height) : to.y;
                var region = new VkImageCopy
                {
                    SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
                    DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
                    SrcOffset = new VkOffset3D(from.x, sy, 0),
                    DstOffset = new VkOffset3D(to.x, dy, 0),
                    Extent = new VkExtent3D(from.width, from.height, 1),
                };
                vk.Device.PInvoke.vkCmdCopyImage.Invoke(cb.Handle, s.Image.Image, VkImageLayout.TransferSrcOptimal, d.Image.Image, VkImageLayout.TransferDstOptimal, 1, &region);
                s.LastUsedBatch = d.LastUsedBatch = frames.Batch;
                d.Dirty = true;
            });
        }

        /// After the commands that render the loading screen's kanim frames (render thread): the
        /// strip resolved and left in TransferSrcOptimal, the batch submitted, then the frames
        /// to the presenter, whose blits from it come after on the queue. Nothing here touches the
        /// strip again until it is released (LoadingScreen, once the presenter is done with it).
        public override void HandOverLoadingFrames(LoadingScreen.KanimFrames frames)
        {
            if (frames.Strip.Gpu is not DeviceTexture strip)
            {
                frames.Done = true;
                return;
            }
            worker.Post(() =>
            {
                var vt = strip.Vk;
                if (deviceLost || vt?.Image == null || vt.DepthOnly)
                {
                    frames.Done = true;
                    return;
                }
                var cb = OutsideRendering();
                PrepareForSampling(cb, vt, autoGenerateMips: false);
                vt.Image.ForTransferRead(cb);
                FlushStreams();
                this.frames.Submit(endFrame: false);
                presenter.HandOverLoading(frames, vt.Image);
            });
        }

        /// Hands the frame to the device thread, which submits it and gives the back buffer to
        /// the presenter with QualitySettings.vSyncCount as the swap interval.
        public override void Present()
        {
            if (deviceLost && !quitRequested)
            {
                quitRequested = true;
                string error = $"Vulkan stopped working: the graphics device {lostWhat}, so the game quits. If this keeps happening, choose OpenGL "
                               + $"under Renderer in Moono Tweaks, or start the game with --renderer opengl. The log is {EngineLog.FilePath ?? Application.consoleLogPath}.";
                Debug.LogError(error);
                // On screen until the player closes it, once the window has gone (Player).
                PlayerLoop.RequestQuit(1, error);
            }
            int interval = SwapIntervalOverride >= 0 ? SwapIntervalOverride : QualitySettings.vSyncCount;
            // The window's size: the frame, drawn at the rendering size (smaller in a fullscreen
            // window the game asked a smaller resolution of), is stretched over it.
            int width = platform.WindowFramebufferWidth, height = platform.WindowFramebufferHeight;
            int frame = Time.frameCount;
            long started = PlayerLoop.FrameStartedAt;
            long mainBusy = System.Diagnostics.Stopwatch.GetTimestamp() - started;
            worker.Post(() => PresentNow(frame, interval, width, height, started, mainBusy));
            worker.Submit();
            // With vsync, as GlDevice: while frames leave time to spare, the next frame starts
            // once the frame maxQueuedFrames - 1 before this one has been presented (QueuedFrames).
            if (interval > 0) OniMoono.Desktop.Gl.GlDevice.WaitForQueuedFrames(presenter.Presented, frame, interval);
        }

        bool quitRequested;

        // ----- Diagnostics -----

        public override string TakeQueueCounters(int frames) => GlDrawRecorder.TakeCounters(frames);

        public override string TakeFrameCounters(int n) => worker.Call(() =>
        {
            var profile = frames.Profile?.Take();
            string text = (profile != null ? profile + "\n" : "") + VkTimings.Take(n) + string.Create(System.Globalization.CultureInfo.InvariantCulture, $"; draws {draws / n}, pipeline binds {pipelineBinds / n}, render passes {renderPasses / n}, passes broken by uploads {uploadBreaks / n}, "
                + $"submits {frames.Submits / (double)n:F1}, programs built {programs.Built}, pipelines made {pipelines.Created} ({pipelines.CreateTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F0} ms), "
                + $"texture uploads {textureUploads / (double)n:F1} ({textureUploadBytes / n / 1024} KiB), unchanged {unchangedUploads / (double)n:F1}, staging waits {stagingWaits}, "
                + $"background {GlBackgroundUploads.TakeCounters()}, "
                + $"descriptor sets made {descriptorCache.Made / (double)n:F1}, found {descriptorCache.Found / n}, kept {descriptorCache.Count}, "
                + $"image barriers {System.Threading.Interlocked.Exchange(ref VkImageResource.Barriers, 0) / n} ({System.Threading.Interlocked.Exchange(ref VkImageResource.FromUndefined, 0) / (double)n:F1} from UNDEFINED); ")
                + OniMoono.Desktop.Gl.PresenterTimings.Take() + VkDrawAlternation.EndWindow() + TakeEvictionCounters(n);
            draws = pipelineBinds = renderPasses = uploadBreaks = 0;
            frames.Submits = 0;
            textureUploads = textureUploadBytes = unchangedUploads = stagingWaits = 0;
            descriptorCache.Made = descriptorCache.Found = 0;
            return text;
        });

        public override double TakeGpuFrameMilliseconds() => worker.Call(() =>
        {
            double ms = frames.GpuFrames > 0 ? frames.GpuMilliseconds / frames.GpuFrames : -1;
            frames.GpuMilliseconds = 0;
            frames.GpuFrames = 0;
            return ms;
        });

        /// Every heap's use and budget as VMA counts them, and on Windows the process's video
        /// memory on the adapter as Windows counts it (device thread).
        string HeapUsage()
        {
            try
            {
                var memory = vk.Physical.GetMemoryProperties();
                Span<Brutal.VulkanApi.Vma.VmaBudget> budgets = new Brutal.VulkanApi.Vma.VmaBudget[memory.MemoryHeapCount];
                vk.Allocator.GetHeapBudgets(budgets);
                var text = new System.Text.StringBuilder();
                for (int i = 0; i < budgets.Length; i++)
                    text.Append(i == 0 ? "" : ", ").Append($"heap {i} {(long)budgets[i].Usage.Value / 1_000_000} MB used of {(long)budgets[i].Budget.Value / 1_000_000} MB budget");
                if (OperatingSystem.IsWindows() && vk.DxgiInterop && vk.Luid != 0 && OniMoono.Desktop.Gl.Dxgi.ProcessVideoMemory(vk.Luid) is var (local, nonLocal, budget))
                    text.Append($", process {local / 1_000_000} MB local (budget {budget / 1_000_000} MB), {nonLocal / 1_000_000} MB non-local");
                return text.ToString();
            }
            catch (Exception e)
            {
                return $"heap use unknown ({e.GetType().Name})";
            }
        }

        public override string MemoryLine() => VideoMemoryLedger.Compact(3);

        public override string MemoryCounters() => worker.Call(() =>
        {
            var memory = vk.Physical.GetMemoryProperties();
            Span<Brutal.VulkanApi.Vma.VmaBudget> budgets = new Brutal.VulkanApi.Vma.VmaBudget[memory.MemoryHeapCount];
            vk.Allocator.GetHeapBudgets(budgets);
            var text = new System.Text.StringBuilder();
            for (int i = 0; i < budgets.Length; i++)
            {
                if ((memory.MemoryHeaps[i].Flags & VkMemoryHeapFlags.DeviceLocalBit) == 0) continue;
                text.Append(text.Length == 0 ? "" : "; ").Append($"heap {i}: {(long)budgets[i].Usage.Value >> 20} MiB used of {(long)budgets[i].Budget.Value >> 20} MiB budget");
                // VK_EXT_memory_budget: the driver's figures, the whole process's use. Over
                // the budget, Windows may move memory out of video memory (#115).
                if (vk.MemoryBudget) text.Append(budgets[i].Usage.Value > budgets[i].Budget.Value ? " (the driver's; over it)" : " (the driver's)");
            }
            // Windows: the process's own video memory on the device's adapter (all of it,
            // DXGI's swap chain and shared texture too), as Windows counts it.
            if (OperatingSystem.IsWindows() && vk.DxgiInterop && vk.Luid != 0 && OniMoono.Desktop.Gl.Dxgi.ProcessVideoMemory(vk.Luid) is var (local, nonLocal, budget))
                text.Append(text.Length == 0 ? "" : "; ").Append($"process {local >> 20} MiB local (budget {budget >> 20} MiB), {nonLocal >> 20} MiB non-local");
            text.Append(text.Length == 0 ? "" : "; ").Append($"textures {liveTextures.Count}, meshes {liveMeshes.Count}; ").Append(TextureMemory());
            // The allocations by kind (staging and stream chunks are in host-visible memory), and
            // the CPU memory uploads go through: readable textures' copies and all texel memory.
            text.Append("; by kind: ").Append(OniMoono.Desktop.Gl.VideoMemoryLedger.Take());
            text.Append($"; upload staging: copies {OniMoono.Desktop.Gl.UploadBuffers.Take()}, texel memory {OniMoono.Engine.Rendering.PixelMemory.LiveBytes >> 20} MiB (peak {OniMoono.Engine.Rendering.PixelMemory.TakePeak() >> 20})");
            return text.ToString();
        });

        // ----- Shutdown -----

        /// The threads stop with their work done and the device idle, and the pipeline cache is
        /// written for the next launch. No object is destroyed.
        public override void StopForQuit()
        {
            worker.Dispose();
            QuitStats.Mark("Vulkan thread");
            // The presenter's thread submits too: it ends before the queue is waited for.
            presenter?.StopForQuit();
            QuitStats.Mark("presenter");
            try
            {
                vk.Device.WaitIdle();
            }
            catch (VkResultError)
            {
                // A lost device.
            }
            if (VkDrawVerify.On) EngineLog.Engine(VkDrawVerify.Summary());
            vk.SavePipelineCache();
            QuitStats.Mark("pipeline cache");
            // Ended cleanly before its first frames were all on screen: no crash either.
            if (!deviceLost) guard?.Clear();
        }

        void Shutdown()
        {
            worker.Dispose();
            // The presenter's thread submits too: it ends before the queue is waited for.
            presenter?.Dispose();
            try
            {
                vk.Device.WaitIdle();
            }
            catch (VkResultError)
            {
                // A lost device: its objects are destroyed regardless.
            }
            if (VkDrawVerify.On) EngineLog.Engine(VkDrawVerify.Summary());
            vk.SavePipelineCache();
            ReleaseAll();
            vk.Dispose();
            // Ended cleanly before its first frames were all on screen: no crash either.
            if (!deviceLost) guard?.Clear();
        }

        /// Destroys everything the device made (also after a failed start, from whatever was
        /// made by then).
        void ReleaseAll()
        {
            presenter?.Dispose();
            try
            {
                vk.Device?.WaitIdle();
            }
            catch (VkResultError)
            {
            }
            UploadBuffers.ReturnAll(returnedUploads);
            DestroyBackground();
            DestroyEviction();
            foreach (var t in defaults.Values) DestroyTexture(t.Vk);
            defaults.Clear();
            DestroyShared();
            frames?.Dispose();
            foreach (var t in liveTextures) DestroyTexture(t);
            liveTextures.Clear();
            foreach (var m in liveMeshes)
            {
                m.Buffer?.Destroy(vk);
                m.DestroySpares(vk);
            }
            liveMeshes.Clear();
            DestroySkyMaterial();
            pipelines?.Dispose();
            descriptorCache?.Dispose();
            foreach (var p in livePrograms) p.Destroy(vk);
            livePrograms.Clear();
            programs?.Dispose();
            foreach (var s in samplers.Values) vk.Device.DestroySampler(s, null);
            samplers.Clear();
            if (!surface.IsNull()) vk.Instance.DestroySurfaceKHR(surface, null);
        }
    }

    /// Diagnostics (--frame-stats): device-thread time by kind of work, as GlTimings.
    internal static class VkTimings
    {
        public static long Busy, Draws, TextureUploads, MeshUploads, Targets, Present;

        public static string Take(int frames)
        {
            static string Ms(long ticks, int frames) => (ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / frames).ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            // The thread's whole time executing frames is GlWorker's (GlTimings.Busy).
            var text = $"vulkan thread busy {Ms(GlTimings.Busy, frames)}: draws {Ms(Draws, frames)}, texture uploads {Ms(TextureUploads, frames)}, mesh uploads {Ms(MeshUploads, frames)}, targets {Ms(Targets, frames)}, present {Ms(Present, frames)}";
            Draws = TextureUploads = MeshUploads = Targets = Present = 0;
            GlTimings.Busy = 0;
            return text;
        }
    }
}
