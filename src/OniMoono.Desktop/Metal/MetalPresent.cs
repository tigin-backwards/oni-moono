using System;
using System.Runtime.InteropServices;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// The Metal device's presentation, on the device thread: the screen is drawn into one of two
    /// screen textures of the device's own (RGBA8, at the rendering size), never into the
    /// drawable; at Present the frame's texture is drawn over the window layer's next drawable
    /// (stretched bilinearly when the sizes differ, as GlPresenter and the Direct3D 11 device
    /// stretch), the drawable presented, and the command buffer committed. A frame that drew
    /// nothing into the screen shows the last frame again (GlPresenter.Choose).
    ///
    /// The layer is a CAMetalLayer set on GLFW's Cocoa view (macos-metal.md §5: the probe
    /// presented 120 frames this way on the runner), its drawable size the window's framebuffer
    /// size; without a window (the offscreen device) frames are committed and nothing shown.
    internal sealed unsafe partial class MetalDevice
    {
        /// The screen textures' format (as Direct3D 11's R8G8B8A8_UNORM).
        const nint ScreenFormat = Mtl.RGBA8Unorm;
        /// The layer's drawables.
        const nint LayerFormat = Mtl.BGRA8Unorm;

        internal sealed class ScreenTexture
        {
            public nint Texture;
            public int Width, Height, Index, DrawnFrame = -1;
            public bool DrawnThisFrame, DrawnSinceAllocation;

            public void Drew() => DrawnThisFrame = DrawnSinceAllocation = true;

            public void Release() => ObjC.Release(ref Texture);
        }

        ScreenTexture[] screens = [new() { Index = 0 }, new() { Index = 1 }];
        int currentScreen;
        ScreenTexture shownScreen;
        ScreenTexture CurrentScreen => screens[currentScreen];

        nint layer, presentPipeline, presentSampler;
        int drawableWidth, drawableHeight;
        bool displaySync = true;
        long presents;

        /// Makes `s` `w` x `h` when it is not: cleared, nothing drawn since. False when Metal gives
        /// no texture (MetalRefusals): `s` stays as it was, and the next present asks again.
        bool EnsureScreen(ScreenTexture s, int w, int h)
        {
            w = Math.Max(1, w);
            h = Math.Max(1, h);
            if (s.Texture != 0 && s.Width == w && s.Height == h) return true;
            var t = NewTexture(Mtl.Texture2D, ScreenFormat, w, h, 1, 1, 1, 1, Mtl.UsageShaderRead | Mtl.UsageRenderTarget);
            if (t == 0) return s.Texture != 0;
            s.Release();
            s.Texture = t;
            (s.Width, s.Height) = (w, h);
            s.DrawnThisFrame = s.DrawnSinceAllocation = false;
            s.DrawnFrame = -1;
            ClearNew(new MetalTexture { Texture = t, Width = w, Height = h, Format = ScreenFormat });
            if (s == shownScreen) shownScreen = null;
            return true;
        }

        void ReleaseScreens()
        {
            foreach (var s in screens) s.Release();
            shownScreen = null;
            ObjC.Release(ref backDepth);
        }

        // The presenter's own program (the player's presentation, not the game's, as the other
        // devices' presenters): a triangle over the drawable sampling the screen texture, its
        // first row at the top, alpha 1.
        const string PresentSource = """
            #include <metal_stdlib>
            using namespace metal;
            struct PresentOut { float4 position [[position]]; float2 uv; };
            vertex PresentOut presentVertex(uint id [[vertex_id]])
            {
                float2 p = float2((id << 1) & 2, id & 2);
                PresentOut o;
                o.position = float4(p * 2.0 - 1.0, 0.0, 1.0);
                o.uv = float2(p.x, 1.0 - p.y);
                return o;
            }
            fragment float4 presentFragment(PresentOut i [[stage_in]], texture2d<float> screen [[texture(0)]], sampler s [[sampler(0)]])
            {
                return float4(screen.sample(s, i.uv).rgb, 1.0);
            }
            fragment float4 hudFragment(PresentOut i [[stage_in]], texture2d<float> screen [[texture(0)]], sampler s [[sampler(0)]])
            {
                return screen.sample(s, i.uv);
            }
            fragment float4 mapFragment(PresentOut i [[stage_in]], texture2d<float> world [[texture(0)]], texture2d<float> hud [[texture(1)]], texture2d<float> below [[texture(2)]], sampler s [[sampler(0)]], constant float4* rects [[buffer(0)]])
            {
                bool fromBelow = false;
                float2 uv = i.uv * rects[0].zw + rects[0].xy;
                if (rects[1].z > 0.0 && !(all(uv >= 0.0) && all(uv <= 1.0)))
                {
                    float2 last = i.uv * rects[1].zw + rects[1].xy;
                    if (all(last >= 0.0) && all(last <= 1.0)) { uv = last; fromBelow = true; }
                }
                float3 color = (fromBelow ? below.sample(s, uv) : world.sample(s, uv)).rgb;
                float4 ui = hud.sample(s, i.uv);
                return float4(ui.rgb + (1.0 - ui.a) * color, 1);
            }
            """;

        void CreatePresenter()
        {
            using var pool = Pool();
            nint err = 0;
            var library = Send(Device, S.newLibraryWithSource, NSString(PresentSource), 0, (nint)(&err));
            if (library == 0) throw new InvalidOperationException($"the presenter's program did not compile: {Error(err)}");
            var vs = Send(library, S.newFunctionWithName, NSString("presentVertex"));
            var fs = Send(library, S.newFunctionWithName, NSString("presentFragment"));
            var pd = New("MTLRenderPipelineDescriptor");
            Call(pd, S.setVertexFunction, vs);
            Call(pd, S.setFragmentFunction, fs);
            Call(Index(Send(pd, S.colorAttachments), 0), S.setPixelFormat, LayerFormat);
            presentPipeline = Send(Device, S.newRenderPipelineStateWithDescriptor, pd, (nint)(&err));
            AsyncCamera.Capable = presentPipeline != 0;
            if (platform != null && AsyncCamera.Requested && presentPipeline != 0)
            {
                var hud = Send(library, S.newFunctionWithName, NSString(RemotePresent.On ? "mapFragment" : "hudFragment"));
                Call(pd, S.setFragmentFunction, hud);
                mapHudPipeline = Send(Device, S.newRenderPipelineStateWithDescriptor, pd, (nint)(&err));
                ObjC.Release(ref hud);
            }
            ObjC.Release(ref pd);
            ObjC.Release(ref vs);
            ObjC.Release(ref fs);
            ObjC.Release(ref library);
            if (presentPipeline == 0) throw new InvalidOperationException($"the presenter's pipeline: {Error(err)}");
            presentSampler = Required(Sampler(new GlTextures.SamplerSettings(UnityEngine.FilterMode.Bilinear, UnityEngine.TextureWrapMode.Clamp, UnityEngine.TextureWrapMode.Clamp, UnityEngine.TextureWrapMode.Clamp, 0, 1), false, false), "presenter's sampler");
            // PROTOTYPE (Gl.RemotePresent): the sandbox's launcher presents; no layer of the game's.
            if (RemotePresent.On && mapHudPipeline != 0)
            {
                AsyncCamera.Supported = true;
                // The launcher's picture is drawn again between two frames from the last two
                // (DrawRemoteMap) while the game draws the next: into a third.
                if (screens.Length < 3) screens = [.. screens, new() { Index = 2 }];
            }
            if (platform == null || RemotePresent.On) return;
            // On the main thread (AppKit's views are its own): the layer on GLFW's Cocoa view.
            var view = platform.CocoaView;
            if (view == 0) throw new InvalidOperationException("the window has no Cocoa view");
            layer = Retain(Send(Class("CAMetalLayer"), S.layer));
            if (layer == 0) throw new InvalidOperationException("no CAMetalLayer");
            Call(layer, S.setDevice, Device);
            Call(layer, S.setPixelFormat, LayerFormat);
            CallDouble(layer, S.setContentsScale, platform.ContentScale);
            drawableWidth = Math.Max(1, platform.WindowFramebufferWidth);
            drawableHeight = Math.Max(1, platform.WindowFramebufferHeight);
            Mtl.SetDrawableSize(layer, drawableWidth, drawableHeight);
            Call(view, S.setLayer, layer);
            CallBool(view, S.setWantsLayer, true);
            SetUpLayer(view);
            StartDrawableFetch();
            if (mapHudPipeline != 0) AsyncCamera.Supported = true;
        }

        void ReleasePresenter()
        {
            ReleaseMapLayers();
            ObjC.Release(ref mapHudPipeline);
            StopDrawableFetch();
            EndActivity();
            ObjC.Release(ref presentPipeline);
            ObjC.Release(ref layer);
        }

        /// Presents the frame (`frame`, the main thread's frame number), then makes the drawable
        /// the window's framebuffer size and the next screen texture the rendering size when they
        /// changed, and sets the target again.
        void PresentNow(int frame, int interval, int windowWidth, int windowHeight, int renderWidth, int renderHeight, ulong occlusion)
        {
            if (lost != null) return;
            long started = MetalTimings.Start();
            presenting = true;
            try
            {
                PresentFrame(frame, interval, windowWidth, windowHeight, renderWidth, renderHeight, occlusion);
            }
            finally
            {
                if (MetalPassLog.On) passLog.FrameEnded(frame);
                presenting = false;
                MetalTimings.Add(ref MetalTimings.Present, started);
                if (started != 0) MetalTimings.Presents++;
            }
        }

        /// Frame stats: Commit's wait for a frame in flight is the present's (MetalTimings).
        bool presenting;

        /// `occlusion`: the window's occlusionState when the main thread handed the frame over
        /// (MetalOcclusion: no drawable while it is covered).
        void PresentFrame(int frame, int interval, int windowWidth, int windowHeight, int renderWidth, int renderHeight, ulong occlusion)
        {
            var b = CurrentScreen;
            var choice = GlPresenter.Choose(b.Texture != 0, b.DrawnSinceAllocation, b.DrawnThisFrame, shownScreen != null);
            b.DrawnThisFrame = false;
            FlushClear();
            endingFrame = true;
            EndEncoder();
            endingFrame = false;
            bool gameFrame = choice == GlPresenter.PresentChoice.Frame;
            if (gameFrame)
            {
                b.DrawnFrame = frame;
                shownScreen = b;
            }
            bool skipped = false;
            if (choice != GlPresenter.PresentChoice.Nothing && layer != 0)
            {
                bool sync = interval > 0;
                if (sync != displaySync)
                {
                    CallBool(layer, S.setDisplaySyncEnabled, sync);
                    displaySync = sync;
                    // The log shows whether a run was uncapped (perf runs set vSyncCount 0).
                    EngineLog.Engine($"metal: display sync {(sync ? "on" : "off")} (swap interval {interval})");
                }
                skipped = SkipDrawable(occlusion);
                if (!skipped)
                {
                    long shown = MetalTimings.Start();
                    if (drawingMapHud) ShowMapLayers(shownScreen);
                    else
                    {
                        if (mapView != 0) ReleaseMapLayers();
                        Show(shownScreen);
                    }
                    MetalTimings.Add(ref MetalTimings.Show, shown);
                }
            }
            // PROTOTYPE (Gl.RemotePresent): the picture into the launcher's shared memory, waited
            // for, then presented by the launcher.
            bool remote = RemotePresent.On && choice != GlPresenter.PresentChoice.Nothing && shownScreen?.Texture is { } shownTexture && shownTexture != 0
                          && PrepareRemote(shownScreen.Width, shownScreen.Height);
            bool remoteMap = remote && drawingMapHud;
            if (remoteMap && TakeRemoteMap(shownScreen, interval)) remote = false;
            bool later = remoteMap && !remote;
            remoteMap &= remote;
            var remotePose = default(AsyncCamera.Pose);
            if (remoteMap) remotePose = DrawRemoteMap(CommandBuffer(), shownScreen);
            else if (remote) DrawPicture(CommandBuffer(), remoteTexture, shownScreen);
            Commit(wait: remote, next: false);
            encoderBudget.FrameEnded();
            if (RemotePresent.On) drawingMapHud = false;
            else FinishMapPresent();
            if (remote && !RemotePresent.Presenter.Show(remoteWidth, remoteHeight, interval, out _, out _, out string why))
                throw new InvalidOperationException($"present: the launcher's presentation failed: {why}");
            if (remoteMap) RemoteMapPresented(remotePose, interval);
            else if (!later) remoteMapInterval = -1;
            if (skipped)
            {
                long paced = MetalTimings.Start();
                PaceSkipped(interval > 0);
                MetalTimings.Add(ref MetalTimings.Covered, paced);
                if (paced != 0) MetalTimings.CoveredFrames++;
            }
            presents++;
            // The frame's autoreleased objects go with it; the next frame's pool and command
            // buffer.
            long popped = MetalTimings.Start();
            PoolPop(framePool);
            framePool = PoolPush();
            MetalTimings.Add(ref MetalTimings.PoolPop, popped);
            long next = MetalTimings.Start();
            NewCommandBuffer();
            if (gameFrame) currentScreen = (currentScreen + 1) % screens.Length;
            if (layer != 0 && windowWidth > 0 && windowHeight > 0 && (windowWidth != drawableWidth || windowHeight != drawableHeight))
            {
                drawableWidth = windowWidth;
                drawableHeight = windowHeight;
                Mtl.SetDrawableSize(layer, windowWidth, windowHeight);
            }
            if (renderWidth > 0 && renderHeight > 0) EnsureScreen(CurrentScreen, renderWidth, renderHeight);
            SetTargetNow(lastTarget);
            MetalTimings.Add(ref MetalTimings.NextBuffer, next);
        }

        /// The picture over the next drawable, and the drawable presented with the frame's
        /// command buffer (nothing when the layer gives no drawable in time).
        void Show(ScreenTexture picture)
        {
            long waited = MetalTimings.Start();
            Breadcrumbs.Device(DeviceCrumbs.MetalNextDrawable);
            var (done, fetched) = TakeDrawable();
            MetalTimings.Add(ref MetalTimings.DrawableWait, waited);
            // Not in time: no picture this frame (MetalDrawableFetch).
            if (!done) return;
            var drawable = Created(fetched, MetalRefusals.Drawable, true, () => "nextDrawable");
            try
            {
                ShowOn(drawable, picture);
            }
            finally
            {
                // The command buffer keeps the drawable it presents.
                ObjC.Release(ref drawable);
            }
        }

        // PROTOTYPE (Gl.RemotePresent, macOS): a linear BGRA8 texture over the launcher's shared
        // memory, the picture's size.
        nint remoteBuffer, remoteTexture;
        byte* remoteView;
        long remoteLength;
        int remoteWidth, remoteHeight;

        bool PrepareRemote(int w, int h)
        {
            if (remoteTexture != 0 && w == remoteWidth && h == remoteHeight) return true;
            ObjC.Release(ref remoteTexture);
            ObjC.Release(ref remoteBuffer);
            if (remoteView != null) Munmap((nint)remoteView, (nuint)remoteLength);
            remoteView = null;
            if (!RemotePresent.Presenter.TextureShm(w, h, out int fd, out int rowBytes, out long length, out string why))
                throw new InvalidOperationException($"present: the launcher's shared memory: {why}");
            try
            {
                var v = Mmap(0, (nuint)length, 3 /* PROT_READ | PROT_WRITE */, 1 /* MAP_SHARED */, fd, 0);
                if (v == -1) throw new InvalidOperationException($"present: the launcher's shared memory could not be mapped ({Marshal.GetLastPInvokeError()})");
                remoteView = (byte*)v;
                remoteLength = length;
            }
            finally
            {
                CloseFd(fd);
            }
            remoteBuffer = Send(Device, Sel("newBufferWithBytesNoCopy:length:options:deallocator:"), (nint)remoteView, (nint)remoteLength, Mtl.ResourceStorageModeShared, 0);
            if (remoteBuffer == 0) throw new InvalidOperationException("present: newBufferWithBytesNoCopy refused the launcher's shared memory");
            var d = New("MTLTextureDescriptor");
            Call(d, S.setTextureType, Mtl.Texture2D);
            Call(d, S.setPixelFormat, LayerFormat);
            Call(d, S.setWidth, w);
            Call(d, S.setHeight, h);
            Call(d, S.setUsage, Mtl.UsageRenderTarget);
            Call(d, S.setStorageMode, Mtl.StorageShared);
            remoteTexture = Send(remoteBuffer, Sel("newTextureWithDescriptor:offset:bytesPerRow:"), d, 0, rowBytes);
            ObjC.Release(ref d);
            if (remoteTexture == 0) throw new InvalidOperationException($"present: no {w}x{h} texture over the launcher's shared memory (rows of {rowBytes} bytes)");
            (remoteWidth, remoteHeight) = (w, h);
            EngineLog.Engine($"present: the launcher presents the game's pictures ({w}x{h}, through {remoteLength} bytes of memory shared with it)");
            return true;
        }

        [D3d11.NotNative("macOS's libc, not in the Windows SDK")]
        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "mmap", SetLastError = true)] static extern nint Mmap(nint address, nuint length, int protection, int flags, int fd, long offset);
        [D3d11.NotNative("macOS's libc, not in the Windows SDK")]
        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "munmap")] static extern int Munmap(nint address, nuint length);
        [D3d11.NotNative("macOS's libc, not in the Windows SDK")]
        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "close")] static extern int CloseFd(int fd);

        /// The picture drawn over `target` in `buffer` (the present pipeline, BGRA8).
        void DrawPicture(nint buffer, nint target, ScreenTexture picture, MapRects? map = null, ScreenTexture below = null)
        {
            if (buffer == 0 || target == 0) return;
            var rpd = Send(Class("MTLRenderPassDescriptor"), S.renderPassDescriptor);
            var a = Index(Send(rpd, S.colorAttachments), 0);
            Call(a, S.setTexture, target);
            Call(a, S.setLoadAction, Mtl.LoadClear);
            Mtl.SetClearColor(a, new MTLClearColor(0, 0, 0, 1));
            Call(a, S.setStoreAction, Mtl.StoreStore);
            var encoder = Created(Send(buffer, S.renderCommandEncoderWithDescriptor, rpd), MetalRefusals.RenderPass, false, () => "renderCommandEncoderWithDescriptor, the launcher's picture");
            if (encoder == 0) return;
            Call(encoder, S.setRenderPipelineState, map == null ? presentPipeline : mapHudPipeline);
            if (map is { } rects)
            {
                Call(encoder, S.setFragmentBytes, (nint)(&rects), sizeof(MapRects), 0);
                Call(encoder, S.setFragmentTexture, mapHudScreen.Texture, 1);
                Call(encoder, S.setFragmentTexture, (below ?? picture).Texture, 2);
            }
            Call(encoder, S.setFragmentTexture, picture.Texture, 0);
            Call(encoder, S.setFragmentSamplerState, presentSampler, 0);
            Mtl.Draw(encoder, Mtl.PrimitiveTriangle, 0, 3);
            Call(encoder, S.endEncoding);
        }

        bool ShowOn(nint drawable, ScreenTexture picture, nint pipeline = 0, bool schedule = true)
        {
            var buffer = CommandBuffer();
            if (drawable == 0 || buffer == 0) return false;
            var target = Send(drawable, S.texture);
            var rpd = Send(Class("MTLRenderPassDescriptor"), S.renderPassDescriptor);
            var a = Index(Send(rpd, S.colorAttachments), 0);
            Call(a, S.setTexture, target);
            Call(a, S.setLoadAction, Mtl.LoadClear);
            Mtl.SetClearColor(a, new MTLClearColor(0, 0, 0, 1));
            Call(a, S.setStoreAction, Mtl.StoreStore);
            var encoder = Created(Send(buffer, S.renderCommandEncoderWithDescriptor, rpd), MetalRefusals.RenderPass, false, () => "renderCommandEncoderWithDescriptor, the drawable");
            if (encoder == 0) return false;
            if (MetalPassLog.On) passLog.Started(encoder, "the drawable", () => "cleared, the picture drawn over it");
            if (picture?.Texture is { } texture && texture != 0)
            {
                Call(encoder, S.setRenderPipelineState, pipeline == 0 ? presentPipeline : pipeline);
                Call(encoder, S.setFragmentTexture, texture, 0);
                Call(encoder, S.setFragmentSamplerState, presentSampler, 0);
                Mtl.Draw(encoder, Mtl.PrimitiveTriangle, 0, 3);
            }
            Call(encoder, S.endEncoding);
            if (MetalPassLog.On) passLog.Ended();
            if (schedule)
            {
                Breadcrumbs.Device(DeviceCrumbs.MetalPresent);
                Call(buffer, S.presentDrawable, drawable);
            }
            return true;
        }
    }
}
