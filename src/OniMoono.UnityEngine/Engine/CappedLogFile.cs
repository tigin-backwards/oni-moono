using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace OniMoono.Engine
{
    /// The log file's writer, with a cap the original player's log does not have: a mod throwing
    /// on every frame filled one player's log to 2 GB (issue #15). The first `headBytes` are kept
    /// as written (start-up, the mod list, the first errors); past them, only the last `tailBytes`
    /// or so, behind a banner of dashes saying how much was cut there. Each kept line is as
    /// written. The tail grows to twice its size before the file is cut back, so a log is at most
    /// head + 2 × tail (and the banner) long. A single line keeps its first 64 KB, then a marker
    /// saying how many characters were left out: a mod's 308 MB save string logged whole by the
    /// game blocked the main thread long enough for Windows to call it hung (crash-repo #2).
    /// ONI_LOG_FULL=1 turns both caps off.
    ///
    /// A write that fails (a full disk, an unplugged drive) loses its text and nothing else, as in
    /// the original player: the exception would come out of the game's own Debug.Log calls. The
    /// next write tries again.
    ///
    /// A write costs what the log's StreamWriter (AutoFlush) cost: one encode and one write call.
    /// The file's length is kept here, not asked of the file system; cutting the tail, a copy of
    /// `tailBytes`, happens once per `tailBytes` written past the head.
    internal sealed class CappedLogFile : IDisposable
    {
        public const long DefaultHeadBytes = 20L << 20, DefaultTailBytes = 20L << 20;
        public const int DefaultLineBytes = 65_536;

        static readonly UTF8Encoding utf8 = new(false);

        readonly Stream stream;
        readonly long headBytes, tailBytes;
        byte[] buffer = new byte[4096];
        long length;
        // Where the tail starts (past the head and the banner), once the head is full.
        long tailStart = -1;
        long cut;
        int bannerLength;
        // The line cap, the bytes of the current line written so far, and once it is cut, the
        // characters of it left out (-1 while it is not cut).
        readonly long lineCap;
        long lineBytes;
        long leftOut = -1;

        public CappedLogFile(string path, long headBytes = DefaultHeadBytes, long tailBytes = DefaultTailBytes,
            int lineBytes = DefaultLineBytes)
            : this(new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite, 1), headBytes, tailBytes, lineBytes) { }

        /// `stream`: the empty file (tests: a disk that fills up).
        internal CappedLogFile(Stream stream, long headBytes, long tailBytes, int lineBytes)
        {
            this.stream = stream;
            bool full = Environment.GetEnvironmentVariable("ONI_LOG_FULL") == "1";
            this.headBytes = full ? long.MaxValue : headBytes;
            this.tailBytes = tailBytes;
            lineCap = full ? long.MaxValue : lineBytes;
        }

        public void Write(char value)
        {
            Span<char> one = [value];
            Write(one, endsLine: value == '\n');
        }

        public void Write(string value) => Write(value.AsSpan(), endsLine: value != null && value.EndsWith('\n'));

        public void WriteLine(string value) => Write(value.AsSpan(), endsLine: true, Environment.NewLine.AsSpan());

        /// `text` and then `then`, encoded together and written in one call.
        void Write(ReadOnlySpan<char> text, bool endsLine, ReadOnlySpan<char> then = default)
        {
            if (text.IsEmpty && then.IsEmpty) return;
            int n;
            // No line in the text can reach the line cap: encoded whole, as it is.
            if (leftOut < 0 && lineBytes + 3L * (text.Length + then.Length + 1) <= lineCap)
            {
                int most = utf8.GetMaxByteCount(text.Length + then.Length);
                if (most > buffer.Length) buffer = new byte[Math.Max(most, buffer.Length * 2)];
                n = utf8.GetBytes(text, buffer);
                n += utf8.GetBytes(then, buffer.AsSpan(n));
                int lastBreak = buffer.AsSpan(0, n).LastIndexOf((byte)'\n');
                lineBytes = lastBreak < 0 ? lineBytes + n : n - lastBreak - 1;
            }
            else
            {
                n = Capped(text, 0);
                n = Capped(then, n);
            }
            if (n == 0) return;
            try
            {
                stream.Write(buffer, 0, n);
                length += n;
                if (tailStart < 0)
                {
                    // The head ends at the first line break past its size.
                    if (length >= headBytes && endsLine) tailStart = Banner(length);
                }
                else if (length - tailStart > 2 * tailBytes) CutTail();
            }
            catch (IOException) { DropPartial(); }
        }

        /// After a failed write: the file ends where its last whole write did.
        void DropPartial()
        {
            try
            {
                stream.SetLength(length);
                stream.Position = length;
            }
            catch (IOException) { }
        }

        /// Encodes `text` into the buffer at `n`, each line cut at the line cap, and returns the
        /// buffer's new length. Past the cap a line is only counted, up to its line break: the
        /// characters left out are never encoded.
        int Capped(ReadOnlySpan<char> text, int n)
        {
            while (!text.IsEmpty)
            {
                int br = text.IndexOf('\n');
                // The line's text, and its line break ("\r\n" or "\n"; none if it goes on).
                int end = br < 0 ? text.Length : br > 0 && text[br - 1] == '\r' ? br - 1 : br;
                var line = text[..end];
                var lineEnd = br < 0 ? default : text[end..(br + 1)];
                text = br < 0 ? default : text[(br + 1)..];
                if (leftOut < 0)
                {
                    int room = (int)(lineCap - lineBytes);
                    Reserve(n, Math.Min((long)room, 3L * line.Length) + 2);
                    System.Text.Unicode.Utf8.FromUtf16(line, buffer.AsSpan(n, Math.Min(room, buffer.Length - n)),
                        out int read, out int written, replaceInvalidSequences: true, isFinalBlock: br >= 0);
                    n += written;
                    lineBytes += written;
                    // A lone high surrogate at the end of a write waits for no one: encoded as
                    // the replacement it always was, if there is room.
                    if (read < line.Length && br < 0 && read == line.Length - 1 && char.IsHighSurrogate(line[read])
                        && lineBytes + 3 <= lineCap)
                    {
                        int w = utf8.GetBytes(line[read..], buffer.AsSpan(n));
                        n += w;
                        lineBytes += w;
                        read++;
                    }
                    if (read < line.Length) leftOut = line.Length - read;
                }
                else leftOut += line.Length;
                if (br < 0) break;
                if (leftOut >= 0) n = Marker(n);
                Reserve(n, 2);
                n += utf8.GetBytes(lineEnd, buffer.AsSpan(n));
                lineBytes = 0;
            }
            return n;
        }

        /// The marker that ends a cut line, into the buffer at `n`.
        int Marker(int n)
        {
            var marker = MarkerText(leftOut);
            leftOut = -1;
            Reserve(n, utf8.GetMaxByteCount(marker.Length));
            return n + utf8.GetBytes(marker, buffer.AsSpan(n));
        }

        internal static string MarkerText(long leftOut) =>
            string.Create(CultureInfo.InvariantCulture, $" … ({leftOut:N0} characters left out)");

        /// Grows the buffer, keeping its first `n` bytes, to hold `more` past them.
        void Reserve(int n, long more)
        {
            if (n + more <= buffer.Length) return;
            var grown = new byte[Math.Max(n + more, buffer.Length * 2L)];
            buffer.AsSpan(0, n).CopyTo(grown);
            buffer = grown;
        }

        /// Writes the banner at `at` and returns where the tail starts after it. Its length is
        /// fixed, so it is written again in place as the count of bytes cut grows.
        long Banner(long at)
        {
            var banner = utf8.GetBytes(BannerText(cut, tailBytes));
            stream.Position = at;
            stream.Write(banner, 0, banner.Length);
            bannerLength = banner.Length;
            long end = stream.Position;
            if (end > length) length = end;
            stream.Position = length;
            return end;
        }

        const int BannerWidth = 100;

        /// Three lines: dashes, what was cut, dashes.
        internal static string BannerText(long cut, long tailBytes)
        {
            string rule = new string('-', BannerWidth);
            string text = string.Create(CultureInfo.InvariantCulture,
                $"------ LOG TRUNCATED HERE: {cut,15:N0} bytes cut; below are the last {tailBytes,12:N0} bytes or so ").PadRight(BannerWidth, '-');
            string nl = Environment.NewLine;
            return nl + rule + nl + text + nl + rule + nl + nl;
        }

        /// Keeps the last `tailBytes` after the banner, from their first line break on.
        void CutTail()
        {
            long from = length - tailBytes;
            var kept = new byte[tailBytes];
            stream.Position = from;
            stream.ReadExactly(kept, 0, kept.Length);
            int start = Array.IndexOf(kept, (byte)'\n') + 1;
            cut += from + start - tailStart;
            Banner(tailStart - bannerLength);
            stream.Position = tailStart;
            stream.Write(kept, start, kept.Length - start);
            length = stream.Position;
            stream.SetLength(length);
        }

        public void Flush() => stream.Flush();

        public void Dispose()
        {
            // A cut line the log closes on still says how much of it was left out.
            if (leftOut >= 0)
            {
                int n = Marker(0);
                try { stream.Write(buffer, 0, n); }
                catch (IOException) { DropPartial(); }
            }
            try { stream.Dispose(); }
            catch (IOException) { }
        }
    }
}
