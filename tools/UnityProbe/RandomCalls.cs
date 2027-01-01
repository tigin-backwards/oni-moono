// Random calls ("random" of the API gaps probe): the same made-up arguments to the same functions in
// both players, one line a call ("AG random NAME SEED RESULT"). random-check.py compares them, floats
// within a tolerance. A function that throws gives the exception's type, so what refuses which
// arguments is compared too.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SemanticsProbe
{
    static class RandomCalls
    {
        /// The players' own generator: System.Random and UnityEngine.Random are what is compared.
        sealed class Dice
        {
            uint s;
            public Dice(int seed) { s = (uint)seed * 2654435761u + 12345u; for (int i = 0; i < 8; i++) Next(); }
            public uint Next() { s ^= s << 13; s ^= s >> 17; s ^= s << 5; if (s == 0) s = 1; return s; }
            public int Int(int from, int to) => from + (int)(Next() % (uint)(to - from));
            public bool Yes => (Next() & 64) != 0;
            public float In(float a, float b) => a + (b - a) * ((Next() >> 8) / 16777216f);
            static readonly float[] odd = { 0f, 0f, 1f, -1f, 0.5f, 2f, 1e-6f, -1e-6f, 1e6f, 360f, 180f, -180f };
            public float F => Int(0, 6) == 0 ? odd[Int(0, odd.Length)] : In(-10f, 10f);
            public Vector2 V2 => new Vector2(F, F);
            public Vector3 V3 => new Vector3(F, F, F);
            public Vector3 Size => new Vector3(Mathf.Abs(F), Mathf.Abs(F), Mathf.Abs(F));
            public Quaternion Q => Quaternion.Euler(In(-400f, 400f), In(-400f, 400f), In(-400f, 400f));
            public Color C => new Color(In(0f, 1f), In(0f, 1f), In(0f, 1f), In(0f, 1f));
            public Bounds B => new Bounds(V3, Size);
            public Rect R => new Rect(F, F, F, F);
            public T Of<T>(params T[] all) => all[Int(0, all.Length)];
        }

        /// Parts of a result, each with dice of its own: a member one player lacks says so in its
        /// part and leaves the others comparable. (Each part is a lambda, so it is compiled alone.)
        static string Each(Dice d, params Func<Dice, string>[] parts)
        {
            var said = new List<string>();
            foreach (var part in parts)
            {
                int seed = (int)d.Next();
                try { said.Add(part(new Dice(seed))); }
                catch (MissingMemberException) { said.Add("MISSING"); }
                catch (TypeLoadException) { said.Add("MISSING"); }
            }
            return string.Join(" , ", said);
        }

        static string S(float f) => f.ToString("R", CultureInfo.InvariantCulture);
        static string S(Vector2 v) => S(v.x) + " " + S(v.y);
        static string S(Vector3 v) => S(v.x) + " " + S(v.y) + " " + S(v.z);
        static string S(Vector4 v) => S(v.x) + " " + S(v.y) + " " + S(v.z) + " " + S(v.w);
        static string S(Color v) => S(v.r) + " " + S(v.g) + " " + S(v.b) + " " + S(v.a);
        // (q and -q are one rotation, but which of them comes back is compared.)
        static string S(Quaternion v) => S(v.x) + " " + S(v.y) + " " + S(v.z) + " " + S(v.w);
        static string S(Bounds b) => S(b.center) + " " + S(b.size);
        static string S(Rect r) => S(r.x) + " " + S(r.y) + " " + S(r.width) + " " + S(r.height);
        static string S(IEnumerable<Vector3> v) => string.Join(" , ", v.Select(x => S(x)));

        static AnimationCurve Curve(Dice d)
        {
            var keys = new Keyframe[d.Int(0, 6)];
            for (int i = 0; i < keys.Length; i++)
                keys[i] = d.Yes ? new Keyframe(d.In(-2f, 5f), d.F, d.F, d.F)
                    : d.Yes ? new Keyframe(d.In(-2f, 5f), d.F)
                    : new Keyframe(d.In(-2f, 5f), d.F, d.F, d.F, d.In(0f, 1f), d.In(0f, 1f)) { weightedMode = d.Of(WeightedMode.None, WeightedMode.In, WeightedMode.Out, WeightedMode.Both) };
            return new AnimationCurve(keys)
            {
                preWrapMode = d.Of(WrapMode.Default, WrapMode.Loop, WrapMode.PingPong, WrapMode.Clamp, WrapMode.ClampForever),
                postWrapMode = d.Of(WrapMode.Default, WrapMode.Loop, WrapMode.PingPong, WrapMode.Clamp, WrapMode.Once),
            };
        }

        static string Keys(AnimationCurve c) => c.length + ": " + string.Join(" , ", c.keys.Select(k => S(k.time) + " " + S(k.value) + " " + S(k.inTangent) + " " + S(k.outTangent) + " " + S(k.inWeight) + " " + S(k.outWeight) + " " + (int)k.weightedMode));

        static Mesh Mesh(Dice d, bool quads)
        {
            var m = new Mesh();
            int n = d.Int(3, 9);
            m.vertices = Enumerable.Range(0, n).Select(_ => d.V3).ToArray();
            if (d.Yes) m.uv = Enumerable.Range(0, n).Select(_ => d.V2).ToArray();
            if (d.Yes) m.colors32 = Enumerable.Range(0, n).Select(_ => (Color32)d.C).ToArray();
            if (d.Yes) m.normals = Enumerable.Range(0, n).Select(_ => d.V3.normalized).ToArray();
            int subs = d.Int(1, 3);
            m.subMeshCount = subs;
            for (int s = 0; s < subs; s++)
                m.SetTriangles(Enumerable.Range(0, 3 * d.Int(1, 5)).Select(_ => d.Int(0, n)).ToArray(), s);
            return m;
        }

        static string Dump(Mesh m) => Each(new Dice(1), _ => m.vertexCount + "v " + m.subMeshCount + "s b " + S(m.bounds) + " v " + S(m.vertices), _ => " n " + S(m.normals),
            _ => " uv " + string.Join(" , ", m.uv.Select(x => S(x))), _ => " c " + string.Join(",", m.colors32.Select(c => c.r + "/" + c.g + "/" + c.b + "/" + c.a)),
            _ => " t " + string.Join(";", Enumerable.Range(0, m.subMeshCount).Select(s => string.Join(",", m.GetTriangles(s)))), _ => " tan " + string.Join(" , ", m.tangents.Select(x => S(x))));

        static readonly TextureFormat[] formats =
        {
            TextureFormat.RGBA32, TextureFormat.ARGB32, TextureFormat.BGRA32, TextureFormat.RGB24, TextureFormat.Alpha8, TextureFormat.R8, TextureFormat.RG16,
            TextureFormat.R16, TextureFormat.RGB565, TextureFormat.RGBA4444, TextureFormat.ARGB4444, TextureFormat.RFloat, TextureFormat.RHalf, TextureFormat.RGBAFloat,
            TextureFormat.RGBAHalf, TextureFormat.RGHalf, TextureFormat.RGFloat, TextureFormat.RGB9e5Float,
        };

        static Texture2D Texture(Dice d, bool any = true)
        {
            var t = new Texture2D(d.Int(1, 9), d.Int(1, 9), any ? d.Of(formats) : TextureFormat.RGBA32, any && d.Yes)
            {
                wrapModeU = d.Of(TextureWrapMode.Clamp, TextureWrapMode.Repeat, TextureWrapMode.Mirror, TextureWrapMode.MirrorOnce),
                wrapModeV = d.Of(TextureWrapMode.Clamp, TextureWrapMode.Repeat, TextureWrapMode.Mirror, TextureWrapMode.MirrorOnce),
                filterMode = d.Of(FilterMode.Point, FilterMode.Bilinear),
            };
            t.SetPixels(Enumerable.Range(0, t.width * t.height).Select(_ => d.C).ToArray());
            return t;
        }

        static GameObject Tree(Dice d, Type part, out List<Transform> all)
        {
            var list = new List<Transform>();
            var root = new GameObject("RandomRoot", part);
            list.Add(root.transform);
            for (int i = d.Int(1, 6); i > 0; i--)
            {
                var t = new GameObject("n" + i, part).transform;
                t.SetParent(d.Of(list.ToArray()), d.Yes);
                t.localPosition = d.V3;
                t.localRotation = d.Q;
                if (d.Yes) t.localScale = new Vector3(d.In(0.2f, 3f), d.In(-3f, 3f), d.In(0.2f, 3f));
                list.Add(t);
            }
            all = list;
            return root;
        }

        static string Pose(IEnumerable<Transform> all) => string.Join(" , ", all.Select(t => t.name + " " + S(t.position) + " | " + S(t.rotation) + " | " + S(t.localScale) + " | " + S(t.lossyScale) + " | " + S(t.localPosition)));

#pragma warning disable 0414, 0649 // (Read and written by JsonUtility.)
        [Serializable] class Inner { public int a; public string s; public float[] f; }
        [Serializable] class Outer { public Inner inner; public List<Inner> list; public Vector3 v; public Color c; public bool b; public double d; public long l; public string text; public Rect r; public byte by; public KeyCode key; [NonSerialized] public int no = 5; [SerializeField] int hidden = 3; public Inner nothing; public AnimationCurve curve; public LayerMask mask; }
        [Serializable] class Built { public AnimationCurve curve; public Gradient g; public RectOffset o; }

#pragma warning restore 0414, 0649
        static string Text(Dice d) => new string(Enumerable.Range(0, d.Int(0, 12)).Select(_ => d.Of('a', 'Z', '"', '\\', '/', '\n', '\t', 'é', '漢', '\u0001', '<', ' ', '{')).ToArray());
        static Inner In(Dice d) => new Inner { a = (int)d.Next(), s = d.Yes ? Text(d) : null, f = d.Yes ? new[] { d.F, d.F * 1e10f, d.F * 1e-10f } : null };

        static Texture2D Ramp(int w, int h, TextureFormat format, bool mips, Func<int, int, Color> at)
        {
            var t = new Texture2D(w, h, format, mips);
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) t.SetPixel(x, y, at(x, y));
            return t;
        }

        /// One question a line: what the random calls leave to be worked out.
        static IEnumerable<(string Name, Func<string> Call)> Questions()
        {
            foreach (WrapMode mode in new[] { 0, 1, 2, 4, 8, 3 })
                foreach (bool pre in new[] { true, false })
                    yield return ("q-wrap " + (int)mode + (pre ? "pre" : "post"), () =>
                    {
                        var c = new AnimationCurve(new Keyframe(1f, 1f), new Keyframe(2f, 3f), new Keyframe(4f, 7f));
                        string was = (int)c.preWrapMode + "/" + (int)c.postWrapMode;
                        if (pre) c.preWrapMode = mode; else c.postWrapMode = mode;
                        return was + " " + (int)c.preWrapMode + "/" + (int)c.postWrapMode + " = " + string.Join(" ", Enumerable.Range(0, 30).Select(i => S(c.Evaluate(-6f + i * 0.61f)))) + " " + JsonUtility.ToJson(new Outer { curve = c }).Split(new[] { "m_PreInfinity" }, StringSplitOptions.None)[1].Substring(0, 30);
                    }
                    );
            foreach (var wrap in new[] { TextureWrapMode.Clamp, TextureWrapMode.Repeat, TextureWrapMode.Mirror, TextureWrapMode.MirrorOnce })
                foreach (var filter in new[] { FilterMode.Point, FilterMode.Bilinear })
                    yield return ("q-sample " + wrap + filter, () =>
                    {
                        var t = Ramp(4, 1, TextureFormat.RGBAFloat, false, (x, y) => new Color(1 << (2 * x), 0f, 0f, 1f)); t.wrapMode = wrap; t.filterMode = filter;
                        return string.Join(" ", Enumerable.Range(-36, 90).Select(i => S(t.GetPixelBilinear(i / 16f, 0.5f).r)));
                    }
                    );
            foreach (var wrap in new[] { TextureWrapMode.Clamp, TextureWrapMode.Repeat, TextureWrapMode.Mirror, TextureWrapMode.MirrorOnce })
                yield return ("q-set " + wrap, () =>
                {
                    var t = Ramp(4, 1, TextureFormat.RGBAFloat, false, (x, y) => Color.black); t.wrapMode = wrap;
                    foreach (int x in new[] { -3, -2, -1, 4, 5, 6 }) t.SetPixel(x, 0, new Color(x, 0f, 0f, 1f));
                    return string.Join(" ", t.GetPixels().Select(c => S(c.r)));
                }
                );
            foreach (var (w, h) in new[] { (4, 1), (1, 4), (3, 1), (5, 1), (5, 3), (7, 1), (6, 5), (2, 2) })
                yield return ("q-mips " + w + "x" + h, () => { var t = Ramp(w, h, TextureFormat.RGBAFloat, true, (x, y) => new Color(Mathf.Pow(2f, x + w * y), x, y, 1f)); t.Apply(true); return string.Join(" ; ", Enumerable.Range(1, t.mipmapCount - 1).Select(m => string.Join(" , ", t.GetPixels(m).Select(c => S(c))))); });
            foreach (var format in formats)
                yield return ("q-format " + format, () =>
                {
                    var t = Ramp(16, 2, format, true, (x, y) => y == 0 ? new Color(x / 15f, x / 15f, x / 15f, x / 15f) : new Color(x * 0.013f, 1f - x * 0.021f, x * 0.031f, 1f - x * 0.017f)); t.Apply(true);
                    return string.Join(",", t.GetRawTextureData().Select(b => b.ToString("x2"))) + " " + string.Join(" , ", t.GetPixels().Select(c => S(c))) + " ; " + string.Join(",", t.GetPixels32().Select(c => c.r + "/" + c.g + "/" + c.b + "/" + c.a)) + " bilinear " + S(t.GetPixelBilinear(0.3f, 0.4f));
                }
                );
            foreach (var v in new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back, new Vector3(0.6f, 0.8f, 0f), new Vector3(0f, 0.6f, -0.8f), new Vector3(0.7f, 0.1f, 0.707f), new Vector3(0.1f, 0.7f, 0.70f), new Vector3(3f, 0.01f, 0f) })
                yield return ("q-opposite " + S(v), () => S(Quaternion.FromToRotation(v, -v)) + " , " + S(Vector3.Slerp(v, -v * 2f, 0.5f)) + " , " + S(Quaternion.LookRotation(v, v)) + " , " + S(Quaternion.LookRotation(v, -v)));
            foreach (var h in new[] { -1f, -0.5f, -0.2f, -0.17f, -0.1f, 0f, 1f, 1.1f, 1.17f, 1.4f, 3f })
                yield return ("q-hue " + S(h), () => S(Color.HSVToRGB(h, 0.5f, 0.8f, true)) + " , " + S(Color.HSVToRGB(h, 0.5f, 0.8f, false)) + " , " + S(Color.HSVToRGB(h, 0.5f, 0.8f)) + " , " + S(Color.HSVToRGB(h, 1.5f, 1.8f, false)));
            // A child of one parent moved under another, in place: one scale at a time.
            foreach (var scale in new[] { new Vector3(2f, 2f, 2f), new Vector3(1f, 2f, 1f), new Vector3(-1f, 1f, 1f), new Vector3(1f, -1f, 1f), new Vector3(1f, 1f, -2f), new Vector3(-1f, -2f, 1f), new Vector3(1f, 0f, 1f) })
                foreach (bool turned in new[] { false, true })
                    foreach (bool from in new[] { false, true })
                        yield return ("q-reparent " + S(scale).Replace(' ', '/') + (turned ? " turned" : "") + (from ? " from" : " to"), () =>
                        {
                            var a = new GameObject("a").transform; var b = new GameObject("b").transform; var c = new GameObject("c").transform;
                            try
                            {
                                a.localScale = scale; if (turned) a.localRotation = Quaternion.Euler(10f, 20f, 30f); a.localPosition = new Vector3(1f, 2f, 3f);
                                if (from) { c.SetParent(a, false); }
                                c.localPosition = new Vector3(3f, 1f, 2f); c.localRotation = Quaternion.Euler(40f, 50f, 60f); c.localScale = new Vector3(1f, 1.5f, 2f);
                                string before = Pose(new[] { c });
                                c.SetParent(from ? null : a, true);
                                string after = Pose(new[] { c }); c.rotation = Quaternion.Euler(5f, 6f, 7f);
                                return before + " => " + after + " turned " + S(c.localRotation) + " " + S(c.rotation);
                            }
                            finally { foreach (var t in new[] { c, a, b }) UnityEngine.Object.DestroyImmediate(t.gameObject); }
                        }
                        );
            // Built-in classes read from JSON: whole, in part, of the wrong kind, and as the root.
            int asked = 0;
            foreach (var json in new[] { "{}", "{\"curve\":null}", "{\"curve\":{}}", "{\"curve\":{\"m_Curve\":null}}", "{\"curve\":{\"m_Curve\":[{\"time\":2,\"value\":3},{\"time\":1}]}}", "{\"curve\":{\"m_Curve\":[null,5]}}", "{\"curve\":{\"m_PreInfinity\":0,\"m_PostInfinity\":7}}",
                         "{\"curve\":{\"m_Curve\":[{\"time\":2,\"value\":3,\"weightedMode\":9,\"inWeight\":4}]}}", "{\"g\":{}}", "{\"g\":null}", "{\"g\":{\"m_NumColorKeys\":3,\"ctime2\":70000}}", "{\"g\":{\"key0\":{\"r\":0.5,\"a\":0.25},\"ctime0\":30000,\"m_NumAlphaKeys\":0,\"m_Mode\":1}}", "{\"g\":{\"ctime0\":60000,\"ctime1\":100}}",
                         "{\"o\":{}}", "{\"o\":{\"m_Left\":3,\"m_Top\":\"4\"}}", "{\"o\":5}" })
                yield return ("q-read " + asked++, () => json + " => " + JsonUtility.ToJson(JsonUtility.FromJson<Built>(json)));
            yield return ("q-root curve", () => JsonUtility.ToJson(JsonUtility.FromJson<AnimationCurve>(JsonUtility.ToJson(new AnimationCurve(new Keyframe(1f, 2f), new Keyframe(3f, 4f))))));
            yield return ("q-root gradient", () => JsonUtility.ToJson(JsonUtility.FromJson<Gradient>(JsonUtility.ToJson(new Gradient()))));
            yield return ("q-root vector", () => JsonUtility.ToJson(JsonUtility.FromJson<Vector3>("{\"x\":1,\"y\":2}")));
            yield return ("q-write curve", () => JsonUtility.ToJson(new AnimationCurve(new Keyframe(1f, 2f))));
            for (int n = 1; n <= 5; n++)
            {
                int m = n;
                yield return ("q-pack " + m, () =>
                {
                    var ts = Enumerable.Range(0, m).Select(i => new Texture2D(8 + 4 * i, 8)).ToArray(); var to = new Texture2D(1, 1);
                    var r = to.PackTextures(ts, 0, 64); return to.width + "x" + to.height + " " + string.Join(" , ", r.Select(x => S(x)));
                }
                );
            }
        }

        static IEnumerable<(string Name, Func<Dice, string> Call)> Calls()
        {
            yield return ("curve", d => { var c = Curve(d); return Keys(c) + " = " + string.Join(" ", Enumerable.Range(0, 12).Select(_ => S(c.Evaluate(d.In(-9f, 12f))))); });
            yield return ("curve-edit", d => Each(d,
                e => { var c = Curve(e); var said = ""; for (int i = e.Int(1, 4); i > 0; i--) said += "a" + c.AddKey(e.In(-2f, 5f), e.F); return said + " " + Keys(c); },
                e => { var c = Curve(e); var said = ""; for (int i = e.Int(1, 4); i > 0 && c.length > 0; i--) said += "m" + c.MoveKey(e.Int(0, c.length), new Keyframe(e.In(-2f, 5f), e.F, e.F, e.F)); return said + " " + Keys(c); },
                e => { var c = Curve(e); if (c.length > 0) c.SmoothTangents(e.Int(0, c.length), e.In(-1f, 1f)); return Keys(c); },
                e => { var c = Curve(e); if (c.length > 0) c.RemoveKey(e.Int(0, c.length)); return Keys(c); }));
            yield return ("curve-made", d => Keys(d.Of(AnimationCurve.Linear(d.F, d.F, d.F, d.F), AnimationCurve.EaseInOut(d.F, d.F, d.F, d.F), AnimationCurve.Constant(d.F, d.F, d.F))));
            yield return ("gradient", d =>
            {
                var g = new Gradient();
                g.SetKeys(Enumerable.Range(0, d.Int(1, 6)).Select(_ => new GradientColorKey(d.C, d.In(-0.2f, 1.2f))).ToArray(), Enumerable.Range(0, d.Int(1, 6)).Select(_ => new GradientAlphaKey(d.In(0f, 1f), d.In(0f, 1f))).ToArray());
                return Each(d, e => string.Join(" , ", g.colorKeys.Select(k => S(k.time) + " " + S(k.color))) + " ; " + string.Join(" , ", g.alphaKeys.Select(k => S(k.time) + " " + S(k.alpha))),
                    e => string.Join(" , ", Enumerable.Range(0, 6).Select(_ => S(g.Evaluate(e.In(-0.2f, 1.2f))))));
            }
            );
            yield return ("bounds", d => Each(d,
                e => { var a = e.B; a.Encapsulate(e.B); return S(a); }, e => { var a = e.B; a.Encapsulate(e.V3); return S(a); }, e => { var a = e.B; a.Expand(e.F); return S(a); },
                e => { var a = e.B; var p = e.V3; return S(a.ClosestPoint(p)) + " " + S(a.SqrDistance(p)) + " " + a.Contains(p); }, e => e.B.Intersects(e.B).ToString(),
                e => { var a = new Bounds(e.V3, e.Size * 2f); bool hit = a.IntersectRay(new Ray(e.V3, e.V3), out float at); return hit + " " + (hit ? S(at) : ""); },
                e => { var a = new Bounds(e.V3, e.Size); bool hit = a.IntersectRay(new Ray(a.center + e.V3 * 0.3f, e.V3), out float at); return hit + " " + (hit ? S(at) : ""); }));
            yield return ("rect", d => { Rect a = d.R, b = d.R; var p = d.V2; return a.Overlaps(b) + " " + a.Overlaps(b, true) + a.Contains(p) + a.Contains(p, true) + " " + S(Rect.PointToNormalized(a, p)) + " " + S(Rect.NormalizedToPoint(a, p)) + " " + S(a.min) + " " + S(a.max) + " " + S(a.center); });
            yield return ("plane", d =>
            {
                var a = d.Yes ? new Plane(d.V3, d.V3) : new Plane(d.V3, d.V3, d.V3); var ray = new Ray(d.V3, d.V3); bool hit = a.Raycast(ray, out float at); var p = d.V3;
                return S(a.normal) + " " + S(a.distance) + " " + hit + " " + S(at) + " " + S(a.GetDistanceToPoint(p)) + " " + a.GetSide(p) + " " + S(a.ClosestPointOnPlane(p)) + " " + S(ray.GetPoint(2f));
            }
            );
            yield return ("quat", d =>
            {
                Quaternion a = d.Q, b = d.Q; float t = d.In(-0.3f, 1.3f);
                return S(Quaternion.Slerp(a, b, t)) + " , " + S(Quaternion.SlerpUnclamped(a, b, t)) + " , " + S(Quaternion.Lerp(a, b, t)) + " , " + S(Quaternion.LerpUnclamped(a, b, t)) + " , " + S(Quaternion.RotateTowards(a, b, d.In(-50f, 200f)))
                    + " , " + S(Quaternion.Inverse(a)) + " , " + S(a * b) + " , " + S(a * d.V3) + " , " + S(Quaternion.Angle(a, b)) + " " + S(Quaternion.Dot(a, b)) + " " + (a == b);
            }
            );
            yield return ("quat-made", d => Each(d,
                e => { var a = Quaternion.AngleAxis(e.In(-800f, 800f), e.V3); a.ToAngleAxis(out float angle, out var axis); return S(a) + " " + S(angle) + " " + S(axis); },
                e => S(Quaternion.LookRotation(e.V3)), e => S(Quaternion.LookRotation(e.V3, e.V3)), e => S(Quaternion.FromToRotation(e.V3, e.V3)), e => S(e.Q.eulerAngles)));
            yield return ("fromto-edge", d =>
            {
                var v = d.V3; var o = d.Of(-v, v, -v * 3f, new Vector3(-v.x, -v.y, -v.z + 1e-4f), Vector3.zero);
                return Each(d, e => S(Quaternion.FromToRotation(v, o)), e => S(Quaternion.LookRotation(v, o)), e => S(Vector3.Slerp(v, o, 0.4f)), e => S(Vector3.RotateTowards(v, o, 0.5f, 0.5f)));
            }
            );
            yield return ("vec3", d =>
            {
                Vector3 a = d.V3, b = d.V3;
                return Each(d, e => { var v = e.V3; return S(Vector3.SmoothDamp(a, b, ref v, e.In(0f, 2f), e.Of(Mathf.Infinity, 3f), e.In(0.001f, 0.2f))) + " " + S(v); },
                    e => { Vector3 n = a, m = b; Vector3.OrthoNormalize(ref n, ref m); return S(n) + " " + S(m); }, e => S(Vector3.MoveTowards(a, b, e.F)), e => S(Vector3.RotateTowards(a, b, e.In(-1f, 4f), e.F)), e => S(Vector3.Slerp(a, b, e.In(-0.2f, 1.2f))),
                    e => S(Vector3.Reflect(a, b)), e => S(Vector3.Project(a, b)), e => S(Vector3.ProjectOnPlane(a, b)), e => S(Vector3.Angle(a, b)), e => S(Vector3.SignedAngle(a, b, e.V3)), e => S(Vector3.ClampMagnitude(a, e.F)), e => S(a.normalized) + " " + (a == b));
            }
            );
            yield return ("vec2", d => { Vector2 a = d.V2, b = d.V2, vel = d.V2; var sm = Vector2.SmoothDamp(a, b, ref vel, d.In(0f, 2f), d.Of(Mathf.Infinity, 3f), 0.02f); return S(sm) + " " + S(vel) + " , " + S(Vector2.MoveTowards(a, b, d.F)) + " , " + S(Vector2.Reflect(a, b)) + " , " + S(Vector2.Perpendicular(a)) + " , " + S(Vector2.Angle(a, b)) + " " + S(Vector2.SignedAngle(a, b)) + " , " + S(Vector2.ClampMagnitude(a, d.F)) + " , " + S(a.normalized); });
            yield return ("mathf", d =>
            {
                float a = d.F, b = d.F;
                return Each(d, e => { float v = e.F; return S(Mathf.SmoothDampAngle(a * 40f, b * 40f, ref v, e.In(0f, 1f), e.Of(Mathf.Infinity, 30f), 0.02f)) + " " + S(v); }, e => S(Mathf.LerpAngle(a * 40f, b * 40f, e.In(0f, 1f))), e => S(Mathf.Repeat(a, b)), e => S(Mathf.PingPong(a, b)), e => S(Mathf.InverseLerp(a, b, e.F)),
                    e => S(Mathf.SmoothStep(a, b, e.In(-0.5f, 1.5f))), e => S(Mathf.PerlinNoise(a, b)) + " " + S(Mathf.PerlinNoise(a * 100f, b * 100f)), e => S(Mathf.Gamma(a, 5f, b)), e => S(Mathf.GammaToLinearSpace(a)), e => S(Mathf.LinearToGammaSpace(a)), e => S(Mathf.Round(a * 0.5f)) + " " + S(Mathf.Sign(a)) + " " + S(Mathf.DeltaAngle(a * 90f, b * 90f)),
                    e => Mathf.RoundToInt(a * 0.5f) + " " + Mathf.CeilToInt(a), e => Mathf.ClosestPowerOfTwo((int)Mathf.Abs(a * 99f)).ToString(), e => Mathf.NextPowerOfTwo((int)(a * 99f)).ToString(), e => Mathf.IsPowerOfTwo((int)a).ToString(), e => Mathf.Approximately(a, b).ToString(), e => Mathf.FloatToHalf(a).ToString(), e => S(Mathf.HalfToFloat((ushort)e.Next())), e => S(Mathf.CorrelatedColorTemperatureToRGB(Mathf.Abs(a) * 1000f)));
            }
            );
            yield return ("color", d =>
            {
                var c = d.C;
                return Each(d, e => { Color.RGBToHSV(c, out float h, out float s, out float v); return S(h) + " " + S(s) + " " + S(v); }, e => S(Color.HSVToRGB(e.In(-0.2f, 1.4f), e.In(-0.2f, 1.2f), e.In(-0.2f, 2f), e.Yes)), e => { Color32 q = c; return q.r + " " + q.g + " " + q.b + " " + q.a + " " + S((Color)q); }, e => S(c.grayscale), e => S(c.linear), e => S(c.gamma), e => ColorUtility.ToHtmlStringRGBA(c),
                    e => { var html = e.Of("#", "") + e.Of("ff00aa", "F0A", "red", "12345678", "abcd", "RED", "12345", "", "purple ", " blue", "lightblue"); return "'" + html + "' " + ColorUtility.TryParseHtmlString(html, out var parsed) + " " + S(parsed); }, e => S(Color.LerpUnclamped(c, e.C, e.F)), e => S(Color.Lerp(c, e.C, e.F)));
            }
            );
            yield return ("matrix", d =>
            {
                var m = Matrix4x4.TRS(d.V3, d.Q, new Vector3(d.In(0.1f, 3f), d.In(0.1f, 3f), d.In(-3f, 3f)));
                return Each(d, e => S(m.determinant), e => { var i = m.inverse; return S(i.GetRow(0)) + " " + S(i.GetRow(1)) + " " + S(i.GetRow(3)); }, e => S(m.MultiplyPoint(e.V3)), e => S(m.MultiplyVector(e.V3)), e => S(m.lossyScale), e => S(m.rotation), e => m.ValidTRS().ToString(),
                    e => S(Matrix4x4.Perspective(e.In(10f, 120f), e.In(0.5f, 2f), 0.3f, 100f).MultiplyPoint(e.V3)), e => S(Matrix4x4.LookAt(e.V3, e.V3, e.V3).GetRow(0)), e => S(Matrix4x4.Ortho(e.F, e.F + 20f, e.F, e.F + 20f, 0.1f, 9f).GetRow(1)));
            }
            );
            yield return ("random", d =>
            {
                Func<Dice, string> Of(Func<Dice, string> call) => e => { UnityEngine.Random.InitState((int)e.Next()); return call(e) + " " + S(UnityEngine.Random.value); };
                return Each(d, Of(e => UnityEngine.Random.Range(e.Int(-5, 5), e.Int(-5, 50)).ToString()), Of(e => S(UnityEngine.Random.Range(e.F, e.F))), Of(e => S(UnityEngine.Random.insideUnitCircle)), Of(e => S(UnityEngine.Random.insideUnitSphere)), Of(e => S(UnityEngine.Random.onUnitSphere)),
                    Of(e => S(UnityEngine.Random.rotation)), Of(e => S(UnityEngine.Random.rotationUniform)), Of(e => S(UnityEngine.Random.ColorHSV())), Of(e => S(UnityEngine.Random.ColorHSV(0.2f, 0.9f, 0.1f, 0.6f, 0.3f, 1f, 0.5f, 1f))));
            }
            );
            yield return ("frustum", d =>
            {
                var m = (d.Yes ? Matrix4x4.Perspective(d.In(10f, 120f), d.In(0.5f, 2f), 0.3f, 50f) : Matrix4x4.Ortho(-5f, 5f, -4f, 4f, 0.1f, 50f)) * Matrix4x4.TRS(d.V3, d.Q, new Vector3(1f, 1f, -1f)).inverse;
                var planes = GeometryUtility.CalculateFrustumPlanes(m);
                return string.Join(" , ", planes.Select(p => S(p.normal) + " " + S(p.distance))) + " " + string.Concat(Enumerable.Range(0, 12).Select(_ => GeometryUtility.TestPlanesAABB(planes, d.B) ? "1" : "0"));
            }
            );
            yield return ("geometry", d =>
            {
                var pts = Enumerable.Range(0, d.Int(1, 6)).Select(_ => d.V3).ToArray(); bool ok = GeometryUtility.TryCreatePlaneFromPolygon(pts, out var p);
                return S(GeometryUtility.CalculateBounds(pts, Matrix4x4.TRS(d.V3, d.Q, Vector3.one))) + " , " + ok + " " + S(p.normal) + " " + S(p.distance);
            }
            );
            yield return ("mesh", d => { var m = Mesh(d, false); var r = Each(d, e => { if (e.Yes) m.RecalculateNormals(); return ""; }, e => { if (e.Yes) m.RecalculateBounds(); return ""; }, e => { if (e.Yes) m.RecalculateTangents(); return ""; }) + Dump(m); UnityEngine.Object.Destroy(m); return r; });
            yield return ("mesh-combine", d =>
            {
                var parts = Enumerable.Range(0, d.Int(1, 4)).Select(_ => { var m = Mesh(d, false); return new CombineInstance { mesh = m, subMeshIndex = d.Int(0, m.subMeshCount), transform = Matrix4x4.TRS(d.V3, d.Q, new Vector3(1f, d.In(-2f, 2f), 1f)) }; }).ToArray();
                var to = new Mesh(); to.CombineMeshes(parts, d.Yes, d.Yes); var r = Dump(to);
                foreach (var p in parts) UnityEngine.Object.Destroy(p.mesh); UnityEngine.Object.Destroy(to); return r;
            }
            );
            yield return ("mesh-edit", d =>
            {
                var m = Mesh(d, false);
                try
                {
                    var edits = new Func<Dice, string>[] { e => { m.SetTriangles(new[] { 0, 1, 2, 2, 1, 0 }, 0, e.Yes); return "tri"; }, e => { m.vertices = Enumerable.Range(0, e.Int(1, 12)).Select(_ => e.V3).ToArray(); return "ver"; }, e => { m.subMeshCount = e.Int(0, 5); return "sub"; }, e => { m.uv = new Vector2[e.Int(0, 12)]; return "uv"; }, e => { m.Clear(e.Yes); return "clear"; }, e => { m.Clear(); return "clear"; } };
                    return Each(d, d.Of(edits)) + Dump(m) + Each(d, _ => m.GetTopology(0).ToString(), _ => m.GetIndexCount(0).ToString(), _ => m.GetIndexStart(0).ToString());
                }
                finally { UnityEngine.Object.Destroy(m); }
            }
            );
            yield return ("tex-pixels", d => { var t = Texture(d); try { return t.format + " " + t.width + "x" + t.height + " " + t.mipmapCount + " " + string.Join(" , ", t.GetPixels().Select(c => S(c))) + " ; " + string.Join(",", t.GetPixels32().Select(c => c.r + "/" + c.g + "/" + c.b + "/" + c.a)); } finally { UnityEngine.Object.Destroy(t); } });
            yield return ("tex-mips", d => { var t = Texture(d); try { t.Apply(true); return t.format + " " + t.width + "x" + t.height + " " + string.Join(" ; ", Enumerable.Range(0, t.mipmapCount).Select(m => string.Join(" , ", t.GetPixels(m).Select(c => S(c))))); } finally { UnityEngine.Object.Destroy(t); } });
            yield return ("tex-sample", d => { var t = Texture(d); try { return t.format + " " + t.width + "x" + t.height + " " + t.wrapModeU + t.wrapModeV + t.filterMode + " " + string.Join(" , ", Enumerable.Range(0, 8).Select(_ => { float u = d.In(-2f, 3f), v = d.In(-2f, 3f); return S(t.GetPixelBilinear(u, v)); })) + " ; " + string.Join(" , ", Enumerable.Range(0, 8).Select(_ => S(t.GetPixel(d.Int(-12, 20), d.Int(-12, 20))))); } finally { UnityEngine.Object.Destroy(t); } });
            yield return ("tex-block", d =>
            {
                var t = Texture(d, false);
                try
                {
                    int x = d.Int(-1, t.width), y = d.Int(-1, t.height), w = d.Int(0, 5), h = d.Int(0, 5); string r = x + "," + y + " " + w + "x" + h + " in " + t.width + "x" + t.height + " ";
                    try { r += string.Join(" , ", t.GetPixels(x, y, w, h).Select(c => S(c))); } catch (Exception e) { r += e.GetType().Name; }
                    try { t.SetPixels(x, y, w, h, Enumerable.Repeat(Color.red, w * h + d.Int(-1, 2) is var n && n > 0 ? n : 0).ToArray()); } catch (Exception e) { r += e.GetType().Name; }
                    return r + " ; " + string.Join(" , ", t.GetPixels().Select(c => S(c)));
                }
                finally { UnityEngine.Object.Destroy(t); }
            }
            );
            yield return ("tex-pack", d =>
            {
                var ts = Enumerable.Range(0, d.Int(1, 6)).Select(_ => { var t = new Texture2D(d.Int(1, 40), d.Int(1, 40)); t.SetPixels(Enumerable.Repeat(d.C, t.width * t.height).ToArray()); t.Apply(); return t; }).ToArray(); var to = new Texture2D(1, 1);
                try { var r = to.PackTextures(ts, d.Int(0, 4), d.Of(32, 64, 128)); return to.width + "x" + to.height + " " + to.format + " " + (r == null ? "null" : string.Join(" , ", r.Select(x => S(x)))) + " from " + string.Join(",", ts.Select(t => t.width + "x" + t.height)); }
                finally { foreach (var t in ts) UnityEngine.Object.Destroy(t); UnityEngine.Object.Destroy(to); }
            }
            );
            yield return ("tree", d =>
            {
                var root = Tree(d, typeof(BoxCollider), out var all);
                try
                {
                    string said = "";
                    for (int i = d.Int(2, 8); i > 0; i--)
                    {
                        var t = d.Of(all.ToArray());
                        switch (d.Int(0, 11))
                        {
                            case 0: { var p = d.Of(all.ToArray()); if (!p.IsChildOf(t)) t.SetParent(p, d.Yes); break; }
                            case 1: t.position = d.V3; break;
                            case 2: t.rotation = d.Q; break;
                            case 3: t.LookAt(d.V3); break;
                            case 4: t.Rotate(d.V3 * 20f, d.Of(Space.Self, Space.World)); break;
                            case 5: t.RotateAround(d.V3, d.V3, d.F * 20f); break;
                            case 6: t.Translate(d.V3, d.Of(Space.Self, Space.World)); break;
                            case 7: t.up = d.V3; break;
                            case 8: t.SetSiblingIndex(d.Int(0, 4)); break;
                            case 9: said += S(t.InverseTransformPoint(d.V3)) + " " + S(t.TransformDirection(d.V3)) + " " + S(t.InverseTransformVector(d.V3)) + " "; break;
                            case 10: t.eulerAngles = d.V3 * 40f; said += S(t.localEulerAngles) + " "; break;
                        }
                    }
                    return said + Pose(all) + " order " + string.Join(",", root.GetComponentsInChildren<Transform>().Select(t => t.name));
                }
                finally { UnityEngine.Object.DestroyImmediate(root); }
            }
            );
            yield return ("rect-transform", d =>
            {
                var root = Tree(d, typeof(RectTransform), out var all);
                try
                {
                    foreach (RectTransform t in all) { t.localRotation = d.Yes ? Quaternion.identity : Quaternion.Euler(0f, 0f, d.In(0f, 360f)); t.anchorMin = new Vector2(d.In(0f, 1f), d.In(0f, 1f)); t.anchorMax = new Vector2(d.In(0f, 1f), d.In(0f, 1f)); t.pivot = new Vector2(d.In(-0.2f, 1.2f), d.In(0f, 1f)); t.sizeDelta = d.V2 * 10f; t.anchoredPosition = d.V2 * 10f; }
                    for (int i = d.Int(1, 7); i > 0; i--)
                    {
                        var t = (RectTransform)d.Of(all.ToArray());
                        switch (d.Int(0, 9))
                        {
                            case 0: t.offsetMin = d.V2; break;
                            case 1: t.offsetMax = d.V2; break;
                            case 2: t.SetSizeWithCurrentAnchors(d.Of(RectTransform.Axis.Horizontal, RectTransform.Axis.Vertical), d.F * 10f); break;
                            case 3: t.SetInsetAndSizeFromParentEdge(d.Of(RectTransform.Edge.Left, RectTransform.Edge.Right, RectTransform.Edge.Top, RectTransform.Edge.Bottom), d.F, d.F * 5f); break;
                            case 4: t.pivot = new Vector2(d.In(0f, 1f), d.In(0f, 1f)); break;
                            case 5: t.anchorMin = new Vector2(d.In(-0.5f, 1.5f), d.In(0f, 1f)); break;
                            case 6: { var p = d.Of(all.ToArray()); if (!p.IsChildOf(t)) t.SetParent(p, d.Yes); break; }
                            case 7: t.position = d.V3; break;
                            case 8: t.anchoredPosition3D = d.V3; break;
                        }
                    }
                    var corners = new Vector3[4];
                    return string.Join(" , ", all.Cast<RectTransform>().Select(t => { t.GetWorldCorners(corners); return t.name + " " + S(t.rect) + " | " + S(t.anchoredPosition) + " | " + S(t.sizeDelta) + " | " + S(t.offsetMin) + " | " + S(t.offsetMax) + " | " + S(t.anchorMin) + " | " + S(corners[0]) + " " + S(corners[2]); }));
                }
                finally { UnityEngine.Object.DestroyImmediate(root); }
            }
            );
            yield return ("layout", d =>
            {
                var root = new GameObject("RandomLayout", typeof(RectTransform)); var canvas = root.AddComponent<Canvas>(); canvas.renderMode = RenderMode.WorldSpace;
                try
                {
                    var box = new GameObject("box", typeof(RectTransform)); box.transform.SetParent(root.transform, false); ((RectTransform)box.transform).sizeDelta = new Vector2(d.In(0f, 400f), d.In(0f, 400f));
                    LayoutGroup g;
                    if (d.Yes) { var x = box.AddComponent<GridLayoutGroup>(); x.cellSize = new Vector2(d.In(1f, 90f), d.In(1f, 90f)); x.spacing = d.V2; x.startCorner = d.Of(GridLayoutGroup.Corner.UpperLeft, GridLayoutGroup.Corner.LowerRight, GridLayoutGroup.Corner.UpperRight, GridLayoutGroup.Corner.LowerLeft); x.startAxis = d.Of(GridLayoutGroup.Axis.Horizontal, GridLayoutGroup.Axis.Vertical); x.constraint = d.Of(GridLayoutGroup.Constraint.Flexible, GridLayoutGroup.Constraint.FixedColumnCount, GridLayoutGroup.Constraint.FixedRowCount); x.constraintCount = d.Int(0, 5); g = x; }
                    else { var x = d.Yes ? (HorizontalOrVerticalLayoutGroup)box.AddComponent<HorizontalLayoutGroup>() : box.AddComponent<VerticalLayoutGroup>(); x.spacing = d.F; x.childControlWidth = d.Yes; x.childControlHeight = d.Yes; x.childForceExpandWidth = d.Yes; x.childForceExpandHeight = d.Yes; x.childScaleWidth = d.Yes; x.childScaleHeight = d.Yes; x.reverseArrangement = d.Yes; g = x; }
                    g.padding = new RectOffset(d.Int(-5, 20), d.Int(0, 20), d.Int(0, 20), d.Int(-5, 20)); g.childAlignment = (TextAnchor)d.Int(0, 9);
                    if (d.Yes) { var f = box.AddComponent<ContentSizeFitter>(); f.horizontalFit = d.Of(ContentSizeFitter.FitMode.Unconstrained, ContentSizeFitter.FitMode.MinSize, ContentSizeFitter.FitMode.PreferredSize); f.verticalFit = d.Of(ContentSizeFitter.FitMode.Unconstrained, ContentSizeFitter.FitMode.MinSize, ContentSizeFitter.FitMode.PreferredSize); }
                    var kids = Enumerable.Range(0, d.Int(0, 7)).Select(i => { var k = new GameObject("k" + i, typeof(RectTransform)); k.transform.SetParent(box.transform, false); var r = (RectTransform)k.transform; r.sizeDelta = new Vector2(d.In(0f, 100f), d.In(0f, 100f)); if (d.Yes) r.localScale = new Vector3(d.In(0.2f, 2f), d.In(0.2f, 2f), 1f); if (d.Yes) { var e = k.AddComponent<LayoutElement>(); e.minWidth = d.In(-5f, 60f); e.preferredWidth = d.In(-5f, 120f); e.flexibleWidth = d.In(-1f, 2f); e.minHeight = d.In(-5f, 60f); e.preferredHeight = d.In(-5f, 120f); e.flexibleHeight = d.In(-1f, 2f); e.ignoreLayout = d.Int(0, 5) == 0; e.layoutPriority = d.Int(-1, 3); } if (d.Int(0, 6) == 0) k.SetActive(false); return r; }).ToArray();
                    LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)box.transform);
                    return g.GetType().Name + " " + S(((RectTransform)box.transform).rect) + " min " + S(g.minWidth) + " " + S(g.minHeight) + " pref " + S(g.preferredWidth) + " " + S(g.preferredHeight) + " flex " + S(g.flexibleWidth) + " " + S(g.flexibleHeight) + " : " + string.Join(" , ", kids.Select(k => S(k.anchoredPosition) + " " + S(k.sizeDelta) + " " + S(k.anchorMin)));
                }
                finally { UnityEngine.Object.DestroyImmediate(root); }
            }
            );
            yield return ("json", d =>
            {
                var o = new Outer { inner = d.Yes ? In(d) : null, list = d.Yes ? Enumerable.Range(0, d.Int(0, 3)).Select(_ => In(d)).ToList() : null, v = d.V3, c = d.C, b = d.Yes, d = d.F * 1.1, l = (long)d.Next() * d.Next(), text = Text(d), r = d.R, by = (byte)d.Next(), key = KeyCode.A, curve = d.Yes ? Curve(d) : null, mask = d.Int(0, 99) };
                var j = JsonUtility.ToJson(o, d.Yes); var back = JsonUtility.FromJson<Outer>(j); return (j + " => " + JsonUtility.ToJson(back)).Replace("\n", "\\n").Replace("\r", "\\r");
            }
            );
            yield return ("json-odd", d =>
            {
                var j = d.Of("{\"inner\":{\"a\":1.7}}", "{\"inner\":{\"a\":\"5\"}}", "{\"b\":1}", "{\"b\":\"true\"}", "{\"v\":{\"x\":1}}", "{\"list\":[null,{\"a\":2}]}", "{\"list\":{}}", "{\"text\":5}", "{\"text\":null}", "{\"text\":\"\\u00e9\\n\"}", "{\"l\":99999999999999999999}", "{\"by\":300}", "{\"by\":-1}", "{\"d\":1e400}", "{\"d\":\"NaN\"}", "{\"key\":\"A\"}", "{\"key\":98}", "{'b':true}", "{\"b\":true,}", "[1]", "", "null", "{", "{}x", "{\"b\":true/*c*/}", "{\"inner\":5}", "{\"c\":[1,2,3,4]}", "{\"a\":1,\"a\":2}", "{\"inner\":{\"f\":[1,\"2\",null,true]}}", "{\"hidden\":9,\"no\":9}", "\ufeff{\"b\":true}", "{\"B\":true}");
                string r; try { var o = JsonUtility.FromJson<Outer>(j); r = o == null ? "null" : JsonUtility.ToJson(o); } catch (Exception e) { r = e.GetType().Name + " " + e.Message; }
                return (j + " => " + r).Replace("\n", "\\n");
            }
            );
        }

        static readonly string[] fontNames = { "NotoSans-Regular", "GRAYSTROKE REGULAR SDF" };
        static TMP_FontAsset[] fonts;
        static TMP_FontAsset Font(Dice d)
        {
            fonts ??= fontNames.Select(n => Resources.FindObjectsOfTypeAll<TMP_FontAsset>().First(f => f.name == n)).ToArray();
            return d.Of(fonts);
        }

        static string Words(Dice d) => d.Of("a", "duplicant", "Oxygen Not", " ", "  ", "42.5", "x-y", "\n", "é", "Hydrogen gas,", "漢字", "-", "W", "\t", "it's", "\u00a0", "fi", "kg/s", "\u200b", "...", "A\u0301", "\r\n", "\u2026", "\u00ad", "。", "(", ")");

        /// A tag as people and mods write them: mostly right, now and then odd.
        static string Tag(Dice d, List<string> open)
        {
            if (open.Count > 0 && d.Int(0, 5) < 3) { int at = d.Int(0, 4) == 0 ? d.Int(0, open.Count) : open.Count - 1; var name = open[at]; open.RemoveAt(at); return "</" + name + ">"; }
            string n = d.Of("b", "i", "u", "s", "sup", "sub", "lowercase", "uppercase", "allcaps", "smallcaps", "mark", "font-weight", "color", "#", "alpha", "size", "cspace", "mspace", "voffset", "indent", "line-indent", "margin", "margin-left", "margin-right", "line-height", "width", "align", "rotate", "nobr", "noparse", "space", "pos", "page", "br", "zwsp", "nbsp", "link", "style", "nonsense", "gradient", "strikethrough", "font", "sprite");
            string color = d.Of("#ff0000", "#0f0", "#12345678", "#abcd", "red", "blue", "\"green\"", "\"#00ff88\"", "nocolor", "#12", "#GG0000", "orange", "RED", "grey", "lightblue");
            string number = d.Of("10", "20", "-5", "1.5em", "50%", "0", "30px", "+4", "-3", "120%", "2em", ".5em", "abc", "", "12.25", "\"14\"", "1e2", "15 ", "-0.5em", "100", "200%");
            string value = n switch
            {
                "color" or "mark" => "=" + color,
                "#" => "",
                "alpha" => "=" + d.Of("#80", "#00", "#FF", "80", "#8", "\"#40\""),
                "font-weight" => "=" + d.Of("400", "700", "\"900\"", "100", "450", "bold"),
                "size" or "cspace" or "mspace" or "voffset" or "indent" or "line-indent" or "margin" or "margin-left" or "margin-right" or "line-height" or "width" or "space" or "pos" => "=" + number,
                "rotate" => "=" + d.Of("45", "-90", "\"10\"", "x"),
                "align" => "=" + d.Of("left", "center", "right", "\"center\"", "justified", "flush", "middle", "\"right\"", "CENTER"),
                "link" => "=" + d.Of("\"OXYGEN\"", "OXYGEN", "\"a b\"", "\"\"", "'q'"),
                "style" => "=" + d.Of("\"KKeyword\"", "\"H1\"", "\"Title\"", "KKeyword", "\"nope\"", "\"KLink\"", "\"C1\""),
                "gradient" => "=" + d.Of("\"nope\"", "x"),
                "font" => "=" + d.Of("\"default\"", "\"nope\"", "default"),
                "sprite" => d.Of("=0", " index=1", " name=\"x\"", "=\"x\" index=0"),
                _ => "",
            };
            if (n == "#") n = d.Of("#ff8800", "#0f8", "#11223344", "#12345", "#xyz", "#1234");
            else if (n != "br" && n != "page" && n != "zwsp" && n != "nbsp" && n != "space" && n != "pos" && n != "sprite" && n != "nonsense" && n != "gradient") open.Add(n);
            else if (d.Int(0, 8) == 0) open.Add(n);
            string tag = "<" + n + value + ">";
            switch (d.Int(0, 30))
            {
                case 0: return tag.ToUpperInvariant();
                case 1: return tag.Substring(0, tag.Length - 1);
                case 2: return "<" + " " + tag.Substring(1);
                case 3: return tag.Substring(0, tag.Length - 1) + " >";
                case 4: return tag.Replace("=", " = ");
                case 5: return tag.Substring(0, tag.Length - 1) + "/>";
                case 6: return "<" + tag;
                default: return tag;
            }
        }

        static string Rich(Dice d, int tags)
        {
            var b = new StringBuilder();
            var open = new List<string>();
            for (int i = d.Int(2, 14); i > 0; i--) b.Append(d.Int(0, 10) < tags ? Tag(d, open) : Words(d));
            return b.ToString();
        }

        static int s_TagAt;
        static int s_TagTextAt;
        static int s_GameTextAt;
        static List<string> s_GameTexts;

        // Every LocString of the game's that has a tag or a line feed, in the order of their names.
        static List<string> GameTexts()
        {
            var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var type in typeof(LocString).Assembly.GetTypes())
            {
                if (type.FullName == null || !type.FullName.StartsWith("STRINGS.", StringComparison.Ordinal)) continue;
                foreach (var field in type.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public))
                    if (field.FieldType == typeof(LocString) && field.GetValue(null) is LocString { text: { } text } && (text.Contains("<") || text.Contains("\n")))
                        found[type.FullName + "." + field.Name] = text;
            }
            return found.Values.Distinct().ToList();
        }

        static readonly string[] TagNames =
        {
            "b", "i", "u", "s", "strikethrough", "sup", "sub", "lowercase", "uppercase", "allcaps", "smallcaps", "mark", "font-weight", "color", "#FF0000", "#F00", "alpha", "font", "material", "gradient", "size", "cspace", "mspace", "voffset",
            "indent", "line-indent", "margin", "margin-left", "margin-right", "line-height", "width", "align", "rotate", "nobr", "noparse", "space", "pos", "page", "br", "cr", "zwsp", "zwj", "nbsp", "shy", "sprite", "link", "a", "style", "scale", "duospace", "action", "liga", "table", "nothing",
        };

        static readonly string[] TagForms =
        {
            "<T>X</T>", "<T=10>X</T>", "<T=\"10\">X</T>", "<T=1e1>X</T>", "<T=10px>X</T>", "<T=2em>X</T>", "<T=50%>X</T>", "<T=+2>X</T>", "<T=-2>X</T>", "<T=>X</T>", "<T=abc>X</T>", "<T=#80>X</T>", "<T=#FF0000>X</T>", "<T=red>X</T>", "<T=\"center\">X</T>",
            "<T = 10>X</T>", "<T 10>X</T>", "< T=10>X</T>", "<T=10 >X</ T>", "<T=10/>X</T >", "<T=10 color=#00FF00>X</T>", "<T=.5>X</T>", "<T='10'>X</T>", "</T>X", "<T=10>X", "<T=700>X</T>",
        };

        // Tags within tags of the same kind, and forms the table above leaves out.
        static readonly string[] TagTexts =
        {
            "A<size=10>B<size=20>C</size>D</size>E\nF", "A<size=10>B\nC<size=20>D\nE</size>F\nG</size>H\nI", "A<size=10>B</size></size>C", "A<size=10>B<size=20>C\nD", "A<size=50%>B<size=50%>C</size>D</size>E\nF",
            "A<size=50%>B\nC<size=50%>D\nE</size>F\nG</size>H\nI", "A<size=50%>B</size></size>C", "A<size=50%>B<size=50%>C\nD", "A<size=20>B<size=50%>C</size>D</size>E\nF", "A<size=20>B\nC<size=50%>D\nE</size>F\nG</size>H\nI",
            "A<size=20>B</size></size>C", "A<size=20>B<size=50%>C\nD", "A<size=+4>B<size=+4>C</size>D</size>E\nF", "A<size=+4>B\nC<size=+4>D\nE</size>F\nG</size>H\nI", "A<size=+4>B</size></size>C", "A<size=+4>B<size=+4>C\nD",
            "A<size=20>B<size=+4>C</size>D</size>E\nF", "A<size=20>B\nC<size=+4>D\nE</size>F\nG</size>H\nI", "A<size=20>B</size></size>C", "A<size=20>B<size=+4>C\nD", "A<cspace=2>B<cspace=5>C</cspace>D</cspace>E\nF",
            "A<cspace=2>B\nC<cspace=5>D\nE</cspace>F\nG</cspace>H\nI", "A<cspace=2>B</cspace></cspace>C", "A<cspace=2>B<cspace=5>C\nD", "A<mspace=12>B<mspace=20>C</mspace>D</mspace>E\nF",
            "A<mspace=12>B\nC<mspace=20>D\nE</mspace>F\nG</mspace>H\nI", "A<mspace=12>B</mspace></mspace>C", "A<mspace=12>B<mspace=20>C\nD", "A<voffset=5>B<voffset=-5>C</voffset>D</voffset>E\nF",
            "A<voffset=5>B\nC<voffset=-5>D\nE</voffset>F\nG</voffset>H\nI", "A<voffset=5>B</voffset></voffset>C", "A<voffset=5>B<voffset=-5>C\nD", "A<indent=10>B<indent=30>C</indent>D</indent>E\nF",
            "A<indent=10>B\nC<indent=30>D\nE</indent>F\nG</indent>H\nI", "A<indent=10>B</indent></indent>C", "A<indent=10>B<indent=30>C\nD", "A<line-indent=10>B<line-indent=30>C</line-indent>D</line-indent>E\nF",
            "A<line-indent=10>B\nC<line-indent=30>D\nE</line-indent>F\nG</line-indent>H\nI", "A<line-indent=10>B</line-indent></line-indent>C", "A<line-indent=10>B<line-indent=30>C\nD",
            "A<margin=10>B<margin=30>C</margin>D</margin>E\nF", "A<margin=10>B\nC<margin=30>D\nE</margin>F\nG</margin>H\nI", "A<margin=10>B</margin></margin>C", "A<margin=10>B<margin=30>C\nD",
            "A<margin-left=10>B<margin-left=30>C</margin-left>D</margin-left>E\nF", "A<margin-left=10>B\nC<margin-left=30>D\nE</margin-left>F\nG</margin-left>H\nI", "A<margin-left=10>B</margin-left></margin-left>C",
            "A<margin-left=10>B<margin-left=30>C\nD", "A<margin-right=10>B<margin-right=30>C</margin-right>D</margin-right>E\nF", "A<margin-right=10>B\nC<margin-right=30>D\nE</margin-right>F\nG</margin-right>H\nI",
            "A<margin-right=10>B</margin-right></margin-right>C", "A<margin-right=10>B<margin-right=30>C\nD", "A<line-height=10>B<line-height=40>C</line-height>D</line-height>E\nF",
            "A<line-height=10>B\nC<line-height=40>D\nE</line-height>F\nG</line-height>H\nI", "A<line-height=10>B</line-height></line-height>C", "A<line-height=10>B<line-height=40>C\nD",
            "A<width=30>B<width=60>C</width>D</width>E\nF", "A<width=30>B\nC<width=60>D\nE</width>F\nG</width>H\nI", "A<width=30>B</width></width>C", "A<width=30>B<width=60>C\nD",
            "A<rotate=15>B<rotate=45>C</rotate>D</rotate>E\nF", "A<rotate=15>B\nC<rotate=45>D\nE</rotate>F\nG</rotate>H\nI", "A<rotate=15>B</rotate></rotate>C", "A<rotate=15>B<rotate=45>C\nD",
            "A<scale=2>B<scale=3>C</scale>D</scale>E\nF", "A<scale=2>B\nC<scale=3>D\nE</scale>F\nG</scale>H\nI", "A<scale=2>B</scale></scale>C", "A<scale=2>B<scale=3>C\nD", "A<align=center>B<align=right>C</align>D</align>E\nF",
            "A<align=center>B\nC<align=right>D\nE</align>F\nG</align>H\nI", "A<align=center>B</align></align>C", "A<align=center>B<align=right>C\nD", "A<font-weight=700>B<font-weight=300>C</font-weight>D</font-weight>E\nF",
            "A<font-weight=700>B\nC<font-weight=300>D\nE</font-weight>F\nG</font-weight>H\nI", "A<font-weight=700>B</font-weight></font-weight>C", "A<font-weight=700>B<font-weight=300>C\nD",
            "A<color=red>B<color=blue>C</color>D</color>E\nF", "A<color=red>B\nC<color=blue>D\nE</color>F\nG</color>H\nI", "A<color=red>B</color></color>C", "A<color=red>B<color=blue>C\nD",
            "A<color=#FF000080>B<color=#00FF00>C</color>D</color>E\nF", "A<color=#FF000080>B\nC<color=#00FF00>D\nE</color>F\nG</color>H\nI", "A<color=#FF000080>B</color></color>C", "A<color=#FF000080>B<color=#00FF00>C\nD",
            "A<mark=#FF000080>B<mark=#00FF0040>C</mark>D</mark>E\nF", "A<mark=#FF000080>B\nC<mark=#00FF0040>D\nE</mark>F\nG</mark>H\nI", "A<mark=#FF000080>B</mark></mark>C", "A<mark=#FF000080>B<mark=#00FF0040>C\nD",
            "A<style=KKeyword>B<style=KLink>C</style>D</style>E\nF", "A<style=KKeyword>B\nC<style=KLink>D\nE</style>F\nG</style>H\nI", "A<style=KKeyword>B</style></style>C", "A<style=KKeyword>B<style=KLink>C\nD",
            "A<link=a>B<link=b>C</link>D</link>E\nF", "A<link=a>B\nC<link=b>D\nE</link>F\nG</link>H\nI", "A<link=a>B</link></link>C", "A<link=a>B<link=b>C\nD", "A<sup>B<sup>C</sup>D</sup>E\nF",
            "A<sup>B\nC<sup>D\nE</sup>F\nG</sup>H\nI", "A<sup>B</sup></sup>C", "A<sup>B<sup>C\nD", "A<sub>B<sub>C</sub>D</sub>E\nF", "A<sub>B\nC<sub>D\nE</sub>F\nG</sub>H\nI", "A<sub>B</sub></sub>C", "A<sub>B<sub>C\nD",
            "A<nobr>B<nobr>C</nobr>D</nobr>E\nF", "A<nobr>B\nC<nobr>D\nE</nobr>F\nG</nobr>H\nI", "A<nobr>B</nobr></nobr>C", "A<nobr>B<nobr>C\nD", "A<b>B<b>C</b>D</b>E\nF", "A<b>B\nC<b>D\nE</b>F\nG</b>H\nI", "A<b>B</b></b>C",
            "A<b>B<b>C\nD", "A<i>B<i>C</i>D</i>E\nF", "A<i>B\nC<i>D\nE</i>F\nG</i>H\nI", "A<i>B</i></i>C", "A<i>B<i>C\nD", "A<u>B<u>C</u>D</u>E\nF", "A<u>B\nC<u>D\nE</u>F\nG</u>H\nI", "A<u>B</u></u>C", "A<u>B<u>C\nD",
            "A<s>B<s>C</s>D</s>E\nF", "A<s>B\nC<s>D\nE</s>F\nG</s>H\nI", "A<s>B</s></s>C", "A<s>B<s>C\nD", "A<uppercase>B<uppercase>C</uppercase>D</uppercase>E\nF",
            "A<uppercase>B\nC<uppercase>D\nE</uppercase>F\nG</uppercase>H\nI", "A<uppercase>B</uppercase></uppercase>C", "A<uppercase>B<uppercase>C\nD", "A<lowercase>B<lowercase>C</lowercase>D</lowercase>E\nF",
            "A<lowercase>B\nC<lowercase>D\nE</lowercase>F\nG</lowercase>H\nI", "A<lowercase>B</lowercase></lowercase>C", "A<lowercase>B<lowercase>C\nD", "A<smallcaps>B<smallcaps>C</smallcaps>D</smallcaps>E\nF",
            "A<smallcaps>B\nC<smallcaps>D\nE</smallcaps>F\nG</smallcaps>H\nI", "A<smallcaps>B</smallcaps></smallcaps>C", "A<smallcaps>B<smallcaps>C\nD", "<br>X", "<BR>X", "<Br>X", "<brown>X", "<brX", "<br/>X", "<br />X", "<BR/>X",
            "<brr>X", "<b r>X", "<zwspX>Y", "<ZWSP>Y", "<nbspq>Y", "<shyly>Y", "<crab>Y", "<zwjx>Y", "<styles>Y</style>Z", "</styleX>Y", "</STYLE>Y", "<STYLE=\"KKeyword\">X</STYLE>Y", "<style=KKeyword>X</style>Y",
            "<style=\"kkeyword\">X</style>Y", "<Style=\"KKeyword\">X</Style>Y", "<color=red><alpha=#80>A<color=blue>B</color>C</color>D", "<alpha=#80>A<color=red>B</color>C", "<alpha=#80>A<color=#ff000040>B</color>C",
            "<alpha=#80></color>A", "<alpha=#80>A<#FF0000>B</color>C", "<alpha=#GG>A", "<alpha=#8>A", "<alpha=80>A", "<alpha=#80>A<alpha=#FF>B", "<color=red>A<alpha=#40>B</color>C", "<color=#FF000040>A</color>B",
            "<color=#FF0000FF>A</color>B", "<color=red>A", "<alpha=#FF>A", "<alpha=\"#80\">A", "<ALPHA=#80>A", "<COLOR=RED>A</COLOR>B", "<Color=Red>A</Color>B", "<color=\"RED\">A</color>B", "<COLOR=\"#ff0000\">A</COLOR>B",
            "<color='red'>A</color>B", "<color= red>A</color>B", "<color =red>A</color>B", "<color=red >A</color>B", "<color=redd>A</color>B", "<color=cyan>A</color>B", "<color=magenta>A</color>B", "<color=grey>A</color>B",
            "<color=gray>A</color>B", "<color=brown>A</color>B", "<color=lightblue>A</color>B", "<color=black>A</color>B", "<color=green>A</color>B", "<color=white>A</color>B", "<color=orange>A</color>B",
            "<color=purple>A</color>B", "<color=yellow>A</color>B", "<color=lime>A</color>B", "<color=#F00>A</color>B", "<color=#F008>A</color>B", "<color=#FF00>A</color>B", "<color=FF0000>A</color>B",
            "<color=#FF0000>A</#FF0000>B", "<#F008>A</color>B", "<#FF000080>A</color>B", "<#red>A", "<#12345>A", "<ALIGN=\"CENTER\">A", "<Align=Center>A", "<align=\"justified\">A", "<align=flush>A", "<align=middle>A",
            "<align=justify>A", "<sprite>A", "<sprite index=3>A", "<sprite index=0>A", "<sprite=3>A", "<sprite=0>A", "<sprite index=1 tint=1>A", "<sprite index=3 color=#FF0000>A", "<sprite=3 color=#FF0000>A",
            "<sprite index=9999>A", "<sprite index=\"3\">A", "<sprite=\"oni_sprite_assets\" name=\"oni_sprite_assets_0\">A", "<sprite=oni_sprite_assets name=oni_sprite_assets_1>A", "<sprite name=\"oni_sprite_assets_0\">A",
            "<sprite index=-1>A", "<link=\"a\">X</link><link=\"b\">Y</link>Z", "<link=\"a\"></link>X", "A<link=\"a\"></link>", "<link=\"a\">X", "<link=\"a\">X<link=\"b\">Y</link>Z</link>", "<link=\"a b\">X</link>Y",
            "<link=a b>X</link>Y", "<link=\"A\">X</link>Y", "<LINK=\"a\">X</LINK>Y", "<link=\"a\">X</link></link>Y", "<link=\"a\"><b>X</b>\nY</link>Z", "<link=\"12\">X</link>Y", "<link=\"12px\">X</link>Y",
            "<link=\"1a\">X</link>Y", "<link=1_2>X</link>Y", "<margin=-5>X", "<margin=-5>X</margin>Y", "<margin left=10 right=20>X", "<margin left=10px>X", "<margin right=20>X</margin>Y", "<margin left=\"10\">X",
            "<margin left=10%>X", "<margin=5 left=10>X", "<mark color=#FF000080>X</mark>Y", "<mark color=#FF000080 padding=\"1,2,3,4\">X</mark>Y", "<mark=#FF000080 padding=5>X</mark>Y", "<mark padding=\"1,2,3,4\">X</mark>Y",
            "<b >X</b>Y", "<b/>X", "<b/ >X", "</b >X", "< b>X", "<>X", "<<b>X</b>Y", "<b<i>X</i>Y", "<b><i>X</b>Y</i>Z", "<b>X</b></b>Y", "<b><b>X</b>Y</b>Z", "<B>X</B>Y", "<I>X</I>Y", "<u>X<color=red>Y</u>Z",
            "<color=red><u>X</color>Y</u>Z", "<u color=#FF0000>X</u>Y", "<s color=#FF0000>X</s>Y", "<sup><sub>X</sup>Y</sub>Z", "<sub><sup>X</sub>Y</sup>Z", "<sup><size=150%>X</size>Y</sup>Z", "<size=150%><sup>X</sup>Y</size>Z",
            "<smallcaps><uppercase>xy</uppercase>zw</smallcaps>v", "<allcaps>x</allcaps>y", "<allcaps>x</uppercase>y", "<uppercase>x</allcaps>y", "<lowercase>X<uppercase>y</uppercase>Z</lowercase>W",
            "<noparse><b>X</b></noparse>Y", "<noparse><br>X</noparse>Y", "<NOPARSE><b>X</NOPARSE>Y", "<noparse>X<noparse>Y</noparse>Z", "a < b and c > d", "1<2", "<3 you", "a<b", "<unknown>X", "<un known>X", "</unknown>X",
            "<font=\"nothing\">X", "<size=12em>X", "<size=1.5em>X", "<size=1,5>X", "<size=+10%>X", "<size=-20%>X", "<size=150 %>X", "<size= 20>X", "<size=020>X", "<size=20.5>X", "<size=--5>X", "<size=1.5.5>X", "<size=20pt>X",
            "<size=0>X", "<size=-20>X", "<size=\"150%\">X", "<voffset=0.5em>X", "<voffset=-0.5em>X", "<line-height=1.5em>X\nY", "<line-height=150%>X\nY", "<line-height=0>X\nY", "<line-height=-10>X\nY", "<space=-5>X",
            "<space=2em>X", "<pos=2em>X", "<pos=-5>X", "<pos=150%>X", "<indent=-5>X", "<cspace=-0.5em>XY", "<cspace=0>XY", "<mspace=0>XY", "<mspace=-5>XY", "<mspace=0.5em>XY", "<mspace=10 duospace>X:Y",
            "<mspace=10 duospace=1>X:Y", "<rotate=-45>X", "<rotate=\"90\">X", "<scale=0.5>X</scale>Y", "<scale=0>X", "<scale=-1>XY", "<scale=2><b>XY</b></scale>Z", "<scale=2><cspace=5>XY</cspace></scale>Z",
            "<scale=2><u>XY</u></scale>Z", "<scale=2><sprite index=0></scale>Z", "<width=0>X", "<width=-5>X", "<nobr>X Y</nobr>Z", "<action=a>X</action>Y", "<page>X", "X<page>Y",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<link=\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\">A</link>B",
            "<xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx><b>A</b>B",
            "<xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx><b>A</b>B",
            "<xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx><b>A</b>B",
            "<xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx><b>A</b>B",
            "<xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx><b>A</b>B",
            "<xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx><b>A</b>B",
            "<xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx><b>A</b>B",
            "<color=\"#ff0000\">A</color>B", "<color='#ff0000'>A</color>B", "<color=\"#F00\">A</color>B", "<color=#GG0000>A</color>B", "<color=#ff>A</color>B", "<color=\"#FF000080\">A</color>B", "<Color=\"Red\">A</Color>B",
            "<color=#ff0000 >A</color>B", "<color=#ff0000 x=1>A</color>B", "<color=\"red\" x=1>A</color>B", "<mark=\"#FF000080\">X</mark>Y", "<mark=#FF0000>X</mark>Y", "<mark=red>X</mark>Y", "<size=\"2em\">X", "<size=\"+4\">X",
            "<indent=\"50%\">X", "<indent=\"2em\">X", "<pos=\"50%\">X", "<line-height=\"150%\">X\nY", "<voffset=\"1em\">XY", "<cspace=\"1em\">XY", "<mspace=\"1em\">XY", "<margin left=\"50%\">X", "<margin left=\"2em\">X",
            "<margin left=2em right=1em>X", "<margin left=5></margin>X", "<size=abc5>X", "<size=5abc>X", "<size=5%abc>X", "<size=5e>X", "<size=5p>X", "<size=5.>X", "<size=1.25>X", "<size=1.256>X", "<size=12345>X", "<size=.>X",
            "<size=->X", "<size=+>X", "<size=5-3>X", "<size=1 2>X", "<size=E>X", "<size=2E>X", "<size=2PX>X", "<margin-left=-5>X", "<margin=-5%>X", "<margin left=-5>X", "<mspace=10 duospace=1>.,:;!", "<mspace=10 duospace=1>il",
            "<mspace=10 duospace=0>.:", "<mspace=10 duospace=1>X.Y", "<sup>a<sub>b<sup>c</sub>d</sup>e</sup>f", "<sup>a</sub>b</sup>c", "<sub>a</sup>b</sub>c", "<size=20><sup>a</size>b</sup>c",
            "<sup>a<size=20>b<sup>c</sup>d</size>e</sup>f", "<sup>a</sup></sup><sup>b</sup>c", "<sup><b><i>a</i></b></sup>b", "<sup><voffset=5>a</voffset>b</sup>c", "<smallcaps><sup>aB</sup>c</smallcaps>", "<sup>a\nb</sup>c",
            "<width=100>A<width=50%>B</width>C</width>D", "<font-weight=700>X</font-weight>Y", "<font-weight=900>X", "<font-weight=100>X", "<font-weight=750>X", "<font-weight=bold>X",
            "<line-indent=10>A<line-indent=30>B</line-indent>C\nD", "<indent=10><line-indent=20>A\nB</line-indent>\nC</indent>\nD", "<margin=10>A</margin>\nB", "<align=right>A</align>\nB", "<alpha=#80><color=red>A",
            "<color=red><alpha=#80></color><color=blue>A", "<alpha=#00>A<alpha=#FF>B", "<alpha=#80 >A", "<alpha=#80 x=1>A", "<alpha=#8 >A", "<u><alpha=#80>A</u>B", "<alpha=#80><u>A</u>B", "<alpha=#80><s>A</s>B",
            "<alpha=#80><mark=#FF0000FF>A</mark>B", "<alpha=#80><gradient=\"x\">A", "<b>A</b><i>B</i>", "<i>A", "<b><i>A", "<i>漢", "<b><i>漢", "<nbsp=>A", "<br>A<BR >B", "<shy >A", "<zwj>A", "A<cr>B", "<noparse>A</noparse >B",
            "</ b>A", "<//b>A", "<b//>A", "<b=\">A</b>B", "<link=\">A</link>B", "<link=\"a>A</link>B", "<link=a\">A</link>B", "<link='a b'>A</link>B", "<size=\">A", "<b\"x>y\">A</b>B", "<link=\"a>b\">A</link>B",
            "<color=#FF0000FF00>A", "<#FF0000 >A", "<#F00 1>A", "<#F0000>A", "<#F00>A</color>B", "<#abc>A", "<#1>A", "<#12>A", "<#123>A", "<#xyz>A", "<#tag1>A",
            "<voffset=5><i>A", "<voffset=10><i>A", "<voffset=-5><i>A", "<sup><i>A", "<sub><i>A", "<size=28><voffset=5><i>A", "<size=28><sup><i>A", "<sup><voffset=5><i>A", "<size=28><i>A", "<sup><sup><i>A", "<voffset=1em><i>A",
            "<size=28><voffset=1em>A", "<sup><voffset=1em>A", "<voffset=5><sup>A</sup>B", "<voffset=5><sup>A</voffset>B</sup>C", "<size=28><voffset=1em>A</size>B", "A\rB", "A\r\nB", "<indent=20>A<cr>B", "<line-indent=20>A<cr>B",
            "<line-indent=20>A\nB<cr>C", "<indent=20>A\nB<cr>C", "ABCDE<cr>B", "<align=right>ABCDE<cr>B", "<align=center>ABCDE<cr>B", "<margin=10>A<cr>B", "<br>A\r", "AB\r", "<indent=15>A\n</indent>B",
            "<indent=15>A\n</indent>B\nC", "<indent=15>A\n<indent=30>B", "<indent=15>A\n</indent><indent=30>B", "<indent=15></indent>A", "<indent=15></indent>A\nB", "<line-indent=15></line-indent>A",
            "<line-indent=20>A\n<indent=10>B", "<indent=10>A\n<line-indent=20>B", "<line-indent=20>A\n</line-indent>B", "<line-indent=20><indent=10>A", "<indent=10><line-indent=20>A", "A\n<indent=10></indent>B",
            "<indent=10>\n</indent>A", "<align=right><indent=15>A\n</indent>B", "<align=center><indent=15>A\n</indent>B", "@80 <nobr>Hydrogen, 20% full</nobr>", "@80 <nobr>aaa bbb ccc ddd eee fff</nobr>",
            "@80 xx <nobr>aaa bbb ccc ddd eee fff</nobr> yy", "@80 xx<nobr>aaa bbb ccc ddd eee fff</nobr>yy", "@80 <nobr>Hydrogen, 20%</nobr>self-made", "@80 aaaa <nobr>bbb ccc ddd</nobr>",
            "@80 <nobr>aaaa bbbb</nobr> <nobr>cccc dddd eeee ffff</nobr>", "@80 <nobr>aaaaaaaaaaaaaaaaaaaaaaa bbb</nobr>", "@80 <indent=15>aaaaa bbbbb ccccc</indent> ddddd eeeee", "@80 <cspace=2>aaaaa bbbbb</cspace> ccc",
            "@80 <cspace=2>aaaaa </cspace>bbbbb ccc", "@80 aaaaa<align=right>bbbbb cc", "@80 aaaaa bbbbb<margin=10> ccc ddd</margin> eee fff",
            "@w0 aaa bbb", "@w1 aaa bbb", "@w2 aaa bbb ccc", "@w1 aaa, bbb", "@w1 (aaa) bbb", "@w2 aaa-bbb ccc", "@w1  aaa bbb", "@w2 aaa\nbbb\nccc", "@w1 <u>aaa bbb</u>", "@w3 aaa", "<u>A</u>B", "<u>A<color=red>B</color>C</u>D",
            "<s>A<color=red>B</color>C</s>D", "<color=red><u>AB</u></color>", "<mark=#FF0000FF>AB</mark>C", "<mark=#FF000040>AB</mark>C", "<mark>AB</mark>C", "<alpha=#40><u>AB</u>C", "<alpha=#40><mark=#FF0000FF>AB</mark>C",
            "<sub><u>AB</u></sub>C", "<u>A<sup>B</sup>C</u>", "<u>A<size=28>B</size>C</u>", "<sprite index=1>A", "<color=red><sprite index=1>A", "<color=red><sprite index=1 tint=1>A", "<alpha=#40><sprite index=1>A",
            "<sprite index=1 color=#00FF0040>A",
        };

        static readonly (string, string)[] CommonTags =
        {
            ("b", ""), ("b", ""), ("i", ""), ("u", ""), ("s", ""), ("color", "=#ff8800"), ("color", "=\"red\""), ("color", "=#12345678"), ("size", "=10"), ("size", "=150%"), ("size", "=+4"), ("link", "=\"OXYGEN\""), ("sup", ""), ("sub", ""),
            ("indent", "=15"), ("indent", "=10%"), ("style", "=\"KKeyword\""), ("style", "=\"KLink\""), ("alpha", "=#80"), ("mark", "=#ffff0044"), ("align", "=\"center\""), ("align", "=right"), ("line-height", "=120%"), ("line-height", "=10"), ("margin", "=10"), ("space", "=10"),
            ("pos", "=50%"), ("pos", "=60"), ("voffset", "=5"), ("nobr", ""), ("noparse", ""), ("uppercase", ""), ("smallcaps", ""), ("br", ""), ("line-indent", "=10"), ("cspace", "=2"), ("mspace", "=12"), ("font-weight", "=700"), ("rotate", "=15"), ("width", "=70"),
        };

        static string Tagged(Dice d, string inner)
        {
            var (tag, value) = CommonTags[d.Int(0, CommonTags.Length)];
            return d.Int(0, 30) == 0 ? inner : tag is "space" or "pos" or "br" or "alpha" ? "<" + tag + value + ">" + inner : "<" + tag + value + ">" + inner + "</" + tag + ">";
        }

        static void Common(Dice d, StringBuilder b, int parts, int depth)
        {
            for (; parts > 0; parts--)
            {
                if (depth > 2 || d.Int(0, 10) < 6)
                {
                    b.Append(d.Of("Duplicants", "breathe Oxygen", "42.5 kg", "(Hot)", "a", "Hydrogen, 20%", "self-made", "it's", "Water:", "•", "é", "漢字", "WAVE", "Too long to fit on one line of this box", "+10"));
                    b.Append(d.Of(" ", " ", " ", "\n", ", ", ""));
                    continue;
                }
                var (tag, value) = CommonTags[d.Int(0, CommonTags.Length)];
                b.Append('<').Append(tag).Append(value).Append('>');
                if (tag is "space" or "pos" or "br" or "alpha") continue;
                Common(d, b, d.Int(1, 4), depth + 1);
                b.Append("</").Append(tag).Append('>');
            }
        }

        static string Shown(string s) => string.Concat((s ?? "null").Select(c => c < ' ' || c > '~' ? "{" + ((int)c).ToString("x") + "}" : c.ToString()));

        /// What a text makes of its string: one "KEY=value" a kind, so a difference can be told apart.
        static string Told(TMP_Text t)
        {
            var i = t.textInfo;
            var b = new StringBuilder();
            b.Append(" | counts=").Append(i.characterCount + " " + i.spaceCount + " " + i.wordCount + " " + i.linkCount + " " + i.lineCount + " " + i.pageCount);
            var c = Enumerable.Range(0, i.characterCount).Select(k => i.characterInfo[k]).ToArray();
            string All(Func<TMP_CharacterInfo, string> of) => string.Join(" ", c.Select(of));
            b.Append(" | chars=").Append(All(x => ((int)x.character).ToString("x")));
            b.Append(" | index=").Append(All(x => x.index.ToString()));
            b.Append(" | style=").Append(All(x => ((int)x.style).ToString()));
            b.Append(" | size=").Append(All(x => S(x.pointSize)));
            b.Append(" | color=").Append(All(x => x.isVisible ? ColorUtility.ToHtmlStringRGBA(x.color) : "-"));
            b.Append(" | visible=").Append(All(x => x.isVisible ? "1" : "0"));
            b.Append(" | line=").Append(All(x => x.lineNumber + "." + x.pageNumber));
            b.Append(" | origin=").Append(All(x => S(x.origin)));
            b.Append(" | advance=").Append(All(x => S(x.xAdvance)));
            b.Append(" | baseline=").Append(All(x => S(x.baseLine)));
            b.Append(" | quad=").Append(All(x => x.isVisible ? S(x.bottomLeft.x) + "," + S(x.bottomLeft.y) + "," + S(x.topRight.x) + "," + S(x.topRight.y) : "-"));
            b.Append(" | drawn=").Append(All(x => x.isVisible ? ColorUtility.ToHtmlStringRGBA(x.vertex_TL.color) : "-"));
            b.Append(" | lines drawn=").Append(Decorations(i));
            b.Append(" | links=").Append(string.Join(" ", Enumerable.Range(0, i.linkCount).Select(k => Shown(i.linkInfo[k].GetLinkID()) + ":" + i.linkInfo[k].linkTextfirstCharacterIndex + "+" + i.linkInfo[k].linkTextLength)));
            b.Append(" | words=").Append(string.Join(" ", Enumerable.Range(0, i.wordCount).Select(k => i.wordInfo[k].firstCharacterIndex + "-" + i.wordInfo[k].lastCharacterIndex)));
            b.Append(" | lines=").Append(string.Join(" ", Enumerable.Range(0, i.lineCount).Select(k => { var l = i.lineInfo[k]; return l.firstCharacterIndex + "-" + l.lastCharacterIndex + "," + l.firstVisibleCharacterIndex + "-" + l.lastVisibleCharacterIndex + "," + S(l.length) + "," + S(l.ascender) + "," + S(l.descender) + "," + S(l.maxAdvance) + "," + l.alignment; })));
            b.Append(" | parsed=").Append(Shown(t.GetParsedText()));
            b.Append(" | preferred=").Append(S(t.preferredWidth) + " " + S(t.preferredHeight));
            b.Append(" | values=").Append(S(t.GetPreferredValues()));
            return b.ToString();
        }

        // The first corner and the color of each quad after the characters': underlines and the like.
        static string Decorations(TMP_TextInfo i)
        {
            if (i.characterCount == 0 || i.meshInfo[0].vertices == null) return "";
            int from = Enumerable.Range(0, i.characterCount).Where(k => i.characterInfo[k].isVisible && i.characterInfo[k].materialReferenceIndex == 0).Select(k => i.characterInfo[k].vertexIndex + 4).DefaultIfEmpty(0).Max();
            var b = new StringBuilder();
            for (int v = from; v + 4 <= i.meshInfo[0].vertexCount && v < from + 48; v += 4)
                b.Append(b.Length > 0 ? " " : "").Append(S(i.meshInfo[0].vertices[v].x) + "," + S(i.meshInfo[0].vertices[v].y) + "," + S(i.meshInfo[0].vertices[v + 2].x) + "," + S(i.meshInfo[0].vertices[v + 2].y) + "," + ColorUtility.ToHtmlStringRGBA(i.meshInfo[0].colors32[v]));
            return b.ToString();
        }

        // What the text was set up with.
        static string Setup(TMP_Text t) => " | setup=" + t.font.name + "," + t.fontSize + "," + t.rectTransform.sizeDelta.x + "," + t.rectTransform.sizeDelta.y + "," + t.textWrappingMode + "," + t.overflowMode + "," + t.alignment
            + (t.enableAutoSizing ? ",auto=" + t.fontSizeMin + "-" + t.fontSizeMax : "") + (t.lineSpacing != 0f ? ",lineSpacing=" + t.lineSpacing : "") + (t.characterSpacing != 0f ? ",characterSpacing=" + t.characterSpacing : "")
            + (t.fontStyle != 0 ? ",style=" + (int)t.fontStyle : "") + (t.paragraphSpacing != 0f ? ",paragraphSpacing=" + t.paragraphSpacing : "") + (t.margin != Vector4.zero ? ",margin=" + S(t.margin.x) + "/" + S(t.margin.y) + "/" + S(t.margin.z) + "/" + S(t.margin.w) : "")
            + (t.maxVisibleCharacters < 9999 ? ",characters=" + t.maxVisibleCharacters : "") + (t.maxVisibleWords < 9999 ? ",words=" + t.maxVisibleWords : "");

        static string WithText(Action<TextMeshProUGUI> set)
        {
            var root = new GameObject("RandomText", typeof(RectTransform));
            try
            {
                root.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
                var go = new GameObject("text", typeof(RectTransform));
                go.transform.SetParent(root.transform, false);
                var t = go.AddComponent<TextMeshProUGUI>();
                set(t);
                // PROBE_RANDOM_TRACE: a file that holds the text being laid out, for one that ends the player.
                var trace = Environment.GetEnvironmentVariable("PROBE_RANDOM_TRACE");
                if (!string.IsNullOrEmpty(trace))
                    System.IO.File.WriteAllText(trace, t.text + "\n" + t.font.name + " " + t.fontSize + " " + t.enableAutoSizing + " " + t.fontSizeMin + "-" + t.fontSizeMax + " " + t.alignment + " " + t.textWrappingMode + " " + t.overflowMode + " " + t.rectTransform.sizeDelta + " " + t.fontStyle + " " + t.characterSpacing + " " + t.lineSpacing + " " + t.paragraphSpacing + " " + t.margin + " " + t.maxVisibleCharacters + "\n");
                string setup = Setup(t);
                t.ForceMeshUpdate();
                return "text=" + Shown(t.text) + Told(t) + setup;
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        static IEnumerable<(string, Func<Dice, string>)> TextCalls()
        {
            yield return ("richtext", d => WithText(t =>
            {
                t.font = Font(d);
                t.fontSize = d.Of(14f, 18f, 24f);
                t.alignment = TextAlignmentOptions.TopLeft;
                t.textWrappingMode = TextWrappingModes.NoWrap;
                t.rectTransform.sizeDelta = new Vector2(600f, 200f);
                t.text = Rich(d, 6);
            }));
            // What the game and mods write: whole words, common tags closed in order, and at most one
            // setting out of the ordinary, which is told.
            yield return ("textcommon", d =>
            {
                string odd = "-", mode = "";
                var told = WithText(t =>
                {
                    t.font = Font(d);
                    t.fontSize = d.Of(14f, 16f, 18f, 24f);
                    t.alignment = d.Of(TextAlignmentOptions.TopLeft, TextAlignmentOptions.Left, TextAlignmentOptions.Center, TextAlignmentOptions.Top, TextAlignmentOptions.Right, TextAlignmentOptions.BottomLeft);
                    t.textWrappingMode = d.Of(TextWrappingModes.Normal, TextWrappingModes.Normal, TextWrappingModes.NoWrap);
                    t.overflowMode = d.Of(TextOverflowModes.Overflow, TextOverflowModes.Overflow, TextOverflowModes.Ellipsis, TextOverflowModes.Truncate);
                    t.rectTransform.sizeDelta = new Vector2(d.Of(80f, 150f, 300f), d.Of(20f, 60f, 300f));
                    odd = t.textWrappingMode + " " + t.alignment;
                    switch (d.Int(0, 12))
                    {
                        case 0: case 1: t.enableAutoSizing = true; t.fontSizeMin = d.Of(8f, 10f); t.fontSizeMax = d.Of(16f, 24f); odd += " auto"; break;
                        case 2: t.lineSpacing = d.Of(-10f, 10f, -30f); odd += " lineSpacing"; break;
                        case 3: t.characterSpacing = d.Of(-2f, 5f); odd += " characterSpacing"; break;
                        case 4: t.fontStyle = d.Of(FontStyles.Bold, FontStyles.Italic, FontStyles.UpperCase, FontStyles.Underline, FontStyles.SmallCaps); odd += " " + t.fontStyle; break;
                        case 5: t.paragraphSpacing = 10f; odd += " paragraph"; break;
                        case 6: t.margin = new Vector4(5f, 3f, 5f, 3f); odd += " margin"; break;
                        case 7: t.maxVisibleCharacters = d.Int(0, 20); odd += " maxVisible"; break;
                    }
                    var b = new StringBuilder();
                    Common(d, b, d.Int(2, 9), 0);
                    t.text = b.ToString();
                    mode = t.overflowMode.ToString();
                });
                return told.Replace(" | counts=", " | set=" + mode + " " + odd + " | counts=");
            }
            );
            // Every tag with every form of value, opened and closed, in turn.
            yield return ("texttags", d => WithText(t =>
            {
                t.font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().First(f => f.name == "NotoSans-Regular");
                t.fontSize = 14f;
                t.alignment = TextAlignmentOptions.TopLeft;
                t.textWrappingMode = TextWrappingModes.NoWrap;
                t.rectTransform.sizeDelta = new Vector2(400f, 200f);
                int at = s_TagAt++ % (TagNames.Length * TagForms.Length);
                t.text = "AB" + TagForms[at % TagForms.Length].Replace("T", TagNames[at / TagForms.Length]) + "CD";
            }));
            yield return ("tagtexts", d => WithText(t =>
            {
                t.font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().First(f => f.name == "NotoSans-Regular");
                t.fontSize = 14f;
                t.color = new Color32(255, 255, 255, 0x99);
                t.alignment = TextAlignmentOptions.TopLeft;
                t.textWrappingMode = TextWrappingModes.NoWrap;
                t.rectTransform.sizeDelta = new Vector2(400f, 200f);
                // "@80 " before a text: it wraps, 80 wide. "@w2 ": two words of it are visible.
                string text = TagTexts[s_TagTextAt++ % TagTexts.Length];
                if (text.StartsWith("@80 "))
                {
                    t.textWrappingMode = TextWrappingModes.Normal;
                    t.rectTransform.sizeDelta = new Vector2(80f, 200f);
                    text = text.Substring(4);
                }
                if (text.StartsWith("@w"))
                {
                    t.maxVisibleWords = text[2] - '0';
                    text = text.Substring(4);
                }
                t.text = text;
            }));
            // The game's own strings that have a tag or a line feed, as a tooltip sets them (wrapped, at
            // one of four widths), in sums: PROBE_RANDOM_SEEDS=9999 reaches them all.
            yield return ("textgame", d =>
            {
                s_GameTexts ??= GameTexts();
                if (s_GameTextAt >= s_GameTexts.Count) return "text= | end=" + s_GameTexts.Count;
                string text = s_GameTexts[s_GameTextAt++];
                int at = text.Length;  // the same settings for a text wherever it is in the list
                string sums = "";
                WithText(t =>
                {
                    t.font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().First(f => f.name == (at % 3 == 0 ? "GRAYSTROKE REGULAR SDF" : "NotoSans-Regular"));
                    t.fontSize = new[] { 14f, 12f, 16f, 18f }[at % 4];
                    t.alignment = at % 5 == 0 ? TextAlignmentOptions.Top : TextAlignmentOptions.TopLeft;
                    t.rectTransform.sizeDelta = new Vector2(new[] { 300f, 180f, 420f, 250f }[at / 4 % 4], 600f);
                    t.text = text;
                    t.ForceMeshUpdate();
                    var i = t.textInfo;
                    double origin = 0, baseline = 0, quad = 0;
                    long color = 0;
                    for (int k = 0; k < i.characterCount; k++)
                    {
                        var c = i.characterInfo[k];
                        origin += c.origin;
                        baseline += c.baseLine;
                        if (!c.isVisible) continue;
                        quad += c.bottomLeft.x + c.topRight.x * 2f + c.bottomLeft.y * 3f + c.topRight.y * 4f;
                        var v = c.vertex_TL.color;
                        color = (color * 31 + (v.r << 24 | v.g << 16 | v.b << 8 | v.a)) & 0xFFFFFFFF;
                    }
                    string starts = string.Join(" ", Enumerable.Range(0, i.lineCount).Select(k => i.lineInfo[k].firstCharacterIndex));
                    sums = " | counts=" + i.characterCount + " " + i.lineCount + " " + i.linkCount + " " + i.spriteCount + " | starts=" + starts + " | origin=" + S((float)origin) + " | baseline=" + S((float)baseline) + " | quad=" + S((float)quad) + " | color=" + color.ToString("X8") + " | preferred=" + S(t.preferredWidth) + " " + S(t.preferredHeight) + Setup(t);
                });
                return "text=" + Shown(text) + sums;
            }
            );
            // The same with one tag around a few words, to tell which tag a difference comes from.
            yield return ("textone", d =>
            {
                string odd = "-", mode = "";
                var told = WithText(t =>
                {
                    t.font = Font(d);
                    t.fontSize = d.Of(14f, 16f, 18f, 24f);
                    t.alignment = d.Of(TextAlignmentOptions.TopLeft, TextAlignmentOptions.Left, TextAlignmentOptions.Center, TextAlignmentOptions.Top, TextAlignmentOptions.Right, TextAlignmentOptions.BottomLeft);
                    t.textWrappingMode = d.Of(TextWrappingModes.Normal, TextWrappingModes.Normal, TextWrappingModes.NoWrap);
                    t.overflowMode = d.Of(TextOverflowModes.Overflow, TextOverflowModes.Overflow, TextOverflowModes.Ellipsis, TextOverflowModes.Truncate);
                    t.rectTransform.sizeDelta = new Vector2(d.Of(80f, 150f, 300f), d.Of(20f, 60f, 300f));
                    odd = t.textWrappingMode + " " + t.alignment;
                    switch (d.Int(0, 24))
                    {
                        case 0: case 1: t.enableAutoSizing = true; t.fontSizeMin = d.Of(8f, 10f); t.fontSizeMax = d.Of(16f, 24f); odd += " auto"; break;
                        case 2: t.lineSpacing = d.Of(-10f, 10f, -30f); odd += " lineSpacing"; break;
                        case 3: t.characterSpacing = d.Of(-2f, 5f); odd += " characterSpacing"; break;
                        case 4: t.fontStyle = d.Of(FontStyles.Bold, FontStyles.Italic, FontStyles.UpperCase, FontStyles.Underline, FontStyles.SmallCaps); odd += " " + t.fontStyle; break;
                        case 5: t.paragraphSpacing = 10f; odd += " paragraph"; break;
                        case 6: t.margin = new Vector4(5f, 3f, 5f, 3f); odd += " margin"; break;
                        case 7: t.maxVisibleCharacters = d.Int(0, 20); odd += " maxVisible"; break;
                    }
                    var b = new StringBuilder();
                    string inner = d.Of("breathe", "42.5 kg", "Water: ", "漢字", "WAVE", "it's (Hot) Oxygen", "a\nb", "é");
                    b.Append(d.Of("", "Duplicants ", "(Hot)", "+10\n")).Append(Tagged(d, inner)).Append(d.Of("", " WAVE", "self-made", "\nOxygen 20%", " "));
                    t.text = b.ToString();
                    mode = t.overflowMode.ToString();
                });
                return told.Replace(" | counts=", " | set=" + mode + " " + odd + " | counts=");
            }
            );
            yield return ("textlayout", d => WithText(t =>
            {
                t.font = Font(d);
                t.fontSize = d.Of(14f, 18f, 24f);
                t.alignment = d.Of(TextAlignmentOptions.TopLeft, TextAlignmentOptions.Center, TextAlignmentOptions.BottomRight, TextAlignmentOptions.TopJustified, TextAlignmentOptions.Flush, TextAlignmentOptions.BaselineLeft, TextAlignmentOptions.MidlineRight, TextAlignmentOptions.CaplineLeft, TextAlignmentOptions.TopGeoAligned);
                t.textWrappingMode = d.Of(TextWrappingModes.Normal, TextWrappingModes.Normal, TextWrappingModes.NoWrap, TextWrappingModes.PreserveWhitespace, TextWrappingModes.PreserveWhitespaceNoWrap);
                t.overflowMode = d.Of(TextOverflowModes.Overflow, TextOverflowModes.Overflow, TextOverflowModes.Ellipsis, TextOverflowModes.Truncate, TextOverflowModes.Page, TextOverflowModes.Masking);
                t.rectTransform.sizeDelta = new Vector2(d.Of(60f, 120f, 200f, 300f, 0f), d.Of(20f, 50f, 200f, 0f));
                if (d.Yes) t.margin = new Vector4(d.In(-5f, 20f), d.In(-5f, 10f), d.In(-5f, 20f), d.In(-5f, 10f));
                if (d.Yes) t.lineSpacing = d.In(-30f, 40f);
                if (d.Yes) t.characterSpacing = d.In(-5f, 10f);
                if (d.Yes) t.wordSpacing = d.In(-5f, 10f);
                if (d.Yes) t.paragraphSpacing = d.In(-10f, 30f);
                if (d.Int(0, 3) == 0) { t.enableAutoSizing = true; t.fontSizeMin = d.In(6f, 12f); t.fontSizeMax = d.In(14f, 40f); }
                if (d.Int(0, 4) == 0) t.fontStyle = d.Of(FontStyles.Bold, FontStyles.Italic, FontStyles.UpperCase, FontStyles.SmallCaps, FontStyles.Underline | FontStyles.Bold, FontStyles.LowerCase);
                if (d.Int(0, 6) == 0) t.maxVisibleCharacters = d.Int(0, 20);
                if (d.Int(0, 6) == 0) t.maxVisibleLines = d.Int(0, 4);
                if (d.Int(0, 6) == 0) t.maxVisibleWords = d.Int(0, 6);
                if (d.Int(0, 8) == 0) t.richText = false;
                if (d.Int(0, 8) == 0) t.parseCtrlCharacters = false;
                t.text = Rich(d, d.Int(0, 4));
            }));
        }

        /// PROBE_RANDOM_SEEDS: how many calls of each (60). PROBE_RANDOM_ONLY: these groups alone; the
        /// text ones (TextCalls) run only when named.
        public static IEnumerator Run(Action<string> log)
        {
            var only = Environment.GetEnvironmentVariable("PROBE_RANDOM_ONLY");
            var named = string.IsNullOrEmpty(only) ? null : only.Split(',');
            foreach (var (name, call) in named == null ? Questions() : Array.Empty<(string, Func<string>)>())
            {
                string r;
                try { r = call(); }
                catch (Exception e) { r = "THROWS " + e.GetType().Name; }
                log(name.Replace(' ', '_') + " 0 " + r);
            }
            yield return null;
            int seeds = int.TryParse(Environment.GetEnvironmentVariable("PROBE_RANDOM_SEEDS"), out var n) ? n : 60;
            foreach (var (name, call) in named == null ? Calls() : Calls().Concat(TextCalls()).Where(c => named.Contains(c.Item1)))
            {
                for (int seed = 1; seed <= seeds; seed++)
                {
                    string r;
                    try { r = call(new Dice(seed)); }
                    catch (Exception e) { r = "THROWS " + e.GetType().Name; }
                    log(name + " " + seed + " " + r.Replace("\n", "\\n"));
                }
                yield return null;
            }
        }
    }
}
