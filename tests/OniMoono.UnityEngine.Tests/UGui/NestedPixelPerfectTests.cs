using UnityEngine;
using Xunit;

namespace OniMoono.Tests.UGui
{
    /// Canvas.pixelPerfect on nested canvases, as measured in the original player at the Mods
    /// screen with Mod Manager (ugui.md, "Nested canvases' pixelPerfect"): a canvas that does not
    /// override it reads the nearest canvas above it that does, else its root. The Mods screen's
    /// canvas overrides it with false, so every canvas Mod Manager adds below it reads false
    /// under a pixel-perfect root.
    public class NestedPixelPerfectTests : UGuiTest
    {
        static Canvas Nested(string name, Transform parent) =>
            NewRect(name, parent, 100, 100).gameObject.AddComponent<Canvas>();

        [Fact]
        public void ANestedCanvasReadsTheNearestOverrideAboveIt()
        {
            var root = NewCanvas();
            root.pixelPerfect = true;
            var screen = Nested("Screen", root.transform);
            screen.overridePixelPerfect = true;
            screen.pixelPerfect = false;
            var list = Nested("List", screen.transform);
            var row = Nested("Row", list.transform);
            Assert.False(list.pixelPerfect);
            Assert.False(row.pixelPerfect);
            // Its own value counts only while it overrides.
            row.pixelPerfect = true;
            Assert.False(row.pixelPerfect);
            Assert.False(row.overridePixelPerfect);
            row.overridePixelPerfect = true;
            Assert.True(row.pixelPerfect);
            row.overridePixelPerfect = false;
            // Without the screen's override, the root's.
            screen.overridePixelPerfect = false;
            Assert.True(screen.pixelPerfect);
            Assert.True(list.pixelPerfect);
            Assert.True(row.pixelPerfect);
            root.pixelPerfect = false;
            Assert.False(row.pixelPerfect);
        }

        [Fact]
        public void AValueSetWhileItWasARootIsKeptButNotRead()
        {
            // PLib sets a scroll pane's content canvas to false before parenting it: it reads its
            // pixel-perfect root's true once nested.
            var root = NewCanvas();
            root.pixelPerfect = true;
            var content = new GameObject("ScrollContent", typeof(RectTransform)).AddComponent<Canvas>();
            content.pixelPerfect = false;
            Assert.False(content.pixelPerfect);
            content.transform.SetParent(root.transform, false);
            Assert.True(content.pixelPerfect);
            content.overridePixelPerfect = true;
            Assert.False(content.pixelPerfect);
        }
    }
}
