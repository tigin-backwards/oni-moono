#nullable enable
using System;

namespace OniMoono.Host.Sandbox
{
    /// Whether this start runs the game in the sandbox (docs/SANDBOX.md, "Turning it on and
    /// off"). The policy file decides; the command line's `--sandbox on|off` overrides it for one
    /// start. The Moono Tweaks screen runs in the game, which a mod can write to, so its choice
    /// (settings.json's "sandbox") is a request: on is taken at once, off only once the player
    /// says yes to the launcher's question, outside the sandbox.
    internal static class SandboxStart
    {
        public enum Change { None, TurnOn, AskToTurnOff }

        public sealed record Decision(bool Sandboxed, Change PolicyChange, string Why);

        public static Decision Decide(bool windows, string? commandLine, bool policyEnabled, bool? requested, string? notForThisRun)
        {
            if (!windows) return new(false, Change.None, "not Windows");
            if (notForThisRun != null) return new(false, Change.None, notForThisRun);
            if (commandLine == "on") return new(true, Change.None, "--sandbox on");
            if (commandLine == "off") return new(false, Change.None, "--sandbox off");
            if (requested == true && !policyEnabled) return new(true, Change.TurnOn, "turned on in Moono Tweaks");
            if (requested == false && policyEnabled) return new(true, Change.AskToTurnOff, "turned off in Moono Tweaks, to be confirmed");
            return new(policyEnabled, Change.None, policyEnabled ? "on in the policy file" : "off");
        }
    }
}
