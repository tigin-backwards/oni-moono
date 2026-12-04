#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using OniMoono.Host.Launch;

namespace OniMoono.Host.Sandbox
{
    /// The launcher's own windows about a level on trial (docs/SANDBOX.md, "Probation"): the
    /// question that keeps it and the notice when it went back. Outside the sandbox; a test run
    /// (ONI_HOST_NO_DIALOG=1) shows none and the caller takes its answer.
    [SupportedOSPlatform("windows")]
    internal static class SandboxDialogs
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

        const uint Topmost = 0x40000, Information = 0x40, Question = 0x20, YesNo = 0x4;

        /// Keep the level on trial? Yes keeps it; a test run (quiet) keeps it.
        public static bool Keep(SandboxLevel level, SandboxLevel previous, bool quiet) =>
            quiet || MessageBoxW(IntPtr.Zero, StartText.TextWithEnglish(StartText.SandboxKeep,
                [StartText.SandboxLevelName(level), StartText.SandboxLevelName(previous)], [SandboxLevels.Name(level), SandboxLevels.Name(previous)]),
                "Moono", YesNo | Question | Topmost) == 6;

        /// A notice, information only (none in a test run).
        public static void Tell(string text, bool quiet)
        {
            if (!quiet) MessageBoxW(IntPtr.Zero, text, "Moono", Information | Topmost);
        }
    }
}
