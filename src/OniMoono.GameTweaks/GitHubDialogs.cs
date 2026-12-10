using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace OniMoono.GameTweaks
{
    /// The GitHub install's dialogs (docs/INSTALL-MODES.md, "GitHub install"; the host's
    /// OniMoono.Host.GitHubUpdate does the work, or asks the sandbox's launcher to): the update
    /// dialog the main menu's update badge opens (the notes, UPDATE, OTHER VERSIONS…, CLOSE), the
    /// progress while Moono downloads and installs a version (a bar, the step and its size,
    /// CANCEL), the error when that fails (the reason, the details, TRY AGAIN where it can help,
    /// CLOSE; the current version stays), and the versions dialog (a release or an installed
    /// version to use, BACK TO LATEST). All are the game's own info dialog (InfoDialogScreen), as
    /// UpdatedDialog. A finished update or switch restarts the game into the version
    /// (App.Restart). Shown on GitHub installs only: Install is called for them alone.
    internal static class GitHubDialogs
    {
        /// The host's: a request (op, version) and the status after it; the status alone; the
        /// versions dialog's rows; what to do before the restart.
        static Func<string, string, string[]> send;
        static Func<string[]> status;
        static Func<string[][]> versions;
        static System.Action beforeRestart;
        /// The host's: a version's release page and its zip's download link (GitHubUpdate.Links).
        static Func<string, string[]> links;
        /// The version the update dialog showed (the badge's), for the failure's links when the
        /// updater couldn't learn Latest.
        static string shownVersion;

        /// The host's status of the running request.
        internal static string[] Poll() => status?.Invoke();

        /// Whether this is a GitHub install (the host installed the dialogs).
        internal static bool Installed => send != null;

        public static void Install(Func<string, string, string[]> request, Func<string[]> poll, Func<string[][]> rows, System.Action restart,
            Func<string, string[]> releaseLinks)
        {
            links = releaseLinks;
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
            shownVersion = tag.Trim().TrimStart('v');
            dialog.AddPlainText(string.Format(MoonoTweaksMenu.Ui("GITHUB_NEW_VERSION"), "<noparse>" + shownVersion + "</noparse>"));
            ReleasePageLink(dialog, shownVersion);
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
            dialog.AddSpacer(4f);
            var fill = AddProgressBar(dialog);
            dialog.AddUI(dialog.GetPlainTextPrefab(), out var detailLine);
            detailLine.name = "ProgressDetail";
            var detail = detailLine.GetComponentInChildren<LocText>(true);
            detail.text = "\u00A0";
            dialog.AddOption(false, out var cancel, out var cancelText);
            cancelText.text = MoonoTweaksMenu.Ui("GITHUB_CANCEL");
            cancel.onClick += () =>
            {
                cancel.isInteractable = false;
                send("update-cancel", null);
            };
            dialog.escapeCloses = false;
            var watch = dialog.gameObject.AddComponent<ProgressWatch>();
            watch.Init(text, detail, fill, answer, finished =>
            {
                dialog.Deactivate();
                if (finished[0] == "done") Restart(parent, finished[6]);
                else if (finished[4] != "Canceled") ShowFailure(parent, op, version, finished);
            });
        }

        /// The bar under the progress dialog's first line, as the research screen's tech bars
        /// (ResearchEntry's prefab): 21 high, a black line around a gray track, and the fill in
        /// the game's progress color (ProgressBarsConfig's "ProgressBar", which ProgressBar and
        /// BuildingHP use too). The fill is anchored to the share done; ProgressWatch moves it.
        static RectTransform AddProgressBar(InfoDialogScreen dialog)
        {
            var bar = new GameObject("ProgressBar", typeof(RectTransform), typeof(LayoutElement));
            bar.transform.SetParent(dialog.contentContainer.transform, worldPositionStays: false);
            var size = bar.GetComponent<LayoutElement>();
            size.minHeight = size.preferredHeight = 21f;
            size.flexibleHeight = 0f;
            size.flexibleWidth = 1f;
            Inset(BarImage("Box", bar.transform, new Color32(0, 0, 0, 255)), 1f);
            var track = BarImage("Track", bar.transform, new Color32(133, 133, 133, 255));
            Inset(track, 2f);
            var fill = BarImage("Fill", track, ProgressColor());
            fill.anchorMin = Vector2.zero;
            fill.anchorMax = new Vector2(0f, 1f);
            fill.offsetMin = fill.offsetMax = Vector2.zero;
            return fill;
        }

        static RectTransform BarImage(string name, Transform parent, Color color)
        {
            var rect = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            rect.SetParent(parent, worldPositionStays: false);
            var image = rect.GetComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return rect;
        }

        static void Inset(RectTransform rect, float by)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(by, by);
            rect.offsetMax = new Vector2(-by, -by);
        }

        /// ProgressBarsConfig's "ProgressBar" color (a Resources asset), or its U60 value when the
        /// asset can't load.
        static Color ProgressColor()
        {
            try
            {
                return ProgressBarsConfig.Instance.GetBarColor("ProgressBar");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Moono] github: ProgressBarsConfig didn't load ({e.GetType().Name}); the bar takes its U60 color");
                return new Color32(251, 176, 59, 255);
            }
        }

        /// The progress dialog's first line for a status: the version once it is known.
        internal static string ProgressText(string[] s) => s[1].Length == 0 ? MoonoTweaksMenu.Ui("GITHUB_CHECKING")
            : string.Format(MoonoTweaksMenu.Ui("GITHUB_UPDATING"), "<noparse>" + s[1] + "</noparse>");

        /// The line under the bar for a status's step (GitHubUpdate.Status), and the bar's share
        /// (null: not known, an indeterminate bar).
        internal static (string Text, float? Share) ProgressDetail(string[] s)
        {
            var step = s.Length > 7 ? s[7] : "";
            long.TryParse(s[2], out var done);
            long.TryParse(s[3], out var total);
            switch (step)
            {
                case "downloading":
                    if (total > 0) return (string.Format(MoonoTweaksMenu.Ui("GITHUB_PROGRESS"), Size(done), Size(total)), DownloadSize.Fraction(done, total));
                    return (done > 0 ? string.Format(MoonoTweaksMenu.Ui("GITHUB_DOWNLOADED"), Size(done)) : "", null);
                case "copying": return (MoonoTweaksMenu.Ui("GITHUB_COPYING"), DownloadSize.Fraction(done, total));
                case "unpacking": return (MoonoTweaksMenu.Ui("GITHUB_UNPACKING"), DownloadSize.Fraction(done, total));
                case "installing": return (MoonoTweaksMenu.Ui("GITHUB_INSTALLING"), 1f);
                default: return ("", null);
            }
        }

        static string Size(long bytes) => DownloadSize.Format(bytes, MoonoTweaksMenu.Ui("GITHUB_KB"), MoonoTweaksMenu.Ui("GITHUB_MB"), MoonoTweaksMenu.Ui("GITHUB_GB"),
            System.Globalization.CultureInfo.CurrentCulture);

        /// The version is installed: the game restarts into it.
        static void Restart(GameObject parent, string version)
        {
            Debug.Log($"[Moono] github: {version} is ready; the restart offered");
            var dialog = Util.KInstantiateUI<InfoDialogScreen>(ScreenPrefabs.Instance.InfoDialogScreen.gameObject, parent, force_active: true);
            dialog.name = "MoonoUpdateRestart";
            dialog.SetHeader(MoonoTweaksMenu.Ui("GITHUB_TITLE"));
            dialog.AddPlainText(string.Format(MoonoTweaksMenu.Ui(MoonoTweaksMenu.RestartCloses ? "GITHUB_READY" : "GITHUB_RESTARTING"), "<noparse>" + version + "</noparse>"));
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
            // A download that failed: the release's page, and its zip's link for a download by
            // hand or through a mirror (where github.com loads but its download host doesn't).
            if (s[4] is "Unreachable" or "Busy" or "Damaged" or "Other" && links != null)
            {
                // Room for four buttons with the gap between the groups.
                Widen(dialog, 700f);
                var link = links(s[1].Length > 0 ? s[1] : version != null && version != "latest" ? version : shownVersion);
                Option(dialog, MoonoTweaksMenu.Ui("GITHUB_OPEN_PAGE"), primary: false, right: false, () =>
                {
                    Debug.Log($"[Moono] github: the release page opened ({link[0]})");
                    Application.OpenURL(link[0]);
                });
                if (link[1].Length > 0)
                {
                    KButton copy = null;
                    copy = Option(dialog, MoonoTweaksMenu.Ui("GITHUB_COPY_LINK"), primary: false, right: false, () =>
                    {
                        // GUIUtility (IMGUI) isn't among this assembly's references: by name.
                        Type.GetType("UnityEngine.GUIUtility, UnityEngine.IMGUIModule")?.GetProperty("systemCopyBuffer")?.SetValue(null, link[1]);
                        copy.GetComponentInChildren<LocText>().text = MoonoTweaksMenu.Ui("GITHUB_LINK_COPIED");
                        Debug.Log($"[Moono] github: the download link copied ({link[1]})");
                    });
                }
            }
            Option(dialog, MoonoTweaksMenu.Ui("GITHUB_CLOSE"), primary: !again, right: true, dialog.Deactivate);
            if (again)
                Option(dialog, MoonoTweaksMenu.Ui("GITHUB_TRY_AGAIN"), primary: true, right: true, () =>
                {
                    dialog.Deactivate();
                    Run(parent, op, version);
                });
            dialog.escapeCloses = true;
        }

        /// The info dialog `width` wide (its own is 520).
        static void Widen(InfoDialogScreen dialog, float width)
        {
            if (dialog.transform.Find("Layout") is not RectTransform frame) return;
            if (frame.GetComponent<LayoutElement>() is { } frameSize) frameSize.minWidth = frameSize.preferredWidth = width;
            frame.sizeDelta = new Vector2(width, frame.sizeDelta.y);
        }

        /// The update dialog's small "Release page" link, beside its first line (the version):
        /// opens the release's page on github.com.
        static void ReleasePageLink(InfoDialogScreen dialog, string version)
        {
            if (links == null) return;
            var content = dialog.contentContainer.transform;
            var line = content.GetChild(content.childCount - 1);
            var row = new GameObject("TitleRow", typeof(RectTransform));
            row.transform.SetParent(content, worldPositionStays: false);
            row.transform.SetSiblingIndex(line.GetSiblingIndex());
            var across = row.AddComponent<HorizontalLayoutGroup>();
            across.childControlWidth = across.childControlHeight = true;
            across.childForceExpandWidth = across.childForceExpandHeight = false;
            across.childAlignment = TextAnchor.MiddleLeft;
            across.spacing = 12f;
            line.SetParent(row.transform, worldPositionStays: false);
            var lineSize = line.GetComponent<LayoutElement>() ?? line.gameObject.AddComponent<LayoutElement>();
            lineSize.flexibleWidth = 1f;
            var source = line.GetComponentInChildren<LocText>(true);
            var link = UnityEngine.Object.Instantiate(source.gameObject, row.transform, worldPositionStays: false).GetComponent<LocText>();
            link.name = "ReleasePage";
            foreach (var fitter in link.GetComponents<ContentSizeFitter>()) UnityEngine.Object.DestroyImmediate(fitter);
            link.text = "<u>" + MoonoTweaksMenu.Ui("GITHUB_RELEASE_PAGE") + "</u>";
            link.fontSize = Mathf.Max(10f, source.fontSize - 2f);
            link.color = new Color32(143, 184, 232, 255);
            link.alignment = TMPro.TextAlignmentOptions.MidlineRight;
            link.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
            link.raycastTarget = true;
            Fit(link, 2f);
            var page = links(version)[0];
            link.gameObject.AddComponent<Button>().onClick.AddListener(() =>
            {
                Debug.Log($"[Moono] github: the release page opened ({page})");
                Application.OpenURL(page);
            });
        }

        /// The versions dialog: each installed version and each release the updater can install,
        /// newest first, with its tags, in a list at the left (a third of the width); the chosen
        /// one's notes at the right, as tall as the dialog lets them (UpdatedDialog.MaxShare of the
        /// screen), scrolling past that. USE THIS VERSION switches to it (downloading it when
        /// needed), BACK TO LATEST unpins.
        internal static void ShowVersions(GameObject parent)
        {
            var rows = versions?.Invoke() ?? new string[0][];
            var dialog = Util.KInstantiateUI<InfoDialogScreen>(ScreenPrefabs.Instance.InfoDialogScreen.gameObject, parent, force_active: true);
            dialog.name = "MoonoVersionsDialog";
            dialog.SetHeader(MoonoTweaksMenu.Ui("GITHUB_VERSIONS_TITLE"));
            string chosen = null;
            // Each row: its button and what shows it selected or not.
            var shown = new List<(string[] Row, System.Action<bool> Selected)>();
            NotesFit notes = null;
            KButton use = null;
            void Select(string[] row)
            {
                chosen = row[0];
                foreach (var (r, selected) in shown) selected(r[0] == chosen);
                notes?.Show(row[6].Length > 0 ? row[6] : " ");
                if (use != null) use.isInteractable = row[5] == "1" && !row[2].Contains("playing");
            }
            if (rows.Length <= 1) dialog.AddPlainText(MoonoTweaksMenu.Ui("GITHUB_NO_VERSIONS"));
            // The two panes: the list (scrolling when it is longer than the notes' height) and the notes.
            var panes = new GameObject("Panes", typeof(RectTransform));
            panes.transform.SetParent(dialog.contentContainer.transform, worldPositionStays: false);
            var paneRow = panes.AddComponent<HorizontalLayoutGroup>();
            paneRow.spacing = 12f;
            paneRow.childControlWidth = paneRow.childControlHeight = true;
            paneRow.childForceExpandWidth = false;
            paneRow.childForceExpandHeight = true;
            var panesSize = panes.AddComponent<LayoutElement>();
            panesSize.preferredWidth = 860f;
            panesSize.flexibleWidth = 1f;
            // The dialog is 520 wide; the panes want more.
            Widen(dialog, 900f);
            var listArea = new GameObject("ListScroll", typeof(RectTransform));
            listArea.transform.SetParent(panes.transform, worldPositionStays: false);
            listArea.AddComponent<Image>().color = Color.clear;
            var listSize = listArea.AddComponent<LayoutElement>();
            listSize.minWidth = listSize.preferredWidth = 290f;
            listSize.flexibleWidth = 0f;
            var listViewport = new GameObject("Viewport", typeof(RectTransform)).GetComponent<RectTransform>();
            listViewport.SetParent(listArea.transform, worldPositionStays: false);
            listViewport.anchorMin = Vector2.zero;
            listViewport.anchorMax = Vector2.one;
            listViewport.offsetMin = listViewport.offsetMax = Vector2.zero;
            listViewport.gameObject.AddComponent<RectMask2D>();
            var list = new GameObject("List", typeof(RectTransform)).GetComponent<RectTransform>();
            list.SetParent(listViewport, worldPositionStays: false);
            list.anchorMin = new Vector2(0f, 1f);
            list.anchorMax = Vector2.one;
            list.pivot = new Vector2(0.5f, 1f);
            list.offsetMin = list.offsetMax = Vector2.zero;
            var column = list.gameObject.AddComponent<VerticalLayoutGroup>();
            column.spacing = 2f;
            column.childControlWidth = column.childControlHeight = true;
            column.childForceExpandWidth = true;
            column.childForceExpandHeight = false;
            column.childAlignment = TextAnchor.UpperLeft;
            list.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var listScroll = listArea.AddComponent<KScrollRect>();
            listScroll.horizontal = false;
            listScroll.vertical = true;
            listScroll.movementType = ScrollRect.MovementType.Clamped;
            listScroll.viewport = listViewport;
            listScroll.content = list;
            // The Load screen's save row (its colony view's SaveTemplate): dark, left-aligned, the
            // version and its tags.
            var template = ScreenPrefabs.Instance.LoadScreen != null && ScreenPrefabs.Instance.LoadScreen.colonyViewRoot != null
                ? ScreenPrefabs.Instance.LoadScreen.colonyViewRoot.GetComponent<HierarchyReferences>()?.GetReference<RectTransform>("SaveTemplate") : null;
            foreach (var row in rows)
            {
                var captured = row;
                if (template != null && SaveRow(list, template, row) is { } made)
                {
                    var (rowButton, state) = made;
                    rowButton.onClick += () => Select(captured);
                    void Show(bool selected)
                    {
                        if (state == null || !rowButton.isInteractable) return;
                        state.SetState(selected ? ImageToggleState.State.Active : ImageToggleState.State.Inactive);
                        state.ResetColor();
                    }
                    shown.Add((row, Show));
                    continue;
                }
                var go = Util.KInstantiateUI(dialog.GetSecondaryButtonPrefab(), list.gameObject, force_active: true);
                go.name = "Version " + row[0];
                var button = go.GetComponent<KButton>();
                var text = go.GetComponentInChildren<LocText>();
                text.alignment = TMPro.TextAlignmentOptions.MidlineLeft;
                text.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
                LeftAlign(go.transform, text);
                button.onClick += () => Select(captured);
                // Releases for another game update are listed grayed.
                if (row[5] != "1") button.isInteractable = false;
                text.text = RowText(row, false);
                shown.Add((row, selected => text.text = RowText(captured, selected)));
            }
            notes = UpdatedDialog.NotesPane(dialog, panes.transform);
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

        /// A version's row as the Load screen's save row: the version where the save's name is
        /// (no date: the version is one), "for another game update" where its date is, a tag (the save row's NEWEST label)
        /// for each of latest, playing, pinned and installed; no Load button or DLC icons. A release for
        /// another game update is disabled. Null when the template isn't as expected.
        static (KButton Button, ImageToggleState State)? SaveRow(Transform list, RectTransform template, string[] row)
        {
            var go = Util.KInstantiateUI(template.gameObject, list.gameObject, force_active: true);
            go.name = "Version " + row[0];
            var refs = go.GetComponent<HierarchyReferences>();
            var button = go.GetComponent<KButton>();
            if (refs == null || button == null || !refs.HasReference("SaveText") || !refs.HasReference("DateText") || !refs.HasReference("NewestLabel"))
            {
                UnityEngine.Object.Destroy(go);
                return null;
            }
            button.ClearOnClick();
            // One line: the version and its tags; not the save row's tall card.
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
            // No date: the version is one. Only a release for another game update says so, dimmer.
            var dateText = refs.GetReference<RectTransform>("DateText").GetComponent<LocText>();
            dateText.text = row[5] != "1" ? MoonoTweaksMenu.Ui("GITHUB_OTHER_GAME") : "";
            dateText.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
            Fit(dateText, 12f);
            foreach (var hidden in new[] { "AutoLabel", "LoadButton", "DLCIconPrefab" })
                if (refs.HasReference(hidden)) refs.GetReference<RectTransform>(hidden).gameObject.SetActive(false);
            // The tags after the version, small: the save row's NEWEST label as plain green text.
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
                // installed: on disk (the playing version is, and says playing).
                if (label is not ("latest" or "playing" or "pinned" or "installed") || (label == "installed" && row[2].Contains("playing"))) continue;
                var copy = Util.KInstantiateUI(tag, tags.gameObject, force_active: true);
                copy.name = "Tag " + label;
                // Plain dim-green text: no box or outline.
                foreach (var back in copy.GetComponents<Image>()) back.enabled = false;
                foreach (var line in copy.GetComponents<Outline>()) line.enabled = false;
                float width = 0f;
                foreach (var t in copy.GetComponentsInChildren<LocText>(true))
                {
                    t.key = "";
                    t.fontSize = 12;
                    t.color = new Color(0.616f, 0.878f, 0.478f, 0.75f);
                    t.text = Label(label);
                    width = Mathf.Max(width, Mathf.Ceil(t.GetPreferredValues(t.text).x));
                }
                var tagSize = copy.GetComponent<LayoutElement>() ?? copy.AddComponent<LayoutElement>();
                tagSize.minHeight = tagSize.preferredHeight = 20f;
                tagSize.minWidth = tagSize.preferredWidth = width + 4f;
                tagSize.flexibleWidth = 0f;
            }
            var size = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            size.minWidth = 0f;
            size.preferredWidth = -1f;
            size.flexibleWidth = 1f;
            size.minHeight = size.preferredHeight = 36f;
            var state = go.GetComponent<ImageToggleState>();
            if (state != null)
            {
                // The save row's own states read inverted in a list: its selected row is darker
                // than the rest. Every row dark, hover lighter, the selected one clearly lighter.
                state.colorStyleSetting = null;
                state.InactiveColour = new Color32(44, 48, 62, 255);
                state.HoverColour = new Color32(62, 67, 87, 255);
                state.ActiveColour = new Color32(96, 106, 142, 255);
                state.DisabledColour = new Color32(38, 41, 52, 255);
                state.DisabledHoverColor = state.DisabledColour;
            }
            if (row[5] != "1")
            {
                button.isInteractable = false;
                state?.SetState(ImageToggleState.State.Disabled);
            }
            else state?.SetState(ImageToggleState.State.Inactive);
            // SetState leaves the color alone when the state is unchanged.
            state?.ResetColor();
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

        /// A row's line (when the Load screen's row isn't there): the version and its labels (no date:
        /// the version is one; no download size: the progress shows what is fetched).
        static string RowText(string[] row, bool selected)
        {
            var parts = new List<string> { "<b>" + row[0] + "</b>" };

            foreach (var label in row[2].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                parts.Add("<color=#9DE07A>" + Label(label) + "</color>");
            if (row[5] != "1") parts.Add(MoonoTweaksMenu.Ui("GITHUB_OTHER_GAME"));
            return (selected ? "▶ " : "   ") + string.Join("  ·  ", parts);
        }
    }

    /// Polls the host while a request runs (4 times a second: the host counts the bytes as they
    /// arrive): the progress lines and the bar, then the end (done or failed), which it hands
    /// over once. Each frame the bar's fill eases toward the share polled, or, while the size
    /// isn't known, a short segment sweeps across it.
    sealed class ProgressWatch : MonoBehaviour
    {
        LocText text, detail;
        RectTransform fill;
        Action<string[]> ended;
        float next, shown;
        float? share;
        bool over;

        internal void Init(LocText text, LocText detail, RectTransform fill, string[] first, Action<string[]> ended)
        {
            this.text = text;
            this.detail = detail;
            this.fill = fill;
            this.ended = ended;
            Show(first);
        }

        void Update()
        {
            Animate();
            if (over || Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.25f;
            Show(GitHubDialogs.Poll());
        }

        void Animate()
        {
            if (fill == null) return;
            if (share is not { } target)
            {
                float at = Mathf.PingPong(Time.unscaledTime * 0.8f, 1f) * 0.75f;
                fill.anchorMin = new Vector2(at, 0f);
                fill.anchorMax = new Vector2(at + 0.25f, 1f);
                shown = 0f;
                return;
            }
            // Back at once (a new step), forward over about a poll.
            shown = target < shown ? target : Mathf.MoveTowards(shown, target, Mathf.Max(target - shown, 0.02f) * Time.unscaledDeltaTime * 6f);
            fill.anchorMin = Vector2.zero;
            fill.anchorMax = new Vector2(shown, 1f);
        }

        void Show(string[] s)
        {
            if (over || s == null || s.Length < 7) return;
            text.text = GitHubDialogs.ProgressText(s);
            var (line, part) = GitHubDialogs.ProgressDetail(s);
            detail.text = line.Length > 0 ? line : "\u00A0";
            share = part;
            if (s[0] == "done" || s[0] == "failed")
            {
                over = true;
                ended(s);
            }
        }
    }
}
