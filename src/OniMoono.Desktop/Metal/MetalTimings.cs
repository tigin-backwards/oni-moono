using System.Diagnostics;
using System.Globalization;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;

namespace OniMoono.Desktop.Metal
{
    /// Diagnostics (--frame-stats): the Metal device thread's time by kind of work, as VkTimings
    /// and D3d11Timings, in the frame counts. Busy is GlWorker's (GlTimings.Busy: every
    /// handed-over batch), with the waits inside it named apart and left out of "busy":
    /// - drawable: `nextDrawable` at Present, the layer handing out a drawable (a display's
    ///   pace, or none free).
    /// - frames in flight: `waitUntilCompleted` on the oldest command buffer past MaxInFlight,
    ///   the GPU's pace.
    /// - read-backs: a command buffer committed early and waited for (ReadNow).
    /// - covered: frames presented without a drawable while the window was covered, and their
    ///   pace (MetalOcclusion).
    /// The parts overlap where one calls another (targets inside present, pipelines and program
    /// compiles inside draws, waits inside present and read-backs). The GPU's time is each
    /// finished command buffer's GPUEndTime − GPUStartTime (seconds, Metal's own clock), read
    /// when the device thread takes it back. Device thread only; timed only with frame stats on.
    internal static class MetalTimings
    {
        public static long Draws, Pipelines, TextureUploads, MeshUploads, Immediate, Targets, Present, DrawableWait, InFlightWait, Readbacks;
        /// Present's parts besides its waits: the frame's `commit`, popping its autorelease pool,
        /// the next command buffer (with the screen texture and target set again), and the
        /// picture drawn over the drawable (Show, less the drawable's wait).
        public static long CommitCalls, PoolPop, NextBuffer, Show;
        /// Frames without a drawable (the window covered), and their pace's sleep.
        public static long CoveredFrames, Covered;
        /// New MTLBuffers made, and their bytes (mesh, staging, GL.Begin, read-back buffers).
        public static long Buffers, BufferBytes;
        /// GPU seconds of finished command buffers, how many, and the frames presented.
        public static double GpuSeconds;
        public static long GpuBuffers, Presents;
        static long compileTaken;
        /// Pipelines' making since start (pipelines are made whether or not frame stats are on).
        public static long PipelineTicksTotal;

        public static long Start() => PlayerLoop.FrameStats ? GlTimings.Now : 0;

        public static void Add(ref long into, long started)
        {
            if (started != 0) into += GlTimings.Now - started;
        }

        public static void Buffer(long bytes)
        {
            if (!PlayerLoop.FrameStats) return;
            Buffers++;
            BufferBytes += bytes;
        }

        /// A finished command buffer's GPU time.
        public static void Gpu(double start, double end)
        {
            if (!PlayerLoop.FrameStats || end <= start || start <= 0) return;
            GpuSeconds += end - start;
            GpuBuffers++;
        }

        /// The GPU's ms a frame presented since the last take, every command buffer that finished
        /// meanwhile counted (-1 when none did).
        public static double TakeGpuMilliseconds()
        {
            double ms = GpuBuffers > 0 && Presents > 0 ? GpuSeconds * 1000.0 / Presents : -1;
            GpuSeconds = 0;
            GpuBuffers = Presents = 0;
            return ms;
        }

        static string Ms(long ticks, int frames) => (ticks * 1000.0 / Stopwatch.Frequency / frames).ToString("F2", CultureInfo.InvariantCulture);

        public static string Take(int frames)
        {
            long compile = System.Threading.Interlocked.Read(ref MetalPrograms.CompileTicks);
            long compiled = compile - compileTaken;
            compileTaken = compile;
            long waits = DrawableWait + InFlightWait + Covered;
            var text = $"metal thread busy {Ms(GlTimings.Busy - waits, frames)}: draws {Ms(Draws, frames)} (pipelines made {Ms(Pipelines, frames)}, GL.Begin {Ms(Immediate, frames)}), "
                       + $"texture uploads {Ms(TextureUploads, frames)}, mesh uploads {Ms(MeshUploads, frames)}, targets {Ms(Targets, frames)}, present {Ms(Present - waits, frames)}, "
                       + $"read-backs {Ms(Readbacks, frames)}, program compiles {Ms(compiled, frames)}; present's parts: commit {Ms(CommitCalls, frames)}, autorelease pool {Ms(PoolPop, frames)}, "
                       + $"next command buffer {Ms(NextBuffer, frames)}, picture {Ms(Show - DrawableWait, frames)}; waits: drawable {Ms(DrawableWait, frames)}, frames in flight {Ms(InFlightWait, frames)}, covered {Ms(Covered, frames)} ({CoveredFrames} frames); "
                       + string.Create(CultureInfo.InvariantCulture, $"buffers made {Buffers / (double)frames:F1} ({BufferBytes / frames / 1000} KB)");
            Draws = Pipelines = TextureUploads = MeshUploads = Immediate = Targets = Present = DrawableWait = InFlightWait = Readbacks = 0;
            CommitCalls = PoolPop = NextBuffer = Show = 0;
            CoveredFrames = Covered = 0;
            Buffers = BufferBytes = 0;
            GlTimings.Busy = 0;
            return text;
        }
    }
}
