using System.Collections.Generic;
using System.Diagnostics;
using OniMoono.Desktop.Gl;
using Xunit;

namespace OniMoono.Tests
{
    /// The log's account of long waits for the display (PresentWaits, #238).
    public class PresentWaitsTests
    {
        static long Ms(double ms) => (long)(ms * Stopwatch.Frequency / 1000);

        static List<string> Run(int windows, double wait, uint apart, double gpu = -1)
        {
            var lines = new List<string>();
            var w = new PresentWaits("present", lines.Add);
            uint present = 1, refresh = 100;
            for (int i = 0; i < windows * PresentWaits.Samples; i++)
            {
                w.Shown(present++, refresh += apart, 0);
                w.Add(Ms(wait), Ms(4), gpu);
            }
            return lines;
        }

        [Fact]
        public void WaitsOfARefreshAreNotLogged()
            => Assert.Equal(["present: Windows shows the game's pictures composed with the desktop"], Run(10, 4, 1));

        /// The first long window only starts the look; the second is reported.
        [Fact]
        public void LongWaitsAreLoggedWithWhatReachedTheScreen()
        {
            Assert.Single(Run(1, 14, 3));
            var lines = Run(2, 14, 3);
            Assert.Equal(2, lines.Count);
            Assert.Equal("present: long waits for the display: 60 pictures waited 14.00 ms on average, 14.00 at most, for a refresh of 4.00 ms; "
                + "up to 1 refresh 0, 2 0, 4 60, 8 0, more 0; they reached the screen 3.00 refreshes apart, 3 at most; composed with the desktop; graphics card not measured", lines[1]);
        }

        /// A slow card's waits are long too: its time tells them apart.
        [Fact]
        public void TheGraphicsCardsTimeGoesWithThem() => Assert.EndsWith("; graphics card 12.50 ms a frame", Run(2, 14, 3, gpu: 12.5)[1]);

        [Fact]
        public void LongWaitsStopBeingLogged() => Assert.Equal(13, Run(100, 14, 3).Count);

        [Fact]
        public void EachChangeInHowPicturesAreShownIsLogged()
        {
            var lines = new List<string>();
            var w = new PresentWaits("d3d11", lines.Add);
            foreach (uint how in new uint[] { 0, 0, 2, 2, 0 }) w.Shown(1, 1, how);
            Assert.Equal(3, lines.Count);
            Assert.Contains("without composition", lines[1]);
        }
    }
}
