using System.Linq;
using OniMoono.Engine;
using OniMoono.Engine.Assets;
using OniMoono.Engine.Rendering;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    public class DrawMeshTests : EngineTest
    {
        static readonly int ColorId = Shader.PropertyToID("_Color");

        [Fact]
        public void AWorldUiCameraAfterTheReferenceStackCoversBothBackgrounds()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            FrameRenderer.Install();
            var world = new GameObject("world", typeof(Camera)).GetComponent<Camera>();
            var ui = new GameObject("world UI", typeof(Camera)).GetComponent<Camera>();
            world.cullingMask = 0;
            ui.depth = world.depth + 1;
            ui.clearFlags = CameraClearFlags.Depth;
            ui.transform.position = new Vector3(0, 0, -10);
            var material = new Material(Shader.Find("Hidden/Internal-GUITextureClip"));
            var mesh = new Mesh { vertices = [Vector3.zero, Vector3.up, Vector3.right], triangles = [0, 1, 2] };
            var device = new RecordingDevice();
            var previous = (GraphicsDevice.Current, AsyncCamera.Supported, AsyncCamera.NativeView, AsyncCamera.DrawSky);
            var scene = AsyncCamera.RenderedScene;
            try
            {
                GraphicsDevice.Install(device);
                AsyncCamera.Supported = true;
                AsyncCamera.NativeView = () => default;
                AsyncCamera.Observe(new(1, 1, 0, new(0, 0, 100, 100), new(50, 100, 4), 1));
                AsyncCamera.DrawSky = (target, _) =>
                {
                    using var capture = FrameRenderer.BeginColonyCapture(target);
                    world.targetTexture = target;
                    try { world.Render(); }
                    finally { world.targetTexture = null; }
                    return true;
                };
                Graphics.DrawMesh(mesh, Matrix4x4.identity, material, 0, ui);
                Frame();
                Assert.Equal(2, device.MeshDraws.Count(draw => draw.Material == material));
                Assert.Contains(device.DepthClears, clear => clear.Target == AsyncCamera.WhiteLayer.NativeOrThrow);
                Assert.DoesNotContain(device.DepthClears, clear => clear.Target == AsyncCamera.SkyLayer.NativeOrThrow && clear.DrawsBefore > 0);
            }
            finally
            {
                AsyncCamera.Supported = false;
                AsyncCamera.PrepareSky();
                AsyncCamera.Observe(scene);
                (var original, AsyncCamera.Supported, AsyncCamera.NativeView, AsyncCamera.DrawSky) = previous;
                GraphicsDevice.Install(original);
            }
        }

        [Fact]
        public void ColonyPhotographsDoNotConsumeWorldAnnotationsAndTheLivePassMirrorsOnlyItsOwnTarget()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            FrameRenderer.Install();
            var front = new GameObject("world annotations", typeof(Camera)).GetComponent<Camera>();
            var other = new GameObject("another camera", typeof(Camera)).GetComponent<Camera>();
            var reference = new RenderTexture(64, 64, 24);
            var intermediate = new RenderTexture(16, 16, 0);
            var prior = (GraphicsDevice.Current, AsyncCamera.WorldCamera, AsyncCamera.NativeView,
                AsyncCamera.WhiteLayer, AsyncCamera.SkyFrame, AsyncCamera.Supported);
            int annotations = 0, otherPasses = 0;
            bool foregroundMatched = false, unrelatedMatched = false, drawAnnotation = false;
            Camera.CameraCallback post = camera =>
            {
                if (camera != front)
                {
                    otherPasses++;
                    unrelatedMatched |= FrameRenderer.WorldAnnotationPass.IsCurrent;
                    FrameRenderer.WorldAnnotationPass.RecordDraw(out _);
                    return;
                }
                annotations++;
                foregroundMatched = FrameRenderer.WorldAnnotationPass.IsCurrent &&
                    FrameRenderer.WorldAnnotationPass.Reference == reference;
                Assert.True(FrameRenderer.WorldAnnotationPass.TryGetColorSource(out var color));
                Assert.Null(color);
                if (drawAnnotation)
                {
                    FrameRenderer.WorldAnnotationPass.RecordDraw(out bool first);
                    Assert.True(first);
                    FrameRenderer.WorldAnnotationPass.RecordDraw(out first);
                    Assert.False(first);
                }
                // A command buffer can bind an intermediate without changing RT.active.
                var live = FrameRenderer.WorldAnnotationPass.Live;
                var target = RenderTargetBinding.Of((RenderTextureNative)intermediate.NativeOrThrow);
                var explicitSource = FrameRenderer.WorldAnnotationPass with { Live = target };
                Assert.True(explicitSource.TryGetColorSource(out color));
                Assert.Same(intermediate.NativeOrThrow, color);
                FrameRenderer.Bind(GraphicsDevice.Current, target);
                unrelatedMatched |= FrameRenderer.WorldAnnotationPass.IsCurrent;
                FrameRenderer.WorldAnnotationPass.RecordDraw(out _);
                FrameRenderer.Bind(GraphicsDevice.Current, live);
                other.Render();
                var previous = RenderTexture.active;
                RenderTexture.active = intermediate;
                unrelatedMatched |= FrameRenderer.WorldAnnotationPass.IsCurrent;
                FrameRenderer.WorldAnnotationPass.RecordDraw(out _);
                RenderTexture.active = previous;
            };
            try
            {
                GraphicsDevice.Install(new RecordingDevice());
                AsyncCamera.Supported = true;
                AsyncCamera.Observe(new(1, 0, 0, new(0, 0, 100, 100), new(10, 10, 5), 1));
                AsyncCamera.WorldCamera = front;
                AsyncCamera.NativeView = () => default;
                AsyncCamera.WhiteLayer = reference;
                AsyncCamera.SkyFrame = Time.frameCount;
                Camera.onPostRender += post;
                using (FrameRenderer.BeginColonyCapture())
                {
                    front.Render();
                    other.Render();
                    front.Render();
                }
                front.Render();
                Assert.Equal(1, annotations);
                Assert.Equal(2, otherPasses);
                Assert.True(foregroundMatched);
                Assert.False(unrelatedMatched);
                Assert.False(FrameRenderer.WorldAnnotationPass.IsCurrent);

                // No sky plate underground. Only frames that actually draw on the live
                // world are ineligible for persistent detail and atlas updates.
                AsyncCamera.NativeView = null;
                Frame();
                Assert.False(FrameRenderer.WorldAnnotationsDrawn);
                drawAnnotation = true;
                Frame();
                Assert.True(FrameRenderer.WorldAnnotationsDrawn);
                Frame();
                Assert.True(FrameRenderer.WorldAnnotationsDrawn);
                drawAnnotation = false;
                Frame();
                Assert.False(FrameRenderer.WorldAnnotationsDrawn);
            }
            finally
            {
                Camera.onPostRender -= post;
                AsyncCamera.Observe(default);
                (var device, AsyncCamera.WorldCamera, AsyncCamera.NativeView, AsyncCamera.WhiteLayer,
                    AsyncCamera.SkyFrame, AsyncCamera.Supported) = prior;
                GraphicsDevice.Install(device);
                Object.DestroyImmediate(reference);
                Object.DestroyImmediate(intermediate);
            }
        }

        /// Graphics.DrawMesh draws with the block's values at the call: a change to the block
        /// before the frame renders reaches only later draws. After the frame, the block is written
        /// in place again (no copy).
        [Fact]
        public void ABlockChangedAfterDrawMeshKeepsTheQueuedValues()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            FrameRenderer.Install();
            var device = new RecordingDevice();
            var previous = GraphicsDevice.Current;
            GraphicsDevice.Install(device);
            try
            {
                var camera = new GameObject("camera", typeof(Camera)).GetComponent<Camera>();
                camera.transform.position = new Vector3(0f, 0f, -10f);
                var mesh = new Mesh { vertices = [Vector3.zero, Vector3.up, Vector3.right], triangles = [0, 1, 2] };
                var material = new Material(Shader.Find("Hidden/Internal-GUITextureClip"));
                var block = new MaterialPropertyBlock();

                block.SetColor(ColorId, Color.red);
                Graphics.DrawMesh(mesh, Matrix4x4.identity, material, 0, null, 0, block);
                block.SetColor(ColorId, Color.blue);
                Graphics.DrawMesh(mesh, Matrix4x4.identity, material, 0, null, 0, block);
                block.SetColor(ColorId, Color.green);
                Frame();
                var colors = device.MeshDrawProperties.Select(p => (Color)p.Vectors[ColorId]).ToArray();
                Assert.Equal(new[] { Color.red, Color.blue }, colors);

                var sheet = block.Sheet;
                block.SetColor(ColorId, Color.white);
                Assert.Same(sheet, block.Sheet);
                Assert.Equal(Color.white, block.GetColor(ColorId));
            }
            finally
            {
                GraphicsDevice.Install(previous);
            }
        }

        /// A camera draws the queued meshes on the layers of its culling mask; one whose mask has
        /// none of the queued meshes' layers skips them all, as each would fail the mask test.
        [Fact]
        public void QueuedMeshesDrawOnlyForCamerasWithTheirLayers()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            FrameRenderer.Install();
            var device = new RecordingDevice();
            var previous = GraphicsDevice.Current;
            GraphicsDevice.Install(device);
            var owned = new System.Collections.Generic.List<Object>();
            try
            {
                Camera Make(string name, int mask, float depth)
                {
                    var c = new GameObject(name, typeof(Camera)).GetComponent<Camera>();
                    c.transform.position = new Vector3(0f, 0f, -10f);
                    c.cullingMask = mask;
                    c.depth = depth;
                    owned.Add(c.gameObject);
                    return c;
                }
                var five = Make("five", 1 << 5, 0f);
                var six = Make("six", 1 << 6, 1f);
                var mesh = new Mesh { vertices = [Vector3.zero, Vector3.up, Vector3.right], triangles = [0, 1, 2] };
                var a = new Material(Shader.Find("Hidden/Internal-GUITextureClip"));
                var b = new Material(a);
                owned.Add(mesh);
                owned.Add(a);
                owned.Add(b);

                Graphics.DrawMesh(mesh, Matrix4x4.identity, a, 5);
                Graphics.DrawMesh(mesh, Matrix4x4.identity, b, 7);
                Frame();
                Assert.Equal(new[] { a }, device.MeshDraws.Select(d => d.Material).ToArray());

                device.MeshDraws.Clear();
                Graphics.DrawMesh(mesh, Matrix4x4.identity, a, 7);
                Graphics.DrawMesh(mesh, Matrix4x4.identity, b, 6);
                Frame();
                Assert.Equal(new[] { b }, device.MeshDraws.Select(d => d.Material).ToArray());

                // Queued in the next frame: none (the queue ends with the frame).
                device.MeshDraws.Clear();
                Frame();
                Assert.Empty(device.MeshDraws);
            }
            finally
            {
                foreach (var o in owned) Object.DestroyImmediate(o);
                GraphicsDevice.Install(previous);
            }
        }

        /// Graphics.DrawMeshNow draws at once with the pass Material.SetPass set last, measured in
        /// the original (tools/UnityProbe, drawmeshnow): the matrix places the mesh in the world,
        /// seen by the rendering camera's view (GL.modelview plays no part) through GL's
        /// projection; the overloads without a sub-mesh index draw every sub-mesh, and outside a
        /// camera's rendering nothing is drawn. Project Expedition's prospecting scan draws so
        /// from NavPathDrawer.OnPostRender (Workshop 3803418607).
        [Fact]
        public void DrawMeshNowDrawsWithThePassSetInTheCameraView()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            FrameRenderer.Install();
            var device = new RecordingDevice();
            var previous = GraphicsDevice.Current;
            GraphicsDevice.Install(device);
            Camera.CameraCallback post = null;
            try
            {
                var camera = new GameObject("camera", typeof(Camera)).GetComponent<Camera>();
                camera.orthographic = true;
                camera.orthographicSize = 8f;
                camera.transform.position = new Vector3(8f, 8f, -10f);
                camera.targetTexture = new RenderTexture(16, 16, 24);
                var mesh = new Mesh { vertices = [Vector3.zero, Vector3.up, Vector3.right], triangles = [0, 1, 2] };
                var lines = new Material(Shader.Find("Lines/Colored Blended"));
                var other = new Material(Shader.Find("Hidden/Internal-GUITextureClip"));
                var up = Matrix4x4.Translate(new Vector3(0f, 8f, 0f));
                var projection = Matrix4x4.Ortho(0f, 16f, 0f, 16f, -100f, 100f);
                Matrix4x4 view = default;
                post = c =>
                {
                    if (c != camera) return;
                    view = c.worldToCameraMatrix;
                    GL.PushMatrix();
                    GL.LoadProjectionMatrix(projection);
                    GL.modelview = Matrix4x4.Translate(new Vector3(0f, 0f, -10f));
                    Assert.True(other.SetPass(0));
                    Assert.True(lines.SetPass(0));
                    Graphics.DrawMeshNow(mesh, up);
                    Graphics.DrawMeshNow(mesh, up, 0);
                    Graphics.DrawMeshNow(mesh, new Vector3(0f, 8f, 0f), Quaternion.identity);
                    Graphics.DrawMeshNow(mesh, new Vector3(0f, 8f, 0f), Quaternion.identity, 0);
                    GL.PopMatrix();
                };
                Camera.onPostRender += post;
                Frame();

                Assert.Equal(4, device.MeshNowDraws.Count);
                Assert.Equal(new[] { -1, 0, -1, 0 }, device.MeshNowDraws.Select(d => d.SubMesh).ToArray());
                foreach (var d in device.MeshNowDraws)
                {
                    Assert.Same(lines, d.Material);
                    Assert.Same(mesh.Data, d.Mesh);
                    Assert.Equal(up, d.ObjectToWorld);
                    Assert.Equal(view, d.View);
                    Assert.Equal(projection, d.Projection);
                }

                device.MeshNowDraws.Clear();
                lines.SetPass(0);
                Graphics.DrawMeshNow(mesh, Matrix4x4.identity);
                Assert.Empty(device.MeshNowDraws);
                Assert.Throws<System.ArgumentNullException>(() => Graphics.DrawMeshNow(null, Matrix4x4.identity));
            }
            finally
            {
                if (post != null) Camera.onPostRender -= post;
                GraphicsDevice.Install(previous);
            }
        }

        /// Graphics.SetRenderTarget makes the texture (or null, the screen) RenderTexture.active,
        /// and GL.sRGBWrite starts false (gamma color space) and keeps what is set, as measured
        /// in the original (tools/UnityProbe, drawmeshnow). Project Expedition's deposit coverage
        /// uses both from OnRenderImage.
        [Fact]
        public void SetRenderTargetMakesTheTextureActive()
        {
            TmpTestSupport.LoadGameData(); // a render texture's color space is the project's
            var texture = new RenderTexture(16, 16, 24);
            Graphics.SetRenderTarget(texture);
            Assert.Same(texture, RenderTexture.active);
            Graphics.SetRenderTarget(null);
            Assert.Null(RenderTexture.active);

            Assert.False(GL.sRGBWrite);
            GL.sRGBWrite = true;
            Assert.True(GL.sRGBWrite);
            GL.sRGBWrite = false;
        }

        /// Transparent DrawMesh draws at the same distance go by their materials' instance IDs,
        /// ascending, whatever order they were submitted in (UnityProbe draworder): the material
        /// made last draws first, under the other. A nearer draw still goes last.
        [Fact]
        public void TransparentDrawsAtTheSameDistanceGoByMaterial()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            FrameRenderer.Install();
            var device = new RecordingDevice();
            var previous = GraphicsDevice.Current;
            GraphicsDevice.Install(device);
            try
            {
                var camera = new GameObject("camera", typeof(Camera)).GetComponent<Camera>();
                camera.orthographic = true;
                camera.transform.position = new Vector3(0f, 0f, -100f);
                var mesh = new Mesh { vertices = [Vector3.zero, Vector3.up, Vector3.right], triangles = [0, 1, 2] };
                var shader = Shader.Find("Hidden/Internal-GUITextureClip");
                var first = new Material(shader) { name = "first", renderQueue = 3500 };
                var second = new Material(shader) { name = "second", renderQueue = 3500 };
                string Drawn() => string.Join(",", device.MeshDraws.Select(d => d.Material.name));

                foreach (var (a, b) in new[] { (first, second), (second, first) })
                {
                    device.MeshDraws.Clear();
                    Graphics.DrawMesh(mesh, Matrix4x4.Translate(new Vector3(0f, 0f, -23.5f)), a, 0);
                    Graphics.DrawMesh(mesh, Matrix4x4.Translate(new Vector3(0f, 0f, -23.5f)), b, 0);
                    Frame();
                    Assert.Equal("second,first", Drawn());
                }
                // Within a float step at the camera's distance: still a tie.
                device.MeshDraws.Clear();
                Graphics.DrawMesh(mesh, Matrix4x4.Translate(new Vector3(0f, 0f, -23.5f + 9.174312e-05f)), first, 0);
                Graphics.DrawMesh(mesh, Matrix4x4.Translate(new Vector3(0f, 0f, -23.5f + 8.928571e-05f)), second, 0);
                Frame();
                Assert.Equal("second,first", Drawn());
                // Nearer draws last.
                device.MeshDraws.Clear();
                Graphics.DrawMesh(mesh, Matrix4x4.Translate(new Vector3(0f, 0f, -23.6f)), first, 0);
                Graphics.DrawMesh(mesh, Matrix4x4.Translate(new Vector3(0f, 0f, -23.5f)), second, 0);
                Frame();
                Assert.Equal("second,first", Drawn());
                device.MeshDraws.Clear();
                Graphics.DrawMesh(mesh, Matrix4x4.Translate(new Vector3(0f, 0f, -23.5f)), first, 0);
                Graphics.DrawMesh(mesh, Matrix4x4.Translate(new Vector3(0f, 0f, -23.6f)), second, 0);
                Frame();
                Assert.Equal("first,second", Drawn());
            }
            finally
            {
                GraphicsDevice.Install(previous);
            }
        }
    }
}
