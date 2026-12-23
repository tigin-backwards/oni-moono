using System;
using HarmonyLib;
using KMod;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// `mod-safe-mode`, the Mod Safe Mode row turned off (docs/tweaks/mod-safe-mode.md):
    /// the game starts with its mods after a start that did not finish loading them.
    ///
    /// KMod.Manager.LoadModDBAndInitialize enters mod safe mode (no mod but translations loads)
    /// when mods.json says the last start's mod loading never finished (mod_load_in_progress),
    /// unless the player prefs' DisableAutoModSafeMode is set, the game's own switch for it.
    /// While LoadModDBAndInitialize runs, KPlayerPrefs.GetInt answers 1 for that key: the game
    /// takes its own path for the switch, and the player's prefs are not written.
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Void KMod.Manager::LoadModDBAndInitialize()")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Int32 KPlayerPrefs::GetInt(System.String,System.Int32)", "d2c6349f9f742c53 linux-744825 linux-763796 linux-764025 linux-764961 linux-766087 linux-766861 win-744825 win-763796 win-764025 win-764961 win-766087 win-766861", "065f28a0727701b4 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    public static class NoModSafeMode
    {
        public const string Name = "mod-safe-mode";

        static bool inModDb;

        public static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(Manager), nameof(Manager.LoadModDBAndInitialize)),
                prefix: new HarmonyMethod(typeof(NoModSafeMode), nameof(Before)), finalizer: new HarmonyMethod(typeof(NoModSafeMode), nameof(After)));
            harmony.Patch(AccessTools.Method(typeof(KPlayerPrefs), nameof(KPlayerPrefs.GetInt), new[] { typeof(string), typeof(int) }),
                prefix: new HarmonyMethod(typeof(NoModSafeMode), nameof(GetInt)));
        }

        static void Before() => inModDb = true;

        static Exception After(Exception __exception)
        {
            inModDb = false;
            return __exception;
        }

        static bool GetInt(string key, ref int __result)
        {
            if (!inModDb || key != Manager.DisableAutoModSafeModeKey) return true;
            __result = 1;
            global::Debug.Log($"[engine] {Name}: off, the game's DisableAutoModSafeMode switch reads on");
            return false;
        }
    }
}
