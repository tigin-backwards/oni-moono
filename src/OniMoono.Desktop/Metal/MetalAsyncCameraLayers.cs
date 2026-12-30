using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using OniMoono.Engine.Rendering;
using OniMoono.Desktop.Gl;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    internal sealed unsafe partial class MetalDevice
    {
        // Core Animation moves mapView on the display clock, along the game's camera one frame
        // late (CameraReplay); the HUD stays in window coordinates. The world layers take turns:
        // the new frame's lies over the last ones', which still hold their pictures and cover
        // what the new one does not (the view runs up to two and a half frames behind it).
        nint mapView, mapHudLayer, mapHudPipeline;
        readonly nint[] mapWorldLayers = new nint[4];
        readonly MetalDrawableFetch[] mapWorldFetches = new MetalDrawableFetch[4];
        /// The camera each world layer's picture was drawn at; a size of 0: none to show.
        readonly AsyncCamera.Pose[] mapWorldCameras = new AsyncCamera.Pose[4];
        int mapWorld;
        nint mapWorldDrawable, mapHudDrawable, mapBuffer;
        MetalDrawableFetch mapHudFetch;
        ScreenTexture mapHudScreen;
        MetalTexture mapClear;
        readonly CameraReplay mapReplay = new();
        AsyncCamera.Scene mapScene;
        int mapVersion, mapFrame;
        bool drawingMapHud;
        double mapWidth, mapHeight;
        nint mapPositionKey, mapScaleKey;

        Action<(AsyncCamera.Scene Scene, int Generation, int Frame)> captureMap;

        public override void CaptureMapWorld(AsyncCamera.Scene scene, int generation) =>
            worker.Post(worker.Arena.Command(captureMap ??= BeginMapHud, (scene, generation, UnityEngine.Time.frameCount)));

        void BeginMapHud((AsyncCamera.Scene Scene, int Generation, int Frame) capture)
        {
            if (lost != null || mapHudPipeline == 0) return;
            FlushClear();
            EndEncoder();
            mapHudScreen ??= new ScreenTexture();
            if (!EnsureScreen(mapHudScreen, CurrentScreen.Width, CurrentScreen.Height) ||
                mapHudScreen.Width != CurrentScreen.Width || mapHudScreen.Height != CurrentScreen.Height) return;
            mapClear ??= new MetalTexture();
            mapClear.Texture = mapHudScreen.Texture;
            ClearNew(mapClear);
            (mapScene, mapVersion, mapFrame) = capture;
            drawingMapHud = true;
            SetTargetNow(lastTarget);
        }

        // The sandbox shares only the final BGRA picture. Reproject it on the device
        // thread using the last complete game frame and the existing presentation channel.
        int remoteMapInterval = -1;
        long nextRemoteMap;

        /// The frame before the shown one, which covers what the shown one does not reach yet.
        ScreenTexture remoteBelow, remoteAbove;
        AsyncCamera.Pose remoteBelowCamera, remoteAboveCamera;

        /// A new frame for the launcher's picture. True when the next beat shows it
        /// (RepeatRemoteMap) and not its own present: the view moves between slow frames, and a
        /// picture shown once the frame's GPU work was over came a refresh late, every frame.
        bool TakeRemoteMap(ScreenTexture world, int interval)
        {
            var camera = mapScene.Camera;
            bool cut = mapReplay.Add(mapVersion, mapFrame, camera, mapScene.SampleTime, NextRefresh(), 0);
            (remoteBelow, remoteBelowCamera) = cut ? default : (remoteAbove, remoteAboveCamera);
            (remoteAbove, remoteAboveCamera) = (world, camera);
            remoteMapPending = remoteMapInterval >= 0 && mapReplay.Usual * AsyncCamera.RefreshHz > 1.8 && mapReplay.Moving(NextRefresh());
            if (remoteMapPending) remoteMapInterval = interval;
            return remoteMapPending;
        }

        bool remoteMapPending;

        AsyncCamera.Pose DrawRemoteMap(nint buffer, ScreenTexture world)
        {
            remoteMapPending = false;
            var pose = mapReplay.At(NextRefresh());
            var view = pose.View(mapScene.Aspect);
            DrawPicture(buffer, remoteTexture, world, new MapRects(PictureRect(view, remoteAboveCamera),
                remoteBelow == null ? default : PictureRect(view, remoteBelowCamera)), remoteBelow);
            return pose;
        }

        /// The next beat of the display's rate. Each picture shows the view at a beat, not at the
        /// moment it is drawn, which wanders by milliseconds: the steps between two come out even.
        static double NextRefresh()
        {
            double hz = AsyncCamera.RefreshHz;
            return (Math.Floor(Stopwatch.GetTimestamp() * hz / Stopwatch.Frequency) + 1) / hz;
        }

        /// Where the view lies in the picture drawn at `camera`, in texture coordinates.
        UnityEngine.Vector4 PictureRect(AsyncCamera.Area view, AsyncCamera.Pose camera)
        {
            var source = camera.View(mapScene.Aspect);
            return new((view.Left - source.Left) / source.Width,
                (source.Bottom + source.Height - view.Bottom - view.Height) / source.Height,
                view.Width / source.Width, view.Height / source.Height);
        }

        [StructLayout(LayoutKind.Sequential)]
        readonly record struct MapRects(UnityEngine.Vector4 World, UnityEngine.Vector4 Below);

        void RemoteMapPresented(AsyncCamera.Pose pose, int interval)
        {
            AsyncCamera.Presented(mapVersion, pose.View(mapScene.Aspect));
            remoteMapInterval = interval;
            nextRemoteMap = (long)(NextRefresh() * Stopwatch.Frequency);
        }

        int RemoteMapWait()
        {
            if (lost != null || remoteMapInterval < 0 || !remoteMapPending && !mapReplay.Moving((double)Stopwatch.GetTimestamp() / Stopwatch.Frequency - 1.0 / AsyncCamera.RefreshHz) || !AsyncCamera.Current(mapVersion)) return -1;
            return (int)Math.Max(0, Math.Ceiling((nextRemoteMap - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency));
        }

        bool RepeatRemoteMap()
        {
            if (RemoteMapWait() != 0) return false;
            using var pool = Pool();
            var buffer = Send(queue, S.commandBuffer);
            if (buffer == 0) return false;
            var pose = DrawRemoteMap(buffer, shownScreen);
            Call(buffer, S.commit);
            Call(buffer, S.waitUntilCompleted);
            CheckCompleted(buffer);
            if (!RemotePresent.Presenter.Show(remoteWidth, remoteHeight, remoteMapInterval, out _, out _, out string why))
                throw new InvalidOperationException($"present: the launcher's presentation failed: {why}");
            RemoteMapPresented(pose, remoteMapInterval);
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        readonly record struct LayerRect(double X, double Y, double Width, double Height);

        static void SetFrame(nint target, LayerRect frame) =>
            ((delegate* unmanaged<nint, nint, LayerRect, void>)MsgSend)(target, Sel("setFrame:"), frame);

        static nint BeginLayerChanges()
        {
            var transaction = Class("CATransaction");
            Call(transaction, Sel("begin"));
            CallBool(transaction, Sel("setDisableActions:"), true);
            return transaction;
        }

        nint AddMapLayer(nint parent, bool opaque)
        {
            var child = Retain(Send(Class("CAMetalLayer"), S.layer));
            Call(child, S.setDevice, Device);
            Call(child, S.setPixelFormat, LayerFormat);
            CallBool(child, W.setOpaque, opaque);
            Call(child, W.setColorspace, Send(layer, Sel("colorspace")));
            CallBool(child, Sel("setPresentsWithTransaction:"), true);
            Call(parent, Sel("addSublayer:"), child);
            return child;
        }

        static MetalDrawableFetch FetchMapDrawable(nint target) => new(() =>
        {
            using var pool = Pool();
            return Retain(Send(target, S.nextDrawable));
        }, d => ObjC.Release(ref d), "Metal map drawable");

        void SizeMapLayers()
        {
            double w = drawableWidth / layerScale, h = drawableHeight / layerScale;
            if (mapView != 0 && w == mapWidth && h == mapHeight &&
                SendDouble(mapHudLayer, Sel("contentsScale")) == layerScale) return;
            var transaction = BeginLayerChanges();
            if (mapView == 0)
            {
                mapPositionKey = Retain(NSString("position"));
                mapScaleKey = Retain(NSString("transform.scale"));
                mapView = Retain(Send(Class("CALayer"), S.layer));
                Call(layer, Sel("addSublayer:"), mapView);
                for (int i = 0; i < mapWorldLayers.Length; i++)
                {
                    mapWorldLayers[i] = AddMapLayer(mapView, true);
                    Call(mapWorldLayers[i], Sel("setMaximumDrawableCount:"), 2);
                    mapWorldFetches[i] = FetchMapDrawable(mapWorldLayers[i]);
                }
                mapHudLayer = AddMapLayer(layer, false);
                mapHudFetch = FetchMapDrawable(mapHudLayer);
            }
            (mapWidth, mapHeight) = (w, h);
            Array.Clear(mapWorldCameras);
            SetFrame(mapView, new(0, 0, w, h));
            foreach (var world in mapWorldLayers) SizeMapLayer(world);
            SizeMapLayer(mapHudLayer);
            Call(transaction, Sel("commit"));
            Call(transaction, Sel("flush"));
        }

        void SizeMapLayer(nint child)
        {
            CallDouble(child, S.setContentsScale, layerScale);
            SetFrame(child, new(0, 0, mapWidth, mapHeight));
            Mtl.SetDrawableSize(child, drawableWidth, drawableHeight);
        }

        void ShowMapLayers(ScreenTexture world)
        {
            SizeMapLayers();
            mapWorldDrawable = mapWorldFetches[mapWorld].Take(DrawableWaitLimit).Drawable;
            mapHudDrawable = mapHudFetch.Take(DrawableWaitLimit).Drawable;
            if (mapWorldDrawable != 0 && mapHudDrawable != 0 &&
                ShowOn(mapWorldDrawable, world, schedule: false) &&
                ShowOn(mapHudDrawable, mapHudScreen, mapHudPipeline, schedule: false))
                mapBuffer = Retain(commandBuffer);
        }

        void FinishMapPresent()
        {
            if (!drawingMapHud) return;
            drawingMapHud = false;
            if (mapBuffer != 0)
            {
                // Both pictures and their transform reach the window server in one transaction.
                Call(mapBuffer, Sel("waitUntilScheduled"));
                var transaction = BeginLayerChanges();
                double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
                var source = mapScene.Camera;
                bool cut = mapReplay.Add(mapVersion, mapFrame, source, mapScene.SampleTime, now, MapDelay);
                if (cut) Array.Clear(mapWorldCameras);
                mapWorldCameras[mapWorld] = source;
                StackWorlds(source);
                Call(mapView, Sel("removeAllAnimations"));
                double end = mapReplay.End;
                if (mapReplay.Moving(now)) Glide(source, now, end);
                Call(mapWorldDrawable, Sel("present"));
                Call(mapHudDrawable, Sel("present"));
                Call(transaction, Sel("commit"));
                Call(transaction, Sel("flush"));
                AsyncCamera.Presented(mapVersion, mapReplay.At(now).View(mapScene.Aspect), source.View(mapScene.Aspect), now, end - now);
                mapWorld = (mapWorld + 1) % mapWorldLayers.Length;
                ObjC.Release(ref mapBuffer);
            }
            ObjC.Release(ref mapWorldDrawable);
            ObjC.Release(ref mapHudDrawable);
        }

        /// Seconds from a commit until the window server shows it: one or two refreshes. The
        /// view must still be on its way to the last frame then: arrived already, it stood
        /// still for a refresh and jumped.
        static double MapDelay => 1.5 / Math.Max(30, AsyncCamera.RefreshHz);

        /// The new frame's world layer over the last ones', each where its picture lies in the
        /// new frame's.
        void StackWorlds(AsyncCamera.Pose source)
        {
            for (int age = 0; age < mapWorldLayers.Length; age++)
            {
                int i = (mapWorld - age + mapWorldLayers.Length) % mapWorldLayers.Length;
                var camera = mapWorldCameras[i];
                CallBool(mapWorldLayers[i], Sel("setHidden:"), !(camera.Size > 0));
                if (!(camera.Size > 0)) continue;
                var (x, y) = MapOffset(camera, source, source.Size);
                double scale = camera.Size / source.Size, w = mapWidth * scale, h = mapHeight * scale;
                SetFrame(mapWorldLayers[i], new((mapWidth - w) / 2 + x, (mapHeight - h) / 2 + y, w, h));
                CallDouble(mapWorldLayers[i], Sel("setZPosition:"), -age);
            }
        }

        /// How far `a` lies from `b` in the window's points, with the view `size` half high.
        (double X, double Y) MapOffset(AsyncCamera.Pose a, AsyncCamera.Pose b, float size)
        {
            double points = mapHeight / (2 * size), sign = SendBool(layer, Sel("isGeometryFlipped")) ? -1 : 1;
            return ((a.X - b.X) * points, (a.Y - b.Y) * points * sign);
        }

        /// Moves mapView so that the frame drawn at `source` shows the replayed view from `now` to `end`.
        void Glide(AsyncCamera.Pose source, double now, double end)
        {
            const double Step = 1.0 / 240;
            int steps = Math.Clamp((int)Math.Ceiling((end - now) / Step), 1, 60);
            var positions = Send(Class("NSMutableArray"), Sel("array"));
            var scales = Send(Class("NSMutableArray"), Sel("array"));
            for (int i = 0; i <= steps; i++)
            {
                var pose = mapReplay.At(now + (end - now) * i / steps);
                if (!(pose.Size > 0)) return;
                var (x, y) = MapOffset(source, pose, pose.Size);
                Call(positions, Sel("addObject:"), PointValue(new(mapWidth / 2 + x, mapHeight / 2 + y)));
                Call(scales, Sel("addObject:"), Number(source.Size / pose.Size));
            }
            AnimateMap(mapPositionKey, positions, now, end - now);
            AnimateMap(mapScaleKey, scales, now, end - now);
        }

        static nint PointValue(CGSize point) =>
            ((delegate* unmanaged<nint, nint, CGSize, nint>)MsgSend)(Class("NSValue"), Sel("valueWithPoint:"), point);

        static nint Number(double value) =>
            ((delegate* unmanaged<nint, nint, double, nint>)MsgSend)(Class("NSNumber"), Sel("numberWithDouble:"), value);

        // Stopwatch and Core Animation count from the same moment (mach's uptime). Once over,
        // the animation goes and leaves the layer where it lies: at the frame's view.
        void AnimateMap(nint key, nint values, double start, double duration)
        {
            var animation = Send(Class("CAKeyframeAnimation"), Sel("animationWithKeyPath:"), key);
            Call(animation, Sel("setValues:"), values);
            CallDouble(animation, Sel("setBeginTime:"), start);
            CallDouble(animation, Sel("setDuration:"), duration);
            Call(mapView, Sel("addAnimation:forKey:"), animation, key);
        }

        void ReleaseMapLayers()
        {
            if (mapView != 0)
            {
                foreach (var fetch in mapWorldFetches) fetch.Dispose();
                mapHudFetch.Dispose();
                var transaction = BeginLayerChanges();
                Call(mapView, Sel("removeFromSuperlayer"));
                Call(mapHudLayer, Sel("removeFromSuperlayer"));
                Call(transaction, Sel("commit"));
                for (int i = 0; i < mapWorldLayers.Length; i++) ObjC.Release(ref mapWorldLayers[i]);
                ObjC.Release(ref mapView);
                ObjC.Release(ref mapHudLayer);
                ObjC.Release(ref mapPositionKey);
                ObjC.Release(ref mapScaleKey);
            }
            Array.Clear(mapWorldCameras);
            remoteBelow = remoteAbove = null;
            mapHudScreen?.Release();
        }
    }
}
