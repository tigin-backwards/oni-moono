#nullable enable
using System;
using System.Collections.Generic;

namespace OniMoono.Host.Launcher
{
    /// One mod's download or install as the taskbar's progress counts it: running or not, failed,
    /// and how far along (null: not known).
    internal readonly record struct ProgressItem(string Key, bool Active, bool Failed, double? Fraction)
    {
        /// A Workshop update or add, or a GitHub update or roll back: queued is not known yet,
        /// a download its bytes (when their total is known), an install the download done.
        public static ProgressItem Of(string key, UpdatePhase phase, long bytes, long total) => phase switch
        {
            UpdatePhase.Queued => new(key, true, false, null),
            UpdatePhase.Downloading => new(key, true, false, total > 0 ? Math.Clamp((double)bytes / total, 0, 1) : null),
            UpdatePhase.Installing => new(key, true, false, 1),
            UpdatePhase.Failed => new(key, false, true, 1),
            _ => new(key, false, false, 1),
        };
    }

    /// The taskbar button's (the Dock icon's) progress while the launcher downloads or installs
    /// mods (docs/LAUNCHER.md, "Progress on the taskbar"): Update before Play, an update, an
    /// add. A batch is every item that ran since the progress showed: its fraction the mean of
    /// theirs (an ended one counts as done), indeterminate while none is known. When the last
    /// ends the progress goes, or shows an error for ErrorMs when one of the batch failed.
    /// Plain .NET: the tests compile it in.
    internal sealed class TaskbarProgress
    {
        public enum State { None, Indeterminate, Normal, Error }

        public const long ErrorMs = 3000;

        readonly HashSet<string> batch = new(StringComparer.Ordinal);
        long errorUntil = long.MinValue;

        /// This moment's progress from the items there are (ended ones included) at `now` (ms).
        public (State State, double Fraction) Next(IReadOnlyList<ProgressItem> items, long now)
        {
            bool running = false;
            foreach (var i in items)
                if (i.Active) { running = true; batch.Add(i.Key); }
            if (running)
            {
                errorUntil = long.MinValue;
                double sum = 0;
                bool known = false;
                foreach (var key in batch)
                {
                    var f = FractionOf(items, key);
                    if (f is { } x) { sum += x; known = true; }
                }
                return known ? (State.Normal, sum / batch.Count) : (State.Indeterminate, 0);
            }
            if (batch.Count > 0)
            {
                bool failed = false;
                foreach (var i in items) failed |= i.Failed && batch.Contains(i.Key);
                batch.Clear();
                if (failed) errorUntil = now + ErrorMs;
            }
            return now < errorUntil ? (State.Error, 1) : (State.None, 0);
        }

        /// An item that left the list ended (done).
        static double? FractionOf(IReadOnlyList<ProgressItem> items, string key)
        {
            foreach (var i in items)
                if (i.Key == key) return i.Fraction;
            return 1;
        }
    }
}
