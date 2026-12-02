using Brutal.Numerics;
using OniMoono.Desktop;
using Xunit;

namespace OniMoono.Tests
{
    /// The macOS window as Klei's Mac player's (macos-metal.md §19.9): collection behavior
    /// FullScreenPrimary alone (128), and in a full-screen Space the presentation options 1034
    /// (FullScreen, HideDock, HideMenuBar) for FullScreenWindow and ExclusiveFullScreen, the
    /// system's 1029 (FullScreen, AutoHideDock, AutoHideMenuBar) for MaximizedWindow.
    public class MacFullScreenTests
    {
        const ulong Managed = 1UL << 2, Primary = 1UL << 7, Auxiliary = 1UL << 8, None = 1UL << 9;

        [Fact]
        public void TheCollectionBehaviorIsFullScreenPrimaryAlone()
        {
            Assert.Equal(128UL, MacFullScreen.Behavior(Managed | Primary));
            Assert.Equal(128UL, MacFullScreen.Behavior(Managed | None));
            Assert.Equal(128UL, MacFullScreen.Behavior(Auxiliary));
            Assert.Equal(128UL, MacFullScreen.Behavior(0));
        }

        [Fact]
        public void AFullscreenWindowHidesTheMenuBarAndDockForGood()
        {
            Assert.Equal(1034UL, MacFullScreen.Presentation(1029, hide: true));
            Assert.Equal(1029UL, MacFullScreen.Presentation(1029, hide: false));
        }

        /// Klei's Mac player opens a window centered across the display, its frame's top 20 points
        /// below the menu bar: 960x540, 1280x720 and 1600x900 at 480, 320 and 160, y 50, on a
        /// 1920x1080 display with a 30-point menu bar.
        [Fact]
        public void AWindowOpensCenteredAcrossBelowTheMenuBar()
        {
            Assert.Equal(new int2(480, 50), GlfwPlatform.MacFirstPlace(new int2(0, 0), 1920, 30, 960));
            Assert.Equal(new int2(320, 50), GlfwPlatform.MacFirstPlace(new int2(0, 0), 1920, 30, 1280));
            Assert.Equal(new int2(160, 50), GlfwPlatform.MacFirstPlace(new int2(0, 0), 1920, 30, 1600));
        }

        /// A saved position opens there, moved up as far as the frame must to end above the Dock
        /// (measured: a 1280x748-point frame saved at 200,300 opened at 200,242 above a Dock at 990).
        [Fact]
        public void ASavedPositionOpensThereAboveTheDock()
        {
            Assert.Equal(new int2(200, 300), GlfwPlatform.MacSavedPlace(new int2(200, 300), 568, 30, 960));
            Assert.Equal(new int2(200, 242), GlfwPlatform.MacSavedPlace(new int2(200, 300), 748, 30, 960));
            Assert.Equal(new int2(200, 30), GlfwPlatform.MacSavedPlace(new int2(200, 0), 568, 30, 960));
        }
    }
}
