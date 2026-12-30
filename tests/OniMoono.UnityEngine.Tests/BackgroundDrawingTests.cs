using System;
using System.Collections;
using OniMoono.Engine;
using OniMoono.Engine.Assets;
using OniMoono.Engine.Rendering;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// "Draw less in the background" (BackgroundDrawing): which frames are drawn and presented.
    public class BackgroundDrawingTests : EngineTest, IDisposable
    {
        sealed class ScreenReader : MonoBehaviour
        {
            public bool Read;
            public int Frames;
            IEnumerator Start()
            {
                while (true)
                {
                    yield return new WaitForEndOfFrame();
                    Frames++;
                    if (Read) new Texture2D(4, 4).ReadPixels(new Rect(0, 0, 4, 4), 0, 0);
                }
            }
        }

        readonly RenderDevice previous = GraphicsDevice.Current;
        readonly Func<bool> playing = BackgroundDrawing.Playing;
        readonly bool focus = PlayerLoop.HasFocus;
        readonly RecordingDevice device = new();
        readonly Material material;
        readonly Mesh mesh;
        readonly Camera camera;

        public BackgroundDrawingTests()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            FrameRenderer.Install();
            GraphicsDevice.Install(device);
            BackgroundDrawing.Playing = () => true;
            BackgroundDrawing.Enabled = true;
            PlayerLoop.HasFocus = true;
            camera = new GameObject("camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.position = new Vector3(0, 0, -10);
            material = new Material(Shader.Find("Hidden/Internal-GUITextureClip"));
            mesh = new Mesh { vertices = [Vector3.zero, Vector3.up, Vector3.right], triangles = [0, 1, 2] };
            // Meshes another test left queued.
            Frame();
        }

        void IDisposable.Dispose()
        {
            // A camera left behind would draw in every later test's frames.
            foreach (var reader in UnityEngine.Object.FindObjectsOfType<ScreenReader>()) UnityEngine.Object.DestroyImmediate(reader.gameObject);
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
            UnityEngine.Object.DestroyImmediate(mesh);
            UnityEngine.Object.DestroyImmediate(material);
            BackgroundDrawing.Enabled = false;
            BackgroundDrawing.Playing = playing;
            PlayerLoop.HasFocus = focus;
            GraphicsDevice.Install(previous);
        }

        /// A frame with one mesh: how many were drawn, and whether it was presented.
        (int Draws, int Presents) Drawn()
        {
            int draws = device.MeshDraws.Count, presents = device.Presents;
            Graphics.DrawMesh(mesh, Matrix4x4.identity, material, 0, camera);
            Frame();
            return (device.MeshDraws.Count - draws, device.Presents - presents);
        }

        [Fact]
        public void AFrameInTheBackgroundIsNotDrawnAndTheFirstWithTheFocusBackIs()
        {
            Assert.Equal((1, 1), Drawn());
            PlayerLoop.HasFocus = false;
            Assert.Equal((0, 0), Drawn());
            Assert.Equal((0, 0), Drawn());
            PlayerLoop.HasFocus = true;
            // Its own mesh alone: those of the frames not drawn went with them.
            Assert.Equal((1, 1), Drawn());
        }

        [Fact]
        public void EveryFrameIsDrawnWhenOffOrLoading()
        {
            Drawn();
            PlayerLoop.HasFocus = false;
            BackgroundDrawing.Playing = () => false;
            Assert.Equal((1, 1), Drawn());
            BackgroundDrawing.Playing = () => true;
            BackgroundDrawing.Enabled = false;
            Assert.Equal((1, 1), Drawn());
        }

        [Fact]
        public void ReadingTheScreenAtTheEndOfTheFrameDrawsIt()
        {
            // The Timelapser's: the screen as it is, held while it moves the camera.
            var reader = new GameObject("reader").AddComponent<ScreenReader>();
            Drawn();
            PlayerLoop.HasFocus = false;
            int frames = reader.Frames;
            Assert.Equal((0, 0), Drawn());
            Assert.Equal(frames + 1, reader.Frames);
            reader.Read = true;
            Assert.Equal((1, 1), Drawn());
            reader.Read = false;
            Assert.Equal((0, 0), Drawn());
        }

        [Fact]
        public void ACameraAScriptRendersStillDraws()
        {
            Drawn();
            PlayerLoop.HasFocus = false;
            Assert.Equal((0, 0), Drawn());
            int draws = device.MeshDraws.Count;
            camera.targetTexture = new RenderTexture(4, 4, 0);
            Graphics.DrawMesh(mesh, Matrix4x4.identity, material, 0, camera);
            camera.Render();
            Assert.Equal(draws + 1, device.MeshDraws.Count);
        }

        [Fact]
        public void OneFrameASecondIsDrawn()
        {
            long at = 0, frame = System.Diagnostics.Stopwatch.Frequency / 60;
            int drawn = 0;
            for (int i = 1; i <= 600; i++)
                if (BackgroundDrawing.Draws(true, i * frame, ref at)) drawn++;
            Assert.InRange(drawn, 9, 10);
        }

        [Fact]
        public void AFrameNotDrawnIsHeldToTheRefreshRate()
        {
            Drawn();
            PlayerLoop.HasFocus = false;
            Drawn();
            Assert.True(FramePacing.HandoverPeriodTicks > 0);
            PlayerLoop.HasFocus = true;
            Drawn();
            Assert.Equal(0, FramePacing.HandoverPeriodTicks);
        }
    }
}
