using System;
using System.Collections.Generic;
using System.Threading.Tasks;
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

        // ONI's camera state after the frame, for CameraTrajectory's rule: KeyPan is keyPanDelta
        // (x, y), keyPanningEasing and keyPanningSpeed / 20 (default: not NormalCamUpdate's
        // camera); Law the frame's unscaledDeltaTime, smoothDt and the zoom's point under the
        // cursor ((u - .5) * 2 * aspect, (v - .5) * 2); LawTarget targetPos (x, y),
        // targetOrthographicSize and the zoom speed; WheelZoom is !isTargetPosSet. FlightTarget is
        // where the motion ends (PlanGuard's). CameraKeys: held pan keys move the camera (1), the
        // wheel zooms it (2); InputSequence: the sandbox launcher's number of the last key or wheel
        // event taken (RemotePresent.InputSequence).
        public readonly record struct Scene(int Session, int World, int Overlay, Area Bounds, Pose Camera, float Aspect, bool Panning = false, int PanX = 0, int PanY = 0, Pose FlightTarget = default, float FlightSpeed = 0, double SampleTime = 0, int ReleaseSequence = 0, Vector4 KeyPan = default, Area PanLimits = default, bool WheelZoom = false, int PixelHeight = 0, bool WallClockPan = false, Vector4 Law = default, Vector4 LawTarget = default, bool KeysWithoutFocus = false, int CameraKeys = 0, int InputSequence = 0);

        public static Func<Transform> HoverRoot;
        public static Func<(byte[] Pixels, int Width, int Height)> BorderTexture;
        public static Func<(Vector4 Bounds, float Strength)> BorderParameters;
        public static (byte[] Pixels, int Width, int Height) WarningPattern;
        public static bool OverlayActive => scene.Overlay != 0;
        // An overlay also colors the map-edge hatching. Keep its final color in the world image.
        public static bool SeparateBorder => (!OverlayActive || CapturingSky) && WarningPattern.Pixels != null && (SeparateWorld || CapturingSky ||
            WhiteBackdrop || GuardDarkBackdrop || CapturingAtlas);
        public static Func<(Task<byte[]> Pixels, int Width, int Height)> CaptureOverview;
        public static Func<int?> SpaceBottom;
        public sealed class Overview
        {
            public byte[] Pixels { get; }
            public int Width { get; }
            public int Height { get; }
            public float SkyBottom { get; }
            // Queued or idle presenter buffers must not keep an unloaded colony alive.
            public WeakReference<Overview> UploadReference { get; }

            public Overview(byte[] pixels, int width, int height, float skyBottom)
            {
                (Pixels, Width, Height, SkyBottom) = (pixels, width, height, skyBottom);
                UploadReference = new(this);
            }
        }
        public static Func<RenderTexture, float, bool> DrawSky;
        /// DrawSky with the cameras centered on (x, y) (the lead).
        public static Func<RenderTexture, float, float, float, bool> DrawLead;
        /// The lead the game prepared this frame's geometry for: center and scale, or zero.
        public static Func<UnityEngine.Vector3> PreparedLead;
        /// The lead's scale (the Smooth camera margin; 0: off): how much wider than the screen the
        /// world is drawn again each frame the camera moves, toward where it goes.
        public static float LeadScale;
        public const float NormalLead = 1.2f, WideLead = 1.4f;

        // The trajectory the display thread got with the last game frame, kept on the game's
        // thread from the same scenes (NoteScene), for ShownAt and ShownView.
        static readonly AsyncCameraMotion gameMotion = new();
        internal static bool IsGameMotion(AsyncCameraMotion m) => ReferenceEquals(m, gameMotion);
        static int notedGeneration = -1, notedFrame = -1, notedHeight;
        static bool notedSteers, notedWallClockPan;
        // From the frame's input to its handover to the display thread, the last frame's (s).
        static double notedLatency;

        /// The scene a game frame hands to the display thread (CaptureMapWorld). Game thread.
        public static void NoteScene(int generation, int frame, Scene scene)
        {
            if (scene.SampleTime <= 0) return;
            gameMotion.Sample(generation, frame, scene, scene.SampleTime);
            wheelTime = 0;
            turns = 0;
            notedWheel = (scene.CameraKeys & 2) != 0;
            (notedGeneration, notedFrame, notedHeight) = (generation, frame, scene.PixelHeight);
            double now = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
            notedLatency = Math.Clamp(now - scene.SampleTime, 0, .25);
            // CameraSteer's conditions: the keys move the camera; a frame with a grip
            // (Frame.DragButton) follows the pointer until the button's up.
            notedWallClockPan = scene.WallClockPan;
            notedSteers = (scene.CameraKeys & 1) != 0;
            // The grip the frame hands over (FrameGrip, the display's and the launcher's
            // Frame.Anchor): a world edge's correction included.
            lock (gate) notedGrip = scene.Panning && grip.Button != 0 ? frameGrip : default;
        }

        // Keep the world point and the pointer separately. The zoom can change before the up.
        internal readonly record struct GrabTime(double Time, int Grab, float X, float Y, float U = .5f, float V = .5f);
        static readonly List<GrabTime> grabTimes = new();
        static Grip notedGrip;
        static bool timedGrip;

        static void NoteGrab(GrabTime g)
        {
            if (grabTimes.Count >= 16) grabTimes.RemoveAt(0);
            grabTimes.Add(g);
            grabCount++;
        }

        // The grabs noted, and those a frame landed on (ShownAfterGrab).
        static long grabCount, grabLanded;

        /// A pan button steered from its input time holds the keys until the button's up.
        public static bool LauncherGrips => timedGrip;

        /// For the first frame after a timed pan button's down or up at or before
        /// `time`: where the display showed the view then (held from the down's
        /// time; from the up's, at the view's center the pointer left, with the pans held), and
        /// whether the button went down. Once per button. Else null. Game thread.
        public static (Vector4 Shown, float Size, bool Down, bool Restarted)? ShownAfterGrab(double time, float targetSize)
        {
            if (grabTimes.Count == 0 || grabLanded == grabCount || grabTimes[^1].Time > time) return null;
            long fresh = grabCount - grabLanded;
            grabLanded = grabCount;
            var last = grabTimes[^1];
            // An up needs the grip the last frame had, or its down in the same frame.
            if (last.Grab < 0 && notedGrip.Button == 0 && !(fresh >= 2 && grabTimes.Count >= 2 && grabTimes[^2].Grab > 0)) return Untraced(time, last, "no grip");
            // The release changed the path even when a zoom is still converging.
            // Land position and scale together once, including a path that has
            // just settled. A new zoom target or flight belongs to the game.
            if (!SteeredByLauncher || !notedSteers || !ShownPath(time, out var path) || path.To.Size != targetSize) return Untraced(time, last, "path");
            if (SampleShown(path, time) is not { } shown) return Untraced(time, last, "sample");
            bool down = last.Grab > 0;
            if (TracePaths)
                EngineLog.Engine(FormattableString.Invariant(
                    $"camera trace: U {time:0.000000} {last.Time:0.000000} {last.Grab} {fresh} {shown.Pan.x:0.00000} {shown.Pan.y:0.00000} {shown.Size:0.00000} {shown.Pan.z:0.00000} {shown.Pan.w:0.00000} {path.Start:0.000000} {path.FrameTime:0.0000} {path.DriveX:0} {path.DriveY:0}"));
            return (shown.Pan, shown.Size, down, down && fresh > 1 && releasePending);
        }

        /// The test hooks' camera trace (TestCameraTrace sets it): in Player.log a
        /// `camera trace: U` line for each pan button a frame lands on (`U-`: none, and why), an
        /// `M` line for each trajectory a frame hands over and a `T` line for each camera target
        /// the game set.
        public static bool TracePaths;

        static (Vector4, float, bool, bool)? Untraced(double time, GrabTime last, string why)
        {
            if (TracePaths) EngineLog.Engine(FormattableString.Invariant($"camera trace: U- {time:0.000000} {last.Time:0.000000} {last.Grab} {why}"));
            return null;
        }

        /// The sandbox's launcher presents and steers the view (GlfwPlatform sets it each frame):
        /// ShownAt and ShownAfterGrab answer then only.
        public static bool SteeredByLauncher;

        /// When each pan action (left, right, up, down: AsyncCameraView.PanKeyTime)
        /// started and ended in the launcher or raw input (Stopwatch seconds, NaN: unknown).
        public static Func<int, (double Down, double Up)> PanKeyTime;

        // Whether the pan key `slot` was down at `time` by its times; null when unknown.
        static bool? HeldAt(Func<int, (double Down, double Up)> keyTime, int slot, double time)
        {
            var (down, up) = keyTime(slot);
            if (double.IsNaN(down)) return double.IsNaN(up) ? null : false;
            return down <= time && !(up >= down && up <= time);
        }

        // The display steers the wheel at the event, not at the frame that takes it.
        // As in CameraSteer, repeated turns of the same sign start one zoom. The target
        // and anchor come from the game, only if it accepted a zoom this frame.
        static double wheelTime;
        static float turns;
        static bool notedWheel;

        public static void SteerWheel(double delta, double time)
        {
            if (!notedWheel || !float.IsFinite((float)delta) || !(time > 0) || !double.IsFinite(time)) return;
            int before = Math.Sign(turns);
            turns += (float)delta;
            if (Math.Sign(turns) != before) wheelTime = time;
        }

        internal readonly record struct Wheel(double Time, Vector4 Zoom);

        // The trajectory the display thread follows at `time`: the last game frame's, and in the
        // sandbox, the pan keys pressed and let go since, each from its time, as the launcher
        // steers it (CameraSteer.Steer). False before the first frame.
        static bool ShownPath(double time, out CameraTrajectory path, Vector4? zoom = null)
        {
            path = gameMotion.Path;
            if (notedFrame < 0) return false;
            if (PanKeyTime != null && notedSteers && SteeredByLauncher)
            {
                var wheel = zoom is { } z && wheelTime > path.Start && wheelTime <= time && turns * (path.To.Size - z.z) > 0
                    ? new Wheel(wheelTime, z) : default;
                path = SteerByKeys(path, time, notedHeight, PanKeyTime, grabTimes, notedGrip, wheel);
            }
            return true;
        }

        /// `path` with the pan keys' changes after its start and up to `time` (`keyTime`: when
        /// each pan key, left, right, up, down, last went down and up), each from its time, as
        /// CameraSteer.Steer applies the launcher's key events; and the pan buttons'
        /// (`grabs`; `held`: the grip the path's frame handed over, if any): a down stops the
        /// pans, an up goes on from the view's center it left with the pans held then. As in
        /// CameraSteer, the up holds the frame's grip (its anchor, with a world edge's
        /// correction), else the down's.
        internal static CameraTrajectory SteerByKeys(CameraTrajectory path, double time, int height, Func<int, (double Down, double Up)> keyTime,
            IReadOnlyList<GrabTime> grabs = null, Grip held = default, Wheel wheel = default)
        {
            bool gripped = held.Button != 0;
            float anchorX = held.X, anchorY = held.Y;
            if (!(path.FrameTime > 0) || time <= path.Start) return path;
            bool known = false;
            for (int d = 0; d < 4 && !known; d++) known = HeldAt(keyTime, d, time) != null;
            int grabCount = grabs?.Count ?? 0;
            bool turn = wheel.Time > 0 && wheel.Time > path.Start && wheel.Time <= time;
            if (!known && grabCount == 0 && !turn) return path;
            // Wheel (-2), key changes (-1) and grabs (their index), by time.
            Span<(double Time, int Grab)> changes = stackalloc (double, int)[10 + 16];
            int n = 0;
            changes[n++] = (path.Start, -1);
            if (turn) changes[n++] = (wheel.Time, -2);
            for (int d = 0; d < 4 && known; d++)
            {
                var (down, up) = keyTime(d);
                if (down > path.Start && down <= time) changes[n++] = (down, -1);
                // An up already taken counts from its time even when that is ahead of `time` (the
                // sandbox's launcher counts it from the refresh its last picture was drawn for,
                // CameraSteer.Key): the frame that took it hands over the release (WithKeys
                // ends the drive at that step's end, which moves nothing before it).
                if (up > path.Start && (up <= time || up >= down)) changes[n++] = (up, -1);
            }
            for (int i = 0; i < grabCount && n < changes.Length; i++)
                if (grabs[i].Time > path.Start && grabs[i].Time <= time) changes[n++] = (grabs[i].Time, i);
            if (n > 1) changes[..n].Sort((a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time) : a.Grab.CompareTo(b.Grab));
            bool driving = path.DriveFrames > 0;
            int x = driving ? (int)path.DriveX : 0, y = driving ? (int)path.DriveY : 0;
            for (int i = 0; i < n; i++)
            {
                double at = changes[i].Time;
                int dx = known ? (HeldAt(keyTime, 1, at) == true ? 1 : 0) - (HeldAt(keyTime, 0, at) == true ? 1 : 0) : x;
                int dy = known ? (HeldAt(keyTime, 2, at) == true ? 1 : 0) - (HeldAt(keyTime, 3, at) == true ? 1 : 0) : y;
                if (changes[i].Grab == -2)
                {
                    if (!gripped)
                    {
                        var z = wheel.Zoom;
                        path = path.WithZoom(at, height, z.x, z.y, z.z, z.w);
                    }
                    continue;
                }
                if (changes[i].Grab >= 0)
                {
                    var g = grabs[changes[i].Grab];
                    if (g.Grab > 0 && !gripped)
                    {
                        path = path.Rebase(at, height, q => q with { DriveX = 0, DriveY = 0, DriveFrames = 0, PanX = 0, PanY = 0, Flight = 0 });
                        (gripped, x, y, anchorX, anchorY) = (true, 0, 0, g.X, g.Y);
                    }
                    else if (g.Grab < 0 && gripped)
                    {
                        float fx = dx, fy = dy, ax = anchorX, ay = anchorY;
                        path = path.Rebase(at, height, q => q.AtGrip(ax, ay, g.U, g.V, q.Aspect) with
                        {
                            PanX = 0,
                            PanY = 0,
                            Flight = 0,
                            DriveX = fx,
                            DriveY = fy,
                            DriveFrames = fx == 0 && fy == 0 ? 0 : float.PositiveInfinity,
                        });
                        (gripped, x, y) = (false, dx, dy);
                    }
                    continue;
                }
                if (gripped || (dx == x && dy == y)) continue;
                // Ahead of `time`, only a release that keeps the path's start: a rebase there
                // would start the path after the time it is read at.
                if (at > time && (dx != 0 || dy != 0 || path.Releasing(at) is null)) break;
                (x, y) = (dx, dy);
                path = path.WithKeys(at, height, dx, dy);
            }
            return path;
        }

        // A position-only sample is valid only at a steady scale.
        public static Vector4? ShownAt(double time) => ShownMotion(time, null)?.Pan;

        // A released pan's rest stays where a late frame lands (ShownMotion) this long after it.
        const double ReleasedRest = 1;

        /// Where the display moved the camera by input time, including the remaining pan.
        /// A wheel zoom approaches its target asymptotically. Even after it looks settled
        /// the size can stay a few ulps away. Continue the same target, not a new zoom or
        /// a flight, and take position and size from the same step.
        internal static (Vector4 Pan, float Size)? ShownMotion(double time, Vector4? zoom)
        {
            // Without raw input there are no events to replay, but a held pan still
            // follows the native display's trajectory between game frames.
            if (!SteeredByLauncher && (!notedWallClockPan || !zoom.HasValue)) return null;
            if (!ShownPath(time, out var path, zoom)) return null;
            if (zoom is { } z)
            {
                if (path.To.Size != z.z || path.ZoomRate != z.w) return null;
                // A settled path no longer steps its remaining pan or size. Let the game
                // finish it rather than writing that last, nearly settled state back forever.
                // But a pan key let go drove the view to the end of the step under way
                // (CameraTrajectory.Releasing), past where the game's own frame, moving by the
                // time the key was held (AsyncCameraView.HeldByTime), would put it: a frame
                // after that path's end (a long one, under load) lands where the view rests.
                // Left to the game, the view glided back 120 to 275 px at 11 to 14 fps.
                if (time >= path.Start + path.Duration)
                {
                    if (!path.ReleasedDrive || time >= path.Start + path.Duration + ReleasedRest) return null;
                    time = path.Start + path.Duration;
                }
            }
            else if (!SteadySize(path.From.Size, path.To.Size))
                return null;
            return SampleShown(path, time);
        }

        /// ShownMotion while the shown path is a pan key's release (CameraTrajectory.ReleasedDrive),
        /// else null: a frame with no key flagged either side lands only on that.
        internal static (Vector4 Pan, float Size)? ShownRelease(double time, Vector4 zoom) =>
            ShownPath(time, out var path, zoom) && path.ReleasedDrive ? ShownMotion(time, zoom) : null;

        static (Vector4 Pan, float Size)? SampleShown(CameraTrajectory path, double time)
        {
            if (path.Flight != 0 || time < path.Start || !path.StateAt(time, out var s)) return null;
            // Both the game and render thread can sample this frame. Advance it once,
            // outside the lock, and retain the exact pose we just evaluated.
            var advanced = path.Advanced(time);
            lock (gate) shownPaths[shownNext++ & (shownPaths.Length - 1)] = (time, new(s.X, s.Y, s.Size), advanced);
            return (new Vector4(s.X, s.Y, s.PanX, s.PanY), s.Size);
        }

        /// The camera's size at its zoom's target, as far as the view shows: ONI's zoom eases
        /// in by Mathf.Lerp, which stops an ulp or two short of the target once the step rounds to
        /// nothing, so after a wheel zoom the size and the target can stay unequal for good.
        /// Compared exactly, no key pan landed after the first zoom (AsyncCameraView's copy is
        /// the same).
        internal static bool SteadySize(float size, float target) => Math.Abs(size - target) <= 1e-5f * Math.Abs(target);

        // The trajectories the last ShownAt calls read the view from, and their times (the newest
        // at shownNext - 1): a frame that lands there (AsyncCameraView.AccountForHeldPan,
        // LandGrab) hands the display that trajectory again, so the display goes on as it was
        // showing (AsyncCameraMotion.Sample). Its own trajectory, from the frame's time with this
        // frame's time step, eased the pan by another step than the display's and drifted 5 to
        // 25 px from it each frame of a held pan. Several, as the presenter's render thread can
        // sample a frame after the game thread read the view for the next one: with the last one
        // alone that frame did not land, and the display glided 50 px away and back.
        static readonly (double Time, Pose Pose, CameraTrajectory Path)[] shownPaths = new (double, Pose, CameraTrajectory)[4];
        static int shownNext;

        internal static CameraTrajectory? ShownPathAt(double time, Pose camera)
        {
            lock (gate)
            {
                for (int k = 1; k <= shownPaths.Length; k++)
                {
                    ref readonly var entry = ref shownPaths[(shownNext - k) & (shownPaths.Length - 1)];
                    if (entry.Time != time || !(entry.Path.FrameTime > 0)) continue;
                    // The frame rendered where the view was shown (not clamped, not moved since).
                    var pose = entry.Pose;
                    float tolerance = CameraTrajectory.Epsilon(camera.Size, 1440) * 4;
                    if (Math.Abs(pose.X - camera.X) > tolerance || Math.Abs(pose.Y - camera.Y) > tolerance || !SteadySize(pose.Size, camera.Size)) return null;
                    return entry.Path;
                }
                return null;
            }
        }

        /// In the sandbox, the view the launcher's display thread will show when the frame that
        /// starts now is handed over (as long from now as the last frame's took), for the pointer's picks
        /// (RemotePresent's view between pointer buttons): a tool's preview the frame draws at the
        /// pointer is under it when the frame shows. Game thread.
        public static (int Generation, Area View)? ShownView(double now)
        {
            if (!ShownPath(now, out var path)) return null;
            double ahead = now + notedLatency;
            if (ahead > now && !ShownPath(ahead, out path)) return null;
            var pose = path.At(ahead);
            float aspect = path.Aspect > 0 ? path.Aspect : 16f / 9;
            if (!(pose.Size > 0) || !float.IsFinite(pose.X) || !float.IsFinite(pose.Y)) return null;
            return (notedGeneration, new Area(pose.X - pose.Size * aspect, pose.Y - pose.Size, 2 * pose.Size * aspect, 2 * pose.Size));
        }
        /// `view` (the view shown now) moved on as the display thread's trajectory moves it until
        /// the frame that starts now is handed over (as long from now as the last frame's took),
        /// for the pointer's picks between buttons outside the sandbox: a tool's preview the frame draws at the
        /// pointer is under it when the frame shows. Unchanged while the size changes. Game thread.
        public static Area Ahead(Area view, double now)
        {
            var path = gameMotion.Path;
            if (notedFrame < 0 || !view.Valid || !(path.FrameTime > 0)) return view;
            double ahead = now + notedLatency;
            var (a, b) = (path.At(now), path.At(ahead));
            if (a.Size != b.Size || !float.IsFinite(b.X - a.X) || !float.IsFinite(b.Y - a.Y)) return view;
            return view with { Left = view.Left + (b.X - a.X), Bottom = view.Bottom + (b.Y - a.Y) };
        }

        /// Whether the display thread keeps a world cache of the game frames (storeCache in the
        /// native display), which fills the view's edges with pixels the game drew before.
        public static bool WorldCache;
        public static RenderTexture LeadDark, LeadLight;
        /// The lead drawn this frame: its pose (the screen's aspect) and the frame.
        public readonly record struct LeadCapture(Pose Camera, int Frame);
        public static LeadCapture Lead { get; private set; }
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

        static void ReleaseSkyLayers()
        {
            if (SkyLayer) UnityEngine.Object.Destroy(SkyLayer);
            if (WhiteLayer) UnityEngine.Object.Destroy(WhiteLayer);
            if (GuardDark) UnityEngine.Object.Destroy(GuardDark);
            if (GuardLight) UnityEngine.Object.Destroy(GuardLight);
            if (GuardSky) UnityEngine.Object.Destroy(GuardSky);
            SkyLayer = WhiteLayer = GuardDark = GuardLight = GuardSky = null;
            SkyFrame = -1;
            Guard = default;
        }

        /// The sky's and the lead's layers, when the colony goes (or its frames stop needing them).
        static void ReleaseLayers()
        {
            ReleaseSkyLayers();
            if (LeadDark) UnityEngine.Object.Destroy(LeadDark);
            if (LeadLight) UnityEngine.Object.Destroy(LeadLight);
            LeadDark = LeadLight = null;
            Lead = default;
        }

        public static void PrepareSky()
        {
            SkyFrame = -1;
            if (!Open || NativeView == null || DrawSky == null)
            {
                Guard = default;
                Lead = default;
                // The layers are scratch targets. A menu over the colony invalidates what they
                // hold, but the next world frame fills them again: they go with the colony.
                if (!Supported || DrawSky == null || Background == null) ReleaseLayers();
                return;
            }
            int width = Screen.width, height = Screen.height;
            if (width <= 0 || height <= 0) return;
            // Underground too: the lead needs no sky.
            CaptureLead(width, height);
            if (!SkyVisible(scene)) return;
            if (!SkyLayer || SkyLayer.width != width || SkyLayer.height != height)
            {
                ReleaseSkyLayers();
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

        // The lead: the world at screen resolution over a view LeadScale times the screen's, shifted
        // toward the motion, against the two backdrops (as the guard without an overlay).
        static void CaptureLead(int width, int height)
        {
            Lead = default;
            var lead = LeadScale > 1 && !OverlayActive && DrawLead != null ? PreparedLead?.Invoke() ?? default : default;
            if (lead.z <= 1)
            {
                if (LeadScale <= 1 && LeadDark) { UnityEngine.Object.Destroy(LeadDark); UnityEngine.Object.Destroy(LeadLight); LeadDark = LeadLight = null; }
                return;
            }
            if (!LeadDark || LeadDark.width != width || LeadDark.height != height)
            {
                if (LeadDark) UnityEngine.Object.Destroy(LeadDark);
                if (LeadLight) UnityEngine.Object.Destroy(LeadLight);
                LeadDark = ColorReference(width, height);
                LeadLight = ColorReference(width, height);
            }
            try
            {
                GuardDarkBackdrop = true;
                if (!DrawLead(LeadDark, lead.z, lead.x, lead.y)) return;
                GuardDarkBackdrop = false;
                WhiteBackdrop = true;
                if (!DrawLead(LeadLight, lead.z, lead.x, lead.y)) return;
                Lead = new(new Pose(lead.x, lead.y, scene.Camera.Size * lead.z), Time.frameCount);
            }
            finally { GuardDarkBackdrop = WhiteBackdrop = false; }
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
        internal static Overview BuildOverview(byte[] dark, byte[] light, int w, int h, Area bounds, int? spaceBottom = null)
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
                // A moving effect can differ slightly between passes far underground.
                // Use the space biome or an earlier fully exposed pixel for culling.
                // Without biome data keep the first hint of sky, as before.
                if (first == h && (!spaceBottom.HasValue || t >= .988f)) first = i / (4 * w);
                if (t >= .988f) { dark[i] = dark[i + 1] = dark[i + 2] = dark[i + 3] = 0; continue; }
                dark[i] = (byte)Math.Clamp(MathF.Round(dark[i] - br * t), 0, 255);
                dark[i + 1] = (byte)Math.Clamp(MathF.Round(dark[i + 1] - bg * t), 0, 255);
                dark[i + 2] = (byte)Math.Clamp(MathF.Round(dark[i + 2] - bb * t), 0, 255);
                dark[i + 3] = (byte)MathF.Round(255 * (1 - t));
            }
            float sky = bounds.Bottom + first * bounds.Height / h;
            return new(dark, w, h, Math.Min(sky, spaceBottom ?? sky) - 4);
        }
        static volatile Overview Background;
        static Task<Overview> building;

        // Both views are drawn in the same frame. Once their readbacks complete, all
        // the work here is on owned byte arrays. No Unity calls or writes to scene state.
        static async Task<Overview> ComposeOverview(Task<byte[]> dark, Task<byte[]> light, int w, int h, Area bounds, int? spaceBottom)
        {
            var pixels = await dark.ConfigureAwait(false);
            var white = await light.ConfigureAwait(false);
            return pixels != null && pixels.Length == (long)w * h * 4 && white?.Length == pixels.Length
                ? BuildOverview(pixels, white, w, h, bounds, spaceBottom) : null;
        }
        public static WeakReference<Overview> ActiveBackgroundReference => Background?.UploadReference;
        // The photograph covers the world's bounds at its own aspect ratio.
        static (int Session, int World, Area Bounds) BackgroundKey(Scene s) => (s.Session, s.World, s.Bounds);
        static (int Session, int World, Area Bounds)? backgroundKey, pendingBackground;
        static ((int Session, int World, Area Bounds) Key, WeakReference<Overview> Image)? previousBackground;
        static int captureAttempts;
        public static bool NeedsBackground => Open && NativeView != null && !OverlayActive && building == null &&
            backgroundKey != BackgroundKey(scene);

        // One step back without retaining another 16 MP photograph. If a collection
        // reclaimed it, taking the ordinary pair of views is always safe.
        static void SelectBackground(Scene next)
        {
            var key = BackgroundKey(next);
            if (backgroundKey == key) return;
            Overview restored = null;
            if (previousBackground is { } previous && previous.Key == key)
                previous.Image.TryGetTarget(out restored);
            previousBackground = Background is { } old && backgroundKey is { } from &&
                from.Session == key.Session && from.World != key.World ? (from, old.UploadReference) : null;
            Background = restored;
            backgroundKey = restored != null ? key : null;
            pendingBackground = null;
        }

        // A temporary loss of the world view (cluster map, timelapse) is not a scene unload.
        internal static void ReleaseBackground()
        {
            ReleaseLayers();
            Background = null;
            building = null;
            previousBackground = null;
            backgroundKey = pendingBackground = null;
            captureAttempts = 0;
        }

        public static void PrepareBackground()
        {
            if (building != null)
            {
                if (!building.IsCompleted) return;
                FinishOverview();
            }
            if (!NeedsBackground || CaptureOverview == null) return;
            var key = BackgroundKey(scene);
            if (pendingBackground != key) { pendingBackground = key; captureAttempts = 0; }
            captureAttempts++;
            Background = null;
            try
            {
                if (WarningPattern.Pixels == null && BorderTexture != null) WarningPattern = BorderTexture();
                CapturingAtlas = true;
                var (pixels, w, h) = CaptureOverview();
                if (pixels != null)
                {
                    WhiteBackdrop = true;
                    var (white, sw, sh) = CaptureOverview();
                    backgroundKey = key;
                    if (sw == w && sh == h && white != null)
                    {
                        building = ComposeOverview(pixels, white, w, h, scene.Bounds, SpaceBottom?.Invoke());
                        if (building.IsCompleted) FinishOverview();
                    }
                }
                else if (captureAttempts >= 3)
                {
                    // A mod can replace one of the world's rendering passes. Never
                    // request expensive full-world geometry every frame in that case.
                    backgroundKey = key;
                    EngineLog.Engine("smooth camera: full-world geometry unavailable; using captured views");
                }
            }
            catch (Exception e) { backgroundKey = key; EngineLog.Engine($"smooth camera: overview capture unavailable: {e.Message}"); }
            finally { CapturingAtlas = WhiteBackdrop = false; }
        }

        static void FinishOverview()
        {
            var ready = building;
            building = null;
            if (!ready.IsCompletedSuccessfully)
                EngineLog.Engine($"smooth camera: overview unavailable: {ready.Exception?.GetBaseException().Message}");
            // A new world can arrive while the device is still reading the previous one.
            else if (pendingBackground != null && pendingBackground == backgroundKey)
                Background = ready.Result;
        }

        public static Overview CurrentBackground(Scene s) =>
            backgroundKey == BackgroundKey(s) ? Background : null;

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
            EngineLog.Engine($"smooth camera: off ({why})");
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
                    if (next.Bounds.Valid) SelectBackground(next);
                    generation++;
                    grip = frameGrip = notedGrip = default;
                    timedGrip = false;
                    grabTimes.Clear();
                    grabLanded = grabCount;
                    releasePending = false;
                    releaseCenter = null;
                    presented = default;
                }
                scene = next;
                inColony = next.Bounds.Valid;
                frameGrip = next.Panning ? grip : default;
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

        /// The game's camera bindings and zoom limits for the sandbox's launcher
        /// (AsyncCameraView.CameraBindings, CameraSteer.SetBindings): a version, then the
        /// list; a new array when they change. Null outside the game's camera tweak.
        public static Func<int[]> CameraBindings;

        // The frame's grip and the trajectory replay must use the same event. A
        // raw down already gripped the world before the window took the button.
        // The sandbox sends its view with the event. Otherwise use the window's.
        public static void GripButton(int button, bool down, float u, float v, bool focused = true, double time = 0, Grip original = default)
        {
            var snap = down && original.Button == button ? default : PointerSnapshot();
            bool timed = time > 0 && double.IsFinite(time);
            lock (gate)
            {
                if (!down)
                {
                    if (grip.Button != button) return;
                    releasePending = true;
                    releaseCenter = null;
                    releaseAccepted = scene.Panning;
                    if (focused && Open && snap.Generation == generation && snap.View.Valid && NativeView != null &&
                        float.IsFinite(u) && float.IsFinite(v))
                    {
                        releaseCenter = new(grip.X - (u - .5f) * snap.View.Width, grip.Y - (v - .5f) * snap.View.Height);
                        if (timedGrip && timed) NoteGrab(new(time, -1, grip.X, grip.Y, u, v));
                    }
                    timedGrip = false;
                    grip = default;
                    return;
                }
                if (!focused || grip.Button != 0 || button is not (2 or 4)) return;
                if (original.Button == button) grip = original;
                else
                {
                    if (snap.Generation != generation || !snap.View.Valid || !(u is >= 0 and <= 1 && v is >= 0 and <= 1)) return;
                    grip = new(button, snap.View.Left + u * snap.View.Width, snap.View.Bottom + v * snap.View.Height);
                }
                timedGrip = timed;
                if (timedGrip) NoteGrab(new(time, 1, grip.X, grip.Y));
            }
        }

        public static void ConstrainGrip(float dx, float dy)
        {
            if (!Open) return;
            lock (gate)
                if (grip.Button != 0)
                {
                    grip = grip with { X = grip.X + dx, Y = grip.Y + dy };
                    if (frameGrip.Button == grip.Button) frameGrip = frameGrip with { X = frameGrip.X + dx, Y = frameGrip.Y + dy };
                }
        }

        public static Grip ActiveGrip(int version)
        {
            lock (gate) return generation == version && scene.Panning ? grip : default;
        }

        /// The grip as the frame's scene was read (Observe), for the frame the render thread hands
        /// to the display thread later: by then the game may have taken the button's up (the
        /// sandbox's next input), and a frame that panned without its grip made the display drop
        /// the drag's view for that frame's own, then glide back.
        public static Grip FrameGrip(int version)
        {
            lock (gate) return generation == version ? frameGrip : default;
        }
        static Grip frameGrip;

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

        // The world camera, or one at its pose (ONI's overlay, UI and sim overlay cameras are its
        // children at its position and size): the game picks through each of them.
        static bool ShowsWorld(Camera camera)
        {
            var world = WorldCamera;
            if (ReferenceEquals(camera, world)) return true;
            if (world is null || camera is null || !camera.orthographic || !world.orthographic || camera.orthographicSize != world.orthographicSize) return false;
            Vector3 a = camera.transform.position, b = world.transform.position;
            return a.x == b.x && a.y == b.y;
        }

        // Only the world camera's cursor queries use the displayed view. UI cameras, off-cursor
        // geometry, and the game's own camera steering keep their native projection.
        public static Vector3 PickPixel(Camera camera, Vector3 pixel)
        {
            if (nativeProjectionDepth != 0 || !ShowsWorld(camera) || FrameRenderer.Current is not null) return pixel;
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
            if (nativeProjectionDepth != 0 || !ShowsWorld(camera) || FrameRenderer.Current is not null) return screen;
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
    // presentation evaluates the same rule during GC, without entering managed code:
    // src/OniMoono.NativeHost/async_camera_law.h is this struct and its arithmetic in C; keep
    // the two in step. FrameTime > 0: ONI's camera rule (CameraController.NormalCamUpdate and
    // ConstrainToWorld, U60 766861), stepped at the game's frame time from the pose the game
    // rendered at Start and interpolated between steps, until Duration (it settles). At the
    // next game frame's time it lands on the pose that frame renders, given the same input
    // and frame time. FrameTime 0: From to To in a straight line over Duration.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal readonly record struct CameraTrajectory(double Start, double Duration, AsyncCamera.Pose From,
        AsyncCamera.Pose To, float FrameTime, float SmoothDt, float ZoomRate, float Flight, float AnchorX, float AnchorY,
        float PanX, float PanY, float DriveX, float DriveY, float PanSpeed, float Easing, float DriveFrames,
        AsyncCamera.Area Limits, float Aspect, float WallClock = 0, AsyncCamera.Pose Velocity = default, float HasVelocity = 0)
    {
        // A minute at 60 Hz; later the pose holds.
        internal const int MaxFrames = 3600;

        internal struct State
        {
            public float X, Y, Size, Smooth, PanX, PanY;
            public bool Flight;
            // The step's position before ConstrainToWorld (Between).
            public float FreeX, FreeY;
        }

        internal State Begin() => new() { X = From.X, Y = From.Y, Size = From.Size, Smooth = SmoothDt, PanX = PanX, PanY = PanY, Flight = Flight != 0, FreeX = From.X, FreeY = From.Y };

        // camera_law_span: the steps around the one under way, A (step N) to B (N + 1), with
        // Before (N - 1, when N > 0) and After (N + 2) for the curve's speed at both ends. Where
        // the keys' drive ends at A or B (a key let go: Releasing), AHeld and BHeld are the step
        // after it with the keys still held: the curve keeps the held pan's speed to the step the
        // drive ends at, so a release leaves the part of the step the display showed as it was.
        internal struct Span
        {
            public State Before, A, B, After, AHeld, BHeld;
            public int N;
        }

        bool DriveEnds(int i) => (DriveX != 0 || DriveY != 0) && i > 0 && Drive(i) > 0 && !(Drive(i + 1) > 0);

        internal Span SpanAt(int n)
        {
            var w = new Span { N = n };
            var s = Begin();
            w.Before = s;
            for (int i = 1; i <= n; i++)
            {
                w.Before = s;
                Step(ref s, Drive(i));
            }
            w.A = s;
            w.AHeld = s;
            if (DriveEnds(n)) Step(ref w.AHeld, 1);
            Step(ref s, Drive(n + 1));
            w.B = s;
            w.BHeld = s;
            Step(ref s, Drive(n + 2));
            w.After = s;
            if (DriveEnds(n + 1)) Step(ref w.BHeld, 1);
            else w.BHeld = s;
            return w;
        }

        // camera_law_tangent: the curve's speed at a step between the moves into and out of it,
        // their harmonic mean (Fritsch-Butland), none where the motion turns or stops.
        static float Tangent(float into, float outOf) => into * outOf > 0 ? 2 * into * outOf / (into + outOf) : 0;

        // camera_law_start_tangent: a step's speed at its start, at most twice its move and none
        // against it: the view never goes back, and its speed within the step does not dip and
        // rise again.
        static float StartTangent(float speed, float move)
        {
            if (!(speed * move > 0)) return 0;
            float limit = 2 * Math.Abs(move);
            return speed > limit ? limit : speed < -limit ? -limit : speed;
        }

        static float Hermite(float a, float b, float ma, float mb, float r)
        {
            float u = 1 - r;
            return a + (b - a) * (r * r * (3 - 2 * r)) + ma * (r * u * u) - mb * (r * r * u);
        }

        static float HermiteSlope(float a, float b, float ma, float mb, float r)
        {
            float u = 1 - r;
            return (b - a) * (6 * r * u) + ma * (u * (1 - 3 * r)) + mb * (r * (3 * r - 2));
        }

        // camera_law_tangents: the curve's speeds at the span's two steps, a step's worth each.
        // At the start, the speed the view had there (Velocity) when known; else, and from rest,
        // the speed that changes evenly over the first step to the next one's, so a key or a
        // wheel turn from rest answers about as soon as on straight lines (with the first step's
        // own speed, ONI's ease-in of a pan key slowed in the middle of the first step).
        void Tangents(in Span w, out AsyncCamera.Pose ma, out AsyncCamera.Pose mb)
        {
            float dx = w.B.FreeX - w.A.X, dy = w.B.FreeY - w.A.Y, ds = w.B.Size - w.A.Size;
            mb = new(Tangent(dx, w.BHeld.FreeX - w.B.X), Tangent(dy, w.BHeld.FreeY - w.B.Y), Tangent(ds, w.BHeld.Size - w.B.Size));
            if (w.N > 0)
            {
                bool held = DriveEnds(w.N);
                float ox = held ? w.AHeld.FreeX - w.A.X : dx, oy = held ? w.AHeld.FreeY - w.A.Y : dy, os = held ? w.AHeld.Size - w.A.Size : ds;
                ma = new(StartTangent(Tangent(w.A.FreeX - w.Before.X, ox), dx), StartTangent(Tangent(w.A.FreeY - w.Before.Y, oy), dy),
                    StartTangent(Tangent(w.A.Size - w.Before.Size, os), ds));
            }
            else if (HasVelocity != 0 && (Velocity.X != 0 || Velocity.Y != 0 || Velocity.Size != 0))
                ma = new(StartTangent(Velocity.X * FrameTime, dx), StartTangent(Velocity.Y * FrameTime, dy), StartTangent(Velocity.Size * FrameTime, ds));
            else
                ma = new(StartTangent(2 * dx - mb.X, dx), StartTangent(2 * dy - mb.Y, dy), StartTangent(2 * ds - mb.Size, ds));
        }

        // camera_law_curve: the pose `r` of the way from the span's step A to the next, B, on a
        // curve (cubic Hermite) through the steps' poses, so the speed changes smoothly from one
        // step to the next (at 15 fps a pan key's release slowed in stairs, 36 to 13 to 4 to 1 px
        // a refresh for four refreshes each). The curve goes to where B was before
        // ConstrainToWorld, then is constrained: at a world edge the view goes on at the step's
        // speed and stops there, as the game's frames do, instead of crawling the step's last
        // stretch. `free`: the pose before ConstrainToWorld; `line`: the straight line's (the pan
        // left between steps goes with it: Rebased).
        internal AsyncCamera.Pose Between(in Span w, float r, out AsyncCamera.Pose free, out AsyncCamera.Pose line)
        {
            Tangents(w, out var ma, out var mb);
            free = new(Hermite(w.A.X, w.B.FreeX, ma.X, mb.X, r), Hermite(w.A.Y, w.B.FreeY, ma.Y, mb.Y, r),
                Hermite(w.A.Size, w.B.Size, ma.Size, mb.Size, r));
            line = new(w.A.X + (w.B.FreeX - w.A.X) * r, w.A.Y + (w.B.FreeY - w.A.Y) * r, w.A.Size + (w.B.Size - w.A.Size) * r);
            return Constrain(free);
        }

        internal AsyncCamera.Pose Between(in Span w, float r) => Between(w, r, out _, out _);

        // camera_law_velocity: the view's speed `r` of the way through the span (world units a
        // second), none along an axis ConstrainToWorld holds.
        internal AsyncCamera.Pose VelocityAt(in Span w, float r)
        {
            Tangents(w, out var ma, out var mb);
            var held = Between(w, r, out var free, out _);
            float k = FrameTime > 0 ? 1 / FrameTime : 0;
            return new(held.X != free.X ? 0 : HermiteSlope(w.A.X, w.B.FreeX, ma.X, mb.X, r) * k,
                held.Y != free.Y ? 0 : HermiteSlope(w.A.Y, w.B.FreeY, ma.Y, mb.Y, r) * k,
                HermiteSlope(w.A.Size, w.B.Size, ma.Size, mb.Size, r) * k);
        }

        static float Clamp01(float t) => t < 0 ? 0 : t > 1 ? 1 : t;

        // ConstrainToWorld uses the inner 34% of the viewport and admits the top ten percent
        // beyond the world's upper Y coordinate; a view larger than the world stays.
        public AsyncCamera.Pose Constrain(AsyncCamera.Pose view)
        {
            float my = .34f * view.Size, mx = my * Aspect;
            if (Limits.Valid && 2 * mx <= Limits.Width && 2 * my <= Limits.Height)
            {
                float x = view.X < Limits.Left + mx ? Limits.Left + mx : view.X > Limits.Left + Limits.Width - mx ? Limits.Left + Limits.Width - mx : view.X;
                float top = (Limits.Bottom + Limits.Height) * 1.1f - my;
                float y = view.Y < Limits.Bottom + my ? Limits.Bottom + my : view.Y > top ? top : view.Y;
                return new(x, y, view.Size);
            }
            return view;
        }

        // camera_steer_grip: project at this instant's zoom and keep the same
        // point under the pointer through any remaining zoom after the up.
        public CameraTrajectory AtGrip(float x, float y, float u, float v, float aspect)
        {
            float ax = float.IsFinite(u) ? (u - .5f) * 2 * aspect : 0;
            float ay = float.IsFinite(v) ? (v - .5f) * 2 : 0;
            var pose = Constrain(new(x - ax * From.Size, y - ay * From.Size, From.Size));
            // Another point under the cursor: the speed shown zoomed about the old one.
            return this with { From = pose, AnchorX = ax, AnchorY = ay, HasVelocity = 0 };
        }

        // The share of step `i` (from 1) the keys are held for: 1 through DriveFrames, the
        // fraction left of a step a Rebase split (camera_law_drive), then 0.
        internal float Drive(int i) => DriveFrames >= i ? 1 : DriveFrames > i - 1 ? DriveFrames - (i - 1) : 0;

        // One NormalCamUpdate with the frame time, then ConstrainToWorld. `drive`: the share of
        // the step the keys are held for (Drive).
        internal void Step(ref State s, float drive)
        {
            float dt = FrameTime;
            s.Smooth = s.Smooth * 2f / 3f + dt / 3f;
            float key = PanSpeed * s.Size * Math.Min(dt / 0.016666666f, 10f);
            float size = s.Size + (To.Size - s.Size) * Clamp01(ZoomRate * Math.Min(s.Smooth, .3f));
            float dx, dy;
            if (s.Flight)
            {
                float k = Clamp01(ZoomRate * s.Smooth);
                dx = (s.X + (To.X - s.X) * k) - s.X;
                dy = (s.Y + (To.Y - s.Y) * k) - s.Y;
                if (MathF.Sqrt(dx * dx + dy * dy) < .001f)
                {
                    s.Flight = false;
                    dx = To.X - s.X;
                    dy = To.Y - s.Y;
                }
            }
            else
            {
                // The point under the cursor stays put as the size changes.
                dx = AnchorX * (s.Size - size);
                dy = AnchorY * (s.Size - size);
            }
            float x = s.X + dx, y = s.Y + dy;
            if (drive > 0 && (DriveX != 0 || DriveY != 0))
            {
                s.PanX += DriveX * key * drive;
                s.PanY += DriveY * key * drive;
                s.Flight = false;
            }
            float e = Clamp01(s.Smooth * Easing);
            float px = s.PanX * e, py = s.PanY * e;
            s.PanX -= px;
            s.PanY -= py;
            x += px;
            y += py;
            float before = s.Size;
            s.Size = size;
            if (MathF.Sqrt((x - s.X) * (x - s.X) + (y - s.Y) * (y - s.Y)) > .001f)
            {
                s.X = x;
                s.Y = y;
            }
            // Wall-clock pan (DriveFrames infinite, AsyncCameraView.AccountForHeldPan): a frame
            // over ten 60 Hz steps also moves the camera by the last frame's pan speed over the
            // frame time, less the ten steps ONI added at the new size. A release (WithKeys)
            // keeps that for the steps the keys drove (WallClock): ending it at the release
            // dropped it from every step since Start, and at 1 to 3 fps the view stepped back 600
            // to 1100 px.
            if (drive > 0 && WallClockSteps)
            {
                float rest = drive * PanSpeed * (before * dt / 0.016666666f - size * 10f);
                s.X += DriveX * rest;
                s.Y += DriveY * rest;
            }
            s.FreeX = s.X;
            s.FreeY = s.Y;
            var p = Constrain(new(s.X, s.Y, s.Size));
            s.X = p.X;
            s.Y = p.Y;
        }

        /// The trajectory from its last step at or before `time`, in the state the rule had
        /// reached there, changed by `change`; its length settled anew. At most MaxFrames steps,
        /// on an input event.
        internal CameraTrajectory Rebase(double time, int height, Func<CameraTrajectory, CameraTrajectory> change) =>
            change(Rebased(time)).Settled(height);

        // Key and wheel input are replayed both in the launcher and by the game. Keep
        // their changes identical and avoid a closure per step of a held pan.
        internal CameraTrajectory WithKeys(double time, int height, float x, float y)
        {
            if (x == 0 && y == 0 && Releasing(time) is { } through)
                return (this with { DriveFrames = through, WallClock = float.IsPositiveInfinity(DriveFrames) ? 1 : WallClock }).Settled(height);
            return (Rebased(time) with { DriveX = x, DriveY = y, DriveFrames = x == 0 && y == 0 ? 0 : float.PositiveInfinity }).Settled(height);
        }

        // camera_law_releasing: the keys let go while they drive end the drive at the end of the
        // step under way, not at the release's moment. The display interpolates that step toward
        // its driven pose and has shown part of it, often the picture of the next refresh too:
        // eased from the release's moment, the view stepped back (4 to 6 px at a 15 fps cap) or
        // eased from nothing while the motion it showed went on. The drive then lasts through
        // that step's end (null: no drive to end, or no step to keep). Not a wall-clock pan's
        // steps (below 6 fps): they move by the time held, and the game takes the keys' times
        // (AsyncCameraView.HeldByTime), so it lands where the view was at the release. Kept to
        // the step's end, the view went on up to a step's worth past it (300 to 1,200 px at 1 to
        // 2 fps) and glided back with the next frame. The release rebases there instead.
        // Steps that move by the held time (Step's wall-clock rest), camera_law_wall_clock_steps.
        bool WallClockSteps => (float.IsPositiveInfinity(DriveFrames) || WallClock != 0) && FrameTime > 10 * 0.016666666f;

        internal float? Releasing(double time)
        {
            if (!(FrameTime > 0) || !(DriveFrames > 0) || DriveX == 0 && DriveY == 0 || !(time > Start)) return null;
            if (WallClockSteps) return null;
            double frames = (time - Start) / FrameTime;
            if (!(frames < MaxFrames)) return null;
            return (float)Math.Min(Math.Floor(frames) + 1, DriveFrames);
        }

        // Another point under the cursor: the speed shown zoomed about the old one (AtGrip).
        internal CameraTrajectory WithZoom(double time, int height, float x, float y, float size, float rate) =>
            (Rebased(time) with
            {
                To = To with { Size = size },
                Flight = 0,
                ZoomRate = rate,
                AnchorX = x,
                AnchorY = y,
                HasVelocity = x == AnchorX && y == AnchorY ? 1 : 0,
            }).Settled(height);

        CameraTrajectory Settled(int height) => this with { Duration = Settle(Epsilon(From.Size, height)) };

        CameraTrajectory Rebased(double time)
        {
            // From the state at `time`, between two steps as At shows it, so the view does not
            // jump; a settled trajectory (past its length) goes on by the rule too, by less than
            // its epsilon a step; past MaxFrames the pose holds.
            var p = this;
            double frames = Math.Max(0, time - p.Start) / p.FrameTime;
            int n = (int)Math.Min(Math.Floor(frames), CameraTrajectory.MaxFrames);
            float t = frames >= CameraTrajectory.MaxFrames ? 0 : (float)(frames - n);
            var w = p.SpanAt(n);
            State a = w.A, s = w.B;
            AsyncCamera.Pose from = new(a.X, a.Y, a.Size), free = from, line = from;
            if (t > 0) from = p.Between(w, t, out free, out line);
            static float Mix(float from, float to, float t) => from + (to - from) * t;
            return p with
            {
                Start = time,
                From = from,
                // The curve goes on at the speed shown there (Between).
                Velocity = p.VelocityAt(w, t),
                HasVelocity = 1,
                SmoothDt = Mix(a.Smooth, s.Smooth, t),
                // The pan left as the straight line has it, less the curve's lead on that line:
                // the view comes to rest where the steps do.
                PanX = Mix(a.PanX, s.PanX, t) + (line.X - free.X),
                PanY = Mix(a.PanY, s.PanY, t) + (line.Y - free.Y),
                Flight = (t > 0 ? s.Flight : a.Flight) ? 1 : 0,
                DriveFrames = (float)Math.Max(0, p.DriveFrames - n - t),
            };
        }

        /// The view's speed at `time` as At shows it (world units a second); none once it settled.
        internal AsyncCamera.Pose VelocityAt(double time)
        {
            double age = Math.Max(0, time - Start);
            if (!(age < Duration)) return default;
            if (!(FrameTime > 0))
            {
                float k = (float)(1 / Duration);
                return new((To.X - From.X) * k, (To.Y - From.Y) * k, (To.Size - From.Size) * k);
            }
            double frames = Math.Min(age / FrameTime, MaxFrames);
            int n = (int)frames;
            return VelocityAt(SpanAt(n), (float)(frames - n));
        }

        /// ONI's smoothDt as the trajectory has it at `time`, between two steps as At shows it.
        internal float SmoothAt(double time) => FrameTime > 0 ? Rebased(time).SmoothDt : SmoothDt;

        /// Pan keys held for good (WithKeys).
        internal bool HeldDrive => FrameTime > 0 && float.IsPositiveInfinity(DriveFrames) && (DriveX != 0 || DriveY != 0);

        /// The same trajectory from its state at `time` (as At shows it) on with `frameTime`'s
        /// steps, at the speed it had there. A long step eases the pan out in one (smoothDt
        /// times the easing reaches 1), so the pan left was none; a short one keeps some, which
        /// the rule built up from nothing again: the view slowed from 36 to 20-30 px a refresh
        /// for 0.1-0.3 s and stayed 0.8-0.9 units behind (a 28-33 px glide at the handover). The
        /// pan left and smoothDt are those of ONI's steady pan at the new step, moving as fast as
        /// the step under way did. Not while the size changes (the pan's share of the motion is
        /// unknown there) or over ten 60 Hz steps (Step's wall-clock rest).
        internal CameraTrajectory Retimed(double time, int height, float frameTime)
        {
            var next = Rebased(time) with { FrameTime = frameTime };
            float e = Clamp01(frameTime * Easing);
            if (From.Size == To.Size && frameTime <= 10 * 0.016666666f && e > 0 && time >= Start)
            {
                int n = (int)Math.Min(Math.Floor((time - Start) / FrameTime), MaxFrames);
                var s = Begin();
                for (int i = 1; i <= n; i++) Step(ref s, Drive(i));
                var a = s;
                Step(ref s, Drive(n + 1));
                float vx = (s.X - a.X) / FrameTime, vy = (s.Y - a.Y) / FrameTime;
                float key = PanSpeed * next.From.Size * Math.Min(frameTime / 0.016666666f, 10f);
                next = next with { SmoothDt = frameTime, PanX = vx * frameTime / e - DriveX * key, PanY = vy * frameTime / e - DriveY * key };
            }
            return next.Settled(height);
        }

        /// A pan key's release whose drive goes on to the end of the step under way (Releasing).
        internal bool ReleasedDrive => FrameTime > 0 && DriveFrames > 0 && !float.IsPositiveInfinity(DriveFrames) && (DriveX != 0 || DriveY != 0);

        /// The same trajectory from its last step at or before `time`: the same poses, without
        /// stepping again from a start long past (a key held for seconds keeps handing it on;
        /// past MaxFrames the pose would hold).
        internal CameraTrajectory Advanced(double time)
        {
            if (!(FrameTime > 0) || !(time > Start)) return this;
            int n = (int)Math.Min(Math.Floor((Math.Min(time - Start, Duration)) / FrameTime), MaxFrames);
            if (n <= 0) return this;
            var w = SpanAt(n);
            var s = w.A;
            return this with
            {
                Start = Start + n * (double)FrameTime,
                // The curve's speed at that step, so it goes on the same (Between).
                Velocity = VelocityAt(w, 0),
                HasVelocity = 1,
                Duration = Math.Max(0, Duration - n * (double)FrameTime),
                From = new(s.X, s.Y, s.Size),
                SmoothDt = s.Smooth,
                PanX = s.PanX,
                PanY = s.PanY,
                Flight = s.Flight ? 1 : 0,
                // Keys let go before the step: none held from it (the launcher refuses a negative count).
                DriveFrames = Math.Max(0, DriveFrames - n),
            };
        }

        /// The rule's state at `now` (position and the pan left), between steps in a straight
        /// line, as At; false for a straight-line path.
        public bool StateAt(double now, out State state)
        {
            state = default;
            if (!(FrameTime > 0)) return false;
            double age = Math.Max(0, now - Start);
            if (age > Duration) age = Duration;
            double frames = Math.Min(age / FrameTime, MaxFrames);
            int n = (int)frames;
            float t = (float)(frames - n);
            if (t <= 0)
            {
                var s = Begin();
                for (int i = 1; i <= n; i++) Step(ref s, Drive(i));
                state = s;
                return true;
            }
            var w = SpanAt(n);
            state = w.A;
            var pose = Between(w, t, out var free, out var line);
            var b = w.B;
            (state.X, state.Y, state.Size) = (pose.X, pose.Y, pose.Size);
            // As Rebased: the view comes to rest where the steps do.
            state.PanX += (b.PanX - state.PanX) * t + (line.X - free.X);
            state.PanY += (b.PanY - state.PanY) * t + (line.Y - free.Y);
            return true;
        }

        public AsyncCamera.Pose At(double now)
        {
            double age = Math.Max(0, now - Start);
            if (!(FrameTime > 0))
            {
                var p = To;
                if (Duration > 0 && age < Duration)
                {
                    float r = (float)(age / Duration);
                    p = new(From.X + (To.X - From.X) * r, From.Y + (To.Y - From.Y) * r, From.Size + (To.Size - From.Size) * r);
                }
                return Constrain(p);
            }
            if (age > Duration) age = Duration;
            double frames = Math.Min(age / FrameTime, MaxFrames);
            int n = (int)frames;
            float t = (float)(frames - n);
            if (t <= 0)
            {
                var s = Begin();
                for (int i = 1; i <= n; i++) Step(ref s, Drive(i));
                return new(s.X, s.Y, s.Size);
            }
            return Between(SpanAt(n), t);
        }

        // Seconds after Start until the rule moves the view less than `epsilon` (world units) a
        // frame with no key held; infinity while keys are held for good.
        public double Settle(float epsilon)
        {
            if (!(FrameTime > 0)) return Duration;
            bool keys = DriveX != 0 || DriveY != 0;
            if (float.IsPositiveInfinity(DriveFrames) && keys) return double.PositiveInfinity;
            var s = Begin();
            for (int i = 1; i <= MaxFrames; i++)
            {
                float drive = Drive(i);
                var was = s;
                Step(ref s, drive);
                // A flight or pan held at the world's edge goes on in the game's state but not on screen.
                bool still = Math.Abs(s.X - was.X) < epsilon && Math.Abs(s.Y - was.Y) < epsilon && Math.Abs(s.Size - was.Size) < epsilon;
                if (still && !(drive > 0 && keys)) return (i - 1) * (double)FrameTime;
            }
            return MaxFrames * (double)FrameTime;
        }

        // 1/256 of a screen pixel, so what Settle leaves out stays far below one.
        internal static float Epsilon(float size, int height) => 2 * size / (256f * (height > 0 ? height : 1440));
    }

    internal sealed class AsyncCameraMotion
    {
        // NormalCamUpdate accepts at most ten 60 Hz input steps in a single update. Unfocused, a
        // held key is predicted no further than that past the game's frame.
        const float MaximumDriveTime = 10f / 60;
        // A held pan's time step that a much shorter frame replaces (Sample).
        const float LongStep = .1f;
        int generation = -1, frame = -1;
        double lastSample;
        AsyncCamera.Scene last;
        // The last frames' times, for the next one's after a stall (a collection every few frames).
        readonly float[] recentTimes = new float[5];
        int recentCount;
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
                double stamp = scene.SampleTime > 0 ? scene.SampleTime : now;
                bool released = !newWorld && (scene.ReleaseSequence != last.ReleaseSequence || last.Panning && !scene.Panning);
                var limits = scene.PanLimits;
                var law = scene.Law;
                // The trace's T line: the game set a camera target this frame (SetTargetPos: a
                // message focusing the camera, the Home key). A pan key held through that update
                // cancels the flight at once (isTargetPosSet off), so the frame's flight flag can
                // miss it, while the target's zoom goes on.
                if (AsyncCamera.TracePaths && !newWorld && AsyncCamera.IsGameMotion(this) &&
                    (scene.LawTarget.x != last.LawTarget.x || scene.LawTarget.y != last.LawTarget.y))
                    EngineLog.Engine(FormattableString.Invariant(
                        $"camera trace: T {stamp:0.000000} {scene.LawTarget.x:0.00000} {scene.LawTarget.y:0.00000} {scene.LawTarget.z:0.00000}"));
                // In the sandbox the launcher steers a pan button's down and up by the camera's
                // rule from their times (CameraSteer.Button), and the game lands the frames
                // after them where it showed the view (AsyncCameraView.LandGrab): those frames keep
                // the rule, held still while the button is down, for the launcher to steer.
                bool steered = AsyncCamera.SteeredByLauncher && law.x > 0 && scene.LawTarget.w > 0;
                if (steered) released = false;
                if (released)
                {
                    // The display showed the drag at the live pointer, ahead of the game's frame.
                    var origin = Path.At(now);
                    if (AsyncCamera.NativeView?.Invoke() is { } view && view.Generation == version && view.View.Valid)
                        origin = new(view.View.Left + view.View.Width * .5f, view.View.Bottom + view.View.Height * .5f, view.View.Height * .5f);
                    Path = new(now, Math.Clamp(stamp - lastSample, 1.0 / 240, .1), origin, camera, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, limits, scene.Aspect);
                }
                else if ((!scene.Panning || steered) && law.x > 0 && scene.LawTarget.w > 0)
                {
                    // Each game frame starts again from the pose it rendered, with its state.
                    // The next frame's time: this one's, continuing a steady drift (a scene
                    // growing heavier), or the last frames' usual one after a stall.
                    float frameTime = law.x;
                    float previous = number == frame + 1 && last.Law.x > 0 ? last.Law.x : 0;
                    if (number != frame + 1 || newWorld) recentCount = 0;
                    recentTimes[recentCount++ % recentTimes.Length] = law.x;
                    float usual = Median(recentTimes, Math.Min(recentCount, recentTimes.Length));
                    if (law.x > 2 * law.y && law.y > 0) frameTime = law.y;
                    else if (law.x > 1.5f * usual) frameTime = usual;
                    else if (previous > 0 && Math.Abs(law.x - previous) < .1f * law.x) frameTime = 2 * law.x - previous;
                    // ONI steps the camera by the unscaled frame time, which Unity does not cap.
                    frameTime = Math.Clamp(frameTime, 1f / 480, .5f);
                    var pan = scene.Panning ? scene.KeyPan with { x = 0, y = 0 } : scene.KeyPan;
                    float driveX = scene.Panning ? 0 : scene.PanX, driveY = scene.Panning ? 0 : scene.PanY;
                    float driveFrames = driveX == 0 && driveY == 0 ? 0 :
                        scene.WallClockPan ? float.PositiveInfinity : MathF.Ceiling(MaximumDriveTime / frameTime);
                    var target = scene.LawTarget;
                    var previousPath = Path;
                    Path = new(stamp, 0, camera, new(target.x, target.y, target.z), frameTime, law.y, target.w, scene.WheelZoom ? 0 : 1,
                        law.z, law.w, pan.x, pan.y, driveX, driveY, pan.w, pan.z, driveFrames, limits, scene.Aspect);
                    // The curve between steps starts at the speed the last path had there
                    // (CameraTrajectory.Between); from the frame's first step's own speed, each
                    // handover changed it. Not when the zoom's point under the cursor moved: that
                    // speed zoomed about the old one.
                    if (!newWorld && (AsyncCamera.SteadySize(camera.Size, target.z) || previousPath.AnchorX == law.z && previousPath.AnchorY == law.w))
                        Path = Path with { Velocity = previousPath.VelocityAt(stamp), HasVelocity = 1 };
                    // Keep the trajectory the player was following, unless the frame changed
                    // its direction, target, wheel anchor, speed or world limits.
                    // A pan let go goes on with its drive to its step's end (CameraTrajectory.Releasing),
                    // which the game, with the keys up, has no more.
                    if ((steered || scene.WallClockPan) && !newWorld && AsyncCamera.ShownPathAt(stamp, camera) is { } shown &&
                        (shown.DriveX == driveX && shown.DriveY == driveY || steered && driveX == 0 && driveY == 0 && !float.IsPositiveInfinity(shown.DriveFrames)) &&
                        shown.To.Size == target.z &&
                        shown.ZoomRate == target.w && shown.PanSpeed == pan.w && shown.Easing == pan.z &&
                        shown.Limits == limits && shown.Aspect == scene.Aspect && scene.WheelZoom &&
                        float.IsPositiveInfinity(shown.DriveFrames) == float.IsPositiveInfinity(driveFrames) &&
                        SameZoom(shown, camera.Size, law, scene.PixelHeight))
                    {
                        // A held pan keeps the time step of the frame it started on, which can be
                        // a stall's (150 to 300 ms under load). Above a sixth of a second its
                        // release stopped the view dead at the key's up while ONI's next frames
                        // drained the pan on: a 110 to 170 px lurch forward 0.1 to 0.4 s later;
                        // just under, the release drove a whole long step past the up. A frame
                        // two thirds as long or less goes on from the shown pose by its own step.
                        // Not a short step's path: the catch-up frames after a stall (a few ms)
                        // would ease the pan anew and leave the path the display was showing.
                        Path = shown.HeldDrive && shown.FrameTime > LongStep && shown.FrameTime > 1.5f * frameTime && stamp >= shown.Start
                            ? shown.Retimed(stamp, scene.PixelHeight, frameTime) : shown;
                    }
                    else
                    {
                        if (!newWorld && steered && (scene.Panning || last.Panning) && Gripping(previousPath, frameTime, usual, law.y))
                            Path = Path with { FrameTime = previousPath.FrameTime, SmoothDt = previousPath.SmoothAt(stamp) };
                        Path = Path with { Duration = Path.Settle(CameraTrajectory.Epsilon(camera.Size, scene.PixelHeight)) };
                        if (!newWorld && (Resting(previousPath, Path, frameTime, usual, law.y) || ComesToRest(previousPath, Path, stamp, scene.PixelHeight)))
                        {
                            if (stamp < previousPath.Start + previousPath.Duration) Path = previousPath;
                            else
                            {
                                // On the same steps, from the last one at or before the frame: the
                                // pose is the frame's, and the pan keys' changes since the last path's
                                // start are in it. From that start the game replayed them on the frame's
                                // pose (AsyncCamera.SteerByKeys: the key held there, then its release's
                                // step), and the next frame with no key landed a step past the rest the
                                // view showed: 166 to 365 px glides under load.
                                double steps = Math.Floor((stamp - previousPath.Start) / previousPath.FrameTime);
                                double start = steps > 0 ? previousPath.Start + steps * (double)previousPath.FrameTime : previousPath.Start;
                                Path = Path with { Start = start, FrameTime = previousPath.FrameTime, SmoothDt = previousPath.SmoothAt(start) };
                            }
                        }
                    }
                    if (AsyncCamera.TracePaths)
                        EngineLog.Engine(FormattableString.Invariant(
                            $"camera trace: M {(AsyncCamera.IsGameMotion(this) ? 'g' : 'p')} {number} {stamp:0.000000} {law.x:0.0000} {frameTime:0.0000} {Path.FrameTime:0.0000} {Path.Start:0.000000} {Path.From.X:0.00000} {Path.From.Y:0.00000} {Path.DriveX:0} {Path.DriveY:0}"));
                }
                else
                {
                    // A drag (the display follows the pointer), a follow target or the cinema
                    // camera: from the shown pose to the game's in a frame's time; a jump cuts.
                    bool cut = newWorld || Math.Abs(camera.X - last.Camera.X) > camera.Size || Math.Abs(camera.Y - last.Camera.Y) > camera.Size ||
                        camera.Size > 1.5f * last.Camera.Size || last.Camera.Size > 1.5f * camera.Size;
                    var origin = cut ? camera : Path.At(now);
                    double duration = origin == camera ? 0 : Math.Clamp(stamp - lastSample, 1.0 / 240, .1);
                    Path = new(now, duration, origin, camera, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, limits, scene.Aspect);
                }
                (generation, frame, lastSample, last) = (version, number, stamp, scene);
            }
            Moving = now < Path.Start + Path.Duration;
            return Path.At(now);
        }

        // A frame at rest where the last one rested (at its own pose: a pan button holds the view
        // still) keeps the last one's start, frame time and smoothDt: a pan key pressed or a pan
        // button let go then starts the motion from the same step. The launcher steers such an
        // event on the frame it has when the event comes, and the game, a frame later, on the
        // newest frame it rendered, which can still be on its way to the launcher; with each rest
        // frame's own time step the two pans went apart from the event on, and the frame after
        // glided 5 to 27 px. Not over a change of the frame rate by half or more that the frame's
        // own time step, the last frames' usual one and ONI's smoothed one all see: under load,
        // with frames of 40 to 300 ms, one of them often went over (or under) twice the step, and
        // each time the rest frame took a step of its own.
        // Nor once the frame rate has settled away from the kept step: a rest kept a stall's step
        // for as long as one of the three times stayed within twice it (0.081 to 0.091 s for 500
        // frames and more at 15 fps), and the next pan, started on it, eased its release out over
        // that step (36 to 6 px in a refresh).
        static bool Resting(CameraTrajectory previous, CameraTrajectory next, float frameTime, float usual, float smoothDt) =>
            previous.FrameTime > 0 && previous.Duration == 0 && next.Duration == 0 &&
            (Near(previous.FrameTime, frameTime) || Near(previous.FrameTime, usual) || Near(previous.FrameTime, smoothDt)) &&
            !SettledElsewhere(previous.FrameTime, frameTime, usual, smoothDt) &&
            previous.DriveX == next.DriveX && previous.DriveY == next.DriveY && Alike(previous, next);

        // The frame's time step, the last frames' usual one and ONI's smoothed one agree within
        // a tenth, and `step` is a quarter or more away from them.
        static bool SettledElsewhere(float step, float frameTime, float usual, float smoothDt)
        {
            float low = Math.Min(frameTime, Math.Min(usual, smoothDt)), high = Math.Max(frameTime, Math.Max(usual, smoothDt));
            return low > 0 && high < 1.1f * low && (step > 1.25f * high || 1.25f * step < low);
        }

        // A frame that a pan button holds still (in the sandbox, the launcher steers the button),
        // and the first after its up, keep the time step of the frame before, and ONI's smoothDt
        // as that frame's path has it then: the launcher steers the button's up on the frame it
        // has, often an older one, and the game on its newest, and the pan keys held through the
        // drag go on from the up by that step. With each frame's own step (a stall's 0.16 to
        // 0.22 s against 0.05 to 0.09 s under load) the two pans went apart from the up on, and
        // the frame after glided 10 to 33 px. The frame's pose often still settles a zoom by a
        // fraction of a pixel, and the drag moves its target, so Resting misses these. Not over
        // a change of the frame rate by half or more that all three times see, as Resting.
        static bool Gripping(CameraTrajectory previous, float frameTime, float usual, float smoothDt) =>
            previous.FrameTime > 0 &&
            (Near(previous.FrameTime, frameTime) || Near(previous.FrameTime, usual) || Near(previous.FrameTime, smoothDt));

        static bool Near(float step, float rate) => step < 2 * rate && 2 * step > rate;

        // The shown path zooms about the frame's cursor anchor, or as near as makes no difference:
        // the zoom left moves the view by the anchor times the size still to go, so another
        // anchor ends up the anchors' difference times that size away. A right drag moves the
        // cursor while a camera flight's zoom still settles (size 8.0001 to 8.005 for a target
        // of 8, for seconds), and the first frame after the up missed the path the launcher
        // steered the up on: with a step of its own the view glided 27 to 68 px.
        static bool SameZoom(CameraTrajectory shown, float size, Vector4 law, int height)
        {
            if (AsyncCamera.SteadySize(shown.From.Size, shown.To.Size)) return true;
            float left = Math.Abs(size - shown.To.Size), tolerance = CameraTrajectory.Epsilon(size, height) * 64;
            return Math.Abs(shown.AnchorX - law.z) * left <= tolerance && Math.Abs(shown.AnchorY - law.w) * left <= tolerance;
        }

        // The same for the first frame at rest where the last one's path comes to rest, its drive
        // over (a pan key's release; ONI drained the pan in a long frame while the view still
        // eased it out): it keeps that path while it moves, then its step. The launcher often
        // still had the release's frame when the next key went down: steered with the release's
        // step (0.05 to 0.09 s) there and the rest frame's in the game (0.16 to 0.29 s under load,
        // often over twice as long), the view glided 20 to 80 px when the rest frame came. At
        // any frame rate: the frame shows the rest that path eases to, within a quarter pixel.
        static bool ComesToRest(CameraTrajectory previous, CameraTrajectory next, double time, int height)
        {
            if (!(previous.FrameTime > 0) || previous.Duration == 0 || next.Duration != 0 || next.DriveX != 0 || next.DriveY != 0 ||
                float.IsPositiveInfinity(previous.DriveFrames) || !(time >= previous.Start + previous.DriveFrames * (double)previous.FrameTime) ||
                !Alike(previous, next))
                return false;
            var rest = previous.At(previous.Start + previous.Duration);
            float tolerance = CameraTrajectory.Epsilon(next.From.Size, height) * 64;
            return Math.Abs(rest.X - next.From.X) <= tolerance && Math.Abs(rest.Y - next.From.Y) <= tolerance &&
                AsyncCamera.SteadySize(rest.Size, next.From.Size);
        }

        static bool Alike(CameraTrajectory previous, CameraTrajectory next) =>
            previous.To == next.To && previous.Flight == next.Flight && previous.ZoomRate == next.ZoomRate &&
            previous.PanSpeed == next.PanSpeed && previous.Easing == next.Easing && previous.Limits == next.Limits &&
            previous.Aspect == next.Aspect;

        static float Median(float[] values, int count)
        {
            Span<float> sorted = stackalloc float[5];
            values.AsSpan(0, count).CopyTo(sorted);
            sorted = sorted[..count];
            sorted.Sort();
            return sorted[count / 2];
        }
    }
}
