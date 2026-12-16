#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OniMoono.Host.Install;

namespace OniMoono.Host.Launch
{
    /// Program.Main's first step after the options: how this start came about (StandaloneLaunch)
    /// and, for a versioned install, which version plays (VersionedStart). The log is not open
    /// yet, so the lines wait in Log until it is.
    internal static class LaunchStep
    {
        public static readonly List<string> Log = new();

        /// Null to go on, else the process's exit code (a hand-off, a failure, a version switch).
        public static int? Run(Options options)
        {
            var machine = new SteamLibrary.Machine();
            var library = new SteamLibrary(machine);
            var clientLog = new List<string>();
            var client = new SteamClient(library, machine, clientLog.Add);
            var plan = StandaloneLaunch.Decide(options.GameExecutable != null, options.GameDirGiven, library, client,
                StandaloneLaunch.MemoryPath(options.RunHome, machine), installs => StandaloneLaunch.Choose(installs, machine, library.IsTest),
                TimeSpan.FromSeconds(90));
            Log.AddRange(plan.Log);
            Log.AddRange(clientLog);
            switch (plan.Mode)
            {
                case StandaloneLaunch.Mode.Standalone:
                    options.GameDir = plan.GameDir!;
                    break;
                case StandaloneLaunch.Mode.Direct:
                    clientLog.Clear();
                    plan = StandaloneLaunch.Direct(options.GameDir, machine.Windows, NoSteamStart(options, library, machine.Env), library, client, TimeSpan.FromSeconds(90));
                    Log.AddRange(clientLog);
                    Log.AddRange(plan.Log);
                    if (plan.Mode == StandaloneLaunch.Mode.Failed) goto case StandaloneLaunch.Mode.Failed;
                    break;
                case StandaloneLaunch.Mode.HandOff:
                    client.Open(plan.Url!, plan.Root);
                    foreach (var line in Log) Console.Error.WriteLine(line);
                    if (plan.Message != null) StandaloneLaunch.Tell(plan.Message, error: false, library.IsTest);
                    return 0;
                case StandaloneLaunch.Mode.Failed:
                    foreach (var line in Log) Console.Error.WriteLine(line);
                    StandaloneLaunch.Tell(plan.Message!, error: true, library.IsTest);
                    return 2;
            }

            // The game's files Moono reads: an incomplete install is told to the player, to
            // verify the game's files in Steam, before anything of the game loads.
            var missing = GameFiles.Missing(options.GameDir, OperatingSystem.IsMacOS());
            if (GameFiles.Message(options.GameDir, missing) is { } incomplete)
            {
                Log.Add($"game files: missing from {options.GameDir}: {string.Join(", ", missing)}");
                foreach (var line in Log) Console.Error.WriteLine(line);
                StandaloneLaunch.Tell(incomplete, error: true, library.IsTest);
                return 2;
            }

            if (plan.SteamAppId) StandaloneLaunch.SetAppId();

            PlainPlayer.LogForwarded(Log);
            // The game data folder's run home, for the updater's checks (DataFolderGate).
            DataFolderGate.Use(options.RunHome);
            var installRoot = Environment.GetEnvironmentVariable(VersionedInstall.RootVariable) is { Length: > 0 } root ? root : null;
            if (installRoot != null && VersionedStart.Run(installRoot, options.GameDir, options.UseVersion, Log, options.RunHome) is int exit)
            {
                foreach (var line in Log) Console.Error.WriteLine(line);
                return exit;
            }
            // A release's player from its own folder: Update makes or uses the GitHub install.
            if (installRoot == null) PlainPlayer.Detect(options.GameDir, Log);
            return null;
        }

        /// Why a `--game` start doesn't start Steam (null: it does when Steam isn't running): a
        /// stand-in steam_api (`--native-override steam_api=…`), or a test or tool run (a run home,
        /// made-up Steam installs, a process of scripts/contain.sh, headless, a check or dump).
        internal static string? NoSteamStart(Options options, SteamLibrary library, Func<string, string?> env)
        {
            if (options.NativeOverrides.Keys.FirstOrDefault(k => k.StartsWith("steam_api", StringComparison.Ordinal)) is { } name)
                return $"--native-override {name}";
            if (options.RunHome != null) return "a test run: --run-home";
            if (library.IsTest) return "a test run: " + SteamLibrary.RootsVariable;
            if (env("ONI_CONTAINED") is { Length: > 0 }) return "a test run: scripts/contain.sh";
            if (options.Headless || options.BatchMode) return "a headless run";
            if (options.CheckTypes || options.CheckTweaks != null || options.CheckAssets || options.CheckBind || options.CheckShaders || options.CheckNatives
                || options.DumpShader != null || options.DumpScript != null)
                return "a check run";
            return null;
        }
    }
}
