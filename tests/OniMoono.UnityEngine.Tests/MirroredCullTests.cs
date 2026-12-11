using System.Collections.Generic;
using OniMoono.Desktop.Gl;
using OniMoono.Engine.Assets;
using OniMoono.Engine.Rendering;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// A MeshRenderer whose transform mirrors (one or three negative scale axes, through its
    /// parents) is drawn with its winding turned over, as Unity's player does; a SpriteRenderer,
    /// Graphics.DrawMesh and DrawMeshNow keep the winding whatever their matrix (tools/UnityProbe
    /// PROBE_SCENARIO=negscale, U60 766861). Cull Back then hides the dig marker, a Cull Back
    /// quad whose EasingAnimations scale dips below 0, while the scale is negative.
    public class MirroredCullTests : EngineTest
    {
        static Matrix4x4 Trs(Vector3 scale, float yaw = 0f) => Matrix4x4.TRS(new Vector3(3f, -2f, 5f), Quaternion.Euler(0f, yaw, 0f), scale);

        [Theory]
        [InlineData(1f, 1f, 1f, false)]
        [InlineData(-1f, 1f, 1f, true)]
        [InlineData(1f, -1f, 1f, true)]
        [InlineData(1f, 1f, -1f, true)]
        [InlineData(-1f, -1f, 1f, false)]
        [InlineData(-1f, 1f, -1f, false)]
        [InlineData(1f, -1f, -1f, false)]
        [InlineData(-1f, -1f, -1f, true)]
        [InlineData(-0.2f, -0.2f, -0.2f, true)]
        [InlineData(-1e-5f, -1e-5f, -1e-5f, true)]
        [InlineData(0f, 0f, 0f, false)]
        [InlineData(0f, -1f, 1f, false)]
        public void OddNegativeAxesMirror(float x, float y, float z, bool mirrors)
        {
            Assert.Equal(mirrors, DrawItem.Mirrors(Trs(new Vector3(x, y, z))));
            // A rotation never mirrors: the placer's Mask is turned 180 degrees about y.
            Assert.Equal(mirrors, DrawItem.Mirrors(Trs(new Vector3(x, y, z), 180f)));
        }

        /// Measured: parent (-1,1,1) over a child at 1, (-1,1,1) and (1,-1,1), parent 1 over
        /// (-1,-1,-1), and (-1,-1,-1) over (-1,-1,-1): the product's sign decides.
        [Fact]
        public void ParentAndChildScalesMultiply()
        {
            var parent = Trs(new Vector3(-1f, 1f, 1f));
            Assert.True(DrawItem.Mirrors(parent * Matrix4x4.identity));
            Assert.False(DrawItem.Mirrors(parent * Matrix4x4.Scale(new Vector3(-1f, 1f, 1f))));
            Assert.False(DrawItem.Mirrors(parent * Matrix4x4.Scale(new Vector3(1f, -1f, 1f))));
            Assert.True(DrawItem.Mirrors(Matrix4x4.identity * Matrix4x4.Scale(new Vector3(-1f, -1f, -1f))));
            Assert.False(DrawItem.Mirrors(Matrix4x4.Scale(new Vector3(-1f, -1f, -1f)) * Matrix4x4.Scale(new Vector3(-1f, -1f, -1f))));
        }

        [Fact]
        public void TranslationAndBottomRowPlayNoPart()
        {
            var m = Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));
            m.m03 = -100f;
            m.m13 = 1e6f;
            m.m30 = 5f;
            m.m33 = -1f;
            Assert.True(DrawItem.Mirrors(m));
        }

        static ResolvedState State(int cull) => new()
        {
            Cull = cull, ZTest = 4, Src = 5, Dst = 10, FComp = 3, FPass = 2, FFail = 1, FZFail = 0, BComp = 8, BPass = 0, BFail = 0, BZFail = 7,
        };

        [Fact]
        public void MirroredStatesSwapCulledFacesAndStencilOps()
        {
            var back = State(2).Mirrored();
            Assert.Equal(1, back.Cull);
            Assert.Equal((8, 0, 0, 7), (back.FComp, back.FPass, back.FFail, back.FZFail));
            Assert.Equal((3, 2, 1, 0), (back.BComp, back.BPass, back.BFail, back.BZFail));
            Assert.Equal(2, State(1).Mirrored().Cull);
            Assert.Equal(0, State(0).Mirrored().Cull);
            Assert.True(back.Mirrored().SameBits(State(2)));
        }

        [Fact]
        public void CullOffWithSharedStencilIsUnchanged()
        {
            var s = new ResolvedState { Cull = 0, FComp = 3, BComp = 3, FPass = 2, BPass = 2 };
            Assert.True(s.Mirrored().SameBits(s));
        }

        static Shader SpritesDefault()
        {
            AssetSystem.Initialize(GameInstall.DataDir);
            ProjectSettings.Load();
            var shader = Shader.Find("Sprites/Default");
            Assert.NotNull(shader);
            return shader;
        }

        static List<DrawItem> Draws(Renderer r)
        {
            var draws = new List<DrawItem>();
            RendererDraws.Collect(r.RendererData, null, draws);
            Assert.NotEmpty(draws);
            return draws;
        }

        /// A MeshRenderer's draws carry its transform's mirroring, its parents' scales included;
        /// a SpriteRenderer's never do.
        [Fact]
        public void MeshRenderersCarryTheirTransformsMirroringAndSpritesDoNot()
        {
            var material = new Material(SpritesDefault());
            var mesh = new Mesh { vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f) }, triangles = new[] { 0, 1, 2 } };
            var parent = new GameObject("parent");
            var go = new GameObject("quad");
            go.transform.SetParent(parent.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            Assert.False(Draws(renderer)[0].Mirrored);
            go.transform.localScale = new Vector3(-0.2f, -0.2f, -0.2f);
            Assert.True(Draws(renderer)[0].Mirrored);
            parent.transform.localScale = new Vector3(1f, 1f, -1f);
            Assert.False(Draws(renderer)[0].Mirrored);

            var spriteGo = new GameObject("sprite");
            spriteGo.transform.localScale = new Vector3(-1f, 1f, 1f);
            var texture = new Texture2D(4, 4);
            var sprite = spriteGo.AddComponent<SpriteRenderer>();
            sprite.sprite = Sprite.Create(texture, new Rect(0f, 0f, 4f, 4f), new Vector2(0.5f, 0.5f), 4f);
            sprite.sharedMaterial = material;
            Assert.False(Draws(sprite)[0].Mirrored);
        }

        /// The flag a renderer's draw carries, from its transform; a cleared (pooled) item has none.
        [Fact]
        public void DrawItemsClearTheFlag()
        {
            var d = new DrawItem { Mirrored = true };
            d.Clear();
            Assert.False(d.Mirrored);
        }
    }
}
