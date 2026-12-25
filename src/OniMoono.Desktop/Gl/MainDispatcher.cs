using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using static OniMoono.Desktop.Glfw;

namespace OniMoono.Desktop.Gl
{
    /// PROTOTYPE, macOS (docs/research/sandbox-overlay.md): the launcher's main thread, which
    /// AppKit (and so GLFW's Cocoa platform) requires for windows and their events. When the
    /// launcher presents the sandboxed game's pictures, the launch runs on another thread and the
    /// main thread runs this loop: actions posted to it, then the pumps (the launcher's window's
    /// events), until the launch ends.
    internal static unsafe class MainDispatcher
    {
        static readonly ConcurrentQueue<Action> actions = new();
        static readonly List<Action> pumps = new();
        static readonly AutoResetEvent wake = new(false);
        static volatile bool glfw;

        /// The loop runs (Run): GLFW belongs to the main thread.
        public static bool Active { get; private set; }

        /// Runs `work` on a thread of its own and this loop on the calling (main) thread until it
        /// returns; its result, or its exception.
        public static T Run<T>(Func<T> work)
        {
            Active = true;
            T result = default;
            Exception failure = null;
            bool done = false;
            var thread = new Thread(() =>
            {
                try { result = work(); }
                catch (Exception e) { failure = e; }
                finally
                {
                    done = true;
                    Wake();
                }
            })
            { Name = "Launcher", IsBackground = false };
            thread.Start();
            while (!done)
            {
                while (actions.TryDequeue(out var a)) a();
                Action[] now;
                lock (pumps) now = pumps.ToArray();
                foreach (var p in now) p();
                if (glfw) glfwWaitEventsTimeout(0.05);
                else wake.WaitOne(50);
            }
            while (actions.TryDequeue(out var a)) a();
            Active = false;
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            return result;
        }

        static void Wake()
        {
            if (glfw) glfwPostEmptyEvent();
            wake.Set();
        }

        /// GLFW is initialized (from here on the loop waits in GLFW's event wait).
        public static void GlfwStarted() => glfw = true;

        /// Runs `action` on the main thread and waits for it; its exception is rethrown here.
        public static void Invoke(Action action)
        {
            Exception failure = null;
            using var done = new ManualResetEventSlim();
            actions.Enqueue(() =>
            {
                try { action(); }
                catch (Exception e) { failure = e; }
                finally { done.Set(); }
            });
            Wake();
            done.Wait();
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }

        public static void AddPump(Action pump)
        {
            lock (pumps) pumps.Add(pump);
        }

        public static void RemovePump(Action pump)
        {
            lock (pumps) pumps.Remove(pump);
        }
    }
}
