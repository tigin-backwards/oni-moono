namespace OniMoono.Desktop.Vulkan
{
    /// Vulkan, declared by us: Vk.Generated.cs has the functions, structs and enum values we use
    /// (tools/VkBindGen), this file what the registry has no declaration for.
    internal static unsafe partial class Vk
    {
        /// Vulkan's 32-bit boolean: 0 is false, anything else true; ours are 0 and 1.
        public readonly record struct VkBool32(uint Value)
        {
            public static implicit operator VkBool32(bool value) => new(value ? 1u : 0u);
            public static implicit operator bool(VkBool32 value) => value.Value != 0;
        }
    }
}
