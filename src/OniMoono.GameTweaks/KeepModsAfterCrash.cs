using System;
using HarmonyLib;
using KMod;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Game tweak `keep-mods-after-crash` (off by default; docs/tweaks/keep-mods-after-crash.md):
    /// the game no longer turns mods off by itself after a crash or a failed load.
    ///
    /// The crash dialog (ReportErrorDialog.BuildModsList) calls KMod.Manager.EnableMod(label,
    /// false) on each mod it blames (foundInStackTrace) but Dev mods, before the player sees
    /// the list. While BuildModsList runs, that call is skipped: the list still shows the mods
    /// blamed in red, each switched on, and its switches still turn a mod off or on when the
    /// player clicks them (EnableMod from a click, outside BuildModsList).
    ///
    /// KMod.Manager.Load calls Mod.SetCrashed on each enabled mod whose content did not all
    /// load, which counts a crash (crash_count, persisted in mods.json) and turns the mod off;
    /// the game then saves mods.json. While Load runs, SetCrashed is skipped: the mod stays on,
    /// nothing is counted or saved, and Load still logs "Failed to load mod" and adds the load
    /// error event, so the mods' error dialog after start-up names the mod as before.
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Void ReportErrorDialog::BuildModsList()")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Boolean KMod.Manager::EnableMod(KMod.Label,System.Boolean,System.Object)", "7a54ec026b2e2f66 linux-744825 linux-763796 linux-764025 linux-764961 linux-766087 linux-766861 win-744825 win-763796 win-764025 win-764961 win-766087 win-766861", "3b2add8b357af36b linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Void KMod.Manager::Load(KMod.Content)")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void KMod.Mod::SetCrashed()", "bb6da12fcb26d18b linux-744825 linux-763796 linux-764025 linux-764961 linux-766087 linux-766861 win-744825 win-763796 win-764025 win-764961 win-766087 win-766861", "54c123bf69d4d041 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    public static class KeepModsAfterCrash
    {
        public const string Name = "keep-mods-after-crash";

        static bool inModsList, inLoad;

        public static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(ReportErrorDialog), nameof(ReportErrorDialog.BuildModsList)),
                prefix: new HarmonyMethod(typeof(KeepModsAfterCrash), nameof(BeforeModsList)), finalizer: new HarmonyMethod(typeof(KeepModsAfterCrash), nameof(AfterModsList)));
            harmony.Patch(AccessTools.Method(typeof(Manager), nameof(Manager.EnableMod)), prefix: new HarmonyMethod(typeof(KeepModsAfterCrash), nameof(EnableMod)));
            harmony.Patch(AccessTools.Method(typeof(Manager), nameof(Manager.Load)),
                prefix: new HarmonyMethod(typeof(KeepModsAfterCrash), nameof(BeforeLoad)), finalizer: new HarmonyMethod(typeof(KeepModsAfterCrash), nameof(AfterLoad)));
            harmony.Patch(AccessTools.Method(typeof(Mod), nameof(Mod.SetCrashed)), prefix: new HarmonyMethod(typeof(KeepModsAfterCrash), nameof(SetCrashed)));
        }

        static void BeforeModsList() => inModsList = true;

        static Exception AfterModsList(Exception __exception)
        {
            inModsList = false;
            return __exception;
        }

        static bool EnableMod(Label id, bool enabled, object caller)
        {
            if (!inModsList || enabled || !(caller is ReportErrorDialog)) return true;
            Log($"{id.title}: left on after the crash (the crash dialog blames it)");
            return false;
        }

        static void BeforeLoad() => inLoad = true;

        static Exception AfterLoad(Exception __exception)
        {
            inLoad = false;
            return __exception;
        }

        static bool SetCrashed(Mod __instance)
        {
            if (!inLoad) return true;
            Log($"{__instance.title}: left on after its failed load");
            return false;
        }

        static void Log(string line) => global::Debug.Log($"[engine] {Name}: {line}");
    }
}
