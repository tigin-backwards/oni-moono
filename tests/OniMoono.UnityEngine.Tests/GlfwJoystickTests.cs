using System;
using System.Runtime.InteropServices;
using OniMoono.Desktop;
using Xunit;
using static OniMoono.Desktop.Glfw;

namespace OniMoono.Tests
{
    /// GLFW starts without its joystick support (crash 2026-12-06-f4239431): with it, on Windows
    /// every HID device's arrival lists DirectInput devices on the main thread. Any of GLFW's
    /// joystick functions starts it, and we bind none; glfwSetJoystickCallback, asked for here
    /// alone, returns the callback it replaces. GLFW's Null platform needs no display.
    public unsafe class GlfwJoystickTests
    {
        [Fact]
        public void InitSetsNoJoystickCallback()
        {
            glfwInitHint(GLFW_PLATFORM, GLFW_PLATFORM_NULL);
            try
            {
                Assert.True(Glfw.Init());
                Assert.True(NoCallback());
                Assert.True(glfwSetMonitorCallback(null) != null);
            }
            finally
            {
                Glfw.Terminate();
                glfwInitHint(GLFW_PLATFORM, GLFW_ANY_PLATFORM);
            }
        }

        [Fact]
        public void No_joystick_function_is_bound()
            => Assert.DoesNotContain(typeof(Glfw).GetFields((System.Reflection.BindingFlags)(-1)), f => f.Name.Contains("Joystick", StringComparison.Ordinal) || f.Name.Contains("Gamepad", StringComparison.Ordinal));

        internal static bool NoCallback() => ((delegate* unmanaged[Cdecl]<nint, nint>)Export("glfwSetJoystickCallback"))(0) == 0;

        /// A function of GLFW's that the player doesn't use.
        internal static nint Export(string name)
            => NativeLibrary.GetExport(NativeLibrary.Load(OperatingSystem.IsWindows() ? "glfw3" : "glfw", typeof(Glfw).Assembly, null), name);
    }
}
