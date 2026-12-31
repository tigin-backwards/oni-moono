#nullable enable
using System;
using OniMoono.Host.Sandbox;

namespace OniMoono.Host.Launcher
{
    /// Whether a start shows the Moono launcher (LauncherStart, docs/LAUNCHER.md). Plain .NET (the
    /// tests compile it in).
    internal static class LauncherDecision
    {
        /// Set for the game the launcher starts (and for its restarts, which inherit it): that
        /// start shows no launcher and leaves the single-instance check to the launcher.
        public const string LaunchedVariable = "ONI_MOONO_LAUNCHED";
        /// ONI_LAUNCHER=on: as --launcher on (test specs).
        public const string TestVariable = "ONI_LAUNCHER";

        /// Whether to show the launcher, and why (for the log). `policyLevel`: the policy file's
        /// level; `quiet`: a test run that shows no window unless `--launcher on` asks;
        /// `dataFolderProblem`: the game data folder is missing or its record unreadable;
        /// `policyUnreadable`: the sandbox's policy file can't be read.
        public static (bool Show, string Why) Decide(Options o, PlayerSettings settings, SandboxLevel policyLevel, Func<string, string?> env, bool quiet, bool dataFolderProblem = false, bool policyUnreadable = false)
        {
            if (env(LaunchedVariable) == "1") return (false, "the game it started");
            if (o.Headless || o.BatchMode) return (false, "a headless run");
            if (o.CheckTypes || o.CheckTweaks != null || o.CheckAssets || o.CheckBind || o.CheckShaders || o.CheckNatives || o.DumpShader != null
                || o.DumpScript != null || o.DeviceScenes != null || o.TestNativeCrash != null)
                return (false, "a check run");
            if (o.Launcher == false) return (false, "--launcher off");
            // Asked for: shown in a run that ends by itself too (--frames: the tests').
            if (o.Launcher == true) return (true, "--launcher on");
            if (o.Frames >= 0) return (false, "a run that ends by itself (--frames)");
            // A test spec's way to ask (its runs pass no arguments of their own).
            if (env(TestVariable) == "on") return (true, TestVariable + "=on");
            if (quiet) return (false, "a test run (--launcher on shows it)");
            if (o.Sandbox != null) return (false, "--sandbox for this start");
            if (settings.Launcher == true) return (true, "on in the settings file");
            // The game data folder missing or its record unreadable: the game wouldn't start, and
            // the System page is where the player chooses one (#210).
            if (dataFolderProblem) return (true, "the game data folder needs a choice");
            // The same for the sandbox's level, on its page.
            if (policyUnreadable) return (true, "the sandbox's policy file can't be read");
            if (policyLevel != SandboxLevel.Off) return (true, $"the sandbox is {SandboxLevels.Name(policyLevel)}, which needs it");
            return (false, "off");
        }

    }
}
