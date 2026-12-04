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
    internal static class TestAppRestart
    {
        static int at = -1;
        static bool steam;

        /// The frame taken (-1: none), which the sandbox's launcher passes to the game's first start.
        public static int At => at;

        /// The variable's value for the game's first start (the sandbox's launcher).
        public static string Value => (steam ? "steam:" : "") + at.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public static void Take()
        {
            var value = Environment.GetEnvironmentVariable("ONI_TEST_APP_RESTART") ?? "";
            steam = value.StartsWith("steam:", StringComparison.Ordinal);
            if (int.TryParse(steam ? value[6..] : value, out int frame) && frame >= 0) at = frame;
            Environment.SetEnvironmentVariable("ONI_TEST_APP_RESTART", null);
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
            EngineLog.Engine($"ONI_TEST_APP_RESTART: App.Restart at frame {frame}");
            app!.GetMethod("Restart", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes)!.Invoke(instance, null);
        }
    }
}
