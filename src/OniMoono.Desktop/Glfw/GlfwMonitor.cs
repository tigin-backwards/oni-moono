using System;
using static OniMoono.Desktop.Glfw;

namespace OniMoono.Desktop
{
    /// A connected monitor, or none (Null). GLFW reads the monitor it is given without checking it,
    /// so nothing here may be asked of Null. Every read is a call.
    internal readonly unsafe record struct GlfwMonitor(nint Handle)
    {
        public static GlfwMonitor Null => default;

        public bool IsNull => Handle == 0;

        /// Its top left corner on the desktop.
        public Int2 Position
        {
            get
            {
                int x, y;
                glfwGetMonitorPos(Handle, &x, &y);
                return new(x, y);
            }
        }

        /// Its current mode: the desktop's, or a fullscreen window's. All 0 when the system
        /// doesn't say (glfwGetVideoMode's NULL).
        public GlfwVidMode VideoMode => glfwGetVideoMode(Handle) is var mode && mode != null ? *mode : default;

        /// Its current mode's size.
        public Int2 Size => VideoMode is var mode ? new(mode.Width, mode.Height) : default;

        /// GLFW's own list, until the monitor changes.
        public ReadOnlySpan<GlfwVidMode> VideoModes
        {
            get
            {
                int count;
                var modes = glfwGetVideoModes(Handle, &count);
                return new(modes, modes == null ? 0 : count);
            }
        }

        /// In millimeters.
        public Int2 PhysicalSize
        {
            get
            {
                int width, height;
                glfwGetMonitorPhysicalSize(Handle, &width, &height);
                return new(width, height);
            }
        }

        public float ContentScale
        {
            get
            {
                float x, y;
                glfwGetMonitorContentScale(Handle, &x, &y);
                return x;
            }
        }

        /// The part of it that windows get: without the taskbar or the menu bar.
        public (Int2 Position, Int2 Size) WorkArea
        {
            get
            {
                int x, y, width, height;
                glfwGetMonitorWorkarea(Handle, &x, &y, &width, &height);
                return (new(x, y), new(width, height));
            }
        }
    }
}
