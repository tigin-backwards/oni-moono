using OniMoono.Engine;
using OniMoono.Engine.Assets;
using OniMoono.Engine.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using Xunit;

namespace OniMoono.Tests
{
    /// Small members that Workshop mods use and the game does not; values as in the original
    /// (UnityProbe's apigaps "newer").
    public class ModMemberTests : EngineTest
    {
        [HarmonyTarget(typeof(TMPro.TMP_UpdateManager))]
        sealed class PatchOfTheTextManager;

        sealed class HarmonyTargetAttribute(System.Type type) : System.Attribute
        {
            public System.Type Type => type;
        }

        /// MultiCore Optimizer (3836529420) reads its patch classes' attributes as it loads: one
        /// names this type, and without it the mod's load failed and the game quit.
        [Fact]
        public void TheTextManagerCanBeNamedInAnAttribute()
            => Assert.Equal("TMP_UpdateManager", ((HarmonyTargetAttribute)typeof(PatchOfTheTextManager).GetCustomAttributes(typeof(HarmonyTargetAttribute), false)[0]).Type.Name);

        /// The same mod draws every animation with this overload.
        [Fact]
        public void DrawMeshWithAProbeVolumeDraws()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            FrameRenderer.Install();
            var camera = new GameObject("camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.position = new Vector3(0, 0, -10);
            var material = new Material(Shader.Find("Hidden/Internal-GUITextureClip"));
            var mesh = new Mesh { vertices = [Vector3.zero, Vector3.up, Vector3.right], triangles = [0, 1, 2] };
            var device = new RecordingDevice();
            var previous = GraphicsDevice.Current;
            try
            {
                GraphicsDevice.Install(device);
                Graphics.DrawMesh(mesh, Matrix4x4.identity, material, 0, null, 0, null, ShadowCastingMode.Off, false, null, LightProbeUsage.Off, null);
                Frame();
                Assert.Single(device.MeshDraws, draw => draw.Material == material);
            }
            finally
            {
                GraphicsDevice.Install(previous);
            }
        }

        [Fact]
        public void AScreenshotIsTheOpaqueScreenWhateverTheActiveTexture()
        {
            var device = new RecordingDevice();
            var previous = GraphicsDevice.Current;
            try
            {
                GraphicsDevice.Install(device);
                RenderTextureNative read = null;
                RectInt area = default;
                device.OnReadPixels = (source, rect, destination, _, _) =>
                {
                    (read, area) = (source, rect);
                    destination.Memory.Span.Fill(7);
                };
                RenderTexture.active = new RenderTexture(4, 4, 0);
                var shot = ScreenCapture.CaptureScreenshotAsTexture();
                Assert.Null(read);
                Assert.Equal(new RectInt(0, 0, Screen.width, Screen.height), area);
                Assert.Equal((Screen.width, Screen.height, TextureFormat.RGBA32, 1, true, false), (shot.width, shot.height, shot.format, shot.mipmapCount, shot.isReadable, shot.isDataSRGB));
                Assert.Equal(new Color32(7, 7, 7, 255), shot.GetPixels32()[^1]);
            }
            finally
            {
                RenderTexture.active = null;
                GraphicsDevice.Install(previous);
            }
        }

        [Fact]
        public void SettingsAreKept()
        {
            var sprite = new GameObject("sprite").AddComponent<SpriteRenderer>();
            Assert.Equal(SpriteTileMode.Continuous, sprite.tileMode);
            sprite.tileMode = SpriteTileMode.Adaptive;
            Assert.Equal(SpriteTileMode.Adaptive, Object.Instantiate(sprite).tileMode);

            var particles = new GameObject("particles").AddComponent<ParticleSystem>();
            var main = particles.main;
            Assert.False(main.useUnscaledTime);
            main.useUnscaledTime = true;
            Assert.True(particles.main.useUnscaledTime);

            var root = new GameObject("root").AddComponent<Canvas>();
            var child = new GameObject("child").AddComponent<Canvas>();
            child.transform.SetParent(root.transform, false);
            child.targetDisplay = 1;
            Assert.Equal((0, 0), (root.targetDisplay, child.targetDisplay));
            root.targetDisplay = 1;
            Assert.Equal((1, 1), (root.targetDisplay, child.targetDisplay));

            try
            {
                Assert.True(Physics.autoSimulation);
                Physics.simulationMode = SimulationMode.Script;
                Physics2D.simulationMode = SimulationMode2D.Script;
                Assert.Equal((SimulationMode.Script, false, SimulationMode2D.Script), (Physics.simulationMode, Physics.autoSimulation, Physics2D.simulationMode));
            }
            finally
            {
                Physics.simulationMode = SimulationMode.FixedUpdate;
                Physics2D.simulationMode = SimulationMode2D.FixedUpdate;
            }
        }
    }
}
