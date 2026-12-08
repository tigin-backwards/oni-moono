#nullable enable
using System;
using System.Diagnostics;
using System.IO;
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
    ///
    /// #181. On Windows, a copy of the game not from Steam (Epic's) restarts with Moono's own
    /// App.Restart: the Steam build's (U60-766087), which starts the Restarter.exe beside this
    /// process's executable with that executable's path and the game's arguments, then quits.
    /// That Restarter is Moono's (the player's own, or the versioned install's entry point's
    /// copy: RestartEntry), and starts Moono again. The Epic build's App.Restart is not Steam's
    /// code (Klei builds each store's App separately, and an Epic copy was not at hand to read
    /// it): an Epic player's restart started Epic's Oxygen Not Included, without Moono. Steam
    /// copies keep the game's own, which is that code.
    internal static class RestartOnce
    {
        static bool started;
        static int skipped;
        static MethodInfo? quit;
        /// Whether Moono's App.Restart replaces the game's (Own).
        static bool own;

        /// Starts a process: Process.Start, or a test's stand-in.
        internal static Action<ProcessStartInfo> Start = info => Process.Start(info)?.Dispose();

        /// ONI_MOONO_OWN_RESTART=1: Moono's App.Restart on a Steam copy too (check-restart.sh).
        public const string OwnVariable = "ONI_MOONO_OWN_RESTART";

        /// Whether Moono's App.Restart replaces the game's: on Windows, for a copy not from
        /// Steam (`steamCopy` false), or when `forced` (OwnVariable).
        internal static bool Own(bool windows, bool steamCopy, bool forced) => windows && (!steamCopy || forced);

        /// True when this call starts the Restarter: the first, or the first after one that failed.
        internal static bool First() => !started;

        internal static void Started() => started = true;

        internal static void Reset() => (started, skipped, own) = (false, 0, false);

        public static void Install(bool ownRestart = false)
        {
            own = ownRestart;
            var app = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp-firstpass")?.GetType("App");
            if (app == null || !Patch(app)) EngineLog.Engine("restart once: App.Restart or App.Quit not found; each call starts a Restarter");
        }

        /// Patches `app`'s instance Restart() to start once, its static Quit() quitting for the
        /// later calls (RestartOnceTests, on a stand-in). False when either is missing.
        internal static bool Patch(Type app, bool ownRestart)
        {
            own = ownRestart;
            return Patch(app);
        }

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
                EngineLog.Engine($"restart once: App.Restart from {Caller()}: the game starts again once this one exits"
                    + (own ? " (Moono's App.Restart: a copy not from Steam)" : ""));
                if (!own) return true;
                RestartHere();
                quit!.Invoke(null, null);
                return false;
            }
            if (skipped++ == 0)
                EngineLog.Engine($"restart once: App.Restart again, from {Caller()}: this call only quits (later ones are not logged)");
            quit!.Invoke(null, null);
            return false;
        }

        /// The Steam build's App.Restart up to its Quit (U60-766087): Restarter.exe beside this
        /// process's executable, given that executable's full path and the game's arguments,
        /// each in quotes as the game puts them. An exception (no Restarter) goes to the caller,
        /// as the game's does, and the call counts for nothing (the postfix doesn't run).
        internal static void RestartHere()
        {
            var exe = Path.GetFullPath(Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName);
            var info = new ProcessStartInfo(Path.Combine(Path.GetDirectoryName(exe)!, "Restarter.exe"))
            {
                UseShellExecute = true,
                CreateNoWindow = true,
                Arguments = "\"" + exe + "\"" + string.Concat(Environment.GetCommandLineArgs().Skip(1).Select(a => " \"" + a + "\"")),
            };
            // The game's own lines (Debug.LogFormat there).
            EngineLog.Engine($"Restarting\n\texe ({exe})\n\tfull ({exe})\n\tdir ({Path.GetDirectoryName(exe)})");
            EngineLog.Engine($"Restarter arguments: {info.Arguments}");
            Start(info);
        }

        /// The method that called App.Restart: the first frame past this prefix, the patched
        /// method and reflection's (TestAppRestart's call).
        static string Caller()
        {
            foreach (var frame in new StackTrace(1).GetFrames())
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
