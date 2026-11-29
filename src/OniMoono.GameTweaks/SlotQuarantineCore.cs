using System.Collections.Generic;

namespace OniMoono.GameTweaks
{
    /// Freed handle slots held back from reuse until a sweep has passed (partitioner-slot-quarantine),
    /// without game types (unit-tested). The game hands a freed slot out again at once
    /// (HandleVector keeps its free slots on a stack), and the slot's version is a byte; the
    /// slots held here go back on that stack once a completed sweep, started after they were
    /// freed, has dropped every stale copy of their handles. So a slot's version moves by one a
    /// sweep at most, and a copy left in a list can never match the slot's next owner.
    public sealed class SlotQuarantine<H>
    {
        /// The slots held: when this many are held before a sweep (a load, which frees hundreds
        /// of thousands of entries before its first sweep; a paused game whose player deletes a
        /// lot), they all go back at once rather than grow the slot table further. Each of them
        /// was freed once since it was last handed out, so a slot's version still moves by one
        /// for every `Cap` frees at most: a wrap would take 256 times as many before a sweep.
        public const int DefaultCap = 16384;

        readonly List<H> held = new();
        // How many of `held` were freed before the running sweep started (-1: none running).
        int beforeSweep = -1;

        public SlotQuarantine(int cap = DefaultCap) => Cap = cap;

        public int Cap { get; }
        public int Count => held.Count;
        /// The most slots held at once, the slots let go by sweeps, and those let go early (`Cap`).
        public int Peak { get; private set; }
        public long Released { get; private set; }
        public long Spilled { get; private set; }

        /// A slot just freed (its version already moved on): held instead of reused.
        public void Hold(H slot, Stack<H> free)
        {
            if (held.Count >= Cap)
            {
                Spilled += held.Count;
                PushAll(free, held.Count);
            }
            held.Add(slot);
            if (held.Count > Peak) Peak = held.Count;
        }

        /// A sweep starts: what is held now goes back once it completes.
        public void SweepStarting() => beforeSweep = held.Count;

        /// A sweep that started with SweepStarting completed: the slots freed before it go back
        /// on the free stack in the order they were freed (the last on top, as the game would
        /// have pushed them); those freed during it wait for the next. How many went back.
        public int SweepDone(Stack<H> free)
        {
            int n = beforeSweep < 0 ? 0 : System.Math.Min(beforeSweep, held.Count);
            beforeSweep = -1;
            PushAll(free, n);
            Released += n;
            return n;
        }

        /// A sweep did not run after all (the method was skipped): nothing goes back.
        public void SweepSkipped() => beforeSweep = -1;

        /// The slot table was cleared or replaced (a colony unloaded): nothing held refers to it.
        public void Clear()
        {
            held.Clear();
            beforeSweep = -1;
        }

        void PushAll(Stack<H> free, int n)
        {
            for (int i = 0; i < n; i++) free.Push(held[i]);
            held.RemoveRange(0, n);
            if (beforeSweep > 0) beforeSweep = System.Math.Max(0, beforeSweep - n);
        }
    }
}
