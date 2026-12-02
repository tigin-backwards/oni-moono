using System;
using OniMoono.Desktop.Gl;
using OniMoono.Engine.Rendering;
using UnityEngine;
using Xunit;
using Random = System.Random;

namespace OniMoono.Tests
{
    /// Shortcuts on the render path that must give what the long way gives, to the bit: the
    /// frustum's side planes tested at once, a queued mesh's kept world bounds, DrawMesh's
    /// identity-rotation matrix and the kept view-projection product.
    public class ExactRenderShortcutsTests
    {
        /// Mostly ordinary values, with the ones that compare oddly mixed in.
        static float Value(Random random)
        {
            switch (random.Next(16))
            {
                case 0: return 0f;
                case 1: return -0f;
                case 2: return float.NaN;
                case 3: return BitConverter.Int32BitsToSingle(unchecked((int)0xFFC01234)); // a negative NaN with a payload
                case 4: return random.Next(2) == 0 ? float.PositiveInfinity : float.NegativeInfinity;
                case 5: return BitConverter.Int32BitsToSingle(random.Next(1, 0x7FFFFF) | (random.Next(2) << 31)); // subnormal
                case 6: return (float)(random.NextDouble() * 2e30 - 1e30);
                default: return (float)(random.NextDouble() * 200.0 - 100.0);
            }
        }

        static float Ordinary(Random random) => random.Next(8) == 0 ? Value(random) : (float)(random.NextDouble() * 40.0 - 20.0);

        static Matrix4x4 RandomMatrix(Random random, Func<Random, float> value)
        {
            var m = new Matrix4x4();
            for (int i = 0; i < 16; i++) m[i] = value(random);
            return m;
        }

        static Bounds Box(Random random, Func<Random, float> value)
        {
            // Through the fields' setters, so -0 and NaN extents stay as given (the constructor
            // halves a size).
            var b = new Bounds { center = new Vector3(value(random), value(random), value(random)) };
            b.extents = new Vector3(value(random), value(random), value(random));
            return b;
        }

        [Fact]
        public void SidePlanesTestedAtOnceAnswerAsTheScalarTests()
        {
            var random = new Random(1234);
            int outside = 0, inside = 0;
            for (int f = 0; f < 3000; f++)
            {
                Matrix4x4 m = (f % 4) switch
                {
                    0 => Matrix4x4.Ortho(Ordinary(random), Ordinary(random), Ordinary(random), Ordinary(random), Ordinary(random), Ordinary(random))
                        * Matrix4x4.TRS(new Vector3(Ordinary(random), Ordinary(random), Ordinary(random)), Quaternion.Euler(Ordinary(random) * 9f, Ordinary(random) * 9f, Ordinary(random) * 9f), Vector3.one),
                    1 => Matrix4x4.Perspective(random.Next(1, 170), 0.25f + (float)random.NextDouble() * 3f, 0.01f + (float)random.NextDouble(), 10f + (float)random.NextDouble() * 1000f)
                        * Matrix4x4.TRS(new Vector3(Ordinary(random), Ordinary(random), Ordinary(random)), Quaternion.Euler(Ordinary(random) * 9f, Ordinary(random) * 9f, Ordinary(random) * 9f), Vector3.one),
                    2 => RandomMatrix(random, Ordinary),
                    _ => RandomMatrix(random, Value),
                };
                var frustum = new Frustum(m);
                for (int b = 0; b < 200; b++)
                {
                    var box = b % 2 == 0 ? Box(random, Ordinary) : Box(random, Value);
                    bool expected = frustum.IntersectsScalar(box);
                    Assert.Equal(expected, frustum.Intersects(box));
                    if (expected) inside++;
                    else outside++;
                }
            }
            // Both answers came up often.
            Assert.True(inside > 50_000 && outside > 50_000, $"{inside} in, {outside} out");
        }

        [Fact]
        public void NaNAndNegativeZeroCompareAsTheScalarLessThan()
        {
            var frustum = new Frustum(Matrix4x4.Ortho(-1f, 1f, -1f, 1f, -1f, 1f));
            foreach (var c in new[] { float.NaN, -0f, 0f, 1f, -1f, 2f, -2f, float.PositiveInfinity, float.NegativeInfinity })
                foreach (var e in new[] { float.NaN, -0f, 0f, 0.5f, float.PositiveInfinity })
                {
                    var box = new Bounds { center = new Vector3(c, -c, c), extents = new Vector3(e, e, -e) };
                    Assert.Equal(frustum.IntersectsScalar(box), frustum.Intersects(box));
                    box = new Bounds { center = new Vector3(c, 0f, 0f), extents = new Vector3(e, 0f, 0f) };
                    Assert.Equal(frustum.IntersectsScalar(box), frustum.Intersects(box));
                }
        }

        static bool SameBits(in Bounds a, in Bounds b) => CullCache.SameBits(a, b);

        [Fact]
        public void QueuedWorldBoundsAreTheTransformedBoundsWhateverChanged()
        {
            var random = new Random(77);
            var mesh = new MeshNative { Bounds = new Bounds(new Vector3(1f, 2f, 3f), new Vector3(4f, 5f, 6f)) };
            var matrix = Matrix4x4.TRS(new Vector3(7f, 8f, 9f), Quaternion.Euler(10f, 20f, 30f), new Vector3(1f, 2f, 3f));
            for (int i = 0; i < 2000; i++)
            {
                switch (random.Next(5))
                {
                    case 0: matrix = RandomMatrix(random, Value); break;
                    case 1: matrix[random.Next(16)] = random.Next(2) == 0 ? -0f : 0f; break; // a zero's sign only
                    case 2: mesh.Bounds = Box(random, Value); break;
                    case 3: mesh.BoundsReadersChanged(); break; // as a destroyed mesh's
                    default: break; // the same draw again
                }
                Assert.True(SameBits(RendererNative.Transform(mesh.Bounds, matrix), mesh.QueuedWorldBounds(matrix)));
            }
            mesh.Dynamic = true;
            for (int i = 0; i < 100; i++)
            {
                if (i % 3 == 0) mesh.Bounds = Box(random, Ordinary);
                Assert.True(SameBits(RendererNative.Transform(mesh.Bounds, matrix), mesh.QueuedWorldBounds(matrix)));
            }
        }

        [Fact]
        public void PlacedMeshMatrixIsTrsToTheBit()
        {
            var random = new Random(9);
            var rotations = new[]
            {
                Quaternion.identity, new Quaternion(-0f, 0f, 0f, 1f), new Quaternion(0f, -0f, 0f, 1f), new Quaternion(0f, 0f, -0f, 1f),
                new Quaternion(0f, 0f, 0f, -1f), new Quaternion(0f, 0f, 0f, float.NaN), new Quaternion(1e-30f, 0f, 0f, 1f),
                Quaternion.Euler(0f, 0f, 90f), new Quaternion(-0f, -0f, -0f, 1f),
            };
            for (int i = 0; i < 5000; i++)
            {
                var position = new Vector3(Value(random), Value(random), Value(random));
                var rotation = i < rotations.Length * 100 ? rotations[i % rotations.Length] : new Quaternion(Value(random), Value(random), Value(random), Value(random));
                var expected = Matrix4x4.TRS(position, rotation, Vector3.one);
                Assert.True(CameraNative.SameBits(expected, Graphics.Place(position, rotation)), $"{position} {rotation}");
            }
        }

        [Fact]
        public void KeptViewProjectionIsTheProductToTheBit()
        {
            var random = new Random(5);
            var d = new DrawInputs();
            var projection = Matrix4x4.Perspective(60f, 1.5f, 0.3f, 1000f);
            var view = Matrix4x4.TRS(new Vector3(1f, 2f, 3f), Quaternion.Euler(4f, 5f, 6f), Vector3.one);
            for (int i = 0; i < 2000; i++)
            {
                switch (random.Next(4))
                {
                    case 0: projection = RandomMatrix(random, Value); break;
                    case 1: view = RandomMatrix(random, Value); break;
                    case 2: (random.Next(2) == 0 ? ref projection : ref view)[random.Next(16)] = random.Next(2) == 0 ? -0f : 0f; break;
                    default: break;
                }
                Assert.True(CameraNative.SameBits(projection * view, d.ViewProjection(projection, view)));
            }
        }
    }
}
