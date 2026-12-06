using UnityEngine;
using UnityEngine.UI;

namespace OniMoono.GameTweaks
{
    /// The dialog the main menu's "Updated" badge opens (UpdateBadge): the game's own info dialog
    /// (InfoDialogScreen, as the Workshop loader's), titled MOONO WAS UPDATED, with the notes of
    /// every release since the version last run, newest first and whole, and GOT IT, which
    /// closes it and hides the badge; Escape closes it and leaves the badge. Notes taller than about 60% of the screen scroll, with the Mods screen's scrollbar
    /// beside them. With no notes to read, one line says the version Moono updated to and that
    /// its notes aren't available. Nothing in it links anywhere: the update is done.
    internal static class UpdatedDialog
    {
        /// The notes' most height before they scroll: this share of the screen's height (the
        /// root canvas's, in the dialog's units), and at least MinMaxHeight.
        internal const float MaxShare = 0.6f, MinMaxHeight = 440f;
        /// The room the scrollbar takes beside the notes when they scroll.
        const float BarSpace = 14f;
        /// The notes' width where the dialog leaves them room.
        const float PreferredWidth = 560f;

        /// The dialog on `parent` (the main menu); `tag`: the release Moono updated to; `notes`:
        /// TMP rich text, "" for none; `gotIt`: hides the badge.
        public static void Show(GameObject parent, string tag, string notes, System.Action gotIt)
        {
            var dialog = Util.KInstantiateUI<InfoDialogScreen>(ScreenPrefabs.Instance.InfoDialogScreen.gameObject, parent, force_active: true);
            dialog.name = "MoonoUpdatedDialog";
            dialog.SetHeader(MoonoTweaksMenu.Ui("UPDATED_TITLE"));
            if (notes.Length == 0)
            {
                // The release's name as GitHub titles it: the tag without its `v`.
                var version = tag.Trim().TrimStart('v');
                dialog.AddUI(dialog.GetPlainTextPrefab(), out var line);
                line.name = "NoNotes";
                line.SetText(string.Format(MoonoTweaksMenu.Ui("UPDATED_NO_NOTES"), "<noparse>" + version + "</noparse>"));
            }
            else AddNotes(dialog, notes);
            dialog.AddOption(MoonoTweaksMenu.Ui("UPDATED_GOT_IT"), d =>
            {
                gotIt();
                d.Deactivate();
            }, rightSide: true);
            dialog.escapeCloses = true;
            Debug.Log($"[Moono] updated badge: release notes shown ({tag})");
        }

        /// The notes in a scroll view in the dialog's content: a copy of the dialog's plain text
        /// (its font and color) in a masked viewport, the Mods screen's scrollbar beside it while
        /// they are taller than their most height (NotesFit sizes both once the dialog has its width).
        internal static void AddNotes(InfoDialogScreen dialog, string notes) => Build(dialog, null, notes, fill: false);

        /// The versions dialog's notes pane, in `parent` (beside the list): as tall as MaxShare of
        /// the screen whatever the notes, scrolling past that; NotesFit.Show sets the notes.
        internal static NotesFit NotesPane(InfoDialogScreen dialog, Transform parent) => Build(dialog, parent, " ", fill: true);

        static NotesFit Build(InfoDialogScreen dialog, Transform parent, string notes, bool fill)
        {
            dialog.AddUI(dialog.GetPlainTextPrefab(), out var item);
            var source = item.GetComponentInChildren<LocText>(true);
            var content = item.transform.parent;

            var area = new GameObject("NotesScroll", typeof(RectTransform));
            area.transform.SetParent(parent != null ? parent : content, worldPositionStays: false);
            if (parent == null) area.transform.SetSiblingIndex(item.transform.GetSiblingIndex());
            // Transparent, so the wheel scrolls anywhere over the notes.
            area.AddComponent<Image>().color = Color.clear;
            var size = area.AddComponent<LayoutElement>();
            size.preferredWidth = PreferredWidth;
            size.flexibleWidth = 1f;
            size.minHeight = size.preferredHeight = 0f;

            var viewport = new GameObject("Viewport", typeof(RectTransform)).GetComponent<RectTransform>();
            viewport.SetParent(area.transform, worldPositionStays: false);
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.pivot = new Vector2(0f, 1f);
            viewport.offsetMin = viewport.offsetMax = Vector2.zero;
            viewport.gameObject.AddComponent<RectMask2D>();

            var text = Object.Instantiate(source.gameObject, viewport, worldPositionStays: false).GetComponent<LocText>();
            text.name = "Notes";
            foreach (var fitter in text.GetComponents<ContentSizeFitter>()) Object.DestroyImmediate(fitter);
            foreach (var element in text.GetComponents<LayoutElement>()) Object.DestroyImmediate(element);
            text.richText = true;
            text.alignment = TMPro.TextAlignmentOptions.TopLeft;
            text.text = notes;
            var rect = text.rectTransform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = Vector2.zero;
            item.gameObject.SetActive(false);
            Object.Destroy(item.gameObject);

            var scroll = area.AddComponent<KScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.viewport = viewport;
            scroll.content = rect;
            Scrollbar bar = null;
            var mods = ScreenPrefabs.Instance.modsMenu != null ? ScreenPrefabs.Instance.modsMenu.GetComponentInChildren<KScrollRect>(true) : null;
            if (mods != null)
            {
                scroll.verticalScrollInertiaScale = mods.verticalScrollInertiaScale;
                if (mods.verticalScrollbar != null)
                {
                    bar = Object.Instantiate(mods.verticalScrollbar.gameObject, area.transform, worldPositionStays: false).GetComponent<Scrollbar>();
                    bar.name = "Scrollbar";
                    var barRect = (RectTransform)bar.transform;
                    barRect.anchorMin = new Vector2(1f, 0f);
                    barRect.anchorMax = Vector2.one;
                    barRect.pivot = new Vector2(1f, 1f);
                    barRect.anchoredPosition = Vector2.zero;
                    barRect.sizeDelta = new Vector2(Mathf.Min(barRect.rect.width > 0f ? barRect.rect.width : 8f, BarSpace - 4f), 0f);
                    bar.direction = Scrollbar.Direction.BottomToTop;
                    scroll.verticalScrollbar = bar;
                    scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
                }
            }
            var fit = area.AddComponent<NotesFit>();
            fit.Init(size, viewport, text, bar, scroll, fill);
            return fit;
        }
    }

    /// Sizes the notes of the "Updated" and update dialogs once the dialog has its width (and
    /// again if it or the screen's height changes): the scroll view as tall as the notes, up to
    /// UpdatedDialog.MaxShare of the screen's height, the notes' rect their full height, and the
    /// scrollbar shown only when they scroll.
    sealed class NotesFit : MonoBehaviour
    {
        /// New notes (the versions dialog's selection): sized again, from the top.
        internal void Show(string notes)
        {
            text.text = notes;
            text.rectTransform.anchoredPosition = Vector2.zero;
            width = -1f;
        }

        LayoutElement size;
        RectTransform viewport;
        LocText text;
        Scrollbar bar;
        KScrollRect scroll;
        float width = -1f, screen = -1f;
        const float BarSpace = 14f;

        bool fill;

        internal void Init(LayoutElement size, RectTransform viewport, LocText text, Scrollbar bar, KScrollRect scroll, bool fill)
        {
            this.fill = fill;
            this.scroll = scroll;
            this.size = size;
            this.viewport = viewport;
            this.text = text;
            this.bar = bar;
        }

        void LateUpdate()
        {
            float full = ((RectTransform)transform).rect.width;
            var canvas = GetComponentInParent<Canvas>();
            float tall = canvas != null ? ((RectTransform)canvas.rootCanvas.transform).rect.height : 0f;
            if (full <= 0f || (Mathf.Approximately(full, width) && Mathf.Approximately(tall, screen))) return;
            width = full;
            screen = tall;
            float most = Mathf.Max(UpdatedDialog.MinMaxHeight, Mathf.Floor(tall * UpdatedDialog.MaxShare));
            float room = bar != null ? full - BarSpace : full;
            float height = Mathf.Ceil(text.GetPreferredValues(text.text, room, 0f).y);
            bool scrolls = bar != null && height > most;
            if (!scrolls) height = Mathf.Ceil(text.GetPreferredValues(text.text, full, 0f).y);
            viewport.offsetMax = new Vector2(scrolls ? -BarSpace : 0f, 0f);
            text.rectTransform.sizeDelta = new Vector2(0f, height);
            size.minHeight = size.preferredHeight = fill ? most : Mathf.Min(height, most);
            // Notes that fit don't scroll, and have no scrollbar: the scroll view would show it
            // again while it holds it.
            scroll.vertical = scrolls;
            scroll.verticalScrollbar = scrolls ? bar : null;
            if (!scrolls) text.rectTransform.anchoredPosition = Vector2.zero;
            if (bar != null) bar.gameObject.SetActive(scrolls);
            LayoutRebuilder.MarkLayoutForRebuild((RectTransform)transform.parent);
        }
    }
}
