using System;
using System.Reflection;
using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fix-duplicant-atlases` (Bug fixes, on by default; docs/tweaks/fix-duplicant-atlases.md). A Duplicant
    /// whose drawing needs more than 13 atlas textures (a hat, outfit pieces, a mod's face or hair
    /// parts and the atlas of the animation it plays, such as a Bionic Duplicant's
    /// `anim_bionic_absorb`) shows solid red boxes on parts of its body, in the original game too.
    /// KAnimBatchManager.MaxAtlasesByMaterialType gives the Duplicants' material 13 atlases;
    /// KAnimBatch.AtlasList.Apply leaves the textures past them out of the draw ("Atlas overflow"
    /// in Player.log), and `Klei/BatchedAnimationHuman` draws a symbol whose atlas it was not given
    /// in red.
    ///
    /// Where the renderer draws that shader from 16 atlases (the engine's
    /// RenderDevice.MaxHumanAtlases: each renderer edits its shipped programs, HumanAtlases), the
    /// tweak raises the Duplicants' entry to 16 when the game makes its animation batch manager,
    /// before a batch or a symbol override controller copies it (KAnimBatch's constructor and
    /// Reset, SymbolOverrideController.OnPrefabInit). The game names 16 atlases already
    /// (KAnimBatchManager.AtlasNames). Where the device's programs are of another shape, or its
    /// limits leave no room, it draws 13 and the entry stays 13. The device decides when first
    /// asked, here at the manager's first making: the game's shaders are loaded by then.
    [GameMember(GameUse.Postfix, "System.Void KAnimBatchManager::CreateInstance()")]
    [GameMember(GameUse.Uses, "System.Int32[] KAnimBatchManager::MaxAtlasesByMaterialType")]
    [GameMember(GameUse.Uses, "System.Int32[] KAnimBatchManager::AtlasNames")]
    public static class DuplicantAtlases
    {
        public const string Name = "fix-duplicant-atlases";

        /// The Duplicants' entry of MaxAtlasesByMaterialType in the original.
        const int OriginalAtlases = 13;

        /// The atlases the renderer's Duplicant program reads, -1 until the first manager is made.
        static int atlases = -1;

        public static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(KAnimBatchManager), nameof(KAnimBatchManager.CreateInstance)), postfix: new HarmonyMethod(typeof(DuplicantAtlases), nameof(Created)));
        }

        /// The engine's RenderDevice.MaxHumanAtlases for the device the player opened (0 when the
        /// engine has none).
        [NameLookupReviewed("The engine's GraphicsDevice.Current.MaxHumanAtlases, not the game's")]
        static int DeviceAtlases()
        {
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic;
            var devices = Type.GetType("OniMoono.Engine.Rendering.GraphicsDevice, OniMoono.UnityEngine", false);
            var device = devices?.GetProperty("Current", any | BindingFlags.Static)?.GetValue(null);
            return device?.GetType().GetProperty("MaxHumanAtlases", any | BindingFlags.Instance)?.GetValue(device) is int n ? n : 0;
        }

        /// Each time the game makes the manager (Global.Awake, Assets.LoadAnims): the entry raised
        /// to the device's count, never past the atlases the game names, never lowered.
        static void Created()
        {
            if (atlases < 0)
            {
                atlases = DeviceAtlases();
                if (atlases <= OriginalAtlases) global::Debug.Log($"{Name}: Duplicants keep the game's {OriginalAtlases} atlases (the renderer draws no more)");
            }
            var max = KAnimBatchManager.MaxAtlasesByMaterialType;
            int human = (int)KAnimBatchGroup.MaterialType.Human;
            int raised = Math.Min(atlases, KAnimBatchManager.AtlasNames.Length);
            if (max[human] >= raised) return;
            global::Debug.Log($"{Name}: Duplicants are drawn from up to {raised} atlases (the game's {max[human]})");
            max[human] = raised;
        }
    }
}
