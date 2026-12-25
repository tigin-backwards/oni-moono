#nullable enable
using System;
using System.Collections.Generic;

namespace OniMoono.Host.Launcher
{
    /// How the launcher's search matches (docs/LAUNCHER.md, "Search"): every word of the query
    /// somewhere in the text, in any order and whatever the case, as the in-game Moono Tweaks
    /// screen's search. Plain .NET: the tests compile it in.
    internal static class SearchMatch
    {
        /// 2: every word is in the title; 1: in the title or the rest; 0: no match (or no words).
        public static int Rank(string query, string title, string rest = "")
        {
            int rank = 0;
            foreach (var word in Words(query))
            {
                bool titled = title.Contains(word, StringComparison.OrdinalIgnoreCase);
                if (!titled && !rest.Contains(word, StringComparison.OrdinalIgnoreCase)) return 0;
                rank = titled && rank != 1 ? 2 : 1;
            }
            return rank;
        }

        /// Where the query's words are in a text, in order, those that touch as one.
        public static List<(int From, int To)> Marks(string query, string text)
        {
            var found = new List<(int From, int To)>();
            foreach (var word in Words(query))
                for (int at = 0; (at = text.IndexOf(word, at, StringComparison.OrdinalIgnoreCase)) >= 0; at += word.Length)
                    found.Add((at, at + word.Length));
            found.Sort();
            var marks = new List<(int From, int To)>();
            foreach (var (from, to) in found)
                if (marks.Count > 0 && from <= marks[^1].To) marks[^1] = (marks[^1].From, Math.Max(marks[^1].To, to));
                else marks.Add((from, to));
            return marks;
        }

        // (By any white space: a Japanese keyboard's is U+3000.)
        static string[] Words(string query) => query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }
}
