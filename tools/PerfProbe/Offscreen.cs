using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using UnityEngine;

namespace PerfProbe
{
    /// TEST INFRASTRUCTURE: `offscreen.txt` beside the probe (its first word: how many 600-frame
    /// windows, 3 by default; a second word: the margin in cells around the camera that still
    /// counts as on screen, 4 by default). How much of the visual systems' per-frame work is for
    /// objects outside the camera's view. Each window logs:
    /// - `PERF offscreen view`: the camera's rectangle in cells, and the game's animation
    ///   visibility rectangle (Grid.GetVisibleCellRangeInActiveWorld, rounded out to the
    ///   updater's 32-cell chunks).
    /// - `PERF offscreen anim`: the animation updater's lists by kind (visible and on screen,
    ///   visible in a chunk in view but off screen, not visible), the calls and wall time of
    ///   KBatchedAnimController.UpdateAnim by the same kinds (prefix/postfix timed), and the
    ///   batch dirty marks (KAnimBatch.SetDirty) by kind.
    /// - `PERF offscreen events`: AnimEventManager's playing entries by their controller's kind.
    /// - census lines for the trackers, status item icons, name labels, particle systems, pipes
    ///   and rails in and out of view, and the scripts with a per-frame method by type.
    static class Offscreen
    {
        static Rect view;
        static float margin = 4f;
        static bool timing;
        static readonly long[] calls = new long[3], ticks = new long[3], dirty = new long[3];

        public static void Install(Harmony harmony, string path)
        {
            var file = System.IO.Path.Combine(path, "offscreen.txt");
            if (!System.IO.File.Exists(file)) return;
            var words = System.IO.File.ReadAllText(file).Split(new[] { ' ', '\n', '\r' }, System.StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 1) margin = float.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture);
            harmony.Patch(AccessTools.Method(typeof(KBatchedAnimController), "UpdateAnim"),
                prefix: new HarmonyMethod(typeof(Offscreen), nameof(Begin)), postfix: new HarmonyMethod(typeof(Offscreen), nameof(End)));
            harmony.Patch(AccessTools.Method(typeof(KAnimBatch), "SetDirty"), prefix: new HarmonyMethod(typeof(Offscreen), nameof(Dirty)));
        }

        static int Kind(KAnimControllerBase c)
        {
            if (c is KBatchedAnimController b && !b.IsVisible()) return 2;
            return OnScreen(c.transform.GetPosition()) ? 0 : 1;
        }

        static bool OnScreen(Vector3 p) => p.x >= view.xMin - margin && p.x <= view.xMax + margin && p.y >= view.yMin - margin && p.y <= view.yMax + margin;

        static void Begin(KBatchedAnimController __instance, out long __state)
        {
            if (!timing) { __state = -1; return; }
            int k = Kind(__instance);
            __state = ((long)k << 60) | Stopwatch.GetTimestamp();
        }

        static void End(long __state)
        {
            if (__state < 0) return;
            long now = Stopwatch.GetTimestamp();
            int k = (int)(__state >> 60);
            calls[k]++;
            ticks[k] += now - (__state & ((1L << 60) - 1));
        }

        static void Dirty(KAnimConverter.IAnimConverter controller)
        {
            if (!timing) return;
            if (controller is KAnimControllerBase c && c != null) dirty[Kind(c)]++;
            else dirty[0]++;
        }

        static void UpdateView()
        {
            var cam = Camera.main;
            float z = cam.transform.position.z;
            var bl = cam.ViewportToWorldPoint(new Vector3(0f, 0f, -z));
            var tr = cam.ViewportToWorldPoint(new Vector3(1f, 1f, -z));
            view = Rect.MinMaxRect(bl.x, bl.y, tr.x, tr.y);
        }

        public static IEnumerator Run(string path)
        {
            var words = System.IO.File.ReadAllText(path).Split(new[] { ' ', '\n', '\r' }, System.StringSplitOptions.RemoveEmptyEntries);
            int windows = words.Length > 0 ? int.Parse(words[0]) : 3;
            for (int i = 0; i < 900; i++) yield return null;
            var updater = Singleton<KBatchedAnimUpdater>.Instance;
            var updateList = Traverse.Create(updater).Field("updateList").GetValue<List<KBatchedAnimController>>();
            var alwaysList = Traverse.Create(updater).Field("alwaysUpdateList").GetValue<List<KBatchedAnimController>>();
            double ms = 1000.0 / Stopwatch.Frequency;
            for (int w = 0; w < windows; w++)
            {
                System.Array.Clear(calls, 0, 3); System.Array.Clear(ticks, 0, 3); System.Array.Clear(dirty, 0, 3);
                var lists = new long[3]; long always = 0, moving = 0, offscreenUpdate = 0, samples = 0;
                timing = true;
                for (int i = 0; i < 600; i++)
                {
                    UpdateView();
                    if (i % 60 == 0)
                    {
                        samples++;
                        always += alwaysList.Count;
                        foreach (var c in updateList)
                        {
                            if (c == null) continue;
                            lists[Kind(c)]++;
                            if (c.IsMoving) moving++;
                            if (c.visibilityType == KAnimControllerBase.VisibilityType.OffscreenUpdate) offscreenUpdate++;
                        }
                    }
                    yield return null;
                }
                timing = false;
                Grid.GetVisibleCellRangeInActiveWorld(out var vmin, out var vmax);
                Debug.Log($"PERF offscreen view window {w}: camera cells x {view.xMin:F0}..{view.xMax:F0} y {view.yMin:F0}..{view.yMax:F0} ({view.width:F0}x{view.height:F0}), margin {margin}; anim visibility range x {vmin.x / 32 * 32}..{vmax.x / 32 * 32 + 31} y {vmin.y / 32 * 32}..{vmax.y / 32 * 32 + 31} (cells {vmin}..{vmax}), ortho {Camera.main.orthographicSize:F1}, {Screen.width}x{Screen.height}");
                Debug.Log($"PERF offscreen anim window {w}: update list (mean) on {lists[0] / (double)samples:F0}, margin {lists[1] / (double)samples:F0}, hidden {lists[2] / (double)samples:F0} (moving {moving / (double)samples:F0}, OffscreenUpdate {offscreenUpdate / (double)samples:F0}), always list {always / (double)samples:F0}; " +
                    $"UpdateAnim calls a frame on {calls[0] / 600.0:F0} {ticks[0] * ms / 600:F3} ms, margin {calls[1] / 600.0:F0} {ticks[1] * ms / 600:F3} ms, hidden {calls[2] / 600.0:F0} {ticks[2] * ms / 600:F3} ms; " +
                    $"batch SetDirty a frame on {dirty[0] / 600.0:F0}, margin {dirty[1] / 600.0:F0}, hidden {dirty[2] / 600.0:F0}");
                Census(w);
                yield return Churn(w);
            }
        }

        static readonly Dictionary<KAnimBatch, uint> lastUpdates = new Dictionary<KAnimBatch, uint>();

        /// The batches whose instance texture changed between two consecutive frames.
        static IEnumerator Churn(int w)
        {
            var bm = KAnimBatchManager.Instance();
            var sets = Traverse.Create(bm).Field("activeBatchSets").GetValue<IList>();
            var before = new Dictionary<KAnimBatch, uint>();
            foreach (BatchSet set in sets)
                for (int i = 0; i < set.batchCount; i++) { var b = set.GetBatch(i); if (b.dataTex != null) before[b] = b.dataTex.texture.updateCount; }
            yield return null;
            int changed = 0, seen = 0, slots = 0;
            foreach (BatchSet set in sets)
                for (int i = 0; i < set.batchCount; i++)
                {
                    var b = set.GetBatch(i);
                    if (b.dataTex == null || !before.TryGetValue(b, out var u)) continue;
                    seen++;
                    if (u != b.dataTex.texture.updateCount) { changed++; slots += b.size; }
                }
            Debug.Log($"PERF offscreen churn window {w}: batches with an instance texture applied in one frame {changed} of {seen} ({slots} slots)");
        }

        static void Census(int w)
        {
            // Animation events: the playing entries, by their controller's kind.
            var aem = Singleton<AnimEventManager>.Instance;
            var ev = new long[4];
            foreach (var field in new[] { "eventData", "uiEventData" })
            {
                var vec = Traverse.Create(aem).Field(field).GetValue();
                if (vec == null) continue;
                var list = Traverse.Create(vec).Method("GetDataList").GetValue<List<AnimEventManager.EventPlayerData>>();
                foreach (var e in list)
                {
                    if (e.controller == null) { ev[3]++; continue; }
                    if (e.mode == KAnim.PlayMode.Paused) { ev[3]++; continue; }
                    ev[Kind(e.controller)]++;
                }
            }
            Debug.Log($"PERF offscreen events window {w}: playing entries on {ev[0]}, margin {ev[1]}, hidden {ev[2]}, paused or gone {ev[3]}");

            // Animation batch draws (KAnimBatchManager.Render draws every non-empty active batch of
            // the batch sets in view; the group mesh's bounds are infinite, so none is culled): by
            // the distance of the nearest of a batch's controllers from the camera's rectangle.
            var bm = KAnimBatchManager.Instance();
            var sets = Traverse.Create(bm).Field("activeBatchSets").GetValue<IList>();
            var near = new long[6]; var overrides = new long[6]; long draws = 0, controllers = 0, updatedDraws = 0, slots = 0;
            // The batches whose instance texture was applied since the last frame (one frame apart).
            lastUpdates.Clear();
            foreach (BatchSet set in sets)
                for (int i = 0; i < set.batchCount; i++)
                {
                    var b = set.GetBatch(i);
                    if (b.size == 0 || !b.active || b.materialType == KAnimBatchGroup.MaterialType.UI) continue;
                    draws++;
                    float best = float.MaxValue;
                    foreach (var c in b.Controllers)
                    {
                        if (!(c is KAnimControllerBase k) || k == null) continue;
                        controllers++;
                        var p = k.transform.GetPosition();
                        float dx = Mathf.Max(0f, Mathf.Max(view.xMin - p.x, p.x - view.xMax));
                        float dy = Mathf.Max(0f, Mathf.Max(view.yMin - p.y, p.y - view.yMax));
                        best = Mathf.Min(best, Mathf.Max(dx, dy));
                    }
                    int cls = best <= 0f ? 0 : best <= 4f ? 1 : best <= 8f ? 2 : best <= 16f ? 3 : best < float.MaxValue ? 4 : 5;
                    near[cls]++;
                    if (b.symbolOverrideInfoTex != null) overrides[cls]++;
                    uint uc = b.dataTex.texture.updateCount;
                    if (lastUpdates.TryGetValue(b, out var prev) && prev != uc) updatedDraws++;
                    lastUpdates[b] = uc;
                    slots += b.size;
                }
            Debug.Log($"PERF offscreen batches window {w}: batch sets {sets.Count}, draws {draws} ({controllers} controllers, {slots} slots); nearest controller from the view: inside {near[0]}, <=4 cells {near[1]}, <=8 {near[2]}, <=16 {near[3]}, farther {near[4]}, none {near[5]}; with an override texture: {overrides[0]}, {overrides[1]}, {overrides[2]}, {overrides[3]}, {overrides[4]}");

            // Trackers (meters and held items following a parent's symbol).
            var tr = new long[4];
            foreach (var t in Object.FindObjectsByType<KBatchedAnimTracker>(FindObjectsSortMode.None))
            {
                if (!t.isActiveAndEnabled) { tr[3]++; continue; }
                var c = t.controller;
                if (c == null) { tr[3]++; continue; }
                tr[Kind(c)]++;
            }
            Debug.Log($"PERF offscreen trackers window {w}: enabled on {tr[0]}, margin {tr[1]}, hidden {tr[2]}, disabled or no controller {tr[3]}");

            // Status item icons.
            var sir = Game.Instance.statusItemRenderer;
            int entryCount = Traverse.Create(sir).Field("entryCount").GetValue<int>();
            var visibleEntries = Traverse.Create(sir).Field("visibleEntries").GetValue<IList>();
            Debug.Log($"PERF offscreen statusicons window {w}: entries {entryCount}, drawn {visibleEntries?.Count}");

            // Particle systems.
            var ps = new long[3];
            foreach (var p in Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None))
            {
                if (!p.gameObject.activeInHierarchy) continue;
                if (!p.isPlaying) { ps[2]++; continue; }
                ps[OnScreen(p.transform.position) ? 0 : 1]++;
            }
            Debug.Log($"PERF offscreen particles window {w}: playing on {ps[0]}, off {ps[1]}, stopped {ps[2]}");

            // Pipes and rails.
            foreach (var (name, flow) in new (string, object)[] { ("liquid", Game.Instance.liquidConduitFlow), ("gas", Game.Instance.gasConduitFlow) })
            {
                var soa = Traverse.Create(flow).Field("soaInfo").GetValue();
                int n = Traverse.Create(soa).Property("NumEntries").GetValue<int>();
                int on = 0;
                var getCell = AccessTools.Method(soa.GetType(), "GetCell");
                for (int i = 0; i < n; i++)
                {
                    int cell = (int)getCell.Invoke(soa, new object[] { i });
                    if (OnScreen(Grid.CellToPosCCC(cell, Grid.SceneLayer.Building))) on++;
                }
                Debug.Log($"PERF offscreen pipes {name} window {w}: conduits {n}, on screen {on}");
            }

            // Scripts with a per-frame method, by type, in and out of view (the top 25 by count).
            var byType = new Dictionary<System.Type, long[]>();
            foreach (var mb in Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
            {
                if (mb == null || !mb.isActiveAndEnabled) continue;
                var type = mb.GetType();
                if (!byType.TryGetValue(type, out var a))
                {
                    bool has = false;
                    for (var t = type; t != null && t != typeof(MonoBehaviour) && !has; t = t.BaseType)
                        foreach (var m in new[] { "Update", "LateUpdate", "FixedUpdate" })
                            if (t.GetMethod(m, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly, null, System.Type.EmptyTypes, null) != null) { has = true; break; }
                    byType[type] = a = has ? new long[2] : null;
                }
                if (a == null) continue;
                bool worldSpace = mb.transform is not RectTransform;
                if (!worldSpace) continue;
                a[OnScreen(mb.transform.position) ? 0 : 1]++;
            }
            var rows = new List<KeyValuePair<System.Type, long[]>>();
            foreach (var kv in byType) if (kv.Value != null) rows.Add(kv);
            rows.Sort((x, y) => (y.Value[0] + y.Value[1]).CompareTo(x.Value[0] + x.Value[1]));
            for (int i = 0; i < System.Math.Min(25, rows.Count); i++)
                Debug.Log($"PERF offscreen scripts window {w}: {rows[i].Key.FullName} on {rows[i].Value[0]} off {rows[i].Value[1]}");
        }
    }
}
