using System;
using System.Collections.Generic;
using OniMoono.Engine.Rendering;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// GL.Begin geometry reaches the device as the vertices Unity's GL calls make: each vertex
    /// the attributes set before it, whether GLState kept them in the compact layout (no texture
    /// coordinate given) or the full one.
    public class GLImmediateTests : EngineTest
    {
        static readonly Color Red = new(1f, 0f, 0f, 0.5f);

        static ImmediateVertex V(Vector3 p, Color c, Vector4 uv0 = default, Vector4 uv3 = default)
            => new() { Position = p, Color = c, Uv0 = uv0, Uv3 = uv3 };

        static List<ImmediateVertex[]> Record(System.Action body)
        {
            var device = new RecordingDevice();
            var previous = GraphicsDevice.Current;
            GraphicsDevice.Install(device);
            try
            {
                body();
            }
            finally
            {
                GraphicsDevice.Install(previous);
                // GL's current attributes outlive the test: back to Unity's defaults.
                for (int unit = 0; unit < 8; unit++) GL.MultiTexCoord(unit, Vector3.zero);
                GL.Color(Color.white);
            }
            return device.Draws.ConvertAll(d => d.Vertices);
        }

        static void Same(ImmediateVertex[] expected, ImmediateVertex[] actual)
        {
            Assert.Equal(expected.Length, actual.Length);
            var e = System.Runtime.InteropServices.MemoryMarshal.Cast<ImmediateVertex, int>(expected);
            var a = System.Runtime.InteropServices.MemoryMarshal.Cast<ImmediateVertex, int>(actual);
            Assert.True(e.SequenceEqual(a), "the vertices differ bitwise");
        }

        [Fact]
        public void AVertexIsTheFieldsInOrder() => Assert.Equal(ImmediateVertex.Floats * 4, System.Runtime.CompilerServices.Unsafe.SizeOf<ImmediateVertex>());

        [Fact]
        public void LinesWithoutTextureCoordinates()
        {
            var draws = Record(() =>
            {
                GL.Begin(GL.LINES);
                GL.Color(Red);
                GL.Vertex(new Vector3(1f, 2f, 3f));
                GL.Vertex(new Vector3(4f, 5f, 6f));
                GL.Color(Color.white);
                GL.Vertex3(-1f, 0f, 7f);
                GL.Vertex(new Vector3(8f, 9f, 10f));
                GL.End();
            });
            Assert.Single(draws);
            Same([V(new(1f, 2f, 3f), Red), V(new(4f, 5f, 6f), Red), V(new(-1f, 0f, 7f), Color.white), V(new(8f, 9f, 10f), Color.white)], draws[0]);
        }

        [Fact]
        public void ATextureCoordinatePartwayWidensTheVerticesBefore()
        {
            var uv = new Vector4(0.25f, 0.75f, 0f, 0f);
            var draws = Record(() =>
            {
                GL.Begin(GL.QUADS);
                GL.Color(Red);
                GL.Vertex3(0f, 0f, 0f);
                GL.Vertex3(1f, 0f, 0f);
                GL.TexCoord2(0.25f, 0.75f);
                GL.Vertex3(1f, 1f, 0f);
                GL.MultiTexCoord(3, new Vector3(0f, 0f, 2f));
                GL.TexCoord2(0f, 0f);
                GL.Vertex3(0f, 1f, 0f);
                GL.End();
                // Coordinates zero again: compact from the next GL.Begin.
                GL.MultiTexCoord(3, Vector3.zero);
                GL.Begin(GL.LINES);
                GL.Vertex3(2f, 2f, 2f);
                GL.Vertex3(3f, 3f, 3f);
                GL.End();
            });
            Assert.Equal(2, draws.Count);
            Same([V(new(0f, 0f, 0f), Red), V(new(1f, 0f, 0f), Red), V(new(1f, 1f, 0f), Red, uv), V(new(0f, 1f, 0f), Red, default, new Vector4(0f, 0f, 2f, 0f))], draws[0]);
            Same([V(new(2f, 2f, 2f), Red), V(new(3f, 3f, 3f), Red)], draws[1]);
        }

        [Fact]
        public void ANegativeZeroCoordinateIsKept()
        {
            var draws = Record(() =>
            {
                GL.TexCoord2(-0f, 0f);
                GL.Begin(GL.LINES);
                GL.Vertex3(1f, 1f, 1f);
                GL.Vertex3(2f, 2f, 2f);
                GL.End();
            });
            Same([V(new(1f, 1f, 1f), Color.white, new Vector4(-0f, 0f, 0f, 0f)), V(new(2f, 2f, 2f), Color.white, new Vector4(-0f, 0f, 0f, 0f))], draws[0]);
        }

        [Fact]
        public void ManyLinesGrowTheBuffer()
        {
            const int n = 20000;
            var draws = Record(() =>
            {
                GL.Begin(GL.LINES);
                for (int i = 0; i < n; i++)
                {
                    GL.Color(new Color(i, 0f, 0f, 1f));
                    GL.Vertex3(i, -i, 0.5f);
                }
                GL.End();
            });
            var expected = new ImmediateVertex[n];
            for (int i = 0; i < n; i++) expected[i] = V(new(i, -i, 0.5f), new Color(i, 0f, 0f, 1f));
            Same(expected, draws[0]);
        }
    }
}
