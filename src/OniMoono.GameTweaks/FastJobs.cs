using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fast-jobs`. The game's JobManager runs a collection of work items on its worker
    /// threads and the calling thread. Each Run wakes every worker (a kernel semaphore released
    /// once per worker, 15 on a 16-thread machine), works through the items, then waits until every
    /// woken worker has run, found no item left and checked in, however few items there were. The
    /// main thread calls Run about 14 times a frame on a late-game colony (fetch updates, mesh
    /// batches, amounts, conveyor arms, conduits); waiting on thread wake-ups is much of the 5.4 ms
    /// a frame spent in it.
    ///
    /// The tweak replaces Run with a scheduler of its own threads (as many as the JobManager has
    /// workers, each with the same fixed thread index the work items use for per-thread data): it
    /// hands a run to as many workers as there are items beyond the caller's first and wakes
    /// them through a count of each worker's own (WorkerWakes); where waking a blocked worker
    /// costs the waker more than 4 µs (under WSL2), it wakes two and each woken worker wakes two
    /// more. After a run the workers spin 20 µs only when the next run on the main
    /// thread usually follows that soon after this call site's runs (RunPlans), else they block
    /// at once. Run returns as soon as every item has completed. Each item still runs exactly
    /// once, on one thread, and all are done before Run returns; which thread runs which item was
    /// never fixed. A single item runs on the caller.
    ///
    /// With ONI_TWEAK_VERIFY=1 every run checks that each item index ran exactly once;
    /// ONI_FAST_JOBS_STATS=1 logs the scheduler's measurements (FastJobsStats), and
    /// ONI_FAST_JOBS_SPIN_US changes the 20 µs (measurements only).
    // The main thread, for the per-site plans and measurements (MainThread).
    [GameMember(GameUse.Postfix, "System.Void Game::OnPrefabInit()")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void JobManager::Run(IWorkItemCollection)", "dd3f5277f6a47c7f linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "355b5baec1f1de62 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Uses, "System.Boolean JobManager::DoNextWorkItem(System.Int32)")]
    [GameMember(GameUse.Uses, "System.Void JobManager::DecrementActiveWorkerThreadCount()")]
    [GameMember(GameUse.Uses, "JobManager/WorkerThread")]
    [GameMember(GameUse.Uses, "System.Void JobManager/WorkerThread::Run()")]
    [GameMember(GameUse.Uses, "System.Void JobManager/WorkerThread::PrintExceptions()")]
    public static class FastJobs
    {
        public const string Name = "fast-jobs";

        static readonly bool verify = Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") == "1";
        static readonly ConditionalWeakTable<JobManager, Scheduler> schedulers = new ConditionalWeakTable<JobManager, Scheduler>();
        static long runs, wrong;

        public static void Install(Harmony harmony)
        {
            MainThread.Install(harmony);
            if (FastJobsStats.Enabled) stats = new FastJobsStats(line => global::Debug.Log(line));
            harmony.Patch(AccessTools.Method(typeof(JobManager), nameof(JobManager.Run)), prefix: new HarmonyMethod(typeof(FastJobs), nameof(Run)) { priority = Priority.Last });
        }

        /// The methods another owner's patch turns the tweak off for: Run, and what it no longer
        /// calls (JobManager's items and worker loop).
        internal static IEnumerable<MethodBase> Guarded()
        {
            yield return AccessTools.Method(typeof(JobManager), nameof(JobManager.Run));
            yield return AccessTools.Method(typeof(JobManager), nameof(JobManager.DoNextWorkItem));
            yield return AccessTools.Method(typeof(JobManager), nameof(JobManager.DecrementActiveWorkerThreadCount));
            var worker = AccessTools.Inner(typeof(JobManager), "WorkerThread");
            yield return AccessTools.Method(worker, "Run");
            yield return AccessTools.Method(worker, "PrintExceptions");
        }

        /// A postfix of JobManager.Run runs after the tweak's prefix all the same.
        internal static ProbeRepairPolicy.GuardedKinds KindsOf(MethodBase method) =>
            method.DeclaringType == typeof(JobManager) && method.Name == nameof(JobManager.Run) ? ProbeRepairPolicy.GuardedKinds.AllButPostfixes : ProbeRepairPolicy.GuardedKinds.All;

        internal static readonly StandAside Aside = new StandAside(Name, 4096, Guarded, KindsOf);

        /// One Run: its items, the next index to take and how many have not finished.
        sealed class Batch : HeldBatch
        {
            public IWorkItemCollection Items;
            public int Count, Next = -1, Remaining;
            public int[] Ran; // verify mode: runs per index
            /// Measurements (FastJobsStats): the variant it ran in and its items' time.
            public int Variant;
            public long ItemTicks;
            /// How long the workers spin after it (RunPlans.SpinAfter).
            public long SpinAfter;
            /// The workers it was handed to; with Chained (signals are costly here) the caller
            /// wakes workers 0 and 1, and each worker j that takes it wakes 2j+2 and 2j+3 below
            /// Helpers.
            public int Helpers;
            public bool Chained;
            /// Set by whichever thread finishes the last item (a batch serves one run at a time
            /// and the next takes it only when nothing holds it, BatchHandOver, so a late signal
            /// from an earlier run cannot end this one).
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        }

        /// The A/B switch's value, for the measurements (FastJobsStats' variants).
        static int Variant => WorkerWakes.Plain ? 1 : 0;

        static double Setting(string name, double fallback)
            => double.TryParse(Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

        static FastJobsStats stats;

        sealed class Scheduler
        {
            readonly WorkerWakes wakes;
            public readonly int Workers;
            readonly BatchHandOver<Batch> batches;
            readonly RunPlans plans = new RunPlans(
                WorkerWakes.Ticks(Setting("ONI_FAST_JOBS_SPIN_US", WorkerWakes.SpinMicroseconds)));

            public Scheduler(int workers)
            {
                Workers = workers;
                wakes = new WorkerWakes(workers);
                batches = new BatchHandOver<Batch>(workers);
                for (int i = 0; i < workers; i++)
                {
                    int index = i + 1; // the caller is index 0, as in JobManager
                    var thread = new Thread(() => Worker(index), 131072) { IsBackground = true, Name = $"KFastWorker{i}", Priority = ThreadPriority.AboveNormal };
                    thread.Start();
                }
            }

            void Worker(int index)
            {
                HostThreadQos.Enter(HostThreadQos.FrameHelper);
                long cpuNs = 0, cycles = 0;
                if (stats != null) FastJobsStats.ThreadCpu(out cpuNs, out cycles);
                long spin = wakes.SpinTicks;
                while (true)
                {
                    wakes.Wait(index - 1, spin);
                    var batch = batches.Take(index - 1);
                    if (stats != null)
                    {
                        long now = System.Diagnostics.Stopwatch.GetTimestamp();
                        int variant = batch?.Variant ?? Variant;
                        long woken = wakes.WokenAt(index - 1);
                        if (batch == null) stats.EmptyWake(variant);
                        else if (woken != 0) stats.Woken(variant, now - woken, wakes.Blocked(index - 1));
                        FastJobsStats.ThreadCpu(out long ns, out long cy);
                        stats.WorkerCpu(variant, ns - cpuNs, cy - cycles);
                        cpuNs = ns;
                        cycles = cy;
                    }
                    if (batch == null) continue;
                    spin = batch.SpinAfter;
                    if (batch.Chained)
                    {
                        int child = 2 * (index - 1) + 2;
                        long stamp = stats != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                        if (child < batch.Helpers) wakes.WakeOne(child, stamp);
                        if (child + 1 < batch.Helpers) wakes.WakeOne(child + 1, stamp);
                    }
                    if (Work(batch, index) == 0 && stats != null) stats.IdleWake(batch.Variant);
                    batches.Release(batch);
                }
            }

            /// Takes items until none are left; the thread that finishes the last one signals.
            /// The items it ran.
            int Work(Batch batch, int threadIndex)
            {
                int i, ran = 0;
                bool timed = stats != null;
                while ((i = Interlocked.Increment(ref batch.Next)) < batch.Count)
                {
                    ran++;
                    long started = timed ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    try
                    {
                        if (batch.Ran != null) Interlocked.Increment(ref batch.Ran[i]);
                        batch.Items.InternalDoWorkItem(i, threadIndex);
                    }
                    // As JobManager: a worker's exception is reported, the caller's propagates.
                    catch (Exception e) when (threadIndex != 0)
                    {
                        JobManager.errorOccured = true;
                        global::Debug.LogError(e);
                    }
                    finally
                    {
                        // Each item's time before its count, so the caller reads them all.
                        if (timed) Interlocked.Add(ref batch.ItemTicks, System.Diagnostics.Stopwatch.GetTimestamp() - started);
                        if (Interlocked.Decrement(ref batch.Remaining) == 0) batch.Done.Set();
                    }
                }
                return ran;
            }

            public void Run(IWorkItemCollection items)
            {
                int count = items.Count;
                if (count <= 0) return;
                int variant = Variant;
                bool main = MainThread.Is;
                bool timed = stats != null && main;
                bool sameFrame = false;
                long start = 0;
                if (timed) start = stats.RunStart(variant, UnityEngine.Time.frameCount, out sameFrame);
                else if (stats != null) stats.OtherThreadRun(variant);
                int helpers = Math.Min(Workers, count - 1);
                RunPlans.Plan plan = null;
                long spinAfter = wakes.SpinTicks;
                if (main && !WorkerWakes.Plain)
                {
                    plan = plans.Begin(items.GetType(), System.Diagnostics.Stopwatch.GetTimestamp());
                    spinAfter = plans.SpinAfter(plan);
                }
                var batch = batches.Spare();
                if (batch == null) batch = new Batch();
                else batch.Done.Reset();
                batch.Items = items;
                batch.Count = count;
                batch.Next = -1;
                batch.Ran = verify ? new int[count] : null;
                batch.Variant = variant;
                batch.ItemTicks = 0;
                batch.SpinAfter = spinAfter;
                batch.Helpers = helpers;
                batch.Chained = helpers > 2 && !WorkerWakes.Plain && wakes.SignalsAreCostly;
                Volatile.Write(ref batch.Remaining, count);
                batches.Hand(batch, helpers);
                // Where signals are costly (15 µs under WSL2 against 1.2 µs on Windows) the
                // caller wakes two workers and they wake the rest (Chained), so the caller's
                // signals don't grow with the workers; where they are cheap, each level of
                // the chain only adds a wake's latency (docs/research/worker-wake.md).
                if (helpers > 0) wakes.Wake(batch.Chained ? Math.Min(2, helpers) : helpers, stats != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0);
                long waited = 0;
                int callerItems = 0;
                try
                {
                    long working = plan != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    callerItems = Work(batch, 0);
                    long worked = plan != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    if (Volatile.Read(ref batch.Remaining) != 0)
                    {
                        // Frame stats: the caller's wait for the workers (GameFrameStats).
                        long waiting = GameFrameStats.OnMain || timed ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                        batch.Done.Wait();
                        if (waiting != 0)
                        {
                            GameFrameStats.AddJobWait(waiting);
                            waited = System.Diagnostics.Stopwatch.GetTimestamp() - waiting;
                        }
                    }
                    if (plan != null) plans.End(plan, System.Diagnostics.Stopwatch.GetTimestamp(), callerItems, worked - working);
                    if (timed) stats.RunEnd(variant, items.GetType(), count, helpers, start, waited, Volatile.Read(ref batch.ItemTicks), callerItems, sameFrame);
                    if (batch.Ran == null) return;
                    runs++;
                    for (int k = 0; k < count; k++)
                        if (batch.Ran[k] != 1) { global::Debug.Log($"{Name}: item {k} of a {items.GetType().Name} ran {batch.Ran[k]} times ({++wrong})"); break; }
                    if (runs % 20000 == 0) global::Debug.Log($"{Name}: {runs} runs checked, {wrong} wrong");
                }
                finally
                {
                    batches.Release(batch);
                }
            }
        }

        /// JobManager.Run(work_items).
        static bool Run(JobManager __instance, IWorkItemCollection work_items)
        {
            var threads = __instance.threads;
            // Single-threaded managers (one core) run as the game does.
            if (threads == null || threads.Count == 0 || Aside.On) return true;
            schedulers.GetValue(__instance, m => new Scheduler(m.threads.Count)).Run(work_items);
            return false;
        }
    }
}
