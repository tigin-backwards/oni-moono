using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using HarmonyLib;
using OniMoono.Host;
using Xunit;

namespace OniMoono.Tests
{
    /// A method's code is given room for MonoMod's jump, so the jump never reaches the unwind info
    /// the runtime keeps right after the code (src/OniMoono.Host/DetourRoom.cs, compiled in;
    /// oni-moono-crashes#33).
    public unsafe class DetourRoomTests
    {
        static int prefixes;
        static void Prefix() => prefixes++;

        /// `static void Empty() { }` and `int Get() => field`, optimized at once (AggressiveOptimization):
        /// a 1-byte `ret` and a 4-byte load and `ret`, emitted (this test assembly is a debug build).
        static Type EmitShapes()
        {
            var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("OniMoono.Tests.DetourRoom"), AssemblyBuilderAccess.Run)
                .DefineDynamicModule("DetourRoom");
            var type = module.DefineType("Shapes", TypeAttributes.Public);
            var field = type.DefineField("value", typeof(int), FieldAttributes.Public);
            var empty = type.DefineMethod("Empty", MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes);
            empty.SetImplementationFlags(MethodImplAttributes.AggressiveOptimization | MethodImplAttributes.NoInlining);
            empty.GetILGenerator().Emit(OpCodes.Ret);
            var get = type.DefineMethod("Get", MethodAttributes.Public | MethodAttributes.HideBySig, typeof(int), Type.EmptyTypes);
            get.SetImplementationFlags(MethodImplAttributes.AggressiveOptimization | MethodImplAttributes.NoInlining);
            var il = get.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ret);
            type.DefineDefaultConstructor(MethodAttributes.Public);
            return type.CreateType();
        }

        /// Patched before their first compile, an empty method and a getter, whose code is shorter
        /// than any jump MonoMod writes, keep their unwind info whole: it starts past the longest
        /// jump, and its version is still 1 (before, the jump's last byte made it 0xFF or 0x00, and
        /// a GC suspension on the jump then overflowed the stack in Windows' unwinder).
        [NeedsGameAssembly("0Harmony")]
        [Fact]
        public void PatchedShortMethodsKeepTheirUnwindInfo()
        {
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux())) return;
            var lines = new List<string>();
            DetourRoom.Sink = l => { lock (lines) lines.Add(l); };
            DetourRoom.Install();
            Assert.True(DetourRoom.Available, "off: " + string.Join(" | ", lines));
            var shapes = EmitShapes();
            var harmony = new Harmony("OniMoono.Tests.DetourRoom");
            try
            {
                int before = DetourRoom.Padded;
                foreach (var name in new[] { "Empty", "Get" })
                {
                    var method = shapes.GetMethod(name)!;
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(DetourRoomTests), nameof(Prefix)));
                    Assert.True(DetourRoom.Layout(method) is not null, "the code header does not read as CoreCLR 10's");
                    var (_, size, unwindAt, version) = DetourRoom.Layout(method)!.Value;
                    Assert.True(size < DetourRoom.Least, $"{name}: {size} bytes of code, not a short method");
                    Assert.True(unwindAt >= DetourRoom.Least, $"{name}: its unwind info is {unwindAt} bytes past the start of its {size}-byte code, within a {DetourRoom.Least}-byte jump (its first byte now 0x{version:X2})");
                    Assert.Equal(1, version & 7);
                }
                Assert.True(DetourRoom.Padded > before);
                int p0 = prefixes;
                shapes.GetMethod("Empty")!.Invoke(null, null);
                shapes.GetMethod("Get")!.Invoke(Activator.CreateInstance(shapes), null);
                Assert.Equal(p0 + 2, prefixes);
                Assert.StartsWith("the patched 1-byte method's unwind info starts", DetourRoom.SelfCheck());
            }
            finally
            {
                harmony.UnpatchAll(harmony.Id);
            }
        }

        /// The stub's machine code: Windows passes AllocMemArgs* in rdx, Linux in rsi.
        [Fact]
        public void StubReadsTheArgumentsOfEachConvention()
        {
            IntPtr next = new(0x1122334455667788), counter = new(0x0102030405060708);
            var windows = DetourRoom.Stub(true, next, counter);
            var linux = DetourRoom.Stub(false, next, counter);
            Assert.Equal(new byte[] { 0x8B, 0x02 }, windows[..2]);
            Assert.Equal(new byte[] { 0x8B, 0x06 }, linux[..2]);
            Assert.Equal(new byte[] { 0x83, 0x7A, 0x04, 0x00 }, windows[7..11]);
            Assert.Equal(new byte[] { 0x83, 0x7E, 0x04, 0x00 }, linux[7..11]);
            // Both branches land on the jump to MonoMod's allocMem, the last 12 bytes.
            Assert.Equal(windows.Length - 12, 7 + windows[6]);
            Assert.Equal(windows.Length - 12, 13 + windows[12]);
            Assert.Equal(new byte[] { 0x48, 0xB8, 0x88, 0x77, 0x66, 0x55, 0x44, 0x33, 0x22, 0x11, 0xFF, 0xE0 }, windows[^12..]);
        }
    }
}
