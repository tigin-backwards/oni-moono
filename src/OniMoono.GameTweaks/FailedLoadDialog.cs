using System;
using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using OniMoono.Tweaks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OniMoono.GameTweaks
{
    /// Always on (not a Moono Tweaks row), #150: a save that fails to load after the sim started
    /// leaves the player on the main menu with a dialog naming what is missing, instead of
    /// closing the game.
    ///
    /// In the original, the load's first error (an exception deserializing an object whose mod
    /// is gone) reaches KCrashReporter.HandleLog during SaveLoader.OnSpawn, which opens its error
    /// screen (ReportErrorDialog) in the game scene. OnSpawn then asks App for the frontend
    /// (mustRestartOnFail), the scene change destroys that screen, and its OnDestroy quits the
    /// game (KCrashReporter.terminateOnError): the game closes right after the main menu loads,
    /// with no explanation.
    ///
    /// Here, while SaveLoader.OnSpawn runs, the Error and Exception logs HandleLog would act on
    /// are held back (Unity's log still writes them to Player.log first, as always). When OnSpawn
    /// ends with the save loaded, or with a failure that starts a new game from the world-gen
    /// file, they go through HandleLog as they came, in the same frame, so the error screen opens
    /// as in the original. When it ends with the failure whose frontend follows
    /// (mustRestartOnFail with the save not loaded), they are dropped, and so is every Error and
    /// Exception until the next scene has loaded (the rest of the frame logs asserts and the game
    /// scene's teardown more): no error screen is made, and nothing quits the game. HandleLog's
    /// other work for those logs (pausing the game, the deferred error for a scene being loaded,
    /// the restart warning) is skipped with them. KCrashReporter.hasCrash is set only by
    /// ShowDialog's automated-test path, so the main menu's checks of it read false as before
    /// the load. Once the next scene has loaded, the game's error latches the broken colony set
    /// go back to their values before the load: StateMachine.Instance.error (one state machine's
    /// exception in that frame stops every state machine from then on, so the next colony's
    /// Duplicants would run without their monitors), JobManager.errorOccured and
    /// RestartWarning.ShouldWarn.
    ///
    /// The prefab IDs SaveManager.Load could not find (its "Could not find prefab 'X'" warnings
    /// through DebugUtil.LogWarningArgs in that OnSpawn) are kept. Once the main menu spawns
    /// (MainMenu.OnSpawn) it shows the game's confirm dialog, as KMod.Manager.Dialog makes it (on
    /// the global canvas, above the game's dialogs about the save's mods), with a title, the IDs
    /// (the first eight, then how many more) and an OK button that closes it. The intro stays
    /// centered; the list under it is left-aligned, one block in the middle (the message's rect
    /// is as wide as its widest line); an ID over 36 characters loses its middle to an ellipsis
    /// so that it does not wrap. The IDs are shown as the save names them: the names were the
    /// missing mod's strings. A failure with no missing prefab (a
    /// building of a missing mod's element: the element's name is not in the log) says the save
    /// may use things from mods that aren't enabled. The text is Moono's translations', from the
    /// game's string table (MoonoTweaksMenu.Localize adds them), English when the menu is off.
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Void SaveLoader::OnSpawn()")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void KCrashReporter::HandleLog(System.String,System.String,UnityEngine.LogType)", "813fbbe6a6653792 linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025", "7574297529c7dc10 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612", "f0a6d6889c052e79 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861")]
    [GameMember(GameUse.Prefix, "System.Void DebugUtil::LogWarningArgs(System.Object[])")]
    [GameMember(GameUse.Postfix, "System.Void MainMenu::OnSpawn()")]
    [GameMember(GameUse.Uses, "System.Boolean SaveLoader::mustRestartOnFail")]
    [GameMember(GameUse.Uses, "System.Boolean StateMachine/Instance::error")]
    [GameMember(GameUse.Uses, "System.Boolean JobManager::errorOccured")]
    [GameMember(GameUse.Uses, "System.Boolean RestartWarning::ShouldWarn")]
    public static class FailedLoadDialog
    {
        /// Set by the test hooks (ONI_TEST_FAILED_LOAD_IDS): more missing IDs to show, for the
        /// dialog's layout checks.
        internal static string[] TestExtraIds = new string[0];

        public const string Name = "failed-load-dialog";

        static AccessTools.FieldRef<SaveLoader, bool> mustRestartOnFail;
        static Action<KCrashReporter, string, string, LogType> handleLog;

        /// In SaveLoader.OnSpawn; after the failure, until the next scene has loaded; while the
        /// held logs go through HandleLog.
        static bool loading, failed, replaying;
        static readonly List<(KCrashReporter Reporter, string Message, string Stack, LogType Type)> held = new();
        static readonly List<string> missing = new();
        /// The game's latches as they were before the load: StateMachine.Instance.error (any state
        /// machine's exception stops every state machine from then on), JobManager.errorOccured and
        /// RestartWarning.ShouldWarn.
        static bool smErrorBefore, jobErrorBefore, warnBefore;
        /// The missing prefab IDs of the last failure, until the main menu shows them.
        static List<string> toShow;

        /// For tests (E2eDriver's state reads): the Error and Exception logs kept from the error
        /// screen after a failed load, and the dialogs shown.
        public static int Dropped, Shown;

        const int HeldMax = 64;

        public static void Install(Harmony harmony)
        {
            mustRestartOnFail = AccessTools.FieldRefAccess<SaveLoader, bool>("mustRestartOnFail");
            var log = AccessTools.Method(typeof(KCrashReporter), "HandleLog", new[] { typeof(string), typeof(string), typeof(LogType) })
                ?? throw new MissingMethodException(nameof(KCrashReporter), "HandleLog");
            handleLog = AccessTools.MethodDelegate<Action<KCrashReporter, string, string, LogType>>(log);
            harmony.Patch(AccessTools.Method(typeof(SaveLoader), "OnSpawn"),
                prefix: new HarmonyMethod(typeof(FailedLoadDialog), nameof(SpawnStarts)),
                finalizer: new HarmonyMethod(typeof(FailedLoadDialog), nameof(SpawnEnds)));
            harmony.Patch(log, prefix: new HarmonyMethod(typeof(FailedLoadDialog), nameof(BeforeLog)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(typeof(DebugUtil), nameof(DebugUtil.LogWarningArgs), new[] { typeof(object[]) }),
                prefix: new HarmonyMethod(typeof(FailedLoadDialog), nameof(BeforeWarning)));
            harmony.Patch(AccessTools.Method(typeof(MainMenu), "OnSpawn"),
                postfix: new HarmonyMethod(typeof(FailedLoadDialog), nameof(MenuSpawned)));
        }

        static void SpawnStarts()
        {
            loading = true;
            smErrorBefore = StateMachine.Instance.error;
            jobErrorBefore = JobManager.errorOccured;
            warnBefore = RestartWarning.ShouldWarn;
            lock (held)
            {
                held.Clear();
                missing.Clear();
            }
        }

        static void SpawnEnds(SaveLoader __instance)
        {
            loading = false;
            (KCrashReporter, string, string, LogType)[] replay;
            lock (held)
            {
                if (__instance != null && mustRestartOnFail(__instance) && !__instance.loadedFromSave)
                {
                    Dropped += held.Count;
                    held.Clear();
                    toShow = new List<string>(missing);
                    // For layout checks: more IDs, as if the save named them first.
                    toShow.InsertRange(0, TestExtraIds);
                    missing.Clear();
                    if (!failed)
                    {
                        failed = true;
                        SceneManager.sceneLoaded += SceneLoaded;
                    }
                    global::Debug.Log($"[Moono] failed load: back to the main menu without the error screen ({toShow.Count} missing prefabs)");
                    return;
                }
                replay = held.ToArray();
                held.Clear();
                missing.Clear();
            }
            replaying = true;
            try
            {
                foreach (var (reporter, message, stack, type) in replay)
                    if (reporter != null) handleLog(reporter, message, stack, type);
            }
            finally
            {
                replaying = false;
            }
        }

        /// The game scene is gone: what its broken colony latched goes with it. A state machine
        /// that threw in that frame (a loaded object whose data the missing mod made) would
        /// otherwise stop every state machine of the next colony loaded (Duplicants without their
        /// conversation, needs and chores monitors), as no one sets StateMachine.Instance.error
        /// back in the original, which quits instead.
        static void SceneLoaded(Scene scene, LoadSceneMode mode)
        {
            failed = false;
            SceneManager.sceneLoaded -= SceneLoaded;
            if (StateMachine.Instance.error != smErrorBefore || JobManager.errorOccured != jobErrorBefore || RestartWarning.ShouldWarn != warnBefore)
                global::Debug.Log($"[Moono] failed load: the game's error latches set back (state machines {StateMachine.Instance.error}, jobs {JobManager.errorOccured}, restart warning {RestartWarning.ShouldWarn})");
            StateMachine.Instance.error = smErrorBefore;
            JobManager.errorOccured = jobErrorBefore;
            RestartWarning.ShouldWarn = warnBefore;
        }

        /// False keeps an Error or Exception from HandleLog: held while OnSpawn runs, dropped after
        /// the failure.
        static bool BeforeLog(KCrashReporter __instance, string msg, string stack_trace, LogType type)
        {
            if (replaying || !(loading || failed)) return true;
            if (type != LogType.Error && type != LogType.Exception) return true;
            if (failed)
            {
                Dropped++;
                return false;
            }
            // HandleLog's own stack when Unity gives none (its StackTrace(5) skips itself and the
            // log's callers; this prefix is one more frame).
            if (string.IsNullOrEmpty(stack_trace)) stack_trace = new StackTrace(6, true).ToString();
            lock (held)
                if (held.Count < HeldMax) held.Add((__instance, msg, stack_trace, type));
            return false;
        }

        /// SaveManager.Load's "Could not find prefab 'X'" in OnSpawn: X is noted. (Klei's warnings
        /// go to the console, not through Unity's log and HandleLog.)
        static void BeforeWarning(object[] objs)
        {
            if (!loading || objs == null || objs.Length != 1 || !(objs[0] is string message)) return;
            if (FailedLoadList.PrefabOf(message) is { } id)
                lock (held)
                    if (!missing.Contains(id)) missing.Add(id);
        }

        static void MenuSpawned(MainMenu __instance)
        {
            var ids = toShow;
            if (ids == null) return;
            toShow = null;
            string title, body;
            try
            {
                // MoonoTweaksMenu puts Moono's strings in the game's language into the game's table
                // as the menu loads (MainMenu.OnPrefabInit); English when the menu is off.
                static string Ui(string name, string english) =>
                    Strings.TryGet("STRINGS.MOONO.TWEAKS.UI." + name, out var entry) && !string.IsNullOrEmpty(entry.String) ? entry.String : english;
                title = Ui("LOAD_FAILED_TITLE", "COULDN'T LOAD THE SAVE");
                body = FailedLoadList.Body(ids, Ui("LOAD_FAILED_MISSING", "It uses things from mods that aren't enabled:"),
                    Ui("LOAD_FAILED_UNNAMED", "It may use things from mods that aren't enabled."), Ui("LOAD_FAILED_MORE", "and {0} more"));
            }
            catch (Exception e)
            {
                global::Debug.LogWarning("[Moono] failed load: no dialog, the text could not be made: " + e.Message);
                return;
            }
            // As KMod.Manager.Dialog makes the game's simple message popups, on the global canvas
            // as it does by default: the failed load's mod dialogs are there (MOD DIFFERENCES, and
            // the main menu's report of the save's mods that are not installed), and this one
            // goes on top of them.
            var canvas = Global.Instance != null && Global.Instance.globalCanvas != null ? Global.Instance.globalCanvas : __instance.gameObject;
            var dialog = (ConfirmDialogScreen)KScreenManager.Instance.StartScreen(ScreenPrefabs.Instance.ConfirmDialogScreen.gameObject, canvas);
            dialog.gameObject.name = "MoonoLoadFailedDialog";
            dialog.PopupConfirmDialog(body, null, null, title_text: title);
            Shown++;
        }
    }
}
