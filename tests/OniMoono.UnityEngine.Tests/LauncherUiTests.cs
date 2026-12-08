#nullable enable
using System;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// The launcher toolkit's plain choices (UiRules): the pointer per element, the look per
    /// state, the hit targets' size and the palette's contrast (WCAG 2's ratio).
    public class LauncherUiTests
    {
        [Fact]
        public void ThePointerFollowsTheElement()
        {
            Assert.Equal(UiRules.SystemCursorPointer, UiRules.CursorFor(UiRules.Element.Clickable));
            Assert.Equal(UiRules.SystemCursorText, UiRules.CursorFor(UiRules.Element.Text));
            Assert.Equal(UiRules.SystemCursorDefault, UiRules.CursorFor(UiRules.Element.Plain));
        }

        [Fact]
        public void ALookPerState()
        {
            Assert.Equal(UiRules.Look.Normal, UiRules.LookFor(true, false, false));
            Assert.Equal(UiRules.Look.Hover, UiRules.LookFor(true, true, false));
            Assert.Equal(UiRules.Look.Pressed, UiRules.LookFor(true, true, true));
            Assert.Equal(UiRules.Look.Disabled, UiRules.LookFor(false, true, true));
        }

        [Fact]
        public void AnimationsEaseOutAndEnd()
        {
            Assert.Equal((0f, true), UiRules.Ease(0, 1, 0, 140));
            var (mid, running) = UiRules.Ease(0, 1, 70, 140);
            Assert.True(running);
            Assert.InRange(mid, 0.8f, 0.9f); // ease-out: most of the way at half the time (0.875)
            Assert.Equal((1f, false), UiRules.Ease(0, 1, 140, 140));
            Assert.Equal((0f, false), UiRules.Ease(1, 0, 500, 140));
            Assert.Equal((1f, false), UiRules.Ease(0, 1, 0, 0)); // no duration: at once
        }

        [Fact]
        public void SmallTargetsArePaddedTo32()
        {
            var b = UiRules.Target(new Box(10, 10, 18, 18));
            Assert.Equal((3f, 3f, 32f, 32f), (b.X, b.Y, b.W, b.H));
            var big = new Box(0, 0, 150, 48);
            Assert.Equal(big, UiRules.Target(big));
        }

        static double Luminance(Rgba c)
        {
            static double L(float v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
        }

        static double Contrast(Rgba a, Rgba b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SmallTextIs45AndControlsAre3ToOneOnEverySurface(bool dark)
        {
            var t = Theme.For(dark);
            foreach (var surface in new[] { t.Window, t.Sidebar, t.Panel, t.Hover, t.Selected, t.Field })
            {
                foreach (var text in new[] { t.Text, t.Text2, t.Muted, t.Amber, t.Green })
                    Assert.True(Contrast(text, surface) >= 4.5, $"{text} on {surface}: {Contrast(text, surface):0.00}");
                Assert.True(Contrast(t.Control, surface) >= 3, $"control {t.Control} on {surface}: {Contrast(t.Control, surface):0.00}");
                // The focus ring.
                Assert.True(Contrast(t.Text, surface) >= 3);
            }
            Assert.True(Contrast(t.PrimaryText, t.Primary) >= 4.5);
        }
    }
}
