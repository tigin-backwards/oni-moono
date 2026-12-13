using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using OniMoono.Engine;
using OniMoono.Host;

namespace OniMoono.TestHooks
{
    /// `--test-native-crash hang-update[:FRAME]` (NativeCrashTest): a script whose Update spins in
    /// managed code, so the window stops answering inside a named callback, as a script's endless
    /// loop would: the watcher's hang line names it from the breadcrumbs, and its hang dumps hold
    /// the managed stack (SpinUntilEnded). The game is ended as Windows ends a hung game on "Close
    /// the program" (0xCFFFFFFF), and as macOS's Force Quit does (SIGKILL), once the watcher has
    /// seen the hang and written its dumps (60 s at most).
    internal sealed class HangingScript : UnityEngine.MonoBehaviour
    {
        static volatile bool spinning;

        public static void Begin(string what)
        {
            var go = new UnityEngine.GameObject("Moono hang test");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<HangingScript>();
            var ender = new Thread(EndOnceSeen) { IsBackground = true, Name = "Hang test ender" };
            ender.Start();
            EngineLog.Engine($"test native crash: {what}: {typeof(HangingScript).FullName}.Update spins once a colony runs");
        }

        /// The game's Game.Instance, read by reflection (the hooks have no reference to the game).
        static readonly System.Reflection.PropertyInfo? game = HarmonyLib.AccessTools.Property(HarmonyLib.AccessTools.TypeByName("Game"), "Instance");
        int waited, loaded = -1, sequence;
        long ticks;

        /// Spins once a colony has been running for 120 frames (the save the run resumes), or
        /// after 3,000 frames without one (a run that stays at the menu).
        void Update()
        {
            waited++;
            if (loaded < 0 && game?.GetValue(null) != null)
            {
                loaded = waited;
                sequence = Breadcrumbs.MainSequence;
                ticks = Stopwatch.GetTimestamp();
            }
            if (!(loaded >= 0 && waited - loaded >= 120) && waited < 3000) return;
            if (loaded >= 0) LogCost(waited - loaded);
            EngineLog.Engine($"test native crash: hang-update: {typeof(HangingScript).FullName}.Update spins now");
            spinning = true;
            SpinUntilEnded();
        }

        /// What the breadcrumbs cost the colony's last FRAMES frames: the callbacks they entered,
        /// and the time of as many Enter/Leave pairs here.
        void LogCost(int frames)
        {
            int callbacks = Breadcrumbs.MainSequence - sequence;
            double ms = Stopwatch.GetElapsedTime(ticks).TotalMilliseconds;
            const int pairs = 10_000_000;
            int crumb = Breadcrumbs.Callback(GetType(), Breadcrumbs.Start);
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < pairs; i++) Breadcrumbs.Leave(Breadcrumbs.Enter(crumb));
            double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / pairs;
            EngineLog.Engine(
                $"test native crash: hang-update: breadcrumbs: {callbacks:N0} callbacks in {frames} frames ({callbacks / frames:N0} a frame, {ms / frames:F1} ms a frame); {ns:F2} ns an Enter/Leave pair, so {callbacks / frames * ns / 1000:F1} us a frame");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void SpinUntilEnded()
        {
            long n = 0;
            while (Volatile.Read(ref n) >= 0) n++;
        }

        static void EndOnceSeen()
        {
            while (!spinning) Thread.Sleep(50);
            for (int i = 0; i < 600 && NativeCrashes.HangState != NativeCrashes.HangHung; i++) Thread.Sleep(100);
            if (OperatingSystem.IsWindows()) TerminateProcess(GetCurrentProcess(), 0xCFFFFFFF);
            else kill(Environment.ProcessId, 9);
        }

        [DllImport("kernel32.dll")]
        static extern nint GetCurrentProcess();

        [DllImport("kernel32.dll")]
        static extern bool TerminateProcess(nint process, uint code);

        [DllImport("libc")]
        static extern int kill(int pid, int signal);
    }
}
