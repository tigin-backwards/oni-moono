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
        public (float W, float H) SelectableText(string id, string text, float x, float y, Face face, float size, Rgba color, float wrap = 0)
        {
            if (text.Length == 0) return G.Text(text, x, y, face, size, color, wrap);
            var (w, h) = G.Measure(text, face, size, wrap);
            var box = new Box(x, y, w, h);
            Boxes[id] = box;
            // A label (a heading when large: a page's or a dialog's title) that reads its text.
            if (Node(id, size >= 20 ? AxRole.Heading : AxRole.Label, box) is { } n)
            {
                if (n.Role == AxRole.Heading) { n.Label = text; n.Level = size >= 24 ? 1 : 2; }
                else n.Value = text;
            }
            bool over = Over(box) && (Active == null || Active == id);
            if (over && Hot == null) Cursor = UiRules.CursorFor(UiRules.Element.Text);
            if (over && Pressed && Active == null)
            {
                Active = id;
                selPressedElsewhere = false;
                int at = G.OffsetAt(text, face, size, wrap, MouseX - x, MouseY - y);
                (selId, selText, selAnchor, selCaret, selDragging, selScroll) = (id, text, at, at, true, scrolling);
                if (Clicks >= 2)
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(text);
                    (selAnchor, selCaret) = Clicks == 2 ? Around(bytes, at, word: true) : Around(bytes, at, word: false);
                    selDragging = false;
                }
            }
            else if (selDragging && selId == id && Down)
                selCaret = G.OffsetAt(text, face, size, wrap, MouseX - x, MouseY - y);
            if (selId == id)
            {
                selText = text;
                if (selCaret != selAnchor)
                    G.FillRange(text, face, size, wrap, Math.Min(selAnchor, selCaret), Math.Max(selAnchor, selCaret), x, y, T.Ring.With(0.5f));
            }
            Quiet(true);
            var drawn = G.Text(text, x, y, face, size, color, wrap);
            Quiet(false);
            return drawn;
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
        int caret, anchor;
        readonly Dictionary<string, float> scrolls = new();
        /// Where each widget was drawn this frame (by id): the test script's clicks aim there.
        public readonly Dictionary<string, Box> Boxes = new();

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
            Animating = false;
            ring = null;
            scrolling = null;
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
            caret = anchor = 0;
            CaretStart = Environment.TickCount64;
        }

        void MoveTo((string Id, string Group, bool Field) to)
        {
            KeyFocus = to.Id;
            KeyboardUsed = true;
            reveal = to.Id;
            Focus = to.Field ? to.Id : null;
            if (to.Field) CaretStart = Environment.TickCount64;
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
                G.Ring(r.B, T.Text, r.Radius);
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
            if (!Down) Active = null;
        }

        bool Over(Box b) => b.Contains(MouseX, MouseY) && (G.Clip is not { } c || c.Contains(MouseX, MouseY))
            && (InPopup || Popup is not { } p || !p.Contains(MouseX, MouseY));

        /// A menu open over the page, drawn after it (set before the page's widgets, each frame):
        /// the widgets under it don't take the pointer; the menu's own draw with InPopup set.
        public Box? Popup;
        public bool InPopup;

        /// The pointer over `b`, and nothing pressed elsewhere.
        public bool Hover(string id, Box b)
        {
            Boxes[id] = b;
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
                    Typed.Append(a.Value);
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
            var c = color ?? T.Text2;
            if (look != UiRules.Look.Normal) c = T.Text;
            Quiet(true);
            G.Text(text, x, y, face, size, c);
            Quiet(false);
            if (look != UiRules.Look.Normal || Focused(id)) G.Fill(new Box(x, y + h - 2, w, look == UiRules.Look.Pressed ? 2 : 1), c);
            return clicked;
        }

        /// A check box (18 px) with its label right of it; true when it changed `on`.
        public bool Check(string id, float x, float y, ref bool on, string label = "", bool enabled = true, float size = 14, bool focusable = true)
        {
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
            if (label.Length > 0) G.Text(label, x + 26, y + (h - lh) / 2, Face.Regular, size, enabled ? T.Text2 : T.Muted);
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

        /// A one-line text field; true when its text changed. Enter submits (`submitted`).
        public bool Field(string id, Box b, ref string text, string placeholder, out bool submitted, float size = 14, bool search = false)
        {
            submitted = false;
            Focusable(id, b, field: true, radius: 7);
            bool over = Hover(id, b);
            if (over) Cursor = UiRules.CursorFor(UiRules.Element.Text);
            bool focused = Focus == id;
            if (over && Pressed)
            {
                Active = id;
                KeyFocus = id;
                if (!focused) { Focus = id; focused = true; caret = anchor = text.Length; CaretStart = Environment.TickCount64; }
                else caret = anchor = CaretAt(text, MouseX - (b.X + (search ? 34 : 10)), size);
            }
            else if (Pressed && focused && !over) { Focus = null; focused = false; }
            string before = text;
            // A screen reader's value for it (as if typed over the whole text).
            if (axValue is { } set && set.Key == id)
            {
                text = set.Value;
                caret = anchor = text.Length;
                axValue = null;
            }
            if (focused)
            {
                caret = Math.Clamp(caret, 0, text.Length);
                anchor = Math.Clamp(anchor, 0, text.Length);
                // A screen reader's selection (its characters), or its caret at the end.
                if (axSelection is { } sel && sel.Key == id)
                {
                    (anchor, caret) = (A11yTree.CharToIndex(text, sel.Anchor), A11yTree.CharToIndex(text, sel.Caret));
                    axSelection = null;
                    CaretStart = Environment.TickCount64;
                }
                else if (axCaretToEnd == id) { caret = anchor = text.Length; axCaretToEnd = null; }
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
            float tx = b.X + 10, lh = G.LineHeight(Face.Regular, size), ty = b.Y + (b.H - lh) / 2;
            if (search)
            {
                // A filled search field: a lighter surface, no outline at rest; its boundary the
                // underline (3:1); focused by the pointer a thin outline in the text color.
                G.Fill(b, over && !focused ? T.Selected : T.Hover, 8);
                if (focused) G.Outline(b, T.Text2, 8, 1.5f);
                else G.Fill(new Box(b.X + 8, b.Bottom - 1, b.W - 16, 1), T.Control);
                SearchIcon(b.X + 18, b.Y + b.H / 2, T.Muted);
                tx = b.X + 34;
            }
            else G.Frame(b, focused ? T.Text2 : over ? T.Text2 : T.Control, T.Field, 7, focused ? 1.5f : 1f);
            if (Ax?.Find(id) is { } node) FieldNode(node, id, text, placeholder, focused, tx, ty, lh, size);
            Quiet(true);
            G.PushClip(new Box(tx - 4, b.Y, b.Right - 6 - (tx - 4), b.H));
            placeholder = G.Fit(placeholder, Face.Regular, size, b.Right - 10 - tx);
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
            Quiet(false);
            return text != before;
        }

        /// A text field's node: named by its placeholder, its text as one run (each character's
        /// place, for a screen reader's caret and word moves), the caret and selection while it
        /// has the typing.
        void FieldNode(AxNode node, string id, string text, string placeholder, bool focused, float tx, float ty, float lh, float size)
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
            if (focused) (node.Anchor, node.Caret) = (A11yTree.IndexToChar(text, Math.Min(anchor, text.Length)), A11yTree.IndexToChar(text, Math.Min(caret, text.Length)));
        }

        /// The text fields' runs as last measured (by the field's id).
        readonly Dictionary<string, (string Text, float Size, float Scale, AxNode Run)> runs = new();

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
