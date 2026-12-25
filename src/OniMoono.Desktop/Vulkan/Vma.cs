using System.Runtime.InteropServices;
using static OniMoono.Desktop.Vulkan.Vk;
using OniMoono.Desktop.D3d11;

namespace OniMoono.Desktop.Vulkan
{
    /// What we use of the Vulkan Memory Allocator's C API (the library file is BRUTAL's build of
    /// it, on Windows ours), under its C names: declared from vk_mem_alloc.h and checked against it
    /// by scripts/c-header-check.sh. An allocator, an allocation and Vulkan's own objects are
    /// addresses; sizes are in bytes.
    ///
    /// BRUTAL's library is of about version 3.4.0, though its notice names an older commit; the
    /// vma.dll we build for Windows is of that commit, whose VulkanFunctions and
    /// AllocationCreateInfo end before the last field of ours. We leave those fields 0.
    [NotNative("the Vulkan Memory Allocator's functions and structs; vk_mem_alloc.h is not in the Windows SDK, and scripts/c-header-check.sh checks each against it")]
    internal static unsafe class Vma
    {
        const string Lib = "vma";

        // AllocatorCreateInfo.flags
        public const uint AllocatorCreateExtMemoryBudgetBit = 0x8, AllocatorCreateExtMemoryPriorityBit = 0x40;

        // AllocationCreateInfo.flags
        public const uint AllocationCreateDedicatedMemoryBit = 0x1, AllocationCreateMappedBit = 0x4, AllocationCreateHostAccessSequentialWriteBit = 0x400,
            AllocationCreateHostAccessRandomBit = 0x800, AllocationCreateHostAccessAllowTransferInsteadBit = 0x1000;

        // AllocationCreateInfo.usage
        public const int MemoryUsageAuto = 7, MemoryUsageAutoPreferDevice = 8, MemoryUsageAutoPreferHost = 9;

        public struct AllocatorCreateInfo
        {
            public uint flags;
            public nint physicalDevice, device;
            public ulong preferredLargeHeapBlockSize;
            public nint pAllocationCallbacks, pDeviceMemoryCallbacks;
            /// One for each memory heap (~0: none), or null.
            public ulong* pHeapSizeLimit;
            public VulkanFunctions* pVulkanFunctions;
            public nint instance;
            public uint vulkanApiVersion;
            public nint pTypeExternalMemoryHandleTypes;
        }

        /// The library is built to load what it needs through the first two (its
        /// VMA_DYNAMIC_VULKAN_FUNCTIONS); the others stay null.
        public struct VulkanFunctions
        {
            public nint vkGetInstanceProcAddr, vkGetDeviceProcAddr;
            public nint vkGetPhysicalDeviceProperties, vkGetPhysicalDeviceMemoryProperties, vkAllocateMemory, vkFreeMemory, vkMapMemory, vkUnmapMemory,
                vkFlushMappedMemoryRanges, vkInvalidateMappedMemoryRanges, vkBindBufferMemory, vkBindImageMemory, vkGetBufferMemoryRequirements,
                vkGetImageMemoryRequirements, vkCreateBuffer, vkDestroyBuffer, vkCreateImage, vkDestroyImage, vkCmdCopyBuffer, vkGetBufferMemoryRequirements2KHR,
                vkGetImageMemoryRequirements2KHR, vkBindBufferMemory2KHR, vkBindImageMemory2KHR, vkGetPhysicalDeviceMemoryProperties2KHR,
                vkGetDeviceBufferMemoryRequirements, vkGetDeviceImageMemoryRequirements, vkGetMemoryWin32HandleKHR,
                vkGetPhysicalDeviceProperties2KHR;
        }

        public struct AllocationCreateInfo
        {
            public uint flags;
            public int usage;
            public uint requiredFlags, preferredFlags, memoryTypeBits;
            public nint pool, pUserData;
            /// 0 to 1: of memory of its own, with AllocatorCreateExtMemoryPriorityBit.
            public float priority;
            public ulong minAlignment;
        }

        public struct AllocationInfo
        {
            public uint memoryType;
            public nint deviceMemory;
            public ulong offset, size;
            /// The host's address of it with AllocationCreateMappedBit, else null.
            public void* pMappedData;
            public nint pUserData, pName;
        }

        public struct Statistics
        {
            public uint blockCount, allocationCount;
            public ulong blockBytes, allocationBytes;
        }

        public struct Budget
        {
            public Statistics statistics;
            public ulong usage, budget;
        }

        [DllImport(Lib)] public static extern VkResult vmaCreateAllocator(AllocatorCreateInfo* info, nint* allocator);
        [DllImport(Lib)] public static extern void vmaDestroyAllocator(nint allocator);

        /// `budgets`: one for each of the device's memory heaps.
        [DllImport(Lib)] public static extern void vmaGetHeapBudgets(nint allocator, Budget* budgets);

        [DllImport(Lib)]
        public static extern VkResult vmaCreateBuffer(nint allocator, VkBufferCreateInfo* bufferInfo, AllocationCreateInfo* allocationInfo, VkBuffer* buffer, nint* allocation, AllocationInfo* made);

        [DllImport(Lib)] public static extern void vmaDestroyBuffer(nint allocator, VkBuffer buffer, nint allocation);

        [DllImport(Lib)]
        public static extern VkResult vmaCreateImage(nint allocator, VkImageCreateInfo* imageInfo, AllocationCreateInfo* allocationInfo, VkImage* image, nint* allocation, AllocationInfo* made);

        [DllImport(Lib)] public static extern void vmaDestroyImage(nint allocator, VkImage image, nint allocation);
        [DllImport(Lib)] public static extern VkResult vmaFlushAllocation(nint allocator, nint allocation, ulong offset, ulong size);
        [DllImport(Lib)] public static extern VkResult vmaInvalidateAllocation(nint allocator, nint allocation, ulong offset, ulong size);
    }
}
