#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using static OniMoono.Desktop.Vulkan.Vk;

namespace OniMoono.Desktop.Vulkan
{
    /// An error a Vulkan call returned.
    internal sealed class VkResultError(VkResult result, string message) : Exception(message)
    {
        public VkResult Result { get; } = result;
    }

    /// The Vulkan loader and what it answers before there is an instance. The first use finds the
    /// library, or throws DllNotFoundException, each time (VkContext.LoaderPresent asks before).
    internal static unsafe class VulkanLoader
    {
        /// The loader's vkGetInstanceProcAddr, for libraries that look up their own functions (VMA).
        public static delegate* unmanaged<VkInstance, byte*, nint> GetInstanceProcAddr
        {
            get
            {
                if (getInstanceProcAddr == 0) getInstanceProcAddr = NativeLibrary.GetExport(Load(), "vkGetInstanceProcAddr");
                return (delegate* unmanaged<VkInstance, byte*, nint>)getInstanceProcAddr;
            }
        }

        public static GlobalFunctions Fn => functions ??= new(name => Lookup(default, name));

        // (Not in a static constructor, whose failure is another exception; two threads get the same.)
        static nint getInstanceProcAddr;
        static GlobalFunctions? functions;

        static nint Load()
        {
            string[] names = OperatingSystem.IsWindows() ? [System.IO.Path.Combine(Environment.SystemDirectory, "vulkan-1.dll")]
                : OperatingSystem.IsMacOS() ? ["libvulkan.1.dylib", "/opt/homebrew/lib/libvulkan.1.dylib", "/usr/local/lib/libvulkan.1.dylib"]
                : ["libvulkan.so.1", "libvulkan.so"];
            foreach (var name in names)
                if (NativeLibrary.TryLoad(name, out var library)) return library;
            throw new DllNotFoundException($"no Vulkan loader ({names[0]})");
        }

        internal static nint Lookup(VkInstance instance, string name)
        {
            fixed (byte* n = Terminated(name)) return GetInstanceProcAddr(instance, n);
        }

        internal static byte[] Terminated(string s) => Encoding.UTF8.GetBytes(s + "\0");

        public static uint Version() => Version(Fn);

        /// The loader's version; one of Vulkan 1.0 lacks the function to ask.
        internal static uint Version(GlobalFunctions fn)
        {
            if (fn.vkEnumerateInstanceVersion == null) return 1u << 22;
            uint version = 0;
            VkCheck.Ok(fn.vkEnumerateInstanceVersion(&version), "vkEnumerateInstanceVersion");
            return version;
        }

        /// The instance layers; entries past a shorter second answer stay zeroed.
        public static VkLayerProperties[] Layers()
        {
            uint count = 0;
            VkCheck.Ok(Fn.vkEnumerateInstanceLayerProperties(&count, null), "vkEnumerateInstanceLayerProperties");
            var layers = new VkLayerProperties[count];
            fixed (VkLayerProperties* p = layers) VkCheck.Ok(Fn.vkEnumerateInstanceLayerProperties(&count, p), "vkEnumerateInstanceLayerProperties");
            return layers;
        }

        public static VulkanInstance CreateInstance(VkApplicationInfo app, IReadOnlyCollection<string> extensions, IReadOnlyCollection<string> layers, void* next = null)
        {
            using var extensionNames = new Names(extensions);
            using var layerNames = new Names(layers);
            var info = new VkInstanceCreateInfo
            {
                Next = next, ApplicationInfo = &app, EnabledLayerCount = layerNames.Count, EnabledLayerNames = layerNames.Pointers,
                EnabledExtensionCount = extensionNames.Count, EnabledExtensionNames = extensionNames.Pointers,
            };
            VkInstance handle;
            VkCheck.Ok(Fn.vkCreateInstance(&info, null, &handle), "vkCreateInstance");
            return new VulkanInstance(handle);
        }

        /// Names as Vulkan takes them: an array of NUL-terminated UTF-8 strings, kept until Dispose.
        internal readonly struct Names : IDisposable
        {
            public readonly uint Count;
            public readonly byte** Pointers;

            [RunsRarely("at start-up")]
            public Names(IReadOnlyCollection<string> names)
            {
                Count = (uint)names.Count;
                Pointers = Count == 0 ? null : (byte**)NativeMemory.AllocZeroed(Count, (nuint)sizeof(byte*));
                int i = 0;
                foreach (var name in names) Pointers[i++] = (byte*)Marshal.StringToCoTaskMemUTF8(name);
            }

            public void Dispose()
            {
                for (uint i = 0; i < Count; i++) Marshal.FreeCoTaskMem((nint)Pointers[i]);
                NativeMemory.Free(Pointers);
            }
        }
    }

    internal sealed unsafe class VulkanInstance(VkInstance handle) : IDisposable
    {
        public readonly VkInstance Handle = handle;
        public InstanceFunctions Fn = new(name => VulkanLoader.Lookup(handle, name));

        public VkDebugUtilsMessengerEXT CreateDebugUtilsMessengerEXT(VkDebugUtilsMessengerCreateInfoEXT info)
        {
            VkDebugUtilsMessengerEXT messenger;
            VkCheck.Ok(Fn.vkCreateDebugUtilsMessengerEXT(Handle, &info, null, &messenger), "vkCreateDebugUtilsMessengerEXT");
            return messenger;
        }

        public void DestroyDebugUtilsMessengerEXT(VkDebugUtilsMessengerEXT messenger) => Fn.vkDestroyDebugUtilsMessengerEXT(Handle, messenger, null);
        public void DestroySurfaceKHR(VkSurfaceKHR surface) => Fn.vkDestroySurfaceKHR(Handle, surface, null);

        /// The GPUs the loader lists: as many as the second answer says, never a null one. (The
        /// game's own list, with more care: VkContext.LoaderPhysicalDevices.)
        public List<VulkanGpu> Gpus()
        {
            uint count = 0;
            VkCheck.Ok(Fn.vkEnumeratePhysicalDevices(Handle, &count, null), "vkEnumeratePhysicalDevices");
            var handles = new VkPhysicalDevice[count];
            fixed (VkPhysicalDevice* p = handles) VkCheck.Ok(Fn.vkEnumeratePhysicalDevices(Handle, &count, p), "vkEnumeratePhysicalDevices");
            var gpus = new List<VulkanGpu>();
            for (uint i = 0; i < Math.Min(count, (uint)handles.Length); i++)
                if (!handles[i].IsNull) gpus.Add(new VulkanGpu(this, handles[i]));
            return gpus;
        }

        bool disposed;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Fn.vkDestroyInstance(Handle, null);
        }
    }

    /// A GPU, as the loader lists it.
    internal sealed unsafe class VulkanGpu(VulkanInstance instance, VkPhysicalDevice handle)
    {
        public readonly VulkanInstance Instance = instance;
        public readonly VkPhysicalDevice Handle = handle;
        InstanceFunctions Fn => Instance.Fn;

        public VkPhysicalDeviceProperties GetProperties()
        {
            VkPhysicalDeviceProperties p;
            Fn.vkGetPhysicalDeviceProperties(Handle, &p);
            return p;
        }

        public void GetProperties2(ref VkPhysicalDeviceProperties2 properties)
        {
            fixed (VkPhysicalDeviceProperties2* p = &properties) Fn.vkGetPhysicalDeviceProperties2(Handle, p);
        }

        public void GetFeatures2(ref VkPhysicalDeviceFeatures2 features)
        {
            fixed (VkPhysicalDeviceFeatures2* f = &features) Fn.vkGetPhysicalDeviceFeatures2(Handle, f);
        }

        public VkPhysicalDeviceMemoryProperties GetMemoryProperties()
        {
            VkPhysicalDeviceMemoryProperties p;
            Fn.vkGetPhysicalDeviceMemoryProperties(Handle, &p);
            return p;
        }

        public VkFormatProperties GetFormatProperties(VkFormat format)
        {
            VkFormatProperties p;
            Fn.vkGetPhysicalDeviceFormatProperties(Handle, format, &p);
            return p;
        }

        HashSet<string>? extensions;

        /// Whether the GPU has the extension; its list is read once.
        public bool SupportsExtension(string name) => (extensions ??= Extensions()).Contains(name);

        HashSet<string> Extensions()
        {
            uint count = 0;
            VkCheck.Ok(Fn.vkEnumerateDeviceExtensionProperties(Handle, null, &count, null), "vkEnumerateDeviceExtensionProperties");
            var list = new VkExtensionProperties[count];
            var names = new HashSet<string>(StringComparer.Ordinal);
            fixed (VkExtensionProperties* p = list)
            {
                VkCheck.Ok(Fn.vkEnumerateDeviceExtensionProperties(Handle, null, &count, p), "vkEnumerateDeviceExtensionProperties");
                for (uint i = 0; i < Math.Min(count, (uint)list.Length); i++)
                    names.Add(Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(p[i].ExtensionName)));
            }
            return names;
        }

        /// The first queue family with the flag, or -1.
        public int GetFirstQueueFamilyWithFlag(VkQueueFlags flag)
        {
            uint count = 0;
            Fn.vkGetPhysicalDeviceQueueFamilyProperties(Handle, &count, null);
            var families = new VkQueueFamilyProperties[count];
            fixed (VkQueueFamilyProperties* p = families) Fn.vkGetPhysicalDeviceQueueFamilyProperties(Handle, &count, p);
            for (int i = 0; i < Math.Min((int)count, families.Length); i++)
                if ((families[i].QueueFlags & flag) != 0) return i;
            return -1;
        }

        public bool GetSurfaceSupportKHR(uint family, VkSurfaceKHR surface)
        {
            VkBool32 supported;
            VkCheck.Ok(Fn.vkGetPhysicalDeviceSurfaceSupportKHR(Handle, family, surface, &supported), "vkGetPhysicalDeviceSurfaceSupportKHR");
            return supported;
        }

        public VkSurfaceCapabilitiesKHR GetSurfaceCapabilitiesKHR(VkSurfaceKHR surface)
        {
            VkSurfaceCapabilitiesKHR c;
            VkCheck.Ok(Fn.vkGetPhysicalDeviceSurfaceCapabilitiesKHR(Handle, surface, &c), "vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
            return c;
        }

        /// A list that grew between its two calls (VK_INCOMPLETE) is as long as it was; entries
        /// past a shorter second answer stay zeroed.
        public VkSurfaceFormatKHR[] GetSurfaceFormatsKHR(VkSurfaceKHR surface)
        {
            uint count = 0;
            VkCheck.Ok(Fn.vkGetPhysicalDeviceSurfaceFormatsKHR(Handle, surface, &count, null), "vkGetPhysicalDeviceSurfaceFormatsKHR");
            var formats = new VkSurfaceFormatKHR[count];
            fixed (VkSurfaceFormatKHR* p = formats) VkCheck.Ok(Fn.vkGetPhysicalDeviceSurfaceFormatsKHR(Handle, surface, &count, p), "vkGetPhysicalDeviceSurfaceFormatsKHR");
            return formats;
        }

        public VkPresentModeKHR[] GetSurfacePresentModesKHR(VkSurfaceKHR surface)
        {
            uint count = 0;
            VkCheck.Ok(Fn.vkGetPhysicalDeviceSurfacePresentModesKHR(Handle, surface, &count, null), "vkGetPhysicalDeviceSurfacePresentModesKHR");
            var modes = new VkPresentModeKHR[count];
            fixed (VkPresentModeKHR* p = modes) VkCheck.Ok(Fn.vkGetPhysicalDeviceSurfacePresentModesKHR(Handle, surface, &count, p), "vkGetPhysicalDeviceSurfacePresentModesKHR");
            return modes;
        }

        public VulkanDevice CreateDevice(IReadOnlyCollection<string> extensions, VkDeviceQueueCreateInfo queue, void* next = null)
        {
            using var names = new VulkanLoader.Names(extensions);
            var info = new VkDeviceCreateInfo { Next = next, QueueCreateInfoCount = 1, QueueCreateInfos = &queue, EnabledExtensionCount = names.Count, EnabledExtensionNames = names.Pointers };
            Vk.VkDevice device;
            VkCheck.Ok(Fn.vkCreateDevice(Handle, &info, null, &device), "vkCreateDevice");
            return new VulkanDevice(Instance, device);
        }
    }

    /// A device and its own function table. Calls whose results the caller reads go to `Fn`; the
    /// methods throw VkResultError for an error result.
    internal sealed unsafe class VulkanDevice : IDisposable
    {
        public readonly Vk.VkDevice Handle;
        [OniMoono.Desktop.D3d11.NotNative("Vulkan's own lookup, vkGetDeviceProcAddr's type; the check compiles against the Windows SDK, which has no Vulkan")]
        public readonly delegate* unmanaged<Vk.VkDevice, byte*, nint> GetDeviceProcAddr;
        /// (Set by tests: a driver's rare answers.)
        public DeviceFunctions Fn;
        readonly Dictionary<(uint, uint), VulkanQueue> queues = new();

        public VulkanDevice(VulkanInstance instance, Vk.VkDevice handle)
        {
            Handle = handle;
            GetDeviceProcAddr = (delegate* unmanaged<Vk.VkDevice, byte*, nint>)VulkanLoader.Lookup(instance.Handle, "vkGetDeviceProcAddr");
            Fn = new(Lookup);
        }

        internal nint Lookup(string name)
        {
            fixed (byte* n = VulkanLoader.Terminated(name)) return GetDeviceProcAddr(Handle, n);
        }

        /// One object for each queue, for its lock. (Not for several threads at once.)
        public VulkanQueue GetQueue(uint family, uint index)
        {
            if (queues.TryGetValue((family, index), out var known)) return known;
            VkQueue queue;
            Fn.vkGetDeviceQueue(Handle, family, index, &queue);
            return queues[(family, index)] = new VulkanQueue(this, queue);
        }

        /// (Not locked: the threads that submit have to have ended.)
        public void WaitIdle() => VkCheck.Ok(Fn.vkDeviceWaitIdle(Handle), "vkDeviceWaitIdle");

        public VulkanCommands AllocateCommandBuffer(VkCommandPool pool)
        {
            var info = new VkCommandBufferAllocateInfo { CommandPool = pool, Level = VkCommandBufferLevel.Primary, CommandBufferCount = 1 };
            VkCommandBuffer buffer;
            VkCheck.Ok(Fn.vkAllocateCommandBuffers(Handle, &info, &buffer), "vkAllocateCommandBuffers");
            return new VulkanCommands(this, buffer);
        }

        public VkCommandPool CreateCommandPool(VkCommandPoolCreateInfo info)
        {
            VkCommandPool made;
            VkCheck.Ok(Fn.vkCreateCommandPool(Handle, &info, null, &made), "vkCreateCommandPool");
            return made;
        }

        public VkDescriptorPool CreateDescriptorPool(VkDescriptorPoolCreateInfo info)
        {
            VkDescriptorPool made;
            VkCheck.Ok(Fn.vkCreateDescriptorPool(Handle, &info, null, &made), "vkCreateDescriptorPool");
            return made;
        }

        public VkDescriptorSetLayout CreateDescriptorSetLayout(VkDescriptorSetLayoutCreateInfo info)
        {
            VkDescriptorSetLayout made;
            VkCheck.Ok(Fn.vkCreateDescriptorSetLayout(Handle, &info, null, &made), "vkCreateDescriptorSetLayout");
            return made;
        }

        public VkDescriptorUpdateTemplate CreateDescriptorUpdateTemplate(VkDescriptorUpdateTemplateCreateInfo info)
        {
            VkDescriptorUpdateTemplate made;
            VkCheck.Ok(Fn.vkCreateDescriptorUpdateTemplate(Handle, &info, null, &made), "vkCreateDescriptorUpdateTemplate");
            return made;
        }

        public VkFence CreateFence(VkFenceCreateInfo info)
        {
            VkFence made;
            VkCheck.Ok(Fn.vkCreateFence(Handle, &info, null, &made), "vkCreateFence");
            return made;
        }

        public VkImageView CreateImageView(VkImageViewCreateInfo info)
        {
            VkImageView made;
            VkCheck.Ok(Fn.vkCreateImageView(Handle, &info, null, &made), "vkCreateImageView");
            return made;
        }

        public VkPipelineCache CreatePipelineCache(VkPipelineCacheCreateInfo info)
        {
            VkPipelineCache made;
            VkCheck.Ok(Fn.vkCreatePipelineCache(Handle, &info, null, &made), "vkCreatePipelineCache");
            return made;
        }

        public VkPipelineLayout CreatePipelineLayout(VkPipelineLayoutCreateInfo info)
        {
            VkPipelineLayout made;
            VkCheck.Ok(Fn.vkCreatePipelineLayout(Handle, &info, null, &made), "vkCreatePipelineLayout");
            return made;
        }

        public VkQueryPool CreateQueryPool(VkQueryPoolCreateInfo info)
        {
            VkQueryPool made;
            VkCheck.Ok(Fn.vkCreateQueryPool(Handle, &info, null, &made), "vkCreateQueryPool");
            return made;
        }

        public VkSampler CreateSampler(VkSamplerCreateInfo info)
        {
            VkSampler made;
            VkCheck.Ok(Fn.vkCreateSampler(Handle, &info, null, &made), "vkCreateSampler");
            return made;
        }

        public VkSemaphore CreateSemaphore(VkSemaphoreCreateInfo info)
        {
            VkSemaphore made;
            VkCheck.Ok(Fn.vkCreateSemaphore(Handle, &info, null, &made), "vkCreateSemaphore");
            return made;
        }

        public VkShaderModule CreateShaderModule(VkShaderModuleCreateInfo info)
        {
            VkShaderModule made;
            VkCheck.Ok(Fn.vkCreateShaderModule(Handle, &info, null, &made), "vkCreateShaderModule");
            return made;
        }

        public VkSwapchainKHR CreateSwapchainKHR(VkSwapchainCreateInfoKHR info)
        {
            VkSwapchainKHR made;
            VkCheck.Ok(Fn.vkCreateSwapchainKHR(Handle, &info, null, &made), "vkCreateSwapchainKHR");
            return made;
        }

        public void DestroyCommandPool(VkCommandPool old) => Fn.vkDestroyCommandPool(Handle, old, null);
        public void DestroyDescriptorPool(VkDescriptorPool old) => Fn.vkDestroyDescriptorPool(Handle, old, null);
        public void DestroyDescriptorSetLayout(VkDescriptorSetLayout old) => Fn.vkDestroyDescriptorSetLayout(Handle, old, null);
        public void DestroyDescriptorUpdateTemplate(VkDescriptorUpdateTemplate old) => Fn.vkDestroyDescriptorUpdateTemplate(Handle, old, null);
        public void DestroyFence(VkFence old) => Fn.vkDestroyFence(Handle, old, null);
        public void DestroyImageView(VkImageView old) => Fn.vkDestroyImageView(Handle, old, null);
        public void DestroyPipelineCache(VkPipelineCache old) => Fn.vkDestroyPipelineCache(Handle, old, null);
        public void DestroyPipelineLayout(VkPipelineLayout old) => Fn.vkDestroyPipelineLayout(Handle, old, null);
        public void DestroyQueryPool(VkQueryPool old) => Fn.vkDestroyQueryPool(Handle, old, null);
        public void DestroySampler(VkSampler old) => Fn.vkDestroySampler(Handle, old, null);
        public void DestroySemaphore(VkSemaphore old) => Fn.vkDestroySemaphore(Handle, old, null);
        public void DestroyShaderModule(VkShaderModule old) => Fn.vkDestroyShaderModule(Handle, old, null);
        public void DestroySwapchainKHR(VkSwapchainKHR old) => Fn.vkDestroySwapchainKHR(Handle, old, null);
        public void DestroyImage(VkImage old) => Fn.vkDestroyImage(Handle, old, null);
        public void DestroyPipeline(VkPipeline old) => Fn.vkDestroyPipeline(Handle, old, null);
        public void FreeMemory(VkDeviceMemory memory) => Fn.vkFreeMemory(Handle, memory, null);

        public VkImage[] GetSwapchainImagesKHR(VkSwapchainKHR swapchain)
        {
            uint count = 0;
            VkCheck.Ok(Fn.vkGetSwapchainImagesKHR(Handle, swapchain, &count, null), "vkGetSwapchainImagesKHR");
            var images = new VkImage[count];
            fixed (VkImage* p = images) VkCheck.Ok(Fn.vkGetSwapchainImagesKHR(Handle, swapchain, &count, p), "vkGetSwapchainImagesKHR");
            return images;
        }

        bool disposed;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Fn.vkDestroyDevice(Handle, null);
        }
    }

    /// A queue: one thread at a time, as Vulkan asks of its callers (the render thread, the
    /// presenter's and the loading animation's share one).
    internal sealed unsafe class VulkanQueue(VulkanDevice device, VkQueue handle)
    {
        public readonly VkQueue Handle = handle;
        readonly object gate = new();

        public void Submit2(ReadOnlySpan<VkSubmitInfo2> submits, VkFence fence)
        {
            fixed (VkSubmitInfo2* p = submits)
                lock (gate) VkCheck.Ok(device.Fn.vkQueueSubmit2(Handle, (uint)submits.Length, p, fence), "vkQueueSubmit2");
        }

        /// SUCCESS or SUBOPTIMAL; an error throws.
        public VkResult PresentKHR(VkPresentInfoKHR info)
        {
            lock (gate)
            {
                var r = device.Fn.vkQueuePresentKHR(Handle, &info);
                VkCheck.Ok(r, "vkQueuePresentKHR");
                return r;
            }
        }

        public void WaitIdle()
        {
            lock (gate) VkCheck.Ok(device.Fn.vkQueueWaitIdle(Handle), "vkQueueWaitIdle");
        }
    }

    /// A command buffer's commands.
    internal sealed unsafe class VulkanCommands(VulkanDevice device, VkCommandBuffer handle)
    {
        public readonly VkCommandBuffer Handle = handle;
        DeviceFunctions Fn => device.Fn;

        public void BeginRendering(VkRenderingInfo info) => Fn.vkCmdBeginRendering(Handle, &info);
        public void EndRendering() => Fn.vkCmdEndRendering(Handle);
        public void BindPipeline(VkPipelineBindPoint point, VkPipeline pipeline) => Fn.vkCmdBindPipeline(Handle, point, pipeline);
        public void BindIndexBuffer(VkBuffer buffer, ulong offset, VkIndexType type) => Fn.vkCmdBindIndexBuffer(Handle, buffer, offset, type);
        public void Draw(uint vertices, uint instances, uint firstVertex, uint firstInstance) => Fn.vkCmdDraw(Handle, vertices, instances, firstVertex, firstInstance);
        public void DrawIndexed(uint indices, uint instances, uint firstIndex, int vertexOffset, uint firstInstance) => Fn.vkCmdDrawIndexed(Handle, indices, instances, firstIndex, vertexOffset, firstInstance);
        public void PipelineBarrier2(VkDependencyInfo info) => Fn.vkCmdPipelineBarrier2(Handle, &info);

        public void SetViewport(uint first, ReadOnlySpan<VkViewport> viewports)
        {
            fixed (VkViewport* p = viewports) Fn.vkCmdSetViewport(Handle, first, (uint)viewports.Length, p);
        }

        public void SetScissor(uint first, ReadOnlySpan<VkRect2D> scissors)
        {
            fixed (VkRect2D* p = scissors) Fn.vkCmdSetScissor(Handle, first, (uint)scissors.Length, p);
        }

        public void ClearAttachments(ReadOnlySpan<VkClearAttachment> attachments, ReadOnlySpan<VkClearRect> rects)
        {
            fixed (VkClearAttachment* a = attachments)
            fixed (VkClearRect* r = rects)
                Fn.vkCmdClearAttachments(Handle, (uint)attachments.Length, a, (uint)rects.Length, r);
        }

        public void BlitImage(VkImage from, VkImageLayout fromLayout, VkImage to, VkImageLayout toLayout, ReadOnlySpan<VkImageBlit> regions, VkFilter filter)
        {
            fixed (VkImageBlit* p = regions) Fn.vkCmdBlitImage(Handle, from, fromLayout, to, toLayout, (uint)regions.Length, p, filter);
        }

        public void CopyBufferToImage(VkBuffer from, VkImage to, VkImageLayout layout, ReadOnlySpan<VkBufferImageCopy> regions)
        {
            fixed (VkBufferImageCopy* p = regions) Fn.vkCmdCopyBufferToImage(Handle, from, to, layout, (uint)regions.Length, p);
        }
    }
}
