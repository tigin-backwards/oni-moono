using System;
using System.Collections.Generic;
using System.Reflection;

namespace OniMoono.GameTweaks
{
    /// A tweak's stand-down for the session: the tweak asks On from the code it patches, which
    /// looks for another owner's patch of the methods it guards (ForeignPatches) at the first call
    /// and every `every` calls after it, as mods may patch late. Found once, the tweak stays off,
    /// with a log line that names the patch.
    internal sealed class StandAside
    {
        readonly string name;
        readonly Func<IEnumerable<MethodBase>> guarded;
        readonly Func<MethodBase, ProbeRepairPolicy.GuardedKinds> kindsOf;
        readonly int every;
        MethodBase[] methods;
        int left;

        /// The patch the tweak is off for, or null while it is on.
        public string Why { get; private set; }

        public StandAside(string name, int every, Func<IEnumerable<MethodBase>> guarded, Func<MethodBase, ProbeRepairPolicy.GuardedKinds> kindsOf = null)
        {
            this.name = name;
            this.every = every;
            this.guarded = guarded;
            this.kindsOf = kindsOf;
        }

        /// Whether the tweak is off.
        public bool On => Why != null || (--left < 0 && Look());

        [RunsRarely("at the first call, and every few thousand after it")]
        bool Look()
        {
            left = every;
            methods ??= new List<MethodBase>(guarded()).ToArray();
            Why = ForeignPatches.Find(methods, kindsOf);
            if (Why == null) return false;
            global::Debug.Log($"{name}: off ({Why})");
            return true;
        }
    }
}
