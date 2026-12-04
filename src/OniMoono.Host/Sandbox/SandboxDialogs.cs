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

        const uint Topmost = 0x40000, Question = 0x20, Warning = 0x30, YesNo = 0x4, SecondDefault = 0x100;
        const int Yes = 6, No = 7;

        /// Keep the level on trial? Shown a few seconds after the game said its menu is up, Keep
        /// (Yes) the default. No asks again, with what sandboxed runs changed (`changes`, read
        /// then) and the warning that a mod can ask for this, and No the default there: lowering
        /// takes No then Yes, two buttons apart, so one click or key the game times can't do it.
        /// Anything else, a failed box among it, keeps the level; a test run (quiet) keeps it.
        public static bool Keep(SandboxLevel level, SandboxLevel previous, bool quiet, Func<string> changes)
        {
            if (quiet) return true;
            System.Threading.Thread.Sleep(3000);
            string[] names = [StartText.SandboxLevelName(level), StartText.SandboxLevelName(previous)], english = [SandboxLevels.Name(level), SandboxLevels.Name(previous)];
            if (MessageBoxW(IntPtr.Zero, StartText.TextWithEnglish(StartText.SandboxKeep, names, english), "Moono", YesNo | Question | Topmost) != No) return true;
            var confirm = StartText.TextWithEnglish(StartText.SandboxKeepConfirm, names, english) + "\n\n" + StartText.TextWithEnglish(StartText.SandboxModCanAsk, []) + changes();
            return MessageBoxW(IntPtr.Zero, confirm, "Moono", YesNo | Warning | Topmost | SecondDefault) != Yes;
        }

        /// A trial that ended before the answer, at the next start: start without the sandbox (or at
        /// the earlier level)? With the warning that a mod can cause it and what sandboxed runs
        /// changed (`changes`). Only Yes goes back; No, a closed or failed box and a test run
        /// (quiet) keep the level.
        public static bool GoBackAfterUnfinished(SandboxLevel level, SandboxLevel previous, bool quiet, Func<string> changes) =>
            !quiet && MessageBoxW(IntPtr.Zero, (previous == SandboxLevel.Off
                    ? StartText.TextWithEnglish(StartText.SandboxUnfinishedOff, [StartText.SandboxLevelName(level)], [SandboxLevels.Name(level)])
                    : StartText.TextWithEnglish(StartText.SandboxUnfinished, [StartText.SandboxLevelName(level), StartText.SandboxLevelName(previous)], [SandboxLevels.Name(level), SandboxLevels.Name(previous)]))
                    + "\n\n" + StartText.TextWithEnglish(StartText.SandboxModCanAsk, []) + changes(),
                "Moono", YesNo | Question | Topmost) == Yes;
    }
}
