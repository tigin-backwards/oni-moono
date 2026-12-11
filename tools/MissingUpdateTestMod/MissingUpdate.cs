using System;
using HarmonyLib;
using KMod;
using UnityEngine;

namespace MissingUpdateTestMod
{
    /// Transit Tube Overlay on U60 in small: once a colony runs unpaused, a script's LateUpdate ends
    /// with a virtual call to an override that names Game.MoonoTestGone, a method the game lacks.
    /// Both players fail that override as a whole at every call (Mono's JIT: a
    /// MissingMethodException from LateUpdate's frame; ours: the host's MonoMissingTypes stub), so
    /// each frame logs one exception. The log callback counts them and those whose trace starts
    /// with LateUpdate; after Count of them a `MissingUpdate:` line says both, and the script stops.
    public sealed class Mod : UserMod2
    {
        public const int Count = 100;

        public override void OnLoad(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method("Game:OnSpawn"), postfix: new HarmonyMethod(typeof(Mod), nameof(AfterSpawn)));
            Debug.Log("MissingUpdate: loaded");
        }

        static void AfterSpawn()
        {
            var go = new GameObject("MissingUpdate");
            go.AddComponent<TailScreen>().step = new GoneStep();
        }
    }

    public class Step
    {
        public virtual void Run() { }
    }

    public sealed class GoneStep : Step
    {
        public override void Run() => Game.MoonoTestGone();
    }

    public sealed class TailScreen : MonoBehaviour
    {
        public Step step;
        int exceptions, withFrame;
        bool started;

        void OnEnable() => Application.logMessageReceived += Received;

        void OnDisable() => Application.logMessageReceived -= Received;

        // The last call: in tail position, as OverlayScreen.LateUpdate's `mode.Update()`. From the
        // first frame the game runs unpaused on, so the error dialog opens after the load's.
        void LateUpdate()
        {
            started |= Time.timeScale > 0f;
            if (!started) return;
            step.Run();
        }

        void Received(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Exception || !condition.Contains("MoonoTestGone")) return;
            exceptions++;
            if (stackTrace.StartsWith("MissingUpdateTestMod.TailScreen.LateUpdate ()", StringComparison.Ordinal)) withFrame++;
            if (exceptions < Mod.Count) return;
            enabled = false;
            Debug.Log($"MissingUpdate: {exceptions} exceptions, {exceptions - withFrame} without the LateUpdate frame");
        }
    }
}
