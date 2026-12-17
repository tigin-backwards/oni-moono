using System.Linq;
using OniMoono.Desktop;
using OniMoono.Engine.Assets;
using OniMoono.Engine.Platform;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    // The legacy input state latches the platform's key events once a frame. Several edges of one
    // key can arrive between two frames (fast double-clicks at a low frame rate); they apply in
    // the order they happened.
    public class InputStateTests
    {
        // The feed queues IMGUI events, which only the main thread may do: an earlier test's
        // main thread is another pool thread once xunit moves this class to a new one.
        public InputStateTests() => OniMoono.Engine.Threads.SetMainThread();

        [Fact]
        public void ReleaseThenPressInOneFrameLeavesTheKeyHeld()
        {
            var input = new InputState();
            input.KeyPressed(KeyCode.Mouse0);
            input.BeginFrame(0.05f);
            Assert.True(input.KeyDown(KeyCode.Mouse0));

            input.KeyReleased(KeyCode.Mouse0);
            input.KeyPressed(KeyCode.Mouse0);
            input.BeginFrame(0.05f);
            Assert.True(input.KeyUp(KeyCode.Mouse0));
            Assert.True(input.KeyDown(KeyCode.Mouse0));
            Assert.True(input.Key(KeyCode.Mouse0));

            input.KeyReleased(KeyCode.Mouse0);
            input.BeginFrame(0.05f);
            Assert.True(input.KeyUp(KeyCode.Mouse0));
            Assert.False(input.Key(KeyCode.Mouse0));
        }

        [Fact]
        public void PressReleasePressInOneFrameEndsHeld()
        {
            var input = new InputState();
            input.KeyPressed(KeyCode.A);
            input.KeyReleased(KeyCode.A);
            input.KeyPressed(KeyCode.A);
            input.BeginFrame(0.05f);
            Assert.True(input.KeyDown(KeyCode.A));
            Assert.True(input.KeyUp(KeyCode.A));
            Assert.True(input.Key(KeyCode.A));
        }

        [Fact]
        public void PressAndReleaseInOneFrameReportsBothEdges()
        {
            var input = new InputState();
            input.KeyPressed(KeyCode.Space);
            input.KeyReleased(KeyCode.Space);
            input.BeginFrame(0.05f);
            Assert.True(input.KeyDown(KeyCode.Space));
            Assert.True(input.KeyUp(KeyCode.Space));
            Assert.False(input.Key(KeyCode.Space));

            input.BeginFrame(0.05f);
            Assert.False(input.KeyDown(KeyCode.Space));
            Assert.False(input.KeyUp(KeyCode.Space));
        }

        [Fact]
        public void EdgesHoldForOneFrameOnly()
        {
            var input = new InputState();
            input.KeyPressed(KeyCode.B);
            input.BeginFrame(0.05f);
            input.BeginFrame(0.05f);
            Assert.False(input.KeyDown(KeyCode.B));
            Assert.True(input.Key(KeyCode.B));
        }
        // ONI's "Mouse ScrollWheel" axis (sensitivity 0.1). Unity's X11 and Windows players report
        // a wheel notch as a mouseScrollDelta of one; the game zooms once a frame the axis is not
        // zero, so the notches of one frame zoom once in both players.
        static readonly ProjectSettings.InputAxis ScrollWheelAxis =
            new("Mouse ScrollWheel", "", "", "", "", 0f, 0f, 0.1f, false, false, 1, 2, 0);

        [Fact]
        public void WheelNotchesAddUpWithinAFrameAndHoldForThatFrame()
        {
            var input = new InputState();
            input.InstallAxes(new[] { ScrollWheelAxis });
            input.Scrolled(new Vector2(0f, -1f));
            input.BeginFrame(0.05f);
            Assert.Equal(new Vector2(0f, -1f), input.ScrollDelta);
            Assert.Equal(-0.1f, input.GetAxis("Mouse ScrollWheel"));

            input.Scrolled(new Vector2(0f, -1f));
            input.Scrolled(new Vector2(0f, -1f));
            input.BeginFrame(0.05f);
            Assert.Equal(new Vector2(0f, -2f), input.ScrollDelta);
            Assert.Equal(-0.2f, input.GetAxis("Mouse ScrollWheel"), 6);

            input.BeginFrame(0.05f);
            Assert.Equal(Vector2.zero, input.ScrollDelta);
            Assert.Equal(0f, input.GetAxis("Mouse ScrollWheel"));
        }

        // Input.inputString: what was typed since the previous frame, in order, latched at the
        // frame's start and "" on the next frame without typing (measured on Unity's Linux player,
        // UnityProbe apigaps "text").
        [Fact]
        public void InputStringHoldsOneFramesTypingThenEmpties()
        {
            var input = new InputState();
            Assert.Equal("", input.InputString);
            input.Typed('a');
            input.Typed('\u00e4');
            Assert.Equal("", input.InputString);
            input.BeginFrame(0.05f);
            Assert.Equal("a\u00e4", input.InputString);
            Assert.Same(input.InputString, input.InputString);
            input.Typed('b');
            Assert.Equal("a\u00e4", input.InputString);
            input.BeginFrame(0.05f);
            Assert.Equal("b", input.InputString);
            input.BeginFrame(0.05f);
            Assert.Equal("", input.InputString);
        }

        // The keys that type no character of their own: Backspace '\b', Return '\r', Tab '\t';
        // Keypad Enter, Escape, Delete, arrows and function keys nothing. Text arrives as code
        // points (an astral one as two units).
        [Fact]
        public void TheFeedTypesBackspaceReturnAndTabIntoInputString()
        {
            var input = new InputState();
            var feed = new InputStateFeed(input);
            feed.Text('1', 0);
            foreach (var k in new[] { KeyCode.Backspace, KeyCode.Return, KeyCode.KeypadEnter, KeyCode.Tab, KeyCode.Escape, KeyCode.Delete, KeyCode.LeftArrow, KeyCode.F2, KeyCode.LeftControl })
            {
                feed.KeyDown(k, 0, repeat: false, Vector2.zero);
                feed.KeyUp(k, 0, Vector2.zero);
            }
            feed.Text(0x1F914, 0);
            OniMoono.Engine.IMGUI.InputEvents.Reset();
            input.BeginFrame(0.05f);
            Assert.Equal("1\b\r\t\U0001F914", input.InputString);
            input.BeginFrame(0.05f);
            Assert.Equal("", input.InputString);
        }

        // A key an input method took (macOS) types nothing.
        [Fact]
        public void AKeyAnInputMethodTookTypesNothing()
        {
            var input = new InputState();
            var feed = new InputStateFeed(input);
            feed.KeyDown(KeyCode.Return, 0, repeat: false, Vector2.zero, events: false);
            OniMoono.Engine.IMGUI.InputEvents.Reset();
            input.BeginFrame(0.05f);
            Assert.Equal("", input.InputString);
            Assert.True(input.KeyDown(KeyCode.Return));
        }

        // Typed characters keep their whole code point: one above U+FFFF is two UTF-16 units, and
        // a value that is no character's types nothing.
        [Fact]
        public void TypedCodePointsBecomeTheirUtf16Units()
        {
            Assert.Equal("a", InputStateFeed.TextOf('a'));
            Assert.Equal("\U0001F914", InputStateFeed.TextOf(0x1F914));
            Assert.Equal("\U0001D800", InputStateFeed.TextOf(0x1D800));
            Assert.Equal("", InputStateFeed.TextOf(0xD83E));
            Assert.Equal("", InputStateFeed.TextOf(0xDD14));
            Assert.Equal("", InputStateFeed.TextOf(0x110000));
        }

        // Windows' double clicks: within the time-out and the rectangle centered on the first click
        // (the defaults: 500 ms, 4x4 pixels).
        [Fact]
        public void AWindowsDoubleClickIsWithinTheSystemsTimeAndRectangle()
        {
            Assert.True(InputStateFeed.IsWithin(0.5f, new Vector2(2f, -2f), 0.5f, 4, 4));
            Assert.False(InputStateFeed.IsWithin(0.501f, Vector2.zero, 0.5f, 4, 4));
            Assert.False(InputStateFeed.IsWithin(0.1f, new Vector2(3f, 0f), 0.5f, 4, 4));
            Assert.True(InputStateFeed.IsWithin(0.1f, new Vector2(0f, 9f), 0.5f, 4, 20));
        }

        // IMGUI's ScrollWheel event: down for wheel-down, one per notch on Linux and three on
        // Windows, as the original players report it (Linux: tests/e2e/scroll-zoom.yaml; Windows:
        // real WHEEL_DELTA notches in the U59 player, delta 3 and 60 px a notch in a scroll view).
        [Fact]
        public void WheelEventDeltaIsOneANotchOnLinuxAndThreeOnWindows()
        {
            Assert.Equal(new Vector2(0f, 1f), InputStateFeed.WheelEventDelta(new Vector2(0f, -1f), windows: false));
            Assert.Equal(new Vector2(0f, -2f), InputStateFeed.WheelEventDelta(new Vector2(0f, 2f), windows: false));
            Assert.Equal(new Vector2(-1f, 0f), InputStateFeed.WheelEventDelta(new Vector2(1f, 0f), windows: false));
            Assert.Equal(new Vector2(0f, 3f), InputStateFeed.WheelEventDelta(new Vector2(0f, -1f), windows: true));
            Assert.Equal(new Vector2(0f, -6f), InputStateFeed.WheelEventDelta(new Vector2(0f, 2f), windows: true));
        }

        // X11's side buttons as Unity's X11 player numbers them (U60 QA spec I1, measured with
        // XTEST buttons 8 to 10 and a sent button 11): GLFW's 3 to 6 are Unity's 3, 4, 6 and 7.
        [Fact]
        public void SideButtonsAreNumberedAsUnitysX11Player()
        {
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 6, 7, -1 }, new[] { 0, 1, 2, 3, 4, 5, 6, 7 }.Select(InputStateFeed.UnityButton).ToArray());
        }
    }
}
