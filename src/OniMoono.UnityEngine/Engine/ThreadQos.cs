using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace OniMoono.Engine
{
    /// What a thread of ours does, for the scheduler (ThreadQos).
    internal enum ThreadRole
    {
        /// A frame waits on it at every step: the main thread and the render device's thread.
        Frame,
        /// Work the main thread hands out within a frame and waits for: the game-tweak workers,
        /// draw recording, the game's job and path-probe threads, pool threads running frame work.
        FrameHelper,
        /// Work the player waits on outside a frame: start-up patching, the load screen's reads,
        /// video decoding.
        Loading,
        /// Work beside the frames that no frame waits on in steady state: the save writer, the
        /// texel readers, bundle prefetch (and, natively, the crash watcher's threads).
        Background,
    }

    /// Scheduling classes for our threads on macOS. On Apple Silicon the quality-of-service class
    /// is what decides which threads get the performance cores first and which go to the
    /// efficiency cores. Each thread sets its own class (pthread_set_qos_class_self_np) when it
    /// starts. A thread .NET starts accepts one only in the player, whose native host keeps the
    /// runtime's thread priorities from opting it out first (sched_mac.c). Nothing happens on
    /// other systems, nor with ONI_THREAD_QOS=0. docs/research/macos-metal.md §22.
    internal static class ThreadQos
    {
        // qos_class_t (sys/qos.h).
        public const int UserInteractive = 0x21, UserInitiated = 0x19, Default = 0x15, Utility = 0x11, Background = 0x09, Unspecified = 0;

        public static readonly bool Enabled = OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("ONI_THREAD_QOS") != "0";

        /// The class a role gets. Background QoS is not used: it throttles disk I/O hard, and the
        /// save writer and the crash watcher's dumps write much; Utility still prefers the
        /// efficiency cores.
        public static int ClassOf(ThreadRole role) => role switch
        {
            ThreadRole.Frame => UserInteractive,
            ThreadRole.FrameHelper or ThreadRole.Loading => UserInitiated,
            _ => Utility,
        };

        public static string Describe(int qos) => qos switch
        {
            UserInteractive => "user-interactive",
            UserInitiated => "user-initiated",
            Default => "default",
            Utility => "utility",
            Background => "background",
            Unspecified => "unspecified",
            _ => "0x" + qos.ToString("x"),
        };

        /// A thread's name without its number ("KFastWorker3", "Draw recording 2"), so the log
        /// names each kind of thread once.
        public static string Kind(string name)
        {
            if (string.IsNullOrEmpty(name)) return "unnamed";
            int end = name.Length;
            while (end > 0 && char.IsAsciiDigit(name[end - 1])) end--;
            while (end > 0 && name[end - 1] == ' ') end--;
            return end == 0 ? name : name[..end];
        }

        /// The calling thread's class for `role` (and the log's line for its kind of thread,
        /// `name` or the thread's own).
        public static void Enter(ThreadRole role, string name = null)
        {
            if (!Enabled) return;
            Set(ClassOf(role), name ?? Thread.CurrentThread.Name);
        }

        /// GameTweaks' call (by reflection: it has no reference to this assembly), with a
        /// ThreadRole's value.
        public static void EnterRole(int role, string name) => Enter((ThreadRole)role, name);

        [ThreadStatic] static bool frameHelper;

        /// A thread-pool thread about to run frame work: raised to FrameHelper's class the first
        /// time, then left so (one TLS read an item, no system call). A pool thread keeps the
        /// class for the other work it runs later; work that wants less lowers it (Lower).
        public static void PoolFrameWork()
        {
            if (!Enabled || frameHelper) return;
            frameHelper = true;
            Set(ClassOf(ThreadRole.FrameHelper), "thread pool (frame work)");
        }

        /// The calling thread at `role`'s class until the scope ends, then back to what it had (a
        /// pool thread running a save).
        public static Scope Lower(ThreadRole role)
        {
            if (!Enabled) return default;
            int before = Self();
            int now = ClassOf(role);
            if (before == now) return default;
            Set(now, role + " work on a pool thread");
            return new Scope(before);
        }

        public readonly struct Scope : IDisposable
        {
            readonly int restore;
            readonly bool set;

            internal Scope(int restore)
            {
                this.restore = restore;
                set = true;
            }

            public void Dispose()
            {
                if (set) _ = pthread_set_qos_class_self_np(restore == Unspecified ? Default : restore, 0);
            }
        }

        /// Logs whether the native host keeps .NET's thread priorities from opting threads out of
        /// QoS (sched_mac.c): without it every thread .NET starts refuses a class (EPERM).
        public static void ReportRuntimePriorities()
        {
            if (!Enabled) return;
            unsafe
            {
                var exe = NativeLibrary.GetMainProgramHandle();
                if (!NativeLibrary.TryGetExport(exe, "moono_sched_rebound", out var rebound) || !NativeLibrary.TryGetExport(exe, "moono_sched_ignored", out var ignored))
                {
                    EngineLog.Engine("thread QoS: not started by the native host; .NET's thread priorities opt its threads out of QoS");
                    return;
                }
                int imports = ((delegate* unmanaged<int>)rebound)(), calls = ((delegate* unmanaged<int>)ignored)();
                EngineLog.Engine(imports > 0
                    ? $"thread QoS: .NET's thread priorities ignored ({calls} so far), so its threads keep QoS"
                    : "thread QoS: libcoreclr's pthread_setschedparam was not found; .NET's threads will refuse classes");
            }
        }

        /// The calling thread's class now.
        public static int Self() => Enabled ? qos_class_self() : Unspecified;

        static readonly HashSet<string> logged = new();

        static void Set(int qos, string name)
        {
            int error = pthread_set_qos_class_self_np(qos, 0);
            string kind = Kind(name);
            lock (logged)
                if (!logged.Add(kind + (error == 0 ? "" : "!"))) return;
            if (error == 0) EngineLog.Engine($"thread QoS: {kind} {Describe(qos)}");
            else EngineLog.Engine($"thread QoS: {kind} kept {Describe(qos_class_self())}, {Describe(qos)} refused (errno {error})");
        }

        const string LibSystem = "/usr/lib/libSystem.B.dylib";

        [DllImport(LibSystem)]
        static extern int pthread_set_qos_class_self_np(int qos, int relativePriority);

        [DllImport(LibSystem)]
        static extern int qos_class_self();
    }
}
