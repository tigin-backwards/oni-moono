using Brutal.GlfwApi;
using OniMoono.Desktop;
using Xunit;

namespace OniMoono.Tests
{
    // Windows sends AltGr as Left Ctrl + Right Alt, and GLFW drops the Left Ctrl; Unity's player
    // reports both, so ONI's Ctrl+Alt shortcuts take AltGr (issue 151). A layout without AltGr
    // (US) sends Right Alt alone, which stays plain Alt.
    public class AltGrControlTests
    {
        [Fact]
        public void AltGrPressesAndReleasesLeftControlAroundRightAlt()
        {
            var altGr = new AltGrControl();
            Assert.Equal(AltGrStep.PressControlFirst, altGr.Step(GlfwKey.RightAlt, GlfwKeyAction.Press, GlfwModifier.Control | GlfwModifier.Alt, controlKeyDown: false));
            Assert.True(altGr.Held);
            // Windows repeats the pair while AltGr is held; Left Ctrl is down already.
            Assert.Equal(AltGrStep.None, altGr.Step(GlfwKey.RightAlt, GlfwKeyAction.Repeat, GlfwModifier.Control | GlfwModifier.Alt, controlKeyDown: false));
            // A key typed with AltGr changes nothing.
            Assert.Equal(AltGrStep.None, altGr.Step(GlfwKey.Q, GlfwKeyAction.Press, GlfwModifier.Control | GlfwModifier.Alt, controlKeyDown: false));
            Assert.True(altGr.Held);
            Assert.Equal(AltGrStep.ReleaseControlFirst, altGr.Step(GlfwKey.RightAlt, GlfwKeyAction.Release, 0, controlKeyDown: false));
            Assert.False(altGr.Held);
        }

        [Fact]
        public void RightAltWithoutAltGrStaysAlt()
        {
            var altGr = new AltGrControl();
            Assert.Equal(AltGrStep.None, altGr.Step(GlfwKey.RightAlt, GlfwKeyAction.Press, GlfwModifier.Alt, controlKeyDown: false));
            Assert.False(altGr.Held);
            Assert.Equal(AltGrStep.None, altGr.Step(GlfwKey.RightAlt, GlfwKeyAction.Release, 0, controlKeyDown: false));
        }

        [Fact]
        public void RightAltWithARealControlKeyAddsNone()
        {
            var altGr = new AltGrControl();
            Assert.Equal(AltGrStep.None, altGr.Step(GlfwKey.RightAlt, GlfwKeyAction.Press, GlfwModifier.Control | GlfwModifier.Alt, controlKeyDown: true));
            Assert.False(altGr.Held);
        }

        [Fact]
        public void RealLeftControlTakesOverAltGrs()
        {
            var altGr = new AltGrControl();
            altGr.Step(GlfwKey.RightAlt, GlfwKeyAction.Press, GlfwModifier.Control | GlfwModifier.Alt, controlKeyDown: false);
            Assert.Equal(AltGrStep.ControlRepeats, altGr.Step(GlfwKey.LeftControl, GlfwKeyAction.Press, GlfwModifier.Control | GlfwModifier.Alt, controlKeyDown: true));
            Assert.False(altGr.Held);
            // Left Ctrl's release is GLFW's own from then on.
            Assert.Equal(AltGrStep.None, altGr.Step(GlfwKey.RightAlt, GlfwKeyAction.Release, GlfwModifier.Control, controlKeyDown: true));
        }
    }
}
