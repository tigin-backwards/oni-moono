using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace SlotWrapTestMod
{
    /// The scene partitioner's version wrap (#134, Klei's r51270) forced within one scan, with the
    /// game's own calls, for tests/e2e/partitioner-slot-quarantine.yaml. Once the colony runs, in
    /// one frame: an entry is added to the fetch-chore layer at a Duplicant's cell and freed (its
    /// handle stays listed in its node until the partitioner's next Sim1000ms), then an entry on
    /// the solid-changed layer is added and freed there 512 times, as a pile of falling debris
    /// does through Pickupable.AddFaller. The game hands the freed slot straight back each time
    /// with its byte version one higher, so the 256th add's handle equals the stale one: a lookup
    /// of the stale handle, and a gather of the fetch-chore layer, find the new entry (`Aliased`,
    /// `GatheredAlias`). With Moono's partitioner-slot-quarantine on, the freed slots wait for the
    /// next scan and no add matches. Either way the stale copy is gone after two scans
    /// (`StaleGone`). `Failed` is set when what happened is not what the player should do: an
    /// alias without the tweak, none with it. With SLOTWRAP_OBSERVE=N the colony first runs N game
    /// seconds while the tweak's held slots are sampled each frame (`HeldMax`, `ReleasedRate`).
    public sealed class Mod : UserMod2
    {
        public override void OnLoad(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(Game), "OnSpawn"), postfix: new HarmonyMethod(typeof(Mod), nameof(GameSpawned)));
            harmony.Patch(AccessTools.Method(typeof(ScenePartitioner), "Sim1000ms"), postfix: new HarmonyMethod(typeof(Driver), nameof(Driver.Swept)));
            global::Debug.Log("[SlotWrap] loaded");
        }

        static void GameSpawned(Game __instance) => __instance.gameObject.AddComponent<Driver>();
    }

    public sealed class Driver : MonoBehaviour
    {
        public const int Cycles = 512;

        public static bool Ready, Done, Failed, Quarantine, Aliased, GatheredAlias, StaleListedBefore, StaleGone;
        /// The add whose handle equalled the stale one (0: none), and the adds that got its slot.
        public static int WrappedAt, SlotReuses, Sweeps;
        static int sweepsAtRepro = -1;
        /// With the tweak: the most slots held in a frame before the repro, and slots let go a game second.
        public static int HeldMax;
        public static float ReleasedRate;
        static readonly float observe = float.TryParse(Environment.GetEnvironmentVariable("SLOTWRAP_OBSERVE"), out var s) ? s : 0f;
        static float observeFrom = -1f;
        static long releasedFrom;
        static PropertyInfo heldP, releasedP, peakP, spilledP;
        static HandleVector<int>.Handle stale;
        static int layer, cell;
        int startFrame;

        public static void Swept() => Sweeps++;

        void Start() => startFrame = Time.frameCount;

        void Update()
        {
            try
            {
                if (Done || GameClock.Instance == null || GameScenePartitioner.Instance == null) return;
                if (!Ready)
                {
                    if (Time.frameCount - startFrame < 30) return;
                    if (observe > 0 && !Observed()) return;
                    Repro();
                    Ready = true;
                    return;
                }
                // Two completed scans after the repro: every node it dirtied has been scanned.
                if (Sweeps - sweepsAtRepro < 2) return;
                StaleGone = !Listed(stale, layer, cell);
                if (!StaleGone) Failed = true;
                Done = true;
                global::Debug.Log($"[SlotWrap] done: stale copy {(StaleGone ? "gone" : "STILL LISTED")} after {Sweeps - sweepsAtRepro} scans; failed {Failed}; "
                    + $"held {Stat(heldP)}, peak {Stat(peakP)}, released {Stat(releasedP)}, spilled {Stat(spilledP)}");
            }
            catch (Exception e)
            {
                global::Debug.LogWarning("[SlotWrap] failed: " + e);
                Failed = true;
                Ready = Done = true;
            }
        }

        static object Stat(PropertyInfo p) => p?.GetValue(null);

        static void Bind()
        {
            if (heldP != null) return;
            var t = Type.GetType("OniMoono.GameTweaks.PartitionerSlotQuarantine, OniMoono.GameTweaks");
            if (t == null) return;
            heldP = t.GetProperty("Held");
            peakP = t.GetProperty("Peak");
            releasedP = t.GetProperty("Released");
            spilledP = t.GetProperty("Spilled");
        }

        /// The colony's own frees for `observe` game seconds: the most slots held at once and
        /// the rate they are let go at.
        static bool Observed()
        {
            Bind();
            float now = GameClock.Instance.GetTime();
            if (observeFrom < 0)
            {
                observeFrom = now;
                releasedFrom = Stat(releasedP) is long r ? r : 0;
                return false;
            }
            if (Stat(heldP) is int held && held > HeldMax) HeldMax = held;
            if (now - observeFrom < observe) return false;
            long released = (Stat(releasedP) is long r2 ? r2 : 0) - releasedFrom;
            ReleasedRate = released / (now - observeFrom);
            global::Debug.Log($"[SlotWrap] observed {now - observeFrom:F1} game s: at most {HeldMax} slots held, {ReleasedRate:F0} let go a game second; peak {Stat(peakP)}, spilled {Stat(spilledP)}");
            return true;
        }

        static void Repro()
        {
            Bind();
            var g = GameScenePartitioner.Instance;
            var quarantine = Type.GetType("OniMoono.GameTweaks.PartitionerSlotQuarantine, OniMoono.GameTweaks");
            Quarantine = quarantine?.GetProperty("Active", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is true;
            var minions = Components.LiveMinionIdentities.Items;
            cell = minions.Count > 0 ? Grid.PosToCell(minions[0]) : Grid.XYToCell(Grid.WidthInCells / 2, Grid.HeightInCells / 2);
            layer = g.fetchChoreLayer.layer;
            object chore = new object(), faller = new object();
            var a = g.Add("SlotWrapTest.FetchChore", chore, cell, g.fetchChoreLayer, (Action<object, object>)null, null);
            stale = a;
            int slot = a.index & 0xFFFFFF;
            g.Free(ref a);
            StaleListedBefore = Listed(stale, layer, cell);
            sweepsAtRepro = Sweeps;
            var gathered = new List<ScenePartitionerEntry>();
            for (int n = 1; n <= Cycles; n++)
            {
                var b = g.Add("SlotWrapTest.Faller", faller, cell, g.solidChangedLayer, (Action<object, object>)null, null);
                if ((b.index & 0xFFFFFF) == slot) SlotReuses++;
                if (b.index == stale.index && WrappedAt == 0)
                {
                    WrappedAt = n;
                    Aliased = g.Lookup(stale, out var entry) && entry.obj == faller;
                    gathered.Clear();
                    g.GatherEntries(Grid.CellToXY(cell).x, Grid.CellToXY(cell).y, 1, 1, g.fetchChoreLayer, gathered);
                    foreach (var e in gathered) if (e.obj == faller) GatheredAlias = true;
                }
                g.Free(ref b);
            }
            // The fetch layer's gather at the end too: the new entry is freed, so nothing may come back.
            gathered.Clear();
            g.GatherEntries(Grid.CellToXY(cell).x, Grid.CellToXY(cell).y, 1, 1, g.fetchChoreLayer, gathered);
            foreach (var e in gathered) if (e.obj == faller || e.obj == chore) Failed = true;
            bool expected = !Quarantine;
            if (Aliased != expected || GatheredAlias != expected || !StaleListedBefore) Failed = true;
            global::Debug.Log($"[SlotWrap] repro at cell {cell}: quarantine {Quarantine}; stale handle {slot}/{(stale.index >> 24) & 0xFF} listed {StaleListedBefore}; "
                + $"{SlotReuses} of {Cycles} adds got its slot; wrapped at add {WrappedAt}; lookup alias {Aliased}; gather alias {GatheredAlias}; failed {Failed}");
        }

        static readonly FieldInfo partitionerF = AccessTools.Field(typeof(GameScenePartitioner), "partitioner");
        static readonly FieldInfo nodesF = AccessTools.Field(typeof(ScenePartitioner), "nodes");
        static readonly FieldInfo nodeSizeF = AccessTools.Field(typeof(ScenePartitioner), "nodeSize");

        /// Whether the handle is in the node list of `layer` that holds `cell`.
        static bool Listed(HandleVector<int>.Handle handle, int layer, int cell)
        {
            var p = (ScenePartitioner)partitionerF.GetValue(GameScenePartitioner.Instance);
            var nodes = (Array)nodesF.GetValue(p);
            int size = (int)nodeSizeF.GetValue(p);
            var xy = Grid.CellToXY(cell);
            object node = nodes.GetValue(layer, Math.Min(xy.y / size, nodes.GetLength(1) - 1), Math.Min(xy.x / size, nodes.GetLength(2) - 1));
            var entries = (HybridListHashSet<HandleVector<int>.Handle>)node.GetType().GetField("entries").GetValue(node);
            return entries.Contains(handle);
        }
    }
}
