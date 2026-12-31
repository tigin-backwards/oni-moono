using System.Linq;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace OniMoono.Engine.Rendering
{
    /// One thing to draw for a camera: a submesh with a material, plus what it sorts by.
    internal sealed class DrawItem
    {
        public RendererNative Renderer;
        public MeshNative Mesh;
        public int SubMesh;
        public Matrix4x4 ObjectToWorld;
        public Material Material;
        public int Pass = -1;
        public PropertySheet Properties;
        public string[] Keywords;
        public int Queue;
        public int SortingLayerValue;
        public int SortingOrder;
        public float Distance;
        public Bounds WorldBounds;
        public long Sequence;
        /// A Graphics.DrawMesh draw: in the transparent queue, ties on distance between two of
        /// them go by material (FrameRenderer.TransparentOrder).
        public bool Queued;
        /// A MeshRenderer whose transform mirrors (Mirrors): Unity's player turns the triangle
        /// winding over for it, so Cull Back hides the faces it shows otherwise. A SpriteRenderer,
        /// Graphics.DrawMesh and DrawMeshNow keep the winding whatever their matrix
        /// (tools/UnityProbe PROBE_SCENARIO=negscale); particles and lines, whose geometry is
        /// built here, keep it too.
        public bool Mirrored;
        /// SpriteRenderer.maskInteraction: 0 none, 1 inside a mask, 2 outside one.
        public int MaskInteraction;

        /// The matrix mirrors what it draws: its 3 × 3 part (rotation and scale) has a negative
        /// determinant, from one or three negative scale axes, through any parents (two make a
        /// rotation). A zero scale mirrors nothing.
        public static bool Mirrors(in Matrix4x4 m)
            => m.m00 * (m.m11 * m.m22 - m.m12 * m.m21) - m.m01 * (m.m10 * m.m22 - m.m12 * m.m20) + m.m02 * (m.m10 * m.m21 - m.m11 * m.m20) < 0f;

        public void Clear()
        {
            Renderer = null;
            Mesh = null;
            SubMesh = 0;
            ObjectToWorld = default;
            Material = null;
            Pass = -1;
            Properties = null;
            Keywords = null;
            Queue = 0;
            SortingLayerValue = 0;
            SortingOrder = 0;
            Distance = 0f;
            WorldBounds = default;
            Sequence = 0;
            Queued = false;
            Mirrored = false;
            MaskInteraction = 0;
        }
    }

    /// A Graphics.DrawMesh request, drawn by the cameras of the frame it was made in.
    internal struct QueuedMesh
    {
        public Mesh Mesh;
        public int SubMesh;
        public Matrix4x4 Matrix;
        public Material Material;
        public int Layer;
        public Camera Camera;
        public PropertySheet Properties;
        /// Queued by a camera's own rendering callbacks (OnPreCull…), which queue it again
        /// when that camera renders again.
        public bool DuringRender;
        public bool OrbitalBackdrop;
        /// A box (world space) holding everything the draw can put on screen, given by its
        /// caller (CulledDraws): a camera whose view misses it skips the draw. The draw keeps
        /// the mesh's own bounds for its sorting distance.
        public bool HasCullBounds;
        public Bounds CullBounds;
    }

    /// Unity's built-in forward renderer, independent of the graphics device (ARCHITECTURE §3.5).
    ///
    /// Per frame (when the device renders frames): cameras that render into textures, then
    /// cameras that render to the screen, each set in ascending depth (enable order on ties);
    /// then screen-space overlay canvases. Per camera: OnPreCull, culling, OnPreRender, target
    /// and clear, command buffers at their CameraEvents around the opaque and transparent
    /// passes, OnPostRender, then the OnRenderImage chain.
    internal static class FrameRenderer
    {
        public static Camera Current { get; private set; }

        /// The cull candidates: renderers that are enabled on an active GameObject, one list per
        /// layer, so a camera walks only the layers its culling mask holds. Unity's culling
        /// costs nothing per disabled renderer or renderer on an inactive object, and it draws
        /// renderers tied on everything they sort by in the order they last became candidates
        /// (a renderer disabled and enabled again, even between two renders, draws after the
        /// others; measured: UnityProbe renderercull): each candidate keeps the stamp of when
        /// it joined, which orders its draws. Fast Track's mesh renderers leave a tenth of
        /// 30,000 enabled, spread over the layers 15 cameras cull. A renderer leaving a list
        /// leaves a hole (null), compacted away before a pass, so toggling one costs O(1).
        ///
        /// Beside each candidate the list keeps its culling bounds (CullCache): made at a visit
        /// when the slot is Unmade, then kept (Kept) until something they were made from
        /// changes (BoundsChanged), or made at every visit (Volatile) when the renderer's
        /// geometry does not notify (sprites, particles, lines, text meshes). A pass over kept
        /// bounds reads these arrays alone and looks at a renderer only when its box is in view.
        sealed class CandidateList
        {
            public readonly List<RendererNative> Items = new();
            public int Holes;
            public Bounds[] Bounds = new Bounds[16];
            public byte[] States = new byte[16];
        }

        /// A candidate slot's bounds (CandidateList.States).
        const byte Unmade = 0, Kept = 1, Volatile = 2;

        static readonly CandidateList[] candidates = Enumerable.Range(0, 32).Select(_ => new CandidateList()).ToArray();
        static long nextStamp;
        /// Departures from a candidate list (moves between two included), since the start.
        static long candidateDepartures;
        static int liveCandidates;
        /// Cull passes running: a camera rendered from OnBecameVisible culls inside another.
        static int culling;
        static readonly List<QueuedMesh> queued = new();
        /// The layers of `queued`'s and `frameQueued`'s meshes, one bit each as the cull tests
        /// them (1 << Layer): a camera whose culling mask has none of them skips the list, whose
        /// every mesh would fail that test.
        static int queuedLayers, frameQueuedLayers;
        static readonly HashSet<RendererNative> visibleThisFrame = new(ReferenceEqualityComparer.Instance);
        static readonly HashSet<RendererNative> visibleLastFrame = new(ReferenceEqualityComparer.Instance);

        /// Additional draws for a camera (world-space and camera-space canvases, particles…).
        public static event Action<Camera, CameraNative, List<DrawItem>> CollectDraws;

        /// Screen-space overlay canvases, after every camera.
        public static event Action RenderOverlays;

        static bool installed;

        public static void Install()
        {
            if (installed) return;
            installed = true;
            Particles.ParticleSystemRendererNative.CameraProjection = camera => ((CameraNative)camera.EngineStateOrThrow).Projection;
            PlayerLoop.Render += RenderFrame;
            PlayerLoop.Present += EndFrame;
        }

        /// A renderer's enabled flag, its GameObject's activation or its destruction changed:
        /// it joins the cull candidates (last in their order) or leaves them.
        public static void UpdateCandidate(RendererNative r)
        {
            bool wanted = r.Enabled && r.EngineEnabled && !r.Destroyed;
            if (wanted == r.CandidateSlot >= 0) return;
            candidateChanges++;
            if (wanted)
            {
                r.CandidateStamp = ++nextStamp;
                AddCandidate(r, r.GameObject.Layer);
                liveCandidates++;
            }
            else
            {
                RemoveCandidate(r);
                liveCandidates--;
            }
        }

        static void AddCandidate(RendererNative r, int layer)
        {
            var list = candidates[layer];
            r.CandidateLayer = layer;
            int slot = r.CandidateSlot = list.Items.Count;
            list.Items.Add(r);
            if (slot == list.States.Length)
            {
                Array.Resize(ref list.Bounds, slot * 2);
                Array.Resize(ref list.States, slot * 2);
            }
            list.States[slot] = Unmade;
        }

        /// What a candidate's culling bounds were made from changed (its assigned bounds, or
        /// its mesh's): they are made again at its next visit.
        public static void BoundsChanged(RendererNative r)
        {
            if (r.CandidateSlot < 0) return;
            ref byte state = ref candidates[r.CandidateLayer].States[r.CandidateSlot];
            if (state == Kept) state = Unmade;
        }

        /// The GameObject's components, a mesh filter's mesh or the transform's world matrix
        /// changed: the culling bounds of its renderers are made again.
        public static void BoundsInputsChanged(GameObject go)
        {
            foreach (var c in go.Components)
                if (c?.EngineState is RendererNative r) BoundsChanged(r);
        }

        static void RemoveCandidate(RendererNative r)
        {
            candidateDepartures++;
            var list = candidates[r.CandidateLayer];
            list.Items[r.CandidateSlot] = null;
            r.CandidateSlot = -1;
            // Bounded while no camera culls (loading screens).
            if (++list.Holes > 1024 && list.Holes * 2 > list.Items.Count) Compact(list);
        }

        /// A GameObject's layer changed: its candidate renderers move to that layer's list,
        /// keeping their place in the order.
        public static void LayerChanged(GameObject go)
        {
            foreach (var c in go.Components)
            {
                if (c?.EngineState is not RendererNative { CandidateSlot: >= 0 } r || r.CandidateLayer == go.Layer) continue;
                RemoveCandidate(r);
                AddCandidate(r, go.Layer);
                layerMoves++;
            }
        }

        public static void Unregister(RendererNative r)
        {
            if (r.CandidateSlot >= 0)
            {
                RemoveCandidate(r);
                liveCandidates--;
            }
            visibleThisFrame.Remove(r);
            visibleLastFrame.Remove(r);
            r.BoundsMesh?.RemoveBoundsReader(r);
        }

        static void Compact(CandidateList list)
        {
            if (list.Holes == 0 || culling > 0) return;
            var items = list.Items;
            var bounds = list.Bounds;
            var states = list.States;
            int kept = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var r = items[i];
                if (r is null) continue;
                r.CandidateSlot = kept;
                bounds[kept] = bounds[i];
                states[kept] = states[i];
                items[kept++] = r;
            }
            items.RemoveRange(kept, items.Count - kept);
            list.Holes = 0;
        }

        /// Renderers Cull has looked at, all cameras together, since the start (tests, and
        /// ONI_RENDER_TIMING): it grows with the enabled renderers on active objects in the
        /// layers the cameras cull, never with the disabled, inactive or other layers' ones.
        internal static long CullVisits;

        /// The candidate lists' lengths, holes included (tests).
        internal static int CandidateSlots => CountCandidateSlots();

        static int CountCandidateSlots()
        {
            int count = 0;
            foreach (var list in candidates) count += list.Items.Count;
            return count;
        }

        /// Candidates whose kept culling bounds differ from their WorldBounds now, and those
        /// with kept bounds (tests).
        internal static (int Wrong, int Kept) KeptBounds()
        {
            int wrong = 0, kept = 0;
            foreach (var list in candidates)
                for (int i = 0; i < list.Items.Count; i++)
                {
                    var r = list.Items[i];
                    if (r is null || list.States[i] != Kept) continue;
                    kept++;
                    if (!CullCache.SameBits(list.Bounds[i], r.WorldBounds)) wrong++;
                }
            return (wrong, kept);
        }

        /// The cull candidates in their order (tests).
        [RunsRarely("in tests")]
        internal static IEnumerable<RendererNative> Candidates
            => candidates.SelectMany(l => l.Items).Where(r => r is not null).OrderBy(r => r.CandidateStamp);

        public static void Queue(QueuedMesh m)
        {
            m.DuringRender = (bool)Current;
            queued.Add(m);
            queuedLayers |= 1 << m.Layer;
        }

        internal static bool InColonyCapture { get; private set; }
        static Camera captureParent;
        static bool capturingLiveStack;
        static Camera lastReferenceCamera, lateCamera;
        static RenderTexture photoTarget, photoInput;
        static RenderTexture referenceColor, referenceDepth;

        internal static ColonyCapture BeginColonyCapture(RenderTexture output = null, bool liveStack = false) =>
            new(queued.Count, queuedLayers, InColonyCapture, output, liveStack);

        // A camera's callbacks may queue meshes for a later camera in the same stack.
        // A reference stack gets the normal frame's submissions, then discards its own.
        // This is scoped to the entire stack so an overlay camera can see its source pass.
        internal readonly struct ColonyCapture : IDisposable
        {
            readonly int count, layers;
            readonly bool nested, previousStack;
            readonly Camera previousParent;
            readonly RenderTexture previousTarget, previousInput;
            readonly RenderTexture previousColor, previousDepth;

            internal ColonyCapture(int count, int layers, bool nested, RenderTexture output, bool liveStack)
            {
                previousStack = capturingLiveStack;
                capturingLiveStack = liveStack;
                (this.count, this.layers, this.nested) = (count, layers, nested);
                previousParent = captureParent;
                (previousTarget, previousInput) = (photoTarget, photoInput);
                (previousColor, previousDepth) = (referenceColor, referenceDepth);
                (referenceColor, referenceDepth) = (output, null);
                photoTarget = photoInput = null;
                captureParent = Current;
                InColonyCapture = true;
            }

            public void Dispose()
            {
                queued.RemoveRange(count, queued.Count - count);
                queuedLayers = layers;
                if (photoInput) RenderTexture.ReleaseTemporary(photoInput);
                if (referenceDepth) RenderTexture.ReleaseTemporary(referenceDepth);
                (referenceColor, referenceDepth) = (previousColor, previousDepth);
                (photoTarget, photoInput) = (previousTarget, previousInput);
                captureParent = previousParent;
                InColonyCapture = nested;
                capturingLiveStack = previousStack;
            }
        }

        /// The frame's meshes queued by scripts outside camera rendering. Like Unity's
        /// intermediate renderers they last until the frame ends: cameras rendered by scripts
        /// after the frame's rendering (end-of-frame coroutines) draw them too, and captures
        /// render them again.
        static readonly List<QueuedMesh> frameQueued = new();

        /// The frame's own camera pass is running.
        static bool inFrameRender;

        /// Diagnostics (ONI_RENDER_TIMING=1): the main thread's time in rendering and in draw
        /// queues, logged every TimingFrames frames.
        static readonly bool timing = Environment.GetEnvironmentVariable("ONI_RENDER_TIMING") == "1";
        const int TimingFrames = 600;
        static long renderTicks, queueTicks, queueDraws, windowStart, candidateChanges, windowVisits, layerMoves, windowMade, windowKept;
        static TimeSpan lastCpu;
        static int timedFrames;

        /// This frame is not drawn (BackgroundDrawing), from its rendering's turn to its end:
        /// no camera, canvas or OnGUI drawing, and nothing presented. What draws into a texture
        /// at a script's word (Camera.Render, Graphics.Blit) still does.
        internal static bool Undrawn { get; private set; }
        /// The meshes queued for a frame that was not drawn: they go with it.
        static int undrawnQueued;

        /// Draws the frame after all: something reads the screen (ReadPixels at WaitForEndOfFrame,
        /// as the Timelapser does for the picture it holds while it takes a colony's snapshot) or
        /// captures it.
        internal static void DrawUndrawn()
        {
            if (!Undrawn) return;
            Undrawn = false;
            RenderFrameCore();
            if (GraphicsDevice.Current.RendersFrames) RenderScreenLate?.Invoke();
        }

        /// The screen's texels, opaque, into a readable RGBA32 texture of its size.
        internal static void ReadScreen(Texture2DNative texture)
        {
            DrawUndrawn();
            GraphicsDevice.Current.ReadPixels(ScreenTexture, new RectInt(0, 0, texture.Width, texture.Height), texture, 0, 0);
            var texels = texture.Memory.Span;
            for (int i = 3; i < texels.Length; i += 4) texels[i] = 255;
        }

        static void DropUndrawn()
        {
            queued.RemoveRange(0, undrawnQueued);
            queuedLayers = 0;
            foreach (var q in queued) queuedLayers |= 1 << q.Layer;
        }

        static void RenderFrame()
        {
            long start = timing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            // A capture shows its frame: drawn whatever the setting says.
            bool draws = BackgroundDrawing.DrawsFrame() || captures.Count > 0;
            if (!draws && GraphicsDevice.Current.RendersFrames)
            {
                Undrawn = true;
                undrawnQueued = queued.Count;
                // As after a drawn frame (RenderFrameCore).
                RenderTexture.active = null;
                return;
            }
            if (timing) RenderSplit.Begin();
            try
            {
                RenderFrameCore();
            }
            finally
            {
                if (timing)
                {
                    RenderSplit.End();
                    EndTiming(start);
                }
            }
        }

        static void EndTiming(long start)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            renderTicks += now - start;
            if (windowStart == 0) windowStart = start;
            if (++timedFrames < TimingFrames) return;
            double ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / timedFrames;
            double fps = timedFrames / ((now - windowStart) / (double)System.Diagnostics.Stopwatch.Frequency);
            var device = GraphicsDevice.Current.TakeQueueCounters(timedFrames);
            var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
            double cores = (cpu - lastCpu).TotalSeconds / ((now - windowStart) / (double)System.Diagnostics.Stopwatch.Frequency);
            lastCpu = cpu;
            EngineLog.Engine($"render timing: frame {Time.frameCount}, {fps:F2} fps, rendering {ms(renderTicks):F3} ms a frame, draw queues {ms(queueTicks):F3} ms ({queueDraws / timedFrames} draws a frame), cull candidates {liveCandidates} ({candidateChanges / timedFrames} changes, {layerMoves / timedFrames} layer moves and {(CullVisits - windowVisits) / timedFrames} visits a frame, culling bounds made at {(CullCache.Made - windowMade) / timedFrames} and kept at {(CullCache.Kept - windowKept) / timedFrames}){(device != null ? ", " + device : "")}"
                + $"; pool threads {System.Threading.ThreadPool.ThreadCount}, pending {System.Threading.ThreadPool.PendingWorkItemCount}, process threads {System.Diagnostics.Process.GetCurrentProcess().Threads.Count}, cpu {cores:F1} cores, gc {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}, heap {GC.GetTotalMemory(false) >> 20} MB");
            EngineLog.Engine(RenderSplit.Take(timedFrames));
            renderTicks = queueTicks = queueDraws = candidateChanges = layerMoves = 0;
            windowVisits = CullVisits;
            windowMade = CullCache.Made;
            windowKept = CullCache.Kept;
            timedFrames = 0;
            windowStart = now;
        }

        /// Draws a sorted queue (a camera's pass, an overlay canvas's batches).
        internal static void DrawQueue(RenderDevice device, List<DrawItem> items)
        {
            if (!timing)
            {
                device.DrawQueue(items);
                return;
            }
            RenderSplit.Enter(RenderSplit.Part.Record);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            device.DrawQueue(items);
            queueTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
            queueDraws += items.Count;
            RenderSplit.Exit();
        }

        /// This frame's overlay canvases went to the async camera's HUD layer (CaptureMapWorld).
        static bool hudApart;

        static void RenderFrameCore()
        {
            WorldAnnotationsDrawn = false;
            hudApart = false;
            lastReferenceCamera = null;
            if (GraphicsDevice.Current.RendersFrames)
            {
                RenderSplit.Enter(RenderSplit.Part.Uploads);
                GraphicsDevice.UploadPending();
                VideoPlanes.CopyRenderTextureVideos();
                RenderSplit.Exit();
                inFrameRender = true;
                try
                {
                    if (AsyncCamera.Open && AsyncCamera.ReadScene is { } read)
                    {
                        AsyncCamera.Observe(read());
                        AsyncCamera.PrepareBackground();
                    }
                    if (AsyncCamera.Open || AsyncCamera.SkyLayer) AsyncCamera.PrepareSky();
                    RenderScreen();
                }
                finally
                {
                    inFrameRender = false;
                }
            }
            // The frame's rendering ends with the screen as the active target, whatever scripts
            // left active before it (measured in the original, UnityProbe's activetarget
            // scenario: the game's property-texture blits in LateUpdate leave their target
            // active, and at WaitForEndOfFrame it is null; set there, it lasts until the next
            // frame's rendering ends). The Timelapser reads the screen with ReadPixels at
            // WaitForEndOfFrame for the frame it shows while a save writes its preview: from the
            // blit's target instead, that frame was black.
            RenderTexture.active = null;
            frameQueued.Clear();
            frameQueuedLayers = 0;
            foreach (var q in queued)
                if (!q.DuringRender)
                {
                    frameQueued.Add(q);
                    frameQueuedLayers |= 1 << q.Layer;
                }
            queued.Clear();
            queuedLayers = 0;
            RenderSplit.Enter(RenderSplit.Part.Visibility);
            RenderSplit.Visible += visibleThisFrame.Count;
            UpdateVisibility();
            GraphicsDevice.PrepareUndrawn();
            RenderSplit.Exit();
        }

        /// Cameras rendering into textures, then those rendering to the screen, each set in
        /// ascending depth (enable order on ties); then overlay canvases.
        static void RenderScreen(bool overlays = true)
        {
            using var snapshot = cameraSnapshot.Take(Cameras.Enabled);
            var cameras = snapshot.Items;
            // The order list is this pass's; a pass started from a camera's callbacks makes its own.
            var order = screenOrder ?? new List<(int Key, float Depth, int Index, Camera Camera)>();
            screenOrder = null;
            order.Clear();
            for (int i = 0; i < cameras.Length; i++)
            {
                var n = (CameraNative)cameras[i].EngineState;
                if (n is null || !n.GameObject.ActiveInHierarchy) continue;
                bool offscreen = n.TargetTexture || n.TargetColorBuffers != null;
                order.Add((offscreen ? 0 : 1, n.Depth, i, cameras[i]));
            }
            order.Sort((a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : a.Depth != b.Depth ? a.Depth.CompareTo(b.Depth) : a.Index.CompareTo(b.Index));
            camerasRendering++;
            var previousLateCamera = lateCamera;
            bool afterReference = false;
            try
            {
                foreach (var entry in order)
                    if (entry.Camera && (lightCamera is null || !ReferenceEquals(entry.Camera.EngineState, lightCamera)))
                    {
                        lateCamera = afterReference && entry.Key == 1 ? entry.Camera : null;
                        RenderCamera(entry.Camera);
                        if (ReferenceEquals(entry.Camera, lastReferenceCamera) && screenOverride == null &&
                            camerasRendering == 1 && AsyncCamera.SeparateWorld) afterReference = true;
                    }
            }
            finally
            {
                lateCamera = previousLateCamera;
                camerasRendering--;
            }
            order.Clear();
            screenOrder = order;
            HandOverCameraScreen();
            if (AsyncCamera.Supported && screenOverride == null && camerasRendering == 0 &&
                AsyncCamera.ReadScene is { } readMap)
            {
                var scene = readMap();
                int version = AsyncCamera.Observe(scene);
                // A device that can't put the HUD back into a read of the screen draws the
                // frame of a pending capture whole (EndFrame).
                if (scene.Bounds.Valid && AsyncCamera.Open && (captures.Count == 0 || GraphicsDevice.Current.ComposesAsyncCameraHud))
                {
                    AsyncCamera.NoteScene(version, Time.frameCount, scene);
                    GraphicsDevice.Current.CaptureMapWorld(scene, version);
                    hudApart = true;
                }
            }
            if (overlays) RenderOverlays?.Invoke();
        }

        static readonly ListSnapshot<Camera> cameraSnapshot = new();
        static List<(int Key, float Depth, int Index, Camera Camera)> screenOrder = new();

        // ----- The screen, and super-sampled captures of it -----

        static readonly List<(string Path, int Scale)> captures = new();
        static RenderTextureNative screenOverride;
        /// The super-sized capture being rendered, and the window of it being drawn.
        static CaptureWindow window;
        /// The window's tile for the device's camera constants (CaptureTile).
        static Vector4 activeTile;
        /// A tiled capture's light buffer camera: rendered once for the whole capture, not in
        /// each window (LightBufferWhole).
        static CameraNative lightCamera;

        /// Pixels of a tiled capture's light buffer at most.
        const long LightPixels = 4096L * 2304;

        /// Where screen rendering goes: the back buffer, or a capture's off-screen target; while
        /// the frame's cameras render, on a device that draws them into the cameras' screen
        /// texture (CameraScreen), that texture. So a draw a script makes to the screen from a
        /// camera's callbacks (RenderTexture.active null, Graphics.Blit to null, a command
        /// buffer's SetRenderTarget to null) lands under the hand-over's copy, in order, not
        /// under it in the back buffer. The game's case: the timelapseFreezeCamera's
        /// FillRenderTargetEffect, whose OnRenderImage is `Graphics.Blit(fillTexture, null)`
        /// (U60 764025), the screen held while the Timelapser moves the camera; drawn into the
        /// back buffer, the hand-over painted the moved world over it (d3d11-plan.md, M3 review
        /// fixes, finding 1).
        public static RenderTargetBinding ScreenBinding
            => screenOverride != null ? RenderTargetBinding.Of(screenOverride)
                : ScreenTexture is { } screen ? RenderTargetBinding.Of(screen) : RenderTargetBinding.BackBuffer;

        /// The render texture the screen is while the cameras render (CameraScreen), else null
        /// (the back buffer, or a capture's target: ScreenBinding).
        internal static RenderTextureNative ScreenTexture
            => screenOverride == null && camerasRendering > 0 && CameraScreen() is { } screen ? (RenderTextureNative)screen.NativeOrThrow : null;

        /// RenderScreen's camera loops running (nested when a camera's callbacks start a pass).
        static int camerasRendering;

        /// The size in pixels of the screen target: the back buffer, or a capture's window.
        public static Vector2 ScreenPixelSize
        {
            get
            {
                if (window != null) return new Vector2(window.Width, window.Height);
                var p = Platform.PlatformServices.Current;
                return new Vector2(p.FramebufferWidth, p.FramebufferHeight);
            }
        }

        /// A projection of drawing in screen space (overlay canvases, IMGUI) as it lands on the
        /// screen target: during a tiled capture narrowed to the window.
        public static Matrix4x4 ScreenProjection(Matrix4x4 projection)
            => window is { Tiled: true } w ? w.Clip(0f, 0f, w.VirtualWidth, w.VirtualHeight) * projection : projection;

        /// CameraConstants.ScreenTile for the device's following draws: the window of a tiled
        /// capture, while what is drawn goes to its targets; zero otherwise.
        internal static Vector4 CaptureTile => activeTile;

        /// A super-sized capture is rendering the frame again into its own target.
        public static bool RenderingCapture => screenOverride != null;

        /// ScreenCapture.CaptureScreenshot: written once this frame is complete.
        /// The Unity player clamps superSize to 16: the original writes 16x captures for the game's
        /// Alt+4, which asks for 32 (measured at 640x360 and 1280x720, issue #175).
        public static void RequestCapture(string path, int superSize) => captures.Add((path, Math.Clamp(superSize, 1, MaxSuperSize)));

        internal const int MaxSuperSize = 16;

        /// Bytes of a capture's read-back band: the rows are read and compressed a band at a
        /// time, straight into the file.
        const int CaptureBandBytes = 8 << 20;

        /// A tiled capture's band, the whole capture's width: its rows are rendered window by
        /// window, then written.
        const int TileBandBytes = 16 << 20;

        /// The band of a capture in windows on a device whose programs cannot take CaptureTiles'
        /// changes, whose windows are as large as its textures: taller windows, so fewer of them
        /// and less of each spent on its guard. Such a device renders in windows only captures
        /// too large to interleave (InterleaveRendersMax); 32x of 2560x1440 (81920x46080) took
        /// 4,320 windows of 16384x200, each rendering the whole frame's queue, then 678 of
        /// 16384x545, before it was interleaved.
        internal const int WideTileBandBytes = 128 << 20;

        /// Pixels of one window at most (each screen-sized render texture is made this size
        /// for the capture): a capture larger than this, or than the GPU's textures, renders in
        /// windows.
        const long WindowPixels = 4096L * 2048;

        /// Pixels each window renders past its edges, cropped: kernels reading neighbors
        /// (the bloom's blur, the water's refraction, bilinear reads) see the pixels beyond.
        /// ONI_CAPTURE_GUARD=N (diagnostics) sets another.
        internal static int TileGuard = int.TryParse(Environment.GetEnvironmentVariable("ONI_CAPTURE_GUARD"), out int guard) && guard >= 0 ? guard : 64;

        /// Window origins are multiples of this, so the game's downsampled targets (a
        /// quarter, an eighth of the screen) keep the whole capture's grid.
        const int TileAlign = 8;

        /// Tests (the test hooks' ONI_CAPTURE_WINDOW=WxH): super-sized captures render in windows
        /// of this size, however small.
        internal static (int Width, int Height)? forcedWindow;

        /// Tests (the test hooks' ONI_CAPTURE_MAX_TEXTURE=N): captures take the GPU's texture
        /// size limit as at most N pixels, so a small screen's capture goes past it.
        internal static int? forcedMaxTexture;

        internal static (int, int)? ParseWindow(string value)
        {
            var parts = value?.Split('x');
            return parts is { Length: 2 } && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h) && w > 0 && h > 0 ? (w, h) : null;
        }

        /// A super-sized capture: the screen `Scale` times its size (VirtualWidth x
        /// VirtualHeight), drawn a window at a time (X, Y, Width, Height, from the bottom left).
        internal sealed class CaptureWindow
        {
            public int Scale, VirtualWidth, VirtualHeight, X, Y, Width, Height;
            /// A fraction of a pixel the window's origin lies past X, Y: an interleaved
            /// capture's sub-pixel offset of one of its renders (RenderInterleaved).
            public float JitterX, JitterY;

            public bool Tiled => Width != VirtualWidth || Height != VirtualHeight;

            /// CameraConstants.ScreenTile: the whole capture's texture coordinates in the window's.
            public Vector4 Tile => Tiled
                ? new Vector4((float)VirtualWidth / Width, (float)VirtualHeight / Height, -(float)X / Width, -(float)Y / Height)
                : default;

            /// The clip-space transform that places a rectangle of the whole capture (pixels from
            /// the bottom left), which the projection fills, in the window.
            public Matrix4x4 Clip(float x, float y, float width, float height)
            {
                var m = Matrix4x4.identity;
                m.m00 = width / Width;
                m.m11 = height / Height;
                m.m03 = (2f * (x - X - JitterX) + width) / Width - 1f;
                m.m13 = (2f * (y - Y - JitterY) + height) / Height - 1f;
                return m;
            }
        }

        /// The windows covering `total` pixels along one axis: each one's useful span (start,
        /// length) and the origin of the window of `size` pixels that renders it, `guard`
        /// pixels past the span where the capture goes on.
        internal static List<(int Start, int Length, int Origin)> Spans(int total, int size, int guard, int align)
        {
            var spans = new List<(int, int, int)>();
            if (size >= total)
            {
                spans.Add((0, total, 0));
                return spans;
            }
            int step = Math.Max(1, size - 2 * guard - align);
            for (int start = 0; start < total; start += step)
            {
                int origin = Math.Max(0, start - guard);
                origin -= origin % align;
                if (origin >= total - size)
                {
                    // The last window, at the capture's end: its span runs to it.
                    spans.Add((start, total - start, total - size));
                    break;
                }
                spans.Add((start, step, origin));
            }
            return spans;
        }

        /// The window size of a capture of vw x vh pixels: the whole, when it fits one render
        /// target and the window budget; else bands of the whole width (in windows as wide as
        /// the GPU's textures allow) a few hundred rows tall.
        internal static (int Width, int Height) WindowSize(int vw, int vh, int maxTextureSize, (int Width, int Height)? forced, long budget = WindowPixels, int bandBytes = TileBandBytes)
        {
            if (forced is { } f) return (Math.Min(f.Width, vw), Math.Min(f.Height, vh));
            if (vw <= maxTextureSize && vh <= maxTextureSize && (long)vw * vh <= budget) return (vw, vh);
            int rows = Math.Max(64, bandBytes / (vw * 4));
            int height = Math.Min(vh, Math.Min(maxTextureSize, rows + 2 * TileGuard + TileAlign));
            int width = (int)Math.Min(Math.Min(vw, maxTextureSize), Math.Max(4L * TileGuard, budget / height));
            return (width, height);
        }

        /// A screen-sized render texture made the window's size for a capture, with what it had.
        readonly record struct Resized(RenderTextureNative Texture, object Gpu, int Width, int Height, int MipCount);

        /// Writes the frame as PNG: the back buffer itself, or for a super-sized capture the frame
        /// rendered again `scale` times the screen size, as a screen that size would show it: the
        /// render textures the game makes the screen's size (the world's MRT targets and their
        /// copies, the light buffer and the like) are made the capture's size for it. A capture
        /// larger than one render target can be (the GPU's texture size, or WindowPixels) renders
        /// in windows, each camera's projection narrowed to the window and those render textures
        /// the window's size, with TileGuard pixels around each window cropped (CaptureTiles has
        /// what the game's shaders need for it). As in the original, the overlay UI and IMGUI are
        /// left out.
        ///
        /// The pixels are read back a band of rows at a time and written through PngWriter, so no
        /// copy of the whole image is held. A capture that cannot be made (memory, or a render
        /// target the device could not make) logs an error and writes nothing; the game goes on
        /// (issue #75: an 8x capture of a 2560x1440 screen ran out of memory in its read-back,
        /// which ended the game).
        static void Capture(string path, int scale)
        {
            var p = Platform.PlatformServices.Current;
            int sw = p.FramebufferWidth, sh = p.FramebufferHeight;
            long wide = (long)sw * scale, high = (long)sh * scale;
            if (wide > int.MaxValue / 4 || high > int.MaxValue / 4)
            {
                Debug.LogError($"Failed to capture screenshot: {path} ({wide}x{high} pixels: too large for one image)");
                return;
            }
            int w = (int)wide, h = (int)high;
            var device = GraphicsDevice.Current;
            long failed = device.FailedCommands;
            var partial = $"{path}.{Environment.ProcessId}.tmp";
            int maxTexture = forcedMaxTexture is > 0 and var forcedMax ? Math.Min(forcedMax, SystemInfo.maxTextureSize) : SystemInfo.maxTextureSize;
            // As the original: a super-sized capture has the cameras only, without the overlay
            // UI (and IMGUI) the frame shows (measured: a 2x capture of a 1280x720 screen, which
            // fits one target, leaves out a Screen Space - Overlay canvas the frame has).
            bool overlays = scale == 1;
            RenderTexture rt = null;
            var resized = new List<Resized>();
            var wsToCs = Shader.GetGlobalVector(WsToCs);
            var wsToCcs = Shader.GetGlobalVector(WsToCcs);
            bool written = false;
            try
            {
                using var file = new System.IO.FileStream(partial, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None, 1 << 20);
                // The capture is written on the main thread, in the frame it is taken.
                using var png = new PngWriter(file, w, h, 3, inputChannels: 4, level: PngWriter.FrameLevel);
                if (scale == 1)
                {
                    // The finished frame, as it is about to be presented.
                    ReadBands(device, null, w, h, png, failed);
                }
                else
                {
                    bool changes = device.CaptureTileShaders;
                    int k = changes || forcedWindow != null ? 1 : InterleaveFactor(w, h, scale, maxTexture);
                    if (k > 1)
                    {
                        int sw2 = w / k, sh2 = h / k;
                        window = new CaptureWindow { Scale = scale, VirtualWidth = sw2, VirtualHeight = sh2, Width = sw2, Height = sh2 };
                        ResizeScreenTextures(sw, sh, sw2, sh2, (sw2, sh2), resized);
                        rt = new RenderTexture(sw2, sh2, 24, RenderTextureFormat.ARGB32);
                        screenOverride = (RenderTextureNative)rt.NativeOrThrow;
                        EngineLog.Engine($"capture: {w}x{h} pixels interleaved from {k}x{k} renders of {sw2}x{sh2}");
                        RenderInterleaved(device, png, k, wsToCs, wsToCcs, failed);
                    }
                    else
                    {
                        var (ww, wh) = changes
                            ? WindowSize(w, h, maxTexture, forcedWindow)
                            : WindowSize(w, h, maxTexture, forcedWindow, (long)maxTexture * maxTexture, WideTileBandBytes);
                        window = new CaptureWindow { Scale = scale, VirtualWidth = w, VirtualHeight = h, Width = ww, Height = wh };
                        (int Width, int Height) light = window.Tiled && changes ? LightSize(w, h, maxTexture) : (ww, wh);
                        ResizeScreenTextures(sw, sh, ww, wh, light, resized);
                        rt = new RenderTexture(ww, wh, 24, RenderTextureFormat.ARGB32);
                        screenOverride = (RenderTextureNative)rt.NativeOrThrow;
                        if (window.Tiled && changes) RenderLightBufferWhole(resized, light);
                        if (!window.Tiled)
                        {
                            RenderWindow(overlays, wsToCs, wsToCcs);
                            ReadBands(device, screenOverride, w, h, png, failed);
                        }
                        else
                        {
                            EngineLog.Engine($"capture: {w}x{h} pixels in windows of {ww}x{wh}, the light buffer {light.Width}x{light.Height}");
                            RenderTiles(device, png, overlays, wsToCs, wsToCcs, failed);
                        }
                    }
                }
                if (device.FailedCommands == failed)
                {
                    png.Finish();
                    written = true;
                }
                else Debug.LogError($"Failed to capture screenshot: {path} (rendering at {w}x{h} failed)");
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"Failed to store screenshot: {path} ({e.Message})");
            }
            catch (OutOfMemoryException)
            {
                Debug.LogError($"Failed to capture screenshot: {path} (out of memory for {w}x{h} pixels)");
            }
            finally
            {
                if (scale > 1)
                {
                    queued.Clear();
                    queuedLayers = 0;
                    screenOverride = null;
                    window = null;
                    lightCamera = null;
                    activeTile = default;
                    RestoreScreenTextures(resized);
                    if (wsToCs != Shader.GetGlobalVector(WsToCs)) Shader.SetGlobalVector(WsToCs, wsToCs);
                    if (wsToCcs != Shader.GetGlobalVector(WsToCcs)) Shader.SetGlobalVector(WsToCcs, wsToCcs);
                }
                if (rt) UnityEngine.Object.DestroyImmediate(rt);
            }
            try
            {
                if (written) System.IO.File.Move(partial, path, overwrite: true);
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"Failed to store screenshot: {path} ({e.Message})");
            }
            finally
            {
                try { System.IO.File.Delete(partial); }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { }
            }
        }

        static readonly int WsToCs = Shader.PropertyToID("_WsToCs"), WsToCcs = Shader.PropertyToID("_WsToCcs");

        /// Reads a target of w x h pixels (null: the back buffer) into the PNG a band at a time.
        /// The PNG's rows run top to bottom, the device's bottom to top.
        static void ReadBands(RenderDevice device, RenderTextureNative source, int w, int h, PngWriter png, long failed)
        {
            int stride = w * 4, bandRows = Math.Clamp(CaptureBandBytes / stride, 1, h);
            var band = new byte[bandRows * stride];
            for (int top = 0; top < h; top += bandRows)
            {
                int rows = Math.Min(bandRows, h - top);
                device.ReadPixelsRgba8(source, new RectInt(0, h - top - rows, w, rows), band, 0, stride);
                if (device.FailedCommands != failed) return;
                for (int r = rows - 1; r >= 0; r--) png.WriteRow(band.AsSpan(r * stride, stride));
                Platform.MainThreadPump.Maybe();
            }
        }

        /// The capture's windows, a band of rows across its width at a time from the top: each
        /// window rendered, its useful part read into the band, then the band written.
        static void RenderTiles(RenderDevice device, PngWriter png, bool overlays, Vector4 wsToCs, Vector4 wsToCcs, long failed)
        {
            var c = window;
            var columns = Spans(c.VirtualWidth, c.Width, TileGuard, TileAlign);
            var bands = Spans(c.VirtualHeight, c.Height, TileGuard, TileAlign);
            int stride = c.VirtualWidth * 4;
            int bandRows = 0;
            foreach (var b in bands) bandRows = Math.Max(bandRows, b.Length);
            var band = new byte[(long)bandRows * stride];
            var progress = new CaptureProgress(columns.Count * bands.Count);
            for (int i = bands.Count - 1; i >= 0; i--)
            {
                var (y, rows, wy) = bands[i];
                foreach (var (x, columnsWide, wx) in columns)
                {
                    c.X = wx;
                    c.Y = wy;
                    RenderWindow(overlays, wsToCs, wsToCcs);
                    device.ReadPixelsRgba8(screenOverride, new RectInt(x - wx, y - wy, columnsWide, rows), band, x * 4, stride);
                    if (device.FailedCommands != failed) return;
                    progress.Rendered();
                }
                for (int r = rows - 1; r >= 0; r--) png.WriteRow(band.AsSpan(r * stride, stride));
            }
        }

        /// A capture's renders so far: between them the window answers the system (a capture of
        /// hundreds of renders takes minutes, and a window silent that long is "not responding",
        /// which players end), and every ten seconds the log says how far it is.
        sealed class CaptureProgress(int total)
        {
            readonly long started = System.Diagnostics.Stopwatch.GetTimestamp();
            long logged = System.Diagnostics.Stopwatch.GetTimestamp();
            int done;

            public void Rendered()
            {
                done++;
                Platform.MainThreadPump.Maybe();
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (now - logged < 10 * System.Diagnostics.Stopwatch.Frequency) return;
                logged = now;
                EngineLog.Engine($"capture: {done} of {total} renders, {(now - started) / System.Diagnostics.Stopwatch.Frequency} s");
            }
        }

        /// Bytes of an interleaved capture's band of rows: each of its renders' share of the band
        /// is read before the band is put together and written. A capture whose bands of this
        /// size would take more than InterleaveRenders renders takes larger bands, up to
        /// InterleaveBandBytesMax: every band renders the whole screen k x k times, so the renders
        /// go as the capture's bytes over the band's.
        const long InterleaveBandBytes = 128 << 20, InterleaveBandBytesMax = 1L << 30;

        /// The renders an interleaved capture aims for, taking larger bands past them.
        const int InterleaveRenders = 256;

        /// Renders an interleaved capture takes at most; past that it renders in windows, which
        /// on these devices have seams (16x of a 7680x4320 screen with an 8192 texture limit).
        /// 16x of 2560x1440 with a 16384 limit (Alt+4, issue #175) takes 256 renders of
        /// 10240x5760, 16 bands of 236 MB.
        const int InterleaveRendersMax = 4096;

        /// How many times smaller in each direction an interleaved capture's renders are (k, of
        /// k x k renders), on a device whose programs cannot take CaptureTiles' changes: 1 when
        /// the capture fits one render target, or when the renders it would take are too many.
        /// k divides the scale, so each render is a whole number of pixels.
        internal static int InterleaveFactor(int w, int h, int scale, int maxTextureSize)
        {
            if (w <= maxTextureSize && h <= maxTextureSize) return 1;
            for (int k = 2; k <= scale; k++)
            {
                if (scale % k != 0 || w / k > maxTextureSize || h / k > maxTextureSize) continue;
                return InterleavedRenders(w, h / k, k) <= InterleaveRendersMax ? k : 1;
            }
            return 1;
        }

        /// The renders of an interleaved capture of w pixels wide from k x k renders of
        /// renderRows rows each.
        internal static long InterleavedRenders(int w, int renderRows, int k)
        {
            int bandRows = InterleaveBandRows(w, renderRows, k);
            return (long)(renderRows + bandRows - 1) / bandRows * k * k;
        }

        /// The rows of each render an interleaved capture's band holds: InterleaveBandBytes' worth,
        /// or more, up to InterleaveBandBytesMax, when that would take more than
        /// InterleaveRenders renders.
        internal static int InterleaveBandRows(int w, int renderRows, int k)
        {
            long rowBytes = (long)w * 4 * k;
            int rows = (int)Math.Clamp(InterleaveBandBytes / rowBytes, 1, renderRows);
            if ((long)(renderRows + rows - 1) / rows * k * k <= InterleaveRenders) return rows;
            long bands = Math.Max(1, InterleaveRenders / (k * k));
            long wanted = Math.Min((renderRows + bands - 1) / bands, InterleaveBandBytesMax / rowBytes);
            return (int)Math.Clamp(wanted, rows, renderRows);
        }

        /// The mipmap bias of an interleaved capture's k-times-smaller renders: the GPU picks a
        /// level for the render's pixels, each k of the capture's, so a texture the world
        /// minifies would be read log2(k) levels coarser than a render of the capture's size reads
        /// it (8x of 2560x1440 was softer than the original's, issue #175). Each mipmapped
        /// texture (not the render textures, which the full-screen passes read at the render's
        /// own size) takes -log2(k) more bias while the renders are made. Metal's samplers have
        /// no bias.
        static List<(TextureNative Texture, float Bias)> BiasMipmaps(float bias)
        {
            var biased = new List<(TextureNative, float)>();
            foreach (var native in ObjectTable.Snapshot())
            {
                if (native is not TextureNative t || t is RenderTextureNative || t.Destroyed || t.MipCount <= 1) continue;
                biased.Add((t, t.MipBias));
                t.MipBias += bias;
                t.SamplerChanged();
            }
            return biased;
        }

        static void RestoreMipmapBias(List<(TextureNative Texture, float Bias)> biased)
        {
            foreach (var (t, bias) in biased)
            {
                t.MipBias = bias;
                t.SamplerChanged();
            }
        }

        /// A capture past the GPU's texture size on a device whose programs cannot take
        /// CaptureTiles' changes, as k x k renders of the whole screen each k times smaller, the
        /// window's origin moved by a fraction of a pixel in each, their pixels interleaved: the
        /// capture's pixel (k·x + i, k·y + j) is render (i, j)'s (x, y). Every render shows the
        /// whole screen, so what the game's programs derive from screen positions (the stars,
        /// the water's refraction, the light buffer and its reads, the full-screen passes) stays
        /// whole; windows each a part of the screen gave them seams (issue #175). The renders
        /// are made again for each band of rows, so only the band is held.
        static void RenderInterleaved(RenderDevice device, PngWriter png, int k, Vector4 wsToCs, Vector4 wsToCcs, long failed)
        {
            var c = window;
            int rw = c.Width, rh = c.Height, w = rw * k;
            int renderStride = rw * 4;
            int bandRows = InterleaveBandRows(w, rh, k);
            var band = new byte[(long)bandRows * renderStride * k * k];
            var row = new byte[(long)w * 4];
            var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(row.AsSpan());
            var progress = new CaptureProgress((rh + bandRows - 1) / bandRows * k * k);
            var biased = BiasMipmaps(-MathF.Log2(k));
            try
            {
                for (int top = 0; top < rh; top += bandRows)
                {
                    int rows = Math.Min(bandRows, rh - top);
                    int share = rows * renderStride;
                    for (int j = 0; j < k; j++)
                        for (int i = 0; i < k; i++)
                        {
                            c.JitterX = (i + 0.5f) / k - 0.5f;
                            c.JitterY = (j + 0.5f) / k - 0.5f;
                            RenderWindow(false, wsToCs, wsToCcs);
                            device.ReadPixelsRgba8(screenOverride, new RectInt(0, rh - top - rows, rw, rows), band, (j * k + i) * share, renderStride);
                            if (device.FailedCommands != failed) return;
                            progress.Rendered();
                        }
                    // The band's rows from the top: each render row is k rows of the capture.
                    for (int r = rows - 1; r >= 0; r--)
                        for (int j = k - 1; j >= 0; j--)
                        {
                            for (int i = 0; i < k; i++)
                            {
                                var source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(band.AsSpan((j * k + i) * share + r * renderStride, renderStride));
                                for (int x = 0; x < rw; x++) pixels[x * k + i] = source[x];
                            }
                            png.WriteRow(row);
                        }
                }
            }
            finally
            {
                c.JitterX = c.JitterY = 0f;
                RestoreMipmapBias(biased);
            }
        }

        /// Renders the screen into the current window: the frame's queued meshes again, the
        /// cameras, and the UI when `overlays`. The game's screen-to-world mapping of its
        /// full-screen passes (_WsToCs, _WsToCcs: texture coordinates of the screen to the
        /// world's) is narrowed to the window with them.
        static void RenderWindow(bool overlays, Vector4 wsToCs, Vector4 wsToCcs)
        {
            var c = window;
            activeTile = c.Tile;
            if (c.Tiled)
            {
                Shader.SetGlobalVector(WsToCs, NarrowScreenToWorld(wsToCs, c));
                Shader.SetGlobalVector(WsToCcs, NarrowScreenToWorld(wsToCcs, c));
            }
            queued.Clear();
            queued.AddRange(frameQueued);
            queuedLayers = frameQueuedLayers;
            RenderScreen(overlays);
            if (overlays) RenderScreenLate?.Invoke();
        }

        /// The game's screen-to-world vector (Game.LateUpdate: world = (1 − uv)·zw + xy, uv
        /// the screen's) for texture coordinates of the window.
        internal static Vector4 NarrowScreenToWorld(Vector4 v, CaptureWindow c)
        {
            var t = c.Tile;
            // uv of the screen = (uv' − o) / s, so 1 − uv = ((1 − uv') + (s − 1 + o)) / s.
            return new Vector4(
                v.x + v.z * (t.x - 1f + t.z) / t.x,
                v.y + v.w * (t.y - 1f + t.w) / t.y,
                v.z / t.x,
                v.w / t.y);
        }

        /// The render textures the game made the screen's size become the window's for the
        /// capture: each gets a device texture of that size, its own kept aside until the
        /// capture ends (RestoreScreenTextures). Cameras and scripts see their screen size
        /// (CaptureLogicalSize); drawing into them and reading them is the window's.
        static void ResizeScreenTextures(int sw, int sh, int ww, int wh, (int Width, int Height) light, List<Resized> resized)
        {
            foreach (var native in ObjectTable.Snapshot())
            {
                if (native is not RenderTextureNative t || t.Destroyed || t.IsTemporary || t.Dimension != TextureKind.Tex2D || t.Width != sw || t.Height != sh) continue;
                resized.Add(new Resized(t, t.Gpu, t.Width, t.Height, t.MipCount));
                bool isLight = t.Name == LightBufferName;
                t.Gpu = null;
                t.Width = isLight ? light.Width : ww;
                t.Height = isLight ? light.Height : wh;
                t.MipsChanged();
                t.CaptureLogicalSize = new Vector2(sw, sh);
            }
        }

        /// The game's light buffer (LightBuffer: what lights shine on, read by the world's
        /// shaders as `_LightBufferTex`).
        const string LightBufferName = "LightBuffer";

        /// The size of a tiled capture's light buffer: the whole capture, scaled down to the
        /// GPU's textures and LightPixels.
        internal static (int Width, int Height) LightSize(int vw, int vh, int maxTextureSize)
        {
            double f = Math.Min(1.0, Math.Min((double)maxTextureSize / vw, (double)maxTextureSize / vh));
            f = Math.Min(f, Math.Sqrt((double)LightPixels / ((double)vw * vh)));
            return (Math.Max(1, (int)(vw * f)), Math.Max(1, (int)(vh * f)));
        }

        /// A tiled capture renders the light buffer once, for the whole capture: the world's
        /// shaders read it at points of the world (a kanim's at its anchor), which can lie far
        /// outside the window drawing them (CaptureTiles moves their reads into the whole
        /// capture's buffer). Its camera is then left out of the windows.
        static void RenderLightBufferWhole(List<Resized> resized, (int Width, int Height) light)
        {
            RenderTextureNative buffer = null;
            foreach (var r in resized)
                if (r.Texture.Name == LightBufferName) buffer = r.Texture;
            if (buffer == null) return;
            foreach (var camera in Cameras.Enabled.ToArray())
            {
                var n = (CameraNative)camera.EngineState;
                if (n is null || !n.GameObject.ActiveInHierarchy || !n.TargetTexture || !ReferenceEquals(n.TargetTexture.Native, buffer)) continue;
                var tiled = window;
                window = new CaptureWindow { Scale = tiled.Scale, VirtualWidth = light.Width, VirtualHeight = light.Height, Width = light.Width, Height = light.Height };
                try
                {
                    queued.Clear();
                    queued.AddRange(frameQueued);
                    queuedLayers = frameQueuedLayers;
                    RenderCamera(camera);
                }
                finally
                {
                    window = tiled;
                }
                lightCamera = n;
                return;
            }
        }

        static void RestoreScreenTextures(List<Resized> resized)
        {
            foreach (var r in resized)
            {
                var t = r.Texture;
                GraphicsDevice.Release(ref t.Gpu);
                t.Width = r.Width;
                t.Height = r.Height;
                t.MipCount = r.MipCount;
                t.Gpu = r.Gpu;
                t.CaptureLogicalSize = default;
            }
        }

        /// Draw queues are recorded serially, whatever the device would do (diagnostics).
        public static bool SerialQueues;

        /// Diagnostics (ONI_CAPTURE_TWICE=serial|parallel|full-draws|full-uploads|tiles:WxH):
        /// each super-sized capture renders the frame a second time, with draw queues recorded
        /// serially, as usual, (full-draws) with the Vulkan draw path's shortcuts off
        /// (FullDrawWork), (full-uploads) with every raw-loaded texture uploaded in full
        /// (RawTextureLoads), or (tiles) in windows of W x H pixels, into PATH.again.png: the two
        /// must be identical (tiles: but where the window's guard is too narrow).
        static readonly string captureTwice = Environment.GetEnvironmentVariable("ONI_CAPTURE_TWICE");

        /// The capture being rendered again takes the Vulkan device's draw path without its
        /// shortcuts (VkDrawAlternation; the device thread reads it during the capture, which
        /// waits for its readback).
        public static bool FullDrawWork;

        /// Screen drawing after the frame renderer's (IMGUI); captures repeat it.
        public static event Action RenderScreenLate;

        /// Diagnostics (`--dump-render-textures FRAME:DIR`): every created 2D render texture and
        /// the screen written as PNG at the end of that frame, and again (into DIR/fFRAME) whenever
        /// a file DIR.now appears, which is then removed.
        public static int DumpFrame = -1;
        public static string DumpDirectory;

        [RunsRarely("for a dump someone asks for")]
        static void DumpRenderTextures()
        {
            System.IO.Directory.CreateDirectory(DumpDirectory);
            var device = GraphicsDevice.Current;
            var p = Platform.PlatformServices.Current;
            void Write(RenderTextureNative source, int w, int h, string name)
            {
                try
                {
                    var image = new Texture2D(w, h, TextureFormat.RGBA32, false);
                    device.ReadPixels(source, new RectInt(0, 0, w, h), (Texture2DNative)image.NativeOrThrow, 0, 0);
                    System.IO.File.WriteAllBytes(System.IO.Path.Combine(DumpDirectory, name + ".png"), image.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(image);
                }
                catch (Exception e)
                {
                    EngineLog.Engine($"render texture dump: {name}: {e.Message}");
                }
            }
            Write(null, p.FramebufferWidth, p.FramebufferHeight, "_screen");
            foreach (var native in ObjectTable.Snapshot())
            {
                if (native is not RenderTextureNative rt || !rt.Created || rt.Dimension != TextureKind.Tex2D || rt.Width <= 0 || rt.Height <= 0) continue;
                if (rt.ColorFormat == UnityEngine.Experimental.Rendering.GraphicsFormat.None) continue;
                var safe = string.Concat((rt.Name.Length > 0 ? rt.Name : "rt").Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
                Write(rt, rt.Width, rt.Height, $"{safe}_{rt.InstanceId}_{rt.Width}x{rt.Height}_{rt.ColorFormat}");
            }
        }

        // Draw items and draw lists live until the frame ends (they are collected, sorted and
        // drawn within a camera render, the overlay pass or a command buffer's execution), so the
        // frame's are reused by the next frame.
        static readonly List<DrawItem> itemPool = new();
        static int itemsUsed, itemsHeld;

        static readonly List<List<DrawItem>> listPool = new();
        static int listsUsed;

        /// An empty draw list for this frame (camera renders, canvas batching).
        public static List<DrawItem> NewDrawList()
        {
            if (listsUsed < listPool.Count)
            {
                var list = listPool[listsUsed++];
                list.Clear();
                return list;
            }
            var made = new List<DrawItem>();
            listPool.Add(made);
            listsUsed++;
            return made;
        }

        /// A cleared draw item for this frame.
        public static DrawItem NewDrawItem()
        {
            DrawItem d;
            if (itemsUsed < itemPool.Count)
            {
                d = itemPool[itemsUsed];
                d.Clear();
            }
            else
            {
                d = new DrawItem();
                itemPool.Add(d);
            }
            itemsUsed++;
            return d;
        }

        static void EndFrame()
        {
            if (Time.frameCount == DumpFrame && GraphicsDevice.Current.RendersFrames) DumpRenderTextures();
            if (DumpDirectory != null && Time.frameCount % 30 == 0 && System.IO.File.Exists(DumpDirectory + ".now") && GraphicsDevice.Current.RendersFrames)
            {
                System.IO.File.Delete(DumpDirectory + ".now");
                var directory = DumpDirectory;
                DumpDirectory = System.IO.Path.Combine(directory, "f" + Time.frameCount);
                try { DumpRenderTextures(); }
                finally { DumpDirectory = directory; }
            }
            if (captures.Count > 0) DrawUndrawn();
            bool undrawn = Undrawn;
            if (undrawn) DropUndrawn();
            Undrawn = false;
            // Captures show the finished frame, OnGUI included. One requested after the async
            // camera drew the HUD apart, on a device that can't put it back in a read of the
            // screen, waits for the next frame, which draws it whole.
            List<(string Path, int Scale)> deferred = null;
            if (GraphicsDevice.Current.RendersFrames)
                foreach (var (path, scale) in captures)
                {
                    if (scale == 1 && hudApart && !GraphicsDevice.Current.ComposesAsyncCameraHud)
                    {
                        (deferred ??= new()).Add((path, scale));
                        continue;
                    }
                    Capture(path, scale);
                    if (captureTwice == null || scale == 1) continue;
                    // Diagnostics: the same frame rendered again, into PATH.again.png.
                    SerialQueues = captureTwice == "serial";
                    System.Threading.Volatile.Write(ref FullDrawWork, captureTwice == "full-draws");
                    if (captureTwice == "full-uploads") RawTextureLoads.UploadAll();
                    var forced = forcedWindow;
                    if (captureTwice.StartsWith("tiles:", StringComparison.Ordinal)) forcedWindow = ParseWindow(captureTwice["tiles:".Length..]);
                    try { Capture(path + ".again.png", scale); }
                    finally
                    {
                        SerialQueues = false;
                        System.Threading.Volatile.Write(ref FullDrawWork, false);
                        forcedWindow = forced;
                    }
                }
            captures.Clear();
            if (deferred != null) captures.AddRange(deferred);
            frameQueued.Clear();
            frameQueuedLayers = 0;
            if (CullCache.Verifying && Time.frameCount % 600 == 0) CullCache.Report();
            // The frame's queued draws are done with the property blocks they share.
            PropertySheet.RenderEpoch++;
            PropertySheet.EndEpoch();
            // Items past this frame's count still hold an earlier frame's renderers, meshes and
            // materials, destroyed ones too, until a busier frame reuses them: cleared once.
            for (int i = itemsUsed; i < itemsHeld; i++) itemPool[i].Clear();
            itemsHeld = itemsUsed;
            itemsUsed = 0;
            listsUsed = 0;
            TemporaryRenderTextures.EndFrame();
            // Device resources of objects the collector reclaimed (private meshes of destroyed
            // renderers and the like).
            GraphicsDevice.ReleaseOrphans();
            TextureMemoryLog.Frame();
            if (undrawn) BackgroundDrawing.NotPresented();
            else GraphicsDevice.Current.Present();
        }

        /// Renderers that no camera saw this frame become invisible.
        static void UpdateVisibility()
        {
            foreach (var r in visibleLastFrame)
            {
                if (visibleThisFrame.Contains(r) || r.Destroyed) continue;
                r.IsVisible = false;
                SendToRendererObject(r, s => s.OnBecameInvisible);
            }
            visibleLastFrame.Clear();
            visibleLastFrame.UnionWith(visibleThisFrame);
            visibleThisFrame.Clear();
        }

        static void SendToRendererObject(RendererNative r, Func<ScriptInfo, Action<MonoBehaviour>> select) => SendToEnabled(r.GameObject, select);

        /// Camera and render messages go to the enabled behaviors of an active GameObject.
        static void SendToEnabled(GameObject go, Func<ScriptInfo, Action<MonoBehaviour>> select)
        {
            if (!go.ActiveInHierarchy) return;
            foreach (var c in go.Components)
            {
                if (c is not MonoBehaviour mb || !mb.Alive || !mb.EngineActiveAndEnabled || mb.EngineScript == null) continue;
                var m = select(mb.EngineScript);
                if (m != null) Lifecycle.Invoke(m, mb);
            }
        }

        public static void RenderCamera(Camera camera)
        {
            var cam = (CameraNative)camera.EngineStateOrThrow;
            var previous = Current;
            Current = camera;
            var previousActive = RenderTexture.active;
            var previousView = GLState.View;
            long splitStart = timing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            long visitsBefore = CullVisits;
            lastCullDraws = 0;
            try
            {
                if (InColonyCapture && ReferenceEquals(previous, captureParent) && cam.TargetTexture is not null &&
                    ReferenceEquals(cam.TargetTexture, AsyncCamera.WhiteLayer)) lastReferenceCamera = camera;
                bool photo = InColonyCapture && !capturingLiveStack && ReferenceEquals(previous, captureParent) && !AsyncCamera.OverlayActive;
                RenderCameraCore(camera, cam, photo);
            }
            finally
            {
                Current = previous;
                RenderTexture.active = previousActive;
                GLState.View = previousView;
                if (timing)
                {
                    RenderSplit.CamerasRendered++;
                    if (!RenderSplit.InFrame) RenderSplit.CamerasOutside++;
                    RenderSplit.Camera(cam, cam.GameObject.Name, System.Diagnostics.Stopwatch.GetTimestamp() - splitStart, CullVisits - visitsBefore, lastCullDraws);
                }
            }
        }

        static void RenderCameraCore(Camera camera, CameraNative cam, bool photo)
        {
            var device = GraphicsDevice.Current;
            RenderSplit.Enter(RenderSplit.Part.CameraCallbacks);
            SendToEnabled(cam.GameObject, s => s.OnPreCull);
            if (cam.Destroyed)
            {
                RenderSplit.Exit();
                return;
            }
            Camera.onPreCull?.Invoke(camera);
            RenderSplit.Exit();

            long departuresAtCull = candidateDepartures;
            var draws = Cull(camera, cam);
            lastCullDraws = draws.Count;

            RenderSplit.Enter(RenderSplit.Part.CameraCallbacks);
            SendToEnabled(cam.GameObject, s => s.OnPreRender);
            if (cam.Destroyed)
            {
                RenderSplit.Exit();
                return;
            }
            Camera.onPreRender?.Invoke(camera);
            RenderSplit.Exit();

            // Image effects render the camera into a temporary target first. The list is this
            // render's (a camera rendered from another's callbacks takes another).
            var effects = effectLists.Count > 0 ? effectLists.Pop() : new List<(MonoBehaviour Behaviour, Action<MonoBehaviour, RenderTexture, RenderTexture> Effect)>();
            try
            {
                foreach (var c in cam.GameObject.Components)
                    if (c is MonoBehaviour mb && mb.Alive && mb.EngineActiveAndEnabled && mb.EngineScript?.OnRenderImage is { } effect &&
                        // Both world-space reference images retain the cover. The sky must fill
                        // the pixels revealed when that cover moves with the displayed map.
                        !(AsyncCamera.CapturingSky && (mb.GetType() == AsyncCamera.WorldCoverEffect ||
                            mb.GetType() == AsyncCamera.WorldGridEffect)))
                        effects.Add((mb, effect));
                RenderCameraTargets(camera, cam, device, draws, departuresAtCull, effects, photo);
            }
            finally
            {
                effects.Clear();
                effectLists.Push(effects);
            }
        }

        static readonly Stack<List<(MonoBehaviour Behaviour, Action<MonoBehaviour, RenderTexture, RenderTexture> Effect)>> effectLists = new();

        static void RenderCameraTargets(Camera camera, CameraNative cam, RenderDevice device, List<DrawItem> draws, long departuresAtCull,
            List<(MonoBehaviour Behaviour, Action<MonoBehaviour, RenderTexture, RenderTexture> Effect)> effects, bool photo)
        {

            RenderTexture source = null;
            bool toScreen = !cam.TargetTexture && cam.TargetColorBuffers == null;
            // A super-sized capture renders the cameras of the screen and of its screen-sized
            // textures into its window (Capture).
            bool windowed = window != null && (toScreen || IsWindowTarget(cam));
            var size = windowed ? new Vector2(window.Width, window.Height) : cam.TargetSize;
            bool photoStack = photo && !windowed && cam.TargetColorBuffers == null && cam.TargetTexture;
            if (effects.Count > 0 || photoStack)
            {
                // The uncolored timelapse stack omits the screen-sized forwarding quad.
                // Keep its full-resolution color/depth input until the whole photograph
                // is done. Post-effects must still write to their separate final target.
                if (photoStack && ReferenceEquals(photoTarget, cam.TargetTexture) &&
                    photoInput && photoInput.width == (int)size.x && photoInput.height == (int)size.y)
                    source = photoInput;
                else
                {
                    if (photoStack && photoInput) RenderTexture.ReleaseTemporary(photoInput);
                    source = RenderTexture.GetTemporary(Math.Max(1, (int)size.x), Math.Max(1, (int)size.y), 24,
                        cam.AllowHDR ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default);
                    if (photoStack)
                    {
                        (photoTarget, photoInput) = (cam.TargetTexture, source);
                        if (cam.ClearFlags is CameraClearFlags.Nothing or CameraClearFlags.Depth)
                            Graphics.Blit(photoTarget, source);
                    }
                }
            }
            var cameraTarget = source ? RenderTargetBinding.Of((RenderTextureNative)source.NativeOrThrow) : CameraTarget(cam);
            bool initializeDepth = false;
            // Cameras drawing geometry straight into the reference (such as ONI's final
            // overlay camera) share depth within this photograph. Image effects bind only
            // its color. Their full-screen quads can then replace any previous picture.
            if (!source && referenceColor is not null && ReferenceEquals(referenceColor, cam.TargetTexture))
            {
                if (referenceDepth is null)
                {
                    referenceDepth = RenderTexture.GetTemporary(referenceColor.width, referenceColor.height, 24, RenderTextureFormat.Depth);
                    // A first camera which loads the existing picture has no earlier
                    // geometry in this stack. The pool may still contain another view.
                    initializeDepth = cam.ClearFlags == CameraClearFlags.Nothing;
                }
                cameraTarget = cameraTarget with { Depth = (RenderTextureNative)referenceDepth.NativeOrThrow };
            }
            Bind(device, cameraTarget);
            var pixelViewport = windowed ? new Rect(0f, 0f, window.Width, window.Height) : cam.PixelRect;
            device.SetViewport(pixelViewport);
            if (initializeDepth) device.Clear(false, true, Color.clear, 1f);
            var constants = Constants(cam);
            if (windowed)
            {
                // The camera's rect of the whole capture, placed in the window; its constants as
                // a screen the capture's size would give them.
                var logical = cam.TargetSize;
                var rect = cam.PixelRect;
                float sx = window.VirtualWidth / logical.x, sy = window.VirtualHeight / logical.y;
                var clip = window.Clip(rect.x * sx, rect.y * sy, rect.width * sx, rect.height * sy);
                constants = constants with { Projection = clip * constants.Projection, TargetSize = new Vector2(window.VirtualWidth, window.VirtualHeight) };
            }
            var tile = activeTile;
            activeTile = windowed && window.Tiled ? window.Tile : default;
            try
            {
                RenderCameraPasses(camera, cam, device, draws, effects, source, cameraTarget, pixelViewport, constants, departuresAtCull,
                    photoStack);
            }
            finally
            {
                activeTile = tile;
            }
        }

        static bool SeparatingSky => AsyncCamera.WhiteBackdrop || AsyncCamera.GuardDarkBackdrop ||
            AsyncCamera.CapturingAtlas;

        static bool SkyPlane(MeshNative mesh) => mesh.Name is
            "StarsPlane" or "LargeImpactorDefeatedPlane" or "NorthernLightsPlane";

        internal static bool VisibleInColonySky(MeshNative mesh, bool orbital) =>
            orbital || SkyPlane(mesh) ||
            ((capturingLiveStack || AsyncCamera.OverlayActive) && mesh.Name is "MultipleRenderTarget" or "CameraReferenceTexture");

        /// A camera's target is one of the screen-sized render textures a capture renders in its
        /// window.
        static bool IsWindowTarget(CameraNative cam)
        {
            if (cam.TargetTexture) return ((RenderTextureNative)cam.TargetTexture.NativeOrThrow).CaptureLogicalSize != default;
            return cam.TargetColorBuffers is { Length: > 0 }
                && ObjectTable.FindByInstanceId(cam.TargetColorBuffers[0].m_RenderTextureInstanceID)?.NativeRecord is RenderTextureNative { CaptureLogicalSize.x: > 0 };
        }

        static void RenderCameraPasses(Camera camera, CameraNative cam, RenderDevice device, List<DrawItem> draws,
            List<(MonoBehaviour Behaviour, Action<MonoBehaviour, RenderTexture, RenderTexture> Effect)> effects,
            RenderTexture source, RenderTargetBinding cameraTarget, Rect pixelViewport, CameraConstants constants, long departuresAtCull,
            bool borrowedSource)
        {
            device.SetCamera(constants);
            // Camera-event command buffers may retarget or change matrices; the camera's own
            // passes continue on its target with its matrices afterwards, as in Unity.
            void Event(CameraEvent evt)
            {
                if (!Execute(camera, cam, evt)) return;
                Bind(device, cameraTarget);
                device.SetViewport(pixelViewport);
                device.SetCamera(constants);
            }
            GLState.BeginCamera(cam, constants.Projection);

            switch (cam.ClearFlags)
            {
                case CameraClearFlags.Skybox:
                case CameraClearFlags.SolidColor:
                    // No skybox material is set in this project's RenderSettings: the background
                    // color fills the target, as Unity does in that case.
                    device.Clear(true, true, cam.BackgroundColor, 1f);
                    break;
                case CameraClearFlags.Depth:
                    device.Clear(false, true, cam.BackgroundColor, 1f);
                    break;
            }

            if (SeparatingSky &&
                draws.RemoveAll(static draw => draw.Queued && SkyPlane(draw.Mesh)) != 0)
                device.Clear(true, false, AsyncCamera.WhiteBackdrop ? Color.white :
                    AsyncCamera.OverlayActive && AsyncCamera.GuardDarkBackdrop ? Color.clear : Color.black, 1f);
            VideoPlanes.Draw(camera, cam, nearPlane: false);
            Event(CameraEvent.BeforeForwardOpaque);
            // The draws split into the two queues in one pass, each in the draws' order; each
            // queue leaves out departed renderers' draws when it is drawn.
            var (opaqueDraws, transparentDraws) = SplitQueues(draws);
            DrawQueue(device, opaqueDraws, opaque: true, departed: candidateDepartures != departuresAtCull);
            Event(CameraEvent.AfterForwardOpaque);
            Event(CameraEvent.BeforeSkybox);
            Event(CameraEvent.AfterSkybox);
            Event(CameraEvent.BeforeImageEffectsOpaque);
            Event(CameraEvent.AfterImageEffectsOpaque);
            Event(CameraEvent.BeforeForwardAlpha);
            DrawQueue(device, transparentDraws, opaque: false, departed: candidateDepartures != departuresAtCull);
            if (ReferenceEquals(camera, lateCamera) && cam.ClearFlags == CameraClearFlags.Depth &&
                source is null && (opaqueDraws.Count != 0 || transparentDraws.Count != 0))
                DrawLateReference(device, AsyncCamera.WhiteLayer, cameraTarget, pixelViewport, opaqueDraws, transparentDraws);
            Event(CameraEvent.AfterForwardAlpha);
            VideoPlanes.Draw(camera, cam, nearPlane: true);

            // In onPostRender the camera's target is the active one (measured in the original,
            // UnityProbe's apigaps "rt"); it is bound already, so only the field changes.
            RenderTexture.SetActiveBound(source ?? cam.TargetTexture);
            RenderSplit.Enter(RenderSplit.Part.CameraCallbacks);
            // ONI's final world camera draws navigation, ranges and placement tools here.
            // Its callbacks can consume a path or run a whole navigation query. The ordinary
            // camera owns that work; a photograph of the sky or terrain must never trigger it.
            PostRender(camera, cam, cameraTarget);
            RenderSplit.Exit();

            if (effects.Count > 0 && source) ImageEffects(camera, cam, effects, source, borrowedSource);
            else if (borrowedSource) Graphics.Blit(source, cam.TargetTexture);
            Execute(camera, cam, CameraEvent.AfterEverything);
        }

        // The live camera stack also paints world UI after the photographed cameras.
        // Both colors used to measure sky transmission must include the same labels
        // and bars. Reuse the live sorted draws, including their alpha and stencil masks.
        static void DrawLateReference(RenderDevice device, RenderTexture reference, in RenderTargetBinding live,
            Rect viewport, List<DrawItem> opaque, List<DrawItem> transparent)
        {
            var depth = RenderTexture.GetTemporary(reference.width, reference.height, 24, RenderTextureFormat.Depth);
            try
            {
                Bind(device, RenderTargetBinding.Of((RenderTextureNative)reference.NativeOrThrow) with { Depth = (RenderTextureNative)depth.NativeOrThrow });
                device.SetViewport(viewport);
                device.Clear(false, true, Color.clear, 1f);
                if (opaque.Count != 0) DrawQueue(device, opaque);
                if (transparent.Count != 0) DrawQueue(device, transparent);
            }
            finally
            {
                Bind(device, live);
                device.SetViewport(viewport);
                RenderTexture.ReleaseTemporary(depth);
            }
        }

        // The foreground reference has exactly the live viewport, material and geometry.
        // Repeating only its draw commands preserves transparency without another full-screen
        // layer. Explicit offscreen draws and nested cameras still own their own targets.
        internal readonly record struct AnnotationPass(Camera Owner, RenderTexture LogicalTarget,
            RenderTargetBinding Live, RenderTexture Reference)
        {
            public bool IsCurrent => Owner is not null && annotationTargetBound && ReferenceEquals(Owner, Current) &&
                ReferenceEquals(LogicalTarget, RenderTexture.active);

            // A null color texture is valid for a camera that renders straight to the
            // device's back buffer. Image-effect cameras supply an explicit texture.
            public bool TryGetColorSource(out RenderTextureNative texture)
            {
                texture = Live.Colors is { Length: 1 } colors ? colors[0] : null;
                return texture != null || (Live.Colors == null && Live.Camera);
            }

            // Only a draw submitted to the primary viewport can make the live image unsuitable
            // for a persistent terrain photograph, even where no sky separation is needed.
            public RenderTexture RecordDraw(out bool first)
            {
                first = false;
                if (!IsCurrent) return null;
                first = !WorldAnnotationsDrawn;
                WorldAnnotationsDrawn = true;
                return Reference;
            }
        }
        static AnnotationPass annotationPass;
        static bool annotationTargetBound;
        internal static bool WorldAnnotationsDrawn { get; private set; }
        internal static ref readonly AnnotationPass WorldAnnotationPass => ref annotationPass;

        static void PostRender(Camera camera, CameraNative cam, in RenderTargetBinding target)
        {
            if (ReferenceEquals(camera, AsyncCamera.WorldCamera))
            {
                if (InColonyCapture) return;
                if (AsyncCamera.Open && screenOverride == null && !cam.TargetTexture && cam.TargetColorBuffers == null)
                {
                    var previous = annotationPass;
                    bool bound = annotationTargetBound;
                    annotationPass = new(camera, RenderTexture.active, target,
                        AsyncCamera.SeparateWorld ? AsyncCamera.WhiteLayer : null);
                    annotationTargetBound = true;
                    try { InvokePostRender(camera, cam); }
                    finally { annotationPass = previous; annotationTargetBound = bound; }
                    return;
                }
            }
            InvokePostRender(camera, cam);
        }

        static void InvokePostRender(Camera camera, CameraNative cam)
        {
            SendToEnabled(cam.GameObject, s => s.OnPostRender);
            Camera.onPostRender?.Invoke(camera);
        }

        // The OnRenderImage chain; Lifecycle.Invoke passes each effect its textures, so no
        // closure is allocated per effect.
        static void ImageEffects(Camera camera, CameraNative cam, List<(MonoBehaviour Behaviour, Action<MonoBehaviour, RenderTexture, RenderTexture> Effect)> effects, RenderTexture source, bool borrowedSource)
        {
            RenderSplit.Enter(RenderSplit.Part.ImageEffects);
            ImageEffectsCore(camera, cam, effects, source, borrowedSource);
            RenderSplit.Exit();
        }

        static void ImageEffectsCore(Camera camera, CameraNative cam, List<(MonoBehaviour Behaviour, Action<MonoBehaviour, RenderTexture, RenderTexture> Effect)> effects, RenderTexture source, bool borrowedSource)
        {
            Execute(camera, cam, CameraEvent.BeforeImageEffects);
            // To the screen: the cameras' screen texture where the device draws cameras there.
            var finalTarget = cam.TargetTexture ? cam.TargetTexture : cam.TargetColorBuffers == null ? CameraScreen() : null;
            for (int i = 0; i < effects.Count; i++)
            {
                bool last = i == effects.Count - 1;
                var destination = last ? finalTarget : RenderTexture.GetTemporary(source.width, source.height, 0, source.format);
                RenderTexture.active = destination;
                Lifecycle.Invoke(effects[i].Effect, effects[i].Behaviour, source, destination);
                if (!borrowedSource) RenderTexture.ReleaseTemporary(source);
                borrowedSource = false;
                source = destination;
            }
            Execute(camera, cam, CameraEvent.AfterImageEffects);
        }

        static RenderTargetBinding CameraTarget(CameraNative cam)
        {
            if (cam.TargetColorBuffers != null)
            {
                var colors = new RenderTextureNative[cam.TargetColorBuffers.Length];
                for (int i = 0; i < colors.Length; i++) colors[i] = ObjectTable.FindByInstanceId(cam.TargetColorBuffers[i].m_RenderTextureInstanceID)?.NativeRecord as RenderTextureNative;
                var depth = ObjectTable.FindByInstanceId(cam.TargetDepthBuffer.m_RenderTextureInstanceID)?.NativeRecord as RenderTextureNative;
                return new RenderTargetBinding(colors, depth, 0);
            }
            if (cam.TargetTexture) return RenderTargetBinding.Of((RenderTextureNative)cam.TargetTexture.NativeOrThrow);
            if (screenOverride != null) return ScreenBinding;
            return CameraScreen() is { } screen ? RenderTargetBinding.Of((RenderTextureNative)screen.NativeOrThrow) : RenderTargetBinding.CameraBackBuffer;
        }

        /// The render texture cameras drawing to the screen draw into, on a device that asks
        /// for it (RenderDevice.CameraPassesOffscreen); null otherwise, and during a capture
        /// (which has its own target). The original on Direct3D 11 does this: in its recorded
        /// colony and overlay frames (d3d11-captures.md, j0008168) the overlay camera's last
        /// image effect (ClusterCoverPostFX) and the overlayNoDepth camera's draws after it
        /// (Klei/StatusItem, Klei/BatchedAnimationPstTemperature) go to one screen-sized
        /// R8G8B8A8 render texture, rasterized as render textures are (FrontCounterClockwise 1),
        /// and only the UI goes to the screen's surface. A screen-sized texture, depth 24, the
        /// back buffer's format; made again when the screen's size changes. Drawn into the back
        /// buffer before the overlay canvases (HandOverCameraScreen).
        static RenderTexture CameraScreen()
        {
            if (screenOverride != null || !GraphicsDevice.Current.CameraPassesOffscreen) return null;
            var size = ScreenPixelSize;
            int w = Math.Max(1, (int)size.x), h = Math.Max(1, (int)size.y);
            if (cameraScreen && (cameraScreen.width != w || cameraScreen.height != h))
            {
                cameraScreen.Release();
                UnityEngine.Object.Destroy(cameraScreen);
                cameraScreen = null;
            }
            if (!cameraScreen) cameraScreen = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { name = "CameraScreen" };
            cameraScreenDrawn = true;
            return cameraScreen;
        }

        static RenderTexture cameraScreen;
        static bool cameraScreenDrawn;

        /// The cameras' screen texture drawn into the back buffer (Graphics.Blit), once cameras
        /// drew into it this frame.
        static void HandOverCameraScreen()
        {
            // Not inside a capture (its target is the screen then) nor inside a camera's own
            // rendering (the screen is the camera screen itself): the outer frame hands it over.
            if (!cameraScreenDrawn || screenOverride != null || camerasRendering > 0) return;
            cameraScreenDrawn = false;
            if (cameraScreen) Graphics.Blit(cameraScreen, (RenderTexture)null);
        }

        /// Binds a target, creating render textures on first use.
        internal static void Bind(RenderDevice device, in RenderTargetBinding target)
        {
            if (annotationPass.Owner is not null)
            {
                ref readonly var primary = ref annotationPass;
                annotationTargetBound = target == primary.Live ||
                    (target.Colors is { Length: 1 } dst && primary.Live.Colors is { Length: 1 } src &&
                     ReferenceEquals(dst[0], src[0]) && ReferenceEquals(target.Depth, primary.Live.Depth) &&
                     target.MipLevel == primary.Live.MipLevel);
            }
            if (target.Colors != null)
                foreach (var t in target.Colors)
                    if (t != null) t.Created = true;
            if (target.Depth != null) target.Depth.Created = true;
            device.SetRenderTarget(target);
        }

        static CameraConstants Constants(CameraNative cam)
            => new(cam.WorldToCamera, cam.Projection, Hierarchy.Position(cam.GameObject.Transform), cam.Near, cam.Far, cam.Orthographic, cam.TargetSize);

        /// Runs the camera's command buffers for an event; true when any ran.
        static bool Execute(Camera camera, CameraNative cam, CameraEvent evt)
        {
            if (!cam.CommandBuffers.TryGetValue(evt, out var list) || list.Count == 0) return false;
            RenderSplit.Enter(RenderSplit.Part.CommandBuffers);
            foreach (var buffer in list.ToArray()) CommandExecution.Run(buffer, camera);
            RenderSplit.Exit();
            return true;
        }

        // ----- Culling and draw lists -----

        /// The draws the last camera's culling collected (ONI_RENDER_TIMING).
        static int lastCullDraws;

        static List<DrawItem> Cull(Camera camera, CameraNative cam)
        {
            RenderSplit.Enter(RenderSplit.Part.CullRenderers);
            var draws = NewDrawList();
            var frustum = new Frustum(cam.CullingOverride ?? cam.Projection * cam.WorldToCamera);
            // A renderer's draws go by when it became a candidate; then the queued meshes and
            // the other draws, in submission order.
            long sequence = 1L << 62;
            // Renderers that OnBecameVisible enables or creates are drawn from the next render
            // on, and those it disables are not drawn in this one (measured: UnityProbe
            // renderercull): the pass covers the candidates it started with.
            // The culling mask's layers only, in ascending order (the lowest set bit each time).
            uint mask = AsyncCamera.CapturingSky ? 0u : (uint)cam.CullingMask;
            Span<int> counts = stackalloc int[32];
            for (uint bits = mask; bits != 0; bits &= bits - 1)
            {
                int layer = System.Numerics.BitOperations.TrailingZeroCount(bits);
                Compact(candidates[layer]);
                counts[layer] = candidates[layer].Items.Count;
            }
            culling++;
            long visits = 0, kept = 0, made = 0;
            bool cache = CullCache.Enabled, verify = CullCache.Verifying;
            bool reportVisibility = !InColonyCapture;
            try
            {
                for (uint bits = mask; bits != 0; bits &= bits - 1)
                {
                    int layer = System.Numerics.BitOperations.TrailingZeroCount(bits);
                    var list = candidates[layer];
                    var items = list.Items;
                    // Reloaded after a renderer's draws are collected: scripts (OnBecameVisible)
                    // may add candidates, which can grow the arrays.
                    var boundsOf = list.Bounds;
                    var states = list.States;
                    for (int c = 0; c < counts[layer]; c++)
                    {
                        var r = items[c];
                        if (r is null) continue;
                        visits++;
                        Bounds bounds;
                        // Kept bounds are tested first, the renderer looked at only when they
                        // are in view: both tests read nothing they change, so their order does
                        // not matter.
                        if (cache && states[c] == Kept && !verify)
                        {
                            kept++;
                            bounds = boundsOf[c];
                            if (!frustum.Intersects(bounds)) continue;
                            if (r.Destroyed || !r.Enabled || !r.GameObject.ActiveInHierarchy) continue;
                        }
                        else
                        {
                            if (r.Destroyed || !r.Enabled || !r.GameObject.ActiveInHierarchy) continue;
                            if (!cache) bounds = r.WorldBounds;
                            else if (states[c] == Kept)
                            {
                                kept++;
                                bounds = r.WorldBounds;
                                CullCache.Verify(r, boundsOf[c], bounds);
                            }
                            else
                            {
                                made++;
                                bounds = r.CullBounds(out bool keep);
                                boundsOf[c] = bounds;
                                states[c] = keep ? Kept : Volatile;
                                if (verify) CullCache.Verify(r, bounds, r.WorldBounds);
                            }
                            if (!frustum.Intersects(bounds)) continue;
                        }
                        int before = draws.Count;
                        RendererDraws.Collect(r, camera, draws, bounds);
                        boundsOf = list.Bounds;
                        states = list.States;
                        if (draws.Count == before) continue;
                        if (reportVisibility) MarkVisible(r);
                        boundsOf = list.Bounds;
                        states = list.States;
                        for (int i = before; i < draws.Count; i++) draws[i].Sequence = (r.CandidateStamp << 16) + (i - before);
                    }
                }
            }
            finally
            {
                culling--;
                CullVisits += visits;
                CullCache.Kept += kept;
                CullCache.Made += made;
            }
            // Cameras rendered by scripts after the frame's pass also draw the frame's meshes
            // (captures have already put them back in the queue).
            bool afterFrame = !inFrameRender && screenOverride == null;
            RenderSplit.Exit();
            RenderSplit.Enter(RenderSplit.Part.CullQueued);
            int beforeQueued = draws.Count;
            // Each list in turn: through IEnumerable (Concat, or the conditional's type) the
            // enumerators were boxed for every camera. Read in place, by index: the loop runs
            // no script, so neither list changes under it, and a foreach copied each queued
            // mesh (about 110 bytes) out of the list.
            for (int list = afterFrame ? 0 : 1; list < 2; list++)
            {
                if ((cam.CullingMask & (list == 0 ? frameQueuedLayers : queuedLayers)) == 0) continue;
                var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list == 0 ? frameQueued : queued);
                for (int k = 0; k < span.Length; k++)
                {
                    ref readonly var q = ref span[k];
                    if (q.Camera && !ReferenceEquals(q.Camera, camera)) continue;
                    if ((cam.CullingMask & (1 << q.Layer)) == 0 || !q.Mesh || !q.Material) continue;
                    var mesh = (MeshNative)q.Mesh.NativeOrThrow;
                    if (AsyncCamera.CapturingSky)
                    {
                        if (!VisibleInColonySky(mesh, q.OrbitalBackdrop)) continue;
                    }
                    else if (q.OrbitalBackdrop && SeparatingSky) continue;
                    var bounds = mesh.QueuedWorldBounds(q.Matrix);
                    if (!frustum.Intersects(bounds)) continue;
                    if (q.HasCullBounds && !frustum.Intersects(q.CullBounds))
                    {
                        RenderSplit.QueuedCulledByBounds++;
                        continue;
                    }
                    var item = NewDrawItem();
                    item.Mesh = mesh;
                    item.SubMesh = Math.Clamp(q.SubMesh, 0, Math.Max(0, mesh.SubMeshes.Count - 1));
                    item.ObjectToWorld = q.Matrix;
                    item.Material = q.Material;
                    item.Properties = q.Properties;
                    item.Queue = q.Material.renderQueue;
                    item.WorldBounds = bounds;
                    item.Sequence = sequence++;
                    item.Queued = true;
                    draws.Add(item);
                }
            }
            int collected = draws.Count;
            RenderSplit.QueuedSeen += (afterFrame ? frameQueued.Count : 0) + queued.Count;
            RenderSplit.QueuedDrawn += collected - beforeQueued;
            RenderSplit.Exit();
            RenderSplit.Enter(RenderSplit.Part.CullCanvas);
            if (!AsyncCamera.CapturingSky) CollectDraws?.Invoke(camera, cam, draws);
            for (int i = collected; i < draws.Count; i++) draws[i].Sequence = sequence++;
            RenderSplit.Exit();
            RenderSplit.Enter(RenderSplit.Part.CullDistances);

            var position = Hierarchy.Position(cam.GameObject.Transform);
            var forward = cam.GameObject.Transform.WorldRotation * Vector3.forward;
            var mode = cam.TransparencySortMode == TransparencySortMode.Default
                ? (cam.Orthographic ? TransparencySortMode.Orthographic : TransparencySortMode.Perspective)
                : cam.TransparencySortMode;
            foreach (var d in draws)
            {
                var center = d.WorldBounds.center;
                d.Distance = mode switch
                {
                    TransparencySortMode.Orthographic => Vector3.Dot(center - position, forward),
                    TransparencySortMode.CustomAxis => Vector3.Dot(center, cam.TransparencySortAxis),
                    _ => (center - position).sqrMagnitude,
                };
            }
            RenderSplit.Exit();
            return draws;
        }

        static void MarkVisible(RendererNative r)
        {
            if (!visibleThisFrame.Add(r)) return;
            if (r.IsVisible) return;
            r.IsVisible = true;
            SendToRendererObject(r, s => s.OnBecameVisible);
        }

        /// Opaque (queue ≤ 2500): queue, then sorting layer/order, then front to back.
        /// Transparent: sorting layer/order, queue, then back to front. Ties keep submission order,
        /// except between two Graphics.DrawMesh draws, which go by their materials' instance IDs,
        /// ascending (the material made last first, under the others), whatever order they were
        /// submitted in (measured: UnityProbe draworder, as KAnimBatchManager draws batches whose
        /// z offsets fall within a float step of each other at the camera's distance).
        static void DrawQueue(RenderDevice device, List<DrawItem> list, bool opaque, bool departed)
        {
            RenderSplit.Enter(RenderSplit.Part.QueueSort);
            // A renderer disabled, deactivated or destroyed after culling (from OnPreRender,
            // say) is not drawn (measured: UnityProbe renderercull). Looked at only when a
            // renderer has left the candidates since: reading each draw's renderer costs a
            // cache miss a draw. Removed in place, the others keeping their order.
            if (departed) list.RemoveAll(Departed);
            list.Sort(opaque ? OpaqueOrder : TransparentOrder);
            RenderSplit.SortedDraws += list.Count;
            RenderSplit.Exit();
            DrawQueue(device, list);
        }

        static readonly Predicate<DrawItem> Departed = d => d.Renderer is { CandidateSlot: < 0 };

        /// The opaque (queue ≤ 2500) and the transparent draws, each list in the draws' order.
        static (List<DrawItem> Opaque, List<DrawItem> Transparent) SplitQueues(List<DrawItem> all)
        {
            RenderSplit.Enter(RenderSplit.Part.QueueSort);
            var opaque = NewDrawList();
            var transparent = NewDrawList();
            foreach (var d in all) (d.Queue <= 2500 ? opaque : transparent).Add(d);
            RenderSplit.Exit();
            return (opaque, transparent);
        }

        static readonly Comparison<DrawItem> OpaqueOrder = (a, b) =>
        {
            int c;
            if ((c = a.Queue.CompareTo(b.Queue)) != 0) return c;
            if ((c = a.SortingLayerValue.CompareTo(b.SortingLayerValue)) != 0) return c;
            if ((c = a.SortingOrder.CompareTo(b.SortingOrder)) != 0) return c;
            if ((c = a.Distance.CompareTo(b.Distance)) != 0) return c;
            return a.Sequence.CompareTo(b.Sequence);
        };

        static readonly Comparison<DrawItem> TransparentOrder = (a, b) =>
        {
            int c;
            if ((c = a.SortingLayerValue.CompareTo(b.SortingLayerValue)) != 0) return c;
            if ((c = a.SortingOrder.CompareTo(b.SortingOrder)) != 0) return c;
            if ((c = a.Queue.CompareTo(b.Queue)) != 0) return c;
            if ((c = b.Distance.CompareTo(a.Distance)) != 0) return c;
            if (a.Queued && b.Queued && (c = a.Material.GetInstanceID().CompareTo(b.Material.GetInstanceID())) != 0) return c;
            return a.Sequence.CompareTo(b.Sequence);
        };
    }

    /// The draws each renderer class submits.
    internal static class RendererDraws
    {
        static readonly int MainTex = ShaderPropertyIds.Get("_MainTex");
        static readonly int AlphaTex = ShaderPropertyIds.Get("_AlphaTex");
        static readonly int EnableExternalAlpha = ShaderPropertyIds.Get("_EnableExternalAlpha");
        static readonly int RendererColor = ShaderPropertyIds.Get("_RendererColor");
        static readonly int Flip = ShaderPropertyIds.Get("_Flip");

        /// Per-renderer geometry for renderer classes outside this file (particles…).
        public static Func<RendererNative, Camera, List<DrawItem>, bool> External;

        public static void Collect(RendererNative r, Camera camera, List<DrawItem> draws)
        {
            if (r is MeshRendererNative m) CollectMesh(m, draws, m.WorldBounds);
            else Collect(r, camera, draws, default);
        }

        /// `bounds`: its WorldBounds as culled, which a mesh renderer's draws take.
        public static void Collect(RendererNative r, Camera camera, List<DrawItem> draws, in Bounds bounds)
        {
            switch (r)
            {
                case MeshRendererNative m:
                    CollectMesh(m, draws, bounds);
                    break;
                case SpriteRendererNative s:
                    CollectSprite(s, draws);
                    break;
                case Particles.ParticleSystemRendererNative p:
                    CollectParticles(p, camera, draws);
                    break;
                case LineRendererNative l:
                    CollectLine(l, camera, draws);
                    break;
                default:
                    External?.Invoke(r, camera, draws);
                    break;
            }
        }

        static DrawItem Item(RendererNative r, MeshNative mesh, int subMesh, Material material, PropertySheet properties)
            => Item(r, mesh, subMesh, material, properties, r.WorldBounds);

        static DrawItem Item(RendererNative r, MeshNative mesh, int subMesh, Material material, PropertySheet properties, in Bounds worldBounds)
        {
            var d = FrameRenderer.NewDrawItem();
            d.Renderer = r;
            d.Mesh = mesh;
            d.SubMesh = subMesh;
            d.ObjectToWorld = r.GameObject.Transform.LocalToWorld;
            d.Material = material;
            d.Properties = properties;
            d.Queue = material.renderQueue;
            d.SortingLayerValue = SortingLayers.ValueOf(r.SortingLayerId);
            d.SortingOrder = r.SortingOrder;
            d.WorldBounds = worldBounds;
            return d;
        }


        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RendererNative, MeshNative> particleMeshes = new();

        /// The particles built for this camera (world space): submesh i with material i.
        static void CollectParticles(Particles.ParticleSystemRendererNative r, Camera camera, List<DrawItem> draws)
        {
            var mesh = particleMeshes.GetValue(r, _ => new MeshNative { KeepsSpares = true });
            if (!r.BuildGeometry(camera, mesh, out var objectToWorld)) return;
            for (int i = 0; i < mesh.SubMeshes.Count && i < r.Materials.Length; i++)
            {
                var material = r.Materials[i];
                if (!material || mesh.SubMeshes[i].Indices.Length == 0) continue;
                var item = Item(r, mesh, i, material, r.PropertyBlock);
                item.ObjectToWorld = objectToWorld;
                draws.Add(item);
            }
        }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RendererNative, MeshNative> lineMeshes = new();

        /// The line's strip built for this camera (world space), drawn with each material.
        static void CollectLine(LineRendererNative r, Camera camera, List<DrawItem> draws)
        {
            var mesh = lineMeshes.GetValue(r, _ => new MeshNative());
            var view = camera.transform.TransformNative;
            var rotation = view.WorldRotation;
            if (!r.BuildGeometry(Hierarchy.Position(view), rotation * Vector3.forward, rotation * Vector3.right, rotation * Vector3.up, !camera.orthographic, mesh)) return;
            foreach (var material in r.Materials)
            {
                if (!material) continue;
                var item = Item(r, mesh, 0, material, r.PropertyBlock);
                item.ObjectToWorld = Matrix4x4.identity;
                draws.Add(item);
            }
        }

        /// Material i draws submesh i; extra materials draw the last submesh again. Without a
        /// MeshFilter the renderer draws its TextMesh's text.
        static void CollectMesh(MeshRendererNative r, List<DrawItem> draws, in Bounds bounds)
        {
            Mesh mesh = null;
            foreach (var c in r.GameObject.Components)
                if (c is MeshFilter f && f.EngineState is MeshFilterNative fn) { mesh = fn.Mesh; break; }
            var m = mesh ? (MeshNative)mesh.NativeOrThrow : MeshRendererNative.TextMesh(r.GameObject)?.Geometry();
            if (m == null) return;
            int subMeshes = m.SubMeshes.Count;
            for (int i = 0; i < r.Materials.Length; i++)
            {
                var material = r.Materials[i];
                if (!material || subMeshes == 0) continue;
                var item = Item(r, m, Math.Min(i, subMeshes - 1), material, r.PropertyBlock, bounds);
                item.Mirrored = DrawItem.Mirrors(item.ObjectToWorld);
                draws.Add(item);
            }
        }

        /// The sprite's mesh with the renderer color baked into vertex colors and flips into
        /// positions; _RendererColor and _Flip are neutral so shaders using either path agree.
        static void CollectSprite(SpriteRendererNative r, List<DrawItem> draws)
        {
            var sprite = r.Sprite;
            if (!sprite || r.Materials.Length == 0) return;
            var s = (SpriteNative)sprite.NativeOrThrow;
            var render = s.Render;
            if (!render.Texture) return;
            var mesh = r.GeometryMesh(s);
            // The sheet is this frame's draws' only (PropertySheet.RentForFrame).
            var props = PropertySheet.RentForFrame();
            if (r.PropertyBlock != null) props.CopyFrom(r.PropertyBlock);
            props.SetTexture(MainTex, render.Texture);
            if (render.AlphaTexture)
            {
                props.SetTexture(AlphaTex, render.AlphaTexture);
                props.SetFloat(EnableExternalAlpha, 1f);
            }
            props.SetVector(RendererColor, Vector4.one);
            props.SetVector(Flip, new Vector4(1f, 1f, 0f, 0f));
            foreach (var material in r.Materials)
            {
                if (!material) continue;
                var item = Item(r, mesh, 0, material, props);
                item.MaskInteraction = r.MaskInteraction;
                draws.Add(item);
            }
        }
    }
}
