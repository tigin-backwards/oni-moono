#nullable enable
using System;

namespace OniMoono.Host.Sandbox
{
    /// The sandbox's engine on each system, by its technical name, as the Moono Tweaks row
    /// names it ("Run in a sandbox ({0})"): it tells the row apart from the game's own Sandbox
    /// mode. Plain .NET (the catalog's tests compile it in).
    internal static class SandboxEngine
    {
        /// The systems whose Moono Tweaks screen offers the sandbox (TweakInfo.OnlyOn). Linux's is
        /// in testing: reachable through the policy file and `--sandbox`, not shown yet.
        public static readonly string[] Systems = ["windows", "macos"];

        /// Each system's engine, for the docs: (system, name).
        public static readonly (string System, string Name)[] All = [("Windows", "AppContainer"), ("macOS", "Seatbelt"), ("Linux", "Landlock")];

        /// This system's engine.
        public static string Name => OperatingSystem.IsMacOS() ? "Seatbelt" : OperatingSystem.IsLinux() ? "Landlock" : "AppContainer";
    }
}
