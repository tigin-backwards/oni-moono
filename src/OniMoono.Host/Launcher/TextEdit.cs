#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace OniMoono.Host.Launcher
{
    /// A one-line text field's editing (Ui.Field draws it): its text, the caret and the selection
    /// (anchor to caret, UTF-16 offsets on grapheme clusters' edges), the keys as each system's
    /// text boxes take them, and its undo history. Typing is undone a word at a time (a word and
    /// the spaces after it); a paste, a cut, a word or line deleted, a selection deleted and a
    /// cleared field are a step each; a run of Backspace (or Delete) presses is one. The caret
    /// and selection come back with each step. Text set from outside (Reset) drops the history.
    internal sealed class TextEdit
    {
        // SDL3's keycodes and modifiers (Sdl.cs has them too; this file stands alone for the tests).
        public const uint KeyReturn = 0xd, KeyEscape = 0x1b, KeyBackspace = 0x8, KeyDelete = 0x7f, KeyLeft = 0x40000050, KeyRight = 0x4000004f,
            KeyHome = 0x4000004a, KeyEnd = 0x4000004d, KeyInsert = 0x40000049, KeyKpEnter = 0x40000058,
            KeyA = 0x61, KeyC = 0x63, KeyE = 0x65, KeyV = 0x76, KeyX = 0x78, KeyY = 0x79, KeyZ = 0x7a;
        public const ushort ModShift = 0x3, ModCtrl = 0xc0, ModAlt = 0x300, ModGui = 0xc00;

        public string Text { get; private set; }
        public int Caret, Anchor;
        public bool HasSelection => Caret != Anchor;
        public int SelStart => Math.Min(Caret, Anchor);
        public int SelEnd => Math.Max(Caret, Anchor);
        public string Selected => Text[SelStart..SelEnd];

        readonly record struct State(string Text, int Caret, int Anchor);
        readonly List<State> undo = new(), redo = new();
        const int MaxSteps = 200;

        /// The edit a keystroke may join: typing, Backspace or Delete, where the last one left
        /// the caret (runEnd). Anything else (a move, a click, a paste) ends the run.
        enum Run { None, Typing, Backspace, Delete }
        Run run;
        int runEnd;

        public TextEdit(string text = "")
        {
            Text = text;
            Caret = Anchor = text.Length;
        }

        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;

        /// The text set from outside (the field's owner cleared or replaced it): the history goes,
        /// the caret and selection stay where they still fit.
        public void Reset(string text)
        {
            Text = text;
            Clamp();
            undo.Clear();
            redo.Clear();
            run = Run.None;
        }

        void Clamp()
        {
            Caret = Math.Clamp(Caret, 0, Text.Length);
            Anchor = Math.Clamp(Anchor, 0, Text.Length);
        }

        /// The state before an edit, kept for Undo (a new edit drops what Redo had).
        void Step(Run kind)
        {
            undo.Add(new State(Text, Caret, Anchor));
            if (undo.Count > MaxSteps) undo.RemoveAt(0);
            redo.Clear();
            run = kind;
        }

        void ReplaceSelection(string s)
        {
            int from = SelStart;
            Text = Text.Remove(from, SelEnd - from).Insert(from, s);
            Caret = Anchor = from + s.Length;
        }

        /// One line of pasted text: a trailing line break dropped, the others a space each.
        public static string OneLine(string s) => s.TrimEnd('\r', '\n').Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');

        /// Typed text (a key's character, an input method's commit) over the selection.
        public void Type(string s)
        {
            s = OneLine(s);
            if (s.Length == 0) return;
            // A new step unless it carries on the typing where it left off, and not a new word
            // (a non-space after a space).
            bool newWord = Caret > 0 && char.IsWhiteSpace(Text[Caret - 1]) && !char.IsWhiteSpace(s[0]);
            if (run != Run.Typing || HasSelection || Caret != runEnd || newWord) Step(Run.Typing);
            ReplaceSelection(s);
            runEnd = Caret;
        }

        /// Pasted (or a screen reader's replacement) text over the selection: one step.
        public void Paste(string s)
        {
            s = OneLine(s);
            if (s.Length == 0 && !HasSelection) return;
            Step(Run.None);
            ReplaceSelection(s);
        }

        /// The whole text replaced from inside (Escape's clear, a screen reader's value): one step.
        public void SetText(string s)
        {
            if (s == Text) return;
            Step(Run.None);
            Text = s;
            Caret = Anchor = s.Length;
        }

        public enum Unit { Char, Word, Line }

        /// Backspace: the selection, else the cluster, word or line start before the caret.
        public void DeleteBack(Unit unit)
        {
            if (HasSelection) { Step(Run.None); ReplaceSelection(""); return; }
            if (Caret == 0) return;
            int from = unit switch { Unit.Char => PrevCluster(Text, Caret), Unit.Word => WordLeft(Text, Caret), _ => 0 };
            if (unit != Unit.Char) Step(Run.None);
            else if (run != Run.Backspace || Caret != runEnd) Step(Run.Backspace);
            Text = Text.Remove(from, Caret - from);
            Caret = Anchor = runEnd = from;
        }

        /// Delete: the selection, else the cluster, word or line end after the caret.
        public void DeleteForward(Unit unit)
        {
            if (HasSelection) { Step(Run.None); ReplaceSelection(""); return; }
            if (Caret == Text.Length) return;
            int to = unit switch { Unit.Char => NextCluster(Text, Caret), Unit.Word => WordRight(Text, Caret), _ => Text.Length };
            if (unit != Unit.Char) Step(Run.None);
            else if (run != Run.Delete || Caret != runEnd) Step(Run.Delete);
            Text = Text.Remove(Caret, to - Caret);
            Anchor = runEnd = Caret;
        }

        /// The caret moved by a cluster, word or to the line's end; `extend` keeps the anchor (Shift).
        /// Left or Right without Shift over a selection goes to its edge.
        public void Move(Unit unit, bool forward, bool extend)
        {
            int to;
            if (unit == Unit.Char && !extend && HasSelection) to = forward ? SelEnd : SelStart;
            else to = unit switch
            {
                Unit.Char => forward ? NextCluster(Text, Caret) : PrevCluster(Text, Caret),
                Unit.Word => forward ? WordRight(Text, Caret) : WordLeft(Text, Caret),
                _ => forward ? Text.Length : 0,
            };
            Caret = to;
            if (!extend) Anchor = to;
            run = Run.None;
        }

        public void SelectAll()
        {
            Anchor = 0;
            Caret = Text.Length;
            run = Run.None;
        }

        /// A press at `at` (a click): the caret there, or with Shift the selection to there.
        public void ClickAt(int at, bool extend)
        {
            Caret = Snap(Text, at);
            if (!extend) Anchor = Caret;
            run = Run.None;
        }

        /// A double click: the word (or the run of spaces or punctuation) at `at`.
        public void SelectWordAt(int at)
        {
            (Anchor, Caret) = WordAt(Text, at);
            run = Run.None;
        }

        /// A drag after a double click on the word from `from` to `to`, now at `at`: whole words.
        public void DragWords(int from, int to, int at)
        {
            (Anchor, Caret) = Words(Text, from, to, at);
            run = Run.None;
        }

        /// The selection a drag by words makes: the word it began on, to the end of the one at
        /// `at` after it, or back to the start of the one before it.
        public static (int Anchor, int Caret) Words(string t, int from, int to, int at)
        {
            if (at >= from && at <= to) return (from, to);
            var (start, end) = WordAt(t, at);
            // (Past the last character before a word: not in it yet.)
            return at > to ? (from, start == at ? at : end) : (to, start);
        }

        /// A screen reader's (or the owner's) selection, clamped to the text.
        public void Select(int anchor, int caret)
        {
            (Anchor, Caret) = (Snap(Text, anchor), Snap(Text, caret));
            run = Run.None;
        }

        public bool Undo()
        {
            if (undo.Count == 0) return false;
            redo.Add(new State(Text, Caret, Anchor));
            Restore(undo[^1]);
            undo.RemoveAt(undo.Count - 1);
            return true;
        }

        public bool Redo()
        {
            if (redo.Count == 0) return false;
            undo.Add(new State(Text, Caret, Anchor));
            Restore(redo[^1]);
            redo.RemoveAt(redo.Count - 1);
            return true;
        }

        void Restore(State s)
        {
            (Text, Caret, Anchor) = (s.Text, s.Caret, s.Anchor);
            run = Run.None;
        }

        public enum Result { Ignored, Handled, Submit, Leave }

        /// A key on the focused field, as the system's text boxes take it. Windows and Linux: Ctrl
        /// for commands and word moves (Alt too), Ctrl+Y redo, Ctrl+Insert, Shift+Insert and
        /// Shift+Delete copy, paste and cut. macOS: Cmd for commands, Option for words, Cmd with
        /// the arrows, Backspace or Delete for the line, Cmd+Shift+Z redo, Ctrl+A and Ctrl+E the
        /// line's start and end. Ctrl+Alt (AltGr) types characters, so it is no command. Enter
        /// submits; Escape clears the text, or with none leaves the field.
        /// `keep`: Escape only leaves the field (one whose text is saved as it is typed).
        public Result Key(uint key, ushort mod, bool mac, Func<string?> clipboard, Action<string> copy, bool keep = false)
        {
            bool shift = (mod & ModShift) != 0, ctrl = (mod & ModCtrl) != 0, alt = (mod & ModAlt) != 0, gui = (mod & ModGui) != 0;
            bool command = mac ? gui && !ctrl : ctrl && !alt && !gui;
            bool word = mac ? alt && !gui : (ctrl || alt) && !gui;
            bool line = mac && gui;
            var unit = line ? Unit.Line : word ? Unit.Word : Unit.Char;
            switch (key)
            {
                case KeyBackspace: DeleteBack(unit); return Result.Handled;
                case KeyDelete when !mac && shift && !ctrl && !alt: Cut(copy); return Result.Handled;
                case KeyDelete: DeleteForward(unit); return Result.Handled;
                case KeyLeft: Move(unit, false, shift); return Result.Handled;
                case KeyRight: Move(unit, true, shift); return Result.Handled;
                case KeyHome: Move(Unit.Line, false, shift); return Result.Handled;
                case KeyEnd: Move(Unit.Line, true, shift); return Result.Handled;
                case KeyA when command: SelectAll(); return Result.Handled;
                case KeyA when mac && ctrl && !gui && !alt: Move(Unit.Line, false, shift); return Result.Handled;
                case KeyE when mac && ctrl && !gui && !alt: Move(Unit.Line, true, shift); return Result.Handled;
                case KeyC when command: if (HasSelection) copy(Selected); return Result.Handled;
                case KeyInsert when !mac && ctrl && !shift: if (HasSelection) copy(Selected); return Result.Handled;
                case KeyX when command: Cut(copy); return Result.Handled;
                case KeyV when command:
                case KeyInsert when !mac && shift && !ctrl:
                    if (clipboard() is { } paste) Paste(paste);
                    return Result.Handled;
                case KeyZ when command && shift: Redo(); return Result.Handled;
                case KeyZ when command: Undo(); return Result.Handled;
                case KeyY when command && !mac: Redo(); return Result.Handled;
                case KeyReturn or KeyKpEnter: return Result.Submit;
                case KeyEscape:
                    if (keep || Text.Length == 0) return Result.Leave;
                    SetText("");
                    return Result.Handled;
            }
            return Result.Ignored;
        }

        void Cut(Action<string> copy)
        {
            if (!HasSelection) return;
            copy(Selected);
            Step(Run.None);
            ReplaceSelection("");
        }

        /// What the field shows while an input method composes `composition` (its cursor
        /// `cursor` UTF-16 units in): the text with it in place of the selection, where it
        /// starts, and the caret.
        public (string Shown, int Start, int Caret) Composed(string composition, int cursor)
        {
            if (composition.Length == 0) return (Text, Caret, Caret);
            int from = SelStart;
            return (Text.Remove(from, SelEnd - from).Insert(from, composition), from, from + Math.Clamp(cursor, 0, composition.Length));
        }

        // ----- Clusters and words -----

        /// The cluster edge at or before `i`.
        public static int Snap(string t, int i)
        {
            i = Math.Clamp(i, 0, t.Length);
            if (i == t.Length || i == 0) return i;
            int at = 0;
            while (at < t.Length)
            {
                int next = at + StringInfo.GetNextTextElementLength(t, at);
                if (next > i) return at;
                at = next;
            }
            return t.Length;
        }

        public static int NextCluster(string t, int i) => i >= t.Length ? t.Length : i + Math.Max(1, StringInfo.GetNextTextElementLength(t, i));

        public static int PrevCluster(string t, int i)
        {
            if (i <= 0) return 0;
            int at = 0;
            while (true)
            {
                int next = at + Math.Max(1, StringInfo.GetNextTextElementLength(t, at));
                if (next >= i) return at;
                at = next;
            }
        }

        /// 0: a space; 1: a word's (letters, digits, _ and marks); 2: punctuation and symbols.
        static int Class(char c) => char.IsWhiteSpace(c) ? 0
            : char.IsLetterOrDigit(c) || c == '_' || char.IsSurrogate(c)
              || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark ? 1 : 2;

        /// The start of the word before `i` (spaces skipped first): a run of word characters, or of
        /// punctuation (so a link's parts are words).
        public static int WordLeft(string t, int i)
        {
            while (i > 0 && Class(t[i - 1]) == 0) i--;
            if (i > 0)
            {
                int c = Class(t[i - 1]);
                while (i > 0 && Class(t[i - 1]) == c) i--;
            }
            return i;
        }

        /// The end of the word after `i` (spaces skipped first).
        public static int WordRight(string t, int i)
        {
            while (i < t.Length && Class(t[i]) == 0) i++;
            if (i < t.Length)
            {
                int c = Class(t[i]);
                while (i < t.Length && Class(t[i]) == c) i++;
            }
            return i;
        }

        /// The run of one class around `at` (the character after it, or before it at the end).
        public static (int From, int To) WordAt(string t, int at)
        {
            if (t.Length == 0) return (0, 0);
            at = Math.Clamp(at, 0, t.Length);
            int i = at == t.Length ? at - 1 : at, c = Class(t[i]), from = i, to = i + 1;
            while (from > 0 && Class(t[from - 1]) == c) from--;
            while (to < t.Length && Class(t[to]) == c) to++;
            return (from, to);
        }
    }
}
