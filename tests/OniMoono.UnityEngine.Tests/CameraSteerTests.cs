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
            Assert.Equal(0, p.DriveX);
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
