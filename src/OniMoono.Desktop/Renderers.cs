using System;
using System.IO;
using OniMoono.Desktop.Gl;
using D3d = OniMoono.Desktop.D3d11;
using OniMoono.Desktop.Vulkan;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;

namespace OniMoono.Desktop
{
    /// No renderer could start: each one tried, with why, in the order tried (Renderers.Open).
    internal sealed class GraphicsUnavailableException(System.Collections.Generic.IReadOnlyList<string> reasons, Exception inner)
        : Exception("No renderer could start: " + string.Join("; ", reasons), inner)
    {
        public System.Collections.Generic.IReadOnlyList<string> Reasons { get; } = reasons;
    }

    /// The renderer choice (the Moono Tweaks screen's "Renderer" row, settings.json's
    /// "renderer", `--renderer`): auto is Vulkan, else OpenGL; on Windows Direct3D 11 comes
    /// after Vulkan, or first on an integrated GPU (Attempts). ARCHITECTURE §3.5. `d3d11`
    /// (Windows; `--renderer d3d11`, Unity's -force-d3d11, or the Tweaks row's opt-in) is the
    /// Direct3D 11 device (docs/research/d3d11-plan.md); when it cannot start, the choice goes
    /// on as auto.
    internal static class Renderers
    {
        public const string Auto = "auto", Vulkan = "vulkan", OpenGl = "opengl", D3d11 = "d3d11", Metal = "metal";
        public static readonly string[] Choices = [Auto, Vulkan, OpenGl, D3d11, Metal];
        public static bool IsChoice(string value) => Array.IndexOf(Choices, value) >= 0;

        /// What settings.json may hold: every choice. d3d11 there off Windows goes on as auto, as
        /// `--renderer d3d11` does.
        public static readonly string[] SettingsChoices = [Auto, Vulkan, D3d11, OpenGl];
        public static bool IsSettingsChoice(string value) => Array.IndexOf(SettingsChoices, value) >= 0;

        /// The Tweaks screen's Renderer row, in its order: Direct3D 11 is an opt-in on Windows
        /// only (the user's decision, 2026-11-25: "Direct 11 should be an optional thing to opt
        /// in if u want as a tweak"; Unity documents it for Windows alone), so elsewhere the row
        /// does not offer it.
        public static string[] TweakChoices(bool windows) => windows ? [Auto, Vulkan, D3d11, OpenGl] : [Auto, Vulkan, OpenGl];

        /// One device to try: the renderer, and whether it is tried as `auto` (its start-up guard
        /// honored, software devices and Vulkan's deny list refused).
        internal readonly record struct Attempt(string Renderer, bool Auto);

        /// The devices a choice tries, in order, until one starts. `d3d11` tries Direct3D 11,
        /// then goes on as auto without it; `auto` on Windows tries Direct3D 11, Vulkan, then
        /// OpenGL on an integrated GPU, and Vulkan, Direct3D 11, then OpenGL otherwise (the D3D11
        /// plan's M6: the default/fallback rule made Direct3D 11 the fallback, and the user
        /// decided on 2026-11-25 that integrated GPUs default to it); `auto` elsewhere and
        /// `vulkan` try Vulkan, then OpenGL; `opengl` OpenGL alone. OpenGL, the last, always opens.
        internal static Attempt[] Attempts(string choice, bool windows, bool integrated)
        {
            var list = new System.Collections.Generic.List<Attempt>();
            if (choice == D3d11)
            {
                list.Add(new Attempt(D3d11, false));
                choice = Auto;
            }
            if (choice != OpenGl)
            {
                bool direct3d = windows && choice == Auto && list.Count == 0;
                if (direct3d && integrated) list.Add(new Attempt(D3d11, true));
                list.Add(new Attempt(Vulkan, choice == Auto));
                if (direct3d && !integrated) list.Add(new Attempt(D3d11, true));
            }
            list.Add(new Attempt(OpenGl, false));
            return list.ToArray();
        }

        /// Opens the window and its device for a choice, logging which renderer it is and why.
        /// The choice's devices are tried in order (Attempts). Vulkan: the instance and a GPU that
        /// meets the requirements before a window exists, then the window's surface and swapchain;
        /// Direct3D 11 the same way (its adapter by the GPU choice rule and its device, then the
        /// window and swap chain); any failure releases what was made and the next is tried, with
        /// the reason in the log. As auto, Vulkan also refuses software devices (lavapipe), the
        /// drivers on the deny list (VkDenyList) and a GPU, driver and build whose start never got
        /// its first frames on screen (VkStartGuard); Direct3D 11 refuses a software adapter and
        /// honors its own start-up guard. `source` says where the choice came from.
        ///
        /// Integrated: auto on Windows starts with Vulkan, whose GPU choice (VkContext.Choose: a
        /// discrete GPU first, or the `--gpu` preference) is the GPU the game would draw on.
        /// When that is VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU ("the device is typically one
        /// embedded in or tightly coupled with the host", the Vulkan specification's
        /// VkPhysicalDeviceType) Vulkan stops before its deny list, guard and device
        /// (VkGpuIdentity.Integrated), and the order becomes Direct3D 11, Vulkan, OpenGL. A hybrid
        /// laptop or a desktop with a discrete card is not integrated: Vulkan picks the discrete
        /// GPU, when its Vulkan driver is there and meets the requirements (else that GPU is not
        /// one Vulkan can draw on, and the integrated one is). Nothing more is made to tell (the
        /// instance is Vulkan's own first step). Direct3D 11 then takes its own adapter by its GPU
        /// choice rule (M5: EnumAdapters1(0), or the `--gpu` preference), logged on its own line.
        public static (GlfwPlatform Platform, RenderDevice Device) Open(WindowSettings settings, string choice, string source, string gpu, string cacheDirectory)
        {
            var reasons = new System.Collections.Generic.List<string>();
            // macOS draws with Metal (docs/PLAN.md M10): `auto` there and `--renderer metal`. When
            // it cannot start, the others are tried as auto (none of them is on a Mac).
            if (choice == Metal || (choice == Auto && OperatingSystem.IsMacOS()))
            {
                var (metalPlatform, metalDevice, metalFailure) = TryMetal(settings);
                if (metalDevice != null)
                {
                    EngineLog.Engine($"renderer: Metal ({choice}, {source})");
                    return (metalPlatform, metalDevice);
                }
                EngineLog.Engine($"renderer: Metal unavailable ({metalFailure}); trying the others as auto");
                reasons.Add($"Metal unavailable: {metalFailure}");
                choice = Auto;
            }
            if (choice == OpenGl) reasons.Add($"OpenGL chosen ({source})");
            bool windows = OperatingSystem.IsWindows(), integrated = false, vulkanTried = false;
            string order = null;
            if (choice == Auto && windows)
            {
                var (platform, device, failure, gpuName) = TryVulkan(settings, gpu, auto: true, cacheDirectory, yieldIfIntegrated: true);
                if (device != null)
                {
                    EngineLog.Engine($"renderer: Vulkan (auto, {source}); {gpuName ?? "the GPU"} is not integrated, so Vulkan first");
                    return (platform, device);
                }
                if (gpuName != null)
                {
                    integrated = true;
                    order = $"{failure}, so Direct3D 11 first";
                }
                else
                {
                    vulkanTried = true;
                    reasons.Add($"Vulkan unavailable: {failure}");
                }
            }
            foreach (var attempt in Attempts(choice, windows, integrated))
            {
                if (attempt.Renderer == OpenGl) break;
                bool d3d = attempt.Renderer == D3d11;
                if (!d3d && attempt.Auto && vulkanTried) continue;
                GlfwPlatform platform;
                RenderDevice device;
                string failure;
                if (d3d) (platform, device, failure) = TryD3d11(settings, gpu, attempt.Auto, cacheDirectory);
                else (platform, device, failure, _) = TryVulkan(settings, gpu, attempt.Auto, cacheDirectory);
                string name = d3d ? "Direct3D 11" : "Vulkan";
                if (device != null)
                {
                    // Why auto took this order, and the devices tried before it.
                    EngineLog.Engine($"renderer: {name} ({(attempt.Auto ? Auto : attempt.Renderer)}, {source}){(order != null ? "; " + order : "")}{(reasons.Count > 0 ? "; " + string.Join("; ", reasons) : "")}");
                    return (platform, device);
                }
                // `--renderer d3d11` that cannot start goes on as auto (M2).
                if (d3d && !attempt.Auto) EngineLog.Engine($"renderer: Direct3D 11 unavailable ({failure}); trying the others as auto");
                reasons.Add($"{name} unavailable: {failure}");
            }
            EngineLog.Engine($"renderer: OpenGL ({(order != null ? order + "; " : "")}{string.Join("; ", reasons)})");
            // OpenGL is the last: when it cannot start either, no renderer can, and the player is
            // told why (Player) instead of the process ending on an unhandled exception
            // (oni-moono-crashes#25: GLX refused every context of an NVIDIA driver whose Vulkan
            // driver found no GPU).
            // In the sandbox, the launcher presents only Vulkan's and Direct3D 11's pictures:
            // OpenGL draws to the game's own window (docs/SANDBOX.md).
            if (Gl.RemotePresent.On) Gl.RemotePresent.GiveUp("OpenGL draws to the game's own window");
            GlfwPlatform glPlatform = null;
            try
            {
                glPlatform = new GlfwPlatform(settings with { Api = RenderApi.OpenGl });
                return (glPlatform, new GlDevice(glPlatform));
            }
            catch (Exception e)
            {
                glPlatform?.Dispose();
                reasons.Add($"OpenGL unavailable: {e.GetType().Name}: {e.Message}");
                throw new GraphicsUnavailableException(reasons, e);
            }
        }

        /// The fourth value: with `yieldIfIntegrated`, the GPU's name when it is integrated (then
        /// nothing was made and the failure says why), else its name when it started; null when
        /// Vulkan stopped for another reason.
        static (GlfwPlatform, RenderDevice, string, string) TryVulkan(WindowSettings settings, string gpu, bool auto, string cacheDirectory, bool yieldIfIntegrated = false)
        {
            VkContext context;
            VkStartGuard guard = null;
            string build = BuildId();
            string integrated = null;
            // The instance's guard (#139): from before the loader is touched until the GPUs are
            // listed, the stage where the loader runs the implicit layers and every driver.
            VkStartGuard instance = null;
            if (cacheDirectory != null)
            {
                instance = new VkStartGuard(VkStartGuard.FileIn(cacheDirectory, GuardNames.VulkanInstance), VkStartGuard.InstanceKeyOf(VkContext.LoaderVersion()), GuardNames.VulkanInstance);
                if (instance.Enter(honour: auto) is { } refusedInstance) return (null, null, refusedInstance, null);
                if (VkFault.Has("crash-in-instance"))
                {
                    EngineLog.Engine("vulkan: ONI_VULKAN_FAIL=crash-in-instance: the process ends as a crash in the instance would");
                    EngineLog.Close();
                    Environment.Exit(70);
                }
            }
            // Before the device is made: an integrated GPU given way (Open), the deny list (auto
            // only), then the start-up guard.
            string Admit(VkGpuIdentity id)
            {
                instance?.Clear();
                if (yieldIfIntegrated && id.Integrated)
                {
                    integrated = id.DeviceName;
                    return $"{id.DeviceName} is integrated (VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU)";
                }
                if (auto && VkDenyList.Reason(id) is { } denied)
                    return $"{denied} is on the deny list (--renderer vulkan tries it)";
                if (cacheDirectory == null) return null;
                guard = new VkStartGuard(VkStartGuard.FileIn(cacheDirectory), VkStartGuard.KeyOf(id, build));
                var refused = guard.Enter(honour: auto);
                if (refused != null) guard = null;
                return refused;
            }
            try
            {
                context = new VkContext(gpu, allowSoftware: !auto, cacheDirectory, Admit);
            }
            catch (VulkanUnavailableException e)
            {
                instance?.Abandon();
                guard?.Abandon();
                return (null, null, e.Message, integrated);
            }
            catch (Exception e) when (e is DllNotFoundException or TypeInitializationException or EntryPointNotFoundException or BadImageFormatException)
            {
                instance?.Abandon();
                guard?.Abandon();
                return (null, null, $"{e.GetType().Name}: {e.Message}", null);
            }
            instance?.Clear();
            GlfwPlatform platform = null;
            try
            {
                platform = new GlfwPlatform(settings with { Api = RenderApi.Vulkan });
                return (platform, new VkDevice(platform, context, cacheDirectory, guard), null, context.DeviceName);
            }
            catch (Exception e)
            {
                // VkDevice released what it made; the window and the context go too. A start that
                // fell back cleanly is no crash.
                platform?.Dispose();
                context.Dispose();
                guard?.Abandon();
                return (null, null, e is VulkanUnavailableException ? e.Message : $"{e.GetType().Name}: {e.Message}", null);
            }
        }

        /// Direct3D 11 as TryVulkan: the adapter chosen, then (before its device is made) the
        /// start-up guard (`d3d11-start-guard.txt`, honored under `auto` only; `--renderer d3d11`
        /// always tries and its clean start clears the key); a software adapter only when not
        /// `auto`. Any failure releases what was made, the guard's line going with it. No driver
        /// is on a deny list: Vulkan's two entries are Vulkan drivers' (VkDenyList), and no
        /// Direct3D 11 driver is known to need one (d3d11-plan.md, "M5").
        static (GlfwPlatform, RenderDevice, string) TryD3d11(WindowSettings settings, string gpu, bool auto, string cacheDirectory)
        {
            foreach (var unknown in D3d.D3d11Fault.Unknown())
                EngineLog.Engine($"d3d11: {D3d.D3d11Fault.Variable}: no fault '{unknown}' in this build");
            D3d.D3d11Context context;
            VkStartGuard guard = null;
            string build = BuildId(D3d.D3d11Fault.Text("guard-build") ?? ""); // never ONI_VULKAN_FAIL's
            string Admit(D3d.D3d11GpuIdentity id)
            {
                if (cacheDirectory == null) return null;
                guard = new VkStartGuard(VkStartGuard.FileIn(cacheDirectory, GuardNames.D3d11), D3d11GuardKey(id, build), GuardNames.D3d11);
                var refused = guard.Enter(honour: auto);
                if (refused != null) guard = null;
                return refused;
            }
            try
            {
                context = new D3d.D3d11Context(gpu, allowSoftware: !auto, Admit);
            }
            // Any failure of the context (an HRESULT, a missing export, anything else its calls
            // throw) is a device that did not start: the next renderer is tried, and the guard's
            // line, if Admit wrote one, goes (as VkContext wraps every failure of its own).
            catch (Exception e)
            {
                guard?.Abandon();
                return (null, null, e is D3d.D3d11UnavailableException ? e.Message : $"{e.GetType().Name}: {e.Message}");
            }
            GlfwPlatform platform = null;
            try
            {
                platform = new GlfwPlatform(settings with { Api = RenderApi.Direct3D11 });
                return (platform, new D3d.D3d11Device(platform, context, guard), null);
            }
            catch (Exception e)
            {
                platform?.Dispose();
                context.Dispose();
                guard?.Abandon();
                return (null, null, e is D3d.D3d11UnavailableException ? e.Message : $"{e.GetType().Name}: {e.Message}");
            }
        }

        /// Metal (macOS): the window without a client API, then the device, its layer on the
        /// window's view. Any failure releases what was made.
        static (GlfwPlatform, RenderDevice, string) TryMetal(WindowSettings settings)
        {
            if (!OperatingSystem.IsMacOS()) return (null, null, "Metal is macOS's");
            GlfwPlatform platform = null;
            try
            {
                platform = new GlfwPlatform(settings with { Api = RenderApi.Metal });
                return (platform, new OniMoono.Desktop.Metal.MetalDevice(platform), null);
            }
            catch (Exception e)
            {
                platform?.Dispose();
                return (null, null, $"{e.GetType().Name}: {e.Message}");
            }
        }

        /// The Direct3D 11 start-up guard's key: the adapter's vendor and device ids, its driver's
        /// version and Moono's build, as VkStartGuard.KeyOf for Vulkan.
        internal static string D3d11GuardKey(D3d.D3d11GpuIdentity id, string build)
            => $"gpu {id.VendorId:x4}:{id.DeviceId:x4} driver {id.Driver} build {build}";

        /// Moono's build, as the start-up guard keys it: the host's informational version (its
        /// commit), or a `guard-build:X` fault (tests): `fault` when given (ONI_D3D11_FAIL's; empty
        /// for none), else ONI_VULKAN_FAIL's.
        static string BuildId(string fault = null)
        {
            fault ??= VkFault.Text("guard-build");
            if (!string.IsNullOrEmpty(fault)) return fault;
            var assembly = System.Reflection.Assembly.GetEntryAssembly();
            return assembly == null ? "unknown"
                : System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)?.InformationalVersion ?? "unknown";
        }
    }
}
