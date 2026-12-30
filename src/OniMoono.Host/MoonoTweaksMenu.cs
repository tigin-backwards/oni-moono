using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using OniMoono.Engine;
using OniMoono.Host.GameTweaks;

namespace OniMoono.Host
{
    /// The main menu's "Moono Tweaks" button and screen (OniMoono.GameTweaks.MoonoTweaksMenu,
    /// built from the game's own UI): the options EffectiveOptions resolves, each with a toggle,
    /// saved to the settings file (PlayerSettings) and applied by restarting the game. This side
    /// gives the screen its rows and saves what it chose; options the command line set are shown
    /// but not changeable. Each row's value is a number: 0 or 1 for a toggle (off, on), else the
    /// index in its Choices (the GPU's), or the number itself for a row with a Range (the FPS limit).
    ///
    /// Checked and installed as a tweak is (TweakInstall, GameTweakNames.Menu): its game members
    /// and references before it patches MainMenu, its install all or nothing. Off, the main menu
    /// has no entry and one log line says why; the settings file and the tweaks it chose are
    /// read and applied before this, without it (Program, EffectiveOptions).
    [RunsRarely("at start-up, and when a setting changes")]
    internal static class MoonoTweaksMenu
    {
        /// The Harmony ID of the menu's patch (ours, never a mod overlap: ModOverlapsCore.IsOurs).
        public const string HarmonyId = "OniMoono.Host.MoonoTweaksMenu";

        /// The screen, then what the menu shows beside it (mod overlaps, the update badge).
        /// False when the menu is off.
        public static bool Install(EffectiveOptions effective, PlayerSettings file, string settingsPath)
        {
            if (!InstallScreen(effective, file, settingsPath)) return false;
            InstallBeside(effective);
            return true;
        }

        /// The button and its screen, all or nothing (TweakInstall.Guarded); the check tool's too.
        internal static bool InstallScreen(EffectiveOptions effective, PlayerSettings file, string settingsPath) =>
            TweakInstall.Guarded(GameTweakNames.Menu, harmony => InstallScreen(harmony, effective, file, settingsPath), () => GameTweaks.GameTweaks.typed,
                log: false, harmonyId: HarmonyId);

        static void InstallScreen(Harmony harmony, EffectiveOptions effective, PlayerSettings file, string settingsPath)
        {
            // The rows, their sections and copy from the one catalog (GameTweakNames.Rows).
            // Windows' options (Auto HDR) only on Windows.
            var rows = GameTweakNames.Rows.Where(r => r.ShownHere).ToArray();
            (int Value, bool Locked, int Default) State(TweakInfo row) => TweakRowState.Of(row, effective, file);
            // A tweak this game version can't run (GameTweaks.Unavailable): shown off, grayed out
            // and not changeable, its setting left as the file has it.
            var unavailable = GameTweaks.GameTweaks.Unavailable;
            var off = rows.Select(r => r.CheckedOnGame && unavailable.ContainsKey(r.Id)).ToArray();
            // The async camera's row, when the running renderer can't present it: off and locked.
            bool capable = OniMoono.Engine.Rendering.AsyncCamera.Capable;
            var lockedBy = rows.Select((r, i) => off[i] ? "" : TweakRowState.LockedBy(r, effective, capable)).ToArray();
            var states = rows.Select(State).Select((s, i) => off[i] || lockedBy[i] == "renderer" ? (Value: 0, Locked: true, s.Default) : s).ToArray();
            // A row whose required row (TweakInfo.Requires) is off grays out on the screen as
            // that row's toggle shows it (MoonoTweaksScreen.NeedsOther), its value kept.
            // For the launcher, which can't check the game itself: the tweaks this game version
            // can't run, kept beside the settings file.
            WriteUnavailable(Launcher.LauncherModel.UnavailablePath(EngineConfig.PersistentDataPath), unavailable.Keys.Order(StringComparer.Ordinal).ToArray());
            // The screen's text goes by its translation keys (TweakStrings; "" for none), with
            // every key's English: the screen shows the game's language from translations/CODE.po
            // beside the player, English where it has none. The launch options stay as they are.
            static string GainKey(TweakInfo row) => GameTweakNames.GainText(row) is { } gain ? TweakStrings.GainKey(gain.Gain) : "";
            static string DetailKey(TweakInfo row) => row.Detail.Length > 0 ? TweakStrings.RowKey(row, "DETAIL") : "";
            // The sandbox row's title names this system's sandbox ("Run in a sandbox ({0})").
            Func<Dictionary<string, string>, string[]> resolve = po => TweakStrings.Filled(TweakStrings.Resolve(po));
            string translations = Path.Combine(AppContext.BaseDirectory, "translations");

            var saved = file;
            Func<string[], int[], string?> save = (ids, values) =>
            {
                var next = SettingsEdit.Apply(saved, rows, ids, values, Sandbox.SandboxChild.RunningLevel, effective.SandboxSource == OptionSource.CommandLine);
                try
                {
                    next.Write(settingsPath);
                }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
                {
                    EngineLog.Engine($"settings: could not write {settingsPath}: {e.Message}");
                    return e.Message;
                }
                // Auto HDR's entries now, so the restart's swap chain has them. A choice the
                // command line set is locked on the screen and stays as this run applied it.
                if (effective.AutoHdrSource != OptionSource.CommandLine && (next.AutoHdr ?? EffectiveOptions.DefaultAutoHdr) != (saved.AutoHdr ?? EffectiveOptions.DefaultAutoHdr)
                    && AutoHdr.ApplyHere(next.AutoHdr ?? EffectiveOptions.DefaultAutoHdr, fromCommandLine: false) is { } autoHdrLine)
                    EngineLog.Engine(autoHdrLine);
                saved = next;
                EngineLog.Engine($"settings: saved {settingsPath}: {next.ToJson(indented: false)}");
                return null;
            };

            // The header's version label: the release's name, else this build's short commit.
            var version = UpdateCheck.VersionLabel(UpdateCheck.CurrentTag(),
                typeof(MoonoTweaksMenu).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                    .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion);

            var menu = GameTweaks.GameTweaks.TypedAssembly.GetType("OniMoono.GameTweaks.MoonoTweaksMenu", throwOnError: true)!;
            // #181: with Epic's one-time login a restart quits, so the apply button says Close.
            menu.GetField("RestartCloses", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!
                .SetValue(null, RestartOnce.OneTimeEpicLogin(RestartOnce.Arguments()));
            var install = menu.GetMethod("Install")!;
            install.Invoke(null, [harmony,
                rows.Select(r => r.Id).ToArray(), rows.Select(r => TweakStrings.GroupKey(r.Group)).ToArray(),
                rows.Select(r => TweakStrings.RowKey(r, "TITLE")).ToArray(), rows.Select(r => TweakStrings.RowKey(r, "EFFECT")).ToArray(),
                rows.Select(DetailKey).ToArray(), rows.Select(GainKey).ToArray(), rows.Select(r => r.LaunchOption).ToArray(),
                rows.Select(r => r.Group.ChangesGameplay).ToArray(), rows.Select(r => r.Group == GameTweakNames.BugFixes).ToArray(),
                rows.Select(r => r.Choices?.Select(c => TweakStrings.ChoiceKey(r, c)).ToArray()).ToArray(),
                rows.Select(r => r.Range is { } range ? new[] { range.Min, range.Max } : null).ToArray(),
                states.Select(s => s.Value).ToArray(), states.Select(s => s.Default).ToArray(), states.Select(s => s.Locked).ToArray(), off,
                lockedBy, TweakRowState.RequiredIndexes(rows), TweakRowState.RequiredValues(rows), rows.Select(r => !r.IsTweak).ToArray(),
                settingsPath, save,
                TweakStrings.All.Select(t => t.Key).ToArray(), TweakStrings.Filled(TweakStrings.All.Select(t => t.English).ToArray()), resolve, translations, version]);
        }

        static void WriteUnavailable(string path, string[] names)
        {
            try
            {
                var json = System.Text.Json.JsonSerializer.Serialize(names);
                if (File.Exists(path) && File.ReadAllText(path) == json) return;
                if (names.Length == 0 && !File.Exists(path)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, json);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                EngineLog.Engine($"settings: could not write {path}: {e.Message}");
            }
        }

        static void InstallBeside(EffectiveOptions effective)
        {
            // The mods' patches on the tweaks' methods, read at each main menu: the tweaks on this
            // run, the methods their load-time rewrites changed, and the transpilers reviewed
            // against compact-nav-links' rewrite.
            try
            {
                TweakRewrites.Prepare();
                Func<System.Reflection.MethodBase, string?> rewritten = TweakRewrites.RewrittenBy;
                GameTweaks.GameTweaks.TypedAssembly.GetType("OniMoono.GameTweaks.ModOverlaps", throwOnError: true)!.GetMethod("Install")!
                    .Invoke(null, [effective.EnabledTweaks.Where(GameTweaks.GameTweaks.Available).Concat(AsyncCameraSetup.Installed ? [GameTweaks.GameTweakNames.AsyncCamera] : []).ToArray(), rewritten,
                        CompactNavLinks.reviewed.Select(r => r.Target).ToArray(), CompactNavLinks.reviewed.Select(r => r.Transpiler).ToArray()]);
            }
            catch (Exception e)
            {
                EngineLog.Engine($"mod overlaps: not installed: {e.GetType().Name}: {e.Message}");
            }

            // The update badge beside the button: the check runs in the background from now on.
            // In the same slot, the "Updated" badge (Updated) on the first launches after Moono
            // updated, whatever the check's setting: its notes from the Workshop item's notes
            // file, else from the releases list the check reads.
            var tag = UpdateCheck.CurrentTag();
            var notice = Updated.Begin(EngineConfig.PersistentDataPath, tag, EngineLog.Engine);
            var workshop = OniMoono.Host.Install.VersionedStart.UpdatesFrom;
            List<MoonoRelease>? notes = null;
            if (notice != null)
                notes = Updated.ReadNotes(Environment.GetEnvironmentVariable("ONI_UPDATE_NOTES") is { Length: > 0 } forced ? forced
                    : workshop != null ? Path.Combine(workshop, Updated.NotesFile) : null, EngineLog.Engine);
            // A GitHub install: the update dialog, the versions dialog and their requests
            // (GitHubUpdate), whatever the check's setting (the versions dialog is in Moono Tweaks too).
            if (GitHubUpdate.Available)
            {
                Func<string, string, string[]> send = (op, version) => GitHubUpdate.Send(op, version, EngineLog.Engine);
                Func<string[]> status = () => GitHubUpdate.Status(EngineLog.Engine);
                Func<string[][]> versions = () => GitHubUpdate.Versions(UpdateCheck.Listed, EngineLog.Engine);
                Action restart = GitHubUpdate.BeforeRestart;
                Func<string, string[]> links = GitHubUpdate.Links;
                try
                {
                    GameTweaks.GameTweaks.TypedAssembly.GetType("OniMoono.GameTweaks.GitHubDialogs", throwOnError: true)!.GetMethod("Install")!
                        .Invoke(null, [send, status, versions, restart, links]);
                }
                catch (Exception e)
                {
                    var cause = e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e;
                    EngineLog.Engine($"github: the update dialogs not installed: {cause.GetType().Name}: {cause.Message}");
                }
            }
            bool check = effective.UpdateCheck;
            if (!check && notice == null) return;
            bool beta = GameVersionCheck.ThisIsBeta;
            if (check) UpdateCheck.Start(EngineConfig.PersistentDataPath, beta, EngineLog.Engine, workshop, updated: notice != null && notes == null);
            Func<string[]?> poll = () =>
            {
                if (check && !UpdateCheck.Done) return null;
                var badge = Updated.Badge(check ? UpdateCheck.Result : null, notice, tag ?? "", notes ?? (check ? UpdateCheck.Listed : null), beta);
                return badge == null ? [] : [badge.Updated ? "updated" : "available", badge.Tag, badge.Url, badge.Notes, badge.Truncated ? "1" : "0"];
            };
            Action dismissed = () => Updated.Dismissed(EngineLog.Engine);
            try
            {
                GameTweaks.GameTweaks.TypedAssembly.GetType("OniMoono.GameTweaks.UpdateBadge", throwOnError: true)!.GetMethod("Install")!
                    .Invoke(null, [poll, dismissed]);
            }
            catch (Exception e)
            {
                var cause = e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e;
                EngineLog.Engine($"update badge: not installed: {cause.GetType().Name}: {cause.Message}");
            }
        }
    }
}
