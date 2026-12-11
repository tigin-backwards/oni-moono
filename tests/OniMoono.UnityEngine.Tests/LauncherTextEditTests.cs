#nullable enable
using OniMoono.Host.Launcher;
using Xunit;
using static OniMoono.Host.Launcher.TextEdit;

namespace OniMoono.Tests
{
    /// The launcher's text fields' editing (TextEdit): undo steps, words, the keys per system,
    /// clicks' selections and an input method's composition.
    public class LauncherTextEditTests
    {
        string clip = "";

        TextEdit.Result Press(TextEdit e, uint key, ushort mod = 0, bool mac = false) => e.Key(key, mod, mac, () => clip, s => clip = s);

        static TextEdit Typed(string s)
        {
            var e = new TextEdit();
            foreach (char c in s) e.Type(c.ToString());
            return e;
        }

        [Fact]
        public void TypingIsUndoneAWordAtATime()
        {
            var e = Typed("hello big world");
            Assert.True(e.Undo());
            Assert.Equal("hello big ", e.Text);
            Assert.Equal(10, e.Caret);
            e.Undo();
            Assert.Equal("hello ", e.Text);
            e.Undo();
            Assert.Equal("", e.Text);
            Assert.False(e.Undo());
            Assert.True(e.Redo());
            Assert.Equal("hello ", e.Text);
            e.Redo();
            e.Redo();
            Assert.Equal("hello big world", e.Text);
            Assert.False(e.Redo());
        }

        [Fact]
        public void AMoveEndsTheTypingStep()
        {
            var e = Typed("abc");
            e.Move(Unit.Char, false, false);
            e.Type("x");
            Assert.Equal("abxc", e.Text);
            e.Undo();
            Assert.Equal("abc", e.Text);
            Assert.Equal(2, e.Caret);
        }

        [Fact]
        public void PasteCutAndDeletesAreOneStepEach()
        {
            var e = Typed("one");
            e.Paste(" two");
            e.Paste(" three");
            Assert.Equal("one two three", e.Text);
            e.Undo();
            Assert.Equal("one two", e.Text);
            // A run of Backspace presses is one step.
            e.DeleteBack(Unit.Char);
            e.DeleteBack(Unit.Char);
            Assert.Equal("one t", e.Text);
            e.Undo();
            Assert.Equal("one two", e.Text);
            // Cut: one step, the selection back with it.
            e.Select(4, 7);
            Press(e, KeyX, ModCtrl);
            Assert.Equal("two", clip);
            Assert.Equal("one ", e.Text);
            e.Undo();
            Assert.Equal("one two", e.Text);
            Assert.Equal((4, 7), (e.Anchor, e.Caret));
            // A word deleted: one step.
            e.Select(7, 7);
            Press(e, KeyBackspace, ModCtrl);
            Assert.Equal("one ", e.Text);
            e.Undo();
            Assert.Equal("one two", e.Text);
        }

        [Fact]
        public void ANewEditDropsRedo()
        {
            var e = Typed("ab");
            e.Undo();
            e.Type("c");
            Assert.False(e.Redo());
            Assert.Equal("c", e.Text);
        }

        [Fact]
        public void TextSetFromOutsideClearsTheHistory()
        {
            var e = Typed("abc");
            e.Reset("");
            Assert.False(e.CanUndo);
            Assert.Equal(0, e.Caret);
            // Escape's clear is the field's own: undone.
            e = Typed("abc");
            Assert.Equal(TextEdit.Result.Handled, Press(e, KeyEscape));
            Assert.Equal("", e.Text);
            Assert.Equal(TextEdit.Result.Leave, Press(e, KeyEscape));
            e.Undo();
            Assert.Equal("abc", e.Text);
        }

        [Fact]
        public void TypingAndPastingReplaceTheSelection()
        {
            var e = new TextEdit("hello world");
            e.Select(0, 5);
            e.Type("J");
            Assert.Equal("J world", e.Text);
            e.SelectAll();
            clip = "line one\r\nline two\n";
            Press(e, KeyV, ModCtrl);
            Assert.Equal("line one line two", e.Text);
        }

        [Fact]
        public void WordsStopAtSpacesAndPunctuation()
        {
            const string t = "https://github.com/foo bar";
            Assert.Equal(19, WordLeft(t, 22));
            Assert.Equal(18, WordLeft(t, 19));
            Assert.Equal(26, WordRight(t, 22));
            Assert.Equal(5, WordRight(t, 0));
            Assert.Equal((19, 22), WordAt(t, 20));
            Assert.Equal((23, 26), WordAt(t, 26));
            Assert.Equal((0, 0), WordAt("", 0));
        }

        [Fact]
        public void WordKeysMoveSelectAndDelete()
        {
            var e = new TextEdit("alpha beta gamma");
            Press(e, KeyLeft, ModCtrl);
            Assert.Equal(11, e.Caret);
            Press(e, KeyLeft, ModCtrl | ModShift);
            Assert.Equal((11, 6), (e.Anchor, e.Caret));
            Press(e, KeyHome, ModShift);
            Assert.Equal((11, 0), (e.Anchor, e.Caret));
            Press(e, KeyEnd, ModShift);
            Assert.Equal((11, 16), (e.Anchor, e.Caret));
            // Left without Shift over a selection: to its start.
            Press(e, KeyLeft);
            Assert.Equal((11, 11), (e.Anchor, e.Caret));
            Press(e, KeyDelete, ModCtrl);
            Assert.Equal("alpha beta ", e.Text);
            Press(e, KeyBackspace, ModCtrl);
            Assert.Equal("alpha ", e.Text);
        }

        [Fact]
        public void MacUsesCmdAndOption()
        {
            var e = new TextEdit("alpha beta gamma");
            // Ctrl+A on macOS: the line's start, not select all.
            Press(e, KeyA, ModCtrl, mac: true);
            Assert.Equal((0, 0), (e.Anchor, e.Caret));
            Press(e, KeyE, ModCtrl, mac: true);
            Assert.Equal(16, e.Caret);
            Press(e, KeyLeft, ModAlt, mac: true);
            Assert.Equal(11, e.Caret);
            Press(e, KeyLeft, ModGui | ModShift, mac: true);
            Assert.Equal((11, 0), (e.Anchor, e.Caret));
            Press(e, KeyA, ModGui, mac: true);
            Assert.Equal((0, 16), (e.Anchor, e.Caret));
            Press(e, KeyRight, ModGui, mac: true);
            Press(e, KeyBackspace, ModAlt, mac: true);
            Assert.Equal("alpha beta ", e.Text);
            Press(e, KeyBackspace, ModGui, mac: true);
            Assert.Equal("", e.Text);
            Press(e, KeyZ, ModGui, mac: true);
            Assert.Equal("alpha beta ", e.Text);
            Press(e, KeyZ, ModGui | ModShift, mac: true);
            Assert.Equal("", e.Text);
            // Ctrl+Z is no command on macOS, nor Ctrl+Y redo.
            Press(e, KeyZ, ModCtrl, mac: true);
            Assert.Equal("", e.Text);
        }

        [Fact]
        public void RedoKeysAndAltGr()
        {
            var e = Typed("ab");
            Press(e, KeyZ, ModCtrl);
            Assert.Equal("", e.Text);
            Press(e, KeyY, ModCtrl);
            Assert.Equal("ab", e.Text);
            Press(e, KeyZ, ModCtrl);
            Press(e, KeyZ, ModCtrl | ModShift);
            Assert.Equal("ab", e.Text);
            // AltGr (Ctrl+Alt on Windows) types characters: no select all.
            Press(e, KeyA, ModCtrl | ModAlt);
            Assert.False(e.HasSelection);
            // Shift+Delete cuts, Shift+Insert pastes, Ctrl+Insert copies.
            e.SelectAll();
            Press(e, KeyInsert, ModCtrl);
            Assert.Equal("ab", clip);
            Press(e, KeyDelete, ModShift);
            Assert.Equal("", e.Text);
            Press(e, KeyInsert, ModShift);
            Assert.Equal("ab", e.Text);
            Assert.Equal(TextEdit.Result.Submit, Press(e, KeyReturn));
        }

        [Fact]
        public void ClicksPlaceExtendAndSelect()
        {
            var e = new TextEdit("one two three");
            e.ClickAt(5, extend: false);
            Assert.Equal((5, 5), (e.Anchor, e.Caret));
            e.ClickAt(11, extend: true);
            Assert.Equal((5, 11), (e.Anchor, e.Caret));
            e.SelectWordAt(9);
            Assert.Equal((8, 13), (e.Anchor, e.Caret));
            e.SelectAll();
            Assert.Equal("one two three", e.Selected);
        }

        [Fact]
        public void ClustersAreKeptWhole()
        {
            // An emoji (a surrogate pair) and an e with a combining accent: one step each.
            var e = new TextEdit("a😀éb");
            Press(e, KeyLeft);
            Assert.Equal(5, e.Caret);
            Press(e, KeyLeft);
            Assert.Equal(3, e.Caret);
            Press(e, KeyBackspace);
            Assert.Equal("aéb", e.Text);
            Assert.Equal(1, Snap("a😀b", 2));
        }

        [Fact]
        public void ACompositionShowsInPlaceOfTheSelection()
        {
            var e = new TextEdit("ab cd");
            e.Select(3, 5);
            var (shown, start, caret) = e.Composed("にほ", 1);
            Assert.Equal(("ab にほ", 3, 4), (shown, start, caret));
            Assert.Equal(("ab cd", 5, 5), e.Composed("", 0));
            // Its commit is typing over the selection.
            e.Type("日本");
            Assert.Equal("ab 日本", e.Text);
            e.Undo();
            Assert.Equal("ab cd", e.Text);
        }
    }
}
