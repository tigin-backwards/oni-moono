#nullable enable
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using OniMoono.Engine;

namespace OniMoono.Host
{
    /// Room for MonoMod's jump in the code of every method the JIT compiles (oni-moono-crashes#33).
    ///
    /// MonoMod detours a method by writing a jump over the start of its compiled code: 5 bytes
    /// (rel32), 6 (rel32 through a nearby slot) or 14 (absolute). CoreCLR puts the method's unwind
    /// info in the same allocation as its code, right after it at the next 4-byte boundary
    /// (CEEJitInfo::allocMem, jitinterface.cpp: code, read-only data, then the unwind block), so the
    /// jump into an empty method's 1-byte `ret` (or a 4-byte getter's code) writes over the first
    /// byte of its UNWIND_INFO: the version 1 of 0x19 becomes the jump's last byte. Nothing reads it
    /// while the method only jumps away, until a thread is stopped right on the jump: the runtime's
    /// GC suspension then asks whether the thread is in an epilog (IsIPInEpilog), Windows' unwinder
    /// raises STATUS_BAD_FUNCTION_TABLE on the bad version, and its dispatch unwinds the same frame
    /// again until the stack is gone (the crash's dump: a 1-byte method at its jump, the unwind
    /// info's first byte 0xFF where its neighbors read 0x19; the process ended 0xC00000FF after
    /// "Stack overflow").
    ///
    /// The host replaces the allocMem slot of the ICorJitInfo wrapper MonoMod hands the JIT (as
    /// PatchInliners replaces reportInliningDecision) with a stub that asks for at least
    /// MonoModLog.LongestJump bytes of code and goes on to MonoMod's own allocMem. The JIT writes its
    /// code at the start of the larger block and reports its true size; the unwind block follows
    /// the padding, past any jump. The stub is a few instructions of machine code, not a managed
    /// method, so it adds no frame between the JIT and MonoMod's handler: an exception the runtime's
    /// allocMem throws passes as before. x64 only (Windows and Linux; macOS hooks the JIT natively).
    ///
    /// Not covered: code compiled before MonoMod's hook (the host's earliest methods, the BCL's
    /// ReadyToRun code, whose unwind info is elsewhere). Cost: up to 13 bytes of code heap for a
    /// method under 14 bytes, a compare per compile.
    internal static unsafe class DetourRoom
    {
        /// The least code a compile is given room for (the longest jump MonoMod writes).
        internal const uint Least = MonoModLog.LongestJump;

        /// Where lines go (EngineLog.Engine; tests replace it).
        internal static Action<string> Sink = EngineLog.Engine;

        static bool installed;
        static int* padded;

        /// Whether compiles are given the room (the stub is in MonoMod's wrapper).
        internal static bool Available { get; private set; }

        /// Compiles given more room than they asked for.
        internal static int Padded => padded == null ? 0 : *padded;

        public static void Install()
        {
            if (installed) return;
            installed = true;
            string? why = null;
            try
            {
                why = Hook();
            }
            catch (Exception e)
            {
                why = $"{e.GetType().Name}: {e.Message}";
            }
            if (why != null) Sink($"detour room: off ({why}); a patched method's code under {Least} bytes can lose its unwind info to the jump");
        }

        static string? Hook()
        {
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64) return "not x64";
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return "MonoMod hooks the JIT natively here";
            var vtable = WrapperVtable(out var runtime);
            if (vtable == IntPtr.Zero) return $"MonoMod's JIT hook ({runtime.GetType().Name}) has no .NET 10 ICorJitInfo wrapper";
            // MonoMod's slot of allocMem in the wrapper (ICorJitInfo's, 160 in .NET 10).
            if (runtime.GetType().GetProperty("VtableIndexICorJitInfoAllocMem", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(runtime) is not int slot || slot != AllocMemSlot)
                return "MonoMod's allocMem slot is not .NET 10's";
            IntPtr* entry = (IntPtr*)vtable + slot;
            IntPtr next = *entry;
            if (next == IntPtr.Zero) return "MonoMod's allocMem slot is empty";
            padded = (int*)NativeMemory.AllocZeroed(sizeof(int));
            byte[] code = Stub(OperatingSystem.IsWindows(), next, (IntPtr)padded);
            var stub = Executable(code);
            *entry = stub;
            Available = true;
            return null;
        }

        /// The vtable of the ICorJitInfo wrapper MonoMod hands the JIT (installed with MonoMod's
        /// runtime, which this creates if it is not yet), whose slots forward to the JIT's own
        /// ICorJitInfo; zero when MonoMod's hook here is not the .NET 10 managed one (macOS hooks
        /// the JIT natively, with no wrapper). `runtime`: MonoMod's runtime.
        internal static IntPtr WrapperVtable(out object runtime)
        {
            var harmony = typeof(HarmonyLib.Harmony).Assembly;
            var triple = harmony.GetType("MonoMod.Core.Platforms.PlatformTriple", true)!;
            runtime = triple.GetProperty("Runtime")!.GetValue(triple.GetProperty("Current")!.GetValue(null))!;
            // The managed hook's delegate holds the wrapper's vtable.
            var hook = harmony.GetType("MonoMod.Core.Platforms.Runtimes.Core21Runtime", true)!
                .GetField("ourCompileMethod", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(runtime) as Delegate;
            // The slots are .NET 10's (the JIT-EE interface MonoMod's Core100Runtime checks for).
            if (runtime.GetType().Name != "Core100Runtime"
                || hook?.Target?.GetType().GetField("iCorJitInfoWrapperVtbl")?.GetValue(hook.Target) is not IntPtr vtable || vtable == IntPtr.Zero
                || hook.Target.GetType().FullName != "MonoMod.Core.Platforms.Runtimes.Core60Runtime+JitHookDelegateHolder")
                return IntPtr.Zero;
            return vtable;
        }

        /// ICorJitInfo::allocMem's slot in .NET 10 (corinfo.h, as MonoMod's Core100Runtime has it).
        const int AllocMemSlot = 160;

        /// The stub, allocMem(this, AllocMemArgs* args): AllocMemArgs starts with hotCodeSize and
        /// coldCodeSize (uint32 each, unchanged since .NET 6). A hot size under Least with no cold
        /// code becomes Least, counted at `counter`; then a jump to `next` with the arguments as
        /// they came (args in rdx on Windows, rsi on Linux; rax is free in both).
        internal static byte[] Stub(bool windows, IntPtr next, IntPtr counter)
        {
            // ModRM of [rdx] / [rsi], and of [rdx+disp8] / [rsi+disp8].
            byte at = windows ? (byte)0x02 : (byte)0x06, atDisp = windows ? (byte)0x42 : (byte)0x46;
            var code = new System.Collections.Generic.List<byte>
            {
                0x8B, at, //                         mov eax, [args]
                0x83, 0xF8, (byte)Least, //          cmp eax, Least
                0x73, 0x19, //                       jae go
                0x83, (byte)(atDisp + 0x38), 0x04, 0x00, // cmp dword [args+4], 0 (ModRM /7)
                0x75, 0x13, //                       jne go
                0xC7, at, (byte)Least, 0x00, 0x00, 0x00, // mov dword [args], Least
                0x48, 0xB8, //                       mov rax, counter
            };
            code.AddRange(BitConverter.GetBytes((long)counter));
            code.AddRange([0xF0, 0xFF, 0x00]); //   lock inc dword [rax]
            // go:
            code.AddRange([0x48, 0xB8]); //          mov rax, next
            code.AddRange(BitConverter.GetBytes((long)next));
            code.AddRange([0xFF, 0xE0]); //          jmp rax
            return code.ToArray();
        }

        /// `code` in a page of its own, readable and executable, never writable again.
        static IntPtr Executable(byte[] code)
        {
            const int Page = 4096;
            byte* page;
            if (OperatingSystem.IsWindows())
            {
                page = (byte*)VirtualAlloc(null, Page, 0x3000 /* MEM_COMMIT | MEM_RESERVE */, 0x04 /* PAGE_READWRITE */);
                if (page == null) throw new InvalidOperationException($"VirtualAlloc failed ({Marshal.GetLastPInvokeError()})");
                code.CopyTo(new Span<byte>(page, code.Length));
                if (!VirtualProtect(page, Page, 0x20 /* PAGE_EXECUTE_READ */, out _))
                    throw new InvalidOperationException($"VirtualProtect failed ({Marshal.GetLastPInvokeError()})");
                FlushInstructionCache(GetCurrentProcess(), page, Page);
            }
            else
            {
                page = (byte*)mmap(null, Page, 3 /* PROT_READ | PROT_WRITE */, 0x22 /* MAP_PRIVATE | MAP_ANONYMOUS */, -1, 0);
                if (page == (byte*)-1) throw new InvalidOperationException($"mmap failed ({Marshal.GetLastPInvokeError()})");
                code.CopyTo(new Span<byte>(page, code.Length));
                if (mprotect(page, Page, 5 /* PROT_READ | PROT_EXEC */) != 0)
                    throw new InvalidOperationException($"mprotect failed ({Marshal.GetLastPInvokeError()})");
            }
            return (IntPtr)page;
        }

        internal static string Summary() => Available
            ? $"detour room: {Padded:N0} compile(s) given room for a {Least}-byte jump"
            : "detour room: off";

        /// A method's compiled code (where MonoMod writes its jump), its size, and where its
        /// UNWIND_INFO starts (bytes from the code's start) with its first byte, from the runtime's
        /// code header before the code: CoreCLR 10's RealCodeHeader (codeman.h) is four pointers,
        /// nUnwindInfos, then RUNTIME_FUNCTIONs (begin, end, unwind data: offsets from the code
        /// heap's base). Null when the header does not read as one function's.
        internal static (IntPtr Code, int Size, int UnwindAt, byte First)? Layout(MethodBase method)
        {
            var triple = typeof(HarmonyLib.Harmony).Assembly.GetType("MonoMod.Core.Platforms.PlatformTriple", true)!;
            var current = triple.GetProperty("Current")!.GetValue(null)!;
            var code = (IntPtr)triple.GetMethod("GetNativeMethodBody")!.Invoke(current, [method])!;
            byte* header = *(byte**)((byte*)code - IntPtr.Size);
            uint count = *(uint*)(header + 4 * IntPtr.Size);
            uint* function = (uint*)(header + 4 * IntPtr.Size + 4);
            int size = (int)(function[1] - function[0]);
            if (count != 1 || size <= 0 || size > 4096) return null;
            byte* unwind = (byte*)code - function[0] + function[2];
            return (code, size, (int)(unwind - (byte*)code), *unwind);
        }

        static int checkPrefixes;
        static void CheckPrefix() => checkPrefixes++;

        /// `--check-types`: an empty static method compiled optimized (a 1-byte `ret`) and patched
        /// keeps its unwind info past the jump, version 1; on Windows, the unwinder steps over the
        /// jump as GC suspension's epilog check does (crashes#33 overflowed the stack there).
        internal static string SelfCheck()
        {
            Install();
            if (!Available) return "off here: " + Summary();
            var module = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("OniMoono.Host.DetourRoomCheck"),
                System.Reflection.Emit.AssemblyBuilderAccess.Run).DefineDynamicModule("DetourRoomCheck");
            var type = module.DefineType("Shapes", TypeAttributes.Public);
            var empty = type.DefineMethod("Empty", MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes);
            empty.SetImplementationFlags(MethodImplAttributes.AggressiveOptimization | MethodImplAttributes.NoInlining);
            empty.GetILGenerator().Emit(System.Reflection.Emit.OpCodes.Ret);
            var method = type.CreateType().GetMethod("Empty")!;
            var harmony = new HarmonyLib.Harmony("OniMoono.Host.DetourRoomCheck");
            harmony.Patch(method, prefix: new HarmonyLib.HarmonyMethod(typeof(DetourRoom), nameof(CheckPrefix)));
            int before = checkPrefixes;
            method.Invoke(null, null);
            if (checkPrefixes != before + 1) throw new InvalidOperationException("the patched method's prefix did not run");
            if (Layout(method) is not var (code, size, unwindAt, first)) throw new InvalidOperationException("the code header does not read as CoreCLR 10's");
            if (unwindAt < Least) throw new InvalidOperationException($"the unwind info is {unwindAt} bytes past the start of {size} byte(s) of code, within a {Least}-byte jump");
            if ((first & 7) != 1) throw new InvalidOperationException($"the unwind info's first byte is 0x{first:X2}, not version 1");
            string unwound = "";
            if (OperatingSystem.IsWindows())
            {
                // The thread as the GC finds it on the jump: at the method's start, the return
                // address on top of its stack. One unwind step returns to that address.
                uint* entry = RtlLookupFunctionEntry((ulong)code, out ulong imageBase, IntPtr.Zero);
                if (entry == null) throw new InvalidOperationException("the unwinder finds no function at the patched method's code");
                byte* context = stackalloc byte[1232 + 16];
                context = (byte*)(((ulong)context + 15) & ~15UL);
                new Span<byte>(context, 1232).Clear();
                ulong* stack = stackalloc ulong[2];
                stack[0] = 0x1234_5678;
                *(ulong*)(context + 0x98) = (ulong)stack; // Rsp
                *(ulong*)(context + 0xF8) = (ulong)code; // Rip
                RtlVirtualUnwind(0, imageBase, (ulong)code, entry, context, out _, out _, IntPtr.Zero);
                if (*(ulong*)(context + 0xF8) != 0x1234_5678 || *(ulong*)(context + 0x98) != (ulong)(stack + 1))
                    throw new InvalidOperationException("the unwinder did not step over the jump to the caller");
                unwound = ", the unwinder steps over its jump";
            }
            return $"the patched {size}-byte method's unwind info starts {unwindAt} bytes in, version 1{unwound}; {Summary()}";
        }

        [DllImport("kernel32.dll")]
        static extern uint* RtlLookupFunctionEntry(ulong controlPc, out ulong imageBase, IntPtr history);

        [DllImport("kernel32.dll")]
        static extern IntPtr RtlVirtualUnwind(uint handlerType, ulong imageBase, ulong controlPc, uint* functionEntry, byte* context, out IntPtr handlerData, out ulong establisherFrame, IntPtr contextPointers);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern void* VirtualAlloc(void* address, nuint size, uint type, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool VirtualProtect(void* address, nuint size, uint protect, out uint old);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        static extern bool FlushInstructionCache(IntPtr process, void* address, nuint size);

        [DllImport("libc", SetLastError = true)]
        static extern void* mmap(void* address, nuint length, int protection, int flags, int fd, nint offset);

        [DllImport("libc", SetLastError = true)]
        static extern int mprotect(void* address, nuint length, int protection);
    }
}
