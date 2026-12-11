// UnityEngine.Object equality (lines "OE <case> = <result>"): ==, !=, Equals, GetHashCode and
// GetInstanceID for C# null, live, Destroy()ed this frame (pending), destroyed (Destroy carried
// out, and DestroyImmediate) and never-created (`new` MonoBehaviour) objects, and what List,
// HashSet and Dictionary do with two different destroyed objects. Unity's documentation says
// only that a destroyed object compares equal to null; this measures the rest.
//
// Run alone with PROBE_SCENARIO=objequality (10 s into the main menu); it ends with an
// ObjectEqualityProbeDone canvas. tests/e2e/probe-objequality.yaml; diff the players' OE lines.
// ObjectEqualityTests encodes what it measured (U60 766861, Linux, 2026-12-10): of two non-null
// references, only the same object is equal, alive or destroyed (two `new` MonoBehaviours are
// not); GetHashCode is the identity hash, not the instance id; GetInstanceID is 0 once destroyed.
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SemanticsProbe
{
    public class OeBehaviour : MonoBehaviour { }

    public class OeAsset : ScriptableObject { }

    public class ObjectEquality : MonoBehaviour
    {
        static void L(string s) => Rec.Log("OE " + s);

        static void T(string name, System.Func<object> f)
        {
            string r;
            try { r = f() is object v ? v.ToString() : "null"; }
            catch (System.Exception e) { r = e.GetType().Name; }
            L(name + " = " + r);
        }

        static void Pair(string label, Object x, Object y)
        {
            T(label + " ==", () => x == y);
            T(label + " !=", () => x != y);
            T(label + " Equals", () => x.Equals(y));
            T(label + " Equals(object)", () => ((object)x).Equals((object)y));
        }

        IEnumerator Start()
        {
            yield return new WaitForSeconds(10f);
            GameObject nul = null;
            var a = new GameObject("OE-A");
            var b = new GameObject("OE-B");
            var c = new GameObject("OE-C");
            var ca = a.AddComponent<OeBehaviour>();
            var cb = b.AddComponent<OeBehaviour>();
            int hashA = a.GetHashCode(), idA = a.GetInstanceID();
            T("live hash is instance id", () => hashA == idA);
            T("live hash is identity hash", () => hashA == System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(a));
            Pair("live A,A", a, a);
            Pair("live A,B", a, b);
            Pair("live A,C#null", a, nul);
            T("C#null == C#null", () => nul == (Object)null);
            T("live A Equals(null)", () => a.Equals(null));
            T("live A Equals(string)", () => a.Equals("OE-A"));

            Destroy(a);
            Destroy(b);
            Pair("pending A,A", a, a);
            Pair("pending A,B", a, b);
            Pair("pending A,C#null", a, nul);
            Pair("pending A,live C", a, c);
            T("pending A bool", () => (bool)a);
            T("pending A id", () => a.GetInstanceID() == idA);

            yield return null;
            yield return null;
            Pair("dead A,A", a, a);
            Pair("dead A,B", a, b);
            Pair("dead A,C#null", a, nul);
            Pair("C#null,dead A", nul, a);
            Pair("dead A,live C", a, c);
            Pair("live C,dead A", c, a);
            T("dead A Equals(null)", () => a.Equals(null));
            T("dead A Equals(string)", () => a.Equals("OE-A"));
            T("dead A hash kept", () => a.GetHashCode() == hashA);
            T("dead A hash is instance id", () => a.GetHashCode() == idA);
            T("dead A GetInstanceID", () => a.GetInstanceID() == idA ? "kept" : a.GetInstanceID() == 0 ? "0" : "other");
            T("dead A hash == dead B hash", () => a.GetHashCode() == b.GetHashCode());
            Pair("dead comp A,B", ca, cb);
            Pair("dead comp A,dead go A", ca, a);

            var d = new GameObject("OE-D");
            var e = new GameObject("OE-E");
            DestroyImmediate(d);
            DestroyImmediate(e);
            Pair("immediate D,E", d, e);
            Pair("immediate D,D", d, d);
            Pair("immediate D,dead A", d, a);

            var t1 = new Texture2D(1, 1);
            var t2 = new Texture2D(1, 1);
            DestroyImmediate(t1);
            DestroyImmediate(t2);
            Pair("dead tex 1,2", t1, t2);

            var n1 = new OeBehaviour();
            var n2 = new OeBehaviour();
            T("new mb id", () => n1.GetInstanceID());
            T("new mb hash is identity hash", () => n1.GetHashCode() == System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(n1));
            T("new mb hash", () => n1.GetHashCode());
            Pair("new mb 1,2", n1, n2);
            Pair("new mb 1,C#null", n1, nul);
            Pair("new mb 1,dead A", n1, a);
            Pair("new mb 1,live C", n1, c);

            var s1 = new OeAsset();
            T("new so bool", () => (bool)s1);
            T("new so id nonzero", () => s1.GetInstanceID() != 0);

            var list = new List<GameObject> { a, b, nul, c };
            T("list IndexOf dead B", () => list.IndexOf(b));
            T("list IndexOf C#null", () => list.IndexOf(nul));
            T("list Contains dead A", () => list.Contains(a));
            list.Remove(b);
            T("list after Remove dead B", () => string.Join(",", list.ConvertAll(g => ReferenceEquals(g, a) ? "A" : ReferenceEquals(g, b) ? "B" : ReferenceEquals(g, c) ? "C" : (object)g == null ? "null" : "?").ToArray()));
            var set = new HashSet<GameObject> { a };
            T("set Contains dead A", () => set.Contains(a));
            T("set Contains dead B", () => set.Contains(b));
            T("set Add dead B", () => set.Add(b));
            T("set Count", () => set.Count);
            var dict = new Dictionary<Object, int> { [a] = 1 };
            T("dict Contains dead A", () => dict.ContainsKey(a));
            T("dict Contains dead B", () => dict.ContainsKey(b));

            yield return new WaitForEndOfFrame();
            var done = new GameObject("ObjectEqualityProbeDone", typeof(RectTransform));
            DontDestroyOnLoad(done);
            done.AddComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            L("done");
        }
    }
}
