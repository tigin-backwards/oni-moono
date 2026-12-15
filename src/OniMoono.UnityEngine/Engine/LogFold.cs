using System;
using System.Diagnostics;
using System.Globalization;

namespace OniMoono.Engine
{
    /// Folds a run of identical log messages into the first and one line counting the rest, as
    /// syslog's "last message repeated N times" (issue #209: a colony with 8,000+ critters had the
    /// game log the same warning 5,549 times in a row). Messages are compared without the
    /// timestamp the game's logger starts them with ("[06:44:41.718] "), so a run of the same
    /// warning folds even as the clock moves. Only consecutive messages fold: any other output
    /// ends the run, so the order of events is never hidden. A message is whole as logged (an
    /// exception with its trace is one message), so it folds whole or not at all.
    ///
    /// The run's count is written as one line when a different message comes, when the run has
    /// been quiet for `QuietSeconds` (or has gone on for `LongestSeconds`), and when the log
    /// closes:
    ///
    ///     [06:44:46.000] (previous line repeated 5,548 more times since 06:44:44.001)
    ///
    /// stamped with the last repeat's time, and "since" the first message's (a message without a
    /// stamp: the first repeat's time, UTC as the game's stamps). A message of several lines says
    /// "previous message". After a line written for a quiet run, the next same message is written
    /// in full again. A run of one repeat is written as it came, a count line being no shorter.
    ///
    /// Not thread-safe: EngineLog calls it under its file lock. A message that is not a repeat
    /// costs a stamp scan and, only when the lengths match, one comparison; a repeat stores a
    /// counter and a timestamp. Nothing is allocated but the count's line.
    internal sealed class LogFold
    {
        public const double QuietSeconds = 1, LongestSeconds = 60;

        readonly Func<DateTime> utcNow;

        // The last message written in full and where its text starts past its stamp (null: none
        // to fold onto).
        string last;
        int lastBody;
        // The run: repeats folded, the last of them (for its stamp), when the first and the last
        // came (Stopwatch ticks), and for a message without a stamp, the clock at the first.
        int repeats;
        string lastRepeat;
        long firstTicks, lastTicks;
        DateTime firstUtc;

        public LogFold(Func<DateTime> utcNow = null) => this.utcNow = utcNow ?? (() => DateTime.UtcNow);

        /// Repeats folded and not yet written.
        public int Pending => repeats;

        /// Whether `message` repeats the last one: then it is counted and must not be written.
        /// Otherwise `summary` is the run's line to write before it (or null), and the message is
        /// the one the next may repeat.
        public bool Add(string message, long ticks, out string summary)
        {
            int body = StampLength(message);
            if (last != null && message.Length - body == last.Length - lastBody
                && message.AsSpan(body).SequenceEqual(last.AsSpan(lastBody)))
            {
                if (repeats++ == 0)
                {
                    firstTicks = ticks;
                    if (lastBody == 0) firstUtc = utcNow();
                }
                lastRepeat = message;
                lastTicks = ticks;
                summary = null;
                return true;
            }
            summary = Summary();
            last = message;
            lastBody = body;
            return false;
        }

        /// Other output (a piece of a line, the log closing): the run's line, or null, and no
        /// message to fold onto.
        public string Break()
        {
            string summary = Summary();
            last = null;
            return summary;
        }

        /// For the quiet check, at `ticks`: the run's line if it is due (and the next same message
        /// is written in full), else null with `wait`, the Stopwatch ticks until it may be (0: no
        /// run).
        public string Due(long ticks, out long wait)
        {
            wait = 0;
            if (repeats == 0) return null;
            long quiet = (long)(QuietSeconds * Stopwatch.Frequency) - (ticks - lastTicks);
            long longest = (long)(LongestSeconds * Stopwatch.Frequency) - (ticks - firstTicks);
            if (quiet > 0 && longest > 0)
            {
                wait = Math.Min(quiet, longest);
                return null;
            }
            return Break();
        }

        string Summary()
        {
            if (repeats == 0) return null;
            // One repeat is written as it came: a count line would be no shorter.
            if (repeats == 1)
            {
                string repeat = lastRepeat;
                repeats = 0;
                lastRepeat = null;
                return repeat;
            }
            string what = last.IndexOf('\n') >= 0 ? "message" : "line";
            string since, end;
            int stamp = StampLength(lastRepeat);
            if (lastBody > 0 && stamp > 0)
            {
                since = last.Substring(1, lastBody - 3);
                end = lastRepeat.Substring(0, stamp - 1);
            }
            else
            {
                since = firstUtc.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
                var lastUtc = firstUtc.AddSeconds((double)(lastTicks - firstTicks) / Stopwatch.Frequency);
                end = "[" + lastUtc.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "]";
            }
            string line = string.Create(CultureInfo.InvariantCulture,
                $"{end} (previous {what} repeated {repeats:N0} more times since {since})");
            repeats = 0;
            lastRepeat = null;
            return line;
        }

        /// The length of the timestamp the game's logger starts a line with ("[06:44:41.718] ":
        /// Klei's Debug.TimeStamp; digits, '.' and at least one ':'), or 0.
        internal static int StampLength(string message)
        {
            if (message.Length < 4 || message[0] != '[') return 0;
            int most = Math.Min(message.Length - 1, 24);
            bool colon = false;
            for (int i = 1; i < most; i++)
            {
                char c = message[i];
                if (c == ']') return colon && message[i + 1] == ' ' ? i + 2 : 0;
                if (c == ':') colon = true;
                else if (c is not ((>= '0' and <= '9') or '.')) return 0;
            }
            return 0;
        }
    }
}
