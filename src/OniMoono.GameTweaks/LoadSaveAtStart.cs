using System;
using HarmonyLib;
using OniMoono.Tweaks;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    /// Not a Moono Tweaks row: the launcher's Continue and Load (docs/LAUNCHER.md, "Continue and
    /// Load"), installed only for a start with `--load-save PATH`. On the main menu's first spawn
    /// it sets the key the game's own restarts set, KPlayerPrefs' AutoResumeSaveFile, so
    /// MainMenu.OnSpawn goes on to ResumeGame: SaveLoader.SetActiveSaveFilePath and
    /// LoadingOverlay.Load(SaveLoader.LoadScene), as the Resume button and the Load screen load.
    /// A save that doesn't load ends as the game's own failed load does, on the main menu. Once:
    /// a later trip to the main menu stays there.
    ///
    /// The key is set in memory only (KPlayerPrefs.SetString would write kplayerprefs.yaml, and
    /// ResumeGame's DeleteKey doesn't): a start that fails or crashes before the main menu, or
    /// during the load, leaves no key behind to load that save on a later start. The postfix
    /// drops it, if still there, and writes the file (a few KB) in case something wrote it in between.
    [GameMember(GameUse.Prefix | GameUse.Postfix, "System.Void MainMenu::OnSpawn()")]
    public static class LoadSaveAtStart
    {
        public const string Name = "load-save-at-start";
        /// The save to load; the host sets it before the install (Options.LoadSave).
        public static string Path;
        static bool done, set;
        const string Key = "AutoResumeSaveFile";

        public static void Install(Harmony harmony)
        {
            var target = AccessTools.Method(typeof(MainMenu), "OnSpawn") ?? throw new MissingMethodException("MainMenu", "OnSpawn");
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(LoadSaveAtStart), nameof(OnSpawn)), postfix: new HarmonyMethod(typeof(LoadSaveAtStart), nameof(AfterSpawn)));
        }

        static void OnSpawn()
        {
            if (done || string.IsNullOrEmpty(Path)) return;
            done = true;
            if (!System.IO.File.Exists(Path))
            {
                Debug.LogWarning($"[Moono] {Name}: {Path} isn't there: the main menu");
                return;
            }
            Debug.Log($"[Moono] {Name}: loading {Path} (the launcher's choice)");
            KPlayerPrefs.instance.strings[Key] = Path;
            set = true;
        }

        static void AfterSpawn()
        {
            if (!set) return;
            set = false;
            // ResumeGame took the key; were it still there (or written while it was), it goes now.
            KPlayerPrefs.instance.strings.Remove(Key);
            KPlayerPrefs.Save();
        }
    }
}
