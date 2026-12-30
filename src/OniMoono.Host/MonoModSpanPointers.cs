using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Cecil = Mono.Cecil;
using Cil = Mono.Cecil.Cil;

namespace OniMoono.Host
{
    /// ARCHITECTURE D69. The game's 0Harmony is MonoMod's .NET Framework build, which carries
    /// its own `System.Span<T>` and `ReadOnlySpan<T>` (MonoMod.Backports, the System.Memory
    /// portable code). A span over a pointer (`new ReadOnlySpan<T>(void*, int)`) refuses a T that
    /// "contains references", and its test (`SpanHelpers.IsReferenceOrContainsReferencesCore`)
    /// takes a pointer-typed field for one: a pointer type is neither primitive nor a value type.
    /// CoreCLR's own test (RuntimeHelpers.IsReferenceOrContainsReferences) does not. On macOS
    /// arm64 MonoMod hooks CoreCLR's JIT natively, and to find the JIT it walks dyld's image list
    /// through such a span, of `dyld_image_info` (a pointer and a C string's pointer): the first
    /// Harmony patch of the host threw "Type MonoMod.Core.Interop.OSX+dyld_image_info with
    /// managed pointers cannot be used in a Span" (the M10 macOS run). The game's 0Harmony (and a
    /// mod's copy of MonoMod) is rewritten as it loads, in MonoConversions' pass: the test answers
    /// false for a pointer type first, as CoreCLR's does. Other platforms never make such a span
    /// in MonoMod; a mod's span over a pointer struct now works there as it does with .NET's
    /// spans.
    [RunsRarely("as an assembly loads")]
    internal static class MonoModSpanPointers
    {
        const string Namespace = "System", Name = "SpanHelpers", Method = "IsReferenceOrContainsReferencesCore";

        /// Whether the image defines a System.SpanHelpers of its own (the portable span's).
        internal static bool MayHaveSpans(byte[] image)
        {
            try
            {
                using var pe = new PEReader(new MemoryStream(image));
                if (!pe.HasMetadata) return false;
                var reader = pe.GetMetadataReader();
                foreach (var handle in reader.TypeDefinitions)
                {
                    var type = reader.GetTypeDefinition(handle);
                    if (reader.StringComparer.Equals(type.Name, Name) && reader.StringComparer.Equals(type.Namespace, Namespace)) return true;
                }
            }
            catch (System.BadImageFormatException)
            {
                // Not an assembly: the load reports it.
            }
            return false;
        }

        /// Puts `if (type.IsPointer) return false;` at the start of the module's
        /// SpanHelpers.IsReferenceOrContainsReferencesCore(Type); returns the methods changed
        /// (0 or 1).
        internal static int RewriteModule(Cecil.ModuleDefinition module)
        {
            var helpers = module.GetType(Namespace, Name);
            var method = helpers?.Methods.FirstOrDefault(m => m.Name == Method && m.IsStatic && m.HasBody && m.Parameters.Count == 1
                && m.Parameters[0].ParameterType.FullName == "System.Type" && m.ReturnType.MetadataType == Cecil.MetadataType.Boolean);
            if (method == null) return 0;
            var body = method.Body;
            var first = body.Instructions[0];
            // Already rewritten (a cached image read again).
            if (first.OpCode == Cil.OpCodes.Ldarg_0 && first.Next?.Operand is Cecil.MethodReference { Name: "get_IsPointer" }) return 0;
            var typeRef = method.Parameters[0].ParameterType;
            var isPointer = new Cecil.MethodReference("get_IsPointer", module.TypeSystem.Boolean, typeRef) { HasThis = true };
            var il = body.GetILProcessor();
            il.InsertBefore(first, il.Create(Cil.OpCodes.Ldarg_0));
            il.InsertBefore(first, il.Create(Cil.OpCodes.Callvirt, isPointer));
            il.InsertBefore(first, il.Create(Cil.OpCodes.Brfalse, first));
            il.InsertBefore(first, il.Create(Cil.OpCodes.Ldc_I4_0));
            il.InsertBefore(first, il.Create(Cil.OpCodes.Ret));
            return 1;
        }
    }
}
