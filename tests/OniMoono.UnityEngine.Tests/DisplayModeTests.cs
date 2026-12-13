using System.Linq;
using OniMoono.Desktop;
using OniMoono.Engine.Platform;
using Xunit;

namespace OniMoono.Tests
{
    public class DisplayModeTests
    {
        // Screen.resolutions on a display reporting only its current mode, as the original player
        // lists them on a 1280x1024 Xvfb screen (PerfProbe measure.txt).
        [Fact]
        public void StandardModesAreUnitysOnAVirtualDisplay()
        {
            var modes = GlfwPlatform.StandardModes(new DisplayMode(1280, 1024, 60, 1)).Select(m => $"{m.Width}x{m.Height}");
            Assert.Equal("640x480 720x480 768x480 800x480 854x480 960x540 1024x576 800x600 1024x600 960x640 1024x640 1136x640 "
                         + "960x720 1152x720 1280x720 1024x768 1152x768 1280x768 1280x800 1152x864 1280x864 1280x960 1280x1024",
                string.Join(" ", modes));
        }

        // The sandboxed game on Linux has no display (GLFW's null platform, one made-up 1920x1080
        // mode); the launcher's 2560x1440 monitor, sent over its socket, gives its resolutions.
        [Fact]
        public void LaunchersMonitorGivesTheSandboxedGamesResolutions()
        {
            var sent = new OniMoono.Desktop.Gl.RemoteDisplay(2560, 1440, 144, 108.8f, [(1920, 1080, 60), (2560, 1440, 144), (2560, 1440, 60), (1920, 1080, 60)]);
            var read = OniMoono.Desktop.Gl.RemoteDisplay.FromJson(System.Text.Json.Nodes.JsonNode.Parse(sent.ToJson().ToJsonString())!.AsObject());
            Assert.NotNull(read);
            Assert.Equal((2560, 1440, 144, 108.8f), (read.Width, read.Height, read.Refresh, read.Dpi));
            var desktop = new DisplayMode(read.Width, read.Height, (uint)read.Refresh, 1);
            var modes = GlfwPlatform.DisplayModesOf(read.Modes.Select(m => new DisplayMode(m.Width, m.Height, (uint)m.Refresh, 1)), desktop);
            Assert.Equal("1920x1080@60 2560x1440@60 2560x1440@144", string.Join(" ", modes.Select(m => $"{m.Width}x{m.Height}@{m.RefreshNumerator}")));
            // A launcher on a virtual display that lists only its current mode: Unity's table up to it.
            var standard = GlfwPlatform.DisplayModesOf([desktop], desktop);
            Assert.Equal("2560x1440", $"{standard[^1].Width}x{standard[^1].Height}");
            Assert.Contains(standard, m => m.Width == 1920 && m.Height == 1080);
        }

        // macOS: the sandboxed game has no display either. A Retina launcher's monitor of 1440x900
        // points at 2x goes in pixels, its modes CoreGraphics' pixel sizes up to the desktop's
        // (MacDisplayModes), so the game lists them as Klei's Mac player does.
        [Fact]
        public void RetinaLaunchersMonitorGoesInPixels()
        {
            var desktopPixels = GlfwPlatform.PointsToPixels(new Brutal.Numerics.int2(1440, 900), 2f);
            var desktop = new DisplayMode(desktopPixels.X, desktopPixels.Y, 60, 1);
            var mac = MacDisplayModes.List([(2880, 1800), (1440, 900), (1440, 900), (1680, 1050), (3360, 2100), (1024, 640)], desktop);
            var sent = new OniMoono.Desktop.Gl.RemoteDisplay(desktop.Width, desktop.Height, 60, 220f, mac.Select(m => (m.Width, m.Height, (int)m.RefreshNumerator)).ToArray());
            var read = OniMoono.Desktop.Gl.RemoteDisplay.FromJson(System.Text.Json.Nodes.JsonNode.Parse(sent.ToJson().ToJsonString())!.AsObject());
            Assert.NotNull(read);
            Assert.Equal((2880, 1800), (read.Width, read.Height));
            var modes = GlfwPlatform.DisplayModesOf(read.Modes.Select(m => new DisplayMode(m.Width, m.Height, (uint)m.Refresh, 1)), desktop);
            Assert.Equal("1024x640 1440x900 1680x1050 2880x1800", string.Join(" ", modes.Select(m => $"{m.Width}x{m.Height}")));
            // The launcher's window takes a 960x540 game window as 480x270 points.
            Assert.Equal((480, 270), (GlfwPlatform.PixelsToPoints(new Brutal.Numerics.int2(960, 540), 2f).X, GlfwPlatform.PixelsToPoints(new Brutal.Numerics.int2(960, 540), 2f).Y));
        }

        [Fact]
        public void LaunchersMonitorIsChecked()
        {
            static OniMoono.Desktop.Gl.RemoteDisplay Read(string json) => OniMoono.Desktop.Gl.RemoteDisplay.FromJson(System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject());
            Assert.Null(Read("{\"width\":0,\"height\":1440}"));
            Assert.Null(Read("{\"width\":99999,\"height\":1440}"));
            Assert.Null(Read("{\"width\":\"2560\",\"height\":1440}"));
            var d = Read("{\"width\":2560,\"height\":1440,\"refresh\":60,\"dpi\":\"x\",\"modes\":[[1280,720,60],[0,720,60],[1280,720],5,[70000,1,60]]}");
            Assert.NotNull(d);
            Assert.Equal(0f, d.Dpi);
            Assert.Equal([(1280, 720, 60)], d.Modes);
        }
    }
}
