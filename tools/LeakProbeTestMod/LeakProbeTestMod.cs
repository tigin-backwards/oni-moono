using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using KMod;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LeakProbeTestMod
{
    public sealed class Mod : UserMod2
    {
        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            Debug.Log("LeakProbe: installed");
        }
    }

    /// A census of every live Unity object, by type, through public API only, so that it reads
    /// the same way in the original player and in ours (tests/e2e/leak-*.yaml): a spec reads
    /// `type:LeakProbeTestMod.Census::Take("NAME", true)` at each window's ends, and
    /// scripts/leak-report.py compares how each type grows in the two players.
    ///
    /// The result is one text, a line per entry:
    /// - `M name=NAME game=S frame=N real=S heap_before=B heap=B gc0=N gc1=N gc2=N objects=N ms=N`:
    ///   the game's clock (GameClock), Time.frameCount, real time, GC.GetTotalMemory before and
    ///   after the collection (`gc: true` collects fully first, as no game code may: a test probe
    ///   only), the collection counts, the objects counted and how long the census took;
    /// - `T TYPE=N`: live objects of one type (Resources.FindObjectsOfTypeAll(Object)), the type's
    ///   full name followed by ` (asset)` for one loaded from a file (a positive instance id) and,
    ///   for a component or GameObject, ` (orphan)` when its GameObject is gone (only ours can
    ///   have such), ` (no scene)` for a prefab's and ` (inactive)` when not active in the
    ///   hierarchy;
    /// - in ours, the engine's own lines (OniMoono.Engine.ObjectCensus.Probe): `D TYPE=N`, the
    ///   destroyed objects something still references (with ONI_OBJECT_DESTROYED=1), and
    ///   `X NAME=VALUE` totals.
    public static class Census
    {
        static readonly MethodInfo engineProbe = FindEngineProbe();

        static MethodInfo FindEngineProbe()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType("OniMoono.Engine.ObjectCensus", false);
                var method = type?.GetMethod("Probe", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (method != null) return method;
            }
            return null;
        }

        public static string Take(string name, bool gc)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            long before = GC.GetTotalMemory(false);
            if (gc)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            long heap = GC.GetTotalMemory(false);
            var counts = new Dictionary<string, int>();
            var all = Resources.FindObjectsOfTypeAll(typeof(Object));
            foreach (var o in all)
            {
                if (o == null) continue;
                string key = o.GetType().FullName + (o.GetInstanceID() > 0 ? " (asset)" : "") + Where(o);
                counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
            }
            string engine = null;
            if (engineProbe != null)
            {
                try { engine = (string)engineProbe.Invoke(null, null); }
                catch (Exception e) { engine = "X probe_error=" + (e.InnerException ?? e).GetType().Name; }
            }
            double game = GameClock.Instance != null ? GameClock.Instance.GetTime() : -1;
            var text = new StringBuilder();
            text.Append("M name=").Append(name)
                .Append(" game=").Append(game.ToString("F1", System.Globalization.CultureInfo.InvariantCulture))
                .Append(" frame=").Append(Time.frameCount)
                .Append(" real=").Append(Time.realtimeSinceStartup.ToString("F1", System.Globalization.CultureInfo.InvariantCulture))
                .Append(" heap_before=").Append(before)
                .Append(" heap=").Append(heap)
                .Append(" gc0=").Append(GC.CollectionCount(0))
                .Append(" gc1=").Append(GC.CollectionCount(1))
                .Append(" gc2=").Append(GC.CollectionCount(2))
                .Append(" objects=").Append(all.Length)
                .Append(" ms=").Append(watch.ElapsedMilliseconds)
                .Append('\n');
            foreach (var kv in counts.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                text.Append("T ").Append(kv.Key).Append('=').Append(kv.Value).Append('\n');
            if (!string.IsNullOrEmpty(engine)) text.Append(engine).Append('\n');
            Debug.Log($"LeakProbe: census {name}: {all.Length} objects, heap {heap >> 20} MB, {watch.ElapsedMilliseconds} ms");
            return text.ToString();
        }

        static string Where(Object o)
        {
            GameObject go;
            if (o is Component c)
            {
                try { go = c.gameObject; }
                catch (Exception) { return " (orphan)"; }
                if (go == null) return " (orphan)";
            }
            else if (o is GameObject g) go = g;
            else return "";
            if (!go.scene.IsValid()) return " (no scene)";
            return go.activeInHierarchy ? "" : " (inactive)";
        }
    }
}
