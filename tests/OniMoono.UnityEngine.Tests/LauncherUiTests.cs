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
        [InlineData(true, false)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(false, true)]
        public void SmallTextIs45AndControlsAre3ToOneOnEverySurface(bool dark, bool contrast) => Readable(Theme.For(dark, contrast));

        /// Windows 11's contrast themes as the launcher's palette.
        [Theory]
        [InlineData("aquatic")]
        [InlineData("desert")]
        [InlineData("dusk")]
        [InlineData("night-sky")]
        public void ContrastThemesKeepTheContrast(string name)
        {
            var c = SystemColors.Named(name)!.Value;
            var t = Theme.FromSystem(c);
            Readable(t);
            Assert.True(t.HighContrast);
            Assert.Equal(c.Window, t.Window);
            Assert.Equal(c.WindowText, t.Text);
            Assert.Equal(c.GrayText, t.Muted);
            Assert.Equal(c.Highlight, t.Primary);
            Assert.Equal(c.HighlightText, t.PrimaryText);
            Assert.Equal(c.ButtonText, t.Control);
            Assert.Equal(c.HotLight, t.Link);
            Assert.Equal(c.WindowText, t.Focus);
            Assert.Equal(Luminance(c.Window) < Luminance(c.WindowText), t.Dark);
            // A hovered and a selected row show (tinted toward the text), the selected one more.
            Assert.NotEqual(t.Window, t.Hover);
            Assert.True(Contrast(t.Selected, t.Window) > Contrast(t.Hover, t.Window));
        }

        /// A contrast theme of the player's own whose colors fall short: the window's text
        /// takes their place.
        [Fact]
        public void ContrastThemeColorsThatFallShortGiveWayToTheText()
        {
            var gray = Rgba.Hex(0x808080);
            var c = new SystemColors(Rgba.Hex(0x000000), Rgba.Hex(0xFFFFFF), Rgba.Hex(0x101010), gray, gray, Rgba.Hex(0x000000), Rgba.Hex(0x050505), Rgba.Hex(0x0000FF));
            var t = Theme.FromSystem(c);
            Readable(t);
            Assert.Equal(c.WindowText, t.Muted);
            Assert.Equal(c.WindowText, t.Control);
            Assert.Equal(c.WindowText, t.Link);
            Assert.Equal(c.WindowText, t.Primary);
            Assert.Equal(c.Window, t.PrimaryText);
        }

        [Fact]
        public void ColorRefsAreBlueGreenRed() => Assert.Equal(Rgba.Hex(0x112233), SystemColors.FromColorRef(0x332211));

        static void Readable(Theme t)
        {
            foreach (var surface in new[] { t.Window, t.Sidebar, t.Panel, t.Hover, t.Selected, t.Field })
            {
                foreach (var text in new[] { t.Text, t.Text2, t.Muted, t.Amber, t.Green, t.Link })
                    Assert.True(Contrast(text, surface) >= 4.5, $"{text} on {surface}: {Contrast(text, surface):0.00}");
                Assert.True(Contrast(t.Control, surface) >= 3, $"control {t.Control} on {surface}: {Contrast(t.Control, surface):0.00}");
                Assert.True(Contrast(t.Focus, surface) >= 3, $"focus ring {t.Focus} on {surface}: {Contrast(t.Focus, surface):0.00}");
            }
            Assert.True(Contrast(t.PrimaryText, t.Primary) >= 4.5);
            Assert.True(t.FocusWidth >= 2);
        }

        /// The taskbar's progress while mods download and install.
        [Fact]
        public void TaskbarProgressFollowsTheBatch()
        {
            var p = new TaskbarProgress();
            Assert.Equal((TaskbarProgress.State.None, 0d), p.Next([], 0));
            // Queued: not known yet.
            Assert.Equal(TaskbarProgress.State.Indeterminate, p.Next([ProgressItem.Of("a", UpdatePhase.Queued, 0, 0)], 0).State);
            // Half of one of two downloaded.
            var (state, f) = p.Next([ProgressItem.Of("a", UpdatePhase.Downloading, 50, 100), ProgressItem.Of("b", UpdatePhase.Queued, 0, 0)], 10);
            Assert.Equal(TaskbarProgress.State.Normal, state);
            Assert.Equal(0.25, f, 3);
            // One done, the other installing.
            Assert.Equal((TaskbarProgress.State.Normal, 1d), p.Next([ProgressItem.Of("a", UpdatePhase.Updated, 100, 100), ProgressItem.Of("b", UpdatePhase.Installing, 0, 0)], 20));
            // All ended well: the progress goes.
            Assert.Equal(TaskbarProgress.State.None, p.Next([ProgressItem.Of("a", UpdatePhase.Updated, 100, 100), ProgressItem.Of("b", UpdatePhase.Updated, 0, 0)], 30).State);
            // A later batch counts its own items, not the ended ones.
            (state, f) = p.Next([ProgressItem.Of("a", UpdatePhase.Updated, 100, 100), ProgressItem.Of("c", UpdatePhase.Downloading, 10, 100)], 40);
            Assert.Equal(0.1, f, 3);
        }

        [Fact]
        public void TaskbarProgressShowsAFailureForAMoment()
        {
            var p = new TaskbarProgress();
            p.Next([ProgressItem.Of("a", UpdatePhase.Downloading, 1, 2)], 0);
            Assert.Equal(TaskbarProgress.State.Error, p.Next([ProgressItem.Of("a", UpdatePhase.Failed, 1, 2)], 100).State);
            Assert.Equal(TaskbarProgress.State.Error, p.Next([ProgressItem.Of("a", UpdatePhase.Failed, 1, 2)], 100 + TaskbarProgress.ErrorMs - 1).State);
            Assert.Equal(TaskbarProgress.State.None, p.Next([ProgressItem.Of("a", UpdatePhase.Failed, 1, 2)], 100 + TaskbarProgress.ErrorMs).State);
            // An old failure isn't this batch's.
            p.Next([ProgressItem.Of("a", UpdatePhase.Failed, 1, 2), ProgressItem.Of("b", UpdatePhase.Downloading, 1, 2)], 5000);
            Assert.Equal(TaskbarProgress.State.None, p.Next([ProgressItem.Of("a", UpdatePhase.Failed, 1, 2), ProgressItem.Of("b", UpdatePhase.Updated, 2, 2)], 5100).State);
            // Add mod: running, not known how far.
            Assert.Equal(TaskbarProgress.State.Indeterminate, p.Next([new ProgressItem("add", true, false, null)], 6000).State);
            Assert.Equal(TaskbarProgress.State.Error, p.Next([new ProgressItem("add", false, true, null)], 6100).State);
        }
    }
}
