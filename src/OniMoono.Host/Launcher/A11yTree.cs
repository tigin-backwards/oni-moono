#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OniMoono.Host.Launcher
{
    /// AccessKit's roles the launcher uses (accesskit.h's accesskit_role values).
    internal enum AxRole : byte
    {
        Unknown = 0, TextRun = 1, Label = 3, Link = 5, ListItem = 7, TreeItem = 9, MenuItem = 11, CheckBox = 15, RadioButton = 16,
        TextInput = 17, Button = 18, List = 24, Switch = 29, Menu = 30, Dialog = 66, Group = 78, Heading = 80,
        MenuItemRadio = 95, ProgressIndicator = 101, RadioGroup = 102, ScrollView = 108, Status = 116, Tab = 120,
        TabList = 121, Tree = 129, Window = 133,
    }

    /// One node of the accessibility tree as a frame drew it: what a screen reader reads of a
    /// widget (its role, name, state and box in the window's logical units) and what it can do.
    internal sealed class AxNode
    {
        public required string Key;
        public AxRole Role;
        public Box Bounds;
        public string? Label, Value, Description;
        public bool Disabled, Focusable, Clickable, Modal, InScroll;
        /// -1: not set; 0 or 1.
        public sbyte Toggled = -1, Selected = -1, Expanded = -1;
        public int Level, Pos, Size;
        public float ScrollY = -1, ScrollMax;
        public int Parent = -1;
        public string? ParentKey;
        public readonly List<int> Children = new();
        /// A text field's run (Role TextRun): each character's UTF-8 length, its left edge and
        /// width from the run's left, the characters that start words; the field's selection in
        /// the run's characters (anchor, caret: -1 when not focused).
        public byte[]? CharLengths, WordStarts;
        public float[]? CharPositions, CharWidths;
        public int Anchor = -1, Caret = -1;

        /// Same as `o` for the screen reader (children compared by key), so not sent again.
        public bool Same(AxNode o, List<AxNode> mine, List<AxNode> theirs)
        {
            if (Role != o.Role || Bounds != o.Bounds || Label != o.Label || Value != o.Value || Description != o.Description || Disabled != o.Disabled
                || Focusable != o.Focusable || Clickable != o.Clickable || Modal != o.Modal || InScroll != o.InScroll || Toggled != o.Toggled
                || Selected != o.Selected || Expanded != o.Expanded || Level != o.Level || Pos != o.Pos || Size != o.Size || ScrollY != o.ScrollY
                || ScrollMax != o.ScrollMax || Anchor != o.Anchor || Caret != o.Caret || Children.Count != o.Children.Count)
                return false;
            for (int i = 0; i < Children.Count; i++)
                if (mine[Children[i]].Key != theirs[o.Children[i]].Key) return false;
            return Eq(CharLengths, o.CharLengths) && Eq(WordStarts, o.WordStarts) && Eq(CharPositions, o.CharPositions) && Eq(CharWidths, o.CharWidths);
        }

        static bool Eq<T>(T[]? a, T[]? b) where T : IEquatable<T> => a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);
    }

    /// The launcher's accessibility tree, built again each frame from the widgets drawn (Ui, Gfx)
    /// while a screen reader or another assistive client is active (AccessKitAdapter): nothing is
    /// built otherwise. Widgets add their nodes as they draw; text drawn inside a widget's box
    /// names it (its first text the name, the rest its description), text elsewhere becomes a
    /// label. Containers (the sidebar's pages, a scrolled list, a dialog) hold what is drawn while
    /// they are open: groups by Begin and End, a scroll view while the clip it set is pushed. A
    /// list's or tree's row holds the controls drawn inside it.
    internal sealed class A11yTree
    {
        public List<AxNode> Nodes = new();
        readonly Dictionary<string, int> byKey = new();
        readonly List<int> containers = new();
        /// Per open container: the last row (ListItem, TreeItem) added in it.
        readonly List<int> rows = new();
        /// The clip stack's entries: the container each push opened (-1: none).
        readonly List<int> clips = new();
        int pendingScroll = -1;
        Box pendingScrollBox;
        int lastWidget = -1;
        /// Text drawn while above 0 is not read (a widget's own label, decoration).
        public int Mute;
        /// Under a dialog: the page adds nothing.
        public bool Inert;
        public string Title = "Moono";
        public float Width, Height, Scale = 1;

        public void Begin(float width, float height, float scale)
        {
            Nodes = new List<AxNode>(Nodes.Count + 16);
            byKey.Clear();
            containers.Clear();
            rows.Clear();
            clips.Clear();
            pendingScroll = lastWidget = -1;
            Mute = 0;
            Inert = false;
            (Width, Height, Scale) = (width, height, scale);
            // The window, the root (index 0, key "").
            Nodes.Add(new AxNode { Key = "", Role = AxRole.Window, Bounds = new Box(0, 0, width, height), Label = Title });
            byKey[""] = 0;
        }

        /// The root alone: the tree before the first frame built one.
        public static List<AxNode> Empty(string title) => [new AxNode { Key = "", Role = AxRole.Window, Label = title }];

        bool Off => Inert;

        public AxNode? Find(string key) => byKey.TryGetValue(key, out var i) ? Nodes[i] : null;

        static bool IsContainer(AxRole r) => r is AxRole.Window or AxRole.ScrollView or AxRole.Dialog or AxRole.Group or AxRole.TabList or AxRole.RadioGroup
            or AxRole.List or AxRole.Tree or AxRole.Menu;

        static bool IsRow(AxRole r) => r is AxRole.ListItem or AxRole.TreeItem;

        /// A node for the widget `key` (the one already added this frame, its box updated).
        public AxNode? Add(string key, AxRole role, Box b, string? label = null)
        {
            if (Off) return null;
            if (byKey.TryGetValue(key, out var have))
            {
                var n = Nodes[have];
                n.Bounds = b;
                if (label != null) n.Label = label;
                return n;
            }
            int parent = containers.Count > 0 ? containers[^1] : 0;
            // Inside the open container's last row (a mod's check box, a colony's parts): its child.
            if (rows.Count > 0 && rows[^1] >= 0)
            {
                // (By its middle: a control's hit box may reach past the row's edge.)
                var row = Nodes[rows[^1]];
                if (row.Bounds.Contains(b.X + b.W / 2, b.Y + b.H / 2) && row.Bounds != b)
                    parent = rows[^1];
            }
            var node = new AxNode { Key = key, Role = role, Bounds = b, Label = label, Parent = parent, InScroll = InScrollView(parent) };
            int index = Nodes.Count;
            Nodes.Add(node);
            byKey[key] = index;
            if (parent >= 0) Nodes[parent].Children.Add(index);
            if (IsRow(role) && rows.Count > 0) rows[^1] = index;
            if (!IsContainer(role) && role != AxRole.Label && role != AxRole.Heading && role != AxRole.TextRun) lastWidget = index;
            return node;
        }

        /// A node made a row after it was added (Ui.Mark): what follows inside it is its child.
        public void BecameRow(AxNode n)
        {
            if (IsRow(n.Role) && rows.Count > 0 && byKey.TryGetValue(n.Key, out int index) && Nodes[index].Parent == (containers.Count > 0 ? containers[^1] : 0))
                rows[^1] = index;
        }

        bool InScrollView(int parent)
        {
            for (int p = parent; p >= 0; p = Nodes[p].Parent)
                if (Nodes[p].Role == AxRole.ScrollView) return true;
            return false;
        }

        /// A group (the pages, a dialog, the choices of a row) holding what is added until End.
        public void Begin(string key, AxRole role, Box b, string? label = null)
        {
            var n = Add(key, role, b, label);
            containers.Add(n == null ? (containers.Count > 0 ? containers[^1] : 0) : byKey[key]);
            rows.Add(-1);
        }

        public void End()
        {
            if (containers.Count == 0) return;
            int index = containers[^1];
            containers.RemoveAt(containers.Count - 1);
            rows.RemoveAt(rows.Count - 1);
            // A dialog's box: what it holds.
            if (index >= 0 && Nodes[index].Role == AxRole.Dialog && Nodes[index].Children.Count > 0)
            {
                var n = Nodes[index];
                float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                foreach (var c in n.Children)
                {
                    var cb = Nodes[c].Bounds;
                    (x0, y0, x1, y1) = (Math.Min(x0, cb.X), Math.Min(y0, cb.Y), Math.Max(x1, cb.Right), Math.Max(y1, cb.Bottom));
                }
                n.Bounds = new Box(x0 - 24, y0 - 22, x1 - x0 + 48, y1 - y0 + 44);
                n.Label ??= n.Children.Select(c => Nodes[c]).FirstOrDefault(c => c.Role == AxRole.Heading)?.Label;
            }
        }

        /// A scroll view: the container of what is drawn while its clip (the view) is pushed next.
        public void Scroll(string key, Box view, float offset, float max)
        {
            var n = Add("scroll:" + key, AxRole.ScrollView, view);
            if (n == null) return;
            (n.ScrollY, n.ScrollMax) = (offset, max);
            pendingScroll = byKey[n.Key];
            pendingScrollBox = view;
        }

        public void ClipPushed(Box b)
        {
            if (pendingScroll >= 0 && pendingScrollBox == b && !Off)
            {
                containers.Add(pendingScroll);
                rows.Add(-1);
                clips.Add(pendingScroll);
            }
            else clips.Add(-1);
            pendingScroll = -1;
        }

        public void ClipPopped()
        {
            if (clips.Count == 0) return;
            int c = clips[^1];
            clips.RemoveAt(clips.Count - 1);
            if (c >= 0 && containers.Count > 0 && containers[^1] == c)
            {
                containers.RemoveAt(containers.Count - 1);
                rows.RemoveAt(rows.Count - 1);
            }
        }

        /// Text drawn at (x, y): the name (or the description) of the widget whose box holds it,
        /// else a label (a heading when large).
        public void Text(string text, Box b, float size)
        {
            if (Off || Mute > 0 || text.Length == 0) return;
            bool words = false;
            foreach (var c in text)
                if (char.IsLetterOrDigit(c)) { words = true; break; }
            if (!words) return;
            float px = b.X + Math.Min(2, b.W / 2), py = b.Y + Math.Min(2, b.H / 2);
            for (int i = lastWidget; i >= 0; i = Nodes[i].Parent)
            {
                var n = Nodes[i];
                if (IsContainer(n.Role)) break;
                if (!n.Bounds.Contains(px, py)) continue;
                if (n.Label == null) n.Label = text;
                else if (n.Label != text && n.Description?.Contains(text, StringComparison.Ordinal) != true)
                    n.Description = n.Description == null ? text : n.Description + ", " + text;
                return;
            }
            int parent = containers.Count > 0 ? containers[^1] : 0;
            string key = Nodes[parent].Key + "/text:" + text;
            if (byKey.ContainsKey(key)) key += "#" + Nodes.Count;
            var label = Add(key, size >= 20 ? AxRole.Heading : AxRole.Label, b);
            if (label == null) return;
            if (label.Role == AxRole.Heading) label.Label = text;
            else label.Value = text;
        }

        /// The node's parent named by its key instead (a save under its colony); applied at Finish.
        public void Reparent(string key, string parentKey)
        {
            if (Find(key) is { } n) n.ParentKey = parentKey;
        }

        /// After the frame: the explicit parents applied. The focus: `focusKey`'s node, else the
        /// window ("").
        public string Finish(string? focusKey)
        {
            foreach (var n in Nodes)
            {
                if (n.ParentKey == null || !byKey.TryGetValue(n.ParentKey, out var p)) continue;
                int self = byKey[n.Key];
                // (Never under itself or its own descendants.)
                bool loop = false;
                for (int a = p; a >= 0; a = Nodes[a].Parent) if (a == self) { loop = true; break; }
                if (loop || n.Parent == p) continue;
                if (n.Parent >= 0) Nodes[n.Parent].Children.Remove(self);
                n.Parent = p;
                Nodes[p].Children.Add(self);
            }
            return focusKey != null && byKey.ContainsKey(focusKey) ? focusKey : "";
        }

        /// A text field's run: its characters (runes) with their UTF-8 lengths, left edges and
        /// widths, and where words start, from `advance` (the x after a count of UTF-16 chars).
        public static void FillRun(AxNode run, string text, Func<int, float> advance)
        {
            var lengths = new List<byte>();
            var positions = new List<float>();
            var widths = new List<float>();
            var starts = new List<byte>();
            float left = 0;
            int at = 0, index = 0;
            bool lastSpace = true;
            foreach (var rune in text.EnumerateRunes())
            {
                int next = at + rune.Utf16SequenceLength;
                float right = advance(next);
                lengths.Add((byte)rune.Utf8SequenceLength);
                positions.Add(left);
                widths.Add(Math.Max(0, right - left));
                bool space = Rune.IsWhiteSpace(rune);
                if (!space && lastSpace && index < 256) starts.Add((byte)index);
                lastSpace = space;
                left = right;
                at = next;
                index++;
            }
            run.Value = text;
            run.CharLengths = lengths.ToArray();
            run.CharPositions = positions.ToArray();
            run.CharWidths = widths.ToArray();
            run.WordStarts = starts.ToArray();
        }

        /// The UTF-16 index of a run's character index in `text`, and back.
        public static int CharToIndex(string text, int chars)
        {
            int at = 0, n = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                if (n++ >= chars) break;
                at += rune.Utf16SequenceLength;
            }
            return Math.Min(at, text.Length);
        }

        public static int IndexToChar(string text, int index)
        {
            int at = 0, n = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                if (at >= index) break;
                at += rune.Utf16SequenceLength;
                n++;
            }
            return n;
        }
    }
}
