using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace OniMoono.Host
{
    /// ARCHITECTURE D73. A patch of a type initializer, on Mono, runs the original initializer of
    /// a beforefieldinit class (a C# class with static field initializers and no static
    /// constructor) as Harmony makes it: Mono's JIT, compiling a method that reads or writes a
    /// static field of such a class not initialized yet, runs its initializer then
    /// (mini/method-to-ir.c, mini_field_access_needs_cctor_run and cfg->run_cctors), and the
    /// replacement Harmony compiles from the initializer's code stores the class's fields. The
    /// patched initializer then never runs. On CoreCLR it runs at the class's first use, patches
    /// and all. OniMulti (3851065026) postfixes every constructor of the game's Chore,
    /// AccessTools.GetDeclaredConstructors without searchForStatic, its type initializer included,
    /// and its postfix calls a method of `__instance`: null there, so it logged a
    /// NullReferenceException in ours, and nothing in the original. Before Harmony builds the
    /// replacement of such an initializer (PatchFrames' prefix of UpdateWrapper), the class's
    /// initializer is run, as Mono's JIT runs it.
    internal static class MonoTypeInitializerPatches
    {
        internal static void Before(MethodBase original)
        {
            if (original is not ConstructorInfo { IsStatic: true } initializer) return;
            var type = initializer.DeclaringType;
            if (type == null || type.ContainsGenericParameters || (type.Attributes & TypeAttributes.BeforeFieldInit) == 0) return;
            if (!StoresOwnFields(initializer, type)) return;
            RuntimeHelpers.RunClassConstructor(type.TypeHandle);
        }

        /// Whether the initializer's code reads or writes a static field of its class.
        static bool StoresOwnFields(MethodBase initializer, Type type)
        {
            foreach (var instruction in PatchProcessor.GetOriginalInstructions(initializer))
                if ((instruction.opcode == OpCodes.Stsfld || instruction.opcode == OpCodes.Ldsfld || instruction.opcode == OpCodes.Ldsflda)
                    && instruction.operand is FieldInfo { IsStatic: true } field && field.DeclaringType == type)
                    return true;
            return false;
        }
    }
}
