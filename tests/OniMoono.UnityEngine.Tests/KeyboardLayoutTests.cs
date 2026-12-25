using OniMoono.Desktop;
using OniMoono.Desktop.Gl;
using UnityEngine;
using Xunit;
using static OniMoono.Desktop.Glfw;

namespace OniMoono.Tests
{
    public class KeyboardLayoutTests
    {
        const int Dead = -1;

        // The original Linux player on an Xvfb with `setxkbmap fr` (KeyboardLayout's table,
        // tests/e2e/keyboard-layout.yaml): each key's first two levels in the fr layout, and the
        // KeyCode it reported.
        [Theory]
        [InlineData(Dead, '~', KeyCode.None)]                 // ² ~
        [InlineData((uint)'&', (uint)'1', KeyCode.Alpha1)]
        [InlineData(Dead, '2', KeyCode.Alpha2)]               // é 2
        [InlineData((uint)'"', (uint)'3', KeyCode.Alpha3)]
        [InlineData('\'', '4', KeyCode.Alpha4)]
        [InlineData((uint)'(', (uint)'5', KeyCode.Alpha5)]
        [InlineData((uint)'-', (uint)'6', KeyCode.Alpha6)]
        [InlineData(Dead, '7', KeyCode.Alpha7)]               // è 7
        [InlineData((uint)'_', (uint)'8', KeyCode.Alpha8)]
        [InlineData(Dead, '9', KeyCode.Alpha9)]               // ç 9
        [InlineData(Dead, '0', KeyCode.Alpha0)]               // à 0
        [InlineData(')', Dead, KeyCode.RightParen)]           // ) °
        [InlineData((uint)'=', (uint)'+', KeyCode.Equals)]
        [InlineData((uint)'a', (uint)'A', KeyCode.A)]
        [InlineData((uint)'z', (uint)'Z', KeyCode.Z)]
        [InlineData(Dead, Dead, KeyCode.None)]                // dead ^, dead ¨
        [InlineData('$', Dead, KeyCode.Dollar)]               // $ £
        [InlineData((uint)'q', (uint)'Q', KeyCode.Q)]
        [InlineData((uint)'m', (uint)'M', KeyCode.M)]
        [InlineData(Dead, '%', KeyCode.None)]                 // ù %
        [InlineData('*', Dead, KeyCode.Asterisk)]             // * µ
        [InlineData((uint)'<', (uint)'>', KeyCode.Less)]
        [InlineData((uint)'w', (uint)'W', KeyCode.W)]
        [InlineData((uint)',', (uint)'?', KeyCode.Comma)]
        [InlineData((uint)';', (uint)'.', KeyCode.Semicolon)]
        [InlineData((uint)':', (uint)'/', KeyCode.Colon)]
        [InlineData('!', Dead, KeyCode.Exclaim)]              // ! §
        public void FrenchLayoutGivesTheOriginalsKeyCodes(int level1, int level2, KeyCode expected)
            => Assert.Equal(expected, KeyboardLayout.FromCharacters(level1, level2));

        // On a US layout the mapping gives what the positional table gave before.
        [Theory]
        [InlineData((int)GlfwKey.GraveAccent, '`', '~')]
        [InlineData((int)GlfwKey.Number1, '1', '!')]
        [InlineData((int)GlfwKey.Number0, '0', ')')]
        [InlineData((int)GlfwKey.Minus, '-', '_')]
        [InlineData((int)GlfwKey.Equal, '=', '+')]
        [InlineData((int)GlfwKey.Q, 'q', 'Q')]
        [InlineData((int)GlfwKey.LeftBracket, '[', '{')]
        [InlineData((int)GlfwKey.RightBracket, ']', '}')]
        [InlineData((int)GlfwKey.Backslash, '\\', '|')]
        [InlineData((int)GlfwKey.Semicolon, ';', ':')]
        [InlineData((int)GlfwKey.Apostrophe, '\'', '"')]
        [InlineData((int)GlfwKey.Comma, ',', '<')]
        [InlineData((int)GlfwKey.Period, '.', '>')]
        [InlineData((int)GlfwKey.Slash, '/', '?')]
        [InlineData((int)GlfwKey.M, 'm', 'M')]
        public void UsLayoutKeepsThePositions(int key, int level1, int level2)
            => Assert.Equal(KeyMap.ToUnity((GlfwKey)key), KeyboardLayout.FromCharacters(level1, level2));

        // Cmd is the Command key on a Mac (KeyCode 310, LeftCommand = LeftApple = LeftMeta, as
        // Unity's Mac player reports it); GLFW's Super keys elsewhere are the Windows keys (311).
        [Theory]
        [InlineData((int)GlfwKey.LeftSuper, true, KeyCode.LeftCommand)]
        [InlineData((int)GlfwKey.RightSuper, true, KeyCode.RightCommand)]
        [InlineData((int)GlfwKey.LeftSuper, false, KeyCode.LeftWindows)]
        [InlineData((int)GlfwKey.RightSuper, false, KeyCode.RightWindows)]
        [InlineData((int)GlfwKey.LeftControl, true, KeyCode.LeftControl)]
        [InlineData((int)GlfwKey.LeftAlt, true, KeyCode.LeftAlt)]
        [InlineData((int)GlfwKey.RightAlt, true, KeyCode.RightAlt)]
        public void SuperKeysAreCommandKeysOnAMac(int key, bool mac, KeyCode expected)
            => Assert.Equal(expected, KeyMap.ToUnity((GlfwKey)key, mac));

        [Theory]
        [InlineData(0x69, KeyCode.F13)]      // kVK_F13, which GLFW reports as Print Screen
        [InlineData(0x6B, KeyCode.F14)]
        [InlineData(0x71, KeyCode.F15)]
        [InlineData(0x7A, KeyCode.None)]     // kVK_F1: GLFW's own F1
        [InlineData(0x00, KeyCode.None)]     // kVK_ANSI_A
        public void MacFunctionKeysByTheirVirtualKeys(int scancode, KeyCode expected)
            => Assert.Equal(expected, KeyMap.MacFunctionKey(scancode));

        [Theory]
        [InlineData(0x61ul, 'a')]            // XK_a
        [InlineData(0x26ul, '&')]            // XK_ampersand
        [InlineData(0xe9ul, -1)]             // XK_eacute: not ASCII
        [InlineData(0xfe52ul, -1)]           // XK_dead_circumflex
        [InlineData(0x1000031ul, '1')]       // a Unicode keysym
        [InlineData(0ul, -1)]                // NoSymbol
        public void KeysymsAsCharacters(ulong keysym, int expected)
            => Assert.Equal(expected, KeyboardLayout.KeysymCharacter(keysym));

        // Windows: the original's measured table, by virtual key (the French layout's for each
        // AZERTY key here).
        [Theory]
        [InlineData((uint)'A', KeyCode.A)]               // the key at the US Q position
        [InlineData((uint)'Q', KeyCode.Q)]               // the key at the US A position
        [InlineData((uint)'1', KeyCode.Alpha1)]          // types &
        [InlineData(0xDBu, KeyCode.LeftBracket)]         // VK_OEM_4: the ) key
        [InlineData(0xBAu, KeyCode.Semicolon)]           // VK_OEM_1: the $ key
        [InlineData(0xBEu, KeyCode.Period)]              // VK_OEM_PERIOD: the ; key
        [InlineData(0xDFu, KeyCode.BackQuote)]           // VK_OEM_8: the ! key
        [InlineData(0xC0u, KeyCode.BackQuote)]           // VK_OEM_3: the ù key
        [InlineData(0xDEu, KeyCode.Quote)]               // VK_OEM_7: the ² key
        [InlineData(0xDDu, KeyCode.RightBracket)]        // VK_OEM_6: the dead ^ key
        [InlineData(0xE2u, KeyCode.Backslash)]           // VK_OEM_102: the < key
        [InlineData(0xBDu, KeyCode.Minus)]
        [InlineData(0u, KeyCode.None)]
        public void WindowsVirtualKeys(uint vk, KeyCode expected)
            => Assert.Equal(expected, KeyboardLayout.FromVirtualKey(vk));

        [Fact]
        public void OnlyTheMainBlocksCharacterKeysFollowTheLayout()
        {
            Assert.True(KeyboardLayout.IsPrintable(GlfwKey.A));
            Assert.True(KeyboardLayout.IsPrintable(GlfwKey.World1));
            Assert.True(KeyboardLayout.IsPrintable(GlfwKey.Apostrophe));
            Assert.False(KeyboardLayout.IsPrintable(GlfwKey.Space));
            Assert.False(KeyboardLayout.IsPrintable(GlfwKey.Kp1));
            Assert.False(KeyboardLayout.IsPrintable(GlfwKey.Left));
            Assert.False(KeyboardLayout.IsPrintable(GlfwKey.F1));
        }

        // A key held while the layout changes goes up as the code it went down as.
        [Fact]
        public void AKeyGoesUpAsItWentDown()
        {
            var held = new KeyboardLayout.Held();
            Assert.Equal(KeyCode.Z, held.Of(GlfwKey.W, 25, GlfwAction.Press, KeyCode.Z));
            Assert.Equal(KeyCode.A, held.Of(GlfwKey.Q, 24, GlfwAction.Press, KeyCode.A));
            Assert.Equal(KeyCode.Z, held.Of(GlfwKey.W, 25, GlfwAction.Release, KeyCode.W));
            // The launcher's window lost the focus: the ups come without a scancode or a code.
            Assert.Equal(KeyCode.A, held.Of(GlfwKey.Q, 0, GlfwAction.Release));
            Assert.Equal(KeyCode.W, held.Of(GlfwKey.W, 25, GlfwAction.Press, KeyCode.W));
        }

        [Fact]
        public void KeysWithoutANameDifferByScancode()
        {
            var held = new KeyboardLayout.Held();
            held.Of(GlfwKey.Unknown, 97, GlfwAction.Press, KeyCode.F13);
            held.Of(GlfwKey.Unknown, 98, GlfwAction.Press, KeyCode.F14);
            Assert.Equal(KeyCode.F13, held.Of(GlfwKey.Unknown, 97, GlfwAction.Release, KeyCode.None));
            Assert.Equal(KeyCode.F14, held.Of(GlfwKey.Unknown, 98, GlfwAction.Release, KeyCode.None));
        }

        // The sandboxed game gets the launcher's KeyCode with the key.
        [Theory]
        [InlineData(KeyCode.Z, 0)]
        [InlineData(KeyCode.Mouse6, (int)(GlfwModifier.Shift | GlfwModifier.CapsLock))]
        [InlineData(KeyCode.None, (int)GlfwModifier.Control)]
        public void TheLauncherSendsAKeysCode(KeyCode code, int mods)
        {
            var bytes = new byte[RemoteInput.Size];
            RemoteInput.Key(GlfwKey.W, 25, GlfwAction.Press, (GlfwModifier)mods, code).Write(bytes);
            var got = RemoteInput.Read(bytes);
            Assert.Equal((RemoteKind.Key, (int)GlfwKey.W, 25, (int)GlfwAction.Press), (got.Kind, got.A, got.B, got.C));
            Assert.Equal(code, got.KeyCode);
            Assert.Equal(mods, got.Modifiers);
        }

        [Fact]
        public void AnEventWithoutACodeSaysSo()
            => Assert.Null(new RemoteInput { Kind = RemoteKind.Key, A = (int)GlfwKey.W, D = (int)GlfwModifier.Shift }.KeyCode);
    }
}
