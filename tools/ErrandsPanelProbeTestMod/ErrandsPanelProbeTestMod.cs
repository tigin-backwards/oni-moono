using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace ErrandsPanelProbeTestMod
{
    /// Times frames with a storage building's Errands tab open and closed, the same in both
    /// players (tests/e2e/issue-214-errands-panel.yaml, #214): a measurement, not a check. After
    /// the colony's first `Settle` frames the probe gives the active world's first storage locker
    /// fetch errands for tags nothing carries (so they stay queued), selects it, runs the
    /// game at speed 3 and switches its details screen between the Status and Errands tabs every
    /// `PhaseSeconds` of real time, `Phases` times: a pair of phases for each scenario, 150 or
    /// 10 errands, all for one tag or a tag each (see Make); then a Duplicant selected, without and
    /// with its Show Navigation (see Duplicant). Each phase logs an `ErrandsProbe:` line: its
    /// tab, frames and frame time (mean, median, p90, max), then a line with each timed part's
    /// mean time and calls a frame (inclusive): the panel's methods, the transform moves it
    /// makes, text sets, and uGUI's canvas update with its layout and text rebuilds.
    public sealed class Mod : UserMod2
    {
        const int Settle = 120, Phases = 10, BuildingPhases = 8;
        /// The scenarios, a pair of phases (Status, then Errands) each: errands, and a tag each.
        static readonly (int count, bool distinct)[] scenarios = { (150, false), (150, true), (10, false), (10, true) };
        static (int count, bool distinct) Scenario => scenarios[phase / 2];
        const float PhaseSeconds = 12f;

        public static int Done;

        static bool spawned;
        static int frames;
        static int phase = -1;
        static float phaseStart, lastFrame;
        static readonly List<float> frameMs = new List<float>();
        static readonly List<string> names = new List<string>();
        static readonly Dictionary<System.Reflection.MethodBase, int> slot = new Dictionary<System.Reflection.MethodBase, int>();
        static long[] ticks;
        static int[] calls;
        static KSelectable target;
        static System.Reflection.FieldInfo attachedFrame;

        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            var self = typeof(Mod);
            harmony.Patch(AccessTools.Method(typeof(Game), "OnSpawn"), postfix: new HarmonyMethod(self, nameof(Spawned)));
            harmony.Patch(AccessTools.Method(typeof(KBatchedAnimUpdater), "LateUpdate"), postfix: new HarmonyMethod(self, nameof(Drive)) { priority = Priority.Last });
            // The parts timed (inclusive), each with its calls: the panel's, the transform moves
            // it makes, and uGUI's canvas update with the layout and text work in it. Not the
            // panel's refresh and rows (RefreshDetails, AddChoreEntry, GetChoreEntry,
            // GetDupeEntry): Moono's fast-errands-tab steps aside for another mod's patch there.
            Part(harmony, "panel", "BuildingChoresPanel", "Update");
            Part(harmony, "dupeInit", "BuildingChoresPanelDupeRow", "Init");
            Part(harmony, "lastSibling", "UnityEngine.Transform", "SetAsLastSibling");
            Part(harmony, "setParent", "UnityEngine.Transform", "SetParent", typeof(Transform));
            Part(harmony, "setText", "TMPro.TMP_Text", "set_text");
            Part(harmony, "markLayout", "UnityEngine.UI.LayoutRebuilder", "MarkLayoutForRebuild");
            Part(harmony, "canvas", "UnityEngine.UI.CanvasUpdateRegistry", "PerformUpdate");
            Part(harmony, "layout", "UnityEngine.UI.LayoutRebuilder", "Rebuild");
            Part(harmony, "tmpRebuild", "TMPro.TextMeshProUGUI", "Rebuild");
            Part(harmony, "graphicRebuild", "UnityEngine.UI.Graphic", "Rebuild");
            Part(harmony, "tmpPrefW", "TMPro.TMP_Text", "GetPreferredWidth", System.Type.EmptyTypes);
            Part(harmony, "tmpPrefH", "TMPro.TMP_Text", "GetPreferredHeight", System.Type.EmptyTypes);
            Part(harmony, "tmpLayoutH", "TMPro.TextMeshProUGUI", "CalculateLayoutInputHorizontal");
            Part(harmony, "tmpLayoutV", "TMPro.TextMeshProUGUI", "CalculateLayoutInputVertical");
            Part(harmony, "willRender", "UnityEngine.Canvas", "SendWillRenderCanvases");
            Part(harmony, "todo", "MinionTodoSideScreen", "PopulateElements");
            Part(harmony, "navDraw", "NavPathDrawer", "OnPostRender");
            Part(harmony, "navQuery", "Navigator", "RunQuery");
            ticks = new long[names.Count];
            calls = new int[names.Count];
            Debug.Log($"ErrandsProbe: installed, {names.Count} parts");
        }

        static void Part(Harmony harmony, string name, string type, string method, params System.Type[] args)
        {
            System.Reflection.MethodBase m = null;
            try
            {
                var t = AccessTools.TypeByName(type);
                m = t == null ? null : args.Length == 0 && method != "GetPreferredWidth" && method != "GetPreferredHeight"
                    ? AccessTools.Method(t, method) : AccessTools.Method(t, method, args);
                if (m == null) { Debug.Log($"ErrandsProbe: no method {type}.{method}"); return; }
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(Mod), nameof(Pre)) { priority = Priority.First },
                    postfix: new HarmonyMethod(typeof(Mod), nameof(Post)) { priority = Priority.Last });
            }
            catch (System.Exception e) { Debug.Log($"ErrandsProbe: {name} not timed: {e.GetType().Name}: {e.Message}"); return; }
            slot[m] = names.Count;
            names.Add(name);
        }

        static void Pre(out long __state) => __state = Stopwatch.GetTimestamp();

        static void Post(long __state, System.Reflection.MethodBase __originalMethod)
        {
            if (ticks == null || !slot.TryGetValue(__originalMethod, out int i)) return;
            ticks[i] += Stopwatch.GetTimestamp() - __state;
            calls[i]++;
        }

        static void Spawned()
        {
            spawned = true;
            // E2eDriver's SyntheticInput re-attaches every 60 frames with FindObjectsOfType, a
            // hitch of the harness's own (as in UnpauseProbeTestMod); held off, as the probe
            // sends no input.
            var input = AccessTools.TypeByName("E2eDriver.SyntheticInput");
            attachedFrame = input == null ? null : AccessTools.Field(input, "attachedFrame");
        }

        static void Drive()
        {
            if (!spawned || Done != 0) return;
            if (attachedFrame != null) attachedFrame.SetValue(null, Time.frameCount);
            float now = Time.realtimeSinceStartup;
            int f = frames++;
            if (f < Settle) return;
            if (f == Settle)
            {
                if (!Setup()) { Done = 2; return; }
                Begin(0, now);
                return;
            }
            frameMs.Add((now - lastFrame) * 1000f);
            lastFrame = now;
            var speed = SpeedControlScreen.Instance;
            if (speed.IsPaused) speed.Unpause(false);
            if (now - phaseStart < PhaseSeconds) return;
            Report(now);
            if (phase + 1 >= Phases) { Done = 1; Debug.Log("ErrandsProbe: done"); return; }
            Begin(phase + 1, now);
        }

        static bool Setup()
        {
            int world = ClusterManager.Instance.activeWorldId;
            Storage storage = null;
            foreach (var b in Components.BuildingCompletes.Items)
            {
                if (b == null || b.GetMyWorldId() != world) continue;
                if (b.PrefabID().Name != "StorageLocker") continue;
                storage = b.GetComponent<Storage>();
                if (storage != null) break;
            }
            if (storage == null) { Debug.Log("ErrandsProbe: no storage locker in the active world"); return false; }
            target = storage.GetComponent<KSelectable>();
            phase = 0;
            Make(scenarios[0].count, scenarios[0].distinct);
            SelectTool.Instance.Select(target, true);
            int minions = Components.LiveMinionIdentities.Count;
            Debug.Log($"ErrandsProbe: errands on {storage.name} at cell {Grid.PosToCell(storage)}, {minions} Duplicants");
            SpeedControlScreen.Instance.SetSpeed(2);
            return true;
        }

        static readonly List<Chore> made = new List<Chore>();

        /// The errands: all for one tag (one of them in the Duplicants' errand lists, as the
        /// fetch errands of one destination and tag are offered once), or each for its own (each
        /// in every Duplicant's list, so each shows a row per Duplicant).
        static void Make(int count, bool distinct)
        {
            foreach (var chore in made) chore.Cancel("ErrandsProbe");
            made.Clear();
            var storage = target.GetComponent<Storage>();
            var type = Db.Get().ChoreTypes.StorageFetch;
            for (int i = 0; i < count; i++)
                made.Add(new FetchChore(type, storage, 100f, new HashSet<Tag> { new Tag(distinct ? "ErrandsProbeTag" + i : "ErrandsProbeTag") }, FetchChore.MatchCriteria.MatchID, Tag.Invalid));
        }

        static void Begin(int next, float now)
        {
            phase = next;
            if (phase >= BuildingPhases) Duplicant();
            else
            {
                if (phase % 2 == 0 && phase > 0) Make(Scenario.count, Scenario.distinct);
                var header = Traverse.Create(DetailsScreen.Instance).Field("tabHeader").GetValue<DetailTabHeader>();
                Traverse.Create(header).Method("ChangeTab", new[] { typeof(string) }).GetValue(Open ? "BUILDINGCHORES" : "SIMPLEINFO");
            }
            frameMs.Clear();
            System.Array.Clear(ticks, 0, ticks.Length);
            System.Array.Clear(calls, 0, calls.Length);
            phaseStart = lastFrame = now;
        }

        static bool Open => phase % 2 == 1;

        /// The last pair of phases: a Duplicant selected (its side screens as the game opens
        /// them), then also its Show Navigation (the user menu's button: NavPathDrawer draws
        /// every move it can make, each frame).
        static void Duplicant()
        {
            var minion = Components.LiveMinionIdentities.Items[0];
            if (phase == BuildingPhases)
            {
                foreach (var chore in made) chore.Cancel("ErrandsProbe");
                made.Clear();
                SelectTool.Instance.Select(minion.GetComponent<KSelectable>(), true);
            }
            else NavPathDrawer.Instance.SetNavigator(minion.GetComponent<Navigator>());
        }

        static string Label => phase >= BuildingPhases
            ? $"duplicant={(Open ? "navigation" : "selected")}"
            : $"errands={Scenario.count} tags={(Scenario.distinct ? "each" : "one")} tab={(Open ? "errands" : "status")}";

        static void Report(float now)
        {
            int n = frameMs.Count;
            if (n == 0) return;
            var sorted = new List<float>(frameMs);
            sorted.Sort();
            float mean = (now - phaseStart) * 1000f / n;
            double tick = 1000.0 / Stopwatch.Frequency;
            Debug.Log($"ErrandsProbe: phase={phase} {Label} frames={n} fps={n / (now - phaseStart):F1} " +
                $"frame_ms mean={mean:F2} median={sorted[n / 2]:F2} p90={sorted[n * 9 / 10]:F2} max={sorted[n - 1]:F2}");
            var parts = new System.Text.StringBuilder($"ErrandsProbe: phase={phase} a frame:");
            for (int i = 0; i < names.Count; i++)
                parts.Append($" {names[i]}={ticks[i] * tick / n:F2}ms/{(double)calls[i] / n:F1}");
            Debug.Log(parts.ToString());
        }
    }
}
