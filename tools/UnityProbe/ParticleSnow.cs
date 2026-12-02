// Particle systems built by script with the modules Decor Pack S's snow machine (3390581599)
// enables in its bundle ("PROBE ... PSN ..."), at the main menu (10 s in). It records:
// - edge: where Emit(count) places particles of a single-sided edge shape and which way they
//   leave, plain and turned 180 degrees about x;
// - velocity: a particle's velocity, animatedVelocity and totalVelocity and its position over
//   Simulate steps under velocity over lifetime (constant, and random between two constants) and
//   its speed modifier;
// - rows: the rows a 1x8 sheet gives in single-row mode with random rows;
// - collision: particles falling onto a collision plane (dampen 1, bounce 0, kill speed 0, radius
//   scale 0.44), with and without velocity over lifetime pushing them on, their positions, speeds
//   and count over time;
// - noise: how far noise moves resting particles in a second and how much it changes their size,
//   for the snow's strength, frequency and damping;
// - spin: rotation by speed's turn of a particle moving at a set speed;
// - tilt: the quad a billboard with a 3D start rotation bakes to.
// With PROBE_SCENARIO=particlesnow only this probe runs; it ends with a ParticleSnowProbeDone
// overlay canvas.
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SemanticsProbe
{
    public class ParticleSnow : MonoBehaviour
    {
        bool started;
        float sceneStart = -1f;
        Camera cam;

        static void L(string s) => Rec.Log("PSN " + s);
        static string F(float f) => f.ToString("0.#####", CultureInfo.InvariantCulture);
        static string V(Vector3 v) => "(" + F(v.x) + " " + F(v.y) + " " + F(v.z) + ")";

        void Update()
        {
            if (started || SceneManager.GetActiveScene().name != "frontend") return;
            if (sceneStart < 0f) sceneStart = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - sceneStart < 10f) return;
            started = true;
            StartCoroutine(Run());
        }

        static ParticleSystem NewSystem(string name)
        {
            var go = new GameObject(name);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.maxParticles = 1000;
            main.startLifetime = 100f;
            main.startSize = 0.2f;
            main.startSpeed = 0f;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;
            return ps;
        }

        static ParticleSystem.Particle[] Get(ParticleSystem ps)
        {
            var a = new ParticleSystem.Particle[ps.particleCount];
            ps.GetParticles(a);
            return a;
        }

        static void Dump(string label, ParticleSystem ps, int max)
        {
            var a = Get(ps);
            L(label + " count=" + a.Length);
            for (int i = 0; i < a.Length && i < max; i++)
                L(label + " p" + i + " pos=" + V(a[i].position) + " vel=" + V(a[i].velocity) + " anim=" + V(a[i].animatedVelocity) + " total=" + V(a[i].totalVelocity)
                    + " size=" + F(a[i].GetCurrentSize(ps)) + " rot=" + F(a[i].rotation) + " rot3=" + V(a[i].rotation3D) + " age=" + F(a[i].startLifetime - a[i].remainingLifetime));
        }

        static void Step(ParticleSystem ps, float t) => ps.Simulate(t, true, false, false);

        void Edge(string label, Vector3 rotation)
        {
            var ps = NewSystem("Edge " + label);
            var main = ps.main;
            main.startSpeed = 1f;
            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.SingleSidedEdge;
            shape.radius = 0.5f;
            shape.rotation = rotation;
            ps.Emit(12);
            Dump("edge " + label, ps, 12);
            Destroy(ps.gameObject);
        }

        void Velocity(string label, ParticleSystem.MinMaxCurve y, ParticleSystem.MinMaxCurve modifier, Vector3 start, int count)
        {
            var ps = NewSystem("Velocity " + label);
            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.x = 0f;
            vel.y = y;
            vel.z = 0f;
            vel.speedModifier = modifier;
            var e = new ParticleSystem.EmitParams { position = Vector3.zero, velocity = start, startLifetime = 10f, startSize = 0.2f };
            ps.Emit(e, count);
            ps.Pause();
            Dump("velocity " + label + " t=0", ps, count);
            for (int k = 1; k <= 2; k++)
            {
                ps.Simulate(0.5f, true, false, false);
                Dump("velocity " + label + " t=" + F(0.5f * k), ps, count);
            }
            Destroy(ps.gameObject);
        }

        string Rows(ParticleSystem ps, int tilesY)
        {
            var mesh = new Mesh();
#pragma warning disable CS0618 // BakeMesh(Mesh, Camera, bool), as ParticleStreams.cs
            ps.GetComponent<ParticleSystemRenderer>().BakeMesh(mesh, cam, false);
#pragma warning restore CS0618
            var uv = new List<Vector2>();
            mesh.GetUVs(0, uv);
            var counts = new SortedDictionary<int, int>();
            for (int q = 0; q + 3 < uv.Count; q += 4)
            {
                float v = Mathf.Max(Mathf.Max(uv[q].y, uv[q + 1].y), Mathf.Max(uv[q + 2].y, uv[q + 3].y));
                float u0 = Mathf.Min(Mathf.Min(uv[q].x, uv[q + 1].x), Mathf.Min(uv[q + 2].x, uv[q + 3].x));
                float u1 = Mathf.Max(Mathf.Max(uv[q].x, uv[q + 1].x), Mathf.Max(uv[q + 2].x, uv[q + 3].x));
                int row = Mathf.RoundToInt((1f - v) * tilesY) * 100 + Mathf.RoundToInt(u0 * 10f) * 10 + Mathf.RoundToInt(u1 * 10f);
                counts.TryGetValue(row, out int n);
                counts[row] = n + 1;
            }
            Destroy(mesh);
            var sb = new StringBuilder();
            foreach (var kv in counts) sb.Append(" " + kv.Key + ":" + kv.Value);
            return sb.ToString();
        }

        void RowSheet(string label, int tilesX, ParticleSystem.MinMaxCurve frameOverTime, float age)
        {
            var ps = NewSystem("Rows " + label);
            var ts = ps.textureSheetAnimation;
            ts.enabled = true;
            ts.numTilesX = tilesX;
            ts.numTilesY = 8;
            ts.animation = ParticleSystemAnimationType.SingleRow;
            ts.rowMode = ParticleSystemAnimationRowMode.Random;
            ts.frameOverTime = frameOverTime;
            var e = new ParticleSystem.EmitParams { velocity = Vector3.zero, startLifetime = 1f, startSize = 0.1f };
            ps.Emit(e, 400);
            ps.Pause();
            if (age > 0f) Step(ps, age);
            L("rows " + label + " age=" + F(age) + " row*100+u0*10+u1:count" + Rows(ps, 8));
            Destroy(ps.gameObject);
        }

        void Collision(string label, float pushY, float bounce, float lifetimeLoss)
        {
            var ps = NewSystem("Collision " + label);
            var plane = new GameObject("Plane " + label).transform;
            plane.SetParent(ps.transform, false);
            plane.localPosition = new Vector3(0f, -1f, 0f);
            var col = ps.collision;
            col.enabled = true;
            col.type = ParticleSystemCollisionType.Planes;
            col.SetPlane(0, plane);
            col.dampen = 1f;
            col.bounce = bounce;
            col.lifetimeLoss = lifetimeLoss;
            col.minKillSpeed = 0f;
            col.maxKillSpeed = 1000f;
            col.radiusScale = 0.44f;
            if (pushY != 0f)
            {
                var vel = ps.velocityOverLifetime;
                vel.enabled = true;
                vel.x = 0f;
                vel.y = pushY;
                vel.z = 0f;
            }
            var e = new ParticleSystem.EmitParams { position = Vector3.zero, velocity = new Vector3(0f, -1f, 0f), startLifetime = 10f, startSize = 0.2f };
            ps.Emit(e, 1);
            e.position = new Vector3(0.5f, 0f, 0f);
            e.velocity = new Vector3(0.5f, -1f, 0f);
            ps.Emit(e, 1);
            ps.Pause();
            foreach (float t in new[] { 0.5f, 0.5f, 0.5f, 1f, 2f })
            {
                Step(ps, t);
                Dump("collision " + label + " step " + F(t), ps, 2);
            }
            Destroy(ps.gameObject);
        }

        void Noise(string label, float strength, float frequency, bool damping, float sizeAmount, float rotationAmount)
        {
            var ps = NewSystem("Noise " + label);
            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = strength;
            noise.frequency = frequency;
            noise.damping = damping;
            noise.octaveCount = 1;
            noise.quality = ParticleSystemNoiseQuality.High;
            noise.positionAmount = 1f;
            noise.sizeAmount = sizeAmount;
            noise.rotationAmount = rotationAmount;
            var e = new ParticleSystem.EmitParams { velocity = Vector3.zero, startLifetime = 100f, startSize = 0.2f };
            for (int i = 0; i < 16; i++)
            {
                e.position = new Vector3(i * 0.37f, i * 0.11f, 0f);
                ps.Emit(e, 1);
            }
            ps.Pause();
            var before = Get(ps);
            float[] steps = { 0.1f, 0.9f };
            foreach (float t in steps)
            {
                Step(ps, t);
                var a = Get(ps);
                float sum = 0f, max = 0f, sizeMin = 1e9f, sizeMax = 0f, rotMax = 0f;
                for (int i = 0; i < a.Length && i < before.Length; i++)
                {
                    float d = (a[i].position - before[i].position).magnitude;
                    sum += d;
                    max = Mathf.Max(max, d);
                    float s = a[i].GetCurrentSize(ps);
                    sizeMin = Mathf.Min(sizeMin, s);
                    sizeMax = Mathf.Max(sizeMax, s);
                    rotMax = Mathf.Max(rotMax, Mathf.Abs(a[i].rotation));
                }
                L("noise " + label + " after " + F(t) + " moved mean=" + F(sum / a.Length) + " max=" + F(max) + " size " + F(sizeMin) + ".." + F(sizeMax) + " |rot|max=" + F(rotMax)
                    + " p0 pos=" + V(a[0].position) + " vel=" + V(a[0].velocity) + " anim=" + V(a[0].animatedVelocity));
            }
            Destroy(ps.gameObject);
        }

        void Spin(string label, float speed)
        {
            var ps = NewSystem("Spin " + label);
            var rbs = ps.rotationBySpeed;
            rbs.enabled = true;
            rbs.z = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0f, 1f, 1f));
            rbs.range = new Vector2(0f, 0.4f);
            var e = new ParticleSystem.EmitParams { position = Vector3.zero, velocity = new Vector3(0f, -speed, 0f), startLifetime = 10f, startSize = 0.2f };
            ps.Emit(e, 1);
            ps.Pause();
            Step(ps, 1f);
            Dump("spin " + label, ps, 1);
            Destroy(ps.gameObject);
        }

        void Tilt(string label, Vector3 rotationDegrees)
        {
            var ps = NewSystem("Tilt " + label);
            var main = ps.main;
            main.startRotation3D = true;
            var e = new ParticleSystem.EmitParams { position = Vector3.zero, velocity = Vector3.zero, startLifetime = 10f, startSize = 1f, rotation3D = rotationDegrees };
            ps.Emit(e, 1);
            ps.Pause();
            var mesh = new Mesh();
#pragma warning disable CS0618
            ps.GetComponent<ParticleSystemRenderer>().BakeMesh(mesh, cam, false);
#pragma warning restore CS0618
            var sb = new StringBuilder();
            foreach (var v in mesh.vertices) sb.Append(" " + V(v));
            L("tilt " + label + " vertices" + sb);
            Destroy(mesh);
            Destroy(ps.gameObject);
        }

        IEnumerator Run()
        {
            L("=== particle snow");
            var camGo = new GameObject("PSNCamera");
            cam = camGo.AddComponent<Camera>();
            cam.enabled = false;
            cam.orthographic = true;
            cam.orthographicSize = 5f;
            camGo.transform.position = new Vector3(0f, 0f, -10f);

            Edge("plain", Vector3.zero);
            Edge("x180", new Vector3(180f, 0f, 0f));
            yield return null;

            Velocity("y-0.5", new ParticleSystem.MinMaxCurve(-0.5f), new ParticleSystem.MinMaxCurve(1f), Vector3.zero, 1);
            Velocity("y-0.5 start(0,-1,0) mod2", new ParticleSystem.MinMaxCurve(-0.5f), new ParticleSystem.MinMaxCurve(2f), new Vector3(0f, -1f, 0f), 1);
            Velocity("y0 start(1,0,0) mod2", new ParticleSystem.MinMaxCurve(0f), new ParticleSystem.MinMaxCurve(2f), new Vector3(1f, 0f, 0f), 1);
            Velocity("y(-0.27,0) mod2", new ParticleSystem.MinMaxCurve(-0.27f, 0f), new ParticleSystem.MinMaxCurve(2f), new Vector3(0f, -0.3f, 0f), 6);
            yield return null;

            RowSheet("1x8 fot0.9999", 1, new ParticleSystem.MinMaxCurve(0.9999f), 0.1f);
            RowSheet("2x8 fot0.5", 2, new ParticleSystem.MinMaxCurve(0.5f), 0.1f);
            RowSheet("2x8 fot0.9999", 2, new ParticleSystem.MinMaxCurve(0.9999f), 0.1f);
            yield return null;

            Collision("plain", 0f, 0f, 0f);
            Collision("pushed", -0.27f, 0f, 0f);
            Collision("bounce0.5", 0f, 0.5f, 0f);
            Collision("lifetimeLoss0.5", 0f, 0f, 0.5f);
            yield return null;

            Noise("snow", 0.04f, 0.7f, true, 0.43f, 0f);
            Noise("snow undamped", 0.04f, 0.7f, false, 0f, 0f);
            Noise("strength1", 1f, 0.7f, true, 0f, 0f);
            Noise("strength1 undamped", 1f, 0.7f, false, 0f, 0f);
            Noise("strength1 freq2", 1f, 2f, true, 0f, 0f);
            Noise("strength1 freq2 undamped", 1f, 2f, false, 0f, 0f);
            Noise("rotation90", 1f, 0.7f, true, 0f, 90f);
            yield return null;

            Spin("0.2", 0.2f);
            Spin("0.6", 0.6f);
            Tilt("x60", new Vector3(60f, 0f, 0f));
            Tilt("y60", new Vector3(0f, 60f, 0f));
            Tilt("x30z45", new Vector3(30f, 0f, 45f));

            var done = new GameObject("ParticleSnowProbeDone", typeof(RectTransform));
            DontDestroyOnLoad(done);
            done.AddComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            L("=== done");
        }
    }
}
