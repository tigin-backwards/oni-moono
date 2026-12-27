using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using OniMoono.Desktop.Vulkan;
using Xunit;
using static OniMoono.Desktop.Vulkan.Vk;

namespace OniMoono.Tests
{
    /// What our Vulkan device relies on in the binding beyond the calls it forwards
    /// (docs/research/own-bindings-behavior.md, "Vulkan"). The device is a software one (Mesa's
    /// lavapipe), else the tests are skipped. A driver's rare answers (errors, a slow submit) come
    /// from functions of the test's put in the device's function table.
    public unsafe class BindingVulkanTests : IDisposable
    {
        const string Swapchain = "VK_KHR_swapchain";
        readonly VulkanInstance instance;
        readonly VulkanGpu physical;
        readonly VulkanDevice device;
        readonly int family;

        public BindingVulkanTests()
        {
            if (!VkContext.LoaderPresent(out var detail)) Assert.Skip("no Vulkan loader: " + detail);
            try { instance = VulkanLoader.CreateInstance(new VkApplicationInfo { ApiVersion = VkContext.RequiredApi }, [], []); }
            catch (VkResultError e) when (e.Result == VkResult.ErrorIncompatibleDriver) { Assert.Skip("a Vulkan loader, but no driver"); }
            physical = instance.Gpus().FirstOrDefault(p => p.GetProperties().DeviceType == VkPhysicalDeviceType.Cpu);
            if (physical == null)
            {
                instance.Dispose();
                Assert.Skip("no software Vulkan device (Mesa's lavapipe)");
            }
            family = physical.GetFirstQueueFamilyWithFlag(VkQueueFlags.GraphicsBit);
            device = NewDevice([Swapchain]);
        }

        VulkanDevice NewDevice(HashSet<string> extensions)
        {
            float priority = 1f;
            var queue = new VkDeviceQueueCreateInfo { QueueFamilyIndex = (uint)family, QueueCount = 1, QueuePriorities = &priority };
            return physical.CreateDevice(extensions, queue);
        }

        public void Dispose()
        {
            device?.Dispose();
            if (physical != null) instance.Dispose();
        }

        /// Functions of the test's in the device's table; 0: the driver's.
        void Answer(Func<string, nint> ours) => device.Fn = new DeviceFunctions(name => ours(name) is var f and not 0 ? f : device.Lookup(name));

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
        static VkResult SlowSubmit(VkQueue queue, uint count, VkSubmitInfo2* submits, VkFence fence) => Slowly();

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static VkResult SlowPresent(VkQueue queue, VkPresentInfoKHR* info) => Slowly();

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static VkResult SlowWait(VkQueue queue) => Slowly();

        /// The render thread, the presenter's and the loading animation's use one queue; Vulkan
        /// wants its host access externally synchronized, which is left to the queue object.
        [Fact]
        public void A_queue_lets_one_thread_in_at_a_time()
        {
            Answer(name => name switch
            {
                "vkQueueSubmit2" => (nint)(delegate* unmanaged[Cdecl]<VkQueue, uint, VkSubmitInfo2*, VkFence, VkResult>)&SlowSubmit,
                "vkQueuePresentKHR" => (nint)(delegate* unmanaged[Cdecl]<VkQueue, VkPresentInfoKHR*, VkResult>)&SlowPresent,
                "vkQueueWaitIdle" => (nint)(delegate* unmanaged[Cdecl]<VkQueue, VkResult>)&SlowWait,
                _ => 0,
            });
            inside = most = calls = 0;
            using var start = new Barrier(3);
            Action[] uses =
            [
                () =>
                {
                    var submit = new VkSubmitInfo2();
                    device.GetQueue((uint)family, 0).Submit2(new ReadOnlySpan<VkSubmitInfo2>(ref submit), default);
                },
                () => device.GetQueue((uint)family, 0).PresentKHR(new VkPresentInfoKHR()),
                () => device.GetQueue((uint)family, 0).WaitIdle(),
            ];
            device.GetQueue((uint)family, 0); // (made here: the lookup itself is not for several threads)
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
        public void A_queue_is_one_object() => Assert.Same(device.GetQueue((uint)family, 0), device.GetQueue((uint)family, 0));

        // ----- Results -----

        static VkResult answer;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static VkResult AnswerPresent(VkQueue queue, VkPresentInfoKHR* info) => answer;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static VkResult AnswerFence(OniMoono.Desktop.Vulkan.Vk.VkDevice handle, VkFenceCreateInfo* info, VkAllocationCallbacks* allocator, VkFence* fence) => answer;

        /// VkPresenter makes the swapchain again on OUT_OF_DATE (thrown) and SUBOPTIMAL (returned).
        [Fact]
        public void Errors_throw_with_their_code_and_other_results_are_returned()
        {
            Answer(name => name == "vkQueuePresentKHR" ? (nint)(delegate* unmanaged[Cdecl]<VkQueue, VkPresentInfoKHR*, VkResult>)&AnswerPresent : 0);
            var queue = device.GetQueue((uint)family, 0);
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
            var real = device.Fn;
            Answer(name => name == "vkCreateFence" ? (nint)(delegate* unmanaged[Cdecl]<OniMoono.Desktop.Vulkan.Vk.VkDevice, VkFenceCreateInfo*, VkAllocationCallbacks*, VkFence*, VkResult>)&AnswerFence : 0);
            answer = VkResult.ErrorOutOfHostMemory;
            Assert.Equal(answer, Assert.Throws<VkResultError>(() => { device.CreateFence(new VkFenceCreateInfo()); }).Result);
            device.Fn = real;
            var fence = device.CreateFence(new VkFenceCreateInfo());
            Assert.False(fence.IsNull);
            device.DestroyFence(fence);
        }

        // ----- Creation from names, enumeration -----

        [Fact]
        public void Names_reach_the_loader_and_the_driver()
        {
            var layer = Assert.Throws<VkResultError>(() => VulkanLoader.CreateInstance(new VkApplicationInfo { ApiVersion = VkContext.RequiredApi }, [], ["VK_LAYER_MOONO_none"]));
            Assert.Equal(VkResult.ErrorLayerNotPresent, layer.Result);
            var extension = Assert.Throws<VkResultError>(() => NewDevice(["VK_MOONO_none", Swapchain]));
            Assert.Equal(VkResult.ErrorExtensionNotPresent, extension.Result);
            // Several, of different lengths: each terminated, the last one as well.
            using var two = NewDevice([Swapchain, "VK_KHR_push_descriptor"]);
            Assert.True(two.Fn.vkCreateSwapchainKHR != null);
            Assert.True(two.Fn.vkCmdPushDescriptorSetKHR != null);
        }

        [Fact]
        public void Extensions_are_found_by_their_whole_name()
        {
            string whole = Swapchain, part = Swapchain[..^1];
            Assert.True(physical.SupportsExtension(whole));
            Assert.False(physical.SupportsExtension(part));
            Assert.False(physical.SupportsExtension("VK_KHR_swapchai"));
            Assert.False(physical.SupportsExtension("VK_KHR_swapchain_"));
        }

        [Fact]
        public void A_queue_family_nobody_has_is_minus_one()
        {
            Assert.Equal(0, family);
            Assert.Equal(-1, physical.GetFirstQueueFamilyWithFlag((VkQueueFlags)0x40000000));
        }

        /// Count, then write as many as were counted: entries past a shorter second answer stay
        /// zeroed, and a longer one is cut (VK_INCOMPLETE, no error).
        [Fact]
        public void A_list_that_changes_between_its_calls_keeps_its_first_length()
        {
            instance.Fn = new InstanceFunctions(name => name == "vkGetPhysicalDeviceSurfacePresentModesKHR"
                ? (nint)(delegate* unmanaged[Cdecl]<VkPhysicalDevice, VkSurfaceKHR, uint*, VkPresentModeKHR*, VkResult>)&Modes : VulkanLoader.Lookup(instance.Handle, name));
            second = 1;
            Assert.Equal([VkPresentModeKHR.FifoKHR, 0, 0], physical.GetSurfacePresentModesKHR(default));
            second = 5;
            Assert.Equal([VkPresentModeKHR.FifoKHR, VkPresentModeKHR.FifoKHR, VkPresentModeKHR.FifoKHR], physical.GetSurfacePresentModesKHR(default));
        }

        static uint second;

        /// Three modes when counted, `second` when read.
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static VkResult Modes(VkPhysicalDevice gpu, VkSurfaceKHR surface, uint* count, VkPresentModeKHR* modes)
        {
            if (modes == null)
            {
                *count = 3;
                return VkResult.Success;
            }
            bool all = second <= *count;
            *count = Math.Min(*count, second);
            for (uint i = 0; i < *count; i++) modes[i] = VkPresentModeKHR.FifoKHR;
            return all ? VkResult.Success : VkResult.Incomplete;
        }

        // ----- VMA -----

        nint Allocator(ulong* limits = null)
        {
            var functions = new Vma.VulkanFunctions
            {
                vkGetInstanceProcAddr = (nint)VulkanLoader.GetInstanceProcAddr, vkGetDeviceProcAddr = (nint)device.Fn.vkGetDeviceProcAddr,
            };
            var info = new Vma.AllocatorCreateInfo
            {
                instance = instance.Handle.Value, physicalDevice = physical.Handle.Value, device = device.Handle.Value,
                vulkanApiVersion = VkContext.RequiredApi, pHeapSizeLimit = limits, pVulkanFunctions = &functions,
            };
            nint allocator;
            Assert.Equal(VkResult.Success, Vma.vmaCreateAllocator(&info, &allocator));
            return allocator;
        }

        static VkResult Create(nint allocator, long size, uint flags, out VkBuffer buffer, out nint allocation, out Vma.AllocationInfo got)
        {
            var info = new VkBufferCreateInfo { Size = (ulong)size, Usage = VkBufferUsageFlags.TransferDstBit };
            var use = new Vma.AllocationCreateInfo { usage = Vma.MemoryUsageAuto, flags = flags };
            fixed (VkBuffer* b = &buffer)
            fixed (nint* a = &allocation)
            fixed (Vma.AllocationInfo* g = &got)
                return Vma.vmaCreateBuffer(allocator, &info, &use, b, a, g);
        }

        /// The allocator loads its functions through the two it is given, and a failed allocation
        /// is a result, not an exception: VkFrames and VkImages read it.
        [Fact]
        public void The_allocator_is_given_its_functions_and_returns_its_failures()
        {
            var allocator = Allocator();
            try
            {
                Assert.Equal(VkResult.Success, Create(allocator, 4096, 0, out var buffer, out var allocation, out _));
                Assert.False(buffer.IsNull);
                Vma.vmaDestroyBuffer(allocator, buffer, allocation);
                Assert.True(Create(allocator, 1L << 50, 0, out _, out _, out _) < 0);
            }
            finally
            {
                Vma.vmaDestroyAllocator(allocator);
            }
        }

        /// The heap's limit goes in and its budget and use come out (VkContext's heap-limit fault,
        /// its budget and room checks): without the driver's figures VMA counts its own, and lets
        /// 80 % of a heap be used.
        [Fact]
        public void The_allocators_heap_limits_and_budgets_are_the_heaps()
        {
            var memory = physical.GetMemoryProperties();
            var limits = stackalloc ulong[(int)memory.MemoryHeapCount];
            for (int i = 0; i < memory.MemoryHeapCount; i++) limits[i] = 100_000_000ul * (ulong)(i + 1);
            var allocator = Allocator(limits);
            try
            {
                Assert.Equal(VkResult.Success, Create(allocator, 1_000_000, Vma.AllocationCreateDedicatedMemoryBit, out var buffer, out var allocation, out var got));
                int heap = (int)memory.MemoryTypes[(int)got.memoryType].HeapIndex;
                var budgets = new Vma.Budget[memory.MemoryHeapCount];
                fixed (Vma.Budget* b = budgets) Vma.vmaGetHeapBudgets(allocator, b);
                for (int i = 0; i < budgets.Length; i++)
                {
                    ulong size = i == heap ? got.size : 0;
                    Assert.Equal(80_000_000ul * (ulong)(i + 1), budgets[i].budget);
                    Assert.Equal(size, budgets[i].usage);
                    var s = budgets[i].statistics;
                    Assert.Equal((i == heap ? 1u : 0u, i == heap ? 1u : 0u, size, size), (s.blockCount, s.allocationCount, s.blockBytes, s.allocationBytes));
                }
                Vma.vmaDestroyBuffer(allocator, buffer, allocation);
            }
            finally
            {
                Vma.vmaDestroyAllocator(allocator);
            }
        }

        /// The library reads and writes no more of each struct than we declare: each ends where
        /// memory that can't be touched begins, so that a read past one ends the process. It found
        /// that the library is newer than the commit its notice names (Vma).
        [Fact]
        public void VMA_stays_within_our_structs()
        {
            if (!OperatingSystem.IsLinux()) Assert.Skip("mmap's numbers are Linux's");
            int page = Environment.SystemPageSize;
            var blocks = new List<nint>();
            nint AtEnd(int size)
            {
                nint block = mmap(0, (nuint)(2 * page), 3, 0x22, -1, 0); // PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS
                Assert.NotEqual(-1, block);
                Assert.Equal(0, mprotect(block + page, (nuint)page, 0));
                blocks.Add(block);
                return block + page - size;
            }
            var functions = (Vma.VulkanFunctions*)AtEnd(sizeof(Vma.VulkanFunctions));
            functions->vkGetInstanceProcAddr = (nint)VulkanLoader.GetInstanceProcAddr;
            functions->vkGetDeviceProcAddr = (nint)device.Fn.vkGetDeviceProcAddr;
            int heaps = (int)physical.GetMemoryProperties().MemoryHeapCount;
            var limits = (ulong*)AtEnd(heaps * sizeof(ulong));
            new Span<ulong>(limits, heaps).Fill(ulong.MaxValue);
            var create = (Vma.AllocatorCreateInfo*)AtEnd(sizeof(Vma.AllocatorCreateInfo));
            *create = new()
            {
                instance = instance.Handle.Value, physicalDevice = physical.Handle.Value, device = device.Handle.Value,
                vulkanApiVersion = VkContext.RequiredApi, pHeapSizeLimit = limits, pVulkanFunctions = functions,
            };
            nint allocator;
            Assert.Equal(VkResult.Success, Vma.vmaCreateAllocator(create, &allocator));
            var use = (Vma.AllocationCreateInfo*)AtEnd(sizeof(Vma.AllocationCreateInfo));
            var got = (Vma.AllocationInfo*)AtEnd(sizeof(Vma.AllocationInfo));
            foreach (uint flags in new[] { 0u, Vma.AllocationCreateDedicatedMemoryBit, Vma.AllocationCreateHostAccessRandomBit | Vma.AllocationCreateMappedBit })
            {
                *use = new() { usage = Vma.MemoryUsageAuto, flags = flags, priority = 1 };
                nint allocation;
                var bufferInfo = new VkBufferCreateInfo { Size = (ulong)4096, Usage = VkBufferUsageFlags.TransferDstBit };
                VkBuffer buffer;
                Assert.Equal(VkResult.Success, Vma.vmaCreateBuffer(allocator, &bufferInfo, use, &buffer, &allocation, got));
                Assert.True(got->size >= 4096);
                Assert.Equal((flags & Vma.AllocationCreateMappedBit) != 0, got->pMappedData != null);
                Vma.vmaDestroyBuffer(allocator, buffer, allocation);
                if ((flags & Vma.AllocationCreateMappedBit) != 0) continue; // (an image of optimal tiling)
                var imageInfo = new VkImageCreateInfo
                {
                    ImageType = VkImageType.Type2d, Format = VkFormat.R8G8B8A8Unorm, Extent = new VkExtent3D(16, 16, 1), MipLevels = 1, ArrayLayers = 1,
                    Samples = VkSampleCountFlags.Count1Bit, Usage = VkImageUsageFlags.SampledBit,
                };
                VkImage image;
                Assert.Equal(VkResult.Success, Vma.vmaCreateImage(allocator, &imageInfo, use, &image, &allocation, got));
                Assert.True(got->size >= 16 * 16 * 4);
                Vma.vmaDestroyImage(allocator, image, allocation);
            }
            Vma.vmaGetHeapBudgets(allocator, (Vma.Budget*)AtEnd(heaps * sizeof(Vma.Budget)));
            Vma.vmaDestroyAllocator(allocator);
            foreach (var block in blocks) munmap(block, (nuint)(2 * page));
        }

        [System.Runtime.InteropServices.DllImport("libc")] static extern nint mmap(nint address, nuint length, int protection, int flags, int file, nint offset);
        [System.Runtime.InteropServices.DllImport("libc")] static extern int mprotect(nint address, nuint length, int protection);
        [System.Runtime.InteropServices.DllImport("libc")] static extern int munmap(nint address, nuint length);

        // ----- Structs -----

        static uint SType<T>(T value) where T : unmanaged => *(uint*)&value;

        /// Values from the Vulkan specification (VkStructureType).
        /// A loader of Vulkan 1.0 has no function to ask its version, and a call of a null one
        /// would end the process: VkContext refuses 1.0, and the next renderer starts.
        [Fact]
        public void A_loader_without_the_version_function_is_1_0()
            => Assert.Equal(1u << 22, VulkanLoader.Version(new GlobalFunctions(_ => 0)));

        /// What drivers answer is written to logs by name, whether or not our code asks for it.
        [Fact]
        public void Values_written_to_logs_have_names()
        {
            Assert.Equal("DeviceLocalBit, HostVisibleBit, HostCoherentBit", ((VkMemoryPropertyFlags)7).ToString());
            Assert.Equal("ErrorIncompatibleDriver", ((VkResult)(-9)).ToString());
            Assert.Equal("ErrorInvalidExternalHandle", ((VkResult)(-1000072003)).ToString());
            Assert.Equal("R16G16B16A16Sfloat", ((VkFormat)97).ToString());
            Assert.Equal("FifoRelaxedKHR", ((VkPresentModeKHR)3).ToString());
            Assert.Equal("NvidiaProprietary", ((VkDriverId)4).ToString());
        }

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
            foreach (var type in typeof(OniMoono.Desktop.Vulkan.Vk).GetNestedTypes().Where(t => t.IsValueType && !t.IsEnum && t.GetConstructor(Type.EmptyTypes) != null))
            {
                var bytes = (byte[])typeof(BindingVulkanTests).GetMethod(nameof(Bytes), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
                    .MakeGenericMethod(type).Invoke(null, null)!;
                if (type.GetField("SType") != null) typed++;
                Assert.True(bytes.AsSpan(4).IndexOfAnyExcept((byte)0) < 0, $"new {type.Name}() has a value of its own");
            }
            Assert.True(typed > 70, $"{typed} structs with a type");
        }

        static byte[] Bytes<T>() where T : unmanaged
        {
            var value = new T();
            return new ReadOnlySpan<byte>(&value, sizeof(T)).ToArray();
        }
    }
}
