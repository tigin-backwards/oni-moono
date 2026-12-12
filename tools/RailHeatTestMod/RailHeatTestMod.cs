using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace RailHeatTestMod
{
    /// TEST INFRASTRUCTURE for rail items' heat exchange on and off screen
    /// (tests/e2e/rail-heat-off-screen.yaml): on the early-base fixture, a conveyor loop beside the
    /// base whose far part runs through a cold water bath.
    ///
    ///     top row (y + 1), westward:   R R R R R R R R R R R R R R R      R: rail
    ///     bottom row (y), eastward:    [ A ] R R R R R R R R R R R R      A: bridge, input west
    ///                                  vacuum (x <= X + 4) | cold water (x >= X + 5)
    ///
    /// An item riding the rails is a sim element chunk that exchanges heat with the cell its
    /// transform is in. Hot iron ore enters at the bridge's output, in vacuum, rides the loop
    /// through the bath and is taken off at the tile before the bridge's input, where its
    /// temperature is recorded. The bridge (the loop's source and sink) never moves anything.
    ///
    /// The bath and the vacuum are set again every game tick, so the loop's surroundings stay the
    /// same whatever the items give off. An item's temperature on arrival depends only on which
    /// cells it traveled through, so it must be the same with the loop on screen or off.
    public sealed class Mod : UserMod2
    {
        public override void OnLoad(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(Game), "OnSpawn"), postfix: new HarmonyMethod(typeof(Mod), nameof(GameSpawned)));
            global::Debug.Log("[RailHeatTestMod] loaded");
        }

        static void GameSpawned(Game __instance) => __instance.gameObject.AddComponent<Loop>();
    }

    public sealed class Loop : MonoBehaviour
    {
        // The loop's lower-left tile (the bridge's input; early-base's coordinates, beside the base).
        const int X = 140, Y = 209, W = 14;
        const float ItemMass = 20f, ItemTemperature = 500f, BathTemperature = 283.15f, BathMass = 900f;

        // For the spec (`type:RailHeatTestMod.Loop::Recent`).
        public static bool Ready, Failed;
        public static int Spawned, Arrivals;
        /// The mean temperature (K) of the last ten items to arrive.
        public static float Recent;
        /// The last item's temperature on arrival (K) and its trip (s).
        public static float Last, LastTrip;

        readonly List<int> cells = new List<int>();
        readonly Dictionary<Pickupable, float> riding = new Dictionary<Pickupable, float>();
        readonly Queue<float> recent = new Queue<float>();
        float start = -1, lastBath = -1, nextStatus;
        int stage;

        static int Cell(int x, int y) => Grid.XYToCell(x, y);

        void Update()
        {
            try { Tick(); }
            catch (Exception e)
            {
                if (!Failed) global::Debug.LogWarning("[RailHeatTestMod] stopped: " + e);
                Failed = true;
            }
        }

        static GameObject Build(string id, int x, int y)
        {
            var def = Assets.GetBuildingDef(id);
            return def.Build(Cell(x, y), Orientation.Neutral, null, def.DefaultElements(), 300f, playsound: false);
        }

        void Rail(int x, int y, UtilityConnections connections)
        {
            var go = Build("SolidConduit", x, y);
            go.GetComponent<KAnimGraphTileVisualizer>().UpdateConnections(connections);
            cells.Add(Cell(x, y));
        }

        /// The bath (x >= X + 5) and the vacuum (x <= X + 4) around the loop, set again.
        static void Surroundings()
        {
            for (int x = X - 1; x <= X + W + 1; x++)
                for (int y = Y - 1; y <= Y + 2; y++)
                {
                    if (x >= X + 5) SimMessages.ReplaceElement(Cell(x, y), SimHashes.Water, CellEventLogger.Instance.SandBoxTool, BathMass, BathTemperature);
                    else SimMessages.ReplaceElement(Cell(x, y), SimHashes.Vacuum, CellEventLogger.Instance.SandBoxTool, 0f, 0f);
                }
        }

        void Tick()
        {
            if (Failed || SpeedControlScreen.Instance == null || SpeedControlScreen.Instance.IsPaused || GameClock.Instance == null) return;
            float now = GameClock.Instance.GetTime();
            if (start < 0)
            {
                if (Components.LiveMinionIdentities.Count == 0 || DiscoveredResources.Instance == null) return;
                var world = ClusterManager.Instance.activeWorld;
                if (world.WorldOffset.x + world.WorldSize.x <= X + W + 2 || world.WorldOffset.y + world.WorldSize.y <= Y + 4)
                {
                    global::Debug.LogWarning($"[RailHeatTestMod] not early-base's layout (world {world.WorldOffset} {world.WorldSize})");
                    Failed = true;
                    return;
                }
                start = now;
            }
            float t = now - start;
            var flow = Game.Instance.solidConduitFlow;
            if (stage >= 1 && now >= lastBath + 0.2f)
            {
                lastBath = now;
                Surroundings();
            }
            if (stage == 0 && t >= 1f)
            {
                for (int x = X - 1; x <= X + W + 1; x++)
                    for (int y = Y - 1; y <= Y + 2; y++)
                        if (Grid.Objects[Cell(x, y), (int)ObjectLayer.Building] != null || Grid.Objects[Cell(x, y), (int)ObjectLayer.SolidConduit] != null)
                            throw new InvalidOperationException($"a building at ({x}, {y})");
                Surroundings();
                lastBath = now;
                Build("SolidConduitBridge", X + 1, Y);
                Rail(X + 2, Y, UtilityConnections.Right);
                for (int x = X + 3; x < X + W; x++) Rail(x, Y, UtilityConnections.Left | UtilityConnections.Right);
                Rail(X + W, Y, UtilityConnections.Left | UtilityConnections.Up);
                Rail(X + W, Y + 1, UtilityConnections.Down | UtilityConnections.Left);
                for (int x = X + W - 1; x >= X + 1; x--) Rail(x, Y + 1, UtilityConnections.Left | UtilityConnections.Right);
                Rail(X, Y + 1, UtilityConnections.Right | UtilityConnections.Down);
                Rail(X, Y, UtilityConnections.Up);
                stage = 1;
                return;
            }
            if (stage == 1 && t >= 3f)
            {
                Game.Instance.solidConduitSystem.ForceRebuildNetworks();
                stage = 2;
                return;
            }
            if (stage == 2 && t >= 5f)
            {
                foreach (int cell in cells)
                    if (!flow.HasConduit(cell)) throw new InvalidOperationException($"no rail in the flow at cell {cell}");
                var id = Assets.GetPrefab(SimHashes.IronOre.CreateTag()).GetComponent<KPrefabID>();
                DiscoveredResources.Instance.Discover(id.PrefabTag, DiscoveredResources.GetCategoryForEntity(id));
                stage = 3;
                Ready = true;
                global::Debug.Log($"[RailHeatTestMod] ready: {cells.Count} rail tiles");
            }
            if (stage != 3) return;
            if (now >= nextStatus)
            {
                nextStatus = now + 10f;
                int on = 0;
                foreach (int cell in cells) if (flow.GetContents(cell).pickupableHandle.IsValid()) on++;
                global::Debug.Log($"[RailHeatTestMod] status at {t:F0} s: {Spawned} spawned, {Arrivals} arrived, {on} on the rails");
            }

            // Arrivals: whatever reaches the last tile before the bridge's input is taken off (the
            // flow moves an item a tile a second; the bridge would put it straight back on).
            int exit = Cell(X, Y + 1);
            var contents = flow.GetContents(exit);
            if (contents.pickupableHandle.IsValid())
            {
                var pickupable = flow.GetPickupable(contents.pickupableHandle);
                float temperature = pickupable.PrimaryElement.Temperature;
                riding.TryGetValue(pickupable, out float since);
                riding.Remove(pickupable);
                flow.RemovePickupable(exit);
                Util.KDestroyGameObject(pickupable.gameObject);
                Arrivals++;
                Last = temperature;
                LastTrip = now - since;
                recent.Enqueue(temperature);
                while (recent.Count > 10) recent.Dequeue();
                float sum = 0;
                foreach (float r in recent) sum += r;
                Recent = sum / recent.Count;
                var updater = Singleton<KBatchedAnimUpdater>.Instance;
                bool visible = updater != null && updater.IsChunkVisible(KBatchedAnimUpdater.PosToChunkXY(Grid.CellToPos(Cell(X + W, Y))));
                global::Debug.Log($"[RailHeatTestMod] arrival {Arrivals} at {t.ToString("F1", CultureInfo.InvariantCulture)} s: {temperature.ToString("F2", CultureInfo.InvariantCulture)} K after {LastTrip.ToString("F1", CultureInfo.InvariantCulture)} s, far end {(visible ? "on" : "off")} screen; recent {Recent.ToString("F2", CultureInfo.InvariantCulture)} K");
            }

            // Departures: a hot item at the bridge's output whenever it is free.
            int entry = Cell(X + 2, Y);
            if (!flow.GetContents(entry).pickupableHandle.IsValid())
            {
                var go = ElementLoader.FindElementByHash(SimHashes.IronOre).substance.SpawnResource(Grid.CellToPosCCC(entry, Grid.SceneLayer.Ore), ItemMass, ItemTemperature, byte.MaxValue, 0, prevent_merge: true);
                var item = go.GetComponent<Pickupable>();
                item.absorbable = false;
                flow.AddPickupable(entry, item);
                riding[item] = now;
                Spawned++;
            }
        }
    }
}
