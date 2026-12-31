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

        /// PROBE_RANDOM_SEEDS: how many calls of each (60).
        public static IEnumerator Run(Action<string> log)
        {
            foreach (var (name, call) in Questions())
            {
                string r;
                try { r = call(); }
                catch (Exception e) { r = "THROWS " + e.GetType().Name; }
                log(name.Replace(' ', '_') + " 0 " + r);
            }
            yield return null;
            int seeds = int.TryParse(Environment.GetEnvironmentVariable("PROBE_RANDOM_SEEDS"), out var n) ? n : 60;
            foreach (var (name, call) in Calls())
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
