using Brutal.Numerics;
using OniMoono.Desktop;
using OniMoono.Engine.Platform;
using Xunit;

namespace OniMoono.Tests
{
    /// On a 2x Mac display the game's sizes are pixels and GLFW's points, as in Klei's Mac player
    /// (measured on a 3840x2160-pixel, 1920x1080-point display: a 960x540 window was 480x270
    /// points, the display read 3840x2160). At 1x nothing changes.
    public class RetinaSizeTests
    {
        [Fact]
        public void AWindowAskedInPixelsIsHalfAsManyPointsAt2x()
        {
            Assert.Equal(new int2(480, 270), GlfwPlatform.PixelsToPoints(new int2(960, 540), 2f));
            Assert.Equal(new int2(800, 450), GlfwPlatform.PixelsToPoints(new int2(1600, 900), 2f));
            Assert.Equal(new int2(1920, 1080), GlfwPlatform.PixelsToPoints(new int2(3840, 2160), 2f));
        }

        [Fact]
        public void TheDisplayIsReportedInPixelsAt2x()
        {
            Assert.Equal(new int2(3840, 2160), GlfwPlatform.PointsToPixels(new int2(1920, 1080), 2f));
            Assert.Equal(new DisplayMode(3840, 2160, 60, 1), GlfwPlatform.InPixels(new DisplayMode(1920, 1080, 60, 1), 2f));
        }

        [Fact]
        public void At1xPointsArePixels()
        {
            Assert.Equal(new int2(1366, 768), GlfwPlatform.PixelsToPoints(new int2(1366, 768), 1f));
            Assert.Equal(new int2(1920, 1080), GlfwPlatform.PointsToPixels(new int2(1920, 1080), 1f));
            Assert.Equal(new DisplayMode(1920, 1080, 120, 1), GlfwPlatform.InPixels(new DisplayMode(1920, 1080, 120, 1), 1f));
        }

        [Fact]
        public void AnOddSizeRoundsToWholePointsAndNeverToNone()
        {
            Assert.Equal(new int2(683, 384), GlfwPlatform.PixelsToPoints(new int2(1366, 767), 2f));
            Assert.Equal(new int2(1, 1), GlfwPlatform.PixelsToPoints(new int2(1, 1), 2f));
        }

        [Fact]
        public void TheResolutionsAreThePixelSizesThatFitTheDesktopAtItsRate()
        {
            // CoreGraphics' modes in pixels, as a 1x 1920x1080 display at 120 Hz lists them
            // (duplicates and larger ones included), against the original's list.
            var desktop = new DisplayMode(1920, 1080, 120, 1);
            var sizes = new[] { (1920, 1080), (3840, 2160), (640, 480), (1920, 1080), (720, 576), (720, 480), (1280, 1024), (2560, 1440), (1280, 720) };
            Assert.Equal(
                new[] { new DisplayMode(640, 480, 120, 1), new DisplayMode(720, 480, 120, 1), new DisplayMode(720, 576, 120, 1), new DisplayMode(1280, 720, 120, 1), new DisplayMode(1280, 1024, 120, 1), new DisplayMode(1920, 1080, 120, 1) },
                MacDisplayModes.List(sizes, desktop));
        }

        [Fact]
        public void TheMacPointerCountsFromTheBottomEdgeInWholePixels()
        {
            // 40 points above the bottom of a 960x540 window at 2x: 80, where other platforms'
            // rows give 79.
            Assert.Equal(new UnityEngine.Vector2(240, 80), PointerPixels.ScreenMac(new UnityEngine.Vector2(240, 460), 540));
            Assert.Equal(new UnityEngine.Vector2(240, 79), PointerPixels.Screen(new UnityEngine.Vector2(240, 460), 540));
            // In a 1600x900 rendering stretched over 1920x1080: 33.33 from the bottom reads 33.
            Assert.Equal(new UnityEngine.Vector2(400, 33), PointerPixels.ScreenMac(new UnityEngine.Vector2(400, 866.6667f), 900));
        }
    }
}
