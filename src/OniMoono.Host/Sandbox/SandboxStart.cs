#nullable enable
using System;

namespace OniMoono.Host.Sandbox
{
    /// The sandbox's level for this start (docs/SANDBOX.md, "Choosing the level"). The policy
    /// file decides, which only the Moono launcher (outside the game) and the player write; the
    /// command line's `--sandbox LEVEL` overrides it for one start. The game's settings file has
    /// no say: a "sandbox" entry in it (from Moono Tweaks before the launcher chose the level, or
    /// a mod's) is ignored and taken out.
    internal static class SandboxStart
    {
        /// `Level`: what this start runs at. `TakesRequest`: the settings file has a "sandbox"
        /// entry, which this start takes out unread.
        /// `Refused`: the policy file can't be read, so nothing says whether the player wants
        /// the sandbox: the game doesn't start.
        public sealed record Decision(SandboxLevel Level, bool TakesRequest, string Why, bool Refused = false)
        {
            public bool Sandboxed => Level != SandboxLevel.Off;
        }

        /// `supported`: this system has the sandbox. `policyProblem`: why the policy file can't be
        /// read, or null.
        public static Decision Decide(bool supported, string? commandLine, SandboxLevel policy, string? requested, string? notForThisRun, string? policyProblem = null)
        {
            if (!supported) return new(SandboxLevel.Off, false, "not Windows or macOS");
            if (notForThisRun != null) return new(SandboxLevel.Off, false, notForThisRun);
            if (SandboxLevels.Parse(commandLine) is { } given) return new(given, false, "--sandbox " + commandLine);
            if (policyProblem != null) return new(SandboxLevel.Off, false, "the policy file can't be read", Refused: true);
            return new(policy, requested != null, policy == SandboxLevel.Off ? "off" : SandboxLevels.Name(policy) + " in the policy file");
        }
    }
}
