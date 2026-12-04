#nullable enable
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using OniMoono.Engine;

namespace OniMoono.Host
{
    /// The game's App.Restart starts the game again once per process, however often it is called.
    /// App.Restart starts a Restarter and quits; ours waits for this process to exit before it
    /// starts the game (OniMoono.Restarter), so each call left one more game to start at exit.
    /// ONI Together asks for a restart after each Steam mod KMod installs (its postfix of
    /// KMod.Manager.Install, when it waits for no mods of a multiplayer host), so a start that
    /// installed 30 subscriptions started 30 games at once, each of which installed them again
    /// and asked again. Klei's Restarter starts the game at once, and the original's
    /// single-instance check (SingleInstance) ends all those starts but one. Here a later call
    /// only quits, as App.Restart does after its Restarter. A call whose Restarter failed to start
    /// (an exception) counts for nothing, so the next one tries again. In Moono's sandbox the
    /// launcher starts the game again once, however often it is asked (SandboxChild).
    internal static class RestartOnce
    {
        static bool started;
        static int skipped;
        static MethodInfo? quit;

        /// True when this call starts the Restarter: the first, or the first after one that failed.
        internal static bool First() => !started;

        internal static void Started() => started = true;

        internal static void Reset() => (started, skipped) = (false, 0);

        public static void Install()
        {
            var app = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp-firstpass")?.GetType("App");
            if (app == null || !Patch(app)) EngineLog.Engine("restart once: App.Restart or App.Quit not found; each call starts a Restarter");
        }

        /// Patches `app`'s instance Restart() to start once, its static Quit() quitting for the
        /// later calls (RestartOnceTests, on a stand-in). False when either is missing.
        internal static bool Patch(Type app)
        {
            var restart = app.GetMethod("Restart", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
            quit = app.GetMethod("Quit", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
            if (restart == null || quit == null) return false;
            new Harmony("OniMoono.Host.RestartOnce").Patch(restart,
                prefix: new HarmonyMethod(typeof(RestartOnce), nameof(Prefix)) { priority = Priority.First },
                postfix: new HarmonyMethod(typeof(RestartOnce), nameof(Postfix)));
            return true;
        }

        static bool Prefix()
        {
            if (First())
            {
                EngineLog.Engine($"restart once: App.Restart from {Caller()}: the game starts again once this one exits");
                return true;
            }
            if (skipped++ == 0)
                EngineLog.Engine($"restart once: App.Restart again, from {Caller()}: this call only quits (later ones are not logged)");
            quit!.Invoke(null, null);
            return false;
        }

        /// The method that called App.Restart: the first frame past this prefix, the patched
        /// method and reflection's (TestAppRestart's call).
        static string Caller()
        {
            foreach (var frame in new System.Diagnostics.StackTrace(1).GetFrames())
            {
                var type = frame.GetMethod()?.DeclaringType;
                if (type == null || type == typeof(RestartOnce) || type.FullName == "App" || type.FullName!.StartsWith("System.", StringComparison.Ordinal)
                    || frame.GetMethod()!.Name.StartsWith("InvokeStub", StringComparison.Ordinal))
                    continue;
                return $"{type.FullName}.{frame.GetMethod()!.Name}";
            }
            return "?";
        }

        static void Postfix() => Started();
    }
}
