using System;
using System.Collections.Generic;
using System.Threading;
using static OniMoono.Desktop.Glfw;

namespace OniMoono.Desktop.Gl
{
    /// The thread that owns the rendering context and executes all GL work, as Unity's render
    /// thread: the main thread records a frame's work as commands that carry everything they
    /// read (resolved state, uniform values, copies of changed texel and vertex data) and hands
    /// the frame over at present; the GL thread executes it while the main thread records the
    /// next one. One frame is in flight: handing over a frame first waits until the previous
    /// one has been executed. Work whose result the main thread needs (pixel read-back,
    /// program compilation, diagnostics) is a call that runs after everything recorded before
    /// it and waits for it.
    internal sealed unsafe class GlWorker : IDisposable
    {
        /// One frame's commands and the data they reference.
        internal sealed class Frame
        {
            public readonly List<Action> Commands = new();
            public readonly FrameArena Arena = new();

            public void Reset()
            {
                Commands.Clear();
                Arena.Reset();
            }
        }

        readonly Thread thread;
        readonly object gate = new();
        Frame recording = new();
        Frame spare = new();
        // Handed to the GL thread under the gate.
        Frame submitted;
        bool stopping;
        Exception failure;

        /// Reports a command that threw (GL thread). The frame goes on with the next command, as
        /// an exception in a draw on the main thread used to unwind only that draw.
        readonly Action<Exception> commandFailed;

        /// Runs on the GL thread before each handed-over batch of commands executes.
        public Action BatchStarting;

        // The device thread's time executing batches since the last TakeFrameBusy (device
        // thread): batches already done, and when the current one, or the part of it after the
        // last take, began.
        long busyBefore, busyFrom;

        /// Device thread, from a command: the time spent executing batches since the last call,
        /// up to now (a frame's work, when called at its present: QueuedFrames).
        public long TakeFrameBusy()
        {
            long now = GlTimings.Now;
            long busy = busyBefore + (now - busyFrom);
            busyBefore = 0;
            busyFrom = now;
            return busy;
        }

        /// Device thread, from a command: the time since the last call or TakeFrameBusy is not
        /// work (the wait for the presenter to take a frame).
        public void NotBusy() => busyFrom = GlTimings.Now;

        /// Work the GL thread does while no frame is handed over, one short piece at a time
        /// (false: there was none), and whether there is any (GlBackgroundUploads).
        public Func<bool> IdleWork;
        public Func<bool> HasIdleWork;
        /// Milliseconds until idle work is due while HasIdleWork says there is none yet: 0 when it
        /// has fallen due since (the wait returns at once and HasIdleWork is asked again); -1, or
        /// no hook, when none is coming (the thread waits for a frame or a Wake). The Direct3D 11
        /// device's repeats, splash and loading animation (D3d11Device's presentation).
        public Func<int> IdleWaitMs;
        // The last idle work could not go on although there is more (GL thread).
        bool idleBlocked;

        /// Called while a waiting thread (the main thread) waits for the GL thread, every
        /// millisecond, when set: the Direct3D 11 device's exclusive full screen, during which the
        /// device thread's DXGI calls may send the window messages (SendMessage) the main thread
        /// must answer (D3d11Exclusive). Null: an untimed wait, as before. The pump dispatches
        /// those messages to the window procedure, so GLFW's callbacks (and the platform's
        /// handlers behind them) can run inside Submit, WaitIdle or Call, under this gate, on the
        /// waiting thread: they must not wait for this worker.
        public Action WaitPump;

        /// One wait of the waiting thread for the GL thread, under the gate.
        void WaitForWorker()
        {
            if (WaitPump is not { } pump)
            {
                Monitor.Wait(gate);
                return;
            }
            Monitor.Wait(gate, 1);
            pump();
        }

        /// Wakes the GL thread for idle work.
        public void Wake()
        {
            lock (gate) Monitor.PulseAll(gate);
        }

        /// What recorded resource work does on this thread: the device's (GL's by default).
        public IResourceWork Resources = GlResourceWork.Instance;

        public GlWorker(GlfwWindow context, Action<Exception> commandFailed)
            : this("GL", MoveContext(context), () => glfwMakeContextCurrent(0), commandFailed)
        {
        }

        /// The context moves from the creating thread to the GL thread: released here, before
        /// the thread starts, and made current there.
        static Action MoveContext(GlfwWindow context)
        {
            glfwMakeContextCurrent(0);
            return () => glfwMakeContextCurrent(context.Handle);
        }

        /// A worker whose thread runs `enter` first and `exit` last (the GL device makes its
        /// context current there; the Vulkan device has nothing to do).
        public GlWorker(string name, Action enter, Action exit, Action<Exception> commandFailed)
        {
            this.commandFailed = commandFailed;
            thread = new Thread(() => Run(enter, exit)) { Name = name, IsBackground = true };
            thread.Start();
        }

        /// Reports a command that threw through commandFailed, which must not end the thread: a
        /// report that throws in turn (out of memory for its diagnostics, crashes#35, where the
        /// device's memory figures threw OutOfMemoryException and the game ended with that in
        /// place of the Direct3D 11 error) is logged with the command's error, and the frame goes
        /// on.
        internal void Failed(Exception e)
        {
            try
            {
                commandFailed(e);
            }
            catch (Exception report)
            {
                try
                {
                    OniMoono.Engine.EngineLog.Engine($"{thread?.Name ?? "GL"}: a command failed ({e.GetType().Name}: {e.Message}) and its report threw {report.GetType().Name}: {report.Message}");
                }
                catch (Exception)
                {
                    // Out of memory for the line too: the thread goes on regardless.
                }
            }
        }

        /// A worker that only records (tests): no GL thread runs what is posted, and nothing is
        /// handed over; with `handedOver`, each Submit puts the recorded frame there and the next
        /// one records into a new frame.
        internal GlWorker(List<Frame> handedOver = null, Action<Exception> commandFailed = null)
        {
            this.handedOver = handedOver;
            this.commandFailed = commandFailed;
        }

        readonly List<Frame> handedOver;

        /// Frames handed over so far (main thread): a recording that holds the frame's objects
        /// compares it to tell that the frame it records into is still the one it began with
        /// (two hand-overs bring the same Frame object back to recording).
        public long Submissions { get; private set; }

        /// The frame being recorded (main thread).
        public Frame Recording => recording;

        public FrameArena Arena => recording.Arena;

        /// Appends work to the frame being recorded.
        public void Post(Action command) => recording.Commands.Add(command);

        /// Hands the recorded frame to the GL thread once the previous one has been executed.
        public void Submit()
        {
            if (thread == null)
            {
                if (handedOver == null) throw new InvalidOperationException("This worker only records.");
                handedOver.Add(recording);
                recording = new Frame();
                Submissions++;
                return;
            }
            Frame next;
            lock (gate)
            {
                // After shutdown nothing executes recorded work any more.
                if (stopping)
                {
                    recording.Reset();
                    Submissions++;
                    return;
                }
                if (submitted != null && OniMoono.Engine.PlayerLoop.FrameStats)
                {
                    long waiting = GlTimings.Now;
                    while (submitted != null && failure == null) WaitForWorker();
                    if (OniMoono.Engine.Threads.IsMainThread) OniMoono.Engine.FrameStatsWindow.DeviceFrameWait += GlTimings.Now - waiting;
                }
                while (submitted != null && failure == null) WaitForWorker();
                ThrowIfFailed();
                // The previous frame has been executed: its storage records the next one.
                next = finished ?? spare;
                finished = null;
                spare = null;
                submitted = recording;
                submittedAt = GlTimings.Now;
                Monitor.PulseAll(gate);
            }
            recording = next ?? new Frame();
            Submissions++;
        }

        /// Submit when the GL thread has executed everything handed over (it waits for nothing);
        /// false, with nothing handed over, when it is still busy.
        public bool TrySubmit()
        {
            lock (gate)
                if (submitted != null || stopping) return false;
            Submit();
            return true;
        }

        // The executed frame, returned to the main thread for reuse.
        Frame finished;

        // When `submitted` was handed over (under the gate).
        long submittedAt;

        /// When the frame (or call) that waits for the GL thread was handed over; 0 with none
        /// waiting. GL thread, from idle work: how long its piece of work has held a frame up.
        public long WaitingSince
        {
            get
            {
                lock (gate) return submitted != null ? submittedAt : 0;
            }
        }

        /// Frames and calls the GL thread has executed (GL thread).
        public long Batches;

        /// Runs `work` on the GL thread after everything recorded so far and returns its result.
        /// Throws GlDeviceStoppedException once the GL thread has stopped (the window closed),
        /// when nothing runs the work.
        public T Call<T>(Func<T> work)
        {
            if (!TryCall(work, out var result)) throw new GlDeviceStoppedException();
            return result;
        }

        public void Call(Action work) => Call(() => { work(); return 0; });

        /// Call, or false (and no result) once the GL thread has stopped.
        public bool TryCall<T>(Func<T> work, out T result)
        {
            T value = default;
            Exception error = null;
            bool ran = false;
            Post(() =>
            {
                try { value = work(); }
                catch (Exception e) { error = e; }
                ran = true;
            });
            Submit();
            if (OniMoono.Engine.PlayerLoop.FrameStats && OniMoono.Engine.Threads.IsMainThread)
            {
                long waiting = GlTimings.Now;
                WaitIdle();
                OniMoono.Engine.FrameStatsWindow.DeviceCallWait += GlTimings.Now - waiting;
                OniMoono.Engine.FrameStatsWindow.DeviceCalls++;
            }
            else WaitIdle();
            // After shutdown Submit drops the work, and WaitIdle also returns when shutdown
            // starts while the work is still queued: it has not run (read under the gate, which
            // the GL thread takes after running a frame).
            lock (gate)
            {
                if (!ran)
                {
                    result = default;
                    return false;
                }
            }
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            result = value;
            return true;
        }

        /// Waits until every submitted frame has been executed.
        public void WaitIdle()
        {
            lock (gate)
            {
                while (submitted != null && failure == null && !stopping) WaitForWorker();
                ThrowIfFailed();
            }
        }

        void ThrowIfFailed()
        {
            if (failure != null) throw new InvalidOperationException($"Rendering failed on the {thread?.Name ?? "GL"} thread.", failure);
        }

        void Run(Action enter, Action exit)
        {
            try
            {
                // The device thread (Metal's, on macOS): the main thread waits on its frames.
                OniMoono.Engine.ThreadQos.Enter(OniMoono.Engine.ThreadRole.Frame);
                OniMoono.Engine.Breadcrumbs.DeviceThreadIsThis();
                enter();
                while (true)
                {
                    Frame frame;
                    OniMoono.Engine.Breadcrumbs.Device(DeviceCrumbs.Waiting);
                    lock (gate)
                    {
                        while (submitted == null && !stopping && (HasIdleWork?.Invoke() != true || idleBlocked))
                        {
                            // Idle work that could not go on (waiting for the GPU) is tried again soon.
                            if (idleBlocked) { Monitor.Wait(gate, 2); idleBlocked = false; }
                            // 0: the work fell due between HasIdleWork and here; Wait(gate, 0)
                            // gives the gate up and takes it back at once, and the loop's test
                            // then finds it due. Only a negative wait (none coming) is untimed.
                            else if (IdleWaitMs?.Invoke() is int due && due >= 0) Monitor.Wait(gate, due);
                            else Monitor.Wait(gate);
                        }
                        if (submitted == null && stopping) break;
                        frame = submitted;
                    }
                    if (frame == null)
                    {
                        OniMoono.Engine.Breadcrumbs.Device(DeviceCrumbs.Idle);
                        try { idleBlocked = IdleWork?.Invoke() == false && HasIdleWork?.Invoke() == true; }
                        catch (Exception e) { Failed(e); }
                        continue;
                    }
                    OniMoono.Engine.Breadcrumbs.Device(DeviceCrumbs.Batch);
                    BatchStarting?.Invoke();
                    long start = GlTimings.Now;
                    busyFrom = start;
                    if (GlBatchProfile.Enabled)
                        foreach (var command in frame.Commands)
                        {
                            long c0 = GlTimings.Now;
                            try { command(); }
                            catch (Exception e) { Failed(e); }
                            if (command.Target is not ResourceCommand) GlBatchProfile.Add("command " + (command.Target?.GetType().Name ?? "") + "." + command.Method.Name, GlTimings.Now - c0);
                        }
                    else
                        foreach (var command in frame.Commands)
                        {
                            try { command(); }
                            catch (Exception e) { Failed(e); }
                        }
                    GlTimings.Busy += GlTimings.Now - start;
                    if (GlBatchProfile.Enabled) GlBatchProfile.BatchDone(GlTimings.Now - start);
                    busyBefore += GlTimings.Now - busyFrom;
                    System.Threading.Interlocked.Add(ref OniMoono.Engine.StartupStats.GlBusyTicks, GlTimings.Now - start);
                    System.Threading.Interlocked.Add(ref OniMoono.Engine.DeviceThreadStats.BatchTicks, GlTimings.Now - start);
                    System.Threading.Interlocked.Increment(ref OniMoono.Engine.DeviceThreadStats.Batches);
                    frame.Reset();
                    Batches++;
                    lock (gate)
                    {
                        submitted = null;
                        finished = frame;
                        Monitor.PulseAll(gate);
                    }
                }
            }
            catch (Exception e)
            {
                lock (gate)
                {
                    failure = e;
                    Monitor.PulseAll(gate);
                }
            }
            finally
            {
                exit();
            }
        }

        /// Executes what was submitted, then stops the thread.
        public void Dispose()
        {
            if (thread == null) return;
            lock (gate)
            {
                stopping = true;
                Monitor.PulseAll(gate);
            }
            thread.Join();
        }
    }

    /// A call for the GL thread's result after it stopped (the window closed): nothing runs it.
    internal sealed class GlDeviceStoppedException : InvalidOperationException
    {
        public GlDeviceStoppedException() : base("The OpenGL device has stopped (the window closed); nothing runs GL work any more.") { }
    }

    /// Per-frame storage for command data (uniform values and block contents), reused once the
    /// frame has been executed. Growing replaces the arrays: commands recorded earlier keep
    /// the arrays they were given.
    /// A record FrameArena.Record hands out: stamped with a new generation each time.
    internal interface IFrameRecord
    {
        int Generation { get; set; }
    }

    internal sealed class FrameArena
    {
        float[] floats;
        int floatCount;
        byte[] bytes;
        int byteCount;

        public FrameArena() : this(1 << 16, 1 << 18) { }

        FrameArena(int floatCapacity, int byteCapacity)
        {
            floats = new float[floatCapacity];
            bytes = new byte[byteCapacity];
        }
        readonly List<object> objects = new();
        int objectCount;
        /// Arenas of their own for the frame's worker threads (Child), reset with this one.
        readonly List<FrameArena> children = new();

        public void Reset()
        {
            floatCount = 0;
            byteCount = 0;
            objectCount = 0;
            commandCount = 0;
            foreach (var list in stateCommands.Values) list.Count = 0;
            foreach (var list in records.Values) list.Count = 0;
            foreach (var c in children) c.Reset();
        }

        abstract class RecordList
        {
            public int Count;
        }

        sealed class Records<T> : RecordList
        {
            public readonly List<T> Items = new();
        }

        readonly Dictionary<Type, RecordList> records = new();

        /// A record object for one of this frame's commands (a mesh or texture upload), from a
        /// list per type reused once the frame has run, as Command's are: the GL thread is done
        /// with it by then. The caller sets every field it reads; the record's Generation is
        /// stamped anew, so a command can tell it still has the record it was given.
        public T Record<T>() where T : class, IFrameRecord, new()
        {
            if (!records.TryGetValue(typeof(T), out var list)) records[typeof(T)] = list = new Records<T>();
            var typed = (Records<T>)list;
            T record;
            if (typed.Count < typed.Items.Count) record = typed.Items[typed.Count];
            else typed.Items.Add(record = new T());
            typed.Count++;
            record.Generation++;
            return record;
        }

        /// The frame's `index`th child arena, for one thread's recording while others record into
        /// their own (made on the recording thread before they start).
        public FrameArena Child(int index)
        {
            // A chunk of a queue needs a fraction of a frame's storage; it grows as the frame's does.
            while (children.Count <= index) children.Add(new FrameArena(1 << 12, 1 << 14));
            return children[index];
        }

        /// An object for this frame's commands, reused from the frame's last use when there is
        /// one of the type at this position (the GL thread is done with it once the frame has
        /// run); `create` makes one otherwise.
        public T Next<T>(Func<T> create) where T : class
        {
            if (objectCount < objects.Count && objects[objectCount] is T reused)
            {
                objectCount++;
                return reused;
            }
            var made = create();
            if (objectCount < objects.Count) objects[objectCount] = made;
            else objects.Add(made);
            objectCount++;
            return made;
        }

        readonly List<ResourceCommand> commands = new();
        int commandCount;

        /// A resource command for this frame, reused from the frame's last use (in a list of its
        /// own, so that it does not take the place of the draws' objects in Next).
        public ResourceCommand Command()
        {
            if (commandCount < commands.Count) return commands[commandCount++];
            var made = new ResourceCommand();
            commands.Add(made);
            commandCount++;
            return made;
        }

        abstract class StateCommands
        {
            public int Count;
        }

        sealed class StateCommands<T> : StateCommands
        {
            public readonly List<StateCommand<T>> Items = new();
        }

        readonly Dictionary<Type, StateCommands> stateCommands = new();

        /// A command that runs `work` (a device's own, its delegate made once) with `state`, from
        /// a list per state type reused as Command's are: a target, viewport, scissor or clear
        /// recorded this way allocates nothing.
        public Action Command<T>(Action<T> work, T state)
        {
            if (!stateCommands.TryGetValue(typeof(T), out var list)) stateCommands[typeof(T)] = list = new StateCommands<T>();
            var typed = (StateCommands<T>)list;
            StateCommand<T> command;
            if (typed.Count < typed.Items.Count) command = typed.Items[typed.Count];
            else typed.Items.Add(command = new StateCommand<T>());
            typed.Count++;
            return command.Set(work, state);
        }

        /// `length` floats: the array and the offset of the range in it.
        public (float[] Array, int Offset) Floats(int length)
        {
            if (floatCount + length > floats.Length)
            {
                floats = new float[Math.Max(floats.Length * 2, length)];
                floatCount = 0;
            }
            int offset = floatCount;
            floatCount += length;
            return (floats, offset);
        }

        /// `length` bytes, not cleared: the caller writes them all (GlUniforms.Record and
        /// RecordFrom: a material's whole block bytes copied, or cleared without a material).
        /// Clearing them as well was most of a draw's recording on Metal (macos-metal.md §15).
        public (byte[] Array, int Offset) Bytes(int length)
        {
            if (byteCount + length > bytes.Length)
            {
                bytes = new byte[Math.Max(bytes.Length * 2, length)];
                byteCount = 0;
            }
            int offset = byteCount;
            byteCount += length;
            return (bytes, offset);
        }
    }
}
