// Written by tools/VkBindGen/generate.py from used.txt and vk.xml of Vulkan-Headers 2fa203425eb4.
// Change those and run it; scripts/c-header-check.sh compares this with the C headers.
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace OniMoono.Desktop.Vulkan
{
    internal static unsafe partial class Vk
    {
        [Flags]
        public enum VkAccessFlags2 : ulong
        {
            IndexReadBit = 0x2,
            VertexAttributeReadBit = 0x4,
            ShaderWriteBit = 0x40,
            ColorAttachmentReadBit = 0x80,
            ColorAttachmentWriteBit = 0x100,
            DepthStencilAttachmentReadBit = 0x200,
            DepthStencilAttachmentWriteBit = 0x400,
            TransferReadBit = 0x800,
            TransferWriteBit = 0x1000,
            HostWriteBit = 0x4000,
            MemoryWriteBit = 0x10000,
            ShaderSampledReadBit = 0x100000000,
        }

        public enum VkAttachmentLoadOp : int
        {
            Load = 0,
            Clear = 1,
        }

        public enum VkAttachmentStoreOp : int
        {
            Store = 0,
        }

        public enum VkBlendFactor : int
        {
            Zero = 0,
            One = 1,
            SrcColor = 2,
            OneMinusSrcColor = 3,
            DstColor = 4,
            OneMinusDstColor = 5,
            SrcAlpha = 6,
            OneMinusSrcAlpha = 7,
            DstAlpha = 8,
            OneMinusDstAlpha = 9,
            SrcAlphaSaturate = 14,
        }

        public enum VkBlendOp : int
        {
            Add = 0,
            Subtract = 1,
            ReverseSubtract = 2,
            Min = 3,
            Max = 4,
        }

        [Flags]
        public enum VkBufferUsageFlags : uint
        {
            TransferSrcBit = 0x1,
            TransferDstBit = 0x2,
            UniformBufferBit = 0x10,
            StorageBufferBit = 0x20,
            IndexBufferBit = 0x40,
            VertexBufferBit = 0x80,
        }

        [Flags]
        public enum VkColorComponentFlags : uint
        {
            RBit = 0x1,
            GBit = 0x2,
            BBit = 0x4,
            ABit = 0x8,
        }

        public enum VkColorSpaceKHR : int
        {
            SrgbNonlinearKHR = 0,
        }

        public enum VkCommandBufferLevel : int
        {
            Primary = 0,
        }

        [Flags]
        public enum VkCommandBufferUsageFlags : uint
        {
            OneTimeSubmitBit = 0x1,
        }

        [Flags]
        public enum VkCommandPoolCreateFlags : uint
        {
            TransientBit = 0x1,
            ResetCommandBufferBit = 0x2,
        }

        public enum VkCompareOp : int
        {
            Never = 0,
            Less = 1,
            Equal = 2,
            LessOrEqual = 3,
            Greater = 4,
            NotEqual = 5,
            GreaterOrEqual = 6,
            Always = 7,
        }

        public enum VkComponentSwizzle : int
        {
            Identity = 0,
            Zero = 1,
            R = 3,
            G = 4,
            B = 5,
            A = 6,
        }

        [Flags]
        public enum VkCompositeAlphaFlagsKHR : uint
        {
            OpaqueBitKHR = 0x1,
        }

        [Flags]
        public enum VkCullModeFlags : uint
        {
            None = 0x0,
            FrontBit = 0x1,
            BackBit = 0x2,
        }

        [Flags]
        public enum VkDebugUtilsMessageSeverityFlagsEXT : uint
        {
            InfoBitEXT = 0x10,
            WarningBitEXT = 0x100,
            ErrorBitEXT = 0x1000,
        }

        [Flags]
        public enum VkDebugUtilsMessageTypeFlagsEXT : uint
        {
            GeneralBitEXT = 0x1,
            ValidationBitEXT = 0x2,
            PerformanceBitEXT = 0x4,
        }

        [Flags]
        public enum VkDescriptorPoolCreateFlags : uint
        {
            FreeDescriptorSetBit = 0x1,
        }

        [Flags]
        public enum VkDescriptorSetLayoutCreateFlags : uint
        {
            PushDescriptorBit = 0x1,
        }

        public enum VkDescriptorType : int
        {
            Sampler = 0,
            CombinedImageSampler = 1,
            SampledImage = 2,
            UniformBuffer = 6,
            StorageBuffer = 7,
            UniformBufferDynamic = 8,
        }

        public enum VkDescriptorUpdateTemplateType : int
        {
            PushDescriptors = 1,
        }

        public enum VkDeviceFaultAddressTypeEXT : int
        {
            ReadInvalidEXT = 1,
            InstructionPointerFaultEXT = 6,
        }

        public enum VkDynamicState : int
        {
            Viewport = 0,
            Scissor = 1,
        }

        [Flags]
        public enum VkExternalMemoryFeatureFlags : uint
        {
            DedicatedOnlyBit = 0x1,
            ImportableBit = 0x4,
        }

        [Flags]
        public enum VkExternalMemoryHandleTypeFlags : uint
        {
            OpaqueFdBit = 0x1,
            D3D11TextureBit = 0x8,
            D3D11TextureKmtBit = 0x10,
        }

        [Flags]
        public enum VkExternalSemaphoreHandleTypeFlags : uint
        {
            OpaqueFdBit = 0x1,
        }

        public enum VkFilter : int
        {
            Nearest = 0,
            Linear = 1,
        }

        public enum VkFormat : int
        {
            Undefined = 0,
            R4G4B4A4UnormPack16 = 2,
            R5G6B5UnormPack16 = 4,
            R5G5B5A1UnormPack16 = 6,
            R8Unorm = 9,
            R8G8Unorm = 16,
            R8G8B8A8Unorm = 37,
            B8G8R8A8Unorm = 44,
            B8G8R8A8Srgb = 50,
            A2B10G10R10UnormPack32 = 64,
            R16Unorm = 70,
            R16Sfloat = 76,
            R16G16Unorm = 77,
            R16G16Sfloat = 83,
            R16G16B16A16Unorm = 91,
            R16G16B16A16Sfloat = 97,
            R32Sfloat = 100,
            R32G32Sfloat = 103,
            R32G32B32Sfloat = 106,
            R32G32B32A32Uint = 107,
            R32G32B32A32Sint = 108,
            R32G32B32A32Sfloat = 109,
            B10G11R11UfloatPack32 = 122,
            D16Unorm = 124,
            D32Sfloat = 126,
            D24UnormS8Uint = 129,
            D32SfloatS8Uint = 130,
            Bc1RgbUnormBlock = 131,
            Bc3UnormBlock = 137,
            Bc4UnormBlock = 139,
            Bc5UnormBlock = 141,
            Bc6hUfloatBlock = 143,
            Bc7UnormBlock = 145,
        }

        [Flags]
        public enum VkFormatFeatureFlags : uint
        {
            SampledImageBit = 0x1,
            ColorAttachmentBit = 0x80,
            DepthStencilAttachmentBit = 0x200,
            BlitDstBit = 0x800,
            TransferDstBit = 0x8000,
        }

        public enum VkFrontFace : int
        {
            CounterClockwise = 0,
            Clockwise = 1,
        }

        [Flags]
        public enum VkImageAspectFlags : uint
        {
            ColorBit = 0x1,
            DepthBit = 0x2,
            StencilBit = 0x4,
        }

        [Flags]
        public enum VkImageCreateFlags : uint
        {
            CubeCompatibleBit = 0x10,
        }

        public enum VkImageLayout : int
        {
            Undefined = 0,
            General = 1,
            ColorAttachmentOptimal = 2,
            DepthStencilAttachmentOptimal = 3,
            ShaderReadOnlyOptimal = 5,
            TransferSrcOptimal = 6,
            TransferDstOptimal = 7,
            PresentSrcKHR = 1000001002,
        }

        public enum VkImageTiling : int
        {
            Optimal = 0,
        }

        public enum VkImageType : int
        {
            Type1d = 0,
            Type2d = 1,
            Type3d = 2,
        }

        [Flags]
        public enum VkImageUsageFlags : uint
        {
            TransferSrcBit = 0x1,
            TransferDstBit = 0x2,
            SampledBit = 0x4,
            ColorAttachmentBit = 0x10,
            DepthStencilAttachmentBit = 0x20,
        }

        public enum VkImageViewType : int
        {
            Type2d = 1,
            Type3d = 2,
            Cube = 3,
            Type2dArray = 5,
        }

        public enum VkIndexType : int
        {
            Uint32 = 1,
        }

        [Flags]
        public enum VkMemoryHeapFlags : uint
        {
            DeviceLocalBit = 0x1,
        }

        [Flags]
        public enum VkMemoryPropertyFlags : uint
        {
            DeviceLocalBit = 0x1,
            HostVisibleBit = 0x2,
        }

        public enum VkPhysicalDeviceType : int
        {
            IntegratedGpu = 1,
            DiscreteGpu = 2,
            VirtualGpu = 3,
            Cpu = 4,
        }

        public enum VkPipelineBindPoint : int
        {
            Graphics = 0,
        }

        [Flags]
        public enum VkPipelineStageFlags2 : ulong
        {
            None = 0x0,
            TopOfPipeBit = 0x1,
            VertexInputBit = 0x4,
            VertexShaderBit = 0x8,
            FragmentShaderBit = 0x80,
            EarlyFragmentTestsBit = 0x100,
            LateFragmentTestsBit = 0x200,
            ColorAttachmentOutputBit = 0x400,
            AllTransferBit = 0x1000,
            BottomOfPipeBit = 0x2000,
            AllCommandsBit = 0x10000,
            IndexInputBit = 0x1000000000,
        }

        public enum VkPolygonMode : int
        {
            Fill = 0,
        }

        public enum VkPresentModeKHR : int
        {
            ImmediateKHR = 0,
            MailboxKHR = 1,
            FifoKHR = 2,
        }

        public enum VkPrimitiveTopology : int
        {
            PointList = 0,
            LineList = 1,
            LineStrip = 2,
            TriangleList = 3,
            TriangleStrip = 4,
        }

        [Flags]
        public enum VkQueryResultFlags : uint
        {
            Result64Bit = 0x1,
        }

        public enum VkQueryType : int
        {
            Timestamp = 2,
        }

        [Flags]
        public enum VkQueueFlags : uint
        {
            GraphicsBit = 0x1,
        }

        public enum VkResult : int
        {
            ErrorOutOfPoolMemory = -1000069000,
            ErrorOutOfDateKHR = -1000001004,
            ErrorNativeWindowInUseKHR = -1000000001,
            ErrorSurfaceLostKHR = -1000000000,
            ErrorFragmentedPool = -12,
            ErrorFormatNotSupported = -11,
            ErrorExtensionNotPresent = -7,
            ErrorLayerNotPresent = -6,
            ErrorDeviceLost = -4,
            ErrorInitializationFailed = -3,
            ErrorOutOfDeviceMemory = -2,
            ErrorOutOfHostMemory = -1,
            Success = 0,
            NotReady = 1,
            Timeout = 2,
            Incomplete = 5,
            SuboptimalKHR = 1000001003,
        }

        [Flags]
        public enum VkSampleCountFlags : uint
        {
            Count1Bit = 0x1,
            Count2Bit = 0x2,
            Count4Bit = 0x4,
            Count8Bit = 0x8,
        }

        public enum VkSamplerAddressMode : int
        {
            Repeat = 0,
            MirroredRepeat = 1,
            ClampToEdge = 2,
            MirrorClampToEdge = 4,
        }

        public enum VkSamplerMipmapMode : int
        {
            Nearest = 0,
            Linear = 1,
        }

        [Flags]
        public enum VkShaderStageFlags : uint
        {
            VertexBit = 0x1,
            FragmentBit = 0x10,
        }

        public enum VkSharingMode : int
        {
            Exclusive = 0,
        }

        public enum VkStencilOp : int
        {
            Keep = 0,
            Zero = 1,
            Replace = 2,
            IncrementAndClamp = 3,
            DecrementAndClamp = 4,
            Invert = 5,
            IncrementAndWrap = 6,
            DecrementAndWrap = 7,
        }

        public enum VkStructureType : int
        {
            ApplicationInfo = 0,
            InstanceCreateInfo = 1,
            DeviceQueueCreateInfo = 2,
            DeviceCreateInfo = 3,
            MemoryAllocateInfo = 5,
            FenceCreateInfo = 8,
            SemaphoreCreateInfo = 9,
            QueryPoolCreateInfo = 11,
            BufferCreateInfo = 12,
            ImageCreateInfo = 14,
            ImageViewCreateInfo = 15,
            ShaderModuleCreateInfo = 16,
            PipelineCacheCreateInfo = 17,
            PipelineShaderStageCreateInfo = 18,
            PipelineVertexInputStateCreateInfo = 19,
            PipelineInputAssemblyStateCreateInfo = 20,
            PipelineTessellationStateCreateInfo = 21,
            PipelineViewportStateCreateInfo = 22,
            PipelineRasterizationStateCreateInfo = 23,
            PipelineMultisampleStateCreateInfo = 24,
            PipelineDepthStencilStateCreateInfo = 25,
            PipelineColorBlendStateCreateInfo = 26,
            PipelineDynamicStateCreateInfo = 27,
            GraphicsPipelineCreateInfo = 28,
            PipelineLayoutCreateInfo = 30,
            SamplerCreateInfo = 31,
            DescriptorSetLayoutCreateInfo = 32,
            DescriptorPoolCreateInfo = 33,
            DescriptorSetAllocateInfo = 34,
            WriteDescriptorSet = 35,
            CopyDescriptorSet = 36,
            CommandPoolCreateInfo = 39,
            CommandBufferAllocateInfo = 40,
            CommandBufferInheritanceInfo = 41,
            CommandBufferBeginInfo = 42,
            PhysicalDeviceVulkan12Features = 51,
            PhysicalDeviceVulkan13Features = 53,
            SwapchainCreateInfoKHR = 1000001000,
            PresentInfoKHR = 1000001001,
            RenderingInfo = 1000044000,
            RenderingAttachmentInfo = 1000044001,
            PipelineRenderingCreateInfo = 1000044002,
            PhysicalDeviceFeatures2 = 1000059000,
            PhysicalDeviceProperties2 = 1000059001,
            ImageFormatProperties2 = 1000059003,
            PhysicalDeviceImageFormatInfo2 = 1000059004,
            PhysicalDeviceExternalImageFormatInfo = 1000071000,
            ExternalImageFormatProperties = 1000071001,
            PhysicalDeviceIdProperties = 1000071004,
            ExternalMemoryImageCreateInfo = 1000072001,
            ExportMemoryAllocateInfo = 1000072002,
            ImportMemoryWin32HandleInfoKHR = 1000073000,
            MemoryWin32HandlePropertiesKHR = 1000073002,
            ImportMemoryFdInfoKHR = 1000074000,
            MemoryGetFdInfoKHR = 1000074002,
            Win32KeyedMutexAcquireReleaseInfoKHR = 1000075000,
            ExportSemaphoreCreateInfo = 1000077000,
            ImportSemaphoreFdInfoKHR = 1000079000,
            SemaphoreGetFdInfoKHR = 1000079001,
            PhysicalDevicePushDescriptorProperties = 1000080000,
            DescriptorUpdateTemplateCreateInfo = 1000085000,
            MemoryDedicatedRequirements = 1000127000,
            MemoryDedicatedAllocateInfo = 1000127001,
            DebugUtilsObjectNameInfoEXT = 1000128000,
            DebugUtilsLabelEXT = 1000128002,
            DebugUtilsMessengerCallbackDataEXT = 1000128003,
            DebugUtilsMessengerCreateInfoEXT = 1000128004,
            ImageMemoryRequirementsInfo2 = 1000146001,
            MemoryRequirements2 = 1000146003,
            PhysicalDeviceDriverProperties = 1000196000,
            PhysicalDeviceMemoryPriorityFeaturesEXT = 1000238000,
            ValidationFeaturesEXT = 1000247000,
            MemoryBarrier2 = 1000314000,
            BufferMemoryBarrier2 = 1000314001,
            ImageMemoryBarrier2 = 1000314002,
            DependencyInfo = 1000314003,
            SubmitInfo2 = 1000314004,
            SemaphoreSubmitInfo = 1000314005,
            CommandBufferSubmitInfo = 1000314006,
            PhysicalDeviceFaultFeaturesEXT = 1000341000,
            DeviceFaultCountsEXT = 1000341001,
            DeviceFaultInfoEXT = 1000341002,
        }

        public enum VkValidationFeatureEnableEXT : int
        {
            BestPracticesEXT = 2,
            SynchronizationValidationEXT = 4,
        }

        public enum VkVertexInputRate : int
        {
            Vertex = 0,
        }

        public readonly record struct VkBuffer(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkBufferView(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkCommandBuffer(nint Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkCommandPool(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkDebugUtilsMessengerEXT(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkDescriptorPool(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkDescriptorSet(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkDescriptorSetLayout(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkDescriptorUpdateTemplate(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkDevice(nint Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkDeviceMemory(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkFence(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkFramebuffer(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkImage(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkImageView(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkInstance(nint Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkPhysicalDevice(nint Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkPipeline(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkPipelineCache(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkPipelineLayout(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkQueryPool(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkQueue(nint Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkRenderPass(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkSampler(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkSemaphore(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkShaderModule(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkSurfaceKHR(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        public readonly record struct VkSwapchainKHR(ulong Value)
        {
            public bool IsNull => Value == 0;
        }

        [InlineArray(16)]
        public struct VkMemoryHeap16
        {
            public VkMemoryHeap First;
        }

        [InlineArray(32)]
        public struct VkMemoryType32
        {
            public VkMemoryType First;
        }

        [InlineArray(2)]
        public struct VkOffset3D2
        {
            public VkOffset3D First;
        }

        public struct VkAllocationCallbacks
        {
            public void* UserData;
            public nint PfnAllocation;
            public nint PfnReallocation;
            public nint PfnFree;
            public nint PfnInternalAllocation;
            public nint PfnInternalFree;
        }

        public struct VkApplicationInfo
        {
            public VkApplicationInfo() => SType = VkStructureType.ApplicationInfo;
            public VkStructureType SType;
            public void* Next;
            public byte* ApplicationName;
            public uint ApplicationVersion;
            public byte* EngineName;
            public uint EngineVersion;
            public uint ApiVersion;
        }

        public struct VkBufferCopy
        {
            public ulong SrcOffset;
            public ulong DstOffset;
            public ulong Size;
        }

        public struct VkBufferCreateInfo
        {
            public VkBufferCreateInfo() => SType = VkStructureType.BufferCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public ulong Size;
            public VkBufferUsageFlags Usage;
            public VkSharingMode SharingMode;
            public uint QueueFamilyIndexCount;
            public uint* QueueFamilyIndices;
        }

        public struct VkBufferImageCopy
        {
            public ulong BufferOffset;
            public uint BufferRowLength;
            public uint BufferImageHeight;
            public VkImageSubresourceLayers ImageSubresource;
            public VkOffset3D ImageOffset;
            public VkExtent3D ImageExtent;
        }

        public struct VkBufferMemoryBarrier2
        {
            public VkBufferMemoryBarrier2() => SType = VkStructureType.BufferMemoryBarrier2;
            public VkStructureType SType;
            public void* Next;
            public VkPipelineStageFlags2 SrcStageMask;
            public VkAccessFlags2 SrcAccessMask;
            public VkPipelineStageFlags2 DstStageMask;
            public VkAccessFlags2 DstAccessMask;
            public uint SrcQueueFamilyIndex;
            public uint DstQueueFamilyIndex;
            public VkBuffer Buffer;
            public ulong Offset;
            public ulong Size;
        }

        public struct VkClearAttachment
        {
            public VkImageAspectFlags AspectMask;
            public uint ColorAttachment;
            public VkClearValue ClearValue;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct VkClearColorValue
        {
            [FieldOffset(0)] public fixed float Float32[4];
            [FieldOffset(0)] public fixed int Int32[4];
            [FieldOffset(0)] public fixed uint Uint32[4];
        }

        public struct VkClearDepthStencilValue
        {
            public float Depth;
            public uint Stencil;
        }

        public struct VkClearRect
        {
            public VkRect2D Rect;
            public uint BaseArrayLayer;
            public uint LayerCount;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct VkClearValue
        {
            [FieldOffset(0)] public VkClearColorValue Color;
            [FieldOffset(0)] public VkClearDepthStencilValue DepthStencil;
        }

        public struct VkCommandBufferAllocateInfo
        {
            public VkCommandBufferAllocateInfo() => SType = VkStructureType.CommandBufferAllocateInfo;
            public VkStructureType SType;
            public void* Next;
            public VkCommandPool CommandPool;
            public VkCommandBufferLevel Level;
            public uint CommandBufferCount;
        }

        public struct VkCommandBufferBeginInfo
        {
            public VkCommandBufferBeginInfo() => SType = VkStructureType.CommandBufferBeginInfo;
            public VkStructureType SType;
            public void* Next;
            public VkCommandBufferUsageFlags Flags;
            public VkCommandBufferInheritanceInfo* InheritanceInfo;
        }

        public struct VkCommandBufferInheritanceInfo
        {
            public VkCommandBufferInheritanceInfo() => SType = VkStructureType.CommandBufferInheritanceInfo;
            public VkStructureType SType;
            public void* Next;
            public VkRenderPass RenderPass;
            public uint Subpass;
            public VkFramebuffer Framebuffer;
            public VkBool32 OcclusionQueryEnable;
            public uint QueryFlags;
            public uint PipelineStatistics;
        }

        public struct VkCommandBufferSubmitInfo
        {
            public VkCommandBufferSubmitInfo() => SType = VkStructureType.CommandBufferSubmitInfo;
            public VkStructureType SType;
            public void* Next;
            public VkCommandBuffer CommandBuffer;
            public uint DeviceMask;
        }

        public struct VkCommandPoolCreateInfo
        {
            public VkCommandPoolCreateInfo() => SType = VkStructureType.CommandPoolCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public VkCommandPoolCreateFlags Flags;
            public uint QueueFamilyIndex;
        }

        public struct VkComponentMapping
        {
            public VkComponentSwizzle R;
            public VkComponentSwizzle G;
            public VkComponentSwizzle B;
            public VkComponentSwizzle A;
        }

        public struct VkConformanceVersion
        {
            public byte Major;
            public byte Minor;
            public byte Subminor;
            public byte Patch;
        }

        public struct VkCopyDescriptorSet
        {
            public VkCopyDescriptorSet() => SType = VkStructureType.CopyDescriptorSet;
            public VkStructureType SType;
            public void* Next;
            public VkDescriptorSet SrcSet;
            public uint SrcBinding;
            public uint SrcArrayElement;
            public VkDescriptorSet DstSet;
            public uint DstBinding;
            public uint DstArrayElement;
            public uint DescriptorCount;
        }

        public struct VkDebugUtilsLabelEXT
        {
            public VkDebugUtilsLabelEXT() => SType = VkStructureType.DebugUtilsLabelEXT;
            public VkStructureType SType;
            public void* Next;
            public byte* LabelName;
            public fixed float Color[4];
        }

        public struct VkDebugUtilsMessengerCallbackDataEXT
        {
            public VkDebugUtilsMessengerCallbackDataEXT() => SType = VkStructureType.DebugUtilsMessengerCallbackDataEXT;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public byte* MessageIdName;
            public int MessageIdNumber;
            public byte* Message;
            public uint QueueLabelCount;
            public VkDebugUtilsLabelEXT* QueueLabels;
            public uint CmdBufLabelCount;
            public VkDebugUtilsLabelEXT* CmdBufLabels;
            public uint ObjectCount;
            public VkDebugUtilsObjectNameInfoEXT* Objects;
        }

        public struct VkDebugUtilsMessengerCreateInfoEXT
        {
            public VkDebugUtilsMessengerCreateInfoEXT() => SType = VkStructureType.DebugUtilsMessengerCreateInfoEXT;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkDebugUtilsMessageSeverityFlagsEXT MessageSeverity;
            public VkDebugUtilsMessageTypeFlagsEXT MessageType;
            public nint PfnUserCallback;
            public void* UserData;
        }

        public struct VkDebugUtilsObjectNameInfoEXT
        {
            public VkDebugUtilsObjectNameInfoEXT() => SType = VkStructureType.DebugUtilsObjectNameInfoEXT;
            public VkStructureType SType;
            public void* Next;
            public int ObjectType;
            public ulong ObjectHandle;
            public byte* ObjectName;
        }

        public struct VkDependencyInfo
        {
            public VkDependencyInfo() => SType = VkStructureType.DependencyInfo;
            public VkStructureType SType;
            public void* Next;
            public uint DependencyFlags;
            public uint MemoryBarrierCount;
            public VkMemoryBarrier2* MemoryBarriers;
            public uint BufferMemoryBarrierCount;
            public VkBufferMemoryBarrier2* BufferMemoryBarriers;
            public uint ImageMemoryBarrierCount;
            public VkImageMemoryBarrier2* ImageMemoryBarriers;
        }

        public struct VkDescriptorBufferInfo
        {
            public VkBuffer Buffer;
            public ulong Offset;
            public ulong Range;
        }

        public struct VkDescriptorImageInfo
        {
            public VkSampler Sampler;
            public VkImageView ImageView;
            public VkImageLayout ImageLayout;
        }

        public struct VkDescriptorPoolCreateInfo
        {
            public VkDescriptorPoolCreateInfo() => SType = VkStructureType.DescriptorPoolCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public VkDescriptorPoolCreateFlags Flags;
            public uint MaxSets;
            public uint PoolSizeCount;
            public VkDescriptorPoolSize* PoolSizes;
        }

        public struct VkDescriptorPoolSize
        {
            public VkDescriptorType Type;
            public uint DescriptorCount;
        }

        public struct VkDescriptorSetAllocateInfo
        {
            public VkDescriptorSetAllocateInfo() => SType = VkStructureType.DescriptorSetAllocateInfo;
            public VkStructureType SType;
            public void* Next;
            public VkDescriptorPool DescriptorPool;
            public uint DescriptorSetCount;
            public VkDescriptorSetLayout* SetLayouts;
        }

        public struct VkDescriptorSetLayoutBinding
        {
            public uint Binding;
            public VkDescriptorType DescriptorType;
            public uint DescriptorCount;
            public VkShaderStageFlags StageFlags;
            public VkSampler* ImmutableSamplers;
        }

        public struct VkDescriptorSetLayoutCreateInfo
        {
            public VkDescriptorSetLayoutCreateInfo() => SType = VkStructureType.DescriptorSetLayoutCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public VkDescriptorSetLayoutCreateFlags Flags;
            public uint BindingCount;
            public VkDescriptorSetLayoutBinding* Bindings;
        }

        public struct VkDescriptorUpdateTemplateCreateInfo
        {
            public VkDescriptorUpdateTemplateCreateInfo() => SType = VkStructureType.DescriptorUpdateTemplateCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public uint DescriptorUpdateEntryCount;
            public VkDescriptorUpdateTemplateEntry* DescriptorUpdateEntries;
            public VkDescriptorUpdateTemplateType TemplateType;
            public VkDescriptorSetLayout DescriptorSetLayout;
            public VkPipelineBindPoint PipelineBindPoint;
            public VkPipelineLayout PipelineLayout;
            public uint Set;
        }

        public struct VkDescriptorUpdateTemplateEntry
        {
            public uint DstBinding;
            public uint DstArrayElement;
            public uint DescriptorCount;
            public VkDescriptorType DescriptorType;
            public nuint Offset;
            public nuint Stride;
        }

        public struct VkDeviceCreateInfo
        {
            public VkDeviceCreateInfo() => SType = VkStructureType.DeviceCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public uint QueueCreateInfoCount;
            public VkDeviceQueueCreateInfo* QueueCreateInfos;
            public uint EnabledLayerCount;
            public byte** EnabledLayerNames;
            public uint EnabledExtensionCount;
            public byte** EnabledExtensionNames;
            public VkPhysicalDeviceFeatures* EnabledFeatures;
        }

        public struct VkDeviceFaultAddressInfoEXT
        {
            public VkDeviceFaultAddressTypeEXT AddressType;
            public ulong ReportedAddress;
            public ulong AddressPrecision;
        }

        public struct VkDeviceFaultCountsEXT
        {
            public VkDeviceFaultCountsEXT() => SType = VkStructureType.DeviceFaultCountsEXT;
            public VkStructureType SType;
            public void* Next;
            public uint AddressInfoCount;
            public uint VendorInfoCount;
            public ulong VendorBinarySize;
        }

        public struct VkDeviceFaultInfoEXT
        {
            public VkDeviceFaultInfoEXT() => SType = VkStructureType.DeviceFaultInfoEXT;
            public VkStructureType SType;
            public void* Next;
            public fixed byte Description[256];
            public VkDeviceFaultAddressInfoEXT* AddressInfos;
            public VkDeviceFaultVendorInfoEXT* VendorInfos;
            public void* VendorBinaryData;
        }

        public struct VkDeviceFaultVendorInfoEXT
        {
            public fixed byte Description[256];
            public ulong VendorFaultCode;
            public ulong VendorFaultData;
        }

        public struct VkDeviceQueueCreateInfo
        {
            public VkDeviceQueueCreateInfo() => SType = VkStructureType.DeviceQueueCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public uint QueueFamilyIndex;
            public uint QueueCount;
            public float* QueuePriorities;
        }

        public struct VkExportMemoryAllocateInfo
        {
            public VkExportMemoryAllocateInfo() => SType = VkStructureType.ExportMemoryAllocateInfo;
            public VkStructureType SType;
            public void* Next;
            public VkExternalMemoryHandleTypeFlags HandleTypes;
        }

        public struct VkExportSemaphoreCreateInfo
        {
            public VkExportSemaphoreCreateInfo() => SType = VkStructureType.ExportSemaphoreCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public VkExternalSemaphoreHandleTypeFlags HandleTypes;
        }

        public struct VkExtensionProperties
        {
            public fixed byte ExtensionName[256];
            public uint SpecVersion;
        }

        public partial struct VkExtent2D
        {
            public uint Width;
            public uint Height;
        }

        public partial struct VkExtent3D
        {
            public uint Width;
            public uint Height;
            public uint Depth;
        }

        public struct VkExternalImageFormatProperties
        {
            public VkExternalImageFormatProperties() => SType = VkStructureType.ExternalImageFormatProperties;
            public VkStructureType SType;
            public void* Next;
            public VkExternalMemoryProperties ExternalMemoryProperties;
        }

        public struct VkExternalMemoryImageCreateInfo
        {
            public VkExternalMemoryImageCreateInfo() => SType = VkStructureType.ExternalMemoryImageCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public VkExternalMemoryHandleTypeFlags HandleTypes;
        }

        public struct VkExternalMemoryProperties
        {
            public VkExternalMemoryFeatureFlags ExternalMemoryFeatures;
            public VkExternalMemoryHandleTypeFlags ExportFromImportedHandleTypes;
            public VkExternalMemoryHandleTypeFlags CompatibleHandleTypes;
        }

        public struct VkFenceCreateInfo
        {
            public VkFenceCreateInfo() => SType = VkStructureType.FenceCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
        }

        public struct VkFormatProperties
        {
            public VkFormatFeatureFlags LinearTilingFeatures;
            public VkFormatFeatureFlags OptimalTilingFeatures;
            public VkFormatFeatureFlags BufferFeatures;
        }

        public struct VkGraphicsPipelineCreateInfo
        {
            public VkGraphicsPipelineCreateInfo() => SType = VkStructureType.GraphicsPipelineCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public uint StageCount;
            public VkPipelineShaderStageCreateInfo* Stages;
            public VkPipelineVertexInputStateCreateInfo* VertexInputState;
            public VkPipelineInputAssemblyStateCreateInfo* InputAssemblyState;
            public VkPipelineTessellationStateCreateInfo* TessellationState;
            public VkPipelineViewportStateCreateInfo* ViewportState;
            public VkPipelineRasterizationStateCreateInfo* RasterizationState;
            public VkPipelineMultisampleStateCreateInfo* MultisampleState;
            public VkPipelineDepthStencilStateCreateInfo* DepthStencilState;
            public VkPipelineColorBlendStateCreateInfo* ColorBlendState;
            public VkPipelineDynamicStateCreateInfo* DynamicState;
            public VkPipelineLayout Layout;
            public VkRenderPass RenderPass;
            public uint Subpass;
            public VkPipeline BasePipelineHandle;
            public int BasePipelineIndex;
        }

        public struct VkImageBlit
        {
            public VkImageSubresourceLayers SrcSubresource;
            public VkOffset3D2 SrcOffsets;
            public VkImageSubresourceLayers DstSubresource;
            public VkOffset3D2 DstOffsets;
        }

        public struct VkImageCopy
        {
            public VkImageSubresourceLayers SrcSubresource;
            public VkOffset3D SrcOffset;
            public VkImageSubresourceLayers DstSubresource;
            public VkOffset3D DstOffset;
            public VkExtent3D Extent;
        }

        public struct VkImageCreateInfo
        {
            public VkImageCreateInfo() => SType = VkStructureType.ImageCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public VkImageCreateFlags Flags;
            public VkImageType ImageType;
            public VkFormat Format;
            public VkExtent3D Extent;
            public uint MipLevels;
            public uint ArrayLayers;
            public VkSampleCountFlags Samples;
            public VkImageTiling Tiling;
            public VkImageUsageFlags Usage;
            public VkSharingMode SharingMode;
            public uint QueueFamilyIndexCount;
            public uint* QueueFamilyIndices;
            public VkImageLayout InitialLayout;
        }

        public struct VkImageFormatProperties
        {
            public VkExtent3D MaxExtent;
            public uint MaxMipLevels;
            public uint MaxArrayLayers;
            public VkSampleCountFlags SampleCounts;
            public ulong MaxResourceSize;
        }

        public struct VkImageFormatProperties2
        {
            public VkImageFormatProperties2() => SType = VkStructureType.ImageFormatProperties2;
            public VkStructureType SType;
            public void* Next;
            public VkImageFormatProperties ImageFormatProperties;
        }

        public struct VkImageMemoryBarrier2
        {
            public VkImageMemoryBarrier2() => SType = VkStructureType.ImageMemoryBarrier2;
            public VkStructureType SType;
            public void* Next;
            public VkPipelineStageFlags2 SrcStageMask;
            public VkAccessFlags2 SrcAccessMask;
            public VkPipelineStageFlags2 DstStageMask;
            public VkAccessFlags2 DstAccessMask;
            public VkImageLayout OldLayout;
            public VkImageLayout NewLayout;
            public uint SrcQueueFamilyIndex;
            public uint DstQueueFamilyIndex;
            public VkImage Image;
            public VkImageSubresourceRange SubresourceRange;
        }

        public struct VkImageMemoryRequirementsInfo2
        {
            public VkImageMemoryRequirementsInfo2() => SType = VkStructureType.ImageMemoryRequirementsInfo2;
            public VkStructureType SType;
            public void* Next;
            public VkImage Image;
        }

        public struct VkImageResolve
        {
            public VkImageSubresourceLayers SrcSubresource;
            public VkOffset3D SrcOffset;
            public VkImageSubresourceLayers DstSubresource;
            public VkOffset3D DstOffset;
            public VkExtent3D Extent;
        }

        public struct VkImageSubresourceLayers
        {
            public VkImageAspectFlags AspectMask;
            public uint MipLevel;
            public uint BaseArrayLayer;
            public uint LayerCount;
        }

        public struct VkImageSubresourceRange
        {
            public VkImageAspectFlags AspectMask;
            public uint BaseMipLevel;
            public uint LevelCount;
            public uint BaseArrayLayer;
            public uint LayerCount;
        }

        public struct VkImageViewCreateInfo
        {
            public VkImageViewCreateInfo() => SType = VkStructureType.ImageViewCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkImage Image;
            public VkImageViewType ViewType;
            public VkFormat Format;
            public VkComponentMapping Components;
            public VkImageSubresourceRange SubresourceRange;
        }

        public struct VkImportMemoryFdInfoKHR
        {
            public VkImportMemoryFdInfoKHR() => SType = VkStructureType.ImportMemoryFdInfoKHR;
            public VkStructureType SType;
            public void* Next;
            public VkExternalMemoryHandleTypeFlags HandleType;
            public int Fd;
        }

        public struct VkImportMemoryWin32HandleInfoKHR
        {
            public VkImportMemoryWin32HandleInfoKHR() => SType = VkStructureType.ImportMemoryWin32HandleInfoKHR;
            public VkStructureType SType;
            public void* Next;
            public VkExternalMemoryHandleTypeFlags HandleType;
            public nint Handle;
            public char* Name;
        }

        public struct VkImportSemaphoreFdInfoKHR
        {
            public VkImportSemaphoreFdInfoKHR() => SType = VkStructureType.ImportSemaphoreFdInfoKHR;
            public VkStructureType SType;
            public void* Next;
            public VkSemaphore Semaphore;
            public uint Flags;
            public VkExternalSemaphoreHandleTypeFlags HandleType;
            public int Fd;
        }

        public struct VkInstanceCreateInfo
        {
            public VkInstanceCreateInfo() => SType = VkStructureType.InstanceCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkApplicationInfo* ApplicationInfo;
            public uint EnabledLayerCount;
            public byte** EnabledLayerNames;
            public uint EnabledExtensionCount;
            public byte** EnabledExtensionNames;
        }

        public struct VkLayerProperties
        {
            public fixed byte LayerName[256];
            public uint SpecVersion;
            public uint ImplementationVersion;
            public fixed byte Description[256];
        }

        public struct VkMemoryAllocateInfo
        {
            public VkMemoryAllocateInfo() => SType = VkStructureType.MemoryAllocateInfo;
            public VkStructureType SType;
            public void* Next;
            public ulong AllocationSize;
            public uint MemoryTypeIndex;
        }

        public struct VkMemoryBarrier2
        {
            public VkMemoryBarrier2() => SType = VkStructureType.MemoryBarrier2;
            public VkStructureType SType;
            public void* Next;
            public VkPipelineStageFlags2 SrcStageMask;
            public VkAccessFlags2 SrcAccessMask;
            public VkPipelineStageFlags2 DstStageMask;
            public VkAccessFlags2 DstAccessMask;
        }

        public struct VkMemoryDedicatedAllocateInfo
        {
            public VkMemoryDedicatedAllocateInfo() => SType = VkStructureType.MemoryDedicatedAllocateInfo;
            public VkStructureType SType;
            public void* Next;
            public VkImage Image;
            public VkBuffer Buffer;
        }

        public struct VkMemoryDedicatedRequirements
        {
            public VkMemoryDedicatedRequirements() => SType = VkStructureType.MemoryDedicatedRequirements;
            public VkStructureType SType;
            public void* Next;
            public VkBool32 PrefersDedicatedAllocation;
            public VkBool32 RequiresDedicatedAllocation;
        }

        public struct VkMemoryGetFdInfoKHR
        {
            public VkMemoryGetFdInfoKHR() => SType = VkStructureType.MemoryGetFdInfoKHR;
            public VkStructureType SType;
            public void* Next;
            public VkDeviceMemory Memory;
            public VkExternalMemoryHandleTypeFlags HandleType;
        }

        public struct VkMemoryHeap
        {
            public ulong Size;
            public VkMemoryHeapFlags Flags;
        }

        public struct VkMemoryRequirements
        {
            public ulong Size;
            public ulong Alignment;
            public uint MemoryTypeBits;
        }

        public struct VkMemoryRequirements2
        {
            public VkMemoryRequirements2() => SType = VkStructureType.MemoryRequirements2;
            public VkStructureType SType;
            public void* Next;
            public VkMemoryRequirements MemoryRequirements;
        }

        public struct VkMemoryType
        {
            public VkMemoryPropertyFlags PropertyFlags;
            public uint HeapIndex;
        }

        public struct VkMemoryWin32HandlePropertiesKHR
        {
            public VkMemoryWin32HandlePropertiesKHR() => SType = VkStructureType.MemoryWin32HandlePropertiesKHR;
            public VkStructureType SType;
            public void* Next;
            public uint MemoryTypeBits;
        }

        public partial struct VkOffset2D
        {
            public int X;
            public int Y;
        }

        public partial struct VkOffset3D
        {
            public int X;
            public int Y;
            public int Z;
        }

        public struct VkPhysicalDeviceDriverProperties
        {
            public VkPhysicalDeviceDriverProperties() => SType = VkStructureType.PhysicalDeviceDriverProperties;
            public VkStructureType SType;
            public void* Next;
            public int DriverID;
            public fixed byte DriverName[256];
            public fixed byte DriverInfo[256];
            public VkConformanceVersion ConformanceVersion;
        }

        public struct VkPhysicalDeviceExternalImageFormatInfo
        {
            public VkPhysicalDeviceExternalImageFormatInfo() => SType = VkStructureType.PhysicalDeviceExternalImageFormatInfo;
            public VkStructureType SType;
            public void* Next;
            public VkExternalMemoryHandleTypeFlags HandleType;
        }

        public struct VkPhysicalDeviceFaultFeaturesEXT
        {
            public VkPhysicalDeviceFaultFeaturesEXT() => SType = VkStructureType.PhysicalDeviceFaultFeaturesEXT;
            public VkStructureType SType;
            public void* Next;
            public VkBool32 DeviceFault;
            public VkBool32 DeviceFaultVendorBinary;
        }

        public struct VkPhysicalDeviceFeatures
        {
            public VkBool32 RobustBufferAccess;
            public VkBool32 FullDrawIndexUint32;
            public VkBool32 ImageCubeArray;
            public VkBool32 IndependentBlend;
            public VkBool32 GeometryShader;
            public VkBool32 TessellationShader;
            public VkBool32 SampleRateShading;
            public VkBool32 DualSrcBlend;
            public VkBool32 LogicOp;
            public VkBool32 MultiDrawIndirect;
            public VkBool32 DrawIndirectFirstInstance;
            public VkBool32 DepthClamp;
            public VkBool32 DepthBiasClamp;
            public VkBool32 FillModeNonSolid;
            public VkBool32 DepthBounds;
            public VkBool32 WideLines;
            public VkBool32 LargePoints;
            public VkBool32 AlphaToOne;
            public VkBool32 MultiViewport;
            public VkBool32 SamplerAnisotropy;
            public VkBool32 TextureCompressionETC2;
            public VkBool32 TextureCompressionASTC_LDR;
            public VkBool32 TextureCompressionBC;
            public VkBool32 OcclusionQueryPrecise;
            public VkBool32 PipelineStatisticsQuery;
            public VkBool32 VertexPipelineStoresAndAtomics;
            public VkBool32 FragmentStoresAndAtomics;
            public VkBool32 ShaderTessellationAndGeometryPointSize;
            public VkBool32 ShaderImageGatherExtended;
            public VkBool32 ShaderStorageImageExtendedFormats;
            public VkBool32 ShaderStorageImageMultisample;
            public VkBool32 ShaderStorageImageReadWithoutFormat;
            public VkBool32 ShaderStorageImageWriteWithoutFormat;
            public VkBool32 ShaderUniformBufferArrayDynamicIndexing;
            public VkBool32 ShaderSampledImageArrayDynamicIndexing;
            public VkBool32 ShaderStorageBufferArrayDynamicIndexing;
            public VkBool32 ShaderStorageImageArrayDynamicIndexing;
            public VkBool32 ShaderClipDistance;
            public VkBool32 ShaderCullDistance;
            public VkBool32 ShaderFloat64;
            public VkBool32 ShaderInt64;
            public VkBool32 ShaderInt16;
            public VkBool32 ShaderResourceResidency;
            public VkBool32 ShaderResourceMinLod;
            public VkBool32 SparseBinding;
            public VkBool32 SparseResidencyBuffer;
            public VkBool32 SparseResidencyImage2D;
            public VkBool32 SparseResidencyImage3D;
            public VkBool32 SparseResidency2Samples;
            public VkBool32 SparseResidency4Samples;
            public VkBool32 SparseResidency8Samples;
            public VkBool32 SparseResidency16Samples;
            public VkBool32 SparseResidencyAliased;
            public VkBool32 VariableMultisampleRate;
            public VkBool32 InheritedQueries;
        }

        public struct VkPhysicalDeviceFeatures2
        {
            public VkPhysicalDeviceFeatures2() => SType = VkStructureType.PhysicalDeviceFeatures2;
            public VkStructureType SType;
            public void* Next;
            public VkPhysicalDeviceFeatures Features;
        }

        public struct VkPhysicalDeviceIDProperties
        {
            public VkPhysicalDeviceIDProperties() => SType = VkStructureType.PhysicalDeviceIdProperties;
            public VkStructureType SType;
            public void* Next;
            public fixed byte DeviceUUID[16];
            public fixed byte DriverUUID[16];
            public fixed byte DeviceLUID[8];
            public uint DeviceNodeMask;
            public VkBool32 DeviceLUIDValid;
        }

        public struct VkPhysicalDeviceImageFormatInfo2
        {
            public VkPhysicalDeviceImageFormatInfo2() => SType = VkStructureType.PhysicalDeviceImageFormatInfo2;
            public VkStructureType SType;
            public void* Next;
            public VkFormat Format;
            public VkImageType Type;
            public VkImageTiling Tiling;
            public VkImageUsageFlags Usage;
            public VkImageCreateFlags Flags;
        }

        public struct VkPhysicalDeviceLimits
        {
            public uint MaxImageDimension1D;
            public uint MaxImageDimension2D;
            public uint MaxImageDimension3D;
            public uint MaxImageDimensionCube;
            public uint MaxImageArrayLayers;
            public uint MaxTexelBufferElements;
            public uint MaxUniformBufferRange;
            public uint MaxStorageBufferRange;
            public uint MaxPushConstantsSize;
            public uint MaxMemoryAllocationCount;
            public uint MaxSamplerAllocationCount;
            public ulong BufferImageGranularity;
            public ulong SparseAddressSpaceSize;
            public uint MaxBoundDescriptorSets;
            public uint MaxPerStageDescriptorSamplers;
            public uint MaxPerStageDescriptorUniformBuffers;
            public uint MaxPerStageDescriptorStorageBuffers;
            public uint MaxPerStageDescriptorSampledImages;
            public uint MaxPerStageDescriptorStorageImages;
            public uint MaxPerStageDescriptorInputAttachments;
            public uint MaxPerStageResources;
            public uint MaxDescriptorSetSamplers;
            public uint MaxDescriptorSetUniformBuffers;
            public uint MaxDescriptorSetUniformBuffersDynamic;
            public uint MaxDescriptorSetStorageBuffers;
            public uint MaxDescriptorSetStorageBuffersDynamic;
            public uint MaxDescriptorSetSampledImages;
            public uint MaxDescriptorSetStorageImages;
            public uint MaxDescriptorSetInputAttachments;
            public uint MaxVertexInputAttributes;
            public uint MaxVertexInputBindings;
            public uint MaxVertexInputAttributeOffset;
            public uint MaxVertexInputBindingStride;
            public uint MaxVertexOutputComponents;
            public uint MaxTessellationGenerationLevel;
            public uint MaxTessellationPatchSize;
            public uint MaxTessellationControlPerVertexInputComponents;
            public uint MaxTessellationControlPerVertexOutputComponents;
            public uint MaxTessellationControlPerPatchOutputComponents;
            public uint MaxTessellationControlTotalOutputComponents;
            public uint MaxTessellationEvaluationInputComponents;
            public uint MaxTessellationEvaluationOutputComponents;
            public uint MaxGeometryShaderInvocations;
            public uint MaxGeometryInputComponents;
            public uint MaxGeometryOutputComponents;
            public uint MaxGeometryOutputVertices;
            public uint MaxGeometryTotalOutputComponents;
            public uint MaxFragmentInputComponents;
            public uint MaxFragmentOutputAttachments;
            public uint MaxFragmentDualSrcAttachments;
            public uint MaxFragmentCombinedOutputResources;
            public uint MaxComputeSharedMemorySize;
            public fixed uint MaxComputeWorkGroupCount[3];
            public uint MaxComputeWorkGroupInvocations;
            public fixed uint MaxComputeWorkGroupSize[3];
            public uint SubPixelPrecisionBits;
            public uint SubTexelPrecisionBits;
            public uint MipmapPrecisionBits;
            public uint MaxDrawIndexedIndexValue;
            public uint MaxDrawIndirectCount;
            public float MaxSamplerLodBias;
            public float MaxSamplerAnisotropy;
            public uint MaxViewports;
            public fixed uint MaxViewportDimensions[2];
            public fixed float ViewportBoundsRange[2];
            public uint ViewportSubPixelBits;
            public nuint MinMemoryMapAlignment;
            public ulong MinTexelBufferOffsetAlignment;
            public ulong MinUniformBufferOffsetAlignment;
            public ulong MinStorageBufferOffsetAlignment;
            public int MinTexelOffset;
            public uint MaxTexelOffset;
            public int MinTexelGatherOffset;
            public uint MaxTexelGatherOffset;
            public float MinInterpolationOffset;
            public float MaxInterpolationOffset;
            public uint SubPixelInterpolationOffsetBits;
            public uint MaxFramebufferWidth;
            public uint MaxFramebufferHeight;
            public uint MaxFramebufferLayers;
            public VkSampleCountFlags FramebufferColorSampleCounts;
            public VkSampleCountFlags FramebufferDepthSampleCounts;
            public VkSampleCountFlags FramebufferStencilSampleCounts;
            public VkSampleCountFlags FramebufferNoAttachmentsSampleCounts;
            public uint MaxColorAttachments;
            public VkSampleCountFlags SampledImageColorSampleCounts;
            public VkSampleCountFlags SampledImageIntegerSampleCounts;
            public VkSampleCountFlags SampledImageDepthSampleCounts;
            public VkSampleCountFlags SampledImageStencilSampleCounts;
            public VkSampleCountFlags StorageImageSampleCounts;
            public uint MaxSampleMaskWords;
            public VkBool32 TimestampComputeAndGraphics;
            public float TimestampPeriod;
            public uint MaxClipDistances;
            public uint MaxCullDistances;
            public uint MaxCombinedClipAndCullDistances;
            public uint DiscreteQueuePriorities;
            public fixed float PointSizeRange[2];
            public fixed float LineWidthRange[2];
            public float PointSizeGranularity;
            public float LineWidthGranularity;
            public VkBool32 StrictLines;
            public VkBool32 StandardSampleLocations;
            public ulong OptimalBufferCopyOffsetAlignment;
            public ulong OptimalBufferCopyRowPitchAlignment;
            public ulong NonCoherentAtomSize;
        }

        public struct VkPhysicalDeviceMemoryPriorityFeaturesEXT
        {
            public VkPhysicalDeviceMemoryPriorityFeaturesEXT() => SType = VkStructureType.PhysicalDeviceMemoryPriorityFeaturesEXT;
            public VkStructureType SType;
            public void* Next;
            public VkBool32 MemoryPriority;
        }

        public struct VkPhysicalDeviceMemoryProperties
        {
            public uint MemoryTypeCount;
            public VkMemoryType32 MemoryTypes;
            public uint MemoryHeapCount;
            public VkMemoryHeap16 MemoryHeaps;
        }

        public struct VkPhysicalDeviceProperties
        {
            public uint ApiVersion;
            public uint DriverVersion;
            public uint VendorID;
            public uint DeviceID;
            public VkPhysicalDeviceType DeviceType;
            public fixed byte DeviceName[256];
            public fixed byte PipelineCacheUUID[16];
            public VkPhysicalDeviceLimits Limits;
            public VkPhysicalDeviceSparseProperties SparseProperties;
        }

        public struct VkPhysicalDeviceProperties2
        {
            public VkPhysicalDeviceProperties2() => SType = VkStructureType.PhysicalDeviceProperties2;
            public VkStructureType SType;
            public void* Next;
            public VkPhysicalDeviceProperties Properties;
        }

        public struct VkPhysicalDevicePushDescriptorProperties
        {
            public VkPhysicalDevicePushDescriptorProperties() => SType = VkStructureType.PhysicalDevicePushDescriptorProperties;
            public VkStructureType SType;
            public void* Next;
            public uint MaxPushDescriptors;
        }

        public struct VkPhysicalDeviceSparseProperties
        {
            public VkBool32 ResidencyStandard2DBlockShape;
            public VkBool32 ResidencyStandard2DMultisampleBlockShape;
            public VkBool32 ResidencyStandard3DBlockShape;
            public VkBool32 ResidencyAlignedMipSize;
            public VkBool32 ResidencyNonResidentStrict;
        }

        public struct VkPhysicalDeviceVulkan12Features
        {
            public VkPhysicalDeviceVulkan12Features() => SType = VkStructureType.PhysicalDeviceVulkan12Features;
            public VkStructureType SType;
            public void* Next;
            public VkBool32 SamplerMirrorClampToEdge;
            public VkBool32 DrawIndirectCount;
            public VkBool32 StorageBuffer8BitAccess;
            public VkBool32 UniformAndStorageBuffer8BitAccess;
            public VkBool32 StoragePushConstant8;
            public VkBool32 ShaderBufferInt64Atomics;
            public VkBool32 ShaderSharedInt64Atomics;
            public VkBool32 ShaderFloat16;
            public VkBool32 ShaderInt8;
            public VkBool32 DescriptorIndexing;
            public VkBool32 ShaderInputAttachmentArrayDynamicIndexing;
            public VkBool32 ShaderUniformTexelBufferArrayDynamicIndexing;
            public VkBool32 ShaderStorageTexelBufferArrayDynamicIndexing;
            public VkBool32 ShaderUniformBufferArrayNonUniformIndexing;
            public VkBool32 ShaderSampledImageArrayNonUniformIndexing;
            public VkBool32 ShaderStorageBufferArrayNonUniformIndexing;
            public VkBool32 ShaderStorageImageArrayNonUniformIndexing;
            public VkBool32 ShaderInputAttachmentArrayNonUniformIndexing;
            public VkBool32 ShaderUniformTexelBufferArrayNonUniformIndexing;
            public VkBool32 ShaderStorageTexelBufferArrayNonUniformIndexing;
            public VkBool32 DescriptorBindingUniformBufferUpdateAfterBind;
            public VkBool32 DescriptorBindingSampledImageUpdateAfterBind;
            public VkBool32 DescriptorBindingStorageImageUpdateAfterBind;
            public VkBool32 DescriptorBindingStorageBufferUpdateAfterBind;
            public VkBool32 DescriptorBindingUniformTexelBufferUpdateAfterBind;
            public VkBool32 DescriptorBindingStorageTexelBufferUpdateAfterBind;
            public VkBool32 DescriptorBindingUpdateUnusedWhilePending;
            public VkBool32 DescriptorBindingPartiallyBound;
            public VkBool32 DescriptorBindingVariableDescriptorCount;
            public VkBool32 RuntimeDescriptorArray;
            public VkBool32 SamplerFilterMinmax;
            public VkBool32 ScalarBlockLayout;
            public VkBool32 ImagelessFramebuffer;
            public VkBool32 UniformBufferStandardLayout;
            public VkBool32 ShaderSubgroupExtendedTypes;
            public VkBool32 SeparateDepthStencilLayouts;
            public VkBool32 HostQueryReset;
            public VkBool32 TimelineSemaphore;
            public VkBool32 BufferDeviceAddress;
            public VkBool32 BufferDeviceAddressCaptureReplay;
            public VkBool32 BufferDeviceAddressMultiDevice;
            public VkBool32 VulkanMemoryModel;
            public VkBool32 VulkanMemoryModelDeviceScope;
            public VkBool32 VulkanMemoryModelAvailabilityVisibilityChains;
            public VkBool32 ShaderOutputViewportIndex;
            public VkBool32 ShaderOutputLayer;
            public VkBool32 SubgroupBroadcastDynamicId;
        }

        public struct VkPhysicalDeviceVulkan13Features
        {
            public VkPhysicalDeviceVulkan13Features() => SType = VkStructureType.PhysicalDeviceVulkan13Features;
            public VkStructureType SType;
            public void* Next;
            public VkBool32 RobustImageAccess;
            public VkBool32 InlineUniformBlock;
            public VkBool32 DescriptorBindingInlineUniformBlockUpdateAfterBind;
            public VkBool32 PipelineCreationCacheControl;
            public VkBool32 PrivateData;
            public VkBool32 ShaderDemoteToHelperInvocation;
            public VkBool32 ShaderTerminateInvocation;
            public VkBool32 SubgroupSizeControl;
            public VkBool32 ComputeFullSubgroups;
            public VkBool32 Synchronization2;
            public VkBool32 TextureCompressionASTC_HDR;
            public VkBool32 ShaderZeroInitializeWorkgroupMemory;
            public VkBool32 DynamicRendering;
            public VkBool32 ShaderIntegerDotProduct;
            public VkBool32 Maintenance4;
        }

        public struct VkPipelineCacheCreateInfo
        {
            public VkPipelineCacheCreateInfo() => SType = VkStructureType.PipelineCacheCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public nuint InitialDataSize;
            public void* InitialData;
        }

        public struct VkPipelineColorBlendAttachmentState
        {
            public VkBool32 BlendEnable;
            public VkBlendFactor SrcColorBlendFactor;
            public VkBlendFactor DstColorBlendFactor;
            public VkBlendOp ColorBlendOp;
            public VkBlendFactor SrcAlphaBlendFactor;
            public VkBlendFactor DstAlphaBlendFactor;
            public VkBlendOp AlphaBlendOp;
            public VkColorComponentFlags ColorWriteMask;
        }

        public struct VkPipelineColorBlendStateCreateInfo
        {
            public VkPipelineColorBlendStateCreateInfo() => SType = VkStructureType.PipelineColorBlendStateCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkBool32 LogicOpEnable;
            public int LogicOp;
            public uint AttachmentCount;
            public VkPipelineColorBlendAttachmentState* Attachments;
            public fixed float BlendConstants[4];
        }

        public struct VkPipelineDepthStencilStateCreateInfo
        {
            public VkPipelineDepthStencilStateCreateInfo() => SType = VkStructureType.PipelineDepthStencilStateCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkBool32 DepthTestEnable;
            public VkBool32 DepthWriteEnable;
            public VkCompareOp DepthCompareOp;
            public VkBool32 DepthBoundsTestEnable;
            public VkBool32 StencilTestEnable;
            public VkStencilOpState Front;
            public VkStencilOpState Back;
            public float MinDepthBounds;
            public float MaxDepthBounds;
        }

        public struct VkPipelineDynamicStateCreateInfo
        {
            public VkPipelineDynamicStateCreateInfo() => SType = VkStructureType.PipelineDynamicStateCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public uint DynamicStateCount;
            public VkDynamicState* DynamicStates;
        }

        public struct VkPipelineInputAssemblyStateCreateInfo
        {
            public VkPipelineInputAssemblyStateCreateInfo() => SType = VkStructureType.PipelineInputAssemblyStateCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkPrimitiveTopology Topology;
            public VkBool32 PrimitiveRestartEnable;
        }

        public struct VkPipelineLayoutCreateInfo
        {
            public VkPipelineLayoutCreateInfo() => SType = VkStructureType.PipelineLayoutCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public uint SetLayoutCount;
            public VkDescriptorSetLayout* SetLayouts;
            public uint PushConstantRangeCount;
            public VkPushConstantRange* PushConstantRanges;
        }

        public struct VkPipelineMultisampleStateCreateInfo
        {
            public VkPipelineMultisampleStateCreateInfo() => SType = VkStructureType.PipelineMultisampleStateCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkSampleCountFlags RasterizationSamples;
            public VkBool32 SampleShadingEnable;
            public float MinSampleShading;
            public uint* SampleMask;
            public VkBool32 AlphaToCoverageEnable;
            public VkBool32 AlphaToOneEnable;
        }

        public struct VkPipelineRasterizationStateCreateInfo
        {
            public VkPipelineRasterizationStateCreateInfo() => SType = VkStructureType.PipelineRasterizationStateCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkBool32 DepthClampEnable;
            public VkBool32 RasterizerDiscardEnable;
            public VkPolygonMode PolygonMode;
            public VkCullModeFlags CullMode;
            public VkFrontFace FrontFace;
            public VkBool32 DepthBiasEnable;
            public float DepthBiasConstantFactor;
            public float DepthBiasClamp;
            public float DepthBiasSlopeFactor;
            public float LineWidth;
        }

        public struct VkPipelineRenderingCreateInfo
        {
            public VkPipelineRenderingCreateInfo() => SType = VkStructureType.PipelineRenderingCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint ViewMask;
            public uint ColorAttachmentCount;
            public VkFormat* ColorAttachmentFormats;
            public VkFormat DepthAttachmentFormat;
            public VkFormat StencilAttachmentFormat;
        }

        public struct VkPipelineShaderStageCreateInfo
        {
            public VkPipelineShaderStageCreateInfo() => SType = VkStructureType.PipelineShaderStageCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkShaderStageFlags Stage;
            public VkShaderModule Module;
            public byte* Name;
            public VkSpecializationInfo* SpecializationInfo;
        }

        public struct VkPipelineTessellationStateCreateInfo
        {
            public VkPipelineTessellationStateCreateInfo() => SType = VkStructureType.PipelineTessellationStateCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public uint PatchControlPoints;
        }

        public struct VkPipelineVertexInputStateCreateInfo
        {
            public VkPipelineVertexInputStateCreateInfo() => SType = VkStructureType.PipelineVertexInputStateCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public uint VertexBindingDescriptionCount;
            public VkVertexInputBindingDescription* VertexBindingDescriptions;
            public uint VertexAttributeDescriptionCount;
            public VkVertexInputAttributeDescription* VertexAttributeDescriptions;
        }

        public struct VkPipelineViewportStateCreateInfo
        {
            public VkPipelineViewportStateCreateInfo() => SType = VkStructureType.PipelineViewportStateCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public uint ViewportCount;
            public VkViewport* Viewports;
            public uint ScissorCount;
            public VkRect2D* Scissors;
        }

        public struct VkPresentInfoKHR
        {
            public VkPresentInfoKHR() => SType = VkStructureType.PresentInfoKHR;
            public VkStructureType SType;
            public void* Next;
            public uint WaitSemaphoreCount;
            public VkSemaphore* WaitSemaphores;
            public uint SwapchainCount;
            public VkSwapchainKHR* Swapchains;
            public uint* ImageIndices;
            public VkResult* Results;
        }

        public struct VkPushConstantRange
        {
            public VkShaderStageFlags StageFlags;
            public uint Offset;
            public uint Size;
        }

        public struct VkQueryPoolCreateInfo
        {
            public VkQueryPoolCreateInfo() => SType = VkStructureType.QueryPoolCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkQueryType QueryType;
            public uint QueryCount;
            public uint PipelineStatistics;
        }

        public struct VkQueueFamilyProperties
        {
            public VkQueueFlags QueueFlags;
            public uint QueueCount;
            public uint TimestampValidBits;
            public VkExtent3D MinImageTransferGranularity;
        }

        public partial struct VkRect2D
        {
            public VkOffset2D Offset;
            public VkExtent2D Extent;
        }

        public struct VkRenderingAttachmentInfo
        {
            public VkRenderingAttachmentInfo() => SType = VkStructureType.RenderingAttachmentInfo;
            public VkStructureType SType;
            public void* Next;
            public VkImageView ImageView;
            public VkImageLayout ImageLayout;
            public uint ResolveMode;
            public VkImageView ResolveImageView;
            public VkImageLayout ResolveImageLayout;
            public VkAttachmentLoadOp LoadOp;
            public VkAttachmentStoreOp StoreOp;
            public VkClearValue ClearValue;
        }

        public struct VkRenderingInfo
        {
            public VkRenderingInfo() => SType = VkStructureType.RenderingInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkRect2D RenderArea;
            public uint LayerCount;
            public uint ViewMask;
            public uint ColorAttachmentCount;
            public VkRenderingAttachmentInfo* ColorAttachments;
            public VkRenderingAttachmentInfo* DepthAttachment;
            public VkRenderingAttachmentInfo* StencilAttachment;
        }

        public struct VkSamplerCreateInfo
        {
            public VkSamplerCreateInfo() => SType = VkStructureType.SamplerCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkFilter MagFilter;
            public VkFilter MinFilter;
            public VkSamplerMipmapMode MipmapMode;
            public VkSamplerAddressMode AddressModeU;
            public VkSamplerAddressMode AddressModeV;
            public VkSamplerAddressMode AddressModeW;
            public float MipLodBias;
            public VkBool32 AnisotropyEnable;
            public float MaxAnisotropy;
            public VkBool32 CompareEnable;
            public VkCompareOp CompareOp;
            public float MinLod;
            public float MaxLod;
            public int BorderColor;
            public VkBool32 UnnormalizedCoordinates;
        }

        public struct VkSemaphoreCreateInfo
        {
            public VkSemaphoreCreateInfo() => SType = VkStructureType.SemaphoreCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
        }

        public struct VkSemaphoreGetFdInfoKHR
        {
            public VkSemaphoreGetFdInfoKHR() => SType = VkStructureType.SemaphoreGetFdInfoKHR;
            public VkStructureType SType;
            public void* Next;
            public VkSemaphore Semaphore;
            public VkExternalSemaphoreHandleTypeFlags HandleType;
        }

        public struct VkSemaphoreSubmitInfo
        {
            public VkSemaphoreSubmitInfo() => SType = VkStructureType.SemaphoreSubmitInfo;
            public VkStructureType SType;
            public void* Next;
            public VkSemaphore Semaphore;
            public ulong Value;
            public VkPipelineStageFlags2 StageMask;
            public uint DeviceIndex;
        }

        public struct VkShaderModuleCreateInfo
        {
            public VkShaderModuleCreateInfo() => SType = VkStructureType.ShaderModuleCreateInfo;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public nuint CodeSize;
            public uint* Code;
        }

        public struct VkSpecializationInfo
        {
            public uint MapEntryCount;
            public VkSpecializationMapEntry* MapEntries;
            public nuint DataSize;
            public void* Data;
        }

        public struct VkSpecializationMapEntry
        {
            public uint ConstantID;
            public uint Offset;
            public nuint Size;
        }

        public struct VkStencilOpState
        {
            public VkStencilOp FailOp;
            public VkStencilOp PassOp;
            public VkStencilOp DepthFailOp;
            public VkCompareOp CompareOp;
            public uint CompareMask;
            public uint WriteMask;
            public uint Reference;
        }

        public struct VkSubmitInfo2
        {
            public VkSubmitInfo2() => SType = VkStructureType.SubmitInfo2;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public uint WaitSemaphoreInfoCount;
            public VkSemaphoreSubmitInfo* WaitSemaphoreInfos;
            public uint CommandBufferInfoCount;
            public VkCommandBufferSubmitInfo* CommandBufferInfos;
            public uint SignalSemaphoreInfoCount;
            public VkSemaphoreSubmitInfo* SignalSemaphoreInfos;
        }

        public struct VkSurfaceCapabilitiesKHR
        {
            public uint MinImageCount;
            public uint MaxImageCount;
            public VkExtent2D CurrentExtent;
            public VkExtent2D MinImageExtent;
            public VkExtent2D MaxImageExtent;
            public uint MaxImageArrayLayers;
            public uint SupportedTransforms;
            public uint CurrentTransform;
            public VkCompositeAlphaFlagsKHR SupportedCompositeAlpha;
            public VkImageUsageFlags SupportedUsageFlags;
        }

        public struct VkSurfaceFormatKHR
        {
            public VkFormat Format;
            public VkColorSpaceKHR ColorSpace;
        }

        public struct VkSwapchainCreateInfoKHR
        {
            public VkSwapchainCreateInfoKHR() => SType = VkStructureType.SwapchainCreateInfoKHR;
            public VkStructureType SType;
            public void* Next;
            public uint Flags;
            public VkSurfaceKHR Surface;
            public uint MinImageCount;
            public VkFormat ImageFormat;
            public VkColorSpaceKHR ImageColorSpace;
            public VkExtent2D ImageExtent;
            public uint ImageArrayLayers;
            public VkImageUsageFlags ImageUsage;
            public VkSharingMode ImageSharingMode;
            public uint QueueFamilyIndexCount;
            public uint* QueueFamilyIndices;
            public uint PreTransform;
            public VkCompositeAlphaFlagsKHR CompositeAlpha;
            public VkPresentModeKHR PresentMode;
            public VkBool32 Clipped;
            public VkSwapchainKHR OldSwapchain;
        }

        public struct VkValidationFeaturesEXT
        {
            public VkValidationFeaturesEXT() => SType = VkStructureType.ValidationFeaturesEXT;
            public VkStructureType SType;
            public void* Next;
            public uint EnabledValidationFeatureCount;
            public VkValidationFeatureEnableEXT* EnabledValidationFeatures;
            public uint DisabledValidationFeatureCount;
            public int* DisabledValidationFeatures;
        }

        public struct VkVertexInputAttributeDescription
        {
            public uint Location;
            public uint Binding;
            public VkFormat Format;
            public uint Offset;
        }

        public struct VkVertexInputBindingDescription
        {
            public uint Binding;
            public uint Stride;
            public VkVertexInputRate InputRate;
        }

        public struct VkViewport
        {
            public float X;
            public float Y;
            public float Width;
            public float Height;
            public float MinDepth;
            public float MaxDepth;
        }

        public struct VkWin32KeyedMutexAcquireReleaseInfoKHR
        {
            public VkWin32KeyedMutexAcquireReleaseInfoKHR() => SType = VkStructureType.Win32KeyedMutexAcquireReleaseInfoKHR;
            public VkStructureType SType;
            public void* Next;
            public uint AcquireCount;
            public VkDeviceMemory* AcquireSyncs;
            public ulong* AcquireKeys;
            public uint* AcquireTimeouts;
            public uint ReleaseCount;
            public VkDeviceMemory* ReleaseSyncs;
            public ulong* ReleaseKeys;
        }

        public struct VkWriteDescriptorSet
        {
            public VkWriteDescriptorSet() => SType = VkStructureType.WriteDescriptorSet;
            public VkStructureType SType;
            public void* Next;
            public VkDescriptorSet DstSet;
            public uint DstBinding;
            public uint DstArrayElement;
            public uint DescriptorCount;
            public VkDescriptorType DescriptorType;
            public VkDescriptorImageInfo* ImageInfo;
            public VkDescriptorBufferInfo* BufferInfo;
            public VkBufferView* TexelBufferView;
        }

        /// The functions of the loader, before there is an instance. One that the driver lacks is null.
        public sealed class GlobalFunctions
        {
            /// pCreateInfo, pAllocator, pInstance
            public readonly delegate* unmanaged<VkInstanceCreateInfo*, VkAllocationCallbacks*, VkInstance*, VkResult> vkCreateInstance;
            /// pLayerName, pPropertyCount, pProperties
            public readonly delegate* unmanaged<byte*, uint*, VkExtensionProperties*, VkResult> vkEnumerateInstanceExtensionProperties;
            /// pPropertyCount, pProperties
            public readonly delegate* unmanaged<uint*, VkLayerProperties*, VkResult> vkEnumerateInstanceLayerProperties;
            /// pApiVersion
            public readonly delegate* unmanaged<uint*, VkResult> vkEnumerateInstanceVersion;

            public GlobalFunctions(Func<string, nint> lookup)
            {
                vkCreateInstance = (delegate* unmanaged<VkInstanceCreateInfo*, VkAllocationCallbacks*, VkInstance*, VkResult>)lookup("vkCreateInstance");
                vkEnumerateInstanceExtensionProperties = (delegate* unmanaged<byte*, uint*, VkExtensionProperties*, VkResult>)lookup("vkEnumerateInstanceExtensionProperties");
                vkEnumerateInstanceLayerProperties = (delegate* unmanaged<uint*, VkLayerProperties*, VkResult>)lookup("vkEnumerateInstanceLayerProperties");
                vkEnumerateInstanceVersion = (delegate* unmanaged<uint*, VkResult>)lookup("vkEnumerateInstanceVersion");
            }
        }

        /// The functions of one instance. One that the driver lacks is null.
        public sealed class InstanceFunctions
        {
            /// instance, pCreateInfo, pAllocator, pMessenger
            public readonly delegate* unmanaged<VkInstance, VkDebugUtilsMessengerCreateInfoEXT*, VkAllocationCallbacks*, VkDebugUtilsMessengerEXT*, VkResult> vkCreateDebugUtilsMessengerEXT;
            /// physicalDevice, pCreateInfo, pAllocator, pDevice
            public readonly delegate* unmanaged<VkPhysicalDevice, VkDeviceCreateInfo*, VkAllocationCallbacks*, VkDevice*, VkResult> vkCreateDevice;
            /// instance, messenger, pAllocator
            public readonly delegate* unmanaged<VkInstance, VkDebugUtilsMessengerEXT, VkAllocationCallbacks*, void> vkDestroyDebugUtilsMessengerEXT;
            /// instance, pAllocator
            public readonly delegate* unmanaged<VkInstance, VkAllocationCallbacks*, void> vkDestroyInstance;
            /// instance, surface, pAllocator
            public readonly delegate* unmanaged<VkInstance, VkSurfaceKHR, VkAllocationCallbacks*, void> vkDestroySurfaceKHR;
            /// physicalDevice, pLayerName, pPropertyCount, pProperties
            public readonly delegate* unmanaged<VkPhysicalDevice, byte*, uint*, VkExtensionProperties*, VkResult> vkEnumerateDeviceExtensionProperties;
            /// instance, pPhysicalDeviceCount, pPhysicalDevices
            public readonly delegate* unmanaged<VkInstance, uint*, VkPhysicalDevice*, VkResult> vkEnumeratePhysicalDevices;
            /// instance, pName
            public readonly delegate* unmanaged<VkInstance, byte*, nint> vkGetInstanceProcAddr;
            /// physicalDevice, pFeatures
            public readonly delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceFeatures2*, void> vkGetPhysicalDeviceFeatures2;
            /// physicalDevice, format, pFormatProperties
            public readonly delegate* unmanaged<VkPhysicalDevice, VkFormat, VkFormatProperties*, void> vkGetPhysicalDeviceFormatProperties;
            /// physicalDevice, pImageFormatInfo, pImageFormatProperties
            public readonly delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceImageFormatInfo2*, VkImageFormatProperties2*, VkResult> vkGetPhysicalDeviceImageFormatProperties2;
            /// physicalDevice, pMemoryProperties
            public readonly delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceMemoryProperties*, void> vkGetPhysicalDeviceMemoryProperties;
            /// physicalDevice, pProperties
            public readonly delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceProperties*, void> vkGetPhysicalDeviceProperties;
            /// physicalDevice, pProperties
            public readonly delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceProperties2*, void> vkGetPhysicalDeviceProperties2;
            /// physicalDevice, pQueueFamilyPropertyCount, pQueueFamilyProperties
            public readonly delegate* unmanaged<VkPhysicalDevice, uint*, VkQueueFamilyProperties*, void> vkGetPhysicalDeviceQueueFamilyProperties;
            /// physicalDevice, surface, pSurfaceCapabilities
            public readonly delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, VkSurfaceCapabilitiesKHR*, VkResult> vkGetPhysicalDeviceSurfaceCapabilitiesKHR;
            /// physicalDevice, surface, pSurfaceFormatCount, pSurfaceFormats
            public readonly delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, uint*, VkSurfaceFormatKHR*, VkResult> vkGetPhysicalDeviceSurfaceFormatsKHR;
            /// physicalDevice, surface, pPresentModeCount, pPresentModes
            public readonly delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, uint*, VkPresentModeKHR*, VkResult> vkGetPhysicalDeviceSurfacePresentModesKHR;
            /// physicalDevice, queueFamilyIndex, surface, pSupported
            public readonly delegate* unmanaged<VkPhysicalDevice, uint, VkSurfaceKHR, VkBool32*, VkResult> vkGetPhysicalDeviceSurfaceSupportKHR;

            public InstanceFunctions(Func<string, nint> lookup)
            {
                vkCreateDebugUtilsMessengerEXT = (delegate* unmanaged<VkInstance, VkDebugUtilsMessengerCreateInfoEXT*, VkAllocationCallbacks*, VkDebugUtilsMessengerEXT*, VkResult>)lookup("vkCreateDebugUtilsMessengerEXT");
                vkCreateDevice = (delegate* unmanaged<VkPhysicalDevice, VkDeviceCreateInfo*, VkAllocationCallbacks*, VkDevice*, VkResult>)lookup("vkCreateDevice");
                vkDestroyDebugUtilsMessengerEXT = (delegate* unmanaged<VkInstance, VkDebugUtilsMessengerEXT, VkAllocationCallbacks*, void>)lookup("vkDestroyDebugUtilsMessengerEXT");
                vkDestroyInstance = (delegate* unmanaged<VkInstance, VkAllocationCallbacks*, void>)lookup("vkDestroyInstance");
                vkDestroySurfaceKHR = (delegate* unmanaged<VkInstance, VkSurfaceKHR, VkAllocationCallbacks*, void>)lookup("vkDestroySurfaceKHR");
                vkEnumerateDeviceExtensionProperties = (delegate* unmanaged<VkPhysicalDevice, byte*, uint*, VkExtensionProperties*, VkResult>)lookup("vkEnumerateDeviceExtensionProperties");
                vkEnumeratePhysicalDevices = (delegate* unmanaged<VkInstance, uint*, VkPhysicalDevice*, VkResult>)lookup("vkEnumeratePhysicalDevices");
                vkGetInstanceProcAddr = (delegate* unmanaged<VkInstance, byte*, nint>)lookup("vkGetInstanceProcAddr");
                vkGetPhysicalDeviceFeatures2 = (delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceFeatures2*, void>)lookup("vkGetPhysicalDeviceFeatures2");
                vkGetPhysicalDeviceFormatProperties = (delegate* unmanaged<VkPhysicalDevice, VkFormat, VkFormatProperties*, void>)lookup("vkGetPhysicalDeviceFormatProperties");
                vkGetPhysicalDeviceImageFormatProperties2 = (delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceImageFormatInfo2*, VkImageFormatProperties2*, VkResult>)lookup("vkGetPhysicalDeviceImageFormatProperties2");
                vkGetPhysicalDeviceMemoryProperties = (delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceMemoryProperties*, void>)lookup("vkGetPhysicalDeviceMemoryProperties");
                vkGetPhysicalDeviceProperties = (delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceProperties*, void>)lookup("vkGetPhysicalDeviceProperties");
                vkGetPhysicalDeviceProperties2 = (delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceProperties2*, void>)lookup("vkGetPhysicalDeviceProperties2");
                vkGetPhysicalDeviceQueueFamilyProperties = (delegate* unmanaged<VkPhysicalDevice, uint*, VkQueueFamilyProperties*, void>)lookup("vkGetPhysicalDeviceQueueFamilyProperties");
                vkGetPhysicalDeviceSurfaceCapabilitiesKHR = (delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, VkSurfaceCapabilitiesKHR*, VkResult>)lookup("vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
                vkGetPhysicalDeviceSurfaceFormatsKHR = (delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, uint*, VkSurfaceFormatKHR*, VkResult>)lookup("vkGetPhysicalDeviceSurfaceFormatsKHR");
                vkGetPhysicalDeviceSurfacePresentModesKHR = (delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, uint*, VkPresentModeKHR*, VkResult>)lookup("vkGetPhysicalDeviceSurfacePresentModesKHR");
                vkGetPhysicalDeviceSurfaceSupportKHR = (delegate* unmanaged<VkPhysicalDevice, uint, VkSurfaceKHR, VkBool32*, VkResult>)lookup("vkGetPhysicalDeviceSurfaceSupportKHR");
            }
        }

        /// The functions of one device. One that the driver lacks is null.
        public sealed class DeviceFunctions
        {
            /// device, swapchain, timeout, semaphore, fence, pImageIndex
            public readonly delegate* unmanaged<VkDevice, VkSwapchainKHR, ulong, VkSemaphore, VkFence, uint*, VkResult> vkAcquireNextImageKHR;
            /// device, pAllocateInfo, pCommandBuffers
            public readonly delegate* unmanaged<VkDevice, VkCommandBufferAllocateInfo*, VkCommandBuffer*, VkResult> vkAllocateCommandBuffers;
            /// device, pAllocateInfo, pDescriptorSets
            public readonly delegate* unmanaged<VkDevice, VkDescriptorSetAllocateInfo*, VkDescriptorSet*, VkResult> vkAllocateDescriptorSets;
            /// device, pAllocateInfo, pAllocator, pMemory
            public readonly delegate* unmanaged<VkDevice, VkMemoryAllocateInfo*, VkAllocationCallbacks*, VkDeviceMemory*, VkResult> vkAllocateMemory;
            /// commandBuffer, pBeginInfo
            public readonly delegate* unmanaged<VkCommandBuffer, VkCommandBufferBeginInfo*, VkResult> vkBeginCommandBuffer;
            /// device, image, memory, memoryOffset
            public readonly delegate* unmanaged<VkDevice, VkImage, VkDeviceMemory, ulong, VkResult> vkBindImageMemory;
            /// commandBuffer, pRenderingInfo
            public readonly delegate* unmanaged<VkCommandBuffer, VkRenderingInfo*, void> vkCmdBeginRendering;
            /// commandBuffer, pipelineBindPoint, layout, firstSet, descriptorSetCount, pDescriptorSets, dynamicOffsetCount, pDynamicOffsets
            public readonly delegate* unmanaged<VkCommandBuffer, VkPipelineBindPoint, VkPipelineLayout, uint, uint, VkDescriptorSet*, uint, uint*, void> vkCmdBindDescriptorSets;
            /// commandBuffer, buffer, offset, indexType
            public readonly delegate* unmanaged<VkCommandBuffer, VkBuffer, ulong, VkIndexType, void> vkCmdBindIndexBuffer;
            /// commandBuffer, pipelineBindPoint, pipeline
            public readonly delegate* unmanaged<VkCommandBuffer, VkPipelineBindPoint, VkPipeline, void> vkCmdBindPipeline;
            /// commandBuffer, firstBinding, bindingCount, pBuffers, pOffsets
            public readonly delegate* unmanaged<VkCommandBuffer, uint, uint, VkBuffer*, ulong*, void> vkCmdBindVertexBuffers;
            /// commandBuffer, srcImage, srcImageLayout, dstImage, dstImageLayout, regionCount, pRegions, filter
            public readonly delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkImage, VkImageLayout, uint, VkImageBlit*, VkFilter, void> vkCmdBlitImage;
            /// commandBuffer, attachmentCount, pAttachments, rectCount, pRects
            public readonly delegate* unmanaged<VkCommandBuffer, uint, VkClearAttachment*, uint, VkClearRect*, void> vkCmdClearAttachments;
            /// commandBuffer, image, imageLayout, pColor, rangeCount, pRanges
            public readonly delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkClearColorValue*, uint, VkImageSubresourceRange*, void> vkCmdClearColorImage;
            /// commandBuffer, image, imageLayout, pDepthStencil, rangeCount, pRanges
            public readonly delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkClearDepthStencilValue*, uint, VkImageSubresourceRange*, void> vkCmdClearDepthStencilImage;
            /// commandBuffer, srcBuffer, dstBuffer, regionCount, pRegions
            public readonly delegate* unmanaged<VkCommandBuffer, VkBuffer, VkBuffer, uint, VkBufferCopy*, void> vkCmdCopyBuffer;
            /// commandBuffer, srcBuffer, dstImage, dstImageLayout, regionCount, pRegions
            public readonly delegate* unmanaged<VkCommandBuffer, VkBuffer, VkImage, VkImageLayout, uint, VkBufferImageCopy*, void> vkCmdCopyBufferToImage;
            /// commandBuffer, srcImage, srcImageLayout, dstImage, dstImageLayout, regionCount, pRegions
            public readonly delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkImage, VkImageLayout, uint, VkImageCopy*, void> vkCmdCopyImage;
            /// commandBuffer, srcImage, srcImageLayout, dstBuffer, regionCount, pRegions
            public readonly delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkBuffer, uint, VkBufferImageCopy*, void> vkCmdCopyImageToBuffer;
            /// commandBuffer, vertexCount, instanceCount, firstVertex, firstInstance
            public readonly delegate* unmanaged<VkCommandBuffer, uint, uint, uint, uint, void> vkCmdDraw;
            /// commandBuffer, indexCount, instanceCount, firstIndex, vertexOffset, firstInstance
            public readonly delegate* unmanaged<VkCommandBuffer, uint, uint, uint, int, uint, void> vkCmdDrawIndexed;
            /// commandBuffer
            public readonly delegate* unmanaged<VkCommandBuffer, void> vkCmdEndRendering;
            /// commandBuffer, pDependencyInfo
            public readonly delegate* unmanaged<VkCommandBuffer, VkDependencyInfo*, void> vkCmdPipelineBarrier2;
            /// commandBuffer, layout, stageFlags, offset, size, pValues
            public readonly delegate* unmanaged<VkCommandBuffer, VkPipelineLayout, VkShaderStageFlags, uint, uint, void*, void> vkCmdPushConstants;
            /// commandBuffer, pipelineBindPoint, layout, set, descriptorWriteCount, pDescriptorWrites
            public readonly delegate* unmanaged<VkCommandBuffer, VkPipelineBindPoint, VkPipelineLayout, uint, uint, VkWriteDescriptorSet*, void> vkCmdPushDescriptorSetKHR;
            /// commandBuffer, descriptorUpdateTemplate, layout, set, pData
            public readonly delegate* unmanaged<VkCommandBuffer, VkDescriptorUpdateTemplate, VkPipelineLayout, uint, void*, void> vkCmdPushDescriptorSetWithTemplateKHR;
            /// commandBuffer, queryPool, firstQuery, queryCount
            public readonly delegate* unmanaged<VkCommandBuffer, VkQueryPool, uint, uint, void> vkCmdResetQueryPool;
            /// commandBuffer, srcImage, srcImageLayout, dstImage, dstImageLayout, regionCount, pRegions
            public readonly delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkImage, VkImageLayout, uint, VkImageResolve*, void> vkCmdResolveImage;
            /// commandBuffer, firstScissor, scissorCount, pScissors
            public readonly delegate* unmanaged<VkCommandBuffer, uint, uint, VkRect2D*, void> vkCmdSetScissor;
            /// commandBuffer, firstViewport, viewportCount, pViewports
            public readonly delegate* unmanaged<VkCommandBuffer, uint, uint, VkViewport*, void> vkCmdSetViewport;
            /// commandBuffer, stage, queryPool, query
            public readonly delegate* unmanaged<VkCommandBuffer, VkPipelineStageFlags2, VkQueryPool, uint, void> vkCmdWriteTimestamp2;
            /// device, pCreateInfo, pAllocator, pCommandPool
            public readonly delegate* unmanaged<VkDevice, VkCommandPoolCreateInfo*, VkAllocationCallbacks*, VkCommandPool*, VkResult> vkCreateCommandPool;
            /// device, pCreateInfo, pAllocator, pDescriptorPool
            public readonly delegate* unmanaged<VkDevice, VkDescriptorPoolCreateInfo*, VkAllocationCallbacks*, VkDescriptorPool*, VkResult> vkCreateDescriptorPool;
            /// device, pCreateInfo, pAllocator, pSetLayout
            public readonly delegate* unmanaged<VkDevice, VkDescriptorSetLayoutCreateInfo*, VkAllocationCallbacks*, VkDescriptorSetLayout*, VkResult> vkCreateDescriptorSetLayout;
            /// device, pCreateInfo, pAllocator, pDescriptorUpdateTemplate
            public readonly delegate* unmanaged<VkDevice, VkDescriptorUpdateTemplateCreateInfo*, VkAllocationCallbacks*, VkDescriptorUpdateTemplate*, VkResult> vkCreateDescriptorUpdateTemplate;
            /// device, pCreateInfo, pAllocator, pFence
            public readonly delegate* unmanaged<VkDevice, VkFenceCreateInfo*, VkAllocationCallbacks*, VkFence*, VkResult> vkCreateFence;
            /// device, pipelineCache, createInfoCount, pCreateInfos, pAllocator, pPipelines
            public readonly delegate* unmanaged<VkDevice, VkPipelineCache, uint, VkGraphicsPipelineCreateInfo*, VkAllocationCallbacks*, VkPipeline*, VkResult> vkCreateGraphicsPipelines;
            /// device, pCreateInfo, pAllocator, pImage
            public readonly delegate* unmanaged<VkDevice, VkImageCreateInfo*, VkAllocationCallbacks*, VkImage*, VkResult> vkCreateImage;
            /// device, pCreateInfo, pAllocator, pView
            public readonly delegate* unmanaged<VkDevice, VkImageViewCreateInfo*, VkAllocationCallbacks*, VkImageView*, VkResult> vkCreateImageView;
            /// device, pCreateInfo, pAllocator, pPipelineCache
            public readonly delegate* unmanaged<VkDevice, VkPipelineCacheCreateInfo*, VkAllocationCallbacks*, VkPipelineCache*, VkResult> vkCreatePipelineCache;
            /// device, pCreateInfo, pAllocator, pPipelineLayout
            public readonly delegate* unmanaged<VkDevice, VkPipelineLayoutCreateInfo*, VkAllocationCallbacks*, VkPipelineLayout*, VkResult> vkCreatePipelineLayout;
            /// device, pCreateInfo, pAllocator, pQueryPool
            public readonly delegate* unmanaged<VkDevice, VkQueryPoolCreateInfo*, VkAllocationCallbacks*, VkQueryPool*, VkResult> vkCreateQueryPool;
            /// device, pCreateInfo, pAllocator, pSampler
            public readonly delegate* unmanaged<VkDevice, VkSamplerCreateInfo*, VkAllocationCallbacks*, VkSampler*, VkResult> vkCreateSampler;
            /// device, pCreateInfo, pAllocator, pSemaphore
            public readonly delegate* unmanaged<VkDevice, VkSemaphoreCreateInfo*, VkAllocationCallbacks*, VkSemaphore*, VkResult> vkCreateSemaphore;
            /// device, pCreateInfo, pAllocator, pShaderModule
            public readonly delegate* unmanaged<VkDevice, VkShaderModuleCreateInfo*, VkAllocationCallbacks*, VkShaderModule*, VkResult> vkCreateShaderModule;
            /// device, pCreateInfo, pAllocator, pSwapchain
            public readonly delegate* unmanaged<VkDevice, VkSwapchainCreateInfoKHR*, VkAllocationCallbacks*, VkSwapchainKHR*, VkResult> vkCreateSwapchainKHR;
            /// device, commandPool, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkCommandPool, VkAllocationCallbacks*, void> vkDestroyCommandPool;
            /// device, descriptorPool, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkDescriptorPool, VkAllocationCallbacks*, void> vkDestroyDescriptorPool;
            /// device, descriptorSetLayout, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkDescriptorSetLayout, VkAllocationCallbacks*, void> vkDestroyDescriptorSetLayout;
            /// device, descriptorUpdateTemplate, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkDescriptorUpdateTemplate, VkAllocationCallbacks*, void> vkDestroyDescriptorUpdateTemplate;
            /// device, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkAllocationCallbacks*, void> vkDestroyDevice;
            /// device, fence, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkFence, VkAllocationCallbacks*, void> vkDestroyFence;
            /// device, image, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkImage, VkAllocationCallbacks*, void> vkDestroyImage;
            /// device, imageView, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkImageView, VkAllocationCallbacks*, void> vkDestroyImageView;
            /// device, pipeline, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkPipeline, VkAllocationCallbacks*, void> vkDestroyPipeline;
            /// device, pipelineCache, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkPipelineCache, VkAllocationCallbacks*, void> vkDestroyPipelineCache;
            /// device, pipelineLayout, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkPipelineLayout, VkAllocationCallbacks*, void> vkDestroyPipelineLayout;
            /// device, queryPool, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkQueryPool, VkAllocationCallbacks*, void> vkDestroyQueryPool;
            /// device, sampler, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkSampler, VkAllocationCallbacks*, void> vkDestroySampler;
            /// device, semaphore, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkSemaphore, VkAllocationCallbacks*, void> vkDestroySemaphore;
            /// device, shaderModule, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkShaderModule, VkAllocationCallbacks*, void> vkDestroyShaderModule;
            /// device, swapchain, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkSwapchainKHR, VkAllocationCallbacks*, void> vkDestroySwapchainKHR;
            /// device
            public readonly delegate* unmanaged<VkDevice, VkResult> vkDeviceWaitIdle;
            /// commandBuffer
            public readonly delegate* unmanaged<VkCommandBuffer, VkResult> vkEndCommandBuffer;
            /// device, descriptorPool, descriptorSetCount, pDescriptorSets
            public readonly delegate* unmanaged<VkDevice, VkDescriptorPool, uint, VkDescriptorSet*, VkResult> vkFreeDescriptorSets;
            /// device, memory, pAllocator
            public readonly delegate* unmanaged<VkDevice, VkDeviceMemory, VkAllocationCallbacks*, void> vkFreeMemory;
            /// device, pFaultCounts, pFaultInfo
            public readonly delegate* unmanaged<VkDevice, VkDeviceFaultCountsEXT*, VkDeviceFaultInfoEXT*, VkResult> vkGetDeviceFaultInfoEXT;
            /// device, pName
            public readonly delegate* unmanaged<VkDevice, byte*, nint> vkGetDeviceProcAddr;
            /// device, queueFamilyIndex, queueIndex, pQueue
            public readonly delegate* unmanaged<VkDevice, uint, uint, VkQueue*, void> vkGetDeviceQueue;
            /// device, fence
            public readonly delegate* unmanaged<VkDevice, VkFence, VkResult> vkGetFenceStatus;
            /// device, pInfo, pMemoryRequirements
            public readonly delegate* unmanaged<VkDevice, VkImageMemoryRequirementsInfo2*, VkMemoryRequirements2*, void> vkGetImageMemoryRequirements2;
            /// device, pGetFdInfo, pFd
            public readonly delegate* unmanaged<VkDevice, VkMemoryGetFdInfoKHR*, int*, VkResult> vkGetMemoryFdKHR;
            /// device, handleType, handle, pMemoryWin32HandleProperties
            public readonly delegate* unmanaged<VkDevice, VkExternalMemoryHandleTypeFlags, nint, VkMemoryWin32HandlePropertiesKHR*, VkResult> vkGetMemoryWin32HandlePropertiesKHR;
            /// device, pipelineCache, pDataSize, pData
            public readonly delegate* unmanaged<VkDevice, VkPipelineCache, nuint*, void*, VkResult> vkGetPipelineCacheData;
            /// device, queryPool, firstQuery, queryCount, dataSize, pData, stride, flags
            public readonly delegate* unmanaged<VkDevice, VkQueryPool, uint, uint, nuint, void*, ulong, VkQueryResultFlags, VkResult> vkGetQueryPoolResults;
            /// device, pGetFdInfo, pFd
            public readonly delegate* unmanaged<VkDevice, VkSemaphoreGetFdInfoKHR*, int*, VkResult> vkGetSemaphoreFdKHR;
            /// device, swapchain, pSwapchainImageCount, pSwapchainImages
            public readonly delegate* unmanaged<VkDevice, VkSwapchainKHR, uint*, VkImage*, VkResult> vkGetSwapchainImagesKHR;
            /// device, pImportSemaphoreFdInfo
            public readonly delegate* unmanaged<VkDevice, VkImportSemaphoreFdInfoKHR*, VkResult> vkImportSemaphoreFdKHR;
            /// queue, pPresentInfo
            public readonly delegate* unmanaged<VkQueue, VkPresentInfoKHR*, VkResult> vkQueuePresentKHR;
            /// queue, submitCount, pSubmits, fence
            public readonly delegate* unmanaged<VkQueue, uint, VkSubmitInfo2*, VkFence, VkResult> vkQueueSubmit2;
            /// queue
            public readonly delegate* unmanaged<VkQueue, VkResult> vkQueueWaitIdle;
            /// commandBuffer, flags
            public readonly delegate* unmanaged<VkCommandBuffer, uint, VkResult> vkResetCommandBuffer;
            /// device, commandPool, flags
            public readonly delegate* unmanaged<VkDevice, VkCommandPool, uint, VkResult> vkResetCommandPool;
            /// device, descriptorPool, flags
            public readonly delegate* unmanaged<VkDevice, VkDescriptorPool, uint, VkResult> vkResetDescriptorPool;
            /// device, fenceCount, pFences
            public readonly delegate* unmanaged<VkDevice, uint, VkFence*, VkResult> vkResetFences;
            /// device, descriptorWriteCount, pDescriptorWrites, descriptorCopyCount, pDescriptorCopies
            public readonly delegate* unmanaged<VkDevice, uint, VkWriteDescriptorSet*, uint, VkCopyDescriptorSet*, void> vkUpdateDescriptorSets;
            /// device, fenceCount, pFences, waitAll, timeout
            public readonly delegate* unmanaged<VkDevice, uint, VkFence*, VkBool32, ulong, VkResult> vkWaitForFences;

            public DeviceFunctions(Func<string, nint> lookup)
            {
                vkAcquireNextImageKHR = (delegate* unmanaged<VkDevice, VkSwapchainKHR, ulong, VkSemaphore, VkFence, uint*, VkResult>)lookup("vkAcquireNextImageKHR");
                vkAllocateCommandBuffers = (delegate* unmanaged<VkDevice, VkCommandBufferAllocateInfo*, VkCommandBuffer*, VkResult>)lookup("vkAllocateCommandBuffers");
                vkAllocateDescriptorSets = (delegate* unmanaged<VkDevice, VkDescriptorSetAllocateInfo*, VkDescriptorSet*, VkResult>)lookup("vkAllocateDescriptorSets");
                vkAllocateMemory = (delegate* unmanaged<VkDevice, VkMemoryAllocateInfo*, VkAllocationCallbacks*, VkDeviceMemory*, VkResult>)lookup("vkAllocateMemory");
                vkBeginCommandBuffer = (delegate* unmanaged<VkCommandBuffer, VkCommandBufferBeginInfo*, VkResult>)lookup("vkBeginCommandBuffer");
                vkBindImageMemory = (delegate* unmanaged<VkDevice, VkImage, VkDeviceMemory, ulong, VkResult>)lookup("vkBindImageMemory");
                vkCmdBeginRendering = (delegate* unmanaged<VkCommandBuffer, VkRenderingInfo*, void>)lookup("vkCmdBeginRendering");
                vkCmdBindDescriptorSets = (delegate* unmanaged<VkCommandBuffer, VkPipelineBindPoint, VkPipelineLayout, uint, uint, VkDescriptorSet*, uint, uint*, void>)lookup("vkCmdBindDescriptorSets");
                vkCmdBindIndexBuffer = (delegate* unmanaged<VkCommandBuffer, VkBuffer, ulong, VkIndexType, void>)lookup("vkCmdBindIndexBuffer");
                vkCmdBindPipeline = (delegate* unmanaged<VkCommandBuffer, VkPipelineBindPoint, VkPipeline, void>)lookup("vkCmdBindPipeline");
                vkCmdBindVertexBuffers = (delegate* unmanaged<VkCommandBuffer, uint, uint, VkBuffer*, ulong*, void>)lookup("vkCmdBindVertexBuffers");
                vkCmdBlitImage = (delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkImage, VkImageLayout, uint, VkImageBlit*, VkFilter, void>)lookup("vkCmdBlitImage");
                vkCmdClearAttachments = (delegate* unmanaged<VkCommandBuffer, uint, VkClearAttachment*, uint, VkClearRect*, void>)lookup("vkCmdClearAttachments");
                vkCmdClearColorImage = (delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkClearColorValue*, uint, VkImageSubresourceRange*, void>)lookup("vkCmdClearColorImage");
                vkCmdClearDepthStencilImage = (delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkClearDepthStencilValue*, uint, VkImageSubresourceRange*, void>)lookup("vkCmdClearDepthStencilImage");
                vkCmdCopyBuffer = (delegate* unmanaged<VkCommandBuffer, VkBuffer, VkBuffer, uint, VkBufferCopy*, void>)lookup("vkCmdCopyBuffer");
                vkCmdCopyBufferToImage = (delegate* unmanaged<VkCommandBuffer, VkBuffer, VkImage, VkImageLayout, uint, VkBufferImageCopy*, void>)lookup("vkCmdCopyBufferToImage");
                vkCmdCopyImage = (delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkImage, VkImageLayout, uint, VkImageCopy*, void>)lookup("vkCmdCopyImage");
                vkCmdCopyImageToBuffer = (delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkBuffer, uint, VkBufferImageCopy*, void>)lookup("vkCmdCopyImageToBuffer");
                vkCmdDraw = (delegate* unmanaged<VkCommandBuffer, uint, uint, uint, uint, void>)lookup("vkCmdDraw");
                vkCmdDrawIndexed = (delegate* unmanaged<VkCommandBuffer, uint, uint, uint, int, uint, void>)lookup("vkCmdDrawIndexed");
                vkCmdEndRendering = (delegate* unmanaged<VkCommandBuffer, void>)lookup("vkCmdEndRendering");
                vkCmdPipelineBarrier2 = (delegate* unmanaged<VkCommandBuffer, VkDependencyInfo*, void>)lookup("vkCmdPipelineBarrier2");
                vkCmdPushConstants = (delegate* unmanaged<VkCommandBuffer, VkPipelineLayout, VkShaderStageFlags, uint, uint, void*, void>)lookup("vkCmdPushConstants");
                vkCmdPushDescriptorSetKHR = (delegate* unmanaged<VkCommandBuffer, VkPipelineBindPoint, VkPipelineLayout, uint, uint, VkWriteDescriptorSet*, void>)lookup("vkCmdPushDescriptorSetKHR");
                vkCmdPushDescriptorSetWithTemplateKHR = (delegate* unmanaged<VkCommandBuffer, VkDescriptorUpdateTemplate, VkPipelineLayout, uint, void*, void>)lookup("vkCmdPushDescriptorSetWithTemplateKHR");
                vkCmdResetQueryPool = (delegate* unmanaged<VkCommandBuffer, VkQueryPool, uint, uint, void>)lookup("vkCmdResetQueryPool");
                vkCmdResolveImage = (delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkImage, VkImageLayout, uint, VkImageResolve*, void>)lookup("vkCmdResolveImage");
                vkCmdSetScissor = (delegate* unmanaged<VkCommandBuffer, uint, uint, VkRect2D*, void>)lookup("vkCmdSetScissor");
                vkCmdSetViewport = (delegate* unmanaged<VkCommandBuffer, uint, uint, VkViewport*, void>)lookup("vkCmdSetViewport");
                vkCmdWriteTimestamp2 = (delegate* unmanaged<VkCommandBuffer, VkPipelineStageFlags2, VkQueryPool, uint, void>)lookup("vkCmdWriteTimestamp2");
                vkCreateCommandPool = (delegate* unmanaged<VkDevice, VkCommandPoolCreateInfo*, VkAllocationCallbacks*, VkCommandPool*, VkResult>)lookup("vkCreateCommandPool");
                vkCreateDescriptorPool = (delegate* unmanaged<VkDevice, VkDescriptorPoolCreateInfo*, VkAllocationCallbacks*, VkDescriptorPool*, VkResult>)lookup("vkCreateDescriptorPool");
                vkCreateDescriptorSetLayout = (delegate* unmanaged<VkDevice, VkDescriptorSetLayoutCreateInfo*, VkAllocationCallbacks*, VkDescriptorSetLayout*, VkResult>)lookup("vkCreateDescriptorSetLayout");
                vkCreateDescriptorUpdateTemplate = (delegate* unmanaged<VkDevice, VkDescriptorUpdateTemplateCreateInfo*, VkAllocationCallbacks*, VkDescriptorUpdateTemplate*, VkResult>)lookup("vkCreateDescriptorUpdateTemplate");
                vkCreateFence = (delegate* unmanaged<VkDevice, VkFenceCreateInfo*, VkAllocationCallbacks*, VkFence*, VkResult>)lookup("vkCreateFence");
                vkCreateGraphicsPipelines = (delegate* unmanaged<VkDevice, VkPipelineCache, uint, VkGraphicsPipelineCreateInfo*, VkAllocationCallbacks*, VkPipeline*, VkResult>)lookup("vkCreateGraphicsPipelines");
                vkCreateImage = (delegate* unmanaged<VkDevice, VkImageCreateInfo*, VkAllocationCallbacks*, VkImage*, VkResult>)lookup("vkCreateImage");
                vkCreateImageView = (delegate* unmanaged<VkDevice, VkImageViewCreateInfo*, VkAllocationCallbacks*, VkImageView*, VkResult>)lookup("vkCreateImageView");
                vkCreatePipelineCache = (delegate* unmanaged<VkDevice, VkPipelineCacheCreateInfo*, VkAllocationCallbacks*, VkPipelineCache*, VkResult>)lookup("vkCreatePipelineCache");
                vkCreatePipelineLayout = (delegate* unmanaged<VkDevice, VkPipelineLayoutCreateInfo*, VkAllocationCallbacks*, VkPipelineLayout*, VkResult>)lookup("vkCreatePipelineLayout");
                vkCreateQueryPool = (delegate* unmanaged<VkDevice, VkQueryPoolCreateInfo*, VkAllocationCallbacks*, VkQueryPool*, VkResult>)lookup("vkCreateQueryPool");
                vkCreateSampler = (delegate* unmanaged<VkDevice, VkSamplerCreateInfo*, VkAllocationCallbacks*, VkSampler*, VkResult>)lookup("vkCreateSampler");
                vkCreateSemaphore = (delegate* unmanaged<VkDevice, VkSemaphoreCreateInfo*, VkAllocationCallbacks*, VkSemaphore*, VkResult>)lookup("vkCreateSemaphore");
                vkCreateShaderModule = (delegate* unmanaged<VkDevice, VkShaderModuleCreateInfo*, VkAllocationCallbacks*, VkShaderModule*, VkResult>)lookup("vkCreateShaderModule");
                vkCreateSwapchainKHR = (delegate* unmanaged<VkDevice, VkSwapchainCreateInfoKHR*, VkAllocationCallbacks*, VkSwapchainKHR*, VkResult>)lookup("vkCreateSwapchainKHR");
                vkDestroyCommandPool = (delegate* unmanaged<VkDevice, VkCommandPool, VkAllocationCallbacks*, void>)lookup("vkDestroyCommandPool");
                vkDestroyDescriptorPool = (delegate* unmanaged<VkDevice, VkDescriptorPool, VkAllocationCallbacks*, void>)lookup("vkDestroyDescriptorPool");
                vkDestroyDescriptorSetLayout = (delegate* unmanaged<VkDevice, VkDescriptorSetLayout, VkAllocationCallbacks*, void>)lookup("vkDestroyDescriptorSetLayout");
                vkDestroyDescriptorUpdateTemplate = (delegate* unmanaged<VkDevice, VkDescriptorUpdateTemplate, VkAllocationCallbacks*, void>)lookup("vkDestroyDescriptorUpdateTemplate");
                vkDestroyDevice = (delegate* unmanaged<VkDevice, VkAllocationCallbacks*, void>)lookup("vkDestroyDevice");
                vkDestroyFence = (delegate* unmanaged<VkDevice, VkFence, VkAllocationCallbacks*, void>)lookup("vkDestroyFence");
                vkDestroyImage = (delegate* unmanaged<VkDevice, VkImage, VkAllocationCallbacks*, void>)lookup("vkDestroyImage");
                vkDestroyImageView = (delegate* unmanaged<VkDevice, VkImageView, VkAllocationCallbacks*, void>)lookup("vkDestroyImageView");
                vkDestroyPipeline = (delegate* unmanaged<VkDevice, VkPipeline, VkAllocationCallbacks*, void>)lookup("vkDestroyPipeline");
                vkDestroyPipelineCache = (delegate* unmanaged<VkDevice, VkPipelineCache, VkAllocationCallbacks*, void>)lookup("vkDestroyPipelineCache");
                vkDestroyPipelineLayout = (delegate* unmanaged<VkDevice, VkPipelineLayout, VkAllocationCallbacks*, void>)lookup("vkDestroyPipelineLayout");
                vkDestroyQueryPool = (delegate* unmanaged<VkDevice, VkQueryPool, VkAllocationCallbacks*, void>)lookup("vkDestroyQueryPool");
                vkDestroySampler = (delegate* unmanaged<VkDevice, VkSampler, VkAllocationCallbacks*, void>)lookup("vkDestroySampler");
                vkDestroySemaphore = (delegate* unmanaged<VkDevice, VkSemaphore, VkAllocationCallbacks*, void>)lookup("vkDestroySemaphore");
                vkDestroyShaderModule = (delegate* unmanaged<VkDevice, VkShaderModule, VkAllocationCallbacks*, void>)lookup("vkDestroyShaderModule");
                vkDestroySwapchainKHR = (delegate* unmanaged<VkDevice, VkSwapchainKHR, VkAllocationCallbacks*, void>)lookup("vkDestroySwapchainKHR");
                vkDeviceWaitIdle = (delegate* unmanaged<VkDevice, VkResult>)lookup("vkDeviceWaitIdle");
                vkEndCommandBuffer = (delegate* unmanaged<VkCommandBuffer, VkResult>)lookup("vkEndCommandBuffer");
                vkFreeDescriptorSets = (delegate* unmanaged<VkDevice, VkDescriptorPool, uint, VkDescriptorSet*, VkResult>)lookup("vkFreeDescriptorSets");
                vkFreeMemory = (delegate* unmanaged<VkDevice, VkDeviceMemory, VkAllocationCallbacks*, void>)lookup("vkFreeMemory");
                vkGetDeviceFaultInfoEXT = (delegate* unmanaged<VkDevice, VkDeviceFaultCountsEXT*, VkDeviceFaultInfoEXT*, VkResult>)lookup("vkGetDeviceFaultInfoEXT");
                vkGetDeviceProcAddr = (delegate* unmanaged<VkDevice, byte*, nint>)lookup("vkGetDeviceProcAddr");
                vkGetDeviceQueue = (delegate* unmanaged<VkDevice, uint, uint, VkQueue*, void>)lookup("vkGetDeviceQueue");
                vkGetFenceStatus = (delegate* unmanaged<VkDevice, VkFence, VkResult>)lookup("vkGetFenceStatus");
                vkGetImageMemoryRequirements2 = (delegate* unmanaged<VkDevice, VkImageMemoryRequirementsInfo2*, VkMemoryRequirements2*, void>)lookup("vkGetImageMemoryRequirements2");
                vkGetMemoryFdKHR = (delegate* unmanaged<VkDevice, VkMemoryGetFdInfoKHR*, int*, VkResult>)lookup("vkGetMemoryFdKHR");
                vkGetMemoryWin32HandlePropertiesKHR = (delegate* unmanaged<VkDevice, VkExternalMemoryHandleTypeFlags, nint, VkMemoryWin32HandlePropertiesKHR*, VkResult>)lookup("vkGetMemoryWin32HandlePropertiesKHR");
                vkGetPipelineCacheData = (delegate* unmanaged<VkDevice, VkPipelineCache, nuint*, void*, VkResult>)lookup("vkGetPipelineCacheData");
                vkGetQueryPoolResults = (delegate* unmanaged<VkDevice, VkQueryPool, uint, uint, nuint, void*, ulong, VkQueryResultFlags, VkResult>)lookup("vkGetQueryPoolResults");
                vkGetSemaphoreFdKHR = (delegate* unmanaged<VkDevice, VkSemaphoreGetFdInfoKHR*, int*, VkResult>)lookup("vkGetSemaphoreFdKHR");
                vkGetSwapchainImagesKHR = (delegate* unmanaged<VkDevice, VkSwapchainKHR, uint*, VkImage*, VkResult>)lookup("vkGetSwapchainImagesKHR");
                vkImportSemaphoreFdKHR = (delegate* unmanaged<VkDevice, VkImportSemaphoreFdInfoKHR*, VkResult>)lookup("vkImportSemaphoreFdKHR");
                vkQueuePresentKHR = (delegate* unmanaged<VkQueue, VkPresentInfoKHR*, VkResult>)lookup("vkQueuePresentKHR");
                vkQueueSubmit2 = (delegate* unmanaged<VkQueue, uint, VkSubmitInfo2*, VkFence, VkResult>)lookup("vkQueueSubmit2");
                vkQueueWaitIdle = (delegate* unmanaged<VkQueue, VkResult>)lookup("vkQueueWaitIdle");
                vkResetCommandBuffer = (delegate* unmanaged<VkCommandBuffer, uint, VkResult>)lookup("vkResetCommandBuffer");
                vkResetCommandPool = (delegate* unmanaged<VkDevice, VkCommandPool, uint, VkResult>)lookup("vkResetCommandPool");
                vkResetDescriptorPool = (delegate* unmanaged<VkDevice, VkDescriptorPool, uint, VkResult>)lookup("vkResetDescriptorPool");
                vkResetFences = (delegate* unmanaged<VkDevice, uint, VkFence*, VkResult>)lookup("vkResetFences");
                vkUpdateDescriptorSets = (delegate* unmanaged<VkDevice, uint, VkWriteDescriptorSet*, uint, VkCopyDescriptorSet*, void>)lookup("vkUpdateDescriptorSets");
                vkWaitForFences = (delegate* unmanaged<VkDevice, uint, VkFence*, VkBool32, ulong, VkResult>)lookup("vkWaitForFences");
            }
        }
    }
}
