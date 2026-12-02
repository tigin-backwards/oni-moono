using UnityEngine;
using UnityEngine.UI;
using Xunit;

namespace OniMoono.Tests.UGui
{
    // A canvas set to Screen Space - Camera with no camera reads as Screen Space - Overlay, as
    // measured in the original on Unity Explorer's (UniverseLib sets RenderMode 1 and assigns no
    // camera): its GraphicRaycaster then sorts by its sorting order, above the game's overlays.
    public class CameraLessCanvasTests : UGuiTest
    {
        [Fact]
        public void ReadsAsOverlayUntilItHasACamera()
        {
            var canvas = NewCanvas();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.sortingOrder = 29999;
            var raycaster = canvas.gameObject.AddComponent<GraphicRaycaster>();
            Assert.Equal(RenderMode.ScreenSpaceOverlay, canvas.renderMode);
            Assert.Equal(29999, raycaster.sortOrderPriority);

            var camera = new GameObject("Camera").AddComponent<Camera>();
            canvas.worldCamera = camera;
            Assert.Equal(RenderMode.ScreenSpaceCamera, canvas.renderMode);
            Assert.Equal(int.MinValue, raycaster.sortOrderPriority);

            Object.DestroyImmediate(camera.gameObject);
            Assert.Equal(RenderMode.ScreenSpaceOverlay, canvas.renderMode);
        }
    }
}
