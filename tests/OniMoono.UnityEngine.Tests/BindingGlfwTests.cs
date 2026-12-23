using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.Numerics;
using Xunit;

namespace OniMoono.Tests
{
    /// What our window and input code relies on in the GLFW binding beyond the calls it forwards
    /// (docs/research/own-bindings-behavior.md, "GLFW"). GLFW's Null platform needs no display and
    /// reports a window's changes at once, from inside the call that makes them. What only a user
    /// causes (keys, the close button) goes through the callback the binding gave GLFW.
    public unsafe class BindingGlfwTests : IDisposable
    {
        const int GlfwTrue = 1, GlfwFalse = 0, NoApi = 0;
        readonly GlfwWindow window;

        public BindingGlfwTests()
        {
            Glfw.SetInitHint(GlfwInitHint.Platform, (int)GlfwPlatform.Null);
            Assert.True(OniMoono.Desktop.GlfwPlatform.InitWithoutJoysticks());
            Glfw.WindowHint(GlfwWindowHint.ClientApi, NoApi);
            window = Glfw.CreateWindow(new GlfwWindow.CreateInfo { Title = "tést 窗口", Size = new int2(320, 200), Monitor = GlfwMonitor.Null });
        }

        public void Dispose()
        {
            // Once: a second Dispose of BRUTAL's frees handles that may be someone else's by then.
            if (!window.IsNull()) window.Dispose();
            Glfw.Terminate();
            Glfw.SetInitHint(GlfwInitHint.Platform, 0x00060000); // GLFW_ANY_PLATFORM
        }

        // ----- Start -----

        [Fact]
        public void A_second_Init_changes_nothing()
        {
            // The full Init, which would set a joystick callback, after InitWithoutJoysticks.
            Assert.True(Glfw.Init());
            Assert.Null(Glfw.PInvoke.SetJoystickCallback(null));
        }

        [Fact]
        public void Terminate_without_Init_does_nothing()
        {
            window.Dispose();
            Assert.True(window.IsNull());
            Glfw.Terminate();
            Glfw.Terminate();
            Assert.True(OniMoono.Desktop.GlfwPlatform.InitWithoutJoysticks());
        }

        [Fact]
        public void Errors_reach_the_event_with_their_code_and_text()
        {
            var errors = new List<(int Code, string Text)>();
            GlfwErrorCallback handler = (code, text) => errors.Add(((int)code, text));
            Glfw.ErrorCallback += handler;
            try
            {
                Glfw.WindowHint((GlfwWindowHint)0x7fff, 1);
            }
            finally
            {
                Glfw.ErrorCallback -= handler;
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
            GlfwErrorCallback handler = (code, _) => errors.Add((int)code);
            Glfw.ErrorCallback += handler;
            try
            {
                Assert.False(OniMoono.Desktop.Gl.GlNative.Load(Glfw.GetProcAddress));
            }
            finally
            {
                Glfw.ErrorCallback -= handler;
            }
            Assert.Equal([0x00010002], errors); // GLFW_NO_CURRENT_CONTEXT
        }

        [Fact]
        public void A_window_that_cannot_be_made_throws()
        {
            GlfwErrorCallback ignore = (_, _) => { };
            Glfw.ErrorCallback += ignore;
            try
            {
                Assert.Throws<InvalidOperationException>(
                    () => Glfw.CreateWindow(new GlfwWindow.CreateInfo { Title = "none", Size = new int2(0, 0), Monitor = GlfwMonitor.Null }));
            }
            finally
            {
                Glfw.ErrorCallback -= ignore;
            }
        }

        // ----- The window's cached state -----

        [Fact]
        public void A_new_window_has_its_state_read()
        {
            Glfw.PInvoke.GetWindowPos(window, out int x, out int y);
            Assert.Equal(new int2(x, y), window.Position);
            Assert.Equal(new int2(320, 200), window.Size);
            Assert.Equal(new int2(320, 200), window.FramebufferSize);
            Assert.Equal(1f, window.ContentScale.X);
            Assert.True(window.Visible);
            Assert.False(window.ShouldClose);
            Assert.True(window.Monitor.IsNull());
        }

        [Fact]
        public void State_is_what_the_last_callback_said_until_a_refresh()
        {
            var positions = Glfw.PInvoke.SetWindowPosCallback(window, null);
            var sizes = Glfw.PInvoke.SetWindowSizeCallback(window, null);
            var damaged = Glfw.PInvoke.SetWindowRefreshCallback(window, null);
            var before = window.Position;
            Glfw.PInvoke.SetWindowPos(window, before.X + 7, before.Y + 9);
            Glfw.PInvoke.SetWindowSize(window, 400, 300);
            Assert.Equal(before, window.Position);
            Assert.Equal(new int2(320, 200), window.Size);

            // Setting what the cache already has makes no call.
            window.Position = before;
            window.Size = new int2(320, 200);
            Glfw.PInvoke.GetWindowPos(window, out int x, out int y);
            Assert.Equal((before.X + 7, before.Y + 9), (x, y));
            Glfw.PInvoke.GetWindowSize(window, out int width, out int height);
            Assert.Equal((400, 300), (width, height));

            // A setter leaves the cache to the callback.
            window.Position = new int2(3, 4);
            Assert.Equal(before, window.Position);

            window.Refresh();
            Assert.Equal(new int2(3, 4), window.Position);
            Assert.Equal(new int2(400, 300), window.Size);

            // GLFW's refresh callback (the contents need drawing) reads everything too, before the
            // handlers run.
            Glfw.PInvoke.SetWindowPos(window, 5, 6);
            Assert.Equal(new int2(3, 4), window.Position);
            int2 seen = default;
            window.OnRefresh += w => seen = w.Position;
            damaged(Handle);
            Assert.Equal(new int2(5, 6), seen);

            Glfw.PInvoke.SetWindowPosCallback(window, positions);
            Glfw.PInvoke.SetWindowSizeCallback(window, sizes);
            Glfw.PInvoke.SetWindowRefreshCallback(window, damaged);
            window.Position = new int2(11, 12);
            Assert.Equal(new int2(11, 12), window.Position);
        }

        [Fact]
        public void Handlers_see_the_state_their_event_brings()
        {
            var seen = new List<object>();
            window.OnPosition += (w, p) => seen.Add((p, w.Position));
            window.OnSize += (w, s) => seen.Add((s, w.Size));
            window.OnFramebufferSize += (w, s) => seen.Add((s, w.FramebufferSize));
            window.OnFocus += (w, e) => seen.Add((e, w.IsFocused));
            window.OnMaximize += (w, _) => seen.Add(w.IsMaximised);
            window.OnClose += w => seen.Add(w.ShouldClose);

            window.Position = new int2(21, 22);
            Assert.Equal([(new int2(21, 22), new int2(21, 22))], seen);
            seen.Clear();
            window.Size = new int2(640, 480);
            Assert.Equal(2, seen.Count);
            Assert.All(seen, s => Assert.Equal((new int2(640, 480), new int2(640, 480)), s));
            seen.Clear();

            // GLFW's own callbacks for what the Null platform cannot be asked to do.
            var focus = Glfw.PInvoke.SetWindowFocusCallback(window, null);
            focus(Handle, GlfwFalse);
            focus(Handle, GlfwTrue);
            Assert.Equal([(GlfwFocusEvent.LostFocus, false), (GlfwFocusEvent.GainFocus, true)], seen);
            seen.Clear();
            var maximize = Glfw.PInvoke.SetWindowMaximizeCallback(window, null);
            maximize(Handle, GlfwTrue);
            maximize(Handle, GlfwFalse);
            Assert.Equal([true, false], seen);
        }

        [Fact]
        public void The_close_button_sets_ShouldClose_and_a_handler_can_take_it_back()
        {
            var close = Glfw.PInvoke.SetWindowCloseCallback(window, null);
            // GLFW sets its flag before it calls back.
            Glfw.PInvoke.SetWindowShouldClose(window, GlfwTrue);
            Assert.False(window.ShouldClose);
            close(Handle);
            Assert.True(window.ShouldClose);
            window.OnClose += w => w.ShouldClose = false;
            close(Handle);
            Assert.False(window.ShouldClose);
            Assert.Equal(0, Glfw.PInvoke.WindowShouldClose(window));
        }

        [Fact]
        public void Visible_makes_no_call_for_the_state_it_has()
        {
            Glfw.PInvoke.HideWindow(window);
            Assert.True(window.Visible); // (GLFW has no callback for it)
            window.Visible = true;
            Assert.Equal(0, window.GetAttribute(GlfwWindowAttribute.Visible));
            window.Visible = false;
            Assert.False(window.Visible);
            window.Visible = true;
            Assert.True(window.Visible);
            Assert.Equal(1, window.GetAttribute(GlfwWindowAttribute.Visible));
        }

        [Fact]
        public void Windows_are_centered_by_the_size_the_cache_has()
        {
            var monitor = Glfw.GetMonitors()[0];
            window.CenterToMonitor(monitor);
            var expected = monitor.Position + (monitor.Size - new int2(320, 200)) / 2;
            Glfw.PInvoke.GetWindowPos(window, out int x, out int y);
            Assert.Equal(expected, new int2(x, y));
        }

        [Fact]
        public void SetFullscreen_and_SetWindowed_read_the_monitor_again()
        {
            // GLFW has no callback for a window's monitor. Without this one nothing else reads it.
            var damaged = Glfw.PInvoke.SetWindowRefreshCallback(window, null);
            var monitor = Glfw.PrimaryMonitor;
            window.SetFullscreen(monitor, monitor.Size, monitor.VideoMode.RefreshRate);
            Assert.False(window.Monitor.IsNull());
            Assert.Equal(monitor.NativeHandle, window.Monitor.NativeHandle);
            window.SetWindowed(new int2(1, 2), new int2(300, 200));
            Assert.True(window.Monitor.IsNull());
            Glfw.PInvoke.SetWindowRefreshCallback(window, damaged);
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
            GlfwWindowPosCallback fail = (_, _) => throw thrown;
            window.OnPosition += fail;
            window.Position = new int2(31, 32); // nothing thrown through GLFW's frames
            Assert.Equal(new int2(31, 32), window.Position);
            Glfw.WaitEventsTimeout(0.001); // nor here
            var one = Assert.ThrowsAny<Exception>(Glfw.PollEvents);
            Assert.Same(thrown, one.InnerException);
            Glfw.PollEvents(); // told once

            window.Position = new int2(41, 42);
            window.Position = new int2(51, 52);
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
            window.OnKey += (w, key, scancode, action, mods) =>
            {
                Assert.Same(window, w);
                seen.Add(((int)key, scancode, (int)action, (int)mods));
            };
            var callback = Glfw.PInvoke.SetKeyCallback(window, null);
            callback(Handle, 65, 38, 1, 3);
            callback(Handle, -1, 200, 2, 0); // GLFW_KEY_UNKNOWN, repeated
            Assert.Equal([(65, 38, 1, 3), (-1, 200, 2, 0)], seen);
        }

        [Fact]
        public void Callbacks_live_as_long_as_the_window()
        {
            int moves = 0;
            window.OnPosition += (_, _) => moves++;
            for (int i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                window.Position = new int2(61 + i, 62);
            }
            Assert.Equal(3, moves); // (a collected callback ends the process)
        }

        [Fact]
        public void Text_is_UTF_8_both_ways()
        {
            Assert.Equal("tést 窗口", Glfw.PInvoke.GetWindowTitle(window));
            Glfw.Clipboard = "a é 窗 😀";
            Assert.Equal("a é 窗 😀", Glfw.Clipboard);
            Assert.Throws<ArgumentNullException>(() => Glfw.Clipboard = null);
            Assert.Equal("a", Glfw.GetKeyName(GlfwKey.A, 0));
            Assert.Null(Glfw.GetKeyName(GlfwKey.Escape, 0));
        }

        GlfwWindowHandle* Handle => (GlfwWindowHandle*)window.NativeHandle;
    }
}
