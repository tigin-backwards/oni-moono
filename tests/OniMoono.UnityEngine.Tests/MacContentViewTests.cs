using Brutal.GlfwApi;
using OniMoono.Desktop;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// What ours does on macOS where GLFW's Cocoa backend differs from Klei's Mac player:
    /// precise scrolls at Unity's scale, and keys typed from the keyboard layout.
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
        public void ModifiersAsUCKeyTranslateTakesThem()
        {
            // Carbon's cmdKey, shiftKey, alphaLock, optionKey and controlKey, shifted right by 8.
            Assert.Equal(0u, MacKeyboardLayout.ModifierState(0));
            Assert.Equal(0x02u, MacKeyboardLayout.ModifierState(MacKeyboardLayout.Shift));
            Assert.Equal(0x08u, MacKeyboardLayout.ModifierState(MacKeyboardLayout.Option));
            Assert.Equal(0x0Au, MacKeyboardLayout.ModifierState(MacKeyboardLayout.Shift | MacKeyboardLayout.Option));
            Assert.Equal(0x04u, MacKeyboardLayout.ModifierState(MacKeyboardLayout.CapsLock));
            Assert.Equal(0x01u, MacKeyboardLayout.ModifierState(MacKeyboardLayout.Command));
            Assert.Equal(0x10u, MacKeyboardLayout.ModifierState(MacKeyboardLayout.Control));
            // Device-dependent bits (left or right) and the function key's flag are not modifiers.
            Assert.Equal(0x02u, MacKeyboardLayout.ModifierState(MacKeyboardLayout.Shift | 0x2 | 0x800000));
        }
    }
}
