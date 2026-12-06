using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace OniMoono.GameTweaks
{
    /// The GitHub install's dialogs (docs/INSTALL-MODES.md, "GitHub install"; the host's
    /// OniMoono.Host.GitHubUpdate does the work, or asks the sandbox's launcher to): the update
    /// dialog the main menu's update badge opens (the notes, UPDATE, OTHER VERSIONS…, CLOSE), the
    /// progress while Moono downloads and installs a version (CANCEL), the error when that fails
    /// (the reason, the details, TRY AGAIN where it can help, CLOSE; the current version stays),
    /// and the versions dialog (a release or an installed version to use, BACK TO LATEST). All
    /// are the game's own info dialog (InfoDialogScreen), as UpdatedDialog. A finished update or
    /// switch restarts the game into the version (App.Restart). Shown on GitHub installs only:
    /// Install is called for them alone.
    internal static class GitHubDialogs
    {
        /// The host's: a request (op, version) and the status after it; the status alone; the
        /// versions dialog's rows; what to do before the restart.
        static Func<string, string, string[]> send;
        static Func<string[]> status;
        static Func<string[][]> versions;
        static System.Action beforeRestart;

        /// The host's status of the running request.
        internal static string[] Poll() => status?.Invoke();

        /// Whether this is a GitHub install (the host installed the dialogs).
        internal static bool Installed => send != null;

        public static void Install(Func<string, string, string[]> request, Func<string[]> poll, Func<string[][]> rows, System.Action restart)
        {
            send = request;
            status = poll;
            versions = rows;
            beforeRestart = restart;
        }

        /// The update badge's dialog: what changed in the release the badge names, and UPDATE,
        /// which installs Latest as the updater resolves it (the tag shown is display only).
        internal static void ShowUpdate(GameObject parent, string tag, string notes)
        {
            var dialog = Util.KInstantiateUI<InfoDialogScreen>(ScreenPrefabs.Instance.InfoDialogScreen.gameObject, parent, force_active: true);
            dialog.name = "MoonoUpdateDialog";
            dialog.SetHeader(MoonoTweaksMenu.Ui("GITHUB_TITLE"));
            dialog.AddPlainText(string.Format(MoonoTweaksMenu.Ui("GITHUB_NEW_VERSION"), "<noparse>" + tag.Trim().TrimStart('v') + "</noparse>"));
            if (notes.Length > 0) UpdatedDialog.AddNotes(dialog, notes);
            dialog.AddOption(MoonoTweaksMenu.Ui("GITHUB_CLOSE"), d => d.Deactivate(), rightSide: false);
            dialog.AddOption(MoonoTweaksMenu.Ui("GITHUB_OTHER_VERSIONS"), d =>
            {
                d.Deactivate();
                ShowVersions(parent);
            }, rightSide: false);
            dialog.AddOption(MoonoTweaksMenu.Ui("GITHUB_UPDATE"), d =>
            {
                d.Deactivate();
                Run(parent, "update", null);
            }, rightSide: true);
            dialog.escapeCloses = true;
            Debug.Log($"[Moono] github: the update dialog shown ({tag})");
        }

        /// Sends the request and shows its progress until it ends.
        static void Run(GameObject parent, string op, string version)
        {
            var answer = send(op, version);
            var dialog = Util.KInstantiateUI<InfoDialogScreen>(ScreenPrefabs.Instance.InfoDialogScreen.gameObject, parent, force_active: true);
            dialog.name = "MoonoUpdateProgress";
            dialog.SetHeader(MoonoTweaksMenu.Ui("GITHUB_TITLE"));
            dialog.AddUI(dialog.GetPlainTextPrefab(), out var line);
            line.name = "Progress";
            var text = line.GetComponentInChildren<LocText>(true);
            text.text = MoonoTweaksMenu.Ui("GITHUB_CHECKING");
            dialog.AddOption(false, out var cancel, out var cancelText);
            cancelText.text = MoonoTweaksMenu.Ui("GITHUB_CANCEL");
            cancel.onClick += () =>
            {
                cancel.isInteractable = false;
                send("update-cancel", null);
            };
            dialog.escapeCloses = false;
            var watch = dialog.gameObject.AddComponent<ProgressWatch>();
            watch.Init(text, answer, finished =>
            {
                dialog.Deactivate();
                if (finished[0] == "done") Restart(parent, finished[6]);
                else if (finished[4] != "Canceled") ShowFailure(parent, op, version, finished);
            });
        }

        /// The progress line's text for a status.
        internal static string ProgressText(string[] s)
        {
            if (s[1].Length == 0) return MoonoTweaksMenu.Ui("GITHUB_CHECKING");
            var head = string.Format(MoonoTweaksMenu.Ui("GITHUB_UPDATING"), "<noparse>" + s[1] + "</noparse>");
            if (!long.TryParse(s[2], out var done) || !long.TryParse(s[3], out var total) || total <= 0) return head;
            return head + "\n" + string.Format(MoonoTweaksMenu.Ui("GITHUB_PROGRESS"), Mb(done), Mb(total));
        }

        static string Mb(long bytes) => (bytes / 1e6).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);

        /// The version is installed: the game restarts into it.
        static void Restart(GameObject parent, string version)
        {
            Debug.Log($"[Moono] github: {version} is ready; the restart offered");
            var dialog = Util.KInstantiateUI<InfoDialogScreen>(ScreenPrefabs.Instance.InfoDialogScreen.gameObject, parent, force_active: true);
            dialog.name = "MoonoUpdateRestart";
            dialog.SetHeader(MoonoTweaksMenu.Ui("GITHUB_TITLE"));
            dialog.AddPlainText(string.Format(MoonoTweaksMenu.Ui("GITHUB_RESTARTING"), "<noparse>" + version + "</noparse>"));
            dialog.AddOption(STRINGS.UI.FRONTEND.MOD_DIALOGS.RESTART.OK, d =>
            {
                Debug.Log($"[Moono] github: restarting into {version}");
                beforeRestart?.Invoke();
                App.instance.Restart();
            }, rightSide: true);
            dialog.escapeCloses = false;
        }

        /// The failure's reason, by kind (Install.UpdateFailure), and whether trying again can help.
        static (string Reason, bool Again) Reason(string kind) => kind switch
        {
            "Unreachable" => (MoonoTweaksMenu.Ui("GITHUB_UNREACHABLE"), true),
            "Busy" => (MoonoTweaksMenu.Ui("GITHUB_BUSY"), false),
            "Damaged" => (MoonoTweaksMenu.Ui("GITHUB_DAMAGED"), true),
            "Antivirus" => (MoonoTweaksMenu.Ui("GITHUB_ANTIVIRUS"), false),
            "Permission" => (MoonoTweaksMenu.Ui("GITHUB_PERMISSION"), true),
            "DiskFull" => (MoonoTweaksMenu.Ui("GITHUB_DISK_FULL"), true),
            "Refused" => (MoonoTweaksMenu.Ui("GITHUB_REFUSED"), false),
            _ => (MoonoTweaksMenu.Ui("GITHUB_OTHER"), true),
        };

        static void ShowFailure(GameObject parent, string op, string version, string[] s)
        {
            var (reason, again) = Reason(s[4]);
            Debug.Log($"[Moono] github: {op} failed: {s[4]}: {s[5]}");
            var dialog = Util.KInstantiateUI<InfoDialogScreen>(ScreenPrefabs.Instance.InfoDialogScreen.gameObject, parent, force_active: true);
            dialog.name = "MoonoUpdateFailed";
            dialog.SetHeader(MoonoTweaksMenu.Ui("GITHUB_FAILED_TITLE"));
            dialog.AddPlainText(reason);
            dialog.AddPlainText(string.Format(MoonoTweaksMenu.Ui("GITHUB_FAILED_KEPT"), "<noparse>" + MoonoTweaksMenu.Version + "</noparse>"));
            if (s[5].Length > 0) dialog.AddPlainText("<color=#999999>" + string.Format(MoonoTweaksMenu.Ui("GITHUB_DETAILS"), "<noparse>" + s[5] + "</noparse>") + "</color>");
            dialog.AddOption(MoonoTweaksMenu.Ui("GITHUB_CLOSE"), d => d.Deactivate(), rightSide: !again);
            if (again)
                dialog.AddOption(MoonoTweaksMenu.Ui("GITHUB_TRY_AGAIN"), d =>
                {
                    d.Deactivate();
                    Run(parent, op, version);
                }, rightSide: true);
            dialog.escapeCloses = true;
        }

        /// The versions dialog: each installed version and each release the updater can install,
        /// newest first, with its labels; the chosen one's notes below the list. USE THIS VERSION
        /// switches to it (downloading it when needed), BACK TO LATEST unpins.
        internal static void ShowVersions(GameObject parent)
        {
            var rows = versions?.Invoke() ?? new string[0][];
            var dialog = Util.KInstantiateUI<InfoDialogScreen>(ScreenPrefabs.Instance.InfoDialogScreen.gameObject, parent, force_active: true);
            dialog.name = "MoonoVersionsDialog";
            dialog.SetHeader(MoonoTweaksMenu.Ui("GITHUB_VERSIONS_TITLE"));
            string chosen = null;
            var buttons = new List<(KButton Button, LocText Text, string[] Row)>();
            LocText notes = null;
            KButton use = null;
            void Select(string[] row)
            {
                chosen = row[0];
                foreach (var (button, text, r) in buttons) text.text = RowText(r, r[0] == chosen);
                if (notes != null) notes.text = row[6].Length > 0 ? row[6] : " ";
                if (use != null) use.isInteractable = row[5] == "1" && !row[2].Contains("playing");
            }
            if (rows.Length <= 1) dialog.AddPlainText(MoonoTweaksMenu.Ui("GITHUB_NO_VERSIONS"));
            foreach (var row in rows)
            {
                var go = Util.KInstantiateUI(dialog.GetSecondaryButtonPrefab(), dialog.contentContainer, force_active: true);
                go.name = "Version " + row[0];
                var button = go.GetComponent<KButton>();
                var text = go.GetComponentInChildren<LocText>();
                text.alignment = TMPro.TextAlignmentOptions.MidlineLeft;
                text.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
                var size = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
                size.minWidth = size.preferredWidth = 520f;
                var captured = row;
                button.onClick += () => Select(captured);
                // Releases for another game update are listed grayed.
                if (row[5] != "1") button.isInteractable = false;
                buttons.Add((button, text, row));
                text.text = RowText(row, false);
            }
            dialog.AddUI(dialog.GetPlainTextPrefab(), out var notesItem);
            notesItem.name = "Notes";
            notes = notesItem.GetComponentInChildren<LocText>(true);
            notes.richText = true;
            notes.text = " ";
            dialog.AddOption(MoonoTweaksMenu.Ui("GITHUB_CLOSE"), d => d.Deactivate(), rightSide: false);
            dialog.AddOption(MoonoTweaksMenu.Ui("GITHUB_BACK_TO_LATEST"), d =>
            {
                d.Deactivate();
                Run(parent, "use-version", "latest");
            }, rightSide: false);
            dialog.AddOption(true, out use, out var useText);
            useText.text = MoonoTweaksMenu.Ui("GITHUB_USE_VERSION");
            use.onClick += () =>
            {
                if (chosen == null) return;
                dialog.Deactivate();
                Run(parent, "use-version", chosen);
            };
            use.isInteractable = false;
            foreach (var row in rows)
                if (row[2].Contains("playing")) Select(row);
            if (chosen != null && use != null) use.isInteractable = false;
            dialog.escapeCloses = true;
            Debug.Log($"[Moono] github: the versions dialog shown ({rows.Length} versions)");
        }

        static string Label(string label) => label switch
        {
            "playing" => MoonoTweaksMenu.Ui("GITHUB_LABEL_PLAYING"),
            "installed" => MoonoTweaksMenu.Ui("GITHUB_LABEL_INSTALLED"),
            "pinned" => MoonoTweaksMenu.Ui("GITHUB_LABEL_PINNED"),
            _ => MoonoTweaksMenu.Ui("GITHUB_LABEL_LATEST"),
        };

        /// A row's line: the version, its date and game update, its labels, the download size.
        static string RowText(string[] row, bool selected)
        {
            var parts = new List<string> { "<b>" + row[0] + "</b>" };
            if (row[1].Length > 0) parts.Add(row[1]);
            if (row[3].Length > 0) parts.Add(string.Format(MoonoTweaksMenu.Ui("GITHUB_FOR_UPDATE"), row[3]));
            foreach (var label in row[2].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                parts.Add("<color=#9DE07A>" + Label(label) + "</color>");
            if (row[4].Length > 0) parts.Add(string.Format(MoonoTweaksMenu.Ui("GITHUB_DOWNLOAD"), row[4]));
            if (row[5] != "1") parts.Add(MoonoTweaksMenu.Ui("GITHUB_OTHER_GAME"));
            return (selected ? "▶ " : "   ") + string.Join("  ·  ", parts);
        }
    }

    /// Polls the host while a request runs: the progress line, then the end (done or failed),
    /// which it hands over once.
    sealed class ProgressWatch : MonoBehaviour
    {
        LocText text;
        Action<string[]> ended;
        float next;
        bool over;

        internal void Init(LocText text, string[] first, Action<string[]> ended)
        {
            this.text = text;
            this.ended = ended;
            Show(first);
        }

        void Update()
        {
            if (over || Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.25f;
            Show(GitHubDialogs.Poll());
        }

        void Show(string[] s)
        {
            if (over || s == null || s.Length < 7) return;
            text.text = GitHubDialogs.ProgressText(s);
            if (s[0] == "done" || s[0] == "failed")
            {
                over = true;
                ended(s);
            }
        }
    }
}
