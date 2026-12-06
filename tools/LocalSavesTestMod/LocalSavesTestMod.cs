using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace LocalSavesTestMod
{
    /// Local saves (save_files, not cloud_save_files) through the game's own code, in or out of
    /// Moono's sandbox and in the original player (scripts/sandbox-check-*.sh local). Each line
    /// it logs starts with "LocalSaves:"; a check that fails says FAIL. What it does is in
    /// localsaves.txt beside it, one word:
    ///   play  in the resumed colony: the pause menu's save (SaveScreen.TrySave, the game's own
    ///         caller), an autosave (GameClock.DoAutoSave), Save As into the colony's folder, a
    ///         new colony's first save where BaseNaming puts it with cloud saves off, and a save
    ///         for the load screen to delete; the local listing holds each
    ///   load  in the resumed colony: a save written in the earlier start loaded; saved again
    ///   menu  at the main menu: the load screen's listing (its cloud/local overlap check first),
    ///         its delete, and the colony moved to the cloud and back (ConvertColonyToCloud,
    ///         ConvertColonyToLocal); "menu open" also opens the local saves' folder as the load
    ///         screen's button does (App.OpenWebURL), for a sandboxed test run that shows nothing
    /// Then the game quits. In every mode (and with none), the main menu's arrival logs the game's
    /// start-up check of the save folder (InitializeCheck.savePathState: Ok, or the error it shows).
    public sealed class Mod : UserMod2
    {
        internal static string Mode = "";
        internal static bool OpenFolder;

        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            var file = Path.Combine(path, "localsaves.txt");
            var words = File.Exists(file) ? File.ReadAllText(file).Split((char[])null, StringSplitOptions.RemoveEmptyEntries) : new string[0];
            Mode = words.Length > 0 ? words[0] : "";
            OpenFolder = words.Contains("open");
            Debug.Log($"LocalSaves: mode {(Mode.Length == 0 ? "none" : Mode)}");
            harmony.Patch(AccessTools.Method(typeof(MainMenu), "OnSpawn"), postfix: new HarmonyMethod(typeof(Mod), nameof(SavePathChecked)));
            if (Mode == "play" || Mode == "load")
                harmony.Patch(AccessTools.Method(typeof(Game), "OnSpawn"), postfix: new HarmonyMethod(typeof(Mod), nameof(GameSpawned)));
            else if (Mode == "menu")
                harmony.Patch(AccessTools.Method(typeof(MainMenu), "OnSpawn"), postfix: new HarmonyMethod(typeof(Mod), nameof(MenuSpawned)));
        }

        static void GameSpawned(Game __instance) => __instance.gameObject.AddComponent<Runner>();

        static void SavePathChecked() => Debug.Log($"LocalSaves: the save folder's start-up check: {InitializeCheck.savePathState} ({SaveLoader.GetSavePrefix()})");

        static void MenuSpawned(MainMenu __instance) => __instance.gameObject.AddComponent<Runner>();
    }

    public sealed class Runner : MonoBehaviour
    {
        const string NewColony = "Local Saves New";
        int failures;

        void Start() => StartCoroutine(Mod.Mode == "menu" ? Menu() : Mod.Mode == "load" ? Load() : Play());

        static void Log(string line) => Debug.Log("LocalSaves: " + line);

        void Check(bool ok, string what)
        {
            if (!ok) failures++;
            Log((ok ? "ok " : "FAIL ") + what);
        }

        static string Unify(string p) => Path.GetFullPath(p).Replace('\\', '/');

        static bool Under(string file, string folder) => Unify(file).StartsWith(Unify(folder).TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);

        static IEnumerator Frames(int n)
        {
            for (int i = 0; i < n; i++) yield return null;
        }

        static IEnumerator Seconds(float s)
        {
            float end = Time.realtimeSinceStartup + s;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        void State()
        {
            Log($"state: active {SaveLoader.GetActiveSaveFilePath()}; local folder {SaveLoader.GetSavePrefix()}; cloud folder {SaveLoader.GetCloudSavePrefix() ?? "none"}; "
                + $"cloud saves available {SaveLoader.GetCloudSavesAvailable()}; cloud by default {SaveLoader.GetCloudSavesDefault()}"
                + (Game.Instance != null ? $"; this colony saves to the cloud {Game.Instance.SaveToCloudActive}" : ""));
        }

        /// A save the game writes (Moono's background-save finishes it later, beside the target as
        /// TARGET.writing): whole once no .writing file is left and its size holds for a second.
        IEnumerator Written(string file, string what, long atLeast)
        {
            float end = Time.realtimeSinceStartup + 120;
            long last = -1;
            float stableSince = 0;
            while (Time.realtimeSinceStartup < end)
            {
                long size = File.Exists(file) ? new FileInfo(file).Length : -1;
                if (size >= atLeast && !File.Exists(file + ".writing") && size == last)
                {
                    if (Time.realtimeSinceStartup - stableSince >= 1) break;
                }
                else
                {
                    last = size;
                    stableSince = Time.realtimeSinceStartup;
                }
                yield return null;
            }
            long final = File.Exists(file) ? new FileInfo(file).Length : -1;
            var info = final > 0 ? SaveGame.GetFileInfo(file) : null;
            Check(final >= atLeast && info != null, $"{what}: {file} ({final} bytes, header {(info != null ? info.second.baseName : "unreadable")})");
            Check(Under(file, SaveLoader.GetSavePrefix()), $"{what}: in save_files");
        }

        /// SaveLoader.Save as the pause menu and the Save screen call it: SaveScreen.TrySave, a
        /// method of the game's (so Moono's background-save takes it as the game's own save).
        static bool GameSave(string file)
        {
            var screen = (SaveScreen)FormatterServices.GetUninitializedObject(typeof(SaveScreen));
            return (bool)AccessTools.Method(typeof(SaveScreen), "TrySave").Invoke(screen, new object[] { file });
        }

        static LoadScreen Screen() => (LoadScreen)FormatterServices.GetUninitializedObject(typeof(LoadScreen));

        static object Call(object target, string name, params object[] args) =>
            AccessTools.Method(target.GetType(), name).Invoke(target, args);

        IEnumerator Play()
        {
            yield return Frames(30);
            yield return Seconds(2);
            State();
            string active = SaveLoader.GetActiveSaveFilePath();
            Check(SaveLoader.IsSaveLocal(active) && !SaveLoader.IsSaveCloud(active), $"the resumed colony is local: {active}");
            long size = new FileInfo(active).Length;
            string colonyFolder = SaveLoader.GetActiveSaveColonyFolder();
            long atLeast = size / 2;

            // The pause menu's Save: the active save written over.
            Check(GameSave(active), "manual save returned");
            yield return Written(active, "manual save", atLeast);

            // An autosave: GameClock's own, through the save indicator.
            string autoFolder = SaveLoader.GetActiveAutoSavePath();
            var before = Directory.Exists(autoFolder) ? Directory.GetFiles(autoFolder, "*.sav").ToList() : new List<string>();
            AccessTools.Method(typeof(GameClock), "DoAutoSave").Invoke(GameClock.Instance, new object[] { GameClock.Instance.GetCycle() });
            string auto = null;
            float end = Time.realtimeSinceStartup + 120;
            while (auto == null && Time.realtimeSinceStartup < end)
            {
                if (Directory.Exists(autoFolder)) auto = Directory.GetFiles(autoFolder, "*.sav").FirstOrDefault(f => !before.Contains(f));
                yield return null;
            }
            Check(auto != null, $"autosave written to {autoFolder}");
            if (auto != null) yield return Written(auto, "autosave", atLeast);
            Check(SaveLoader.GetActiveSaveFilePath() == active, "the autosave left the active save as it was");

            // Save As, into the colony's folder (SaveScreen.OnClickNewSave).
            string saveAs = Path.Combine(colonyFolder, "early-base saved as.sav");
            Check(GameSave(saveAs), "Save As returned");
            yield return Written(saveAs, "Save As", atLeast);
            Check(SaveLoader.GetActiveSaveFilePath() == saveAs, "Save As is the active save now");

            // A new colony's first save: where BaseNaming.OnEndEdit puts it, with this colony's
            // cloud setting off (the colony destination screen's local choice).
            Game.Instance.SaveToCloudActive = false;
            string cloudPrefix = SaveLoader.GetCloudSavePrefix();
            string root = SaveLoader.GetSavePrefixAndCreateFolder();
            if (SaveLoader.GetCloudSavesAvailable() && Game.Instance.SaveToCloudActive && cloudPrefix != null) root = cloudPrefix;
            string fresh = Path.Combine(root, NewColony, NewColony + ".sav");
            SaveLoader.SetActiveSaveFilePath(fresh);
            Check(GameSave(fresh), "new colony's save returned");
            yield return Written(fresh, "new colony", atLeast);

            // One for the load screen to delete (menu).
            string doomed = Path.Combine(colonyFolder, "early-base to delete.sav");
            Check(GameSave(doomed), "the save to delete returned");
            yield return Written(doomed, "the save to delete", atLeast);

            // The local listing (the load screen's, SaveLoader.GetAllFiles) holds each.
            var listed = SaveLoader.GetAllFiles(true, SaveLoader.SaveType.local).Select(e => Unify(e.path)).ToList();
            foreach (var f in new[] { active, auto, saveAs, fresh, doomed }.Where(f => f != null))
                Check(listed.Contains(Unify(f)), $"listed locally: {Path.GetFileName(f)}");
            Log($"local files: {listed.Count}");
            Finish();
        }

        IEnumerator Load()
        {
            yield return Frames(30);
            yield return Seconds(2);
            State();
            string active = SaveLoader.GetActiveSaveFilePath();
            Check(SaveLoader.IsSaveLocal(active), $"loaded a local save: {active}");
            long size = new FileInfo(active).Length;
            Check(GameSave(active), "saved again");
            yield return Written(active, "saved again", size / 2);
            Finish();
        }

        IEnumerator Menu()
        {
            yield return Frames(60);
            State();
            string local = SaveLoader.GetSavePrefix();
            string cloud = SaveLoader.GetCloudSavePrefix();
            var screen = Screen();

            // The load screen's list: its overlap check first (RefreshColonyList), which moves
            // nothing of a colony that has no cloud saves.
            Call(screen, "CheckCloudLocalOverlap");
            var colonies = (IDictionary)Call(screen, "GetColonies", true);
            var files = new List<string>();
            foreach (DictionaryEntry c in colonies)
                foreach (var d in (IEnumerable)c.Value)
                    files.Add((string)d.GetType().GetField("FileName").GetValue(d));
            Log($"load screen: {colonies.Count} colonies, {files.Count} saves: {string.Join(", ", files.Select(Path.GetFileName))}");
            Check(files.Count >= 5 && files.All(f => SaveLoader.IsSaveLocal(f)), "the load screen lists the local saves, all local");
            Check(Directory.Exists(Path.Combine(local, "early-base")) && Directory.Exists(Path.Combine(local, NewColony)), "the overlap check left the local colonies");

            // The load screen's Delete: the save and its preview.
            string doomed = Path.Combine(local, "early-base", "early-base to delete.sav");
            Call(screen, "DeleteFileAndEmptyFolder", doomed);
            Call(screen, "DeleteFileAndEmptyFolder", Path.ChangeExtension(doomed, "png"));
            Check(!File.Exists(doomed) && !File.Exists(Path.ChangeExtension(doomed, "png")), "deleted from the load screen");

            if (Mod.OpenFolder)
            {
                App.OpenWebURL(SaveLoader.GetSavePrefix());
                Log($"asked to open {SaveLoader.GetSavePrefix()}");
            }

            // A colony to the cloud and back (the colony's cloud and local buttons).
            if (cloud == null) Log("cloud: no cloud folder (no Steam user), not moved");
            else
            {
                int count = Directory.GetFiles(Path.Combine(local, "early-base"), "*", SearchOption.AllDirectories).Length;
                Check((bool)Call(screen, "ConvertColonyToCloud", "early-base"), "moved to the cloud");
                Check(!Directory.Exists(Path.Combine(local, "early-base")) && Directory.GetFiles(Path.Combine(cloud, "early-base"), "*", SearchOption.AllDirectories).Length == count,
                    $"in the cloud folder: {count} files");
                Check((bool)Call(screen, "ConvertColonyToLocal", "early-base"), "moved back to local");
                Check(!Directory.Exists(Path.Combine(cloud, "early-base")) && Directory.GetFiles(Path.Combine(local, "early-base"), "*", SearchOption.AllDirectories).Length == count,
                    $"back in the local folder: {count} files");
            }
            Finish();
        }

        void Finish()
        {
            Log(failures == 0 ? "done" : $"done, {failures} failed");
            App.Quit();
        }
    }
}
