using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using OniMoono.Tweaks;
using Context = Chore.Precondition.Context;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fast-errands-tab`. A building's Errands tab (BuildingChoresPanel) rebuilds its
    /// rows every frame. For each errand of the building (AddChoreEntry) it copies each
    /// Duplicant's and robot's last errand list (its failed and succeeded contexts, often hundreds)
    /// and walks it from the end to that errand's entry, or through all of it when the errand is
    /// not there. So a building with 150 errands in a colony of 50 Duplicants walks a million
    /// entries a frame, and the game drops to a few frames a second while the tab is open (#214).
    ///
    /// The tweak walks each consumer's list at most once a refresh, from the end, as the game
    /// walks it (the same entries skipped: another driver's errand; the same running count of
    /// potential successes), without the copy, and keeps where it stopped. Each errand's first
    /// entry from the end is kept with its rank, and so is each Fetch Area errand's (the game also
    /// takes one whose errands share the fetch's destination). An errand whose entry lies in the
    /// part already walked gets the latest one there, which is where the game's walk stops;
    /// otherwise the walk goes on from where it stopped to the next match, as the game's would.
    /// So the first errand costs the game's walk without its copy, and every errand after it
    /// only the part of the lists not yet walked: with 10 errands, a tenth of the work or less.
    /// The rest is the game's code: the same rows, built by the same calls in the same order. The
    /// consumer's failed contexts are sorted where the game sorts them: in the first errand.
    ///
    /// The walk calls SameDestination on fewer entries than the game, and nothing it calls
    /// writes. A consumer's walk starts again when its list changed since (another snapshot,
    /// other counts).
    ///
    /// Each refresh also puts every row it shows last among its siblings again (SetAsLastSibling
    /// in GetChoreEntry and GetDupeEntry), in order, so the rows end where they were and nothing
    /// changed; but each move tells the list's layout group, which lays out the whole list again
    /// with every row's text measured: about 90 ms a frame in the original with 7,500 rows. The
    /// tweak's copies of those two methods make the same calls but note each move instead, with
    /// the rows new ones are added after. At the end of the refresh each list's order is the
    /// game's: the rows not moved in their order, then the moved and added ones in the order they
    /// were last placed. When that is already the list's order nothing moves, and the layout is
    /// left as it was; otherwise the noted moves are made as the game made them.
    ///
    /// With ONI_TWEAK_VERIFY=1 each errand's rows are also found by the game's walk and the two
    /// compared (consumer, entry, rank), and the rows are moved as the game moves them, each list's
    /// order compared with the one the tweak would have made; the counts are logged every 4,096
    /// rows looked up. Off for the session while another Harmony owner patches the panel's
    /// refresh, its rows or what the walk calls (checked at the first refresh and every 4,096).
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void BuildingChoresPanel::AddChoreEntry(Chore)", "27838ada54aab69f linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "8bb08cc28d77e3a8 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "System.Void BuildingChoresPanel::AddChoreEntry(Chore)", "27838ada54aab69f linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "8bb08cc28d77e3a8 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Prefix | GameUse.Postfix, "System.Void BuildingChoresPanel::RefreshDetails()")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "HierarchyReferences BuildingChoresPanel::GetChoreEntry(System.String,ChoreType,UnityEngine.RectTransform)", "22ab0f30a31a25a9 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "e23afdd50917578e linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "HierarchyReferences BuildingChoresPanel::GetChoreEntry(System.String,ChoreType,UnityEngine.RectTransform)", "22ab0f30a31a25a9 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "e23afdd50917578e linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "BuildingChoresPanelDupeRow BuildingChoresPanel::GetDupeEntry(BuildingChoresPanel/DupeEntryData,UnityEngine.RectTransform)", "e4b40adef2a829f2 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "95fafbb84df9df1e linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "BuildingChoresPanelDupeRow BuildingChoresPanel::GetDupeEntry(BuildingChoresPanel/DupeEntryData,UnityEngine.RectTransform)", "e4b40adef2a829f2 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "95fafbb84df9df1e linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Uses, "ChoreConsumer/PreconditionSnapshot ChoreConsumer::GetLastPreconditionSnapshot()")]
    [GameMember(GameUse.Uses, "System.Boolean Chore/Precondition/Context::IsPotentialSuccess()")]
    [GameMember(GameUse.Uses, "System.Boolean FetchAreaChore/StatesInstance::SameDestination(FetchChore)")]
    public static class FastErrandsTab
    {
        public const string Name = "fast-errands-tab";

        static readonly bool verify = Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") == "1";

        /// Counts since the start: errands found through the walks, consumer walks, and (verify)
        /// errands whose rows differed from the game's walk; lists whose order the refreshes kept,
        /// lists moved, and (verify) lists checked and those whose order differed from the game's.
        public static long Errands, Walks, Differed, ListsKept, ListsMoved, ListsChecked, OrdersDiffered;
        static long refreshes, reported;
        static bool off;
        /// The refresh under way.
        static int refresh;

        public static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(BuildingChoresPanel), nameof(BuildingChoresPanel.RefreshDetails)),
                prefix: new HarmonyMethod(typeof(FastErrandsTab), nameof(Refreshing)),
                postfix: new HarmonyMethod(typeof(FastErrandsTab), nameof(Refreshed)));
            harmony.Patch(AccessTools.Method(typeof(BuildingChoresPanel), nameof(BuildingChoresPanel.GetChoreEntry)),
                prefix: new HarmonyMethod(typeof(FastErrandsTab), nameof(GetChoreEntry)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(BuildingChoresPanel), nameof(BuildingChoresPanel.GetDupeEntry)),
                prefix: new HarmonyMethod(typeof(FastErrandsTab), nameof(GetDupeEntry)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(BuildingChoresPanel), nameof(BuildingChoresPanel.AddChoreEntry)),
                prefix: new HarmonyMethod(typeof(FastErrandsTab), nameof(AddChoreEntry)) { priority = Priority.Last });
        }

        /// The methods another owner's patch makes this tweak stand down (ModOverlaps): the
        /// panel's refresh and its rows, and what the walk calls.
        internal static MethodBase[] Guarded() => new MethodBase[]
        {
            AccessTools.Method(typeof(BuildingChoresPanel), nameof(BuildingChoresPanel.RefreshDetails)),
            AccessTools.Method(typeof(BuildingChoresPanel), nameof(BuildingChoresPanel.AddChoreEntry)),
            AccessTools.Method(typeof(BuildingChoresPanel), nameof(BuildingChoresPanel.GetChoreEntry)),
            AccessTools.Method(typeof(BuildingChoresPanel), nameof(BuildingChoresPanel.GetDupeEntry)),
            AccessTools.Method(typeof(ChoreConsumer), nameof(ChoreConsumer.GetLastPreconditionSnapshot)),
            AccessTools.Method(typeof(Context), nameof(Context.IsPotentialSuccess)),
            AccessTools.Method(typeof(FetchAreaChore.StatesInstance), nameof(FetchAreaChore.StatesInstance.SameDestination)),
        };

        static void Refreshing()
        {
            refresh++;
            placed.Clear();
            parents.Clear();
            if ((refreshes++ & 0xFFF) == 0 && !off && ForeignPatches.Find(Guarded()) is { } why)
            {
                off = true;
                global::Debug.Log($"{Name}: off ({why})");
            }
            refreshing = !off;
        }

        // ----- Row moves -----

        static bool refreshing;
        static int clock;
        /// The rows placed last in their list this refresh (moved or added), by when; and the
        /// lists they were placed in, in order.
        static readonly Dictionary<Transform, int> placed = new Dictionary<Transform, int>();
        static readonly List<Transform> parents = new List<Transform>();
        static readonly List<Transform> children = new List<Transform>(), order = new List<Transform>(), moved = new List<Transform>();
        static readonly Comparison<Transform> byPlacement = (a, b) => placed[a].CompareTo(placed[b]);

        /// A row placed last in its list: added there (`move` false: it is last already), or put
        /// last by the game (SetAsLastSibling), which waits for the end of the refresh.
        static void Place(Transform row, bool move)
        {
            placed[row] = clock++;
            var parent = row.parent;
            if (parent != null && !parents.Contains(parent)) parents.Add(parent);
            if (move && verify) row.SetAsLastSibling();
        }

        /// The end of the refresh: each list in the game's order (see the class).
        static void Refreshed()
        {
            if (!refreshing) return;
            refreshing = false;
            foreach (var parent in parents)
            {
                if (parent == null) continue;
                children.Clear();
                order.Clear();
                moved.Clear();
                for (int i = 0; i < parent.childCount; i++)
                {
                    var child = parent.GetChild(i);
                    children.Add(child);
                    if (placed.ContainsKey(child)) moved.Add(child);
                    else order.Add(child);
                }
                moved.Sort(byPlacement);
                order.AddRange(moved);
                bool same = true;
                for (int i = 0; i < order.Count && same; i++) same = ReferenceEquals(order[i], children[i]);
                if (verify)
                {
                    // The game's moves were made: its order is the list's.
                    ListsChecked++;
                    if (!same)
                    {
                        OrdersDiffered++;
                        global::Debug.Log($"{Name}: the rows of {parent.name} differ from the game's order ({OrdersDiffered})");
                    }
                    continue;
                }
                if (same) { ListsKept++; continue; }
                ListsMoved++;
                foreach (var row in moved) row.SetAsLastSibling();
            }
            placed.Clear();
            parents.Clear();
            children.Clear();
            order.Clear();
            moved.Clear();
        }

        /// BuildingChoresPanel.GetChoreEntry, the move noted.
        [MirrorsGame("HierarchyReferences BuildingChoresPanel::GetChoreEntry(System.String,ChoreType,UnityEngine.RectTransform)")]
        static bool GetChoreEntry(BuildingChoresPanel __instance, string label, ChoreType choreType, RectTransform parent, ref HierarchyReferences __result, bool __runOriginal)
        {
            if (!__runOriginal || !refreshing) return __runOriginal;
            HierarchyReferences hierarchyReferences;
            if (__instance.activeChoreEntries >= __instance.choreEntries.Count)
            {
                hierarchyReferences = Util.KInstantiateUI<HierarchyReferences>(__instance.chorePrefab, parent.gameObject);
                __instance.choreEntries.Add(hierarchyReferences);
                Place(hierarchyReferences.transform, false);
            }
            else
            {
                hierarchyReferences = __instance.choreEntries[__instance.activeChoreEntries];
                hierarchyReferences.transform.SetParent(parent);
                Place(hierarchyReferences.transform, true);
            }
            __instance.activeChoreEntries++;
            hierarchyReferences.GetReference<LocText>("ChoreLabel").text = label;
            hierarchyReferences.GetReference<LocText>("ChoreSubLabel").text = GameUtil.ChoreGroupsForChoreType(choreType);
            UnityEngine.UI.Image image = hierarchyReferences.GetReference<UnityEngine.UI.Image>("Icon");
            if (choreType.groups.Length != 0)
            {
                image.sprite = Assets.GetSprite(choreType.groups[0].sprite);
                image.gameObject.SetActive(value: true);
                image.GetComponent<ToolTip>().toolTip = string.Format(STRINGS.UI.DETAILTABS.BUILDING_CHORES.CHORE_TYPE_TOOLTIP, choreType.groups[0].Name);
            }
            else
            {
                image.gameObject.SetActive(value: false);
            }
            UnityEngine.UI.Image image2 = hierarchyReferences.GetReference<UnityEngine.UI.Image>("Icon2");
            if (choreType.groups.Length > 1)
            {
                image2.sprite = Assets.GetSprite(choreType.groups[1].sprite);
                image2.gameObject.SetActive(value: true);
                image2.GetComponent<ToolTip>().toolTip = string.Format(STRINGS.UI.DETAILTABS.BUILDING_CHORES.CHORE_TYPE_TOOLTIP, choreType.groups[1].Name);
            }
            else
            {
                image2.gameObject.SetActive(value: false);
            }
            hierarchyReferences.gameObject.SetActive(value: true);
            __result = hierarchyReferences;
            return false;
        }

        /// BuildingChoresPanel.GetDupeEntry, the move noted.
        [MirrorsGame("BuildingChoresPanelDupeRow BuildingChoresPanel::GetDupeEntry(BuildingChoresPanel/DupeEntryData,UnityEngine.RectTransform)")]
        static bool GetDupeEntry(BuildingChoresPanel __instance, BuildingChoresPanel.DupeEntryData data, RectTransform parent, ref BuildingChoresPanelDupeRow __result, bool __runOriginal)
        {
            if (!__runOriginal || !refreshing) return __runOriginal;
            BuildingChoresPanelDupeRow buildingChoresPanelDupeRow;
            if (__instance.activeDupeEntries >= __instance.dupeEntries.Count)
            {
                buildingChoresPanelDupeRow = Util.KInstantiateUI<BuildingChoresPanelDupeRow>(__instance.dupePrefab.gameObject, parent.gameObject);
                __instance.dupeEntries.Add(buildingChoresPanelDupeRow);
                Place(buildingChoresPanelDupeRow.transform, false);
            }
            else
            {
                buildingChoresPanelDupeRow = __instance.dupeEntries[__instance.activeDupeEntries];
                buildingChoresPanelDupeRow.transform.SetParent(parent);
                Place(buildingChoresPanelDupeRow.transform, true);
            }
            __instance.activeDupeEntries++;
            buildingChoresPanelDupeRow.Init(data);
            buildingChoresPanelDupeRow.gameObject.SetActive(value: true);
            __result = buildingChoresPanelDupeRow;
            return false;
        }

        /// One consumer's list as walked so far in a refresh, from the end: each errand's first
        /// entry and its rank, and the Fetch Area errands' entries. `Next` is the next entry to
        /// walk (-1: all walked) and `Successes` the potential successes counted so far.
        sealed class Walk
        {
            public int Refresh = -1;
            public ChoreConsumer.PreconditionSnapshot Snapshot;
            public int FailedCount, SucceededCount, Next, Successes;
            public readonly Dictionary<Chore, (int at, int rank)> First = new Dictionary<Chore, (int, int)>();
            public readonly List<(int at, int rank, FetchAreaChore chore)> FetchAreas = new List<(int, int, FetchAreaChore)>();
        }

        static readonly Dictionary<ChoreConsumer, Walk> walks = new Dictionary<ChoreConsumer, Walk>();
        static readonly List<GameObject> consumers = new List<GameObject>();

        /// BuildingChoresPanel.AddChoreEntry, each consumer's entry found in its walk.
        [MirrorsGame("System.Void BuildingChoresPanel::AddChoreEntry(Chore)")]
        static bool AddChoreEntry(BuildingChoresPanel __instance, Chore chore, bool __runOriginal)
        {
            if (!__runOriginal || off) return __runOriginal;
            if (walks.Count > 256) walks.Clear(); // consumers gone since
            HierarchyReferences hierarchyReferences = __instance.GetChoreEntry(GameUtil.GetChoreName(chore, null), chore.choreType, __instance.choreGroup.GetReference<RectTransform>("EntriesContainer"));
            FetchChore fetchChore = chore as FetchChore;
            consumers.Clear();
            foreach (MinionIdentity minionIdentity in Components.LiveMinionIdentities.Items)
                consumers.Add(minionIdentity.gameObject);
            foreach (RobotAi.Instance instance in Components.LiveRobotsIdentities.Items)
                consumers.Add(instance.gameObject);
            foreach (GameObject gameObject in consumers)
            {
                ChoreConsumer choreConsumer = gameObject.GetComponent<ChoreConsumer>();
                ChoreConsumer.PreconditionSnapshot preconditionSnapshot = choreConsumer.GetLastPreconditionSnapshot();
                if (preconditionSnapshot.doFailedContextsNeedSorting)
                {
                    preconditionSnapshot.failedContexts.Sort();
                    preconditionSnapshot.doFailedContextsNeedSorting = false;
                }
                int at = Find(WalkOf(choreConsumer, preconditionSnapshot), choreConsumer, chore, fetchChore, out int rank);
                Errands++;
                if (verify)
                {
                    int gameAt = GameWalk(choreConsumer, preconditionSnapshot, chore, fetchChore, out int gameRank);
                    if (gameAt != at || gameAt >= 0 && gameRank != rank)
                    {
                        Differed++;
                        global::Debug.Log($"{Name}: {chore.choreType.Id} for {choreConsumer.name} differs from the game's walk: entry {at} rank {rank}, the game {gameAt} rank {gameRank} ({Differed})");
                        at = gameAt;
                        rank = gameRank;
                    }
                }
                if (at < 0) continue;
                int failed = preconditionSnapshot.failedContexts.Count;
                Context context = at < failed ? preconditionSnapshot.failedContexts[at] : preconditionSnapshot.succeededContexts[at - failed];
                __instance.DupeEntryDatas.Add(new BuildingChoresPanel.DupeEntryData
                {
                    consumer = choreConsumer,
                    context = context,
                    personalPriority = choreConsumer.GetPersonalPriority(chore.choreType),
                    rank = rank
                });
            }
            consumers.Clear();
            if (verify && Errands >> 12 != reported)
            {
                reported = Errands >> 12;
                Report();
            }
            __instance.DupeEntryDatas.Sort();
            foreach (BuildingChoresPanel.DupeEntryData dupeEntryData in __instance.DupeEntryDatas)
                __instance.GetDupeEntry(dupeEntryData, hierarchyReferences.GetReference<RectTransform>("DupeContainer"));
            __instance.DupeEntryDatas.Clear();
            return false;
        }

        /// The consumer's walk for this refresh: started again when its list changed.
        static Walk WalkOf(ChoreConsumer consumer, ChoreConsumer.PreconditionSnapshot snapshot)
        {
            if (!walks.TryGetValue(consumer, out var walk)) walks[consumer] = walk = new Walk();
            var failed = snapshot.failedContexts;
            var succeeded = snapshot.succeededContexts;
            if (walk.Refresh == refresh && ReferenceEquals(walk.Snapshot, snapshot)
                && walk.FailedCount == failed.Count && walk.SucceededCount == succeeded.Count)
                return walk;
            Walks++;
            walk.Refresh = refresh;
            walk.Snapshot = snapshot;
            walk.FailedCount = failed.Count;
            walk.SucceededCount = succeeded.Count;
            walk.Next = failed.Count + succeeded.Count - 1;
            walk.Successes = 0;
            walk.First.Clear();
            walk.FetchAreas.Clear();
            return walk;
        }

        /// The entry the game's walk stops at for this errand, and its rank (-1: none). An entry
        /// already walked past is later in the list than any not yet walked, so the latest match
        /// there wins; otherwise the walk goes on, as the game's, to the next match. No entry is
        /// walked twice in a refresh.
        static int Find(Walk walk, ChoreConsumer consumer, Chore chore, FetchChore fetchChore, out int rank)
        {
            int at = -1;
            rank = 0;
            if (walk.First.TryGetValue(chore, out var own)) (at, rank) = own;
            if (fetchChore != null)
                foreach (var entry in walk.FetchAreas)
                {
                    if (entry.at <= at) break; // from the end: the rest are earlier still
                    if (entry.chore.smi.SameDestination(fetchChore))
                    {
                        (at, rank) = (entry.at, entry.rank);
                        break;
                    }
                }
            if (at >= 0) return at;
            var failed = walk.Snapshot.failedContexts;
            var succeeded = walk.Snapshot.succeededContexts;
            while (walk.Next >= 0)
            {
                int num3 = walk.Next--;
                Context context = num3 < failed.Count ? failed[num3] : succeeded[num3 - failed.Count];
                if (context.chore.driver != null && context.chore.driver != consumer.choreDriver) continue;
                bool flag = context.IsPotentialSuccess();
                if (flag) walk.Successes++;
                int entryRank = flag ? walk.Successes : int.MaxValue;
                walk.First.TryAdd(context.chore, (num3, entryRank));
                FetchAreaChore fetchAreaChore = context.chore as FetchAreaChore;
                if (fetchAreaChore != null) walk.FetchAreas.Add((num3, entryRank, fetchAreaChore));
                if (context.chore == chore || (fetchChore != null && fetchAreaChore != null && fetchAreaChore.smi.SameDestination(fetchChore)))
                {
                    rank = entryRank;
                    return num3;
                }
            }
            return -1;
        }

        /// The game's walk for one errand, as written (verify): the entry it stops at and its
        /// rank, -1 when none.
        [MirrorsGame("System.Void BuildingChoresPanel::AddChoreEntry(Chore)")]
        static int GameWalk(ChoreConsumer choreConsumer, ChoreConsumer.PreconditionSnapshot snapshot, Chore chore, FetchChore fetchChore, out int rank)
        {
            var failed = snapshot.failedContexts;
            var succeeded = snapshot.succeededContexts;
            rank = 0;
            int num2 = 0;
            for (int num3 = failed.Count + succeeded.Count - 1; num3 >= 0; num3--)
            {
                Context context = num3 < failed.Count ? failed[num3] : succeeded[num3 - failed.Count];
                if (!(context.chore.driver != null) || !(context.chore.driver != choreConsumer.choreDriver))
                {
                    bool flag = context.IsPotentialSuccess();
                    if (flag) num2++;
                    FetchAreaChore fetchAreaChore = context.chore as FetchAreaChore;
                    if (context.chore == chore || (fetchChore != null && fetchAreaChore != null && fetchAreaChore.smi.SameDestination(fetchChore)))
                    {
                        rank = flag ? num2 : int.MaxValue;
                        return num3;
                    }
                }
            }
            return -1;
        }

        static void Report() =>
            global::Debug.Log($"{Name}: {Errands} errand rows looked up, {Walks} walks, {Differed} differed; lists {ListsKept} kept, {ListsMoved} moved, {ListsChecked} checked, {OrdersDiffered} out of order");
    }
}
