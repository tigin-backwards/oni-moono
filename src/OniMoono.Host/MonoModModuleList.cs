#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using OniMoono.Engine;
using Cecil = Mono.Cecil;
using Cil = Mono.Cecil.Cil;

namespace OniMoono.Host
{
    /// ARCHITECTURE D71. On Windows, Harmony's MonoMod finds clrjit.dll, for its JIT hook, in
    /// `WindowsSystem.EnumerateLoadedModuleFiles`: the file names of `Process.GetCurrentProcess().Modules`.
    /// .NET builds that list module by module (NtProcessManager.GetModules) and throws
    /// `Win32Exception(GetLastWin32Error())` when GetModuleInformation, GetModuleBaseName or
    /// GetModuleFileNameEx gives nothing for one module, unless the error is ERROR_INVALID_HANDLE or
    /// ERROR_PARTIAL_COPY (a module unloaded meanwhile). A module those calls read no name for
    /// without an error throws Win32Exception(0), "The operation completed successfully"
    /// (crashes#28): MonoMod keeps no JIT object after the throw, so every patch fails, and the
    /// host's first one ended the game. Mono's MonoMod path never lists modules.
    ///
    /// The game's 0Harmony (and a mod's copy of MonoMod) is rewritten as it loads, in
    /// MonoConversions' pass: the method calls `LoadedFiles`, which gives the same list, and when
    /// that list throws Win32Exception, one read in this process module by module
    /// (K32EnumProcessModules, GetModuleFileNameW) that leaves out the modules with no file name.
    [RunsRarely("when MonoMod looks up a native library")]
    public static class MonoModModuleList
    {
        const string Namespace = "MonoMod.Core.Platforms.Systems", Name = "WindowsSystem", Method = "EnumerateLoadedModuleFiles";

        /// Where the line goes (EngineLog.Engine; tests replace it).
        internal static Action<string> Sink = EngineLog.Engine;

        /// The file names of the process's modules as MonoMod reads them (tests make it throw).
        internal static Func<IEnumerable<string?>> ProcessModules = () =>
        {
            using var process = Process.GetCurrentProcess();
            return process.Modules.Cast<ProcessModule>().Select(m => (string?)m.FileName).ToList();
        };

        static int logged;

        /// MonoMod's WindowsSystem.EnumerateLoadedModuleFiles: the file names of the process's
        /// modules; read one by one when .NET's list throws.
        public static IEnumerable<string?> LoadedFiles()
        {
            try
            {
                return ProcessModules();
            }
            catch (Win32Exception e)
            {
                var files = OneByOne(out int unnamed);
                if (Interlocked.Exchange(ref logged, 1) == 0)
                    Sink($"monomod: the process's module list failed (Win32Exception {e.NativeErrorCode}: {e.Message}); read module by module: {files.Count} module(s), {unnamed} with no file name left out");
                return files;
            }
        }

        /// The file names of this process's modules (Windows; none elsewhere), and how many had none.
        internal static unsafe List<string?> OneByOne(out int unnamed)
        {
            var files = new List<string?>();
            unnamed = 0;
            if (!OperatingSystem.IsWindows()) return files;
            nint process = GetCurrentProcess();
            nint[] modules = new nint[256];
            while (true)
            {
                uint needed;
                fixed (nint* p = modules)
                    if (!K32EnumProcessModules(process, p, (uint)(modules.Length * IntPtr.Size), &needed)) return files;
                int count = (int)(needed / (uint)IntPtr.Size);
                if (count <= modules.Length)
                {
                    Array.Resize(ref modules, count);
                    break;
                }
                modules = new nint[count + 16];
            }
            var name = new char[1024];
            foreach (var module in modules)
            {
                uint length;
                while (true)
                {
                    fixed (char* p = name) length = GetModuleFileNameW(module, p, (uint)name.Length);
                    // Truncated: the length is the buffer's (ERROR_INSUFFICIENT_BUFFER).
                    if (length < name.Length || name.Length >= 32768) break;
                    name = new char[name.Length * 2];
                }
                if (length == 0 || length >= name.Length)
                {
                    unnamed++;
                    continue;
                }
                var file = new ReadOnlySpan<char>(name, 0, (int)length);
                // As .NET's ProcessModule.FileName: without the long-path prefix.
                if (file.StartsWith(@"\\?\", StringComparison.Ordinal)) file = file[4..];
                files.Add(file.ToString());
            }
            return files;
        }

        [DllImport("kernel32.dll")]
        static extern nint GetCurrentProcess();
        [DllImport("kernel32.dll")]
        static extern unsafe bool K32EnumProcessModules(nint process, nint* modules, uint size, uint* needed);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern unsafe uint GetModuleFileNameW(nint module, char* name, uint size);

        /// Makes WindowsSystem.EnumerateLoadedModuleFiles call LoadedFiles; returns the methods
        /// changed (MonoMod.Core defines PosixNativeLibraryDrop too, so MonoModHelperDrop.MayDrop
        /// already sends its image to the pass).
        internal static int RewriteModule(Cecil.ModuleDefinition module)
        {
            var system = module.GetType(Namespace, Name);
            var method = system?.Methods.FirstOrDefault(m => m.Name == Method && m.HasBody && !m.HasParameters
                && m.ReturnType.FullName == "System.Collections.Generic.IEnumerable`1<System.String>");
            if (method == null) return 0;
            var body = method.Body;
            body.Instructions.Clear();
            body.ExceptionHandlers.Clear();
            body.Variables.Clear();
            body.InitLocals = false;
            var il = body.GetILProcessor();
            il.Append(il.Create(Cil.OpCodes.Call, module.ImportReference(typeof(MonoModModuleList).GetMethod(nameof(LoadedFiles))!)));
            il.Append(il.Create(Cil.OpCodes.Ret));
            return 1;
        }
    }
}
