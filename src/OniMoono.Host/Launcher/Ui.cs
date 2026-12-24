#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OniMoono.Host.Launcher
{
    /// What the pointer and keyboard did since the last frame (LauncherWindow fills it from SDL's
    /// events), and the widgets that read it: an immediate-mode toolkit, each frame drawn whole.
    /// A widget is known by its id while it is pressed (Active) or typed into (Focus).
    ///
    /// The keyboard: each focusable widget registers in drawing order (with a group for the arrow
    /// keys: the sidebar, a list, the level cards). Tab and Shift+Tab move KeyFocus through last
    /// frame's order, the arrow keys within its group, Enter and Space press it. The focus ring
    /// shows only while the keyboard is used (the crash window's keyboard_used): a press of the
    /// pointer hides it.
    internal sealed class Ui
    {
        /// Animations by widget id (Animate): where each started, toward what, and the frame it
        /// was last drawn in.
        readonly Dictionary<string, (float From, float Target, long Start, int Seen)> animations = new();
        int frameNo;

        /// A widget's drawn value easing toward `target` over `ms` (ease-out): the state itself
        /// changes at once, only its drawing follows. The first draw shows the target (no
        /// animation on a page's first frame); reduced motion (Motion) shows it always. While one
        /// runs the window draws again soon (Animating); at rest nothing redraws.
        public float Animate(string id, float target, long ms = 140)
        {
            long now = Environment.TickCount64;
            if (Motion.Reduced || !animations.TryGetValue(id, out var a))
            {
                animations[id] = (target, target, now - ms, frameNo);
                return target;
            }
            if (target != a.Target)
            {
                float current = UiRules.Ease(a.From, a.Target, now - a.Start, ms).Value;
                a = (current, target, now, frameNo);
            }
            var (value, running) = UiRules.Ease(a.From, a.Target, now - a.Start, ms);
            animations[id] = (a.From, a.Target, a.Start, frameNo);
            if (running) Animating = true;
            return value;
        }

        // ----- Selectable text (as the crash window's: drag, double- and triple-click, copy) -----

        /// The press's click count (2: a double click), from SDL's button event.
        public int Clicks;
        /// The selected text: its block's id and text, and the byte range (anchor to caret).
        string? selId, selText;
        int selAnchor, selCaret;
        bool selDragging, selPressedElsewhere;
        /// The scroll view the selection began in: dragging past its edge scrolls it.
        string? selScroll;

        /// Lets the selection go (another page, another mod).
        public void ClearSelection() => (selId, selText, selDragging) = (null, null, false);

        /// Read-only text that can be selected and copied: drawn as G.Text draws it, with the
        /// I-beam over it. Not in the Tab order; Ctrl+C (Cmd+C) copies, Ctrl+A selects the block.
        /// `rich`: the text's rich-text tags drawn (RichText: a mod's title or description); its
        /// visible text is what is selected, copied and read.
        public (float W, float H) SelectableText(string id, string text, float x, float y, Face face, float size, Rgba color, float wrap = 0, bool rich = false) =>
            SelectableText(id, rich ? RichText.Parse(text) : null, text, x, y, face, size, color, wrap);

        public (float W, float H) SelectableText(string id, RichString text, float x, float y, Face face, float size, Rgba color, float wrap = 0) =>
            SelectableText(id, text, text.Plain, x, y, face, size, color, wrap);

        (float W, float H) SelectableText(string id, RichString? styled, string text, float x, float y, Face face, float size, Rgba color, float wrap)
        {
            if (styled != null) text = styled.Plain;
            if (text.Length == 0) return G.Text(text, x, y, face, size, color, wrap);
            var (w, h) = G.Measure(text, face, size, wrap);
            var box = new Box(x, y, w, h);
            Boxes[id] = box;
            Reaches(box);
            // A label (a heading when large: a page's or a dialog's title) that reads its text.
            if (Node(id, size >= 20 ? AxRole.Heading : AxRole.Label, box) is { } n)
            {
                if (n.Role == AxRole.Heading) { n.Label = text; n.Level = size >= 24 ? 1 : 2; }
                else n.Value = text;
            }
            Select(id, text, Over(box), () => G.OffsetAt(text, face, size, wrap, MouseX - x, MouseY - y));
            if (selId == id && selCaret != selAnchor)
                G.FillRange(text, face, size, wrap, Math.Min(selAnchor, selCaret), Math.Max(selAnchor, selCaret), x, y, T.Ring.With(0.5f));
            Quiet(true);
            var drawn = styled != null ? G.Text(styled, x, y, face, size, color, wrap) : G.Text(text, x, y, face, size, color, wrap);
            Quiet(false);
            return drawn;
        }

        /// Formatted text (MarkedText) from (x, y), `wrap` wide: its height. Selected and copied as one
        /// text, as SelectableText's; its links are pressed as Link's are, by the keyboard too.
        /// `link`: the address under the pointer this frame, if any (its id and address, for a
        /// tooltip); a pressed one goes to `open`.
        public float Formatted(string id, MarkedText text, float x, float y, float size, Rgba color, float wrap, Action<string> open, out (string Id, string Address)? link)
        {
            link = null;
            var blocks = text.Blocks;
            if (blocks.Count == 0) return 0;
            var placed = Place(text, x, y, size, color, wrap, out float at);
            var whole = new Box(x, y, wrap, at - y);
            Boxes[id] = whole;
            Reaches(whole);

            // The links first: a press on one is no selection's start.
            var underlined = new List<Box>();
            for (int i = 0, n = 0; i < blocks.Count; i++)
            {
                var (box, face, s, _) = placed[i];
                foreach (var (from, to, style) in blocks[i].Text.Runs)
                {
                    if (style.Link is not { } address || to <= from) continue;
                    var plain = blocks[i].Text.Plain;
                    int start = System.Text.Encoding.UTF8.GetByteCount(plain.AsSpan(0, from));
                    var pieces = G.RangeBoxes(plain, face, s, box.W, start, start + System.Text.Encoding.UTF8.GetByteCount(plain.AsSpan(from, to - from)));
                    string name = $"{id}:link{n++}";
                    bool pressed = false, lit = false;
                    for (int p = 0; p < pieces.Count; p++)
                    {
                        // (On more lines than one: the first has the focus and is what is read.)
                        var piece = pieces[p] with { X = box.X + pieces[p].X, Y = box.Y + pieces[p].Y };
                        pieces[p] = piece;
                        string part = p == 0 ? name : $"{name}:{p}";
                        pressed |= p == 0 ? Clicked(part, piece, radius: 4) : ClickedPart(part, piece);
                        lit |= Hot == part || p == 0 && Focused(part);
                        if (Hot == part) link = (part, address);
                    }
                    if (pieces.Count > 0 && Ax?.Find(name) is { } node) (node.Role, node.Label) = (AxRole.Link, plain[from..to]);
                    if (lit) underlined.AddRange(pieces);
                    if (pressed) open(address);
                }
            }

            int Offset()
            {
                int i = blocks.Count - 1;
                while (i > 0 && MouseY < placed[i].Text.Y - 3) i--;
                var (box, face, s, _) = placed[i];
                return text.Starts[i] + (blocks[i].Text.Plain.Length == 0 ? 0 : G.OffsetAt(blocks[i].Text.Plain, face, s, box.W, MouseX - box.X, MouseY - box.Y));
            }
            Select(id, text.Plain, Over(whole), Offset);

            int low = Math.Min(selAnchor, selCaret), high = Math.Max(selAnchor, selCaret);
            for (int i = 0; i < blocks.Count; i++)
            {
                var b = blocks[i];
                var (box, face, s, c) = placed[i];
                Boxes[$"{id}:{i}"] = box;
                if (b.Kind == BlockKind.Rule) { G.Fill(box, T.Border); continue; }
                if (b.Kind == BlockKind.Code) G.Fill(new Box(x, box.Y - 8, wrap, box.H + 16), T.Window, 6);
                if (b.Kind == BlockKind.Quote)
                {
                    // (Quotes one after another: one bar.)
                    float top = i > 0 && blocks[i - 1].Kind == BlockKind.Quote ? placed[i - 1].Text.Bottom : box.Y;
                    G.Fill(new Box(x, top, 2, box.Bottom - top), T.Border);
                }
                if (Node($"{id}:{i}", b.Kind == BlockKind.Heading ? AxRole.Heading : AxRole.Label, box) is { } node)
                {
                    if (b.Kind == BlockKind.Heading) (node.Label, node.Level) = (b.Text.Plain, 2 + b.Level);
                    else node.Value = b.Marker.Length > 0 ? b.Marker + " " + b.Text.Plain : b.Text.Plain;
                }
                if (selId == id && low < high)
                {
                    int start = text.Starts[i], length = System.Text.Encoding.UTF8.GetByteCount(b.Text.Plain);
                    G.FillRange(b.Text.Plain, face, s, box.W, Math.Clamp(low - start, 0, length), Math.Clamp(high - start, 0, length), box.X, box.Y, T.Ring.With(0.5f));
                }
                Quiet(true);
                if (b.Marker.Length > 0) G.Text(b.Marker, x + 16 * b.Indent + 2, box.Y, Face.Regular, s, T.Muted);
                G.Text(b.Text, box.X, box.Y, face, s, c, box.W);
                Quiet(false);
            }
            foreach (var u in underlined) G.Fill(new Box(u.X, u.Y + MathF.Round(u.H * 0.9f), u.W, 1), T.Link);
            return at - y;
        }

        /// Formatted text's height at `wrap` wide.
        public float FormattedHeight(MarkedText text, float size, float wrap)
        {
            Place(text, 0, 0, size, T.Text, wrap, out float height);
            return height;
        }

        /// Where each block's text goes, and how it is drawn; `at`: the y under the last one.
        (Box Text, Face Face, float Size, Rgba Color)[] Place(MarkedText text, float x, float y, float size, Rgba color, float wrap, out float at)
        {
            var blocks = text.Blocks;
            var placed = new (Box Text, Face Face, float Size, Rgba Color)[blocks.Count];
            at = y;
            for (int i = 0; i < blocks.Count; i++)
            {
                var b = blocks[i];
                if (i > 0) at += b.Kind == BlockKind.Heading ? 14 : !MarkedText.Together(blocks[i - 1], b) ? 10 : b.Kind == BlockKind.Item ? 5 : 6;
                var (face, s, c, left, pad) = b.Kind switch
                {
                    BlockKind.Heading => (Face.SemiBold, size + 3 - b.Level, T.Text, 0f, 0f),
                    BlockKind.Item => (Face.Regular, size, color, 16f * (b.Indent + 1) + (b.Marker.Length > 2 ? 7 : 0), 0f),
                    BlockKind.Quote => (Face.Regular, size, T.Muted, 14f, 0f),
                    BlockKind.Code => (Face.Mono, size - 1, color, 10f, 8f),
                    _ => (Face.Regular, size, color, 0f, 0f),
                };
                float w = Math.Max(40, wrap - left - (pad > 0 ? left : 0));
                float h = b.Kind == BlockKind.Rule ? 1 : G.Measure(b.Text.Plain, face, s, w).H;
                placed[i] = (new Box(x + left, at + pad, w, h), face, s, c);
                at += h + 2 * pad;
            }
            return placed;
        }

        /// A link's further line: pressed as its first, with nothing for the keyboard or a screen
        /// reader (the first line's widget is the link).
        bool ClickedPart(string id, Box b)
        {
            bool over = Hover(id, b);
            if (over) Cursor = UiRules.CursorFor(UiRules.Element.Clickable);
            if (over && Pressed) { Active = id; Focus = null; }
            return Released && Active == id && over;
        }

        /// A selection's start, clicks and drag in the text `id`; `offset`: the byte under the pointer.
        void Select(string id, string text, bool inside, Func<int> offset)
        {
            bool over = inside && (Active == null || Active == id);
            if (over && Hot == null) Cursor = UiRules.CursorFor(UiRules.Element.Text);
            if (over && Pressed && Active == null)
            {
                Active = id;
                selPressedElsewhere = false;
                int at = offset();
                (selId, selText, selAnchor, selCaret, selDragging, selScroll) = (id, text, at, at, true, scrolling);
                if (Clicks >= 2)
                {
                    (selAnchor, selCaret) = Around(System.Text.Encoding.UTF8.GetBytes(text), at, word: Clicks == 2);
                    selDragging = false;
                }
            }
            else if (selDragging && selId == id && Down) selCaret = offset();
            if (selId == id) selText = text;
        }

        /// The word (or, with `word` false, the paragraph) around a byte offset.
        static (int, int) Around(byte[] t, int at, bool word)
        {
            bool Stop(byte c) => word ? c is (byte)' ' or (byte)'\n' or (byte)'\t' : c == (byte)'\n';
            int from = Math.Clamp(at, 0, t.Length), to = from;
            while (from > 0 && !Stop(t[from - 1])) from--;
            while (to < t.Length && !Stop(t[to])) to++;
            return (from, to);
        }

        /// Copy and select-all for the selection, and a press elsewhere letting it go.
        void SelectionKeys()
        {
            if (Pressed) selPressedElsewhere = true;
            if (!Down) selDragging = false;
            if (selId == null || selText == null || Focus != null) return;
            for (int i = 0; i < Keys.Count; i++)
            {
                var (key, mod) = Keys[i];
                bool command = OperatingSystem.IsMacOS() ? (mod & Sdl.ModGui) != 0 : (mod & Sdl.ModCtrl) != 0;
                if (!command) continue;
                if (key == Sdl.KeyC && selCaret != selAnchor)
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(selText);
                    int from = Math.Clamp(Math.Min(selAnchor, selCaret), 0, bytes.Length), to = Math.Clamp(Math.Max(selAnchor, selCaret), 0, bytes.Length);
                    Sdl.SetClipboard(System.Text.Encoding.UTF8.GetString(bytes, from, to - from));
                    Keys.RemoveAt(i--);
                }
                else if (key == Sdl.KeyA)
                {
                    (selAnchor, selCaret) = (0, System.Text.Encoding.UTF8.GetByteCount(selText));
                    Keys.RemoveAt(i--);
                }
            }
        }

        public string? KeyFocus;
        public bool KeyboardUsed;
        /// Under a dialog: the page's widgets take no focus (and are not in the accessibility tree:
        /// the dialog is modal there too).
        public bool Inert
        {
            get => inert;
            set { inert = value; if (Ax != null) Ax.Inert = value; }
        }
        bool inert;
        string? activate;
        /// The key that pressed the widget this frame (Enter or Space; 0: the pointer).
        public uint ActivationKey;
        readonly List<(string Id, string Group, bool Field)> order = new(), lastOrder = new();
        (Box B, Box? Clip, float Radius)? ring;
        /// A widget the keyboard moved to: scrolled into view where it shows.
        string? reveal;
        string? scrolling;
        readonly Dictionary<string, float> scrollBy = new();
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
        /// The modifiers held at the press (Shift: a click extends a field's selection).
        public ushort PressMod;
        /// An input method's text being composed (SDL's text editing events) and its cursor
        /// (UTF-16 units in): shown at the focused field's caret until it commits as Typed.
        public string Composition = "";
        public int CompositionCursor;
        /// Where the focused field shows its caret (the input method's candidates go under it):
        /// the field's box and the caret's x from its left. Null with no field focused.
        public (Box Field, float Cursor)? TextArea;
        /// Each field's editing (its caret, selection and undo history), by id.
        readonly Dictionary<string, TextEdit> edits = new();
        /// Each field's horizontal scroll (text longer than the field), by id.
        readonly Dictionary<string, float> fieldScroll = new();
        /// A field Tab moved to: its text is selected at its next draw.
        string? selectAllOn;
        /// The field a press is dragging a selection in.
        string? fieldDrag;
        readonly Dictionary<string, float> scrolls = new();
        /// Where each widget was drawn this frame (by id): the test script's clicks aim there.
        public readonly Dictionary<string, Box> Boxes = new();
        /// What takes the pointer above ReachTop (the title bar's strip: WinTitleBar leaves it out
        /// of the strip that drags), clipped as drawn.
        public float ReachTop;
        public readonly List<Box> Reach = new();

        void Reaches(Box b)
        {
            if (b.Y >= ReachTop) return;
            if (G.Clip is { } c)
            {
                float x0 = Math.Max(b.X, c.X), y0 = Math.Max(b.Y, c.Y), x1 = Math.Min(b.Right, c.Right), y1 = Math.Min(b.Bottom, c.Bottom);
                b = new Box(x0, y0, x1 - x0, y1 - y0);
            }
            if (b.W > 0 && b.H > 0 && b.Y < ReachTop) Reach.Add(b);
        }

        public Ui(Gfx g) => G = g;

        /// The widgets whose label didn't fit them (cut with an ellipsis), by id: the launcher logs
        /// each once (the translations' check, scripts/check-launcher.sh).
        public readonly HashSet<string> Overflows = new(StringComparer.Ordinal);

        /// A button's width for `label`: at least `min`, else the label and its padding.
        public float Width(string label, float min, float size = 14, Face face = Face.Medium) => Math.Max(min, MathF.Ceiling(G.Measure(label, face, size).W) + 32);

        public void BeginFrame()
        {
            Cursor = Sdl.SystemCursorDefault;
            Hot = null;
            Popup = null;
            Boxes.Clear();
            Reach.Clear();
            Animating = false;
            ring = null;
            scrolling = null;
            TextArea = null;
            if (Pressed) KeyboardUsed = false;
            SelectionKeys();
            Navigate();
        }

        /// Tab, Shift+Tab, the arrows, Enter and Space, taken before the widgets see the keys.
        void Navigate()
        {
            for (int i = 0; i < Keys.Count; i++)
            {
                var (key, mod) = Keys[i];
                bool shift = (mod & Sdl.ModShift) != 0, taken = false;
                int at = KeyFocus == null ? -1 : lastOrder.FindIndex(o => o.Id == KeyFocus);
                if (key == Sdl.KeyTab && lastOrder.Count > 0 && (mod & (Sdl.ModCtrl | Sdl.ModAlt | Sdl.ModGui)) == 0)
                {
                    int next = at < 0 ? (shift ? lastOrder.Count - 1 : 0) : (at + (shift ? -1 : 1) + lastOrder.Count) % lastOrder.Count;
                    // A group is one stop: Tab goes to its first (or chosen) member, past the rest.
                    if (at >= 0 && lastOrder[at].Group.Length > 0)
                        while (next != at && lastOrder[next].Group == lastOrder[at].Group) next = (next + (shift ? -1 : 1) + lastOrder.Count) % lastOrder.Count;
                    if (shift && lastOrder[next].Group.Length > 0)
                        while (next > 0 && lastOrder[next - 1].Group == lastOrder[next].Group) next--;
                    MoveTo(lastOrder[next]);
                    taken = true;
                }
                else if (Focus == null && at >= 0 && lastOrder[at].Group.Length > 0
                    && (key is Sdl.KeyUp or Sdl.KeyDown || key is Sdl.KeyLeft or Sdl.KeyRight && !TreeGroups.Contains(lastOrder[at].Group)))
                {
                    int step = key is Sdl.KeyUp or Sdl.KeyLeft ? -1 : 1, next = at + step;
                    if (next >= 0 && next < lastOrder.Count && lastOrder[next].Group == lastOrder[at].Group) MoveTo(lastOrder[next]);
                    taken = true;
                }
                else if (Focus == null && KeyFocus != null && at >= 0 && key is Sdl.KeyReturn or Sdl.KeyKpEnter or Sdl.KeySpace)
                {
                    activate = KeyFocus;
                    ActivationKey = key == Sdl.KeyKpEnter ? Sdl.KeyReturn : key;
                    KeyboardUsed = true;
                    taken = true;
                }
                if (taken) Keys.RemoveAt(i--);
            }
        }

        /// Groups that are trees (the Load picker's colonies and their saves): Up and Down move,
        /// Left and Right are left to the focused row (open, close, to its parent).
        public readonly HashSet<string> TreeGroups = new();

        /// The keyboard's focus moved to a widget drawn last frame (as an arrow key moves it).
        public void FocusTo(string id)
        {
            if (lastOrder.Find(o => o.Id == id) is { Id: not null } to) MoveTo(to);
        }

        /// A field takes the typing (a dialog's search as it opens), its caret at its start.
        public void FocusField(string id)
        {
            KeyFocus = Focus = id;
            Edit(id).Select(0, 0);
            CaretStart = Environment.TickCount64;
        }

        void MoveTo((string Id, string Group, bool Field) to)
        {
            KeyFocus = to.Id;
            KeyboardUsed = true;
            reveal = to.Id;
            Focus = to.Field ? to.Id : null;
            if (to.Field) { CaretStart = Environment.TickCount64; selectAllOn = to.Id; }
        }

        /// A widget the keyboard can reach, in drawing order; `group` joins it to its neighbors
        /// for the arrow keys.
        public void Focusable(string id, Box b, string group = "", bool field = false, float radius = 6)
        {
            if (Inert) return;
            order.Add((id, group, field));
            if (KeyFocus == id && KeyboardUsed) ring = (b, G.Clip, radius);
            Reveal(id, b);
            if (Node(id, field ? AxRole.TextInput : AxRole.Button, b) is { } n) n.Focusable = true;
        }

        /// The widget the keyboard (or a screen reader) moved to, scrolled into view where it shows.
        void Reveal(string id, Box b)
        {
            if (reveal == id && scrolling != null && G.Clip is { } clip)
            {
                if (b.Bottom > clip.Bottom) scrollBy[scrolling] = b.Bottom - clip.Bottom + 8;
                else if (b.Y < clip.Y) scrollBy[scrolling] = b.Y - clip.Y - 8;
                reveal = null;
            }
        }

        /// The keyboard pressed this widget (Enter or Space while it had the focus).
        bool Activated(string id)
        {
            if (activate != id) return false;
            activate = null;
            return true;
        }

        public bool Focused(string id) => KeyFocus == id && KeyboardUsed;

        public void EndFrame()
        {
            if (ring is { } r)
            {
                if (r.Clip is { } c) G.PushClip(c);
                G.Ring(r.B, T.Focus, r.Radius, T.FocusWidth);
                if (r.Clip != null) G.PopClip();
            }
            lastOrder.Clear();
            lastOrder.AddRange(order);
            order.Clear();
            // The focus gone from the page (another page, a closed dialog): from the top again.
            if (KeyFocus != null && !lastOrder.Exists(o => o.Id == KeyFocus)) KeyFocus = null;
            activate = null;
            ActivationKey = 0;
            // A press that no selectable text took (a button, empty space): the selection goes.
            if (selPressedElsewhere && !(selDragging && Active == selId)) { selId = selText = null; }
            selPressedElsewhere = false;
            // Widgets not drawn this frame forget their animation (drawn again: no animation).
            if (animations.Count > 0)
                foreach (var id in animations.Where(a => a.Value.Seen != frameNo).Select(a => a.Key).ToList()) animations.Remove(id);
            frameNo++;
            Pressed = Released = false;
            Wheel = 0;
            Keys.Clear();
            Typed.Clear();
            if (!Down) { Active = null; fieldDrag = null; }
            // The focus left the field an input method composed in: its composition goes.
            if (Focus != composingIn) { Composition = ""; composingIn = Focus; }
        }

        string? composingIn;

        public bool Over(Box b) => b.Contains(MouseX, MouseY) && (G.Clip is not { } c || c.Contains(MouseX, MouseY))
            && (InPopup || Popup is not { } p || !p.Contains(MouseX, MouseY));

        /// A menu open over the page, drawn after it (set before the page's widgets, each frame):
        /// the widgets under it don't take the pointer; the menu's own draw with InPopup set.
        public Box? Popup;
        public bool InPopup;

        /// The pointer over `b`, and nothing pressed elsewhere.
        public bool Hover(string id, Box b)
        {
            Boxes[id] = b;
            Reaches(b);
            bool over = Over(b) && (Active == null || Active == id);
            if (over) Hot = id;
            return over;
        }

        /// A click on `b` (pressed and released over it), or Enter or Space with the keyboard's
        /// focus on it. `group`: its arrow-key group (Focusable).
        public bool Clicked(string id, Box b, bool hand = true, string group = "", float radius = 6, bool focusable = true)
        {
            if (focusable) Focusable(id, b, group, radius: radius);
            if (Node(id, AxRole.Button, b) is { } n) n.Clickable = true;
            bool over = Hover(id, b);
            if (over) Cursor = UiRules.CursorFor(UiRules.Element.Clickable);
            if (over && Pressed)
            {
                Active = id;
                if (focusable) KeyFocus = id;
                if (Focus != null && Focus != id) Focus = null;
            }
            return (Released && Active == id && over) || Activated(id);
        }

        /// Held down: pressed over it and not released yet (or activated by the keyboard).
        public bool Held(string id) => Active == id && Down && Hot == id;

        public bool Key(uint key, ushort mod = 0)
        {
            foreach (var (k, m) in Keys)
                if (k == key && (mod == 0 || (m & mod) != 0)) return true;
            return false;
        }

        // ----- The accessibility tree (A11yTree, AccessKitAdapter) -----

        A11yTree? ax;
        /// The accessibility tree this frame builds while a screen reader is active; else null and
        /// every call below does nothing.
        public A11yTree? Ax
        {
            get => ax;
            set { ax = value; G.Ax = value; }
        }

        /// The widget's node (its box this frame), scrolled into view when a screen reader asked.
        AxNode? Node(string id, AxRole role, Box b)
        {
            if (ax == null || Inert) return null;
            Reveal(id, b);
            return ax.Add(id, role, b);
        }

        /// Text drawn while quiet is not read (a widget's own label, decoration, a tooltip).
        public void Quiet(bool on)
        {
            if (ax != null) ax.Mute += on ? 1 : -1;
        }

        /// What a screen reader should know of a widget that its drawing doesn't say: its role, its
        /// name, its state, its place in a list (pos of size) or tree (level), its parent by id. A
        /// widget not drawn as one (a row that takes no click) is added with `box`.
        public void Mark(string id, AxRole? role = null, string? label = null, bool? selected = null, bool? expanded = null, bool? on = null,
            string? parent = null, int pos = 0, int size = 0, int level = 0, Box? box = null, bool? disabled = null, string? description = null)
        {
            if (ax == null || Inert) return;
            var n = ax.Find(id);
            if (n == null && box is { } b) n = Node(id, role ?? AxRole.Label, b);
            if (n == null) return;
            if (role is { } r)
            {
                n.Role = r;
                ax.BecameRow(n);
            }
            if (label != null) n.Label = label;
            if (description != null) n.Description = description;
            if (selected is { } s) n.Selected = (sbyte)(s ? 1 : 0);
            if (expanded is { } e) n.Expanded = (sbyte)(e ? 1 : 0);
            if (on is { } o) n.Toggled = (sbyte)(o ? 1 : 0);
            if (disabled is { } d) n.Disabled = d;
            if (parent != null) n.ParentKey = parent;
            if (size > 0) (n.Pos, n.Size) = (pos, size);
            if (level > 0) n.Level = level;
        }

        /// A group (the pages, a tab row, a menu, a dialog) holding the widgets drawn until EndGroup.
        public void Group(string id, AxRole role, Box b, string? label = null)
        {
            if (ax == null) return;
            ax.Begin(id, role, b, label);
            if (role == AxRole.Dialog && ax.Find(id) is { } n) n.Modal = true;
        }

        public void EndGroup() => ax?.End();

        /// A screen reader's value and selection for a text field, and its caret moved to the end
        /// before its typing, waiting for the field's next draw.
        (string Key, string Value)? axValue;
        (string Key, int Anchor, int Caret)? axSelection;
        (string Key, string Value)? axReplace;
        string? axCaretToEnd;

        /// A screen reader's action on last frame's tree, taken before this frame's widgets as the
        /// keyboard's keys are (Navigate): a click presses the widget as Enter does (and moves the
        /// keyboard's focus to it, as the pointer does), the focus moves as Tab does, a row opens
        /// or closes as its click does, a field takes its text as typing does.
        public void RunAction(AxAction a)
        {
            if (ax?.Find(a.Key) is not { } n || n.Disabled && a.Action != AccessKitAdapter.ScrollIntoView) return;
            string key = a.Key;
            switch (a.Action)
            {
                case AccessKitAdapter.Click when n.Role == AxRole.TextInput:
                case AccessKitAdapter.Focus when n.Role == AxRole.TextInput:
                    FocusTo(key);
                    if (KeyFocus != key) FocusField(key);
                    axCaretToEnd = key;
                    break;
                case AccessKitAdapter.Click when n.Clickable:
                    if (n.Focusable) FocusTo(key);
                    activate = key;
                    ActivationKey = Sdl.KeyReturn;
                    break;
                case AccessKitAdapter.Focus when n.Focusable:
                    FocusTo(key);
                    break;
                case AccessKitAdapter.Expand when n.Expanded == 0 && n.Clickable:
                case AccessKitAdapter.Collapse when n.Expanded == 1 && n.Clickable:
                    if (n.Focusable) FocusTo(key);
                    activate = key;
                    ActivationKey = Sdl.KeyReturn;
                    break;
                case AccessKitAdapter.ScrollIntoView:
                    reveal = key;
                    break;
                case AccessKitAdapter.ScrollDown or AccessKitAdapter.ScrollUp when n.Role == AxRole.ScrollView && key.StartsWith("scroll:", StringComparison.Ordinal):
                    scrollBy[key[7..]] = scrollBy.GetValueOrDefault(key[7..]) + (a.Action == AccessKitAdapter.ScrollDown ? 1 : -1) * n.Bounds.H * 0.8f;
                    break;
                case AccessKitAdapter.SetScrollOffset when n.Role == AxRole.ScrollView && key.StartsWith("scroll:", StringComparison.Ordinal):
                    scrollBy[key[7..]] = (float)a.Y - n.ScrollY;
                    break;
                case AccessKitAdapter.SetValue when n.Role == AxRole.TextInput && a.Value != null:
                    axValue = (key, a.Value);
                    break;
                case AccessKitAdapter.ReplaceSelectedText when n.Role == AxRole.TextInput && a.Value != null:
                    if (Focus != key) { FocusTo(key); if (Focus != key) FocusField(key); axCaretToEnd = key; }
                    axReplace = (key, a.Value);
                    break;
                case AccessKitAdapter.SetTextSelection when n.Role == AxRole.TextInput && a.AnchorKey == key + "#run" && a.CaretKey == key + "#run":
                    if (Focus != key) { FocusTo(key); if (Focus != key) FocusField(key); }
                    axSelection = (key, a.Anchor, a.Caret);
                    break;
            }
        }

        // ----- Widgets -----

        /// Tonal: a filled surface, no outline (secondary actions where outlines would crowd).
        public enum ButtonKind { Primary, Secondary, Quiet, Danger, Tonal }

        /// A button with its label centered; true when clicked.
        public bool Button(string id, Box b, string label, ButtonKind kind = ButtonKind.Secondary, bool enabled = true, float size = 14, Face face = Face.Medium)
        {
            bool clicked = enabled ? Clicked(id, b, radius: kind == ButtonKind.Primary ? 8 : 6) : Disabled(id, b);
            var look = UiRules.LookFor(enabled, Hot == id, Held(id));
            Rgba bg, fg;
            switch (kind)
            {
                case ButtonKind.Primary when look == UiRules.Look.Disabled:
                    // Disabled: the outline's look, the text muted (4.5:1 still).
                    fg = T.Muted;
                    G.Frame(b, T.Border, T.Panel, 8);
                    break;
                case ButtonKind.Primary:
                    // As the crash window's: hover:opacity-90, pressed 80.
                    bg = look switch { UiRules.Look.Hover => T.Primary.With(0.9f).Over(T.Window), UiRules.Look.Pressed => T.Primary.With(0.8f).Over(T.Window), _ => T.Primary };
                    fg = T.PrimaryText;
                    G.Fill(b, bg, 8);
                    break;
                case ButtonKind.Tonal:
                    fg = look == UiRules.Look.Disabled ? T.Muted : T.Text;
                    G.Fill(b, look switch { UiRules.Look.Hover => T.Selected, UiRules.Look.Pressed => T.Selected, UiRules.Look.Disabled => T.Panel, _ => T.Hover }, 6);
                    if (look == UiRules.Look.Pressed) G.Fill(b, T.Text.With(0.06f), 6);
                    break;
                case ButtonKind.Quiet:
                    fg = look == UiRules.Look.Disabled ? T.Muted : look == UiRules.Look.Normal ? T.Text2 : T.Text;
                    if (look is UiRules.Look.Hover or UiRules.Look.Pressed) G.Fill(b, look == UiRules.Look.Pressed ? T.Selected : T.Hover, 6);
                    break;
                default:
                    fg = look == UiRules.Look.Disabled ? T.Muted : T.Text;
                    G.Frame(b, look == UiRules.Look.Disabled ? T.Border : T.Control, look switch { UiRules.Look.Hover => T.Hover, UiRules.Look.Pressed => T.Selected, UiRules.Look.Disabled => T.Panel, _ => T.Window }, 6);
                    break;
            }
            if (Ax?.Find(id) is { } n)
            {
                n.Role = AxRole.Button;
                if (label.Length > 0) n.Label = label;
            }
            var (w, h) = G.Measure(label, face, size);
            if (w > b.W - 12)
            {
                Overflows.Add(id);
                label = G.Fit(label, face, size, b.W - 12);
                w = G.Measure(label, face, size).W;
            }
            Quiet(true);
            G.Text(label, b.X + (b.W - w) / 2, b.Y + (b.H - h) / 2, face, size, fg);
            Quiet(false);
            return clicked;
        }

        /// A disabled widget: in the drawing order (a screen reader names it) but not the focus's,
        /// and the plain pointer.
        bool Disabled(string id, Box b)
        {
            Boxes[id] = b;
            if (Node(id, AxRole.Button, b) is { } n) n.Disabled = true;
            return false;
        }

        /// Text that reads as a link (underlined when hovered or pressed); true when clicked. Its
        /// hit target is at least MinTarget high.
        public bool Link(string id, float x, float y, string text, float size = 13, Rgba? color = null, Face face = Face.Regular)
        {
            var (w, h) = G.Measure(text, face, size);
            var b = new Box(x, y, w, h);
            bool clicked = Clicked(id, UiRules.Target(b), radius: 4);
            if (Ax?.Find(id) is { } n) (n.Role, n.Label) = (AxRole.Link, text);
            var look = UiRules.LookFor(true, Hot == id, Held(id));
            var c = color ?? T.Link;
            if (look != UiRules.Look.Normal && !T.HighContrast) c = T.Text;
            Quiet(true);
            G.Text(text, x, y, face, size, c);
            Quiet(false);
            if (look != UiRules.Look.Normal || Focused(id)) G.Fill(new Box(x, y + h - 2, w, look == UiRules.Look.Pressed ? 2 : 1), c);
            return clicked;
        }

        /// A check box (18 px) with its label right of it; true when it changed `on`. `rich`: a
        /// label with rich text (a mod's title), drawn styled, named by its visible text.
        public bool Check(string id, float x, float y, ref bool on, string label = "", bool enabled = true, float size = 14, bool focusable = true, RichString? rich = null)
        {
            if (rich != null) label = rich.Plain;
            var (lw, lh) = label.Length > 0 ? G.Measure(label, Face.Regular, size) : (0f, 18f);
            float h = Math.Max(18, lh);
            var b = new Box(x, y, 18 + (label.Length > 0 ? 8 + lw : 0), h);
            bool clicked = enabled ? Clicked(id, UiRules.Target(b), radius: 4, focusable: focusable) : Disabled(id, b);
            if (clicked) on = !on;
            if (Ax?.Find(id) is { } an)
            {
                (an.Role, an.Toggled) = (AxRole.CheckBox, (sbyte)(on ? 1 : 0));
                if (label.Length > 0) an.Label = label;
            }
            var look = UiRules.LookFor(enabled, Hot == id, Held(id));
            var box = new Box(x, y + (h - 18) / 2, 18, 18);
            if (look is UiRules.Look.Hover or UiRules.Look.Pressed) G.Fill(box.Inset(-4), look == UiRules.Look.Pressed ? T.Selected : T.Hover, 6);
            if (on) G.Fill(box, enabled ? (look == UiRules.Look.Pressed ? T.Primary.With(0.8f).Over(T.Window) : T.Primary) : T.Muted, 4);
            else G.Frame(box, look == UiRules.Look.Disabled ? T.Border : look == UiRules.Look.Normal ? T.Control : T.Text2, look == UiRules.Look.Disabled ? T.Panel : T.Field, 4, 1.5f);
            if (on) CheckMark(box, T.PrimaryText);
            Quiet(true);
            if (rich != null) G.Text(rich, x + 26, y + (h - lh) / 2, Face.Regular, size, enabled ? T.Text2 : T.Muted);
            else if (label.Length > 0) G.Text(label, x + 26, y + (h - lh) / 2, Face.Regular, size, enabled ? T.Text2 : T.Muted);
            Quiet(false);
            return clicked;
        }

        /// A magnifier centered at (x, y): a 5-unit ring and its handle.
        public void SearchIcon(float x, float y, Rgba c)
        {
            G.Outline(new Box(x - 6, y - 6, 10, 10), c, 5, 1.6f);
            Span<(float, float)> handle = [(x + 2.6f, y + 2.6f), (x + 6, y + 6)];
            G.Stroke(handle, 1.6f, c);
        }

        /// A refresh arrow (↻) centered at (x, y): an arc and its head.
        public void RefreshIcon(float x, float y, Rgba c)
        {
            const int n = 14;
            Span<(float, float)> arc = stackalloc (float, float)[n];
            for (int i = 0; i < n; i++)
            {
                float a = (float)(Math.PI * (-0.35 + 1.6 * i / (n - 1)));
                arc[i] = (x + 6 * MathF.Cos(a), y + 6 * MathF.Sin(a));
            }
            G.Stroke(arc, 1.6f, c);
            var (ex, ey) = arc[0];
            Span<(float, float)> head = [(ex - 3.2f, ey - 2.4f), (ex, ey), (ex + 0.6f, ey - 3.6f)];
            G.Stroke(head, 1.6f, c);
        }

        void CheckMark(Box box, Rgba c)
        {
            // An antialiased check in the box's pixels (Gfx.Stroke), as a browser draws one.
            float s = box.W;
            Span<(float, float)> check = [(box.X + s * 0.24f, box.Y + s * 0.52f), (box.X + s * 0.43f, box.Y + s * 0.70f), (box.X + s * 0.77f, box.Y + s * 0.32f)];
            G.Stroke(check, 2f, c);
        }

        /// A switch (36 × 20) for a toggle row; true when it changed `on`.
        public bool Switch(string id, float x, float y, ref bool on, bool enabled = true)
        {
            var b = new Box(x, y, 36, 20);
            bool clicked = enabled ? Clicked(id, UiRules.Target(b), radius: 12) : Disabled(id, b);
            if (clicked) on = !on;
            if (Ax?.Find(id) is { } n) (n.Role, n.Toggled) = (AxRole.Switch, (sbyte)(on ? 1 : 0));
            var look = UiRules.LookFor(enabled, Hot == id, Held(id));
            if (look is UiRules.Look.Hover or UiRules.Look.Pressed) G.Fill(b.Inset(-4), look == UiRules.Look.Pressed ? T.Selected : T.Hover, 14);
            var onTrack = enabled ? (look == UiRules.Look.Pressed ? T.Primary.With(0.8f).Over(T.Window) : T.Primary) : T.Muted;
            var offTrack = look == UiRules.Look.Disabled ? T.Border : look == UiRules.Look.Normal ? T.Control : T.Text2;
            // The knob and the track's color ease to the new state (the state itself is `on`).
            float p = Animate(id, on ? 1 : 0);
            G.Fill(b, UiRules.Mix(offTrack, onTrack, p), 10);
            G.Fill(new Box(x + 2 + 16 * p, y + 2, 16, 16), UiRules.Mix(T.Window, T.PrimaryText, p), 8);
            return clicked;
        }

        /// A slider for the pointer; true when it moved `at` (0 to 1). The number's field beside it
        /// is the keyboard's and the screen reader's.
        public bool Slider(string id, Box b, ref double at)
        {
            bool over = Hover(id, b), moved = false;
            if (over) Cursor = UiRules.CursorFor(UiRules.Element.Clickable);
            if (over && Pressed)
            {
                Active = id;
                Focus = null;
            }
            var track = new Box(b.X + 7, b.Y + b.H / 2 - 2, b.W - 14, 4);
            if (Active == id && Down)
            {
                double to = Math.Clamp((MouseX - track.X) / track.W, 0, 1);
                moved = to != at;
                at = to;
            }
            float knob = track.X + track.W * (float)at;
            G.Fill(track, T.Control, 2);
            G.Fill(track with { W = knob - track.X }, T.Primary, 2);
            var circle = new Box(knob - 7, b.Y + b.H / 2 - 7, 14, 14);
            if (over || Active == id) G.Fill(circle.Inset(-4), Active == id ? T.Selected : T.Hover, 11);
            G.Fill(circle, T.Primary, 7);
            return moved;
        }

        /// Segmented choices; true when the choice changed `index`.
        public bool Segments(string id, Box b, string[] labels, ref int index, bool enabled = true)
        {
            bool changed = false;
            Ax?.Begin(id, AxRole.RadioGroup, b);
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
                if ((enabled ? Clicked(id + "/" + i, seg, group: id, radius: 5) : Disabled(id + "/" + i, seg)) && i != index)
                {
                    index = i;
                    changed = true;
                }
                if (Ax?.Find(id + "/" + i) is { } n) (n.Role, n.Label, n.Toggled, n.Pos, n.Size) = (AxRole.RadioButton, labels[i], (sbyte)(i == index ? 1 : 0), i + 1, labels.Length);
                var look = UiRules.LookFor(enabled, Hot == id + "/" + i, Held(id + "/" + i));
                if (i == index) G.Fill(seg, T.Selected, 5);
                else if (look is UiRules.Look.Hover or UiRules.Look.Pressed) G.Fill(seg, look == UiRules.Look.Pressed ? T.Selected : T.Hover, 5);
                var (tw, th) = G.Measure(labels[i], Face.Medium, 13);
                Quiet(true);
                G.Text(G.Fit(labels[i], Face.Medium, 13, seg.W - 8), seg.X + Math.Max(4, (seg.W - tw) / 2), seg.Y + (seg.H - th) / 2, Face.Medium, 13,
                    i == index ? T.Text : enabled ? T.Text2 : T.Muted);
                Quiet(false);
            }
            Ax?.End();
            return changed;
        }

        /// A one-line text field; true when its text changed. Enter submits (`submitted`). Its
        /// editing (TextEdit): the keys each system's text boxes take, undo and redo, a click
        /// placing the caret (with Shift extending the selection), a drag selecting (scrolling
        /// past the field's edges), a double click selecting a word, a triple click all of it; text
        /// longer than the field scrolls to keep the caret in view; an input method's composition
        /// shows at the caret, underlined.
        public bool Field(string id, Box b, ref string text, string placeholder, out bool submitted, float size = 14, bool search = false)
        {
            submitted = false;
            Focusable(id, b, field: true, radius: 7);
            bool over = Hover(id, b);
            if (over) Cursor = UiRules.CursorFor(UiRules.Element.Text);
            bool focused = Focus == id;
            var e = Edit(id);
            // Text set from outside (the owner cleared or replaced it): its history goes.
            if (e.Text != text) e.Reset(text);
            float tx = search ? b.X + 34 : b.X + 10, right = b.Right - 10, lh = G.LineHeight(Face.Regular, size), ty = b.Y + (b.H - lh) / 2;
            float scroll = focused ? fieldScroll.GetValueOrDefault(id) : 0;
            if (over && Pressed)
            {
                Active = id;
                KeyFocus = id;
                bool was = focused;
                if (!focused) { Focus = id; focused = true; }
                CaretStart = Environment.TickCount64;
                int at = CaretAt(text, MouseX - (tx - scroll), size);
                fieldDrag = null;
                if (Clicks >= 3) e.SelectAll();
                else if (Clicks == 2) e.SelectWordAt(at);
                else
                {
                    e.ClickAt(at, was && (PressMod & Sdl.ModShift) != 0);
                    fieldDrag = id;
                }
            }
            else if (Pressed && focused && !over) { Focus = null; focused = false; }
            else if (fieldDrag == id && Active == id && Down && focused)
            {
                // Dragged past an edge: the text scrolls (up to 24 units a frame).
                float x = Math.Clamp(MouseX, tx - 24, right + 24);
                if (MouseX < tx || MouseX > right) Animating = true;
                e.ClickAt(CaretAt(text, x - (tx - scroll), size), true);
            }
            if (selectAllOn == id) { if (focused) e.SelectAll(); selectAllOn = null; }
            string before = text;
            // A screen reader's value for it (as if typed over the whole text).
            if (axValue is { } set && set.Key == id)
            {
                e.SetText(set.Value);
                axValue = null;
            }
            if (focused)
            {
                // A screen reader's selection (its characters), or its caret at the end.
                if (axSelection is { } sel && sel.Key == id)
                {
                    e.Select(A11yTree.CharToIndex(e.Text, sel.Anchor), A11yTree.CharToIndex(e.Text, sel.Caret));
                    axSelection = null;
                    CaretStart = Environment.TickCount64;
                }
                else if (axCaretToEnd == id) { e.Select(e.Text.Length, e.Text.Length); axCaretToEnd = null; }
                if (axReplace is { } rep && rep.Key == id) { e.Paste(rep.Value); axReplace = null; }
                if (Typed.Length > 0) e.Type(Typed.ToString());
                // (While an input method composes, the keys are its own.)
                if (Composition.Length == 0)
                    foreach (var (key, mod) in Keys)
                        switch (e.Key(key, mod, OperatingSystem.IsMacOS(), Sdl.Clipboard, Sdl.SetClipboard))
                        {
                            case TextEdit.Result.Submit: submitted = true; break;
                            case TextEdit.Result.Leave: Focus = null; break;
                        }
                if (e.Text != before || Keys.Count > 0 || Typed.Length > 0) CaretStart = Environment.TickCount64;
            }
            text = e.Text;
            // What shows: the text, with an input method's composition in place of the selection.
            var (shown, compStart, caretAt) = focused ? e.Composed(Composition, CompositionCursor) : (text, 0, 0);
            bool composing = focused && Composition.Length > 0;
            // The caret kept in view: the text scrolled by as little as it takes.
            float view = right - tx, full = G.Advance(shown, shown.Length, Face.Regular, size);
            if (focused)
            {
                float cx = G.Advance(shown, caretAt, Face.Regular, size);
                if (cx - scroll > view - 2) scroll = cx - view + 2;
                if (cx < scroll) scroll = cx;
                scroll = Math.Clamp(scroll, 0, Math.Max(0, full - view + 2));
                fieldScroll[id] = scroll;
                TextArea = (b, tx - b.X + cx - scroll);
            }
            else fieldScroll.Remove(id);
            float x0 = tx - scroll;
            if (search)
            {
                // A filled search field: a lighter surface, no outline at rest; its boundary the
                // underline (3:1); focused by the pointer a thin outline in the text color.
                G.Fill(b, over && !focused ? T.Selected : T.Hover, 8);
                if (focused) G.Outline(b, T.Text2, 8, 1.5f);
                else G.Fill(new Box(b.X + 8, b.Bottom - 1, b.W - 16, 1), T.Control);
                SearchIcon(b.X + 18, b.Y + b.H / 2, T.Muted);
            }
            else G.Frame(b, focused ? T.Text2 : over ? T.Text2 : T.Control, T.Field, 7, focused ? 1.5f : 1f);
            if (Ax?.Find(id) is { } node) FieldNode(node, id, e, text, placeholder, focused, x0, ty, lh, size);
            Quiet(true);
            G.PushClip(new Box(tx - 4, b.Y, b.Right - 6 - (tx - 4), b.H));
            if (shown.Length == 0)
            {
                placeholder = G.Fit(placeholder, Face.Regular, size, right - tx);
                G.Text(placeholder, tx, ty, Face.Regular, size, T.Muted);
            }
            else
            {
                if (focused && e.HasSelection && !composing)
                {
                    float a = G.Advance(text, e.SelStart, Face.Regular, size), z = G.Advance(text, e.SelEnd, Face.Regular, size);
                    G.Fill(new Box(x0 + a, ty, z - a, lh), T.Ring.With(0.45f));
                }
                G.Text(shown, x0, ty, Face.Regular, size, T.Text);
                if (composing)
                {
                    float a = G.Advance(shown, compStart, Face.Regular, size), z = G.Advance(shown, compStart + Composition.Length, Face.Regular, size);
                    G.Fill(new Box(x0 + a, ty + lh - 1.5f, z - a, 1.5f), T.Text);
                }
            }
            if (focused)
            {
                Animating = true;
                if ((Environment.TickCount64 - CaretStart) % 1000 < 550)
                    G.Fill(new Box(x0 + G.Advance(shown, caretAt, Face.Regular, size), ty + 1, 1.5f, lh - 2), T.Text);
            }
            G.PopClip();
            Quiet(false);
            return text != before;
        }

        TextEdit Edit(string id)
        {
            if (!edits.TryGetValue(id, out var e)) edits[id] = e = new TextEdit();
            return e;
        }

        /// A field's text, selection and scroll as last drawn (the test script's `value:`).
        public (string Text, int Anchor, int Caret, float Scroll)? FieldState(string id) =>
            edits.TryGetValue(id, out var e) ? (e.Text, e.Anchor, e.Caret, fieldScroll.GetValueOrDefault(id)) : null;

        /// A text field's node: named by its placeholder, its text as one run (each character's
        /// place, for a screen reader's caret and word moves), the caret and selection while it
        /// has the typing.
        void FieldNode(AxNode node, string id, TextEdit e, string text, string placeholder, bool focused, float tx, float ty, float lh, float size)
        {
            node.Role = AxRole.TextInput;
            node.Label = placeholder;
            node.Focusable = true;
            node.Clickable = true;
            float width = Math.Max(1, G.Advance(text, text.Length, Face.Regular, size));
            if (Ax!.Add(id + "#run", AxRole.TextRun, new Box(tx, ty, width, lh)) is not { } run) return;
            run.ParentKey = id;
            if (!runs.TryGetValue(id, out var cached) || cached.Text != text || cached.Size != size || cached.Scale != G.Scale)
            {
                var fresh = new AxNode { Key = run.Key };
                A11yTree.FillRun(fresh, text, n => G.Advance(text, n, Face.Regular, size));
                runs[id] = cached = (text, size, G.Scale, fresh);
            }
            (run.Value, run.CharLengths, run.CharPositions, run.CharWidths, run.WordStarts) =
                (cached.Run.Value, cached.Run.CharLengths, cached.Run.CharPositions, cached.Run.CharWidths, cached.Run.WordStarts);
            if (focused) (node.Anchor, node.Caret) = (A11yTree.IndexToChar(text, Math.Min(e.Anchor, text.Length)), A11yTree.IndexToChar(text, Math.Min(e.Caret, text.Length)));
        }

        /// The text fields' runs as last measured (by the field's id).
        readonly Dictionary<string, (string Text, float Size, float Scale, AxNode Run)> runs = new();

        public bool Editing => Focus != null;

        /// The caret's place nearest `x` units from the text's start (on a cluster's edge).
        int CaretAt(string text, float x, float size)
        {
            if (x <= 0 || text.Length == 0) return 0;
            // The last offset at or left of x (the advance grows with the offset), then the nearer edge.
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (G.Advance(text, mid, Face.Regular, size) <= x) lo = mid;
                else hi = mid - 1;
            }
            int left = TextEdit.Snap(text, lo), next = TextEdit.NextCluster(text, left);
            if (left == text.Length) return left;
            float a = G.Advance(text, left, Face.Regular, size), z = G.Advance(text, next, Face.Regular, size);
            return x - a < z - x ? left : next;
        }

        /// A scrolled area moved by `by` at its next frame (a part of it brought into view).
        public void ScrollBy(string id, float by) => scrollBy[id] = scrollBy.GetValueOrDefault(id) + by;

        /// A scrolled area: its offset for `content` high in `view`, moved by the wheel over it.
        public float Scroll(string id, Box view, float content)
        {
            float max = Math.Max(0, content - view.H);
            scrolls.TryGetValue(id, out var y);
            if (Over(view) && Wheel != 0) y -= Wheel * 48;
            // The keyboard's focus moved off the view last frame: brought into it.
            if (scrollBy.Remove(id, out var by)) y += by;
            // A selection dragged past the view's edge scrolls it.
            if (selDragging && selScroll == id && Down)
            {
                if (MouseY > view.Bottom) { y += Math.Min(24, (MouseY - view.Bottom) * 0.5f + 2); Animating = true; }
                else if (MouseY < view.Y) { y -= Math.Min(24, (view.Y - MouseY) * 0.5f + 2); Animating = true; }
            }
            scrolling = id;
            y = Math.Clamp(y, 0, max);
            if (max > 0)
            {
                // The scrollbar: its thumb dragged, or a press on its track moves the thumb's
                // middle there and drags from it. The press is the bar's, not the rows' under it.
                string bar = "scrollbar:" + id;
                float barH = Math.Max(24, view.H * view.H / content), travel = view.H - barH;
                var track = new Box(view.Right - 12, view.Y, 12, view.H);
                float barY = view.Y + travel * (y / max);
                bool over = Hover(bar, track);
                if (over && Pressed)
                {
                    Active = bar;
                    barGrab = MouseY >= barY && MouseY < barY + barH ? MouseY - barY : barH / 2;
                    Pressed = false;
                }
                if (Active == bar && Down && travel > 0)
                {
                    y = Math.Clamp((MouseY - barGrab - view.Y) / travel * max, 0, max);
                    barY = view.Y + travel * (y / max);
                }
                bool wide = over || Active == bar;
                G.Fill(wide ? new Box(view.Right - 9, barY, 7, barH) : new Box(view.Right - 6, barY, 4, barH), T.Ring.With(wide ? 0.85f : 0.6f), wide ? 3.5f : 2);
            }
            scrolls[id] = y;
            Ax?.Scroll(id, view, y, max);
            return y;
        }

        float barGrab;

        public void ResetScroll(string id) => scrolls.Remove(id);
    }
}
