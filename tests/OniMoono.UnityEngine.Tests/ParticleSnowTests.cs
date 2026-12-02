using System;
using System.Collections.Generic;
using System.Linq;
using OniMoono.Assets.Files;
using OniMoono.Assets.TypeTrees;
using OniMoono.Engine.Assets;
using OniMoono.Engine.Particles;
using OniMoono.Engine.Rendering;
using OniMoono.Engine.Serialization;
using UnityEngine;
using Xunit;
using Object = UnityEngine.Object;

namespace OniMoono.Tests
{
    /// The modules Decor Pack S's snow machine (Workshop 3390581599, issue #164) enables in its
    /// bundle: a single-sided edge shape, velocity over lifetime with a speed modifier, noise,
    /// plane collision, rotation by speed, a single-row texture sheet with random rows and 3D
    /// start rotation on billboards. Expected values are UnityProbe particlesnow's
    /// (tools/UnityProbe/ParticleSnow.cs) unless said: systems in local space at the origin,
    /// particles of size 0.2.
    public class ParticleSnowTests : EngineTest
    {
        static ParticleSystem Local(Action<ParticleConfig> configure = null)
        {
            var go = new GameObject("snow");
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var c = ps.Data.Config;
            c.Looping = false;
            c.PlayOnAwake = false;
            c.SimulationSpace = 0;
            c.EmissionEnabled = false;
            c.Shape.Enabled = false;
            c.StartLifetime = MinMaxCurveData.Const(100f);
            c.StartSizeX = c.StartSizeY = c.StartSizeZ = MinMaxCurveData.Const(0.2f);
            c.StartSpeed = MinMaxCurveData.Const(0f);
            configure?.Invoke(c);
            return ps;
        }

        static ParticleSystem.EmitParams At(Vector3 position, Vector3 velocity, float lifetime = 10f) => new()
        {
            position = position,
            velocity = velocity,
            startLifetime = lifetime,
            startSize = 0.2f,
        };

        static void Near(Vector3 expected, Vector3 actual) => Assert.True((expected - actual).magnitude < 1e-5f, $"expected {expected:R}, got {actual:R}");

        static MinMaxCurveData Two(float min, float max) => new() { Mode = MinMaxCurveData.TwoConstants, MinScalar = min, Scalar = max };

        [Theory]
        [InlineData(0f, 1f)]
        [InlineData(180f, -1f)]
        public void SingleSidedEdgeEmitsAlongXAndLeavesAlongY(float turn, float direction)
        {
            var ps = Local(c =>
            {
                c.StartSpeed = MinMaxCurveData.Const(1f);
                c.Shape = new ShapeData { Enabled = true, Type = ShapeKind.SingleSidedEdge, Radius = 0.5f, Rotation = new Vector3(turn, 0f, 0f) };
            });
            ps.Emit(new ParticleSystem.EmitParams(), 200);
            var xs = ps.Data.Particles.ToArray().Select(p => p.Position.x).ToArray();
            Assert.Equal(200, xs.Length);
            Assert.All(ps.Data.Particles.ToArray(), p =>
            {
                Assert.InRange(p.Position.x, -0.5f, 0.5f);
                Assert.Equal(0f, p.Position.y, 5);
                Assert.Equal(0f, p.Position.z, 5);
                Assert.True((p.Velocity - new Vector3(0f, direction, 0f)).magnitude < 1e-5f, p.Velocity.ToString("R"));
            });
            // Spread over the whole edge.
            Assert.True(xs.Min() < -0.4f && xs.Max() > 0.4f);
            Object.DestroyImmediate(ps.gameObject);
        }

        /// The module's velocity moves the particle without becoming its velocity, and the speed
        /// modifier scales both.
        [Theory]
        [InlineData(0f, -0.5f, 1f, 0f, -0.25f, 0f, -0.5f)]
        [InlineData(0f, -0.5f, 2f, 0f, -1.5f, 0f, -3f)]
        [InlineData(1f, 0f, 2f, 1f, 0f, 2f, 0f)]
        public void VelocityOverLifetimeIsAnimatedAndTheSpeedModifierScalesAll(float startX, float moduleY, float modifier, float x1, float y1, float x2, float y2)
        {
            var ps = Local(c =>
            {
                c.VelocityEnabled = true;
                c.VelocityY = MinMaxCurveData.Const(moduleY);
                c.SpeedModifier = MinMaxCurveData.Const(modifier);
            });
            var start = startX != 0f ? new Vector3(startX, 0f, 0f) : modifier == 1f ? Vector3.zero : new Vector3(0f, -1f, 0f);
            ps.Emit(At(Vector3.zero, start), 1);
            ps.Pause();
            ps.Simulate(0.5f, true, false, false);
            Near(new Vector3(x1, y1, 0f), ps.Data.Particles[0].Position);
            ps.Simulate(0.5f, true, false, false);
            Near(new Vector3(x2, y2, 0f), ps.Data.Particles[0].Position);
            Assert.Equal(start, ps.Data.Particles[0].Velocity);
            Object.DestroyImmediate(ps.gameObject);
        }

        /// Random between two constants is the particle's own value for its whole life.
        [Fact]
        public void VelocityBetweenTwoConstantsIsPerParticle()
        {
            var ps = Local(c =>
            {
                c.VelocityEnabled = true;
                c.VelocityY = Two(-0.27f, 0f);
            });
            ps.Emit(At(Vector3.zero, Vector3.zero), 50);
            ps.Pause();
            ps.Simulate(1f, true, false, false);
            var first = ps.Data.Particles.ToArray().Select(p => p.Position.y).ToArray();
            Assert.All(first, y => Assert.InRange(y, -0.27f, 0f));
            Assert.True(first.Max() - first.Min() > 0.1f);
            ps.Simulate(1f, true, false, false);
            var second = ps.Data.Particles.ToArray().Select(p => p.Position.y).ToArray();
            // Within a tolerance, not rounded to 4 decimals: the seed is the clock's, and two
            // values a float's error apart can round to different fourth decimals.
            for (int i = 0; i < first.Length; i++) Assert.True(Math.Abs(2f * first[i] - second[i]) < 1e-4f, $"particle {i}: {2f * first[i]:R} and {second[i]:R}");
            Object.DestroyImmediate(ps.gameObject);
        }

        /// A falling particle stops where its radius (size 0.2 × radius scale 0.44 / 2) meets the
        /// plane at y = -1, at the point of contact: with dampen 1 it stays there, its velocity
        /// cancelling the module's push, and lifetime loss ages it.
        [Theory]
        [InlineData(0f, 0f, 0.978f, 0f, 1f)]
        [InlineData(-0.27f, 0f, 0.87638f, 0.27f, 1f)]
        [InlineData(0f, 0.5f, 0.978f, 0f, 6f)]
        public void PlaneCollisionStopsParticlesOnThePlane(float push, float lifetimeLoss, float x, float velocityY, float age)
        {
            var ps = Local(c =>
            {
                c.CollisionEnabled = true;
                c.CollisionDampen = MinMaxCurveData.Const(1f);
                c.CollisionBounce = MinMaxCurveData.Const(0f);
                c.CollisionLifetimeLoss = MinMaxCurveData.Const(lifetimeLoss);
                c.CollisionMinKillSpeed = 0f;
                c.CollisionMaxKillSpeed = 1000f;
                c.CollisionRadiusScale = 0.44f;
                if (push != 0f)
                {
                    c.VelocityEnabled = true;
                    c.VelocityY = MinMaxCurveData.Const(push);
                }
            });
            var plane = new GameObject("Plane").transform;
            plane.SetParent(ps.transform, false);
            plane.localPosition = new Vector3(0f, -1f, 0f);
            ps.Data.Config.CollisionPlanes = [plane];
            ps.Emit(At(Vector3.zero, new Vector3(0f, -1f, 0f)), 1);
            ps.Emit(At(new Vector3(0.5f, 0f, 0f), new Vector3(0.5f, -1f, 0f)), 1);
            ps.Pause();
            ps.Simulate(0.5f, true, false, false);
            ps.Simulate(0.5f, true, false, false);
            var p = ps.Data.Particles.ToArray().OrderBy(q => q.Position.x).ToArray();
            Assert.Equal(-0.956f, p[0].Position.y, 4);
            Assert.Equal(-0.956f, p[1].Position.y, 4);
            Assert.Equal(x, p[1].Position.x, 4);
            Assert.Equal(velocityY, p[1].Velocity.y, 4);
            Assert.Equal(0f, p[1].Velocity.x, 4);
            Assert.Equal(age, p[1].Age, 4);
            // Resting: a later step moves nothing.
            ps.Simulate(1f, true, false, false);
            Assert.Equal(x, ps.Data.Particles.ToArray().Max(q => q.Position.x), 4);
            Assert.Equal(-0.956f, ps.Data.Particles[0].Position.y, 4);
            Object.DestroyImmediate(ps.gameObject);
        }

        /// A linear curve over speeds 0 to 0.4: a particle at 0.2 turns half a radian a second,
        /// one at 0.6 a whole one.
        [Theory]
        [InlineData(0.2f, 28.64789f)]
        [InlineData(0.6f, 57.29578f)]
        public void RotationBySpeedTurnsBySpeed(float speed, float degrees)
        {
            var ps = Local(c =>
            {
                c.RotationBySpeedEnabled = true;
                c.RotationBySpeedZ = new MinMaxCurveData
                {
                    Mode = MinMaxCurveData.Curve,
                    Scalar = 1f,
                    MaxCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                };
                c.RotationBySpeedRange = new Vector2(0f, 0.4f);
            });
            ps.Emit(At(Vector3.zero, new Vector3(0f, -speed, 0f)), 1);
            ps.Pause();
            ps.Simulate(1f, true, false, false);
            Assert.Equal(degrees, ps.Data.Particles[0].Rotation.z * Mathf.Rad2Deg, 2);
            Object.DestroyImmediate(ps.gameObject);
        }

        /// Noise moves resting particles about as far as Unity's does in a second (its field is
        /// not reproduced): measured means 1.22 (strength 1, frequency 0.7, damped), 0.69
        /// (undamped) and 0.08 (the snow's 0.04, damped).
        [Theory]
        [InlineData(1f, true, 1.22f)]
        [InlineData(1f, false, 0.69f)]
        [InlineData(0.04f, true, 0.08f)]
        public void NoiseMovesRestingParticlesAsFarAsUnitys(float strength, bool damping, float measured)
        {
            var ps = Local(c =>
            {
                c.NoiseEnabled = true;
                c.NoiseStrength = MinMaxCurveData.Const(strength);
                c.NoiseFrequency = 0.7f;
                c.NoiseDamping = damping;
            });
            var starts = new List<Vector3>();
            for (int i = 0; i < 64; i++)
            {
                var at = new Vector3(i * 0.37f, i * 0.11f, i * 0.05f);
                starts.Add(at);
                ps.Emit(At(at, Vector3.zero, 100f), 1);
            }
            ps.Pause();
            ps.Simulate(1f, true, false, false);
            float mean = ps.Data.Particles.ToArray().Select((p, i) => (p.Position - starts[i]).magnitude).Average();
            Assert.InRange(mean, measured * 0.5f, measured * 2f);
            Object.DestroyImmediate(ps.gameObject);
        }

        static Rect[] Quads(ParticleSystem ps)
        {
            var mesh = new MeshNative();
            var renderer = (ParticleSystemRendererNative)ps.GetComponent<ParticleSystemRenderer>().EngineState;
            Assert.True(renderer.BuildGeometry(new ParticleView(new Vector3(0f, 0f, -10f), Quaternion.identity, null), mesh, out _));
            var quads = new Rect[mesh.VertexCount / 4];
            var uv = mesh.Uvs[0];
            for (int q = 0; q < quads.Length; q++)
            {
                float u0 = Math.Min(uv[4 * q].x, uv[4 * q + 2].x), u1 = Math.Max(uv[4 * q].x, uv[4 * q + 2].x);
                float v0 = Math.Min(uv[4 * q].y, uv[4 * q + 2].y), v1 = Math.Max(uv[4 * q].y, uv[4 * q + 2].y);
                quads[q] = Rect.MinMaxRect(u0, v0, u1, v1);
            }
            return quads;
        }

        /// Measured: 400 particles of a 1x8 sheet in single-row mode with random rows take every
        /// row, the whole width; on a 2x8 sheet a frame of 0.5 or 0.9999 is the row's second tile.
        [Theory]
        [InlineData(1, 0.9999f, 0f, 1f)]
        [InlineData(2, 0.5f, 0.5f, 1f)]
        [InlineData(2, 0.9999f, 0.5f, 1f)]
        public void SingleRowSheetsPickARowPerParticle(int tilesX, float frame, float u0, float u1)
        {
            var ps = Local(c =>
            {
                c.UvEnabled = true;
                c.UvAnimation = 1;
                c.UvRowMode = 1;
                c.TilesX = tilesX;
                c.TilesY = 8;
                c.FrameOverTime = MinMaxCurveData.Const(frame);
            });
            ps.Emit(At(Vector3.zero, Vector3.zero, 1f), 400);
            ps.Pause();
            ps.Simulate(0.1f, true, false, false);
            var quads = Quads(ps);
            Assert.Equal(400, quads.Length);
            var rows = quads.Select(r => (int)Math.Round((1f - r.yMax) * 8f)).GroupBy(r => r).ToDictionary(g => g.Key, g => g.Count());
            Assert.Equal(Enumerable.Range(0, 8), rows.Keys.OrderBy(k => k));
            Assert.All(rows.Values, n => Assert.InRange(n, 20, 80));
            Assert.All(quads, r =>
            {
                Assert.Equal(u0, r.xMin, 4);
                Assert.Equal(u1, r.xMax, 4);
                Assert.Equal(1f / 8f, r.height, 4);
            });
            Object.DestroyImmediate(ps.gameObject);
        }

        /// A set row (row mode Custom) is that row.
        [Fact]
        public void SingleRowSheetsCanUseOneRow()
        {
            var ps = Local(c =>
            {
                c.UvEnabled = true;
                c.UvAnimation = 1;
                c.UvRowMode = 0;
                c.UvRowIndex = 3;
                c.TilesY = 8;
                c.FrameOverTime = MinMaxCurveData.Const(0f);
            });
            ps.Emit(At(Vector3.zero, Vector3.zero, 1f), 10);
            ps.Pause();
            Assert.All(Quads(ps), r => Assert.Equal(1f - 4f / 8f, r.yMin, 4));
            Object.DestroyImmediate(ps.gameObject);
        }

        /// Measured (BakeMesh, camera at (0, 0, -10)): a unit billboard with a 3D start rotation
        /// turns in its own frame by Euler(x, y, -z).
        [Theory]
        [InlineData(60f, 0f, 0f, new[] { -0.5f, 0.25f, 0.43301f, 0.5f, 0.25f, 0.43301f, 0.5f, -0.25f, -0.43301f, -0.5f, -0.25f, -0.43301f })]
        [InlineData(0f, 60f, 0f, new[] { -0.25f, 0.5f, 0.43301f, 0.25f, 0.5f, -0.43301f, 0.25f, -0.5f, -0.43301f, -0.25f, -0.5f, 0.43301f })]
        [InlineData(30f, 0f, 45f, new[] { 0f, 0.61237f, 0.35355f, 0.70711f, 0f, 0f, 0f, -0.61237f, -0.35355f, -0.70711f, 0f, 0f })]
        public void BillboardsTurnByTheir3DRotation(float x, float y, float z, float[] corners)
        {
            var ps = Local(c =>
            {
                c.Rotation3D = true;
                c.StartRotationX = MinMaxCurveData.Const(x * Mathf.Deg2Rad);
                c.StartRotationY = MinMaxCurveData.Const(y * Mathf.Deg2Rad);
                c.StartRotationZ = MinMaxCurveData.Const(z * Mathf.Deg2Rad);
            });
            var e = At(Vector3.zero, Vector3.zero);
            e.startSize = 1f;
            ps.Emit(e, 1);
            ps.Pause();
            var mesh = new MeshNative();
            var renderer = (ParticleSystemRendererNative)ps.GetComponent<ParticleSystemRenderer>().EngineState;
            Assert.True(renderer.BuildGeometry(new ParticleView(new Vector3(0f, 0f, -10f), Quaternion.identity, null), mesh, out _));
            Assert.Equal(4, mesh.VertexCount);
            for (int i = 0; i < 4; i++)
            {
                var expected = new Vector3(corners[3 * i], corners[3 * i + 1], corners[3 * i + 2]);
                Assert.Contains(mesh.Positions.Take(4), v => (v - expected).magnitude < 1e-3f);
            }
            Object.DestroyImmediate(ps.gameObject);
        }

        // ---- The bundle's data ----

        sealed class Resolver(Transform plane) : IReferenceResolver
        {
            public Object Resolve(PPtr pptr) => pptr.PathId == 42 ? plane : null;
        }

        /// A copy of f with some fields replaced.
        static Fields With(Fields f, params (string Name, object Value)[] changes)
        {
            var copy = new Fields();
            foreach (var kv in f.Items)
            {
                var change = changes.FirstOrDefault(c => c.Name == kv.Key);
                copy.Add(kv.Key, change.Name != null ? change.Value : kv.Value);
            }
            return copy;
        }

        static Fields Curve(Fields like, int mode, float scalar, float minScalar) => With(like, ("minMaxState", (short)mode), ("scalar", scalar), ("minScalar", minScalar));

        /// The snow machine's modules (as its bundle stores them) read into the config: a game
        /// system's data with those modules set as the bundle has them.
        [Fact]
        public void TheSnowMachinesModulesAreRead()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            var file = AssetSystem.Get("sharedassets0.assets");
            var info = file.Objects.First(o => file.TypeOf(o).ClassId == 198);
            var f = TypeTreeReader.ReadNative(198, file.OpenObject(info));
            var constant = f.Struct("InitialModule").Struct("startLifetime");
            Fields C(int mode, float scalar, float min) => Curve(constant, mode, scalar, min);

            var shape = f.Struct("ShapeModule");
            shape = With(shape, ("enabled", true), ("type", 12), ("m_Rotation", Vec(180f, 0f, 0f)),
                ("radius", With(shape.Struct("radius"), ("value", 0.5f), ("mode", 0))));
            var velocity = With(f.Struct("VelocityModule"), ("enabled", true), ("x", C(3, 0f, 0f)), ("y", C(3, 0f, -0.27f)), ("z", C(3, 0f, 0f)),
                ("speedModifier", C(0, 2f, 1f)), ("inWorldSpace", false));
            var noise = With(f.Struct("NoiseModule"), ("enabled", true), ("strength", C(0, 0.03f, 1f)), ("frequency", 0.7f), ("damping", true),
                ("separateAxes", false), ("positionAmount", C(0, 1f, 1f)));
            var collision = With(f.Struct("CollisionModule"), ("enabled", true), ("type", 0), ("m_Planes", new object[] { new PPtr(0, 42) }),
                ("m_Dampen", C(0, 1f, 0f)), ("m_Bounce", C(0, 0f, 1f)), ("m_EnergyLossOnCollision", C(0, 0f, 0f)),
                ("minKillSpeed", 0f), ("maxKillSpeed", 1000f), ("radiusScale", 0.44f));
            var spin = With(f.Struct("RotationBySpeedModule"), ("enabled", true), ("curve", C(0, 1.0471976f, 0.7853982f)), ("separateAxes", false),
                ("range", With(f.Struct("RotationBySpeedModule").Struct("range"), ("x", 0f), ("y", 0.4f))));
            var uv = With(f.Struct("UVModule"), ("enabled", true), ("mode", 0), ("timeMode", 0), ("frameOverTime", C(0, 0.9999f, 0.9999f)),
                ("startFrame", C(0, 0f, 0f)), ("tilesX", 1), ("tilesY", 8), ("animationType", 1), ("rowMode", 1), ("rowIndex", 0), ("cycles", 1f));
            f = With(f, ("ShapeModule", shape), ("VelocityModule", velocity), ("NoiseModule", noise), ("CollisionModule", collision),
                ("RotationBySpeedModule", spin), ("UVModule", uv));

            var plane = new GameObject("Plane").transform;
            var c = ParticleConfig.Read(f, new Resolver(plane), "Particle System");
            Assert.Equal((true, ShapeKind.SingleSidedEdge, 0.5f, new Vector3(180f, 0f, 0f)), (c.Shape.Enabled, c.Shape.Type, c.Shape.Radius, c.Shape.Rotation));
            Assert.True(c.VelocityEnabled);
            Assert.Equal((MinMaxCurveData.TwoConstants, -0.27f, 0f), (c.VelocityY.Mode, c.VelocityY.MinScalar, c.VelocityY.Scalar));
            Assert.Equal(2f, c.SpeedModifier.Scalar);
            Assert.Equal((true, 0.03f, 0.7f, true), (c.NoiseEnabled, c.NoiseStrength.Scalar, c.NoiseFrequency, c.NoiseDamping));
            Assert.True(c.CollisionEnabled);
            Assert.Same(plane, Assert.Single(c.CollisionPlanes));
            Assert.Equal((1f, 0f, 0.44f, 1000f), (c.CollisionDampen.Scalar, c.CollisionBounce.Scalar, c.CollisionRadiusScale, c.CollisionMaxKillSpeed));
            Assert.Equal((true, 1.0471976f, new Vector2(0f, 0.4f)), (c.RotationBySpeedEnabled, c.RotationBySpeedZ.Scalar, c.RotationBySpeedRange));
            Assert.Equal((true, 1, 1, 8), (c.UvEnabled, c.UvAnimation, c.UvRowMode, c.TilesY));
            Assert.True(c.UvSupported);
        }

        static Fields Vec(float x, float y, float z)
        {
            var v = new Fields();
            v.Add("x", x);
            v.Add("y", y);
            v.Add("z", z);
            return v;
        }
    }
}
