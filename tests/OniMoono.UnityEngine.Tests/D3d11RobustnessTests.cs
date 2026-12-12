using System;
using System.Collections.Generic;
using System.IO;
using OniMoono.Desktop;
using OniMoono.Desktop.D3d11;
using OniMoono.Desktop.Gl;
using OniMoono.Desktop.Vulkan;
using Xunit;

namespace OniMoono.Tests
{
    /// The Direct3D 11 start-up guard (VkStartGuard with GuardNames.D3d11: a start that never got
    /// its first frames on screen keeps auto off Direct3D 11 for that GPU, driver and build) and
    /// the fault hooks' names (ONI_D3D11_FAIL).
    public class D3d11RobustnessTests
    {
        static readonly D3d11GpuIdentity Rtx = new(0x10DE, 0x2204, "32.0.16.1088", "NVIDIA GeForce RTX 3090", false);

        [Fact]
        public void TheKeyNamesGpuDriverAndBuild()
        {
            Assert.Equal("gpu 10de:2204 driver 32.0.16.1088 build b1", Renderers.D3d11GuardKey(Rtx, "b1"));
            Assert.NotEqual(Renderers.D3d11GuardKey(Rtx, "b1"), Renderers.D3d11GuardKey(Rtx with { Driver = "32.0.16.1089" }, "b1"));
            Assert.NotEqual(Renderers.D3d11GuardKey(Rtx, "b1"), Renderers.D3d11GuardKey(Rtx with { DeviceId = 0x2206 }, "b1"));
        }

        [Fact]
        public void AStartThatNeverClearedKeepsAutoOffDirect3D11()
        {
            string key = Renderers.D3d11GuardKey(Rtx, "b1"), other = Renderers.D3d11GuardKey(Rtx, "b2");
            var names = GuardNames.D3d11;
            var (refusal, lines) = VkStartGuard.Enter([], key, honour: true, names);
            Assert.Null(refusal);
            Assert.Equal(["starting\t" + key], lines);
            (refusal, lines) = VkStartGuard.Enter(lines, key, honour: true, names);
            Assert.Equal($"Direct3D 11 did not finish starting in an earlier run with this GPU, driver and Moono build ({key}); the next renderer is used "
                         + "until one of them changes (--renderer d3d11 tries Direct3D 11 again)", refusal);
            Assert.Equal(["crashed\t" + key], lines);
            (refusal, _) = VkStartGuard.Enter(lines, other, honour: true, names);
            Assert.Null(refusal);
            // --renderer d3d11 (not auto) tries, and its clean start clears the key.
            (refusal, lines) = VkStartGuard.Enter(lines, key, honour: false, names);
            Assert.Null(refusal);
            Assert.Empty(VkStartGuard.Cleared(lines, key));
        }

        [Fact]
        public void TheGuardFileIsDirect3D11sOwn()
        {
            var dir = Path.Combine(Path.GetTempPath(), "oni-guard-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = VkStartGuard.FileIn(dir, GuardNames.D3d11);
                Assert.Equal("d3d11-start-guard.txt", Path.GetFileName(path));
                Assert.NotEqual(VkStartGuard.FileIn(dir), path);
                var guard = new VkStartGuard(path, Renderers.D3d11GuardKey(Rtx, "b1"), GuardNames.D3d11);
                Assert.Null(guard.Enter(honour: true));
                // A crash: the next start under auto is refused, Vulkan's file untouched.
                Assert.StartsWith("Direct3D 11 did not finish", new VkStartGuard(path, guard.Key, GuardNames.D3d11).Enter(honour: true));
                Assert.False(File.Exists(VkStartGuard.FileIn(dir)));
                var tried = new VkStartGuard(path, guard.Key, GuardNames.D3d11);
                Assert.Null(tried.Enter(honour: false));
                tried.Clear();
                Assert.False(File.Exists(path));
                // A clean fallback (the device could not start) leaves no line.
                Assert.Null(guard.Enter(honour: true));
                guard.Abandon();
                Assert.False(File.Exists(path));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void FaultNamesAreChecked()
        {
            Assert.Empty(D3d11Fault.Unknown("factory,adapter,device,debug,swapchain,presenter,screen,exclusive-refused"));
            Assert.Empty(D3d11Fault.Unknown("removed-after:1, mode-changed-after:300,enter-hold:2000,crash-at:30,guard-build:x"));
            Assert.Empty(D3d11Fault.Unknown(null));
            Assert.Equal(["swapchian", "removed-after:0", "crash-at:x", "guard-build", "device:3"],
                D3d11Fault.Unknown("swapchian,removed-after:0,crash-at:x,guard-build,device:3"));
        }

        /// A resource call that finds the device removed stops the device (#140: CreateBuffer and
        /// CreateTexture2D returned DXGI_ERROR_DEVICE_REMOVED for every upload after it, each an
        /// engine fault); other failures, E_OUTOFMEMORY among them, leave it going.
        [Fact]
        public void AResourceCallThatFindsTheDeviceRemovedStopsTheDevice()
        {
            static Exception Failed(int hr)
            {
                try
                {
                    D3d11Context.Check(hr, "CreateBuffer (10304 bytes, D3D11_BIND_VERTEX_BUFFER)");
                    return null;
                }
                catch (D3d11UnavailableException e)
                {
                    return e;
                }
            }
            var removed = Failed(Dxgi.ErrorDeviceRemoved);
            Assert.Equal(Dxgi.ErrorDeviceRemoved, ((D3d11UnavailableException)removed).Hr);
            Assert.Equal("the graphics device was lost (CreateBuffer (10304 bytes, D3D11_BIND_VERTEX_BUFFER) failed (DXGI_ERROR_DEVICE_REMOVED))", D3d11Device.LostIn(removed));
            Assert.NotNull(D3d11Device.LostIn(Failed(Dxgi.ErrorDeviceHung)));
            Assert.NotNull(D3d11Device.LostIn(Failed(Dxgi.ErrorDeviceReset)));
            Assert.NotNull(D3d11Device.LostIn(Failed(Dxgi.ErrorDriverInternal)));
            var outOfMemory = Failed(D3D11.E_OUTOFMEMORY);
            Assert.Equal(D3D11.E_OUTOFMEMORY, ((D3d11UnavailableException)outOfMemory).Hr);
            Assert.Null(D3d11Device.LostIn(outOfMemory));
            Assert.Null(D3d11Device.LostIn(new D3d11UnavailableException("Direct3D 11 is Windows only")));
            Assert.Null(D3d11Device.LostIn(new InvalidOperationException("DXGI_ERROR_DEVICE_REMOVED")));
            Assert.Null(Failed(0));
        }

        [Fact]
        public void TheMemoryLineNamesWhatRanOut()
        {
            var machine = new OniMoono.Engine.MachineSample { RamAvailable = 400_000_000, RamTotal = 8_000_000_000, Committed = 15_900_000_000, CommitLimit = 16_000_000_000 };
            string line = OniMoono.Engine.LogTraces.MemoryAt("Direct3D 11's first E_OUTOFMEMORY", machine);
            Assert.StartsWith("memory at Direct3D 11's first E_OUTOFMEMORY: ", line);
            Assert.Contains("managed heap ", line);
            Assert.EndsWith("; the system: RAM 400 MB of 8,000 MB free, committed 15,900 MB of a 16,000 MB limit", line);
            Assert.StartsWith("memory at an OutOfMemoryException: ", OniMoono.Engine.LogTraces.MemoryAtOutOfMemory(machine));
            Assert.StartsWith("memory at a failure: ", OniMoono.Engine.LogTraces.MemoryAt("a failure", null));
        }

        /// A failed command's report that throws (its memory figures out of memory, crashes#35)
        /// does not end the device thread with that exception in place of the command's.
        [Fact]
        public void AReportThatThrowsLeavesTheDeviceThreadRunning()
        {
            var reported = new List<Exception>();
            var worker = new OniMoono.Desktop.Gl.GlWorker(commandFailed: e =>
            {
                reported.Add(e);
                throw new OutOfMemoryException();
            });
            var failure = new InvalidOperationException("CreateTexture2D failed (0x8007000E)");
            worker.Failed(failure);
            Assert.Same(failure, Assert.Single(reported));
        }
    }
}
