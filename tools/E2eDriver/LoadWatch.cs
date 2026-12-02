using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace E2eDriver
{
    /// The frames around a colony's spawn (README.md, "Load watch"): with E2E_LOAD_WATCH=1 in
    /// the player's environment, from the mod's load on, Game.OnSpawn and the first Game.Update
    /// calls each record a line: the frame, Time's deltaTime, unscaledDeltaTime and timeScale,
    /// the pause, and GameClock's time; the first three GameClock.AddTime calls after a spawn
    /// record their dt and callers. Read as state: `type:E2eDriver.LoadWatch::Text`.
    public static class LoadWatch
    {
        static readonly List<string> lines = new List<string>();
        static int updatesAfterSpawn = -1;

        public static string Text => string.Join("\n", lines);

        public static void InstallIfAsked(Harmony harmony)
        {
            if (System.Environment.GetEnvironmentVariable("E2E_LOAD_WATCH") != "1") return;
            harmony.Patch(AccessTools.Method(typeof(Game), "OnSpawn"),
                prefix: new HarmonyMethod(typeof(LoadWatch), nameof(SpawnBefore)),
                postfix: new HarmonyMethod(typeof(LoadWatch), nameof(SpawnAfter)));
            harmony.Patch(AccessTools.Method(typeof(Game), "Update"), prefix: new HarmonyMethod(typeof(LoadWatch), nameof(UpdateBefore)));
            harmony.Patch(AccessTools.Method(typeof(Game), "Update"), postfix: new HarmonyMethod(typeof(LoadWatch), nameof(UpdateAfter)));
            harmony.Patch(AccessTools.Method(typeof(GameClock), "AddTime"), prefix: new HarmonyMethod(typeof(LoadWatch), nameof(ClockAdvances)));
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) =>
            {
                Record("scene-loaded " + scene.name);
                framesToTick = 8;
            };
            var ticker = new GameObject("E2eDriverLoadWatch");
            Object.DontDestroyOnLoad(ticker);
            ticker.AddComponent<Ticker>();
        }

        static int framesToTick;

        /// A line a frame for the frames after each scene load.
        sealed class Ticker : MonoBehaviour
        {
            void Update()
            {
                if (framesToTick > 0)
                {
                    framesToTick--;
                    Record("tick");
                }
            }
        }

        static void Record(string what)
        {
            if (lines.Count >= 200) return;
            var sb = new StringBuilder(what);
            sb.Append(" frame=").Append(Time.frameCount);
            sb.Append(" dt=").Append(Time.deltaTime.ToString("R"));
            sb.Append(" unscaled=").Append(Time.unscaledDeltaTime.ToString("R"));
            sb.Append(" scale=").Append(Time.timeScale.ToString("R"));
            var speed = SpeedControlScreen.Instance;
            sb.Append(" paused=").Append(speed == null ? "none" : speed.IsPaused.ToString());
            var clock = GameClock.Instance;
            sb.Append(" clock=").Append(clock == null ? "none" : clock.GetTime().ToString("R"));
            lines.Add(sb.ToString());
        }

        static void SpawnBefore()
        {
            updatesAfterSpawn = 0;
            advances = 0;
            Record("spawn-begin");
        }

        static void SpawnAfter() => Record("spawn-end");

        static void UpdateBefore()
        {
            if (updatesAfterSpawn < 0)
            {
                if (lines.Count < 20) Record("update-before-spawn");
                return;
            }
            if (updatesAfterSpawn++ < 4) Record("update");
        }

        static int advances;

        /// The first clock advances (dt above 0), each with the dt and the calls that led to it.
        static void ClockAdvances(float dt)
        {
            if (dt <= 0f || advances++ >= 3) return;
            Record("clock-advance dt=" + dt.ToString("R"));
            var trace = new System.Diagnostics.StackTrace(1, false);
            for (int i = 0; i < trace.FrameCount && i < 10; i++)
            {
                var m = trace.GetFrame(i).GetMethod();
                if (m != null) lines.Add("    at " + m.DeclaringType?.Name + "." + m.Name);
            }
        }

        static void UpdateAfter()
        {
            if (updatesAfterSpawn >= 0 && updatesAfterSpawn <= 4) Record("update-end");
        }
    }
}
