#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using OniMoono.Engine;
using OniMoono.Engine.Assets;
using OniMoono.Engine.Rendering;
using UnityEngine;

namespace OniMoono.Host
{
    /// `--device-scenes DIR`: a fixed set of small scenes drawn with the game's own shaders on the
    /// device the renderer option opens, each read back and written to DIR/NAME.png, with
    /// expected pixels checked in place (docs/PLAN.md M10 phase 2). The inputs are made here
    /// (textures of known texels, meshes, colors), so the pictures hold none of the game's
    /// content: CI compares the Metal device's on macOS with the OpenGL device's of the same Mac
    /// data on Linux (scripts/device-scenes-compare.py), and the checks give a verdict without the
    /// other side.
    ///
    /// What they cover: clears, texture uploads and sampling (RGBA32, DXT1), Graphics.Blit
    /// (Hidden/BlitCopy, Klei/PostFX/FullScreen) and render textures read as textures, GL.Begin
    /// geometry, mesh draws with byte colors, blending, depth tests, face culling into a render
    /// texture and into the back buffer, the stencil (UI/Default's stencil properties), color
    /// write masks, readback of render textures and of the back buffer, whose rows the devices
    /// store in opposite orders, and a frame with more passes than one Metal command buffer takes.
    internal static partial class DeviceScenes
    {
        const int Size = 64;

        /// The back buffer's size (the window's framebuffer; Screen's size is the game's
        /// resolution setting, which no game has set here).
        static Vector2Int screen;

        sealed class SceneRun(string dir)
        {
            public readonly string Dir = dir;
            public int Failures;
            public readonly List<string> Lines = new();
            public string Scene;

            public void Check(Texture2D image, int x, int y, Color32 expected, int tolerance, string what)
            {
                var c = (Color32)image.GetPixel(x, y);
                bool ok = Math.Abs(c.r - expected.r) <= tolerance && Math.Abs(c.g - expected.g) <= tolerance && Math.Abs(c.b - expected.b) <= tolerance
                          && Math.Abs(c.a - expected.a) <= tolerance;
                if (ok) return;
                Failures++;
                Lines.Add($"  FAIL {Scene} ({x}, {y}) {what}: ({c.r}, {c.g}, {c.b}, {c.a}), expected ({expected.r}, {expected.g}, {expected.b}, {expected.a}) ±{tolerance}");
            }
        }

        [RunsRarely("for a test scene")]
        public static int Run(string dataDir, Options options, string dir)
        {
            AssetSystem.Initialize(dataDir);
            ProjectSettings.Load();
            PlayerLoop.Initialize();
            OniMoono.Desktop.Gl.GlDevice.DebugOutput = options.GlDebug;
            var (platform, device) = Player.OpenDevice(options, new OniMoono.Desktop.WindowSettings("device scenes", Size, Size, FullScreenMode.Windowed));
            OniMoono.Engine.Platform.PlatformLoop.Install(platform);
            GraphicsDevice.Install(device);
            FrameRenderer.Install();
            screen = new Vector2Int(platform.FramebufferWidth, platform.FramebufferHeight);
            Directory.CreateDirectory(dir);
            var run = new SceneRun(dir);
            Console.WriteLine($"device scenes on {device.Caps.DeviceType} ({device.Caps.DeviceName}), back buffer {screen.x}x{screen.y}, into {dir}");
            int scenes = 0;
            void Scene(string name, Action<SceneRun> draw)
            {
                run.Scene = name;
                try
                {
                    draw(run);
                    scenes++;
                }
                catch (Exception e)
                {
                    run.Failures++;
                    run.Lines.Add($"  FAIL {name}: {e.GetType().Name}: {e.Message}");
                    EngineLog.Engine($"device scenes: {name}: {e}");
                }
            }
            Scene("clear", Clear);
            Scene("blit-rgba32", BlitRgba32);
            Scene("blit-dxt1", BlitDxt1);
            Scene("fullscreen", FullScreenPass);
            Scene("immediate-blend", ImmediateBlend);
            Scene("mesh-depth", MeshDepth);
            Scene("cull-texture", r => Cull(r, toScreen: false));
            Scene("stencil", Stencil);
            Scene("depth-clear-between", DepthClearBetween);
            Scene("write-mask", WriteMask);
            Scene("texture-chain", TextureChain);
            Scene("many-passes", ManyPasses);
            Scene("read-back-in-bands", ReadBackInBands);
            Scene("screen", Screen);
            if (options.CallScenes)
                foreach (var (name, draw) in CallScenes(device)) Scene(name, draw);
            // A few frames presented (the window's layer or swap chain), the last picture's
            // back buffer as the scene drew it.
            for (int i = 0; i < 3; i++) device.Present();
            device.FlushRecorded();
            long failed = device.FailedCommands;
            foreach (var line in run.Lines) Console.WriteLine(line);
            Console.WriteLine($"device scenes: {scenes} drawn, {run.Failures} failed checks, {failed} failed device commands");
            device.StopForQuit();
            platform.Dispose();
            return run.Failures == 0 && failed == 0 ? 0 : 1;
        }

        // ----- Helpers -----

        static RenderTexture Target(int depth = 24)
        {
            var rt = new RenderTexture(Size, Size, depth, RenderTextureFormat.ARGB32) { filterMode = FilterMode.Point };
            rt.Create();
            return rt;
        }

        /// The target read back (RenderTexture.active, null: the back buffer) as an RGBA32
        /// texture, written to DIR/NAME.png.
        static Texture2D Read(SceneRun run, RenderTexture rt, string name = null)
        {
            RenderTexture.active = rt;
            int w = rt ? rt.width : screen.x, h = rt ? rt.height : screen.y;
            var image = new Texture2D(w, h, TextureFormat.RGBA32, false);
            image.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            image.Apply();
            File.WriteAllBytes(Path.Combine(run.Dir, (name ?? run.Scene) + ".png"), image.EncodeToPNG());
            return image;
        }

        static Material Colored(int src = 1, int dst = 0, int zTest = 8, int zWrite = 0, int cull = 0)
        {
            var m = new Material(Shader.Find("Hidden/Internal-Colored"));
            m.SetInt("_SrcBlend", src);
            m.SetInt("_DstBlend", dst);
            m.SetInt("_ZTest", zTest);
            m.SetInt("_ZWrite", zWrite);
            m.SetInt("_Cull", cull);
            return m;
        }

        /// The camera for unit-square drawing: x and y 0..1 from the bottom left, z -1..1 with
        /// larger z nearer.
        static void UnitCamera(RenderTexture target)
            => GraphicsDevice.Current.SetCamera(new CameraConstants(Matrix4x4.identity, Matrix4x4.Ortho(0f, 1f, 0f, 1f, -1f, 1f), Vector3.zero, -1f, 1f, true,
                target ? new Vector2(target.width, target.height) : new Vector2(screen.x, screen.y)));

        /// A rectangle from (x0, y0) to (x1, y1) at depth z, one color, as a mesh with byte colors
        /// and texture coordinates over it; counter-clockwise seen from the camera unless
        /// `clockwise`.
        static Mesh Rect(float x0, float y0, float x1, float y1, float z, Color32 color, bool clockwise = false)
        {
            var mesh = new Mesh
            {
                vertices = [new(x0, y0, z), new(x1, y0, z), new(x1, y1, z), new(x0, y1, z)],
                colors32 = [color, color, color, color],
                uv = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)],
            };
            mesh.triangles = clockwise ? [0, 2, 1, 0, 3, 2] : [0, 1, 2, 0, 2, 3];
            return mesh;
        }

        static void DrawMesh(Mesh mesh, Material material, int pass = 0)
            => GraphicsDevice.Current.Draw(new DrawRequest(mesh.Data, 0, Matrix4x4.identity, material, pass, null));

        static Color32 C(byte r, byte g, byte b, byte a = 255) => new(r, g, b, a);

        // ----- Scenes -----

        static void Clear(SceneRun run)
        {
            var rt = Target();
            Graphics.SetRenderTarget(rt);
            GL.Clear(true, true, new Color(0.25f, 0.5f, 0.75f, 1f));
            var image = Read(run, rt);
            run.Check(image, 0, 0, C(64, 128, 191), 1, "clear color");
            run.Check(image, Size - 1, Size - 1, C(64, 128, 191), 1, "clear color");
        }

        /// A 4x4 texture of known texels: red bottom-left, green bottom-right, blue top-left,
        /// white top-right (rows from the bottom, as Texture2D.SetPixels), 2x2 each.
        static Texture2D Quadrants()
        {
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[16];
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                    px[y * 4 + x] = (x < 2, y < 2) switch
                    {
                        (true, true) => C(255, 0, 0),
                        (false, true) => C(0, 255, 0),
                        (true, false) => C(0, 0, 255),
                        _ => C(255, 255, 255),
                    };
            t.SetPixels32(px);
            t.Apply();
            return t;
        }

        static void CheckQuadrants(SceneRun run, Texture2D image, string what, bool upsideDown = false)
        {
            int w = image.width, h = image.height, lo = h / 8, hi = h - h / 8;
            if (upsideDown) (lo, hi) = (hi, lo);
            run.Check(image, w / 8, lo, C(255, 0, 0), 2, what + ": red " + (upsideDown ? "top left" : "bottom left"));
            run.Check(image, w - w / 8, lo, C(0, 255, 0), 2, what + ": green " + (upsideDown ? "top right" : "bottom right"));
            run.Check(image, w / 8, hi, C(0, 0, 255), 2, what + ": blue " + (upsideDown ? "bottom left" : "top left"));
            run.Check(image, w - w / 8, hi, C(255, 255, 255), 2, what + ": white " + (upsideDown ? "bottom right" : "top right"));
        }

        /// A quad over the whole of clip space (-1..1), texture coordinates 0..1 from its bottom
        /// left: what Klei's full-screen passes are drawn with (their vertex stage takes the
        /// position as it is, ignoring the camera).
        static Mesh ClipQuad() => new()
        {
            vertices = [new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)],
            uv = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)],
            triangles = [0, 1, 2, 0, 2, 3],
        };

        /// Klei/PostFX/FullScreen with `source` into `target`. Its GLCore vertex stage turns the
        /// texture coordinate over (1 - v) and its Metal one does not: on OpenGL the source comes
        /// out upside down, and every device must agree with that.
        static void FullScreen(Texture source, RenderTexture target)
        {
            Graphics.SetRenderTarget(target);
            GL.Clear(true, true, Color.black);
            UnitCamera(target);
            var m = new Material(Shader.Find("Klei/PostFX/FullScreen"));
            m.SetTexture("_MainTex", source);
            DrawMesh(ClipQuad(), m);
        }

        static void BlitRgba32(SceneRun run)
        {
            var rt = Target();
            Graphics.Blit(Quadrants(), rt);
            CheckQuadrants(run, Read(run, rt), "Hidden/BlitCopy of an RGBA32 texture");
        }

        /// An 8x8 DXT1 texture of four solid blocks (color0 only, every index 0): the same
        /// quadrants as Quadrants (rows of blocks from the bottom).
        static void BlitDxt1(SceneRun run)
        {
            static void Block(byte[] data, int at, ushort rgb565)
            {
                data[at] = (byte)rgb565;
                data[at + 1] = (byte)(rgb565 >> 8);
                // color1 below color0 (4-color mode), indices 0: every texel color0.
                data[at + 2] = 0;
                data[at + 3] = 0;
            }
            var data = new byte[32];
            Block(data, 0, 0xF800); // red
            Block(data, 8, 0x07E0); // green
            Block(data, 16, 0x001F); // blue
            Block(data, 24, 0xFFFF); // white
            var t = new Texture2D(8, 8, TextureFormat.DXT1, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            t.LoadRawTextureData(data);
            t.Apply(false);
            var rt = Target();
            Graphics.Blit(t, rt);
            CheckQuadrants(run, Read(run, rt), "Hidden/BlitCopy of a DXT1 texture");
        }

        /// Klei's full-screen pass over the quadrants (FullScreen).
        static void FullScreenPass(SceneRun run)
        {
            var rt = Target();
            FullScreen(Quadrants(), rt);
            CheckQuadrants(run, Read(run, rt), "Klei/PostFX/FullScreen", upsideDown: true);
        }

        /// GL.Begin quads and triangles in pixel coordinates over a cleared target: an opaque red
        /// quad, a half-transparent green one over it (alpha blending), a blue triangle.
        static void ImmediateBlend(SceneRun run)
        {
            var rt = Target();
            Graphics.SetRenderTarget(rt);
            GL.Clear(true, true, new Color(0.2f, 0.2f, 0.2f, 1f));
            var m = Colored(src: 5, dst: 10);
            GL.PushMatrix();
            GL.LoadPixelMatrix();
            m.SetPass(0);
            GL.Begin(GL.QUADS);
            GL.Color(new Color(1f, 0f, 0f, 1f));
            GL.Vertex3(0, 0, 0); GL.Vertex3(32, 0, 0); GL.Vertex3(32, 32, 0); GL.Vertex3(0, 32, 0);
            GL.Color(new Color(0f, 1f, 0f, 0.5f));
            GL.Vertex3(16, 0, 0); GL.Vertex3(48, 0, 0); GL.Vertex3(48, 32, 0); GL.Vertex3(16, 32, 0);
            GL.End();
            GL.Begin(GL.TRIANGLES);
            GL.Color(new Color(0f, 0f, 1f, 1f));
            GL.Vertex3(0, 40, 0); GL.Vertex3(24, 40, 0); GL.Vertex3(0, 64, 0);
            GL.End();
            GL.PopMatrix();
            var image = Read(run, rt);
            run.Check(image, 4, 16, C(255, 0, 0), 2, "red quad");
            run.Check(image, 24, 16, C(128, 128, 0, 191), 3, "green over red, half (alpha 0.5 * 0.5 + 1 * 0.5)");
            run.Check(image, 40, 16, C(26, 153, 26, 191), 3, "green over gray, half");
            run.Check(image, 60, 16, C(51, 51, 51), 2, "background");
            run.Check(image, 3, 43, C(0, 0, 255), 2, "triangle");
            run.Check(image, 22, 62, C(51, 51, 51), 2, "outside the triangle");
        }

        /// Mesh draws with byte colors: a near blue rectangle in the middle, then a far red one
        /// over the whole target with ZTest LEqual: red only around the blue.
        static void MeshDepth(SceneRun run)
        {
            var rt = Target();
            Graphics.SetRenderTarget(rt);
            GL.Clear(true, true, Color.black);
            UnitCamera(rt);
            var m = Colored(zTest: 4, zWrite: 1);
            DrawMesh(Rect(0.25f, 0.25f, 0.75f, 0.75f, 0.5f, C(0, 0, 255)), m);
            DrawMesh(Rect(0f, 0f, 1f, 1f, -0.5f, C(255, 0, 0)), m);
            var image = Read(run, rt);
            run.Check(image, 32, 32, C(0, 0, 255), 2, "near rectangle");
            run.Check(image, 4, 4, C(255, 0, 0), 2, "far rectangle around it");
            run.Check(image, 60, 60, C(255, 0, 0), 2, "far rectangle around it");
        }

        /// Cull Back: of two rectangles, the one wound counter-clockwise as seen (Unity's front
        /// face is clockwise in its own clip space, OpenGL's counter-clockwise: the devices'
        /// conventions decide which shows, and every device must show the same one as OpenGL).
        static void Cull(SceneRun run, bool toScreen)
        {
            RenderTexture rt = toScreen ? null : Target();
            Graphics.SetRenderTarget(rt);
            GL.Clear(true, true, Color.black);
            UnitCamera(rt);
            var m = Colored(cull: 2);
            DrawMesh(Rect(0f, 0f, 0.5f, 1f, 0f, C(255, 0, 0)), m);
            DrawMesh(Rect(0.5f, 0f, 1f, 1f, 0f, C(0, 255, 0), clockwise: true), m);
            var image = Read(run, rt);
            // Unity's culling keeps triangles clockwise on screen (its front face); a rectangle
            // wound counter-clockwise in x-right, y-up coordinates is clockwise in no target, so
            // what shows is the device's convention: record both, compared across devices.
            var left = (Color32)image.GetPixel(image.width / 4, image.height / 2);
            var right = (Color32)image.GetPixel(image.width * 3 / 4, image.height / 2);
            run.Lines.Add($"  {run.Scene}: counter-clockwise rectangle {(left.r > 128 ? "drawn" : "culled")}, clockwise rectangle {(right.g > 128 ? "drawn" : "culled")}");
            if ((left.r > 128) == (right.g > 128))
            {
                run.Failures++;
                run.Lines.Add($"  FAIL {run.Scene}: Cull Back kept both rectangles or neither");
            }
        }

        /// UI/Default's stencil: a mask rectangle writing 1 with no color (ColorMask 0), then a
        /// rectangle over the whole target drawn where the stencil equals 1.
        static void Stencil(SceneRun run)
        {
            var rt = Target();
            Graphics.SetRenderTarget(rt);
            GL.Clear(true, true, Color.black);
            UnitCamera(rt);
            var mask = new Material(Shader.Find("UI/Default"));
            mask.SetInt("_Stencil", 1);
            mask.SetInt("_StencilComp", 8);
            mask.SetInt("_StencilOp", 2);
            mask.SetInt("_StencilWriteMask", 255);
            mask.SetInt("_StencilReadMask", 255);
            mask.SetInt("_ColorMask", 0);
            DrawMesh(Rect(0.25f, 0.25f, 0.75f, 0.75f, 0f, C(255, 255, 255)), mask);
            var fill = new Material(Shader.Find("UI/Default"));
            fill.SetInt("_Stencil", 1);
            fill.SetInt("_StencilComp", 3);
            fill.SetInt("_StencilOp", 0);
            fill.SetInt("_StencilWriteMask", 255);
            fill.SetInt("_StencilReadMask", 255);
            fill.SetInt("_ColorMask", 15);
            DrawMesh(Rect(0f, 0f, 1f, 1f, 0f, C(255, 128, 0)), fill);
            var image = Read(run, rt);
            run.Check(image, 32, 32, C(255, 128, 0), 2, "inside the mask");
            run.Check(image, 4, 4, C(0, 0, 0), 2, "outside the mask");
            run.Check(image, 60, 32, C(0, 0, 0), 2, "outside the mask");
        }

        /// A depth clear between draws into one target (as a camera clearing depth alone after
        /// another drew, macos-metal.md §20): a near blue rectangle and a stencil mask (1 in the
        /// left half, no color), the target set again and its depth cleared, then a far green
        /// rectangle over the whole target with ZTest LEqual (over the blue: the depth was
        /// cleared) and a red one where the stencil equals 1 (nowhere: the clear cleared it).
        static void DepthClearBetween(SceneRun run)
        {
            var rt = Target();
            Graphics.SetRenderTarget(rt);
            GL.Clear(true, true, Color.black);
            UnitCamera(rt);
            DrawMesh(Rect(0.25f, 0.25f, 0.75f, 0.75f, 0.5f, C(0, 0, 255)), Colored(zTest: 4, zWrite: 1));
            var mask = new Material(Shader.Find("UI/Default"));
            mask.SetInt("_Stencil", 1);
            mask.SetInt("_StencilComp", 8);
            mask.SetInt("_StencilOp", 2);
            mask.SetInt("_StencilWriteMask", 255);
            mask.SetInt("_StencilReadMask", 255);
            mask.SetInt("_ColorMask", 0);
            DrawMesh(Rect(0f, 0f, 0.5f, 1f, 0f, C(255, 255, 255)), mask);
            Graphics.SetRenderTarget(rt);
            GL.Clear(true, false, Color.white);
            UnitCamera(rt);
            DrawMesh(Rect(0f, 0f, 1f, 1f, -0.5f, C(0, 255, 0)), Colored(zTest: 4, zWrite: 1));
            var fill = new Material(Shader.Find("UI/Default"));
            fill.SetInt("_Stencil", 1);
            fill.SetInt("_StencilComp", 3);
            fill.SetInt("_StencilOp", 0);
            fill.SetInt("_StencilWriteMask", 255);
            fill.SetInt("_StencilReadMask", 255);
            fill.SetInt("_ColorMask", 15);
            DrawMesh(Rect(0f, 0f, 1f, 1f, 0f, C(255, 0, 0)), fill);
            var image = Read(run, rt);
            run.Check(image, 32, 32, C(0, 255, 0), 2, "far rectangle over the near one (depth cleared)");
            run.Check(image, 8, 32, C(0, 255, 0), 2, "no red where the mask was (stencil cleared)");
            run.Check(image, 56, 8, C(0, 255, 0), 2, "far rectangle");
        }

        /// UI/Default's ColorMask: green and alpha only (ColorWriteMask Green 4 | Alpha 1).
        static void WriteMask(SceneRun run)
        {
            var rt = Target();
            Graphics.SetRenderTarget(rt);
            GL.Clear(true, true, new Color(0f, 0f, 1f, 1f));
            UnitCamera(rt);
            var m = new Material(Shader.Find("UI/Default"));
            m.SetInt("_StencilComp", 8);
            m.SetInt("_ColorMask", 4 | 1);
            DrawMesh(Rect(0f, 0f, 1f, 1f, 0f, C(255, 255, 0)), m);
            var image = Read(run, rt);
            run.Check(image, 32, 32, C(0, 255, 255), 2, "green written, red masked, blue kept");
        }

        /// A render texture read as a texture: the quadrants drawn with GL.Begin into one target,
        /// blitted into another (upright), and that one into a third through Klei's full-screen
        /// pass (upside down, as FullScreen).
        static void TextureChain(SceneRun run)
        {
            var a = Target();
            Graphics.SetRenderTarget(a);
            GL.Clear(true, true, Color.black);
            var m = Colored();
            GL.PushMatrix();
            GL.LoadPixelMatrix();
            m.SetPass(0);
            GL.Begin(GL.QUADS);
            void Quad(float x, float y, Color c)
            {
                GL.Color(c);
                GL.Vertex3(x, y, 0); GL.Vertex3(x + 32, y, 0); GL.Vertex3(x + 32, y + 32, 0); GL.Vertex3(x, y + 32, 0);
            }
            Quad(0, 0, Color.red);
            Quad(32, 0, Color.green);
            Quad(0, 32, Color.blue);
            Quad(32, 32, Color.white);
            GL.End();
            GL.PopMatrix();
            CheckQuadrants(run, Read(run, a, run.Scene + "-a"), "GL.Begin into a render texture");
            var b = Target();
            Graphics.Blit(a, b);
            CheckQuadrants(run, Read(run, b, run.Scene + "-b"), "that texture blitted");
            var c = Target();
            FullScreen(b, c);
            CheckQuadrants(run, Read(run, c), "and through Klei/PostFX/FullScreen", upsideDown: true);
        }

        /// Far more passes in one frame than a command buffer takes on Metal (MetalEncoderBudget):
        /// the quadrants blitted back and forth between two render textures 600 times, a render
        /// pass each, with no readback between them, then read. The passes run in their order
        /// across the command buffers the frame is split into, so the picture is the quadrants.
        static void ManyPasses(SceneRun run)
        {
            var a = Target(0);
            var b = Target(0);
            Graphics.Blit(Quadrants(), a);
            for (int i = 0; i < 300; i++)
            {
                Graphics.Blit(a, b);
                Graphics.Blit(b, a);
            }
            CheckQuadrants(run, Read(run, a), "600 blits between two render textures");
        }

        /// A read-back large enough to be read in bands from a copy (GlReadback.BandBytes), then
        /// a new texture, which OpenGL may give the deleted copy's name: it is bound and uploaded
        /// all the same.
        static void ReadBackInBands(SceneRun run)
        {
            const int side = 3000;
            var large = new RenderTexture(side, side, 0, RenderTextureFormat.ARGB32);
            large.Create();
            Graphics.SetRenderTarget(large);
            GL.Clear(true, true, new Color(0f, 1f, 0f, 1f));
            var request = UnityEngine.Rendering.AsyncGPUReadback.Request(large);
            request.WaitForCompletion();
            if (request.hasError) throw new InvalidOperationException("the read-back failed");
            var data = request.GetData<Color32>();
            var last = data[data.Length - 1];
            if (last.g != 255 || last.r != 0) throw new InvalidOperationException($"the read-back has {last} last");
            // Its buffer: the player loop would release it the frame after, and none runs here.
            request.Shared.Device?.Release();
            var rt = Target(0);
            Graphics.Blit(Quadrants(), rt);
            CheckQuadrants(run, Read(run, rt), "a texture made after the read-back");
        }

        /// The back buffer: the quadrants blitted to the screen, read back (its rows are stored
        /// top first on Metal and Direct3D 11, bottom first on OpenGL), then the culling test
        /// there.
        static void Screen(SceneRun run)
        {
            Graphics.SetRenderTarget(null);
            GL.Clear(true, true, Color.black);
            Graphics.Blit(Quadrants(), (RenderTexture)null);
            CheckQuadrants(run, Read(run, null), "blitted to the back buffer");
            run.Scene = "cull-screen";
            Cull(run, toScreen: true);
            run.Scene = "screen";
        }
    }
}
