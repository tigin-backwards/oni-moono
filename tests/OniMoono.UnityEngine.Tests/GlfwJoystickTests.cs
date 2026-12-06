using Brutal.GlfwApi;
using OniMoono.Desktop;
using Xunit;

namespace OniMoono.Tests
{
    /// GLFW starts without its joystick support (crash 2026-12-06-f4239431): the binding's
    /// Glfw.Init sets a joystick callback, which starts it, and on Windows every HID device's
    /// arrival then lists DirectInput devices on the main thread. glfwSetJoystickCallback returns
    /// the callback it replaces: none after our init, the binding's after Glfw.Init. GLFW's Null
    /// platform needs no display.
    public class GlfwJoystickTests
    {
        [Fact]
        public void InitSetsNoJoystickCallback()
        {
            Glfw.SetInitHint(GlfwInitHint.Platform, (int)Brutal.GlfwApi.GlfwPlatform.Null);
            try
            {
                Assert.True(OniMoono.Desktop.GlfwPlatform.InitWithoutJoysticks());
                Assert.Null(Glfw.PInvoke.SetJoystickCallback(null));
                // The monitor callback is the binding's, as after Glfw.Init.
                var monitorCallback = Glfw.PInvoke.SetMonitorCallback(null);
                Assert.NotNull(monitorCallback);
                Glfw.PInvoke.SetMonitorCallback(monitorCallback);
                // The binding knows GLFW is initialized: its Terminate ends it.
                Glfw.Terminate();
                Assert.Equal(0, (int)Glfw.PInvoke.GetPlatform());
                Assert.True(Glfw.Init());
                Assert.NotNull(Glfw.PInvoke.SetJoystickCallback(null));
            }
            finally
            {
                Glfw.Terminate();
                Glfw.SetInitHint(GlfwInitHint.Platform, 0x00060000); // GLFW_ANY_PLATFORM
            }
        }
    }
}
