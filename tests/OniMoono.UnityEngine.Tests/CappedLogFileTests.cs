using System;
using System.IO;
using System.Linq;
using OniMoono.Engine;
using Xunit;

namespace OniMoono.Tests
{
    /// The log file's cap (CappedLogFile): the head kept as written, a banner where it is cut,
    /// the last lines after it, and the file's size bounded however much is written.
    public class CappedLogFileTests
    {
        static string TempLog() => Path.Combine(Path.GetTempPath(), "oni-moono-log-" + Guid.NewGuid().ToString("N") + ".log");

        [Fact]
        public void ALogUnderTheHeadIsWrittenAsItIs()
        {
            string path = TempLog();
            try
            {
                using (var log = new CappedLogFile(path, headBytes: 4096, tailBytes: 1024))
                {
                    log.WriteLine("first");
                    log.Write("second, ");
                    log.Write('a');
                    log.WriteLine(" char");
                }
                Assert.Equal("first" + Environment.NewLine + "second, a char" + Environment.NewLine, File.ReadAllText(path));
            }
            finally { File.Delete(path); }
        }

        /// A disk that fills up: a write then stops halfway and throws, as a file's does.
        sealed class FillingDisk : MemoryStream
        {
            public bool Full;

            public override void Write(byte[] buffer, int offset, int count)
            {
                base.Write(buffer, offset, Full ? count / 2 : count);
                if (Full) throw new IOException("No space left on device");
            }
        }

        [Fact]
        public void AFullDiskLosesLinesButNeverThrows()
        {
            var disk = new FillingDisk();
            var log = new CappedLogFile(disk, 4096, 1024, 64);
            log.WriteLine("first");
            disk.Full = true;
            log.WriteLine("lost, and longer than the line after it");
            log.Write("lost");
            log.Write('\n');
            disk.Full = false;
            log.WriteLine("after");
            disk.Full = true;
            log.Write(new string('x', 100));
            log.Dispose();
            Assert.Equal("first" + Environment.NewLine + "after" + Environment.NewLine, System.Text.Encoding.UTF8.GetString(disk.ToArray()));
        }

        [Fact]
        public void SpamKeepsTheHeadABannerAndTheLastLines()
        {
            string path = TempLog();
            try
            {
                const int head = 4096, tail = 2048;
                using (var log = new CappedLogFile(path, head, tail))
                {
                    log.WriteLine("start-up, the mod list");
                    for (int i = 0; i < 20000; i++) log.WriteLine($"spam {i:D6} the same exception again");
                    log.WriteLine("the last line");
                }
                string text = File.ReadAllText(path);
                long size = new FileInfo(path).Length;
                // Bounded: the head (to its line's end), the banner, at most twice the tail.
                Assert.InRange(size, head, head + 200 + 600 + 2 * tail);
                Assert.StartsWith("start-up, the mod list" + Environment.NewLine + "spam 000000", text);
                Assert.EndsWith("the last line" + Environment.NewLine, text);
                Assert.Contains("LOG TRUNCATED HERE", text);
                Assert.Single(text.Split(Environment.NewLine), l => l.Contains("LOG TRUNCATED HERE"));
                // Whole lines on both sides of the banner, in order, and the count of bytes cut
                // makes up the difference with what was written.
                var lines = text.Split(Environment.NewLine).Where(l => l.StartsWith("spam ")).ToList();
                Assert.All(lines, l => Assert.Matches(@"^spam \d{6} the same exception again$", l));
                var numbers = lines.Select(l => int.Parse(l.Substring(5, 6))).ToList();
                Assert.Equal(numbers.OrderBy(n => n), numbers);
                Assert.Equal(19999, numbers[^1]);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void TheBannerIsTheSameLengthWhateverItCounts()
        {
            int small = CappedLogFile.BannerText(0, 1024).Length;
            Assert.Equal(small, CappedLogFile.BannerText(123_456_789_012, 1024).Length);
            Assert.Contains(new string('-', 100), CappedLogFile.BannerText(5, 1024));
        }

        static string NL => Environment.NewLine;

        static string WriteAndRead(Action<CappedLogFile> write)
        {
            string path = TempLog();
            try
            {
                using (var log = new CappedLogFile(path)) write(log);
                return File.ReadAllText(path);
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void AHugeLineKeepsItsFirst64KBAndSaysHowMuchWasLeftOut()
        {
            string huge = new string('x', 10_000_000);
            string text = WriteAndRead(log =>
            {
                log.WriteLine("before");
                log.WriteLine("Writing large string " + huge + " of 10000041 bytes");
                log.WriteLine("after");
            });
            string kept = ("Writing large string " + huge)[..CappedLogFile.DefaultLineBytes];
            int left = "Writing large string ".Length + huge.Length + " of 10000041 bytes".Length - kept.Length;
            Assert.Equal("before" + NL + kept + CappedLogFile.MarkerText(left) + NL + "after" + NL, text);
            Assert.Contains("(9,934,503 characters left out)", text);
        }

        [Fact]
        public void TheCapCountsALineWrittenInPieces()
        {
            string piece = new string('a', 30_000);
            string text = WriteAndRead(log =>
            {
                log.Write(piece);
                log.Write(piece);
                log.Write('b');
                log.Write(piece + NL + "next");
                log.Write('!');
                log.WriteLine("");
            });
            string kept = (piece + piece + "b" + piece)[..CappedLogFile.DefaultLineBytes];
            Assert.Equal(kept + CappedLogFile.MarkerText(90_001 - kept.Length) + NL + "next!" + NL, text);
        }

        [Fact]
        public void ALinesStartingInsideAWriteHaveTheirOwnCap()
        {
            string line = new string('c', 70_000);
            string text = WriteAndRead(log => log.Write("short" + NL + line + NL + "also short" + NL));
            Assert.Equal("short" + NL + line[..65_536] + CappedLogFile.MarkerText(70_000 - 65_536) + NL + "also short" + NL, text);
        }

        [Theory]
        [InlineData("é")] // two bytes
        [InlineData("€")] // three bytes
        [InlineData("😀")] // four bytes, a surrogate pair
        public void TheCutDoesNotSplitACharacter(string wide)
        {
            // Pads so the wide character straddles the 64 KB boundary.
            int bytes = System.Text.Encoding.UTF8.GetByteCount(wide);
            string pad = new string('p', CappedLogFile.DefaultLineBytes - bytes + 1);
            string text = WriteAndRead(log => log.WriteLine(pad + wide + wide + "tail"));
            Assert.Equal(pad + CappedLogFile.MarkerText(2 * wide.Length + 4) + NL, text);
            Assert.DoesNotContain('\uFFFD', text);
            // Exactly at the boundary, it fits.
            string exact = new string('p', CappedLogFile.DefaultLineBytes - bytes);
            text = WriteAndRead(log => log.WriteLine(exact + wide + "tail"));
            Assert.Equal(exact + wide + CappedLogFile.MarkerText(4) + NL, text);
        }

        [Fact]
        public void ALineOfExactly64KBIsNotCut()
        {
            string line = new string('z', CappedLogFile.DefaultLineBytes);
            string text = WriteAndRead(log => { log.WriteLine(line); log.WriteLine("next"); });
            Assert.Equal(line + NL + "next" + NL, text);
        }

        [Fact]
        public void ACutLineTheLogClosesOnStillGetsItsMarker()
        {
            string text = WriteAndRead(log => log.Write(new string('q', 70_000)));
            Assert.Equal(new string('q', 65_536) + CappedLogFile.MarkerText(70_000 - 65_536), text);
        }

        [Fact]
        public void AHugeLineInTheHeadNoLongerHoldsItOpen()
        {
            string path = TempLog();
            try
            {
                const int head = 4096, tail = 2048;
                using (var log = new CappedLogFile(path, head, tail))
                {
                    log.WriteLine(new string('j', 10_000_000));
                    for (int i = 0; i < 20000; i++) log.WriteLine($"spam {i:D6}");
                }
                Assert.InRange(new FileInfo(path).Length, head, 65_536 + 100 + 600 + 2 * tail);
                Assert.Contains("LOG TRUNCATED HERE", File.ReadAllText(path));
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void OniLogFullKeepsHugeLinesWhole()
        {
            string before = Environment.GetEnvironmentVariable("ONI_LOG_FULL");
            Environment.SetEnvironmentVariable("ONI_LOG_FULL", "1");
            try
            {
                string huge = new string('w', 1_000_000);
                string text = WriteAndRead(log => { log.Write(huge[..500_000]); log.WriteLine(huge[500_000..]); });
                Assert.Equal(huge + NL, text);
            }
            finally { Environment.SetEnvironmentVariable("ONI_LOG_FULL", before); }
        }
    }
}
