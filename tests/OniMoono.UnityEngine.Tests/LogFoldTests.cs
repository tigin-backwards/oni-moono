using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using OniMoono.Engine;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// Runs of the same log message fold into the first and one line counting the rest (LogFold,
    /// issue #209), in the log as EngineLog writes it.
    [Collection("Console")]
    public class LogFoldTests
    {
        const string Warning = "[2] [WARNING] null The SlicedUpdaterSim1000ms for DrowningMonitor wants to update no more than 300 instances per 200ms tick, but a slice has grown more than the SlicedUpdaterSim1000ms can support.";

        static readonly DateTime Clock = new(2026, 12, 15, 6, 44, 50, 250, DateTimeKind.Utc);

        /// What a LogFold writes for `messages` (each at its tick), with a Break at the end.
        static List<string> Folded(IEnumerable<(string Message, long Ticks)> messages)
        {
            var fold = new LogFold(() => Clock);
            var written = new List<string>();
            foreach (var (message, ticks) in messages)
            {
                if (fold.Add(message, ticks, out var summary)) continue;
                if (summary != null) written.Add(summary);
                written.Add(message);
            }
            if (fold.Break() is { } last) written.Add(last);
            return written;
        }

        static long Ms(double ms) => (long)(ms * Stopwatch.Frequency / 1000);

        [Fact]
        public void ARunKeepsItsFirstLineAndCountsTheRestWithItsSpan()
        {
            var messages = new List<(string, long)> { ("[06:44:44.000] [2] [INFO] before", 0) };
            for (int i = 0; i < 5549; i++) messages.Add(($"[06:44:{44 + i / 2000:D2}.{i % 1000:D3}] {Warning}", Ms(i)));
            messages.Add(("[06:44:46.600] [2] [INFO] after", Ms(6000)));
            Assert.Equal(
            [
                "[06:44:44.000] [2] [INFO] before",
                "[06:44:44.000] " + Warning,
                "[06:44:46.548] (previous line repeated 5,548 more times since 06:44:44.000)",
                "[06:44:46.600] [2] [INFO] after",
            ], Folded(messages));
        }

        // Only consecutive messages fold: interleaved ones are each written, so the order of
        // events stays as logged.
        [Fact]
        public void InterleavedMessagesAreAllWritten()
        {
            string[] lines = ["[06:00:00.001] [2] [WARNING] A", "[06:00:00.002] [2] [WARNING] B", "[06:00:00.003] [2] [WARNING] A", "[06:00:00.004] [2] [WARNING] B"];
            Assert.Equal(lines, Folded(lines.Select((l, i) => (l, Ms(i)))));
        }

        [Fact]
        public void OneRepeatIsWrittenAsItCameAndThreadsOrLevelsDoNotFold()
        {
            Assert.Equal(
            [
                "[06:00:00.001] [2] [WARNING] A",
                "[06:00:00.002] [2] [WARNING] A",
                "[06:00:00.003] [3] [WARNING] A",
                "[06:00:00.004] [3] [ERROR] A",
            ], Folded(new[] { "[06:00:00.001] [2] [WARNING] A", "[06:00:00.002] [2] [WARNING] A", "[06:00:00.003] [3] [WARNING] A", "[06:00:00.004] [3] [ERROR] A" }.Select((l, i) => (l, Ms(i)))));
        }

        // A message without the game's stamp (an engine line) gets the clock's times: the first
        // repeat's, and the last's from the ticks between them.
        [Fact]
        public void AnUnstampedRunGetsTheClocksTimes()
        {
            Assert.Equal(
            [
                "[engine] the same line",
                "[06:44:52.750] (previous line repeated 3 more times since 06:44:50.250)",
            ], Folded([("[engine] the same line", 0), ("[engine] the same line", Ms(100)), ("[engine] the same line", Ms(1100)), ("[engine] the same line", Ms(2600))]));
            // "[2] x" is no timestamp: a line starting with a thread number compares whole.
            Assert.Equal(0, LogFold.StampLength("[2] [INFO] x"));
            Assert.Equal(15, LogFold.StampLength("[06:44:52.750] x"));
        }

        // A message of several lines (an exception and its trace) folds whole: the same trace
        // folds, a different one under the same first line does not.
        [Fact]
        public void AMessageWithItsTraceFoldsWholeOrNotAtAll()
        {
            const string a = "NullReferenceException: Object reference not set\n  at Foo.Bar () [0x00000]\n";
            const string b = "NullReferenceException: Object reference not set\n  at Foo.Baz () [0x00000]\n";
            var written = Folded([(a, 0), (a, Ms(1)), (a, Ms(2)), (b, Ms(3))]);
            Assert.Equal(3, written.Count);
            Assert.Equal(a, written[0]);
            Assert.Matches(@"^\[[\d:.]+\] \(previous message repeated 2 more times since [\d:.]+\)$", written[1]);
            Assert.Equal(b, written[2]);
        }

        // A run's count is due after a quiet second, or a minute into a run that goes on; after
        // it, the same message is written in full again.
        [Fact]
        public void AQuietRunIsDueAndTheNextRepeatStartsAnew()
        {
            var fold = new LogFold(() => Clock);
            Assert.False(fold.Add("[06:00:00.000] [2] A", 0, out _));
            Assert.True(fold.Add("[06:00:00.050] [2] A", Ms(50), out _));
            Assert.True(fold.Add("[06:00:00.100] [2] A", Ms(100), out _));
            Assert.Null(fold.Due(Ms(600), out long wait));
            Assert.Equal(Ms(500), wait);
            Assert.Equal("[06:00:00.100] (previous line repeated 2 more times since 06:00:00.000)", fold.Due(Ms(1100), out _));
            Assert.Null(fold.Due(Ms(5000), out wait));
            Assert.Equal(0, wait);
            Assert.False(fold.Add("[06:00:05.000] [2] A", Ms(5000), out var summary));
            Assert.Null(summary);
            // A long run: due at a minute even with repeats every 100 ms.
            for (int i = 1; i <= 600; i++) Assert.True(fold.Add("[06:00:05.000] [2] A", Ms(5000 + 100 * i), out _));
            Assert.Null(fold.Due(Ms(5000 + 100 * 599), out _));
            Assert.NotNull(fold.Due(Ms(5100 + 60000), out _));
        }

        /// The log file's lines after `action`, with the log open (no scrubber unless given).
        static string[] Logged(Action action, LogScrubber scrubber = null)
        {
            var path = Path.Combine(Path.GetTempPath(), $"enginelog-{Guid.NewGuid():N}", "Player.log");
            var stdout = Console.Out;
            try
            {
                Console.SetOut(new StringWriter());
                EngineLog.Open(path, scrubber: scrubber);
                action();
            }
            finally
            {
                EngineLog.Close();
                Console.SetOut(stdout);
            }
            var lines = File.ReadAllText(path).Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            Directory.Delete(Path.GetDirectoryName(path)!, true);
            return lines;
        }

        // The game's lines (Console.WriteLine) and Unity's (Debug.Log) fold alike, and a run still
        // open when the log closes gets its count.
        [Fact]
        public void TheLogFoldsGameAndUnityLinesAndWritesTheCountOnClose()
        {
            var lines = Logged(() =>
            {
                for (int i = 0; i < 100; i++) Console.WriteLine($"[06:44:44.{i:D3}] {Warning}");
                UnityEngine.Debug.Log("[06:44:45.000] [2] [INFO] a Unity line");
                UnityEngine.Debug.Log("[06:44:45.001] [2] [INFO] a Unity line");
                UnityEngine.Debug.Log("[06:44:45.002] [2] [INFO] a Unity line");
                EngineLog.Engine("an engine line");
                for (int i = 0; i < 3; i++) Console.WriteLine($"[06:44:46.{i:D3}] {Warning}");
            });
            Assert.Equal(
            [
                "[06:44:44.000] " + Warning,
                "[06:44:44.099] (previous line repeated 99 more times since 06:44:44.000)",
                "[06:44:45.000] [2] [INFO] a Unity line",
                "[06:44:45.002] (previous line repeated 2 more times since 06:44:45.000)",
                "[engine] an engine line",
                "[06:44:46.000] " + Warning,
                "[06:44:46.002] (previous line repeated 2 more times since 06:44:46.000)",
            ], lines);
        }

        // A logged exception is one message with its trace: repeats fold whole.
        [Fact]
        public void ARepeatedExceptionFoldsWithItsTrace()
        {
            var lines = Logged(() =>
            {
                for (int i = 0; i < 3; i++) EngineLog.Message(LogType.Exception, "InvalidOperationException: again", "Foo.Bar () (at <0>:0)\nFoo.Baz () (at <0>:0)\n");
            });
            Assert.Equal(5, lines.Length);
            Assert.Equal(["InvalidOperationException: again", "Foo.Bar () (at <0>:0)", "Foo.Baz () (at <0>:0)", ""], lines[..4]);
            Assert.Matches(@"^\[[\d:.]+\] \(previous message repeated 2 more times since [\d:.]+\)$", lines[4]);
        }

        // A piece of a line (Console.Write) ends the run first, with or without a scrubber.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void APieceOfALineEndsTheRun(bool scrub)
        {
            var lines = Logged(() =>
            {
                Console.WriteLine("[06:00:00.000] [2] A");
                Console.WriteLine("[06:00:00.001] [2] A");
                Console.WriteLine("[06:00:00.002] [2] A");
                Console.Write("a piece, ");
                Console.WriteLine("then its end");
                Console.WriteLine("[06:00:00.003] [2] A");
            }, scrub ? LogScrubber.Create(windows: true, @"C:\Users\Admin", @"E:\Documents", "Admin") : null);
            Assert.Equal(
            [
                "[06:00:00.000] [2] A",
                "[06:00:00.002] (previous line repeated 2 more times since 06:00:00.000)",
                "a piece, then its end",
                "[06:00:00.003] [2] A",
            ], lines);
        }

        // With no further output, a run's count is written once the run is quiet.
        [Fact]
        public void AQuietRunIsWrittenWithoutMoreOutput()
        {
            var path = Path.Combine(Path.GetTempPath(), $"enginelog-{Guid.NewGuid():N}", "Player.log");
            var stdout = Console.Out;
            string text;
            try
            {
                Console.SetOut(new StringWriter());
                EngineLog.Open(path);
                Console.WriteLine("[06:00:00.000] [2] A");
                Console.WriteLine("[06:00:00.001] [2] A");
                Console.WriteLine("[06:00:00.002] [2] A");
                var waited = Stopwatch.StartNew();
                do
                {
                    System.Threading.Thread.Sleep(50);
                    using var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    text = new StreamReader(read).ReadToEnd();
                }
                while (!text.Contains("(previous line") && waited.Elapsed.TotalSeconds < 10);
            }
            finally
            {
                EngineLog.Close();
                Console.SetOut(stdout);
            }
            Assert.Contains("[06:00:00.002] (previous line repeated 2 more times since 06:00:00.000)", text);
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }
}
