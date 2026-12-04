using System;
using System.Linq;
using System.Reflection;
using OniMoono.Engine;

namespace OniMoono.Host
{
    /// A test hook for the Restarter (scripts/check-restart.sh): ONI_TEST_APP_RESTART=FRAME calls
    /// the game's own App.Restart, as the language screen's restart does, at the first frame from
    /// FRAME on that has App.instance. Take reads the variable at start-up and clears it, so the
    /// player the restart starts plays on. Unset, it costs one comparison a frame.
    /// ONI_TEST_APP_RESTART=steam:FRAME restarts as the DLC screen does (SteamDistributionPlatform.
    /// ToggleDLCSubscription): Application.OpenURL("steam://rungameid/457140"), then App.Quit
    /// (scripts/sandbox-check-windows.sh: the sandbox's launcher starts the game again).
    /// ONI_TEST_APP_RESTART=FRAMExN calls App.Restart N times in that frame, as a mod that asks for
    /// a restart for each mod Steam installs does (ONI Together); one restart must follow
    /// (RestartOnce). ONI_TEST_APP_RESTART_STARTS=FILE: each start appends its process id to FILE,
    /// before the single-instance check, so the check counts the processes a restart started.
    internal static class TestAppRestart
    {
        public const string StartsVariable = "ONI_TEST_APP_RESTART_STARTS";
        static int at = -1;
        static int times = 1;
        static bool steam;

        /// The frame taken (-1: none), which the sandbox's launcher passes to the game's first start.
        public static int At => at;

        /// The variable's value for the game's first start (the sandbox's launcher).
        public static string Value => (steam ? "steam:" : "") + at.ToString(System.Globalization.CultureInfo.InvariantCulture) + (times > 1 ? "x" + times.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");

        public static void Take()
        {
            var value = Environment.GetEnvironmentVariable("ONI_TEST_APP_RESTART") ?? "";
            steam = value.StartsWith("steam:", StringComparison.Ordinal);
            if (steam) value = value[6..];
            if (value.IndexOf('x') is int x and > 0)
            {
                if (int.TryParse(value[(x + 1)..], out int n) && n > 0) times = n;
                value = value[..x];
            }
            if (int.TryParse(value, out int frame) && frame >= 0) at = frame;
            Environment.SetEnvironmentVariable("ONI_TEST_APP_RESTART", null);
            if (Environment.GetEnvironmentVariable(StartsVariable) is { Length: > 0 } starts)
                System.IO.File.AppendAllText(starts, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
        }

        public static void Frame(int frame)
        {
            if (at < 0 || frame < at) return;
            var app = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp-firstpass")?.GetType("App");
            var instance = app?.GetField("instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (instance == null) return;
            at = -1;
            if (steam)
            {
                EngineLog.Engine($"ONI_TEST_APP_RESTART: steam://rungameid/457140 and App.Quit at frame {frame}");
                UnityEngine.Application.OpenURL("steam://rungameid/457140");
                app!.GetMethod("Quit", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)!.Invoke(null, null);
                return;
            }
            EngineLog.Engine($"ONI_TEST_APP_RESTART: App.Restart at frame {frame}{(times > 1 ? $", {times} times" : "")}");
            var restart = app!.GetMethod("Restart", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes)!;
            for (int i = 0; i < times; i++) restart.Invoke(instance, null);
        }
    }
}
