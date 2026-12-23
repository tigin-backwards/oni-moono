using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using OniMoono.Desktop.Vulkan;
using Xunit;

namespace OniMoono.Tests
{
    /// What our Vulkan device relies on in the binding beyond the calls it forwards
    /// (docs/research/own-bindings-behavior.md, "Vulkan"). The device is a software one (Mesa's
    /// lavapipe), else the tests are skipped. A driver's rare answers (errors, a slow submit) come
    /// from functions of the test's put in the device's function table.
    public unsafe class BindingVulkanTests : IDisposable
    {
        const string Swapchain = "VK_KHR_swapchain";
        readonly Instance instance;
        readonly PhysicalDevice physical;
        readonly Device device;
        readonly int family;

        public BindingVulkanTests()
        {
            if (!VkContext.LoaderPresent(out var detail)) Assert.Skip("no Vulkan loader: " + detail);
            instance = Vulkan.CreateInstance(new Instance.CreateInfo
            {
                AppInfo = new VkApplicationInfo { ApiVersion = VkContext.RequiredApi }, EnabledExtensions = [], EnabledLayers = [],
            });
            physical = instance.PhysicalDevices.FirstOrDefault(p => p.GetProperties().DeviceType == VkPhysicalDeviceType.Cpu);
            if (physical == null)
            {
                instance.Dispose();
                Assert.Skip("no software Vulkan device (Mesa's lavapipe)");
            }
            family = physical.GetFirstQueueFamilyWithFlag(VkQueueFlags.GraphicsBit);
            device = NewDevice([Swapchain]);
        }

        Device NewDevice(HashSet<string> extensions)
        {
            float priority = 1f;
            var queue = new VkDeviceQueueCreateInfo { QueueFamilyIndex = family, QueueCount = 1, QueuePriorities = &priority };
            return physical.CreateDevice(new Device.CreateInfo { Extensions = extensions, QueueCreateInfos = new ReadOnlySpan<VkDeviceQueueCreateInfo>(&queue, 1) });
        }

        public void Dispose()
        {
            device?.Dispose();
            if (physical != null) instance.Dispose();
        }

        // ----- The queue's lock -----

        static int inside, most, calls;

        static VkResult Slowly()
        {
            int now = Interlocked.Increment(ref inside);
            InterlockedMax(ref most, now);
            Interlocked.Increment(ref calls);
            Thread.Sleep(5);
            Interlocked.Decrement(ref inside);
            return VkResult.Success;
        }

        static void InterlockedMax(ref int to, int value)
        {
            for (int old = to; old < value; old = to)
                if (Interlocked.CompareExchange(ref to, value, old) == old) return;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static VkResult SlowSubmit(VkQueue queue, int count, VkSubmitInfo2* submits, VkFence fence) => Slowly();

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static VkResult SlowPresent(VkQueue queue, VkPresentInfoKHR* info) => Slowly();

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static VkResult SlowWait(VkQueue queue) => Slowly();

        /// The render thread, the presenter's and the loading animation's use one queue; Vulkan
        /// wants its host access externally synchronized, which is left to the queue object.
        [Fact]
        public void A_queue_lets_one_thread_in_at_a_time()
        {
            device.PInvoke.vkQueueSubmit2 = new(&SlowSubmit);
            device.PInvoke.vkQueuePresentKHR = new(&SlowPresent);
            device.PInvoke.vkQueueWaitIdle = new(&SlowWait);
            inside = most = calls = 0;
            using var start = new Barrier(3);
            Action[] uses =
            [
                () =>
                {
                    var submit = new VkSubmitInfo2();
                    device.GetQueue(family, 0).Submit2(new Span<VkSubmitInfo2>(ref submit), default);
                },
                () => device.GetQueue(family, 0).PresentKHR(new VkPresentInfoKHR()),
                () => device.GetQueue(family, 0).WaitIdle(),
            ];
            device.GetQueue(family, 0); // (made here: the lookup itself is not for several threads)
            var threads = uses.Select(use => new Thread(() =>
            {
                start.SignalAndWait();
                for (int i = 0; i < 20; i++) use();
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());
            Assert.Equal(60, calls);
            Assert.Equal(1, most);
        }

        [Fact]
        public void A_queue_is_one_object() => Assert.Same(device.GetQueue(family, 0), device.GetQueue(family, 0));

        // ----- Results -----

        static VkResult answer;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static VkResult AnswerPresent(VkQueue queue, VkPresentInfoKHR* info) => answer;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static VkResult AnswerFence(Brutal.VulkanApi.VkDevice handle, VkFenceCreateInfo* info, VkAllocationCallbacks* allocator, VkFence* fence) => answer;

        /// VkPresenter makes the swapchain again on OUT_OF_DATE (thrown) and SUBOPTIMAL (returned).
        [Fact]
        public void Errors_throw_with_their_code_and_other_results_are_returned()
        {
            device.PInvoke.vkQueuePresentKHR = new(&AnswerPresent);
            var queue = device.GetQueue(family, 0);
            foreach (var result in new[] { VkResult.Success, VkResult.SuboptimalKHR })
            {
                answer = result;
                Assert.Equal(result, queue.PresentKHR(new VkPresentInfoKHR()));
            }
            foreach (var result in new[] { VkResult.ErrorOutOfDateKHR, VkResult.ErrorSurfaceLostKHR, VkResult.ErrorDeviceLost, VkResult.ErrorOutOfDeviceMemory })
            {
                answer = result;
                Assert.Equal(result, Assert.Throws<VkResultError>(() => { queue.PresentKHR(new VkPresentInfoKHR()); }).Result);
            }
            // The next use still gets in: a thrown error gives the lock back.
            answer = VkResult.Success;
            var other = new Thread(() => queue.PresentKHR(new VkPresentInfoKHR()));
            other.Start();
            Assert.True(other.Join(5000));
        }

        [Fact]
        public void A_failed_create_throws()
        {
            var real = device.PInvoke.vkCreateFence;
            device.PInvoke.vkCreateFence = new(&AnswerFence);
            answer = VkResult.ErrorOutOfHostMemory;
            Assert.Equal(answer, Assert.Throws<VkResultError>(() => { VkDeviceExtensions.CreateFence(device, new VkFenceCreateInfo(), null); }).Result);
            device.PInvoke.vkCreateFence = real;
            var fence = VkDeviceExtensions.CreateFence(device, new VkFenceCreateInfo(), null);
            Assert.False(fence.IsNull());
            VkDeviceExtensions.DestroyFence(device, fence, null);
        }

        // ----- Creation from names, enumeration -----

        [Fact]
        public void Names_reach_the_loader_and_the_driver()
        {
            var layer = Assert.Throws<VkResultError>(() => Vulkan.CreateInstance(new Instance.CreateInfo
            {
                AppInfo = new VkApplicationInfo { ApiVersion = VkContext.RequiredApi }, EnabledExtensions = [], EnabledLayers = ["VK_LAYER_MOONO_none"],
            }));
            Assert.Equal(VkResult.ErrorLayerNotPresent, layer.Result);
            var extension = Assert.Throws<VkResultError>(() => NewDevice(["VK_MOONO_none", Swapchain]));
            Assert.Equal(VkResult.ErrorExtensionNotPresent, extension.Result);
            // Several, of different lengths: each terminated, the last one as well.
            using var two = NewDevice([Swapchain, "VK_KHR_push_descriptor"]);
            Assert.True(two.PInvoke.vkCreateSwapchainKHR.Invoke != null);
            Assert.True(two.PInvoke.vkCmdPushDescriptorSetKHR.Invoke != null);
            Assert.Equal([Swapchain, "VK_KHR_push_descriptor"], two.EnabledExtensions);
        }

        [Fact]
        public void Extensions_are_found_by_their_whole_name()
        {
            string whole = Swapchain, part = Swapchain[..^1];
            Assert.True(physical.SupportsExtension(whole));
            Assert.True(physical.SupportsExtension("VK_KHR_swapchain"u8));
            Assert.False(physical.SupportsExtension(part));
            Assert.False(physical.SupportsExtension("VK_KHR_swapchai"u8));
            Assert.False(physical.SupportsExtension("VK_KHR_swapchain_"u8));
        }

        [Fact]
        public void A_queue_family_nobody_has_is_minus_one()
        {
            Assert.Equal(0, family);
            Assert.Equal(-1, physical.GetFirstQueueFamilyWithFlag((VkQueueFlags)0x40000000));
        }

        /// Count, then write as many as the span holds, no more.
        [Fact]
        public void Enumeration_writes_what_fits_and_says_when_that_is_not_all()
        {
            int count = Vulkan.EnumerateInstanceExtensionProperties_Count(default);
            Assert.True(count > 1);
            var all = new VkExtensionProperties[count + 1];
            all[count - 1].SpecVersion = all[count].SpecVersion = -7;
            Assert.Equal(VkResult.Incomplete, Vulkan.EnumerateInstanceExtensionProperties_Write(default, all.AsSpan(0, count - 1)));
            Assert.Equal(-7, all[count - 1].SpecVersion);
            Assert.Equal(VkResult.Success, Vulkan.EnumerateInstanceExtensionProperties_Write(default, all.AsSpan(0, count)));
            Assert.NotEqual(-7, all[count - 1].SpecVersion);
            Assert.Equal(-7, all[count].SpecVersion);
        }

        // ----- VMA -----

        /// The allocator loads its functions through the binding (we give it none), and a failed
        /// allocation is a result, not an exception: VkFrames and VkImages read it.
        [Fact]
        public void The_allocator_is_given_its_functions_and_returns_its_failures()
        {
            var allocator = device.CreateVmaAllocator(new VmaAllocatorCreateInfo { PhysicalDevice = physical, Device = device, VulkanApiVersion = (uint)VkContext.RequiredApi });
            try
            {
                var use = new VmaAllocationCreateInfo { Usage = VmaMemoryUsage.Auto };
                var small = new VkBufferCreateInfo { Size = (Brutal.ByteSize64)4096, Usage = VkBufferUsageFlags.TransferDstBit };
                Assert.Equal(VkResult.Success, allocator.CreateBuffer(small, use, out var buffer, out var allocation, out _));
                Assert.False(buffer.IsNull());
                allocator.DestroyBuffer(buffer, allocation);
                var huge = new VkBufferCreateInfo { Size = (Brutal.ByteSize64)(1L << 50), Usage = VkBufferUsageFlags.TransferDstBit };
                Assert.True(allocator.CreateBuffer(huge, use, out _, out _, out _) < 0);
            }
            finally
            {
                device.DestroyVmaAllocator(allocator);
            }
        }

        /// The heap's limit goes in and its budget and use come out (VkContext's heap-limit fault,
        /// its budget and room checks): without the driver's figures VMA counts its own, and lets
        /// 80 % of a heap be used.
        [Fact]
        public void The_allocators_heap_limits_and_budgets_are_the_heaps()
        {
            var memory = physical.GetMemoryProperties();
            var limits = stackalloc Brutal.ByteSize[memory.MemoryHeapCount];
            for (int i = 0; i < memory.MemoryHeapCount; i++) limits[i] = (Brutal.ByteSize)(100_000_000ul * (ulong)(i + 1));
            var allocator = device.CreateVmaAllocator(new VmaAllocatorCreateInfo
            {
                PhysicalDevice = physical, Device = device, VulkanApiVersion = (uint)VkContext.RequiredApi, PHeapSizeLimit = limits,
            });
            try
            {
                var use = new VmaAllocationCreateInfo { Usage = VmaMemoryUsage.Auto, Flags = VmaAllocationCreateFlags.DedicatedMemoryBit };
                var info = new VkBufferCreateInfo { Size = (Brutal.ByteSize64)1_000_000, Usage = VkBufferUsageFlags.TransferDstBit };
                Assert.Equal(VkResult.Success, allocator.CreateBuffer(info, use, out var buffer, out var allocation, out var got));
                int heap = memory.MemoryTypes[(int)got.MemoryType].HeapIndex;
                var budgets = new VmaBudget[memory.MemoryHeapCount];
                allocator.GetHeapBudgets(budgets);
                for (int i = 0; i < budgets.Length; i++)
                {
                    ulong size = i == heap ? (ulong)got.Size.Value : 0;
                    Assert.Equal(80_000_000ul * (ulong)(i + 1), (ulong)budgets[i].Budget.Value);
                    Assert.Equal(size, (ulong)budgets[i].Usage.Value);
                    Assert.Equal((i == heap ? 1u : 0u, i == heap ? 1u : 0u, size, size), (budgets[i].Statistics.BlockCount, budgets[i].Statistics.AllocationCount,
                        (ulong)budgets[i].Statistics.BlockBytes.Value, (ulong)budgets[i].Statistics.AllocationBytes.Value));
                }
                allocator.DestroyBuffer(buffer, allocation);
            }
            finally
            {
                device.DestroyVmaAllocator(allocator);
            }
        }

        // ----- Structs -----

        static uint SType<T>(T value) where T : unmanaged => *(uint*)&value;

        /// Values from the Vulkan specification (VkStructureType).
        [Fact]
        public void New_structs_name_their_type()
        {
            Assert.Equal(0u, SType(new VkApplicationInfo()));
            Assert.Equal(8u, SType(new VkFenceCreateInfo()));
            Assert.Equal(14u, SType(new VkImageCreateInfo()));
            Assert.Equal(28u, SType(new VkGraphicsPipelineCreateInfo()));
            Assert.Equal(35u, SType(new VkWriteDescriptorSet()));
            Assert.Equal(1000001000u, SType(new VkSwapchainCreateInfoKHR()));
            Assert.Equal(1000001001u, SType(new VkPresentInfoKHR()));
            Assert.Equal(1000044002u, SType(new VkPipelineRenderingCreateInfo()));
            Assert.Equal(1000314002u, SType(new VkImageMemoryBarrier2()));
            Assert.Equal(1000314004u, SType(new VkSubmitInfo2()));
        }

        /// Our object initializers name the fields that are not zero: the rest must be.
        [Fact]
        public void New_structs_are_zero_but_for_their_type()
        {
            int typed = 0;
            foreach (var type in typeof(VkSubmitInfo2).Assembly.GetTypes().Where(t => t.IsValueType && !t.IsEnum && !t.IsGenericType && !t.IsNested && t.Name.StartsWith("Vk", StringComparison.Ordinal)))
            {
                var sType = type.GetField("sType", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (type.GetConstructor(Type.EmptyTypes) == null) continue; // (none: zero as every struct is)
                var bytes = (byte[])typeof(BindingVulkanTests).GetMethod(nameof(Bytes), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
                    .MakeGenericMethod(type).Invoke(null, null)!;
                if (sType != null) typed++;
                Assert.True(bytes.AsSpan(sType != null ? 4 : 0).IndexOfAnyExcept((byte)0) < 0, $"new {type.Name}() has a value of its own");
            }
            Assert.True(typed > 500, $"{typed} structs with a type");
        }

        static byte[] Bytes<T>() where T : unmanaged
        {
            var value = new T();
            return new ReadOnlySpan<byte>(&value, sizeof(T)).ToArray();
        }
    }
}
