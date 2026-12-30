using System;
using System.Linq;
using OniMoono.Desktop.Gl;
using OniMoono.Engine.Rendering;
using Xunit;

namespace OniMoono.Tests
{
    /// The smooth camera on macOS: the game's camera played back a frame late (CameraReplay),
    /// and the HUD's own layer (ResolvedState.ForMapHud).
    public class CameraReplayTests
    {
        const double Delay = 1.5 / 60;

        /// A pan at 100 units a second, a frame every `step` seconds (with `jitter` in when its
        /// picture comes): the view at every refresh after the first second.
        static double[] Pan(double step, double jitter)
        {
            var replay = new CameraReplay();
            var random = new Random(1);
            var shown = new System.Collections.Generic.List<double>();
            double refresh = 1;
            for (int i = 0; i * step < 4; i++)
            {
                double time = 10 + i * step, now = time + .01 + jitter * random.NextDouble(), next = time + step + .01;
                replay.Add(1, i, new((float)(100 * i * step), 5, 10), time, now, Delay);
                for (; refresh < next - 10; refresh += 1.0 / 60)
                    if (refresh + 10 >= now) shown.Add(replay.At(refresh + 10).X);
            }
            return [.. shown];
        }

        [Fact]
        public void APanMovesEvenlyBetweenSlowFrames()
        {
            var x = Pan(1.0 / 15, 0);
            var steps = x.Zip(x.Skip(1), (a, b) => b - a).ToArray();
            Assert.True(steps.Length > 100);
            Assert.All(steps, s => Assert.InRange(s, .9 * 100 / 60, 1.1 * 100 / 60));
        }

        [Fact]
        public void AFrameThatComesLateDoesNotTurnTheViewBack()
        {
            var x = Pan(1.0 / 15, .02);
            Assert.All(x.Zip(x.Skip(1), (a, b) => b - a), s => Assert.True(s >= 0));
        }

        [Fact]
        public void TheViewStaysBetweenDrawnFramesAndEndsOnTheLast()
        {
            var replay = new CameraReplay();
            for (int i = 0; i < 10; i++) replay.Add(1, i, new(i, 0, 10), i * .05, i * .05 + .01, Delay);
            double now = 9 * .05 + .01;
            Assert.True(replay.Moving(now));
            Assert.InRange(replay.At(now).X, 9 - 3, 9);
            Assert.InRange(replay.End, now + Delay, now + .2);
            Assert.Equal(9, replay.At(replay.End).X, 3);
            Assert.Equal(9, replay.At(replay.End + 5).X);
            Assert.False(replay.Moving(replay.End + .001));
        }

        [Fact]
        public void AJumpAnotherWorldAndALongStopCut()
        {
            var replay = new CameraReplay();
            Assert.True(replay.Add(1, 1, new(0, 0, 10), 1, 1, Delay));
            Assert.False(replay.Add(1, 2, new(1, 0, 10), 1.05, 1.05, Delay));
            Assert.True(replay.Add(1, 3, new(50, 0, 10), 1.1, 1.1, Delay));
            Assert.Equal(50, replay.At(1.1).X);
            Assert.True(replay.Add(2, 4, new(51, 0, 10), 1.15, 1.15, Delay));
            Assert.True(replay.Add(2, 5, new(52, 0, 10), 3, 3, Delay));
            Assert.False(replay.Moving(3));
        }

        [Fact]
        public void TheHudLayerKeepsTheAlphaOfWhatDrawsColorOnly()
        {
            var blended = new ResolvedState { Mask = 14, Dst = 10 };
            Assert.Equal((1, 10, 15), Of(blended.ForMapHud()));
            Assert.Equal((0, 1, 15), Of(new ResolvedState { Mask = 14, Dst = 1 }.ForMapHud()));
            // The original's ColorMask 0 (a mask's stencil write) leaves the layer clear.
            Assert.Equal(0, (int)new ResolvedState { Mask = 0, Dst = 10 }.ForMapHud().Mask);

            static (int, int, int) Of(ResolvedState s) => ((int)s.SrcA, (int)s.DstA, (int)s.Mask);
        }
    }
}
