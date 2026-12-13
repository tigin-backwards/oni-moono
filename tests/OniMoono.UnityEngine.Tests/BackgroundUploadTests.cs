using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using OniMoono.Desktop.Gl;
using OniMoono.Engine.Rendering;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// The background uploads' queue as every device uses it (GlBackgroundUploads with a device's
    /// IBackgroundUploader): the device thread's idle work uploads loaded textures as their texels
    /// are read (several readers, starting in load order), waits while the device says the GPU is
    /// too far behind, leaves due presenter work first, and drops a texture taken back for its
    /// release.
    public class BackgroundUploadTests : EngineTest
    {
        sealed class Device : IBackgroundUploader
        {
            public bool Behind;
            public readonly List<(DeviceTexture Texture, int Width, int Height, int Mips, long Base, long Bytes, GlTextures.SamplerSettings Sampler)> Uploads = new();

            public bool CaughtUp() => !Behind;

            public void Upload(DeviceTexture texture, TexelUpload upload, GlTextures.SamplerSettings sampler, long bytes)
            {
                Assert.NotNull(upload.Memory);
                Uploads.Add((texture, upload.Width, upload.Height, upload.MipCount, upload.Base, bytes, sampler));
            }
        }

        readonly GlWorker worker = new();
        readonly Device device = new();

        static Texture2DNative Native(Texture2D t) => (Texture2DNative)t.Native;

        /// A non-readable texture as loaded from an asset file, queued as GraphicsDevice.QueueUpload
        /// queues one loaded on the main thread.
        static DeviceTexture Queued(int width, int height, int mips = 1)
        {
            var native = Native(TextureQualityTests.Asset(width, height, TextureFormat.RGBA32, mips, readable: false));
            Assert.True(GlBackgroundUploads.Queue(native));
            Assert.False(native.HasTexels);
            var g = Assert.IsType<DeviceTexture>(native.Gpu);
            Assert.NotNull(g.Background);
            return g;
        }

        /// Runs the device thread's idle work until `count` uploads are done (the readers read on
        /// their own threads).
        void RunUntil(int count)
        {
            var clock = Stopwatch.StartNew();
            while (device.Uploads.Count < count)
            {
                if (clock.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException($"{device.Uploads.Count} of {count} uploads");
                if (!worker.HasIdleWork() || !worker.IdleWork()) Thread.Sleep(1);
            }
        }

        /// Waits until a queued texture is read and in the device thread's ready queue.
        void WaitUntilReady()
        {
            var clock = Stopwatch.StartNew();
            while (!worker.HasIdleWork())
            {
                if (clock.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("no texture read");
                Thread.Yield();
            }
        }

        [Fact]
        public void LoadedTexturesGoUpInLoadOrder()
        {
            GlBackgroundUploads.Start(worker, device);
            var first = Queued(16, 8);
            // Reads start in load order and uploads follow them as they finish: the second is
            // queued once the first is read and in the ready queue, or a reader may finish it
            // first (as on a 3-CPU macOS runner, where the small second texture went up first).
            // A finished read alone is not enough: the reader sets Read before it enqueues.
            WaitUntilReady();
            var second = Queued(4, 4);
            RunUntil(2);
            Assert.Same(first, device.Uploads[0].Texture);
            Assert.Same(second, device.Uploads[1].Texture);
            Assert.Equal((16, 8, 16L * 8 * 4), (device.Uploads[0].Width, device.Uploads[0].Height, device.Uploads[0].Bytes));
            Assert.Equal((4, 4, 4L * 4 * 4), (device.Uploads[1].Width, device.Uploads[1].Height, device.Uploads[1].Bytes));
            // The texture's own sampler settings (TextureQualityTests.Asset: bilinear, anisotropy 4).
            Assert.Equal(FilterMode.Bilinear, device.Uploads[0].Sampler.FilterMode);
            Assert.Equal(4, device.Uploads[0].Sampler.Aniso);
            Assert.False(GlBackgroundUploads.Pending);
            Assert.False(worker.HasIdleWork());
        }

        [Fact]
        public void NothingGoesUpWhileTheGpuIsBehind()
        {
            GlBackgroundUploads.Start(worker, device);
            device.Behind = true;
            Queued(8, 8);
            WaitUntilReady();
            // Could not go on, with work left: the device thread tries again soon.
            Assert.False(worker.IdleWork());
            Assert.Empty(device.Uploads);
            device.Behind = false;
            RunUntil(1);
        }

        [Fact]
        public void ATextureTakenBackForItsReleaseIsDropped()
        {
            GlBackgroundUploads.Start(worker, device);
            var dropped = Queued(8, 8);
            GlBackgroundUploads.Claim(dropped, null);
            Assert.Null(dropped.Background);
            var kept = Queued(4, 4);
            RunUntil(1);
            Assert.Same(kept, Assert.Single(device.Uploads).Texture);
            Assert.False(GlBackgroundUploads.Pending);
        }

        /// A texture dropped while a reader reads it is let go at once (#156: a mipmap limit change
        /// at start-up drops and queues every texture again, and waiting for each read took the
        /// main thread through the readers' whole backlog without the window's messages). The
        /// reader frees what it read, and nothing goes up.
        [Fact]
        public void ADropDoesNotWaitForTheRead()
        {
            GlBackgroundUploads.Start(worker, device);
            using var reading = new ManualResetEvent(false);
            using var release = new ManualResetEvent(false);
            GlBackgroundUploads.ReadingForTests = () =>
            {
                reading.Set();
                release.WaitOne(TimeSpan.FromSeconds(10));
            };
            try
            {
                var dropped = Queued(8, 8);
                Assert.True(reading.WaitOne(TimeSpan.FromSeconds(10)), "no reader took the texture");
                var claim = new Thread(() => GlBackgroundUploads.Claim(dropped, null)) { IsBackground = true };
                claim.Start();
                Assert.True(claim.Join(TimeSpan.FromSeconds(5)), "the drop waited for the read");
                Assert.Null(dropped.Background);
                Assert.False(GlBackgroundUploads.Pending);
            }
            finally
            {
                GlBackgroundUploads.ReadingForTests = null;
                release.Set();
            }
            var kept = Queued(4, 4);
            RunUntil(1);
            Assert.Same(kept, Assert.Single(device.Uploads).Texture);
            Assert.False(GlBackgroundUploads.Pending);
        }

        [Fact]
        public void APresentersDueWorkGoesFirst()
        {
            bool due = true;
            int pictures = 0;
            worker.HasIdleWork = () => due;
            worker.IdleWork = () =>
            {
                pictures++;
                due = false;
                return true;
            };
            GlBackgroundUploads.Start(worker, device);
            Queued(8, 8);
            Assert.True(worker.IdleWork());
            Assert.Equal(1, pictures);
            RunUntil(1);
            Assert.Equal(1, pictures);
        }

        [Fact]
        public void TheMipmapLimitLeavesTheLargestLevelsOut()
        {
            GlBackgroundUploads.Start(worker, device);
            TextureQuality.Apply(1, TextureQuality.AnisoPerTexture);
            try
            {
                Queued(64, 32, mips: 7);
                RunUntil(1);
            }
            finally
            {
                TextureQuality.Apply(0, TextureQuality.AnisoPerTexture);
            }
            var u = device.Uploads[0];
            Assert.Equal((32, 16, 6), (u.Width, u.Height, u.Mips));
            // Texels in memory (no file to read from): all of them, the upload starting past level 0.
            Assert.Equal(64L * 32 * 4, u.Base);
        }

        /// A draw's claim of a texture whose texels are read from a slow disk: the main thread
        /// waits taking the window's messages, whether a reader reads them or a worker reads them
        /// for it (anonymous hang reports: a claim read for 28 s, and Windows ended the game).
        [Fact]
        public void AClaimWaitingForAReaderTakesTheWindowsMessages()
        {
            GlBackgroundUploads.Start(worker, device);
            var previous = OniMoono.Engine.Platform.PlatformServices.Current;
            var platform = new TexelReadPumpTests.CountingPlatform();
            OniMoono.Engine.Platform.PlatformServices.Install(platform);
            using var reading = new ManualResetEvent(false);
            GlBackgroundUploads.ReadingForTests = () =>
            {
                reading.Set();
                Thread.Sleep(400);
            };
            try
            {
                var g = Queued(8, 8);
                Assert.True(reading.WaitOne(TimeSpan.FromSeconds(10)), "no reader took the texture");
                GlBackgroundUploads.Claim(g, worker);
                Assert.Null(g.Background);
                Assert.True(platform.Pumps > 0, "no messages taken while waiting 400 ms for the read");
                Assert.False(GlBackgroundUploads.Pending);
            }
            finally
            {
                GlBackgroundUploads.ReadingForTests = null;
                OniMoono.Engine.Platform.PlatformServices.Install(previous);
            }
        }

        [Fact]
        public void AClaimReadingTexelsItselfReadsOnAWorkerTakingTheWindowsMessages()
        {
            GlBackgroundUploads.Start(worker, device);
            var previous = OniMoono.Engine.Platform.PlatformServices.Current;
            var platform = new TexelReadPumpTests.CountingPlatform();
            OniMoono.Engine.Platform.PlatformServices.Install(platform);
            int readers = Math.Max(2, Environment.ProcessorCount / 4), busy = 0, main = Environment.CurrentManagedThreadId, readOn = -1;
            using var release = new ManualResetEvent(false);
            GlBackgroundUploads.ReadingForTests = () =>
            {
                if (Thread.CurrentThread.Name == "Texel reader")
                {
                    Interlocked.Increment(ref busy);
                    release.WaitOne(TimeSpan.FromSeconds(10));
                    return;
                }
                readOn = Environment.CurrentManagedThreadId;
                Thread.Sleep(400);
            };
            try
            {
                // Every reader held on a texture of its own: the next one stays queued.
                for (int i = 0; i < readers; i++) Queued(4, 4);
                var clock = Stopwatch.StartNew();
                while (Volatile.Read(ref busy) < readers)
                {
                    if (clock.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException($"{busy} of {readers} readers busy");
                    Thread.Yield();
                }
                var g = Queued(8, 8);
                GlBackgroundUploads.Claim(g, worker);
                Assert.Null(g.Background);
                Assert.NotEqual(-1, readOn);
                Assert.NotEqual(main, readOn);
                Assert.True(platform.Pumps > 0, "no messages taken during a 400 ms read");
            }
            finally
            {
                GlBackgroundUploads.ReadingForTests = null;
                release.Set();
                OniMoono.Engine.Platform.PlatformServices.Install(previous);
            }
            RunUntil(readers);
            Assert.False(GlBackgroundUploads.Pending);
        }
    }
}
