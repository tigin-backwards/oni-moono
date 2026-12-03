using System;
using System.Threading;
using OniMoono.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// The fast-jobs game tweak's worker wakes (src/OniMoono.GameTweaks/WorkerWakes.cs, compiled
    /// in here): Wake(n) wakes the first n workers once each, and a wake given while a worker is
    /// busy waits for it, as the one shared semaphore's count did; a worker that blocked after its
    /// spin is woken as one still spinning.
    public class WorkerWakesTests
    {
        [Fact]
        public void WakeReachesTheFirstWorkersOnly()
        {
            var wakes = new WorkerWakes(4);
            wakes.Wake(2);
            Assert.True(wakes.Pending(0));
            Assert.True(wakes.Pending(1));
            Assert.False(wakes.Pending(2));
            Assert.False(wakes.Pending(3));
        }

        [Fact]
        public void WakeOfMoreThanAllWakesEachOnce()
        {
            var wakes = new WorkerWakes(3);
            wakes.Wake(10);
            for (int i = 0; i < 3; i++)
            {
                wakes.Wait(i);
                Assert.False(wakes.Pending(i));
            }
        }

        [Fact]
        public void WakesGivenWhileBusyAreKept()
        {
            var wakes = new WorkerWakes(2);
            wakes.Wake(1);
            wakes.Wake(2);
            wakes.Wait(0);
            wakes.Wait(0);
            wakes.Wait(1);
            Assert.False(wakes.Pending(0));
            Assert.False(wakes.Pending(1));
        }

        /// A worker past its spin blocks, and a later wake still reaches it.
        [Fact]
        public void BlockedWorkerIsWoken()
        {
            var wakes = new WorkerWakes(1, spinMicroseconds: 0);
            var woken = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                wakes.Wait(0);
                woken.Set();
            })
            { IsBackground = true };
            thread.Start();
            Assert.False(woken.Wait(200, TestContext.Current.CancellationToken));
            wakes.Wake(1);
            Assert.True(woken.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(WorkerWakes.SpinMicroseconds)]
        [InlineData(1000.0)]
        public void WaitingWorkersTakeEveryWake(double spin)
        {
            const int workers = 8, rounds = 200;
            var wakes = new WorkerWakes(workers, spin);
            var counts = new int[workers];
            var threads = new Thread[workers];
            for (int w = 0; w < workers; w++)
            {
                int index = w;
                threads[w] = new Thread(() =>
                {
                    for (int r = 0; r < rounds; r++)
                    {
                        wakes.Wait(index);
                        Interlocked.Increment(ref counts[index]);
                    }
                })
                { IsBackground = true };
                threads[w].Start();
            }
            for (int r = 0; r < rounds; r++) wakes.Wake(workers);
            foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(30)));
            Assert.All(counts, c => Assert.Equal(rounds, c));
        }

        /// Switching how workers block (the wake count's address, or the monitor with Plain) at
        /// any time loses no wake, with the default spin, none or a per-wait one.
        [Theory]
        [InlineData(0.0)]
        [InlineData(WorkerWakes.SpinMicroseconds)]
        public void SwitchesLoseNoWake(double spin)
        {
            const int workers = 6, rounds = 3000;
            var wakes = new WorkerWakes(workers, spin);
            var counts = new int[workers];
            var threads = new Thread[workers];
            for (int w = 0; w < workers; w++)
            {
                int index = w;
                threads[w] = new Thread(() =>
                {
                    var random = new Random(index);
                    for (int r = 0; r < rounds; r++)
                    {
                        if (random.Next(2) == 0) wakes.Wait(index);
                        else wakes.Wait(index, random.Next(2) == 0 ? 0 : WorkerWakes.Ticks(5));
                        Interlocked.Increment(ref counts[index]);
                    }
                })
                { IsBackground = true };
                threads[w].Start();
            }
            var random = new Random(1);
            try
            {
                for (int r = 0; r < rounds; r++)
                {
                    if (random.Next(3) == 0) WorkerWakes.Plain = random.Next(2) == 0;
                    wakes.Wake(workers);
                    if (random.Next(8) == 0) Thread.Sleep(0);
                }
                foreach (var t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(30)));
            }
            finally
            {
                WorkerWakes.Plain = false;
            }
            Assert.All(counts, c => Assert.Equal(rounds, c));
        }

        /// Signals count as costly only once measured above the bound (a fresh set has none).
        [Fact]
        public void SignalsStartCheap() => Assert.False(new WorkerWakes(2).SignalsAreCostly);

        /// A worker blocked on its wake count's address (futex, WaitOnAddress) is woken.
        [Fact]
        public void AddressBlockedWorkerIsWoken()
        {
            var wakes = new WorkerWakes(1, spinMicroseconds: 0);
            var woken = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                wakes.Wait(0);
                woken.Set();
            })
            { IsBackground = true };
            thread.Start();
            Assert.False(woken.Wait(200, TestContext.Current.CancellationToken));
            Assert.True(wakes.Blocked(0));
            wakes.Wake(1);
            Assert.True(woken.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        }
    }

    /// The fast-jobs scheduler's per-site plans (src/OniMoono.GameTweaks/RunPlans.cs).
    public class RunPlansTests
    {
        static readonly long Us = WorkerWakes.Ticks(1);

        [Fact]
        public void UnseenSitesSpin()
        {
            var plans = new RunPlans(20 * Us);
            var plan = plans.Begin(typeof(int), 0);
            Assert.Equal(20 * Us, plans.SpinAfter(plan));
        }

        [Fact]
        public void WorkersBlockAtOnceAfterASiteWhoseNextRunComesLate()
        {
            var plans = new RunPlans(20 * Us);
            long now = 0;
            RunPlans.Plan a = null, b = null;
            for (int frame = 0; frame < 20; frame++)
            {
                a = plans.Begin(typeof(int), now);
                plans.End(a, now += 10 * Us, 1, Us);
                now += 5 * Us; // b follows a closely
                b = plans.Begin(typeof(long), now);
                plans.End(b, now += 10 * Us, 1, Us);
                now += 5000 * Us; // the next frame's a comes late
            }
            Assert.Equal(20 * Us, plans.SpinAfter(a));
            Assert.Equal(0, plans.SpinAfter(b));
        }
    }

    /// The fast-jobs game tweak's batch hand-over (BatchHandOver, in the same file): a batch is
    /// the spare again only once the caller and every worker it was handed to are done with it.
    public class BatchHandOverTests
    {
        sealed class Batch : HeldBatch
        {
            public int Run, Next = -1, Count, Remaining, Helpers;
            public int[] Seen;
        }

        [Fact]
        public void TheSpareIsTheBatchEveryHolderGaveBack()
        {
            var batches = new BatchHandOver<Batch>(3);
            Assert.Null(batches.Spare());
            var batch = new Batch();
            batches.Hand(batch, 2);
            Assert.Same(batch, batches.Take(0));
            Assert.Null(batches.Take(0)); // taken once
            Assert.Null(batches.Take(2)); // not handed to the third worker
            batches.Release(batch);       // worker 0
            batches.Release(batch);       // the caller
            Assert.Null(batches.Spare()); // worker 1 has not taken it
            Assert.Same(batch, batches.Take(1));
            Assert.Null(batches.Spare());
            batches.Release(batch);
            Assert.Same(batch, batches.Spare());
            Assert.Null(batches.Spare());
        }

        [Fact]
        public void ABatchAWorkerNeverTookIsGivenBackByTheNextHandOver()
        {
            var batches = new BatchHandOver<Batch>(2);
            Batch first = new Batch(), second = new Batch();
            batches.Hand(first, 2);
            batches.Release(first);       // the caller; both workers are still on their way
            Assert.Null(batches.Spare());
            batches.Hand(second, 1);      // replaces worker 0's
            Assert.Null(batches.Spare()); // worker 1 may still take the first
            Assert.Same(second, batches.Take(0));
            Assert.Same(first, batches.Take(1));
            batches.Release(first);
            Assert.Same(first, batches.Spare());
            batches.Release(second);
            Assert.Null(batches.Spare()); // the second's caller
            batches.Release(second);
            Assert.Same(second, batches.Spare());
        }

        [Fact]
        public void ABatchWithoutHelpersIsTheSpareAfterItsRun()
        {
            var batches = new BatchHandOver<Batch>(4);
            var batch = new Batch();
            for (int run = 0; run < 3; run++)
            {
                batches.Hand(batch, 0);
                batches.Release(batch);
                Assert.Same(batch, batches.Spare());
            }
        }

        /// The scheduler's use, with workers that wake late: every item of every run runs once,
        /// in its own run, while batches are used again.
        [Fact]
        public void LateWorkersNeverTakeItemsOfALaterRun()
        {
            const int Workers = 6, Runs = 20000;
            var batches = new BatchHandOver<Batch>(Workers);
            var wakes = new WorkerWakes(Workers);
            int wrong = 0, made = 0;
            bool stop = false;

            void Work(Batch b)
            {
                int run = Volatile.Read(ref b.Run), i;
                while ((i = Interlocked.Increment(ref b.Next)) < b.Count)
                {
                    if (Volatile.Read(ref b.Run) != run || Interlocked.Increment(ref b.Seen[i]) != 1) Interlocked.Increment(ref wrong);
                    Interlocked.Decrement(ref b.Remaining);
                }
            }

            var threads = new Thread[Workers];
            for (int w = 0; w < Workers; w++)
            {
                int worker = w;
                threads[w] = new Thread(() =>
                {
                    var random = new Random(worker);
                    while (true)
                    {
                        // As the scheduler: after some runs no spin (RunPlans.SpinAfter).
                        wakes.Wait(worker, random.Next(2) == 0 ? 0 : wakes.SpinTicks);
                        if (Volatile.Read(ref stop)) return;
                        if (random.Next(4) == 0) Thread.Yield(); // a late wake
                        var b = batches.Take(worker);
                        if (b == null) continue;
                        // As the scheduler: each worker that takes a run wakes two more.
                        if (2 * worker + 2 < b.Helpers) wakes.WakeOne(2 * worker + 2);
                        if (2 * worker + 3 < b.Helpers) wakes.WakeOne(2 * worker + 3);
                        Work(b);
                        batches.Release(b);
                    }
                });
                threads[w].IsBackground = true;
                threads[w].Start();
            }
            var counts = new Random(7);
            for (int run = 1; run <= Runs; run++)
            {
                int count = 1 + counts.Next(9);
                var b = batches.Spare();
                if (b == null) { b = new Batch(); made++; }
                b.Count = count;
                b.Next = -1;
                b.Seen = new int[count];
                Volatile.Write(ref b.Remaining, count);
                Volatile.Write(ref b.Run, run);
                int helpers = Math.Min(Workers, count - 1);
                b.Helpers = helpers;
                batches.Hand(b, helpers);
                wakes.Wake(Math.Min(2, helpers));
                Work(b);
                var spin = new SpinWait();
                while (Volatile.Read(ref b.Remaining) != 0) spin.SpinOnce();
                foreach (int seen in b.Seen) if (seen != 1) wrong++;
                batches.Release(b);
            }
            Volatile.Write(ref stop, true);
            wakes.Wake(Workers);
            foreach (var t in threads) Assert.True(t.Join(10000));
            Assert.Equal(0, wrong);
            Assert.True(made < Runs / 2, $"{made} batches made for {Runs} runs");
        }
    }
}

