using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine.Pool;
using Linq = System.Linq.Expressions;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fast-closest-items`. A Bionic Duplicant's brain update runs its closest-item
    /// sensors (ClosestPickupableSensor<T>: power banks always, oxygen canisters and gear oil when
    /// it needs them). Each scans every item of its kind on the Duplicant's worlds
    /// (FindClosestPickupable): whether the Duplicant may take it (IsFetchablePickup_Exclude),
    /// then its path cost (the cheapest of its work offsets), keeping the first item of the
    /// lowest cost in the list's order; when none is allowed, it scans again without the
    /// Duplicant's forbidden items. A late-game colony with 2,300 power banks in 7 piles reads
    /// every bank's item, tags, element, storage and offsets each time, about 0.8 ms a frame on
    /// Linux with 12 Bionic Duplicants, about as much as the whole fetch update.
    ///
    /// An item's work offsets, while its tracker is an OffsetTableTracker whose cell is the
    /// item's and whose offsets are current (GetOffsets would return them unchanged: no side
    /// effect), were made by OffsetTableTracker.UpdateOffsets(cell, table): a subset of the first
    /// offsets of the table's rows. So its path cost is never below the lowest cost over all
    /// those first offsets from its cell (the cell's bound, found once a scan per cell and
    /// table), and is -1 when all of those are -1. The tweak groups the list's items by cell and
    /// table and checks the groups from the lowest bound, each in the list's order, with the
    /// game's calls; it stops at a group whose bound is above the best cost found (or equal, past
    /// the best's place in the list), as none of the rest can beat it. The checks it skips only
    /// read. Items the bound does not cover are all checked, first and in the list's order, as
    /// the game checks them. The same item (the first of the lowest cost) and cost come out.
    ///
    /// With ONI_TWEAK_VERIFY=1 each scan also runs the game's loop first and uses its answer,
    /// and the two are compared; the counts are logged every 1,024 scans. Off for the session
    /// while another Harmony owner patches the scan or the calls it skips (checked at the first
    /// scan and every 1,024).
    [GameMember(GameUse.Prefix | GameUse.Replaces, "Pickupable ClosestPickupableSensor`1::FindClosestPickupable(Storage,System.Collections.Generic.HashSet`1<Tag>,System.Int32&,Tag,Tag[])", "589fbb719daf7c25 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "fda9e1fe014275e9 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "Pickupable ClosestPickupableSensor`1::FindClosestPickupable(Storage,System.Collections.Generic.HashSet`1<Tag>,System.Int32&,Tag,Tag[])", "589fbb719daf7c25 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "fda9e1fe014275e9 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Uses, "Navigator ClosestPickupableSensor`1::navigator")]
    [GameMember(GameUse.Postfix, "System.Void Game::OnPrefabInit()")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.List`1<CellOffset> OffsetTracker::offsets")]
    [GameMember(GameUse.Uses, "System.Boolean OffsetTracker::offsetsValid")]
    [GameMember(GameUse.Uses, "System.Int32 OffsetTracker::previousCell")]
    [GameMember(GameUse.Uses, "CellOffset[][] OffsetTableTracker::table")]
    [GameMember(GameUse.Uses, "OffsetTracker Workable::offsetTracker")]
    [GameMember(GameUse.Uses, "System.Int32 Navigator::GetNavigationCost(System.Int32)")]
    [GameMember(GameUse.Uses, "System.Int32 Navigator::GetNavigationCost(System.Int32,System.Collections.Generic.IReadOnlyList`1<CellOffset>)")]
    [GameMember(GameUse.Uses, "System.Int32 Workable::GetNavigationCost(Navigator,System.Int32)")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.IReadOnlyList`1<CellOffset> Workable::GetOffsets(System.Int32)")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.IReadOnlyList`1<CellOffset> OffsetTracker::GetOffsets(System.Int32)")]
    [GameMember(GameUse.Uses, "System.Boolean FetchManager::IsFetchablePickup_Exclude(KPrefabID,Storage,System.Single,System.Collections.Generic.HashSet`1<Tag>,Tag[],Storage)")]
    [GameMember(GameUse.Uses, "System.Void WorldInventory::GetPickupablesFromRelatedWorlds(Tag,System.Collections.Generic.List`1<Pickupable>&)")]
    public static class FastClosestItems
    {
        public const string Name = "fast-closest-items";

        static readonly bool verify = Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") == "1";

        /// Test infrastructure (PerfProbe's `ab.txt`): true runs the game's scan.
        public static bool Bypass = Environment.GetEnvironmentVariable("ONI_CLOSEST_ITEMS_BYPASS") == "1";

        /// Counts since the start: scans, items in them, items skipped by their cell's bound, and
        /// (verify) scans whose answer differed from the game's loop.
        public static long Scans, Items, Skipped, Uncovered, Groups, Differed;
        static bool off;
        static MethodBase target;

        /// The navigator field of each closed ClosestPickupableSensor<T> met (the instances share
        /// the patched code; their T is any component type).
        static readonly Dictionary<Type, Func<object, Navigator>> navigators = new Dictionary<Type, Func<object, Navigator>>();
        /// Each offset table's distinct first offsets, in row order.
        static readonly Dictionary<CellOffset[][], CellOffset[]> firsts = new Dictionary<CellOffset[][], CellOffset[]>();

        public static void Install(Harmony harmony)
        {
            target = Target();
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(FastClosestItems), nameof(FindClosest)) { priority = Priority.Last });
            MainThread.Install(harmony);
        }

        /// The patched method. The instantiations over reference types share its code (ARCHITECTURE
        /// D18), so a patch of this one runs for every sensor; a second instantiation's patch would
        /// replace it.
        static MethodBase Target() => AccessTools.Method(typeof(ClosestPickupableSensor<Pickupable>), "FindClosestPickupable");

        /// The methods another owner's patch makes this tweak stand down (ModOverlaps): the scan
        /// (each instantiation the game makes) and what it calls for an item.
        internal static MethodBase[] Guarded() => new MethodBase[]
        {
            Target(),
            AccessTools.Method(typeof(ClosestPickupableSensor<Electrobank>), "FindClosestPickupable"),
            AccessTools.Method(typeof(FetchManager), nameof(FetchManager.IsFetchablePickup_Exclude),
                new[] { typeof(KPrefabID), typeof(Storage), typeof(float), typeof(HashSet<Tag>), typeof(Tag[]), typeof(Storage) }),
            AccessTools.Method(typeof(Workable), nameof(Workable.GetNavigationCost), new[] { typeof(Navigator), typeof(int) }),
            AccessTools.Method(typeof(Workable), nameof(Workable.GetOffsets), new[] { typeof(int) }),
            AccessTools.Method(typeof(OffsetTracker), nameof(OffsetTracker.GetOffsets), new[] { typeof(int) }),
            AccessTools.Method(typeof(Navigator), nameof(Navigator.GetNavigationCost), new[] { typeof(int), typeof(IReadOnlyList<CellOffset>) }),
            AccessTools.Method(typeof(Navigator), nameof(Navigator.GetNavigationCost), new[] { typeof(int) }),
        };

        static bool Foreign()
        {
            if (ForeignPatches.Find(Guarded()) is not { } why) return false;
            global::Debug.Log($"{Name}: off ({why})");
            return true;
        }

        [NameLookupReviewed("ClosestPickupableSensor<T>.navigator, declared, on each closed type met")]
        static Navigator NavigatorOf(object sensor)
        {
            var type = sensor.GetType();
            if (!navigators.TryGetValue(type, out var get))
            {
                var closed = type;
                while (closed != null && !(closed.IsGenericType && closed.GetGenericTypeDefinition() == typeof(ClosestPickupableSensor<>))) closed = closed.BaseType;
                var o = Linq.Expression.Parameter(typeof(object));
                var field = AccessTools.Field(closed, "navigator") ?? throw new MissingFieldException("ClosestPickupableSensor<T>.navigator");
                get = Linq.Expression.Lambda<Func<object, Navigator>>(Linq.Expression.Field(Linq.Expression.Convert(o, closed), field), o).Compile();
                navigators[type] = get;
            }
            return get(sensor);
        }

        /// ClosestPickupableSensor<T>.FindClosestPickupable, skipping the items that cannot win.
        [MirrorsGame("Pickupable ClosestPickupableSensor`1::FindClosestPickupable(Storage,System.Collections.Generic.HashSet`1<Tag>,System.Int32&,Tag,Tag[])")]
        static bool FindClosest(Sensor __instance, Storage destination, HashSet<Tag> exclude_tags, ref int cost, Tag categoryTag, Tag[] otherRequiredTags,
            ref Pickupable __result, bool __runOriginal)
        {
            if (!__runOriginal || off || Bypass || !MainThread.Is) return __runOriginal;
            if ((Scans++ & 0x3FF) == 0)
            {
                if (off = Foreign()) return true;
                if (verify && Scans > 1) Report();
            }
            var navigator = NavigatorOf(__instance);
            WorldContainer world = __instance.gameObject.GetMyWorld();
            List<Pickupable> list = CollectionPool<List<Pickupable>, Pickupable>.Get();
            world.worldInventory.GetPickupablesFromRelatedWorlds(categoryTag, ref list);
            if (list == null || list.Count == 0)
            {
                cost = int.MaxValue;
                CollectionPool<List<Pickupable>, Pickupable>.Release(list);
                __result = null;
                return false;
            }
            if (otherRequiredTags == null) otherRequiredTags = new Tag[1] { categoryTag };
            Items += list.Count;
            if (verify)
            {
                // The game's loop first, as the game runs it; its answer is the one used.
                var game = GameLoop(list, navigator, destination, exclude_tags, otherRequiredTags, out int gameCost);
                var fast = Loop(list, navigator, destination, exclude_tags, otherRequiredTags, out int fastCost);
                if (!ReferenceEquals(game, fast) || gameCost != fastCost)
                {
                    Differed++;
                    global::Debug.Log($"{Name}: the scan for {categoryTag} differs from the game's: {Describe(fast)} at {fastCost}, the game {Describe(game)} at {gameCost} ({Differed})");
                }
                cost = gameCost;
                __result = game;
            }
            else
                __result = Loop(list, navigator, destination, exclude_tags, otherRequiredTags, out cost);
            CollectionPool<List<Pickupable>, Pickupable>.Release(list);
            return false;
        }

        static string Describe(Pickupable p) => p == null ? "none" : $"{p.name} in cell {p.cachedCell}";

        /// The game's loop, as written.
        [MirrorsGame("Pickupable ClosestPickupableSensor`1::FindClosestPickupable(Storage,System.Collections.Generic.HashSet`1<Tag>,System.Int32&,Tag,Tag[])")]
        static Pickupable GameLoop(List<Pickupable> list, Navigator navigator, Storage destination, HashSet<Tag> exclude_tags, Tag[] otherRequiredTags, out int cost)
        {
            Pickupable best = null;
            int num = int.MaxValue;
            foreach (Pickupable item in list)
            {
                if (FetchManager.IsFetchablePickup_Exclude(item.KPrefabID, item.storage, item.UnreservedFetchAmount, exclude_tags, otherRequiredTags, destination))
                {
                    int navigationCost = item.GetNavigationCost(navigator, item.cachedCell);
                    if (navigationCost != -1 && navigationCost < num)
                    {
                        best = item;
                        num = navigationCost;
                    }
                }
            }
            cost = num;
            return best;
        }

        /// Items whose offsets the bound covers, by cell and table: each group's items' indexes in
        /// the list, ascending. Reused from scan to scan.
        sealed class Group
        {
            public int Cell, Bound;
            public CellOffset[][] Table;
            public readonly List<int> Items = new List<int>();
        }

        static readonly Dictionary<(int, CellOffset[][]), Group> groupOf = new Dictionary<(int, CellOffset[][]), Group>();
        static readonly List<Group> groups = new List<Group>(), spare = new List<Group>();
        static readonly List<int> others = new List<int>();
        static readonly Comparison<Group> byBound = (a, b) => a.Bound.CompareTo(b.Bound);

        /// The game's answer: the lowest cost of an item that passes IsFetchablePickup_Exclude,
        /// the first in the list among equals (its `<`). Items are checked group by group from the
        /// lowest bound, and a group whose bound is above the best cost so far is not checked: its
        /// items cost at least that. Items the bound does not cover (another tracker, offsets not
        /// current, another Workable type) are all checked first, in the list's order, with the
        /// game's calls: only they can change anything (GetOffsets brings their offsets up to
        /// date), and the game makes those calls for each of them.
        [MirrorsGame("Pickupable ClosestPickupableSensor`1::FindClosestPickupable(Storage,System.Collections.Generic.HashSet`1<Tag>,System.Int32&,Tag,Tag[])")]
        static Pickupable Loop(List<Pickupable> list, Navigator navigator, Storage destination, HashSet<Tag> exclude_tags, Tag[] otherRequiredTags, out int cost)
        {
            foreach (var g in groups) { g.Items.Clear(); spare.Add(g); }
            groups.Clear();
            groupOf.Clear();
            others.Clear();
            Group last = null;
            for (int i = 0; i < list.Count; i++)
            {
                Pickupable item = list[i];
                int cell = item.cachedCell;
                if (item.offsetTracker is OffsetTableTracker tracker && tracker.GetType() == typeof(OffsetTableTracker)
                    && tracker.offsetsValid && tracker.previousCell == cell && tracker.table != null && item.GetType() == typeof(Pickupable))
                {
                    var table = tracker.table;
                    if (last == null || last.Cell != cell || !ReferenceEquals(last.Table, table))
                    {
                        if (!groupOf.TryGetValue((cell, table), out last))
                        {
                            if (spare.Count > 0) { last = spare[spare.Count - 1]; spare.RemoveAt(spare.Count - 1); }
                            else last = new Group();
                            last.Cell = cell;
                            last.Table = table;
                            last.Bound = Bound(navigator, cell, table);
                            groupOf[(cell, table)] = last;
                            groups.Add(last);
                        }
                    }
                    last.Items.Add(i);
                }
                else others.Add(i);
            }
            Pickupable best = null;
            int num = int.MaxValue, bestIndex = int.MaxValue;
            for (int k = 0; k < others.Count; k++)
            {
                int i = others[k];
                Pickupable item = list[i];
                if (FetchManager.IsFetchablePickup_Exclude(item.KPrefabID, item.storage, item.UnreservedFetchAmount, exclude_tags, otherRequiredTags, destination))
                {
                    int navigationCost = item.GetNavigationCost(navigator, item.cachedCell);
                    if (navigationCost != -1 && navigationCost < num)
                    {
                        best = item;
                        num = navigationCost;
                        bestIndex = i;
                    }
                }
            }
            groups.Sort(byBound);
            Groups += groups.Count;
            int checkedItems = others.Count;
            Uncovered += others.Count;
            for (int k = 0; k < groups.Count; k++)
            {
                var g = groups[k];
                if (g.Bound == -1) continue;
                if (g.Bound > num) break;
                var items = g.Items;
                for (int n = 0; n < items.Count; n++)
                {
                    int i = items[n];
                    // Its cost is at least the bound: past the best's index it cannot win a tie.
                    if (g.Bound == num && i > bestIndex) break;
                    checkedItems++;
                    Pickupable item = list[i];
                    if (FetchManager.IsFetchablePickup_Exclude(item.KPrefabID, item.storage, item.UnreservedFetchAmount, exclude_tags, otherRequiredTags, destination))
                    {
                        int navigationCost = item.GetNavigationCost(navigator, item.cachedCell);
                        if (navigationCost != -1 && (navigationCost < num || best != null && navigationCost == num && i < bestIndex))
                        {
                            best = item;
                            num = navigationCost;
                            bestIndex = i;
                        }
                    }
                }
            }
            Skipped += list.Count - checkedItems;
            cost = num;
            return best;
        }

        /// The lowest path cost over the table's first offsets from `cell` (-1: none has a path):
        /// Navigator.GetNavigationCost(cell, offsets) over the most offsets UpdateOffsets can keep.
        static int Bound(Navigator navigator, int cell, CellOffset[][] table)
        {
            if (!firsts.TryGetValue(table, out var offsets)) firsts[table] = offsets = Firsts(table);
            int num = -1;
            for (int i = 0; i < offsets.Length; i++)
            {
                int navigationCost = navigator.GetNavigationCost(Grid.OffsetCell(cell, offsets[i]));
                if (navigationCost != -1 && (num == -1 || navigationCost < num)) num = navigationCost;
            }
            return num;
        }

        static CellOffset[] Firsts(CellOffset[][] table)
        {
            var seen = new List<CellOffset>();
            foreach (var row in table)
                if (row != null && row.Length > 0 && !seen.Contains(row[0])) seen.Add(row[0]);
            return seen.ToArray();
        }

        static void Report() =>
            global::Debug.Log($"{Name}: {Scans} scans, {Items} items, {Skipped} skipped, {Uncovered} not covered by a bound, {Groups} piles, {Differed} differed");
    }
}
