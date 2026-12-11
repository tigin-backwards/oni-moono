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
        // Core Animation samples the world layer's transform on the display clock.
        // Metal paints each layer once per game frame; the HUD stays in window coordinates.
        nint mapWorldLayer, mapHudLayer, mapHudPipeline;
        nint mapWorldDrawable, mapHudDrawable, mapBuffer;
        MetalDrawableFetch mapWorldFetch, mapHudFetch;
        ScreenTexture mapHudScreen;
        MetalTexture mapClear;
        AsyncCameraMotion mapMotion;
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
            remoteMapInterval = -1;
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

        AsyncCamera.Pose DrawRemoteMap(nint buffer, ScreenTexture world)
        {
            double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            var pose = mapMotion.Sample(mapVersion, mapFrame, mapScene, now);
            var view = pose.View(mapScene.Aspect);
            var source = mapScene.Camera.View(mapScene.Aspect);
            var rect = new UnityEngine.Vector4((view.Left - source.Left) / source.Width,
                (source.Bottom + source.Height - view.Bottom - view.Height) / source.Height,
                view.Width / source.Width, view.Height / source.Height);
            DrawPicture(buffer, remoteTexture, world, &rect);
            return pose;
        }

        void RemoteMapPresented(AsyncCamera.Pose pose, int interval)
        {
            AsyncCamera.Presented(mapVersion, pose.View(mapScene.Aspect));
            remoteMapInterval = interval;
            nextRemoteMap = Stopwatch.GetTimestamp() + Stopwatch.Frequency / AsyncCamera.RefreshHz;
        }

        int RemoteMapWait()
        {
            if (lost != null || remoteMapInterval < 0 || !mapMotion.Moving || !AsyncCamera.Current(mapVersion)) return -1;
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

        nint AddMapLayer(bool opaque)
        {
            var child = Retain(Send(Class("CAMetalLayer"), S.layer));
            Call(child, S.setDevice, Device);
            Call(child, S.setPixelFormat, LayerFormat);
            CallBool(child, W.setOpaque, opaque);
            Call(child, W.setColorspace, Send(layer, Sel("colorspace")));
            CallBool(child, Sel("setPresentsWithTransaction:"), true);
            Call(layer, Sel("addSublayer:"), child);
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
            if (mapWorldLayer != 0 && w == mapWidth && h == mapHeight &&
                SendDouble(mapWorldLayer, Sel("contentsScale")) == layerScale) return;
            var transaction = BeginLayerChanges();
            if (mapWorldLayer == 0)
            {
                mapMotion = new();
                mapPositionKey = Retain(NSString("position"));
                mapScaleKey = Retain(NSString("transform.scale"));
                mapWorldLayer = AddMapLayer(true);
                mapHudLayer = AddMapLayer(false);
                mapWorldFetch = FetchMapDrawable(mapWorldLayer);
                mapHudFetch = FetchMapDrawable(mapHudLayer);
            }
            (mapWidth, mapHeight) = (w, h);
            SizeMapLayer(mapWorldLayer);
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
            mapWorldDrawable = mapWorldFetch.Take(DrawableWaitLimit).Drawable;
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
                var pose = mapMotion.Sample(mapVersion, mapFrame, source, now);
                double duration = mapMotion.Remaining(now);
                Call(mapWorldLayer, Sel("removeAllAnimations"));
                if (duration > 0 && pose.Size > 0)
                {
                    double points = mapHeight / (2 * pose.Size);
                    double x = (source.X - pose.X) * points;
                    double sign = SendBool(layer, Sel("isGeometryFlipped")) ? -1 : 1;
                    double y = (source.Y - pose.Y) * points * sign;
                    if (x != 0 || y != 0)
                    {
                        var center = new CGSize(mapWidth / 2, mapHeight / 2);
                        AnimateMap(mapPositionKey, PointValue(new(center.Width + x, center.Height + y)), PointValue(center), duration);
                    }
                    if (source.Size != pose.Size) AnimateMap(mapScaleKey, Number(source.Size / pose.Size), Number(1), duration);
                }
                Call(mapWorldDrawable, Sel("present"));
                Call(mapHudDrawable, Sel("present"));
                Call(transaction, Sel("commit"));
                Call(transaction, Sel("flush"));
                AsyncCamera.Presented(mapVersion, pose.View(mapScene.Aspect), source.View(mapScene.Aspect), now, duration);
                ObjC.Release(ref mapBuffer);
            }
            ObjC.Release(ref mapWorldDrawable);
            ObjC.Release(ref mapHudDrawable);
        }

        static nint PointValue(CGSize point) =>
            ((delegate* unmanaged<nint, nint, CGSize, nint>)MsgSend)(Class("NSValue"), Sel("valueWithPoint:"), point);

        static nint Number(double value) =>
            ((delegate* unmanaged<nint, nint, double, nint>)MsgSend)(Class("NSNumber"), Sel("numberWithDouble:"), value);

        void AnimateMap(nint key, nint from, nint to, double duration)
        {
            var animation = Send(Class("CABasicAnimation"), Sel("animationWithKeyPath:"), key);
            Call(animation, Sel("setFromValue:"), from);
            Call(animation, Sel("setToValue:"), to);
            CallDouble(animation, Sel("setDuration:"), duration);
            Call(mapWorldLayer, Sel("addAnimation:forKey:"), animation, key);
        }

        void ReleaseMapLayers()
        {
            if (mapWorldLayer != 0)
            {
                mapWorldFetch.Dispose();
                mapHudFetch.Dispose();
                var transaction = BeginLayerChanges();
                Call(mapWorldLayer, Sel("removeFromSuperlayer"));
                Call(mapHudLayer, Sel("removeFromSuperlayer"));
                Call(transaction, Sel("commit"));
                ObjC.Release(ref mapWorldLayer);
                ObjC.Release(ref mapHudLayer);
                ObjC.Release(ref mapPositionKey);
                ObjC.Release(ref mapScaleKey);
            }
            mapHudScreen?.Release();
        }
    }
}
