using UnityEngine;
using Xunit;
using OniMoono.Engine.Rendering;

namespace OniMoono.Tests
{
    // A camera's pixel size is its target's: a target texture, the buffers given to
    // SetTargetBuffers (the game's world MRT camera), else the screen.
    public class CameraTargetTests : EngineTest
    {
        public sealed class PhotoEffect : MonoBehaviour
        {
            public RenderTexture Input, Output;
            public Camera Nested;

            void OnRenderImage(RenderTexture source, RenderTexture destination)
            {
                (Input, Output) = (source, destination);
                if (Nested) Nested.Render();
            }
        }

        [Fact]
        public void UncolouredPhotoCamerasKeepTheirInputAcrossBothPassesAndTheirOutputSeparate()
        {
            OniMoono.Engine.Assets.AssetSystem.Initialize(GameInstall.DataDir);
            OniMoono.Engine.Assets.ProjectSettings.Load();
            FrameRenderer.Install();
            var previous = GraphicsDevice.Current;
            var scene = AsyncCamera.RenderedScene;
            var photo = RenderTexture.GetTemporary(64, 36, 24);
            var separate = new RenderTexture(64, 36, 24);
            try
            {
                var device = new RecordingDevice();
                GraphicsDevice.Install(device);
                AsyncCamera.Observe(default);
                var first = new GameObject("photo base").AddComponent<Camera>();
                var last = new GameObject("photo overlay").AddComponent<Camera>();
                var nested = new GameObject("independent camera").AddComponent<Camera>();
                first.targetTexture = last.targetTexture = photo;
                first.clearFlags = CameraClearFlags.SolidColor;
                last.clearFlags = CameraClearFlags.Nothing;
                nested.targetTexture = separate;
                var a = first.gameObject.AddComponent<PhotoEffect>();
                var b = first.gameObject.AddComponent<PhotoEffect>();
                var c = last.gameObject.AddComponent<PhotoEffect>();
                var d = last.gameObject.AddComponent<PhotoEffect>();
                var unrelated = nested.gameObject.AddComponent<PhotoEffect>();
                a.Nested = nested;

                using (FrameRenderer.BeginColonyCapture())
                {
                    first.Render();
                    var thumbnail = RenderTexture.GetTemporary(64, 36, 24);
                    Assert.NotSame(a.Input, thumbnail);
                    RenderTexture.ReleaseTemporary(thumbnail);
                    last.Render();
                }
                Assert.NotSame(photo, a.Input);
                Assert.Same(a.Output, b.Input);
                Assert.Same(photo, b.Output);
                Assert.Same(a.Input, c.Input);
                Assert.Same(c.Output, d.Input);
                Assert.Same(photo, d.Output);
                Assert.NotSame(separate, unrelated.Input);
                Assert.NotSame(a.Input, unrelated.Input);
                Assert.Same(separate, unrelated.Output);
                Assert.True(((RenderTextureNative)photo.NativeOrThrow).TemporaryInUse);
                Assert.False(((RenderTextureNative)a.Input.NativeOrThrow).TemporaryInUse);
                Assert.Empty(device.MeshDraws);

                // A single effect still reads a separate input, with no full-screen copy.
                d.enabled = false;
                using (FrameRenderer.BeginColonyCapture())
                {
                    first.Render();
                    last.Render();
                }
                Assert.NotSame(photo, c.Input);
                Assert.Same(a.Input, c.Input);
                Assert.Same(photo, c.Output);
                Assert.Empty(device.MeshDraws);
                Assert.False(((RenderTextureNative)c.Input.NativeOrThrow).TemporaryInUse);
                Assert.True(((RenderTextureNative)photo.NativeOrThrow).TemporaryInUse);

                d.enabled = true;
                last.Render();
                Assert.NotSame(photo, c.Input);
                Assert.Same(photo, d.Output);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(photo);
                Object.DestroyImmediate(separate);
                AsyncCamera.Observe(scene);
                GraphicsDevice.Install(previous);
            }
        }

        [Fact]
        public void ReferenceGeometrySharesDepthWithinOnePhotographAndEffectsOnlySeeItsColour()
        {
            OniMoono.Engine.Assets.AssetSystem.Initialize(GameInstall.DataDir);
            OniMoono.Engine.Assets.ProjectSettings.Load();
            FrameRenderer.Install();
            var previous = GraphicsDevice.Current;
            var scene = AsyncCamera.RenderedScene;
            var output = AsyncCamera.ColourReference(64, 36);
            var colour = (RenderTextureNative)output.NativeOrThrow;
            var device = new RecordingDevice();
            RenderTextureNative boundDepth = null;
            device.OnBind = target =>
            {
                if (target.Colors is { Length: 1 } colors && colors[0] == colour)
                    boundDepth = target.Depth;
            };
            try
            {
                GraphicsDevice.Install(device);
                var camera = new GameObject("reference camera").AddComponent<Camera>();
                camera.targetTexture = output;
                camera.clearFlags = CameraClearFlags.Nothing;
                AsyncCamera.Observe(scene with { Overlay = 1 });
                Assert.Equal(0, output.depth);
                RenderTextureNative geometry;
                using (FrameRenderer.BeginColonyCapture(output))
                {
                    camera.Render();
                    geometry = boundDepth;
                    Assert.NotNull(geometry);
                    Assert.Equal(24, geometry.DepthBits);
                    Assert.True(geometry.TemporaryInUse);
                    camera.Render();
                    Assert.Same(geometry, boundDepth);
                    Assert.Single(device.DepthClears, clear => clear.Target == colour);
                    camera.gameObject.AddComponent<PhotoEffect>();
                    camera.Render();
                    Assert.Same(colour, boundDepth);
                }
                Assert.False(geometry.TemporaryInUse);
                AsyncCamera.Observe(scene with { Overlay = 0 });
                using (FrameRenderer.BeginColonyCapture(output))
                {
                    camera.Render();
                    Assert.Same(colour, boundDepth);
                }
            }
            finally
            {
                Object.DestroyImmediate(output);
                AsyncCamera.Observe(scene);
                GraphicsDevice.Install(previous);
            }
        }

        [Fact]
        public void TargetBuffersSizeTheCamera()
        {
            OniMoono.Engine.Assets.AssetSystem.Initialize(GameInstall.DataDir);
            OniMoono.Engine.Assets.ProjectSettings.Load();
            var camera = new GameObject("Camera").AddComponent<Camera>();
            var color = new RenderTexture(96, 40, 24, RenderTextureFormat.ARGB32);
            var other = new RenderTexture(96, 40, 0, RenderTextureFormat.ARGB32);
            camera.SetTargetBuffers(new[] { color.colorBuffer, other.colorBuffer }, color.depthBuffer);
            Assert.Equal(96, camera.pixelWidth);
            Assert.Equal(40, camera.pixelHeight);
            Assert.Equal(96f / 40f, camera.aspect, 4);

            camera.targetTexture = new RenderTexture(30, 20, 0);
            Assert.Equal(30, camera.pixelWidth);
        }

        [Fact]
        public void ADestroyedRenderTextureReleasesItsDeviceResource()
        {
            // The game's MRT proxy destroys its old targets (through RenderTextureDestroyer, two
            // frames later) when it recreates them on a resize.
            OniMoono.Engine.Assets.AssetSystem.Initialize(GameInstall.DataDir);
            OniMoono.Engine.Assets.ProjectSettings.Load();
            var device = new RecordingDevice();
            var previous = OniMoono.Engine.Rendering.GraphicsDevice.Current;
            OniMoono.Engine.Rendering.GraphicsDevice.Install(device);
            try
            {
                var rt = new RenderTexture(96, 40, 24, RenderTextureFormat.ARGB32);
                var gpu = new object();
                var native = (OniMoono.Engine.Rendering.RenderTextureNative)rt.Native;
                native.Gpu = gpu;
                OniMoono.Engine.Rendering.GraphicsDevice.Adopt(native, gpu);
                Object.Destroy(rt);
                Frame();
                Assert.Contains(gpu, device.Released);
            }
            finally
            {
                OniMoono.Engine.Rendering.GraphicsDevice.Install(previous);
            }
        }
    }
}
