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

        static readonly Dictionary<string, int> marks = new Dictionary<string, int>();

        /// Live objects of one Unity type (a full name: `UnityEngine.Material`) since the first
        /// call for that type, which marks the count (and returns 0): how many a window added, in
        /// either player (fix-dig-marker-memory.yaml).
        public static int Growth(string typeName)
        {
            Type type = null;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if ((type = assembly.GetType(typeName, false)) != null) break;
            if (type == null) return -1;
            int count = 0;
            foreach (var o in Resources.FindObjectsOfTypeAll(type))
                if (o != null) count++;
            if (!marks.TryGetValue(typeName, out int mark)) marks[typeName] = mark = count;
            return count - mark;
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

        /// What keeps destroyed objects referenced: from every static field of the loaded
        /// assemblies' types and from every field of every live Unity object, a walk through plain
        /// (non-Unity) objects to at most DEPTH references, stopping at Unity objects. Each
        /// destroyed object reached is put down to the first root field that reached it. Lines
        /// `H static|live TYPE.FIELD=N first=TYPE`, the most first. Slow (seconds to minutes): for
        /// diagnosis only.
        public static string Holders(int depth)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var visited = new HashSet<object>(ReferenceComparer.Instance);
            var held = new Dictionary<string, int>();
            var first = new Dictionary<string, string>();
            void Walk(string root, object value, int left)
            {
                if (value == null || value is string || value is Type || value is MemberInfo || value is Assembly || value is Pointer) return;
                var type = value.GetType();
                if (type.IsPrimitive || type.IsEnum || type.IsPointer) return;
                if (value is Object u)
                {
                    if (u != null || !visited.Add(value)) return; // live: a root of its own
                    held[root] = held.TryGetValue(root, out int n) ? n + 1 : 1;
                    if (!first.ContainsKey(root)) first[root] = type.FullName;
                    return;
                }
                if (!type.IsValueType && !visited.Add(value)) return;
                if (left <= 0) return;
                if (value is Array array)
                {
                    var element = type.GetElementType();
                    if (element.IsPrimitive || element.IsEnum || element == typeof(string) || element.IsPointer || element.IsByRef) return;
                    // Elements CoreCLR cannot box (function pointers: Array.GetValue throws
                    // NotSupportedException) hold no objects either.
                    try { foreach (var item in array) Walk(root, item, left - 1); }
                    catch (NotSupportedException) { }
                    return;
                }
                foreach (var f in Fields(type))
                {
                    object v;
                    try { v = f.GetValue(value); } catch { continue; }
                    Walk(root, v, left - 1);
                }
            }
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                // The game's, the mods' and Moono's statics; reading another's runs its type
                // initializers (Unity's AdaptivePerformance crashes the original player).
                string an = assembly.GetName().Name;
                if (an.StartsWith("Unity") || an.StartsWith("System") || an.StartsWith("Mono") || an == "mscorlib" || an == "netstandard" || an.StartsWith("Microsoft")) continue;
                Type[] types;
                try { types = assembly.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                foreach (var t in types)
                {
                    if (t.ContainsGenericParameters) continue;
                    FieldInfo[] statics;
                    try { statics = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly); } catch { continue; }
                    foreach (var f in statics)
                    {
                        if (f.IsLiteral) continue;
                        object v;
                        try { v = f.GetValue(null); } catch { continue; }
                        Walk("static " + t.FullName + "." + f.Name, v, depth);
                    }
                }
            }
            foreach (var o in Resources.FindObjectsOfTypeAll(typeof(Object)))
            {
                if (o == null) continue;
                visited.Add(o);
                foreach (var f in Fields(o.GetType()))
                {
                    object v;
                    try { v = f.GetValue(o); } catch { continue; }
                    Walk("live " + f.DeclaringType.FullName + "." + f.Name, v, depth);
                }
            }
            var text = new StringBuilder();
            text.Append("M holders depth=").Append(depth).Append(" visited=").Append(visited.Count).Append(" ms=").Append(watch.ElapsedMilliseconds).Append('\n');
            foreach (var kv in held.OrderByDescending(kv => kv.Value).Take(80))
                text.Append("H ").Append(kv.Key).Append('=').Append(kv.Value).Append(" first=").Append(first[kv.Key]).Append('\n');
            Debug.Log($"LeakProbe: holders: {held.Values.Sum()} destroyed objects under {held.Count} root fields, {watch.ElapsedMilliseconds} ms");
            return text.ToString();
        }

        static readonly Dictionary<Type, FieldInfo[]> fieldsOf = new Dictionary<Type, FieldInfo[]>();

        static FieldInfo[] Fields(Type type)
        {
            if (fieldsOf.TryGetValue(type, out var found)) return found;
            var list = new List<FieldInfo>();
            for (var t = type; t != null && t != typeof(object); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    var ft = f.FieldType;
                    if (ft.IsPrimitive || ft.IsEnum || ft == typeof(string) || ft.IsPointer || ft == typeof(IntPtr)) continue;
                    list.Add(f);
                }
            return fieldsOf[type] = list.ToArray();
        }

        sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }
    }
}
