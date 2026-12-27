using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace OniMoono.Desktop
{
    /// The calls of GLFW that need more than passing on: its start and its errors, events (what a
    /// handler throws must not cross GLFW's frames) and text.
    internal static unsafe partial class Glfw
    {
        // ----- Start and end -----

        /// Whether GLFW runs.
        public static bool Initialized { get; private set; }

        /// Starts GLFW unless it runs; false when it can't.
        ///
        /// None of GLFW's joystick functions may be bound here: the first call of one starts its
        /// joystick support, which on Windows makes a DirectInput device list then and again on
        /// every HID device's arrival (WM_DEVICECHANGE to GLFW's helper window, on the main
        /// thread). DirectInput asks each HID device for its name (HidD_GetProductString), and one
        /// that never answered hung the game (crash 2026-12-06-f4239431). Controllers go through
        /// Steam Input.
        public static bool Init()
        {
            if (Initialized) return true;
            if (OperatingSystem.IsLinux()) LinuxLocale.UseUtf8();
            if (glfwInit() != GLFW_TRUE) return false;
            Initialized = true;
            glfwSetMonitorCallback(&MonitorConnected);
            return true;
        }

        /// Ends GLFW and its windows. Nothing when it isn't running.
        public static void Terminate()
        {
            if (!Initialized) return;
            Initialized = false;
            glfwTerminate();
        }

        static Action<int, string> error;

        /// Who is told GLFW's errors (the code and GLFW's text), before Init too.
        public static void SetErrorHandler(Action<int, string> handler)
        {
            error = handler;
            glfwSetErrorCallback(handler == null ? null : &Failed);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void Failed(int code, byte* description)
        {
            try { error?.Invoke(code, Text(description)); }
            catch (Exception e) { Hold(e, "error"); }
        }

        /// GLFW's text for this thread's last error, which it forgets.
        internal static string LastError()
        {
            byte* description;
            return glfwGetError(&description) == 0 ? "no error of GLFW's" : Text(description);
        }

        // ----- Monitors -----

        /// A monitor was connected or disconnected.
        public static event Action MonitorsChanged;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void MonitorConnected(nint monitor, int change)
        {
            try
            {
                GlfwWindow.RefreshMonitors();
                MonitorsChanged?.Invoke();
            }
            catch (Exception e) { Hold(e, "monitor"); }
        }

        /// The connected monitors, the primary one first; GLFW's own list, until one changes.
        public static ReadOnlySpan<GlfwMonitor> GetMonitors()
        {
            int count;
            return new(glfwGetMonitors(&count), count);
        }

        public static GlfwMonitor PrimaryMonitor => new(glfwGetPrimaryMonitor());

        // ----- Events -----

        /// What handlers threw since the last PollEvents. Locked: GLFW's errors come on the thread
        /// that made the call.
        static readonly List<Exception> held = new();

        internal static void Hold(Exception e, string callback)
        {
            lock (held) held.Add(new InvalidOperationException($"A handler of GLFW's {callback} callback failed: {e.Message}", e));
        }

        /// Delivers the events waiting, then throws what handlers threw since the last time
        /// (during other calls too: glfwSetWindowPos calls back from inside).
        public static void PollEvents()
        {
            glfwPollEvents();
            Exception[] failures;
            lock (held)
            {
                if (held.Count == 0) return;
                failures = held.ToArray();
                held.Clear();
            }
            throw failures.Length == 1 ? failures[0] : new AggregateException(failures);
        }

        // ----- Checks -----

        /// The functions the constructor looks up on the system whose native access is `system`
        /// ("Win32", "Cocoa" or "X11"), without loading the library.
        internal static IEnumerable<string> FunctionNames(string system)
        {
            foreach (var field in typeof(Glfw).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                if (!field.FieldType.IsFunctionPointer) continue;
                bool native = field.Name.Contains("Win32") || field.Name.Contains("Cocoa") || field.Name.Contains("X11");
                if (!native || field.Name.Contains(system)) yield return field.Name;
            }
        }

        // ----- Text -----

        /// UTF-8, ending in 0.
        internal static byte[] Utf8(string text)
        {
            var bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
            Encoding.UTF8.GetBytes(text, bytes);
            return bytes;
        }

        static string Text(byte* utf8) => Marshal.PtrToStringUTF8((nint)utf8);

        /// The clipboard's text; null when it has none.
        public static string Clipboard
        {
            get => Text(glfwGetClipboardString(0));
            set
            {
                fixed (byte* text = Utf8(value)) glfwSetClipboardString(0, text);
            }
        }

        /// What a printable key types in the layout active now; null for any other key.
        public static string GetKeyName(GlfwKey key, int scancode) => Text(glfwGetKeyName((int)key, scancode));

        public static void WindowHint(int hint, string value)
        {
            fixed (byte* text = Utf8(value)) glfwWindowHintString(hint, text);
        }

        /// Whether the current context's API has the extension (OpenGL's, WGL's or GLX's).
        public static bool ExtensionSupported(string name)
        {
            fixed (byte* text = Utf8(name)) return glfwExtensionSupported(text) != 0;
        }

        /// A function of the current context's, by its name with a 0 after it (as a u8 literal
        /// has); 0 when the driver has none.
        public static nint GetProcAddress(ReadOnlySpan<byte> name)
        {
            fixed (byte* text = name) return glfwGetProcAddress(text);
        }

        /// A cursor of 32-bit RGBA pixels, for glfwSetCursor and glfwDestroyCursor; 0 when it
        /// can't be made.
        public static nint CreateCursor(ReadOnlySpan<byte> rgba, int width, int height, int hotX, int hotY)
        {
            fixed (byte* pixels = rgba)
            {
                var image = new GlfwImage { Width = width, Height = height, Pixels = pixels };
                return glfwCreateCursor(&image, hotX, hotY);
            }
        }
    }
}
