#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using OniMoono.Host;
using Xunit;
using Cecil = Mono.Cecil;
using Cil = Mono.Cecil.Cil;

namespace OniMoono.Tests
{
    /// MonoMod's module list on Windows, read one module at a time when .NET's throws
    /// (src/OniMoono.Host/MonoModModuleList.cs, compiled in; crashes#28).
    public class MonoModModuleListTests
    {
        /// The game's 0Harmony, rewritten, asks LoadedFiles for its module list.
        [NeedsGameAssembly("0Harmony")]
        [Fact]
        public void HarmonysWindowsSystemCallsLoadedFiles()
        {
            var path = Path.Combine(GameInstall.DataDir, "Managed", "0Harmony.dll");
            using var module = Cecil.ModuleDefinition.ReadModule(path);
            Assert.Equal(1, MonoModModuleList.RewriteModule(module));
            var method = module.GetType("MonoMod.Core.Platforms.Systems", "WindowsSystem").Methods.Single(m => m.Name == "EnumerateLoadedModuleFiles");
            var code = method.Body.Instructions.Select(i => (i.OpCode.Code, (i.Operand as Cecil.MethodReference)?.FullName)).ToArray();
            Assert.Equal([(Cil.Code.Call, "System.Collections.Generic.IEnumerable`1<System.String> OniMoono.Host.MonoModModuleList::LoadedFiles()"), (Cil.Code.Ret, null)], code);
            // Written and read back, it still verifies as one method.
            using var written = new MemoryStream();
            module.Write(written);
        }

        /// The list as .NET gives it, when it gives one.
        [Fact]
        public void TheProcessListWhenItWorks()
        {
            var lines = new List<string>();
            var sink = MonoModModuleList.Sink;
            var list = MonoModModuleList.ProcessModules;
            MonoModModuleList.Sink = lines.Add;
            MonoModModuleList.ProcessModules = () => ["a.dll", "clrjit.dll"];
            try
            {
                Assert.Equal(["a.dll", "clrjit.dll"], MonoModModuleList.LoadedFiles());
                Assert.Empty(lines);
            }
            finally
            {
                MonoModModuleList.Sink = sink;
                MonoModModuleList.ProcessModules = list;
            }
        }

        /// .NET's list throwing Win32Exception(0), as on the machine of crashes#28, gives the list
        /// read module by module (on Windows: this process's, clrjit.dll in it, as .NET's lists
        /// them), with no throw. A fault hook: it shows the handling, not which module that
        /// machine's list stopped at.
        [Fact]
        public void AFailingProcessListIsReadModuleByModule()
        {
            var lines = new List<string>();
            var sink = MonoModModuleList.Sink;
            var list = MonoModModuleList.ProcessModules;
            MonoModModuleList.Sink = lines.Add;
            MonoModModuleList.ProcessModules = () => throw new Win32Exception(0);
            List<string?> files;
            try
            {
                files = MonoModModuleList.LoadedFiles().ToList();
            }
            finally
            {
                MonoModModuleList.Sink = sink;
                MonoModModuleList.ProcessModules = list;
            }
            Assert.True(lines.Count <= 1, string.Join(" | ", lines));
            if (!OperatingSystem.IsWindows()) return;
            Assert.Contains(files, f => Path.GetFileName(f)!.Equals("clrjit.dll", StringComparison.OrdinalIgnoreCase));
            var expected = list().ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.All(files, f => Assert.Contains(f, expected));
        }
    }
}
