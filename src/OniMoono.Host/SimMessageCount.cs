using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Cecil = Mono.Cecil;
using Cil = Mono.Cecil.Cil;

namespace OniMoono.Host
{
    /// The load-time half of `paused-sim` (OniMoono.GameTweaks.PausedSim), run in
    /// MonoConversions' pass over the game's Assembly-CSharp: a count of the messages the game
    /// and mods send the sim. Every message goes to SimDLL through two P/Invokes of `Sim`,
    /// SIM_HandleMessage and SIM_HandleMessages, called from some fifty methods and from mods.
    /// Each becomes a method of the same name and signature that counts the message (Note) and
    /// calls the P/Invoke, now `<NAME>native`, so no caller changes. (Harmony cannot patch a
    /// P/Invoke that returns a value, and patching the callers took about 170 ms of a start on
    /// Windows.) A mod that declares its own P/Invoke of SimDLL is not counted.
    public static class SimMessageCount
    {
        /// The tweak's switch (Program sets it before any assembly loads).
        internal static bool Enabled { get; set; }

        internal static readonly string[] Entries = ["SIM_HandleMessage", "SIM_HandleMessages"];

        /// The P/Invoke behind `entry` in a rewritten Assembly-CSharp.
        internal static string NativeName(string entry) => $"<{entry}>native";

        /// SimMessageHashes' values for what Game.UnsafeSim200ms sends on every call.
        internal const int PrepareGameData = 1078620451, NewGameFrame = -775326397, SetDebugProperties = -1683118492;

        /// The messages sent so far but those every call of the sim sends. Only whether it
        /// changed is read, so a lost increment between threads does not matter.
        public static int Sent;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Note(int message)
        {
            if (message is not (PrepareGameData or NewGameFrame or SetDebugProperties)) Sent++;
        }

        internal static bool MayTouch(string path) => Path.GetFileName(path).Equals("Assembly-CSharp.dll", StringComparison.OrdinalIgnoreCase);

        /// Rewrites `Sim`'s two entry points; returns how many (0 when either is not the P/Invoke
        /// expected: the module is left as it is, and the tweak stays off).
        [RunsRarely("as an assembly loads")]
        internal static int RewriteModule(Cecil.ModuleDefinition module)
        {
            if (module.GetType("Sim") is not { } sim) return 0;
            var methods = Entries.Select(name => sim.Methods.Where(m => m.Name == name).ToArray()).ToArray();
            if (!methods.All(found => found is [{ IsPInvokeImpl: true, IsStatic: true } m] && m.Parameters.Count > 0
                                      && m.Parameters[0].ParameterType.MetadataType == Cecil.MetadataType.Int32)) return 0;
            var note = module.ImportReference(typeof(SimMessageCount).GetMethod(nameof(Note))!);
            foreach (var found in methods)
            {
                var method = found[0];
                var native = new Cecil.MethodDefinition(NativeName(method.Name), method.Attributes, method.ReturnType)
                {
                    ImplAttributes = method.ImplAttributes,
                    PInvokeInfo = new Cecil.PInvokeInfo(method.PInvokeInfo.Attributes, method.PInvokeInfo.EntryPoint, method.PInvokeInfo.Module),
                };
                foreach (var p in method.Parameters) native.Parameters.Add(new Cecil.ParameterDefinition(p.Name, p.Attributes, p.ParameterType) { MarshalInfo = p.MarshalInfo });
                sim.Methods.Add(native);
                method.PInvokeInfo = null;
                method.IsPInvokeImpl = false;
                method.ImplAttributes = Cecil.MethodImplAttributes.IL | Cecil.MethodImplAttributes.Managed;
                method.Body = new Cil.MethodBody(method);
                var il = method.Body.GetILProcessor();
                il.Emit(Cil.OpCodes.Ldarg_0);
                il.Emit(Cil.OpCodes.Call, note);
                foreach (var p in method.Parameters) il.Emit(Cil.OpCodes.Ldarg, p);
                il.Emit(Cil.OpCodes.Call, native);
                il.Emit(Cil.OpCodes.Ret);
            }
            return methods.Length;
        }
    }
}
