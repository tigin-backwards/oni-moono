#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using OniMoono.Host.Launch;

namespace OniMoono.Host.Sandbox
{
    /// The launcher's own windows about a level on trial (docs/SANDBOX.md, "Probation"): the
    /// question that keeps it, and the one after a trial that ended before the answer. Outside the sandbox; a test run
    /// (ONI_HOST_NO_DIALOG=1) shows none and the caller takes its answer.
    [SupportedOSPlatform("windows")]
    internal static class SandboxDialogs
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

        const uint Topmost = 0x40000, Question = 0x20, YesNo = 0x4;
        const int Yes = 6, No = 7;

        /// Keep the level on trial? Yes keeps it, and so does anything but No (a failed box); a
        /// test run (quiet) keeps it.
        public static bool Keep(SandboxLevel level, SandboxLevel previous, bool quiet) =>
            quiet || MessageBoxW(IntPtr.Zero, StartText.TextWithEnglish(StartText.SandboxKeep,
                [StartText.SandboxLevelName(level), StartText.SandboxLevelName(previous)], [SandboxLevels.Name(level), SandboxLevels.Name(previous)]),
                "Moono", YesNo | Question | Topmost) != No;

        /// A trial that ended before the answer, at the next start: start without the sandbox (or at
        /// the earlier level)? Only Yes goes back; No, a closed or failed box and a test run
        /// (quiet) keep the level.
        public static bool GoBackAfterUnfinished(SandboxLevel level, SandboxLevel previous, bool quiet) =>
            !quiet && MessageBoxW(IntPtr.Zero, previous == SandboxLevel.Off
                    ? StartText.TextWithEnglish(StartText.SandboxUnfinishedOff, [StartText.SandboxLevelName(level)], [SandboxLevels.Name(level)])
                    : StartText.TextWithEnglish(StartText.SandboxUnfinished, [StartText.SandboxLevelName(level), StartText.SandboxLevelName(previous)], [SandboxLevels.Name(level), SandboxLevels.Name(previous)]),
                "Moono", YesNo | Question | Topmost) == Yes;
    }
}
