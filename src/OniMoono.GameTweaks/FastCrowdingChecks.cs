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
    /// Each critter that joins the new cavity also has the room prober replace the cavity's Room
    /// twice (RoomProber.UpdateRoom: ClearRoom, then CreateRoom). ClearRoom removes the old Room
    /// from the prober's list of every room in the world, a walk from its start to the room at
    /// its end, and Room.CleanUp walks every Assignable and assignment group for anything
    /// assigned to the room: 10,000 of each for 5,000 critters. The prober's list holds each Room
    /// once (CreateRoom adds a new one) and a Room equals only itself, so a room that is the last
    /// one is taken off the end. A Room becomes an assignee only through Assignable.Assign and a
    /// group member only through AssignmentGroup's constructor or AddMember; the tweak notes
    /// each Room passed to them, and RemoveFromAllGroups of a Room never passed has nothing to
    /// find and returns at once. And the critter's first UpdateRoom, made as it leaves the old
    /// cavity, makes a Room the second replaces before anything can see it when the new cavity
    /// has no buildings or plants (no triggers, no assignments; room-type checks only read):
    /// that one clears the old Room and leaves the new one to the second. The same rooms, in the
    /// same order, with the same assignments. That last part leans on the room-type checks only
    /// reading, as the game's do: it stands down while a mod patches the room types' set-up or
    /// checks (RoomTypes' constructor, GetRoomType, HasAmbiguousRoomType, isSatisfactory,
    /// Constraint.isSatisfied or a check itself), or a room type, constraint or check comes from
    /// anything but the game's code (a mod's own room type or criteria).
    ///
    /// With ONI_TWEAK_VERIFY=1 every carried count is compared with the game's walk over copies
    /// of the lists, each room taken off the end with the list's first match, and each skipped
    /// RemoveFromAllGroups with a walk of the assignables and groups; the counts are logged every
    /// 4,096. While another Harmony owner patches Analyze (checked at the first count and every
    /// 4,096), the game's method runs; ClearRoom and RemoveFromAllGroups the same, together.
    [GameMember(GameUse.Prefix | GameUse.Postfix | GameUse.Replaces, "System.Void OvercrowdingMonitor/Occupancy::Analyze(System.Collections.Generic.List`1<KPrefabID>,System.Collections.Generic.List`1<KPrefabID>,System.Boolean)", "f2f4ea88cfa59825 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "391690c2dd011715 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "System.Void OvercrowdingMonitor/Occupancy::Analyze(System.Collections.Generic.List`1<KPrefabID>,System.Collections.Generic.List`1<KPrefabID>,System.Boolean)", "f2f4ea88cfa59825 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "391690c2dd011715 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Postfix, "System.Void KPrefabID::OnCleanUp()")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void RoomProber::ClearRoom(Room)", "f18cd3e31c7ad928 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "a81c0f3e760d1ff6 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "System.Void RoomProber::ClearRoom(Room)", "f18cd3e31c7ad928 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "a81c0f3e760d1ff6 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Uses, "System.Void RoomProber::UnassignBuildingsToRoom(Room)")]
    [GameMember(GameUse.Uses, "RoomType Database.RoomTypes::GetRoomType(Room)")]
    [GameMember(GameUse.Uses, "System.Boolean Database.RoomTypes::HasAmbiguousRoomType(Room,RoomType,RoomType)")]
    [GameMember(GameUse.Uses, "System.Void Database.RoomTypes::.ctor(ResourceSet)")]
    [GameMember(GameUse.Uses, "RoomType/RoomIdentificationResult RoomType::isSatisfactory(Room)")]
    [GameMember(GameUse.Uses, "System.Boolean RoomConstraints/Constraint::isSatisfied(Room)")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void OvercrowdingMonitor::UpdateRegion(OvercrowdingMonitor/Instance)", "393ac1200cf58f95 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "2d11d389e55d2ff1 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "System.Void OvercrowdingMonitor::UpdateRegion(OvercrowdingMonitor/Instance)", "393ac1200cf58f95 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "2d11d389e55d2ff1 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Mirrors, "System.Void RoomProber::UpdateRoom(CavityInfo)", "f25a0a97b13008a5 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "2c6cf4259a58334c linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void AssignmentManager::RemoveFromAllGroups(IAssignableIdentity)", "66a87fe30a5299a0 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "a8514e1dd893d59f linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Prefix, "System.Void Assignable::Assign(IAssignableIdentity,AssignableSlotInstance)")]
    [GameMember(GameUse.Prefix, "System.Void AssignmentGroup::AddMember(IAssignableIdentity)")]
    [GameMember(GameUse.Prefix, "System.Void AssignmentGroup::.ctor(System.String,IAssignableIdentity[],System.String)")]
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

        /// Test infrastructure: true runs the game's ClearRoom and RemoveFromAllGroups every time.
        public static bool RoomsBypass = Environment.GetEnvironmentVariable("ONI_CROWDING_ROOMS_BYPASS") == "1";

        /// Rooms taken off the end, RemoveFromAllGroups calls skipped, and (verify) either that
        /// differed from the game's answer.
        public static long EndRemovals, GroupsSkipped, RoomsWrong, RoomsLeft;
        static long roomCalls;
        static bool roomsOff, typesOff;
        static MethodBase clearRoom, removeFromAllGroups;
        static Action<RoomProber, Room> unassignBuildings, clearRoomCall;

        /// Rooms passed to Assignable.Assign or made an AssignmentGroup member, ever.
        static readonly ConditionalWeakTable<Room, object> assigned = new ConditionalWeakTable<Room, object>();
        static readonly ConditionalWeakTable<Room, object>.CreateValueCallback mark = _ => null;

        static readonly ConditionalWeakTable<Occupancy, Memo> memos = new ConditionalWeakTable<Occupancy, Memo>();
        static readonly ConditionalWeakTable<Occupancy, Memo>.CreateValueCallback newMemo = _ => new Memo();
        static readonly Func<List<KPrefabID>, int> listVersion = CompileVersion<List<KPrefabID>>();
        static readonly Func<Dictionary<Tag, int>, int> countsVersion = CompileVersion<Dictionary<Tag, int>>();

        public static void Install(Harmony harmony)
        {
            target = Guarded()[0];
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(Analyze)) { priority = Priority.Last },
                postfix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(Analyzed)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(typeof(KPrefabID), "OnCleanUp"), postfix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(CleanedUp)));

            clearRoom = ClearRoomMethod();
            removeFromAllGroups = RemoveFromAllGroupsMethod();
            unassignBuildings = AccessTools.MethodDelegate<Action<RoomProber, Room>>(AccessTools.Method(typeof(RoomProber), "UnassignBuildingsToRoom", new[] { typeof(Room) }));
            // The notes go in first and stay on while the rest stands down.
            harmony.Patch(AccessTools.Method(typeof(Assignable), nameof(Assignable.Assign), new[] { typeof(IAssignableIdentity), typeof(AssignableSlotInstance) }),
                prefix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(Assigning)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(typeof(AssignmentGroup), nameof(AssignmentGroup.AddMember), new[] { typeof(IAssignableIdentity) }),
                prefix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(Assigning)) { priority = Priority.First });
            harmony.Patch(AccessTools.Constructor(typeof(AssignmentGroup), new[] { typeof(string), typeof(IAssignableIdentity[]), typeof(string) }),
                prefix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(GroupMade)) { priority = Priority.First });
            harmony.Patch(clearRoom, prefix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(ClearRoom)) { priority = Priority.Last });
            harmony.Patch(removeFromAllGroups, prefix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(RemoveFromAllGroups)) { priority = Priority.Last });
            clearRoomCall = AccessTools.MethodDelegate<Action<RoomProber, Room>>((MethodInfo)clearRoom);
            harmony.Patch(UpdateRegionMethod(), prefix: new HarmonyMethod(typeof(FastCrowdingChecks), nameof(UpdateRegion)) { priority = Priority.Last });
        }

        /// The methods another owner's patch makes this tweak stand down (ModOverlaps): Analyze
        /// for the counts, ClearRoom and RemoveFromAllGroups for the rooms.
        internal static MethodBase[] Guarded() => new[]
        {
            AccessTools.Method(typeof(Occupancy), nameof(Occupancy.Analyze), new[] { typeof(List<KPrefabID>), typeof(List<KPrefabID>), typeof(bool) }),
            ClearRoomMethod(),
            RemoveFromAllGroupsMethod(),
            UpdateRegionMethod(),
            UpdateRoomMethod(),
        };

        static MethodBase UpdateRegionMethod() => AccessTools.Method(typeof(OvercrowdingMonitor), "UpdateRegion", new[] { typeof(OvercrowdingMonitor.Instance) });

        static MethodBase UpdateRoomMethod() => AccessTools.Method(typeof(RoomProber), nameof(RoomProber.UpdateRoom), new[] { typeof(CavityInfo) });

        static MethodBase ClearRoomMethod() => AccessTools.Method(typeof(RoomProber), "ClearRoom", new[] { typeof(Room) });

        static MethodBase RemoveFromAllGroupsMethod() =>
            AccessTools.Method(typeof(AssignmentManager), nameof(AssignmentManager.RemoveFromAllGroups), new[] { typeof(IAssignableIdentity) });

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

        static bool RoomsOn()
        {
            if (roomsOff) return false;
            if ((roomCalls++ & 0xFFF) == 0 && ForeignPatches.Find(new[] { clearRoom, removeFromAllGroups, UpdateRegionMethod(), UpdateRoomMethod() }) is { } why)
            {
                roomsOff = true;
                global::Debug.Log($"{Name}: rooms off ({why})");
                return false;
            }
            if ((roomCalls & 0xFFF) == 1 && !typesOff && RoomTypesForeign() is { } types)
            {
                typesOff = true;
                global::Debug.Log($"{Name}: one room per joining critter off ({types})");
            }
            return !RoomsBypass;
        }

        static readonly FieldInfo[] criteria = Criteria();

        /// Every check a Constraint holds, whatever the build calls them.
        [NameLookupReviewed("Every delegate field of RoomConstraints.Constraint, read whatever they are")]
        static FieldInfo[] Criteria() =>
            Array.FindAll(typeof(RoomConstraints.Constraint).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance), f => typeof(Delegate).IsAssignableFrom(f.FieldType));

        /// Why the room-type checks might not only read: a foreign patch on how room types are set
        /// up or checked, or a room type, constraint or check that is not the game's own.
        static string RoomTypesForeign()
        {
            var game = typeof(RoomType).Assembly;
            if (ForeignPatches.Find(new MethodBase[]
                {
                    AccessTools.Constructor(typeof(Database.RoomTypes), new[] { typeof(ResourceSet) }),
                    AccessTools.Method(typeof(Database.RoomTypes), nameof(Database.RoomTypes.GetRoomType), new[] { typeof(Room) }),
                    AccessTools.Method(typeof(Database.RoomTypes), nameof(Database.RoomTypes.HasAmbiguousRoomType), new[] { typeof(Room), typeof(RoomType), typeof(RoomType) }),
                    AccessTools.Method(typeof(RoomType), nameof(RoomType.isSatisfactory), new[] { typeof(Room) }),
                    AccessTools.Method(typeof(RoomConstraints.Constraint), nameof(RoomConstraints.Constraint.isSatisfied), new[] { typeof(Room) }),
                }) is { } why)
                return why;
            var types = Db.Get().RoomTypes;
            if (types.GetType() != typeof(Database.RoomTypes)) return $"the room types are a {types.GetType().FullName}";
            foreach (var type in types.resources)
            {
                if (type == null) continue;
                if (type.GetType() != typeof(RoomType)) return $"room type {type.Id} is a {type.GetType().FullName}";
                if (NotTheGames(type.primary_constraint, type.Id, game) is { } primary) return primary;
                if (type.additional_constraints == null) continue;
                foreach (var constraint in type.additional_constraints)
                    if (NotTheGames(constraint, type.Id, game) is { } additional) return additional;
            }
            return null;
        }

        static string NotTheGames(RoomConstraints.Constraint constraint, string id, Assembly game)
        {
            if (constraint == null) return null;
            if (constraint.GetType() != typeof(RoomConstraints.Constraint)) return $"room type {id} has a {constraint.GetType().FullName}";
            foreach (var field in criteria)
            {
                if (!(field.GetValue(constraint) is Delegate check)) continue;
                foreach (var one in check.GetInvocationList())
                {
                    if (one.Method.DeclaringType?.Assembly != game) return $"room type {id} has a check from {one.Method.DeclaringType?.Assembly.GetName().Name}";
                    if (ForeignPatches.Find(one.Method) is { } why) return why;
                }
            }
            return null;
        }

        static void Assigning(IAssignableIdentity __0)
        {
            if (__0 is Room room) assigned.GetValue(room, mark);
        }

        static void GroupMade(IAssignableIdentity[] __1)
        {
            if (__1 == null) return;
            foreach (var member in __1)
                if (member is Room room) assigned.GetValue(room, mark);
        }

        /// RoomProber.ClearRoom, with a room at the end of the list taken off the end.
        static bool ClearRoom(RoomProber __instance, Room __0, bool __runOriginal)
        {
            if (!__runOriginal || !RoomsOn()) return __runOriginal;
            Clear(__instance, __0);
            return false;
        }

        [MirrorsGame("System.Void RoomProber::ClearRoom(Room)")]
        static void Clear(RoomProber prober, Room room)
        {
            unassignBuildings(prober, room);
            room.CleanUp();
            var rooms = prober.rooms;
            int last = rooms.Count - 1;
            if (last >= 0 && ReferenceEquals(rooms[last], room))
            {
                if (verify && rooms.IndexOf(room) != last) global::Debug.Log($"{Name}: a room taken off the end is not the list's first match ({++RoomsWrong})");
                rooms.RemoveAt(last);
                if ((EndRemovals++ & 0xFFF) == 0 && verify)
                    global::Debug.Log($"{Name}: {EndRemovals} rooms taken off the end, {GroupsSkipped} group removals skipped, {RoomsLeft} rooms left to the second update, {RoomsWrong} wrong");
            }
            else rooms.Remove(room);
        }

        /// AssignmentManager.RemoveFromAllGroups: nothing to find for a Room never assigned.
        static bool RemoveFromAllGroups(AssignmentManager __instance, IAssignableIdentity __0, bool __runOriginal)
        {
            if (!__runOriginal || !(__0 is Room room) || assigned.TryGetValue(room, out _) || !RoomsOn()) return __runOriginal;
            if (verify && Assigned(__instance, room)) global::Debug.Log($"{Name}: a room never assigned is in an assignment ({++RoomsWrong})");
            GroupsSkipped++;
            return false;
        }

        /// OvercrowdingMonitor.UpdateRegion, with the first of a joining critter's two room updates
        /// cut to what outlasts the second.
        static bool UpdateRegion(OvercrowdingMonitor.Instance __0, bool __runOriginal)
        {
            if (!__runOriginal || !RoomsOn() || typesOff) return __runOriginal;
            Region(__0);
            return false;
        }

        [MirrorsGame("System.Void OvercrowdingMonitor::UpdateRegion(OvercrowdingMonitor/Instance)")]
        [MirrorsGame("System.Void RoomProber::UpdateRoom(CavityInfo)")]
        static void Region(OvercrowdingMonitor.Instance smi)
        {
            int cell = Grid.PosToCell(smi);
            var prober = Game.Instance.roomProber;
            CavityInfo cavity = prober.GetCavityForCell(cell);
            if (cavity != smi.cavity)
            {
                if (smi.cavity != null)
                {
                    smi.RemoveFromCavity();
                    // UpdateRoom(cavity): with no buildings or plants, its new Room is seen by
                    // nothing before the UpdateRoom below replaces it; what outlasts that is the
                    // old Room cleared.
                    if (cavity != null && cavity.buildings.Count == 0 && cavity.plants.Count == 0)
                    {
                        if (cavity.room != null)
                        {
                            clearRoomCall(prober, cavity.room);
                            cavity.room = null;
                        }
                        RoomsLeft++;
                    }
                    else prober.UpdateRoom(cavity);
                    smi.regionAnalysis.ForceDirty();
                }
                smi.cavity = cavity;
                if (smi.cavity != null)
                {
                    smi.AddToCavity();
                    prober.UpdateRoom(smi.cavity);
                    smi.regionAnalysis.ForceDirty();
                }
            }
            if (!smi.IsFish) return;
            var pond = FishOvercrowingManager.Instance.GetPond(cell);
            if (pond != smi.pond)
            {
                if (smi.pond != null) smi.regionAnalysis.ForceDirty();
                smi.pond = pond;
                if (smi.pond != null) smi.regionAnalysis.ForceDirty();
            }
        }

        /// Verify mode: whether the game's RemoveFromAllGroups would find `room`.
        static bool Assigned(AssignmentManager manager, Room room)
        {
            foreach (var assignable in manager)
                if (assignable.assignee == room) return true;
            foreach (var group in manager.assignment_groups)
                if (group.Value.HasMember(room)) return true;
            return false;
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
