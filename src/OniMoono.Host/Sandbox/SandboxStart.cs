#nullable enable
using System;
using System.Threading;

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
    /// to keep it, and waits for the answer even when the game has ended (no answer keeps it). A
    /// trial that ended before the answer (a crash, a hang, a quit, the launcher ended) never
    /// goes back by itself: the next start asks whether to start without it, and only the
    /// player's Yes goes back; otherwise that start is a new trial. Once kept, nothing goes back. A looser level is the player's yes already (SandboxStart's
    /// question): no trial. The state lives in the policy file, which only the launcher and the
    /// player write. Plain .NET, shared by every platform's launcher.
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

        /// At a start that takes its level from the policy: a trial the player said No to at the
        /// menu goes back to the level it came from. Returns that level, or null. Changes
        /// `policy`; the caller writes it.
        public static SandboxLevel? RevertAtStart(SandboxPolicy policy)
        {
            if (policy.Probation != ProbationState.RevertAsked) return null;
            policy.Level = policy.Previous;
            policy.Probation = ProbationState.None;
            return policy.Previous;
        }

        /// A trial started earlier that ended before the player's answer: the start asks
        /// (AnswerUnfinished) and never goes back by itself.
        public static bool Unfinished(SandboxPolicy policy) => policy.Probation == ProbationState.Started;

        /// The answer to the question after an unfinished trial: going back (Yes) ends the trial at
        /// the level it came from; anything else (No, the question closed) keeps the level, and
        /// this start is a new trial. Changes `policy`; the caller writes it.
        public static void AnswerUnfinished(SandboxPolicy policy, bool goBack)
        {
            if (policy.Probation != ProbationState.Started) return;
            if (goBack)
            {
                policy.Level = policy.Previous;
                policy.Probation = ProbationState.None;
            }
            else policy.Probation = ProbationState.Pending;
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

    /// The question that keeps a level on trial, asked on a thread of its own once the game reaches
    /// its menu (the game goes on meanwhile). The launcher waits for it before it ends, so the
    /// question doesn't go when the game does. `ask` gives the answer: true to keep, false to go
    /// back; one that fails keeps. Plain .NET.
    internal sealed class TrialQuestion(Func<bool> ask, Action<bool> answered)
    {
        Thread? thread;

        /// Asked (once).
        public bool Asking => thread != null && thread.IsAlive;

        public void Start()
        {
            if (thread != null) return;
            thread = new Thread(() =>
            {
                bool keep;
                try { keep = ask(); }
                catch (Exception e) when (e is not OutOfMemoryException) { keep = true; }
                answered(keep);
            })
            { Name = "Sandbox trial question" };
            thread.Start();
        }

        /// Until the player answered (at once when the question wasn't asked).
        public void Wait() => thread?.Join();
    }
}
