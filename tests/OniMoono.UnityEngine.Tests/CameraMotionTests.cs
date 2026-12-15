using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OniMoono.Desktop.Vulkan;
using Xunit;

namespace OniMoono.Tests
{
    /// The async camera's native display threads' reports (CameraMotion.cs, NativeAsyncCamera.cs):
    /// the structures' layouts the C side shares (async_camera_model.h, async_camera_metrics.h;
    /// their arithmetic is tested by async_camera_test.c, run by the Linux host's build), and the
    /// --frame-stats lines scripts/frame-split.py reads.
    public class CameraMotionTests
    {
        [Fact]
        public void LayoutsAreTheCSides()
        {
            // 4 long long + 6 double + the steers, the stalled ones and the glides (a long long,
            // two doubles each), the speed steps' three counts and three doubles; the report: a
            // summary, two ints, eight summaries.
            Assert.Equal(200, Unsafe.SizeOf<CameraMotionSummary>());
            Assert.Equal(200 + 8 + 8 * 200, Unsafe.SizeOf<CameraMotionReport>());
            // CameraFrame: 176 bytes of ints, floats and poses (the lead and the cache's flag
            // among them), then the trajectory (two doubles, two poses, 19 floats, padded) and the render
            // target's height, padded to the doubles' 8: sizeof(CameraFrame) with gcc on x86-64.
            Assert.Equal(312, Unsafe.SizeOf<NativeAsyncCamera.Frame>());
            Assert.Equal(304, (int)Marshal.OffsetOf<NativeAsyncCamera.Frame>(nameof(NativeAsyncCamera.Frame.RenderHeight)));
        }

        static CameraMotionSummary Summary(long refreshes, long missed) => new()
        {
            Pictures = 10, Refreshes = refreshes, Missed = missed, Snaps = 3, Seconds = 1.25,
            MeanInterval = .0175, P99Interval = .0333, LongestInterval = .05, SnapMean = 1.5, SnapMax = 4,
        };

        [Fact]
        public void CoverageIsTheRefreshesThatGotAPicture()
        {
            Assert.Equal(.95, Summary(120, 6).Coverage, 9);
            Assert.Equal(1, Summary(0, 0).Coverage);
        }

        [Fact]
        public void LinesForTheWindowAndEachBurst()
        {
            var report = new CameraMotionReport { Window = Summary(120, 6), Bursts = 2 };
            report.Burst[0] = Summary(30, 3);
            report.Burst[1] = Summary(60, 0);
            var lines = CameraMotion.Lines(report, 5);
            Assert.Equal(3, lines.Length);
            Assert.Equal("smooth camera: motion, last 5.0 s: moving 1.25 s, refreshes 120, missed 6, coverage 95.0 %, interval mean 17.5 ms, " +
                "p99 33.3 ms, longest 50.0 ms, snaps 3, snap mean 1.5 px, snap max 4.0 px", lines[0]);
            Assert.StartsWith("smooth camera: motion burst: moving 1.25 s, refreshes 30, missed 3, coverage 90.0 %", lines[1]);
        }

        [Fact]
        public void GlidesFollowTheSnaps()
        {
            var glided = Summary(120, 0) with { Glides = 1, GlideMean = 609.4, GlideMax = 609.4 };
            Assert.EndsWith("snaps 3, snap mean 1.5 px, snap max 4.0 px, glides 1, glide mean 609.4 px, glide max 609.4 px",
                CameraMotion.Describe(glided));
        }

        [Fact]
        public void SpeedStepsLastAndBurstsSayWhenTheyStarted()
        {
            var stepped = Summary(120, 0) with { SpeedSteps = 100, SpeedStepMean = 0.734, SpeedStepMax = 12.25, Jolts = 2, Reversals = 1, Start = 1234.5678 };
            Assert.EndsWith("snap max 4.0 px, speed step mean 0.73 px, speed step max 12.3 px, jolts 2, reversals 1", CameraMotion.Describe(stepped));
            var report = new CameraMotionReport { Bursts = 1 };
            report.Burst[0] = stepped;
            Assert.EndsWith("reversals 1, from 1234.568 s", CameraMotion.Lines(report, 5)[^1]);
        }

        [Fact]
        public void NothingWithoutMotion()
        {
            Assert.Empty(CameraMotion.Lines(default, 5));
            // One moved picture (a game frame's step) and its snap: no interval, no motion.
            Assert.Empty(CameraMotion.Lines(new CameraMotionReport { Window = new() { Pictures = 1, Snaps = 1 } }, 5));
            var dropped = new CameraMotionReport { DroppedBursts = 4 };
            Assert.Equal(["smooth camera: motion, 4 more bursts not listed"], CameraMotion.Lines(dropped, 5));
        }
    }
}
