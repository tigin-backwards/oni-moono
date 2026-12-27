using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static OniMoono.Desktop.Glfw;

namespace OniMoono.Desktop
{
    /// A window of GLFW's and its events.
    ///
    /// Its position, size, framebuffer size, content scale, monitor, focus, visibility and whether
    /// it is maximized are kept here: read as the window is made, by Refresh and by GLFW's refresh
    /// callback, and changed by the callback of each before its event is raised. Reading one makes
    /// no call (on X11 each would wait for the server). A setter leaves the change to the callback,
    /// which GLFW may make from inside the setter or from a later poll.
    ///
    /// What a handler throws is held for the next Glfw.PollEvents.
    internal sealed unsafe class GlfwWindow : IDisposable
    {
        /// GLFW's windows by their addresses, for its callbacks. Windows are made, used and
        /// disposed on the thread that polls.
        static readonly Dictionary<nint, GlfwWindow> windows = new();

        /// GLFW's address of it; 0 once disposed.
        public nint Handle { get; private set; }

        /// GLFWwindow with the hints set before. Without `monitor` a window, else full screen on
        /// it; with `share`, a context that shares that window's objects.
        public GlfwWindow(string title, Int2 size, GlfwMonitor monitor = default, GlfwWindow share = null)
        {
            fixed (byte* text = Utf8(title)) Handle = glfwCreateWindow(size.X, size.Y, text, monitor.Handle, share?.Handle ?? 0);
            if (Handle == 0) throw new InvalidOperationException($"GLFW could not make a window: {LastError()}");
            windows[Handle] = this;
            glfwSetWindowSizeCallback(Handle, &SizeChanged);
            glfwSetWindowRefreshCallback(Handle, &ContentsDamaged);
            glfwSetWindowPosCallback(Handle, &Moved);
            glfwSetWindowMaximizeCallback(Handle, &Maximized);
            glfwSetWindowIconifyCallback(Handle, &Iconified);
            glfwSetWindowFocusCallback(Handle, &FocusChanged);
            glfwSetWindowContentScaleCallback(Handle, &ContentScaleChanged);
            glfwSetWindowCloseCallback(Handle, &CloseAsked);
            glfwSetScrollCallback(Handle, &Scrolled);
            glfwSetMouseButtonCallback(Handle, &ButtonChanged);
            glfwSetKeyCallback(Handle, &KeyChanged);
            glfwSetFramebufferSizeCallback(Handle, &FramebufferSizeChanged);
            glfwSetCursorPosCallback(Handle, &CursorMoved);
            glfwSetCursorEnterCallback(Handle, &CursorEntered);
            glfwSetCharCallback(Handle, &CharacterTyped);
            Refresh();
        }

        /// Destroys the window; a second time does nothing.
        public void Dispose()
        {
            if (Handle == 0) return;
            windows.Remove(Handle);
            glfwDestroyWindow(Handle);
            Handle = 0;
        }

        // ----- State -----

        Int2 position, size;
        bool visible;

        public Int2 Position
        {
            get => position;
            set
            {
                if (value != position) glfwSetWindowPos(Handle, value.X, value.Y);
            }
        }

        public Int2 Size
        {
            get => size;
            set
            {
                if (value != size) glfwSetWindowSize(Handle, value.X, value.Y);
            }
        }

        public Int2 FramebufferSize { get; private set; }

        public float ContentScale { get; private set; }

        /// The monitor it is full screen on, else Null.
        public GlfwMonitor Monitor { get; private set; }

        public bool IsFocused { get; private set; }

        public bool IsMaximized { get; private set; }

        /// Showing it gives it the focus, unless GLFW_FOCUS_ON_SHOW is off.
        public bool Visible
        {
            get => visible;
            set
            {
                if (value == visible) return;
                if (value) glfwShowWindow(Handle);
                else glfwHideWindow(Handle);
                visible = glfwGetWindowAttrib(Handle, GLFW_VISIBLE) != 0; // (it has no callback)
            }
        }

        /// Reads all of the state.
        public void Refresh()
        {
            int x, y;
            glfwGetWindowPos(Handle, &x, &y);
            position = new(x, y);
            Monitor = new(glfwGetWindowMonitor(Handle));
            glfwGetWindowSize(Handle, &x, &y);
            size = new(x, y);
            glfwGetFramebufferSize(Handle, &x, &y);
            FramebufferSize = new(x, y);
            float scaleX, scaleY;
            glfwGetWindowContentScale(Handle, &scaleX, &scaleY);
            ContentScale = scaleX;
            visible = glfwGetWindowAttrib(Handle, GLFW_VISIBLE) != 0;
            IsMaximized = glfwGetWindowAttrib(Handle, GLFW_MAXIMIZED) != 0;
            IsFocused = glfwGetWindowAttrib(Handle, GLFW_FOCUSED) != 0;
        }

        /// Reads every window's monitor: GLFW ends full screen on a monitor that is disconnected,
        /// without a callback of the window's, and frees the monitor.
        internal static void RefreshMonitors()
        {
            foreach (var w in windows.Values) w.Monitor = new(glfwGetWindowMonitor(w.Handle));
        }

        // ----- Changes -----

        /// Full screen on `monitor`, which GLFW sets to its mode nearest to this.
        public void SetFullscreen(GlfwMonitor monitor, Int2 mode, int refreshRate) => SetMonitor(monitor, default, mode, refreshRate);

        /// A window, wherever it was before.
        public void SetWindowed(Int2 position, Int2 size) => SetMonitor(default, position, size, 0);

        void SetMonitor(GlfwMonitor monitor, Int2 position, Int2 size, int refreshRate)
        {
            glfwSetWindowMonitor(Handle, monitor.Handle, position.X, position.Y, size.X, size.Y, refreshRate);
            Monitor = new(glfwGetWindowMonitor(Handle)); // (it has no callback)
            visible = glfwGetWindowAttrib(Handle, GLFW_VISIBLE) != 0; // (taking a monitor shows the window)
        }

        public void CenterToMonitor(GlfwMonitor monitor)
        {
            var room = monitor.Size - Size;
            Position = monitor.Position + room / 2;
        }

        public void Maximize() => glfwMaximizeWindow(Handle);

        public void Restore() => glfwRestoreWindow(Handle);

        public void SetTitle(string title)
        {
            fixed (byte* text = Utf8(title)) glfwSetWindowTitle(Handle, text);
        }

        public void SetAttribute(int attribute, int value) => glfwSetWindowAttrib(Handle, attribute, value);

        /// What the window's frame adds on each side of it.
        public (int Left, int Top, int Right, int Bottom) FrameSize
        {
            get
            {
                int left, top, right, bottom;
                glfwGetWindowFrameSize(Handle, &left, &top, &right, &bottom);
                return (left, top, right, bottom);
            }
        }

        // ----- Input -----

        /// Where the pointer is now, in the window's points.
        public Double2 CursorPosition
        {
            get
            {
                double x, y;
                glfwGetCursorPos(Handle, &x, &y);
                return new(x, y);
            }
        }

        /// GLFW_CURSOR_NORMAL and the others.
        public void SetCursorMode(int mode) => glfwSetInputMode(Handle, GLFW_CURSOR, mode);

        /// Whether the key was down at the last event.
        public bool IsDown(GlfwKey key) => glfwGetKey(Handle, (int)key) == (int)GlfwAction.Press;

        // ----- Events -----

        public event Action<Int2> OnPosition, OnSize, OnFramebufferSize;
        public event Action<float> OnContentScale;
        /// Gained (true) or lost.
        public event Action<bool> OnFocus;
        /// Minimized (true) or restored.
        public event Action<bool> OnIconify;
        /// Maximized (true) or restored.
        public event Action<bool> OnMaximize;
        /// The system lost what the window showed.
        public event Action OnRefresh;
        /// The user asks to close it: nothing happens by itself.
        public event Action OnClose;
        /// The key, its scancode, what it did and the modifiers held.
        public event Action<GlfwKey, int, GlfwAction, GlfwModifier> OnKey;
        /// A whole code point.
        public event Action<uint> OnChar;
        /// The button, from 0 (left, right, middle), what it did and the modifiers held.
        public event Action<int, GlfwAction, GlfwModifier> OnMouseButton;
        public event Action<Double2> OnCursorPos;
        /// The pointer entered (true) or left.
        public event Action<bool> OnCursorEnter;
        public event Action<Double2> OnScroll;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void Moved(nint handle, int x, int y)
        {
            try
            {
                if (!windows.TryGetValue(handle, out var w)) return;
                w.position = new(x, y);
                w.OnPosition?.Invoke(w.position);
            }
            catch (Exception e) { Hold(e, "position"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void SizeChanged(nint handle, int width, int height)
        {
            try
            {
                if (!windows.TryGetValue(handle, out var w)) return;
                w.size = new(width, height);
                w.OnSize?.Invoke(w.size);
            }
            catch (Exception e) { Hold(e, "size"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void FramebufferSizeChanged(nint handle, int width, int height)
        {
            try
            {
                if (!windows.TryGetValue(handle, out var w)) return;
                w.FramebufferSize = new(width, height);
                w.OnFramebufferSize?.Invoke(w.FramebufferSize);
            }
            catch (Exception e) { Hold(e, "framebuffer size"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void ContentScaleChanged(nint handle, float x, float y)
        {
            try
            {
                if (!windows.TryGetValue(handle, out var w)) return;
                w.ContentScale = x;
                w.OnContentScale?.Invoke(x);
            }
            catch (Exception e) { Hold(e, "content scale"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void FocusChanged(nint handle, int focused)
        {
            try
            {
                if (!windows.TryGetValue(handle, out var w)) return;
                w.IsFocused = focused != 0;
                w.OnFocus?.Invoke(w.IsFocused);
            }
            catch (Exception e) { Hold(e, "focus"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void Iconified(nint handle, int iconified)
        {
            try
            {
                if (windows.TryGetValue(handle, out var w)) w.OnIconify?.Invoke(iconified != 0);
            }
            catch (Exception e) { Hold(e, "iconify"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void Maximized(nint handle, int maximized)
        {
            try
            {
                if (!windows.TryGetValue(handle, out var w)) return;
                w.IsMaximized = maximized != 0;
                w.OnMaximize?.Invoke(w.IsMaximized);
            }
            catch (Exception e) { Hold(e, "maximize"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void ContentsDamaged(nint handle)
        {
            try
            {
                if (!windows.TryGetValue(handle, out var w)) return;
                w.Refresh();
                w.OnRefresh?.Invoke();
            }
            catch (Exception e) { Hold(e, "refresh"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void CloseAsked(nint handle)
        {
            try
            {
                // (GLFW's flag for it is set already, and nothing of ours reads it.)
                if (windows.TryGetValue(handle, out var w)) w.OnClose?.Invoke();
            }
            catch (Exception e) { Hold(e, "close"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void KeyChanged(nint handle, int key, int scancode, int action, int mods)
        {
            try
            {
                if (windows.TryGetValue(handle, out var w)) w.OnKey?.Invoke((GlfwKey)key, scancode, (GlfwAction)action, (GlfwModifier)mods);
            }
            catch (Exception e) { Hold(e, "key"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void CharacterTyped(nint handle, uint codepoint)
        {
            try
            {
                if (windows.TryGetValue(handle, out var w)) w.OnChar?.Invoke(codepoint);
            }
            catch (Exception e) { Hold(e, "character"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void ButtonChanged(nint handle, int button, int action, int mods)
        {
            try
            {
                if (windows.TryGetValue(handle, out var w)) w.OnMouseButton?.Invoke(button, (GlfwAction)action, (GlfwModifier)mods);
            }
            catch (Exception e) { Hold(e, "mouse button"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void CursorMoved(nint handle, double x, double y)
        {
            try
            {
                if (windows.TryGetValue(handle, out var w)) w.OnCursorPos?.Invoke(new(x, y));
            }
            catch (Exception e) { Hold(e, "pointer"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void CursorEntered(nint handle, int entered)
        {
            try
            {
                if (windows.TryGetValue(handle, out var w)) w.OnCursorEnter?.Invoke(entered != 0);
            }
            catch (Exception e) { Hold(e, "pointer enter"); }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void Scrolled(nint handle, double x, double y)
        {
            try
            {
                if (windows.TryGetValue(handle, out var w)) w.OnScroll?.Invoke(new(x, y));
            }
            catch (Exception e) { Hold(e, "scroll"); }
        }
    }
}
