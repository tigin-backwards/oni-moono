#nullable enable
using System;
using System.Collections.Generic;

namespace OniMoono.Host.Launcher
{
    /// Typing on a list's row (Ui.Named), as in a file manager: to the next row whose name begins
    /// with what was typed, a pause starting over; one letter again and again goes through the
    /// names that begin with it.
    internal sealed class NameTyping
    {
        const long Pause = 1000;
        string typed = "";
        long last;

        public bool Going(long now) => typed.Length > 0 && now - last < Pause;

        public void Clear() => typed = "";

        /// The row to go to from the one at `at` (-1: none), or -1. Case doesn't count, nor what
        /// a name has before its first letter or digit ("[Beta] ").
        public int Next(IReadOnlyList<string> names, int at, char c, long now)
        {
            if (!Going(now)) typed = "";
            typed += c;
            last = now;
            bool one = typed.Trim(typed[0]).Length == 0;
            var find = one ? typed[..1] : typed;
            // (A longer name typed stays on the row that still has it.)
            int from = Math.Max(at, 0) + (one && at >= 0 ? 1 : 0);
            for (int i = 0; i < names.Count; i++)
            {
                int row = (from + i) % names.Count;
                var name = names[row].AsSpan();
                while (name.Length > 0 && !char.IsLetterOrDigit(name[0])) name = name[1..];
                if (name.StartsWith(find, StringComparison.CurrentCultureIgnoreCase)) return row;
            }
            return -1;
        }
    }
}
