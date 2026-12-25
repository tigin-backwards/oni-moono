using System;
using System.Reflection;
using System.Runtime.InteropServices;
using OniMoono.Desktop.D3d11;
using static OniMoono.Desktop.Vulkan.Vk;

namespace OniMoono.Desktop
{
    /// What we use of GLFW, under its C names: declared from glfw3.h and glfw3native.h of GLFW
    /// 3.5.1, and checked against them by scripts/c-header-check.sh. (Glfw.Calls.cs has the calls
    /// that need more than passing on.) Windows, monitors and cursors are addresses, text is UTF-8
    /// ending in 0, sizes and positions are in GLFW's points.
    ///
    /// Function pointers, not DllImports, because the library's name differs between systems. A
    /// new function needs its field and its line in the constructor.
    [NotNative("GLFW's functions and structs; glfw3.h is not in the Windows SDK, and scripts/c-header-check.sh checks each against it")]
    internal static unsafe partial class Glfw
    {
        // Booleans
        public const int GLFW_FALSE = 0, GLFW_TRUE = 1;

        // glfwInitHint
        public const int GLFW_PLATFORM = 0x00050003, GLFW_COCOA_CHDIR_RESOURCES = 0x00051001;

        // Platforms
        public const int GLFW_ANY_PLATFORM = 0x00060000, GLFW_PLATFORM_WAYLAND = 0x00060003, GLFW_PLATFORM_X11 = 0x00060004, GLFW_PLATFORM_NULL = 0x00060005;

        // Window hints, and attributes where the window has them
        public const int GLFW_FOCUSED = 0x00020001, GLFW_VISIBLE = 0x00020004, GLFW_DECORATED = 0x00020005, GLFW_AUTO_ICONIFY = 0x00020006,
            GLFW_MAXIMIZED = 0x00020008, GLFW_FOCUS_ON_SHOW = 0x0002000C, GLFW_POSITION_X = 0x0002000E, GLFW_POSITION_Y = 0x0002000F,
            GLFW_DEPTH_BITS = 0x00021005, GLFW_STENCIL_BITS = 0x00021006, GLFW_DOUBLEBUFFER = 0x00021010, GLFW_CLIENT_API = 0x00022001,
            GLFW_CONTEXT_VERSION_MAJOR = 0x00022002, GLFW_CONTEXT_VERSION_MINOR = 0x00022003, GLFW_OPENGL_FORWARD_COMPAT = 0x00022006,
            GLFW_OPENGL_DEBUG_CONTEXT = 0x00022007, GLFW_OPENGL_PROFILE = 0x00022008, GLFW_X11_CLASS_NAME = 0x00024001,
            GLFW_X11_INSTANCE_NAME = 0x00024002, GLFW_WAYLAND_APP_ID = 0x00026001;

        // Their values
        public const uint GLFW_ANY_POSITION = 0x80000000;
        public const int GLFW_NO_API = 0, GLFW_OPENGL_API = 0x00030001, GLFW_OPENGL_CORE_PROFILE = 0x00032001;

        // glfwSetInputMode
        public const int GLFW_CURSOR = 0x00033001, GLFW_CURSOR_NORMAL = 0x00034001, GLFW_CURSOR_HIDDEN = 0x00034002, GLFW_CURSOR_DISABLED = 0x00034003,
            GLFW_CURSOR_CAPTURED = 0x00034004;

        public enum GlfwKey
        {
            Unknown = -1, Space = 32, Apostrophe = 39, Comma = 44, Minus = 45, Period = 46, Slash = 47, Number0 = 48, Number1 = 49, Number2 = 50,
            Number3 = 51, Number4 = 52, Number5 = 53, Number6 = 54, Number7 = 55, Number8 = 56, Number9 = 57, Semicolon = 59, Equal = 61, A = 65,
            B = 66, C = 67, D = 68, E = 69, F = 70, G = 71, H = 72, I = 73, J = 74, K = 75, L = 76, M = 77, N = 78, O = 79, P = 80, Q = 81, R = 82,
            S = 83, T = 84, U = 85, V = 86, W = 87, X = 88, Y = 89, Z = 90, LeftBracket = 91, Backslash = 92, RightBracket = 93, GraveAccent = 96,
            World1 = 161, World2 = 162, Escape = 256, Enter = 257, Tab = 258, Backspace = 259, Insert = 260, Delete = 261, Right = 262, Left = 263,
            Down = 264, Up = 265, PageUp = 266, PageDown = 267, Home = 268, End = 269, CapsLock = 280, ScrollLock = 281, NumLock = 282,
            PrintScreen = 283, Pause = 284, F1 = 290, F2 = 291, F3 = 292, F4 = 293, F5 = 294, F6 = 295, F7 = 296, F8 = 297, F9 = 298, F10 = 299,
            F11 = 300, F12 = 301, F13 = 302, F14 = 303, F15 = 304, F16 = 305, F17 = 306, F18 = 307, F19 = 308, F20 = 309, F21 = 310, F22 = 311,
            F23 = 312, F24 = 313, F25 = 314, Kp0 = 320, Kp1 = 321, Kp2 = 322, Kp3 = 323, Kp4 = 324, Kp5 = 325, Kp6 = 326, Kp7 = 327, Kp8 = 328,
            Kp9 = 329, KpDecimal = 330, KpDivide = 331, KpMultiply = 332, KpSubtract = 333, KpAdd = 334, KpEnter = 335, KpEqual = 336,
            LeftShift = 340, LeftControl = 341, LeftAlt = 342, LeftSuper = 343, RightShift = 344, RightControl = 345, RightAlt = 346,
            RightSuper = 347, Menu = 348,
        }

        /// What a key or a button did.
        public enum GlfwAction { Release = 0, Press = 1, Repeat = 2 }

        [Flags]
        public enum GlfwModifier { Shift = 0x01, Control = 0x02, Alt = 0x04, Super = 0x08, CapsLock = 0x10, NumLock = 0x20 }

        public struct GlfwVidMode
        {
            public int Width, Height, RedBits, GreenBits, BlueBits, RefreshRate;
        }

        /// 32-bit RGBA, not premultiplied, from the top left.
        public struct GlfwImage
        {
            public int Width, Height;
            public byte* Pixels;
        }

        public static readonly delegate* unmanaged[Cdecl]<int, int, void> glfwInitHint;
        public static readonly delegate* unmanaged[Cdecl]<int> glfwInit;
        public static readonly delegate* unmanaged[Cdecl]<void> glfwTerminate;
        public static readonly delegate* unmanaged[Cdecl]<int, int> glfwPlatformSupported;
        public static readonly delegate* unmanaged[Cdecl]<int> glfwGetPlatform;
        public static readonly delegate* unmanaged[Cdecl]<byte**, int> glfwGetError;
        public static readonly delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<int, byte*, void>, delegate* unmanaged[Cdecl]<int, byte*, void>> glfwSetErrorCallback;
        public static readonly delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<nint, int, void>, delegate* unmanaged[Cdecl]<nint, int, void>> glfwSetMonitorCallback;
        public static readonly delegate* unmanaged[Cdecl]<int*, nint*> glfwGetMonitors;
        public static readonly delegate* unmanaged[Cdecl]<nint> glfwGetPrimaryMonitor;
        public static readonly delegate* unmanaged[Cdecl]<nint, int*, int*, void> glfwGetMonitorPos;
        public static readonly delegate* unmanaged[Cdecl]<nint, int*, int*, int*, int*, void> glfwGetMonitorWorkarea;
        public static readonly delegate* unmanaged[Cdecl]<nint, int*, int*, void> glfwGetMonitorPhysicalSize;
        public static readonly delegate* unmanaged[Cdecl]<nint, float*, float*, void> glfwGetMonitorContentScale;
        public static readonly delegate* unmanaged[Cdecl]<nint, int*, GlfwVidMode*> glfwGetVideoModes;
        public static readonly delegate* unmanaged[Cdecl]<nint, GlfwVidMode*> glfwGetVideoMode;
        public static readonly delegate* unmanaged[Cdecl]<void> glfwDefaultWindowHints;
        public static readonly delegate* unmanaged[Cdecl]<int, int, void> glfwWindowHint;
        public static readonly delegate* unmanaged[Cdecl]<int, byte*, void> glfwWindowHintString;
        public static readonly delegate* unmanaged[Cdecl]<int, int, byte*, nint, nint, nint> glfwCreateWindow;
        public static readonly delegate* unmanaged[Cdecl]<nint, void> glfwDestroyWindow;
        public static readonly delegate* unmanaged[Cdecl]<nint, int, void> glfwSetWindowShouldClose;
        public static readonly delegate* unmanaged[Cdecl]<nint, byte*, void> glfwSetWindowTitle;
        public static readonly delegate* unmanaged[Cdecl]<nint, int, GlfwImage*, void> glfwSetWindowIcon;
        public static readonly delegate* unmanaged[Cdecl]<nint, int*, int*, void> glfwGetWindowPos;
        public static readonly delegate* unmanaged[Cdecl]<nint, int, int, void> glfwSetWindowPos;
        public static readonly delegate* unmanaged[Cdecl]<nint, int*, int*, void> glfwGetWindowSize;
        public static readonly delegate* unmanaged[Cdecl]<nint, int, int, void> glfwSetWindowSize;
        public static readonly delegate* unmanaged[Cdecl]<nint, int*, int*, void> glfwGetFramebufferSize;
        public static readonly delegate* unmanaged[Cdecl]<nint, int*, int*, int*, int*, void> glfwGetWindowFrameSize;
        public static readonly delegate* unmanaged[Cdecl]<nint, float*, float*, void> glfwGetWindowContentScale;
        public static readonly delegate* unmanaged[Cdecl]<nint, void> glfwMaximizeWindow;
        public static readonly delegate* unmanaged[Cdecl]<nint, void> glfwRestoreWindow;
        public static readonly delegate* unmanaged[Cdecl]<nint, void> glfwShowWindow;
        public static readonly delegate* unmanaged[Cdecl]<nint, void> glfwHideWindow;
        public static readonly delegate* unmanaged[Cdecl]<nint, nint> glfwGetWindowMonitor;
        public static readonly delegate* unmanaged[Cdecl]<nint, nint, int, int, int, int, int, void> glfwSetWindowMonitor;
        public static readonly delegate* unmanaged[Cdecl]<nint, int, int> glfwGetWindowAttrib;
        public static readonly delegate* unmanaged[Cdecl]<nint, int, int, void> glfwSetWindowAttrib;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, void>> glfwSetWindowPosCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, void>> glfwSetWindowSizeCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, void>, delegate* unmanaged[Cdecl]<nint, void>> glfwSetWindowCloseCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, void>, delegate* unmanaged[Cdecl]<nint, void>> glfwSetWindowRefreshCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, void>, delegate* unmanaged[Cdecl]<nint, int, void>> glfwSetWindowFocusCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, void>, delegate* unmanaged[Cdecl]<nint, int, void>> glfwSetWindowIconifyCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, void>, delegate* unmanaged[Cdecl]<nint, int, void>> glfwSetWindowMaximizeCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, void>> glfwSetFramebufferSizeCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, float, float, void>, delegate* unmanaged[Cdecl]<nint, float, float, void>> glfwSetWindowContentScaleCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, int, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, int, int, void>> glfwSetKeyCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, uint, void>, delegate* unmanaged[Cdecl]<nint, uint, void>> glfwSetCharCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, int, void>> glfwSetMouseButtonCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, double, double, void>, delegate* unmanaged[Cdecl]<nint, double, double, void>> glfwSetCursorPosCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, void>, delegate* unmanaged[Cdecl]<nint, int, void>> glfwSetCursorEnterCallback;
        public static readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, double, double, void>, delegate* unmanaged[Cdecl]<nint, double, double, void>> glfwSetScrollCallback;
        public static readonly delegate* unmanaged[Cdecl]<void> glfwPollEvents;
        public static readonly delegate* unmanaged[Cdecl]<double, void> glfwWaitEventsTimeout;
        public static readonly delegate* unmanaged[Cdecl]<void> glfwPostEmptyEvent;
        public static readonly delegate* unmanaged[Cdecl]<nint, int, int, void> glfwSetInputMode;
        public static readonly delegate* unmanaged[Cdecl]<int, int, byte*> glfwGetKeyName;
        public static readonly delegate* unmanaged[Cdecl]<int, int> glfwGetKeyScancode;
        public static readonly delegate* unmanaged[Cdecl]<nint, int, int> glfwGetKey;
        public static readonly delegate* unmanaged[Cdecl]<nint, double*, double*, void> glfwGetCursorPos;
        public static readonly delegate* unmanaged[Cdecl]<GlfwImage*, int, int, nint> glfwCreateCursor;
        public static readonly delegate* unmanaged[Cdecl]<nint, void> glfwDestroyCursor;
        public static readonly delegate* unmanaged[Cdecl]<nint, nint, void> glfwSetCursor;
        public static readonly delegate* unmanaged[Cdecl]<nint, byte*, void> glfwSetClipboardString;
        public static readonly delegate* unmanaged[Cdecl]<nint, byte*> glfwGetClipboardString;
        public static readonly delegate* unmanaged[Cdecl]<nint, void> glfwMakeContextCurrent;
        public static readonly delegate* unmanaged[Cdecl]<nint, void> glfwSwapBuffers;
        public static readonly delegate* unmanaged[Cdecl]<int, void> glfwSwapInterval;
        public static readonly delegate* unmanaged[Cdecl]<byte*, int> glfwExtensionSupported;
        public static readonly delegate* unmanaged[Cdecl]<byte*, nint> glfwGetProcAddress;
        public static readonly delegate* unmanaged[Cdecl]<int> glfwVulkanSupported;
        public static readonly delegate* unmanaged[Cdecl]<uint*, byte**> glfwGetRequiredInstanceExtensions;
        public static readonly delegate* unmanaged[Cdecl]<VkInstance, nint, void*, VkSurfaceKHR*, VkResult> glfwCreateWindowSurface;

        // glfw3native.h, each on its own system: null elsewhere.
        public static readonly delegate* unmanaged[Cdecl]<nint, nint> glfwGetWin32Window;
        public static readonly delegate* unmanaged[Cdecl]<nint, uint> glfwGetCocoaMonitor;
        public static readonly delegate* unmanaged[Cdecl]<nint, nint> glfwGetCocoaView;
        public static readonly delegate* unmanaged[Cdecl]<nint> glfwGetX11Display;
        public static readonly delegate* unmanaged[Cdecl]<nint, nuint> glfwGetX11Monitor;
        public static readonly delegate* unmanaged[Cdecl]<nint, nuint> glfwGetX11Window;

        static Glfw()
        {
            var library = NativeLibrary.Load(OperatingSystem.IsWindows() ? "glfw3" : "glfw", typeof(Glfw).Assembly, null);
            nint Export(string name) => NativeLibrary.GetExport(library, name);
            glfwInitHint = (delegate* unmanaged[Cdecl]<int, int, void>)Export("glfwInitHint");
            glfwInit = (delegate* unmanaged[Cdecl]<int>)Export("glfwInit");
            glfwTerminate = (delegate* unmanaged[Cdecl]<void>)Export("glfwTerminate");
            glfwPlatformSupported = (delegate* unmanaged[Cdecl]<int, int>)Export("glfwPlatformSupported");
            glfwGetPlatform = (delegate* unmanaged[Cdecl]<int>)Export("glfwGetPlatform");
            glfwGetError = (delegate* unmanaged[Cdecl]<byte**, int>)Export("glfwGetError");
            glfwSetErrorCallback = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<int, byte*, void>, delegate* unmanaged[Cdecl]<int, byte*, void>>)Export("glfwSetErrorCallback");
            glfwSetMonitorCallback = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<nint, int, void>, delegate* unmanaged[Cdecl]<nint, int, void>>)Export("glfwSetMonitorCallback");
            glfwGetMonitors = (delegate* unmanaged[Cdecl]<int*, nint*>)Export("glfwGetMonitors");
            glfwGetPrimaryMonitor = (delegate* unmanaged[Cdecl]<nint>)Export("glfwGetPrimaryMonitor");
            glfwGetMonitorPos = (delegate* unmanaged[Cdecl]<nint, int*, int*, void>)Export("glfwGetMonitorPos");
            glfwGetMonitorWorkarea = (delegate* unmanaged[Cdecl]<nint, int*, int*, int*, int*, void>)Export("glfwGetMonitorWorkarea");
            glfwGetMonitorPhysicalSize = (delegate* unmanaged[Cdecl]<nint, int*, int*, void>)Export("glfwGetMonitorPhysicalSize");
            glfwGetMonitorContentScale = (delegate* unmanaged[Cdecl]<nint, float*, float*, void>)Export("glfwGetMonitorContentScale");
            glfwGetVideoModes = (delegate* unmanaged[Cdecl]<nint, int*, GlfwVidMode*>)Export("glfwGetVideoModes");
            glfwGetVideoMode = (delegate* unmanaged[Cdecl]<nint, GlfwVidMode*>)Export("glfwGetVideoMode");
            glfwDefaultWindowHints = (delegate* unmanaged[Cdecl]<void>)Export("glfwDefaultWindowHints");
            glfwWindowHint = (delegate* unmanaged[Cdecl]<int, int, void>)Export("glfwWindowHint");
            glfwWindowHintString = (delegate* unmanaged[Cdecl]<int, byte*, void>)Export("glfwWindowHintString");
            glfwCreateWindow = (delegate* unmanaged[Cdecl]<int, int, byte*, nint, nint, nint>)Export("glfwCreateWindow");
            glfwDestroyWindow = (delegate* unmanaged[Cdecl]<nint, void>)Export("glfwDestroyWindow");
            glfwSetWindowShouldClose = (delegate* unmanaged[Cdecl]<nint, int, void>)Export("glfwSetWindowShouldClose");
            glfwSetWindowTitle = (delegate* unmanaged[Cdecl]<nint, byte*, void>)Export("glfwSetWindowTitle");
            glfwSetWindowIcon = (delegate* unmanaged[Cdecl]<nint, int, GlfwImage*, void>)Export("glfwSetWindowIcon");
            glfwGetWindowPos = (delegate* unmanaged[Cdecl]<nint, int*, int*, void>)Export("glfwGetWindowPos");
            glfwSetWindowPos = (delegate* unmanaged[Cdecl]<nint, int, int, void>)Export("glfwSetWindowPos");
            glfwGetWindowSize = (delegate* unmanaged[Cdecl]<nint, int*, int*, void>)Export("glfwGetWindowSize");
            glfwSetWindowSize = (delegate* unmanaged[Cdecl]<nint, int, int, void>)Export("glfwSetWindowSize");
            glfwGetFramebufferSize = (delegate* unmanaged[Cdecl]<nint, int*, int*, void>)Export("glfwGetFramebufferSize");
            glfwGetWindowFrameSize = (delegate* unmanaged[Cdecl]<nint, int*, int*, int*, int*, void>)Export("glfwGetWindowFrameSize");
            glfwGetWindowContentScale = (delegate* unmanaged[Cdecl]<nint, float*, float*, void>)Export("glfwGetWindowContentScale");
            glfwMaximizeWindow = (delegate* unmanaged[Cdecl]<nint, void>)Export("glfwMaximizeWindow");
            glfwRestoreWindow = (delegate* unmanaged[Cdecl]<nint, void>)Export("glfwRestoreWindow");
            glfwShowWindow = (delegate* unmanaged[Cdecl]<nint, void>)Export("glfwShowWindow");
            glfwHideWindow = (delegate* unmanaged[Cdecl]<nint, void>)Export("glfwHideWindow");
            glfwGetWindowMonitor = (delegate* unmanaged[Cdecl]<nint, nint>)Export("glfwGetWindowMonitor");
            glfwSetWindowMonitor = (delegate* unmanaged[Cdecl]<nint, nint, int, int, int, int, int, void>)Export("glfwSetWindowMonitor");
            glfwGetWindowAttrib = (delegate* unmanaged[Cdecl]<nint, int, int>)Export("glfwGetWindowAttrib");
            glfwSetWindowAttrib = (delegate* unmanaged[Cdecl]<nint, int, int, void>)Export("glfwSetWindowAttrib");
            glfwSetWindowPosCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, void>>)Export("glfwSetWindowPosCallback");
            glfwSetWindowSizeCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, void>>)Export("glfwSetWindowSizeCallback");
            glfwSetWindowCloseCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, void>, delegate* unmanaged[Cdecl]<nint, void>>)Export("glfwSetWindowCloseCallback");
            glfwSetWindowRefreshCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, void>, delegate* unmanaged[Cdecl]<nint, void>>)Export("glfwSetWindowRefreshCallback");
            glfwSetWindowFocusCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, void>, delegate* unmanaged[Cdecl]<nint, int, void>>)Export("glfwSetWindowFocusCallback");
            glfwSetWindowIconifyCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, void>, delegate* unmanaged[Cdecl]<nint, int, void>>)Export("glfwSetWindowIconifyCallback");
            glfwSetWindowMaximizeCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, void>, delegate* unmanaged[Cdecl]<nint, int, void>>)Export("glfwSetWindowMaximizeCallback");
            glfwSetFramebufferSizeCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, void>>)Export("glfwSetFramebufferSizeCallback");
            glfwSetWindowContentScaleCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, float, float, void>, delegate* unmanaged[Cdecl]<nint, float, float, void>>)Export("glfwSetWindowContentScaleCallback");
            glfwSetKeyCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, int, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, int, int, void>>)Export("glfwSetKeyCallback");
            glfwSetCharCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, uint, void>, delegate* unmanaged[Cdecl]<nint, uint, void>>)Export("glfwSetCharCallback");
            glfwSetMouseButtonCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, int, void>>)Export("glfwSetMouseButtonCallback");
            glfwSetCursorPosCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, double, double, void>, delegate* unmanaged[Cdecl]<nint, double, double, void>>)Export("glfwSetCursorPosCallback");
            glfwSetCursorEnterCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, void>, delegate* unmanaged[Cdecl]<nint, int, void>>)Export("glfwSetCursorEnterCallback");
            glfwSetScrollCallback = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, double, double, void>, delegate* unmanaged[Cdecl]<nint, double, double, void>>)Export("glfwSetScrollCallback");
            glfwPollEvents = (delegate* unmanaged[Cdecl]<void>)Export("glfwPollEvents");
            glfwWaitEventsTimeout = (delegate* unmanaged[Cdecl]<double, void>)Export("glfwWaitEventsTimeout");
            glfwPostEmptyEvent = (delegate* unmanaged[Cdecl]<void>)Export("glfwPostEmptyEvent");
            glfwSetInputMode = (delegate* unmanaged[Cdecl]<nint, int, int, void>)Export("glfwSetInputMode");
            glfwGetKeyName = (delegate* unmanaged[Cdecl]<int, int, byte*>)Export("glfwGetKeyName");
            glfwGetKeyScancode = (delegate* unmanaged[Cdecl]<int, int>)Export("glfwGetKeyScancode");
            glfwGetKey = (delegate* unmanaged[Cdecl]<nint, int, int>)Export("glfwGetKey");
            glfwGetCursorPos = (delegate* unmanaged[Cdecl]<nint, double*, double*, void>)Export("glfwGetCursorPos");
            glfwCreateCursor = (delegate* unmanaged[Cdecl]<GlfwImage*, int, int, nint>)Export("glfwCreateCursor");
            glfwDestroyCursor = (delegate* unmanaged[Cdecl]<nint, void>)Export("glfwDestroyCursor");
            glfwSetCursor = (delegate* unmanaged[Cdecl]<nint, nint, void>)Export("glfwSetCursor");
            glfwSetClipboardString = (delegate* unmanaged[Cdecl]<nint, byte*, void>)Export("glfwSetClipboardString");
            glfwGetClipboardString = (delegate* unmanaged[Cdecl]<nint, byte*>)Export("glfwGetClipboardString");
            glfwMakeContextCurrent = (delegate* unmanaged[Cdecl]<nint, void>)Export("glfwMakeContextCurrent");
            glfwSwapBuffers = (delegate* unmanaged[Cdecl]<nint, void>)Export("glfwSwapBuffers");
            glfwSwapInterval = (delegate* unmanaged[Cdecl]<int, void>)Export("glfwSwapInterval");
            glfwExtensionSupported = (delegate* unmanaged[Cdecl]<byte*, int>)Export("glfwExtensionSupported");
            glfwGetProcAddress = (delegate* unmanaged[Cdecl]<byte*, nint>)Export("glfwGetProcAddress");
            glfwVulkanSupported = (delegate* unmanaged[Cdecl]<int>)Export("glfwVulkanSupported");
            glfwGetRequiredInstanceExtensions = (delegate* unmanaged[Cdecl]<uint*, byte**>)Export("glfwGetRequiredInstanceExtensions");
            glfwCreateWindowSurface = (delegate* unmanaged[Cdecl]<VkInstance, nint, void*, VkSurfaceKHR*, VkResult>)Export("glfwCreateWindowSurface");
            if (OperatingSystem.IsWindows())
            {
                glfwGetWin32Window = (delegate* unmanaged[Cdecl]<nint, nint>)Export("glfwGetWin32Window");
            }
            if (OperatingSystem.IsMacOS())
            {
                glfwGetCocoaMonitor = (delegate* unmanaged[Cdecl]<nint, uint>)Export("glfwGetCocoaMonitor");
                glfwGetCocoaView = (delegate* unmanaged[Cdecl]<nint, nint>)Export("glfwGetCocoaView");
            }
            if (OperatingSystem.IsLinux())
            {
                glfwGetX11Display = (delegate* unmanaged[Cdecl]<nint>)Export("glfwGetX11Display");
                glfwGetX11Monitor = (delegate* unmanaged[Cdecl]<nint, nuint>)Export("glfwGetX11Monitor");
                glfwGetX11Window = (delegate* unmanaged[Cdecl]<nint, nuint>)Export("glfwGetX11Window");
            }
        }
    }
}
