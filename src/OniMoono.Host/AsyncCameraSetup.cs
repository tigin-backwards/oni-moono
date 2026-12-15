using System;
using System.Threading.Tasks;
using HarmonyLib;
using OniMoono.Host.GameTweaks;
using OniMoono.Engine.Rendering;

namespace OniMoono.Host
{
    /// The async camera's game side (OniMoono.GameTweaks.AsyncCameraView, docs/tweaks/smooth-camera.md):
    /// checked and installed as a tweak is (TweakInstall, GameTweakNames.AsyncCamera) when it was
    /// asked for and the renderer runs it. Off, the engine's AsyncCamera stays closed.
    internal static class AsyncCameraSetup
    {
        /// Its patches are in (the Tweaks screen's mod overlaps list them).
        public static bool Installed { get; private set; }

        public static void Install()
        {
            if (!AsyncCamera.Requested) return;
            if (!AsyncCamera.Supported)
            {
                OniMoono.Engine.EngineLog.Engine("smooth camera: off (it needs Vulkan on Linux, or Vulkan with DXGI on Windows)");
                return;
            }
            Installed = TweakInstall.Guarded(GameTweakNames.AsyncCamera, Bind, () => GameTweaks.GameTweaks.TypedAssembly);
            if (!Installed)
            {
                AsyncCamera.ReadScene = null;
                AsyncCamera.CameraBindings = null;
                AsyncCamera.Supported = false;
            }
        }

        /// Also the check tool's install of it (TweakCheckTool.Installs), as with --smooth-camera on.
        internal static void Bind(Harmony harmony)
        {
            var type = GameTweaks.GameTweaks.TypedAssembly.GetType("OniMoono.GameTweaks.AsyncCameraView", true)!;
            var read = type.GetMethod("Read")!.CreateDelegate<Func<(int, int, int, int, int, int, int, float, float, float, float, UnityEngine.Camera, bool, int, int, UnityEngine.Vector4, UnityEngine.Vector4, UnityEngine.Vector4, bool, UnityEngine.Vector4, UnityEngine.Vector4, int)>>();
            AsyncCamera.CameraBindings = type.GetMethod("CameraBindings")!.CreateDelegate<Func<int[]>>();
            AsyncCamera.OverlayHistoryReady = type.GetMethod("OverlayHistoryReady")!.CreateDelegate<Func<bool>>();
            AsyncCamera.PreparedGuardScale = type.GetMethod("PreparedGuardScale")!.CreateDelegate<Func<float, float>>();
            AsyncCamera.OverlayTargets = type.GetMethod("ColoredOverlayTargets")!.CreateDelegate<Func<UnityEngine.RenderTexture[]>>();
            AsyncCamera.WorldCoverEffect = AccessTools.TypeByName("ClusterCoverPostFX");
            AsyncCamera.WorldGridEffect = AccessTools.TypeByName("GridCompositor");
            AsyncCamera.BorderTexture = type.GetMethod("BorderTexture")!.CreateDelegate<Func<(byte[], int, int)>>();
            AsyncCamera.BorderParameters = type.GetMethod("BorderParameters")!.CreateDelegate<Func<(UnityEngine.Vector4, float)>>();
            var drawSky = type.GetMethod("DrawMapSky")!.CreateDelegate<Func<UnityEngine.RenderTexture, float, bool>>();
            AsyncCamera.DrawSky = (target, scale) =>
            {
                using var capture = FrameRenderer.BeginColonyCapture(target, liveStack: true);
                return drawSky(target, scale);
            };
            var drawLead = type.GetMethod("DrawMapLead")!.CreateDelegate<Func<UnityEngine.RenderTexture, float, float, float, bool>>();
            AsyncCamera.DrawLead = (target, scale, x, y) =>
            {
                using var capture = FrameRenderer.BeginColonyCapture(target, liveStack: true);
                return drawLead(target, scale, x, y);
            };
            AsyncCamera.PreparedLead = type.GetMethod("PreparedLead")!.CreateDelegate<Func<UnityEngine.Vector3>>();
            type.GetField("LeadScale")!.SetValue(null, (Func<float>)(() => AsyncCamera.LeadScale));
            type.GetField("ShownMotion")!.SetValue(null, (Func<double, UnityEngine.Vector4, (UnityEngine.Vector4, float)?>)((t, zoom) => AsyncCamera.ShownMotion(t, zoom)));
            type.GetField("ShownRelease")!.SetValue(null, (Func<double, UnityEngine.Vector4, (UnityEngine.Vector4, float)?>)((t, zoom) => AsyncCamera.ShownRelease(t, zoom)));
            type.GetField("ShownAfterGrab")!.SetValue(null, (Func<double, float, (UnityEngine.Vector4, float, bool, bool)?>)AsyncCamera.ShownAfterGrab);
            type.GetField("LauncherGrips")!.SetValue(null, (Func<bool>)(() => AsyncCamera.LauncherGrips));
            type.GetField("CopyReadback")!.SetValue(null, (Func<UnityEngine.Rendering.AsyncGPUReadbackRequest, Task<byte[]>>)UnityEngine.Rendering.AsyncGPUReadback.CopyOffThread);
            AsyncCamera.PanKeyTime = type.GetMethod("PanKeyTime")!.CreateDelegate<Func<int, (double, double)>>();
            AsyncCamera.HoverRoot = type.GetMethod("HoverRoot")!.CreateDelegate<Func<UnityEngine.Transform>>();
            var captureOverview = type.GetMethod("CaptureOverview")!.CreateDelegate<Func<(Task<byte[]>, int, int)>>();
            AsyncCamera.SpaceBottom = type.GetMethod("SpaceBottom")!.CreateDelegate<Func<int?>>();
            AsyncCamera.CaptureOverview = () =>
            {
                using var capture = FrameRenderer.BeginColonyCapture();
                return captureOverview();
            };
            AsyncCamera.ReadScene = () =>
            {
                var (session, world, overlay, x, y, width, height, cx, cy, size, aspect, camera, panning, panX, panY, flight, pan, limits, wheel, law, lawTarget, keys) = read();
                AsyncCamera.WorldCamera = camera;
                // A held key the game hears while its window has no focus comes from input that
                // does not go through the window (the e2e driver's): the window system lets real
                // keys go when the focus leaves, so only those keep panning.
                keysWithoutFocus = !UnityEngine.Application.isFocused && (panX != 0 || panY != 0);
                double sampleTime = OniMoono.Desktop.Gl.RemotePresent.CameraTime();
                return new(session, world, overlay, new(x, y, width, height), new(cx, cy, size), aspect, panning, panX, panY,
                    new(flight.x, flight.y, flight.z), flight.w, sampleTime, AsyncCamera.ReleaseSequence, pan,
                    new(limits.x, limits.y, limits.z, limits.w), wheel, UnityEngine.Screen.height, WallClockPan(), law, lawTarget, keysWithoutFocus,
                    keys, OniMoono.Desktop.Gl.RemotePresent.InputSequence);
            };
            type.GetMethod("Install")!.Invoke(null, [harmony, (Action<string>)AsyncCamera.StandDown, (Action<bool>)AsyncCamera.NativeProjection, (Action<float, float>)AsyncCamera.ConstrainGrip, (Func<UnityEngine.Vector2?>)AsyncCamera.TakeRelease, (Action)AsyncCamera.AcceptRelease,
                (Func<bool>)(() => AsyncCamera.NeedsBackground), (Func<bool, float>)(colors => AsyncCamera.Open &&
                    AsyncCamera.NativeView != null ? AsyncCamera.PlanGuard(AsyncCamera.ReadScene(), colors) : 0),
                AsyncCamera.GuardMargin, (Func<bool>)(() => AsyncCamera.SeparateBorder),
                (Action<UnityEngine.MaterialPropertyBlock, bool, bool>)((block, first, orbital) =>
                    block.ColonyOrbitalBackdrop = (first || block.ColonyOrbitalBackdrop) && orbital), (Func<bool>)WallClockPan,
                (Func<int, (double, double)>)OniMoono.Desktop.Gl.RemotePresent.KeyTimes,
                (Func<double>)OniMoono.Desktop.Gl.RemotePresent.CameraTime]);
            var releaseScene = type.GetMethod("ReleaseScene")!.CreateDelegate<Action>();
            OniMoono.Engine.SceneLoader.LoadStarting += _ =>
            {
                releaseScene();
                AsyncCamera.WorldCamera = null;
                AsyncCamera.ReleaseBackground();
            };
        }

        static bool keysWithoutFocus;

        static bool WallClockPan() => AsyncCamera.Open && AsyncCamera.NativeView != null && (UnityEngine.Application.isFocused || keysWithoutFocus);
    }
}
