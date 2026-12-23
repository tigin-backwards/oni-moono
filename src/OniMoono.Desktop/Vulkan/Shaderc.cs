using System.Runtime.InteropServices;
using OniMoono.Desktop.D3d11;

namespace OniMoono.Desktop.Vulkan
{
    /// What VkShaderCompiler uses of shaderc's C API (the library file is BRUTAL's build of it, on
    /// Windows ours), under its C names: declared from shaderc/shaderc.h and checked against it by
    /// scripts/c-header-check.sh. A compiler, options and a result are addresses.
    [NotNative("shaderc's functions; shaderc.h is not in the Windows SDK, and scripts/c-header-check.sh checks each against it")]
    internal static unsafe class Shaderc
    {
        const string Lib = "shaderc_shared";

        public enum Kind
        {
            VertexShader = 0,
            FragmentShader = 1,
        }

        public const int SourceLanguageGlsl = 0, TargetEnvVulkan = 0, SpirvVersion13 = 0x10300, OptimizationLevelZero = 0, CompilationStatusSuccess = 0;
        public const uint EnvVersionVulkan11 = 1u << 22 | 1u << 12;

        [DllImport(Lib)] public static extern nint shaderc_compiler_initialize();
        [DllImport(Lib)] public static extern void shaderc_compiler_release(nint compiler);
        [DllImport(Lib)] public static extern nint shaderc_compile_options_initialize();
        [DllImport(Lib)] public static extern void shaderc_compile_options_release(nint options);
        [DllImport(Lib)] public static extern void shaderc_compile_options_set_source_language(nint options, int language);
        [DllImport(Lib)] public static extern void shaderc_compile_options_set_target_env(nint options, int target, uint version);
        [DllImport(Lib)] public static extern void shaderc_compile_options_set_target_spirv(nint options, int version);
        [DllImport(Lib)] public static extern void shaderc_compile_options_set_optimization_level(nint options, int level);
        [DllImport(Lib)] public static extern void shaderc_compile_options_set_suppress_warnings(nint options);

        /// The source by its length; the file's name and the entry point end with a NUL.
        [DllImport(Lib)] public static extern nint shaderc_compile_into_spv(nint compiler, byte* source, nuint length, Kind kind, byte* fileName, byte* entryPoint, nint options);
        [DllImport(Lib)] public static extern nint shaderc_compile_into_preprocessed_text(nint compiler, byte* source, nuint length, Kind kind, byte* fileName, byte* entryPoint, nint options);

        /// The bytes and the message are the result's: gone once it is released.
        [DllImport(Lib)] public static extern void shaderc_result_release(nint result);
        [DllImport(Lib)] public static extern int shaderc_result_get_compilation_status(nint result);
        [DllImport(Lib)] public static extern byte* shaderc_result_get_error_message(nint result);
        [DllImport(Lib)] public static extern nuint shaderc_result_get_length(nint result);
        [DllImport(Lib)] public static extern byte* shaderc_result_get_bytes(nint result);
    }
}
