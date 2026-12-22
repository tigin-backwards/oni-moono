#nullable enable
using System;
using System.Collections.Immutable;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace OniMoono.Host
{
    /// Whether a mod's assembly file references a member, read from its metadata at the time of a
    /// crash: the game tweak fix-crash-blame (OniMoono.GameTweaks.CrashBlame) calls it by
    /// reflection for a MissingMethodException, MissingFieldException or TypeLoadException,
    /// with the member CrashBlameCore's MissingMember read from the exception. The mod's file,
    /// not the loaded image: MonoMissingTypes and MonoMissingMembers (D40, D42) rewrite the
    /// loaded copy's methods that name what the game lacks, and the rewritten image no longer
    /// names it. Names compare without namespace or generic arity, and so do the signature's
    /// types (a generic parameter matches any type), as the exception's messages give them.
    public static class CrashBlameRefs
    {
        /// `kind`: 0 a method, 1 a field, 2 a type. `parameters` and `ret` may be null (not given).
        public static bool References(string path, int kind, string typeName, string? ns, string? name, string[]? parameters, string? ret)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            using var pe = new PEReader(File.OpenRead(path));
            if (!pe.HasMetadata) return false;
            var md = pe.GetMetadataReader();
            if (kind == 2)
            {
                foreach (var h in md.TypeReferences)
                {
                    var t = md.GetTypeReference(h);
                    if (Arity(md.GetString(t.Name)) != typeName) continue;
                    var refNs = md.GetString(t.Namespace);
                    if (string.IsNullOrEmpty(ns) || refNs.Length == 0 || refNs == ns) return true;
                }
                return false;
            }
            var types = new Names(md);
            foreach (var h in md.MemberReferences)
            {
                var r = md.GetMemberReference(h);
                if (md.GetString(r.Name) != name) continue;
                if (ParentName(md, r.Parent) != typeName) continue;
                var kindOf = r.GetKind();
                if (kind == 1)
                {
                    if (kindOf != MemberReferenceKind.Field) continue;
                    if (ret == null) return true;
                    var field = r.DecodeFieldSignature(types, null);
                    if (Same(field, ret)) return true;
                    continue;
                }
                if (kindOf != MemberReferenceKind.Method) continue;
                if (parameters == null && ret == null) return true;
                var sig = r.DecodeMethodSignature(types, null);
                if (ret != null && !Same(sig.ReturnType, ret)) continue;
                if (parameters != null)
                {
                    if (sig.ParameterTypes.Length != parameters.Length) continue;
                    bool all = true;
                    for (int i = 0; i < parameters.Length && all; i++) all = Same(sig.ParameterTypes[i], parameters[i]);
                    if (!all) continue;
                }
                return true;
            }
            return false;
        }

        static bool Same(string a, string b) => a == b || a.StartsWith('!') || b.StartsWith('!') || a.Length == 1 || b.Length == 1;

        static string Arity(string name)
        {
            int tick = name.IndexOf('`');
            return tick >= 0 ? name[..tick] : name;
        }

        static string? ParentName(MetadataReader md, EntityHandle parent)
        {
            switch (parent.Kind)
            {
                case HandleKind.TypeReference: return Arity(md.GetString(md.GetTypeReference((TypeReferenceHandle)parent).Name));
                case HandleKind.TypeDefinition: return Arity(md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)parent).Name));
                case HandleKind.TypeSpecification:
                    // A generic instantiation (Cmps`1<T>): its generic type's name.
                    var spec = md.GetTypeSpecification((TypeSpecificationHandle)parent);
                    return spec.DecodeSignature(new Names(md), null);
                default: return null;
            }
        }

        /// Types as simple names: no namespace, outer type, arity or generic arguments; arrays,
        /// by-refs and pointers keep their suffix; generic parameters are "!N" and "!!N".
        sealed class Names(MetadataReader md) : ISignatureTypeProvider<string, object?>
        {
            public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
            public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => Arity(md.GetString(md.GetTypeDefinition(handle).Name));
            public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => Arity(md.GetString(md.GetTypeReference(handle).Name));
            public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
                md.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
            public string GetSZArrayType(string elementType) => elementType + "[]";
            public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
            public string GetByReferenceType(string elementType) => elementType + "&";
            public string GetPointerType(string elementType) => elementType + "*";
            public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType;
            public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
            public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;
            public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
            public string GetPinnedType(string elementType) => elementType;
            public string GetFunctionPointerType(MethodSignature<string> signature) => "IntPtr";
        }
    }
}
