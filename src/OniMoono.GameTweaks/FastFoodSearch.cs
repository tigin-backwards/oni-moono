using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using OniMoono.Tweaks;
using Linq = System.Linq.Expressions;

namespace OniMoono.GameTweaks
{
    using Handle = HandleVector<int>.Handle;

    /// Game tweak `fast-food-search`. A critter that eats solid food and has none in reach
    /// looks for it on each of its brain turns (SolidConsumerMonitor.FindFood): it gathers every
    /// item of the 16×16 cells around it from the scene partitioner and passes over those that are
    /// critters or nothing its diet holds. Critters are items there too, so in a crowd each one
    /// goes through all the others: 3,500 to 4,200 items, 400 to 600 µs a search, on a colony with
    /// 9,000 critters, where 1 or 2 in 100 searches had food to find (#233).
    ///
    /// The tweak keeps, for each partitioner node searched, its entries that hold something in the
    /// diet of any critter that has searched, in the node's order, until the node's list changes
    /// (List's version, which every Add and Remove moves). The gather of FindFood's last loop
    /// takes from those the ones in the critter's box and its own diet, in the order of the game's
    /// gather. The loop is the game's; every item left out is one it would have passed over:
    /// GetDietInfo of its prefab gives null. Freed handles are dropped from the nodes first, as the
    /// gather's walk would (PartitionerFreed, shared with fast-partitioner-events); a node with a
    /// removed handle that still looks up is gone through anew each time.
    ///
    /// With ONI_TWEAK_VERIFY=1 every search is made the game's way too, and the items the loop
    /// would look at compared. Off for the session while another mod patches the gather, the
    /// partitioner's removal or scan, or Diet.GetDietInfo, or changes FindFood's body (anything but
    /// a postfix), and while Fast Track, MoreTek or Multiplayer Mod is active (checked at the first
    /// search and every 4,096). Colony Performance Fixes' change to ScenePartitioner.Insert only
    /// leaves out a dirty mark this doesn't read.
    [GameMember(GameUse.Transpiler, "System.Void SolidConsumerMonitor::FindFood(SolidConsumerMonitor/Instance)", "7f9ce4e34e1fa971 linux-763796 linux-764025 linux-764961 linux-766087 linux-766861 win-763796 win-764025 win-764961 win-766087 win-766861", "c758be08f0b85808 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612", "f4eb6808ebf96871 linux-744825 win-744825", Rewrites = 1)]
    [GameMember(GameUse.Prefix, "System.Void ScenePartitioner::Remove(HandleVector`1/Handle<System.Int32>)")]
    [GameMember(GameUse.Postfix, "System.Void ScenePartitioner::Sim1000ms(System.Single)")]
    [GameMember(GameUse.Uses, "Extents ScenePartitioner::GetNodeExtents(ScenePartitionerEntry)")]
    [GameMember(GameUse.Uses, "System.Void GameScenePartitioner::GatherEntries(System.Int32,System.Int32,System.Int32,System.Int32,ScenePartitionerLayer,System.Collections.Generic.List`1<ScenePartitionerEntry>)")]
    [GameMember(GameUse.Uses, "System.Void ScenePartitioner::GatherEntries(System.Int32,System.Int32,System.Int32,System.Int32,ScenePartitionerLayer,System.Object,System.Collections.Generic.List`1<ScenePartitionerEntry>)")]
    [GameMember(GameUse.Uses, "System.Void ScenePartitioner::GatherEntries(System.Int32,System.Int32,System.Int32,System.Int32,ScenePartitionerLayer,System.Object,System.Collections.Generic.List`1<ScenePartitionerEntry>,System.Int32)")]
    [GameMember(GameUse.Uses, "Diet/Info Diet::GetDietInfo(Tag)")]
    [GameMember(GameUse.Uses, "ScenePartitionerLayer GameScenePartitioner::pickupablesLayer")]
    public static class FastFoodSearch
    {
        public const string Name = "fast-food-search";

        static readonly bool verify = Environment.GetEnvironmentVariable("ONI_TWEAK_VERIFY") == "1";

        /// Test infrastructure (PerfProbe's ab.txt): true gathers as the game does, for an A/B in one run.
        public static bool Bypass;

        /// Searches, nodes gone through, items given to the loop, and searches that differed (verify).
        public static long Searches, Scans, Given, Wrong;

        static readonly string[] standDownMods = { "PeterHan.FastTrack", "MoreTek", "multiplayerMod" };
        static readonly Func<List<Handle>, int> listVersion = CompileVersion<List<Handle>>();
        static readonly Func<Dictionary<Tag, Diet.Info>, int> dietVersion = CompileVersion<Dictionary<Tag, Diet.Info>>();
        static MethodBase[] guarded;
        static bool off;

        /// A node's entries that some diet holds, valid while its list is `List` at `Version` and
        /// the diets' tags are at `Tags`.
        sealed class Kept
        {
            public List<Handle> List;
            public int Version, Tags;
            public readonly List<(Handle Handle, Tag Tag)> Food = new();
        }

        static ScenePartitioner owner;
        static Kept[,] kept;

        /// The tags in the diets of the critters that have searched (it only grows; `tagsVersion`
        /// counts the times it did), and each diet's version when it was last read.
        static readonly HashSet<Tag> tags = new();
        static int tagsVersion;
        static readonly ConditionalWeakTable<Diet, StrongBox<int>> diets = new();

        public static void Install(Harmony harmony)
        {
            guarded = new List<MethodBase>(Guarded()).ToArray();
            PartitionerFreed.Install(harmony);
            harmony.Patch(FindFood(), transpiler: new HarmonyMethod(typeof(FastFoodSearch), nameof(Transpiler)) { priority = Priority.Last });
        }

        static MethodInfo FindFood() => AccessTools.Method(typeof(SolidConsumerMonitor), "FindFood", new[] { typeof(SolidConsumerMonitor.Instance) });

        static MethodInfo GameGather() => AccessTools.Method(typeof(GameScenePartitioner), nameof(GameScenePartitioner.GatherEntries),
            new[] { typeof(int), typeof(int), typeof(int), typeof(int), typeof(ScenePartitionerLayer), typeof(List<ScenePartitionerEntry>) });

        /// The methods another owner's patch makes this tweak stand down (ModOverlaps).
        internal static IEnumerable<MethodBase> Guarded() => new MethodBase[]
        {
            FindFood(),
            GameGather(),
            AccessTools.Method(typeof(ScenePartitioner), nameof(ScenePartitioner.GatherEntries), new[] { typeof(int), typeof(int), typeof(int), typeof(int), typeof(ScenePartitionerLayer), typeof(object), typeof(List<ScenePartitionerEntry>) }),
            AccessTools.Method(typeof(ScenePartitioner), nameof(ScenePartitioner.GatherEntries), new[] { typeof(int), typeof(int), typeof(int), typeof(int), typeof(ScenePartitionerLayer), typeof(object), typeof(List<ScenePartitionerEntry>), typeof(int) }),
            AccessTools.Method(typeof(ScenePartitioner), nameof(ScenePartitioner.Remove)),
            AccessTools.Method(typeof(ScenePartitioner), nameof(ScenePartitioner.Sim1000ms)),
            AccessTools.Method(typeof(Diet), nameof(Diet.GetDietInfo)),
        };

        /// Which patches count: a postfix of FindFood runs after the search as before.
        internal static ProbeRepairPolicy.GuardedKinds KindsOf(MethodBase m) =>
            m.Name == "FindFood" ? ProbeRepairPolicy.GuardedKinds.AllButPostfixes : ProbeRepairPolicy.GuardedKinds.All;

        /// The private `_version` of a BCL collection, which every addition moves (and, for a List,
        /// every other change).
        static Func<T, int> CompileVersion<T>()
        {
            var o = Linq.Expression.Parameter(typeof(T));
            var field = AccessTools.Field(typeof(T), "_version") ?? throw new MissingFieldException(typeof(T).Name + "._version");
            return Linq.Expression.Lambda<Func<T, int>>(Linq.Expression.Field(o, field), o).Compile();
        }

        /// The GatherEntries of the pickupables layer becomes Gather, with the critter.
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var list = new List<CodeInstruction>(instructions);
            var gather = GameGather();
            var layer = AccessTools.Field(typeof(GameScenePartitioner), nameof(GameScenePartitioner.pickupablesLayer));
            int layers = list.FindAll(i => i.LoadsField(layer)).Count;
            int at = layers == 1 ? list.FindIndex(list.FindIndex(i => i.LoadsField(layer)), i => i.Calls(gather)) : -1;
            // Never thrown: Harmony runs this again inside a mod's later Patch of the method, where
            // an exception would fail the mod. A wrong count turns the tweak off at install.
            if (at >= 0)
            {
                list[at].opcode = OpCodes.Call;
                list[at].operand = AccessTools.Method(typeof(FastFoodSearch), nameof(Gather));
                list.Insert(at, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(list[at]));
            }
            TranspilerCounts.Report(Name, original, at >= 0 ? 1 : 0);
            return list;
        }

        static bool Foreign()
        {
            string why = ModStandDown.Active(standDownMods) is { } mod ? $"{mod} is active" : ForeignPatches.Find(guarded, KindsOf);
            if (why == null) return false;
            global::Debug.Log($"{Name}: off ({why})");
            return true;
        }

        /// GameScenePartitioner.GatherEntries on the pickupables layer, for `smi`'s diet.
        static void Gather(GameScenePartitioner game, int x, int y, int width, int height, ScenePartitionerLayer layer, List<ScenePartitionerEntry> gathered, SolidConsumerMonitor.Instance smi)
        {
            if (!off && (Searches++ & 0xFFF) == 0)
            {
                off = Foreign();
                if (verify && Searches > 1) global::Debug.Log($"{Name}: {Searches} searches, {Scans} nodes gone through, {Given} items given, {Wrong} wrong");
            }
            var partitioner = game.partitioner;
            // (No removal yet on this partitioner: PartitionerFreed's records are not its.)
            if (off || Bypass || !ReferenceEquals(PartitionerFreed.Owner, partitioner))
            {
                game.GatherEntries(x, y, width, height, layer, gathered);
                return;
            }
            var nodes = partitioner.nodes;
            if (!ReferenceEquals(owner, partitioner))
            {
                owner = partitioner;
                kept = new Kept[nodes.GetLength(1), nodes.GetLength(2)];
            }
            var diet = smi.diet.consumedTagToInfo;
            Learn(smi.diet, diet);
            int start = gathered.Count, query = ++partitioner.queryId;
            var (y0, y1, x0, x1) = PartitionerWalkCore.WalkedNodes(x, y, width, height, partitioner.nodeSize, nodes.GetLength(1), nodes.GetLength(2));
            for (int i = y0; i < y1; i++)
                for (int j = x0; j < x1; j++)
                {
                    var food = Food(game, nodes[layer.layer, i, j].entries, layer.layer, i, j);
                    for (int k = 0; k < food.Count; k++)
                    {
                        var (handle, tag) = food[k];
                        if (tag.IsValid && !diet.ContainsKey(tag)) continue;
                        if (!game.Lookup(handle, out var e) || e.queryId == query) continue;
                        if (x + width - 1 >= e.x && x <= e.x + e.width - 1 && y + height - 1 >= e.y && y <= e.y + e.height - 1)
                        {
                            e.queryId = query;
                            gathered.Add(e);
                        }
                    }
                }
            Given += gathered.Count - start;
            if (verify) Check(game, x, y, width, height, layer, gathered, start, smi);
        }

        /// Adds a diet's tags to those the nodes' lists are kept for, when it is new or was added to.
        static void Learn(Diet diet, Dictionary<Tag, Diet.Info> infos)
        {
            int now = dietVersion(infos);
            if (diets.TryGetValue(diet, out var read) && read.Value == now) return;
            if (read != null) read.Value = now;
            else diets.Add(diet, new StrongBox<int>(now));
            bool more = false;
            foreach (var tag in infos.Keys) more |= tags.Add(tag);
            if (more) tagsVersion++;
        }

        /// A node's entries that some critter's diet holds, last to first as the game goes through them.
        static List<(Handle Handle, Tag Tag)> Food(GameScenePartitioner game, HybridListHashSet<Handle> entries, int layer, int y, int x)
        {
            PartitionerFreed.DropFreed(entries, layer, y, x);
            var node = kept[y, x] ??= new Kept();
            var list = entries.list;
            int version = listVersion(list);
            // (A removed handle that still looks up may come to name another entry.)
            bool settled = !PartitionerFreed.Removed.TryGetValue((layer, y, x), out var removed) || removed.Count == 0;
            if (settled && ReferenceEquals(node.List, list) && node.Version == version && node.Tags == tagsVersion) return node.Food;
            Scans++;
            node.Food.Clear();
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (!game.Lookup(list[i], out var e)) continue;
                // An entry without an item or a prefab is the game's loop's to meet (an invalid tag).
                var tag = e.obj is Pickupable item && item.KPrefabID is { } id ? id.PrefabTag : Tag.Invalid;
                if (!tag.IsValid || tags.Contains(tag)) node.Food.Add((list[i], tag));
            }
            node.List = settled ? list : null;
            node.Version = version;
            node.Tags = tagsVersion;
            return node.Food;
        }

        static readonly List<ScenePartitionerEntry> all = new();

        /// The game's gather, less what its loop passes over for the diet, against ours.
        static void Check(GameScenePartitioner game, int x, int y, int width, int height, ScenePartitionerLayer layer, List<ScenePartitionerEntry> gathered, int start, SolidConsumerMonitor.Instance smi)
        {
            all.Clear();
            game.GatherEntries(x, y, width, height, layer, all);
            int at = start;
            bool same = true;
            foreach (var e in all)
            {
                if (e.obj is Pickupable item && item.KPrefabID is { } id && smi.diet.GetDietInfo(id.PrefabTag) == null) continue;
                same &= at < gathered.Count && ReferenceEquals(gathered[at], e);
                at++;
            }
            if (same && at == gathered.Count) return;
            if (++Wrong <= 20) global::Debug.Log($"{Name}: {smi.gameObject.name} at {x},{y} was given {gathered.Count - start} items, not the game's {at - start} ({Wrong} wrong)");
        }
    }
}
