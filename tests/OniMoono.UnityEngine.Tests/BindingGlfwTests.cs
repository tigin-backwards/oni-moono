using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using OniMoono.Desktop;
using Xunit;
using static OniMoono.Desktop.Glfw;

namespace OniMoono.Tests
{
    /// What our window and input code relies on in the GLFW binding beyond the calls it forwards
    /// (docs/research/own-bindings-behavior.md, "GLFW"). GLFW's Null platform needs no display and
    /// reports a window's changes at once, from inside the call that makes them. What only a user
    /// causes (keys, the close button) goes through the callback the binding gave GLFW.
    public unsafe class BindingGlfwTests : IDisposable
    {
        readonly GlfwWindow window;

        public BindingGlfwTests()
        {
            glfwInitHint(GLFW_PLATFORM, GLFW_PLATFORM_NULL);
            Assert.True(Glfw.Init());
            glfwWindowHint(GLFW_CLIENT_API, GLFW_NO_API);
            window = new GlfwWindow("tést 窗口", new Int2(320, 200));
        }

        public void Dispose()
        {
            window.Dispose();
            Glfw.Terminate();
            glfwInitHint(GLFW_PLATFORM, GLFW_ANY_PLATFORM);
        }

        // ----- Start -----

        /// Input methods' text needs a UTF-8 locale (#220): the user's own when it is one, else the
        /// first that is installed.
        [Theory]
        [InlineData("=UTF-8 C.UTF-8=UTF-8", "")]
        [InlineData("C.UTF-8=UTF-8", "C.UTF-8")]
        [InlineData("=ANSI_X3.4-1968 en_US.UTF-8=UTF-8", "en_US.UTF-8")]
        public void The_locale_is_a_UTF8_one(string installed, string used)
        {
            var locales = installed.Split(' ').Select(l => l.Split('=')).ToDictionary(l => l[0], l => l[1]);
            string now = "C";
            LinuxLocale.UseUtf8(name => { if (!locales.ContainsKey(name)) return false; now = name; return true; }, () => locales[now]);
            Assert.Equal(used, now);
        }

        [Fact]
        public void A_second_Init_changes_nothing()
        {
            Assert.True(Glfw.Init());
            Assert.True(GlfwJoystickTests.NoCallback());
        }

        [Fact]
        public void Terminate_without_Init_does_nothing()
        {
            window.Dispose();
            Assert.Equal(0, window.Handle);
            window.Dispose(); // nothing: the address may be another window's by then
            Glfw.Terminate();
            Glfw.Terminate();
            Assert.True(Glfw.Init());
        }

        [Fact]
        public void Errors_reach_the_event_with_their_code_and_text()
        {
            var errors = new List<(int Code, string Text)>();
            Action<int, string> handler = (code, text) => errors.Add((code, text));
            Glfw.SetErrorHandler(handler);
            try
            {
                glfwWindowHint(0x7fff, 1);
            }
            finally
            {
                Glfw.SetErrorHandler(null);
            }
            var error = Assert.Single(errors);
            Assert.Equal(0x00010003, error.Code); // GLFW_INVALID_ENUM
            Assert.Contains("0x00007FFF", error.Text, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void OpenGL_without_a_context_is_one_error()
        {
            // Each lookup without a context is an error of GLFW's, and a warning in the log.
            var errors = new List<int>();
            Action<int, string> handler = (code, _) => errors.Add(code);
            Glfw.SetErrorHandler(handler);
            try
            {
                Assert.False(OniMoono.Desktop.Gl.GlNative.Load(Glfw.GetProcAddress));
            }
            finally
            {
                Glfw.SetErrorHandler(null);
            }
            Assert.Equal([0x00010002], errors); // GLFW_NO_CURRENT_CONTEXT
        }

        [Fact]
        public void A_window_that_cannot_be_made_throws()
        {
            Action<int, string> ignore = (_, _) => { };
            Glfw.SetErrorHandler(ignore);
            try
            {
                Assert.Throws<InvalidOperationException>(
                    () => new GlfwWindow("none", new Int2(0, 0)));
            }
            finally
            {
                Glfw.SetErrorHandler(null);
            }
        }

        // ----- The window's cached state -----

        [Fact]
        public void A_new_window_has_its_state_read()
        {
            int x, y;
            glfwGetWindowPos(Handle, &x, &y);
            Assert.Equal(new Int2(x, y), window.Position);
            Assert.Equal(new Int2(320, 200), window.Size);
            Assert.Equal(new Int2(320, 200), window.FramebufferSize);
            Assert.Equal(1f, window.ContentScale);
            Assert.True(window.Visible);
            Assert.True(window.Monitor.IsNull);
        }

        [Fact]
        public void State_is_what_the_last_callback_said_until_a_refresh()
        {
            var positions = glfwSetWindowPosCallback(Handle, null);
            var sizes = glfwSetWindowSizeCallback(Handle, null);
            var damaged = glfwSetWindowRefreshCallback(Handle, null);
            var before = window.Position;
            glfwSetWindowPos(Handle, before.X + 7, before.Y + 9);
            glfwSetWindowSize(Handle, 400, 300);
            Assert.Equal(before, window.Position);
            Assert.Equal(new Int2(320, 200), window.Size);

            // Setting what the cache already has makes no call.
            window.Position = before;
            window.Size = new Int2(320, 200);
            int x, y;
            glfwGetWindowPos(Handle, &x, &y);
            Assert.Equal((before.X + 7, before.Y + 9), (x, y));
            int width, height;
            glfwGetWindowSize(Handle, &width, &height);
            Assert.Equal((400, 300), (width, height));

            // A setter leaves the cache to the callback.
            window.Position = new Int2(3, 4);
            Assert.Equal(before, window.Position);

            window.Refresh();
            Assert.Equal(new Int2(3, 4), window.Position);
            Assert.Equal(new Int2(400, 300), window.Size);

            // GLFW's refresh callback (the contents need drawing) reads everything too, before the
            // handlers run.
            glfwSetWindowPos(Handle, 5, 6);
            Assert.Equal(new Int2(3, 4), window.Position);
            Int2 seen = default;
            window.OnRefresh += () => seen = window.Position;
            damaged(Handle);
            Assert.Equal(new Int2(5, 6), seen);

            glfwSetWindowPosCallback(Handle, positions);
            glfwSetWindowSizeCallback(Handle, sizes);
            glfwSetWindowRefreshCallback(Handle, damaged);
            window.Position = new Int2(11, 12);
            Assert.Equal(new Int2(11, 12), window.Position);
        }

        [Fact]
        public void A_disconnected_monitor_is_no_windows_monitor()
        {
            window.SetFullscreen(PrimaryMonitor, new Int2(640, 480), 60);
            Assert.False(window.Monitor.IsNull);
            // As GLFW does for a monitor that goes: the window's callbacks don't say it.
            // (The Null platform sends the refresh callback with it, which reads everything.)
            glfwSetWindowRefreshCallback(Handle, null);
            glfwSetWindowMonitor(Handle, 0, 0, 0, 640, 480, 0);
            var connected = glfwSetMonitorCallback(null);
            bool? seen = null;
            Action changed = () => seen = window.Monitor.IsNull;
            Glfw.MonitorsChanged += changed;
            connected(PrimaryMonitor.Handle, 0x00040002); // GLFW_DISCONNECTED
            Glfw.MonitorsChanged -= changed;
            glfwSetMonitorCallback(connected);
            Assert.True(seen);
        }

        [Fact]
        public void Handlers_see_the_state_their_event_brings()
        {
            // (The Null platform sends it with a new size, and it reads everything.)
            glfwSetWindowRefreshCallback(Handle, null);
            var seen = new List<object>();
            window.OnPosition += p => seen.Add((p, window.Position));
            window.OnSize += s => seen.Add((s, window.Size));
            window.OnFramebufferSize += s => seen.Add((s, window.FramebufferSize));
            window.OnFocus += e => seen.Add((e, window.IsFocused));
            window.OnMaximize += m => seen.Add((m, window.IsMaximized));

            window.Position = new Int2(21, 22);
            Assert.Equal([(new Int2(21, 22), new Int2(21, 22))], seen);
            seen.Clear();
            window.Size = new Int2(640, 480);
            Assert.Equal(2, seen.Count);
            Assert.All(seen, s => Assert.Equal((new Int2(640, 480), new Int2(640, 480)), s));
            seen.Clear();

            // GLFW's own callbacks for what the Null platform cannot be asked to do.
            var focus = glfwSetWindowFocusCallback(Handle, null);
            focus(Handle, GLFW_FALSE);
            focus(Handle, GLFW_TRUE);
            Assert.Equal([(false, false), (true, true)], seen);
            seen.Clear();
            var maximize = glfwSetWindowMaximizeCallback(Handle, null);
            maximize(Handle, GLFW_TRUE);
            maximize(Handle, GLFW_FALSE);
            Assert.Equal([(true, true), (false, false)], seen);
        }

        [Fact]
        public void A_close_handler_can_take_back_GLFWs_flag()
        {
            // The window stays until we destroy it. GLFW sets its flag before it calls back.
            var close = glfwSetWindowCloseCallback(Handle, null);
            glfwSetWindowShouldClose(Handle, GLFW_TRUE);
            int asked = 0;
            window.OnClose += () =>
            {
                asked++;
                glfwSetWindowShouldClose(Handle, GLFW_FALSE);
            };
            close(Handle);
            Assert.Equal(1, asked);
            Assert.Equal(0, ((delegate* unmanaged[Cdecl]<nint, int>)GlfwJoystickTests.Export("glfwWindowShouldClose"))(Handle));
        }

        [Fact]
        public void Visible_makes_no_call_for_the_state_it_has()
        {
            glfwHideWindow(Handle);
            Assert.True(window.Visible); // (GLFW has no callback for it)
            window.Visible = true;
            Assert.Equal(0, glfwGetWindowAttrib(Handle, GLFW_VISIBLE));
            window.Visible = false;
            Assert.False(window.Visible);
            window.Visible = true;
            Assert.True(window.Visible);
            Assert.Equal(1, glfwGetWindowAttrib(Handle, GLFW_VISIBLE));
        }

        [Fact]
        public void Windows_are_centered_by_the_size_the_cache_has()
        {
            var monitor = Glfw.GetMonitors()[0];
            window.CenterToMonitor(monitor);
            var expected = monitor.Position + (monitor.Size - new Int2(320, 200)) / 2;
            int x, y;
            glfwGetWindowPos(Handle, &x, &y);
            Assert.Equal(expected, new Int2(x, y));
        }

        [Fact]
        public void SetFullscreen_and_SetWindowed_read_the_monitor_again()
        {
            // GLFW has no callback for a window's monitor. Without this one nothing else reads it.
            var damaged = glfwSetWindowRefreshCallback(Handle, null);
            var monitor = Glfw.PrimaryMonitor;
            window.SetFullscreen(monitor, monitor.Size, monitor.VideoMode.RefreshRate);
            Assert.False(window.Monitor.IsNull);
            Assert.Equal(monitor.Handle, window.Monitor.Handle);
            window.SetWindowed(new Int2(1, 2), new Int2(300, 200));
            Assert.True(window.Monitor.IsNull);
            glfwSetWindowRefreshCallback(Handle, damaged);
        }

        [Fact]
        public void A_video_mode_that_cannot_be_read_is_zeros()
        {
            var monitor = Glfw.PrimaryMonitor;
            Assert.True(monitor.VideoMode is { Width: > 0, Height: > 0 });
            window.Dispose();
            Glfw.Terminate();
            Assert.Equal((0, 0, 0), (monitor.VideoMode.Width, monitor.VideoMode.Height, monitor.VideoMode.RefreshRate)); // glfwGetVideoMode's NULL
        }

        // ----- Exceptions in handlers -----

        [Fact]
        public void A_handlers_exception_waits_for_PollEvents()
        {
            Glfw.PollEvents();
            var thrown = new InvalidTimeZoneException("planted");
            Action<Int2> fail = _ => throw thrown;
            window.OnPosition += fail;
            window.Position = new Int2(31, 32); // nothing thrown through GLFW's frames
            Assert.Equal(new Int2(31, 32), window.Position);
            glfwWaitEventsTimeout(0.001); // nor here
            var one = Assert.ThrowsAny<Exception>(Glfw.PollEvents);
            Assert.Same(thrown, one.InnerException);
            Glfw.PollEvents(); // told once

            window.Position = new Int2(41, 42);
            window.Position = new Int2(51, 52);
            var both = Assert.Throws<AggregateException>(Glfw.PollEvents);
            Assert.Equal([thrown, thrown], both.InnerExceptions.Select(e => e.InnerException));
            window.OnPosition -= fail;
            Glfw.PollEvents();
        }

        // ----- Input, strings, lifetimes -----

        [Fact]
        public void Key_events_carry_what_GLFW_said()
        {
            var seen = new List<(int, int, int, int)>();
            window.OnKey += (key, scancode, action, mods) => seen.Add(((int)key, scancode, (int)action, (int)mods));
            var callback = glfwSetKeyCallback(Handle, null);
            callback(Handle, 65, 38, 1, 3);
            callback(Handle, -1, 200, 2, 0); // GLFW_KEY_UNKNOWN, repeated
            Assert.Equal([(65, 38, 1, 3), (-1, 200, 2, 0)], seen);
        }

        [Fact]
        public void Callbacks_live_as_long_as_the_window()
        {
            int moves = 0;
            window.OnPosition += _ => moves++;
            for (int i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                window.Position = new Int2(61 + i, 62);
            }
            Assert.Equal(3, moves);
        }

        [Fact]
        public void Text_is_UTF_8_both_ways()
        {
            Assert.Equal("tést 窗口", Title());
            window.SetTitle("ù 😀");
            Assert.Equal("ù 😀", Title());
            Glfw.Clipboard = "a é 窗 😀";
            Assert.Equal("a é 窗 😀", Glfw.Clipboard);
            Assert.Throws<ArgumentNullException>(() => Glfw.Clipboard = null);
            Assert.Equal("a", Glfw.GetKeyName(GlfwKey.A, 0));
            Assert.Null(Glfw.GetKeyName(GlfwKey.Escape, 0));
        }

        [Fact]
        public void Characters_arrive_whole()
        {
            // BRUTAL's binding cut them to 16 bits.
            var seen = new List<uint>();
            window.OnChar += seen.Add;
            var typed = glfwSetCharCallback(Handle, null);
            typed(Handle, 'a');
            typed(Handle, 0x1F600);
            Assert.Equal([(uint)'a', 0x1F600u], seen);
        }

        nint Handle => window.Handle;

        string Title() => Marshal.PtrToStringUTF8(((delegate* unmanaged[Cdecl]<nint, nint>)GlfwJoystickTests.Export("glfwGetWindowTitle"))(Handle));
    }
}
