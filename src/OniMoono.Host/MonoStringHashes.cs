using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using OniMoono.Engine;
using Cecil = Mono.Cecil;
using Cil = Mono.Cecil.Cil;

namespace OniMoono.Host
{
    /// ARCHITECTURE D76. Mono's string.GetHashCode is the same in every process; CoreCLR's is
    /// randomized per process. ONI Together (3630759126) sends string hashes between players as
    /// identities: its sync components' ids (the type's full name), their fields' and RPCs' ids
    /// (member names) and several network ids. Each Moono player had its own, so a client
    /// dropped every position update from the host, and its Duplicants stood still. A mod's calls
    /// of GetHashCode on a string (callvirt Object::GetHashCode, String::GetHashCode) call these
    /// instead, which hash a string as Unity's Mono does (OniMoono.Engine.MonoStringHash) and any
    /// other object with its own GetHashCode. Rewritten as mods load, in MonoConversions' pass;
    /// the game's assemblies are not (D3).
    public static class MonoStringHashes
    {
        /// `callvirt Object::GetHashCode()`: a string by Mono's hash, else the object's own
        /// (null throws, as the call did).
        public static int OfObject(object self) => self is string text ? MonoStringHash.Compute(text) : self.GetHashCode();

        /// `call` or `callvirt String::GetHashCode()`.
        public static int OfString(string self) => MonoStringHash.Compute(self);

        /// Whether the image's IL could call GetHashCode on Object or String: a member reference
        /// of that name on either. A cheap filter before Cecil reads it.
        internal static bool MayHash(byte[] image)
        {
            try
            {
                using var pe = new PEReader(new MemoryStream(image));
                if (!pe.HasMetadata) return false;
                var reader = pe.GetMetadataReader();
                foreach (var handle in reader.MemberReferences)
                {
                    var member = reader.GetMemberReference(handle);
                    if (member.Parent.Kind != HandleKind.TypeReference || !reader.StringComparer.Equals(member.Name, "GetHashCode")) continue;
                    var parent = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
                    if (reader.StringComparer.Equals(parent.Namespace, "System")
                        && (reader.StringComparer.Equals(parent.Name, "Object") || reader.StringComparer.Equals(parent.Name, "String"))) return true;
                }
            }
            catch (BadImageFormatException)
            {
                // Not an assembly: the load reports it.
            }
            return false;
        }

        /// Sends the module's calls of GetHashCode that may hash a string here; returns how many.
        /// A non-virtual `call Object::GetHashCode` (base.GetHashCode() in a class) and a
        /// `constrained.` call (a value type or a generic parameter) keep the runtime's.
        [RunsRarely("as an assembly loads")]
        internal static int RewriteModule(Cecil.ModuleDefinition module)
        {
            Cecil.MethodReference? ofObject = null, ofString = null;
            int replaced = 0;
            foreach (var type in module.GetTypes())
                foreach (var method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    foreach (var instruction in method.Body.Instructions)
                    {
                        if (instruction.OpCode.Code is not (Cil.Code.Call or Cil.Code.Callvirt) || instruction.Operand is not Cecil.MethodReference callee
                            || callee.Name != "GetHashCode" || !callee.HasThis || callee.Parameters.Count != 0) continue;
                        string declaring = callee.DeclaringType.FullName;
                        if (declaring == "System.Object")
                        {
                            if (instruction.OpCode.Code != Cil.Code.Callvirt || instruction.Previous?.OpCode.Code == Cil.Code.Constrained) continue;
                            instruction.Operand = ofObject ??= module.ImportReference(typeof(MonoStringHashes).GetMethod(nameof(OfObject)));
                        }
                        else if (declaring == "System.String")
                        {
                            if (instruction.Previous?.OpCode.Code == Cil.Code.Constrained) continue;
                            instruction.Operand = ofString ??= module.ImportReference(typeof(MonoStringHashes).GetMethod(nameof(OfString)));
                        }
                        else continue;
                        instruction.OpCode = Cil.OpCodes.Call;
                        replaced++;
                    }
                }
            return replaced;
        }
    }
}
