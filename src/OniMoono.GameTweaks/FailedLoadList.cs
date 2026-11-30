using System;
using System.Collections.Generic;
using System.Text;

namespace OniMoono.GameTweaks
{
    /// The failed-load dialog's list (FailedLoadDialog), plain .NET so the unit tests compile it
    /// in: the prefab IDs SaveManager.Load could not find, read from its warnings, and the body
    /// that names them.
    public static class FailedLoadList
    {
        /// How many IDs the dialog names before "and N more".
        public const int Shown = 8;

        const string Marker = "Could not find prefab '";

        /// The prefab ID in SaveManager.Load's warning ("Could not find prefab 'X'", after the
        /// log's time stamp), else null.
        public static string PrefabOf(string message)
        {
            if (message == null) return null;
            int start = message.IndexOf(Marker, StringComparison.Ordinal);
            if (start < 0) return null;
            start += Marker.Length;
            int end = message.IndexOf('\'', start);
            return end > start ? message.Substring(start, end - start) : null;
        }

        /// The list's lines: one bulleted line per ID (Shorten), the first Shown of them (all of them when
        /// only one more would be cut), then `more` ("and {0} more") with the rest's count.
        public static List<string> Lines(IReadOnlyList<string> ids, string more)
        {
            var lines = new List<string>();
            int shown = ids.Count > Shown + 1 ? Shown : ids.Count;
            for (int i = 0; i < shown; i++) lines.Add(Bullet + Shorten(ids[i]));
            if (shown < ids.Count) lines.Add(string.Format(more, ids.Count - shown));
            return lines;
        }

        /// The dialog's text: `intro` centered as the dialog has it, and the list's lines under it
        /// left-aligned (TMP rich text). The message's rect is as wide as its widest line and sits
        /// in the middle of the dialog, so the list is one block there with its bullets lined up.
        /// `unnamed` when there are no IDs.
        public static string Body(IReadOnlyList<string> ids, string intro, string unnamed, string more)
        {
            if (ids.Count == 0) return unnamed;
            var text = new StringBuilder(intro).Append("\n<align=left>");
            var lines = Lines(ids, more);
            for (int i = 0; i < lines.Count; i++) text.Append(i == 0 ? "" : "\n").Append(lines[i]);
            return text.Append("</align>").ToString();
        }

        /// A bulleted line's start: a no-break space, so an ID too wide for its line wraps with
        /// its bullet rather than leaving it alone above.
        public const string Bullet = "•\u00A0";

        /// The longest ID shown whole: a longer one would wrap in the dialog.
        public const int Longest = 36;

        /// `id` with its middle left out for an ellipsis when it is longer than Longest, more of
        /// its start kept than of its end.
        public static string Shorten(string id)
        {
            if (id.Length <= Longest) return id;
            int keep = Longest - 1, head = (keep + 1) / 2;
            return id.Substring(0, head) + "…" + id.Substring(id.Length - (keep - head));
        }
    }
}
