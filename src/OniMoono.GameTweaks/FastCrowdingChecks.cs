using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using OniMoono.Tweaks;
using Linq = System.Linq.Expressions;
using Occupancy = OvercrowdingMonitor.Occupancy;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fast-crowding-checks`. Each critter's OvercrowdingMonitor counts the critters
    /// and eggs of its cavity (the open area or room it is in) with Occupancy.Analyze: a walk of
    /// the cavity's whole list of creatures and eggs, made whenever a critter has joined or left
    /// it since the last count. When a tile, ladder or building changes a cavity, the room prober
    /// (RoomProber.RefreshRooms) replaces the cavity with a new one and tells every critter that
    /// was in it, one after another; each joins the new cavity and counts it again. The n-th
    /// critter counts n critters, so a herd of N costs N²/2 steps: 0.6–0.65 s of one frame for
    /// 5,000 Hatches in one cavity on a late-game colony (#202). Pipes, wires and rails don't
    /// touch cavities and cost nothing.
    ///
    /// The tweak keeps, for each occupancy, what its last count read and gave: the two lists, how
    /// long they were and their List versions, and the counts. When the lists have since only
    /// grown by Add (each Add moves a list's version by one, any other change by more than it
    /// lengthens the list), the counts are unchanged and no KPrefabID has been destroyed since
    /// (KPrefabID.OnCleanUp, which runs before an object compares equal to null), the count is
    /// carried on over the added entries only. That is the game's walk, in its order: the counts
    /// by prefab come out with the same values in the same order, and Generation moves by one.
    /// Any other count is the game's.
    ///
    /// With ONI_TWEAK_VERIFY=1 every carried count is compared with the game's walk over copies
    /// of the lists, and the counts are logged every 4,096 carried counts. While another Harmony
    /// owner patches Analyze (checked at the first count and every 4,096), the game's method runs.
    [GameMember(GameUse.Prefix | GameUse.Postfix | GameUse.Replaces, "System.Void OvercrowdingMonitor/Occupancy::Analyze(System.Collections.Generic.List`1<KPrefabID>,System.Collections.Generic.List`1<KPrefabID>,System.Boolean)", "f2f4ea88cfa59825 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "391690c2dd011715 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "System.Void OvercrowdingMonitor/Occupancy::Analyze(System.Collections.Generic.List`1<KPrefabID>,System.Collections.Generic.List`1<KPrefabID>,System.Boolean)", "f2f4ea88cfa59825 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "391690c2dd011715 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Postfix, "System.Void KPrefabID::OnCleanUp()")]
    [GameMember(GameUse.Uses, "System.Boolean OvercrowdingMonitor::FetchIsFish(KPrefabID)")]
    [GameMember(GameUse.Uses, "System.Boolean OvercrowdingMonitor::FetchIsFishEgg(KPrefabID)")]
    [GameMember(GameUse.Uses, "System.Int32 OvercrowdingMonitor::FetchCreaturePersonalSpace(KPrefabID)")]
    [GameMember(GameUse.Uses, "System.Int32 OvercrowdingMonitor::FetchEggPersonalSpace(KPrefabID)")]
    public static class FastCrowdingChecks
    {
        public const string Name = "fast-crowding-checks";

        static readonly bool verify = Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") == "1";

        /// Test infrastructure (PerfProbe's `ab.txt`): true runs the game's count every time.
        public static bool Bypass = Environment.GetEnvironmentVariable("ONI_CROWDING_CHECKS_BYPASS") == "1";

        /// Counts since the start: counts carried on, entries they walked, and (verify) carried
        /// counts that differed from the game's walk.
        public static long Carried, Walked, Wrong;
        static long calls;
        static bool off;
        static MethodBase target;

        /// Bumped by every KPrefabID cleaned up: a list entry may then compare equal to null.
        static long destroyed;

        /// What an occupancy's last count read and gave.
        sealed class Memo
        {
            public List<KPrefabID> Creatures, Eggs;
            public bool ExcludeFish;
            public int CreatureCount, CreatureVersion, EggCount, EggVersion, CountsVersion;
            public int Generation, Occupied, Hatched;
            public long Destroyed;
            public bool Valid;
        }

        static readonly ConditionalWeakTable<Occupancy, Memo> memos = new ConditionalWeakTable<Occupancy, Memo>();
        static readonly ConditionalWeakTable<Occupancy, Memo>.CreateValueCallback newMemo = _ => new Memo();
        static readonly Func<List<KPrefabID>, int> listVersion = CompileVersion<List<KPrefabID>>();
        static readonly Func<Dictionary<Tag, int>, int> countsVersion = CompileVersion<Dictionary<Tag, int>>();

        public static void Install(Harmony harmony)
        {
            target = Guarded();
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(Analyze)) { priority = Priority.Last },
                postfix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(Analyzed)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(typeof(KPrefabID), "OnCleanUp"), postfix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(CleanedUp)));
        }

        /// The method another owner's patch makes this tweak stand down (ModOverlaps).
        internal static MethodBase Guarded() =>
            AccessTools.Method(typeof(Occupancy), nameof(Occupancy.Analyze), new[] { typeof(List<KPrefabID>), typeof(List<KPrefabID>), typeof(bool) });

        /// The private `_version` of a BCL collection, which every change to it moves.
        static Func<T, int> CompileVersion<T>()
        {
            var o = Linq.Expression.Parameter(typeof(T));
            var field = AccessTools.Field(typeof(T), "_version") ?? throw new MissingFieldException(typeof(T).Name + "._version");
            return Linq.Expression.Lambda<Func<T, int>>(Linq.Expression.Field(o, field), o).Compile();
        }

        static bool Foreign()
        {
            if (ForeignPatches.Find(target) is not { } why) return false;
            global::Debug.Log($"{Name}: off ({why})");
            return true;
        }

        static void CleanedUp() => destroyed++;

        /// Occupancy.Analyze, carried on over the entries added since its last count when that
        /// gives the game's answer. `__state`: the game's count (or this one) ran for this call,
        /// so the postfix may keep what it gave.
        static bool Analyze(Occupancy __instance, List<KPrefabID> creatures, List<KPrefabID> eggs, bool excludeFish, bool __runOriginal, out bool __state)
        {
            __state = false;
            if (!__runOriginal || off) return __runOriginal;
            if ((calls++ & 0xFFF) == 0 && (off = Foreign())) return true;
            __state = true;
            if (Bypass || creatures == null || eggs == null) return true;
            var memo = memos.GetValue(__instance, newMemo);
            if (!memo.Valid || !ReferenceEquals(memo.Creatures, creatures) || !ReferenceEquals(memo.Eggs, eggs) || memo.ExcludeFish != excludeFish
                || memo.Destroyed != destroyed || memo.Generation != __instance.Generation || memo.Occupied != __instance.OccupiedCellCount
                || memo.Hatched != __instance.HatchedEggOccupiedCellCount || __instance.CritterCounts == null || memo.CountsVersion != countsVersion(__instance.CritterCounts))
                return true;
            int creatureCount = creatures.Count, eggCount = eggs.Count;
            if (creatureCount < memo.CreatureCount || listVersion(creatures) - memo.CreatureVersion != creatureCount - memo.CreatureCount
                || eggCount < memo.EggCount || listVersion(eggs) - memo.EggVersion != eggCount - memo.EggCount)
                return true;
            // The game drops destroyed entries first: an added one that is sends it the game's way.
            for (int i = memo.CreatureCount; i < creatureCount; i++)
                if (creatures[i].IsNullOrDestroyed()) return true;
            for (int i = memo.EggCount; i < eggCount; i++)
                if (eggs[i].IsNullOrDestroyed()) return true;
            Snapshot expected = verify ? Walk(new List<KPrefabID>(creatures), new List<KPrefabID>(eggs), excludeFish) : null;
            int occupied = __instance.OccupiedCellCount, hatched = __instance.HatchedEggOccupiedCellCount;
            var counts = __instance.CritterCounts;
            Carry(counts, creatures, memo.CreatureCount, eggs, memo.EggCount, excludeFish, ref occupied, ref hatched);
            __instance.OccupiedCellCount = occupied;
            __instance.HatchedEggOccupiedCellCount = hatched;
            __instance.Generation++;
            __instance.dirty = false;
            Walked += creatureCount - memo.CreatureCount + eggCount - memo.EggCount;
            if (verify && !expected.Matches(counts, occupied, hatched)) global::Debug.Log($"{Name}: a carried count differs from Occupancy.Analyze's ({++Wrong})");
            if ((Carried++ & 0xFFF) == 0 && verify) global::Debug.Log($"{Name}: {Carried} counts carried on, {Walked} entries walked, {Wrong} wrong");
            return false;
        }

        /// Keeps what the count gave, for the next one to carry on from.
        static void Analyzed(Occupancy __instance, List<KPrefabID> creatures, List<KPrefabID> eggs, bool excludeFish, bool __state)
        {
            if (!__state || creatures == null || eggs == null) return;
            var memo = memos.GetValue(__instance, newMemo);
            var counts = __instance.CritterCounts;
            // A count that left the occupancy dirty or without its counts is not one to carry on.
            memo.Valid = counts != null && !__instance.dirty;
            if (!memo.Valid) return;
            memo.Creatures = creatures;
            memo.Eggs = eggs;
            memo.ExcludeFish = excludeFish;
            memo.CreatureCount = creatures.Count;
            memo.CreatureVersion = listVersion(creatures);
            memo.EggCount = eggs.Count;
            memo.EggVersion = listVersion(eggs);
            memo.CountsVersion = countsVersion(counts);
            memo.Generation = __instance.Generation;
            memo.Occupied = __instance.OccupiedCellCount;
            memo.Hatched = __instance.HatchedEggOccupiedCellCount;
            memo.Destroyed = destroyed;
        }

        /// The game's loops of Occupancy.Analyze over the entries from `fromCreature` and
        /// `fromEgg` on, added onto the counts so far.
        [MirrorsGame("System.Void OvercrowdingMonitor/Occupancy::Analyze(System.Collections.Generic.List`1<KPrefabID>,System.Collections.Generic.List`1<KPrefabID>,System.Boolean)")]
        static void Carry(Dictionary<Tag, int> counts, List<KPrefabID> creatures, int fromCreature, List<KPrefabID> eggs, int fromEgg, bool excludeFish, ref int occupied, ref int hatched)
        {
            for (int i = fromCreature; i < creatures.Count; i++)
            {
                var kPrefabID = creatures[i];
                if (excludeFish && OvercrowdingMonitor.FetchIsFish(kPrefabID)) continue;
                occupied += OvercrowdingMonitor.FetchCreaturePersonalSpace(kPrefabID);
                if (counts.TryGetValue(kPrefabID.PrefabTag, out int value)) counts[kPrefabID.PrefabTag] = value + 1;
                else counts[kPrefabID.PrefabTag] = 1;
            }
            for (int i = fromEgg; i < eggs.Count; i++)
            {
                var kPrefabID = eggs[i];
                if (!excludeFish || !OvercrowdingMonitor.FetchIsFishEgg(kPrefabID)) hatched += OvercrowdingMonitor.FetchEggPersonalSpace(kPrefabID);
            }
        }

        /// Verify mode: the game's whole count, on copies of the lists.
        sealed class Snapshot
        {
            public readonly List<KeyValuePair<Tag, int>> Counts = new List<KeyValuePair<Tag, int>>();
            public int Occupied, Hatched;

            public bool Matches(Dictionary<Tag, int> counts, int occupied, int hatched)
            {
                if (occupied != Occupied || hatched != Hatched || counts.Count != Counts.Count) return false;
                int i = 0;
                foreach (var pair in counts)
                {
                    if (pair.Key != Counts[i].Key || pair.Value != Counts[i].Value) return false;
                    i++;
                }
                return true;
            }
        }

        static Snapshot Walk(List<KPrefabID> creatures, List<KPrefabID> eggs, bool excludeFish)
        {
            creatures.RemoveAll(Util.IsNullOrDestroyedPredicate);
            eggs.RemoveAll(Util.IsNullOrDestroyedPredicate);
            var counts = new Dictionary<Tag, int>();
            int occupied = 0, hatched = 0;
            Carry(counts, creatures, 0, eggs, 0, excludeFish, ref occupied, ref hatched);
            var snapshot = new Snapshot { Occupied = occupied, Hatched = hatched };
            foreach (var pair in counts) snapshot.Counts.Add(pair);
            return snapshot;
        }
    }
}
