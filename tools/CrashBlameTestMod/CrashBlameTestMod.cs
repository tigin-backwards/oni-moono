using HarmonyLib;
using KMod;
using UnityEngine;

namespace CrashBlameTestMod
{
    /// Once a colony runs unpaused, Count tickers (ISim33ms components) are spawned: the game's
    /// SimAndRenderScheduler calls each one's Sim33ms, an interface call our type then dominates,
    /// about 30 times a second. After Seconds of real time running, the tickers throw a
    /// NullReferenceException in Sim33ms's own body (small, so the JIT may inline it into the
    /// game's caller once it has tiered up with profile data): the crash dialog opens. Probe has
    /// the calls made before it, and whether the mod is still enabled and blamed.
    public sealed class Mod : UserMod2
    {
        public const int Count = 300;
        public const float Seconds = 25f;
        internal static KMod.Mod Self;

        public override void OnLoad(Harmony harmony)
        {
            Self = mod;
            harmony.Patch(AccessTools.Method("Game:OnSpawn"), postfix: new HarmonyMethod(typeof(Mod), nameof(AfterSpawn)));
            Debug.Log("CrashBlameTest: loaded");
        }

        static void AfterSpawn() => new GameObject("CrashBlameTest").AddComponent<Driver>();
    }

    public static class Probe
    {
        public static long Calls;
        public static bool Armed, Enabled = true, Blamed, Thrown;
        public static object Target;
        public static int Length;
    }

    public sealed class Ticker : KMonoBehaviour, ISim33ms
    {
        // Small on purpose: no call of the mod's own, so the throw is in this method's body.
        public void Sim33ms(float dt)
        {
            Probe.Calls++;
            if (Probe.Armed) Probe.Length += ((string)Probe.Target).Length;
        }
    }

    public sealed class Driver : MonoBehaviour
    {
        float running;
        bool spawned;

        void Update()
        {
            var self = Mod.Self;
            if (self != null && Global.Instance?.modManager != null)
            {
                // The manager's entry: KMod may replace the Mod that loaded the DLL after the load.
                Probe.Enabled = Global.Instance.modManager.IsModEnabled(self.label);
                Probe.Blamed = Global.Instance.modManager.FindMod(self.label)?.foundInStackTrace ?? false;
            }
            if (Time.timeScale <= 0f || Probe.Armed) return;
            if (!spawned)
            {
                spawned = true;
                for (int i = 0; i < Mod.Count; i++)
                    new GameObject("CrashBlameTicker").AddComponent<Ticker>();
                Debug.Log($"CrashBlameTest: {Mod.Count} tickers");
            }
            running += Time.unscaledDeltaTime;
            if (running < Mod.Seconds) return;
            Debug.Log($"CrashBlameTest: armed after {Probe.Calls} calls");
            Probe.Armed = true;
        }
    }
}
