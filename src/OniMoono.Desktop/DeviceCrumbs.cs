using OniMoono.Engine;

namespace OniMoono.Desktop
{
    /// The device thread's operations as the breadcrumbs name them (Breadcrumbs.Device;
    /// ARCHITECTURE §7, "Breadcrumbs"): the device worker's own steps (GlWorker) and each
    /// renderer's calls into the driver that can stall or fault there. One store and an increment
    /// each; the names are made once, here.
    internal static class DeviceCrumbs
    {
        public static readonly int Batch = Breadcrumbs.Name("device: a frame's commands"), Idle = Breadcrumbs.Name("device: idle work"),
            Waiting = Breadcrumbs.Name("device: waiting for work");

        public static readonly int MetalCommandBuffer = Breadcrumbs.Name("Metal: commandBuffer"), MetalRenderEncoder = Breadcrumbs.Name("Metal: renderCommandEncoder"),
            MetalBlitEncoder = Breadcrumbs.Name("Metal: blitCommandEncoder"),
            MetalCommit = Breadcrumbs.Name("Metal: commit"), MetalUploadsCommit = Breadcrumbs.Name("Metal: commit (uploads)"),
            MetalWait = Breadcrumbs.Name("Metal: waitUntilCompleted"), MetalNextDrawable = Breadcrumbs.Name("Metal: nextDrawable"),
            MetalPresent = Breadcrumbs.Name("Metal: presentDrawable"), MetalReadback = Breadcrumbs.Name("Metal: readback");

        public static readonly int VulkanSubmit = Breadcrumbs.Name("Vulkan: vkQueueSubmit2"), VulkanWaitFences = Breadcrumbs.Name("Vulkan: vkWaitForFences (a frame slot)");

        public static readonly int D3d11Present = Breadcrumbs.Name("Direct3D 11: Present");

        public static readonly int GlSwap = Breadcrumbs.Name("OpenGL: SwapBuffers");
    }
}
