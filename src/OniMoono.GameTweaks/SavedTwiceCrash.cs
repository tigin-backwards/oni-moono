using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fix-saved-twice-crash` (Bug fixes, on by default;
    /// docs/tweaks/fix-saved-twice-crash.md). Issue #242.
    ///
    /// An item held in two places at once is written to the save twice, both times with its
    /// InstanceID. KPrefabIDTracker keeps the one loaded last for that ID, and a state machine
    /// restores the object it belongs to (masterTarget) by ID, so the first copy's machines get
    /// the second copy. When the second is destroyed, the first one's masterTarget becomes null,
    /// and the next action that uses it throws: a fresh food item that is eaten, used in a recipe
    /// or goes stale (Rottable).
    ///
    /// While the tweak restores an object's state machine, the object's ID means the object
    /// itself. Everything else that looks up the ID gets what it got before.
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Boolean StateMachineController::Restore(StateMachine/Instance)")]
    [GameMember(GameUse.Uses, "System.Collections.Generic.Dictionary`2<System.Int32,KPrefabID> KPrefabIDTracker::prefabIdMap")]
    public static class SavedTwiceCrash
    {
        public const string Name = "fix-saved-twice-crash";

        public static void Install(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(StateMachineController), nameof(StateMachineController.Restore)),
                prefix: new HarmonyMethod(typeof(SavedTwiceCrash), nameof(Restoring)),
                finalizer: new HarmonyMethod(typeof(SavedTwiceCrash), nameof(Restored)));

        /// OTHER: the object the tracker has for this one's ID, when that is another object.
        static void Restoring(StateMachineController __instance, StateMachine.Instance smi, out KPrefabID __state)
        {
            __state = null;
            // The other kinds save no parameters.
            if (smi.GetStateMachine().serializable is not (StateMachine.SerializeType.ParamsOnly or StateMachine.SerializeType.Both_DEPRECATED)) return;
            var own = __instance.GetComponent<KPrefabID>();
            if (own == null || own.InstanceID == KPrefabID.InvalidInstanceID) return;
            var byId = KPrefabIDTracker.Get().prefabIdMap;
            if (!byId.TryGetValue(own.InstanceID, out var other) || ReferenceEquals(other, own)) return;
            __state = other;
            byId[own.InstanceID] = own;
        }

        static void Restored(KPrefabID __state)
        {
            // Restoring can enter a state that destroys the other object.
            if (__state is not null && __state != null) KPrefabIDTracker.Get().prefabIdMap[__state.InstanceID] = __state;
        }
    }
}
