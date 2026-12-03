using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace OniMoono.GameTweaks
{
    /// How the `fast-jobs` scheduler (FastJobs) wakes its workers: a wake count of each worker's
    /// own, so that a job's helpers wake side by side. One semaphore shared by all of them made
    /// the woken workers queue for its lock one after another (Windows, a late-game colony: 15
    /// workers, each waiting about 0.18 ms for the lock after every wake). Wake(n) wakes workers
    /// 0..n-1, each once; a wake given while its worker is still busy is kept for its next Wait.
    ///
    /// A worker with no wake waiting spins for the time the scheduler gives it (FastJobs: 20 µs
    /// after a run whose next run usually follows that soon, none otherwise), then blocks on its
    /// wake count's address: a futex on Linux, WaitOnAddress on Windows, which wakes it in about
    /// the time a monitor's pulse did and costs the main thread less to signal. Elsewhere
    /// (macOS) it blocks on a monitor. SemaphoreSlim, used until eb847dc81, spun 140 rounds of
    /// SpinWait, most of them yields, before it blocked (docs/research/macos-metal.md §23,
    /// docs/research/worker-wake.md). Plain .NET (no game types): the unit tests compile it in.
    public sealed unsafe class WorkerWakes
    {
        /// How long a worker with no wake spins before it blocks, unless told otherwise.
        public const double SpinMicroseconds = 20;

        /// Test switch (PerfProbe's ab.txt, ONI_FRAME_STATS_AB): true waits as eb847dc81 did,
        /// on a monitor after the default spin, and turns FastJobs' plans off. It may flip at any
        /// time: a wake signals the way its worker blocked.
        public static bool Plain;

        /// How a worker is blocked (a slot's cell [1]).
        const int Running = 0, OnMonitor = 1, OnAddress = 2;

        sealed class Slot
        {
            /// Native, a cache line of its own: [0] wakes not yet taken, [1] how the worker is
            /// blocked (Running while it runs or spins), so that a futex or WaitOnAddress can
            /// wait on the count's address.
            public int* Cell;
            public readonly object Gate = new object();
            /// Measurements (FastJobsStats): when the last wake was given (Stopwatch ticks), and
            /// whether the worker's last Wait blocked.
            public long WokenAt;
            public bool Blocked;
        }

        readonly Slot[] slots;
        readonly long spinTicks;

        public WorkerWakes(int workers, double spinMicroseconds = SpinMicroseconds)
        {
            slots = new Slot[workers];
            // One block, a cache line a slot; never freed (the scheduler lives as long as the game).
            var cells = (byte*)Marshal.AllocHGlobal(64 * (workers + 1));
            cells = (byte*)(((long)cells + 63) & ~63L);
            for (int i = 0; i < workers; i++)
            {
                var cell = (int*)(cells + 64 * i);
                cell[0] = cell[1] = 0;
                slots[i] = new Slot { Cell = cell };
            }
            spinTicks = Ticks(spinMicroseconds);
        }

        public static long Ticks(double microseconds) => (long)(microseconds * System.Diagnostics.Stopwatch.Frequency / 1e6);

        public int Workers => slots.Length;

        /// The spin of a Wait given none (SpinMicroseconds, or the constructor's).
        public long SpinTicks => spinTicks;

        /// Wakes the first `count` workers (at most all of them). `stamp`: the time to record
        /// as each wake's (measurements; 0 records nothing).
        public void Wake(int count, long stamp = 0)
        {
            if (count > slots.Length) count = slots.Length;
            for (int i = 0; i < count; i++) WakeOne(i, stamp);
        }

        /// Wakes worker `worker` (0-based) once.
        public void WakeOne(int worker, long stamp = 0)
        {
            var s = slots[worker];
            if (stamp != 0) s.WokenAt = stamp;
            // The increment's fence before the blocked state is read, as Wait's exchange of that
            // state before it takes: either this sees the worker blocking, or the worker sees
            // the wake.
            Interlocked.Increment(ref s.Cell[0]);
            int blocked = Volatile.Read(ref s.Cell[1]);
            if (blocked == Running) return;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            if (blocked == OnMonitor) lock (s.Gate) Monitor.Pulse(s.Gate);
            else AddressWait.WakeOne(&s.Cell[0]);
            // A moving average of a blocked worker's signal (racy across wakers; a rough guide).
            signalTicks += (System.Diagnostics.Stopwatch.GetTimestamp() - started - signalTicks) * 0.05;
        }

        double signalTicks;
        static readonly double costlySignal = Ticks(CostlySignalMicroseconds);

        /// A signal to a blocked worker above this is worth spreading over the workers
        /// (FastJobs' chained wakes): about 1.2 µs on Windows, 15 µs under WSL2.
        public const double CostlySignalMicroseconds = 4;

        /// Whether signals to blocked workers cost more than CostlySignalMicroseconds lately.
        public bool SignalsAreCostly => signalTicks > costlySignal;

        /// Worker `worker` (0-based) waits for its next wake, spinning first for the default spin.
        public void Wait(int worker) => Wait(worker, spinTicks);

        /// Worker `worker` waits for its next wake, spinning first for `spin` Stopwatch ticks
        /// (0: blocks at once).
        public void Wait(int worker, long spin)
        {
            var s = slots[worker];
            s.Blocked = false;
            if (TryTake(s)) return;
            bool plain = Plain;
            if (plain) spin = spinTicks;
            if (spin > 0)
            {
                long until = System.Diagnostics.Stopwatch.GetTimestamp() + spin;
                do
                {
                    Thread.SpinWait(16);
                    if (TryTake(s)) return;
                }
                while (System.Diagnostics.Stopwatch.GetTimestamp() < until);
            }
            if (!plain && AddressWait.Supported)
            {
                Interlocked.Exchange(ref s.Cell[1], OnAddress);
                while (!TryTake(s))
                {
                    s.Blocked = true;
                    AddressWait.WaitWhileZero(&s.Cell[0]);
                }
                Volatile.Write(ref s.Cell[1], Running);
                return;
            }
            lock (s.Gate)
            {
                Interlocked.Exchange(ref s.Cell[1], OnMonitor);
                while (!TryTake(s))
                {
                    s.Blocked = true;
                    Monitor.Wait(s.Gate);
                }
                Volatile.Write(ref s.Cell[1], Running);
            }
        }

        static bool TryTake(Slot s)
        {
            int* c = s.Cell;
            while (true)
            {
                int count = Volatile.Read(ref *c);
                if (count == 0) return false;
                if (Interlocked.CompareExchange(ref *c, count - 1, count) == count) return true;
            }
        }

        /// Whether worker `worker` has a wake waiting (tests).
        public bool Pending(int worker) => Volatile.Read(ref slots[worker].Cell[0]) > 0;

        /// When worker `worker`'s last wake was given (Wake's stamp), and whether its last Wait
        /// blocked (measurements).
        public long WokenAt(int worker) => Volatile.Read(ref slots[worker].WokenAt);
        public bool Blocked(int worker) => slots[worker].Blocked;
    }

    /// Blocking on a 32-bit value's address: Linux's futex (x86-64, arm64), Windows'
    /// WaitOnAddress. Elsewhere (macOS, where os_sync_wait_on_address needs 14.4) Supported is
    /// false and WorkerWakes blocks on its monitor.
    static unsafe class AddressWait
    {
        static readonly bool linux = RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;
        static readonly bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        public static readonly bool Supported = linux || windows;

        static readonly long SysFutex = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 98 : 202;
        const int FutexWaitPrivate = 128, FutexWakePrivate = 129;

        [DllImport("libc", EntryPoint = "syscall")]
        static extern long Syscall(long number, int* address, int op, int value, IntPtr timeout, IntPtr address2, int value3);

        [DllImport("api-ms-win-core-synch-l1-2-0.dll")]
        static extern bool WaitOnAddress(int* address, int* compare, IntPtr size, uint milliseconds);

        [DllImport("api-ms-win-core-synch-l1-2-0.dll")]
        static extern void WakeByAddressSingle(int* address);

        /// Blocks while *address is 0 (may return early: callers check again).
        public static void WaitWhileZero(int* address)
        {
            int zero = 0;
            if (windows) WaitOnAddress(address, &zero, (IntPtr)4, 0xFFFFFFFF);
            else Syscall(SysFutex, address, FutexWaitPrivate, 0, IntPtr.Zero, IntPtr.Zero, 0);
        }

        public static void WakeOne(int* address)
        {
            if (windows) WakeByAddressSingle(address);
            else Syscall(SysFutex, address, FutexWakePrivate, 1, IntPtr.Zero, IntPtr.Zero, 0);
        }
    }

    /// A batch the scheduler hands to its workers: `Holders` counts the caller and each worker
    /// it was handed to and that is not done with it.
    public class HeldBatch
    {
        internal int Holders;
    }

    /// How the `fast-jobs` scheduler keeps one run's batch for the next run instead of making a
    /// new one each time (0.9 KB a frame with its event, on a paused colony). A worker woken
    /// late must never take items of a later run from a batch it was woken for earlier, so a
    /// batch is used again only when nothing holds it: Hand gives it to the caller and to the
    /// first workers, each of which takes it once (Take) and gives it back (Release); a batch a
    /// worker had not taken when the next one was handed to it is given back for that worker.
    /// The last holder's Release makes it the spare, which Spare takes. Plain .NET (no game
    /// types): the unit tests compile it in.
    public sealed class BatchHandOver<T> where T : HeldBatch
    {
        readonly T[] handed;
        T spare;

        public BatchHandOver(int workers) => handed = new T[workers];

        /// A batch nothing holds, or null when there is none: no other thread reads or writes
        /// it until it is handed over.
        public T Spare() => Interlocked.Exchange(ref spare, null);

        /// Hands the batch, filled in, to the caller and workers 0..helpers-1 (wake them after).
        public void Hand(T batch, int helpers)
        {
            Volatile.Write(ref batch.Holders, helpers + 1);
            for (int i = 0; i < helpers; i++)
            {
                var untaken = Interlocked.Exchange(ref handed[i], batch);
                if (untaken != null) Release(untaken);
            }
        }

        /// The batch handed to worker `worker` (0-based) and not taken yet, or null: a wake
        /// whose batch a later run replaced, or that the worker took at an earlier wake.
        public T Take(int worker) => Interlocked.Exchange(ref handed[worker], null);

        /// A holder is done with the batch.
        public void Release(T batch)
        {
            if (Interlocked.Decrement(ref batch.Holders) == 0) Volatile.Write(ref spare, batch);
        }
    }
}
