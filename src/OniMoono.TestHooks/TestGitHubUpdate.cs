using System;
using System.Linq;
using System.Reflection;
using OniMoono.Engine;

namespace OniMoono.Host
{
    /// A test hook for the GitHub updater in the sandbox (scripts/sandbox-check-linux.sh, `github`):
    /// ONI_TEST_GITHUB_UPDATE=FRAME sends, at the first frame from FRAME on that has App.instance,
    /// what the game's dialogs send (GitHubUpdate): a `use-version` with a name that is no
    /// release's, then `update`; it polls the status every 30 frames and, once the job is done,
    /// calls the game's own App.Restart, as the restart dialog does. Each answer is logged.
    internal static class TestGitHubUpdate
    {
        static int at = -1, next = -1;
        static bool updating;

        public static void Take()
        {
            if (int.TryParse(Environment.GetEnvironmentVariable("ONI_TEST_GITHUB_UPDATE"), out int frame) && frame >= 0) at = frame;
        }

        public static void Frame(int frame)
        {
            if (at < 0 || frame < at || (next >= 0 && frame < next)) return;
            var app = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp-firstpass")?.GetType("App");
            var instance = app?.GetField("instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (instance == null) return;
            next = frame + 30;
            if (!updating)
            {
                updating = true;
                var bad = GitHubUpdate.Send("use-version", "../../2026.12.20.01", Log);
                Log($"ONI_TEST_GITHUB_UPDATE: use-version ../../2026.12.20.01 answered: {string.Join(" | ", bad)}");
                var started = GitHubUpdate.Send("update", null, Log);
                Log($"ONI_TEST_GITHUB_UPDATE: update answered: {string.Join(" | ", started)}");
                return;
            }
            var status = GitHubUpdate.Status(Log);
            if (status[0] == "running") return;
            at = -1;
            Log($"ONI_TEST_GITHUB_UPDATE: the job ended: {string.Join(" | ", status)}");
            if (status[0] != "done") return;
            GitHubUpdate.BeforeRestart();
            Log($"ONI_TEST_GITHUB_UPDATE: App.Restart at frame {frame}");
            app!.GetMethod("Restart", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes)!.Invoke(instance, null);
        }

        static void Log(string line) => EngineLog.Engine(line);
    }
}
