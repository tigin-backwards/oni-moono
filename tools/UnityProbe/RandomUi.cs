// The random UI of RandomCalls.cs: panels in panels, grids, rects set from code and line breaks. The
// unit tests compile this file too, and compare it with what Unity's player made of it
// (UiMeasuredTests).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SemanticsProbe
{
    static partial class RandomCalls
    {
        internal sealed class Dice
        {
            uint s;
            public Dice(int seed) { s = (uint)seed * 2654435761u + 12345u; for (int i = 0; i < 8; i++) Next(); }
            public uint Next() { s ^= s << 13; s ^= s >> 17; s ^= s << 5; if (s == 0) s = 1; return s; }
            public int Int(int from, int to) => from + (int)(Next() % (uint)(to - from));
            public bool Yes => (Next() & 64) != 0;
            public float In(float a, float b) => a + (b - a) * ((Next() >> 8) / 16777216f);
            static readonly float[] odd = { 0f, 0f, 1f, -1f, 0.5f, 2f, 1e-6f, -1e-6f, 1e6f, 360f, 180f, -180f };
            public float F => Int(0, 6) == 0 ? odd[Int(0, odd.Length)] : In(-10f, 10f);
            public Vector2 V2 => new Vector2(F, F);
            public Vector3 V3 => new Vector3(F, F, F);
            public Vector3 Size => new Vector3(Mathf.Abs(F), Mathf.Abs(F), Mathf.Abs(F));
            public Quaternion Q => Quaternion.Euler(In(-400f, 400f), In(-400f, 400f), In(-400f, 400f));
            public Color C => new Color(In(0f, 1f), In(0f, 1f), In(0f, 1f), In(0f, 1f));
            public Bounds B => new Bounds(V3, Size);
            public Rect R => new Rect(F, F, F, F);
            public T Of<T>(params T[] all) => all[Int(0, all.Length)];
        }

        static string S(float f) => f.ToString("R", CultureInfo.InvariantCulture);
        static string S(Vector2 v) => S(v.x) + " " + S(v.y);

        static string Shown(string s) => string.Concat((s ?? "null").Select(c => c < ' ' || c > '~' ? "{" + ((int)c).ToString("x") + "}" : c.ToString()));

        static string WithText(Action<TextMeshProUGUI> set, Func<TextMeshProUGUI, string> told)
        {
            var root = new GameObject("RandomText", typeof(RectTransform));
            try
            {
                root.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
                var go = new GameObject("text", typeof(RectTransform));
                go.transform.SetParent(root.transform, false);
                var t = go.AddComponent<TextMeshProUGUI>();
                set(t);
                // PROBE_RANDOM_TRACE: a file that holds the text being laid out, for one that ends the player.
                var trace = Environment.GetEnvironmentVariable("PROBE_RANDOM_TRACE");
                if (!string.IsNullOrEmpty(trace))
                    System.IO.File.WriteAllText(trace, t.text + "\n" + t.font.name + " " + t.fontSize + " " + t.enableAutoSizing + " " + t.fontSizeMin + "-" + t.fontSizeMax + " " + t.alignment + " " + t.textWrappingMode + " " + t.overflowMode + " " + t.rectTransform.sizeDelta + " " + t.fontStyle + " " + t.characterSpacing + " " + t.lineSpacing + " " + t.paragraphSpacing + " " + t.margin + " " + t.maxVisibleCharacters + "\n");
                return told(t);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        internal static IEnumerable<(string Name, Func<Dice, string> Call)> LayoutCalls()
        {
            // A label's size through auto-size going on and off and sizes set before, between and after.
            yield return ("sizes", d =>
            {
                string steps = "";
                return WithText(t =>
                {
                    t.font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().First(f => f.name == "NotoSans-Regular");
                    t.text = "Oxygen";
                    t.rectTransform.sizeDelta = new Vector2(d.Of(40f, 90f, 400f), d.Of(20f, 60f));
                    t.textWrappingMode = TextWrappingModes.NoWrap;
                    for (int i = d.Int(2, 7); i > 0; i--)
                    {
                        switch (d.Int(0, 5))
                        {
                            case 0: { float to = d.Of(10f, 14f, 16f, 20f, 30f); t.fontSize = to; steps += "size" + to; break; }
                            case 1: t.enableAutoSizing = true; steps += "auto"; break;
                            case 2: t.enableAutoSizing = false; steps += "fixed"; break;
                            case 3: { float to = d.Of(12f, 24f, 40f); t.fontSizeMax = to; t.fontSizeMin = 8f; steps += "max" + to; break; }
                            case 4: t.ForceMeshUpdate(); steps += "update"; break;
                        }
                        steps += "=" + S(t.fontSize) + "/" + S(t.preferredWidth) + " ";
                    }
                }, t =>
                {
                    t.ForceMeshUpdate();
                    return steps + "end=" + S(t.fontSize) + "/" + S(t.preferredWidth) + "/" + S(t.textInfo.characterInfo[0].pointSize);
                });
            }
            );
            // What a layout's child does when its rect is set from code: whether Unity asks for the
            // layout again (reapplyDrivenProperties), and where the child is after the next update.
            yield return ("driven", d =>
            {
                int at = s_DrivenAt++;
                var root = new GameObject("Driven", typeof(RectTransform));
                root.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
                var asked = new List<string>();
                RectTransform.ReapplyDrivenProperties note = r => asked.Add(r.name);
                try
                {
                    var box = new GameObject("box", typeof(RectTransform));
                    box.transform.SetParent(root.transform, false);
                    ((RectTransform)box.transform).sizeDelta = new Vector2(300f, 300f);
                    string kind = new[] { "none", "column", "column-control", "fitter", "grid", "tracker", "tracker-position", "column-off", "column-ignored", "inactive" }[at / 14 % 10];
                    var child = new GameObject("child", typeof(RectTransform));
                    var t = (RectTransform)child.transform;
                    t.SetParent(box.transform, false);
                    t.sizeDelta = new Vector2(50f, 40f);
                    var tracker = new DrivenRectTransformTracker();
                    if (kind.StartsWith("column") || kind == "inactive")
                    {
                        var g = box.AddComponent<VerticalLayoutGroup>();
                        g.childControlWidth = g.childControlHeight = kind == "column-control";
                        if (kind == "column-control") { var e = child.AddComponent<LayoutElement>(); e.preferredWidth = 60f; e.preferredHeight = 30f; }
                        if (kind == "column-ignored") child.AddComponent<LayoutElement>().ignoreLayout = true;
                    }
                    if (kind == "fitter") { var e = child.AddComponent<LayoutElement>(); e.preferredWidth = 60f; child.AddComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize; }
                    if (kind == "grid") box.AddComponent<GridLayoutGroup>();
                    if (kind == "tracker") tracker.Add(box, t, DrivenTransformProperties.SizeDelta);
                    if (kind == "tracker-position") tracker.Add(box, t, DrivenTransformProperties.AnchoredPosition);
                    Canvas.ForceUpdateCanvases();
                    if (kind == "column-off") box.GetComponent<LayoutGroup>().enabled = false;
                    if (kind == "inactive") child.SetActive(false);
                    Canvas.ForceUpdateCanvases();
                    string before = S(t.anchoredPosition) + " " + S(t.sizeDelta);
                    RectTransform.reapplyDrivenProperties += note;
                    string what = new[] { "size", "same-size", "position", "anchors", "pivot", "scale", "rotation", "localPosition", "world", "offsets", "SetSize", "inset", "parent-size", "z" }[at % 14];
                    switch (what)
                    {
                        case "size": t.sizeDelta = new Vector2(80f, 90f); break;
                        case "same-size": t.sizeDelta = t.sizeDelta; break;
                        case "position": t.anchoredPosition += new Vector2(7f, 9f); break;
                        case "anchors": t.anchorMin = new Vector2(0.2f, 0.3f); break;
                        case "pivot": t.pivot = new Vector2(0.1f, 0.2f); break;
                        case "scale": t.localScale = new Vector3(2f, 2f, 1f); break;
                        case "rotation": t.localRotation = Quaternion.Euler(0f, 0f, 30f); break;
                        case "localPosition": t.localPosition += new Vector3(3f, 4f, 0f); break;
                        case "world": t.position += new Vector3(3f, 4f, 0f); break;
                        case "offsets": t.offsetMin = new Vector2(3f, 4f); break;
                        case "SetSize": t.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 77f); break;
                        case "inset": t.SetInsetAndSizeFromParentEdge(RectTransform.Edge.Left, 5f, 66f); break;
                        case "parent-size": ((RectTransform)box.transform).sizeDelta = new Vector2(200f, 220f); break;
                        case "z": t.anchoredPosition3D += new Vector3(0f, 0f, 5f); break;
                    }
                    int now = asked.Count;
                    Canvas.ForceUpdateCanvases();
                    return kind + " " + what + " | asked " + now + " " + string.Join(",", asked) + " | before " + before + " | after " + S(t.anchoredPosition) + " " + S(t.sizeDelta);
                }
                finally { RectTransform.reapplyDrivenProperties -= note; UnityEngine.Object.DestroyImmediate(root); }
            }
            );
            // Grids with a fixed number of columns or rows, for 0 to 13 children: which cell each is in.
            yield return ("grids", d =>
            {
                int at = s_GridAt++ % (2 * 2 * 4 * 6);
                var said = new StringBuilder();
                var root = new GameObject("Grids", typeof(RectTransform));
                root.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
                try
                {
                    for (int n = 0; n < 14; n++)
                    {
                        var go = new GameObject("grid", typeof(RectTransform));
                        go.transform.SetParent(root.transform, false);
                        ((RectTransform)go.transform).sizeDelta = new Vector2(1000f, 1000f);
                        var g = go.AddComponent<GridLayoutGroup>();
                        g.startAxis = (GridLayoutGroup.Axis)(at % 2);
                        g.constraint = at / 2 % 2 == 0 ? GridLayoutGroup.Constraint.FixedColumnCount : GridLayoutGroup.Constraint.FixedRowCount;
                        g.startCorner = (GridLayoutGroup.Corner)(at / 4 % 4);
                        g.constraintCount = at / 16 + 1;
                        g.cellSize = new Vector2(10f, 10f);
                        g.childAlignment = TextAnchor.UpperLeft;
                        for (int k = 0; k < n; k++) new GameObject("k", typeof(RectTransform)).transform.SetParent(go.transform, false);
                        LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)go.transform);
                        if (n == 0) said.Append(g.startAxis + " " + g.constraint + " " + g.constraintCount + " " + g.startCorner);
                        said.Append(" | " + n + " " + S(g.minWidth) + "x" + S(g.minHeight) + ":");
                        foreach (RectTransform k in go.transform) said.Append(" " + Mathf.RoundToInt((k.anchoredPosition.x - 5f) / 10f) + "," + Mathf.RoundToInt((-k.anchoredPosition.y - 5f) / 10f));
                        UnityEngine.Object.DestroyImmediate(go);
                    }
                    return said.ToString();
                }
                finally { UnityEngine.Object.DestroyImmediate(root); }
            }
            );
            // Panels within panels with real labels and pictures, laid out by the canvas alone, then
            // changed a few times: what each change makes the canvas lay out again is compared too.
            yield return ("panels", d =>
            {
                var root = new GameObject("RandomPanels", typeof(RectTransform));
                root.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
                ((RectTransform)root.transform).sizeDelta = new Vector2(600f, 500f);
                try
                {
                    var all = new List<RectTransform>();
                    Panel(d, (RectTransform)root.transform, 0, all);
                    Canvas.ForceUpdateCanvases();
                    var told = new StringBuilder("made ").Append(Rects(all));
                    for (int i = d.Int(2, 7); i > 0; i--)
                    {
                        var t = d.Of(all.ToArray());
                        string what = d.Int(0, 12) switch
                        {
                            0 => Do("active", () => t.gameObject.SetActive(!t.gameObject.activeSelf)),
                            1 => Do("size", () => t.sizeDelta = new Vector2(d.In(0f, 300f), d.In(0f, 200f))),
                            2 => Do("order", () => t.SetSiblingIndex(d.Int(0, Math.Max(1, t.parent.childCount)))),
                            3 => Do("parent", () => { var to = d.Of(all.ToArray()); if (!to.IsChildOf(t)) t.SetParent(to, false); }),
                            4 => Do("text", () => { if (t.GetComponent<TMP_Text>() is { } l) l.text = d.Of("", "Oxygen", "A much longer label than before it was", "two\nlines"); }),
                            5 => Do("spacing", () => { if (t.GetComponent<HorizontalOrVerticalLayoutGroup>() is { } g) { g.spacing = d.In(0f, 20f); g.padding = new RectOffset(d.Int(0, 9), d.Int(0, 9), d.Int(0, 9), d.Int(0, 9)); } }),
                            6 => Do("enabled", () => { if (t.GetComponent<LayoutGroup>() is { } g) g.enabled = !g.enabled; }),
                            7 => Do("fit", () => { if (t.GetComponent<ContentSizeFitter>() is { } f) { f.horizontalFit = (ContentSizeFitter.FitMode)d.Int(0, 3); f.verticalFit = (ContentSizeFitter.FitMode)d.Int(0, 3); } }),
                            8 => Do("element", () => { if (t.GetComponent<LayoutElement>() is { } e) { e.preferredWidth = d.In(-5f, 150f); e.minHeight = d.In(-5f, 60f); e.flexibleWidth = d.Int(-1, 2); e.ignoreLayout = d.Yes; } }),
                            9 => Do("scale", () => t.localScale = new Vector3(d.In(0.5f, 2f), d.In(0.5f, 2f), 1f)),
                            10 => Do("font", () => { if (t.GetComponent<TMP_Text>() is { } l) { l.fontSize = d.Int(8, 30); l.enableAutoSizing = d.Int(0, 4) == 0; l.textWrappingMode = d.Yes ? TextWrappingModes.Normal : TextWrappingModes.NoWrap; } }),
                            _ => Do("gone", () => { foreach (var k in t.GetComponentsInChildren<RectTransform>(true)) all.Remove(k); UnityEngine.Object.DestroyImmediate(t.gameObject); }),
                        };
                        if (all.Count == 0) break;
                        Canvas.ForceUpdateCanvases();
                        told.Append(" ; ").Append(what).Append(" ").Append(Rects(all));
                    }
                    return told.ToString();
                }
                finally { UnityEngine.Object.DestroyImmediate(root); }
            }
            );
            // Whether a line may break between two characters, for every pair of BreakKinds: in
            // "a bbbb" + first + second, only the second does not fit. "2" it starts the next line (a
            // break between them), "1" both do (one before the first), "0" the whole word does.
            yield return ("breaks", d =>
            {
                int at = s_BreakAt++ % BreakKinds.Length;
                var said = new StringBuilder("text=").Append(Shown(BreakKinds[at].ToString())).Append(" |");
                foreach (char second in BreakKinds)
                    WithText(t =>
                    {
                        t.font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().First(f => f.name == "NotoSansCJKsc-Regular");
                        t.fontSize = 20f;
                        t.alignment = TextAlignmentOptions.TopLeft;
                        t.richText = false;
                        t.rectTransform.sizeDelta = new Vector2(2000f, 400f);
                        t.textWrappingMode = TextWrappingModes.NoWrap;
                        t.text = "a bbbb" + BreakKinds[at] + second;
                        t.ForceMeshUpdate();
                        float from = t.textInfo.characterInfo[0].origin, pen = t.textInfo.characterInfo[7].origin;
                        t.textWrappingMode = TextWrappingModes.Normal;
                        t.rectTransform.sizeDelta = new Vector2(pen - from + 0.5f, 400f);
                        t.ForceMeshUpdate();
                        int start = t.textInfo.lineCount > 1 ? t.textInfo.lineInfo[1].firstCharacterIndex : -1;
                        said.Append(start == 7 ? '2' : start == 6 ? '1' : start == 2 ? '0' : start < 0 ? '-' : '?');
                    }, _ => "");
                return said.ToString();
            }
            );
        }

        static int s_BreakAt, s_GridAt, s_DrivenAt;

        // Latin, digits, punctuation, CJK ideographs, kana, Hangul, full-width forms and CJK
        // punctuation that opens, closes or does neither.
        const string BreakKinds = "a1{}()[]<>%.,:;!?'\"-+/&\u2026\u2014\u2013\u201c\u201d\u2018\u2019\u2022\u00b7\u00b0\u00e9\u0416\u0e01\u4e2d\u6587\u3400\u3042\u30a2\u30fc\u3063\u30c3\u3005\uac00\ub098\u1100\u3131\uff01\uff08\uff09\uff0c\uff0e\uff1a\uff1b\uff1f\uff21\uff11\u3001\u3002\u300c\u300d\u300e\u300f\u300a\u300b\u3010\u3011\u2103\uff05\uffe5\uff5e\u301c\uf900\u2e80\u3200\u25a1\u2192\u2605";

        static string Do(string what, System.Action act)
        {
            act();
            return what;
        }

        static string Rects(List<RectTransform> all) => string.Join(" , ", all.Select(t => t.name + " " + t.anchoredPosition.x.ToString("0.##", CultureInfo.InvariantCulture) + " " + t.anchoredPosition.y.ToString("0.##", CultureInfo.InvariantCulture) + " " + t.rect.width.ToString("0.##", CultureInfo.InvariantCulture) + " " + t.rect.height.ToString("0.##", CultureInfo.InvariantCulture)));

        static void Panel(Dice d, RectTransform parent, int depth, List<RectTransform> all)
        {
            var go = new GameObject("p" + all.Count, typeof(RectTransform));
            var t = (RectTransform)go.transform;
            t.SetParent(parent, false);
            all.Add(t);
            t.sizeDelta = new Vector2(d.In(10f, 300f), d.In(10f, 200f));
            if (d.Int(0, 3) == 0)
            {
                t.anchorMin = Vector2.zero;
                t.anchorMax = Vector2.one;
                t.sizeDelta = Vector2.zero;
            }
            if (d.Int(0, 3) == 0)
            {
                var e = go.AddComponent<LayoutElement>();
                e.minWidth = d.In(-5f, 60f);
                e.preferredWidth = d.In(-5f, 120f);
                e.flexibleWidth = d.Int(-1, 2);
                e.minHeight = d.In(-5f, 60f);
                e.preferredHeight = d.In(-5f, 90f);
                e.flexibleHeight = d.Int(-1, 2);
                e.layoutPriority = d.Int(0, 3);
            }
            if (d.Int(0, 3) == 0)
            {
                var f = go.AddComponent<ContentSizeFitter>();
                f.horizontalFit = (ContentSizeFitter.FitMode)d.Int(0, 3);
                f.verticalFit = (ContentSizeFitter.FitMode)d.Int(0, 3);
            }
            if (depth == 3 || (depth > 0 && d.Int(0, 3) == 0))
            {
                if (d.Int(0, 3) == 0)
                {
                    go.AddComponent<Image>();
                    if (!d.Yes) return;
                    var a = go.AddComponent<AspectRatioFitter>();
                    a.aspectRatio = d.In(0.3f, 3f);
                    a.aspectMode = (AspectRatioFitter.AspectMode)d.Int(0, 5);
                    return;
                }
                var l = go.AddComponent<TextMeshProUGUI>();
                l.font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().First(f => f.name == "NotoSans-Regular");
                l.fontSize = d.Int(10, 20);
                l.textWrappingMode = d.Yes ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
                l.text = d.Of("Oxygen", "Hydrogen, 20%", "A label that is long enough to wrap in a narrow panel", "one\ntwo\nthree");
                return;
            }
            LayoutGroup g = null;
            switch (d.Int(0, 6))
            {
                case 0: case 1: g = go.AddComponent<HorizontalLayoutGroup>(); break;
                case 2: case 3: g = go.AddComponent<VerticalLayoutGroup>(); break;
                case 4:
                {
                    var x = go.AddComponent<GridLayoutGroup>();
                    x.cellSize = new Vector2(d.In(10f, 90f), d.In(10f, 60f));
                    x.spacing = new Vector2(d.In(0f, 9f), d.In(0f, 9f));
                    x.startAxis = (GridLayoutGroup.Axis)d.Int(0, 2);
                    x.constraint = (GridLayoutGroup.Constraint)d.Int(0, 3);
                    x.constraintCount = d.Int(1, 4);
                    g = x;
                    break;
                }
            }
            if (g is HorizontalOrVerticalLayoutGroup hv)
            {
                hv.spacing = d.In(0f, 12f);
                hv.childControlWidth = d.Yes;
                hv.childControlHeight = d.Yes;
                hv.childForceExpandWidth = d.Yes;
                hv.childForceExpandHeight = d.Yes;
            }
            if (g != null)
            {
                g.padding = new RectOffset(d.Int(0, 12), d.Int(0, 12), d.Int(0, 12), d.Int(0, 12));
                g.childAlignment = (TextAnchor)d.Int(0, 9);
            }
            for (int i = d.Int(1, 5); i > 0 && all.Count < 24; i--) Panel(d, t, depth + 1, all);
        }
        static List<string> Translated(string language)
        {
            string key = language == "en" ? "msgid" : "msgstr";
            var file = System.IO.Path.Combine(Application.streamingAssetsPath, "strings", language == "en" ? "strings_template.pot" : "strings_preinstalled_" + language + "_klei.po");
            var found = new List<string>();
            StringBuilder at = null;
            foreach (var line in System.IO.File.ReadAllLines(file))
            {
                int quote = line.IndexOf('"');
                if (!line.StartsWith("\"", StringComparison.Ordinal))
                {
                    if (at != null && at.Length > 0) found.Add(at.ToString());
                    at = line.StartsWith(key + " ", StringComparison.Ordinal) ? new StringBuilder() : null;
                }
                int end = line.LastIndexOf('"');
                if (at != null && quote >= 0 && end > quote) at.Append(line.Substring(quote + 1, end - quote - 1).Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\"));
            }
            if (at != null && at.Length > 0) found.Add(at.ToString());
            return found.Distinct().ToList();
        }

        static string GameFont(string language, int at) => language switch
        {
            "zh" => "NotoSansCJKsc-Regular",
            "ko" => "NotoSansCJKkr-Regular",
            "ru" => "NotoSans-Regular",
            _ => at % 3 == 0 ? "GRAYSTROKE REGULAR SDF" : "NotoSans-Regular",
        };
    }
}
