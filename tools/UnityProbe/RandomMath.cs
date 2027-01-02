// The random math of RandomCalls.cs: numbers, vectors, rotations, matrices, curves, gradients, boxes and
// what a Transform or GameObject does with them. The unit tests compile this file too, and compare it with
// what Unity's player answered (MathMeasuredTests).
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SemanticsProbe
{
    public class RandomReceiver : MonoBehaviour
    {
        internal static readonly List<string> Heard = new List<string>();
        void Hit(int n) => Heard.Add(name + ":" + n);
        void Plain() => Heard.Add(name);
    }

    static partial class RandomCalls
    {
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

        internal static IEnumerable<(string Name, Func<Dice, string> Call)> MathCalls()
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
                return Each(d, e => S(Quaternion.FromToRotation(v, o)), e => o.x == -v.x && o.z != -v.z ? "" : S(Quaternion.LookRotation(v, o)), e => S(Vector3.Slerp(v, o, 0.4f)), e => S(Vector3.RotateTowards(v, o, 0.5f, 0.5f)));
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
                    e => S(Mathf.SmoothStep(a, b, e.In(-0.5f, 1.5f))), e => S(Mathf.PerlinNoise(a, b)) + " " + S(Mathf.PerlinNoise(a * 30f, b * 30f)), e => S(Mathf.Gamma(a, 5f, b)), e => S(Mathf.GammaToLinearSpace(a)), e => S(Mathf.LinearToGammaSpace(a)), e => S(Mathf.Round(a * 0.5f)) + " " + S(Mathf.Sign(a)) + " " + S(Mathf.DeltaAngle(a * 90f, b * 90f)),
                    e => Mathf.RoundToInt(a * 0.5f) + " " + Mathf.CeilToInt(a), e => Mathf.ClosestPowerOfTwo((int)Mathf.Abs(a * 99f)).ToString(), e => Mathf.NextPowerOfTwo((int)(a * 99f)).ToString(), e => Mathf.IsPowerOfTwo((int)a).ToString(), e => Mathf.Approximately(a, b).ToString(), e => Mathf.FloatToHalf(a).ToString(), e => S(Mathf.HalfToFloat((ushort)e.Next())));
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
            // Members the groups above do not reach.
            yield return ("curve-copy", d => Each(d,
                e => { var c = Curve(e); c.ClearKeys(); return Keys(c) + " " + (int)c.preWrapMode + " " + (int)c.postWrapMode + " " + S(c.Evaluate(1f)); },
                e => { var c = Curve(e); var o = Curve(e); c.CopyFrom(o); string was = Keys(c); if (o.length > 0) o.RemoveKey(0); return was + " " + (Keys(c) == was) + " " + (int)c.preWrapMode + " " + (int)c.postWrapMode; }));
            yield return ("gradient-mode", d =>
            {
                var g = new Gradient { mode = d.Of(GradientMode.Blend, GradientMode.Fixed, GradientMode.PerceptualBlend) };
                g.SetKeys(Enumerable.Range(0, d.Int(1, 5)).Select(_ => new GradientColorKey(d.C, d.In(0f, 1f))).ToArray(), Enumerable.Range(0, d.Int(1, 5)).Select(_ => new GradientAlphaKey(d.In(0f, 1f), d.In(0f, 1f))).ToArray());
                string space = (int)g.colorSpace + ""; if (d.Yes) g.colorSpace = d.Of(ColorSpace.Gamma, ColorSpace.Linear, ColorSpace.Uninitialized);
                return (int)g.mode + " " + space + " " + (int)g.colorSpace + " " + string.Join(" , ", Enumerable.Range(0, 8).Select(_ => S(g.Evaluate(d.In(-0.1f, 1.1f)))));
            }
            );
            yield return ("plane-more", d =>
            {
                Plane a = new Plane(d.V3, d.In(-5f, 5f)), b = a; Vector3 p = d.V3, q = d.V3, r = d.V3;
                string P(Plane x) => S(x.normal) + " " + S(x.distance);
                return Each(d, e => { var x = a; x.Set3Points(p, q, r); return P(x); }, e => { var x = a; x.Flip(); return P(x); }, e => P(a.flipped), e => { var x = a; x.Translate(p); return P(x); }, e => P(Plane.Translate(a, q)),
                    e => a.SameSide(p, q) + " " + a.SameSide(q, r), e => (a == b) + " " + (a != b), e => { b.distance += e.Of(0f, 1e-6f, 1e-5f, 1f); return (a == b).ToString(); });
            }
            );
            yield return ("vec-more", d =>
            {
                Vector3 a = d.V3, b = d.V3, c = d.V3, u = d.Of(Vector3.right, Vector3.up, Vector3.forward, Vector3.left, Vector3.back) * d.In(0.5f, 3f);
                Vector3Int I(Dice e) => new Vector3Int(e.Int(-9, 9), e.Int(-9, 9), e.Int(-9, 9));
                string Ortho(Vector3 n, Vector3 t, Vector3 o) { Vector3.OrthoNormalize(ref n, ref t, ref o); return S(n) + " " + S(t) + " " + S(o); }
                string Ortho2(Vector3 n, Vector3 t) { Vector3.OrthoNormalize(ref n, ref t); return S(n) + " " + S(t); }
                return Each(d, e => Ortho(a, b, c), e => Ortho(u, u * 2f, c), e => Ortho(a, b, Vector3.zero), e => Ortho(Vector3.zero, b, c), e => Ortho2(u, u), e => Ortho2(u, -u), e => Ortho2(a, Vector3.zero), e => Ortho2(Vector3.zero, b), e => Ortho2(a * 1e-4f, b * 1e-4f),
                    e => { var v = I(e); v.Clamp(I(e), I(e)); var w = (Vector2Int)I(e); w.Clamp((Vector2Int)I(e), (Vector2Int)I(e)); return v + " " + w; },
                    e => S(Vector3.RotateTowards(a, -a, e.In(0f, 4f), e.F)), e => S(Vector3.RotateTowards(a, b, e.In(0f, 0.5f), e.In(0f, 2f))), e => S(Vector3.RotateTowards(Vector3.zero, b, e.In(0f, 1f), e.In(0f, 2f))), e => S(Vector3.RotateTowards(a, Vector3.zero, e.In(0f, 1f), e.In(0f, 2f))), e => S(Vector3.RotateTowards(a, a * 3f, 1f, 1f)),
                    e => S(Vector3.RotateTowards(a, b, e.In(-4f, 0f), e.In(-2f, 0f))));
            }
            );
            yield return ("matrix-more", d =>
            {
                string M(Matrix4x4 x) => string.Join(" ", Enumerable.Range(0, 16).Select(i => S(x[i])));
                string F(FrustumPlanes f) => S(f.left) + " " + S(f.right) + " " + S(f.bottom) + " " + S(f.top) + " " + S(f.zNear) + " " + S(f.zFar);
                var m = Matrix4x4.TRS(d.V3, d.Q, new Vector3(d.Of(1f, 2f, -1f, 0f, 1e-4f), d.Of(1f, 0.5f, -3f, 0f), d.Of(1f, 4f, -1f))); var n = Matrix4x4.TRS(d.V3, d.Q, new Vector3(d.Of(1f, 2f, -1f), d.Of(1.2f, 0.5f, -3f), d.Of(1.5f, 4f, -1.1f))) * Matrix4x4.TRS(d.V3, d.Q, new Vector3(1f, d.Of(1f, 2f, -1f), 1f));
                return Each(d, e => S(m.lossyScale), e => m.ValidTRS().ToString(), e => S(n.lossyScale), e => S(n.rotation), e => n.ValidTRS().ToString(), e => S(Matrix4x4.Determinant(n)),
                    e => { var p = n.TransformPlane(new Plane(e.V3, e.In(-5f, 5f))); return S(p.normal) + " " + S(p.distance); },
                    e => M(Matrix4x4.Frustum(new FrustumPlanes { left = -e.In(1f, 3f), right = e.In(1f, 3f), bottom = -e.In(1f, 3f), top = e.In(1f, 3f), zNear = e.In(0.1f, 1f), zFar = e.In(5f, 90f) })),
                    e => F(Matrix4x4.Perspective(e.In(10f, 120f), e.In(0.5f, 2f), 0.3f, e.In(5f, 90f)).decomposeProjection), e => F(Matrix4x4.Frustum(-e.In(1f, 3f), e.In(1f, 3f), -e.In(1f, 3f), e.In(1f, 3f), e.In(0.1f, 1f), e.In(5f, 90f)).decomposeProjection),
                    e => F(Matrix4x4.Ortho(-e.In(1f, 3f), e.In(1f, 3f), -e.In(1f, 3f), e.In(1f, 3f), e.In(0.1f, 1f), e.In(5f, 90f)).decomposeProjection), e => Matrix4x4.zero.ValidTRS() + " " + Matrix4x4.Perspective(60f, 1f, 1f, 2f).ValidTRS() + " " + S(Matrix4x4.zero.lossyScale));
            }
            );
            yield return ("rectint", d =>
            {
                RectInt R() => new RectInt(d.Int(-9, 9), d.Int(-9, 9), d.Int(-3, 9), d.Int(-3, 9));
                RectInt a = R(), b = R();
                return Each(d, e => { var x = a; x.ClampToBounds(b); return x.ToString(); }, e => { var at = new List<string>(); foreach (var p in a.allPositionsWithin) at.Add(p.ToString()); return string.Join(" ", at); }, e => (a == b) + " " + (a != b) + " " + (a == new RectInt(a.x, a.y, a.width, a.height)), e => RectInt.zero.ToString());
            }
            );
            yield return ("boundsint", d =>
            {
                Vector3Int I() => new Vector3Int(d.Int(-9, 9), d.Int(-9, 9), d.Int(-9, 9)); Vector3Int Z() => new Vector3Int(d.Int(-2, 5), d.Int(-2, 5), d.Int(-2, 5));
                return Each(new Dice(d.Int(0, 99999)), _ =>
                {
                    BoundsInt a = new BoundsInt(I(), Z()), b = new BoundsInt(d.Int(-9, 9), d.Int(-9, 9), d.Int(-9, 9), d.Int(-3, 9), d.Int(-3, 9), d.Int(-3, 9)); var p = I();
                    string r = a + " " + b + " " + S(a.center) + " " + a.min + a.max + a.position + a.size + " " + a.x + a.y + a.z + " " + a.xMin + "," + a.yMin + "," + a.zMin + "," + a.xMax + "," + a.yMax + "," + a.zMax + " " + a.Contains(p) + b.Contains(p) + a.Contains(a.min) + a.Contains(a.max) + " " + (a == b) + (a != b) + a.Equals(a) + a.Equals((object)b) + " " + a.GetHashCode() + " " + b.GetHashCode();
                    var c = a; c.ClampToBounds(b); r += " c" + c; c = a; c.SetMinMax(I(), I()); r += " m" + c; c = a; c.xMin = p.x; c.yMax = p.y; c.zMin = p.z; r += " e" + c; c = a; c.min = p; r += " n" + c; c = a; c.max = p; r += " x" + c; c = a; c.position = p; c.size = Z(); r += " p" + c; c.x = 1; c.y = 2; c.z = 3; r += c;
                    var at = new List<string>(); foreach (var q in a.allPositionsWithin) at.Add(q.ToString()); return r + " " + string.Join("", at);
                }
                );
            }
            );
            yield return ("spaces", d => Each(d, e => string.Join(" ", Enumerable.Range(0, 8).Select(_ => S(Mathf.GammaToLinearSpace(e.In(-0.3f, 1.4f))))), e => string.Join(" ", Enumerable.Range(0, 8).Select(_ => S(Mathf.LinearToGammaSpace(e.In(-0.3f, 1.4f))))),
                e => string.Join(" ", Enumerable.Range(0, 8).Select(_ => S(Mathf.GammaToLinearSpace(e.In(0f, 0.08f))) + " " + S(Mathf.LinearToGammaSpace(e.In(0f, 0.008f))))), e => string.Join(" ", Enumerable.Range(0, 8).Select(_ => S(Mathf.Gamma(e.In(-3f, 3f), e.In(0.5f, 2.5f), e.In(0.2f, 3f))))),
                e => S(new Color(e.In(-1f, 3f), e.In(0f, 1f), e.In(1f, 5f), e.In(0f, 2f)).linear), e => S(new Color(e.In(-1f, 3f), e.In(0f, 1f), e.In(1f, 5f), e.In(0f, 2f)).gamma), e => string.Join(" ", Enumerable.Range(0, 8).Select(_ => S(Mathf.PerlinNoise1D(e.In(-300f, 300f))))),
                e => string.Join(" ", Enumerable.Range(0, 8).Select(_ => S(Mathf.HalfToFloat((ushort)(e.Next() >> 5))))), e => string.Join(" ", Enumerable.Range(0, 8).Select(_ => Mathf.FloatToHalf(e.F * Mathf.Pow(2f, e.Int(-28, 16))))), e => string.Join(" ", new[] { 0f, -0f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.Epsilon, 65504f, 65519f, 65520f, 1e9f, 5.9e-8f, 2.9e-8f, 1f + 1f / 2048f, 1f + 3f / 2048f }.Select(f => Mathf.FloatToHalf(f).ToString()))));
            yield return ("euler-edge", d => Each(d,
                e => S(Quaternion.Euler(e.Of(90f, -90f, 270f) + e.Of(1f, -1f) * e.Of(1f, 0.5f, 0.3f, 0.2f, 0.15f, 0.1f, 0.05f, 0.02f, 0.01f), e.In(-180f, 180f), e.In(-180f, 180f)).eulerAngles)));
            yield return ("transforms", d =>
            {
                var all = new List<Transform>();
                try
                {
                    for (int i = 0; i < 3; i++) { var t = new GameObject("t" + i).transform; if (i > 0) t.SetParent(all[i - 1], false); t.localPosition = d.V3; t.localRotation = d.Q; t.localScale = new Vector3(d.In(0.2f, 3f), d.In(-3f, 3f), d.In(0.2f, 3f)); all.Add(t); }
                    var last = all[2]; var v = new[] { d.V3, d.V3 };
                    return Each(d, e => { var x = (Vector3[])v.Clone(); last.TransformPoints(x); return S(x); }, e => { var x = (Vector3[])v.Clone(); last.InverseTransformPoints(x); return S(x); }, e => { var x = (Vector3[])v.Clone(); last.TransformDirections(x); return S(x); }, e => { var x = (Vector3[])v.Clone(); last.InverseTransformDirections(x); return S(x); },
                        e => { var x = (Vector3[])v.Clone(); last.TransformVectors(x); return S(x); }, e => { var x = (Vector3[])v.Clone(); last.InverseTransformVectors(x); return S(x); }, e => { var x = new Vector3[2]; last.TransformPoints(new ReadOnlySpan<Vector3>(v), new Span<Vector3>(x)); return S(x); }, e => { try { last.TransformPoints(new ReadOnlySpan<Vector3>(v), new Span<Vector3>(new Vector3[1])); return "no error"; } catch (Exception x) { return x.GetType().Name + " " + x.Message; } },
                        e => { last.Translate(e.F, e.F, e.F, all[0]); return S(last.position); }, e => { last.Translate(e.F, e.F, e.F, null); return S(last.position); });
                }
                finally { if (all.Count > 0) UnityEngine.Object.DestroyImmediate(all[0].gameObject); }
            }
            );
            yield return ("directions", d =>
            {
                var all = new List<Transform>();
                try
                {
                    for (int i = 0; i < 3; i++) { var t = new GameObject("t" + i).transform; if (i > 0) t.SetParent(all[i - 1], false); if (d.Yes) t.localRotation = d.Q; t.localScale = new Vector3(d.Of(1f, -1f, 2f, -0.5f), d.Of(1f, -1f, 3f), d.Of(1f, -2f, 0.5f, d.Int(0, 6) == 0 ? 0f : 1f)); all.Add(t); }
                    var last = all[2]; var v = d.V3;
                    return Each(d, e => S(last.TransformDirection(v)), e => S(last.InverseTransformDirection(v)), e => S(all[0].TransformDirection(v)), e => S(all[0].InverseTransformDirection(v)), e => S(last.rotation), e => S(last.forward) + " " + S(last.up) + " " + S(last.right), e => { var was = last.position; last.Translate(v); return S(last.position - was); }, e => { var was = last.position; last.Translate(v, all[1]); return S(last.position - was); },
                        e => { last.Rotate(v, 30f); return S(last.rotation); }, e => { last.Rotate(v * 9f, Space.World); return S(last.rotation); }, e => { last.forward = v; return S(last.forward) + " " + S(last.localRotation); }, e => { last.up = v; return S(last.localRotation); }, e => { last.LookAt(v * 50f); return S(last.localRotation); }, e => { last.RotateAround(v, Vector3.up, 40f); return S(last.position) + " " + S(last.rotation); });
                }
                finally { if (all.Count > 0) UnityEngine.Object.DestroyImmediate(all[0].gameObject); }
            }
            );
            yield return ("messages", d =>
            {
                var all = new List<GameObject>(); RandomReceiver.Heard.Clear();
                try
                {
                    for (int i = 0; i < 5; i++) { var g = new GameObject("g" + i); if (i > 0) g.transform.SetParent(all[d.Int(0, i)].transform, false); for (int k = d.Int(0, 3); k > 0; k--) g.AddComponent<RandomReceiver>().enabled = d.Yes; if (i > 0) g.SetActive(d.Int(0, 4) > 0); all.Add(g); }
                    var from = all[4];
                    string Said(System.Action call) { RandomReceiver.Heard.Clear(); call(); return string.Join(" ", RandomReceiver.Heard); }
                    return Each(d, e => Said(() => from.SendMessage("Hit", 2)), e => Said(() => from.SendMessageUpwards("Hit", 3)), e => Said(() => from.SendMessageUpwards("Plain")), e => Said(() => from.transform.SendMessageUpwards("Hit", 4, SendMessageOptions.DontRequireReceiver)), e => Said(() => from.transform.SendMessageUpwards("Plain", SendMessageOptions.DontRequireReceiver)),
                        e => Said(() => from.transform.SendMessageUpwards("Hit", 5)), e => Said(() => from.transform.SendMessageUpwards("Plain")), e => Said(() => all[0].BroadcastMessage("Hit", 6)), e => Said(() => all[0].BroadcastMessage("Plain")), e => Said(() => all[0].transform.BroadcastMessage("Hit", 7)), e => Said(() => all[0].transform.BroadcastMessage("Plain")), e => Said(() => from.SendMessageUpwards("Nobody", SendMessageOptions.DontRequireReceiver)));
                }
                finally { if (all.Count > 0) UnityEngine.Object.DestroyImmediate(all[0]); }
            }
            );
        }
    }
}
