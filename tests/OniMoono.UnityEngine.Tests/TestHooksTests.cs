#nullable enable
using System.Runtime.CompilerServices;
using OniMoono.Host;
using Xunit;

namespace OniMoono.Tests
{
    /// The test hooks' seam (src/OniMoono.Host/TestHookSeam.cs) and their options
    /// (src/OniMoono.TestHooks/HookOptions.cs), compiled in here. Options.Parse reads the hooks'
    /// options here as in a test build of the player (ModuleSetup).
    public class TestHooksTests
    {
        [ModuleInitializer]
        internal static void ModuleSetup() => TestHookSeam.Option = HookOptions.Read;

        /// Without OniMoono.TestHooks.dll beside it (none is beside the tests), nothing loads.
        [Fact]
        public void NoHooksAssemblyLoadsNothing() => Assert.Null(TestHookSeam.Load());

        [Fact]
        public void HookOptionsReadTheirsOnly()
        {
            var o = new Options();
            Assert.Equal(-1, HookOptions.Read(["--frames", "3"], 0, o));
            Assert.Equal(1, HookOptions.Read(["--test-native-crash", "worker:300"], 0, o));
            Assert.Equal(("worker", 300), (o.TestNativeCrash, o.TestNativeCrashFrame));
            Assert.Equal(-2, HookOptions.Read(["--test-native-crash", "nowhere"], 0, o));
            Assert.Equal(-2, HookOptions.Read(["--dxgi-fault", "bogus"], 0, o));
            Assert.Equal(2, HookOptions.Read(["x", "--audio-wav", "/tmp/w"], 1, o));
            Assert.Equal(System.IO.Path.GetFullPath("/tmp/w"), o.AudioWav);
        }
    }
}
