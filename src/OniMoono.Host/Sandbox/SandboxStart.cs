#nullable enable
using System;

namespace OniMoono.Host.Sandbox
{
    /// The sandbox's level for this start (docs/SANDBOX.md, "Choosing the level"). The policy
    /// file decides; the command line's `--sandbox LEVEL` overrides it for one start. The Moono
    /// Tweaks screen runs in the game, which a mod can write to, so its choice (settings.json's
    /// "sandbox") is a request: a tighter level is taken at once, a looser one only once the
    /// player says yes to the launcher's question, outside the sandbox.
    internal static class SandboxStart
    {
        public enum Change { None, Tighten, AskToLoosen }

        /// `Level`: what this start runs at (before the question's answer, for AskToLoosen).
        /// `Requested`: the level asked for, for Tighten and AskToLoosen. `TakesRequest`: the
        /// settings file's request is answered by this start (and cleared from the file).
        public sealed record Decision(SandboxLevel Level, Change PolicyChange, SandboxLevel Requested, bool TakesRequest, string Why)
        {
            public bool Sandboxed => Level != SandboxLevel.Off;
        }

        /// `supported`: this system has the sandbox (Windows, macOS).
        public static Decision Decide(bool supported, string? commandLine, SandboxLevel policy, string? requested, string? notForThisRun)
        {
            if (!supported) return new(SandboxLevel.Off, Change.None, SandboxLevel.Off, false, "not Windows or macOS");
            if (notForThisRun != null) return new(SandboxLevel.Off, Change.None, SandboxLevel.Off, false, notForThisRun);
            if (SandboxLevels.Parse(commandLine) is { } given) return new(given, Change.None, given, false, "--sandbox " + commandLine);
            var policyWhy = policy == SandboxLevel.Off ? "off" : SandboxLevels.Name(policy) + " in the policy file";
            if (SandboxLevels.Parse(requested) is not { } asked) return new(policy, Change.None, policy, requested != null, policyWhy);
            if (asked == policy) return new(policy, Change.None, policy, true, policyWhy);
            if (SandboxLevels.Looser(asked, policy))
                return new(policy, Change.AskToLoosen, asked, true, $"{SandboxLevels.Name(asked)} asked for in Moono Tweaks, to be confirmed");
            return new(asked, Change.Tighten, asked, true, $"{SandboxLevels.Name(asked)}, chosen in Moono Tweaks");
        }
    }
}
