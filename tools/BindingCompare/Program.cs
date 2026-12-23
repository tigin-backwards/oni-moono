// dotnet run -c Release --project tools/BindingCompare: BRUTAL's bindings of stb, shaderc and VMA
// and ours, both loaded. Fails when a struct's size or an offset, a constant, the arguments of a
// function, or the arithmetic of Int2 differs.
// Then the time and the bytes allocated of a decode and of a small compilation, each in turn.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Brutal.Numerics;
using Brutal.ShaderCApi;
using Brutal.StbApi;
using Brutal.VulkanApi.Vma;
using OniMoono.Desktop;
using OniMoono.Desktop.Vulkan;
using OniMoono.Engine;
using OurVma = OniMoono.Desktop.Vulkan.Vma;

static unsafe class Program
{
    const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    static int checks, wrong;

    static void Check(string what, bool same)
    {
        checks++;
        if (same) return;
        wrong++;
        Console.WriteLine($"DIFFERENT {what}");
    }

    static int Main()
    {
        Structs();
        Constants();
        Functions(typeof(StbImage), typeof(Stb));
        Functions(typeof(Shaderc), typeof(ShaderC));
        Functions(typeof(OurVma), typeof(Brutal.VulkanApi.Vma.Vma));
        Arithmetic();
        Console.WriteLine($"{checks} checks, {wrong} wrong");
        Cost();
        return wrong == 0 ? 0 : 1;
    }

    // ----- Declarations -----

    static int SizeOf(Type t) => t.IsPointer || t.IsFunctionPointer ? sizeof(nint) : (int)typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!.MakeGenericMethod(t).Invoke(null, null)!;

    /// A field's offset as the runtime lays its struct out.
    static int OffsetOf(FieldInfo f)
    {
        var method = new DynamicMethod("offset", typeof(int), [], typeof(Program).Module, true);
        var il = method.GetILGenerator();
        var local = il.DeclareLocal(f.DeclaringType!);
        il.Emit(OpCodes.Ldloca, local);
        il.Emit(OpCodes.Ldflda, f);
        il.Emit(OpCodes.Conv_U);
        il.Emit(OpCodes.Ldloca, local);
        il.Emit(OpCodes.Conv_U);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Ret);
        return (int)method.Invoke(null, null)!;
    }

    static void Structs()
    {
        foreach (var ours in typeof(OurVma).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).Where(t => t.IsValueType && !t.IsEnum))
        {
            var theirs = typeof(VmaBudget).Assembly.GetType("Brutal.VulkanApi.Vma.Vma" + ours.Name, true)!;
            Check($"{ours.Name}: {SizeOf(ours)} bytes, BRUTAL's {SizeOf(theirs)}", SizeOf(ours) == SizeOf(theirs));
            foreach (var f in ours.GetFields(All))
            {
                var g = theirs.GetFields(All).SingleOrDefault(x => string.Equals(x.Name, f.Name, StringComparison.OrdinalIgnoreCase));
                string at = g == null ? "missing" : $"{OffsetOf(g)}, {SizeOf(g.FieldType)} bytes", here = $"{OffsetOf(f)}, {SizeOf(f.FieldType)} bytes";
                Check($"{ours.Name}.{f.Name} at {here}, BRUTAL's {at}", at == here);
            }
        }
    }

    static void Constants()
    {
        var pairs = new (string Name, long Ours, long Theirs)[]
        {
            ("Kind.VertexShader", (long)Shaderc.Kind.VertexShader, (long)ShaderKind.VertexShader),
            ("Kind.FragmentShader", (long)Shaderc.Kind.FragmentShader, (long)ShaderKind.FragmentShader),
            ("SourceLanguageGlsl", Shaderc.SourceLanguageGlsl, (long)SourceLanguage.Glsl),
            ("TargetEnvVulkan", Shaderc.TargetEnvVulkan, (long)TargetEnv.Vulkan),
            ("SpirvVersion13", Shaderc.SpirvVersion13, (long)SpirvVersion._1_3),
            ("OptimizationLevelZero", Shaderc.OptimizationLevelZero, (long)OptimizationLevel.Zero),
            ("CompilationStatusSuccess", Shaderc.CompilationStatusSuccess, (long)CompilationStatus.Success),
            ("EnvVersionVulkan11", Shaderc.EnvVersionVulkan11, (long)EnvVersion.Vulkan_1_1),
            ("AllocatorCreateExtMemoryBudgetBit", OurVma.AllocatorCreateExtMemoryBudgetBit, (long)VmaAllocatorCreateFlags.ExtMemoryBudgetBit),
            ("AllocatorCreateExtMemoryPriorityBit", OurVma.AllocatorCreateExtMemoryPriorityBit, (long)VmaAllocatorCreateFlags.ExtMemoryPriorityBit),
            ("AllocationCreateDedicatedMemoryBit", OurVma.AllocationCreateDedicatedMemoryBit, (long)VmaAllocationCreateFlags.DedicatedMemoryBit),
            ("AllocationCreateMappedBit", OurVma.AllocationCreateMappedBit, (long)VmaAllocationCreateFlags.MappedBit),
            ("AllocationCreateHostAccessSequentialWriteBit", OurVma.AllocationCreateHostAccessSequentialWriteBit, (long)VmaAllocationCreateFlags.HostAccessSequentialWriteBit),
            ("AllocationCreateHostAccessRandomBit", OurVma.AllocationCreateHostAccessRandomBit, (long)VmaAllocationCreateFlags.HostAccessRandomBit),
            ("AllocationCreateHostAccessAllowTransferInsteadBit", OurVma.AllocationCreateHostAccessAllowTransferInsteadBit, (long)VmaAllocationCreateFlags.HostAccessAllowTransferInsteadBit),
            ("MemoryUsageAuto", OurVma.MemoryUsageAuto, (long)VmaMemoryUsage.Auto),
            ("MemoryUsageAutoPreferDevice", OurVma.MemoryUsageAutoPreferDevice, (long)VmaMemoryUsage.AutoPreferDevice),
            ("MemoryUsageAutoPreferHost", OurVma.MemoryUsageAutoPreferHost, (long)VmaMemoryUsage.AutoPreferHost),
        };
        foreach (var (name, ours, theirs) in pairs) Check($"{name} = {ours}, BRUTAL's {theirs}", ours == theirs);
        // A constant that the list above lacks would go unchecked.
        var listed = pairs.Select(p => p.Name).ToHashSet();
        foreach (var t in new[] { typeof(Shaderc), typeof(Shaderc.Kind), typeof(OurVma) })
            foreach (var f in t.GetFields(All).Where(f => f.IsLiteral && f.FieldType != typeof(string)))
                Check($"{(t.IsEnum ? t.Name + "." : "")}{f.Name}: not compared", listed.Contains((t.IsEnum ? t.Name + "." : "") + f.Name));
    }

    /// Each function we import against BRUTAL's import of it: the number, sizes and kinds of the
    /// arguments and the result.
    static void Functions(Type ours, Type theirs)
    {
        var imports = theirs.Assembly.GetTypes().SelectMany(t => t.GetMethods(All)).Where(m => m.GetCustomAttribute<DllImportAttribute>() != null)
            .GroupBy(m => m.GetCustomAttribute<DllImportAttribute>()!.EntryPoint ?? m.Name).ToDictionary(g => g.Key, g => g.ToArray());
        foreach (var m in ours.GetMethods(All).Where(m => m.GetCustomAttribute<DllImportAttribute>() != null))
        {
            if (!imports.TryGetValue(m.Name, out var same))
            {
                Console.WriteLine($"not in BRUTAL's binding: {m.Name}");
                continue;
            }
            Check($"{m.Name}({Shape(m)}), BRUTAL's {string.Join(" or ", same.Select(Shape))}", same.Any(s => Shape(s) == Shape(m)));
        }
    }

    static string Shape(MethodInfo m)
        => string.Join(" ", m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType).Select(t =>
            t == typeof(void) ? "-" : t == typeof(float) || t == typeof(double) ? t.Name : t.IsPointer || t.IsByRef || t.IsFunctionPointer || !t.IsValueType ? "8" : SizeOf(t).ToString()));

    static void Arithmetic()
    {
        int[] edges = [int.MinValue, int.MinValue + 1, -1921, -3, -2, -1, 0, 1, 2, 3, 1080, 1921, int.MaxValue - 1, int.MaxValue];
        foreach (int a in edges)
            foreach (int b in edges)
                foreach (int c in edges)
                {
                    var (p, q) = (new int2(a, b), new int2(b, c));
                    var (r, s) = (new Int2(a, b), new Int2(b, c));
                    bool same = (int2)(r + s) == p + q && (int2)(r - s) == p - q && (r == s) == (p == q) && (Int2)p == r;
                    if (c != 0 && !(c == -1 && (a == int.MinValue || b == int.MinValue))) same &= (int2)(r / c) == p / c;
                    if (!same) Check($"arithmetic of {a}, {b}, {c}", false);
                }
        Check("arithmetic", true);
        Check("Double2", (Double2)new double2(1.5, -2.25) == new Double2(1.5, -2.25));
    }

    // ----- Cost -----

    // 64x64 RGB, an uncompressed BMP.
    static readonly byte[] bmp = Bmp(64);
    static readonly byte[] source = Encoding.UTF8.GetBytes("#version 450\nvoid main() { gl_Position = vec4(0.0); }\n");

    static byte[] Bmp(int size)
    {
        var b = new byte[54 + size * size * 3];
        (b[0], b[1], b[10], b[14], b[26], b[28]) = ((byte)'B', (byte)'M', 54, 40, 1, 24);
        BitConverter.TryWriteBytes(b.AsSpan(2), b.Length);
        BitConverter.TryWriteBytes(b.AsSpan(18), size);
        BitConverter.TryWriteBytes(b.AsSpan(22), size);
        return b;
    }

    static void Cost()
    {
        Compare("decode 64x64", 2000, () =>
        {
            using var image = Stb.LoadFromMemory(bmp, 4);
            return image.IsNull() ? 0 : image.AsSpan().Length;
        }, () =>
        {
            using var image = new StbImage(bmp, 4);
            return image.IsNull ? 0 : image.Pixels.Length;
        });
        using var compiler = ShaderC.CreateCompiler();
        using var options = ShaderC.CreateCompilerOptions();
        nint c = Shaderc.shaderc_compiler_initialize(), o = Shaderc.shaderc_compile_options_initialize();
        Compare("compile a shader", 60, () =>
        {
            using var result = compiler.CompileIntoSpv(source, ShaderKind.VertexShader, "a\0"u8, "main\0"u8, options);
            return result.GetCompilationStatus() == CompilationStatus.Success ? checked((int)result.GetLength().Value) : 0;
        }, () =>
        {
            fixed (byte* text = source)
            fixed (byte* file = "a\0"u8)
            fixed (byte* main = "main\0"u8)
            {
                nint result = Shaderc.shaderc_compile_into_spv(c, text, (nuint)source.Length, Shaderc.Kind.VertexShader, file, main, o);
                int length = Shaderc.shaderc_result_get_compilation_status(result) == Shaderc.CompilationStatusSuccess ? checked((int)Shaderc.shaderc_result_get_length(result)) : 0;
                Shaderc.shaderc_result_release(result);
                return length;
            }
        });
        Shaderc.shaderc_compile_options_release(o);
        Shaderc.shaderc_compiler_release(c);
    }

    static void Compare(string what, int times, Func<int> old, Func<int> ours)
    {
        const int rounds = 15;
        var (a, b) = (new double[rounds], new double[rounds]);
        long bytesOld = 0, bytesOurs = 0;
        int result = old(), same = ours();
        for (int i = 0; i < rounds; i++)
        {
            a[i] = Time(times, old, ref bytesOld);
            b[i] = Time(times, ours, ref bytesOurs);
        }
        Array.Sort(a);
        Array.Sort(b);
        Console.WriteLine($"{what}: BRUTAL {a[rounds / 2]:0.00} us (fastest {a[0]:0.00}), {bytesOld} bytes allocated; ours {b[rounds / 2]:0.00} us (fastest {b[0]:0.00}), {bytesOurs} bytes; results {result} and {same}");
    }

    static double Time(int times, Func<int> f, ref long bytes)
    {
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < times; i++) f();
        double us = Stopwatch.GetElapsedTime(start).TotalMicroseconds / times;
        bytes += GC.GetAllocatedBytesForCurrentThread() - before;
        return us;
    }
}

namespace OniMoono.Desktop.D3d11
{
    /// The bindings' mark for tools/ComCheckGen.
    sealed class NotNativeAttribute(string why) : Attribute
    {
        public string Why { get; } = why;
    }
}
