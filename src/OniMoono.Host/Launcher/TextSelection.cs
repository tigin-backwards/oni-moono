#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace OniMoono.Host.Launcher
{
    /// A selection in the window's read-only texts (Ui.SelectableText and Formatted), from one
    /// text to another as on a web page: its ends are a text and a byte (UTF-8) in it, and the
    /// texts between are the ones drawn between them, in the order they are drawn (the reading
    /// order). It stays in the part of the window it began in: the sidebar, the page, a panel or
    /// a dialog.
    internal sealed class TextSelection
    {
        /// A text drawn: its part of the window, id, what it says, and the box it shows in.
        /// `Full`: the whole text where it shows cut with an ellipsis (Ui.CutText).
        internal readonly record struct Piece(string Part, string Id, string Text, Box Box, string? Full = null);

        /// The texts as last drawn, in that order.
        IReadOnlyList<Piece> pieces = [];
        int anchorPiece = -1, caretPiece = -1;

        public string? AnchorId { get; private set; }
        public string? CaretId { get; private set; }
        public int Anchor { get; private set; }
        public int Caret { get; private set; }
        /// The part of the window the selection is in.
        public string? Part { get; private set; }

        public bool Any => AnchorId != null;
        public bool Empty => AnchorId == null || AnchorId == CaretId && Anchor == Caret;

        public void Clear() => (AnchorId, CaretId, Part, Anchor, Caret, anchorPiece, caretPiece) = (null, null, null, 0, 0, -1, -1);

        /// A selection within one text (a press: `from` = `to`).
        public void Set(string part, string id, int from, int to)
        {
            (Part, AnchorId, CaretId, Anchor, Caret) = (part, id, id, from, to);
            anchorPiece = caretPiece = Find(id);
        }

        /// The selection's moving end.
        public void To(string id, int at)
        {
            (CaretId, Caret) = (id, at);
            caretPiece = Find(id);
        }

        int Find(string? id)
        {
            for (int i = 0; i < pieces.Count; i++)
                if (pieces[i].Id == id && pieces[i].Part == Part) return i;
            return -1;
        }

        /// The texts drawn this frame. A selection with an end that is no longer there goes.
        public void Drawn(IReadOnlyList<Piece> drawn)
        {
            pieces = drawn;
            if (AnchorId == null) return;
            (anchorPiece, caretPiece) = (Find(AnchorId), Find(CaretId));
            if (anchorPiece < 0 || caretPiece < 0) Clear();
        }

        /// The bytes selected of the text `id` (`length` long), or null.
        public (int From, int To)? Of(string part, string id, int length)
        {
            if (Empty || part != Part) return null;
            int from, to;
            if (AnchorId == CaretId)
            {
                if (id != AnchorId) return null;
                (from, to) = (Math.Min(Anchor, Caret), Math.Max(Anchor, Caret));
            }
            else
            {
                int at = Find(id);
                if (at < 0 || anchorPiece < 0 || caretPiece < 0) return null;
                var (first, start, last, end) = anchorPiece < caretPiece ? (anchorPiece, Anchor, caretPiece, Caret) : (caretPiece, Caret, anchorPiece, Anchor);
                if (at < first || at > last) return null;
                (from, to) = (at == first ? start : 0, at == last ? end : length);
            }
            (from, to) = (Math.Clamp(from, 0, length), Math.Clamp(to, 0, length));
            return to > from ? (from, to) : null;
        }

        /// What is copied: the selected texts, each on a line of its own but for those drawn side
        /// by side, which a space divides.
        public string Copied()
        {
            var copied = new StringBuilder();
            Box? before = null;
            foreach (var p in pieces)
            {
                var bytes = Encoding.UTF8.GetBytes(p.Text);
                if (Of(p.Part, p.Id, bytes.Length) is not var (from, to)) continue;
                if (before is { } b)
                {
                    bool beside = Math.Min(b.Bottom, p.Box.Bottom) - Math.Max(b.Y, p.Box.Y) > Math.Min(b.H, p.Box.H) / 2;
                    if (!beside) copied.Append('\n');
                    else if (copied.Length > 0 && !char.IsWhiteSpace(copied[^1])) copied.Append(' ');
                }
                copied.Append(p.Full == null ? Encoding.UTF8.GetString(bytes, from, to - from)
                    : Whole(p.Text, p.Full, Encoding.UTF8.GetCharCount(bytes, 0, from), Encoding.UTF8.GetCharCount(bytes, 0, to)));
                before = p.Box;
            }
            return copied.ToString();
        }

        /// What `from` to `to` of a cut text stands for in the whole one: the ellipsis for what it
        /// left out.
        public static string Whole(string shown, string full, int from, int to)
        {
            for (int k = shown.IndexOf('…'); k >= 0; k = shown.IndexOf('…', k + 1))
            {
                if (!full.StartsWith(shown[..k], StringComparison.Ordinal) || !full.EndsWith(shown[(k + 1)..], StringComparison.Ordinal)) continue;
                int start = from <= k ? from : full.Length - (shown.Length - from), end = to <= k ? to : full.Length - (shown.Length - to);
                return end > start ? full[start..end] : "";
            }
            return shown[from..to];
        }

        /// The text a drag at (x, y) is in, or the nearest one of the selection's part: the
        /// closest line up or down first, then the closest across it. `seen`: where each text can be
        /// seen (its box within the scrolled view; empty when scrolled out).
        public int Nearest(IReadOnlyList<Box> seen, float x, float y)
        {
            int best = -1;
            float bestDown = float.MaxValue, bestAcross = float.MaxValue;
            for (int i = 0; i < pieces.Count && i < seen.Count; i++)
            {
                var b = seen[i];
                if (pieces[i].Part != Part || b.W <= 0 || b.H <= 0) continue;
                float down = Math.Max(0, Math.Max(b.Y - y, y - b.Bottom)), across = Math.Max(0, Math.Max(b.X - x, x - b.Right));
                if (down < bestDown || down == bestDown && across < bestAcross) (best, bestDown, bestAcross) = (i, down, across);
            }
            return best;
        }
    }
}
