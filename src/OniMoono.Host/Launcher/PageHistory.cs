#nullable enable
using System.Collections.Generic;

namespace OniMoono.Host.Launcher
{
    /// The pages gone through, for Back and Forward (docs/LAUNCHER.md, "Back and forward"), as a
    /// browser keeps them: going to a page after going back drops the ones ahead. Each keeps how
    /// it was left.
    internal sealed class PageHistory
    {
        /// A page and how it was: `Add`, Add mod's pane open beside the mods; the mod chosen and
        /// the filter; how far it was scrolled; the search's text.
        internal sealed record Visit(string Page, bool Add, string? Mod, string Filter, float Scroll, string Query = "");

        const int Most = 100;
        readonly List<Visit> visits = new();
        int at = -1;

        public bool CanGo(int step) => at + step >= 0 && at + step < visits.Count;

        /// What the window shows now, told each frame: another page is a new visit, else the
        /// current one as it is now.
        public void Shows(Visit now)
        {
            if (at >= 0 && visits[at].Page == now.Page && visits[at].Add == now.Add)
            {
                visits[at] = now;
                return;
            }
            visits.RemoveRange(at + 1, visits.Count - at - 1);
            visits.Add(now);
            if (visits.Count > Most) visits.RemoveAt(0);
            at = visits.Count - 1;
        }

        /// The current visit forgotten: the one before it, now current, or null.
        public Visit? Drop()
        {
            if (at < 1) return null;
            visits.RemoveAt(at);
            return visits[--at];
        }

        /// One back (-1) or forward (1): what to show, or null at the end.
        public Visit? Go(int step) => CanGo(step) ? visits[at += step] : null;
    }
}
