#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;
using OniMoono.Engine.Assets;
using OniMoono.Engine.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace OniMoono.Host
{
    /// `--device-scenes DIR --call-scenes`: scenes that make the device calls the others do not
    /// (texture arrays and volumes, multisampling, mipmaps, several targets, read-backs, queries,
    /// deletes, every shader), for scripts/bindings-baseline.py, which records the calls and
    /// compares two builds'. Their pictures are compared with the same device's: they are no
    /// reference for another one.
    internal static partial class DeviceScenes
    {
        static IEnumerable<(string Name, Action<SceneRun> Draw)> CallScenes(RenderDevice device) =>
        [
            ("call-slices", Slices),
            ("call-multisampled-mips", MultisampledMips),
            ("call-depth-texture", DepthTexture),
            ("call-targets", r => Targets(r, device)),
            ("call-mesh-update", MeshUpdate),
            ("call-partial-upload", PartialUpload),
            ("call-readback", Readback),
            ("call-shaders", EveryShader),
            ("call-timers", r => Timers(r, device)),
            ("call-direct", r => Direct(r, device)),
            ("call-destroy", Destroy),
        ];

        static readonly List<UnityEngine.Object> made = new();

        static T Made<T>(T o) where T : UnityEngine.Object
        {
            made.Add(o);
            return o;
        }

        static Color32[] Ramp(int count, int seed) => [.. Enumerable.Range(0, count).Select(i => C((byte)(i * 37 + seed), (byte)(i * 11 + seed * 5), (byte)(i * 5 + seed * 17)))];

        /// Texture arrays and volumes, stored as they are and compressed, uploaded as a draw
        /// prepares them (Hidden/BlitCopy samples 2D textures, so what it draws is not checked).
        static void Slices(SceneRun run)
        {
            var array = Made(new Texture2DArray(8, 8, 3, TextureFormat.RGBA32, true));
            for (int s = 0; s < 3; s++) array.SetPixels32(Ramp(64, s), s);
            array.Apply();
            var volume = Made(new Texture3D(4, 4, 4, TextureFormat.RGBA32, false));
            volume.SetPixels32(Ramp(64, 9));
            volume.Apply();
            var arrayDxt = Made(new Texture2DArray(8, 8, 2, TextureFormat.DXT1, false));
            arrayDxt.Apply();
            var volumeDxt = Made(new Texture3D(8, 8, 4, TextureFormat.DXT1, false));
            volumeDxt.Apply();
            var volumeBc7 = Made(new Texture3D(8, 8, 4, TextureFormat.BC7, false));
            volumeBc7.Apply();
            var rt = Made(Target());
            foreach (var t in new Texture[] { array, volume, arrayDxt, volumeDxt, volumeBc7 }) Graphics.Blit(t, rt);
            Read(run, rt);
        }

        /// A multisampled target with a mip chain, resolved and its levels made as it is sampled.
        static void MultisampledMips(SceneRun run)
        {
            var source = Made(new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4, useMipMap = true, autoGenerateMips = true });
            source.Create();
            Graphics.SetRenderTarget(source);
            GL.Clear(true, true, Color.black);
            UnitCamera(source);
            DrawMesh(Rect(0.1f, 0.2f, 0.7f, 0.9f, 0f, C(255, 128, 0)), Colored());
            var small = Made(new RenderTexture(Size / 4, Size / 4, 0, RenderTextureFormat.ARGB32));
            Graphics.Blit(source, small);
            Read(run, small);
        }

        /// A depth texture as the target, then sampled.
        static void DepthTexture(SceneRun run)
        {
            var depth = Made(new RenderTexture(Size, Size, 24, RenderTextureFormat.Depth));
            depth.Create();
            Graphics.SetRenderTarget(depth);
            GL.Clear(true, true, Color.black);
            UnitCamera(depth);
            DrawMesh(Rect(0.25f, 0.25f, 0.75f, 0.75f, 0.5f, C(255, 255, 255)), Colored(zTest: 4, zWrite: 1));
            var rt = Made(Target());
            Graphics.Blit(depth, rt);
            Read(run, rt);
        }

        /// Three color targets, the middle one empty, drawn into by a shader with one output.
        static void Targets(SceneRun run, RenderDevice device)
        {
            var (a, b) = (Made(Target()), Made(Target(0)));
            foreach (var rt in new[] { a, b })
            {
                Graphics.SetRenderTarget(rt);
                GL.Clear(true, true, new Color(0f, 0f, 1f, 1f));
            }
            Native(a, out var na);
            Native(b, out var nb);
            device.SetRenderTarget(new RenderTargetBinding([na, null, nb], na, 0));
            UnitCamera(a);
            DrawMesh(Rect(0f, 0f, 0.5f, 1f, 0f, C(255, 0, 0)), Colored());
            var second = Read(run, b, run.Scene + "-b");
            run.Check(second, 8, 8, C(0, 0, 255), 2, "a target the shader has no output for");
            run.Check(Read(run, a), 8, 8, C(255, 0, 0), 2, "the target it writes");
        }

        static void Native(RenderTexture rt, out RenderTextureNative native) => native = (RenderTextureNative)rt.NativeOrThrow;

        /// A mesh changed in place, then without colors (the shader reads the constant ones).
        static void MeshUpdate(SceneRun run)
        {
            var rt = Made(Target());
            Graphics.SetRenderTarget(rt);
            GL.Clear(true, true, Color.black);
            UnitCamera(rt);
            var mesh = Made(Rect(0f, 0f, 0.5f, 0.5f, 0f, C(255, 0, 0)));
            var m = Made(Colored());
            DrawMesh(mesh, m);
            mesh.vertices = [new(0.5f, 0.5f, 0), new(1, 0.5f, 0), new(1, 1, 0), new(0.5f, 1, 0)];
            DrawMesh(mesh, m);
            var plain = Made(new Mesh { vertices = [new(0.5f, 0, 0), new(1, 0, 0), new(1, 0.5f, 0), new(0.5f, 0.5f, 0)], triangles = [0, 1, 2, 0, 2, 3] });
            DrawMesh(plain, m);
            var image = Read(run, rt);
            run.Check(image, 8, 8, C(255, 0, 0), 2, "the mesh as first drawn");
            run.Check(image, 56, 56, C(255, 0, 0), 2, "the mesh moved");
            run.Check(image, 56, 8, C(255, 255, 255), 2, "a mesh without colors is white");
        }

        /// A texture applied again with some rows changed.
        static void PartialUpload(SceneRun run)
        {
            var t = Made(new Texture2D(16, 16, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point });
            var rt = Made(Target());
            for (int i = 0; i < 4; i++)
            {
                t.SetPixels32(0, i * 3, 16, 2, Ramp(32, i + 1));
                t.Apply();
                Graphics.Blit(t, rt);
            }
            Read(run, rt);
        }

        /// Read-backs without a stall: a small one, and one large enough to be read in bands from
        /// a copy (GlReadback.BandBytes).
        static void Readback(SceneRun run)
        {
            var (uploaded, copied) = (Quadrants(), Made(Target()));
            Graphics.Blit(uploaded, copied);
            foreach (int side in new[] { Size, 3000 })
            {
                var rt = Made(new RenderTexture(side, side, 0, RenderTextureFormat.ARGB32));
                rt.Create();
                Graphics.SetRenderTarget(rt);
                GL.Clear(true, true, new Color(0f, 1f, 0f, 1f));
                var request = AsyncGPUReadback.Request(rt);
                request.WaitForCompletion();
                if (request.hasError) throw new InvalidOperationException($"the read-back of {side}x{side} failed");
                var data = request.GetData<Color32>();
                var last = data[data.Length - 1];
                if (last.g != 255 || last.r != 0) throw new InvalidOperationException($"the read-back of {side}x{side} has {last} last");
                // Its buffer, unmapped and deleted: the player loop would the frame after, and none runs here.
                request.Shared.Device?.Release();
            }
            // A texture there already is uploaded, so bound, before another is made: GlReadback
            // deletes its copy without telling GlBindings, which would skip binding a new texture
            // given the copy's name.
            uploaded.SetPixels32(0, 0, 1, 1, [C(255, 0, 0)]);
            uploaded.Apply();
            Graphics.Blit(uploaded, copied);
            CheckQuadrants(run, Read(run, copied), "blitted after the read-backs");
        }

        /// Every pass of every shader of the player's data, over the whole target: their uniforms,
        /// blocks, blending, stencil and offsets.
        static void EveryShader(SceneRun run)
        {
            var rt = Made(Target());
            Graphics.SetRenderTarget(rt);
            GL.Clear(true, true, Color.black);
            var quad = Made(Rect(0f, 0f, 1f, 1f, 0f, C(200, 100, 50)));
            int drawn = 0;
            foreach (var name in ShaderCheck.Files)
            {
                var file = AssetSystem.Get(name);
                foreach (var info in file.Objects)
                {
                    if (file.TypeOf(info).ClassId != 48 || ObjectLoader.Load(file, info.PathId) is not Shader shader) continue;
                    var m = Made(new Material(shader));
                    UnitCamera(rt);
                    for (int pass = 0; pass < m.passCount; pass++)
                    {
                        DrawMesh(quad, m, pass);
                        // Immediate geometry too: its vertex arrays are switched by the pass's inputs.
                        if (m.SetPass(pass))
                        {
                            GL.Begin(GL.TRIANGLES);
                            GL.Vertex3(0f, 0f, 0f); GL.Vertex3(0.1f, 0f, 0f); GL.Vertex3(0f, 0.1f, 0f);
                            GL.End();
                        }
                        drawn++;
                    }
                }
            }
            run.Lines.Add($"  {run.Scene}: {drawn} passes drawn");
            Read(run, rt);
        }

        /// The GPU's times: a frame's (--frame-stats) and each operation's (--gpu-profile), over
        /// enough presents for the queries to come round, and the back buffer drawn to again.
        static void Timers(SceneRun run, RenderDevice device)
        {
            device.TakeGpuFrameMilliseconds();
            GlGpuProfile.Enabled = device is GlDevice;
            for (int i = 0; i < 6; i++)
            {
                Graphics.SetRenderTarget(null);
                GL.Clear(true, true, Color.gray);
                Graphics.Blit(Quadrants(), (RenderTexture)null);
                // Read back: the frame before is done, so its queries have their results.
                CheckQuadrants(run, Read(run, null), "the back buffer, frame " + i);
                device.Present();
            }
            device.TakeGpuFrameMilliseconds();
            GlGpuProfile.Enabled = false;
        }

        /// What no shader of the game's reaches (GlCallScene), then a draw as ever.
        static void Direct(SceneRun run, RenderDevice device)
        {
            if (device is GlDevice gl) gl.RunCallScene();
            var rt = Made(Target());
            Graphics.Blit(Quadrants(), rt);
            CheckQuadrants(run, Read(run, rt), "drawn after the direct calls");
        }

        /// What the scenes made, destroyed: the names' deletes.
        static void Destroy(SceneRun run)
        {
            Graphics.SetRenderTarget(null);
            foreach (var o in made)
                if (o) UnityEngine.Object.DestroyImmediate(o);
            made.Clear();
            UnityEngine.Object.DestroyImmediate(Shader.Find("Klei/PostFX/FullScreen"), true);
            var rt = Target();
            Graphics.Blit(Quadrants(), rt);
            CheckQuadrants(run, Read(run, rt), "drawn after the deletes");
        }
    }
}
