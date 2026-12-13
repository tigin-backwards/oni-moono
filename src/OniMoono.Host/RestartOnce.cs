#nullable enable
using System;
using System.Collections.Generic;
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

        /// The game's command line (a test's stand-in).
        internal static Func<string[]> Arguments = Environment.GetCommandLineArgs;

        /// Shows the player a message once the game's window has left the screen at the quit
        /// (PlayerLoop.QuitError), or a test's stand-in.
        internal static Action<string> TellAtQuit = message => PlayerLoop.RequestQuit(0, message);

        /// Whether the game was started with Epic's login code for one use
        /// (`-AUTH_TYPE=exchangecode`, as the Epic Games Launcher and Legendary pass it), which a
        /// restart can't use again (#181).
        internal static bool OneTimeEpicLogin(IEnumerable<string> arguments) =>
            arguments.Any(a => a.Equals("-AUTH_TYPE=exchangecode", StringComparison.OrdinalIgnoreCase));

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
            if (OneTimeEpicLogin(Arguments())) InstallQuitLabels();
        }

        /// The game's labels of buttons that call App.Restart (U60-766861): the Mods screen's and
        /// KMod.Manager's restart dialogs (MOD_DIALOGS.RESTART.OK, which Moono's own restart
        /// dialogs use too: Moono Tweaks' and the GitHub update's), the language screens'
        /// (TRANSLATIONS_SCREEN.RESTART) and the data-collection options' (METRICS_OPTIONS_SCREEN
        /// .RESTART_BUTTON). The DLC toggles' buttons say OK.
        internal static readonly (string Type, string Field)[] RestartLabels =
        [
            ("STRINGS.UI+FRONTEND+MOD_DIALOGS+RESTART", "OK"),
            ("STRINGS.UI+FRONTEND+TRANSLATIONS_SCREEN", "RESTART"),
            ("STRINGS.UI+FRONTEND+METRICS_OPTIONS_SCREEN", "RESTART_BUTTON"),
        ];

        /// The game's "QUIT" (the main menu's Quit button), in the game's language. Not the mod
        /// errors screen's "CLOSE", which these buttons said first: beside the dialogs' other
        /// button (CONTINUE, LATER, CANCEL) it read as closing the dialog, not the game (#181).
        internal static readonly (string Type, string Field) QuitLabel = ("STRINGS.UI+FRONTEND+MAINMENU", "QUITTODESKTOP");

        /// #181: with Epic's one-time login a restart quits (Prefix), so the buttons that restart
        /// say Quit: each RestartLabels LocString becomes QuitLabel's text (its key kept), at
        /// install and after each Localization.OverloadStrings (the game's language, and a
        /// translation mod's, replace the LocStrings). Where the game restarts stays the game's:
        /// the Mods screen asks once, as it closes, after every change, and its CONTINUE (Moono
        /// Tweaks' LATER) keeps the game running with the changes saved for the next start.
        static void InstallQuitLabels()
        {
            var game = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp");
            if (game == null) return;
            labelsAssembly = game;
            int swapped = SwapRestartLabels(game.GetType);
            var overload = game.GetType("Localization")?.GetMethod("OverloadStrings", BindingFlags.Public | BindingFlags.Static, [typeof(Dictionary<string, string>)]);
            if (overload != null)
                new Harmony("OniMoono.Host.RestartOnce").Patch(overload, postfix: new HarmonyMethod(typeof(RestartOnce), nameof(OverloadStringsPostfix)));
            EngineLog.Engine($"restart once: Epic's one-time login: {swapped} of {RestartLabels.Length} restart buttons say Quit"
                + (overload == null ? " (Localization.OverloadStrings not found: a language load puts Restart back)" : ""));
        }

        static Assembly? labelsAssembly;

        static void OverloadStringsPostfix()
        {
            if (labelsAssembly != null) SwapRestartLabels(labelsAssembly.GetType);
        }

        /// Sets each RestartLabels field to a new LocString (the type of the field) with
        /// QuitLabel's text and the field's key; how many it set (RestartOnceTests, on stand-ins).
        internal static int SwapRestartLabels(Func<string, Type?> type)
        {
            var quit = type(QuitLabel.Type)?.GetField(QuitLabel.Field, BindingFlags.Public | BindingFlags.Static);
            var text = quit?.GetValue(null) is { } quitString ? Text(quitString) : null;
            if (string.IsNullOrEmpty(text)) return 0;
            int swapped = 0;
            foreach (var (typeName, fieldName) in RestartLabels)
            {
                var field = type(typeName)?.GetField(fieldName, BindingFlags.Public | BindingFlags.Static);
                if (field?.GetValue(null) is not { } current) continue;
                var locString = field.FieldType;
                var replacement = locString.GetConstructor([typeof(string)])?.Invoke([text]);
                var key = locString.GetProperty("key")?.GetValue(current);
                var setKey = key == null ? null : locString.GetMethod("SetKey", [key.GetType()]);
                if (replacement == null) continue;
                setKey?.Invoke(replacement, [key]);
                field.SetValue(null, replacement);
                swapped++;
            }
            return swapped;

            static string? Text(object locString) => locString.GetType().GetProperty("text")?.GetValue(locString) as string;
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
            if (First() && OneTimeEpicLogin(Arguments()))
            {
                EngineLog.Engine($"restart once: App.Restart from {Caller()}: not started again, as Epic's login code (-AUTH_TYPE=exchangecode) "
                    + "works for one start and the game would start without its DLC (#181); the game quits and the player is told to start it again");
                Started();
                TellAtQuit(Launch.StartText.Text(Launch.StartText.EpicRestart));
                quit!.Invoke(null, null);
                return false;
            }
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
