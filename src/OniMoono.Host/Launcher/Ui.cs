#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace OniMoono.Host.Launcher
{
    /// What the pointer and keyboard did since the last frame (LauncherWindow fills it from SDL's
    /// events), and the widgets that read it: an immediate-mode toolkit, each frame drawn whole.
    /// A widget is known by its id while it is pressed (Active) or typed into (Focus).
    internal sealed class Ui
    {
        public readonly Gfx G;
        public Theme T => G.T;
        public float MouseX = -1, MouseY = -1;
        public bool Down, Pressed, Released;
        public float Wheel;
        public readonly List<(uint Key, ushort Mod)> Keys = new();
        public readonly StringBuilder Typed = new();
        public string? Active, Focus, Hot;
        /// The pointer's shape this frame: a hand over links and buttons, a beam over text fields.
        public int Cursor;
        /// Something changes over time (progress, a caret): the window draws again soon.
        public bool Animating;
        /// The caret blinks from the last edit.
        public long CaretStart;
        int caret, anchor;
        readonly Dictionary<string, float> scrolls = new();
        /// Where each widget was drawn this frame (by id): the test script's clicks aim there.
        public readonly Dictionary<string, Box> Boxes = new();

        public Ui(Gfx g) => G = g;

        public void BeginFrame()
        {
            Cursor = Sdl.SystemCursorDefault;
            Hot = null;
            Boxes.Clear();
            Animating = false;
        }

        public void EndFrame()
        {
            Pressed = Released = false;
            Wheel = 0;
            Keys.Clear();
            Typed.Clear();
            if (!Down) Active = null;
        }

        bool Over(Box b) => b.Contains(MouseX, MouseY) && (G.Clip is not { } c || c.Contains(MouseX, MouseY));

        /// The pointer over `b`, and nothing pressed elsewhere.
        public bool Hover(string id, Box b)
        {
            Boxes[id] = b;
            bool over = Over(b) && (Active == null || Active == id);
            if (over) Hot = id;
            return over;
        }

        /// A click on `b`: pressed and released over it.
        public bool Clicked(string id, Box b, bool hand = true)
        {
            bool over = Hover(id, b);
            if (over && hand) Cursor = Sdl.SystemCursorPointer;
            if (over && Pressed)
            {
                Active = id;
                if (Focus != null && Focus != id) Focus = null;
            }
            return Released && Active == id && over;
        }

        public bool Key(uint key, ushort mod = 0)
        {
            foreach (var (k, m) in Keys)
                if (k == key && (mod == 0 || (m & mod) != 0)) return true;
            return false;
        }

        // ----- Widgets -----

        public enum ButtonKind { Primary, Secondary, Quiet, Danger }

        /// A button with its label centered; true when clicked.
        public bool Button(string id, Box b, string label, ButtonKind kind = ButtonKind.Secondary, bool enabled = true, float size = 14, Face face = Face.Medium)
        {
            bool clicked = enabled && Clicked(id, b);
            bool hot = enabled && Hot == id, held = hot && Active == id && Down;
            Rgba bg, fg;
            switch (kind)
            {
                case ButtonKind.Primary:
                    bg = enabled ? T.Primary : T.Primary.With(0.35f).Over(T.Window);
                    fg = T.PrimaryText;
                    if (hot) bg = bg.With(held ? 0.8f : 0.9f).Over(T.Window);
                    G.Fill(b, bg, 8);
                    break;
                case ButtonKind.Quiet:
                    fg = enabled ? T.Text2 : T.Muted;
                    if (hot) G.Fill(b, held ? T.Selected : T.Hover, 6);
                    break;
                default:
                    fg = enabled ? T.Text : T.Muted;
                    G.Frame(b, T.Border, hot ? (held ? T.Selected : T.Hover) : T.Window, 6);
                    break;
            }
            var (w, h) = G.Measure(label, face, size);
            G.Text(label, b.X + (b.W - w) / 2, b.Y + (b.H - h) / 2, face, size, fg);
            return clicked;
        }

        /// Text that reads as a link (underlined when hovered); true when clicked.
        public bool Link(string id, float x, float y, string text, float size = 13, Rgba? color = null, Face face = Face.Regular)
        {
            var (w, h) = G.Measure(text, face, size);
            var b = new Box(x, y, w, h);
            bool clicked = Clicked(id, b);
            var c = color ?? T.Text2;
            if (Hot == id) c = T.Text;
            G.Text(text, x, y, face, size, c);
            if (Hot == id) G.Fill(new Box(x, y + h - 2, w, 1), c);
            return clicked;
        }

        /// A check box (18 px) with its label right of it; true when it changed `on`.
        public bool Check(string id, float x, float y, ref bool on, string label = "", bool enabled = true, float size = 14)
        {
            var (lw, lh) = label.Length > 0 ? G.Measure(label, Face.Regular, size) : (0f, 18f);
            float h = Math.Max(18, lh);
            var b = new Box(x, y, 18 + (label.Length > 0 ? 8 + lw : 0), h);
            bool clicked = enabled && Clicked(id, b);
            if (clicked) on = !on;
            var box = new Box(x, y + (h - 18) / 2, 18, 18);
            if (on) G.Fill(box, enabled ? T.Primary : T.Muted, 4);
            else G.Frame(box, Hot == id ? T.Ring : T.Border, T.Field, 4, 1.5f);
            if (on) CheckMark(box, T.PrimaryText);
            if (label.Length > 0) G.Text(label, x + 26, y + (h - lh) / 2, Face.Regular, size, enabled ? T.Text2 : T.Muted);
            return clicked;
        }

        void CheckMark(Box box, Rgba c)
        {
            // Two strokes as small squares along a check's lines.
            float s = box.W;
            for (float t = 0; t <= 1; t += 0.08f)
            {
                G.Fill(new Box(box.X + s * (0.22f + 0.18f * t), box.Y + s * (0.50f + 0.20f * t), s * 0.13f, s * 0.13f), c);
                G.Fill(new Box(box.X + s * (0.40f + 0.40f * t), box.Y + s * (0.70f - 0.45f * t), s * 0.13f, s * 0.13f), c);
            }
        }

        /// A switch (36 × 20) for a toggle row; true when it changed `on`.
        public bool Switch(string id, float x, float y, ref bool on, bool enabled = true)
        {
            var b = new Box(x, y, 36, 20);
            bool clicked = enabled && Clicked(id, b);
            if (clicked) on = !on;
            var track = on ? (enabled ? T.Primary : T.Muted) : (Hot == id ? T.Ring : T.Border);
            G.Fill(b, track, 10);
            float knob = on ? x + 18 : x + 2;
            G.Fill(new Box(knob, y + 2, 16, 16), on ? T.PrimaryText : T.Window, 8);
            return clicked;
        }

        /// Segmented choices; true when the choice changed `index`.
        public bool Segments(string id, Box b, string[] labels, ref int index, bool enabled = true)
        {
            bool changed = false;
            G.Frame(b, T.Border, T.Panel, 7);
            // Each segment as wide as its label.
            var widths = new float[labels.Length];
            float total = 0;
            for (int i = 0; i < labels.Length; i++) total += widths[i] = G.Measure(labels[i], Face.Medium, 13).W + 22;
            float stretch = (b.W - 6) / total, at = b.X + 3;
            for (int i = 0; i < labels.Length; i++)
            {
                var seg = new Box(at, b.Y + 3, widths[i] * stretch, b.H - 6);
                at += seg.W;
                if (enabled && Clicked(id + "/" + i, seg) && i != index)
                {
                    index = i;
                    changed = true;
                }
                if (i == index) G.Fill(seg, T.Selected, 5);
                else if (Hot == id + "/" + i) G.Fill(seg, T.Hover, 5);
                var (tw, th) = G.Measure(labels[i], Face.Medium, 13);
                G.Text(G.Fit(labels[i], Face.Medium, 13, seg.W - 8), seg.X + Math.Max(4, (seg.W - tw) / 2), seg.Y + (seg.H - th) / 2, Face.Medium, 13,
                    i == index ? T.Text : enabled ? T.Text2 : T.Muted);
            }
            return changed;
        }

        /// A one-line text field; true when its text changed. Enter submits (`submitted`).
        public bool Field(string id, Box b, ref string text, string placeholder, out bool submitted, float size = 14)
        {
            submitted = false;
            bool over = Hover(id, b);
            if (over) Cursor = Sdl.SystemCursorText;
            bool focused = Focus == id;
            if (over && Pressed)
            {
                Active = id;
                if (!focused) { Focus = id; focused = true; caret = anchor = text.Length; CaretStart = Environment.TickCount64; }
                else caret = anchor = CaretAt(text, MouseX - (b.X + 10), size);
            }
            else if (Pressed && focused && !over) { Focus = null; focused = false; }
            string before = text;
            if (focused)
            {
                caret = Math.Clamp(caret, 0, text.Length);
                anchor = Math.Clamp(anchor, 0, text.Length);
                if (Typed.Length > 0)
                {
                    DeleteSelection(ref text);
                    var add = Typed.ToString();
                    text = text.Insert(caret, add);
                    caret = anchor = caret + add.Length;
                }
                foreach (var (key, mod) in Keys)
                {
                    bool word = (mod & (Sdl.ModCtrl | Sdl.ModAlt)) != 0, shift = (mod & Sdl.ModShift) != 0, command = (mod & (Sdl.ModCtrl | Sdl.ModGui)) != 0;
                    switch (key)
                    {
                        case Sdl.KeyBackspace:
                            if (caret != anchor) DeleteSelection(ref text);
                            else if (caret > 0) { int from = word ? WordLeft(text, caret) : caret - 1; text = text.Remove(from, caret - from); caret = anchor = from; }
                            break;
                        case Sdl.KeyDelete:
                            if (caret != anchor) DeleteSelection(ref text);
                            else if (caret < text.Length) { int to = word ? WordRight(text, caret) : caret + 1; text = text.Remove(caret, to - caret); }
                            break;
                        case Sdl.KeyLeft: caret = word ? WordLeft(text, caret) : Math.Max(0, caret - 1); if (!shift) anchor = caret; break;
                        case Sdl.KeyRight: caret = word ? WordRight(text, caret) : Math.Min(text.Length, caret + 1); if (!shift) anchor = caret; break;
                        case Sdl.KeyHome: caret = 0; if (!shift) anchor = caret; break;
                        case Sdl.KeyEnd: caret = text.Length; if (!shift) anchor = caret; break;
                        case Sdl.KeyA when command: anchor = 0; caret = text.Length; break;
                        case Sdl.KeyC when command: if (caret != anchor) Sdl.SetClipboard(text[Math.Min(caret, anchor)..Math.Max(caret, anchor)]); break;
                        case Sdl.KeyX when command: if (caret != anchor) { Sdl.SetClipboard(text[Math.Min(caret, anchor)..Math.Max(caret, anchor)]); DeleteSelection(ref text); } break;
                        case Sdl.KeyV when command:
                            if (Sdl.Clipboard() is { } paste)
                            {
                                paste = paste.Replace("\r", "").Replace("\n", " ");
                                DeleteSelection(ref text);
                                text = text.Insert(caret, paste);
                                caret = anchor = caret + paste.Length;
                            }
                            break;
                        case Sdl.KeyReturn or Sdl.KeyKpEnter: submitted = true; break;
                        case Sdl.KeyEscape: if (text.Length > 0) { text = ""; caret = anchor = 0; } else Focus = null; break;
                    }
                }
                if (text != before || Keys.Count > 0) CaretStart = Environment.TickCount64;
            }
            G.Frame(b, focused ? T.Ring : T.Border, T.Field, 7, focused ? 1.5f : 1f);
            float tx = b.X + 10, lh = G.LineHeight(Face.Regular, size), ty = b.Y + (b.H - lh) / 2;
            G.PushClip(new Box(b.X + 6, b.Y, b.W - 12, b.H));
            if (text.Length == 0 && !focused) G.Text(placeholder, tx, ty, Face.Regular, size, T.Muted);
            else
            {
                if (focused && caret != anchor)
                {
                    float a = G.Advance(text, Math.Min(caret, anchor), Face.Regular, size), z = G.Advance(text, Math.Max(caret, anchor), Face.Regular, size);
                    G.Fill(new Box(tx + a, ty, z - a, lh), T.Ring.With(0.45f));
                }
                if (text.Length == 0) G.Text(placeholder, tx, ty, Face.Regular, size, T.Muted);
                else G.Text(text, tx, ty, Face.Regular, size, T.Text);
                if (focused)
                {
                    Animating = true;
                    if ((Environment.TickCount64 - CaretStart) % 1000 < 550)
                        G.Fill(new Box(tx + G.Advance(text, caret, Face.Regular, size), ty + 1, 1.5f, lh - 2), T.Text);
                }
            }
            G.PopClip();
            return text != before;
        }

        public bool Editing => Focus != null;

        int CaretAt(string text, float x, float size)
        {
            for (int i = 0; i <= text.Length; i++)
                if (G.Advance(text, i, Face.Regular, size) > x) return Math.Max(0, i - (i > 0 && x - G.Advance(text, i - 1, Face.Regular, size) < G.Advance(text, i, Face.Regular, size) - x ? 1 : 0));
            return text.Length;
        }

        void DeleteSelection(ref string text)
        {
            if (caret == anchor) return;
            int from = Math.Min(caret, anchor), to = Math.Max(caret, anchor);
            text = text.Remove(from, to - from);
            caret = anchor = from;
        }

        static int WordLeft(string t, int i)
        {
            while (i > 0 && char.IsWhiteSpace(t[i - 1])) i--;
            while (i > 0 && !char.IsWhiteSpace(t[i - 1])) i--;
            return i;
        }

        static int WordRight(string t, int i)
        {
            while (i < t.Length && char.IsWhiteSpace(t[i])) i++;
            while (i < t.Length && !char.IsWhiteSpace(t[i])) i++;
            return i;
        }

        /// A scrolled area: its offset for `content` high in `view`, moved by the wheel over it.
        public float Scroll(string id, Box view, float content)
        {
            float max = Math.Max(0, content - view.H);
            scrolls.TryGetValue(id, out var y);
            if (Over(view) && Wheel != 0) y -= Wheel * 48;
            y = Math.Clamp(y, 0, max);
            scrolls[id] = y;
            if (max > 0)
            {
                float barH = Math.Max(24, view.H * view.H / content), barY = view.Y + (view.H - barH) * (y / max);
                G.Fill(new Box(view.Right - 6, barY, 4, barH), T.Ring.With(0.6f), 2);
            }
            return y;
        }

        public void ResetScroll(string id) => scrolls.Remove(id);
    }
}
