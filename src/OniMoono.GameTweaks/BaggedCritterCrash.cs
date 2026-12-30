using HarmonyLib;
using KSerialization;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fix-bagged-critter-crash` (Bug fixes, on by default;
    /// docs/tweaks/fix-bagged-critter-crash.md). Found with the save of issue #242.
    ///
    /// A load keeps each saved state machine's data until a state machine of its type starts on
    /// the object, which reads it. A critter's errands start their state machines later, and
    /// being bagged is the critter errand whose data is saved. The data's layout comes from the
    /// save's type list, which SaveLoader.Save clears (Manager.Clear). When the errand first
    /// starts after a save, StateMachineSerializer.Entry.Restore finds no layout, doesn't read
    /// the fields that come first and reads the rest from the wrong place: the game crashes with
    /// an IndexOutOfRangeException.
    ///
    /// With no type list left, data that begins with fields can't be read: the tweak leaves it,
    /// and the errand starts as one that was never saved. Data without fields is read as before.
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Boolean StateMachineSerializer/Entry::Restore(StateMachine/Instance)", "37f724da109d65fa linux-744825 linux-763796 linux-764025 linux-764961 linux-766087 linux-766861 win-744825 win-763796 win-764025 win-764961 win-766087 win-766861", "9b6fb6dd283c4e1b linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.Dictionary`2<System.String,KSerialization.DeserializationTemplate> KSerialization.Manager::deserializationTemplatesByTypeName")]
    [GameMember(GameUse.Uses, "KSerialization.SerializationTemplate KSerialization.Manager::GetSerializationTemplate(System.Type)")]
    public static class BaggedCritterCrash
    {
        public const string Name = "fix-bagged-critter-crash";

        public static void Install(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(StateMachineSerializer.Entry), nameof(StateMachineSerializer.Entry.Restore)),
                prefix: new HarmonyMethod(typeof(BaggedCritterCrash), nameof(Restore)));

        static bool Restore(StateMachine.Instance smi, ref bool __result)
        {
            if (Manager.deserializationTemplatesByTypeName.Count > 0) return true;
            var fields = Manager.GetSerializationTemplate(smi.GetType());
            if (fields.serializableFields.Count == 0 && fields.serializableProperties.Count == 0) return true;
            __result = false;
            return false;
        }
    }
}
