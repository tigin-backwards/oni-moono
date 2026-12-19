using System;
using System.Runtime.InteropServices;

namespace OniMoono.Desktop.Vulkan
{
    /// SPIRV-Tools' C API (libspirv.h), from the SPIRV-Tools-shared library the shaderc package
    /// ships beside shaderc_shared: disassembly, assembly and validation of a module, for the edit
    /// of a shipped program (HumanAtlasSpirv). Loaded on first use; Available is false when the
    /// library or one of its functions is missing.
    internal static unsafe class SpirvTools
    {
        // spv_target_env.
        public const int EnvVulkan10 = 1, EnvVulkan11 = 18;

        // spv_binary_to_text_options_t: SPV_BINARY_TO_TEXT_OPTION_NO_HEADER, _FRIENDLY_NAMES.
        const uint NoHeader = 1u << 5, FriendlyNames = 1u << 6;

        // spv_text_to_binary_options_t: SPV_TEXT_TO_BINARY_OPTION_PRESERVE_NUMERIC_IDS.
        const uint PreserveNumericIds = 1u << 1;

        [StructLayout(LayoutKind.Sequential), D3d11.NotNative(Why)]
        struct Diagnostic
        {
            public nuint Line, Column, Index;
            public byte* Error;
            public byte IsTextSource;
        }

        [StructLayout(LayoutKind.Sequential), D3d11.NotNative(Why)]
        struct Text
        {
            public byte* Str;
            public nuint Length;
        }

        [StructLayout(LayoutKind.Sequential), D3d11.NotNative(Why)]
        struct Binary
        {
            public uint* Code;
            public nuint WordCount;
        }

        const string Why = "SPIRV-Tools' C API (libspirv.h), not in the Windows SDK";

        sealed class Api
        {
            [D3d11.NotNative(Why)]
            public delegate* unmanaged[Cdecl]<int, nint> ContextCreate;
            [D3d11.NotNative(Why)]
            public delegate* unmanaged[Cdecl]<nint, uint*, nuint, uint, Text**, Diagnostic**, int> BinaryToText;
            [D3d11.NotNative(Why)]
            public delegate* unmanaged[Cdecl]<nint, byte*, nuint, uint, Binary**, Diagnostic**, int> TextToBinary;
            [D3d11.NotNative(Why)]
            public delegate* unmanaged[Cdecl]<nint, uint*, nuint, Diagnostic**, int> Validate;
            [D3d11.NotNative(Why)]
            public delegate* unmanaged[Cdecl]<Text*, void> TextDestroy;
            [D3d11.NotNative(Why)]
            public delegate* unmanaged[Cdecl]<Binary*, void> BinaryDestroy;
            [D3d11.NotNative(Why)]
            public delegate* unmanaged[Cdecl]<Diagnostic*, void> DiagnosticDestroy;
            public readonly System.Collections.Generic.Dictionary<int, nint> Contexts = new();
        }

        static readonly Lazy<Api> api = new(Load);

        /// The library and its functions were found.
        public static bool Available => api.Value != null;

        static Api Load()
        {
            string name = OperatingSystem.IsWindows() ? "SPIRV-Tools-shared.dll" : OperatingSystem.IsMacOS() ? "libSPIRV-Tools-shared.dylib" : "libSPIRV-Tools-shared.so";
            string rid = (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux") + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            nint library = 0;
            foreach (var path in new[] { System.IO.Path.Combine(AppContext.BaseDirectory, name), System.IO.Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", name) })
                if (NativeLibrary.TryLoad(path, out library)) break;
            if (library == 0 && !NativeLibrary.TryLoad(name, typeof(SpirvTools).Assembly, null, out library)) return null;
            nint Export(string export) => NativeLibrary.TryGetExport(library, export, out var f) ? f : 0;
            nint create = Export("spvContextCreate"), toText = Export("spvBinaryToText"), toBinary = Export("spvTextToBinaryWithOptions"), validate = Export("spvValidateBinary"),
                textDestroy = Export("spvTextDestroy"), binaryDestroy = Export("spvBinaryDestroy"), diagnosticDestroy = Export("spvDiagnosticDestroy");
            if (create == 0 || toText == 0 || toBinary == 0 || validate == 0 || textDestroy == 0 || binaryDestroy == 0 || diagnosticDestroy == 0) return null;
            return new Api
            {
                ContextCreate = (delegate* unmanaged[Cdecl]<int, nint>)create,
                BinaryToText = (delegate* unmanaged[Cdecl]<nint, uint*, nuint, uint, Text**, Diagnostic**, int>)toText,
                TextToBinary = (delegate* unmanaged[Cdecl]<nint, byte*, nuint, uint, Binary**, Diagnostic**, int>)toBinary,
                Validate = (delegate* unmanaged[Cdecl]<nint, uint*, nuint, Diagnostic**, int>)validate,
                TextDestroy = (delegate* unmanaged[Cdecl]<Text*, void>)textDestroy,
                BinaryDestroy = (delegate* unmanaged[Cdecl]<Binary*, void>)binaryDestroy,
                DiagnosticDestroy = (delegate* unmanaged[Cdecl]<Diagnostic*, void>)diagnosticDestroy,
            };
        }

        static Api Get() => api.Value ?? throw new NotSupportedException("SPIRV-Tools is not available");

        static nint Context(Api a, int env)
        {
            lock (a.Contexts)
            {
                if (!a.Contexts.TryGetValue(env, out var context)) a.Contexts[env] = context = a.ContextCreate(env);
                return context;
            }
        }

        static string Message(Api a, Diagnostic* diagnostic, int result)
        {
            string message = diagnostic != null && diagnostic->Error != null ? Marshal.PtrToStringUTF8((nint)diagnostic->Error) : $"result {result}";
            if (diagnostic != null) a.DiagnosticDestroy(diagnostic);
            return message;
        }

        /// The module as SPIR-V assembly, with friendly names and no header comment (spirv-dis
        /// --raw-id off, --no-header). Throws InvalidOperationException with SPIRV-Tools' message.
        public static string Disassemble(ReadOnlySpan<byte> spirv, int env)
        {
            var a = Get();
            Text* text = null;
            Diagnostic* diagnostic = null;
            int result;
            fixed (byte* p = spirv) result = a.BinaryToText(Context(a, env), (uint*)p, (nuint)(spirv.Length / 4), NoHeader | FriendlyNames, &text, &diagnostic);
            if (result != 0) throw new InvalidOperationException("spvBinaryToText: " + Message(a, diagnostic, result));
            try
            {
                return Marshal.PtrToStringUTF8((nint)text->Str, checked((int)text->Length));
            }
            finally
            {
                a.TextDestroy(text);
            }
        }

        /// The assembly as a module (spirv-as --preserve-numeric-ids), of the SPIR-V version the
        /// environment gives. Throws InvalidOperationException with SPIRV-Tools' message.
        public static byte[] Assemble(string assembly, int env)
        {
            var a = Get();
            var bytes = System.Text.Encoding.UTF8.GetBytes(assembly);
            Binary* binary = null;
            Diagnostic* diagnostic = null;
            int result;
            fixed (byte* p = bytes) result = a.TextToBinary(Context(a, env), p, (nuint)bytes.Length, PreserveNumericIds, &binary, &diagnostic);
            if (result != 0) throw new InvalidOperationException("spvTextToBinary: " + Message(a, diagnostic, result));
            try
            {
                return new ReadOnlySpan<byte>(binary->Code, checked((int)binary->WordCount * 4)).ToArray();
            }
            finally
            {
                a.BinaryDestroy(binary);
            }
        }

        /// Null when the module is valid for the environment, else the validator's message.
        public static string Validate(ReadOnlySpan<byte> spirv, int env)
        {
            var a = Get();
            Diagnostic* diagnostic = null;
            int result;
            fixed (byte* p = spirv) result = a.Validate(Context(a, env), (uint*)p, (nuint)(spirv.Length / 4), &diagnostic);
            return result == 0 ? null : Message(a, diagnostic, result);
        }
    }
}
