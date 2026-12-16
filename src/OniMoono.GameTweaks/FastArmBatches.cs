using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using OniMoono.Tweaks;
using Entry = UpdateBucketWithUpdater<ISim1000ms>.Entry;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fast-arm-batches`. Once a game second the game updates every auto-sweeper
    /// (SolidTransferArm.BatchUpdate): a job on its worker threads runs each working sweeper's
    /// AsyncUpdate (which cells it reaches, and which items in reach it may take: a walk of the
    /// items in its 9×9 area), then the main thread runs each one's chore search in the list's
    /// order. The job hands the sweepers out 8 at a time (SolidTransferArmBatchUpdater,
    /// kBatchSize). A sweeper beside a big pile costs far more than one beside an empty rail, so
    /// one batch of 8 can take most of the run while the other threads wait: on a pile-heavy
    /// colony with 324 sweepers, about 28 ms of work on 16 threads took about 10 ms (Linux), every
    /// game second, while the main thread waited.
    ///
    /// The tweak hands them out one at a time. Each sweeper's AsyncUpdate is the same call on
    /// the same sweeper, before the same main-thread pass, and reads nothing another sweeper's
    /// update writes: it writes its own reach and item list, and the shared reach counts
    /// (MinionGroupProber.Occupy and Vacate) only by interlocked adds, as the game's threads
    /// already do in any order. Only which thread runs which sweeper changes, as it already
    /// does from run to run.
    ///
    /// With ONI_TWEAK_VERIFY=1 each run also checks that every sweeper of the list was handed out
    /// exactly once; the counts are logged every 64 runs. Off for the session while another
    /// Harmony owner patches the batch updater's Reset or RunItem (checked at the first run and
    /// every 64).
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void SolidTransferArm/SolidTransferArmBatchUpdater::Reset(System.Collections.Generic.List`1<UpdateBucketWithUpdater`1/Entry<ISim1000ms>>)", "25079318f8f78ef8 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "fc5c169fe9973d6a linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void SolidTransferArm/SolidTransferArmBatchUpdater::RunItem(System.Int32,System.Collections.Generic.List`1<UpdateBucketWithUpdater`1/Entry<ISim1000ms>>&,System.Int32)", "6d19c8fe8300d8e5 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "aee6dd2a04479404 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "System.Void SolidTransferArm/SolidTransferArmBatchUpdater::Reset(System.Collections.Generic.List`1<UpdateBucketWithUpdater`1/Entry<ISim1000ms>>)", "25079318f8f78ef8 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "fc5c169fe9973d6a linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "System.Void SolidTransferArm/SolidTransferArmBatchUpdater::RunItem(System.Int32,System.Collections.Generic.List`1<UpdateBucketWithUpdater`1/Entry<ISim1000ms>>&,System.Int32)", "6d19c8fe8300d8e5 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "aee6dd2a04479404 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Uses, "System.Int32 WorkItemCollection`1::count")]
    [GameMember(GameUse.Uses, "!0 WorkItemCollection`1::sharedData")]
    [GameMember(GameUse.Uses, "Operational SolidTransferArm::operational")]
    [GameMember(GameUse.Uses, "System.Boolean SolidTransferArm::AsyncUpdate()")]
    public static class FastArmBatches
    {
        public const string Name = "fast-arm-batches";

        static readonly bool verify = Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") == "1";

        /// Test infrastructure (PerfProbe's `ab.txt`): true hands them out 8 at a time, as the game.
        public static bool Bypass = Environment.GetEnvironmentVariable("ONI_ARM_BATCHES_BYPASS") == "1";

        /// Counts since the start: runs, sweepers handed out, and (verify) sweepers handed out
        /// other than once in a run.
        public static long Runs, Arms, Wrong;
        static bool off;
        /// The run in progress was set up by the tweak (Reset), so its RunItem takes one sweeper.
        static bool single;
        static int[] handedOut = new int[0];

        static Type Updater() => AccessTools.Inner(typeof(SolidTransferArm), "SolidTransferArmBatchUpdater");

        [NameLookupReviewed("SolidTransferArmBatchUpdater.Reset and RunItem, declared")]
        static MethodBase ResetMethod() => AccessTools.Method(Updater(), "Reset");

        [NameLookupReviewed("SolidTransferArmBatchUpdater.Reset and RunItem, declared")]
        static MethodBase RunItemMethod() => AccessTools.Method(Updater(), "RunItem");

        public static void Install(Harmony harmony)
        {
            harmony.Patch(ResetMethod(), prefix: new HarmonyMethod(typeof(FastArmBatches), nameof(Reset)) { priority = Priority.Last });
            harmony.Patch(RunItemMethod(), prefix: new HarmonyMethod(typeof(FastArmBatches), nameof(RunItem)) { priority = Priority.Last });
        }

        /// The methods another owner's patch makes this tweak stand down (ModOverlaps).
        internal static MethodBase[] Guarded() => new[] { ResetMethod(), RunItemMethod() };

        static bool Foreign()
        {
            if (ForeignPatches.Find(Guarded()) is not { } why) return false;
            global::Debug.Log($"{Name}: off ({why})");
            return true;
        }

        /// SolidTransferArmBatchUpdater.Reset: one work item a sweeper. Also called with the empty
        /// list at the end of a run (Finish).
        [MirrorsGame("System.Void SolidTransferArm/SolidTransferArmBatchUpdater::Reset(System.Collections.Generic.List`1<UpdateBucketWithUpdater`1/Entry<ISim1000ms>>)")]
        static bool Reset(WorkItemCollection<List<Entry>> __instance, List<Entry> entries, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            if (verify && single) Check(__instance.sharedData);
            single = false;
            if (off || Bypass || entries.Count == 0) return true;
            if ((Runs++ & 63) == 0)
            {
                if (off = Foreign()) return true;
                if (verify && Runs > 1) global::Debug.Log($"{Name}: {Runs - 1} runs, {Arms} sweepers, {Wrong} wrong");
            }
            __instance.sharedData = entries;
            __instance.count = entries.Count;
            Arms += entries.Count;
            single = true;
            if (verify)
            {
                if (handedOut.Length < entries.Count) handedOut = new int[entries.Count * 2];
                Array.Clear(handedOut, 0, entries.Count);
            }
            return false;
        }

        /// SolidTransferArmBatchUpdater.RunItem for one sweeper: the game's loop body.
        [MirrorsGame("System.Void SolidTransferArm/SolidTransferArmBatchUpdater::RunItem(System.Int32,System.Collections.Generic.List`1<UpdateBucketWithUpdater`1/Entry<ISim1000ms>>&,System.Int32)")]
        static bool RunItem(int item, ref List<Entry> shared_data, bool __runOriginal)
        {
            if (!__runOriginal || !single) return __runOriginal;
            if (item < shared_data.Count)
            {
                if (verify) Interlocked.Increment(ref handedOut[item]);
                SolidTransferArm solidTransferArm = (SolidTransferArm)shared_data[item].data;
                if (solidTransferArm.operational.IsOperational) solidTransferArm.AsyncUpdate();
            }
            return false;
        }

        static void Check(List<Entry> entries)
        {
            if (entries == null) return;
            for (int i = 0; i < entries.Count && i < handedOut.Length; i++)
                if (handedOut[i] != 1)
                {
                    Wrong++;
                    global::Debug.Log($"{Name}: sweeper {i} of {entries.Count} was handed out {handedOut[i]} times ({Wrong})");
                }
        }
    }
}
