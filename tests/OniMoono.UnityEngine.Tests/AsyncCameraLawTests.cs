using System;
using System.Collections.Generic;
using OniMoono.Engine.Rendering;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// The async camera's motion between game frames (CameraTrajectory, AsyncCameraMotion;
    /// async_camera_law.h is the same in C) against ONI's camera as CameraController.NormalCamUpdate
    /// and ConstrainToWorld (U60 766861) move it, written out here from the decompiled source with
    /// the orthographic camera's matrices: at each game frame the shown pose is the game's, and a
    /// handover changes nothing on screen.
    public class AsyncCameraLawTests
    {
        readonly ITestOutputHelper output;
        public AsyncCameraLawTests(ITestOutputHelper output) => this.output = output;

        const float Aspect = 16f / 9, ZoomSpeed = 5, KeyPanningSpeed = 1.5f, KeyPanningEasing = 9;
        const int Height = 1080;
        static readonly Vector2 WorldMin = new(0, 0), WorldMax = new(256, 384);

        /// ONI's camera, one NormalCamUpdate and ConstrainToWorld a frame.
        sealed class Game
        {
            public Vector3 Position;
            public float Size, SmoothDt, TargetSize = -1;
            public Vector3 KeyPanDelta, TargetPos;
            public bool TargetPosSet, Left, Right, Up, Down;
            Vector2 previousPan; // AsyncCameraView.AccountForHeldPan: the last frame's velocity
            public Vector2 Mouse = new(.5f, .5f); // the cursor's viewport point

            Vector3 ViewportToWorld(Vector3 v) => Position + new Vector3((v.x - .5f) * 2 * Size * Aspect, (v.y - .5f) * 2 * Size, 0);
            Vector3 WorldToViewport(Vector3 w) => new((w.x - Position.x) / (2 * Size * Aspect) + .5f, (w.y - Position.y) / (2 * Size) + .5f, 0);

            public void Update(float unscaledDeltaTime)
            {
                SmoothDt = SmoothDt * 2f / 3f + unscaledDeltaTime / 3f;
                float num = ZoomSpeed;
                Vector3 vector3 = Position;
                Vector3 vector34 = Mouse;
                Vector3 vector33 = ViewportToWorld(vector34);
                float num2 = KeyPanningSpeed / 20f * Size * Mathf.Min(unscaledDeltaTime / 0.016666666f, 10f);
                Size = Mathf.Lerp(Size, TargetSize, num * Mathf.Min(SmoothDt, 0.3f));
                Vector3 vector35 = WorldToViewport(vector33);
                Vector3 vector36 = ViewportToWorld(vector35) - ViewportToWorld(vector34);
                if (TargetPosSet)
                {
                    vector36 = Vector3.Lerp(vector3, TargetPos, num * SmoothDt) - vector3;
                    if (vector36.magnitude < 0.001f)
                    {
                        TargetPosSet = false;
                        vector36 = TargetPos - vector3;
                    }
                }
                Vector3 vector38 = vector3 + vector36;
                if (Left) { KeyPanDelta.x -= num2; TargetPosSet = false; }
                if (Right) { KeyPanDelta.x += num2; TargetPosSet = false; }
                if (Up) { KeyPanDelta.y += num2; TargetPosSet = false; }
                if (Down) { KeyPanDelta.y -= num2; TargetPosSet = false; }
                Vector3 vector39 = new(Mathf.Lerp(0f, KeyPanDelta.x, SmoothDt * KeyPanningEasing), Mathf.Lerp(0f, KeyPanDelta.y, SmoothDt * KeyPanningEasing), 0f);
                KeyPanDelta -= vector39;
                vector38.x += vector39.x;
                vector38.y += vector39.y;
                if ((vector38 - Position).magnitude > 0.001) Position = vector38;
                // AsyncCameraView.AccountForHeldPan (the scene's WallClockPan): a frame over ten
                // 60 Hz steps pans by the last frame's velocity over the whole frame.
                var velocity = new Vector2((Right ? 1 : 0) - (Left ? 1 : 0), (Up ? 1 : 0) - (Down ? 1 : 0)) * (3f * KeyPanningSpeed * Size);
                if (unscaledDeltaTime > 10f / 60)
                {
                    var missed = previousPan * unscaledDeltaTime - velocity * (10f / 60);
                    Position += new Vector3(missed.x, missed.y, 0);
                }
                previousPan = velocity;
                ConstrainToWorld();
            }

            void ConstrainToWorld()
            {
                Vector3 a = ViewportToWorld(Vector3.one * 0.33f), b = ViewportToWorld(Vector3.one - Vector3.one * 0.33f);
                Vector2 size = WorldMax - WorldMin;
                if (b.x - a.x > size.x || b.y - a.y > size.y) return;
                Vector3 offset = Position - a;
                Position = new Vector3(Mathf.Max(WorldMin.x, a.x), Mathf.Max(WorldMin.y, a.y), 0) + offset;
                offset = Position - b;
                Position = new Vector3(Mathf.Min(WorldMax.x, b.x), Mathf.Min(WorldMax.y * 1.1f, b.y), 0) + offset;
            }

            public AsyncCamera.Pose Pose => new(Position.x, Position.y, Size);

            /// What the render snapshot reads after the frame (AsyncCameraView.Read, AsyncCameraSetup).
            public AsyncCamera.Scene Scene(double frameStart, float dt) => new(1, 1, 0, new(WorldMin.x, WorldMin.y, WorldMax.x - WorldMin.x, WorldMax.y - WorldMin.y),
                Pose, Aspect, PanX: (Right ? 1 : 0) - (Left ? 1 : 0), PanY: (Up ? 1 : 0) - (Down ? 1 : 0), SampleTime: frameStart,
                KeyPan: new Vector4(KeyPanDelta.x, KeyPanDelta.y, KeyPanningEasing, KeyPanningSpeed / 20f),
                PanLimits: new(WorldMin.x, WorldMin.y, WorldMax.x - WorldMin.x, WorldMax.y - WorldMin.y), WheelZoom: !TargetPosSet,
                PixelHeight: Height, WallClockPan: true,
                Law: new Vector4(dt, SmoothDt, (Mouse.x - .5f) * 2 * Aspect, (Mouse.y - .5f) * 2),
                LawTarget: new Vector4(TargetPos.x, TargetPos.y, TargetSize, ZoomSpeed));
        }

        static float Pixels(AsyncCamera.Pose a, AsyncCamera.Pose b, float size)
        {
            float scale = Height / (2 * size);
            return Math.Max(Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)) * scale, Math.Abs(a.Size - b.Size) * scale * Aspect);
        }

        /// Runs `frames` game frames of `dt(k)` with `input(game, k)` before each, the display
        /// sampling between them; returns the worst difference at a game frame's time between the
        /// shown pose and the game's, and the worst jump at a handover (a frame's picture arriving
        /// `latency` frames after its start), both in pixels, leaving out frames whose input changed; and the largest step a frame took.
        static (float Frame, float Snap, float Step) Run(Game game, int frames, Func<int, float> dt, Action<Game, int> input, double latency = .5)
        {
            float snapSum = 0; int snapCount = 0;
            var motion = new AsyncCameraMotion();
            double time = 10;
            float first = dt(0);
            game.SmoothDt = first;
            motion.Sample(1, 0, game.Scene(time, first), time);
            float worstFrame = 0, worstSnap = 0, largestStep = 0;
            for (int k = 1; k <= frames; k++)
            {
                var held = (game.Left, game.Right, game.Up, game.Down, game.TargetPosSet, game.TargetPos, game.TargetSize);
                input(game, k);
                // A key pressed or let go, or a new flight: input the display cannot know of
                // before the game's frame. The frame after it is measured again.
                bool changed = held != (game.Left, game.Right, game.Up, game.Down, game.TargetPosSet, game.TargetPos, game.TargetSize);
                float step = dt(k);
                time += step;
                // The display at the next frame's start, before its picture arrives.
                var shown = motion.Sample(1, k - 1, game.Scene(time - step, dt(k - 1)), time);
                var before = game.Pose;
                game.Update(step);
                largestStep = Math.Max(largestStep, Pixels(before, game.Pose, game.Size));
                if (!changed) worstFrame = Math.Max(worstFrame, Pixels(shown, game.Pose, game.Size));
                double arrival = time + latency * step;
                var old = motion.Sample(1, k - 1, game.Scene(time - step, dt(k - 1)), arrival);
                var handed = motion.Sample(1, k, game.Scene(time, step), arrival);
                if (!changed) { worstSnap = Math.Max(worstSnap, Pixels(old, handed, game.Size)); snapSum += Pixels(old, handed, game.Size); snapCount++; }
            }
            LastMean = snapSum / Math.Max(1, snapCount);
            return (worstFrame, worstSnap, largestStep);
        }

        /// The mean handover jump of the last Run, in pixels.
        static float LastMean;

        static Game Flight(float size = 10) => new()
        {
            Position = new(60, 80, 0), Size = size, TargetSize = 24, TargetPos = new(180, 260, 0), TargetPosSet = true,
        };

        static Game Zoom() => new() { Position = new(120, 160, 0), Size = 8, TargetSize = 40, Mouse = new(.8f, .3f) };

        public static IEnumerable<object[]> Rates => [[3], [5], [15], [30], [60]];

        /// A camera at rest hands over the time step it came to rest with: a pan key pressed then is
        /// steered by the launcher on the frame it has and by the game on the newest one it
        /// rendered, which can still be on its way, and the two pans must be the same one. A change
        /// of the frame rate by half or more (a stall) takes the new frame's.
        [Fact]
        public void ARestingCameraKeepsItsTimeStep()
        {
            var game = new Game { Position = new(60, 80, 0), Size = 10, TargetSize = 10, SmoothDt = 1f / 15 };
            var motion = new AsyncCameraMotion();
            motion.Sample(1, 0, game.Scene(10, 1f / 15), 10);
            var rested = motion.Path;
            game.Update(.059f);
            motion.Sample(1, 1, game.Scene(10.059, .059f), 10.06);
            Assert.Equal((rested.Start, rested.FrameTime, rested.SmoothDt), (motion.Path.Start, motion.Path.FrameTime, motion.Path.SmoothDt));
            Assert.Equal(0, motion.Path.Duration);
            // The game slows to 5 fps for good: from the third such frame (the usual time) on.
            double time = 10.059;
            for (int k = 2; k <= 4; k++)
            {
                game.Update(.2f);
                time += .2;
                motion.Sample(1, k, game.Scene(time, .2f), time + .01);
            }
            Assert.Equal(.2f, motion.Path.FrameTime, 4);
            // Moving, a frame's own.
            game.Right = true;
            game.Update(.21f);
            motion.Sample(1, 5, game.Scene(time + .21, .21f), time + .22);
            Assert.True(motion.Path.Duration > 0);
            Assert.InRange(motion.Path.FrameTime, .15f, .3f);
        }

        /// A rest that came with a stall's step keeps it while the frame rate is uneven, and takes
        /// the frame's own once the frame's, the usual and ONI's smoothed times have settled on
        /// another (the next pan then eases out its release by the frame rate it runs at).
        [Fact]
        public void ARestLetsGoOfAStallsStepOnceTheFrameRateSettles()
        {
            var game = new Game { Position = new(60, 80, 0), Size = 10, TargetSize = 10, SmoothDt = .091f };
            var motion = new AsyncCameraMotion();
            double time = 10;
            motion.Sample(1, 0, game.Scene(time, .091f), time);
            Assert.Equal(.091f, motion.Path.FrameTime, 4);
            for (int k = 1; k <= 12; k++)
            {
                game.Update(1f / 15);
                time += 1.0 / 15;
                motion.Sample(1, k, game.Scene(time, 1f / 15), time + .01);
                if (k == 2) Assert.Equal(.091f, motion.Path.FrameTime, 4);
            }
            Assert.Equal(1f / 15, motion.Path.FrameTime, 4);
            Assert.Equal(0, motion.Path.Duration);
        }

        /// Frames a pan button holds still, and the first after its up, keep the step of the frame
        /// before (the launcher steers the button's up on the frame it has, the game on its
        /// newest), also over a stall's frame; a change of the frame rate by half or more that all three times see takes the
        /// frame's own.
        [Fact]
        public void AGrippedFrameKeepsTheStepItWasGrippedOn()
        {
            var game = new Game { Position = new(60, 80, 0), Size = 10, TargetSize = 10, Right = true, SmoothDt = 1f / 15 };
            var motion = new AsyncCameraMotion();
            AsyncCamera.SteeredByLauncher = true;
            try
            {
                double time = 50;
                motion.Sample(1, 0, game.Scene(time, 1f / 15), time);
                var held = motion.Path;
                Assert.Equal(1f / 15, held.FrameTime, 4);
                // The drag: a stall's frame, then one nearer the usual time, the target moving.
                (float Dt, float X)[] frames = [(.22f, 61), (.08f, 62)];
                int k = 1;
                foreach (var (dt, x) in frames)
                {
                    game.SmoothDt = game.SmoothDt * 2f / 3f + dt / 3f;
                    time += dt;
                    (game.Position, game.TargetPos, game.KeyPanDelta) = (new(x, 80, 0), new(x, 80, 0), Vector3.zero);
                    motion.Sample(1, k++, game.Scene(time, dt) with { Panning = true }, time + .01);
                    Assert.Equal(held.FrameTime, motion.Path.FrameTime);
                    Assert.Equal(0, motion.Path.Duration);
                }
                // The button's up, the key still held: the first frame after it, another stall's.
                game.SmoothDt = game.SmoothDt * 2f / 3f + .17f / 3f;
                time += .17;
                motion.Sample(1, k++, game.Scene(time, .17f), time + .01);
                Assert.Equal(held.FrameTime, motion.Path.FrameTime);
                Assert.True(motion.Path.HeldDrive);
                // The game slows to 3 fps for good: once all three times see it, the frame's own.
                for (int n = 0; n < 6; n++)
                {
                    game.SmoothDt = game.SmoothDt * 2f / 3f + .33f / 3f;
                    time += .33;
                    motion.Sample(1, k++, game.Scene(time, .33f) with { Panning = true }, time + .01);
                }
                Assert.InRange(motion.Path.FrameTime, .15f, .34f);
            }
            finally { AsyncCamera.SteeredByLauncher = false; }
        }

        /// A frame at rest where a pan key's release comes to rest keeps the release's path while
        /// it moves, then its step: the launcher can still have the release's frame when the next
        /// key goes down. Also after a long frame (ONI drains its pan in one), at any frame rate;
        /// a frame off that rest has its own.
        [Theory]
        [InlineData(.1, .3f, false)]
        [InlineData(2, .3f, false)]
        [InlineData(.1, .3f, true)]
        public void ARestAfterAReleaseKeepsTheReleasesStep(double after, float dt, bool off)
        {
            var game = new Game { Position = new(60, 80, 0), Size = 10, TargetSize = 10, SmoothDt = 1f / 15 };
            var motion = new AsyncCameraMotion();
            double time = 10;
            motion.Sample(1, 0, game.Scene(time, 1f / 15), time);
            int k = 1;
            for (; k <= 7; k++)
            {
                game.Right = k <= 6;
                game.Update(1f / 15);
                time += 1f / 15;
                motion.Sample(1, k, game.Scene(time, 1f / 15), time + .01);
            }
            var released = motion.Path;
            Assert.InRange(released.Duration, .15, 1.5);
            // A long frame that ends at the release's rest (AsyncCameraView.AccountForHeldPan
            // lands such frames on the display's path), or off it by a world unit.
            time = released.Start + after;
            var rest = released.At(released.Start + released.Duration);
            (game.Position, game.KeyPanDelta) = (new(rest.X + (off ? 1 : 0), rest.Y, 0), Vector3.zero);
            game.SmoothDt = game.SmoothDt * 2f / 3f + dt / 3f;
            motion.Sample(1, k, game.Scene(time, dt), time + .01);
            if (off)
                Assert.Equal((time, 0.0), (motion.Path.Start, motion.Path.Duration));
            else if (after < released.Duration)
                Assert.Equal(released, motion.Path);
            else
            {
                Assert.Equal(0, motion.Path.Duration);
                Assert.Equal(released.FrameTime, motion.Path.FrameTime);
                // On the release's steps, from the last one at or before the frame, with ONI's
                // smoothDt there.
                double steps = (motion.Path.Start - released.Start) / released.FrameTime;
                Assert.Equal(Math.Round(steps), steps, 4);
                Assert.InRange(motion.Path.Start, time - released.FrameTime, time);
                Assert.Equal(released.SmoothAt(motion.Path.Start), motion.Path.SmoothDt);
                // A key let go after the release's start is in the frame's pose: replayed on its
                // path (AsyncCamera.SteerByKeys), it moves the view no further.
                (double Down, double Up) Keys(int slot) => slot == 1 ? (released.Start - .5, released.Start + .01) : (double.NaN, double.NaN);
                var steered = AsyncCamera.SteerByKeys(motion.Path, time + .3, 1440, Keys);
                Assert.Equal(rest.X, steered.At(time + .3).X, 3);
            }
        }

        [Theory, MemberData(nameof(Rates))]
        public void AFlightLandsOnEachGameFrame(int fps)
        {
            var (frame, snap, step) = Run(Flight(), 4 * fps, _ => 1f / fps, (_, _) => { });
            output.WriteLine($"flight at {fps} fps: frame {frame:0.000} px, snap {snap:0.000} px");
            Assert.InRange(frame, 0, .5f);
            Assert.InRange(snap, 0, .5f);
        }

        [Theory, MemberData(nameof(Rates))]
        public void AWheelZoomKeepsThePointUnderTheCursor(int fps)
        {
            var (frame, snap, step) = Run(Zoom(), 3 * fps, _ => 1f / fps, (_, _) => { });
            output.WriteLine($"zoom at {fps} fps: frame {frame:0.000} px, snap {snap:0.000} px");
            Assert.InRange(frame, 0, .5f);
            Assert.InRange(snap, 0, .5f);
        }

        [Theory, MemberData(nameof(Rates))]
        public void AHeldKeyPansAndEasesOutAtTheGamesSpeed(int fps)
        {
            var game = new Game { Position = new(60, 120, 0), Size = 12, TargetSize = 12 };
            // Held for two seconds, then let go; the world's right edge stops the pan.
            var (frame, snap, step) = Run(game, 5 * fps, _ => 1f / fps, (g, k) => g.Right = k <= 2 * fps);
            output.WriteLine($"key pan at {fps} fps: frame {frame:0.000} px, snap {snap:0.000} px");
            Assert.InRange(frame, 0, .5f);
            Assert.InRange(snap, 0, .5f);
        }

        [Fact]
        public void PanZoomAndFlightTogetherAtAVaryingFrameTime()
        {
            // The frame time drifts between 1/60 and 1/20 s, as a heavy scene coming into view.
            Func<int, float> dt = k => 1f / 60 + (1f / 20 - 1f / 60) * .5f * (1 - MathF.Cos(k * .05f));
            var game = new Game { Position = new(60, 120, 0), Size = 12, TargetSize = 20, Mouse = new(.3f, .6f) };
            var (frame, snap, step) = Run(game, 240, dt, (g, k) =>
            {
                g.Up = k is > 20 and < 120;
                g.Left = k is > 60 and < 100;
                g.Down = k is > 125 and < 140;
                if (k == 150) (g.TargetPos, g.TargetPosSet, g.TargetSize) = (new(200, 100, 0), true, 9);
            });
            output.WriteLine($"mixed, drifting frame time: frame {frame:0.000} px, snap {snap:0.000} px, largest step {step:0} px");
            Assert.InRange(frame, 0, .5f);
            // Between frames the old and the new trajectory assume slightly different frame times.
            Assert.InRange(snap, 0, .01f * step);
        }

        [Fact]
        public void ACollectionEveryFewFramesBarelyMovesTheHandedOverView()
        {
            // A held key at 60 fps with a 70 ms frame every fifth (forced collections): the
            // display can't know a stall is coming, but after it the next frame is the usual one,
            // not the stall's (before, a mean of 5.8 px and up to 50 px).
            var game = new Game { Position = new(60, 120, 0), Size = 12, TargetSize = 12 };
            var (frame, snap, step) = Run(game, 300, k => k % 5 == 0 ? .07f : 1f / 60, (g, k) => g.Right = k <= 250);
            output.WriteLine($"key pan, a stall every fifth frame: frame {frame:0.0} px, snap {snap:0.0} px, mean {LastMean:0.00} px, largest step {step:0} px");
            Assert.InRange(LastMean, 0, 2);
            Assert.InRange(snap, 0, 30);
        }

        [Fact]
        public void TheStateOfAHeldPanIsWhereTheDisplayShowsIt()
        {
            // The sandbox lands a held pan's frame on the display's state (AsyncCamera.HeldPanAt):
            // its position is the shown pose's, between steps too, with the pan it has left.
            var game = new Game { Position = new(60, 120, 0), Size = 12, TargetSize = 12, Right = true };
            var motion = new AsyncCameraMotion();
            game.SmoothDt = 1f / 60;
            for (int k = 0; k < 5; k++)
            {
                game.Update(1f / 60);
                motion.Sample(1, k, game.Scene(10 + k / 60.0, 1f / 60), 10 + k / 60.0);
            }
            var path = motion.Path;
            for (double t = 0; t < .2; t += .007)
            {
                Assert.True(path.StateAt(path.Start + t, out var state));
                var pose = path.At(path.Start + t);
                Assert.Equal(pose.X, state.X, 4);
                Assert.Equal(pose.Y, state.Y, 4);
                Assert.Equal(pose.Size, state.Size, 4);
                Assert.True(state.PanX > 0);
            }
        }

        [Fact]
        public void APanIntoTheWorldsEdgeKeepsItsSpeedUpToTheEdge()
        {
            // ConstrainToWorld clamps the game's step, not the straight line to it: between two
            // frames the view goes on at the pan's speed and stops at the edge (async_camera_law.h
            // camera_law_between), and the rule's state, a key's rebase and the pose agree there.
            var path = new CameraTrajectory(0, double.PositiveInfinity, new(60, 300, 12), new(60, 300, 12), 1f / 15, 1f / 15, ZoomSpeed, 0, 0, 0,
                0, 0, 0, 1, KeyPanningSpeed / 20, KeyPanningEasing, float.PositiveInfinity, new(0, 0, 256, 320), Aspect);
            float top = 320 * 1.1f - .34f * 12;
            double refresh = 1 / 60.0;
            float last = path.At(0).Y, speed = 0;
            int stopped = 0;
            for (int i = 1; i < 600 && stopped == 0; i++)
            {
                double now = i * refresh;
                var p = path.At(now);
                Assert.True(p.Y <= top + 1e-4f);
                Assert.True(path.StateAt(now, out var state));
                Assert.Equal(p.Y, state.Y, 4);
                Assert.Equal(p.Y, path.WithKeys(now, Height, 0, 1).At(now).Y, 3);
                float step = p.Y - last;
                if (p.Y < top - 1e-4f)
                {
                    if (i > 30) Assert.True(step >= speed * .97f, $"refresh {i}: {step} after {speed}");
                    speed = step;
                }
                else stopped = i;
                last = p.Y;
            }
            Assert.True(stopped > 30 && speed > 0);
            Assert.Equal(top, path.At(stopped * refresh + 1).Y, 3);
        }

        [Fact]
        public void AnAdvancedTrajectoryShowsTheSamePoses()
        {
            // A landed frame hands the display the trajectory it showed (AsyncCamera.ShownPathAt),
            // advanced to its last step: a key held for minutes neither steps again from the key's
            // time nor reaches MaxFrames, and the view does not move by it.
            var path = new CameraTrajectory(10, double.PositiveInfinity, new(60, 120, 12), new(60, 120, 12), 1f / 15, 1f / 15, ZoomSpeed, 0, 0, 0,
                .3f, 0, 1, -1, KeyPanningSpeed / 20, KeyPanningEasing, float.PositiveInfinity, new(0, 0, 4096, 4096), Aspect);
            foreach (double later in new[] { .03, .5, 7.21 })
            {
                var advanced = path.Advanced(path.Start + later);
                Assert.True(advanced.Start <= path.Start + later && advanced.Start > path.Start + later - path.FrameTime - 1e-9);
                for (double t = 0; t < .3; t += .011)
                {
                    var a = path.At(path.Start + later + t);
                    var b = advanced.At(path.Start + later + t);
                    Assert.Equal(a.X, b.X, 3);
                    Assert.Equal(a.Y, b.Y, 3);
                }
            }
            // A finite hold keeps its release: the keys let go after the same step.
            var released = path with { DriveFrames = 20, Duration = 3 };
            var r = released.Advanced(released.Start + .7);
            Assert.Equal(released.At(12.5).X, r.At(12.5).X, 3);
            Assert.Equal(released.At(12.5).Y, r.At(12.5).Y, 3);
            // Past the release and the end: no keys held and no time left, never less (the
            // launcher refuses a frame with a negative count, SandboxCameraFrame.Problem).
            var late = released.Advanced(released.Start + 5);
            Assert.Equal(0, late.DriveFrames);
            Assert.True(late.Duration >= 0);
        }

        [Theory]
        [InlineData(30, 19.999996f, 20f, true)]
        [InlineData(180, 16.000027f, 16f, true)]
        [InlineData(15, 17f, 20f, true)]
        [InlineData(180, 20f, 16f, true)]
        [InlineData(30, 19.999996f, 20f, false)]
        [InlineData(180, 16.000027f, 16f, false)]
        public void AZoomingPanContinuesTheShownPathAcrossAStall(int fps, float size, float target, bool steering)
        {
            // A wheel zoom can stay a few ulps from its target indefinitely. A collection
            // holds up input, then turns up in the NEXT frame's delta. Neither frame should
            // restart the trajectory or apply the pan a second time.
            float dt = 1f / fps;
            var game = new Game
            {
                Position = new(60, 120, 0), Size = size, TargetSize = target, Right = true,
                Mouse = new(.8f, .3f), SmoothDt = dt
            };
            var display = new AsyncCameraMotion();
            double now = 15;
            AsyncCamera.SteeredByLauncher = steering;
            try
            {
                var scene = game.Scene(now, dt);
                AsyncCamera.NoteScene(71, 0, scene);
                display.Sample(71, 0, scene, now);
                var uninterrupted = display.Path;
                int frame = 0;
                foreach ((double elapsed, float reported) in new[] { (.139 + dt, dt), (.006, .139f + dt), (.011, .006f), (.018, .011f) })
                {
                    now += elapsed;
                    game.Update(reported);
                    var landed = AsyncCamera.ShownMotion(now, new Vector4(0, 0, target, ZoomSpeed));
                    Assert.True(landed.HasValue);
                    var (pan, zoom) = landed.Value;
                    game.Position = new(pan.x, pan.y, 0);
                    game.KeyPanDelta = new(pan.z, pan.w, 0);
                    game.Size = zoom;
                    scene = game.Scene(now, reported);
                    AsyncCamera.NoteScene(71, ++frame, scene);
                    display.Sample(71, frame, scene, now);
                    for (int tick = 0; tick <= 6; tick++)
                    {
                        double at = now + tick / 180.0;
                        var expected = uninterrupted.At(at);
                        var actual = display.Path.At(at);
                        Assert.Equal(expected.X, actual.X, 3);
                        Assert.Equal(expected.Y, actual.Y, 3);
                        Assert.Equal(expected.Size, actual.Size, 3);
                    }
                }
            }
            finally { AsyncCamera.SteeredByLauncher = false; }
        }

        [Fact]
        public void ANewZoomTargetOrFlightDoesNotInheritTheOldPan()
        {
            var game = new Game { Position = new(60, 120, 0), Size = 12, TargetSize = 9, SmoothDt = 1f / 60 };
            AsyncCamera.SteeredByLauncher = true;
            try
            {
                AsyncCamera.NoteScene(72, 0, game.Scene(20, 1f / 60));
                Assert.Null(AsyncCamera.ShownMotion(20.02, new Vector4(0, 0, 14, ZoomSpeed)));
                Assert.Null(AsyncCamera.ShownAt(20.02));
                Assert.NotNull(AsyncCamera.ShownMotion(20.02, new Vector4(0, 0, 9, ZoomSpeed)));
                game.TargetPosSet = true;
                game.TargetPos = new(30, 150, 0);
                AsyncCamera.NoteScene(72, 1, game.Scene(20.03, 1f / 60));
                Assert.Null(AsyncCamera.ShownMotion(20.04, new Vector4(0, 0, 9, ZoomSpeed)));
            }
            finally { AsyncCamera.SteeredByLauncher = false; }
        }

        [Fact]
        public void AReleasedPanLandsWhereItRestsAfterItsEnd()
        {
            // A pan key let go keeps its drive to the end of the step under way (Releasing). A
            // frame that comes after that path settled (a long frame) lands where the view came
            // to rest, not where the game's own held time put it (a 120 to 275 px glide back).
            var game = new Game { Position = new(60, 120, 0), Size = 12, TargetSize = 12, Right = true, SmoothDt = 1f / 15 };
            var times = AsyncCamera.PanKeyTime;
            AsyncCamera.PanKeyTime = slot => slot == 1 ? (39.5, 40.03) : (double.NaN, double.NaN);
            AsyncCamera.SteeredByLauncher = true;
            try
            {
                AsyncCamera.NoteScene(76, 0, game.Scene(40, 1f / 15) with { CameraKeys = 1 });
                var zoom = new Vector4(0, 0, 12, ZoomSpeed);
                var rest = AsyncCamera.ShownMotion(41.3, zoom);
                Assert.True(rest.HasValue);
                var later = AsyncCamera.ShownMotion(41.6, zoom);
                Assert.True(later.HasValue);
                Assert.Equal(rest.Value.Pan.x, later.Value.Pan.x, 4);
                Assert.True(rest.Value.Pan.x > 60.5f);
                Assert.True(Math.Abs(rest.Value.Pan.z) < .01f);
                Assert.Equal(rest, AsyncCamera.ShownRelease(41.3, zoom));
                // Long after, the game has the view: nothing to land on.
                Assert.Null(AsyncCamera.ShownMotion(45, zoom));
                // A key pressed after the frame (ONI has yet to flag it) is no release.
                game.Right = false;
                AsyncCamera.NoteScene(76, 1, game.Scene(41, 1f / 15) with { CameraKeys = 1 });
                AsyncCamera.PanKeyTime = slot => slot == 1 ? (41.03, double.NaN) : (double.NaN, double.NaN);
                Assert.NotNull(AsyncCamera.ShownMotion(41.1, zoom));
                Assert.Null(AsyncCamera.ShownRelease(41.1, zoom));
            }
            finally
            {
                AsyncCamera.SteeredByLauncher = false;
                AsyncCamera.PanKeyTime = times;
            }
        }

        [Fact]
        public void ASettledZoomCanFinishAndTheNextGrabCanLand()
        {
            var game = new Game { Position = new(70, 120, 0), Size = 16.000027f, TargetSize = 16, SmoothDt = 1f / 180 };
            AsyncCamera.SteeredByLauncher = true;
            try
            {
                AsyncCamera.NoteScene(73, 0, game.Scene(25, 1f / 180));
                Assert.Null(AsyncCamera.ShownMotion(25.02, new Vector4(0, 0, 16, ZoomSpeed)));
                Assert.NotNull(AsyncCamera.ShownAt(25.02));
            }
            finally { AsyncCamera.SteeredByLauncher = false; }
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(1, false)]
        [InlineData(3, true)]
        public void OnlyAnAcceptedWheelTurnUsesItsTime(int keys, bool acceptsWheel)
        {
            // A second notch before the next poll is part of the same turn. Its first
            // event sets the time, the game sets the target. A panel can own the wheel.
            var game = new Game { Position = new(70, 120, 0), Size = 12, TargetSize = 12, SmoothDt = 1f / 30 };
            var times = AsyncCamera.PanKeyTime;
            AsyncCamera.PanKeyTime = _ => (double.NaN, double.NaN);
            AsyncCamera.SteeredByLauncher = true;
            try
            {
                // A world of each case's own: the cases share AsyncCamera's frames.
                var scene = game.Scene(30, 1f / 30) with { CameraKeys = keys };
                AsyncCamera.NoteScene(74 + keys, 0, scene);
                AsyncCamera.SteerWheel(1, 30.01);
                AsyncCamera.SteerWheel(1, 30.02);
                Assert.Null(AsyncCamera.ShownMotion(30.03, new Vector4(0, 0, 12, ZoomSpeed)));
                var turn = AsyncCamera.ShownMotion(30.03, new Vector4(0, 0, 10, ZoomSpeed));
                Assert.Equal(acceptsWheel, turn.HasValue);
                // 0.6 of a 30 fps step from 30.01, on the curve between steps (11.8 on a straight line).
                if (acceptsWheel) Assert.Equal(11.7927f, turn.Value.Size, 3);
                AsyncCamera.NoteScene(74 + keys, 1, scene with { SampleTime = 30.04 });
                Assert.Null(AsyncCamera.ShownMotion(30.05, new Vector4(0, 0, 10, ZoomSpeed)));
            }
            finally
            {
                AsyncCamera.SteeredByLauncher = false;
                AsyncCamera.PanKeyTime = times;
            }
        }

        [Fact]
        public void AFrameSampledAfterTheNextViewWasReadStillLands()
        {
            // The presenter's render thread can sample a frame after the game thread read the
            // view for the next one (AsyncCamera.ShownAt): that frame still lands where the view
            // was shown at its own time.
            var game = new Game { Position = new(60, 120, 0), Size = 12, TargetSize = 12, Right = true, SmoothDt = 1f / 15 };
            AsyncCamera.SteeredByLauncher = true;
            try
            {
                for (int k = 0; k < 4; k++)
                {
                    game.Update(1f / 15);
                    AsyncCamera.NoteScene(1, k, game.Scene(10 + k / 15.0, 1f / 15));
                }
                double first = 10 + 4 / 15.0, second = first + 1 / 15.0;
                var shown = AsyncCamera.ShownAt(first);
                Assert.NotNull(shown);
                Assert.NotNull(AsyncCamera.ShownAt(second));
                var landed = AsyncCamera.ShownPathAt(first, new(shown.Value.x, shown.Value.y, 12));
                Assert.NotNull(landed);
                Assert.Equal(shown.Value.x, landed.Value.At(first).X, 3);
            }
            finally { AsyncCamera.SteeredByLauncher = false; }
        }

        [Fact]
        public void AHeldPanLandsAfterAZoomThatStoppedAnUlpShort()
        {
            // ONI's zoom eases in by Mathf.Lerp, whose step rounds to nothing an ulp or two short
            // of the target: after a wheel zoom the size stays unequal to its target for good. A
            // held pan's frames still land where the view was shown (AsyncCamera.ShownAt).
            float target = 8, stuck = MathF.BitDecrement(target);
            Assert.Equal(stuck, Mathf.Lerp(stuck, target, ZoomSpeed * (1f / 15)));
            var game = new Game { Position = new(60, 120, 0), Size = stuck, TargetSize = target, Right = true, SmoothDt = 1f / 15 };
            AsyncCamera.SteeredByLauncher = true;
            try
            {
                for (int k = 0; k < 4; k++)
                {
                    game.Update(1f / 15);
                    AsyncCamera.NoteScene(1, 100 + k, game.Scene(20 + k / 15.0, 1f / 15));
                }
                Assert.NotEqual(target, game.Size);
                double next = 20 + 4 / 15.0;
                var shown = AsyncCamera.ShownAt(next);
                Assert.NotNull(shown);
                var landed = AsyncCamera.ShownPathAt(next, new(shown.Value.x, shown.Value.y, game.Size));
                Assert.NotNull(landed);
                Assert.Equal(shown.Value.x, landed.Value.At(next).X, 3);
                // A zoom still under way is not steady: those frames keep their own trajectory.
                Assert.False(AsyncCamera.SteadySize(8.01f, target));
                Assert.True(AsyncCamera.SteadySize(stuck, target));
            }
            finally { AsyncCamera.SteeredByLauncher = false; }
        }

        /// A held pan's frame keeps the shown path while a camera flight's zoom still settles, the
        /// cursor moved (a right drag): the zoom left moves the view by the anchor times the size
        /// to go, a fraction of a pixel here. A zoom with far to go keeps the frame's own anchor.
        [Fact]
        public void AHeldPanLandsWhileAZoomSettlesUnderAMovedCursor()
        {
            AsyncCamera.SteeredByLauncher = true;
            try
            {
                int generation = 7;
                foreach (var (size, keeps) in new[] { (8.002f, true), (8.5f, false) })
                {
                    generation++;
                    var game = new Game { Position = new(60, 120, 0), Size = size, TargetSize = 8, Right = true, SmoothDt = 1f / 15 };
                    var motion = new AsyncCameraMotion();
                    var first = game.Scene(30, 1f / 15);
                    AsyncCamera.NoteScene(generation, 0, first);
                    motion.Sample(generation, 0, first, 30);
                    var held = motion.Path;
                    Assert.False(AsyncCamera.SteadySize(held.From.Size, held.To.Size));
                    double next = 30 + 1.0 / 15;
                    // A zoom under way: the frame lands where the view was shown (ShownMotion with the zoom).
                    var shown = AsyncCamera.ShownMotion(next, new Vector4(0, 0, 8, ZoomSpeed));
                    Assert.NotNull(shown);
                    game.Position = new(shown.Value.Pan.x, shown.Value.Pan.y, 0);
                    game.Size = shown.Value.Size;
                    // The cursor is elsewhere now.
                    game.Mouse = new(.9f, .15f);
                    motion.Sample(generation, 1, game.Scene(next, 1f / 15), next);
                    Assert.Equal(keeps, motion.Path.Start == held.Start);
                    Assert.Equal(keeps, motion.Path.AnchorX == held.AnchorX);
                }
            }
            finally { AsyncCamera.SteeredByLauncher = false; }
        }

        [Fact]
        public void AJitteringFrameTimeStaysWithinATenthOfAStep()
        {
            // ±15% from frame to frame: the next frame's time is not known, so the shown pose
            // can differ from the game's by what the difference in time moves it.
            var random = new System.Random(7);
            var times = new float[200];
            for (int i = 0; i < times.Length; i++) times[i] = 1f / 30 * (1 + .15f * (2 * (float)random.NextDouble() - 1));
            var (frame, snap, step) = Run(Flight(), 150, k => times[k], (_, _) => { });
            output.WriteLine($"flight, jittering frame time: frame {frame:0.000} px, snap {snap:0.000} px, largest step {step:0} px");
            // A frame 15% late moves about 5% further (smoothDt takes a third of the change),
            // the display 15%: a tenth of a step, at most.
            Assert.InRange(frame, 0, .12f * step);
            Assert.InRange(snap, 0, .12f * step);
        }

        [Fact]
        public void AFrameWithNoKeyEitherSideLandsOnAReleasedPan()
        {
            // AsyncCameraView.AccountForHeldPan. The frame that took a pan key's release landed on
            // the display's motion with ONI's pan drained; the next one, short and with no pan
            // left, was left to ONI, which stopped short of the view the display had driven on
            // to the end of the step under way: it glided back 174 px at 14 fps.
            const int Left = 1;
            Assert.Equal(OniMoono.GameTweaks.AsyncCameraLanding.Motion,
                OniMoono.GameTweaks.AsyncCameraLandings.For(true, true, 0, Left, false, false));
            Assert.Equal(OniMoono.GameTweaks.AsyncCameraLanding.Release,
                OniMoono.GameTweaks.AsyncCameraLandings.For(true, false, 0, 0, false, false));
            // Keys held on with ONI's pan under way, or a zoom: the display's motion.
            Assert.Equal(OniMoono.GameTweaks.AsyncCameraLanding.Motion,
                OniMoono.GameTweaks.AsyncCameraLandings.For(true, false, Left, Left, true, false));
            Assert.Equal(OniMoono.GameTweaks.AsyncCameraLanding.Motion,
                OniMoono.GameTweaks.AsyncCameraLandings.For(true, false, 0, 0, false, true));
            // A key ONI took without its time, or a frame after a gap: ONI's own.
            Assert.Equal(OniMoono.GameTweaks.AsyncCameraLanding.None,
                OniMoono.GameTweaks.AsyncCameraLandings.For(true, false, Left, 0, false, false));
            Assert.Equal(OniMoono.GameTweaks.AsyncCameraLanding.None,
                OniMoono.GameTweaks.AsyncCameraLandings.For(false, true, 0, 0, false, false));
        }

        [Fact]
        public void AHeldPanStartedOnAStallTakesTheNextFramesTimeStep()
        {
            // A held pan the display shows is handed over again with each frame, with the time
            // step of the frame it started on: a stall's 225 ms, and its release then stopped the
            // view dead (CameraTrajectory.Releasing) while ONI's 80 ms frames drained the pan on.
            // A much shorter frame takes its own step from the pose shown at its start.
            var game = new Game { Position = new(60, 120, 0), Size = 12, TargetSize = 12, Right = true, SmoothDt = .2f };
            var motion = new AsyncCameraMotion();
            AsyncCamera.SteeredByLauncher = true;
            try
            {
                var first = game.Scene(10, .225f);
                AsyncCamera.NoteScene(5, 0, first);
                motion.Sample(5, 0, first, 10);
                Assert.Equal(.225f, motion.Path.FrameTime);
                double next = 10.08;
                var shown = AsyncCamera.ShownAt(next);
                Assert.NotNull(shown);
                game.Position = new(shown.Value.x, shown.Value.y, 0);
                var scene = game.Scene(next, .08f);
                var held = motion.Path.At(next + .3);
                var pose = motion.Sample(5, 1, scene, next);
                Assert.Equal(.08f, motion.Path.FrameTime);
                Assert.True(motion.Path.HeldDrive);
                Assert.Equal(shown.Value.x, pose.X, 3);
                // Still a held pan at the same speed, give or take ONI's easing.
                Assert.InRange(motion.Path.At(next + .3).X, held.X - .15f * (held.X - shown.Value.x), held.X + .15f * (held.X - shown.Value.x));
                // A frame close to the path's own step keeps it.
                var other = new AsyncCameraMotion();
                other.Sample(5, 0, first, 10);
                other.Sample(5, 1, game.Scene(next, .2f), next);
                Assert.Equal(.225f, other.Path.FrameTime);
            }
            finally { AsyncCamera.SteeredByLauncher = false; }
        }

        [Fact]
        public void ARetimedHeldPanKeepsItsSpeed()
        {
            // A held pan on a 120 ms step has no pan left after each step (smoothDt times the
            // easing reaches 1); on ONI's 60 ms steps some stays. Retimed, the pan used to build
            // that up from nothing: the view slowed by a third for a few refreshes and stayed
            // 0.8-0.9 units behind. It goes on at the speed shown.
            var held = new CameraTrajectory(10, double.PositiveInfinity, new(60, 120, 20), new(60, 120, 20), .12f, .12f, 0, 0, 0, 0,
                0, 0, 1, 0, KeyPanningSpeed / 20f, KeyPanningEasing, float.PositiveInfinity, default, Aspect);
            double at = 10.35;
            float speed = (held.At(at + .01).X - held.At(at).X) / .01f;
            var retimed = held.Retimed(at, 1440, .06f);
            Assert.Equal(held.At(at).X, retimed.At(at).X, 4);
            for (double t = at; t < at + .5; t += 1.0 / 60)
                Assert.InRange((retimed.At(t + 1.0 / 60).X - retimed.At(t).X) * 60, .99f * speed, 1.01f * speed);
            // Let go, the pan left drains on as ONI's would.
            Assert.True(retimed.PanX > 0);
        }

        [Theory]
        [InlineData(15)]
        [InlineData(30)]
        public void AReleasedPanSlowsWithoutStairs(int fps)
        {
            // Between steps the view follows a curve through them (CameraTrajectory.Between). On
            // straight lines a pan key's release at 15 fps slowed in stairs, 41 to 29 to 16, 16,
            // 16 to 12 px a refresh; ONI at 60 fps slows by 15 % a refresh.
            var held = new CameraTrajectory(10, double.PositiveInfinity, new(100, 50, 20), new(100, 50, 20), 1f / fps, 1f / fps, ZoomSpeed, 0, 0, 0,
                0, 0, 1, 0, KeyPanningSpeed / 20, KeyPanningEasing, float.PositiveInfinity, default, Aspect);
            double up = 13 + .37 / fps, refresh = 1 / 60.0;
            var let = held.WithKeys(up, Height, 0, 0);
            // The part of the step the display showed with the key held stays as it was.
            Assert.Equal(held.At(up + .5 / fps).X, let.At(up + .5 / fps).X, 4);
            var steps = new List<float>();
            for (int k = -3; k < 40; k++)
                steps.Add((let.At(up + (k + 1) * refresh).X - let.At(up + k * refresh).X) * Height / (2 * 20));
            float speed = steps[0], jerk = 0;
            for (int k = 1; k < steps.Count; k++)
            {
                Assert.True(steps[k] <= steps[k - 1] + .01f, $"refresh {k}: {steps[k]} after {steps[k - 1]}");
                if (k + 1 < steps.Count) jerk += Math.Abs(steps[k + 1] - 2 * steps[k] + steps[k - 1]);
            }
            output.WriteLine($"{fps} fps: " + string.Join(" ", steps.ConvertAll(v => v.ToString("0"))) + $", jerk {jerk / speed:0.00}");
            // The steps' changes over the release, against the held speed: on straight lines 1.04
            // at 15 fps and 0.96 at 30, on the curve 0.69 and 0.55.
            Assert.InRange(jerk / speed, 0, .8f);
        }

        [Fact]
        public void TheCSideIsTheSameStructure()
        {
            // async_camera_law.h's CameraTrajectory: two doubles, three poses, 20 floats, padded to 8 bytes.
            Assert.Equal(136, System.Runtime.CompilerServices.Unsafe.SizeOf<CameraTrajectory>());
        }
    }
}
