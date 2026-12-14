#nullable enable
using System;
using System.Runtime.InteropServices;
using OniMoono.Host;

namespace OniMoono.TestHooks
{
    /// ONI_TEST_CAMERA_POINTER=1 (scripts/smooth-camera-pans.sh, the sandbox on Windows): the smooth
    /// camera's display thread reads the pointer and its buttons as the launcher's window took
    /// them from its messages (camera_test_pointer), not the system's. The pans post their drags
    /// to that window without moving the real pointer, so the display otherwise saw no button held
    /// and followed a drag only through the game's frames.
    internal static class TestCameraPointer
    {
        static readonly object gate = new();
        static double u = .5, v = .5;
        static int buttons;

        public static void Install()
        {
            if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("ONI_TEST_CAMERA_POINTER") != "1") return;
            TestHookSeam.SandboxPointer = (button, action, x, y) =>
            {
                lock (gate)
                {
                    if (button < 0) (u, v) = (x, y);
                    else if (button < 3) buttons = action != 0 ? buttons | 1 << button : buttons & ~(1 << button);
                    camera_test_pointer((float)u, (float)v, buttons);
                }
            };
        }

        [DllImport("OniMoonoAsyncCamera.dll")] static extern void camera_test_pointer(float u, float v, int buttons);
    }
}
