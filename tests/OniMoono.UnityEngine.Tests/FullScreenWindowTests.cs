using Brutal.Numerics;
using OniMoono.Desktop;
using OniMoono.Engine.Platform;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// A fullscreen window at a resolution smaller than the monitor's renders at that resolution,
    /// stretched over the window, as the original does (measured on a 1280x720 Xvfb screen with
    /// Screen.SetResolution(…, FullScreenMode.FullScreenWindow)).
    public class FullScreenWindowTests
    {
        static readonly int2 Window = new(1280, 720);

        [Fact]
        public void RendersAtTheSizeAskedFor()
        {
            Assert.Equal(new int2(960, 720), GlfwPlatform.FullScreenWindowRendering(new int2(960, 720), Window));
            Assert.Equal(new int2(1024, 576), GlfwPlatform.FullScreenWindowRendering(new int2(1024, 576), Window));
            Assert.Equal(new int2(800, 600), GlfwPlatform.FullScreenWindowRendering(new int2(800, 600), Window));
            Assert.Equal(Window, GlfwPlatform.FullScreenWindowRendering(new int2(1280, 720), Window));
        }

        [Fact]
        public void ALargerSizeIsTheWindows()
        {
            // Measured per axis: 1600x900 gave 1280x720, 1600x600 1280x600, 640x900 640x720 and
            // 1024x768 1024x720.
            Assert.Equal(Window, GlfwPlatform.FullScreenWindowRendering(new int2(1600, 900), Window));
            Assert.Equal(new int2(1280, 600), GlfwPlatform.FullScreenWindowRendering(new int2(1600, 600), Window));
            Assert.Equal(new int2(640, 720), GlfwPlatform.FullScreenWindowRendering(new int2(640, 900), Window));
            Assert.Equal(new int2(1024, 720), GlfwPlatform.FullScreenWindowRendering(new int2(1024, 768), Window));
        }

        [Fact]
        public void OtherModesRenderAtTheWindowsSize()
        {
            Assert.Equal(Window, GlfwPlatform.FullScreenWindowRendering(null, Window));
            // A degenerate request, or a window with no framebuffer, changes nothing.
            Assert.Equal(Window, GlfwPlatform.FullScreenWindowRendering(new int2(0, 720), Window));
            Assert.Equal(new int2(0, 0), GlfwPlatform.FullScreenWindowRendering(new int2(960, 720), new int2(0, 0)));
        }

        [Fact]
        public void CurrentResolutionIsTheRenderingSizeOnWindowsAndMac()
        {
            var desktop = new DisplayMode(2560, 1440, 60, 1);
            Assert.Equal(new DisplayMode(1280, 720, 60, 1),
                GlfwPlatform.CurrentResolutionOf(desktop, new int2(1280, 720), FullScreenMode.FullScreenWindow, reportsRendering: true));
            Assert.Equal(desktop, GlfwPlatform.CurrentResolutionOf(desktop, new int2(1280, 720), FullScreenMode.FullScreenWindow, reportsRendering: false));
            Assert.Equal(desktop, GlfwPlatform.CurrentResolutionOf(desktop, new int2(1280, 720), FullScreenMode.Windowed, reportsRendering: true));
        }

        [Fact]
        public void TheDesktopModeOutlivesItsMonitor()
        {
            // While no monitor is connected (a graphics driver installing) or its mode can't be
            // read, the desktop mode is the last one read, else the window's size.
            DisplayMode? last = null;
            Assert.Equal(new DisplayMode(1280, 720, 60, 1), GlfwPlatform.DesktopModeOf(null, ref last, new int2(1280, 720)));
            Assert.Null(last);
            var desktop = new DisplayMode(2560, 1440, 144, 1);
            Assert.Equal(desktop, GlfwPlatform.DesktopModeOf(desktop, ref last, new int2(1280, 720)));
            Assert.Equal(desktop, GlfwPlatform.DesktopModeOf(null, ref last, new int2(0, 0)));
            var other = new DisplayMode(1920, 1080, 60, 1);
            Assert.Equal(other, GlfwPlatform.DesktopModeOf(other, ref last, new int2(1280, 720)));
            Assert.Equal(other, last);
        }

        [Fact]
        public void TheWindowOpensWithoutAMonitor()
        {
            // GLFW lists no monitor at start-up (Windows took every display away; crashes#29):
            // the desktop size is the one asked for, else 1920x1080, and exclusive fullscreen,
            // which takes a monitor, opens as a fullscreen window. With a monitor, as read.
            Assert.Equal(new int2(2560, 1440), GlfwPlatform.StartDesktopSize(new int2(2560, 1440), 1280, 720));
            Assert.Equal(new int2(2560, 1440), GlfwPlatform.StartDesktopSize(default, 2560, 1440));
            Assert.Equal(new int2(1920, 1080), GlfwPlatform.StartDesktopSize(default, 0, 0));
            Assert.Equal(new int2(1280, 1080), GlfwPlatform.StartDesktopSize(new int2(0, 0), 1280, 0));
            Assert.Equal(FullScreenMode.FullScreenWindow, GlfwPlatform.StartMode(FullScreenMode.ExclusiveFullScreen, noMonitor: true));
            Assert.Equal(FullScreenMode.ExclusiveFullScreen, GlfwPlatform.StartMode(FullScreenMode.ExclusiveFullScreen, noMonitor: false));
            foreach (var mode in new[] { FullScreenMode.FullScreenWindow, FullScreenMode.MaximizedWindow, FullScreenMode.Windowed })
                Assert.Equal(mode, GlfwPlatform.StartMode(mode, noMonitor: true));
        }

        /// The window's pixel (top left) as Input.mousePosition (bottom left), as GlfwPlatform maps it.
        static Vector2 Mouse(float x, float y, int2 rendering)
            => PointerPixels.Screen(GlfwPlatform.WindowToRendering(new Vector2(x, y), Window, rendering), rendering.Y);

        [Theory]
        // The original's Input.mousePosition with the pointer on these pixels of the screen.
        [InlineData(960, 720, 0, 0, 0f, 719f)]
        [InlineData(960, 720, 160, 0, 120f, 719f)]
        [InlineData(960, 720, 161, 1, 120.75f, 718f)]
        [InlineData(960, 720, 640, 360, 480f, 359f)]
        [InlineData(960, 720, 1279, 719, 959.25f, 0f)]
        [InlineData(960, 720, 1200, 100, 900f, 619f)]
        [InlineData(1024, 576, 161, 1, 128.8f, 574.2f)]
        [InlineData(1024, 576, 1279, 719, 1023.2f, -0.2000122f)]
        [InlineData(800, 600, 100, 100, 62.5f, 515.6667f)]
        [InlineData(800, 600, 1119, 719, 699.375f, -0.16668701f)]
        [InlineData(1280, 720, 161, 1, 161f, 718f)]
        public void ThePointerMapsIntoTheRenderedFrame(int w, int h, float x, float y, float mouseX, float mouseY)
        {
            var mouse = Mouse(x, y, new int2(w, h));
            Assert.Equal(mouseX, mouse.x, 3);
            Assert.Equal(mouseY, mouse.y, 3);
        }
    }
}
