// Changes made from inside the canvas update, lines "PROBE ... RD ...": which of them Unity logs an
// error for (ONI's crash reporter turns any logged error into its error dialog). A canvas
// element of the probe's own, queued for the graphic rebuild (actions run in its PreRender) or the
// layout rebuild (in its PostLayout), makes one change at a time to the probe's canvas: texts,
// images, sizes, activation, objects created. Each line gives the action, the phase and the
// errors logged in that frame:
//   RD <phase> <action> errors=<n> [<first error, 100 characters>]
// For the TextMeshPro text the action changes, its state after the next frame and 10 frames
// later. With PROBE_SCENARIO=rebuilddirty only this probe runs (at the main menu,
// tests/e2e/probe-rebuilddirty.yaml); it ends with a RebuildDirtyProbeDone canvas.
// RebuildDirtyTests encodes the results.
//
// Observed in the original (U60 766087, Linux player):
//   graphic rebuild: TextMeshProUGUI changes (text, color, size, font size, Set*Dirty, shown,
//   made) log nothing, and the text is not laid out again until it is changed outside a rebuild
//   (havePropertiesChanged stays true; a text shown or made there stays empty). Image and legacy
//   Text changes log "Trying to add ... for graphic rebuild" (Image shown or made: 3, Mask
//   enabled: 2, nested Canvas enabled: 1 for its Image). Disabling or hiding any graphic or a
//   ScrollRect logs "Trying to remove ...". A ScrollRect enabled or given a content, a layout
//   group or RectMask2D enabled, a CanvasGroup's alpha: nothing.
//   layout rebuild: only the removals log (hiding or disabling a graphic or a ScrollRect).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SemanticsProbe
{
    public class RebuildDirty : MonoBehaviour
    {
        sealed class Hook : ICanvasElement
        {
            public Transform Root;
            public CanvasUpdate When;
            public System.Action Act;
            public Transform transform => Root;
            public void Rebuild(CanvasUpdate executing)
            {
                if (executing != When || Act == null) return;
                var a = Act;
                Act = null;
                try { a(); }
                catch (Exception e) { RebuildDirty.L("exception " + e.GetType().Name + ": " + e.Message); }
            }
            public void LayoutComplete() { }
            public void GraphicUpdateComplete() { }
            public bool IsDestroyed() => Root == null;
        }

        static void L(string s) => Rec.Log("RD " + s);

        readonly List<string> errors = new();
        Canvas canvas;
        TextMeshProUGUI tmp, tmpOff, tmpOn;
        Image img, imgOff, imgOn;
        Text txt;
        ScrollRect scroll, scroll2;
        RectTransform content2a, content2b;
        VerticalLayoutGroup vlg;
        Mask mask;
        RectMask2D rectMask;
        CanvasGroup group;
        Canvas nested;
        TMP_FontAsset font;
        int n;
        TextMeshProUGUI made;

        static string State(TextMeshProUGUI t)
        {
            if (t == null) return "null";
            var info = t.textInfo;
            string c = "-", size = "-";
            if (info != null && info.characterCount > 0)
            {
                size = info.characterInfo[0].pointSize.ToString("0.#");
                var m = info.meshInfo[0];
                if (m.colors32 != null && m.colors32.Length > 0) c = m.colors32[0].r + "," + m.colors32[0].g;
            }
            return "changed=" + t.havePropertiesChanged + " chars=" + (info == null ? -1 : info.characterCount) + " parsed='" + t.GetParsedText() + "' pt=" + size + " col=" + c
                + " w=" + t.rectTransform.rect.width.ToString("0.#") + " cr.cull=" + t.canvasRenderer.cull + " active=" + t.isActiveAndEnabled;
        }

        void OnLog(string message, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors.Add(message);
        }

        RectTransform Rect(string name, float w, float h)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(canvas.transform, false);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = new Vector2(-300 + (n++ % 6) * 110, 200 - (n / 6) * 40);
            return rt;
        }

        TextMeshProUGUI Tmp(string name)
        {
            var t = Rect(name, 100, 30).gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null) t.font = font;
            t.fontSize = 14;
            t.text = name;
            return t;
        }

        Image Img(string name) => Rect(name, 30, 30).gameObject.AddComponent<Image>();

        List<(string name, System.Action act, System.Action reset)> Actions()
        {
            int k = 0;
            return new List<(string, System.Action, System.Action)>
            {
                ("tmp.text", () => tmp.text = "t" + (++k), null),
                ("tmp.color", () => tmp.color = new Color(1f, (k++ % 2) * 0.5f, 0f), null),
                ("tmp.fontSize", () => tmp.fontSize += 1, null),
                ("tmp.size", () => tmp.rectTransform.sizeDelta += new Vector2(5, 0), null),
                ("tmp.move", () => tmp.rectTransform.anchoredPosition += new Vector2(1, 0), null),
                ("tmp.SetVerticesDirty", () => tmp.SetVerticesDirty(), null),
                ("tmp.SetMaterialDirty", () => tmp.SetMaterialDirty(), null),
                ("tmp.SetLayoutDirty", () => tmp.SetLayoutDirty(), null),
                ("tmp.SetAllDirty", () => tmp.SetAllDirty(), null),
                ("tmp.ForceMeshUpdate", () => { tmp.text = "f" + (++k); tmp.ForceMeshUpdate(); }, null),
                ("tmp.KForceUpdateDirty", () =>
                {
                    tmp.text = "k" + (++k);
                    var m = typeof(TextMeshProUGUI).GetMethod("KForceUpdateDirty", Type.EmptyTypes);
                    if (m == null) L("no KForceUpdateDirty");
                    else m.Invoke(tmp, null);
                }, null),
                ("tmpOff.hide", () => tmpOff.gameObject.SetActive(false), () => tmpOff.gameObject.SetActive(true)),
                ("tmpOn.show", () => tmpOn.gameObject.SetActive(true), () => tmpOn.gameObject.SetActive(false)),
                ("img.color", () => img.color = new Color(1f, (k++ % 2) * 0.5f, 0f), null),
                ("img.size", () => img.rectTransform.sizeDelta += new Vector2(1, 0), null),
                ("img.SetMaterialDirty", () => img.SetMaterialDirty(), null),
                ("imgOff.hide", () => imgOff.gameObject.SetActive(false), () => imgOff.gameObject.SetActive(true)),
                ("imgOn.show", () => imgOn.gameObject.SetActive(true), () => imgOn.gameObject.SetActive(false)),
                ("img.disable", () => img.enabled = false, () => img.enabled = true),
                ("txt.text", () => { if (txt != null) txt.text = "x" + (++k); }, null),
                ("new.img", () => Img("NewImg"), null),
                ("new.tmp", () => made = Tmp("NewTmp"), null),
                ("scroll.enable", () => scroll.enabled = true, () => scroll.enabled = false),
                ("scroll.content", () => scroll2.content = scroll2.content == content2a ? content2b : content2a, null),
                ("scroll.disable", () => scroll2.enabled = false, () => scroll2.enabled = true),
                ("vlg.enable", () => vlg.enabled = true, () => vlg.enabled = false),
                ("mask.enable", () => mask.enabled = true, () => mask.enabled = false),
                ("rectmask.enable", () => rectMask.enabled = true, () => rectMask.enabled = false),
                ("group.alpha", () => group.alpha = group.alpha > 0.5f ? 0.3f : 1f, null),
                ("canvas.enable", () => nested.enabled = true, () => nested.enabled = false),
            };
        }

        IEnumerator Start()
        {
            for (int i = 0; i < 30; i++) yield return null;
            var cgo = new GameObject("RdCanvas", typeof(RectTransform));
            DontDestroyOnLoad(cgo);
            canvas = cgo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32003;
            font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(f => f.name == "NotoSans-Regular");
            tmp = Tmp("Tmp");
            tmpOff = Tmp("TmpOff");
            tmpOn = Tmp("TmpOn");
            tmpOn.gameObject.SetActive(false);
            img = Img("Img");
            imgOff = Img("ImgOff");
            imgOn = Img("ImgOn");
            imgOn.gameObject.SetActive(false);
            Font legacy = null;
            foreach (var name in new[] { "LegacyRuntime.ttf", "Arial.ttf" })
            {
                try { legacy = Resources.GetBuiltinResource<Font>(name); }
                catch (Exception) { }
                if (legacy != null) break;
            }
            txt = Rect("Txt", 100, 30).gameObject.AddComponent<Text>();
            txt.font = legacy;
            txt.text = "txt";
            var view = Rect("Scroll", 60, 60);
            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(view, false);
            scroll = view.gameObject.AddComponent<ScrollRect>();
            scroll.content = (RectTransform)content.transform;
            scroll.enabled = false;
            var view2 = Rect("Scroll2", 60, 60);
            content2a = (RectTransform)new GameObject("Content2a", typeof(RectTransform)).transform;
            content2a.SetParent(view2, false);
            content2b = (RectTransform)new GameObject("Content2b", typeof(RectTransform)).transform;
            content2b.SetParent(view2, false);
            scroll2 = view2.gameObject.AddComponent<ScrollRect>();
            scroll2.content = content2a;
            var box = Rect("Box", 60, 60);
            vlg = box.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.enabled = false;
            var inBox = new GameObject("InBox", typeof(RectTransform));
            inBox.transform.SetParent(box, false);
            inBox.AddComponent<Image>();
            var masked = Img("Masked");
            mask = masked.gameObject.AddComponent<Mask>();
            mask.enabled = false;
            var child = new GameObject("MaskedChild", typeof(RectTransform));
            child.transform.SetParent(masked.transform, false);
            child.AddComponent<Image>();
            var clip = Rect("Clip", 60, 60);
            rectMask = clip.gameObject.AddComponent<RectMask2D>();
            rectMask.enabled = false;
            var clipped = new GameObject("Clipped", typeof(RectTransform));
            clipped.transform.SetParent(clip, false);
            clipped.AddComponent<Image>();
            var grouped = Img("Grouped");
            group = grouped.gameObject.AddComponent<CanvasGroup>();
            var sub = Rect("Sub", 60, 60);
            nested = sub.gameObject.AddComponent<Canvas>();
            nested.enabled = false;
            var inSub = new GameObject("InSub", typeof(RectTransform));
            inSub.transform.SetParent(sub, false);
            inSub.AddComponent<Image>();
            L("font " + (font == null ? "null" : font.name) + " legacy " + (legacy == null ? "null" : legacy.name));
            for (int i = 0; i < 3; i++) yield return null;
            Application.logMessageReceived += OnLog;
            var hook = new Hook { Root = cgo.transform };
            foreach (var phase in new[] { "graphic", "layout" })
            {
                L("=== " + phase);
                foreach (var (name, act, reset) in Actions())
                {
                    errors.Clear();
                    hook.When = phase == "graphic" ? CanvasUpdate.PreRender : CanvasUpdate.PostLayout;
                    hook.Act = act;
                    if (phase == "graphic") CanvasUpdateRegistry.RegisterCanvasElementForGraphicRebuild(hook);
                    else CanvasUpdateRegistry.RegisterCanvasElementForLayoutRebuild(hook);
                    yield return null;
                    yield return null;
                    string ran = hook.Act == null ? "" : " (not run)";
                    L(phase + " " + name + ran + " errors=" + errors.Count + (errors.Count > 0 ? " " + Short(errors[0]) : ""));
                    errors.Clear();
                    var watched = name.StartsWith("new.tmp") ? made : name.StartsWith("tmpOn") ? tmpOn : name.StartsWith("tmp") ? tmp : null;
                    if (watched != null)
                    {
                        L("  after the next frame: " + State(watched));
                        for (int i = 0; i < 10; i++) yield return null;
                        L("  after 11 frames: " + State(watched));
                    }
                    reset?.Invoke();
                    yield return null;
                    yield return null;
                    if (errors.Count > 0) L("  reset logged " + Short(errors[0]));
                }
            }
            Application.logMessageReceived -= OnLog;
            var done = new GameObject("RebuildDirtyProbeDone", typeof(RectTransform));
            DontDestroyOnLoad(done);
            done.AddComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            L("done");
        }

        static string Short(string s)
        {
            s = s.Replace('\n', ' ');
            return s.Length > 100 ? s.Substring(0, 100) : s;
        }
    }
}
