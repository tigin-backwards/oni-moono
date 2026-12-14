using System.Collections;
using System.Globalization;

using HarmonyLib;
using UnityEngine;

namespace PerfProbe
{
    /// TEST INFRASTRUCTURE: `typing.txt` beside the probe: typing into text fields, measured the
    /// same way in both players (scripts/typing-latency.sh posts the keys to the window). One
    /// command a line:
    /// - `cap N`: the frame cap, as Application.targetFrameRate with vsync off (QualitySettings.vSyncCount
    ///   0); `cap 0`: no cap, vsync on (vSyncCount 1, the game's own pacing);
    /// - `busy MS`: from then on each frame is held until MS ms after its start (a spin in
    ///   LateUpdate), standing in for a colony that runs that slowly; `busy 0` ends it;
    /// - `field build CATEGORY`: the build menu's CATEGORY opens and its search field takes the
    ///   focus as a click does (Select, ActivateInputField); `field rename`: the first Duplicant
    ///   is selected and its name's edit button clicked (the details screen's title field);
    /// - `type LABEL SECONDS`: logs `PERF typing ready LABEL` (the cue for the keys), then for
    ///   SECONDS of real time a line a frame: `PERF typing LABEL f# u T e T len N edits N ...`
    ///   with the frame's start (the first Update) and its end of frame (WaitForEndOfFrame, just
    ///   before the present) in Stopwatch seconds (QPC in ours; the original's counts from another
    ///   origin, which the script finds from the keys), the field's length and the edits seen so far (each
    ///   character added or taken away), and the frame's time in the build menu's search
    ///   (`PlanScreen.RefreshSearch`), the plan screen's update (`ScreenUpdate`, where the
    ///   results' buttons refresh), the field's key handling (`TMP_InputField.OnUpdateSelected`)
    ///   and the canvas update (`CanvasUpdateRegistry.PerformUpdate`: layouts and meshes), in
    ///   ms. Then the field is cleared and left (`PERF typing end LABEL 'TEXT'`);
    /// - `wait N`: N frames.
    static class Typing
    {
        static readonly double tick = 1.0 / System.Diagnostics.Stopwatch.Frequency;
        static double Now() => System.Diagnostics.Stopwatch.GetTimestamp() * tick;

        static long t0Search, t0Plan, t0Input, t0Canvas;
        public static double Search, Plan, InputMs, Canvas;
        static void SearchPre() => t0Search = System.Diagnostics.Stopwatch.GetTimestamp();
        static void SearchPost() => Search += (System.Diagnostics.Stopwatch.GetTimestamp() - t0Search) * tick * 1000;
        static void PlanPre() => t0Plan = System.Diagnostics.Stopwatch.GetTimestamp();
        static void PlanPost() => Plan += (System.Diagnostics.Stopwatch.GetTimestamp() - t0Plan) * tick * 1000;
        static void InputPre() => t0Input = System.Diagnostics.Stopwatch.GetTimestamp();
        static void InputPost() => InputMs += (System.Diagnostics.Stopwatch.GetTimestamp() - t0Input) * tick * 1000;
        static void CanvasPre() => t0Canvas = System.Diagnostics.Stopwatch.GetTimestamp();
        static void CanvasPost() => Canvas += (System.Diagnostics.Stopwatch.GetTimestamp() - t0Canvas) * tick * 1000;

        static void Patch()
        {
            var h = new Harmony("PerfProbe.Typing");
            void P(System.Reflection.MethodBase m, string pre, string post, string name)
            {
                if (m == null) { Debug.Log($"PERF typing: no {name}"); return; }
                h.Patch(m, prefix: new HarmonyMethod(typeof(Typing), pre), postfix: new HarmonyMethod(typeof(Typing), post));
            }
            P(AccessTools.Method(typeof(PlanScreen), "RefreshSearch"), nameof(SearchPre), nameof(SearchPost), "PlanScreen.RefreshSearch");
            P(AccessTools.Method(typeof(PlanScreen), "ScreenUpdate"), nameof(PlanPre), nameof(PlanPost), "PlanScreen.ScreenUpdate");
            P(AccessTools.DeclaredMethod(typeof(TMPro.TMP_InputField), "OnUpdateSelected"), nameof(InputPre), nameof(InputPost), "TMP_InputField.OnUpdateSelected");
            P(AccessTools.Method(typeof(UnityEngine.UI.CanvasUpdateRegistry), "PerformUpdate"), nameof(CanvasPre), nameof(CanvasPost), "CanvasUpdateRegistry.PerformUpdate");
        }

        /// The frame's start (the earliest Update) and the busy hold (LateUpdate, the latest).
        [DefaultExecutionOrder(-32000)]
        public class FrameStart : MonoBehaviour
        {
            public static double Start;
            void Update()
            {
                Start = Now();
                Search = Plan = InputMs = Canvas = 0;
            }
        }

        [DefaultExecutionOrder(32000)]
        public class Busy : MonoBehaviour
        {
            public static double Ms;
            void LateUpdate()
            {
                if (Ms <= 0) return;
                while ((Now() - FrameStart.Start) * 1000 < Ms) { }
            }
        }

        static TMPro.TMP_InputField field;
        static string restore;
        static EditableTitleBar titleBar;

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        static IEnumerator Focus(string[] w)
        {
            Leave();
            if (w[1] == "build")
            {
                ManagementMenu.Instance.CloseAll();
                PlanScreen.Instance.OpenCategoryByName(w.Length > 2 ? w[2] : "Base");
                yield return Frames(60);
                field = BuildingGroupScreen.Instance.inputField;
            }
            else if (w[1] == "rename")
            {
                MinionIdentity minion = null;
                foreach (var m in Components.LiveMinionIdentities.Items)
                    if (m != null && m.GetMyWorldId() == ClusterManager.Instance.activeWorldId) { minion = m; break; }
                if (minion == null && Components.LiveMinionIdentities.Count > 0) minion = Components.LiveMinionIdentities.Items[0];
                if (minion == null) { Debug.Log("PERF typing: no Duplicant"); yield break; }
                SelectTool.Instance.Select(minion.GetComponent<KSelectable>());
                yield return Frames(60);
                titleBar = Traverse.Create(DetailsScreen.Instance).Field("TabTitle").GetValue<EditableTitleBar>();
                var button = titleBar == null ? null : Traverse.Create(titleBar).Field("editNameButton").GetValue<KButton>();
                if (button == null) { Debug.Log("PERF typing: no title bar edit button"); yield break; }
                button.SignalClick(KKeyCode.Mouse0);
                yield return Frames(30);
                field = titleBar.inputField;
                restore = field.text;
                field.text = "";
                yield return Frames(2);
            }
            if (field == null) { Debug.Log($"PERF typing: no field for {string.Join(" ", w)}"); yield break; }
            if (w[1] == "build") { field.Select(); field.ActivateInputField(); }
            yield return Frames(30);
            Debug.Log($"PERF typing field {w[1]} focused {field.isFocused} text '{field.text}'");
        }

        static void Leave()
        {
            if (field == null) return;
            if (titleBar != null)
            {
                field.text = restore ?? "";
                titleBar.ForceStopEditing();
                SelectTool.Instance.Select(null);
            }
            else
            {
                BuildingGroupScreen.Instance.ClearSearch();
                field.DeactivateInputField();
                PlanScreen.Instance.CloseCategoryPanel(false);
            }
            UnityEngine.EventSystems.EventSystem.current?.SetSelectedGameObject(null);
            field = null; titleBar = null; restore = null;
        }

        static IEnumerator Type(string label, float seconds)
        {
            var inv = CultureInfo.InvariantCulture;
            string last = field != null ? field.text : "";
            int edits = 0;
            Debug.Log(string.Format(inv, "PERF typing ready {0} at {1:F5} cap {2} vsync {3} busy {4}", label, Now(), Application.targetFrameRate, QualitySettings.vSyncCount, Busy.Ms));
            var end = new WaitForEndOfFrame();
            double stop = Now() + seconds;
            while (Now() < stop)
            {
                yield return end;
                double e = Now();
                string text = field != null ? field.text : "";
                if (text != last)
                {
                    int common = 0;
                    while (common < text.Length && common < last.Length && text[common] == last[common]) common++;
                    edits += (last.Length - common) + (text.Length - common);
                    last = text;
                }
                Debug.Log(string.Format(inv, "PERF typing {0} f{1} u {2:F5} e {3:F5} len {4} edits {5} search {6:F3} plan {7:F3} input {8:F3} canvas {9:F3}",
                    label, Time.frameCount, FrameStart.Start, e, text.Length, edits, Search, Plan, InputMs, Canvas));
            }
            Debug.Log($"PERF typing end {label} '{last}'");
        }

        public static IEnumerator Run(string path)
        {
            Patch();
            var keeper = Runner.Instance.gameObject;
            keeper.AddComponent<FrameStart>();
            keeper.AddComponent<Busy>();
            for (int i = 0; i < 300; i++) yield return null;
            Screens.DismissDialogs();
            foreach (var raw in System.IO.File.ReadAllLines(path))
            {
                var w = raw.Trim().Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
                if (w.Length == 0 || w[0].StartsWith("#")) continue;
                switch (w[0])
                {
                    case "wait": yield return Frames(int.Parse(w[1])); break;
                    case "cap":
                        int cap = int.Parse(w[1]);
                        QualitySettings.vSyncCount = cap > 0 ? 0 : 1;
                        Application.targetFrameRate = cap > 0 ? cap : -1;
                        break;
                    case "busy": Busy.Ms = double.Parse(w[1], CultureInfo.InvariantCulture); break;
                    case "field": yield return Focus(w); break;
                    case "type": yield return Type(w[1], float.Parse(w[2], CultureInfo.InvariantCulture)); Leave(); yield return Frames(30); break;
                    case "quit": Debug.Log("PERF typing done"); Application.Quit(); yield break;
                    default: Debug.Log($"PERF typing: unknown command {w[0]}"); break;
                }
            }
            Debug.Log("PERF typing done");
        }
    }
}
