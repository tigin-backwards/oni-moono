using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.Host
{
    /// ARCHITECTURE D72. Assembly.GetTypes lists an assembly's types in its TypeDef table's order,
    /// on Mono and on CoreCLR alike (mono_module_get_types walks the rows; the C# compiler writes
    /// every top-level type, then the nested ones). Cecil writes a type's nested types right
    /// after it, so every assembly the host rewrites as it loads (a mod's for MonoStackOverflow,
    /// MonoConversions and the other passes, the game's for exact-worldgen) listed its types in
    /// another order than the file. Harmony's PatchAll applies a mod's patch classes in that
    /// order: Colony Cuisine (3799038247) on U60 patched its nested FoodPresentationV2+
    /// FoodDescriptorPatch before FoodSelectionV2 here, and refused to start on another of its
    /// patches than in the original. The order of each rewritten file's types is recorded as it
    /// loads, and a postfix on CoreLib's RuntimeModule.GetTypes() and GetDefinedTypes() and on
    /// Assembly.GetTypes and DefinedTypes, which call them, puts such an assembly's types back in it; types
    /// the rewrite added come last. A ReflectionTypeLoadException's Types are put back in order
    /// too, its nulls last. An assembly loaded as its file is left as it is.
    [RunsRarely("as an assembly loads")]
    internal static class MonoTypeOrder
    {
        static Harmony harmony = null!;
        /// A rewritten assembly → its file's type names in TypeDef order, then (once asked) each
        /// of its types' place in that order.
        static readonly ConditionalWeakTable<Assembly, Order> orders = new();

        sealed class Order(Dictionary<string, int> byName)
        {
            public readonly Dictionary<string, int> ByName = byName;
            public readonly Dictionary<Type, int> ByType = new();
        }

        [NameLookupReviewed("CoreLib's RuntimeModule and RuntimeAssembly members, not the game's; checked by --check-types")]
        public static void Install()
        {
            if (harmony != null) return;
            harmony = new Harmony("OniMoono.Host.MonoTypeOrder");
            var runtimeModule = typeof(object).Module.GetType();
            var runtimeAssembly = typeof(object).Assembly.GetType();
            var getTypes = runtimeModule.GetMethod(nameof(Module.GetTypes), BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, Type.EmptyTypes)
                ?? throw new MissingMethodException(runtimeModule.FullName, nameof(Module.GetTypes));
            var getDefinedTypes = runtimeModule.GetMethod("GetDefinedTypes", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly, Type.EmptyTypes)
                ?? throw new MissingMethodException(runtimeModule.FullName, "GetDefinedTypes");
            harmony.Patch(getTypes, postfix: new HarmonyMethod(typeof(MonoTypeOrder), nameof(Listed)), finalizer: new HarmonyMethod(typeof(MonoTypeOrder), nameof(Failed)));
            harmony.Patch(getDefinedTypes, postfix: new HarmonyMethod(typeof(MonoTypeOrder), nameof(Listed)), finalizer: new HarmonyMethod(typeof(MonoTypeOrder), nameof(Failed)));
            // And their callers, which the JIT may have compiled with RuntimeModule's methods
            // inlined before these patches (Assembly.GetTypes' virtual call of Module.GetTypes,
            // devirtualized at its tier-up): whether it had depends on how often start-up called
            // it, and the Release host's check-types then sometimes listed Cecil's order. A patch
            // of each detours whatever code it has.
            var assemblyGetTypes = typeof(Assembly).GetMethod(nameof(Assembly.GetTypes), BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, Type.EmptyTypes)
                ?? throw new MissingMethodException(nameof(Assembly), nameof(Assembly.GetTypes));
            var definedTypes = runtimeAssembly.GetProperty(nameof(Assembly.DefinedTypes), BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)?.GetMethod
                ?? throw new MissingMethodException(runtimeAssembly.FullName, nameof(Assembly.DefinedTypes));
            harmony.Patch(assemblyGetTypes, postfix: new HarmonyMethod(typeof(MonoTypeOrder), nameof(AssemblyListed)), finalizer: new HarmonyMethod(typeof(MonoTypeOrder), nameof(AssemblyFailed)));
            harmony.Patch(definedTypes, postfix: new HarmonyMethod(typeof(MonoTypeOrder), nameof(AssemblyListed)));
        }

        /// `assembly`, loaded from `rewritten`, a rewrite of `file`: its types are listed in the
        /// file's order when the rewrite moved them.
        public static void Record(Assembly assembly, byte[] file, byte[] rewritten)
        {
            List<string> before, after;
            try
            {
                before = Names(file);
                after = Names(rewritten);
            }
            catch (BadImageFormatException)
            {
                return;
            }
            if (before.Count == after.Count && before.SequenceEqual(after)) return;
            var byName = new Dictionary<string, int>(before.Count, StringComparer.Ordinal);
            for (int i = 0; i < before.Count; i++) byName.TryAdd(before[i], i);
            orders.AddOrUpdate(assembly, new Order(byName));
        }

        /// An image's type names in TypeDef order, as Type.FullName spells them, <Module> left out.
        /// A type nested in <Module> is named as ModuleNestedTypes leaves it, a top-level type.
        internal static List<string> Names(byte[] image)
        {
            using var pe = new PEReader(new MemoryStream(image, writable: false));
            var md = pe.GetMetadataReader();
            var names = new List<string>(md.TypeDefinitions.Count);
            var cache = new Dictionary<TypeDefinitionHandle, string>();
            string Name(TypeDefinitionHandle h)
            {
                if (cache.TryGetValue(h, out var known)) return known;
                var t = md.GetTypeDefinition(h);
                var declaring = t.GetDeclaringType();
                string name;
                if (declaring.IsNil)
                {
                    var ns = md.GetString(t.Namespace);
                    name = ns.Length == 0 ? md.GetString(t.Name) : ns + "." + md.GetString(t.Name);
                }
                else
                {
                    var outer = MetadataTokens.GetRowNumber(declaring) == 1 ? null : Name(declaring);
                    name = outer == null ? md.GetString(t.Name) : outer + "+" + md.GetString(t.Name);
                }
                cache[h] = name;
                return name;
            }
            foreach (var h in md.TypeDefinitions)
                if (MetadataTokens.GetRowNumber(h) != 1) names.Add(Name(h));
            return names;
        }

        static void Listed(Module __instance, Type[] __result)
        {
            if (__result != null && __result.Length > 1 && orders.TryGetValue(__instance.Assembly, out var order)) Sort(__result, order);
        }

        static void AssemblyListed(Assembly __instance, object __result)
        {
            if (__result is Type?[] { Length: > 1 } types && orders.TryGetValue(__instance, out var order)) Sort(types, order);
        }

        static Exception? AssemblyFailed(Assembly __instance, Exception? __exception)
        {
            if (__exception is ReflectionTypeLoadException { Types: { Length: > 1 } types } && orders.TryGetValue(__instance, out var order)) Sort(types, order);
            return __exception;
        }

        static Exception? Failed(Module __instance, Exception? __exception)
        {
            if (__exception is ReflectionTypeLoadException { Types: { Length: > 1 } types } && orders.TryGetValue(__instance.Assembly, out var order)) Sort(types, order);
            return __exception;
        }

        /// Sorts `types` in place by their place in the file, those the file lacks after it (in
        /// their order), nulls last.
        static void Sort(Type?[] types, Order order)
        {
            var keys = new long[types.Length];
            lock (order)
                for (int i = 0; i < types.Length; i++)
                {
                    var t = types[i];
                    long rank;
                    if (t == null) rank = (long)int.MaxValue + 1;
                    else if (!order.ByType.TryGetValue(t, out var known))
                    {
                        var name = t.FullName;
                        rank = order.ByType[t] = name != null && order.ByName.TryGetValue(name, out var place) ? place : int.MaxValue;
                    }
                    else rank = known;
                    keys[i] = rank << 31 | (uint)i;  // stable: ties keep their order
                }
            Array.Sort(keys, types);
        }
    }
}
