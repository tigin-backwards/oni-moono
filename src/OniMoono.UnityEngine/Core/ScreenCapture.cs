using OniMoono.Engine;
using OniMoono.Engine.Rendering;

namespace UnityEngine
{
    public partial class ScreenCapture
    {
        /// Saves the frame being rendered as a PNG once rendering is complete, rendered at
        /// superSize times the screen resolution. A player without graphics captures nothing.
        public static void CaptureScreenshot(string filename, int superSize)
        {
            Threads.AssertMainThread("CaptureScreenshot");
            FrameRenderer.RequestCapture(filename, superSize);
        }

        public static void CaptureScreenshot(string filename) => CaptureScreenshot(filename, 1);

        /// The screen as it is now, opaque, in a new readable texture; whatever the active render
        /// texture (UnityProbe's apigaps "newer").
        public static Texture2D CaptureScreenshotAsTexture()
        {
            Threads.AssertMainThread("CaptureScreenshotAsTexture");
            var texture = new Texture2D(Screen.width, Screen.height, TextureFormat.RGBA32, false, true);
            FrameRenderer.ReadScreen((Texture2DNative)texture.NativeOrThrow);
            texture.Apply(false);
            return texture;
        }
    }
}
