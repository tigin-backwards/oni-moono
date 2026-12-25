using System.Text.Json.Nodes;
using OniMoono.Host.Launcher;
using Xunit;
using Area = OniMoono.Host.Launcher.WindowPlace.Area;

namespace OniMoono.Tests
{
    /// Where the launcher's window opens (Launcher/WindowPlace.cs).
    public class LauncherWindowPlaceTests
    {
        static readonly Area display = new(0, 0, 1920, 1040);
        static readonly WindowPlace.Edges edges = new(30, 8, 8, 8);

        [Fact]
        public void FirstTimeIsCentered() => Assert.Equal(new Area(400, 181, 1120, 700), WindowPlace.Fit(display, edges, null, null, 1120, 700));

        [Fact]
        public void StaysWhereItWas() => Assert.Equal(new Area(100, 90, 1120, 700), WindowPlace.Fit(display, edges, 100, 90, 1120, 700));

        /// A laptop at 150 %: 1120 × 700 units are 1680 × 1050 pixels of its 1366 × 728.
        [Fact]
        public void NeverLargerThanTheDisplay() => Assert.Equal(new Area(8, 30, 1350, 690), WindowPlace.Fit(new(0, 0, 1366, 728), edges, null, null, 1680, 1050));

        [Theory]
        [InlineData(-300, -50, 8, 30)]
        [InlineData(1500, 900, 792, 332)]
        public void HangingOffComesBackWhole(int x, int y, int toX, int toY) => Assert.Equal(new Area(toX, toY, 1120, 700), WindowPlace.Fit(display, edges, x, y, 1120, 700));

        [Theory]
        [InlineData(100, 100, 0)]
        [InlineData(2000, 100, 1)]
        [InlineData(-50, 100, 0)]
        [InlineData(5000, 100, -1)]
        [InlineData(100, -900, -1)]
        public void FindsItsMonitor(int x, int y, int monitor) => Assert.Equal(monitor, WindowPlace.DisplayOf([display, new(1920, 0, 2560, 1400)], x, y, 200));

        /// Windows, the caption taken off: asked for at y, the window shows 31 above it and 31
        /// taller. What is kept opens it at the same place again, however often.
        [Fact]
        public void DoesNotCreepAcrossStarts()
        {
            var skew = new WindowPlace.Skew(0, -31, 0, 31);
            var asked = new Area(100, 131, 1120, 700);
            var shown = new Area(100, 100, 1120, 731);
            Assert.Equal(asked, skew.Asked(shown));
            var around = skew.Around(new(0, 8, 8, 8));
            Assert.Equal(new WindowPlace.Edges(31, 8, 8, 8), around);
            Assert.Equal(asked, WindowPlace.Fit(display, around, asked.X, asked.Y, asked.W, asked.H));
        }

        [Fact]
        public void ReadsWhatItWrote()
        {
            var place = new WindowPlace(-1200, 40, 1000.5f, 720, true);
            Assert.Equal(place, WindowPlace.From(JsonNode.Parse(place.ToJson().ToJsonString())));
        }

        [Theory]
        [InlineData("null")]
        [InlineData("[]")]
        [InlineData("{\"x\":1,\"y\":2}")]
        [InlineData("{\"x\":1,\"y\":2,\"w\":0,\"h\":0}")]
        [InlineData("{\"x\":\"1\",\"y\":2,\"w\":900,\"h\":600}")]
        public void AnythingElseIsNoPlace(string json) => Assert.Null(WindowPlace.From(JsonNode.Parse(json)));
    }
}
