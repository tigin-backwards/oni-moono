#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OniMoono.Host.Launch;

namespace OniMoono.Host.Launcher
{
    internal sealed partial class LauncherModel
    {
        /// The game's default data folder (Documents\Klei\OxygenNotIncluded on Windows, Unity's
        /// persistent data folder elsewhere): PlayerLanguage.SettingsFolder's.
        public string DefaultGameSettings => C.DefaultGameSettings ?? C.GameSettings;

        /// Moono's folder with the data folder's record and journal (DataFolder.MoonoFolder).
        public string DataMoonoFolder => DataFolder.MoonoFolder(C.SandboxFolder);

        /// The move engine for this launcher: Moono's, the game's and the Workshop's folders
        /// forbidden as targets, and with the sandbox on, a drive without permissions refused.
        public DataFolderMove DataMove()
        {
            var fs = new MoveFs();
            if (OperatingSystem.IsWindows())
                fs.NoPermissions = folder => OperatingSystem.IsWindows() && Sandbox.SandboxWindows.Volume(folder) is { } v && (v.Flags & Sandbox.SandboxPlan.PersistentAcls) == 0 ? v.FileSystem : null;
            var forbidden = new List<string> { DataMoonoFolder, C.GameDir, Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory) };
            if (WorkshopFiles.Folder(C.GameDir, Environment.GetEnvironmentVariable) is { } workshop) forbidden.Add(workshop);
            // Windows keeps Player.log and Moono's settings apart (LocalLow); elsewhere they are
            // in the default data folder, where the data may go back.
            if (OperatingSystem.IsWindows()) forbidden.Add(C.PersistentDataPath);
            return new DataFolderMove(fs, DataMoonoFolder, C.Log) { SandboxOn = SandboxLevel != Sandbox.SandboxLevel.Off, Forbidden = forbidden };
        }

        /// The launcher's pages after a move: the data folder's paths read again.
        public void Retarget(string gameSettings)
        {
            C = C with { GameSettings = gameSettings };
            folders = null;
        }
    }

    /// The System page's Game data folder (docs/LAUNCHER.md, "The game data folder", #210):
    /// Default, Local app data (Windows) or a custom folder. Choosing one changes nothing; Move
    /// files checks the folders (DataFolderMove.PreCheck), asks, and moves while the dialog shows
    /// its progress, with Cancel. A folder that holds game data already is merged into (the
    /// question says what is replaced), or used as it is (Use this folder). The folder in use
    /// shows apart from the one chosen. With the folder missing, a choice is a switch; with the
    /// record unreadable, a choice is used as it is. The kept old folders and replaced files are
    /// listed with their size, date, origin and Delete. A move cut short and recovered at this
    /// start is told once.
    internal sealed unsafe partial class LauncherWindow
    {
        /// The choice shown (null: the active folder's) and a custom folder picked.
        int? dataChoice;
        string? dataPicked;
        readonly object dataPickLock = new();
        string? dataPickedNow, dataPickProblem;
        bool dataPicking;
        /// The dialog: null, "checking", "confirm", "has-data" (a merge, or Use this folder),
        /// "switch" (the current folder missing), "use" (the record unreadable), "moving", "done",
        /// "failed", "delete", "recovered" (a move cut short, recovered at this start).
        string? dataStep;
        /// Play refused: System's page scrolls to the block at its next drawing, whose view starts
        /// at `dataViewTop`.
        bool dataScrollTo;
        float dataViewTop = 0;
        /// The record's problem (unreadable), read at the first frame and after each change.
        string? dataRecordProblem;
        bool dataRecordRead;
        /// A recovery at this start, told once (DataFolderMove.ReadNote).
        DataFolderMove.RecoveryNote? dataNote;
        bool dataNoteRead;
        /// The step the delete question returns to ("done": the done dialog's Delete old folder).
        string? dataDeleteFrom;
        /// The pre-check of the dialog shown: a check closed by Cancel is canceled and forgotten,
        /// so a later one never takes its outcome (another folder's).
        Task<DataFolderMove.Check>? dataCheckTask;
        CancellationTokenSource? dataCheckCancel;
        /// A kept folder being deleted (off the window's thread: a mods folder can hold many files).
        Task<string?>? dataDeleteTask;
        /// The window was closed while the move ran: it was canceled, and the launcher quits
        /// once the undo ends (a kill would leave it to the journal at the next start).
        public bool DataQuitWhenDone;
        string dataTarget = "", dataSource = "";
        bool dataToDefault;
        DataFolderMove? dataMove;
        DataFolderMove.Check? dataCheck;
        DataFolderMove.Progress? dataProgress;
        DataFolderMove.Result? dataResult;
        CancellationTokenSource? dataCancel;
        Task? dataTask;
        string? dataFailure;
        string? dataDeleting;
        /// The kept folders and their sizes, read off the window's thread.
        List<(DataFolder.State.Kept Kept, long Size)>? dataKept;
        Task<List<(DataFolder.State.Kept, long)>>? dataKeptTask;
        float dataHeight = 200;
        const float KeptRowHeight = 76;

        /// While a move runs (or its check, or a kept folder's delete): the mods' model is left
        /// alone (DataTick).
        bool DataBusy => dataStep is "checking" or "moving" || dataDeleteTask != null;

        /// The choices: (label, the data folder it gives, or null for Custom before a pick).
        List<(string Label, string? Folder)> DataChoices()
        {
            var list = new List<(string, string?)> { (L("DATA_DEFAULT"), m.DefaultGameSettings) };
            if (DataFolder.LocalAppDataChoice(m.C.Options.RunHome) is { } local) list.Add((L("DATA_LOCAL"), local));
            string? custom = dataPicked != null ? DataFolder.ForChosen(dataPicked)
                : list.Any(c => DataFolder.Same(c.Item2!, m.C.GameSettings)) ? null : m.C.GameSettings;
            list.Add((L("DATA_CUSTOM"), custom));
            return list;
        }

        int ActiveChoice(List<(string Label, string? Folder)> choices)
        {
            for (int i = 0; i < choices.Count - 1; i++)
                if (DataFolder.Same(choices[i].Folder!, m.C.GameSettings)) return i;
            return choices.Count - 1;
        }

        string Shown(string path) => m.Effective.HideLogPaths ? Engine.LogScrubber.ForThisMachine().Scrub(path) : path;

        /// The block at the top of System's folders; its height.
        float DataFolderBlock(float x, float y, float w)
        {
            var t = g.T;
            float top = y;
            TakeDataPick();
            var choices = DataChoices();
            int active = ActiveChoice(choices);
            int index = dataChoice ?? active;
            var heading = L("DATA_FOLDER");
            // Play refused (the folder missing, the record unreadable): the block scrolled to the
            // view's top, where its line says why.
            if (dataScrollTo) { dataScrollTo = false; ui.ScrollBy("page", y - dataViewTop); }
            ui.SelectableText("sel:data-heading", heading, x, y + 24, Face.SemiBold, 16, t.Text);
            y += 62;
            var labels = choices.Select(c => c.Label).ToArray();
            float sw = labels.Sum(l => g.Measure(l, Face.Medium, 13).W + 22) + 6;
            int before = index;
            if (ui.Segments("data-choice", new Box(x, y, sw, 32), labels, ref index, enabled: !DataBusy))
            {
                // Custom opens the system's folder picker; the others are chosen at once.
                if (index == choices.Count - 1 && (dataPicked == null || before == index)) StartDataPick();
                dataChoice = index == active && (index != choices.Count - 1 || dataPicked == null) ? null : index;
            }
            string? chosen = choices[index].Folder;
            bool isDefault = index == 0;
            string note = isDefault ? "" : L("DATA_NOTE");
            ui.Mark("data-choice", label: heading, description: note);
            y += 42;
            // The folder in use, apart from the one chosen: a move canceled or failed leaves it.
            ui.SelectableText("sel:data-now", g.FitMiddle(L("DATA_NOW_IN", Shown(m.C.GameSettings)), Face.Regular, 13, w), x, y, Face.Regular, 13, t.Text2);
            y += 22;
            bool unreadable = DataRecordProblem() != null;
            if (unreadable)
                y += ui.SelectableText("sel:data-unreadable", L("DATA_UNREADABLE", Shown(DataFolder.StatePath(m.DataMoonoFolder)), dataRecordProblem!), x, y, Face.Regular, 13, t.Amber, w).H + 6;
            else if (!DataFolder.Same(m.C.GameSettings, m.DefaultGameSettings) && !Directory.Exists(m.C.GameSettings))
                y += ui.SelectableText("sel:data-missing", L("DATA_MISSING"), x, y, Face.Regular, 13, t.Amber, w).H + 6;
            bool other = chosen != null && !DataFolder.Same(chosen, m.C.GameSettings);
            if (chosen != null && other)
            {
                ui.SelectableText("sel:data-path", g.FitMiddle(L("DATA_CHOSEN", Shown(chosen)), Face.Regular, 13, w), x, y, Face.Regular, 13, t.Muted);
                y += 22;
            }
            if (!isDefault) y += ui.SelectableText("sel:data-note", note, x, y, Face.Regular, 13, t.Text2, w).H + 6;
            lock (dataPickLock)
                if (dataPickProblem != null) y += ui.SelectableText("sel:data-pick-problem", L("NO_FOLDER_PICKER", dataPickProblem), x, y, Face.Regular, 13, t.Amber, w).H + 6;
            if (chosen != null && (other || unreadable))
            {
                y += 6;
                // An unreadable record: the chosen folder is used as it is (where the data is
                // isn't known, so nothing is moved).
                var label = unreadable ? L("USE_FOLDER") : L("MOVE_FILES");
                float mw = ui.Width(label, 120);
                if (ui.Button(unreadable ? "data-use" : "data-move", new Box(x, y, mw, 36), label, Ui.ButtonKind.Primary, enabled: !DataBusy))
                {
                    if (unreadable) StartDataUse(chosen, isDefault);
                    else StartDataCheck(chosen, isDefault);
                }
                y += 46;
            }
            // The kept old folders: name, size, path, Delete.
            // (Listed at once, their sizes when they are counted.)
            dataKept ??= m.DataMove().Kept().Select(k => (k, -1L)).ToList();
            var listed = dataKept;
            dataKeptTask ??= Task.Run(() => listed.Select(e => { LauncherTrace.Slow(); return (e.Kept, DataFolderMove.SizeOf(e.Kept.Path)); }).ToList());
            if (dataKeptTask.IsCompletedSuccessfully) dataKept = dataKeptTask.Result;
            else if (!dataKeptTask.IsCompleted) ui.Animating = true;
            foreach (var (kept, size) in dataKept)
            {
                y += 4;
                var b = new Box(x, y, w, KeptRowHeight);
                g.Fill(new Box(b.X, b.Y, b.W, 1), t.Border);
                float dw = ui.Width(L("DELETE"), 80, 13);
                bool replaced = kept.Kind == "replaced";
                string shownSize = size < 0 ? "…" : DataFolderMove.Size(size);
                var title = (replaced ? L("REPLACED_FOLDER", shownSize) : L("KEPT_FOLDER", shownSize))
                    + (kept.Moved > DateTime.MinValue ? " · " + LauncherText.Date(kept.Moved) : "");
                ui.SelectableText("sel:data-kept-name:" + kept.Path, g.Fit(title, Face.Medium, 14, w - dw - 16), b.X, b.Y + 9, Face.Medium, 14, t.Text);
                ui.SelectableText("sel:data-kept-path:" + kept.Path, g.FitMiddle(Shown(kept.Path), Face.Mono, 12, w - dw - 16), b.X, b.Y + 31, Face.Mono, 12, t.Muted);
                if (kept.From.Length > 0)
                    ui.SelectableText("sel:data-kept-from:" + kept.Path, g.Fit(replaced ? L("REPLACED_FROM", Shown(kept.From)) : L("KEPT_FROM", Shown(kept.From)), Face.Regular, 12, w - dw - 16), b.X, b.Y + 51, Face.Regular, 12, t.Muted);
                if (ui.Button("data-delete:" + kept.Path, new Box(b.Right - dw, b.Y + (b.H - 30) / 2, dw, 30), L("DELETE"), Ui.ButtonKind.Danger, enabled: !DataBusy, size: 13))
                {
                    dataDeleting = kept.Path;
                    dataDeleteFrom = null;
                    dataStep = "delete";
                }
                ui.Mark("data-delete:" + kept.Path, label: L("DELETE_NAMED", Shown(kept.Path)));
                y += KeptRowHeight;
            }
            return y - top + 4;
        }

        void StartDataPick()
        {
            lock (dataPickLock)
            {
                if (dataPicking) return;
                dataPicking = true;
                dataPickProblem = null;
            }
            bool shown = Sdl.PickFolder(window, (folder, problem) =>
            {
                lock (dataPickLock) (dataPickedNow, dataPickProblem, dataPicking) = (folder, problem, false);
                Wake();
            });
            if (shown) return;
            lock (dataPickLock) (dataPicking, dataPickProblem) = (false, "SDL has no folder picker");
        }

        void TakeDataPick()
        {
            lock (dataPickLock)
            {
                if (dataPickedNow == null) return;
                dataPicked = dataPickedNow;
                dataPickedNow = null;
            }
            m.C.Log($"launcher: data folder: picked {dataPicked} (the data would go to {DataFolder.ForChosen(dataPicked)})");
        }

        /// ONI_LAUNCHER_SCRIPT's `pick:PATH` (tests): as if the picker gave PATH.
        void DataPickForTest(string path)
        {
            lock (dataPickLock) dataPickedNow = path;
            TakeDataPick();
            dataChoice = DataChoices().Count - 1;
        }

        void StartDataCheck(string target, bool toDefault)
        {
            if (ModsModel.GameRunning()) { Say(L("DATA_GAME_RUNNING")); return; }
            // The mods' disk work (copies, the sync) ends first, and none starts during the move.
            mods?.WaitForFiles();
            if (mods?.Updates is { Running: true }) { Say(L("WAIT_FOR_UPDATES")); return; }
            dataMove = m.DataMove();
            (dataSource, dataTarget, dataToDefault) = (m.C.GameSettings, target, toDefault);
            dataStep = "checking";
            dataCheck = null;
            m.C.Log($"launcher: data folder: checking a move from {dataSource} to {dataTarget}");
            var (mover, source) = (dataMove, dataSource);
            dataCheckCancel = new CancellationTokenSource();
            var token = dataCheckCancel.Token;
            dataCheckTask = Task.Run(() =>
            {
                DataFolderMove.Check c;
                try { c = mover.PreCheck(source, target, token, toDefault); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    c = new DataFolderMove.Check { Refused = new("MOVE_FAILED", [source, e.Message], e.Message) };
                }
                Wake();
                return c;
            });
        }

        /// The record unreadable: the chosen folder used as it is, after a question (Use this folder).
        void StartDataUse(string target, bool toDefault)
        {
            if (ModsModel.GameRunning()) { Say(L("DATA_GAME_RUNNING")); return; }
            mods?.WaitForFiles();
            if (mods?.Updates is { Running: true }) { Say(L("WAIT_FOR_UPDATES")); return; }
            dataMove = m.DataMove();
            (dataSource, dataTarget, dataToDefault) = (m.C.GameSettings, target, toDefault);
            dataCheck = new DataFolderMove.Check { Refused = dataMove.CheckUse(target) };
            dataFailure = dataCheck.Refused is { } p ? Failure(p) : null;
            dataStep = dataCheck.Refused != null ? "failed" : "use";
            m.C.Log($"launcher: data folder: the record is unreadable; asking to use {target}{(dataCheck.Refused != null ? " (refused: " + dataCheck.Refused.English + ")" : "")}");
        }

        /// The record's problem (unreadable), or null; read once, again after a change.
        string? DataRecordProblem()
        {
            if (!dataRecordRead)
            {
                dataRecordRead = true;
                dataRecordProblem = DataFolder.Resolve(m.DefaultGameSettings, m.DataMoonoFolder).Problem;
                if (dataRecordProblem != null) m.C.Log($"launcher: data folder: {DataFolder.StatePath(m.DataMoonoFolder)} could not be read ({dataRecordProblem}); Play waits for a folder chosen");
            }
            return dataRecordProblem;
        }

        /// Why Play can't start the game (the folder missing, the record unreadable), or null.
        public string? DataPlayRefusal()
        {
            if (DataRecordProblem() != null) return L("DATA_PLAY_UNREADABLE");
            if (!DataFolder.Same(m.C.GameSettings, m.DefaultGameSettings) && !Directory.Exists(m.C.GameSettings)) return L("DATA_PLAY_MISSING");
            return null;
        }

        /// ONI_LAUNCHER_SCRIPT's steps taken while a move runs (the others wait for its end): a
        /// wait, a capture, the dialog's Cancel (by the pointer or Escape) and the window's close.
        static bool DataStepWhileBusy(string step) =>
            step.StartsWith("capture:", StringComparison.Ordinal) || step.StartsWith("wait:", StringComparison.Ordinal)
            || step is "close" or "click:data-cancel" or "key:escape";

        /// The check of the dialog shown closed: canceled, and its outcome never taken.
        void DropDataCheck()
        {
            dataCheckCancel?.Cancel();
            dataCheckCancel = null;
            dataCheckTask = null;
        }

        /// The dialog's step each frame: the check's and the move's outcomes taken in.
        void DataTick()
        {
            if (!dataNoteRead)
            {
                dataNoteRead = true;
                dataNote = DataFolderMove.ReadNote(m.DataMoonoFolder);
                if (dataNote != null && dataStep == null)
                {
                    dataStep = "recovered";
                    m.C.Log($"launcher: data folder: telling of the move cut short ({dataNote.Kind})");
                }
            }
            if (dataStep == "checking" && dataCheckTask is { IsCompleted: true } done)
            {
                var c = dataCheck = done.IsCompletedSuccessfully ? done.Result
                    : new DataFolderMove.Check { Refused = new("MOVE_FAILED", [dataSource, done.Exception?.InnerException?.Message ?? "?"], done.Exception?.InnerException?.Message ?? "?") };
                dataCheckTask = null;
                dataCheckCancel?.Dispose();
                dataCheckCancel = null;
                dataStep = c.Refused != null ? "failed" : c.SourceMissing ? "switch" : c.TargetHasData ? "has-data" : "confirm";
                dataFailure = c.Refused is { } p ? Failure(p) : null;
                m.C.Log($"launcher: data folder: {(c.Refused != null ? "refused: " + c.Refused.English : c.SourceMissing ? "the current folder isn't there (a switch)" : $"{(c.Merge ? $"a merge into the target's game data ({c.Identical} identical skipped, {c.ReplacedFiles} replaced, kept in {c.Replaced}; or Use this folder), " : "")}{c.Files} files, {DataFolderMove.Size(c.Bytes)}, {(c.Rename ? "a rename" : "a copy")}, {c.CloudColonies} cloud colonies, {c.OnlineOnly} online only")}");
            }
            if (dataStep == "moving" && dataTask is { IsCompleted: true })
            {
                var r = dataResult;
                dataTask = null;
                dataCancel?.Dispose();
                dataCancel = null;
                if (r == null)
                {
                    // An exception after the switch: the journal finishes it (Recover).
                    var line = dataMove!.Recover();
                    if (line != null) m.C.Log("launcher: " + line);
                    r = new DataFolderMove.Result(null, false, null, 0, null);
                }
                if (r.Failed == null && !r.Canceled) ApplyDataFolder();
                dataStep = r.Canceled ? "failed" : r.Failed != null ? "failed" : "done";
                dataFailure = r.Canceled ? L("MOVE_CANCELED") : r.Failed is { } p ? Failure(p) : null;
                if (DataQuitWhenDone) { m.C.Log("launcher: data folder: the move ended; the launcher closes as asked"); outcome = Outcome.Quit; }
            }
            if (dataDeleteTask is { IsCompleted: true } deleted)
            {
                var why = deleted.IsCompletedSuccessfully ? deleted.Result : deleted.Exception?.InnerException?.Message;
                if (why != null) Say(L("COULDNT_DELETE", why));
                (dataDeleteTask, dataDeleting, dataKeptTask, dataKept) = (null, null, null, null);
            }
            if (DataBusy) ui.Animating = true;
        }

        /// A refusal or failure in the player's language, its paths shown as the others are (Hide
        /// personal paths in the log).
        string Failure(DataFolderMove.Problem p) => L(p.Key, p.Args.Select(Shown).ToArray());

        /// The window's close while the move runs: the move canceled (undone), and the launcher
        /// quits when that ends. True when the close waits; false: close now.
        public bool DataHoldQuit()
        {
            if (dataStep == "checking") DropDataCheck();
            if (dataStep != "moving") return false;
            if (!DataQuitWhenDone)
            {
                m.C.Log("launcher: data folder: the window was closed during the move; it is canceled first");
                dataCancel?.Cancel();
            }
            DataQuitWhenDone = true;
            return true;
        }

        /// The record says the new folder: the pages read it from now on.
        void ApplyDataFolder()
        {
            var (folder, _, _, problem) = DataFolder.Resolve(m.DefaultGameSettings, m.DataMoonoFolder);
            if (problem != null) m.C.Log($"launcher: data folder: the record could not be read: {problem}");
            mods?.Dispose();
            mods = null;
            m.Retarget(folder);
            // The Play page's Continue and the Load picker read the saves again from there.
            (saves, loadList, activeDlc, loadShownOf) = (null, null, null, null);
            dataChoice = null;
            dataPicked = null;
            dataKeptTask = null;
            dataKept = null;
            dataRecordRead = false;
            if (Environment.GetEnvironmentVariable("ONI_LAUNCHER_STEAM") != "off") Mods.Start();
            m.C.Log($"launcher: data folder: the launcher reads {folder} now");
        }

        void StartDataMove(bool use)
        {
            if (ModsModel.GameRunning()) { Say(L("DATA_GAME_RUNNING")); return; }
            var (mover, check, source, target, toDefault) = (dataMove!, dataCheck!, dataSource, dataTarget, dataToDefault);
            dataProgress = new DataFolderMove.Progress();
            dataCancel = new CancellationTokenSource();
            dataResult = null;
            dataStep = "moving";
            var (progress, token) = (dataProgress, dataCancel.Token);
            dataTask = Task.Run(() =>
            {
                try { dataResult = use ? mover.Use(target, toDefault) : mover.Run(source, target, toDefault, check, progress, token); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    m.C.Log($"launcher: data folder: after the switch: {e.Message}");
                    dataResult = null;
                }
                Wake();
            });
        }

        void DataDialog()
        {
            var t = g.T;
            if (dataStep == "delete")
            {
                // The path in the text, where it wraps, not in the heading.
                bool replaced = (dataKept ?? []).Any(k => k.Kept.Kind == "replaced" && DataFolder.Same(k.Kept.Path, dataDeleting!));
                switch (Question("data-delete", (replaced ? L("DELETE_REPLACED_Q") : L("DELETE_KEPT_Q")), Shown(dataDeleting!) + "\n\n" + L("CANT_UNDO"), L("DELETE"), null))
                {
                    case true:
                        dataStep = null;
                        if (ModsModel.GameRunning()) { Say(L("DATA_GAME_RUNNING")); dataDeleting = null; break; }
                        var (mover, kept, active) = (m.DataMove(), dataDeleting!, m.C.GameSettings);
                        dataDeleteTask = Task.Run(() => { var why = mover.DeleteKept(kept, active); Wake(); return why; });
                        break;
                    case false:
                        (dataStep, dataDeleting) = (dataDeleteFrom, null);
                        break;
                }
                return;
            }
            g.Fill(new Box(0, 0, width, height), Rgba.Hex(0x000000, t.Dark ? 0.55f : 0.35f));
            float dw = Math.Min(620, width - 80);
            var lines = DataLines();
            float textH = lines.Sum(l => g.Measure(l.Text, Face.Regular, 13, dw - 48).H + 8);
            bool bar = dataStep == "moving" || dataStep == "checking";
            var heading = DataHeading();
            float headH = g.Measure(heading, Face.SemiBold, 18, dw - 48).H;
            float dh = Math.Min(height - 80, 22 + headH + 14 + textH + (bar ? 50 : 0) + 20 + 56);
            var d = new Box((width - dw) / 2, (height - dh) / 2, dw, dh);
            g.Frame(d, t.Border, t.Window, 12);
            float x = d.X + 24, y = d.Y + 22;
            ui.SelectableText("sel:data-dialog-heading", heading, x, y, Face.SemiBold, 18, t.Text, d.W - 48);
            y += headH + 14;
            int n = 0;
            foreach (var (text, amber) in lines)
                y += ui.SelectableText("sel:data-dialog-line" + n++, text, x, y, Face.Regular, 13, amber ? t.Amber : t.Text2, d.W - 48).H + 8;
            if (bar) DataBar(new Box(x, y + 4, d.W - 48, 40));
            float by = d.Bottom - 56;
            float Right(string id, string label, Ui.ButtonKind kind, float right, out bool clicked)
            {
                float bw = ui.Width(label, kind == Ui.ButtonKind.Primary ? 140 : 90);
                clicked = ui.Button(id, new Box(right - bw, by, bw, 36), label, kind);
                return right - bw - 10;
            }
            float r = d.Right - 24;
            bool escape = ui.Key(Sdl.KeyEscape);
            switch (dataStep)
            {
                case "checking":
                    Right("data-cancel", L("CANCEL"), Ui.ButtonKind.Quiet, r, out var stop);
                    // (The check reads only: closing leaves it to end by itself.)
                    if (stop || escape) { dataStep = null; DropDataCheck(); }
                    break;
                case "confirm":
                    r = Right("data-yes", L("MOVE_FILES"), Ui.ButtonKind.Primary, r, out var yes);
                    Right("data-no", L("CANCEL"), Ui.ButtonKind.Quiet, r, out var no);
                    if (yes) StartDataMove(false);
                    else if (no || escape) dataStep = null;
                    break;
                case "has-data":
                    // Move files merges; Use this folder switches to it as it is.
                    r = Right("data-yes", L("MOVE_FILES"), Ui.ButtonKind.Primary, r, out var merge);
                    r = Right("data-use-folder", L("USE_FOLDER"), Ui.ButtonKind.Tonal, r, out var useIt);
                    Right("data-no", L("CANCEL"), Ui.ButtonKind.Quiet, r, out var noMerge);
                    if (merge) StartDataMove(false);
                    else if (useIt) StartDataMove(true);
                    else if (noMerge || escape) dataStep = null;
                    break;
                case "switch":
                case "use":
                    r = Right("data-yes", dataStep == "switch" ? L("SWITCH") : L("USE_FOLDER"), Ui.ButtonKind.Primary, r, out var switchIt);
                    Right("data-no", L("CANCEL"), Ui.ButtonKind.Quiet, r, out var noSwitch);
                    if (switchIt) StartDataMove(true);
                    else if (noSwitch || escape) dataStep = null;
                    break;
                case "moving":
                    Right("data-cancel", L("CANCEL"), Ui.ButtonKind.Quiet, r, out var cancel);
                    if ((cancel || escape) && dataCancel is { IsCancellationRequested: false } c)
                    {
                        m.C.Log("launcher: data folder: the move canceled");
                        c.Cancel();
                    }
                    break;
                case "recovered":
                    Right("data-close", L("CLOSE"), Ui.ButtonKind.Primary, r, out var seen);
                    if (seen || escape)
                    {
                        dataStep = null;
                        dataNote = null;
                        DataFolderMove.ClearNote(m.DataMoonoFolder);
                    }
                    break;
                default:
                    r = Right("data-close", L("CLOSE"), dataStep == "done" ? Ui.ButtonKind.Primary : Ui.ButtonKind.Quiet, r, out var close);
                    // The old folder kept: Delete old folder (asks first) beside Close.
                    bool deleteOld = false;
                    if (dataStep == "done" && dataResult?.Kept is { } old && Directory.Exists(old))
                    {
                        Right("data-delete-old", L("DELETE_OLD_FOLDER"), Ui.ButtonKind.Danger, r, out deleteOld);
                        if (deleteOld) (dataDeleting, dataDeleteFrom, dataStep) = (old, "done", "delete");
                    }
                    if (!deleteOld && (close || escape)) dataStep = null;
                    break;
            }
        }

        string DataHeading() => dataStep switch
        {
            "checking" => L("MOVE_CHECKING"),
            "confirm" => L("MOVE_Q", Shown(dataTarget)),
            "has-data" => L("HAS_DATA", Shown(dataTarget)),
            "switch" => L("SWITCH_Q", Shown(dataSource), DataChoiceName(dataTarget)),
            "use" => L("USE_Q", Shown(dataTarget)),
            "recovered" => L("RECOVERED_HEADING"),
            "moving" => L("MOVING"),
            "done" => L("MOVE_DONE", Shown(m.C.GameSettings)),
            _ => L("MOVE_FAILED_HEADING"),
        };

        /// The dialog's lines (amber: a warning).
        List<(string Text, bool Amber)> DataLines()
        {
            var lines = new List<(string, bool)>();
            var c = dataCheck;
            switch (dataStep)
            {
                case "confirm" when c != null:
                    lines.Add((L("MOVE_SIZE", c.Files.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), DataFolderMove.Size(c.Bytes)), false));
                    if (!dataToDefault)
                    {
                        lines.Add((L("DATA_NOTE"), false));
                        if (c.CloudColonies > 0) lines.Add((c.CloudColonies == 1 ? L("CLOUD_ONE") : L("CLOUD_MANY", c.CloudColonies), true));
                    }
                    if (c.OnlineOnly > 0) lines.Add((L("ONLINE_ONLY"), true));
                    // (Nothing to copy, the old folder missing: nothing is kept either.)
                    if (!c.Rename && c.Entries.Count > 0) lines.Add((L("OLD_KEPT"), false));
                    break;
                case "has-data" when c != null:
                    // What Move files does to the folder's data, then the other way.
                    lines.Add((L("MERGE_LINE", c.Files.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), DataFolderMove.Size(c.Bytes)), false));
                    if (c.ReplacedFiles > 0)
                        lines.Add((c.ReplacedFiles == 1 ? L("MERGE_REPLACED_ONE", Shown(dataTarget), Path.GetFileName(c.Replaced!)) : L("MERGE_REPLACED", c.ReplacedFiles.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), Shown(dataTarget), Path.GetFileName(c.Replaced!)), true));
                    if (c.Identical > 0) lines.Add((c.Identical == 1 ? L("MERGE_SAME_ONE") : L("MERGE_SAME", c.Identical.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)), false));
                    if (!dataToDefault)
                    {
                        lines.Add((L("DATA_NOTE"), false));
                        if (c.CloudColonies > 0) lines.Add((c.CloudColonies == 1 ? L("CLOUD_ONE") : L("CLOUD_MANY", c.CloudColonies), true));
                    }
                    if (c.OnlineOnly > 0) lines.Add((L("ONLINE_ONLY"), true));
                    if (!c.Rename && c.Files > 0) lines.Add((L("OLD_KEPT"), false));
                    lines.Add((L("USE_FOLDER_ALT"), false));
                    break;
                case "switch" when c != null:
                case "use" when c != null:
                    lines.Add((L("USE_FOLDER_LINE"), false));
                    if (dataStep == "use") lines.Add((L("USE_UNREADABLE_LINE"), false));
                    if (!dataToDefault) lines.Add((L("DATA_NOTE"), false));
                    break;
                case "recovered" when dataNote is { } n:
                    switch (n.Kind)
                    {
                        case "undone":
                            lines.Add((L("RECOVERED_UNDONE", Shown(n.Source)), false));
                            if (n.Kept != null) lines.Add((L("RECOVERED_REPLACED_LEFT", Shown(n.Kept)), true));
                            break;
                        case "finished":
                            lines.Add((L("RECOVERED_FINISHED", Shown(n.Target)), false));
                            if (n.Kept != null) lines.Add((L("OLD_KEPT_AT", Shown(n.Kept)), false));
                            break;
                        default:
                            lines.Add((L("RECOVERED_UNREADABLE", Shown(n.Kept ?? "")), true));
                            break;
                    }
                    break;
                case "done" when dataResult is { } r:
                    if (r.Converted > 0) lines.Add((r.Converted == 1 ? L("CLOUD_DONE_ONE") : L("CLOUD_DONE_MANY", r.Converted), false));
                    if (r.Replaced != null) lines.Add((r.ReplacedFiles == 1 ? L("REPLACED_AT_ONE", Shown(r.Replaced)) : L("REPLACED_AT", r.ReplacedFiles.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), Shown(r.Replaced)), false));
                    if (r.Kept != null)
                    {
                        lines.Add((L("OLD_KEPT_AT", Shown(r.Kept)), false));
                        if (InOneDrive(r.Kept)) lines.Add((L("ONEDRIVE_KEPT"), true));
                    }
                    if (r.Note != null) lines.Add((r.Note, true));
                    break;
                case "failed":
                    if (dataFailure != null) lines.Add((dataFailure, true));
                    lines.Add((L("NOTHING_CHANGED"), false));
                    break;
            }
            return lines;
        }

        /// A choice's name for a question: Default or Local app data by name, else its path.
        string DataChoiceName(string folder) =>
            DataFolder.Same(folder, m.DefaultGameSettings) ? L("DATA_DEFAULT")
            : DataFolder.LocalAppDataChoice(m.C.Options.RunHome) is { } local && DataFolder.Same(folder, local) ? L("DATA_LOCAL")
            : Shown(folder);

        /// Whether a folder is in OneDrive (Windows): under a OneDrive folder its variables name,
        /// or in a folder named OneDrive (or "OneDrive - NAME").
        static bool InOneDrive(string path)
        {
            if (!OperatingSystem.IsWindows()) return false;
            foreach (var v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
                if (Environment.GetEnvironmentVariable(v) is { Length: > 3 } root && DataFolder.Inside(path, root)) return true;
            return path.Split('\\').Any(part => part.Equals("OneDrive", StringComparison.OrdinalIgnoreCase) || part.StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase));
        }

        void DataBar(Box b)
        {
            var t = g.T;
            var p = dataProgress;
            string line = dataStep == "checking" ? "" : p?.Step switch
            {
                "verify" => L("MOVE_VERIFYING"),
                "convert" => L("MOVE_CONVERTING"),
                "undo" => L("MOVE_UNDOING"),
                "displace" => L("MOVE_SETTING_ASIDE"),
                _ => p != null && dataCheck is { Rename: false, Bytes: > 0 } k ? L("MOVE_PROGRESS", DataFolderMove.Size(Math.Min(Interlocked.Read(ref p.Done), k.Bytes)), DataFolderMove.Size(k.Bytes)) : "",
            };
            if (p != null && dataCheck is { Rename: true }) line = p.Step == "move" ? L("MOVING") : line;
            var bar = new Box(b.X, b.Y, b.W, 6);
            g.Fill(bar, t.Control, 3);
            float? share = dataStep == "moving" && p is { Total: > 1 } && dataCheck is { Rename: false } ? Math.Clamp((float)Interlocked.Read(ref p.Done) / p.Total, 0, 1) : null;
            if (share is { } f) g.Fill(bar with { W = Math.Max(6, bar.W * f) }, t.Primary, 3);
            else
            {
                float at = Environment.TickCount64 % 1400 / 1400f;
                g.PushClip(bar);
                g.Fill(bar with { X = bar.X - bar.W * 0.3f + at * bar.W * 1.3f, W = bar.W * 0.3f }, t.Primary, 3);
                g.PopClip();
            }
            ui.Mark("data-bar", AxRole.ProgressIndicator, label: line.Length > 0 ? line : DataHeading(), box: bar);
            if (line.Length > 0) ui.SelectableText("sel:data-progress", line, b.X, b.Y + 14, Face.Regular, 13, t.Muted);
        }
    }
}
