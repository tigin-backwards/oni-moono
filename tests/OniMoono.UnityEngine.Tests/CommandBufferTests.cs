using OniMoono.Engine;
using OniMoono.Engine.Assets;
using OniMoono.Engine.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using Xunit;

namespace OniMoono.Tests
{
    public class CommandBufferTests : EngineTest
    {
        [Fact]
        public void MaterialListsItsTextureProperties()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            // Shader.Find reads the shader name registry, whatever test ran before.
            ProjectSettings.Load();
            var material = new Material(Shader.Find("Hidden/Internal-GUITextureClip"));
            Assert.Contains("_MainTex", material.GetTexturePropertyNames());
            Assert.Contains(Shader.PropertyToID("_MainTex"), material.GetTexturePropertyNameIDs());
        }

        [Fact]
        public void DrawsAfterABlitKeepTheCameraMatrices()
        {
            // The game copies its render targets and then draws the liquid with the camera's
            // matrices from one command buffer (MRTLiquidInterception).
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            var device = new RecordingDevice();
            var previous = GraphicsDevice.Current;
            GraphicsDevice.Install(device);
            try
            {
                var view = Matrix4x4.TRS(new Vector3(0f, 0f, 100f), Quaternion.identity, new Vector3(1f, 1f, -1f));
                var projection = Matrix4x4.Ortho(-10f, 10f, -8f, 8f, 1f, 200f);
                device.SetCamera(new CameraConstants(view, projection, new Vector3(0f, 0f, -100f), 1f, 200f, true, new Vector2(1024f, 768f)));
                var source = new RenderTexture(16, 16, 0);
                var copy = new RenderTexture(16, 16, 0);
                var mesh = new Mesh { vertices = [Vector3.zero, Vector3.up, Vector3.right], triangles = [0, 1, 2] };
                var material = new Material(Shader.Find("Hidden/Internal-GUITextureClip"));
                var cb = new CommandBuffer();
                cb.Blit(source, copy);
                cb.DrawMesh(mesh, Matrix4x4.identity, material);
                CommandExecution.Run(cb, null);
                Assert.Equal(2, device.MeshDraws.Count);
                Assert.NotEqual(projection, device.MeshDraws[0].Projection); // the blit's own
                Assert.Equal(view, device.MeshDraws[1].View);
                Assert.Equal(projection, device.MeshDraws[1].Projection);
            }
            finally
            {
                GraphicsDevice.Install(previous);
            }
        }

        [Fact]
        public void SkyCaptureKeepsTargetCopiesAndOrbitalDrawsFromAWorldCommandBuffer()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            var device = new RecordingDevice();
            var previous = GraphicsDevice.Current;
            var drawSky = AsyncCamera.DrawSky;
            GraphicsDevice.Install(device);
            try
            {
                var target = new RenderTexture(16, 16, 0);
                var copy = new RenderTexture(16, 16, 0);
                var mesh = new Mesh { vertices = [Vector3.zero, Vector3.up, Vector3.right], triangles = [0, 1, 2] };
                var world = new Material(Shader.Find("Hidden/Internal-GUITextureClip"));
                var orbital = new Material(world);
                var renderer = new GameObject("world").AddComponent<MeshRenderer>();
                renderer.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                renderer.sharedMaterial = world;
                var buffer = new CommandBuffer();
                buffer.Blit(target, copy);
                buffer.DrawRenderer(renderer, world);
                buffer.DrawMesh(mesh, Matrix4x4.identity, world);
                buffer.DrawMesh(mesh, Matrix4x4.identity, orbital, 0, -1,
                    new MaterialPropertyBlock { ColonyOrbitalBackdrop = true });
                AsyncCamera.DrawSky = (_, _) =>
                {
                    CommandExecution.Run(buffer, null);
                    return true;
                };
                Assert.True(AsyncCamera.DrawIsolatedSky(target, 1));
                Assert.Equal(2, device.MeshDraws.Count);
                var blit = device.MeshDraws[0].Material;
                Assert.Same(orbital, device.MeshDraws[1].Material);

                device.MeshDraws.Clear();
                CommandExecution.Run(buffer, null);
                Assert.Collection(device.MeshDraws,
                    draw => Assert.Same(blit, draw.Material),
                    draw => Assert.Same(world, draw.Material),
                    draw => Assert.Same(world, draw.Material),
                    draw => Assert.Same(orbital, draw.Material));
            }
            finally
            {
                AsyncCamera.DrawSky = drawSky;
                GraphicsDevice.Install(previous);
            }
        }
    }
}
