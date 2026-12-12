#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using OniMoono.Host.Sandbox;

namespace OniMoono.Host.Launcher
{
    /// Whether this start shows the Moono launcher (docs/LAUNCHER.md), and what follows its Play.
    /// Opt-in: settings.json's "launcher" (Moono Tweaks' Use the Moono launcher, or the
    /// launcher's own setting), or `--launcher on` for one start. The sandbox needs it: with a
    /// sandbox level in the policy file the launcher shows whatever the settings file says, as the
    /// launcher is where the level is chosen and the game (where a mod can write the settings
    /// file) must not be able to hide it.
    internal static class LauncherStart
    {
        public const string LaunchedVariable = LauncherDecision.LaunchedVariable;

        /// The folder of the sandbox's policy and block log on this system (each launcher's).
        public static string SandboxFolder(string? runHome)
        {
            if (OperatingSystem.IsWindows())
                return runHome != null ? Path.Combine(Path.GetFullPath(runHome), "AppData", "Local") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (OperatingSystem.IsMacOS()) return SandboxLauncherMac.SupportFolder(runHome);
            if (OperatingSystem.IsLinux()) return SandboxLinux.LocalData(runHome);
            return runHome != null ? Path.Combine(Path.GetFullPath(runHome), "local", "share") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        /// The game after Play, when no sandbox runs it: this executable again with the same
        /// arguments, marked as the launcher's (LaunchedVariable), waited for. Its exit code.
        /// `program`: another to start so (the install's entry point after a version switch).
        public static int RunGame(string[] args, Action<string> log, string? program = null)
        {
            var exe = program ?? Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var a in args) start.ArgumentList.Add(a);
            start.Environment[LauncherDecision.LaunchedVariable] = "1";
            using var game = Process.Start(start) ?? throw new InvalidOperationException("the game did not start");
            log($"launcher: started the game, process {game.Id}");
            // A quit asked of the launcher (SIGTERM, SIGINT: a test run's end, a logout) goes on
            // to the game, which quits as it would (QuitSignals); the launcher waits for it.
            using var term = OperatingSystem.IsWindows() ? null : System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, ctx =>
            {
                ctx.Cancel = true;
                Signal(game.Id, 15);
            });
            using var interrupt = OperatingSystem.IsWindows() ? null : System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGINT, ctx =>
            {
                ctx.Cancel = true;
                Signal(game.Id, 2);
            });
            game.WaitForExit();
            log($"launcher: the game ended with {game.ExitCode}");
            return game.ExitCode;
        }

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "kill")]
        static extern int Kill(int pid, int signal);

        static void Signal(int pid, int signal)
        {
            try { Kill(pid, signal); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        }
    }
}
