using System;
using HarmonyLib;
using OniMoono.Tweaks;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fix-dig-marker-memory` (Bug fixes, on by default; docs/tweaks/fix-dig-marker-memory.md).
    /// A dig order's marker made a new copy of its material each time the game checked the cell
    /// again, and never destroyed the old one, in the original game as in Moono: memory grew for
    /// as long as a dig order waited under sand, regolith, mud or anything else that can fall.
    ///
    /// Diggable.OnSolidChanged sets the marker's renderer to one of its shared materials (one per
    /// hardness), then UpdateColor reads `childRenderer.material` to color it. Reading `material`
    /// after the shared material was assigned copies it (Unity's documented behavior), and the copy
    /// the renderer held before is left to no one: Unity frees neither on its own, nor when the
    /// marker goes. While an unstable cell lies above the order, PeriodicUnstableFallingRecheck
    /// calls OnSolidChanged again every 2 game seconds, so each such order leaves a copy every 2
    /// seconds (a late colony with a few hundred of them: about 270 a game second, several GB an
    /// hour).
    ///
    /// The tweak destroys the copy a marker drops: before OnSolidChanged it notes the renderer's
    /// material, after it, when the renderer holds another one and the noted one is a copy
    /// ("(Instance)", none of the marker's shared materials), that copy is destroyed; when the
    /// marker is cleaned up, so is its last copy. The renderer keeps the copy the game just made,
    /// with the color it set, so the markers look as before.
    [GameMember(GameUse.Prefix | GameUse.Postfix, "System.Void Diggable::OnSolidChanged(System.Object)")]
    [GameMember(GameUse.Postfix, "System.Void Diggable::OnCleanUp()")]
    [GameMember(GameUse.Uses, "UnityEngine.MeshRenderer Diggable::childRenderer")]
    [GameMember(GameUse.Uses, "UnityEngine.Material[] Diggable::materials")]
    public static class DigMarkerMaterials
    {
        public const string Name = "fix-dig-marker-memory";
        const string InstanceSuffix = " (Instance)";

        static AccessTools.FieldRef<Diggable, MeshRenderer> childRenderer;

        /// For tests: the copies destroyed so far.
        public static long Destroyed { get; private set; }

        public static void Install(Harmony harmony)
        {
            var field = AccessTools.Field(typeof(Diggable), "childRenderer");
            var solidChanged = AccessTools.Method(typeof(Diggable), "OnSolidChanged", new[] { typeof(object) });
            var cleanUp = AccessTools.Method(typeof(Diggable), "OnCleanUp");
            if (field?.FieldType != typeof(MeshRenderer) || solidChanged == null || cleanUp == null)
                throw new InvalidOperationException($"{Name}: this build's Diggable is not the one it fixes");
            childRenderer = AccessTools.FieldRefAccess<Diggable, MeshRenderer>(field);
            harmony.Patch(solidChanged, prefix: new HarmonyMethod(typeof(DigMarkerMaterials), nameof(Before)), postfix: new HarmonyMethod(typeof(DigMarkerMaterials), nameof(After)));
            harmony.Patch(cleanUp, postfix: new HarmonyMethod(typeof(DigMarkerMaterials), nameof(CleanedUp)));
        }

        static void Before(Diggable __instance, out Material __state)
        {
            var renderer = __instance != null ? childRenderer(__instance) : null;
            __state = renderer != null ? renderer.sharedMaterial : null;
        }

        static void After(Diggable __instance, Material __state)
        {
            if (__state == null || __instance == null) return;
            var renderer = childRenderer(__instance);
            if (renderer != null && renderer.sharedMaterial == __state) return;
            DestroyCopy(__instance, __state);
        }

        static void CleanedUp(Diggable __instance)
        {
            var renderer = __instance != null ? childRenderer(__instance) : null;
            if (renderer != null) DestroyCopy(__instance, renderer.sharedMaterial);
        }

        /// Destroys MATERIAL when it is a copy made for the marker: not one of its shared materials.
        static void DestroyCopy(Diggable marker, Material material)
        {
            if (material == null || !material.name.EndsWith(InstanceSuffix, StringComparison.Ordinal)) return;
            var shared = marker.materials;
            if (shared != null)
                foreach (var m in shared)
                    if (m == material) return;
            UnityEngine.Object.Destroy(material);
            Destroyed++;
        }
    }
}
