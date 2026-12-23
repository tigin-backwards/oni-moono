using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.VulkanApi;
using OniMoono.Engine;
using OniMoono.Desktop.D3d11;

namespace OniMoono.Desktop.Vulkan
{
    /// Why the Vulkan device could not start: the message goes to the log as the reason the
    /// OpenGL device was used instead.
    internal sealed class VulkanUnavailableException(string message, Exception inner = null) : Exception(message, inner);

    /// A physical device as the selection sees it.
    /// `Luid`: Windows' adapter LUID (0 when the driver gives none or off Windows).
    internal sealed record VkCandidate(string Name, VkPhysicalDeviceType Type, int ApiVersion, string Missing, long Luid = 0, uint VendorId = 0, uint DeviceId = 0)
    {
        public bool Software => Type == VkPhysicalDeviceType.Cpu;
    }

    /// The Vulkan instance, the chosen GPU, its logical device with one graphics queue, and the
    /// memory allocator (VMA). Created before the window exists (no surface: presentation is
    /// checked once the window's surface is made, VkPresenter), so a machine without a usable
    /// Vulkan device falls back to OpenGL before a window is opened for Vulkan.
    ///
    /// Requirements, all core in Vulkan 1.3: dynamic rendering and synchronization2. Optional: BC texture compression (otherwise decoded on upload, as on OpenGL
    /// without S3TC), anisotropic filtering, mirror-clamp-to-edge, push descriptors.
    internal sealed unsafe class VkContext : IDisposable
    {
        public Instance Instance;
        public PhysicalDevice Physical;
        public Device Device;
        public Queue Queue;
        public int QueueFamily;
        /// VMA's allocator (Vma), 0 before it is made.
        public nint Allocator;
        public VkPhysicalDeviceProperties Properties;
        public VkPhysicalDeviceLimits Limits => Properties.Limits;
        public string DeviceName = "", DriverName = "", DriverInfo = "";
        public bool TextureCompressionBC, SamplerAnisotropy, MirrorClampToEdge, PushDescriptors;
        /// VK_EXT_memory_budget (VMA's heap budgets are then the driver's, not its estimate)
        /// and VK_EXT_memory_priority (render targets ask to stay in video memory), when the
        /// driver has them (#115).
        public bool MemoryBudget, MemoryPriority;
        /// VK_EXT_device_fault with its deviceFault feature: a lost device's log says what the
        /// driver reports faulted (VkDeviceFault, #215).
        public bool DeviceFault;
        /// Render targets get memory of their own at the highest priority rather than a place
        /// in VMA's shared blocks (#115); ONI_VULKAN_TARGETS=pooled shares the blocks, as
        /// before.
        public readonly bool OwnTargetMemory = Environment.GetEnvironmentVariable("ONI_VULKAN_TARGETS") != "pooled";
        /// Windows: the device's LUID (0 when the driver gives none), and whether the DXGI
        /// interop extensions are on (VK_KHR_external_memory_win32, VK_KHR_win32_keyed_mutex),
        /// with which of them (and VK_KHR_external_semaphore_win32, not used) the driver has.
        public long Luid;
        public bool DxgiInterop, ExternalMemoryWin32, Win32KeyedMutex, ExternalSemaphoreWin32;
        /// PROTOTYPE (Gl.RemotePresent, Linux): the device shares memory and semaphores with the
        /// sandbox's launcher by opaque descriptor (VkRemoteTarget), matched by these UUIDs.
        public bool ExternalFd, ExternalSemaphoreFd;
        public byte[] DeviceUuid = new byte[16], DriverUuid = new byte[16];
        /// The driver's ID, raw driverVersion and conformance version (VkPhysicalDeviceDriverProperties).
        public string DriverIdentity = "";
        public VkPipelineCache PipelineCache;
        VkDebugUtilsMessengerEXT messenger;
        readonly string pipelineCachePath;

        /// The Khronos validation layer is on (ONI_VULKAN_VALIDATION=1, or --vulkan-validation).
        public static bool Validation;
        /// Validation messages of error severity since start (diagnostics, tests).
        public static int ValidationErrors;

        /// Whether the system has the Vulkan loader, looked for before Brutal.Vulkan's type
        /// initializer, so a machine without one is told so by name: that initializer loads it
        /// itself (libvulkan.so.1 first on Linux, vulkan-1 on Windows) and otherwise throws
        /// DllNotFoundException, after which the type stays unusable for the process.
        /// The Vulkan loader's file version on Windows (System32's vulkan-1.dll, which drivers'
        /// installers update), as the instance's start-up guard keys it; "unknown" elsewhere or
        /// when unread.
        public static string LoaderVersion()
        {
            if (!OperatingSystem.IsWindows()) return "unknown";
            try
            {
                string path = System.IO.Path.Combine(Environment.SystemDirectory, "vulkan-1.dll");
                return System.IO.File.Exists(path) ? System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion ?? "unknown" : "none";
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                return "unknown";
            }
        }

        public static bool LoaderPresent(out string detail)
        {
            string name = OperatingSystem.IsWindows() ? "vulkan-1.dll" : OperatingSystem.IsMacOS() ? "libvulkan.1.dylib" : "libvulkan.so.1";
            if (!NativeLibrary.TryLoad(name, out var handle))
            {
                detail = $"no Vulkan loader ({name})";
                return false;
            }
            NativeLibrary.Free(handle);
            detail = name;
            return true;
        }

        /// Why the C++ runtime VMA would use can't run it, or null. BRUTAL's package's vma.dll is
        /// built with MSVC 14.41 and imports MSVCP140.dll, whose std::mutex has a constexpr
        /// constructor (since VS 2022 17.10): an MSVCP140.dll older than 14.40 reads the zeroed
        /// mutex as its own layout in _Mtx_lock and faults reading 0x0 on VMA's first lock, the
        /// first buffer made (#126: 14.36 in System32 on Windows 10). The vma.dll the Windows
        /// builds ship (scripts/build-native-libs.sh) has the static C runtime and imports none,
        /// so only a vma.dll that imports MSVCP140.dll (a plain `dotnet build`'s) is checked. The
        /// DLL found is the one vma.dll would load: one already loaded, else the player's
        /// folder's, else Windows' search (System32).
        static string CppRuntimeTooOld()
        {
            string vma = System.IO.Path.Combine(AppContext.BaseDirectory, "vma.dll");
            if (System.IO.File.Exists(vma) && !ImportsLibrary(vma, "msvcp140.dll")) return null;
            if (!NativeLibrary.TryLoad("msvcp140.dll", typeof(VkContext).Assembly, null, out var handle)) return null;
            try
            {
                var path = new char[1024];
                uint n = GetModuleFileNameW(handle, path, (uint)path.Length);
                if (n == 0 || n >= path.Length) return null;
                var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(new string(path, 0, (int)n));
                return CppRuntimeReason(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                return null; // unread, so not known to be old: Vulkan tries
            }
            finally
            {
                NativeLibrary.Free(handle);
            }
        }

        /// The fallback's reason for MSVCP140.dll of this version, or null when it runs VMA.
        internal static string CppRuntimeReason(int major, int minor, int build, int revision)
            => major == 14 && minor < 40
                ? $"the Microsoft Visual C++ runtime is too old for Vulkan's memory allocator (MSVCP140.dll {major}.{minor}.{build}.{revision}, 14.40 or later needed); "
                  + "installing the latest Visual C++ Redistributable (x64) from Microsoft lets Vulkan start"
                : null;

        /// Whether the PE file at `path` imports `library` (case-insensitive), from its import
        /// table; true when the file cannot be read as one, so that the check it guards runs.
        internal static bool ImportsLibrary(string path, string library)
        {
            try
            {
                using var stream = System.IO.File.OpenRead(path);
                using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
                var table = pe.PEHeaders.PEHeader?.ImportTableDirectory ?? default;
                if (table.Size == 0) return false;
                // IMAGE_IMPORT_DESCRIPTOR: 20 bytes, the library name's RVA at 12; all zero ends.
                for (int at = table.RelativeVirtualAddress; ; at += 20)
                {
                    var entry = pe.GetSectionData(at).GetReader();
                    if (entry.Length < 20) return true;
                    entry.Offset = 12;
                    int nameRva = entry.ReadInt32();
                    if (nameRva == 0) return false;
                    var name = pe.GetSectionData(nameRva).GetReader();
                    var text = new System.Text.StringBuilder();
                    for (byte b; name.RemainingBytes > 0 && (b = name.ReadByte()) != 0;) text.Append((char)b);
                    if (string.Equals(text.ToString(), library, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
            {
                return true;
            }
        }

        [NotNative("the Vulkan start's C++ runtime check (kernel32), outside the D3D11 binding: not declared to the check")]
        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        static extern uint GetModuleFileNameW(nint module, char[] path, uint size);

        /// Picks a GPU for the GPU option: "integrated" prefers an integrated GPU and "discrete" a
        /// discrete one; "default" a discrete one as the original's exe asks the Windows drivers
        /// for, or, with `defaultInDriverOrder` (Linux, where the original sets nothing), the
        /// first the driver lists, as OpenGL's default device is the driver's. Among GPUs ranked
        /// alike the first listed wins. Never one that lacks a requirement, and a software
        /// rasterizer (Mesa's lavapipe) only when `allowSoftware` (an explicit `--renderer
        /// vulkan`): auto would otherwise trade a hardware OpenGL device for a CPU one. Returns
        /// -1 with the reason when none fits.
        ///
        /// Under auto (not `allowSoftware`), "default" and "discrete" also never move off a
        /// discrete GPU to a lesser one: when GPUs of that type are listed and none meets the
        /// requirements, -1, so OpenGL starts, which the exports and PRIME variables steer to the
        /// discrete GPU as they steer the original. Otherwise an old discrete GPU's driver
        /// (Vulkan 1.2, say) would put the game on the integrated GPU. On Linux under "default"
        /// only when the discrete GPU is the first listed (the driver's default, OpenGL's GPU).
        public static int Choose(IReadOnlyList<VkCandidate> candidates, string gpuChoice, bool allowSoftware, bool defaultInDriverOrder, out string reason)
        {
            bool driverOrder = defaultInDriverOrder && gpuChoice is not ("integrated" or "discrete");
            var asked = candidates.FirstOrDefault(c => c.Type == VkPhysicalDeviceType.DiscreteGpu);
            if (!allowSoftware && gpuChoice != "integrated" && asked != null
                && !candidates.Any(c => c.Type == VkPhysicalDeviceType.DiscreteGpu && c.Missing == null)
                && (!driverOrder || ReferenceEquals(candidates.FirstOrDefault(c => !c.Software), asked)))
            {
                var other = candidates.FirstOrDefault(c => !ReferenceEquals(c, asked) && c.Missing == null && !c.Software);
                reason = $"{asked.Name} ({TypeName(asked.Type)}, the GPU gpu option {gpuChoice} asks for): {asked.Missing}; the next renderer draws on it instead"
                         + (other != null ? $" (--renderer vulkan uses {other.Name})" : "");
                return -1;
            }
            int Rank(VkCandidate c) => (c.Type, gpuChoice) switch
            {
                (VkPhysicalDeviceType.Cpu, _) => 4,
                _ when driverOrder => 0,
                (VkPhysicalDeviceType.IntegratedGpu, "integrated") => 0,
                (VkPhysicalDeviceType.DiscreteGpu, "integrated") => 1,
                (VkPhysicalDeviceType.DiscreteGpu, _) => 0,
                (VkPhysicalDeviceType.IntegratedGpu, _) => 1,
                (VkPhysicalDeviceType.VirtualGpu, _) => 2,
                _ => 3,
            };
            int best = -1;
            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (c.Missing != null || (c.Software && !allowSoftware)) continue;
                if (best < 0 || Rank(c) < Rank(candidates[best])) best = i;
            }
            if (best >= 0)
            {
                var chosen = candidates[best];
                var wanted = gpuChoice == "integrated" ? VkPhysicalDeviceType.IntegratedGpu : VkPhysicalDeviceType.DiscreteGpu;
                reason = driverOrder ? $"{chosen.Name} ({TypeName(chosen.Type)}, gpu option {gpuChoice}: the first GPU the driver lists)"
                    : chosen.Type == wanted
                    ? $"{chosen.Name} ({TypeName(chosen.Type)}, gpu option {gpuChoice})"
                    : $"{chosen.Name} ({TypeName(chosen.Type)}; gpu option {gpuChoice} prefers {(wanted == VkPhysicalDeviceType.IntegratedGpu ? "an integrated" : "a discrete")} GPU, and none is usable)";
                return best;
            }
            if (candidates.Count == 0) reason = "no Vulkan device";
            else reason = string.Join("; ", candidates.Select(c => c.Missing != null ? $"{c.Name}: {c.Missing}"
                : $"{c.Name}: a software rasterizer (only used with --renderer vulkan)"));
            return -1;
        }

        static string TypeName(VkPhysicalDeviceType t) => t switch
        {
            VkPhysicalDeviceType.DiscreteGpu => "discrete",
            VkPhysicalDeviceType.IntegratedGpu => "integrated",
            VkPhysicalDeviceType.VirtualGpu => "virtual",
            VkPhysicalDeviceType.Cpu => "software",
            _ => "other",
        };

        public static readonly int RequiredApi = (1 << 22) | (3 << 12);

        /// Tests of the fallback (ONI_VULKAN_FAIL=context|device|presenter): start-up fails at
        /// that step, after it has made what it makes, as a driver failing there would.
        public static void FailAt(string step)
        {
            if (VkFault.Has(step))
                throw new VulkanUnavailableException($"ONI_VULKAN_FAIL={step} (a test of the fallback)");
        }

        /// The chosen GPU and its driver (read before the device is made).
        public VkGpuIdentity Identity;

        /// Instance, device and allocator; throws VulkanUnavailableException with the reason,
        /// having released whatever it made. `admit`, given the chosen GPU and driver before the
        /// device is made, returns why not to go on (the deny list, the start-up guard) or null.
        public VkContext(string gpuChoice, bool allowSoftware, string cacheDirectory, Func<VkGpuIdentity, string> admit = null)
        {
            pipelineCachePath = cacheDirectory == null ? null : System.IO.Path.Combine(cacheDirectory, "vulkan-pipelines.bin");
            try
            {
                Create(gpuChoice, allowSoftware, admit);
            }
            catch (Exception e)
            {
                Dispose();
                if (e is VulkanUnavailableException) throw;
                throw new VulkanUnavailableException($"{e.GetType().Name}: {e.Message}", e);
            }
        }

        void Create(string gpuChoice, bool allowSoftware, Func<VkGpuIdentity, string> admit)
        {
            if (!LoaderPresent(out var loader)) throw new VulkanUnavailableException(loader);
            if (OperatingSystem.IsWindows() && CppRuntimeTooOld() is { } runtime) throw new VulkanUnavailableException(runtime);
            GlfwPlatform.Initialize();
            // PROTOTYPE (Gl.RemotePresent, Linux): the launcher presents; the game makes no surface.
            bool remote = OperatingSystem.IsLinux() && OniMoono.Desktop.Gl.RemotePresent.On;
            if (!remote && !Glfw.VulkanSupported()) throw new VulkanUnavailableException("GLFW finds no Vulkan support for windows");
            int instanceVersion = 0;
            Brutal.VulkanApi.Vulkan.EnumerateInstanceVersion(&instanceVersion);
            if (instanceVersion < RequiredApi) throw new VulkanUnavailableException($"the Vulkan loader is version {Version(instanceVersion)}; 1.3 is needed");
            var extensions = new HashSet<string>();
            if (!remote)
            {
                byte** required = Glfw.GetRequiredInstanceExtensions(out uint count);
                if (required == null) throw new VulkanUnavailableException("GLFW names no surface extensions");
                for (int i = 0; i < count; i++) extensions.Add(Marshal.PtrToStringUTF8((nint)required[i]));
            }
            var layers = new HashSet<string>();
            // "info": the layer's and the loader's informational messages too (to see it is there);
            // "sync": synchronization validation too (VK_EXT_validation_features), off by default;
            // "best": the layer's best-practices checks, which report slow patterns as performance
            // warnings (its vendor checks are layer settings: VK_LAYER_VALIDATE_BEST_PRACTICES_AMD
            // and the like in the environment).
            var validationSetting = Environment.GetEnvironmentVariable("ONI_VULKAN_VALIDATION");
            Validation |= validationSetting is "1" or "info" or "sync" or "best";
            bool extraValidation = false;
            if (Validation)
            {
                if (LayerAvailable(VK.LAYER_KHRONOS_VALIDATION) || (AddLocalValidationLayer() && LayerAvailable(VK.LAYER_KHRONOS_VALIDATION)))
                {
                    layers.Add(VK.LAYER_KHRONOS_VALIDATION);
                    extensions.Add(VK.EXT_DEBUG_UTILS_EXTENSION_NAME);
                    if (validationSetting is "sync" or "best")
                    {
                        extensions.Add("VK_EXT_validation_features");
                        extraValidation = true;
                    }
                }
                else
                {
                    EngineLog.Engine("vulkan: validation asked for, but the Khronos validation layer is not installed (scripts/get-vulkan-validation.sh fetches it)");
                    Validation = false;
                }
            }
            // The layers the loader offers, implicit ones (overlays, recorders, game boosters)
            // among them: suspects when the loader ends the process before any GPU is listed
            // (oni-moono-crashes#8).
            EngineLog.Engine($"vulkan: loader {LoaderVersion()}; layers: {LayerSummary()}");
            fixed (byte* appName = "Oxygen Not Included\0"u8)
            fixed (byte* engineName = "Moono\0"u8)
            {
                var app = new VkApplicationInfo { ApplicationName = appName, EngineName = engineName, ApiVersion = RequiredApi };
                var syncFeature = validationSetting == "best" ? VkValidationFeatureEnableEXT.BestPracticesEXT : VkValidationFeatureEnableEXT.SynchronizationValidationEXT;
                var validationFeatures = new VkValidationFeaturesEXT { EnabledValidationFeatureCount = 1, EnabledValidationFeatures = &syncFeature };
                Instance = Brutal.VulkanApi.Vulkan.CreateInstance(new Instance.CreateInfo
                {
                    AppInfo = app, EnabledExtensions = extensions, EnabledLayers = layers, Next = extraValidation ? &validationFeatures : null,
                });
            }
            if (Validation)
            {
                var info = new VkDebugUtilsMessengerCreateInfoEXT
                {
                    MessageSeverity = VkDebugUtilsMessageSeverityFlagsEXT.ErrorBitEXT | VkDebugUtilsMessageSeverityFlagsEXT.WarningBitEXT
                                      | (validationSetting == "info" ? VkDebugUtilsMessageSeverityFlagsEXT.InfoBitEXT : 0),
                    MessageType = VkDebugUtilsMessageTypeFlagsEXT.GeneralBitEXT | VkDebugUtilsMessageTypeFlagsEXT.ValidationBitEXT
                                  | VkDebugUtilsMessageTypeFlagsEXT.PerformanceBitEXT,
                    PfnUserCallback = new PfnVkDebugUtilsMessengerCallbackEXT(&OnValidationMessage),
                };
                messenger = Instance.CreateDebugUtilsMessengerEXT(info, null);
                EngineLog.Engine(!extraValidation ? "vulkan: Khronos validation layer on"
                                 : validationSetting == "best" ? "vulkan: Khronos validation layer on, with its best-practices checks"
                                 : "vulkan: Khronos validation layer on, with synchronization validation");
            }

            // The GPUs as the loader wraps them. BRUTAL's Instance lists them with a count call
            // and a fill call and keeps neither the fill call's result nor its count. The loader
            // wraps only the handles its chain of layers and drivers reports, and only when that
            // answer is a success: an implicit layer that writes more GPUs than it reports, or
            // reports an error after writing them, leaves a handle of its own in the list, and the
            // loader ends the process (abort) on the first call given one: 0xC0000409 in
            // vulkan-1.dll on hybrid laptops with AMD's and NVIDIA's layers installed
            // (oni-moono-crashes#8, #31, #43). The list is read again here, and only the handles
            // the loader wrapped are used.
            var physical = LoaderPhysicalDevices();
            var candidates = new List<VkCandidate>();
            foreach (var pd in physical)
            {
                var p = pd.GetProperties();
                candidates.Add(new VkCandidate(Utf8(p.DeviceName, 256), p.DeviceType, p.ApiVersion, MissingRequirements(pd, p), OperatingSystem.IsWindows() ? LuidOf(pd, p) : 0, (uint)p.VendorID, (uint)p.DeviceID));
            }
            // With its Windows LUID, which DXGI's adapter lines (d3d11: adapters) also give: one
            // log then tells which GPU each API takes and whether it is integrated (the D3D11
            // plan's M8: the GPU choice on a hybrid laptop is settled by the first such log).
            foreach (var c in candidates)
                EngineLog.Engine($"vulkan: device {c.Name} ({TypeName(c.Type)}, Vulkan {Version(c.ApiVersion)}{(c.Luid != 0 ? $", luid {c.Luid:x}" : "")}){(c.Missing != null ? ": " + c.Missing : "")}");
            if (OperatingSystem.IsWindows())
                foreach (var name in UnlistedByVulkan(OniMoono.Desktop.Gl.Dxgi.Adapters(), candidates))
                    EngineLog.Engine($"vulkan: Windows lists the GPU {name}, which Vulkan does not; its Vulkan driver may be missing or broken");
            int chosen = Choose(candidates, gpuChoice, allowSoftware, OperatingSystem.IsLinux(), out var why);
            if (chosen < 0) throw new VulkanUnavailableException(why);
            Physical = physical[chosen];
            Properties = Physical.GetProperties();
            DeviceName = candidates[chosen].Name;

            var features = new VkPhysicalDeviceFeatures2();
            var f12 = new VkPhysicalDeviceVulkan12Features();
            var f13 = new VkPhysicalDeviceVulkan13Features();
            var fPriority = new VkPhysicalDeviceMemoryPriorityFeaturesEXT();
            bool priorityExtension = Physical.SupportsExtension("VK_EXT_memory_priority"u8);
            var fFault = new VkPhysicalDeviceFaultFeaturesEXT();
            bool faultExtension = Physical.SupportsExtension("VK_EXT_device_fault"u8);
            features.Next = &f12;
            f12.Next = &f13;
            if (priorityExtension) f13.Next = &fPriority;
            if (faultExtension)
            {
                if (priorityExtension) fPriority.Next = &fFault;
                else f13.Next = &fFault;
            }
            Physical.GetFeatures2(ref features);
            TextureCompressionBC = features.Features.TextureCompressionBC;
            SamplerAnisotropy = features.Features.SamplerAnisotropy;
            MirrorClampToEdge = f12.SamplerMirrorClampToEdge;
            PushDescriptors = Physical.SupportsExtension("VK_KHR_push_descriptor"u8);
            MemoryBudget = Physical.SupportsExtension("VK_EXT_memory_budget"u8);
            MemoryPriority = priorityExtension && fPriority.MemoryPriority;
            DeviceFault = faultExtension && fFault.DeviceFault;
            // Windows, presenting through DXGI (VkDxgiTarget): a D3D11 texture imported as an
            // image, its keyed mutex taken and given back by the presenter's submissions.
            if (OperatingSystem.IsWindows())
            {
                ExternalMemoryWin32 = Physical.SupportsExtension("VK_KHR_external_memory_win32"u8);
                Win32KeyedMutex = Physical.SupportsExtension("VK_KHR_win32_keyed_mutex"u8);
                ExternalSemaphoreWin32 = Physical.SupportsExtension("VK_KHR_external_semaphore_win32"u8);
            }
            // Linux: the sandbox launcher's image (VkRemoteTarget), or the async camera's handover
            // image, made by the display thread's own device (VkNativeCamera).
            ExternalFd = OperatingSystem.IsLinux() && (OniMoono.Desktop.Gl.RemotePresent.On || OniMoono.Engine.Rendering.AsyncCamera.Requested)
                         && Physical.SupportsExtension("VK_KHR_external_memory_fd"u8);
            ExternalSemaphoreFd = ExternalFd && OniMoono.Desktop.Gl.RemotePresent.On && Physical.SupportsExtension("VK_KHR_external_semaphore_fd"u8);
            DxgiInterop = OperatingSystem.IsWindows() && (OniMoono.Desktop.Gl.DxgiSwapChain.Enabled || OniMoono.Desktop.Gl.RemotePresent.On)
                          && VkDxgiSupport.MissingExtensions(ExternalMemoryWin32, Win32KeyedMutex) == null;
            DriverInfo = DriverDescription(out int driverId);
            Identity = new VkGpuIdentity((uint)Properties.VendorID, (uint)Properties.DeviceID, (uint)Properties.DriverVersion, driverId, DriverName, DeviceName, candidates[chosen].Type == VkPhysicalDeviceType.IntegratedGpu);
            if (admit?.Invoke(Identity) is { } refused) throw new VulkanUnavailableException(refused);

            var enable = new VkPhysicalDeviceFeatures2();
            enable.Features.TextureCompressionBC = TextureCompressionBC;
            enable.Features.SamplerAnisotropy = SamplerAnisotropy;
            var e12 = new VkPhysicalDeviceVulkan12Features { SamplerMirrorClampToEdge = MirrorClampToEdge };
            var e13 = new VkPhysicalDeviceVulkan13Features { DynamicRendering = true, Synchronization2 = true };
            var ePriority = new VkPhysicalDeviceMemoryPriorityFeaturesEXT { MemoryPriority = true };
            enable.Next = &e12;
            e12.Next = &e13;
            var eFault = new VkPhysicalDeviceFaultFeaturesEXT { DeviceFault = true };
            if (MemoryPriority) e13.Next = &ePriority;
            if (DeviceFault)
            {
                if (MemoryPriority) ePriority.Next = &eFault;
                else e13.Next = &eFault;
            }
            QueueFamily = Physical.GetFirstQueueFamilyWithFlag(VkQueueFlags.GraphicsBit);
            float priority = 1f;
            var queueInfo = new VkDeviceQueueCreateInfo { QueueFamilyIndex = QueueFamily, QueueCount = 1, QueuePriorities = &priority };
            var deviceExtensions = new HashSet<string> { VK.KHR_SWAPCHAIN_EXTENSION_NAME };
            if (PushDescriptors) deviceExtensions.Add("VK_KHR_push_descriptor");
            if (MemoryBudget) deviceExtensions.Add("VK_EXT_memory_budget");
            if (MemoryPriority) deviceExtensions.Add("VK_EXT_memory_priority");
            if (DeviceFault) deviceExtensions.Add("VK_EXT_device_fault");
            if (ExternalFd)
            {
                deviceExtensions.Add("VK_KHR_external_memory_fd");
                if (ExternalSemaphoreFd) deviceExtensions.Add("VK_KHR_external_semaphore_fd");
            }
            if (DxgiInterop)
            {
                deviceExtensions.Add("VK_KHR_external_memory_win32");
                deviceExtensions.Add("VK_KHR_win32_keyed_mutex");
            }
            Device = Physical.CreateDevice(new Device.CreateInfo
            {
                Extensions = deviceExtensions,
                QueueCreateInfos = new ReadOnlySpan<VkDeviceQueueCreateInfo>(&queueInfo, 1),
                Next = new Brutal.Pointers.Ptr(&enable),
            });
            Queue = Device.GetQueue(QueueFamily, 0);
            // ONI_VULKAN_FAIL=heap-limit:MB (tests): VMA treats each device-local heap as at
            // most MB, as a small iGPU heap would be (#114: 1,879 MB).
            var memory = Physical.GetMemoryProperties();
            memoryTypeFlags = new VkMemoryPropertyFlags[memory.MemoryTypeCount];
            for (int i = 0; i < memoryTypeFlags.Length; i++) memoryTypeFlags[i] = memory.MemoryTypes[i].PropertyFlags;
            deviceLocalHeaps = new bool[memory.MemoryHeapCount];
            for (int i = 0; i < deviceLocalHeaps.Length; i++)
            {
                deviceLocalHeaps[i] = (memory.MemoryHeaps[i].Flags & VkMemoryHeapFlags.DeviceLocalBit) != 0;
                if (deviceLocalHeaps[i] && (textureHeap < 0 || memory.MemoryHeaps[i].Size.Value > memory.MemoryHeaps[textureHeap].Size.Value)) textureHeap = i;
            }
            var limits = stackalloc ulong[Math.Max(1, (int)memory.MemoryHeapCount)];
            long heapLimit = (long)VkFault.Number("heap-limit") * 1_000_000;
            for (int i = 0; i < memory.MemoryHeapCount; i++)
                limits[i] = HeapSizeLimit(heapLimit, (long)memory.MemoryHeaps[i].Size.Value, (memory.MemoryHeaps[i].Flags & VkMemoryHeapFlags.DeviceLocalBit) != 0);
            var functions = new Vma.VulkanFunctions
            {
                vkGetInstanceProcAddr = (nint)Brutal.VulkanApi.Vulkan.GetInstanceProcAddr.Invoke,
                vkGetDeviceProcAddr = (nint)Device.PInvoke.vkGetDeviceProcAddr.Invoke,
            };
            var allocator = new Vma.AllocatorCreateInfo
            {
                instance = Instance.Handle.VkHandle,
                physicalDevice = Physical.Handle.VkHandle,
                device = Device.Handle.VkHandle,
                vulkanApiVersion = (uint)RequiredApi,
                flags = (MemoryBudget ? Vma.AllocatorCreateExtMemoryBudgetBit : 0) | (MemoryPriority ? Vma.AllocatorCreateExtMemoryPriorityBit : 0),
                pHeapSizeLimit = heapLimit > 0 ? limits : null,
                pVulkanFunctions = &functions,
            };
            fixed (nint* made = &Allocator) VkCheck.Ok(Vma.vmaCreateAllocator(&allocator, made), "vmaCreateAllocator");
            PipelineCache = CreatePipelineCache();
            FailAt("context");
            EngineLog.Engine($"vulkan: using {why}; {DriverInfo}; BC textures {(TextureCompressionBC ? "sampled" : "decoded on upload")}, "
                             + $"descriptors {(PushDescriptors ? "pushed" : "from per-frame pools")}; memory budgets {(MemoryBudget ? "from the driver" : "estimated")}, "
                             + $"render targets {(OwnTargetMemory ? "in memory of their own" : "in shared blocks (ONI_VULKAN_TARGETS)")}{(OwnTargetMemory && MemoryPriority ? " at high priority" : "")}; "
                             + $"device faults {(DeviceFault ? "reported (VK_EXT_device_fault)" : faultExtension ? "not reported (VK_EXT_device_fault without its feature)" : "not reported (no VK_EXT_device_fault)")}");
            // What tells drivers apart when the DXGI handover fails (#107); once per session.
            if (OperatingSystem.IsWindows())
                EngineLog.Engine($"vulkan: {DriverIdentity}; VK_KHR_external_memory_win32 {YesNo(ExternalMemoryWin32)}, VK_KHR_win32_keyed_mutex {YesNo(Win32KeyedMutex)}, "
                                 + $"VK_KHR_external_semaphore_win32 {YesNo(ExternalSemaphoreWin32)} (not used){(DxgiInterop ? "" : "; DXGI interop off")}");
        }

        static string YesNo(bool b) => b ? "yes" : "no";

        VkMemoryPropertyFlags[] memoryTypeFlags = Array.Empty<VkMemoryPropertyFlags>();
        bool[] deviceLocalHeaps = Array.Empty<bool>();

        /// What DeviceLocalRoom keeps free: a spare descriptor pool is a few MB; this leaves the
        /// rest of a frame's uploads their room too.
        public const long RoomMargin = 128_000_000;

        /// AMD's amdvlk drivers (VK_DRIVER_ID_AMD_PROPRIETARY, VK_DRIVER_ID_AMD_OPEN_SOURCE):
        /// vkCreateDescriptorPool calls abort() when video memory is out rather than returning
        /// an error (oni-moono-crashes#5, #196), so no pool is made there without room
        /// (PoolReserve).
        public bool PoolsAbortWithoutRoom => Identity.DriverId is 1 or 2;

        /// Whether every device-local heap is RoomMargin or more under its budget (VMA's figures:
        /// the driver's with VK_EXT_memory_budget, else VMA's estimate). Device thread.
        public bool DeviceLocalRoom()
        {
            if (Allocator == 0) return false;
            var budgets = stackalloc Vma.Budget[deviceLocalHeaps.Length];
            Vma.vmaGetHeapBudgets(Allocator, budgets);
            for (int i = 0; i < deviceLocalHeaps.Length; i++)
                if (deviceLocalHeaps[i] && (long)budgets[i].usage + RoomMargin > (long)budgets[i].budget) return false;
            return true;
        }

        /// The largest device-local heap: where VMA puts textures while it has room.
        int textureHeap = -1;

        /// The largest device-local heap's use and budget (VMA's figures, as DeviceLocalRoom's),
        /// or (0, 0) without one. Device thread.
        public (long Usage, long Budget) TextureHeapUse()
        {
            if (Allocator == 0 || textureHeap < 0) return (0, 0);
            var budgets = stackalloc Vma.Budget[deviceLocalHeaps.Length];
            Vma.vmaGetHeapBudgets(Allocator, budgets);
            return ((long)budgets[textureHeap].usage, (long)budgets[textureHeap].budget);
        }

        /// Every memory heap's use and budget (VMA's figures, as DeviceLocalRoom's).
        public Vma.Budget[] HeapBudgets()
        {
            var budgets = new Vma.Budget[deviceLocalHeaps.Length];
            fixed (Vma.Budget* p = budgets) Vma.vmaGetHeapBudgets(Allocator, p);
            return budgets;
        }

        /// A memory type's property flags (none for a type the device does not have).
        public VkMemoryPropertyFlags MemoryTypeFlags(uint type) => type < memoryTypeFlags.Length ? memoryTypeFlags[type] : 0;

        /// VMA's limit for a heap under ONI_VULKAN_FAIL=heap-limit (`limit` bytes, 0: none):
        /// device-local heaps at most `limit`, the others unlimited (VK_WHOLE_SIZE).
        internal static ulong HeapSizeLimit(long limit, long heapSize, bool deviceLocal)
            => limit > 0 && deviceLocal ? (ulong)Math.Min(limit, heapSize) : ulong.MaxValue;

        /// Descriptors a pushed set may hold.
        public int MaxPushDescriptors;

        string DriverDescription(out int driverId)
        {
            var ids = new VkPhysicalDeviceIdProperties();
            var driver = new VkPhysicalDeviceDriverProperties { Next = &ids };
            var push = new VkPhysicalDevicePushDescriptorProperties();
            var props = new VkPhysicalDeviceProperties2 { Next = &driver };
            if (PushDescriptors)
            {
                driver.Next = &push;
                push.Next = &ids;
            }
            Physical.GetProperties2(ref props);
            Luid = ids.DeviceLUIDValid ? *(long*)ids.DeviceLUID : 0;
            DeviceUuid = new ReadOnlySpan<byte>(ids.DeviceUUID, 16).ToArray();
            DriverUuid = new ReadOnlySpan<byte>(ids.DriverUUID, 16).ToArray();
            MaxPushDescriptors = PushDescriptors ? push.MaxPushDescriptors : 0;
            DriverName = Utf8(driver.DriverName, 256);
            driverId = (int)driver.DriverID;
            var c = driver.ConformanceVersion;
            string idName = driver.DriverID.ToString();
            if (idName.EndsWith("KHR", StringComparison.Ordinal)) idName = idName[..^3];
            DriverIdentity = $"driver ID {idName} ({driverId}), driverVersion 0x{(uint)Properties.DriverVersion:X8}, conformance {c.Major}.{c.Minor}.{c.Subminor}.{c.Patch}";
            return $"Vulkan {Version(Properties.ApiVersion)}, driver {DriverName} {Utf8(driver.DriverInfo, 256)}".TrimEnd();
        }

        static string Utf8(byte* p, int max)
        {
            int n = 0;
            while (n < max && p[n] != 0) n++;
            return System.Text.Encoding.UTF8.GetString(p, n);
        }

        /// Windows' LUID for a physical device (0 when the driver gives none). Only asked of a
        /// Vulkan 1.1 device: vkGetPhysicalDeviceProperties2 is core from 1.1, and the GPUs this
        /// is about are old.
        static long LuidOf(PhysicalDevice pd, VkPhysicalDeviceProperties p)
        {
            if (p.ApiVersion < ((1 << 22) | (1 << 12))) return 0;
            var ids = new VkPhysicalDeviceIdProperties();
            var props = new VkPhysicalDeviceProperties2 { Next = &ids };
            pd.GetProperties2(ref props);
            return ids.DeviceLUIDValid ? *(long*)ids.DeviceLUID : 0;
        }

        /// The hardware GPUs DXGI lists that no Vulkan device is (by LUID, or by vendor and
        /// device id: DXGI may list one GPU twice, as on the RTX 3090 desktop, where a second
        /// entry has a LUID Vulkan never reports): a GPU whose Vulkan driver is missing or
        /// broken, which the choice above can't see. Only a log line, never a reason to change
        /// renderer: DXGI also lists remote, indirect and virtual displays. Microsoft's own
        /// adapters (Basic Render Driver, WARP) and software ones are left out, and nothing is
        /// said when a Vulkan device gives no LUID (it might be any of them).
        public static IEnumerable<string> UnlistedByVulkan(IReadOnlyList<OniMoono.Desktop.Gl.Dxgi.Adapter> dxgi, IReadOnlyList<VkCandidate> vulkan)
        {
            if (vulkan.Any(c => !c.Software && c.Luid == 0)) return [];
            return dxgi.Where(a => !a.Software && a.VendorId != 0x1414 && a.Luid != 0
                                && !vulkan.Any(c => c.Luid == a.Luid || (c.VendorId == a.VendorId && c.DeviceId == a.DeviceId)))
                .Select(a => a.Name).ToList();
        }

        /// What a device lacks of this device's requirements (null: nothing).
        static string MissingRequirements(PhysicalDevice pd, VkPhysicalDeviceProperties p)
        {
            if (p.ApiVersion < RequiredApi) return $"Vulkan {Version(p.ApiVersion)}, 1.3 needed";
            var features = new VkPhysicalDeviceFeatures2();
            var f12 = new VkPhysicalDeviceVulkan12Features();
            var f13 = new VkPhysicalDeviceVulkan13Features();
            features.Next = &f12;
            f12.Next = &f13;
            pd.GetFeatures2(ref features);
            var missing = new List<string>();
            if (!f13.DynamicRendering) missing.Add("dynamic rendering");
            if (!f13.Synchronization2) missing.Add("synchronization2");
            if (!pd.SupportsExtension(VK.KHR_SWAPCHAIN_EXTENSION_NAME)) missing.Add("swapchains");
            if (pd.GetFirstQueueFamilyWithFlag(VkQueueFlags.GraphicsBit) < 0) missing.Add("a graphics queue");
            return missing.Count == 0 ? null : "lacks " + string.Join(", ", missing);
        }

        public static string Version(int v) => $"{(v >> 22) & 0x7F}.{(v >> 12) & 0x3FF}.{v & 0xFFF}";

        /// A validation layer fetched by scripts/get-vulkan-validation.sh, when the system has none:
        /// `vulkan-validation/` beside the executable (a staged Windows player), else a checkout's
        /// out/local-tools/vulkan-validation/{windows,linux} above it; the loader is pointed there
        /// with VK_ADD_LAYER_PATH (in the native environment, which the loader reads), unless that
        /// is set already. False when there is none.
        static bool AddLocalValidationLayer()
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VK_ADD_LAYER_PATH"))) return false;
            string os = OperatingSystem.IsWindows() ? "windows" : "linux";
            const string manifest = "VkLayer_khronos_validation.json";
            string found = null;
            var beside = System.IO.Path.Combine(AppContext.BaseDirectory, "vulkan-validation");
            if (System.IO.File.Exists(System.IO.Path.Combine(beside, manifest))) found = beside;
            for (var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory); found == null && dir != null; dir = dir.Parent)
            {
                var candidate = System.IO.Path.Combine(dir.FullName, "out", "local-tools", "vulkan-validation", os);
                if (System.IO.File.Exists(System.IO.Path.Combine(candidate, manifest))) found = candidate;
            }
            if (found == null) return false;
            if (OperatingSystem.IsWindows()) Environment.SetEnvironmentVariable("VK_ADD_LAYER_PATH", found);
            else if (setenv("VK_ADD_LAYER_PATH", found, 1) != 0) return false;
            EngineLog.Engine($"vulkan: validation layer from {found}");
            return true;
        }

        // .NET keeps its own copy of the environment on Unix: the loader reads the C library's.
        [NotNative("a Linux library (libX11, libXrandr, libxkbcommon, libc), not in the Windows SDK")]
        [DllImport("libc", CharSet = CharSet.Ansi)]
        static extern int setenv(string name, string value, int overwrite);

        static bool LayerAvailable(string name) => LayerNames().Contains(name);

        /// The instance layers the loader lists (explicit and implicit alike).
        static List<string> LayerNames()
        {
            int count = Brutal.VulkanApi.Vulkan.EnumerateInstanceLayerProperties_Count();
            var layers = new VkLayerProperties[count];
            Brutal.VulkanApi.Vulkan.EnumerateInstanceLayerProperties_Write(layers);
            var names = new List<string>(count);
            foreach (var l in layers)
            {
                var copy = l;
                // Entries past a shorter second answer stay zeroed: no name.
                if (Utf8(copy.LayerName, 256) is { Length: > 0 } layerName) names.Add(layerName);
            }
            return names;
        }

        static string LayerSummary()
        {
            try
            {
                var names = LayerNames();
                return names.Count > 0 ? string.Join(", ", names) : "none";
            }
            catch (VkResultError e)
            {
                return $"unread ({e.Message})";
            }
        }

        /// The GPUs from a count call and a fill call of vkEnumeratePhysicalDevices, the
        /// loader's wrapped handles only; BRUTAL's own PhysicalDevice objects where it has the same
        /// handle (its Instance.PhysicalDevices).
        PhysicalDevice[] LoaderPhysicalDevices()
        {
            var enumerate = Instance.PInvoke.vkEnumeratePhysicalDevices;
            int count = 0;
            var result = enumerate.Invoke(Instance.Handle, &count, null);
            int written = 0;
            var handles = new nint[result == VkResult.Success ? Math.Max(count, 0) : 0];
            if (handles.Length > 0)
            {
                written = handles.Length;
                fixed (nint* p = handles) result = enumerate.Invoke(Instance.Handle, &written, (VkPhysicalDevice*)p);
            }
            var wrapped = LoaderWrapped(result, written, handles);
            if (wrapped.Length != count || result is not (VkResult.Success or VkResult.Incomplete))
                EngineLog.Engine($"vulkan: the loader counted {count} GPU(s) and then wrapped {wrapped.Length} (the second answer: {written}, {result}); a driver or layer changed its answer, and the GPUs wrapped are used");
            int beforeEmpty = wrapped.Length;
            wrapped = wrapped.Where(h => !LoaderWrappedNothing(h)).ToArray();
            if (wrapped.Length != beforeEmpty)
                EngineLog.Engine($"vulkan: {beforeEmpty - wrapped.Length} of the {beforeEmpty} GPU(s) the loader wrapped hold no driver handle (a layer reported a GPU it never wrote); they are left out");
            var listed = Instance.PhysicalDevices;
            return wrapped.Select(h => listed.FirstOrDefault(pd => pd.VkHandle == h) ?? NewPhysicalDevice(Instance, new VkPhysicalDevice(h))).ToArray();
        }

        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Constructor)]
        static extern PhysicalDevice NewPhysicalDevice(Instance instance, VkPhysicalDevice handle);

        /// The handles of a vkEnumeratePhysicalDevices fill call that the loader wrapped: none
        /// unless it succeeded (VK_SUCCESS or VK_INCOMPLETE), and then the first `written`, the
        /// count it reported; never a null one.
        internal static nint[] LoaderWrapped(VkResult result, int written, IReadOnlyList<nint> handles)
            => result is VkResult.Success or VkResult.Incomplete
                ? handles.Take(Math.Clamp(written, 0, handles.Count)).Where(h => h != 0).ToArray()
                : [];

        /// The loader's mark on a physical device it wrapped (PHYS_TRAMP_MAGIC_NUMBER, loader_common.h).
        internal const ulong LoaderTrampolineMagic = 0x10ADED020210ADED;

        /// Whether a handle the loader wrapped holds no handle of the layers' and drivers' below
        /// it. The loader wraps whatever the chain left in the caller's array, a null it never
        /// wrote too, and every call on such a GPU then ends the process: its trampolines take
        /// the handle within (loader_unwrap_physical_device) and abort on a wrong mark or a null
        /// one ("Invalid physicalDevice"). Seen on a hybrid laptop with AMD's switchable-graphics
        /// layer of an early-2020 driver, a Radeon 535 beside an Intel GPU: one GPU reported and
        /// wrapped, 0xC0000409 in its first vkGetPhysicalDeviceProperties
        /// (oni-moono-crashes#48). The wrapper is {dispatch, instance, mark, handle} from loader
        /// 1.3.204, the first 1.3 one, to the current one; only a wrapper that bears the mark is
        /// judged, so any other layout keeps every GPU as before.
        internal static bool LoaderWrappedNothing(nint handle)
        {
            var wrapper = (ulong*)handle;
            return wrapper[2] == LoaderTrampolineMagic && wrapper[3] == 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
        static Brutal.Bool32 OnValidationMessage(VkDebugUtilsMessageSeverityFlagsEXT severity, VkDebugUtilsMessageTypeFlagsEXT type, VkDebugUtilsMessengerCallbackDataEXT* data, void* user)
        {
            bool error = (severity & VkDebugUtilsMessageSeverityFlagsEXT.ErrorBitEXT) != 0;
            if (error) System.Threading.Interlocked.Increment(ref ValidationErrors);
            var message = data->Message != null ? Marshal.PtrToStringUTF8((nint)data->Message) : "";
            // Each distinct message the first few times.
            int seen = messages.AddOrUpdate(data->MessageIdNumber, 1, (_, n) => n + 1);
            string kind = error ? "error" : (severity & VkDebugUtilsMessageSeverityFlagsEXT.WarningBitEXT) != 0 ? "warning" : "info";
            if (seen <= 3) EngineLog.Engine($"vulkan validation {kind} (frame {UnityEngine.Time.frameCount}, #{seen}): {message}");
            return false;
        }

        static readonly System.Collections.Concurrent.ConcurrentDictionary<int, int> messages = new();

        /// ONI_VK_PIPELINE_CACHE=0: the cache file is not read (measurements of a launch without
        /// it); it is still written.
        static readonly bool ReadPipelineCache = Environment.GetEnvironmentVariable("ONI_VK_PIPELINE_CACHE") != "0";

        /// The driver's cache data from the file, when it is whole and this device's
        /// (VkPipelineCacheFile); otherwise null, the file left to be replaced at shutdown.
        byte[] ReadPipelineCacheFile()
        {
            if (pipelineCachePath == null || !ReadPipelineCache) return null;
            byte[] file;
            try
            {
                if (!System.IO.File.Exists(pipelineCachePath)) return null;
                file = System.IO.File.ReadAllBytes(pipelineCachePath);
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                EngineLog.Engine($"vulkan: pipeline cache unreadable ({e.Message})");
                return null;
            }
            var props = Properties;
            // VK_UUID_SIZE bytes; `props` is a local, so its fixed buffer does not move.
            var uuid = new ReadOnlySpan<byte>(props.PipelineCacheUUID, 16);
            var data = VkPipelineCacheFile.Unwrap(file, (uint)props.VendorID, (uint)props.DeviceID, uuid, out var why);
            EngineLog.Engine(data != null ? $"vulkan: pipeline cache read ({data.Length / 1000} KB)" : $"vulkan: pipeline cache file discarded: {why}");
            return data;
        }

        VkPipelineCache CreatePipelineCache()
        {
            byte[] data = ReadPipelineCacheFile();
            fixed (byte* p = data)
            {
                var info = new VkPipelineCacheCreateInfo { InitialDataSize = (nuint)(data?.Length ?? 0), InitialData = p };
                try
                {
                    return Device.CreatePipelineCache(info, null);
                }
                catch (VkResultError e) when (data != null)
                {
                    // Data from another driver or GPU gives an empty cache, not an error (the
                    // specification), and vkCreatePipelineCache's errors are out of memory and
                    // unknown: tried once more without the data, as a guard against a driver that
                    // fails on it anyway.
                    EngineLog.Engine($"vulkan: the pipeline cache was not made from its file ({e.Result}); starting empty");
                    return Device.CreatePipelineCache(new VkPipelineCacheCreateInfo(), null);
                }
            }
        }

        /// Writes the pipeline cache for the next launch: to a file beside it, then moved over
        /// it, so a launch that ends while writing leaves the last file whole.
        public void SavePipelineCache()
        {
            if (pipelineCachePath == null || PipelineCache.IsNull()) return;
            try
            {
                nuint size = Device.GetPipelineCacheData_Count(PipelineCache);
                var data = new byte[(int)size];
                nuint written = size;
                fixed (byte* p = data)
                {
                    // VK_INCOMPLETE (the cache grew since its size was asked) is a success too:
                    // what was written is valid cache data (the specification).
                    var r = Device.PInvoke.vkGetPipelineCacheData.Invoke(Device.Handle, PipelineCache, &written, p);
                    if (r is not (VkResult.Success or VkResult.Incomplete))
                    {
                        EngineLog.Engine($"vulkan: pipeline cache not saved (vkGetPipelineCacheData: {r})");
                        return;
                    }
                }
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(pipelineCachePath)!);
                string temporary = pipelineCachePath + ".new";
                System.IO.File.WriteAllBytes(temporary, VkPipelineCacheFile.Wrap(data.AsSpan(0, (int)written)));
                System.IO.File.Move(temporary, pipelineCachePath, overwrite: true);
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or VkResultError)
            {
                EngineLog.Engine($"vulkan: pipeline cache not saved ({e.Message})");
            }
        }

        bool disposed;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (Device != null)
            {
                try { Device.WaitIdle(); } catch (VkResultError) { }
                if (!PipelineCache.IsNull()) Device.DestroyPipelineCache(PipelineCache, null);
                if (Allocator != 0) Vma.vmaDestroyAllocator(Allocator);
                Device.Dispose();
            }
            if (Instance != null)
            {
                if (!messenger.IsNull()) Instance.DestroyDebugUtilsMessengerEXT(messenger, null);
                Instance.Dispose();
            }
            Device = null;
            Instance = null;
        }
    }
}
