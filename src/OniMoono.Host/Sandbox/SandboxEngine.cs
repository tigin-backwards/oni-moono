#nullable enable
using System;

namespace OniMoono.Host.Sandbox
{
    /// The sandbox's engine on each system, by its technical name, as the Moono Tweaks row
    /// names it ("Run in a sandbox ({0})"): it tells the row apart from the game's own Sandbox
    /// mode. Plain .NET (the catalog's tests compile it in).
    internal static class SandboxEngine
    {
        /// The systems whose Moono Tweaks screen offers the sandbox (TweakInfo.OnlyOn). macOS's and
        /// Linux's are in testing: reachable through the policy file and `--sandbox LEVEL`, not
        /// shown yet (docs/SANDBOX-MACOS.md, docs/SANDBOX-LINUX.md).
        public static readonly string[] Systems = ["windows"];

        /// Each system's engine, for the docs: (system, name, offered in Moono Tweaks).
        public static readonly (string System, string Name, bool Offered)[] All =
            [("Windows", "AppContainer", true), ("macOS", "Seatbelt", false), ("Linux", "Landlock", false)];

        /// This system's engine.
        public static string Name => OperatingSystem.IsMacOS() ? "Seatbelt" : OperatingSystem.IsLinux() ? "Landlock" : "AppContainer";
    }
}
