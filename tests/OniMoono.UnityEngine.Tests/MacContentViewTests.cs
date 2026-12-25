using OniMoono.Desktop;
using UnityEngine;
using Xunit;
using static OniMoono.Desktop.Glfw;

namespace OniMoono.Tests
{
    /// What ours does on macOS where GLFW's Cocoa backend differs from Klei's Mac player:
    /// precise scrolls at Unity's scale, key codes from the ASCII-capable layout, and the input
    /// method's editing keys and candidate window.
    public class MacContentViewTests
    {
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
        public void KeysAreNamedByTheAsciiLayout()
        {
            // Korean 2-Set's own layout names the G key ㅎ, which is no key code; the original
            // reports G, the ASCII-capable layout's name, which ours now reads.
            Assert.Equal(KeyCode.None, KeyboardLayout.FromName(GlfwKey.G, "ㅎ"));
            Assert.Equal(KeyCode.G, KeyboardLayout.FromName(GlfwKey.G, "g"));
            Assert.Equal(KeyCode.Alpha1, KeyboardLayout.FromName(GlfwKey.Number1, "&"));
        }

        [Fact]
        public void EditingKeysWaitForTheInputMethod()
        {
            // Return, Tab, Backspace, Escape, Forward Delete, Home, End, Page Up and Down, the
            // arrows and the keypad's Enter: what a composing input method takes for itself.
            foreach (ushort key in new ushort[] { 0x24, 0x30, 0x33, 0x35, 0x75, 0x73, 0x77, 0x74, 0x79, 0x7B, 0x7C, 0x7D, 0x7E, 0x4C })
                Assert.True(MacContentView.EditingKey(key), $"key 0x{key:X2}");
            // Letters, digits, Space and the function keys always report their key events.
            foreach (ushort key in new ushort[] { 0x00, 0x05, 0x12, 0x31, 0x7A })
                Assert.False(MacContentView.EditingKey(key), $"key 0x{key:X2}");
        }

        [Fact]
        public void TheCandidateWindowGoesToTheCaret()
        {
            // Input.compositionCursorPos is the caret's bottom left in rendered pixels from the
            // top; the view's points are from its bottom. A 1440x900 game in a 1440x900 view:
            // the caret 281 pixels down is 619 points up.
            Assert.Equal((1149.0, 619.0), MacContentView.CaretInView((1149, 281), (1440, 900), (1440.0, 900.0)));
            // Rendered at 2880x1800 on a Retina display's 1440x900 points.
            Assert.Equal((574.5, 759.5), MacContentView.CaretInView((1149, 281), (2880, 1800), (1440.0, 900.0)));
            // Unity's unset 1.2e29 (clamped to a pixel) stays inside the view.
            Assert.Equal((1440.0, 0.0), MacContentView.CaretInView((32767, 32767), (1440, 900), (1440.0, 900.0)));
            Assert.Equal((0.0, 900.0), MacContentView.CaretInView((5, 5), (0, 0), (1440.0, 900.0)));
        }

        [Fact]
        public void ModifierKeysHaveNoKeyEventsOnTheMac()
        {
            // Klei's Mac player: key downs for Shift, Control, Option and Command, no IMGUI
            // KeyDown event; letters and the other keys keep theirs. Other platforms send them.
            foreach (var k in new[] { KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftAlt, KeyCode.RightAlt, KeyCode.LeftCommand, KeyCode.RightCommand, KeyCode.CapsLock, KeyCode.AltGr })
            {
                Assert.False(KeyMap.HasKeyEvents(k, mac: true), k.ToString());
                Assert.True(KeyMap.HasKeyEvents(k, mac: false), k.ToString());
            }
            foreach (var k in new[] { KeyCode.A, KeyCode.Space, KeyCode.Return, KeyCode.Escape, KeyCode.F1, KeyCode.Keypad1, KeyCode.Numlock, KeyCode.ScrollLock })
                Assert.True(KeyMap.HasKeyEvents(k, mac: true), k.ToString());
            // Caps Lock has no key down there at all.
            Assert.False(KeyMap.Reported(KeyCode.CapsLock, mac: true));
            Assert.True(KeyMap.Reported(KeyCode.CapsLock, mac: false));
            Assert.True(KeyMap.Reported(KeyCode.LeftShift, mac: true));
        }
    }
}
