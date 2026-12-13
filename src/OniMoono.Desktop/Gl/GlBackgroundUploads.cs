using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;
using UnityEngine;
using Brutal.OpenGlApi;
using static OniMoono.Desktop.Gl.GlConst;
using N = Brutal.OpenGlApi.OpenGl.Native;

namespace OniMoono.Desktop.Gl
{
    /// One non-readable texture loaded from an asset file, on its way to the GPU in the background
    /// (GlBackgroundUploads). Its state moves Queued → Reading → Ready → Taken; whoever takes it
    /// (the device thread between frames, or the main thread when a draw needs it first) uploads it.
    /// One dropped while a reader reads it goes Reading → Dropped, and the reader frees its texels.
    internal sealed class BackgroundUpload
    {
        public const int Queued = 0, Reading = 1, Ready = 2, Taken = 3, Dropped = 4;
        public int State;
        public readonly ManualResetEventSlim Read = new();
        public DeviceTexture Device;
        public PixelMemory Memory;
        public TexelSource? Source;
        public TexelUpload Upload;
        public GlTextures.SamplerSettings Sampler;
        public long Bytes;
        public bool Failed;

        /// The texels in Upload (reader thread, or the main thread when it takes a queued one).
        public void ReadTexels()
        {
            GlBackgroundUploads.ReadingForTests?.Invoke();
            try
            {
                Upload.Memory = Memory ?? Source.Value.ReadMemory();
            }
            catch (Exception e)
            {
                Failed = true;
                EngineLog.Engine($"background upload: texels unreadable ({e.Message}); the texture stays empty");
            }
            Memory = null;
            Source = null;
        }
    }

    /// Textures loaded from asset files go to the GPU in the background: worker threads read
    /// their texels, taking them in load order, and the device thread (OpenGL's GL thread, or the
    /// Vulkan or Direct3D 11 device's thread: IBackgroundUploader) uploads them as their reads
    /// finish, one at a time whenever it has no frame to execute (so a frame waits at most for
    /// one texture's upload). A draw that
    /// samples one not yet uploaded takes it, and the upload is recorded into its frame ahead of
    /// the draw (GlTextures.Prepare), as every upload was before; a texture released first is
    /// dropped (the device's ReleaseResource). So the first scene shows without waiting for its
    /// 2 GiB of animation textures, and a DLC bundle's textures go up while the game's start-up
    /// goes on. Only non-readable textures go this way: the game never reads their texels, which
    /// the texture gives up when queued. ONI_BACKGROUND_UPLOADS=0 turns it off.
    internal static unsafe class GlBackgroundUploads
    {
        public static readonly bool Enabled = Environment.GetEnvironmentVariable("ONI_BACKGROUND_UPLOADS") != "0";

        static readonly ConcurrentQueue<BackgroundUpload> toRead = new(), ready = new();
        static readonly SemaphoreSlim readable = new(0);
        static readonly object budgetGate = new();
        /// Texels read and not yet taken, bounded so reading runs only so far ahead of uploading.
        static long readyBytes, readyPeak;
        const long ReadAhead = 256L << 20;

        /// Diagnostics (--frame-stats): the texels read and not yet uploaded, and their peak
        /// since the last call.
        public static string TakeCounters() => $"read ahead {Interlocked.Read(ref readyBytes) >> 20} MiB (peak {Interlocked.Exchange(ref readyPeak, Interlocked.Read(ref readyBytes)) >> 20})";
        static Thread[] readers;
        static GlWorker worker;

        // Statistics (StartupStats): queued and uploaded in the background since the last drain,
        // and the longest single upload.
        static long queued, queuedBytes, uploaded, uploadedBytes, longestTicks;
        static int pending;

        static IBackgroundUploader uploader;

        /// Textures queued and not yet uploaded or taken back (any thread).
        public static bool Pending => Volatile.Read(ref pending) > 0;

        /// Starts the readers and puts the uploads on `glWorker`'s idle work, ahead of the idle
        /// work it has (a Direct3D 11 presenter's pictures go first when due); `device` uploads
        /// on its thread (OpenGL's own when null).
        public static void Start(GlWorker glWorker, IBackgroundUploader device = null)
        {
            worker = glWorker;
            uploader = device ?? GlUploader.Instance;
            var otherWork = worker.IdleWork;
            var hasOtherWork = worker.HasIdleWork;
            if (otherWork == null)
            {
                worker.IdleWork = RunOne;
                worker.HasIdleWork = () => !ready.IsEmpty;
            }
            else
            {
                worker.IdleWork = () => (hasOtherWork?.Invoke() == true && otherWork()) || RunOne();
                worker.HasIdleWork = () => hasOtherWork?.Invoke() == true || !ready.IsEmpty;
            }
            if (readers != null) return;
            int count = Math.Max(2, Environment.ProcessorCount / 4);
            readers = new Thread[count];
            for (int i = 0; i < count; i++)
            {
                readers[i] = new Thread(ReadLoop) { Name = "Texel reader", IsBackground = true, Priority = ThreadPriority.BelowNormal };
                readers[i].Start();
            }
        }

        /// Queues a loaded texture (main thread); false when it goes the usual way.
        public static bool Queue(TextureNative t)
        {
            if (!Enabled || worker == null || t is not TexelTextureNative tt || tt.Readable || tt is not (Texture2DNative or Texture2DArrayNative)) return false;
            // A placeholder (NoContent) is 4 bytes: TexelUpload.Take makes it on the GL thread.
            if (tt.Width <= 0 || tt.Height <= 0 || tt.Depth <= 0 || !tt.HasTexels || tt.Placeholder) return false;
            if (t.Gpu is not DeviceTexture g)
            {
                g = new DeviceTexture();
                t.Gpu = g;
                GraphicsDevice.Adopt(t, g);
            }
            else if (g.Background != null) Claim(g, null);
            else if (g.RecordedContent == tt.ContentVersion) return true;
            var (memory, source) = tt.DetachTexels();
            var job = new BackgroundUpload
            {
                Device = g,
                Memory = memory,
                Source = source,
                Upload = new TexelUpload
                {
                    Format = tt.Format, Width = tt.Width, Height = tt.Height, Depth = tt.Depth, MipCount = tt.MipCount,
                    Target = tt is Texture2DArrayNative ? TexTarget2DArray : TexTarget2D,
                },
                Sampler = new GlTextures.SamplerSettings(t.FilterMode, t.WrapU, t.WrapV, t.WrapW, t.MipBias, TextureQuality.Aniso(t.Aniso)),
                Bytes = tt.SliceSize * tt.Depth,
            };
            int skip = TextureQuality.SkippedLevels(tt);
            if (skip > 0)
            {
                job.Upload.SkipLevels(skip);
                // A 2D texture still in its file: only the levels uploaded are read.
                if (memory == null && source is { StreamPath: not null } s && tt is Texture2DNative)
                {
                    long skipped = job.Upload.Base;
                    job.Source = s with { Offset = s.Offset + skipped, Size = s.Size - skipped };
                    job.Upload.Base = job.Upload.SliceStride = 0;
                    job.Bytes -= skipped;
                }
            }
            g.Background = job;
            g.RecordedEmpty = false;
            g.RecordedContent = tt.ContentVersion;
            g.RecordedTarget = job.Upload.Target;
            g.RecordedSampler = t.SamplerVersion;
            Interlocked.Increment(ref queued);
            Interlocked.Add(ref queuedBytes, job.Bytes);
            Interlocked.Increment(ref pending);
            toRead.Enqueue(job);
            readable.Release();
            return true;
        }

        /// Tests: runs on whichever thread reads a texture's texels (a reader, or a worker for the
        /// main thread's claim), before it reads them.
        internal static Action ReadingForTests;

        static void ReadLoop()
        {
            // Utility: a draw waits on a reader only for a texture still being read, while loading.
            ThreadQos.Enter(ThreadRole.Background);
            while (true)
            {
                readable.Wait();
                if (!toRead.TryDequeue(out var job)) continue;
                lock (budgetGate)
                    while (Interlocked.Read(ref readyBytes) > ReadAhead) Monitor.Wait(budgetGate, 50);
                if (Interlocked.CompareExchange(ref job.State, BackgroundUpload.Reading, BackgroundUpload.Queued) != BackgroundUpload.Queued) continue;
                job.ReadTexels();
                // Dropped while read (Claim with nothing to record into): nobody waits for it.
                if (Interlocked.CompareExchange(ref job.State, BackgroundUpload.Ready, BackgroundUpload.Reading) != BackgroundUpload.Reading)
                {
                    job.Upload.Memory?.Free();
                    job.Upload.Memory = null;
                    job.Read.Set();
                    continue;
                }
                long ahead = Interlocked.Add(ref readyBytes, job.Bytes);
                for (long peak = Interlocked.Read(ref readyPeak); ahead > peak; peak = Interlocked.Read(ref readyPeak))
                    if (Interlocked.CompareExchange(ref readyPeak, ahead, peak) == peak) break;
                job.Read.Set();
                ready.Enqueue(job);
                worker.Wake();
            }
        }

        static void Spent(BackgroundUpload job)
        {
            Interlocked.Add(ref readyBytes, -job.Bytes);
            lock (budgetGate) Monitor.PulseAll(budgetGate);
        }

        /// The main thread needs the texture as it is (a draw samples it, or it is changed or
        /// released): a background upload not yet taken is taken, and recorded into the frame
        /// (`recordTo`), or dropped when null. One the GL thread took is done before any later frame.
        /// A drop does not wait for a read under way: the reader frees what it read. A mipmap
        /// limit change drops and queues again every texture in load order, the readers' order,
        /// so waiting for each read made the main thread follow the readers through the whole
        /// backlog without the window's messages: minutes from a slow disk at start-up (#156).
        /// A read the main thread needs (its own or a reader's) is waited for taking the window's
        /// messages (ReadPumping, WaitPumping): in anonymous hang reports a draw's claim read texels
        /// from a slow disk for 28 s, and Windows ended the game as not responding.
        public static void Claim(DeviceTexture g, GlWorker recordTo)
        {
            var job = g.Background;
            g.Background = null;
            if (job == null) return;
            bool mine;
            if (Interlocked.CompareExchange(ref job.State, BackgroundUpload.Taken, BackgroundUpload.Queued) == BackgroundUpload.Queued)
            {
                mine = true;
                if (recordTo != null) ReadPumping(job);
                else
                {
                    job.Memory?.Free();
                    job.Memory = null;
                    job.Source = null;
                }
            }
            else if (recordTo == null && Interlocked.CompareExchange(ref job.State, BackgroundUpload.Dropped, BackgroundUpload.Reading) == BackgroundUpload.Reading)
            {
                Done(job);
                return;
            }
            else
            {
                WaitPumping(job.Read);
                mine = Interlocked.CompareExchange(ref job.State, BackgroundUpload.Taken, BackgroundUpload.Ready) == BackgroundUpload.Ready;
                if (mine) Spent(job);
            }
            if (!mine) return;
            Done(job);
            if (recordTo == null || job.Failed)
            {
                job.Upload.Memory?.Free();
                return;
            }
            GlTextures.PostUpload(recordTo, g, job.Upload);
            GlTextures.PostSampler(recordTo, g, job.Sampler);
        }

        /// The texels of a texture the main thread took before any reader: read on a worker while
        /// the main thread takes the window's messages every 100 ms (MainThreadPump). Off the
        /// main thread, or with ONI_PUMP_EVENTS=0, read here.
        static void ReadPumping(BackgroundUpload job)
        {
            if (!OniMoono.Engine.Threads.IsMainThread || !OniMoono.Engine.Platform.MainThreadPump.Enabled)
            {
                job.ReadTexels();
                return;
            }
            var read = System.Threading.Tasks.Task.Run(job.ReadTexels);
            while (!((IAsyncResult)read).AsyncWaitHandle.WaitOne(50)) OniMoono.Engine.Platform.MainThreadPump.Maybe();
            OniMoono.Engine.Platform.MainThreadPump.Maybe();
        }

        /// A reader's read the main thread needs, waited for as ReadPumping waits.
        static void WaitPumping(ManualResetEventSlim read)
        {
            if (!OniMoono.Engine.Threads.IsMainThread || !OniMoono.Engine.Platform.MainThreadPump.Enabled)
            {
                read.Wait();
                return;
            }
            while (!read.Wait(50)) OniMoono.Engine.Platform.MainThreadPump.Maybe();
            OniMoono.Engine.Platform.MainThreadPump.Maybe();
        }

        static void Done(BackgroundUpload job)
        {
            // Reported when the queue runs empty after a large load (a scene's, a bundle's).
            if (Interlocked.Decrement(ref pending) != 0 || Interlocked.Read(ref queued) < 100) return;
            StartupStats.Mark($"background uploads drained: {Interlocked.Exchange(ref uploaded, 0)} of {Interlocked.Exchange(ref queued, 0)} textures " +
                              $"({Interlocked.Exchange(ref uploadedBytes, 0) >> 20} of {Interlocked.Exchange(ref queuedBytes, 0) >> 20} MiB) by the device thread, " +
                              $"the longest {Interlocked.Exchange(ref longestTicks, 0) * 1000.0 / Stopwatch.Frequency:F0} ms");
        }

        /// One background upload (device thread, no frame to execute); false when there was none,
        /// or the GPU is too far behind for another.
        static bool RunOne()
        {
            if (!uploader.CaughtUp()) return false;
            while (ready.TryDequeue(out var job))
            {
                if (Interlocked.CompareExchange(ref job.State, BackgroundUpload.Taken, BackgroundUpload.Ready) != BackgroundUpload.Ready) continue;
                Spent(job);
                long start = GlTimings.Now;
                if (!job.Failed)
                {
                    try
                    {
                        uploader.Upload(job.Device, job.Upload, job.Sampler, job.Bytes);
                    }
                    catch (Exception e)
                    {
                        EngineLog.Engine($"background upload failed: {e.Message}");
                    }
                    finally
                    {
                        job.Upload.Memory?.Free();
                        job.Upload.Memory = null;
                    }
                }
                else job.Upload.Memory?.Free();
                long ticks = GlTimings.Now - start;
                GlTimings.TextureUploads += ticks;
                Interlocked.Add(ref StartupStats.GlUploadTicks, ticks);
                Interlocked.Increment(ref uploaded);
                Interlocked.Add(ref uploadedBytes, job.Bytes);
                if (ticks > Interlocked.Read(ref longestTicks)) Interlocked.Exchange(ref longestTicks, ticks);
                if (ticks * 10 > Stopwatch.Frequency) StartupStats.Mark($"background upload of {job.Upload.Width}x{job.Upload.Height}x{job.Upload.Depth} {job.Upload.Format} ({job.Bytes >> 10} KiB, {job.Upload.MipCount} mips) took {ticks * 1000.0 / Stopwatch.Frequency:F0} ms");
                Done(job);
                return true;
            }
            return false;
        }
    }

    /// The device thread's side of the background uploads (GlBackgroundUploads), on the device
    /// thread while it has no frame to execute.
    internal interface IBackgroundUploader
    {
        /// The GPU is near enough behind the uploads handed to it for another (false: try again
        /// soon).
        bool CaughtUp();

        /// Uploads the texels into the texture and applies its sampler settings. The caller frees
        /// what is left of the texels.
        void Upload(DeviceTexture texture, TexelUpload upload, GlTextures.SamplerSettings sampler, long bytes);
    }

    /// OpenGL's background uploads: on the GL thread, a fence after each 32 MiB.
    internal sealed unsafe class GlUploader : IBackgroundUploader
    {
        public static readonly GlUploader Instance = new();

        // The GPU is kept at most this far behind the uploads handed to it: a fence follows each
        // such amount, and no more is uploaded until it has passed. Without it Mesa's d3d12
        // driver let a backlog of uploads build up and then blocked one small upload for
        // seconds (the GL thread with it, and the frame waiting behind).
        const long InFlightBytes = 32L << 20;
        long sinceFence;
        GlSync fence;
        bool fenced;
        const uint SyncGpuCommandsComplete = 0x9117, TimeoutExpired = 0x911B;

        /// The GPU has caught up with the uploads before the last fence (GL thread).
        public bool CaughtUp()
        {
            if (!fenced) return true;
            if (N.glClientWaitSync(fence, default, 0) == TimeoutExpired) return false;
            N.glDeleteSync(fence);
            fenced = false;
            return true;
        }

        public void Upload(DeviceTexture texture, TexelUpload upload, GlTextures.SamplerSettings sampler, long bytes)
        {
            try
            {
                upload.Execute(texture);
                GlTextures.ApplySamplerNow(sampler, texture);
            }
            finally
            {
                sinceFence += bytes;
                if (sinceFence >= InFlightBytes)
                {
                    fence = N.glFenceSync(SyncGpuCommandsComplete, default);
                    N.glFlush();
                    fenced = true;
                    sinceFence = 0;
                }
            }
        }
    }
}
