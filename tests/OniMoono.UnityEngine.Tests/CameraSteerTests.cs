#nullable enable
using System;
using OniMoono.Desktop.Gl;
using OniMoono.Desktop.Vulkan;
using OniMoono.Engine.Rendering;
using OniMoono.Desktop;
using Xunit;

namespace OniMoono.Tests
{
    /// The sandbox's launcher moves the view on pan keys and the wheel itself, by the game's
    /// bindings and ONI's camera rule, until a frame says the game took the event
    /// (CameraSteer).
    public class CameraSteerTests
    {
        const int W = 119, A = 97, LeftShift = 304;
        const float Factor = 1.2f, MinSize = 4, MaxSize = 20, ZoomSpeed = 10;

        static int[] Bindings(params (int Action, int Key, int Modifier)[] list)
        {
            var data = new int[1 + 3 * list.Length + 4];
            data[0] = list.Length;
            for (int i = 0; i < list.Length; i++) (data[1 + 3 * i], data[2 + 3 * i], data[3 + 3 * i]) = list[i];
            int z = 1 + 3 * list.Length;
            data[z] = BitConverter.SingleToInt32Bits(Factor);
            data[z + 1] = BitConverter.SingleToInt32Bits(MinSize);
            data[z + 2] = BitConverter.SingleToInt32Bits(MaxSize);
            data[z + 3] = BitConverter.SingleToInt32Bits(ZoomSpeed);
            return data;
        }

        static readonly int[] Default = Bindings((CameraSteer.PanUp, W, 0), (CameraSteer.PanLeft, A, 0),
            (CameraSteer.ZoomIn, CameraSteer.ScrollUp, 0), (CameraSteer.ZoomOut, CameraSteer.ScrollDown, 0));

        static CameraSteer Steer()
        {
            var s = new CameraSteer();
            Assert.Null(s.SetBindings(Default));
            s.Pointer(.5, .5);
            return s;
        }

        // A still camera at the game's frame (time 10, 60 fps), keys and the wheel free.
        static NativeAsyncCamera.Frame Frame(ushort taken = 0, byte keys = 3, int height = 900) => new()
        {
            Width = 1600, Height = height, Size = 10, CameraKeys = keys, InputSequence = taken,
            Path = new CameraTrajectory(10, 0, new(100, 100, 10), new(100, 100, 10), 1f / 60, 1f / 60, ZoomSpeed, 0, 0, 0, 0, 0, 0, 0,
                1f / 20, 6, 0, default, 16f / 9),
        };

        [Fact]
        public void AScrollKeepsBothAxesItsTimeAndItsNumber()
        {
            var input = new RemoteInput { Kind = RemoteKind.Scroll, A = 65535, X = .25, Y = -1.5, ScrollTime = 12345.012345 };
            Span<byte> data = stackalloc byte[40];
            input.Write(data);
            var received = RemoteInput.Read(data);
            Assert.Equal(input.Kind, received.Kind);
            Assert.Equal(input.A, received.A);
            Assert.Equal(input.X, received.X);
            Assert.Equal(input.Y, received.Y);
            Assert.Equal(input.ScrollTime, received.ScrollTime);
            Assert.Equal(0, received.E);
        }

        [Theory]
        [InlineData(10.13)]
        [InlineData(10.23)]
        [InlineData(10.31)]
        public void AScrollBeforeDuringOrAfterAPanMatchesTheLauncher(double turn)
        {
            var s = Steer();
            var f = Frame();
            s.Pointer(.75, .25);
            if (turn < 10.2) s.Scroll(1, turn, out _);
            s.Key(W, 1, 10.2, out _);
            if (turn > 10.2 && turn < 10.3) s.Scroll(1, turn, out _);
            s.Key(W, 0, 10.3, out _);
            if (turn > 10.3) s.Scroll(1, turn, out _);
            var expected = s.Steer(f, out _, out _).Path;
            (double, double) Keys(int slot) => slot == 2 ? (10.2, 10.3) : (double.NaN, double.NaN);
            var wheel = new AsyncCamera.Wheel(turn, new(.5f * f.Path.Aspect, .5f, f.Size / Factor, ZoomSpeed));
            var actual = AsyncCamera.SteerByKeys(f.Path, 10.35, f.Height, Keys, wheel: wheel);
            for (double t = 10.35; t < 11; t += 1.0 / 180)
                Assert.Equal(expected.At(t), actual.At(t));
        }

        [Fact]
        public void TheGameFollowsTheLaunchersSteerOfAPanAndItsRelease()
        {
            // The game lands its frames on the view the launcher's display showed
            // (AsyncCamera.SteerByKeys from the keys' times): W down at 10.2, up at 10.55; the
            // launcher's steer of the same events and the game's agree at every time, past the
            // release too (before, the frame that took the key up still panned with it, and the
            // view went back).
            var s = Steer();
            var f = Frame(height: 900);
            Assert.True(s.Key(W, 1, 10.2, out _));
            var held = s.Steer(f, out _, out _).Path;
            Assert.True(s.Key(W, 0, 10.55, out _));
            var released = s.Steer(f, out _, out _).Path;
            (double, double) Keys(int slot) => slot == 2 ? (10.2, 10.55) : (double.NaN, double.NaN);
            for (double t = 10.05; t < 11.5; t += .037)
            {
                // The launcher's trajectory holds from its last event on.
                var launcher = t < 10.55 ? held : released;
                var game = AsyncCamera.SteerByKeys(f.Path, t, f.Height, Keys);
                Assert.Equal(launcher.At(t).Y, game.At(t).Y, 3);
                Assert.Equal(launcher.At(t).X, game.At(t).X, 3);
            }
            // After the release the view eases out and stops: it never comes back.
            var last = AsyncCamera.SteerByKeys(f.Path, 11.5, f.Height, Keys);
            Assert.True(last.At(11.5).Y >= last.At(10.6).Y);
        }

        [Theory]
        [InlineData(15, 10.55)]
        [InlineData(15, 10.5)]
        [InlineData(30, 10.51)]
        [InlineData(60, 10.555)]
        public void AReleaseKeepsTheStepUnderWayAndNeverStepsBack(int fps, double up)
        {
            // The display has shown part of the step under way, interpolated toward its driven
            // pose: the release ends the drive at that step's end, so the view goes on as shown
            // until then and eases out from there, never back.
            var s = Steer();
            var f = Frame(height: 900);
            f.Path = f.Path with { FrameTime = 1f / fps, SmoothDt = 1f / fps };
            Assert.True(s.Key(W, 1, 10.2, out _));
            var held = s.Steer(f, out _, out _).Path;
            Assert.True(s.Key(W, 0, up, out _));
            var released = s.Steer(f, out _, out _).Path;
            double end = held.Start + Math.Ceiling((up - held.Start) / held.FrameTime) * held.FrameTime;
            for (double t = up; t <= end; t += .002)
                Assert.Equal(held.At(t).Y, released.At(t).Y, 4);
            float last = released.At(up).Y;
            for (double t = up; t < up + 1; t += 1.0 / 240)
            {
                float y = released.At(t).Y;
                Assert.True(y >= last - 1e-4f, $"stepped back at {t}: {last} -> {y}");
                last = y;
            }
            Assert.True(released.At(up + 1).Y < held.At(up + 1).Y);
            // The game, from the keys' times, agrees.
            (double, double) Keys(int slot) => slot == 2 ? (10.2, up) : (double.NaN, double.NaN);
            for (double t = up; t < up + 1; t += .037)
                Assert.Equal(released.At(t).Y, AsyncCamera.SteerByKeys(f.Path, t, f.Height, Keys).At(t).Y, 3);
        }

        [Theory]
        [InlineData(4, 10.6)]
        [InlineData(2, 10.9)]
        [InlineData(1.5, 10.986)]
        public void AWallClockReleaseStopsWhereTheGameLands(double fps, double up)
        {
            // Below 6 fps the held pan is wall-clock: frames over ten 60 Hz steps move by the
            // time held, and the game, from the keys' times (AsyncCameraView.HeldByTime), lands
            // where the view was at the up. Kept to its step's end, the view went on up to a
            // step past that (300 to 1,200 px at 1 to 2 fps) and glided back with the next frame.
            var s = Steer();
            var f = Frame(height: 900);
            f.Path = f.Path with { FrameTime = (float)(1 / fps), SmoothDt = (float)(1 / fps) };
            Assert.True(s.Key(W, 1, 10.2, out _));
            var held = s.Steer(f, out _, out _).Path;
            Assert.True(s.Key(W, 0, up, out _));
            var released = s.Steer(f, out _, out _).Path;
            float atUp = held.At(up).Y;
            Assert.Equal(atUp, released.At(up).Y, 4);
            Assert.Equal(0, released.DriveFrames);
            // The wall-clock pan moved by the time held, at its speed (a held key's 3 * speed * size a second).
            Assert.Equal(held.At(10.2).Y + 3 * held.PanSpeed * 20 * held.From.Size * (float)(up - 10.2), atUp, 2);
            float last = atUp;
            for (double t = up; t < up + 2; t += 1.0 / 240)
            {
                float y = released.At(t).Y;
                Assert.True(y >= last - 1e-4f, $"stepped back at {t}: {last} -> {y}");
                last = y;
            }
            // It stops by the end of the step under way, short of where the drive would have taken it.
            double end = held.Start + Math.Ceiling((up - held.Start) / held.FrameTime) * held.FrameTime;
            Assert.True(released.At(up + 2).Y < held.At(end).Y - 1);
            // The game, from the keys' times, agrees.
            (double, double) Keys(int slot) => slot == 2 ? (10.2, up) : (double.NaN, double.NaN);
            for (double t = up; t < up + 2; t += .037)
                Assert.Equal(released.At(t).Y, AsyncCamera.SteerByKeys(f.Path, t, f.Height, Keys).At(t).Y, 3);
        }

        [Theory]
        [InlineData(15, 10.53, 10.545)]
        [InlineData(30, 10.53, 10.56)]
        [InlineData(15, 10.5, 10.5)]
        public void AKeyUpBeforeThePictureDrawnCountsFromIt(int fps, double up, double drawnFor)
        {
            // The display drew the picture for `drawnFor` with W held; W goes up before then. The
            // release counts from that refresh, so the view goes on as drawn through that step,
            // and the game, from the key's times, agrees. An event after it comes after it.
            var s = Steer();
            var f = Frame(height: 900);
            f.Path = f.Path with { FrameTime = 1f / fps, SmoothDt = 1f / fps };
            Assert.True(s.Key(W, 1, 10.2, out _));
            var held = s.Steer(f, out _, out _).Path;
            double at = s.Ordered(up);
            Assert.True(s.Key(W, 0, ref at, out _, drawnFor));
            Assert.Equal(drawnFor, at);
            var released = s.Steer(f, out _, out _).Path;
            double end = held.Start + Math.Ceiling((drawnFor - held.Start) / held.FrameTime) * held.FrameTime;
            for (double t = up; t <= end; t += .002)
                Assert.Equal(held.At(t).Y, released.At(t).Y, 4);
            Assert.True(released.At(up + 1).Y < held.At(up + 1).Y);
            (double, double) Keys(int slot) => slot == 2 ? (10.2, at) : (double.NaN, double.NaN);
            for (double t = up; t < up + 1; t += .037)
                Assert.Equal(released.At(t).Y, AsyncCamera.SteerByKeys(f.Path, t, f.Height, Keys).At(t).Y, 3);
            Assert.True(s.Ordered(up + .001) > at);
            // A key down is not moved, nor an up long before the picture.
            double down = s.Ordered(up + .01);
            Assert.True(s.Key(W, 1, ref down, out _, drawnFor + .02));
            Assert.True(down < drawnFor + .02);
        }

        [Theory]
        [InlineData(15, 10.5, 10.55)]
        [InlineData(30, 10.51, 10.56)]
        [InlineData(30, 10.4, 10.49)]
        public void AnUpAheadOfTheFrameIsTakenAsTheRelease(int fps, double frame, double up)
        {
            // The launcher counts a pan key's up from the refresh its last picture was drawn for,
            // ahead of the frame that takes it (`frame`): that frame's trajectory lets the pan go
            // there, as the launcher's does. Held for good, the display panned on past the release
            // until the next frame, and stepped back.
            var s = Steer();
            var f = Frame(height: 900);
            f.Path = f.Path with { FrameTime = 1f / fps, SmoothDt = 1f / fps };
            Assert.True(s.Key(W, 1, 10.2, out _));
            Assert.True(s.Key(W, 0, up, out _));
            var released = s.Steer(f, out _, out _).Path;
            (double, double) Keys(int slot) => slot == 2 ? (10.2, up) : (double.NaN, double.NaN);
            var game = AsyncCamera.SteerByKeys(f.Path, frame, f.Height, Keys);
            Assert.False(float.IsPositiveInfinity(game.DriveFrames));
            Assert.Equal(released.DriveFrames, game.DriveFrames, 4);
            for (double t = frame; t < up + 1; t += 1.0 / 240)
                Assert.Equal(released.At(t).Y, game.At(t).Y, 3);
        }

        [Fact]
        public void AChangeAheadOfTheFrameOtherThanAReleaseWaits()
        {
            // A and W held, W let go ahead of the frame: the pan left goes on (a rebase at the
            // up would start the trajectory after the frame), until the frame reaches it.
            var s = Steer();
            var f = Frame(height: 900);
            Assert.True(s.Key(W, 1, 10.2, out _));
            Assert.True(s.Key(A, 1, 10.2, out _));
            var held = s.Steer(f, out _, out _).Path;
            (double, double) Keys(int slot) => slot == 2 ? (10.2, 10.55) : slot == 0 ? (10.2, double.NaN) : (double.NaN, double.NaN);
            var game = AsyncCamera.SteerByKeys(f.Path, 10.5, f.Height, Keys);
            Assert.Equal(held.Start, game.Start);
            for (double t = 10.3; t < 10.55; t += .01)
                Assert.Equal(held.At(t).Y, game.At(t).Y, 3);
        }

        [Theory]
        [InlineData(10.52)]
        [InlineData(10.505)]
        [InlineData(10.533)]
        public void ARebaseInAReleasedStepKeepsTheDriveLeftInIt(double at)
        {
            // W from 10.2 to 10.5 at 15 fps: the drive lasts through the step under way, to
            // 10.2 + 5 / 15. A rebase inside that step (a wheel turn in the tail) leaves the step's
            // rest a share of the drive; without it the pan came to rest short.
            var s = Steer();
            var f = Frame(height: 900);
            f.Path = f.Path with { FrameTime = 1f / 15, SmoothDt = 1f / 15 };
            Assert.True(s.Key(W, 1, 10.2, out _));
            Assert.True(s.Key(W, 0, 10.5, out _));
            var released = s.Steer(f, out _, out _).Path;
            Assert.Equal(5f, released.DriveFrames);
            var rebased = released.Rebase(at, f.Height, q => q);
            Assert.InRange(rebased.DriveFrames, 0.001f, 1);
            Assert.Equal(released.At(at).Y, rebased.At(at).Y, 4);
            Assert.True(released.At(12).Y > released.At(10.5).Y + .1f);
            Assert.Equal(released.At(12).Y, rebased.At(12).Y, 3);
        }

        [Fact]
        public void APanButtonDuringAKeyPanHoldsTheViewFromItsTime()
        {
            // W held from 10.2; the right button goes down at 10.4 (CameraController: panning
            // drops the key pan), up at 10.6 with W still held. Before, the launcher drove on
            // until the frame that took the button, whose grip then pulled the view back.
            var s = Steer();
            var f = Frame(height: 900);
            s.Pointer(.5, .5);
            Assert.True(s.Key(W, 1, 10.2, out _));
            var panned = s.Steer(f, out _, out _).Path;
            var view = new AsyncCamera.Area(panned.At(10.4).X - 10 * 16f / 9, panned.At(10.4).Y - 10, 20 * 16f / 9, 20);
            Assert.True(s.Button(1, 1, 10.4, view, out _));
            var gripped = s.Steer(f, out _, out _);
            Assert.Equal(2, gripped.DragButton);
            float at = panned.At(10.4).Y;
            // Held where the button went down: no further, and back to it at no time.
            Assert.Equal(at, gripped.Path.At(10.45).Y, 3);
            Assert.Equal(at, gripped.Path.At(10.59).Y, 3);
            Assert.Equal(at, gripped.AnchorY, 3);
            Assert.True(s.Button(1, 0, 10.6, view, out _));
            var released = s.Steer(f, out _, out _);
            Assert.Equal(0, released.DragButton);
            Assert.Equal(at, released.Path.At(10.6).Y, 3);
            Assert.True(released.Path.At(10.8).Y > at);
            // The game's mirror of the same keys and button times agrees at every time.
            (double, double) Keys(int slot) => slot == 2 ? (10.2, double.NaN) : (double.NaN, double.NaN);
            var grabs = new[] { new AsyncCamera.GrabTime(10.4, 1, view.Left + view.Width / 2, at), new AsyncCamera.GrabTime(10.6, -1, view.Left + view.Width / 2, at) };
            for (double t = 10.05; t < 11; t += .037)
            {
                var launcher = t < 10.4 ? panned : t < 10.6 ? gripped.Path : released.Path;
                var game = AsyncCamera.SteerByKeys(f.Path, t, f.Height, Keys, grabs);
                Assert.Equal(launcher.At(t).Y, game.At(t).Y, 3);
                Assert.Equal(launcher.At(t).X, game.At(t).X, 3);
            }
        }

        [Theory]
        [InlineData(1, 15, 8f, true)]
        [InlineData(2, 30, 14f, true)]
        [InlineData(1, 60, 8f, false)]
        [InlineData(2, 120, 10f, false)]
        public void DragKeepsItsWorldPointAcrossZoomAndRelease(int button, int fps, float size, bool taken)
        {
            var s = Steer();
            const float aspect = 16f / 9;
            s.Pointer(.25, .375);
            Assert.True(s.Button(button, 1, 10, new(20, 30, 20 * aspect, 20), out ushort down));
            float x = 20 + 5 * aspect, y = 42.5f;
            s.Pointer(.75, .625);
            var f = Frame(taken ? down : (ushort)0);
            f.Width = 1200; // Stretched output, world projection still 16:9.
            f.Path = f.Path with { From = new(x, y, size), To = new(x, y, size), FrameTime = 1f / fps };
            if (taken) (f.DragButton, f.AnchorX, f.AnchorY) = (button == 1 ? 2 : 4, x, y);
            var held = s.Steer(f, out _, out _).Path.At(10.4);
            float cx = x - .5f * size * aspect, cy = y + .25f * size;
            Assert.Equal(cx, held.X, 4);
            Assert.Equal(cy, held.Y, 4);
            Assert.True(s.Button(button, 0, 10.5, new(cx - size * aspect, cy - size, 2 * size * aspect, 2 * size), out _));
            var released = s.Steer(f, out _, out _);
            Assert.Equal(0, released.DragButton);
            // An older game frame can arrive before the game takes the up.
            foreach (var time in new[] { 10.5, 10.5 + 1d / 144, 10.5 + 1d / fps, 11 })
            {
                var pose = released.Path.At(time);
                Assert.Equal(cx, pose.X, 4);
                Assert.Equal(cy, pose.Y, 4);
            }
        }

        [Theory]
        [InlineData(15, 1)]
        [InlineData(30, 2)]
        [InlineData(60, 1)]
        [InlineData(120, 2)]
        public void ZoomFollowsTheMovingGripThroughTheRelease(int rate, int button)
        {
            var s = Steer();
            var view = new AsyncCamera.Area(100 - 10 * 16f / 9, 90, 20 * 16f / 9, 20);
            Assert.True(s.Button(button, 1, 10, view, out ushort down));
            var f = Frame(down) with { DragButton = button == 1 ? 2 : 4, AnchorX = 100, AnchorY = 100 };
            f.Path = f.Path with { FrameTime = 1f / rate, SmoothDt = 1f / rate };
            Assert.True(s.Scroll(1, 10.01, out _));
            for (int i = 1; i <= 36; i++)
            {
                double t = 10.01 + i / 144d;
                float u = .5f + Math.Min(i, 14) / 64f, v = .5f - Math.Min(i, 14) / 96f;
                if (i <= 14) s.Pointer(u, 1 - v);
                if (i == 10) Assert.True(s.Scroll(-2, t, out _));
                if (i == 14) Assert.True(s.Button(button, 0, t, view, out _));
                var path = s.Steer(f, out _, out _).Path;
                var pose = path.At(t);
                if (i == 9) Assert.True(pose.Size < 10);
                if (i == 36) Assert.True(pose.Size > 10);
                Assert.InRange(Math.Abs(pose.X + (u - .5f) * 2 * pose.Size * path.Aspect - 100), 0, .002f);
                Assert.InRange(Math.Abs(pose.Y + (v - .5f) * 2 * pose.Size - 100), 0, .002f);
            }
        }

        [Fact]
        public void ReleaseKeepsTheFramesAdjustedGripOnAStretchedDisplay()
        {
            var s = Steer();
            var view = new AsyncCamera.Area(80, 90, 40, 20);
            Assert.True(s.Button(1, 1, 10, view, out ushort down));
            // The game adjusted the grip at the world edge. The bottom row is zero.
            var f = Frame(down) with { Width = 1200, RenderHeight = 720, DragButton = 2, AnchorX = 97, AnchorY = 103 };
            s.Pointer(.75, .25);
            var held = s.Steer(f, out _, out _).Path.At(10.3);
            Assert.Equal(97 - 5 * 16f / 9, held.X, 4);
            Assert.Equal(103 - (.25f - 1f / 720) * 20, held.Y, 4);
            Assert.True(s.Button(1, 0, 10.4, view, out _));
            Assert.Equal(held, s.Steer(f, out _, out _).Path.At(10.5));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheFirstFrameAfterTheUpLandsWhereTheLauncherShowedIt(bool frameTookTheDown)
        {
            // A right drag in a 1280x720 window: down at (320, 270), the game zooms from 10 to 8
            // during it, up at (960, 450). The game reads the pointer as Input.mousePosition
            // (GlfwPlatform: the bottom row 0) and lands the first frame after the up on
            // AsyncCamera.ShownAfterGrab; the launcher showed CameraSteer's trajectory. A frame
            // that took the down carries the grip the game moved at the world's edge.
            const int width = 1280, height = 720;
            const float aspect = 16f / 9;
            var s = Steer();
            s.Pointer(320.0 / width, 270.0 / height);
            var view = new AsyncCamera.Area(100 - 10 * aspect, 90, 20 * aspect, 20);
            double downAt = frameTookTheDown ? 9.9 : 10.1;
            Assert.True(s.Button(1, 1, downAt, view, out ushort down));
            float GameV(double y) => OniMoono.Engine.Platform.PointerPixels.Screen(new(0, (float)y), height).y / height;
            float u0 = 320f / width, v0 = GameV(270);
            // AsyncCamera.SteerGrab's grip at the down; the frame's, moved 1.5 cells right at the edge.
            float gripX = view.Left + u0 * view.Width, gripY = view.Bottom + v0 * view.Height;
            var grip = frameTookTheDown ? new AsyncCamera.Grip(2, gripX + 1.5f, gripY) : default;
            var f = Frame(frameTookTheDown ? down : (ushort)0, height: height) with
            {
                Width = width,
                RenderHeight = height,
                DragButton = grip.Button,
                AnchorX = grip.X,
                AnchorY = grip.Y,
            };
            f.Path = f.Path with { From = new(101, 99, 8), To = new(101, 99, 8) };
            s.Pointer(960.0 / width, 450.0 / height);
            var shown = new AsyncCamera.Area(0, 0, 16 * aspect, 16);
            Assert.True(s.Button(1, 0, 10.5, shown, out _));
            var launcher = s.Steer(f, out _, out _).Path;
            var grabs = new[]
            {
                new AsyncCamera.GrabTime(downAt, 1, gripX, gripY),
                new AsyncCamera.GrabTime(10.5, -1, gripX, gripY, 960f / width, GameV(450)),
            };
            (double, double) NoKeys(int slot) => (double.NaN, double.NaN);
            foreach (var t in new[] { 10.5, 10.5 + 1d / 60, 10.6, 11 })
            {
                var game = AsyncCamera.SteerByKeys(f.Path, t, height, NoKeys, grabs, grip).At(t);
                Assert.Equal(launcher.At(t).X, game.X, 4);
                Assert.Equal(launcher.At(t).Y, game.Y, 4);
            }
        }

        [Fact]
        public void APanButtonTheFrameTookIsLetGoAtItsTime()
        {
            // The frame took the right button's down (its grip, DragButton): its up, not yet
            // taken, ends the display's hold and goes on from where it left the view.
            var s = Steer();
            s.Pointer(.5, .5);
            var view = new AsyncCamera.Area(100 - 10 * 16f / 9, 90, 20 * 16f / 9, 20);
            Assert.True(s.Button(1, 1, 10.1, view, out ushort down));
            var f = Frame(taken: down) with { DragButton = 2, AnchorX = 100, AnchorY = 100, ReleaseSequence = 4 };
            s.Pointer(.5, .25);
            var held = s.Steer(f, out _, out _);
            Assert.Equal(95, held.Path.At(10.3).Y, 3);
            Assert.True(s.Button(1, 0, 10.3, view, out _));
            var released = s.Steer(f, out _, out _);
            Assert.Equal(0, released.DragButton);
            Assert.Equal(5, released.ReleaseSequence);
            Assert.Equal(95, released.Path.At(10.5).Y, 3);
        }

        [Fact]
        public void BindingsOutOfRangeAreRefused()
        {
            var s = new CameraSteer();
            Assert.NotNull(s.SetBindings([]));
            Assert.NotNull(s.SetBindings(Bindings((6, W, 0))));
            Assert.NotNull(s.SetBindings(Bindings((0, W, 32))));
            var bad = Bindings((0, W, 0));
            bad[^4] = BitConverter.SingleToInt32Bits(float.NaN);
            Assert.NotNull(s.SetBindings(bad));
            var many = new int[1 + 3 * 65 + 4];
            many[0] = 65;
            Assert.NotNull(s.SetBindings(many));
        }

        [Fact]
        public void APanKeyMovesTheViewFromItsTime()
        {
            var s = Steer();
            Assert.True(s.Key(W, 1, 10.5, out ushort n));
            Assert.Equal(1, n);
            var p = s.Steer(Frame(), out bool changed, out _).Path;
            Assert.True(changed);
            Assert.Equal(1, p.DriveY);
            Assert.True(float.IsPositiveInfinity(p.DriveFrames) && double.IsPositiveInfinity(p.Duration));
            // Held here: it pans on without the window's focus, until the window's own key up.
            Assert.Equal(1, s.Steer(Frame(), out _, out _).KeysWithoutFocus);
            // Before the key's step nothing moves; from it the view goes up (within that step by
            // a part of one step's pan), and on.
            Assert.Equal(100, p.At(10.45).Y, 3);
            Assert.InRange(p.At(10.5).Y - 100, 0, .1);
            float a = p.At(10.6).Y, b = p.At(11).Y;
            Assert.True(a > 100 && b > a);
            Assert.Equal(100, p.At(11).X, 3);
        }

        [Theory]
        [InlineData(308)] // left and right Alt
        [InlineData(307)]
        [InlineData(306)] // Ctrl
        [InlineData(304)] // Shift
        [InlineData(301)] // Caps Lock
        [InlineData(96)]  // backquote
        public void AShortcutIsNotReplayedAsAPanAfterItsModifierGoesUp(int modifier)
        {
            // Alt+S toggles the HUD. A game frame may take all four events at once.
            const int S = 115;
            int[] bindings = [1, .. Bindings((CameraSteer.PanDown, S, 0))];
            var times = new RemotePresent.PanTimes();
            var steer = new CameraSteer();
            Assert.Null(steer.SetBindings(bindings.AsSpan(1)));
            void Key(int key, bool down, double time)
            {
                times.KeyAt(key, down, time, bindings);
                Assert.False(steer.Key(key, down ? 1 : 0, time, out _));
            }
            Key(modifier, true, 10.01);
            Key(S, true, 10.02);
            Key(modifier, false, 10.03);
            Assert.True(double.IsNaN(times.Get(3).Down));
            Key(S, false, 10.04);
            var f = Frame();
            var actual = AsyncCamera.SteerByKeys(f.Path, 10.1, f.Height, times.Get);
            Assert.Equal(f.Path, actual);
            Assert.True(double.IsNaN(times.Get(3).Up));

            // Plain S still pans. Holding a modifier later cannot swallow its up.
            times.KeyAt(S, true, 10.12, bindings);
            times.KeyAt(modifier, true, 10.13, bindings);
            times.KeyAt(S, false, 10.16, bindings);
            Assert.Equal((10.12, 10.16), times.Get(3));
            Assert.True(AsyncCamera.SteerByKeys(f.Path, 10.2, f.Height, times.Get).At(10.2).Y < 100);
        }

        [Fact]
        public void ReplayUsesThePanBindingAtThePressIncludingAnAlternateKey()
        {
            const int S = 115;
            int[] bindings = [1, .. Bindings((CameraSteer.PanDown, S, 0), (CameraSteer.PanUp, W, 0), (CameraSteer.PanUp, S, 4))];
            var times = new RemotePresent.PanTimes();
            times.KeyAt(LeftShift, true, 10.1, bindings);
            times.KeyAt(S, true, 10.2, bindings);
            times.KeyAt(LeftShift, false, 10.3, bindings);
            times.KeyAt(S, false, 10.4, bindings);
            Assert.Equal((10.2, 10.4), times.Get(2));
            Assert.True(double.IsNaN(times.Get(3).Down));
            int[] rebound = [2, .. Bindings((CameraSteer.PanRight, S, 0))];
            times.KeyAt(S, true, 10.5, rebound);
            Assert.True(double.IsNaN(times.Get(2).Down));
            Assert.Equal(10.5, times.Get(1).Down);
        }

        [Theory]
        [InlineData(1, 15, 0, .6f, .9f)]
        [InlineData(1, 30, 1, 1f, 1f)]
        [InlineData(1, 30, 0, .8f, -.8f)]
        [InlineData(2, 60, 1, .5f, 0f)]
        [InlineData(1, 15, 1, .6f, .9f, 59.99f)]
        [InlineData(1, 30, 1, -.5f, -.8f, 48f)]
        [InlineData(2, 60, 0, -.5f, .8f, 72f)]
        public void ACompleteDragBetweenPollsUsesTheGripBeforeTheViewMoved(int button, int fps, int overlay, float moved, float release, float target = 60)
        {
            // The input thread saw down at the center, then moved the picture.
            // At the game's poll the same pointer pixel is over a different tile.
            const int height = 1440;
            const float size = 60, aspect = 16f / 9;
            float dt = 1f / fps;
            var scene = new AsyncCamera.Scene(91, 4, overlay, new(0, 0, 500, 500), new(200, 200, size), aspect,
                SampleTime: 50, KeyPan: new(0, 0, 9, .05f), PixelHeight: height, CameraKeys: 3, WheelZoom: true,
                WallClockPan: true, Law: new(dt, dt, 0, 0), LawTarget: new(0, 0, target, ZoomSpeed));
            var oldTimes = AsyncCamera.PanKeyTime;
            var oldView = AsyncCamera.NativeView;
            bool previous = AsyncCamera.SteeredByLauncher, supported = AsyncCamera.Supported;
            try
            {
                AsyncCamera.SteeredByLauncher = AsyncCamera.Supported = true;
                AsyncCamera.PanKeyTime = _ => (double.NaN, double.NaN);
                int version = AsyncCamera.Observe(scene);
                var view = scene.Camera.View(aspect);
                AsyncCamera.NativeView = () => (version, view with { Bottom = view.Bottom - moved * 12 }, default);
                AsyncCamera.NoteScene(version, fps, scene);
                int vk = button == 1 ? 2 : 4;
                var press = new CameraInput.Grab { Time = 50.001, Generation = version, X = 200, Y = 200, ViewHeight = 120, U = .5f, V = .5f };
                var lift = new CameraInput.Grab { Time = 50 + .9 * dt, Generation = version, U = .5f, V = .5f + .1f * release };
                press.Apply(vk, true, height, true);
                lift.Apply(vk, false, height, true);
                AsyncCamera.AcceptRelease();
                float expected = 200 - release * 12;
                Assert.Equal(expected, AsyncCamera.TakeRelease()!.Value.y, 3);
                var landed = AsyncCamera.ShownAfterGrab(50 + dt, target);
                Assert.True(landed.HasValue && !landed.Value.Down);
                // Even in the last fraction of a zoom the original world point
                // must still project to the release pixel at the new size.
                float scale = landed.Value.Size;
                Assert.InRange(scale, Math.Min(size, target), Math.Max(size, target));
                if (size != target) Assert.NotEqual(size, scale);
                float point = 200 - 2 * size / height;
                float pixel = (point - landed.Value.Shown.y) * height / (2 * scale);
                Assert.Equal(.1f * release * height - 1, pixel, 2);
                Assert.False(landed.Value.Restarted);
                Assert.Null(AsyncCamera.ShownAfterGrab(50 + 2 * dt, target));

                AsyncCamera.Observe(scene with { World = 5 });
                press.Apply(vk, true, height, true);
                Assert.False(AsyncCamera.LauncherGrips);
            }
            finally
            {
                AsyncCamera.Observe(default);
                AsyncCamera.SteeredByLauncher = previous;
                AsyncCamera.Supported = supported;
                AsyncCamera.PanKeyTime = oldTimes;
                AsyncCamera.NativeView = oldView;
            }
        }

        [Theory]
        [InlineData(15, 2)]
        [InlineData(30, 4)]
        public void AnotherPressInTheReleasePollCarriesTheNewGripAcrossTheLateStop(int fps, int button)
        {
            float dt = 1f / fps;
            var scene = new AsyncCamera.Scene(91, 4, 1, new(0, 0, 500, 500), new(200, 200, 60), 1,
                SampleTime: 80, KeyPan: new(0, 0, 9, .05f), PixelHeight: 1440, CameraKeys: 3, WheelZoom: true,
                WallClockPan: true, Law: new(dt, dt, 0, 0), LawTarget: new(0, 0, 60, ZoomSpeed));
            var oldTimes = AsyncCamera.PanKeyTime;
            var oldView = AsyncCamera.NativeView;
            bool previous = AsyncCamera.SteeredByLauncher, supported = AsyncCamera.Supported;
            try
            {
                AsyncCamera.SteeredByLauncher = AsyncCamera.Supported = true;
                AsyncCamera.PanKeyTime = _ => (double.NaN, double.NaN);
                int version = AsyncCamera.Observe(scene);
                AsyncCamera.NativeView = () => (version, scene.Camera.View(1), default);
                AsyncCamera.NoteScene(version, 1, scene);
                AsyncCamera.GripButton(button, true, .5f, .5f, time: 80.01);
                Assert.False(AsyncCamera.ShownAfterGrab(80.02, 60)!.Value.Restarted);
                scene = scene with { Panning = true, SampleTime = 80.02 };
                AsyncCamera.Observe(scene);
                AsyncCamera.NoteScene(version, 2, scene);

                // One long frame, an up and another down. The late stop
                // belongs to the old drag. The current grip is at y=212.
                AsyncCamera.GripButton(button, false, .5f, .4f, time: 80.04);
                AsyncCamera.GripButton(button, true, .5f, .5f, true, 80.23, new(button, 200, 212));
                var held = AsyncCamera.ShownAfterGrab(80.27, 60)!.Value;
                Assert.True(held.Down && held.Restarted);
                Assert.Equal(212, held.Shown.y, 3);
                AsyncCamera.TakeRelease();
                scene = scene with { Panning = held.Restarted, Camera = new(200, 212, 60), SampleTime = 80.27 };
                AsyncCamera.Observe(scene);
                AsyncCamera.NoteScene(version, 3, scene);
                Assert.Equal(212, AsyncCamera.FrameGrip(version).Y);
                AsyncCamera.GripButton(button, false, .5f, .55f, time: 80.28);
                var up = AsyncCamera.ShownAfterGrab(80.30, 60)!.Value;
                Assert.False(up.Down || up.Restarted);
                Assert.Equal(206, up.Shown.y, 3);
                Assert.False(AsyncCamera.LauncherGrips);
            }
            finally
            {
                AsyncCamera.Observe(default);
                AsyncCamera.SteeredByLauncher = previous;
                AsyncCamera.Supported = supported;
                AsyncCamera.PanKeyTime = oldTimes;
                AsyncCamera.NativeView = oldView;
            }
        }

        // The release's poll took an up and another down (ShownAfterGrab's Restarted), but a
        // screen took that second press: ONI's camera does not pan, so the display must not
        // follow the pointer either, or the view snaps back at the button's up (#205).
        [Theory]
        [InlineData(true, true, false, true)]   // a restarted drag ONI pans: followed, PlayerController's stale up aside
        [InlineData(false, true, true, false)]  // a screen took the second press
        [InlineData(false, true, false, false)]
        [InlineData(true, false, true, true)]   // an ordinary drag
        [InlineData(true, false, false, false)] // a tool that does not drag
        [InlineData(false, false, true, false)]
        public void ARestartedDragIsFollowedOnlyWhileTheCameraPans(bool panning, bool restarted, bool canDrag, bool follows) =>
            Assert.Equal(follows, OniMoono.GameTweaks.AsyncCameraDrag.Follows(panning, restarted, canDrag));

        [Fact]
        public void AFrameLandedOnAGripCountsTheHeldPansUpToItsTime()
        {
            // A key held through a right click: the frame after the button's up lands where the
            // display showed the view at its time (LandGrab), pans up to then included. The next
            // frame counts the key's held time from that frame's time, not the one before it.
            var clock = new OniMoono.GameTweaks.AsyncCameraHeldClock();
            Assert.Equal((10.0 - .5, 10.0), clock.Take(10.0, .5f));
            clock.Landed(10.6);
            Assert.Equal((10.6, 11.25), clock.Take(11.25, .5f));
            // An out-of-order time falls back to a frame time back.
            Assert.Equal((10.75, 11.0), clock.Take(11.0, .25f));
            clock.Reset();
            Assert.Equal((11.5, 12.0), clock.Take(12.0, .5f));
        }

        [Fact]
        public void ADelayedDragCannotMoveAnotherWorld()
        {
            var s = Steer();
            var view = new AsyncCamera.Area(90, 90, 20, 20);
            Assert.True(s.Button(1, 1, 10.001, view, out _, 23));
            s.Pointer(.5, .65);
            Assert.True(s.Button(1, 0, 10.012, view, out _, 23));
            var f = Frame() with { Generation = 24 };
            var result = s.Steer(f, out bool changed, out _);
            Assert.False(changed);
            Assert.Equal(f.Path, result.Path);
            Assert.Equal(f.ReleaseSequence, result.ReleaseSequence);
        }

        [Fact]
        public void AShortDragEndsTheDisplayHoldEvenIfNoGameFrameSawTheDown()
        {
            var s = Steer();
            var f = Frame() with { ReleaseSequence = 7 };
            var view = new AsyncCamera.Area(90, 90, 20, 20);
            Assert.True(s.Button(1, 1, 10.001, view, out _));
            Assert.Equal(2, s.Steer(f, out _, out _).DragButton);
            s.Pointer(.5, .65);
            Assert.True(s.Button(1, 0, 10.012, view, out _));
            var released = s.Steer(f, out _, out _);
            Assert.Equal(0, released.DragButton);
            Assert.Equal(8, released.ReleaseSequence);
            Assert.Equal(103, released.Path.At(10.05).Y, 3);
        }

        // The launcher's steering (CameraSteer) and the game's pan times (PanTimes, which the game
        // frame replays) for one key sequence: whether it pans right, as KInputController fires
        // CameraController's PanRight (only with exactly the binding's modifiers held).
        static (bool Steered, bool Timed) PansRight(int[] bindings, params (int Key, bool Down)[] keys)
        {
            var s = new CameraSteer();
            Assert.Null(s.SetBindings(bindings));
            int[] versioned = [1, .. bindings];
            var times = new RemotePresent.PanTimes();
            double t = 10;
            foreach (var (key, down) in keys)
            {
                t += .01;
                s.Key(key, down ? 1 : 0, t, out _);
                times.KeyAt(key, down, t, versioned);
            }
            var p = s.Steer(Frame(), out _, out _).Path;
            return (p.At(t + .5f).X > 100, !double.IsNaN(times.Get(1).Down));
        }

        const int D = 100, L = 108, LeftCtrl = 306, LeftAlt = 308;

        public static TheoryData<string, int[], (int, bool)[], bool> Shortcuts => new()
        {
            // The game's defaults: D pans right, Shift+D is the Disconnect tool.
            { "D", Bindings((CameraSteer.PanRight, D, 0)), [(D, true)], true },
            { "Shift+D", Bindings((CameraSteer.PanRight, D, 0)), [(LeftShift, true), (D, true), (D, false), (LeftShift, false)], false },
            { "Shift+D, Shift up first", Bindings((CameraSteer.PanRight, D, 0)), [(LeftShift, true), (D, true), (LeftShift, false)], false },
            { "Ctrl+D", Bindings((CameraSteer.PanRight, D, 0)), [(LeftCtrl, true), (D, true)], false },
            { "Alt+D", Bindings((CameraSteer.PanRight, D, 0)), [(LeftAlt, true), (D, true)], false },
            // Rebound: PanRight on L; D does nothing.
            { "rebound, D", Bindings((CameraSteer.PanRight, L, 0)), [(D, true)], false },
            { "rebound, L", Bindings((CameraSteer.PanRight, L, 0)), [(L, true)], true },
            // Bound with a modifier: only with exactly that one.
            { "Shift+D bound, D", Bindings((CameraSteer.PanRight, D, 4)), [(D, true)], false },
            { "Shift+D bound, Shift+D", Bindings((CameraSteer.PanRight, D, 4)), [(LeftShift, true), (D, true)], true },
            { "Shift+D bound, Ctrl+Shift+D", Bindings((CameraSteer.PanRight, D, 4)), [(LeftCtrl, true), (LeftShift, true), (D, true)], false },
        };

        [Theory]
        [MemberData(nameof(Shortcuts))]
        public void PansFollowTheGameSModifierMatching(string what, int[] bindings, (int, bool)[] keys, bool pans)
        {
            var (steered, timed) = PansRight(bindings, keys);
            Assert.True(steered == pans, $"{what}: the launcher {(steered ? "panned" : "did not pan")}");
            Assert.True(timed == pans, $"{what}: the game {(timed ? "replays" : "does not replay")} a pan");
        }

        [Fact]
        public void KeysDoNotPanWhileTheGameGivesThemToAScreen()
        {
            // A text field, a dialog or an editing screen has the keys: the frame says so
            // (AsyncCameraView.CameraKeys), and the launcher leaves the view where it is.
            var s = new CameraSteer();
            Assert.Null(s.SetBindings(Bindings((CameraSteer.PanRight, D, 0))));
            s.Key(D, 1, 10.1, out _);
            var steered = s.Steer(Frame(keys: 0), out bool changed, out _);
            Assert.False(changed);
            Assert.Equal(100, steered.Path.At(11).X, 3);
            Assert.Equal(0, steered.KeysWithoutFocus);
        }

        [Fact]
        public void AKeyWithOtherModifiersDoesNotPan()
        {
            var s = Steer();
            Assert.False(s.Key(LeftShift, 1, 10.1, out _));
            Assert.False(s.Key(W, 1, 10.2, out _));
            var p = s.Steer(Frame(), out bool changed, out _).Path;
            Assert.False(changed);
            Assert.Equal(0, p.DriveY);
            // Its key up still lets the key definition go; Shift's up changes nothing either.
            Assert.False(s.Key(W, 0, 10.3, out _));
            Assert.False(s.Key(LeftShift, 0, 10.4, out _));
        }

        [Fact]
        public void TheKeyUpEasesOut()
        {
            var s = Steer();
            s.Key(A, 1, 10.1, out _);
            s.Key(A, 0, 10.3, out _);
            var steered = s.Steer(Frame(), out _, out _);
            var p = steered.Path;
            // The drive ends with the step under way at the up (CameraTrajectory.Releasing).
            Assert.Equal(Math.Ceiling((10.3 - p.Start) / p.FrameTime), p.DriveFrames, 3);
            Assert.Equal(0, steered.KeysWithoutFocus);
            Assert.True(double.IsFinite(p.Duration));
            float stopped = p.At(p.Start + p.Duration).X;
            Assert.True(stopped < p.At(10.3).X);
            Assert.Equal(stopped, p.At(p.Start + p.Duration + 5).X, 4);
        }

        [Fact]
        public void EventsTheFrameTookAreLetGo()
        {
            var s = Steer();
            s.Key(W, 1, 10.1, out ushort n);
            var f = Frame(taken: n);
            var p = s.Steer(f, out bool changed, out _).Path;
            Assert.False(changed);
            Assert.Equal(f.Path, p);
            // Let go for good: an older frame does not bring it back.
            s.Steer(Frame(taken: 0), out changed, out _);
            Assert.False(changed);
        }

        [Fact]
        public void NumbersWrapAround()
        {
            var s = Steer();
            for (int i = 0; i < 65535; i++) s.Key(W, 2, 10, out _);
            s.Key(W, 1, 10.1, out ushort n);
            Assert.Equal(0, n);
            // The frame took 65535 (the repeat before it), not the press numbered 0 after it.
            s.Steer(Frame(taken: 65535), out bool changed, out _);
            Assert.True(changed);
            s.Steer(Frame(taken: 0), out changed, out _);
            Assert.False(changed);
        }

        [Fact]
        public void NothingMovesWhileTheGameTakesTheKeys()
        {
            var s = Steer();
            s.Key(W, 1, 10.1, out _);
            s.Scroll(1, 10.2, out _);
            var f = Frame(keys: 0);
            Assert.Equal(f.Path, s.Steer(f, out bool changed, out _).Path);
            Assert.False(changed);
        }

        [Fact]
        public void WheelDirectionUsesTheTotalDeltaNotTheEventCount()
        {
            var s = Steer();
            s.Scroll(1, 10.1, out _);
            s.Scroll(-.25, 10.11, out _);
            s.Scroll(-.25, 10.12, out _);
            Assert.Equal(10 / Factor, s.Steer(Frame(), out _, out _).Path.To.Size, 4);
            s.Scroll(-.5, 10.13, out _);
            Assert.Equal(10, s.Steer(Frame(), out _, out _).Path.To.Size, 4);
        }

        [Fact]
        public void WheelTurnsBeforeAFrameAreOneStep()
        {
            var s = Steer();
            Assert.True(s.Scroll(1, 10.1, out _));
            s.Scroll(1, 10.11, out _);
            var p = s.Steer(Frame(), out _, out _).Path;
            Assert.Equal(10 / Factor, p.To.Size, 4);
            Assert.Equal(0, p.Flight);
            Assert.True(p.At(10.5).Size < 10);
            // A turn back: the sum is nothing, so the target is the frame's again.
            s.Scroll(-1, 10.2, out _);
            s.Scroll(-1, 10.21, out _);
            p = s.Steer(Frame(), out _, out _).Path;
            Assert.Equal(10, p.To.Size, 4);
            // The wheel off the window, or a panel's, does nothing.
            var off = Steer();
            off.Pointer(1.5, .5);
            Assert.False(off.Scroll(1, 10.1, out _));
            var panel = Steer();
            panel.Scroll(1, 10.1, out _);
            Assert.Equal(10, panel.Steer(Frame(keys: 1), out _, out _).Path.To.Size);
        }

        [Fact]
        public void TheZoomKeepsThePointsUnderThePointer()
        {
            var s = Steer();
            s.Pointer(1, 0); // the top right corner
            s.Scroll(1, 10.1, out _);
            var p = s.Steer(Frame(), out _, out _).Path;
            var later = p.At(12);
            // Zooming in towards the top right: the center moves up and right.
            Assert.True(later.X > 100 && later.Y > 100);
        }

        [Fact]
        public void TheZoomAnchorIsTheGameCamerasOnAStretchedPicture()
        {
            var s = Steer();
            s.Pointer(1, .5f); // the right edge
            s.Scroll(1, 10.1, out _);
            // The 16:9 picture stretched to a 4:3 output: the anchor is at the game view's edge.
            var p = s.Steer(Frame() with { Width = 1200 }, out _, out _).Path;
            Assert.Equal(16f / 9, p.AnchorX, 4);
            Assert.Equal(0, p.AnchorY, 4);
        }

        [Fact]
        public void ARebaseWithoutChangeKeepsTheMotion()
        {
            var f = Frame();
            var p = f.Path with { DriveX = 1, DriveFrames = float.PositiveInfinity, Duration = double.PositiveInfinity, PanX = .3f };
            var q = CameraSteer.Rebase(p, 10.123, f.Height, x => x);
            // The same pose at its time (no jump); after it, steps from that time, as close as
            // stepping between frames allows.
            Assert.Equal(p.At(10.123).X, q.At(10.123).X, 4);
            Assert.Equal(p.At(10.123).Y, q.At(10.123).Y, 4);
            foreach (double t in new[] { 10.2, 10.5, 11.0 })
            {
                Assert.Equal(p.At(t).X, q.At(t).X, 1);
                Assert.Equal(p.At(t).Y, q.At(t).Y, 1);
            }
        }

        [Fact]
        public void RepeatsAreNumberedButChangeNothing()
        {
            var s = Steer();
            s.Key(W, 1, 10.1, out _);
            Assert.False(s.Key(W, 2, 10.2, out ushort n));
            Assert.Equal(2, n);
            Assert.False(s.Scroll(0, 10.3, out n));
            Assert.Equal(3, n);
        }
    }
}
