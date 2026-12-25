// Writes c_header_check.cpp: a C++ file that is compiled, never run, against the official headers
// of the C libraries we bind ourselves (Surfaces.cs lists them), asserting that
// - each constant has the header's value;
// - each struct has the header's size (or is a declared prefix of it), and each field its
//   offset, size and type;
// - each imported function and function pointer takes and returns what the header declares.
// The COM check (tools/ComCheckGen) does the same for D3D11 with attributes on the declarations;
// here the C names come from a rule and a table per surface, so the bindings carry nothing.
//   CHeaderCheckGen PLAYER_DIR [OUT.cpp]   (PLAYER_DIR: a built player, whose assemblies are read)
// The declarations are read by reflection on the built assemblies: the values, layouts and
// signatures checked are the ones the runtime uses. Struct layouts and C's long are those of the
// system this runs on, so the C++ file must be compiled for the same one.
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;

static class Program
{
    static int Main(string[] args)
    {
        if (args.Length is 0 or > 2)
        {
            Console.Error.WriteLine("usage: CHeaderCheckGen PLAYER_DIR [OUT.cpp]");
            return 2;
        }
        string dir = Path.GetFullPath(args[0]);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            Path.Combine(dir, name.Name + ".dll") is var path && File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        try
        {
            var generator = new Generator();
            foreach (var surface in Surfaces.All)
                generator.Emit(surface, AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(dir, surface.Assembly + ".dll")));
            string text = generator.Text();
            if (args.Length > 1) File.WriteAllText(args[1], text);
            else Console.Write(text);
            Console.Error.WriteLine($"CHeaderCheckGen: {generator.Summary}");
            return 0;
        }
        catch (DeclarationException e)
        {
            Console.Error.WriteLine($"CHeaderCheckGen: {e.Message}");
            return 1;
        }
    }
}

sealed class DeclarationException(string message) : Exception(message);

sealed class Generator
{
    const BindingFlags Declared = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    readonly StringBuilder body = new();
    readonly SortedSet<string> headers = new(StringComparer.Ordinal), differences = new(StringComparer.Ordinal);
    readonly HashSet<Type> foreign = [];
    readonly StringBuilder prelude = new();
    int constants, structs, fields, functions;
    Surface surface;
    HashSet<string> used;

    public string Summary => $"{constants} constants, {structs} structs ({fields} fields), {functions} functions, {differences.Count} known differences";

    public void Emit(Surface s, Assembly assembly)
    {
        surface = s;
        used = [];
        headers.UnionWith(s.Headers);
        prelude.Append(s.Prelude);
        var type = assembly.GetType(s.Type) ?? throw new DeclarationException($"{s.Assembly} has no {s.Type}");
        body.Append($"\n// ----- {s.Type} -----\n\n");
        foreach (var f in type.GetFields(Declared))
        {
            if (f.IsLiteral) Constant(f);
            else if (f.FieldType.IsFunctionPointer) Function(f.Name, Where(f), f.FieldType.GetFunctionPointerReturnType(), f.FieldType.GetFunctionPointerParameterTypes());
        }
        foreach (var m in type.GetMethods(Declared))
            if (m.GetCustomAttribute<DllImportAttribute>() is { } import)
                Function(import.EntryPoint ?? m.Name, Where(m), m.ReturnType, [.. m.GetParameters().Select(p => p.ParameterType)]);
        foreach (var t in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (t.IsDefined(typeof(CompilerGeneratedAttribute))) continue;
            if (In(s.Tables, t.Name))
            {
                foreach (var f in t.GetFields(Declared))
                    Function(f.Name, Where(f), f.FieldType.GetFunctionPointerReturnType(), f.FieldType.GetFunctionPointerParameterTypes());
            }
            else if (t.IsDefined(typeof(InlineArrayAttribute))) continue; // checked where a field has it
            else if (t.IsEnum) Enumerators(t);
            else if (t.IsValueType) Struct(t);
            // (A class would hold declarations nothing here reads.)
            else if (!In(s.Skip, t.Name)) throw new DeclarationException($"{t.FullName}: a nested class, which the check does not read");
        }
        // An import of the same library elsewhere would go unchecked.
        if (s.Library != null)
            foreach (var t in assembly.GetTypes().Where(t => t != type))
                foreach (var m in t.GetMethods(Declared))
                    if (m.GetCustomAttribute<DllImportAttribute>() is { } import && import.Value == s.Library)
                        throw new DeclarationException($"{Where(m)}: imports {s.Library} outside {s.Type}, where the check does not read it");
        // A stale entry in a table would hide the next mistake of that name.
        foreach (var key in s.Names.Keys.Concat(s.Skip).Concat(s.Prefixes).Concat(s.Opaque).Concat(s.Differs).Concat(s.Tables).Where(k => !used.Contains(k)))
            throw new DeclarationException($"{s.Type}: the surface's entry {key} names nothing");
    }

    bool In(HashSet<string> table, string key)
    {
        if (!table.Contains(key)) return false;
        used.Add(key);
        return true;
    }

    string CName(string key, Kind kind)
    {
        if (surface.Names.TryGetValue(key, out var name))
        {
            used.Add(key);
            return name;
        }
        int dot = key.LastIndexOf('.');
        if (kind == Kind.Constant && dot > 0 && surface.EnumRule != null) return surface.EnumRule(key[..dot], key[(dot + 1)..]);
        return surface.Rule(kind, key[(dot + 1)..]);
    }

    static string Where(MemberInfo m) => $"{m.DeclaringType!.FullName}.{m.Name}";

    static string Literal(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    void Assert(string condition, string message) => body.Append($"static_assert({condition}, {Literal(message)});\n");

    void Constant(FieldInfo f)
    {
        if (f.FieldType == typeof(string) || In(surface.Skip, f.Name)) return;
        Value(f, CName(f.Name, Kind.Constant));
    }

    /// An enum's members are constants; the C names of one that the rule does not give are in the
    /// table as "Enum.Member".
    void Enumerators(Type t)
    {
        if (In(surface.Skip, t.Name)) return;
        foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public))
            if (!In(surface.Skip, $"{t.Name}.{f.Name}")) Value(f, CName($"{t.Name}.{f.Name}", Kind.Constant));
    }

    void Value(FieldInfo f, string c)
    {
        string value = Convert.ToString(f.GetRawConstantValue(), System.Globalization.CultureInfo.InvariantCulture)!;
        // The value goes in as it is, so that a header's value of another sign or width that
        // truncates to ours does not pass.
        Assert($"same_value({c}, {value}{(value.StartsWith('-') ? "LL" : "ULL")})", $"{Where(f)} = {value}: {c}");
        constants++;
    }

    void Function(string name, string where, Type returned, Type[] parameters)
    {
        if (In(surface.Skip, name)) return;
        string c = CName(name, Kind.Function);
        string same = $"same_function<decltype({c}), {CFunction(returned, parameters, where)}";
        if (In(surface.Differs, name))
        {
            // The same but for signedness.
            Assert($"!{same}>()", $"{where}: listed as differing from {c}, but does not");
            Assert($"{same}, false>()", $"{where}: signature of {c}, signedness aside");
            differences.Add($"{where}'s signature is not {c}'s: a parameter's signedness");
        }
        else Assert($"{same}>()", $"{where}: signature of {c}");
        functions++;
    }

    void Struct(Type t)
    {
        if (In(surface.Skip, t.Name)) return;
        string c = CName(t.Name, Kind.Type), where = t.FullName;
        int size = SizeOf(t);
        if (In(surface.Prefixes, t.Name)) Assert($"sizeof({c}) >= {size}", $"{where}: {size} bytes, the start of {c}");
        else Assert($"sizeof({c}) == {size}", $"{where}: {size} bytes, the size of {c}");
        structs++;
        if (Wrapper(t))
        {
            // (A handle is a pointer, a boolean a number: its one field is their size.)
            Assert($"std::is_pointer_v<{c}> || std::is_integral_v<{c}>", $"{where}: {c} is one value");
            return;
        }
        foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            string key = $"{t.Name}.{f.Name}";
            if (In(surface.Skip, key)) continue;
            string cf = CName(key, Kind.Field), ours = FieldCType(f);
            int offset = OffsetOf(t, f);
            Assert($"offsetof({c}, {cf}) == {offset}", $"{Where(f)}: offset {offset} of {c}::{cf}");
            string member = $"decltype((({c}*)0)->{cf})";
            Assert($"sizeof({member}) == {SizeOf(f.FieldType)}", $"{Where(f)}: {SizeOf(f.FieldType)} bytes, the size of {c}::{cf}");
            string opaque = In(surface.Opaque, key) ? "true" : "false";
            if (In(surface.Differs, key))
            {
                // The same but for signedness.
                Assert($"!same<{member}, {ours}, true, {opaque}>()", $"{Where(f)}: listed as differing from {c}::{cf}, but does not");
                Assert($"same<{member}, {ours}, false, {opaque}>()", $"{Where(f)}: {ours}, the type of {c}::{cf}, signedness aside");
                differences.Add($"{Where(f)} is {ours}, not {c}::{cf}'s signedness");
            }
            else Assert($"same<{member}, {ours}, true, {opaque}>()", $"{Where(f)}: {ours}, the type of {c}::{cf}");
            fields++;
        }
    }

    /// The size and the field offsets as the runtime lays the type out (Marshal.OffsetOf gives the
    /// marshaled layout, which differs for bool and char).
    static int SizeOf(Type t)
    {
        if (t.IsPointer || t.IsFunctionPointer) return IntPtr.Size;
        return (int)typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!.MakeGenericMethod(t).Invoke(null, null)!;
    }

    static int OffsetOf(Type t, FieldInfo f)
    {
        // The address of the field in a zeroed value, through a compiled accessor.
        var method = new System.Reflection.Emit.DynamicMethod("offset", typeof(int), [], typeof(Generator).Module, true);
        var il = method.GetILGenerator();
        var local = il.DeclareLocal(t);
        il.Emit(System.Reflection.Emit.OpCodes.Ldloca, local);
        il.Emit(System.Reflection.Emit.OpCodes.Ldflda, f);
        il.Emit(System.Reflection.Emit.OpCodes.Conv_U);
        il.Emit(System.Reflection.Emit.OpCodes.Ldloca, local);
        il.Emit(System.Reflection.Emit.OpCodes.Conv_U);
        il.Emit(System.Reflection.Emit.OpCodes.Sub);
        il.Emit(System.Reflection.Emit.OpCodes.Conv_I4);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);
        return (int)method.Invoke(null, null)!;
    }

    string CFunction(Type returned, Type[] parameters, string where)
        => $"{CType(returned, where)}({string.Join(", ", parameters.Select(p => CType(p, where)))})";

    bool Wrapper(Type t) => surface.Wrappers && t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is [{ Name: "<Value>k__BackingField" }];

    string FieldCType(FieldInfo f)
    {
        if (f.GetCustomAttribute<FixedBufferAttribute>() is { } buffer) return $"{CType(buffer.ElementType, Where(f))}[{buffer.Length}]";
        if (f.FieldType.GetCustomAttribute<InlineArrayAttribute>() is { } array)
            return $"{CType(f.FieldType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single().FieldType, Where(f))}[{array.Length}]";
        return CType(f.FieldType, Where(f));
    }

    /// The C type a C# type stands for: fixed by the C# type, so a wrong C# type gives a wrong C
    /// type and fails the assertion.
    string CType(Type t, string where)
    {
        if (t.IsPointer || t.IsByRef) return $"std::add_pointer_t<{CType(t.GetElementType()!, where)}>";
        if (t.IsFunctionPointer) return $"std::add_pointer_t<{CFunction(t.GetFunctionPointerReturnType(), t.GetFunctionPointerParameterTypes(), where)}>";
        if (t == typeof(void)) return "void";
        if (t == typeof(IntPtr) || t == typeof(UIntPtr)) return t == typeof(IntPtr) ? "native_int" : "size_t";
        if (t == typeof(CLong)) return "long";
        if (t == typeof(CULong)) return "unsigned long";
        if (t == typeof(byte)) return "uint8_t";
        if (t == typeof(sbyte)) return "int8_t";
        if (t == typeof(char)) return "char16_t";
        if (t == typeof(short)) return "int16_t";
        if (t == typeof(ushort)) return "uint16_t";
        if (t == typeof(int)) return "int32_t";
        if (t == typeof(uint)) return "uint32_t";
        if (t == typeof(long)) return "int64_t";
        if (t == typeof(ulong)) return "uint64_t";
        if (t == typeof(float)) return "float";
        if (t == typeof(double)) return "double";
        if (t.IsEnum) return CType(Enum.GetUnderlyingType(t), where);
        if (t.IsValueType && t.DeclaringType?.FullName == surface.Type) return CName(t.Name, Kind.Type);
        if (t.IsValueType && surface.Foreign != null && t.DeclaringType?.FullName == surface.Foreign)
        {
            if (foreign.Add(t)) Assert($"sizeof({t.Name}) == {SizeOf(t)}", $"{t.FullName}: {SizeOf(t)} bytes, the size of {t.Name}");
            return t.Name;
        }
        // (bool is marshaled, string and classes are not C types.)
        throw new DeclarationException($"{where}: {t} has no C type");
    }

    public string Text()
    {
        var o = new StringBuilder();
        o.Append($"// Generated by tools/CHeaderCheckGen: do not edit.\n// {Summary}\n");
        foreach (var d in differences) o.Append($"// known difference: {d}\n");
        o.Append("#include <stddef.h>\n#include <stdint.h>\n#include <type_traits>\n");
        o.Append(prelude);
        foreach (var h in headers) o.Append($"#include <{h}>\n");
        o.Append("""

            // C#'s nint: a pointer whose target we do not look into, or a pointer-sized integer.
            struct native_int { void* value; };

            template <class H> constexpr bool same_value(H header, long long ours) { return header < 0 && (long long)header == ours; }
            template <class H> constexpr bool same_value(H header, unsigned long long ours) { return header >= 0 && (unsigned long long)header == ours; }

            template <class N, class O, bool Sign = true> constexpr bool same_function();

            // Whether the header's type N and ours, O, are the same to the ABI and to a reader:
            // - integers and enums of the same size and, for two integers, the same signedness unless
            //   Sign is false (C's char is neither: any one-byte integer; bool: an unsigned byte);
            // - pointers, by the same rules for what they point to, const aside; void* for a
            //   struct's pointer, never for a pointer to a pointer or a number;
            // - native_int for a pointer to void, a struct or a function; for any other pointer
            //   only where the surface lists it as opaque.
            template <class N0, class O0, bool Sign = true, bool Opaque = false> constexpr bool same()
            {
                using N = std::remove_cv_t<N0>;
                using O = std::remove_cv_t<O0>;
                if constexpr (std::is_same_v<N, O>) return true;
                else if constexpr (std::is_array_v<N> && std::is_array_v<O>)
                    return std::extent_v<N> == std::extent_v<O> && same<std::remove_extent_t<N>, std::remove_extent_t<O>, Sign>();
                else if constexpr (std::is_same_v<O, native_int>)
                {
                    using P = std::remove_pointer_t<N>;
                    if constexpr (std::is_pointer_v<N>) return Opaque || std::is_void_v<P> || std::is_class_v<P> || std::is_union_v<P> || std::is_function_v<P>;
                    else return std::is_integral_v<N> && sizeof(N) == sizeof(void*);
                }
                else if constexpr (std::is_pointer_v<N> && std::is_pointer_v<O>)
                {
                    using P = std::remove_cv_t<std::remove_pointer_t<N>>;
                    using Q = std::remove_cv_t<std::remove_pointer_t<O>>;
                    if constexpr (std::is_function_v<P> && std::is_function_v<Q>) return same_function<P, Q, Sign>();
                    else if constexpr (std::is_void_v<Q>) return std::is_void_v<P> || std::is_class_v<P> || std::is_union_v<P>;
                    else if constexpr (std::is_void_v<P>) return false;
                    else return same<P, Q, Sign>();
                }
                else if constexpr (std::is_same_v<N, char>) return std::is_integral_v<O> && sizeof(O) == 1;
                else if constexpr (std::is_integral_v<N> && std::is_integral_v<O>) return sizeof(N) == sizeof(O) && (!Sign || std::is_signed_v<N> == std::is_signed_v<O>);
                else if constexpr (std::is_enum_v<N> && std::is_integral_v<O>) return sizeof(N) == sizeof(O);
                else return false;
            }

            template <class N, class O, bool Sign> struct function_rule { static constexpr bool ok = false; };
            template <class R, class... P, class S, class... Q, bool Sign> struct function_rule<R(P...), S(Q...), Sign>
            {
                static constexpr bool ok = []
                {
                    if constexpr (sizeof...(P) == sizeof...(Q)) return same<R, S, Sign>() && (same<P, Q, Sign>() && ...);
                    else return false;
                }();
            };
            template <class N, class O, bool Sign> constexpr bool same_function() { return function_rule<N, O, Sign>::ok; }

            """);
        o.Append(body);
        return o.ToString();
    }
}
