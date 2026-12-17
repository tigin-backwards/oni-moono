using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace NavigationProbeTestMod
{
    /// Times frames with a Duplicant's Show Navigation on and off, the same in both players
    /// (tests/e2e/show-navigation-probe.yaml, #214): a measurement, not a check. After the
    /// colony's first `Settle` frames the probe picks the active world's Duplicant whose flood
    /// reaches the most cells, selects it, has the camera follow it and runs the game at speed 3,
    /// then holds each phase `PhaseSeconds` of real time: selected; Show Navigation on; off with
    /// the probe running the same flood each frame without drawing (the flood's own cost);
    /// on again; selected. Each phase logs a `NavProbe:` line with its frames and frame time,
    /// then a line with each timed part's mean time and calls a frame (inclusive):
    /// NavPathDrawer.OnPostRender (flood, lines and their submission), Navigator.RunQuery (flood
    /// and lines), GL.End (ours only: the original's is native), and the probe's own flood; in
    /// the flood-only phase also how many frames gave the frame before's lines again
    /// (`same_flood`) and how many found the Duplicant on the same cell (`same_cell`).
    public sealed class Mod : UserMod2
    {
        const int Settle = 120;
        const float PhaseSeconds = 12f;
        static readonly string[] phaseNames = { "selected", "navigation", "flood-only", "navigation", "selected" };

        public static int Done;

        /// NAVPROBE_STILL=1 (tests/e2e/show-navigation-shot.yaml): no phases; the probe pauses
        /// the game with the Duplicant's Show Navigation on and sets Done after StillFrames, for
        /// a picture of its lines.
        static readonly bool Still = System.Environment.GetEnvironmentVariable("NAVPROBE_STILL") == "1";
        const int StillFrames = 240;

        static bool spawned;
        static int frames;
        static int phase = -1;
        static float phaseStart, lastFrame;
        static readonly List<float> frameMs = new List<float>();
        static readonly List<string> names = new List<string>();
        static readonly Dictionary<System.Reflection.MethodBase, int> slot = new Dictionary<System.Reflection.MethodBase, int>();
        static long[] ticks;
        static int[] calls;
        static long floodTicks, lines;
        static ulong lastDigest;
        static int lastCell = -1, sameFlood, sameCell, sameFloodMoved;
        static Navigator target;
        static System.Reflection.FieldInfo attachedFrame;
        static readonly CountQuery count = new CountQuery();

        /// DrawNavGridQuery's matches without the drawing: the lines it would draw.
        sealed class CountQuery : PathFinderQuery
        {
            public int Lines, Visited;
            /// The lines in order (cell, parent and cost of each state taken), as one digest.
            public ulong Digest;

            public override bool IsMatch(int cell, int parent_cell, int cost)
            {
                Visited++;
                Digest = (Digest ^ (uint)cell ^ ((ulong)(uint)parent_cell << 32)) * 0x100000001B3UL + (uint)cost;
                if (parent_cell == Grid.InvalidCell || Grid.WorldIdx[parent_cell] != ClusterManager.Instance.activeWorldId || Grid.WorldIdx[cell] != ClusterManager.Instance.activeWorldId)
                    return false;
                Lines++;
                return false;
            }
        }

        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            var self = typeof(Mod);
            harmony.Patch(AccessTools.Method(typeof(Game), "OnSpawn"), postfix: new HarmonyMethod(self, nameof(Spawned)));
            harmony.Patch(AccessTools.Method(typeof(KBatchedAnimUpdater), "LateUpdate"), postfix: new HarmonyMethod(self, nameof(Drive)) { priority = Priority.Last });
            Part(harmony, "navDraw", "NavPathDrawer", "OnPostRender");
            Part(harmony, "navQuery", "Navigator", "RunQuery");
            // Ours only: the original's GL.End is native, with no body to patch.
            if (AccessTools.TypeByName("OniMoono.Engine.Rendering.GLState") != null)
                Part(harmony, "glEnd", "UnityEngine.GL", "End");
            ticks = new long[names.Count];
            calls = new int[names.Count];
            Debug.Log($"NavProbe: installed, {names.Count} parts");
        }

        static void Part(Harmony harmony, string name, string type, string method)
        {
            System.Reflection.MethodBase m;
            try
            {
                var t = AccessTools.TypeByName(type);
                m = t == null ? null : AccessTools.Method(t, method);
                if (m == null) { Debug.Log($"NavProbe: no method {type}.{method}"); return; }
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(Mod), nameof(Pre)) { priority = Priority.First },
                    postfix: new HarmonyMethod(typeof(Mod), nameof(Post)) { priority = Priority.Last });
            }
            catch (System.Exception e) { Debug.Log($"NavProbe: {name} not timed: {e.GetType().Name}: {e.Message}"); return; }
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
                if (Still)
                {
                    SpeedControlScreen.Instance.Pause(false);
                    NavPathDrawer.Instance.SetNavigator(target);
                    return;
                }
                Begin(0, now);
                return;
            }
            if (Still)
            {
                // The paused colony with the lines drawn, the camera settled on the Duplicant.
                if (f == Settle + StillFrames) { Done = 1; Debug.Log("NavProbe: still"); }
                return;
            }
            frameMs.Add((now - lastFrame) * 1000f);
            lastFrame = now;
            var speed = SpeedControlScreen.Instance;
            if (speed.IsPaused) speed.Unpause(false);
            if (phaseNames[phase] == "flood-only" && target != null)
            {
                long start = Stopwatch.GetTimestamp();
                count.Lines = 0;
                count.Digest = 14695981039346656037UL;
                target.RunQuery(count);
                floodTicks += Stopwatch.GetTimestamp() - start;
                lines += count.Lines;
                // How often the flood gives the frame before's lines again: the most a cache of
                // it could save. And how often the Duplicant stood on the same cell.
                int cell = Grid.PosToCell(target);
                if (count.Digest == lastDigest) sameFlood++;
                if (cell == lastCell) sameCell++;
                if (count.Digest == lastDigest && cell != lastCell) sameFloodMoved++;
                lastDigest = count.Digest;
                lastCell = cell;
            }
            if (now - phaseStart < PhaseSeconds) return;
            Report(now);
            if (phase + 1 >= phaseNames.Length) { Done = 1; Debug.Log("NavProbe: done"); return; }
            Begin(phase + 1, now);
        }

        static bool Setup()
        {
            int world = ClusterManager.Instance.activeWorldId;
            int best = -1;
            foreach (var minion in Components.LiveMinionIdentities.Items)
            {
                if (minion == null || minion.GetMyWorldId() != world) continue;
                var navigator = minion.GetComponent<Navigator>();
                if (navigator == null) continue;
                count.Lines = count.Visited = 0;
                navigator.RunQuery(count);
                if (count.Lines > best) { best = count.Lines; target = navigator; }
            }
            if (target == null) { Debug.Log("NavProbe: no Duplicant in the active world"); return false; }
            count.Lines = count.Visited = 0;
            target.RunQuery(count);
            SelectTool.Instance.Select(target.GetComponent<KSelectable>(), true);
            // Still: a wider view, so the picture holds more of the lines.
            if (Still) CameraController.Instance.SetTargetPos(target.transform.position, 30f, false);
            else CameraController.Instance.SetFollowTarget(target.transform);
            Debug.Log($"NavProbe: Duplicant {target.name} at cell {Grid.PosToCell(target)}: {count.Lines} lines, {count.Visited} nodes; " +
                $"{Components.LiveMinionIdentities.Count} Duplicants; ortho size {Camera.main.orthographicSize:F1}");
            SpeedControlScreen.Instance.SetSpeed(2);
            return true;
        }

        static void Begin(int next, float now)
        {
            phase = next;
            NavPathDrawer.Instance.SetNavigator(phaseNames[phase] == "navigation" ? target : null);
            if (phaseNames[phase] != "navigation") NavPathDrawer.Instance.ClearNavigator();
            frameMs.Clear();
            System.Array.Clear(ticks, 0, ticks.Length);
            System.Array.Clear(calls, 0, calls.Length);
            floodTicks = lines = 0;
            sameFlood = sameCell = sameFloodMoved = 0;
            lastDigest = 0;
            lastCell = -1;
            phaseStart = lastFrame = now;
        }

        static void Report(float now)
        {
            int n = frameMs.Count;
            if (n == 0) return;
            var sorted = new List<float>(frameMs);
            sorted.Sort();
            float mean = (now - phaseStart) * 1000f / n;
            double tick = 1000.0 / Stopwatch.Frequency;
            Debug.Log($"NavProbe: phase={phase} {phaseNames[phase]} frames={n} fps={n / (now - phaseStart):F1} " +
                $"frame_ms mean={mean:F2} median={sorted[n / 2]:F2} p90={sorted[n * 9 / 10]:F2} max={sorted[n - 1]:F2}");
            var parts = new System.Text.StringBuilder($"NavProbe: phase={phase} a frame:");
            for (int i = 0; i < names.Count; i++)
                parts.Append($" {names[i]}={ticks[i] * tick / n:F3}ms/{(double)calls[i] / n:F1}");
            parts.Append($" flood={floodTicks * tick / n:F3}ms lines={(double)lines / n:F0}");
            if (lines > 0) parts.Append($" same_flood={sameFlood} same_cell={sameCell} same_flood_moved={sameFloodMoved}");
            Debug.Log(parts.ToString());
        }
    }
}
