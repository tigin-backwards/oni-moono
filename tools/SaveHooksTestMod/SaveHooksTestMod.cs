using HarmonyLib;
using KMod;
using KSerialization;

namespace SaveHooksTestMod
{
    /// Two ways mods change what a save holds, each on a building's typed name:
    /// - a prefix that hides a value while its object is written and a postfix that puts it back,
    ///   as Festive Halloween Spices does with its spices, so that a save loads without the mod:
    ///   "hide me" is saved as "hidden";
    /// - a prefix on the write of each value (Fast Save's place): "swap me" is saved as "swapped".
    public sealed class Mod : UserMod2
    {
        public override void OnLoad(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(SerializationTemplate), nameof(SerializationTemplate.SerializeData)),
                prefix: new HarmonyMethod(typeof(Mod), nameof(Hide)), postfix: new HarmonyMethod(typeof(Mod), nameof(Show)));
            harmony.Patch(AccessTools.Method(typeof(Helper), nameof(Helper.WriteValue)), prefix: new HarmonyMethod(typeof(Mod), nameof(Swap)));
            Debug.Log("[SaveHooksTestMod] patched");
        }

        static void Hide(object __0, out bool __state)
        {
            __state = __0 is UserNameable { savedName: "hide me" };
            if (__state) ((UserNameable)__0).savedName = "hidden";
        }

        static void Show(object __0, bool __state)
        {
            if (__state) ((UserNameable)__0).savedName = "hide me";
        }

        static void Swap(ref object __2)
        {
            if (__2 is string s && s == "swap me") __2 = "swapped";
        }
    }
}
