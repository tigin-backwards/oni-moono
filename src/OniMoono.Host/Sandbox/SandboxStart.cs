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

    /// Where a tighter level's trial stands (SandboxProbation): none; chosen, not started yet;
    /// started and not confirmed; started and the player asked to go back.
    internal enum ProbationState { None, Pending, Started, RevertAsked }

    /// A tighter level on trial (docs/SANDBOX.md, "Probation"). Turning the sandbox on or
    /// choosing a stricter level keeps the level it came from in the policy. The first start at
    /// the new level is its trial: once the game reaches its main menu the launcher asks whether
    /// to keep it. A start that crashed, hung or was quit before the answer goes back to the
    /// earlier level at the next start, and the player is told. Once kept, nothing goes back by
    /// itself. A looser level is the player's yes already (SandboxStart's question): no trial.
    /// The state lives in the policy file, which only the launcher and the player write. Plain
    /// .NET, shared by every platform's launcher.
    internal static class SandboxProbation
    {
        public static readonly string[] StateNames = ["none", "pending", "started", "revert"];

        /// A tighter level chosen (`from` the level the policy had): the trial begins. A trial
        /// already under way keeps the level it came from.
        public static void Begin(SandboxPolicy policy, SandboxLevel from)
        {
            if (policy.Probation == ProbationState.None) policy.Previous = from;
            policy.Probation = ProbationState.Pending;
        }

        /// A looser level confirmed, or the sandbox turned off: no trial.
        public static void End(SandboxPolicy policy) => policy.Probation = ProbationState.None;

        /// At a start that takes its level from the policy: a trial started earlier and never
        /// kept goes back to the level it came from. Returns that level and whether the player
        /// asked for it (no notice then), or null. Changes `policy`; the caller writes it.
        public static (SandboxLevel To, bool Asked)? RevertAtStart(SandboxPolicy policy)
        {
            if (policy.Probation is not (ProbationState.Started or ProbationState.RevertAsked)) return null;
            bool asked = policy.Probation == ProbationState.RevertAsked;
            policy.Level = policy.Previous;
            policy.Probation = ProbationState.None;
            return (policy.Previous, asked);
        }

        /// A start at the policy's level: true when it is the trial's (the state moves to
        /// started; the caller writes the policy before the game starts).
        public static bool Starting(SandboxPolicy policy, SandboxLevel level)
        {
            if (policy.Probation != ProbationState.Pending || level != policy.Level || level == SandboxLevel.Off) return false;
            policy.Probation = ProbationState.Started;
            return true;
        }

        /// The player's answer once the game reached its menu: keep (the trial ends) or go back at
        /// the next start. Only a trial under way changes; false otherwise.
        public static bool Answer(SandboxPolicy policy, bool keep)
        {
            if (policy.Probation != ProbationState.Started) return false;
            policy.Probation = keep ? ProbationState.None : ProbationState.RevertAsked;
            return true;
        }
    }
}
