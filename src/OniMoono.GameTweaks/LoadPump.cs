using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using KSerialization;
using OniMoono.Tweaks;

namespace OniMoono.GameTweaks
{
    /// Always on (not a Moono Tweaks row): the window takes its messages while the game's
    /// serializer reads a save (docs/tweaks/pump-during-loads.md).
    ///
    /// SaveLoader.Load reads every object of the save through KSerialization's
    /// DeserializationMapping.Deserialize, which calls no engine code between objects for long
    /// stretches: a late-game colony's 17,000 days of reports took 6 s, past the 5 s after which
    /// Windows calls the window hung (and the watcher wrote a hang dump, pausing the load 1.9 s
    /// more). The engine's own long steps already take the window's messages every 100 ms
    /// (MainThreadPump, ARCHITECTURE §3, "Window messages during long frames"); this gives
    /// Deserialize the same: a prefix counts its calls and, every 256th on the main thread,
    /// moves the colony load's progress for the hang watcher (Breadcrumbs.LoadProgressed) and
    /// asks the engine's pump, which takes the messages when 100 ms have gone by since the
    /// last. Every object, nested ones too, goes through Deserialize, so any large save is
    /// covered, not only its reports.
    ///
    /// Nothing the pump receives reaches the game within the frame: the engine keeps GLFW's
    /// callbacks (keys, mouse, focus, size) and replays them at the next frame's poll, and the
    /// pump calls no game code. The game's state, the bytes read and the objects made are
    /// the game's. Stands down (off for the session, one line in the log) when another owner
    /// patches Deserialize (ForeignPatches), checked at each pump.
    [GameMember(GameUse.Prefix, "System.Boolean KSerialization.DeserializationMapping::Deserialize(System.Object,IReader)")]
    public static class LoadPump
    {
        public const string Name = "pump-during-loads";

        /// The host's side (GameTweaks.LoadPumpBridge): on the main thread, the colony load's
        /// progress moved, and true; false on another thread.
        public static Func<bool> MainThreadStep;

        /// The host's side: the engine's pump (MainThreadPump.Maybe), which takes the window's
        /// messages at most every 100 ms.
        public static System.Action Pump;

        /// For tests: the pumps asked for.
        public static int Pumps;

        /// Why it stood down (another owner's patch), or null.
        public static string Off;

        static MethodBase deserialize;
        static uint calls;
        static long next;

        public static void Install(Harmony harmony)
        {
            deserialize = AccessTools.Method(typeof(DeserializationMapping), nameof(DeserializationMapping.Deserialize), [typeof(object), typeof(IReader)])
                ?? throw new MissingMethodException("KSerialization.DeserializationMapping", "Deserialize");
            harmony.Patch(deserialize, prefix: new HarmonyMethod(typeof(LoadPump), nameof(Deserializing)));
        }

        static void Deserializing()
        {
            if ((++calls & 255) == 0) Step();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Step()
        {
            if (MainThreadStep is not { } step || !step()) return;
            long now = Stopwatch.GetTimestamp();
            if (now < next) return;
            next = now + Stopwatch.Frequency / 10;
            if (Off != null) return;
            if (ForeignPatches.Find(deserialize) is { } why)
            {
                Off = why;
                global::Debug.Log($"{Name}: off ({why})");
                return;
            }
            Pumps++;
            Pump?.Invoke();
        }
    }
}
