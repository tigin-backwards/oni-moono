#nullable enable
using System;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// The launcher's title bar on Windows (TitleBar): what each point of the window's top is,
    /// as WM_NCHITTEST answers it, at the display's scales and maximized or not.
    public class LauncherTitleBarTests
    {
        const float Resize = 8;

        static TitleBar.Part Hit(float x, float y, float width, float scale, bool maximized = false, Box[]? widgets = null) =>
            TitleBar.HitTest(x, y, width, scale, maximized, Resize * scale, widgets ?? []);

        [Theory]
        [InlineData(1f)]
        [InlineData(1.5f)]
        [InlineData(2f)]
        public void TheButtonsAreAtTheRightAtEveryScale(float scale)
        {
            float width = 1120 * scale, mid = 16 * scale;
            Assert.Equal(TitleBar.Part.Close, Hit(width - 1, mid, width, scale));
            Assert.Equal(TitleBar.Part.Close, Hit(width - 45 * scale, mid, width, scale));
            Assert.Equal(TitleBar.Part.Maximize, Hit(width - 47 * scale, mid, width, scale));
            Assert.Equal(TitleBar.Part.Maximize, Hit(width - 91 * scale, mid, width, scale));
            Assert.Equal(TitleBar.Part.Minimize, Hit(width - 93 * scale, mid, width, scale));
            Assert.Equal(TitleBar.Part.Minimize, Hit(width - 137 * scale, mid, width, scale));
            Assert.Equal(TitleBar.Part.Caption, Hit(width - 139 * scale, mid, width, scale));
            // Below the strip: the page.
            Assert.Equal(TitleBar.Part.Client, Hit(width - 10 * scale, 33 * scale, width, scale));
            Assert.Equal(TitleBar.Part.Client, Hit(500 * scale, 33 * scale, width, scale));
        }

        [Theory]
        [InlineData(1f)]
        [InlineData(2f)]
        public void TheTopEdgeResizesUnlessMaximized(float scale)
        {
            float width = 1120 * scale;
            Assert.Equal(TitleBar.Part.Top, Hit(500 * scale, 0, width, scale));
            Assert.Equal(TitleBar.Part.Top, Hit(500 * scale, Resize * scale - 1, width, scale));
            Assert.Equal(TitleBar.Part.Caption, Hit(500 * scale, Resize * scale, width, scale));
            Assert.Equal(TitleBar.Part.TopLeft, Hit(1, 1, width, scale));
            Assert.Equal(TitleBar.Part.TopRight, Hit(width - 1, 1, width, scale));
            // (Over the close button too: the edge first, as Windows' own.)
            Assert.Equal(TitleBar.Part.TopRight, Hit(width - 2, 2, width, scale));
            Assert.Equal(TitleBar.Part.Top, Hit(width - 20 * scale, 2, width, scale));
            // Maximized: no edge, the buttons and the strip reach the screen's top.
            Assert.Equal(TitleBar.Part.Caption, Hit(500 * scale, 0, width, scale, maximized: true));
            Assert.Equal(TitleBar.Part.Close, Hit(width - 1, 0, width, scale, maximized: true));
            Assert.Equal(TitleBar.Part.Caption, Hit(1, 1, width, scale, maximized: true));
        }

        [Fact]
        public void AWidgetInTheStripTakesThePointer()
        {
            var widgets = new[] { new Box(300, 10, 80, 30) };
            Assert.Equal(TitleBar.Part.Client, Hit(450, 30, 1500, 1.5f, widgets: widgets));
            Assert.Equal(TitleBar.Part.Caption, Hit(440, 30, 1500, 1.5f, widgets: widgets));
            Assert.Equal(TitleBar.Part.Caption, Hit(600, 30, 1500, 1.5f, widgets: widgets));
            // The buttons stay buttons.
            var overButtons = new[] { new Box(900, 0, 100, 32) };
            Assert.Equal(TitleBar.Part.Close, Hit(1490, 30, 1500, 1.5f, widgets: overButtons));
        }

        [Fact]
        public void TheButtonsAreWindowsCaptionButtons()
        {
            Assert.Equal(new Box(1074, 0, 46, 32), TitleBar.Button(TitleBar.Part.Close, 1120));
            Assert.Equal(new Box(1028, 0, 46, 32), TitleBar.Button(TitleBar.Part.Maximize, 1120));
            Assert.Equal(new Box(982, 0, 46, 32), TitleBar.Button(TitleBar.Part.Minimize, 1120));
            Assert.Equal(2, TitleBar.WindowsCode(TitleBar.Part.Caption));
            Assert.Equal(9, TitleBar.WindowsCode(TitleBar.Part.Maximize)); // HTMAXBUTTON: snap layouts
            Assert.Equal(20, TitleBar.WindowsCode(TitleBar.Part.Close));
            Assert.Equal(1, TitleBar.WindowsCode(TitleBar.Part.Client));
            foreach (var part in TitleBar.Buttons) Assert.Equal(part, TitleBar.ButtonOf(TitleBar.WindowsCode(part)));
            Assert.Equal(TitleBar.Part.Client, TitleBar.ButtonOf(2));
        }
    }
}
