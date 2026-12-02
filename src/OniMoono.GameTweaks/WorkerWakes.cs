using System.Threading;

namespace OniMoono.GameTweaks
{
    /// How the `fast-jobs` scheduler (FastJobs) wakes its workers: a wake count of each worker's
    /// own, so that a job's helpers wake side by side. One semaphore shared by all of them made
    /// the woken workers queue for its lock one after another (Windows, a late-game colony: 15 workers,
    /// each waiting about 0.18 ms for the lock after every wake, the last helpers starting late
    /// while the main thread waited for their items). Wake(n) wakes workers 0..n-1, each once;
    /// a wake given while its worker is still busy is kept for its next Wait, as the shared
    /// semaphore's count kept it.
    ///
    /// A worker with no wake waiting spins for SpinMicroseconds, which catches the next job of a
    /// burst (the main thread's jobs of a frame), then blocks until woken. SemaphoreSlim, used
    /// before, spun 140 rounds of SpinWait, most of them yields, before it blocked: about 0.1 ms of
    /// CPU a wait on this machine's Linux and more on macOS, after every job and between frames. On
    /// the macOS runner the workers' yields were most of their CPU time, idle or running
    /// (docs/research/macos-metal.md §20). Plain .NET (no game types): the unit tests compile it in.
    public sealed class WorkerWakes
    {
        /// How long a worker with no wake spins before it blocks.
        public const double SpinMicroseconds = 20;

        sealed class Slot
        {
            /// Wakes not yet taken.
            public int Count;
            /// 1 while the worker is about to block or blocked (under Gate).
            public int Sleeping;
            public readonly object Gate = new object();
            // Each slot on cache lines of its own (one worker's spin, another's wake).
#pragma warning disable CS0169 // padding
            long p0, p1, p2, p3, p4, p5, p6, p7;
#pragma warning restore CS0169
        }

        readonly Slot[] slots;
        readonly long spinTicks;

        public WorkerWakes(int workers, double spinMicroseconds = SpinMicroseconds)
        {
            slots = new Slot[workers];
            for (int i = 0; i < workers; i++) slots[i] = new Slot();
            spinTicks = (long)(spinMicroseconds * System.Diagnostics.Stopwatch.Frequency / 1e6);
        }

        public int Workers => slots.Length;

        /// Wakes the first `count` workers (at most all of them).
        public void Wake(int count)
        {
            if (count > slots.Length) count = slots.Length;
            for (int i = 0; i < count; i++)
            {
                var s = slots[i];
                // The increment's fence before Sleeping is read, as Wait's exchange before it
                // takes: either this sees the worker blocking, or the worker sees the wake.
                Interlocked.Increment(ref s.Count);
                if (Volatile.Read(ref s.Sleeping) != 0)
                    lock (s.Gate) Monitor.Pulse(s.Gate);
            }
        }

        /// Worker `worker` (0-based) waits for its next wake.
        public void Wait(int worker)
        {
            var s = slots[worker];
            if (TryTake(s)) return;
            if (spinTicks > 0)
            {
                long until = System.Diagnostics.Stopwatch.GetTimestamp() + spinTicks;
                do
                {
                    Thread.SpinWait(16);
                    if (TryTake(s)) return;
                }
                while (System.Diagnostics.Stopwatch.GetTimestamp() < until);
            }
            lock (s.Gate)
            {
                Interlocked.Exchange(ref s.Sleeping, 1);
                while (!TryTake(s)) Monitor.Wait(s.Gate);
                Volatile.Write(ref s.Sleeping, 0);
            }
        }

        static bool TryTake(Slot s)
        {
            while (true)
            {
                int count = Volatile.Read(ref s.Count);
                if (count == 0) return false;
                if (Interlocked.CompareExchange(ref s.Count, count - 1, count) == count) return true;
            }
        }

        /// Whether worker `worker` has a wake waiting (tests).
        public bool Pending(int worker) => Volatile.Read(ref slots[worker].Count) > 0;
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
