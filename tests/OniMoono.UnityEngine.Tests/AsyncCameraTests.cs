using System;
using System.Threading.Tasks;
using OniMoono.Desktop.Vulkan;
using OniMoono.Engine.Rendering;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Xunit;
using Area = OniMoono.Engine.Rendering.AsyncCamera.Area;

namespace OniMoono.Tests
{
    public class AsyncCameraTests
    {
        // Its tests make GameObjects: the engine's main thread is this test's (xunit runs tests
        // on pool threads, and another class, TexelReadPumpTests, sets it to its own).
        public AsyncCameraTests() => OniMoono.Engine.Threads.SetMainThread();

        [Fact]
        public void StationaryDragCarriesTheCurrentWorldLimitsToThePresenter()
        {
            var motion = new AsyncCameraMotion();
            var limits = new Area(100, 200, 80, 60);
            var scene = new AsyncCamera.Scene(1, 1, 0, limits, new(110, 210, 8), 1.5f,
                Panning: true, PanLimits: limits);
            motion.Sample(1, 1, scene, 1);
            Assert.Equal(limits, motion.Path.Limits);
            Assert.Equal(scene.Aspect, motion.Path.Aspect);

            // Free camera can be toggled while the button and position stay unchanged.
            motion.Sample(1, 2, scene with { PanLimits = default }, 2);
            Assert.False(motion.Path.Limits.Valid);
            motion.Sample(1, 3, scene, 3);
            Assert.Equal(limits, motion.Path.Limits);
        }

        [Fact]
        public void ForegroundCoverageKeepsBuildingsOpaqueAndTransmitsSkyAtTheBiomeEdge()
        {
            // The first sample is unobstructed sky. The next is opaque construction.
            // At the last pixel half the light passes through to the sky.
            byte[] dark = [20, 30, 40, 255, 91, 62, 33, 255, 60, 75, 90, 255];
            byte[] light = [220, 230, 240, 255, 91, 62, 33, 255, 160, 175, 190, 255];
            var atlas = AsyncCamera.BuildOverview(dark, light, 3, 1, new(0, 0, 3, 1));
            Assert.Equal(new byte[] { 0, 0, 0, 0, 91, 62, 33, 255, 50, 60, 70, 128 }, atlas.Pixels);
        }

        [Fact]
        public void UndergroundDifferencesDoNotMoveTheSpaceBiomeOrChangeCoverage()
        {
            // A weak change near the bottom, then uncovered sky in the top row.
            byte[] light = new byte[40];
            light[4] = light[5] = light[6] = 4;
            light[36] = light[37] = light[38] = 255;
            var bounds = new Area(10, 100, 10, 100);
            var fallback = AsyncCamera.BuildOverview(new byte[40], light, 1, 10, bounds);
            var known = AsyncCamera.BuildOverview(new byte[40], light, 1, 10, bounds, 180);
            Assert.Equal(106f, fallback.SkyBottom);
            Assert.Equal(176f, known.SkyBottom);
            Assert.Equal(fallback.Pixels, known.Pixels);

            // An unexpected opening below the biome must still draw the sky.
            light[16] = light[17] = light[18] = 255;
            Assert.Equal(136f, AsyncCamera.BuildOverview(new byte[40], light, 1, 10, bounds, 180).SkyBottom);
            // Even a completely roofed biome may reopen after the photograph.
            Assert.Equal(176f, AsyncCamera.BuildOverview(new byte[40], new byte[40], 1, 10, bounds, 180).SkyBottom);
        }

        [Fact]
        public void AColorOnlyChangeInTheOverviewDoesNotRevealTheSky()
        {
            byte[] dark = [0, 0, 0, 255, 20, 40, 80, 255];
            byte[] light = [255, 255, 255, 255, 180, 40, 80, 255];
            var atlas = AsyncCamera.BuildOverview(dark, light, 2, 1, new(0, 0, 2, 1));
            Assert.Equal(new byte[] { 0, 0, 0, 0, 20, 40, 80, 255 }, atlas.Pixels);
        }

        [Fact]
        public void AShortDragReleaseStartsAtTheDisplayedGripAndThenFollowsTheConfirmedCamera()
        {
            var motion = new AsyncCameraMotion();
            var scene = new AsyncCamera.Scene(2, 1, 0, default, new(40, 40, 10), 1);
            var previous = AsyncCamera.NativeView;
            try
            {
                AsyncCamera.NativeView = () => (7, new(32, 30, 20, 20), default);
                motion.Sample(7, 1, scene, 1);
                scene = scene with { Camera = new(43, 40, 10), ReleaseSequence = 1 };
                Assert.Equal(42f, motion.Sample(7, 2, scene, 1.04).X);
                Assert.Equal(42.5f, motion.Sample(7, 2, scene, 1.06).X, 4);
                Assert.Equal(scene.Camera, motion.Sample(7, 2, scene, 1.081));
                // Follow-target and cinema updates publish no keyboard drive, even if a
                // direction is held. Only their observed camera movement is reproduced.
                scene = scene with { Camera = new(46, 40, 10), PanX = 1 };
                motion.Sample(7, 3, scene, 1.09);
                Assert.Equal(scene.Camera, motion.Sample(7, 3, scene, 2));
                Assert.False(motion.Moving);
            }
            finally { AsyncCamera.NativeView = previous; }
        }

        [Theory]
        [InlineData(250, 150, 10, 2, 215, 131, 285, 169)]
        [InlineData(250, 300, 10, 2, 215, 281, 285, 300)]
        [InlineData(90, 350, 2, 1, 100, 300, 100, 300)]
        [InlineData(250, 150, 1000, 2, 100, 50, 400, 300)]
        public void GuardGeometryCoversOnlyItsIntersectionWithTheWorld(int x, int y, int size, int aspect,
            int left, int bottom, int right, int top)
        {
            Assert.Equal((left, bottom, right, top),
                OniMoono.GameTweaks.AsyncCameraCells.ClipGuard(x, y, size, aspect, 100, 50, 300, 250, AsyncCamera.FullGuardScale));
        }

        [Theory]
        [InlineData(192, 116, 244, 147, 194, 118, 242, 145)]
        [InlineData(100, 50, 244, 147, 100, 50, 242, 145)]
        [InlineData(192, 116, 400, 300, 194, 118, 399, 299)]
        [InlineData(100, 50, 400, 300, 100, 50, 399, 299)]
        public void ObjectHighlightsCoverVisibleCellsWithinTheTileSubmission(int left, int bottom, int right, int top,
            int x0, int y0, int x1, int y1)
        {
            Assert.Equal((x0, y0, x1, y1),
                OniMoono.GameTweaks.AsyncCameraCells.HighlightCells((left, bottom, right, top), 100, 50, 300, 250));
        }

        [Theory]
        [InlineData(100, 67, 100, 72)]
        [InlineData(400, 150, 400, 190)]
        [InlineData(125, 50, 155, 50)]
        [InlineData(125, 300, 155, 300)]
        public void AnOffWorldPhotographDoesNotExtendTheObjectSearch(int left, int bottom, int right, int top)
        {
            var cells = OniMoono.GameTweaks.AsyncCameraCells.HighlightCells((left, bottom, right, top), 100, 50, 300, 250);
            Assert.True(cells.Left > cells.Right || cells.Bottom > cells.Top);
        }

        [Theory]
        [InlineData(0, 0, 0, 0, 0, 0, 0)]          // first photograph
        [InlineData(49, 39, 10, 0, 0, 0, .1)]     // a short diagonal drag
        [InlineData(32, 49, 10, 0, 0, 0, .37)]    // long pan on a wide screen
        [InlineData(32, 49, 10, 20, 70, 5, .37)]  // bookmark reverses the pan
        [InlineData(40, 30, 10, 50, 40, 5, 0)]    // zoom in place
        [InlineData(60, 43, 21, 0, 0, 0, 0)]      // a zoom moves its anchor
        [InlineData(12, 21, 10, 0, 0, 0, 0)]      // a distant jump
        public void WideCameraReservesRoomForTravelWithinItsPixelBudget(float x, float y, float z,
            float targetX, float targetY, float targetZ, float expected)
        {
            var live = new AsyncCamera.Pose(50, 40, 10);
            Assert.Equal(expected, AsyncCamera.GuardTravel(live, new(x, y, z), new(targetX, targetY, targetZ), 2), 4);
        }

        [Fact]
        public void SustainedPanRequestsTheNextColorUploadBeforeItRunsOutOfCoverage()
        {
            var source = new AsyncCamera.Pose(100, 350.9f, 12);
            var photograph = source with { Size = 24.24f };
            var camera = source with { Y = 345.4f };
            Assert.Equal(AsyncCamera.FullGuardScale + 1.1f / 12,
                AsyncCamera.PlanGuard(camera, source, photograph, default, 16f / 9, camera with { Y = 346.5f }), 4);
            Assert.Equal(0, AsyncCamera.PlanGuard(camera, source, photograph, default, 16f / 9));
            Assert.Equal(0, AsyncCamera.PlanGuard(camera, source, photograph, default, 16f / 9, camera));
            Assert.Equal(0, AsyncCamera.PlanGuard(source, source, photograph, default, 16f / 9));
        }

        [Fact]
        public void FlightCapturesANewlyReachableDestinationDuringContinuousTravel()
        {
            var source = new AsyncCamera.Pose(100, 343, 12);
            var photograph = source with { Size = 24.24f };
            var camera = source with { Y = 339 };
            Assert.Equal(0, AsyncCamera.PlanGuard(camera, source, photograph, default, 16f / 9));
            Assert.True(AsyncCamera.PlanGuard(camera, source, photograph, new(100, 322.5f, 7), 16f / 9) > 0);
        }

        [Fact]
        public void ChangingZoomDoesNotReplaceACoveringPhotographJustBecauseAFlightStarts()
        {
            var source = new AsyncCamera.Pose(60, 266, 42);
            var photograph = source with { Size = 69.3f };
            Assert.Equal(0, AsyncCamera.PlanGuard(new(84, 291.4f, 29.5f), source, photograph, new(117.6f, 327, 12), 16f / 9));
        }

        [Theory]
        // Two-cell pan between ONI's overlay upload and the wide photograph.
        [InlineData(157.6f, 327, 20, 1.777778f, 97, 292, 222, 362, 1.65f)]
        // Faster pans and zoom-outs use the largest centered view with filtered cells on every edge.
        [InlineData(126, 100, 10, 2, 95, 80, 175, 120, 1.5f)]
        [InlineData(97, 100, 10, 2, 50, 80, 128, 120, 1.5f)]
        [InlineData(60, 98, 20, 1, 0, 68, 128, 140, 1.45f)]
        [InlineData(60, 105, 20, 1, 0, 60, 128, 135, 1.45f)]
        // A photograph extending beyond a cluster edge samples the outermost cell.
        [InlineData(505, 410, 20, 2, 425, 360, 511, 399, 1.65f)]
        [InlineData(-5, -10, 20, 2, 0, 0, 72, 50, 1.65f)]
        [InlineData(220, 100, 10, 1, 50, 80, 125, 120, 0)]
        [InlineData(95, 100, 10, 1, 95, 80, 125, 120, 0)]
        [InlineData(95, 100, 10, 1, 125, 80, 95, 120, 0)]
        public void OverlayPhotographUsesOnlyCellsFromTheUpload(float x, float y, float size, float aspect,
            int left, int bottom, int right, int top, float expected)
        {
            Assert.Equal(expected, OniMoono.GameTweaks.AsyncCameraCells.CoveredScale(x, y, size, aspect, 1.65f,
                512, 400, (left, bottom, right, top)), 5);
        }

        [Fact]
        public void BackBuffersShareACompletedGuardUntilItsLastReaderMovesOn()
        {
            VkBackBuffer[] buffers = [new(), new(), new()];
            var pool = new VkGuardLayers[buffers.Length];
            // A second photograph can describe the very same pose.
            var camera = new AsyncCamera.Pose(118, 331, 13.2f);
            int copies = 0;
            VkGuardLayers Use(int buffer, long revision)
            {
                var writer = buffers[buffer];
                var layers = VkGuardLayers.ForCapture(revision, pool, buffers, writer);
                if (layers.Capture.Revision != revision)
                {
                    layers.Capture = new(camera, revision, 10);
                    copies++;
                }
                return writer.Guard = layers;
            }

            var first = Use(0, 1);
            Assert.Same(first, Use(1, 1));
            Assert.Same(first, Use(2, 1));
            Assert.Equal(1, copies);
            Assert.Null(pool[1]);
            var second = Use(0, 2);
            var third = Use(1, 3);
            Assert.Equal(1, buffers[2].Guard.Capture.Revision);
            Assert.NotSame(second, third);
            Assert.Same(first, Use(2, 4));
            Assert.Equal(2, buffers[0].Guard.Capture.Revision);
            Assert.Equal(3, buffers[1].Guard.Capture.Revision);
            buffers[0].Guard = null;
            Assert.Same(third, Use(0, 3));
            Assert.Equal(4, copies);
        }

        [Fact]
        public void ACompletedEdgePhotographGetsANewRevisionEvenAtTheSamePose()
        {
            OniMoono.Engine.Assets.AssetSystem.Initialize(GameInstall.DataDir);
            OniMoono.Engine.Assets.ProjectSettings.Load();
            var scene = new AsyncCamera.Scene(91, 4, 0, new(0, 0, 100, 100), new(50, 100, 4), 1);
            var draw = AsyncCamera.DrawSky;
            var scale = AsyncCamera.PreparedGuardScale;
            var nativeView = AsyncCamera.NativeView;
            bool supported = AsyncCamera.Supported;
            try
            {
                AsyncCamera.Supported = true;
                AsyncCamera.NativeView = () => default;
                AsyncCamera.Observe(scene);
                AsyncCamera.DrawSky = (_, _) => true;
                AsyncCamera.PreparedGuardScale = _ => AsyncCamera.FullGuardScale;
                AsyncCamera.PrepareSky();
                var first = AsyncCamera.Guard;
                Assert.True(first.Revision > 0);
                Assert.Equal(UnityEngine.Time.frameCount, first.Frame);

                AsyncCamera.PrepareSky();
                var second = AsyncCamera.Guard;
                Assert.Equal(first.Camera, second.Camera);
                Assert.True(second.Revision > first.Revision);

                AsyncCamera.PreparedGuardScale = _ => 0;
                AsyncCamera.PrepareSky();
                Assert.Equal(second, AsyncCamera.Guard);

                AsyncCamera.PreparedGuardScale = _ => AsyncCamera.FullGuardScale;
                AsyncCamera.DrawSky = (target, _) => target != AsyncCamera.GuardLight;
                AsyncCamera.PrepareSky();
                Assert.Equal(default, AsyncCamera.Guard);
                AsyncCamera.DrawSky = (_, _) => true;
                AsyncCamera.PrepareSky();
                Assert.True(AsyncCamera.Guard.Revision > second.Revision);
                AsyncCamera.Observe(scene with { Overlay = 7 });
                Assert.Equal(default, AsyncCamera.Guard);
            }
            finally
            {
                AsyncCamera.Observe(default);
                AsyncCamera.PrepareSky();
                AsyncCamera.NativeView = nativeView;
                AsyncCamera.PreparedGuardScale = scale;
                AsyncCamera.DrawSky = draw;
                AsyncCamera.Supported = supported;
            }
        }

        [Fact]
        public void OverviewWaitsForBothViewsAndNeverReplacesAnotherWorld()
        {
            var a = new AsyncCamera.Scene(42, 1, 0, new(0, 0, 10, 10), new(5, 5, 1), 1);
            var b = a with { World = 2 };
            var supported = AsyncCamera.Supported;
            var native = AsyncCamera.NativeView;
            var capture = AsyncCamera.CaptureOverview;
            try
            {
                AsyncCamera.Supported = true;
                AsyncCamera.NativeView = () => default;
                var dark = new TaskCompletionSource<byte[]>();
                var light = new TaskCompletionSource<byte[]>();
                int calls = 0;
                AsyncCamera.CaptureOverview = () => (++calls % 2 == 1 ? dark.Task : light.Task, 1, 1);
                AsyncCamera.Observe(a);
                AsyncCamera.PrepareBackground();
                light.SetResult(new byte[] { 255, 255, 255, 255 });
                AsyncCamera.PrepareBackground();
                Assert.False(AsyncCamera.NeedsBackground);
                Assert.Null(AsyncCamera.CurrentBackground(a));
                Assert.Equal(2, calls);
                dark.SetResult(new byte[4]);
                Assert.True(System.Threading.SpinWait.SpinUntil(() =>
                {
                    AsyncCamera.PrepareBackground();
                    return AsyncCamera.CurrentBackground(a) != null;
                }, 5000));
                var original = AsyncCamera.CurrentBackground(a);

                // Return before the second world's GPU copy completes. Even when the
                // bounds match, its bytes may never replace the restored photograph.
                light = new TaskCompletionSource<byte[]>();
                AsyncCamera.Observe(b);
                AsyncCamera.PrepareBackground();
                Assert.Null(AsyncCamera.CurrentBackground(b));
                AsyncCamera.Observe(a);
                Assert.Same(original, AsyncCamera.CurrentBackground(a));
                light.SetResult(new byte[4]);
                AsyncCamera.Observe(b);
                Assert.True(System.Threading.SpinWait.SpinUntil(() =>
                {
                    AsyncCamera.PrepareBackground();
                    return AsyncCamera.CurrentBackground(b) != null;
                }, 5000));
                Assert.Equal(6, calls);
                Assert.NotSame(original, AsyncCamera.CurrentBackground(b));
                AsyncCamera.Observe(a);
                Assert.Same(original, AsyncCamera.CurrentBackground(a));
                Assert.False(AsyncCamera.NeedsBackground);
                AsyncCamera.Observe(b with { Session = 43 });
                Assert.True(AsyncCamera.NeedsBackground);
                Assert.Null(AsyncCamera.CurrentBackground(b with { Session = 43 }));
            }
            finally
            {
                AsyncCamera.ReleaseBackground();
                AsyncCamera.CaptureOverview = capture;
                AsyncCamera.NativeView = native;
                AsyncCamera.Observe(default);
                AsyncCamera.Supported = supported;
            }
        }

        [Fact]
        public void WorldPhotographSurvivesOverlayAndViewportChanges()
        {
            var scene = new AsyncCamera.Scene(91, 4, 0, new(0, 0, 100, 100), new(50, 75, 4), 1);
            bool supported = AsyncCamera.Supported;
            var nativeView = AsyncCamera.NativeView;
            var capture = AsyncCamera.CaptureOverview;
            try
            {
                AsyncCamera.Supported = true;
                AsyncCamera.NativeView = () => default;
                int renders = 0;
                AsyncCamera.CaptureOverview = () =>
                    (Task.FromResult(++renders % 2 == 0 ? new byte[] { 255, 255, 255, 255 } : new byte[4]), 1, 1);
                AsyncCamera.Observe(scene);
                AsyncCamera.PrepareBackground();
                var terrain = AsyncCamera.CurrentBackground(scene);
                Assert.NotNull(terrain);
                foreach (var view in new[] { scene with { Overlay = 7 }, scene with { Aspect = 1.75f, Overlay = 9 },
                    scene with { Aspect = 1.75f }, scene })
                {
                    AsyncCamera.Observe(view);
                    Assert.False(AsyncCamera.NeedsBackground);
                    AsyncCamera.PrepareBackground();
                    Assert.Same(terrain, AsyncCamera.CurrentBackground(view));
                }
                Assert.Equal(2, renders);
                foreach (var world in new[] { scene with { World = 5 }, scene with { Session = 92 },
                    scene with { Bounds = scene.Bounds with { Width = 101 } } })
                {
                    AsyncCamera.Observe(world);
                    Assert.Null(AsyncCamera.CurrentBackground(world));
                    Assert.True(AsyncCamera.NeedsBackground);
                    AsyncCamera.PrepareBackground();
                    Assert.NotNull(AsyncCamera.CurrentBackground(world));
                    Assert.NotSame(terrain, AsyncCamera.CurrentBackground(world));
                    AsyncCamera.Observe(scene);
                    AsyncCamera.PrepareBackground();
                }
            }
            finally
            {
                AsyncCamera.ReleaseBackground();
                AsyncCamera.CaptureOverview = capture;
                AsyncCamera.NativeView = nativeView;
                AsyncCamera.Observe(default);
                AsyncCamera.Supported = supported;
            }
        }

        [Fact]
        public void SceneUnloadRetiresThePhotographAndAllowsTheSameWorldToBeCapturedAgain()
        {
            var scene = new AsyncCamera.Scene(91, 4, 0, new(0, 0, 100, 100), new(50, 75, 4), 1);
            var supported = AsyncCamera.Supported;
            var nativeView = AsyncCamera.NativeView;
            var capture = AsyncCamera.CaptureOverview;
            try
            {
                AsyncCamera.Supported = true;
                AsyncCamera.NativeView = () => default;
                AsyncCamera.CaptureOverview = () => (Task.FromResult(new byte[4]), 1, 1);
                AsyncCamera.Observe(scene);
                AsyncCamera.PrepareBackground();
                var first = AsyncCamera.CurrentBackground(scene);
                Assert.NotNull(first);

                // An explicit graphics format keeps this lifetime test independent of the game's color space.
                AsyncCamera.SkyLayer = new RenderTexture(4, 4, 0, GraphicsFormat.R8G8B8A8_UNorm);
                var sky = AsyncCamera.SkyLayer;
                var draw = AsyncCamera.DrawSky;
                try
                {
                    AsyncCamera.DrawSky = (_, _) => throw new InvalidOperationException("world draw inside a menu");
                    AsyncCamera.Observe(default);
                    AsyncCamera.PrepareSky();
                    Assert.Same(sky, AsyncCamera.SkyLayer);
                    Assert.Equal(-1, AsyncCamera.SkyFrame);
                }
                finally { AsyncCamera.DrawSky = draw; }

                Assert.Same(first.UploadReference, AsyncCamera.ActiveBackgroundReference);
                AsyncCamera.Observe(scene);
                Assert.Same(first, AsyncCamera.CurrentBackground(scene));

                AsyncCamera.ReleaseBackground();
                Assert.Null(AsyncCamera.ActiveBackgroundReference);
                Assert.Null(AsyncCamera.SkyLayer);
                Assert.Null(AsyncCamera.CurrentBackground(scene));
                Assert.True(AsyncCamera.NeedsBackground);
                AsyncCamera.PrepareBackground();
                var second = AsyncCamera.CurrentBackground(scene);
                Assert.NotNull(second);
                Assert.NotSame(first, second);
            }
            finally
            {
                AsyncCamera.ReleaseBackground();
                AsyncCamera.CaptureOverview = capture;
                AsyncCamera.NativeView = nativeView;
                AsyncCamera.Observe(default);
                AsyncCamera.Supported = supported;
            }
        }

        [Fact]
        public void ClippedBlitKeepsWorldCoordinatesAndTopRowFirst()
        {
            var source = new Area(100, 200, 80, 40);
            var view = new Area(140, 220, 80, 40);
            Assert.True(VkAsyncCamera.Project(source, 800, 400, view, 1600, 800, out var r));
            Assert.Equal((400, 0), (r.SrcOffsets[0].X, r.SrcOffsets[0].Y));
            Assert.Equal((800, 200), (r.SrcOffsets[1].X, r.SrcOffsets[1].Y));
            Assert.Equal((0, 400), (r.DstOffsets[0].X, r.DstOffsets[0].Y));
            Assert.Equal((800, 800), (r.DstOffsets[1].X, r.DstOffsets[1].Y));
        }

        [Fact]
        public void ZoomUsesOnlyTheCoveredSourcePixels()
        {
            var source = new Area(-100, -50, 200, 100);
            var zoom = new Area(-25, -12.5f, 50, 25);
            Assert.True(source.Covers(zoom));
            Assert.True(VkAsyncCamera.Project(source, 2000, 1000, zoom, 800, 400, out var r));
            Assert.Equal((750, 375), (r.SrcOffsets[0].X, r.SrcOffsets[0].Y));
            Assert.Equal((1250, 625), (r.SrcOffsets[1].X, r.SrcOffsets[1].Y));
            Assert.Equal((800, 400), (r.DstOffsets[1].X, r.DstOffsets[1].Y));
        }

        [Theory]
        [InlineData(10, 0)]
        [InlineData(20, 2)]
        [InlineData(9.9999f, 0)]
        public void NeverRecordsAnEmptyOrSubpixelBlit(float x, float y)
        {
            Assert.False(VkAsyncCamera.Project(new(0, 0, 10, 10), 100, 100, new(x, y, 10, 10), 100, 100, out _));
        }

        [Fact]
        public void WorldToScreenFollowsTheShownViewAsPickingDoes()
        {
            var scene = new AsyncCamera.Scene(12, 3, 0, new(40, 100, 200, 400), new(100, 150, 8), 2);
            bool supported = AsyncCamera.Supported;
            var previousCamera = AsyncCamera.WorldCamera;
            var camera = new GameObject("world camera").AddComponent<Camera>();
            var other = new GameObject("other camera").AddComponent<Camera>();
            var sibling = new GameObject("overlay camera").AddComponent<Camera>();
            try
            {
                AsyncCamera.Supported = true;
                AsyncCamera.WorldCamera = camera;
                int version = AsyncCamera.Observe(scene);
                AsyncCamera.Presented(version, new(50, 80, 20, 10));
                AsyncCamera.LatchPointer(AsyncCamera.PointerSnapshot());
                var native = new Vector3(3, 4, 7);
                var shown = AsyncCamera.ShownPixel(camera, new Vector3(55, 85, 0), native);
                var viewport = camera.ScreenToViewportPoint(shown);
                Assert.Equal(.25f, viewport.x, 5);
                Assert.Equal(.5f, viewport.y, 5);
                Assert.Equal(7, shown.z);
                Assert.Equal((true, 55f, 85f), AsyncCamera.WorldPoint(viewport.x, viewport.y));
                // Other cameras and the game's own camera steering keep the native projection.
                Assert.Equal(native, AsyncCamera.ShownPixel(other, new Vector3(55, 85, 0), native));
                // A camera at the world camera's pose (ONI's overlay and UI cameras) shows the
                // world as it does, and viewport points follow as screen points do.
                camera.orthographic = sibling.orthographic = true;
                camera.orthographicSize = sibling.orthographicSize = 8;
                camera.transform.position = sibling.transform.position = new Vector3(100, 150, -10);
                Assert.Equal(AsyncCamera.ShownPixel(camera, new Vector3(55, 85, 0), native), AsyncCamera.ShownPixel(sibling, new Vector3(55, 85, 0), native));
                var onScreen = camera.WorldToScreenPoint(new Vector3(55, 85, 0));
                var inViewport = camera.WorldToViewportPoint(new Vector3(55, 85, 0));
                Assert.Equal(camera.ScreenToViewportPoint(onScreen).x, inViewport.x, 5);
                Assert.Equal(camera.ScreenToViewportPoint(onScreen).y, inViewport.y, 5);
                sibling.orthographicSize = 9;
                Assert.Equal(native, AsyncCamera.ShownPixel(sibling, new Vector3(55, 85, 0), native));
                AsyncCamera.NativeProjection(true);
                try { Assert.Equal(native, AsyncCamera.ShownPixel(camera, new Vector3(55, 85, 0), native)); }
                finally { AsyncCamera.NativeProjection(false); }
                AsyncCamera.Observe(scene with { World = 4 });
                Assert.Equal(native, AsyncCamera.ShownPixel(camera, new Vector3(55, 85, 0), native));
            }
            finally
            {
                AsyncCamera.Observe(default);
                AsyncCamera.Supported = supported;
                AsyncCamera.WorldCamera = previousCamera;
                UnityEngine.Object.DestroyImmediate(camera.gameObject);
                UnityEngine.Object.DestroyImmediate(other.gameObject);
                UnityEngine.Object.DestroyImmediate(sibling.gameObject);
            }
        }

        [Fact]
        public void SwitchingOverlayDuringADragPreservesPickingAndTheGripUntilTheWorldChanges()
        {
            var scene = new AsyncCamera.Scene(12, 3, 5, new(40, 100, 200, 400), new(100, 150, 8), 2);
            bool supported = AsyncCamera.Supported;
            try
            {
                AsyncCamera.Supported = true;
                int version = AsyncCamera.Observe(scene);
                Assert.True(AsyncCamera.Open);
                AsyncCamera.Presented(version, new(50, 80, 20, 10));
                AsyncCamera.LatchPointer(AsyncCamera.PointerSnapshot());
                Assert.Equal((true, 55f, 85f), AsyncCamera.WorldPoint(.25f, .5f));
                AsyncCamera.GripButton(2, true, .25f, .5f);
                Assert.Equal(default, AsyncCamera.ActiveGrip(version));
                AsyncCamera.Observe(scene with { Panning = true });
                AsyncCamera.Presented(version, new(70, 90, 20, 10));
                Assert.Equal(new AsyncCamera.Grip(2, 55, 85), AsyncCamera.ActiveGrip(version));
                AsyncCamera.ConstrainGrip(1, -2);
                Assert.Equal(version, AsyncCamera.Observe(scene with { Overlay = 6, Panning = true }));
                Assert.True(AsyncCamera.Current(version));
                Assert.Equal((true, 55f, 85f), AsyncCamera.WorldPoint(.25f, .5f));
                Assert.Equal(new AsyncCamera.Grip(2, 56, 83), AsyncCamera.ActiveGrip(version));
                AsyncCamera.GripButton(2, false, 0, 0);
                Assert.Equal(default, AsyncCamera.ActiveGrip(version));
                AsyncCamera.Observe(scene with { World = 4, Overlay = 6 });
                Assert.False(AsyncCamera.WorldPoint(.25f, .5f).Valid);
                Assert.True(AsyncCamera.Open);
            }
            finally
            {
                AsyncCamera.Observe(default);
                Assert.False(AsyncCamera.Open);
                AsyncCamera.Supported = supported;
            }
        }

        [Fact]
        public void TheFramesGripStaysAsItsSceneWasReadWhenTheButtonGoesUpBeforeTheRender()
        {
            var scene = new AsyncCamera.Scene(12, 3, 5, new(40, 100, 200, 400), new(100, 150, 8), 2);
            bool supported = AsyncCamera.Supported;
            try
            {
                AsyncCamera.Supported = true;
                int version = AsyncCamera.Observe(scene);
                AsyncCamera.Presented(version, new(50, 80, 20, 10));
                AsyncCamera.LatchPointer(AsyncCamera.PointerSnapshot());
                AsyncCamera.GripButton(2, true, .25f, .5f);
                // The down came after the frame's scene: that frame has no grip.
                Assert.Equal(default, AsyncCamera.FrameGrip(version));
                AsyncCamera.Observe(scene with { Panning = true });
                AsyncCamera.ConstrainGrip(1, -2);
                Assert.Equal(new AsyncCamera.Grip(2, 56, 83), AsyncCamera.FrameGrip(version));
                // The game takes the up while the render thread still copies the frame.
                AsyncCamera.GripButton(2, false, .25f, .5f);
                Assert.Equal(default, AsyncCamera.ActiveGrip(version));
                Assert.Equal(new AsyncCamera.Grip(2, 56, 83), AsyncCamera.FrameGrip(version));
                AsyncCamera.Observe(scene);
                Assert.Equal(default, AsyncCamera.FrameGrip(version));
                AsyncCamera.GripButton(2, true, .25f, .5f);
                AsyncCamera.Observe(scene with { Panning = true });
                Assert.NotEqual(default, AsyncCamera.FrameGrip(version));
                int next = AsyncCamera.Observe(scene with { World = 4, Panning = true });
                Assert.Equal(default, AsyncCamera.FrameGrip(next));
            }
            finally
            {
                AsyncCamera.Observe(default);
                AsyncCamera.Supported = supported;
            }
        }

        [Fact]
        public void ReleaseCommitsTheLastMousePositionOnlyOnceForTheCurrentWorld()
        {
            var scene = new AsyncCamera.Scene(12, 3, 5, new(0, 0, 200, 200), new(30, 40, 5), 2, true);
            var priorView = AsyncCamera.NativeView;
            bool supported = AsyncCamera.Supported;
            try
            {
                AsyncCamera.Supported = true;
                int version = AsyncCamera.Observe(scene);
                Assert.True(AsyncCamera.Open);
                AsyncCamera.NativeView = () => (version, new(20, 35, 20, 10), default);
                AsyncCamera.GripButton(2, true, .5f, .5f);
                AsyncCamera.GripButton(2, false, .25f, .7f);
                var center = AsyncCamera.TakeRelease();
                Assert.True(center.HasValue);
                Assert.Equal(35f, center.Value.x);
                Assert.Equal(38f, center.Value.y);
                Assert.Null(AsyncCamera.TakeRelease());

                AsyncCamera.GripButton(2, true, .5f, .5f);
                AsyncCamera.GripButton(2, false, .9f, .2f, focused: false);
                AsyncCamera.AcceptRelease();
                Assert.Null(AsyncCamera.TakeRelease());

                // No rendered game frame sampled this drag. ONI still received
                // the down/up pair and confirmed it before clearing panning.
                AsyncCamera.Observe(scene with { Panning = false });
                AsyncCamera.GripButton(2, true, .5f, .5f);
                AsyncCamera.GripButton(2, false, .7f, .5f);
                AsyncCamera.AcceptRelease();
                Assert.Equal(26f, AsyncCamera.TakeRelease().Value.x);
                AsyncCamera.GripButton(2, true, .5f, .5f);
                AsyncCamera.GripButton(2, false, .7f, .5f);
                Assert.Null(AsyncCamera.TakeRelease());
                AsyncCamera.GripButton(2, true, .5f, .5f);
                AsyncCamera.GripButton(2, false, .1f, .5f);
                AsyncCamera.Observe(scene with { World = 4 });
                Assert.Null(AsyncCamera.TakeRelease());
            }
            finally
            {
                AsyncCamera.NativeView = priorView;
                AsyncCamera.Observe(default);
                Assert.False(AsyncCamera.Open);
                AsyncCamera.Supported = supported;
            }
        }

        [Fact]
        public void PickingFollowsTheCompositedPanAndZoom()
        {
            var from = new AsyncCamera.Area(4, 8, 24, 12);
            var target = new AsyncCamera.Area(10, 14, 12, 6);
            Assert.Equal(from, AsyncCamera.CompositedView(from, target, 0));
            Assert.Equal(new AsyncCamera.Area(8, 12, 16, 8), AsyncCamera.CompositedView(from, target, .5));
            Assert.Equal(target, AsyncCamera.CompositedView(from, target, 1));
        }

        [Fact]
        public void ANewPictureAtTheSamePoseKeepsTheOriginalArrivalTime()
        {
            var motion = new AsyncCameraMotion();
            var pose = new AsyncCamera.Pose(10, 10, 8);
            var target = pose with { X = 11 };
            motion.Sample(1, 1, pose, 0);
            motion.Sample(1, 2, target, .04);
            Assert.Equal(10.5f, motion.Sample(1, 3, target, .06).X, 4);
            Assert.Equal(10.75f, motion.Sample(1, 4, target, .07).X, 4);
            Assert.Equal(target, motion.Sample(1, 5, target, .08));
            Assert.False(motion.Moving);
        }

        [Fact]
        public void IntermediateMotionUsesTheGamePoseAndTeleportsSnap()
        {
            var motion = new AsyncCameraMotion();
            var pose = new AsyncCamera.Pose(100, 150, 8);
            motion.Sample(1, 1, pose, 0);
            motion.Sample(1, 2, pose with { X = 101 }, .04);
            Assert.Equal(100.5f, motion.Sample(1, 2, pose with { X = 101 }, .06).X, 4);
            Assert.True(motion.Moving);
            Assert.Equal(101f, motion.Sample(1, 2, pose with { X = 101 }, .08).X, 4);
            Assert.False(motion.Moving);
            motion.Sample(1, 3, pose, .09);
            float reversed = motion.Sample(1, 3, pose, .095).X;
            Assert.InRange(reversed, 100f, 101f);
            Assert.Equal(200f, motion.Sample(1, 4, pose with { X = 200 }, .10).X);
            Assert.Equal(pose, motion.Sample(2, 4, pose, .10));
        }
    }
}
