using System;
using System.Runtime.InteropServices;
using System.Text;
using static OniMoono.Desktop.Vulkan.Shaderc;

namespace OniMoono.Desktop.Vulkan
{
    /// Compiles a program's two GLCore stages to SPIR-V for Vulkan 1.1 (shaderc, at run time, as
    /// the GL driver compiles the same text): preprocessed, rewritten by VkGlsl, compiled. Used
    /// only for shaders without a usable Vulkan program of U60's (VkPrograms).
    internal sealed unsafe class VkShaderCompiler : IDisposable
    {
        readonly nint compiler = shaderc_compiler_initialize();

        public sealed class Compiled
        {
            public VkGlsl.Result Program;
            public byte[] Vertex, Fragment;
        }

        /// Compile options, released with the `using` they are made in.
        readonly struct Options() : IDisposable
        {
            readonly nint options = New();

            static nint New()
            {
                var o = shaderc_compile_options_initialize();
                shaderc_compile_options_set_source_language(o, SourceLanguageGlsl);
                shaderc_compile_options_set_target_env(o, TargetEnvVulkan, EnvVersionVulkan11);
                shaderc_compile_options_set_target_spirv(o, SpirvVersion13);
                // The driver optimizes, as GL drivers do with the GLSL; spirv-opt would only cost time.
                shaderc_compile_options_set_optimization_level(o, OptimizationLevelZero);
                shaderc_compile_options_set_suppress_warnings(o);
                return o;
            }

            public static implicit operator nint(Options o) => o.options;
            public void Dispose() => shaderc_compile_options_release(options);
        }

        /// Throws NotSupportedException (VkGlsl) or ShaderException with the compiler's message.
        public Compiled Compile(string vertexSource, string fragmentSource, string name)
        {
            using var options = new Options();
            string vertex = Preprocess(VkGlsl.BeforePreprocessing(vertexSource), Kind.VertexShader, name, options);
            string fragment = Preprocess(VkGlsl.BeforePreprocessing(fragmentSource), Kind.FragmentShader, name, options);
            var program = VkGlsl.Translate(vertex, fragment);
            return new Compiled
            {
                Program = program,
                Vertex = Spirv(program.Vertex, Kind.VertexShader, name, options),
                Fragment = Spirv(program.Fragment, Kind.FragmentShader, name, options),
            };
        }

        public byte[] CompileStage(string source, Kind kind, string name)
        {
            using var options = new Options();
            return Spirv(source, kind, name, options);
        }

        string Preprocess(string source, Kind kind, string name, nint options)
        {
            using var result = Run(source, kind, name, options, preprocess: true);
            return Encoding.UTF8.GetString(result.Bytes);
        }

        byte[] Spirv(string source, Kind kind, string name, nint options)
        {
            using var result = Run(source, kind, name, options, preprocess: false);
            return result.Bytes.ToArray();
        }

        /// A successful compilation's result, released with the `using` it is made in.
        readonly struct Result(nint result) : IDisposable
        {
            public ReadOnlySpan<byte> Bytes => new(shaderc_result_get_bytes(result), checked((int)shaderc_result_get_length(result)));
            public void Dispose() => shaderc_result_release(result);
        }

        Result Run(string source, Kind kind, string name, nint options, bool preprocess)
        {
            var bytes = Encoding.UTF8.GetBytes(source);
            nint result;
            fixed (byte* text = bytes)
            fixed (byte* file = Encoding.UTF8.GetBytes((kind == Kind.VertexShader ? name + ".vert" : name + ".frag") + "\0"))
            fixed (byte* main = "main\0"u8)
                result = preprocess
                    ? shaderc_compile_into_preprocessed_text(compiler, text, (nuint)bytes.Length, kind, file, main, options)
                    : shaderc_compile_into_spv(compiler, text, (nuint)bytes.Length, kind, file, main, options);
            if (shaderc_result_get_compilation_status(result) == CompilationStatusSuccess) return new Result(result);
            var message = Marshal.PtrToStringUTF8((nint)shaderc_result_get_error_message(result));
            shaderc_result_release(result);
            throw new InvalidOperationException(message);
        }

        public void Dispose() => shaderc_compiler_release(compiler);
    }
}
