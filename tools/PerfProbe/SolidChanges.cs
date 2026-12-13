using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace PerfProbe
{
    /// TEST INFRASTRUCTURE: `solid.txt` beside the probe: the frame-time spike after a change to
    /// a cell's solidity, navigation or building layer, the same in both players. Once the colony
    /// is up and `settle` seconds have passed, the probe makes a change every `interval` seconds,
    /// cycling through the kinds in `ops` (`dig`: a natural solid cell by the printing pod made
    /// vacuum, put back the next time; `ladder`, `tile`, `pipe`: the building made complete in an
    /// open cell by the pod, removed the next time), `count` changes in all. For each it logs
    /// `PERF solid OP f# base MS ms, worst MS ms (+N frames later), timed: NAME MS ...`: the
    /// median frame of the second before, the worst frame of the `window` seconds after, and the
    /// time of the methods named by `time Type Method` lines in that worst frame and in their own worst frame of the window (`WORST/PEAK`) (nested types as
    /// Outer+Inner; every overload; main thread only).
    static class SolidChanges
    {
        static readonly Dictionary<MethodBase, int> index = new Dictionary<MethodBase, int>();
        static readonly List<string> names = new List<string>();
        static long[] frameTicks = new long[0];
        static int[] depth = new int[0];
        static long[] started = new long[0];

        static void Begin(MethodBase __originalMethod)
        {
            if (!Game.IsOnMainThread() || !index.TryGetValue(__originalMethod, out int i)) return;
            if (depth[i]++ == 0) started[i] = Stopwatch.GetTimestamp();
        }

        static void End(MethodBase __originalMethod)
        {
            if (!Game.IsOnMainThread() || !index.TryGetValue(__originalMethod, out int i)) return;
            if (--depth[i] == 0) frameTicks[i] += Stopwatch.GetTimestamp() - started[i];
            if (depth[i] < 0) depth[i] = 0;
        }

        static string Arg(string[] lines, string key, string fallback)
        {
            foreach (var line in lines)
            {
                var w = line.Trim().Split(new[] { ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
                if (w.Length >= 2 && w[0] == key) return string.Join(" ", w, 1, w.Length - 1);
            }
            return fallback;
        }

        static float F(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

        public static IEnumerator Run(string path)
        {
            var lines = System.IO.File.ReadAllLines(path);
            float settle = F(Arg(lines, "settle", "40")), interval = F(Arg(lines, "interval", "4")), window = F(Arg(lines, "window", "2.5"));
            int count = (int)F(Arg(lines, "count", "24"));
            var ops = Arg(lines, "ops", "dig ladder tile pipe").Split(' ');
            var harmony = new Harmony("PerfProbe.SolidChanges");
            var begin = new HarmonyMethod(typeof(SolidChanges), nameof(Begin)) { priority = Priority.First };
            var end = new HarmonyMethod(typeof(SolidChanges), nameof(End)) { priority = Priority.Last };
            foreach (var line in lines)
            {
                var w = line.Trim().Split(new[] { ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
                if (w.Length != 3 || w[0] != "time") continue;
                var type = AccessTools.TypeByName(w[1]);
                if (type == null) { UnityEngine.Debug.Log($"PERF solid: no type {w[1]}"); continue; }
                int slot = names.Count;
                names.Add(w[1] + "." + w[2]);
                foreach (var m in AccessTools.GetDeclaredMethods(type))
                    if (m.Name == w[2] && m.GetMethodBody() != null && !m.ContainsGenericParameters)
                    {
                        try { harmony.Patch(m, prefix: begin, finalizer: null, postfix: end); index[m] = slot; }
                        catch (System.Exception e) { UnityEngine.Debug.Log($"PERF solid: {w[1]}.{w[2]} not patched: {e.Message}"); }
                    }
            }
            frameTicks = new long[names.Count];
            depth = new int[names.Count];
            started = new long[names.Count];

            while (Game.Instance == null) yield return null;
            float until = Time.realtimeSinceStartup + settle;
            while (Time.realtimeSinceStartup < until) yield return null;

            var pod = Components.Telepads.Count > 0 ? Grid.PosToCell(Components.Telepads[0]) : Grid.PosToCell(Components.LiveMinionIdentities[0]);
            // `target critters`: by the critter that shares its cavity with the most others, not the pod.
            if (Arg(lines, "target", "pod") == "critters")
            {
                CavityInfo best = null;
                foreach (var cav in Traverse.Create(Game.Instance.roomProber).Field("cavityInfos").Method("GetDataList").GetValue<List<CavityInfo>>())
                    if (cav != null && cav.creatures != null && (best == null || cav.creatures.Count > best.creatures.Count)) best = cav;
                if (best != null && best.creatures.Count > 0)
                {
                    pod = Grid.PosToCell(best.creatures[0]);
                    UnityEngine.Debug.Log($"PERF solid target: cavity of {best.NumCells} cells, {best.creatures.Count} creatures, {best.buildings.Count} buildings, {best.plants.Count} plants, room {best.room?.roomType?.Id}");
                }
            }
            // `spawn N PREFAB`: N more of the critter where the changes go (a colony with thousands of
            // critters in one cavity), 250 a frame, then `settle` seconds again.
            var spawn = Arg(lines, "spawn", "").Split(' ');
            if (spawn.Length == 2)
            {
                int want = int.Parse(spawn[0]);
                var prefab = Assets.GetPrefab(spawn[1]);
                var at = Grid.CellToPosCBC(pod, Grid.SceneLayer.Creatures);
                for (int i = 0; i < want; i++)
                {
                    GameUtil.KInstantiate(prefab, at, Grid.SceneLayer.Creatures).SetActive(true);
                    if (i % 250 == 249) yield return null;
                }
                UnityEngine.Debug.Log($"PERF solid spawned {want} {spawn[1]} at {pod}");
                until = Time.realtimeSinceStartup + settle;
                while (Time.realtimeSinceStartup < until) yield return null;
            }
            int world = Grid.WorldIdx[pod];
            var digCells = new List<int>();
            var openCells = new List<int>();
            for (int r = 1; r < 60 && (digCells.Count < 8 || openCells.Count < 8); r++)
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dy)) != r) continue;
                        int c = Grid.OffsetCell(pod, dx, dy);
                        if (!Grid.IsValidCellInWorld(c, world)) continue;
                        bool free = Grid.Objects[c, (int)ObjectLayer.Building] == null && Grid.Objects[c, (int)ObjectLayer.FoundationTile] == null
                            && Grid.Objects[c, (int)ObjectLayer.GasConduit] == null && Grid.Objects[c, (int)ObjectLayer.LadderTile] == null && !Grid.Foundation[c];
                        if (!free) continue;
                        if (Grid.Solid[c] && Grid.Element[c].IsSolid && Grid.Element[c].hardness < 255
                            && (!Grid.Solid[Grid.CellAbove(c)] || !Grid.Solid[Grid.CellBelow(c)] || !Grid.Solid[Grid.CellLeft(c)] || !Grid.Solid[Grid.CellRight(c)]))
                        { if (digCells.Count < 8) digCells.Add(c); }
                        else if (!Grid.Solid[c] && Grid.Element[c].IsGas && Grid.IsValidCell(Grid.CellBelow(c)) && !Grid.Solid[Grid.CellAbove(c)])
                        { if (openCells.Count < 8) openCells.Add(c); }
                    }
            UnityEngine.Debug.Log($"PERF solid start f{Time.frameCount} pod {pod} world {world} dig cells {string.Join(",", digCells)} open cells {string.Join(",", openCells)}");

            var frames = new List<float>();
            var dug = new Dictionary<int, (SimHashes Element, float Mass, float Temperature)>();
            var built = new Dictionary<string, GameObject>();
            int nOps = 0;
            for (int n = 0; n < count; n++)
            {
                string op = ops[n % ops.Length];
                // The second before: its median frame.
                frames.Clear();
                float last = Time.realtimeSinceStartup, stop = last + 1f;
                while (Time.realtimeSinceStartup < stop)
                {
                    yield return null;
                    float now = Time.realtimeSinceStartup;
                    frames.Add(now - last);
                    last = now;
                }
                frames.Sort();
                float baseMs = frames[frames.Count / 2] * 1000f;

                string what;
                int k = (nOps++ / ops.Length) / 2;
                if (op == "dig")
                {
                    int c = digCells[k % digCells.Count];
                    if (dug.TryGetValue(c, out var was))
                    {
                        SimMessages.ReplaceElement(c, was.Element, null, was.Mass, was.Temperature);
                        dug.Remove(c);
                        what = $"fill {c}";
                    }
                    else
                    {
                        dug[c] = (Grid.Element[c].id, Grid.Mass[c], Grid.Temperature[c]);
                        SimMessages.ReplaceElement(c, SimHashes.Vacuum, null, 0f, 0f);
                        what = $"dig {c} ({Grid.Element[c].id})";
                    }
                }
                else
                {
                    string prefab = op == "ladder" ? "Ladder" : op == "tile" ? "Tile" : op == "pipe" ? "GasConduit" : op;
                    int c = openCells[(k + System.Array.IndexOf(ops, op)) % openCells.Count];
                    if (built.TryGetValue(op, out var go) && go != null)
                    {
                        built.Remove(op);
                        var d = go.GetComponent<Deconstructable>();
                        if (d != null) d.ForceDestroyAndGetMaterials(); else Util.KDestroyGameObject(go);
                        what = $"remove {prefab}";
                    }
                    else
                    {
                        var def = Assets.GetBuildingDef(prefab);
                        var made = def.Build(c, Orientation.Neutral, null, def.DefaultElements(), 293.15f, false, GameClock.Instance.GetTime());
                        if (made != null) built[op] = made;
                        what = $"build {prefab} {c}";
                    }
                }
                System.Array.Clear(frameTicks, 0, frameTicks.Length);
                float worst = 0f;
                int worstAt = 0, f = 0;
                long[] worstTicks = new long[frameTicks.Length];
                long[] peakTicks = new long[frameTicks.Length];
                last = Time.realtimeSinceStartup;
                stop = last + window;
                while (Time.realtimeSinceStartup < stop)
                {
                    yield return null;
                    float now = Time.realtimeSinceStartup;
                    f++;
                    if (now - last > worst)
                    {
                        worst = now - last;
                        worstAt = f;
                        System.Array.Copy(frameTicks, worstTicks, frameTicks.Length);
                    }
                    for (int i = 0; i < frameTicks.Length; i++) if (frameTicks[i] > peakTicks[i]) peakTicks[i] = frameTicks[i];
                    System.Array.Clear(frameTicks, 0, frameTicks.Length);
                    last = now;
                }
                var timed = new System.Text.StringBuilder();
                for (int i = 0; i < names.Count; i++)
                    if (worstTicks[i] > 0 || peakTicks[i] > 0) timed.Append($" {names[i]} {worstTicks[i] * 1000.0 / Stopwatch.Frequency:F2}/{peakTicks[i] * 1000.0 / Stopwatch.Frequency:F2}");
                UnityEngine.Debug.Log($"PERF solid {op} f{Time.frameCount} {what}: base {baseMs:F1} ms, worst {worst * 1000f:F1} ms (+{worstAt} frames of {f}), timed:{timed}");
                float wait = Time.realtimeSinceStartup + System.Math.Max(0f, interval - 1f - window);
                while (Time.realtimeSinceStartup < wait) yield return null;
            }
            UnityEngine.Debug.Log("PERF solid done");
        }
    }
}
