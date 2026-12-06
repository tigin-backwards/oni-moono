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
            // The secondary action at the left; CLOSE and UPDATE (the primary) at the right.
            Option(dialog, MoonoTweaksMenu.Ui("GITHUB_OTHER_VERSIONS"), primary: false, right: false, () =>
            {
                dialog.Deactivate();
                ShowVersions(parent);
            });
            Option(dialog, MoonoTweaksMenu.Ui("GITHUB_CLOSE"), primary: false, right: true, dialog.Deactivate);
            Option(dialog, MoonoTweaksMenu.Ui("GITHUB_UPDATE"), primary: true, right: true, () =>
            {
                dialog.Deactivate();
                Run(parent, "update", null);
            });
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
            // Each row: its button and what shows it selected or not.
            var shown = new List<(string[] Row, System.Action<bool> Selected)>();
            LocText notes = null;
            KButton use = null;
            void Select(string[] row)
            {
                chosen = row[0];
                foreach (var (r, selected) in shown) selected(r[0] == chosen);
                if (notes != null) notes.text = row[6].Length > 0 ? row[6] : " ";
                if (use != null) use.isInteractable = row[5] == "1" && !row[2].Contains("playing");
            }
            if (rows.Length <= 1) dialog.AddPlainText(MoonoTweaksMenu.Ui("GITHUB_NO_VERSIONS"));
            // The Load screen's save row (its colony view's SaveTemplate): dark, left-aligned, its
            // hover and selected states, the name and a dimmer date, small tags.
            var template = ScreenPrefabs.Instance.LoadScreen != null && ScreenPrefabs.Instance.LoadScreen.colonyViewRoot != null
                ? ScreenPrefabs.Instance.LoadScreen.colonyViewRoot.GetComponent<HierarchyReferences>()?.GetReference<RectTransform>("SaveTemplate") : null;
            foreach (var row in rows)
            {
                var captured = row;
                if (template != null && SaveRow(dialog, template, row) is { } made)
                {
                    var (rowButton, state) = made;
                    rowButton.onClick += () => Select(captured);
                    void Show(bool selected)
                    {
                        if (state != null && rowButton.isInteractable) state.SetState(selected ? ImageToggleState.State.Active : ImageToggleState.State.Inactive);
                    }
                    shown.Add((row, Show));
                    continue;
                }
                var go = Util.KInstantiateUI(dialog.GetSecondaryButtonPrefab(), dialog.contentContainer, force_active: true);
                go.name = "Version " + row[0];
                var button = go.GetComponent<KButton>();
                var text = go.GetComponentInChildren<LocText>();
                text.alignment = TMPro.TextAlignmentOptions.MidlineLeft;
                text.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
                LeftAlign(go.transform, text);
                var size = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
                size.minWidth = size.preferredWidth = 520f;
                button.onClick += () => Select(captured);
                // Releases for another game update are listed grayed.
                if (row[5] != "1") button.isInteractable = false;
                text.text = RowText(row, false);
                shown.Add((row, selected => text.text = RowText(captured, selected)));
            }
            dialog.AddUI(dialog.GetPlainTextPrefab(), out var notesItem);
            notesItem.name = "Notes";
            notes = notesItem.GetComponentInChildren<LocText>(true);
            notes.richText = true;
            notes.text = " ";
            // BACK TO LATEST at the left; CLOSE and USE THIS VERSION (the primary) at the right.
            Option(dialog, MoonoTweaksMenu.Ui("GITHUB_BACK_TO_LATEST"), primary: false, right: false, () =>
            {
                dialog.Deactivate();
                Run(parent, "use-version", "latest");
            });
            Option(dialog, MoonoTweaksMenu.Ui("GITHUB_CLOSE"), primary: false, right: true, dialog.Deactivate);
            use = Option(dialog, MoonoTweaksMenu.Ui("GITHUB_USE_VERSION"), primary: true, right: true, null);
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

        /// A version's row as the Load screen's save row: the version where the save's name is,
        /// the date and the game update where its date is, a tag (the save row's NEWEST label)
        /// for each of latest, playing and pinned; no Load button or DLC icons. A release for
        /// another game update is disabled. Null when the template isn't as expected.
        static (KButton Button, ImageToggleState State)? SaveRow(InfoDialogScreen dialog, RectTransform template, string[] row)
        {
            var go = Util.KInstantiateUI(template.gameObject, dialog.contentContainer, force_active: true);
            go.name = "Version " + row[0];
            var refs = go.GetComponent<HierarchyReferences>();
            var button = go.GetComponent<KButton>();
            if (refs == null || button == null || !refs.HasReference("SaveText") || !refs.HasReference("DateText") || !refs.HasReference("NewestLabel"))
            {
                UnityEngine.Object.Destroy(go);
                return null;
            }
            button.ClearOnClick();
            // One line: the version, the date (dimmer), the tags; not the save row's tall card.
            var name = refs.GetReference<RectTransform>("SaveText").GetComponent<LocText>();
            name.text = "<noparse>" + row[0] + "</noparse>";
            name.overflowMode = TMPro.TextOverflowModes.Overflow;
            name.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
            Fit(name, 4f);
            if (name.transform.parent.GetComponent<LayoutElement>() is { } title)
            {
                title.minWidth = 0f;
                title.preferredWidth = -1f;
            }
            var date = new List<string>();
            if (row[1].Length > 0) date.Add(row[1]);
            if (row[3].Length > 0) date.Add(string.Format(MoonoTweaksMenu.Ui("GITHUB_FOR_UPDATE"), row[3]));
            if (row[5] != "1") date.Add(MoonoTweaksMenu.Ui("GITHUB_OTHER_GAME"));
            var dateText = refs.GetReference<RectTransform>("DateText").GetComponent<LocText>();
            dateText.text = string.Join("  ·  ", date);
            dateText.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
            Fit(dateText, 12f);
            foreach (var hidden in new[] { "AutoLabel", "LoadButton", "DLCIconPrefab" })
                if (refs.HasReference(hidden)) refs.GetReference<RectTransform>(hidden).gameObject.SetActive(false);
            // The tags after the date, small: the save row's NEWEST label, in the labels' green.
            var tag = refs.GetReference<RectTransform>("NewestLabel").gameObject;
            tag.SetActive(false);
            var tags = tag.transform.parent;
            if (tags != go.transform)
            {
                tags.SetParent(go.transform, worldPositionStays: false);
                tags.SetSiblingIndex(dateText.transform.GetSiblingIndex() + 1);
            }
            if (tags.GetComponent<LayoutElement>() is { } tagsSize)
            {
                tagsSize.minWidth = 0f;
                tagsSize.preferredWidth = -1f;
            }
            if (tags.GetComponent<HorizontalLayoutGroup>() is { } tagRow)
            {
                tagRow.spacing = 4f;
                tagRow.childAlignment = TextAnchor.MiddleLeft;
            }
            foreach (var label in row[2].Split(','))
            {
                if (label is not ("latest" or "playing" or "pinned")) continue;
                var copy = Util.KInstantiateUI(tag, tags.gameObject, force_active: true);
                copy.name = "Tag " + label;
                if (copy.GetComponent<Image>() is { } back) back.color = new Color(0f, 0f, 0f, 0.35f);
                float width = 0f;
                foreach (var t in copy.GetComponentsInChildren<LocText>(true))
                {
                    t.key = "";
                    t.fontSize = 12;
                    t.color = new Color(0.616f, 0.878f, 0.478f);
                    t.text = Label(label);
                    width = Mathf.Max(width, Mathf.Ceil(t.GetPreferredValues(t.text).x));
                }
                var tagSize = copy.GetComponent<LayoutElement>() ?? copy.AddComponent<LayoutElement>();
                tagSize.minHeight = tagSize.preferredHeight = 20f;
                tagSize.minWidth = tagSize.preferredWidth = width + 12f;
                tagSize.flexibleWidth = 0f;
            }
            var size = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            size.minWidth = size.preferredWidth = 520f;
            size.minHeight = size.preferredHeight = 36f;
            var state = go.GetComponent<ImageToggleState>();
            if (row[5] != "1")
            {
                button.isInteractable = false;
                state?.SetState(ImageToggleState.State.Disabled);
            }
            else state?.SetState(ImageToggleState.State.Inactive);
            return (button, state);
        }

        /// A label's layout width: its text's, plus `extra`.
        static void Fit(LocText text, float extra)
        {
            var size = text.GetComponent<LayoutElement>() ?? text.gameObject.AddComponent<LayoutElement>();
            size.minWidth = size.preferredWidth = Mathf.Ceil(text.GetPreferredValues(text.text).x) + extra;
            size.flexibleWidth = 0f;
        }

        /// The dialog's gap between buttons, in its units.
        const float ButtonGap = 8f;

        /// A button in the dialog's footer: the primary (the dialog's right button) or a secondary
        /// one, in the left or the right group. Every button gets the primary's height and its
        /// label's font size (no auto-sizing, which shrank a long label), is wide enough for its
        /// label, and the groups keep ButtonGap between their buttons.
        static KButton Option(InfoDialogScreen dialog, string label, bool primary, bool right, System.Action onClick)
        {
            var go = Util.KInstantiateUI(primary ? dialog.rightButtonPrefab : dialog.leftButtonPrefab, right ? dialog.rightButtonPanel : dialog.leftButtonPanel, force_active: true);
            go.name = (primary ? "Primary " : "Secondary ") + label;
            // The buttons' font has no "…": a fallback font's glyph made the line taller, which
            // set the label higher than its neighbors'.
            label = label.Replace("…", "...");
            var button = go.GetComponent<KButton>();
            if (onClick != null) button.onClick += onClick;
            var text = go.GetComponentInChildren<LocText>();
            var reference = dialog.rightButtonPrefab.GetComponentInChildren<LocText>(true);
            float fontSize = reference.enableAutoSizing ? reference.fontSizeMax : reference.fontSize;
            text.enableAutoSizing = false;
            text.fontSize = fontSize;
            text.alignment = reference.alignment;
            text.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
            text.text = label;
            var prefabRect = (RectTransform)dialog.rightButtonPrefab.transform;
            var prefabSize = dialog.rightButtonPrefab.GetComponent<LayoutElement>();
            float height = prefabSize != null && prefabSize.preferredHeight > 0f ? prefabSize.preferredHeight : prefabRect.sizeDelta.y;
            float width = prefabSize != null && prefabSize.preferredWidth > 0f ? prefabSize.preferredWidth : prefabRect.sizeDelta.x;
            width = Mathf.Max(width, Mathf.Ceil(text.GetPreferredValues(label).x) + 32f);
            var size = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            size.minHeight = size.preferredHeight = height;
            size.minWidth = size.preferredWidth = width;
            ((RectTransform)go.transform).sizeDelta = new Vector2(width, height);
            foreach (var panel in new[] { dialog.leftButtonPanel, dialog.rightButtonPanel })
                if (panel != null && panel.GetComponent<HorizontalLayoutGroup>() is { } row)
                {
                    row.spacing = ButtonGap;
                    row.childAlignment = panel == dialog.rightButtonPanel ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
                }
            return button;
        }

        /// The button prefab centers its label (a layout group and a label sized to its text): the
        /// label instead fills the row, less a margin, so its left alignment shows.
        static void LeftAlign(Transform button, LocText text)
        {
            foreach (var group in button.GetComponentsInChildren<HorizontalOrVerticalLayoutGroup>(true))
            {
                group.childAlignment = TextAnchor.MiddleLeft;
                group.childControlWidth = group.childForceExpandWidth = true;
            }
            var fitter = text.GetComponent<ContentSizeFitter>();
            if (fitter != null) fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            var layout = text.GetComponent<LayoutElement>() ?? text.gameObject.AddComponent<LayoutElement>();
            layout.flexibleWidth = 1f;
            var rect = text.rectTransform;
            rect.anchorMin = new Vector2(0f, rect.anchorMin.y);
            rect.anchorMax = new Vector2(1f, rect.anchorMax.y);
            rect.offsetMin = new Vector2(12f, rect.offsetMin.y);
            rect.offsetMax = new Vector2(-12f, rect.offsetMax.y);
        }

        static string Label(string label) => label switch
        {
            "playing" => MoonoTweaksMenu.Ui("GITHUB_LABEL_PLAYING"),
            "installed" => MoonoTweaksMenu.Ui("GITHUB_LABEL_INSTALLED"),
            "pinned" => MoonoTweaksMenu.Ui("GITHUB_LABEL_PINNED"),
            _ => MoonoTweaksMenu.Ui("GITHUB_LABEL_LATEST"),
        };

        /// A row's line: the version, its date and game update, its labels (no download size: the
        /// progress shows what is fetched once the zip's directory is read).
        static string RowText(string[] row, bool selected)
        {
            var parts = new List<string> { "<b>" + row[0] + "</b>" };
            if (row[1].Length > 0) parts.Add(row[1]);
            if (row[3].Length > 0) parts.Add(string.Format(MoonoTweaksMenu.Ui("GITHUB_FOR_UPDATE"), row[3]));
            foreach (var label in row[2].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                parts.Add("<color=#9DE07A>" + Label(label) + "</color>");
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
