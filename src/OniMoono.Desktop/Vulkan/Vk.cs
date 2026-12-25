namespace OniMoono.Desktop.Vulkan
{
    /// Vulkan, declared by us: Vk.Generated.cs has the functions, structs and enum values we use
    /// (tools/VkBindGen), this file what the registry has no declaration for.
    [OniMoono.Desktop.D3d11.NotNative("the check compiles against the Windows SDK, which has no Vulkan; scripts/c-header-check.sh checks each against vulkan.h")]
    internal static unsafe partial class Vk
    {
        /// A color as the clears take it.
        public static VkClearColorValue Rgba(float r, float g, float b, float a)
        {
            VkClearColorValue c = default;
            (c.Float32[0], c.Float32[1], c.Float32[2], c.Float32[3]) = (r, g, b, a);
            return c;
        }

        // Sizes of ours are signed: never negative here.
        public partial struct VkExtent2D
        {
            public VkExtent2D(int width, int height) => (Width, Height) = ((uint)width, (uint)height);
        }

        public partial struct VkExtent3D
        {
            public VkExtent3D(int width, int height, int depth) => (Width, Height, Depth) = ((uint)width, (uint)height, (uint)depth);
        }

        public partial struct VkOffset3D
        {
            public VkOffset3D(int x, int y, int z) => (X, Y, Z) = (x, y, z);
        }

        public partial struct VkOffset2D
        {
            public VkOffset2D(int x, int y) => (X, Y) = (x, y);
        }

        public partial struct VkRect2D
        {
            public VkRect2D(int width, int height) => Extent = new VkExtent2D(width, height);
        }

        /// Vulkan's 32-bit boolean: 0 is false, anything else true; ours are 0 and 1.
        public readonly record struct VkBool32(uint Value)
        {
            public static implicit operator VkBool32(bool value) => new(value ? 1u : 0u);
            public static implicit operator bool(VkBool32 value) => value.Value != 0;
        }
    }
}
