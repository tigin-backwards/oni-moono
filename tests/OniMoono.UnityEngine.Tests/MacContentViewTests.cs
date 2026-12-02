using Brutal.Numerics;
using OniMoono.Desktop;
using Xunit;

namespace OniMoono.Tests
{
    /// Where an input method's candidate window goes on macOS: Input.compositionCursorPos, in
    /// the rendered frame's pixels from the top, as the content view's points from its bottom.
    public class MacContentViewTests
    {
        [Fact]
        public void TheCaretInTheViewsPoints()
        {
            // A Retina window: 960x540 points, rendering 1920x1080 pixels.
            Assert.Equal((100.0, 540.0 - 50.0), MacContentView.CaretInView((200, 100), new int2(1920, 1080), new int2(960, 540)));
            // Fullscreen at 1024x768 points, rendering 960x540 stretched over it.
            var (x, y) = MacContentView.CaretInView((480, 270), new int2(960, 540), new int2(1024, 768));
            Assert.Equal(512.0, x, 6);
            Assert.Equal(384.0, y, 6);
        }

        [Fact]
        public void PreciseScrollsAtUnitysScale()
        {
            // GLFW gives a precise event's pixels times 0.1; Unity's Mac player reports 0.05 (3
            // pixels: 0.15). Wheel lines stay one each.
            Assert.Equal((0.0, 0.15), MacContentView.UnityScroll(0, 0.3, precise: true));
            Assert.Equal((-0.25, 0.0), MacContentView.UnityScroll(-0.5, 0, precise: true));
            Assert.Equal((0.0, -1.0), MacContentView.UnityScroll(0, -1, precise: false));
        }

        [Fact]
        public void AnUnsetCaretStaysInTheView()
        {
            // Unity leaves compositionCursorPos at 1.2e29 until a field sets it (ImeInput clamps it to 32767).
            Assert.Equal((960.0, 0.0), MacContentView.CaretInView((32767, 32767), new int2(960, 540), new int2(960, 540)));
            Assert.Equal((0.0, 540.0), MacContentView.CaretInView((-5, -5), new int2(960, 540), new int2(960, 540)));
            Assert.Equal((0.0, 540.0), MacContentView.CaretInView((10, 10), new int2(0, 0), new int2(960, 540)));
        }
    }
}
