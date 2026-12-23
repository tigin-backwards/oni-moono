// dotnet run -c Release --project tools/GlCallBench: nanoseconds a call and bytes allocated,
// BRUTAL's binding and ours in turn. Every function is the C library's abs, which takes no time and
// ignores what it is given, so what is measured is the call itself: arguments, the switch out of
// managed code and back.
using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.OpenGlApi;
using New = OniMoono.Desktop.Gl.GlNative;
using Old = Brutal.OpenGlApi.OpenGl.Native;

static unsafe class Program
{
    const int Calls = 20_000_000, Rounds = 15;

    static int Main()
    {
        int different = Signatures();
        nint nothing = NativeLibrary.GetExport(NativeLibrary.Load(OperatingSystem.IsWindows() ? "ucrtbase" : "libc.so.6"), "abs");
        if (!New.Load(_ => nothing)) return 1; // (glGetString too: abs of its argument isn't null)
        foreach (var f in Functions(typeof(Old))) Set(f, nothing);

        Compare("glEnable", &OldEnable, &NewEnable);
        Compare("glBindBuffer", &OldBindBuffer, &NewBindBuffer);
        Compare("glColorMask", &OldColorMask, &NewColorMask);
        Compare("glUniform4fv", &OldUniform, &NewUniform);
        Compare("glBindBufferRange", &OldRange, &NewRange);
        Compare("glDrawElementsBaseVertex", &OldDraw, &NewDraw);
        Compare("glFenceSync, glDeleteSync", &OldFence, &NewFence);
        return different == 0 ? 0 : 1;
    }

    static FieldInfo[] Functions(Type t)
        => [.. t.GetFields(BindingFlags.Static | BindingFlags.Public).Where(f => f.FieldType.IsFunctionPointer)];

    static void Set(FieldInfo f, nint address)
    {
        var set = new System.Reflection.Emit.DynamicMethod("set", null, [typeof(nint)], typeof(Program).Module, true);
        var il = set.GetILGenerator();
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
        il.Emit(System.Reflection.Emit.OpCodes.Stsfld, f);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);
        set.CreateDelegate<Action<nint>>()(address);
    }

    /// The functions whose arguments or result differ in number, size, or being a float.
    static int Signatures()
    {
        var old = Functions(typeof(Old)).ToDictionary(f => f.Name, f => f.FieldType);
        var ours = Functions(typeof(New));
        int different = 0;
        foreach (var f in ours)
        {
            string a = Shape(old[f.Name]), b = Shape(f.FieldType);
            if (a == b) continue;
            different++;
            Console.WriteLine($"{f.Name}: BRUTAL {a}, ours {b}");
        }
        Console.WriteLine($"{ours.Length} functions, {different} with another shape of arguments or result");
        return different;
    }

    static string Shape(Type function)
        => string.Join(" ", function.GetFunctionPointerParameterTypes().Append(function.GetFunctionPointerReturnType()).Select(t =>
            t == typeof(void) ? "-" : t == typeof(float) || t == typeof(double) ? t.Name : t.IsPointer || t.IsFunctionPointer ? "8"
            : typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf)).MakeGenericMethod(t).Invoke(null, null).ToString()));

    static void Compare(string what, delegate*<int, void> old, delegate*<int, void> ours)
    {
        var (a, b) = (new double[Rounds], new double[Rounds]);
        old(1_000_000);
        ours(1_000_000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Rounds; i++)
        {
            a[i] = Time(old);
            b[i] = Time(ours);
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Array.Sort(a);
        Array.Sort(b);
        Console.WriteLine($"{what,-26} BRUTAL {a[Rounds / 2]:0.00} ns (fastest {a[0]:0.00}), ours {b[Rounds / 2]:0.00} ns (fastest {b[0]:0.00}), {bytes} bytes allocated");
    }

    static double Time(delegate*<int, void> calls)
    {
        long start = Stopwatch.GetTimestamp();
        calls(Calls);
        return Stopwatch.GetElapsedTime(start).TotalNanoseconds / Calls;
    }

    // Written as the callers in Gl/ are, before and after. Optimized from the first call: a loop
    // that is tiered up on its way would be measured in two versions.
    const MethodImplOptions Hot = MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining;

    [MethodImpl(Hot)] static void OldEnable(int n) { for (int i = 0; i < n; i++) Old.glEnable((GlCapability)(uint)i); }
    [MethodImpl(Hot)] static void NewEnable(int n) { for (int i = 0; i < n; i++) New.glEnable((uint)i); }
    [MethodImpl(Hot)] static void OldBindBuffer(int n) { for (int i = 0; i < n; i++) Old.glBindBuffer(0x8892u, new GlBuffer((uint)i)); }
    [MethodImpl(Hot)] static void NewBindBuffer(int n) { for (int i = 0; i < n; i++) New.glBindBuffer(0x8892u, (uint)i); }
    [MethodImpl(Hot)] static void OldColorMask(int n) { for (int i = 0; i < n; i++) Old.glColorMask((i & 8) != 0, (i & 4) != 0, (i & 2) != 0, (i & 1) != 0); }
    [MethodImpl(Hot)] static void NewColorMask(int n) { for (int i = 0; i < n; i++) New.glColorMask(OniMoono.Desktop.Gl.GlApi.Bool((i & 8) != 0), OniMoono.Desktop.Gl.GlApi.Bool((i & 4) != 0), OniMoono.Desktop.Gl.GlApi.Bool((i & 2) != 0), OniMoono.Desktop.Gl.GlApi.Bool((i & 1) != 0)); }
    [MethodImpl(Hot)] static void OldUniform(int n) { float* v = stackalloc float[4]; for (int i = 0; i < n; i++) Old.glUniform4fv(i, 1, v); }
    [MethodImpl(Hot)] static void NewUniform(int n) { float* v = stackalloc float[4]; for (int i = 0; i < n; i++) New.glUniform4fv(i, 1, v); }
    [MethodImpl(Hot)] static void OldRange(int n) { for (int i = 0; i < n; i++) Old.glBindBufferRange(0x8A11u, (uint)i, new GlBuffer((uint)i), i, 256); }
    [MethodImpl(Hot)] static void NewRange(int n) { for (int i = 0; i < n; i++) New.glBindBufferRange(0x8A11u, (uint)i, (uint)i, i, 256); }
    [MethodImpl(Hot)] static void OldDraw(int n) { for (int i = 0; i < n; i++) Old.glDrawElementsBaseVertex(4u, i, 0x1405u, (void*)i, i); }
    [MethodImpl(Hot)] static void NewDraw(int n) { for (int i = 0; i < n; i++) New.glDrawElementsBaseVertex(4u, i, 0x1405u, (void*)i, i); }
    [MethodImpl(Hot)] static void OldFence(int n) { for (int i = 0; i < n; i += 2) Old.glDeleteSync(Old.glFenceSync(0x9117u, default)); }
    [MethodImpl(Hot)] static void NewFence(int n) { for (int i = 0; i < n; i += 2) New.glDeleteSync(New.glFenceSync(0x9117u, default)); }
}

namespace OniMoono.Desktop.D3d11
{
    /// GlNative's mark for tools/ComCheckGen.
    sealed class NotNativeAttribute(string why) : Attribute
    {
        public string Why { get; } = why;
    }
}
