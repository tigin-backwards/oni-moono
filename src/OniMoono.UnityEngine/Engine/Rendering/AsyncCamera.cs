using System;
using UnityEngine;

namespace OniMoono.Engine.Rendering
{
    // ONI owns the world camera. Only the game thread touches Unity objects.
    internal static class AsyncCamera
    {
        public readonly record struct Area(float Left, float Bottom, float Width, float Height)
        {
            public bool Valid => Width > 0 && Height > 0;
            public bool Covers(Area other) => Valid && other.Valid && Left <= other.Left && Bottom <= other.Bottom &&
                Left + Width >= other.Left + other.Width && Bottom + Height >= other.Bottom + other.Height;
        }

        public readonly record struct Pose(float X, float Y, float Size)
        {
            public Area View(float aspect) => new(X - Size * aspect, Y - Size, 2 * Size * aspect, 2 * Size);
        }

        public readonly record struct Scene(int Session, int World, int Overlay, Area Bounds, Pose Camera, float Aspect, bool Panning = false, int PanX = 0, int PanY = 0, Pose FlightTarget = default, float FlightSpeed = 0, double SampleTime = 0, int ReleaseSequence = 0, Vector4 KeyPan = default, Area PanLimits = default, bool WheelZoom = false, int PixelHeight = 0, bool WallClockPan = false);

        public static Func<Transform> HoverRoot;
        public static Func<(byte[] Pixels, int Width, int Height)> BorderTexture;
        public static Func<(Vector4 Bounds, float Strength)> BorderParameters;
        public static (byte[] Pixels, int Width, int Height) WarningPattern;
        public static bool OverlayActive => scene.Overlay != 0;
        // An overlay also colors the map-edge hatching. Keep its final color in the world image.
        public static bool SeparateBorder => (!OverlayActive || CapturingSky) && WarningPattern.Pixels != null && (SeparateWorld || CapturingSky ||
            WhiteBackdrop || GuardDarkBackdrop || CapturingAtlas);
        public static Func<(byte[] Pixels, int Width, int Height)> CaptureOverview;
        public sealed record Overview(byte[] Pixels, int Width, int Height, float SkyBottom);
        public static Func<RenderTexture, float, bool> DrawSky;
        public static Func<RenderTexture[]> OverlayTargets;
        public static Func<bool> OverlayHistoryReady;
        public static Func<float, float> PreparedGuardScale;
        public static bool HistoryReady => OverlayHistoryReady?.Invoke() ?? true;
        public static bool SkyHasMaterialMask { get; private set; }
        public static bool CapturingSky { get; private set; }
        public static bool CapturingAtlas { get; private set; }
        public static RenderTexture SkyLayer, WhiteLayer, GuardDark, GuardLight, GuardSky;
        // A new photograph can have the same camera and different pixels. Only a
        // complete set of references gets a revision that the presenter can reuse.
        public readonly record struct GuardCapture(Pose Camera, long Revision, int Frame);
        public static GuardCapture Guard { get; private set; }
        static long guardSequence;
        internal const float GuardMargin = 1.28f, FullGuardScale = 1.65f;
        static Pose guardSource, lastColorCamera;
        static bool guardHasMaterialMask;
        public static bool GuardDarkBackdrop { get; private set; }
        public static bool WhiteBackdrop { get; private set; }
        public static int SkyFrame = -1;
        public static bool SeparateWorld => Open && !CapturingSky && NativeView != null && SkyFrame == Time.frameCount;

        // Bound how far ahead to prepare while retaining the same pixel budget.
        internal static float GuardTravel(Pose camera, Pose previous, Pose target, float aspect)
        {
            // A zoom moves the camera to hold its cursor anchor. A discontinuous jump also
            // says nothing about where the next pan will go.
            if (previous.Size != camera.Size || camera.Size <= 0 || aspect <= 0 ||
                Math.Abs(camera.X - previous.X) > camera.Size * aspect || Math.Abs(camera.Y - previous.Y) > camera.Size)
                return 0;
            float dx = target.Size > 0 ? target.X - camera.X : camera.X - previous.X;
            float dy = target.Size > 0 ? target.Y - camera.Y : camera.Y - previous.Y;
            return Math.Min(FullGuardScale - GuardMargin, Math.Max(Math.Abs(dx) / aspect, Math.Abs(dy)) / camera.Size);
        }

        public static float PlanGuard(Scene next, bool prepareColors)
        {
            if (!next.Bounds.Valid || !SkyVisible(next)) return 0;
            bool current = Guard.Revision != 0 && scene.Session == next.Session &&
                scene.World == next.World && scene.Bounds == next.Bounds && scene.Aspect == next.Aspect && scene.Overlay == next.Overlay;
            var previousColor = prepareColors ? lastColorCamera : default;
            if (prepareColors) lastColorCamera = next.Camera;
            return current ? PlanGuard(next.Camera, guardSource, Guard.Camera, next.FlightTarget, next.Aspect, previousColor) : FullGuardScale;
        }

        internal static float PlanGuard(Pose camera, Pose source, Pose photograph, Pose flightTarget, float aspect, Pose previousColor = default)
        {
            // ONI updates overlay colors before moving the camera. Keep a margin of valid
            // cells during travel, without changing animation visibility just to paint them.
            if (previousColor.Size > 0 && previousColor != camera)
            {
                float travel = GuardTravel(camera, previousColor, default, aspect);
                if (travel > 0) return FullGuardScale + travel;
            }
            float flight = flightTarget.Size > 0 ? GuardTravel(camera, source, flightTarget, aspect) : 0;
            float requested = FullGuardScale + flight, margin = GuardMargin + flight;
            var stored = photograph.View(aspect);
            if (!stored.Covers((camera with { Size = camera.Size * margin }).View(aspect)) ||
                photograph.Size > 2.4f * camera.Size) return requested;
            if (flight > 0)
            {
                var target = flightTarget.View(aspect);
                var next = (camera with { Size = camera.Size * requested }).View(aspect);
                if (!stored.Covers(target) && next.Covers(target))
                    return requested;
            }
            return 0;
        }

        static bool SkyVisible(Scene next)
        {
            var view = next.Camera.View(next.Aspect);
            return !next.Bounds.Covers(view) || CurrentBackground(next) is not { } terrain ||
                view.Bottom + view.Height >= terrain.SkyBottom;
        }

        public static Type WorldCoverEffect, WorldGridEffect;

        static readonly int fogScale = Shader.PropertyToID("_FogOfWarScale");

        public static void PrepareSky()
        {
            SkyFrame = -1;
            if (!Open || NativeView == null || DrawSky == null)
            {
                if (SkyLayer) { UnityEngine.Object.Destroy(SkyLayer); SkyLayer = null; }
                if (WhiteLayer) { UnityEngine.Object.Destroy(WhiteLayer); WhiteLayer = null; }
                if (GuardDark) { UnityEngine.Object.Destroy(GuardDark); GuardDark = null; }
                if (GuardLight) { UnityEngine.Object.Destroy(GuardLight); GuardLight = null; }
                if (GuardSky) { UnityEngine.Object.Destroy(GuardSky); GuardSky = null; }
                Guard = default;
                return;
            }
            int width = Screen.width, height = Screen.height;
            if (width <= 0 || height <= 0 || !SkyVisible(scene)) return;
            if (!SkyLayer || SkyLayer.width != width || SkyLayer.height != height)
            {
                if (SkyLayer) UnityEngine.Object.Destroy(SkyLayer);
                if (WhiteLayer) UnityEngine.Object.Destroy(WhiteLayer);
                if (GuardDark) UnityEngine.Object.Destroy(GuardDark);
                if (GuardLight) UnityEngine.Object.Destroy(GuardLight);
                if (GuardSky) { UnityEngine.Object.Destroy(GuardSky); GuardSky = null; }
                Guard = default;
                GuardDark = ColorReference(Math.Max(1, width / 2), Math.Max(1, height / 2));
                GuardLight = ColorReference(GuardDark.width, GuardDark.height);
                SkyLayer = ColorReference(width, height);
                WhiteLayer = ColorReference(width, height);
            }
            try
            {
                // Keep a wider local photograph around the viewport for short pans beyond the last
                // frame, including the warning band above the colony and the biome silhouette.
                // A late camera move can invalidate the geometry ONI submitted for this frame.
                // Conversely, a finished submission can be photographed immediately.
                float scale = PreparedGuardScale?.Invoke((float)GuardDark.width / GuardDark.height) ?? 0;
                if (scale >= GuardMargin && !CaptureGuard(scale)) return;
                bool overlay = OverlayActive;
                if (!DrawReference(WhiteLayer, 1, overlay)) return;
                GuardDarkBackdrop = WhiteBackdrop = false;
                if (DrawIsolatedSky(SkyLayer, 1))
                {
                    if (overlay && guardHasMaterialMask != SkyHasMaterialMask) Guard = default;
                    SkyFrame = Time.frameCount;
                }
            }
            finally { GuardDarkBackdrop = CapturingSky = WhiteBackdrop = false; }
        }

        // Full-screen effects write here after geometry has been rendered. A new picture
        // must be able to replace every pixel, including a preceding overlay's silhouettes.
        internal static RenderTexture ColorReference(int width, int height) =>
            new(width, height, 0, RenderTextureFormat.ARGB32);

        static bool CaptureGuard(float scale)
        {
            Guard = default;
            GuardDarkBackdrop = !OverlayActive;
            if (!DrawSky(GuardDark, scale)) return false;
            if (!DrawReference(GuardLight, scale, OverlayActive)) return false;
            GuardDarkBackdrop = WhiteBackdrop = false;
            if (OverlayActive)
            {
                if (!GuardSky) GuardSky = ColorReference(GuardDark.width, GuardDark.height);
                if (!DrawIsolatedSky(GuardSky, scale)) return false;
            }
            guardSource = scene.Camera;
            Guard = new(guardSource with { Size = guardSource.Size * scale }, ++guardSequence, Time.frameCount);
            return true;
        }

        static bool DrawReference(RenderTexture target, float scale, bool overlay)
        {
            WhiteBackdrop = !overlay;
            GuardDarkBackdrop = overlay;
            if (!DrawSky(target, scale)) return false;
            // ONI's final overlay is opaque. Preserve the world camera's own alpha
            // before the isolated sky reuses its attachments.
            if (overlay && OverlayTargets?.Invoke() is { } targets)
                GraphicsDevice.Current.CaptureColonyMask(target, targets[0], worldCoverage: true);
            return true;
        }

        // Geometry and the world-space visibility mask are in the foreground references.
        // The actual color-graded sky must also cover newly exposed screen pixels.
        internal static bool DrawIsolatedSky(RenderTexture target, float scale)
        {
            float fog = Shader.GetGlobalFloat(fogScale);
            try
            {
                CapturingSky = true;
                Shader.SetGlobalFloat(fogScale, 1);
                if (!DrawSky(target, scale)) return false;
                var material = OverlayActive ? OverlayTargets?.Invoke()?[2] : null;
                if (material)
                    GraphicsDevice.Current.CaptureColonyMask(target, material, worldCoverage: false);
                if (scale == 1) SkyHasMaterialMask = material;
                else guardHasMaterialMask = material;
                return true;
            }
            finally { CapturingSky = false; Shader.SetGlobalFloat(fogScale, fog); }
        }

        static int Rgb(byte[] image, int i) => image[i] | image[i + 1] << 8 | image[i + 2] << 16;

        // Two renders with identical foreground and different backdrops give the fraction
        // of background transmitted by each pixel, including glass, gas and the map edge.
        internal static Overview BuildOverview(byte[] dark, byte[] light, int w, int h, Area bounds)
        {
            var votes = new System.Collections.Generic.Dictionary<long, int>();
            long reference = 0;
            int count = 0;
            for (int i = 0; i < dark.Length; i += 4 * 149)
            {
                if (light[i] - dark[i] < 80 || light[i + 1] - dark[i + 1] < 80 || light[i + 2] - dark[i + 2] < 80) continue;
                long key = ((long)Rgb(light, i) << 24) | (uint)Rgb(dark, i);
                votes.TryGetValue(key, out int seen);
                votes[key] = ++seen;
                if (seen > count) { count = seen; reference = key; }
            }
            int black = (int)(reference & 0xffffff), white = count == 0 ? 0xffffff : (int)(reference >> 24);
            int br = black & 255, bg = (black >> 8) & 255, bb = black >> 16;
            int dr = (white & 255) - br, dg = ((white >> 8) & 255) - bg, db = (white >> 16) - bb;
            float inverse = 1f / (dr * dr + dg * dg + db * db);
            // Calibration accepts only positive contrast in all three channels.
            // The GPU uses the same two-code-value rounding allowance.
            float invR = 1f / dr, invG = 1f / dg, invB = 1f / db;
            int first = h;
            for (int i = 0; i < dark.Length; i += 4)
            {
                int r = light[i] - dark[i], g = light[i + 1] - dark[i + 1], b = light[i + 2] - dark[i + 2];
                float t = Math.Min((r * dr + g * dg + b * db) * inverse,
                    Math.Min((r + 2) * invR, Math.Min((g + 2) * invG, (b + 2) * invB)));
                if (t <= .012f) { dark[i + 3] = 255; continue; }
                if (first == h) first = i / (4 * w);
                if (t >= .988f) { dark[i] = dark[i + 1] = dark[i + 2] = dark[i + 3] = 0; continue; }
                dark[i] = (byte)Math.Clamp(MathF.Round(dark[i] - br * t), 0, 255);
                dark[i + 1] = (byte)Math.Clamp(MathF.Round(dark[i + 1] - bg * t), 0, 255);
                dark[i + 2] = (byte)Math.Clamp(MathF.Round(dark[i + 2] - bb * t), 0, 255);
                dark[i + 3] = (byte)MathF.Round(255 * (1 - t));
            }
            return new(dark, w, h, bounds.Bottom + first * bounds.Height / h - 4);
        }
        public static Overview Background;
        static (int Session, int World, Area Bounds, float Aspect)? backgroundKey;
        static (int Session, int World, Area Bounds, float Aspect)? pendingBackground;
        static int captureAttempts;
        public static bool NeedsBackground => Open && NativeView != null && !OverlayActive &&
            backgroundKey != (scene.Session, scene.World, scene.Bounds, scene.Aspect);

        public static void PrepareBackground()
        {
            if (!NeedsBackground || CaptureOverview == null) return;
            var key = (scene.Session, scene.World, scene.Bounds, scene.Aspect);
            if (pendingBackground != key) { pendingBackground = key; captureAttempts = 0; }
            captureAttempts++;
            Background = null;
            try
            {
                if (WarningPattern.Pixels == null && BorderTexture != null) WarningPattern = BorderTexture();
                CapturingAtlas = true;
                var (pixels, w, h) = CaptureOverview();
                if (pixels != null && pixels.Length == (long)w * h * 4)
                {
                    WhiteBackdrop = true;
                    var (white, sw, sh) = CaptureOverview();
                    if (sw == w && sh == h && white?.Length == pixels.Length)
                        Background = BuildOverview(pixels, white, w, h, scene.Bounds);
                    backgroundKey = key;
                }
                else if (captureAttempts >= 3)
                {
                    // A mod can replace one of the world's rendering passes. Never
                    // request expensive full-world geometry every frame in that case.
                    backgroundKey = key;
                    EngineLog.Engine("async camera: full-world geometry unavailable; using captured views");
                }
            }
            catch (Exception e) { backgroundKey = key; EngineLog.Engine($"async camera: overview capture unavailable: {e.Message}"); }
            finally { CapturingAtlas = WhiteBackdrop = false; }
        }

        public static Overview CurrentBackground(Scene s) =>
            backgroundKey == (s.Session, s.World, s.Bounds, s.Aspect) ? Background : null;

        public static bool Requested;
        /// The running renderer's presenter can show the async camera, asked for or not (the
        /// Tweaks screen locks its row otherwise): Vulkan on Linux, Vulkan through DXGI on
        /// Windows, Metal.
        public static bool Capable;
        public static Func<Scene> ReadScene;

        /// Off for the rest of the session (a mod patches what it relies on): logged once.
        public static void StandDown(string why)
        {
            if (!Supported) return;
            Supported = false;
            EngineLog.Engine($"async camera: off ({why})");
        }
        public static volatile bool Supported;
        public static bool Open => Supported && inColony;
        static volatile bool inColony;
        public static volatile int RefreshHz = 60;
        static readonly object gate = new();
        static Scene scene;
        internal static ref readonly Scene RenderedScene => ref scene;
        internal static int RenderGeneration => generation;
        static int generation;
        static Area presented, arrival;
        static double arrivalStart, arrivalDuration;
        // Only the input thread uses this snapshot, from one poll through the game update.
        static (int Generation, Area View, Area Source) pointer;

        public static int Observe(Scene next)
        {
            lock (gate)
            {
                bool changedView = scene.Session != next.Session || scene.World != next.World ||
                    scene.Bounds != next.Bounds || scene.Aspect != next.Aspect;
                if (changedView || scene.Overlay != next.Overlay)
                    Guard = default;
                // Changing the coloring of a tile does not move it under the cursor.
                // The old complete picture remains presentable until the new one arrives.
                if (changedView)
                {
                    generation++;
                    grip = default;
                    releasePending = false;
                    releaseCenter = null;
                    presented = default;
                }
                scene = next;
                inColony = next.Bounds.Valid;
                return generation;
            }
        }

        public static bool Current(int version)
        {
            lock (gate) return Open && version == generation;
        }

        public static void Presented(int version, Area view, Area target = default, double start = 0, double duration = 0)
        {
            lock (gate)
                if (Open && version == generation)
                    (presented, arrival, arrivalStart, arrivalDuration) = (view, target, start, duration);
        }

        public readonly record struct Grip(int Button, float X, float Y);
        static Grip grip;
        static Vector2? releaseCenter;
        static bool releasePending, releaseAccepted;

        public static void AcceptRelease()
        {
            if (!Open) return;
            lock (gate) if (releasePending) releaseAccepted = true;
        }
        public static int ReleaseSequence { get; private set; }

        public static Vector2? TakeRelease()
        {
            if (!Open) return null;
            lock (gate)
            {
                var center = releaseAccepted ? releaseCenter : null;
                releaseCenter = null;
                if (releasePending) ReleaseSequence++;
                releasePending = false;
                return center;
            }
        }
        public static Func<(int Generation, Area View, Area Source)> NativeView;

        public static void GripButton(int button, bool down, float u, float v, bool focused = true)
        {
            var snap = PointerSnapshot();
            lock (gate)
            {
                if (!down)
                {
                    if (grip.Button == button)
                    {
                        releasePending = true;
                        releaseAccepted = scene.Panning;
                        if (focused && Open && snap.Generation == generation && snap.View.Valid && NativeView != null)
                            releaseCenter = new(grip.X - (u - .5f) * snap.View.Width, grip.Y - (v - .5f) * snap.View.Height);
                        grip = default;
                    }
                    return;
                }
                if (!focused || snap.Generation != generation || !snap.View.Valid) return;
                grip = new(button, snap.View.Left + u * snap.View.Width, snap.View.Bottom + v * snap.View.Height);
            }
        }

        public static void ConstrainGrip(float dx, float dy)
        {
            if (!Open) return;
            lock (gate)
                if (grip.Button != 0) grip = grip with { X = grip.X + dx, Y = grip.Y + dy };
        }

        public static Grip ActiveGrip(int version)
        {
            lock (gate) return generation == version && scene.Panning ? grip : default;
        }

        public static (int Generation, Area View, Area Source) PointerSnapshot()
        {
            var native = NativeView?.Invoke();
            lock (gate)
            {
                if (native is { } n && n.Generation == generation && n.View.Valid) return n;
                if (arrivalDuration <= 0 || !presented.Valid) return (generation, presented, default);
                double now = (double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;
                return (generation, CompositedView(presented, arrival, (now - arrivalStart) / arrivalDuration), arrival);
            }
        }

        // The window server interpolates screen translation and scale. For a zoom,
        // their inverse projection is not a linear interpolation of the world rect.
        internal static Area CompositedView(Area from, Area target, double progress)
        {
            if (progress <= 0) return from;
            if (progress >= 1) return target;
            float t = (float)(progress * from.Height / ((1 - progress) * target.Height + progress * from.Height));
            return new(from.Left + (target.Left - from.Left) * t, from.Bottom + (target.Bottom - from.Bottom) * t,
                from.Width + (target.Width - from.Width) * t, from.Height + (target.Height - from.Height) * t);
        }

        public static void LatchPointer((int Generation, Area View, Area Source) snapshot) => pointer = snapshot;

        public static Camera WorldCamera;
        [ThreadStatic] static int nativeProjectionDepth;
        public static void NativeProjection(bool enter) => nativeProjectionDepth += enter ? 1 : -1;

        // Only the world camera's cursor queries use the displayed view. UI cameras, off-cursor
        // geometry, and the game's own camera steering keep their native projection.
        public static Vector3 PickPixel(Camera camera, Vector3 pixel)
        {
            if (nativeProjectionDepth != 0 || !ReferenceEquals(camera, WorldCamera) || FrameRenderer.Current is not null) return pixel;
            var mouse = Input.mousePosition;
            if (mouse.x != pixel.x || mouse.y != pixel.y) return pixel;
            var viewport = camera.ScreenToViewportPoint(pixel);
            var held = NativeView == null ? default : ActiveGrip(pointer.Generation);
            var (valid, x, y) = held.Button != 0 ? (true, held.X, held.Y) : WorldPoint(viewport.x, viewport.y);
            if (!valid) return pixel;
            var screen = camera.Data.WorldToScreen(new Vector3(x, y, 0));
            return new Vector3(screen.x, screen.y, pixel.z);
        }

        // PickPixel's inverse, so UI placed over a world object (WorldToScreenPoint) lands where
        // the displayed view shows it and WorldToScreenPoint(ScreenToWorldPoint(mouse)) is the
        // mouse. The same cameras and scopes keep their native projection. `screen`: the native
        // pixel; its depth is kept.
        public static Vector3 ShownPixel(Camera camera, Vector3 world, Vector3 screen)
        {
            if (nativeProjectionDepth != 0 || !ReferenceEquals(camera, WorldCamera) || FrameRenderer.Current is not null) return screen;
            var (version, view, _) = pointer;
            if (!view.Valid || !Current(version)) return screen;
            var shown = camera.ViewportToScreenPoint(new Vector3((world.x - view.Left) / view.Width, (world.y - view.Bottom) / view.Height, 0));
            return new Vector3(shown.x, shown.y, screen.z);
        }

        public static (bool Valid, float X, float Y) WorldPoint(float screenX, float screenY)
        {
            var (version, view, _) = pointer;
            if (!Open || !view.Valid || !Current(version)) return default;
            float x = view.Left + screenX * view.Width, y = view.Bottom + screenY * view.Height;
            return (true, x, y);
        }
    }

    // A render snapshot supplies one trajectory on the monotonic display clock. Native
    // presentation evaluates these same coefficients during GC, without entering managed code.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal readonly record struct CameraTrajectory(double Start, double Duration, AsyncCamera.Pose From,
        AsyncCamera.Pose To, float PanRate, float ZoomRate, float DriveX, float DriveY, float DriveTime,
        float ZoomAnchorX, float ZoomAnchorY, AsyncCamera.Area Limits, float Aspect, float ZoomBias)
    {
        // A fresh wheel detent changes the destination immediately. Carry the incoming velocity
        // across the change, then converge to the usual ONI curve with a 20 ms time constant.
        // Analytic integration makes the transition independent of game or screen cadence.
        internal const double WheelBlendRate = 50;

        public float WheelBiasAt(double now) => ZoomBias == 0 || now >= Start + Duration ? 0 :
            (float)(ZoomBias * Math.Exp(-(ZoomRate + WheelBlendRate) * Math.Max(0, now - Start)));

        public AsyncCamera.Pose At(double now)
        {
            double age = Math.Max(0, now - Start);
            if (age <= 0 && Duration > 0) return From;
            double pan = 1, zoom = 1, travel = DriveTime;
            if (age < Duration)
            {
                double linear = age / Duration;
                zoom = ZoomRate > 0 ? 1 - Math.Exp(-ZoomRate * age) : linear;
                pan = PanRate == ZoomRate ? zoom : PanRate > 0 ? 1 - Math.Exp(-PanRate * age) : linear;
                if (DriveTime > 0)
                {
                    // ONI's unspent keyPanDelta is a moving destination while the key is held.
                    // Integrate dx/dt = rate * (destination + speed*t - x). Once the input
                    // budget is spent, follow its finite endpoint just like a released key.
                    travel = age <= DriveTime ? age - pan / PanRate :
                        DriveTime - (Math.Exp(-PanRate * (age - DriveTime)) - (1 - pan)) / PanRate;
                }
            }
            double size = From.Size + (To.Size - From.Size) * zoom;
            if (ZoomBias != 0 && age < Duration)
                size += ZoomBias * (1 - zoom) * (1 - Math.Exp(-WheelBlendRate * age)) / WheelBlendRate;
            double anchored = (From.Size - size) - (From.Size - To.Size) * pan;
            float x = (float)(From.X + (To.X - From.X) * pan + DriveX * travel + ZoomAnchorX * anchored);
            float y = (float)(From.Y + (To.Y - From.Y) * pan + DriveY * travel + ZoomAnchorY * anchored);
            float my = .34f * (float)size, mx = my * Aspect;
            if (Limits.Valid && 2 * mx <= Limits.Width && 2 * my <= Limits.Height)
            {
                // CameraController.ConstrainToWorld uses the inner 34% of the viewport
                // and admits the top ten percent beyond the world's upper Y coordinate.
                x = Math.Clamp(x, Limits.Left + mx, Limits.Left + Limits.Width - mx);
                y = Math.Clamp(y, Limits.Bottom + my, (Limits.Bottom + Limits.Height) * 1.1f - my);
            }
            return new(x, y, (float)size);
        }
    }

    internal sealed class AsyncCameraMotion
    {
        // NormalCamUpdate accepts at most ten 60 Hz input steps in a single update. A held key
        // may advance during a missing frame only as far as the game can subsequently accept.
        const float MaximumDriveTime = 10f / 60;
        int generation = -1, frame = -1;
        double lastSample;
        AsyncCamera.Scene last;
        bool wasKeyboard;
        public CameraTrajectory Path { get; private set; }
        public bool Moving { get; private set; }
        public double Remaining(double now) => Moving ? Math.Max(0, Path.Start + Path.Duration - now) : 0;

        public AsyncCamera.Pose Sample(int version, int number, AsyncCamera.Pose camera, double now) =>
            Sample(version, number, new AsyncCamera.Scene(0, 0, 0, default, camera, 1), now);

        public AsyncCamera.Pose Sample(int version, int number, AsyncCamera.Scene scene, double now)
        {
            var camera = scene.Camera;
            if (version != generation || frame != number)
            {
                bool newWorld = version != generation || frame < 0;
                bool flight = scene.FlightTarget.Size > 0 && scene.FlightSpeed > 0;
                bool wasFlying = last.FlightTarget.Size > 0 && last.FlightSpeed > 0;
                double stamp = scene.SampleTime > 0 ? scene.SampleTime : now;
                bool movedFar = Math.Abs(camera.X - last.Camera.X) > camera.Size || Math.Abs(camera.Y - last.Camera.Y) > camera.Size;
                if (movedFar && !newWorld && last.WallClockPan && (last.PanX != 0 || last.PanY != 0))
                {
                    var expected = Path.At(stamp);
                    movedFar = Math.Abs(camera.X - expected.X) > camera.Size || Math.Abs(camera.Y - expected.Y) > camera.Size;
                }
                bool cut = newWorld || (!flight && !wasFlying &&
                    (movedFar ||
                    camera.Size > 1.5f * last.Camera.Size || last.Camera.Size > 1.5f * camera.Size));
                bool released = !newWorld && (scene.ReleaseSequence != last.ReleaseSequence || last.Panning && !scene.Panning);
                var pan = scene.KeyPan;
                // Below 1/32 of an output pixel, snap to the endpoint and let the display sleep.
                double epsilon = 2 * camera.Size / (32d * (scene.PixelHeight > 0 ? scene.PixelHeight : 1440));
                bool keyboard = !scene.Panning && !released && pan.z > 0 &&
                    (scene.PanX != 0 || scene.PanY != 0 || Math.Abs(pan.x) + Math.Abs(pan.y) > epsilon);
                bool controlled = keyboard || flight;
                if (cut || released || controlled || camera != last.Camera || last.Panning != scene.Panning ||
                    (scene.Panning && scene.PanLimits != last.PanLimits) || wasFlying || keyboard != wasKeyboard)
                {
                    var origin = cut ? camera : Path.At(now);
                    if (released && AsyncCamera.NativeView?.Invoke() is { } view && view.Generation == version && view.View.Valid)
                        origin = new(view.View.Left + view.View.Width * .5f, view.View.Bottom + view.View.Height * .5f, view.View.Height * .5f);
                    var target = flight ? scene.FlightTarget : camera;
                    // If ONI reaches the destination first, finish the outstanding fraction
                    // of a zoom on its original curve instead of jumping to an idle frame.
                    bool settlingZoom = !flight && !cut && !released && !scene.Panning && Path.ZoomRate > 0 &&
                        Math.Abs(target.Size - Path.To.Size) < camera.Size * .0002f;
                    float zoomRate = flight ? scene.FlightSpeed : settlingZoom ? Path.ZoomRate : 0;
                    float panRate = keyboard ? pan.z : zoomRate;
                    float vx = keyboard ? scene.PanX * pan.w : 0, vy = keyboard ? scene.PanY * pan.w : 0;
                    float driveTime = 0, anchorX = 0, anchorY = 0, bias = 0;
                    if (flight && (scene.WheelZoom || keyboard) && Math.Abs(camera.Size - target.Size) > camera.Size * .00001f)
                    {
                        anchorX = (target.X - camera.X) / (camera.Size - target.Size);
                        anchorY = (target.Y - camera.Y) / (camera.Size - target.Size);
                    }
                    if (flight && scene.WheelZoom && last.WheelZoom && wasFlying && !cut)
                    {
                        float delta = target.Size - origin.Size;
                        bias = Path.WheelBiasAt(now);
                        if (target.Size != Path.To.Size || zoomRate != Path.ZoomRate)
                        {
                            float speed = Path.ZoomRate * (Path.To.Size - origin.Size) + bias;
                            // A reversal starts toward the new destination without running past
                            // the point where it was requested. A retarget cannot overshoot it.
                            float maxSpeed = (float)(zoomRate + CameraTrajectory.WheelBlendRate) * Math.Abs(delta);
                            speed = Math.Sign(delta) * Math.Clamp(speed * Math.Sign(delta), 0, maxSpeed);
                            bias = speed - zoomRate * delta;
                        }
                        if (Math.Abs(bias) < epsilon * CameraTrajectory.WheelBlendRate) bias = 0;
                    }
                    if (keyboard)
                    {
                        float horizon = scene.WallClockPan ? float.PositiveInfinity : MaximumDriveTime;
                        float lead = (float)Math.Clamp(now - stamp, 0, horizon);
                        driveTime = vx == 0 && vy == 0 ? 0 : horizon - lead;
                        target = target with { X = target.X + pan.x + vx * lead, Y = target.Y + pan.y + vy * lead };
                    }
                    double duration = Math.Clamp(stamp - lastSample, 1.0 / 240, .1);
                    if (panRate > 0 || zoomRate > 0)
                    {
                        double sizeDistance = Math.Abs(target.Size - origin.Size) + Math.Abs(bias) / CameraTrajectory.WheelBlendRate;
                        double panDistance = Math.Max(Math.Abs(target.X - origin.X), Math.Abs(target.Y - origin.Y)) +
                            (Math.Max(Math.Abs(vx), Math.Abs(vy)) * driveTime) + sizeDistance * Math.Max(Math.Abs(anchorX), Math.Abs(anchorY));
                        double panEnd = panRate > 0 ? driveTime + DecayTime(panDistance, panRate, epsilon) : 0;
                        double zoomEnd = zoomRate > 0 ? DecayTime(sizeDistance * Math.Max(1, scene.Aspect), zoomRate, epsilon) : 0;
                        duration = Math.Max(panEnd, zoomEnd);
                    }
                    if (origin == target && driveTime == 0) duration = 0;
                    Path = new(now, duration, origin, target, panRate, zoomRate, vx, vy, driveTime, anchorX, anchorY,
                        controlled || scene.Panning ? scene.PanLimits : default, scene.Aspect, bias);
                }
                (generation, frame, lastSample, last) = (version, number, stamp, scene);
                wasKeyboard = keyboard;
            }
            Moving = now < Path.Start + Path.Duration;
            return Path.At(now);
        }

        static double DecayTime(double distance, float rate, double epsilon) =>
            distance <= epsilon ? 0 : Math.Log(distance / epsilon) / rate;
    }
}
