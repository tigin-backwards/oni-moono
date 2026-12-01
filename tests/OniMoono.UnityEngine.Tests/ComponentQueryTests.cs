using System;
using System.Collections.Generic;
using OniMoono.Engine;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// Component queries through shared component layouts (Components, ComponentLayout).
    public class ComponentQueryTests : EngineTest
    {
        interface IMarked { }
        class First : MonoBehaviour, IMarked { }
        class Second : MonoBehaviour { }
        class SecondChild : Second, IMarked { }

        [Fact]
        public void QueriesMatchInComponentOrderAndFollowChanges()
        {
            var go = new GameObject("a");
            var first = go.AddComponent<First>();
            var child = go.AddComponent<SecondChild>();
            Assert.Same(first, go.GetComponent<IMarked>());
            Assert.Same(child, go.GetComponent<Second>());
            Assert.Same(child, go.GetComponent(typeof(Second)));
            var all = new List<IMarked>();
            go.GetComponents(all);
            Assert.Equal(new IMarked[] { first, child }, all);
            Assert.Null(go.GetComponent<Light>());

            // A new component list (added, removed) gets its own layout.
            var second = go.AddComponent<Second>();
            var seconds = new List<Second>();
            go.GetComponents(seconds);
            Assert.Equal(new Second[] { child, second }, seconds);
            UnityEngine.Object.DestroyImmediate(first);
            Assert.Same(child, go.GetComponent<IMarked>());
        }

        /// GetComponents<T>() fills an array of exactly the matches: the list query's components,
        /// in its order, a new array each call, and an empty one for no match.
        [Fact]
        public void ArrayQueryMatchesTheListQuery()
        {
            var go = new GameObject("a");
            var first = go.AddComponent<First>();
            var second = go.AddComponent<Second>();
            var child = go.AddComponent<SecondChild>();
            var list = new List<MonoBehaviour>();
            go.GetComponents(list);
            var array = go.GetComponents<MonoBehaviour>();
            Assert.Equal(list.ToArray(), array);
            Assert.Equal(new MonoBehaviour[] { first, second, child }, array);
            Assert.NotSame(array, go.GetComponents<MonoBehaviour>());
            Assert.Equal(new IMarked[] { first, child }, go.GetComponents<IMarked>());
            Assert.Equal(new Second[] { second, child }, first.GetComponents<Second>());
            Assert.Empty(go.GetComponents<Light>());
            UnityEngine.Object.DestroyImmediate(second);
            Assert.Equal(new MonoBehaviour[] { first, child }, go.GetComponents<MonoBehaviour>());
        }

        [Fact]
        public void ObjectsWithTheSameComponentTypesShareMatches()
        {
            var a = new GameObject("a");
            a.AddComponent<First>();
            var b = new GameObject("b");
            var bFirst = b.AddComponent<First>();
            a.GetComponent<First>();
            Assert.Same(bFirst, b.GetComponent<First>());
        }

        [Fact]
        public void TheMatchTableGrowsWithQueryIdsNotWithQueries()
        {
            var go = new GameObject("a");
            go.AddComponent<First>();
            // Many distinct query types on one layout.
            var types = new List<Type>();
            foreach (var t in typeof(Component).Assembly.GetTypes())
                if (typeof(Component).IsAssignableFrom(t) && !t.IsGenericTypeDefinition) types.Add(t);
            foreach (var t in types) go.GetComponent(t);
            var native = go.GameObjectNative;
            // Ids are global: every query type seen so far in the run has one.
            int ids = QueryIds.Count;
            Assert.True(native.Layout.Layout.TableLength <= 2 * Math.Max(ids, types.Count) + 2,
                $"{native.Layout.Layout.TableLength} entries for {types.Count} query types");
        }

        class G1 : MonoBehaviour { }
        class G2 : MonoBehaviour, IMarked { }
        class G3<T> : MonoBehaviour { }
        class G4 : G3<int>, IComparable { public int CompareTo(object o) => 0; }

        /// Stress (oni-moono-crashes#4): many threads asking many query types of shared layouts at
        /// once, with compacting collections between, must give what IsAssignableFrom gives.
        [Fact]
        public void ConcurrentQueriesUnderCompactingCollectionsMatchTheSlowPath()
        {
            var kinds = new[] { typeof(First), typeof(Second), typeof(SecondChild), typeof(G1), typeof(G2), typeof(G3<int>), typeof(G3<string>), typeof(G4) };
            var queries = new List<Type> { typeof(IMarked), typeof(IComparable), typeof(G3<int>), typeof(G3<string>), typeof(G3<>), typeof(object), typeof(IDisposable), typeof(int[]), typeof(Component), typeof(Behaviour) };
            foreach (var t in kinds) queries.Add(t);
            var rng = new System.Random(4);
            var objects = new List<GameObject>();
            for (int i = 0; i < 64; i++)
            {
                var go = new GameObject("s" + i);
                int n = 1 + rng.Next(12);
                for (int k = 0; k < n; k++) go.AddComponent(kinds[rng.Next(kinds.Length)]);
                objects.Add(go);
            }
            var expected = new Dictionary<(GameObject, Type), Component>();
            foreach (var go in objects)
                foreach (var q in queries)
                {
                    Component first = null;
                    foreach (var c in go.GetComponents<Component>()) if (q.IsInstanceOfType(c)) { first = c; break; }
                    expected[(go, q)] = first;
                }
            int wrong = 0;
            var threads = new System.Threading.Thread[8];
            for (int t = 0; t < threads.Length; t++)
            {
                int seed = t;
                threads[t] = new System.Threading.Thread(() =>
                {
                    var r = new System.Random(seed);
                    for (int i = 0; i < 40000; i++)
                    {
                        var go = objects[r.Next(objects.Count)];
                        var q = queries[r.Next(queries.Count)];
                        if (!ReferenceEquals(Components.First(go.GameObjectNative, q), expected[(go, q)])) System.Threading.Interlocked.Increment(ref wrong);
                        if (i % 5000 == 0) GC.Collect(2, GCCollectionMode.Forced, true, true);
                    }
                });
                threads[t].Start();
            }
            foreach (var t in threads) t.Join();
            Assert.Equal(0, wrong);
        }
    }
}
