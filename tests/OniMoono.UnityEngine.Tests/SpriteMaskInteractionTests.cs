using OniMoono.Desktop.Gl;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// SpriteRenderer.maskInteraction tests the stencil in place of the material's own test
    /// (measured: tools/UnityProbe PROBE_SCENARIO=apigaps, part spritemask).
    public class SpriteMaskInteractionTests : EngineTest
    {
        // Unity's CompareFunction, reference against the stencil's value.
        static bool Passes(in ResolvedState s, int stencil) => s.FComp switch
        {
            4 => s.StencilRef <= (stencil & s.ReadMask),
            5 => s.StencilRef > (stencil & s.ReadMask),
            _ => throw new System.ArgumentOutOfRangeException(nameof(s)),
        };

        [Theory]
        [InlineData(1, 0, false)]
        [InlineData(1, 1, true)]
        [InlineData(1, 3, true)]
        [InlineData(2, 0, true)]
        [InlineData(2, 1, false)]
        [InlineData(2, 3, false)]
        public void InsideIsAnyMarkedStencilAndOutsideNone(int interaction, int stencil, bool drawn)
        {
            // The vistas' outline material: drawn where the stencil equals 3.
            var state = new ResolvedState { StencilRef = 3, ReadMask = 255, WriteMask = 255, FComp = 3, BComp = 3, Src = 5, Dst = 10 };
            var masked = state.Masked(interaction);
            Assert.Equal(drawn, Passes(masked, stencil));
            Assert.Equal(masked.FComp, masked.BComp);
            Assert.Equal((state.Src, state.Dst, state.WriteMask), (masked.Src, masked.Dst, masked.WriteMask));
        }

        [Fact]
        public void TheSettingIsKeptAndCloned()
        {
            var go = new GameObject("sprite");
            var renderer = go.AddComponent<SpriteRenderer>();
            Assert.Equal(SpriteMaskInteraction.None, renderer.maskInteraction);
            renderer.maskInteraction = SpriteMaskInteraction.VisibleOutsideMask;
            var clone = Object.Instantiate(go);
            Assert.Equal(SpriteMaskInteraction.VisibleOutsideMask, clone.GetComponent<SpriteRenderer>().maskInteraction);
            Object.DestroyImmediate(clone);
            Object.DestroyImmediate(go);
        }
    }
}
