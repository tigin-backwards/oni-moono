using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OniMoono.Engine;
using OniMoono.Engine.Platform;
using OniMoono.Engine.Rendering;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    // The first frame's texel reads run on workers while the main thread takes the window's
    // messages (issue #149: from a slow disk they took minutes, Windows called the window hung
    // and the player closed it before the first frame).
    public class TexelReadPumpTests : IDisposable
    {
        readonly IPlatform previous = PlatformServices.Current;
        readonly CountingPlatform platform = new();

        public TexelReadPumpTests()
        {
            Threads.SetMainThread();
            PlatformServices.Install(platform);
        }

        public void Dispose() => PlatformServices.Install(previous);

        [Fact]
        public void LongReadsOnTheMainThreadPumpTheWindowAndRunOnWorkers()
        {
            int main = Environment.CurrentManagedThreadId;
            var threads = new List<int>();
            GraphicsDevice.ReadTexels(Enumerable.Range(0, 4).ToList(), _ =>
            {
                Thread.Sleep(400);
                lock (threads) threads.Add(Environment.CurrentManagedThreadId);
            });
            Assert.Equal(4, threads.Count);
            Assert.DoesNotContain(main, threads);
            Assert.True(platform.Pumps > 0, "no messages taken during 400 ms or more of reads");
        }

        [Fact]
        public void AFailedReadThrowsAsParallelForEachDoes()
        {
            var e = Assert.Throws<AggregateException>(() =>
                GraphicsDevice.ReadTexels([1, 2], i => { if (i == 2) throw new InvalidOperationException("bad texels"); }));
            Assert.IsType<InvalidOperationException>(Assert.Single(e.InnerExceptions));
        }

        [Fact]
        public void OffTheMainThreadTheReadsRunAsBefore()
        {
            var t = new Thread(() =>
            {
                int count = 0;
                GraphicsDevice.ReadTexels(Enumerable.Range(0, 40).ToList(), _ => Interlocked.Increment(ref count));
                Assert.Equal(40, count);
            });
            t.Start();
            t.Join();
            Assert.Equal(0, platform.Pumps);
        }

        // Start-up's long steps (the host's patches, RuntimeInitialize hooks) call Maybe between
        // their pieces; start-up's longest gap is measured from the window's opening.
        [Fact]
        public void StartUpStepsTakeMessagesAndTheLongestGapIsReported()
        {
            MainThreadPump.WindowOpened();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 450)
            {
                Thread.Sleep(10); // a step of start-up
                MainThreadPump.Maybe();
            }
            Assert.InRange(platform.Pumps, 1, 5);
            string line = MainThreadPump.FirstFrameEnded();
            var gap = int.Parse(System.Text.RegularExpressions.Regex.Match(line, @"was (\d+) ms").Groups[1].Value);
            Assert.InRange(gap, 100, 400);
            Assert.Null(MainThreadPump.FirstFrameEnded());
        }

        internal sealed class CountingPlatform : IPlatform
        {
            readonly HeadlessPlatform inner = new(64, 64);
            public int Pumps;
            public bool HasDisplay => false;
            public int FramebufferWidth => inner.FramebufferWidth;
            public int FramebufferHeight => inner.FramebufferHeight;
            public FullScreenMode FullScreenMode => inner.FullScreenMode;
            public float Dpi => inner.Dpi;
            public DisplayMode DesktopMode => inner.DesktopMode;
            public DisplayMode[] DisplayModes => inner.DisplayModes;
            public void SetResolution(int width, int height, FullScreenMode mode, uint refreshNumerator, uint refreshDenominator) { }
            public bool PollEvents(InputState input) => true;
            public void PumpEvents() => Interlocked.Increment(ref Pumps);
            public bool CursorVisible { get; set; } = true;
            public CursorLockMode CursorLockState { get; set; }
            public void SetCursorImage(Color32[] pixels, int width, int height, Vector2 hotspot) { }
            public void SetDefaultCursor() { }
            public string Clipboard { get; set; } = "";
            public bool Focused => true;
        }
    }
}
