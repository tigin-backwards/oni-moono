// A particle system built by script as Blow Dryer Fixed (3810837257) builds its sparkles
// ("PROBE ... PSH ..."), at the main menu (10 s in). It records:
// - defaults: a new component's main duration and start size, shape type, radius and angle,
//   texture sheet animation settings and the renderer's length scale;
// - setters: what the main, shape and texture sheet setters keep (out-of-range values, obsolete
//   shape types, duration set while playing), and that a module struct writes through;
// - frames: the texture sheet tile of particles baked with ParticleSystemRenderer.BakeMesh under
//   a 4x1 sheet, for start frames and frames over time given as constants, a cycle count, and the
//   mod's own settings (frame over time between 1 and 0, start frame between 0 and 3).
// With PROBE_SCENARIO=particlesheet only this probe runs; it ends with a ParticleSheetProbeDone
// overlay canvas.
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SemanticsProbe
{
    public class ParticleSheet : MonoBehaviour
    {
        bool started;
        float sceneStart = -1f;
        Camera cam;

        static void L(string s) => Rec.Log("PSH " + s);
        static string F(float f) => f.ToString("0.#####", CultureInfo.InvariantCulture);

        static string C(ParticleSystem.MinMaxCurve c)
        {
            var sb = new StringBuilder(c.mode + "(" + F(c.constant) + " min=" + F(c.constantMin) + " max=" + F(c.constantMax) + " mult=" + F(c.curveMultiplier));
            if (c.curve != null)
            {
                sb.Append(" keys");
                foreach (var k in c.curve.keys) sb.Append(" " + F(k.time) + ":" + F(k.value) + "/" + F(k.inTangent) + "/" + F(k.outTangent));
            }
            return sb.Append(")").ToString();
        }

        void Update()
        {
            if (started || SceneManager.GetActiveScene().name != "frontend") return;
            if (sceneStart < 0f) sceneStart = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - sceneStart < 10f) return;
            started = true;
            StartCoroutine(Run());
        }

        static void Sheet(string label, ParticleSystem ps)
        {
            var ts = ps.textureSheetAnimation;
            L(label + " sheet enabled=" + ts.enabled + " mode=" + ts.mode + " tiles=" + ts.numTilesX + "x" + ts.numTilesY + " animation=" + ts.animation
                + " timeMode=" + ts.timeMode + " fps=" + F(ts.fps) + " cycles=" + ts.cycleCount + " row=" + ts.rowIndex + " rowMode=" + ts.rowMode
                + " frameOverTime=" + C(ts.frameOverTime) + " fotMult=" + F(ts.frameOverTimeMultiplier)
                + " startFrame=" + C(ts.startFrame) + " sfMult=" + F(ts.startFrameMultiplier) + " uvChannels=" + ts.uvChannelMask);
        }

        ParticleSystem NewSystem(string name)
        {
            var go = new GameObject(name);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 1000;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;
            return ps;
        }

        // The tile (column + row * tilesX, row 0 at the top) of each baked quad, as "tile:count".
        string Tiles(ParticleSystem ps, int tilesX, int tilesY)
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
                float u = Mathf.Min(Mathf.Min(uv[q].x, uv[q + 1].x), Mathf.Min(uv[q + 2].x, uv[q + 3].x));
                float v = Mathf.Max(Mathf.Max(uv[q].y, uv[q + 1].y), Mathf.Max(uv[q + 2].y, uv[q + 3].y));
                int column = Mathf.RoundToInt(u * tilesX), row = Mathf.RoundToInt((1f - v) * tilesY);
                int tile = column + row * tilesX;
                counts.TryGetValue(tile, out int n);
                counts[tile] = n + 1;
            }
            Destroy(mesh);
            var sb = new StringBuilder();
            foreach (var kv in counts) sb.Append(" " + kv.Key + ":" + kv.Value);
            return sb.ToString();
        }

        void Frames(string label, ParticleSystem.MinMaxCurve frameOverTime, ParticleSystem.MinMaxCurve startFrame, int count, float age, int cycles = 1)
        {
            var ps = NewSystem("Sheet " + label);
            var ts = ps.textureSheetAnimation;
            ts.enabled = true;
            ts.numTilesX = 4;
            ts.numTilesY = 1;
            ts.frameOverTime = frameOverTime;
            ts.startFrame = startFrame;
            ts.cycleCount = cycles;
            var e = new ParticleSystem.EmitParams();
            e.velocity = Vector3.zero;
            e.startLifetime = 1f;
            e.startSize = 1f;
            ps.Emit(e, count);
            ps.Pause();
            if (age > 0f) ps.Simulate(age, true, false, false);
            L("frames " + label + " age=" + F(age) + " readback fot=" + C(ps.textureSheetAnimation.frameOverTime) + " sf=" + C(ps.textureSheetAnimation.startFrame) + " tiles" + Tiles(ps, 4, 1));
            Destroy(ps.gameObject);
        }

        IEnumerator Run()
        {
            L("=== particle sheet");
            var camGo = new GameObject("PSHCamera");
            cam = camGo.AddComponent<Camera>();
            cam.enabled = false;
            cam.orthographic = true;
            cam.orthographicSize = 5f;
            camGo.transform.position = new Vector3(0f, 0f, -10f);

            // defaults: as AddComponent leaves them, before anything else is set
            {
                var go = new GameObject("Defaults");
                var ps = go.AddComponent<ParticleSystem>();
                var r = go.GetComponent<ParticleSystemRenderer>();
                var main = ps.main;
                var shape = ps.shape;
                L("default playing=" + ps.isPlaying + " duration=" + F(main.duration) + " startSize=" + C(main.startSize) + " sizeMult=" + F(main.startSizeMultiplier)
                    + " size3D=" + main.startSize3D + " startSizeY=" + C(main.startSizeY));
                L("default shape enabled=" + shape.enabled + " type=" + shape.shapeType + "/" + (int)shape.shapeType + " radius=" + F(shape.radius) + " angle=" + F(shape.angle)
                    + " arc=" + F(shape.arc) + " length=" + F(shape.length) + " thickness=" + F(shape.radiusThickness));
                Sheet("default", ps);
                L("default renderer lengthScale=" + F(r.lengthScale) + " velocityScale=" + F(r.velocityScale) + " renderMode=" + r.renderMode);

                // duration while playing (a new component plays on awake)
                main.duration = 3f;
                L("set duration while playing=" + ps.isPlaying + " -> " + F(ps.main.duration));
                ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                main.duration = 3f;
                L("set duration after Stop (particles " + ps.particleCount + ", alive " + ps.IsAlive() + ") -> " + F(ps.main.duration));
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                main.duration = 3f;
                L("set duration after Stop and clear -> " + F(ps.main.duration));
                foreach (float d in new[] { 0f, 0.01f, -1f, 100000f })
                {
                    main.duration = d;
                    L("set duration " + F(d) + " -> " + F(ps.main.duration));
                }
                main.startSize = 2f;
                L("set startSize 2 -> " + C(ps.main.startSize) + " mult=" + F(ps.main.startSizeMultiplier) + " size3D=" + ps.main.startSize3D);
                main.startSize = new ParticleSystem.MinMaxCurve(1f, 3f);
                L("set startSize (1, 3) -> " + C(ps.main.startSize));
                main.startSize = -1f;
                L("set startSize -1 -> " + C(ps.main.startSize));

                foreach (var t in new[] { ParticleSystemShapeType.Cone, ParticleSystemShapeType.Sphere, ParticleSystemShapeType.Box, ParticleSystemShapeType.Circle,
                    ParticleSystemShapeType.Hemisphere, ParticleSystemShapeType.ConeVolume, ParticleSystemShapeType.Donut, ParticleSystemShapeType.Rectangle,
                    ParticleSystemShapeType.SingleSidedEdge, ParticleSystemShapeType.Mesh, ParticleSystemShapeType.Sprite })
                {
                    shape.radiusThickness = 1f;
                    shape.shapeType = t;
                    L("set shapeType " + t + "/" + (int)t + " -> " + ps.shape.shapeType + "/" + (int)ps.shape.shapeType + " thickness=" + F(ps.shape.radiusThickness));
                }
#pragma warning disable CS0618 // the obsolete shell and edge types, as old mods set them
                foreach (var t in new[] { ParticleSystemShapeType.SphereShell, ParticleSystemShapeType.HemisphereShell, ParticleSystemShapeType.ConeShell,
                    ParticleSystemShapeType.ConeVolumeShell, ParticleSystemShapeType.CircleEdge })
#pragma warning restore CS0618
                {
                    shape.radiusThickness = 1f;
                    shape.shapeType = t;
                    L("set shapeType " + t + "/" + (int)t + " -> " + ps.shape.shapeType + "/" + (int)ps.shape.shapeType + " thickness=" + F(ps.shape.radiusThickness));
                }
                shape.shapeType = ParticleSystemShapeType.Cone;
                foreach (float v in new[] { 0.2f, 0f, -1f })
                {
                    shape.radius = v;
                    L("set radius " + F(v) + " -> " + F(ps.shape.radius));
                }
                foreach (float v in new[] { 25f, 0f, 90f, 100f, -5f })
                {
                    shape.angle = v;
                    L("set angle " + F(v) + " -> " + F(ps.shape.angle));
                }

                var ts = ps.textureSheetAnimation;
                ts.enabled = true;
                ts.numTilesX = 4;
                ts.numTilesY = 1;
                ts.animation = ParticleSystemAnimationType.WholeSheet;
                ts.frameOverTime = new ParticleSystem.MinMaxCurve(1f, 0f);
                ts.startFrame = new ParticleSystem.MinMaxCurve(0f, 3f);
                ts.cycleCount = 1;
                ts.timeMode = ParticleSystemAnimationTimeMode.Lifetime;
                Sheet("mod's", ps);
                foreach (int n in new[] { 0, -1, 70000 })
                {
                    ts.numTilesX = n;
                    ts.numTilesY = n;
                    ts.cycleCount = n;
                    L("set tiles and cycles " + n + " -> " + ps.textureSheetAnimation.numTilesX + "x" + ps.textureSheetAnimation.numTilesY + " cycles=" + ps.textureSheetAnimation.cycleCount);
                }
                ts.numTilesX = 4;
                ts.numTilesY = 1;
                ts.startFrame = 3f;
                L("set startFrame 3 -> " + C(ps.textureSheetAnimation.startFrame) + " mult=" + F(ps.textureSheetAnimation.startFrameMultiplier));
                ts.startFrame = 9f;
                L("set startFrame 9 -> " + C(ps.textureSheetAnimation.startFrame));
                ts.frameOverTime = 2f;
                L("set frameOverTime 2 -> " + C(ps.textureSheetAnimation.frameOverTime));
                foreach (var m in new[] { ParticleSystemAnimationTimeMode.Speed, ParticleSystemAnimationTimeMode.FPS, ParticleSystemAnimationTimeMode.Lifetime })
                {
                    ts.timeMode = m;
                    L("set timeMode " + m + " -> " + ps.textureSheetAnimation.timeMode);
                }
                ts.animation = ParticleSystemAnimationType.SingleRow;
                L("set animation SingleRow -> " + ps.textureSheetAnimation.animation);
                ts.mode = ParticleSystemAnimationMode.Sprites;
                L("set mode Sprites -> " + ps.textureSheetAnimation.mode + " tiles=" + ps.textureSheetAnimation.numTilesX + "x" + ps.textureSheetAnimation.numTilesY);
                ts.enabled = false;
                L("set enabled false -> " + ps.textureSheetAnimation.enabled);
                foreach (float v in new[] { 2f, 0f, -1f })
                {
                    r.lengthScale = v;
                    L("set lengthScale " + F(v) + " -> " + F(r.lengthScale));
                }
                Destroy(go);
            }
            yield return null;

            // frames: which tile a 4x1 sheet gives, frame values as constants
            var zero = new ParticleSystem.MinMaxCurve(0f);
            Frames("sf0.25", zero, new ParticleSystem.MinMaxCurve(0.25f), 1, 0.1f);
            Frames("sf1", zero, new ParticleSystem.MinMaxCurve(1f), 1, 0.1f);
            Frames("sf2", zero, new ParticleSystem.MinMaxCurve(2f), 1, 0.1f);
            Frames("sf3", zero, new ParticleSystem.MinMaxCurve(3f), 1, 0.1f);
            Frames("sf3.5", zero, new ParticleSystem.MinMaxCurve(3.5f), 1, 0.1f);
            Frames("sf4", zero, new ParticleSystem.MinMaxCurve(4f), 1, 0.1f);
            Frames("sf5", zero, new ParticleSystem.MinMaxCurve(5f), 1, 0.1f);
            Frames("fot0.25", new ParticleSystem.MinMaxCurve(0.25f), new ParticleSystem.MinMaxCurve(0f), 1, 0.1f);
            Frames("fot0.5", new ParticleSystem.MinMaxCurve(0.5f), new ParticleSystem.MinMaxCurve(0f), 1, 0.1f);
            Frames("fot0.99", new ParticleSystem.MinMaxCurve(0.99f), new ParticleSystem.MinMaxCurve(0f), 1, 0.1f);
            Frames("fot1", new ParticleSystem.MinMaxCurve(1f), new ParticleSystem.MinMaxCurve(0f), 1, 0.1f);
            Frames("fot1.5", new ParticleSystem.MinMaxCurve(1.5f), new ParticleSystem.MinMaxCurve(0f), 1, 0.1f);
            Frames("fot0.5+sf1", new ParticleSystem.MinMaxCurve(0.5f), new ParticleSystem.MinMaxCurve(1f), 1, 0.1f);
            Frames("fot0.5+sf3", new ParticleSystem.MinMaxCurve(0.5f), new ParticleSystem.MinMaxCurve(3f), 1, 0.1f);
            Frames("fot1+sf3", new ParticleSystem.MinMaxCurve(1f), new ParticleSystem.MinMaxCurve(3f), 1, 0.1f);
            var linear = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0f, 1f, 1f));
            Frames("linear", linear, new ParticleSystem.MinMaxCurve(0f), 1, 0.6f);
            Frames("linear cycles2", linear, new ParticleSystem.MinMaxCurve(0f), 1, 0.6f, 2);
            Frames("linear cycles2 late", linear, new ParticleSystem.MinMaxCurve(0f), 1, 0.9f, 2);
            Frames("mod", new ParticleSystem.MinMaxCurve(1f, 0f), new ParticleSystem.MinMaxCurve(0f, 3f), 400, 0.1f);
            Frames("mod late", new ParticleSystem.MinMaxCurve(1f, 0f), new ParticleSystem.MinMaxCurve(0f, 3f), 400, 0.45f);
            Frames("sf(0,1)", zero, new ParticleSystem.MinMaxCurve(0f, 1f), 400, 0.1f);
            // the default frame over time, start frame 0, at a quarter and three quarters of the life
            {
                foreach (float age in new[] { 0.3f, 0.8f })
                {
                    var ps = NewSystem("SheetDefault");
                    var ts = ps.textureSheetAnimation;
                    ts.enabled = true;
                    ts.numTilesX = 4;
                    ts.numTilesY = 1;
                    var e = new ParticleSystem.EmitParams();
                    e.velocity = Vector3.zero;
                    e.startLifetime = 1f;
                    ps.Emit(e, 1);
                    ps.Pause();
                    ps.Simulate(age, true, false, false);
                    L("frames default age=" + F(age) + " tiles" + Tiles(ps, 4, 1));
                    Destroy(ps.gameObject);
                }
            }

            var done = new GameObject("ParticleSheetProbeDone", typeof(RectTransform));
            DontDestroyOnLoad(done);
            done.AddComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            L("=== done");
        }
    }
}
