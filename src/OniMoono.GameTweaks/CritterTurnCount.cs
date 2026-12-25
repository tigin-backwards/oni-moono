using System;

namespace OniMoono.GameTweaks
{
    /// The `more-critter-turns` tweak's count (MoreCritterTurns): how many critters get a turn
    /// this frame. The game's own count, or more when a round of turns would take longer than
    /// RoundSeconds of game time: as many as that takes, while the turns beyond the game's count
    /// stay within Share of the frame's time by what turns have cost lately. Plain .NET: the unit tests
    /// compile it in.
    public sealed class CritterTurnCount
    {
        /// The game seconds within which every critter should have its turn, as brain-rate's
        /// floor (BrainRateAllowance): under the 18 a Puft's meal lasts it, so one that eats a
        /// meal a turn stays fed (#85).
        public const double RoundSeconds = BrainRateAllowance.MaxTurnSeconds;
        /// The most of a frame's time for the added turns: a colony that runs at 6 fps spares more
        /// of a frame than one at 60, and its turns cost more.
        public const double DefaultShare = 0.1;
        readonly double share;

        public CritterTurnCount(double share = DefaultShare) => this.share = share;
        /// The most game time a frame advances (Game.SimEveryTick's clamp).
        const double FrameSeconds = BrainRateAllowance.GameFrameSeconds;
        /// The weight of a frame in the cost of a turn: an average over some 20 frames.
        const double Weight = 0.05;

        /// The mean cost of a turn, 0 before the first is timed.
        public double TurnMs { get; private set; }

        /// The mean time of a frame.
        public double FrameMs { get; private set; }

        /// The turns for a frame of `gameDt` game seconds for a group of `critters`, where the game
        /// gives `perFrame`.
        public int For(int perFrame, int critters, double gameDt)
        {
            // (Nothing timed yet, or paused: the game's.)
            if (perFrame <= 0 || TurnMs <= 0 || !(gameDt > 0)) return perFrame;
            double wanted = critters * Math.Min(gameDt, FrameSeconds) / RoundSeconds;
            if (wanted <= perFrame) return perFrame;
            return (int)Math.Min(Math.Ceiling(wanted), perFrame + Math.Floor(share * FrameMs / TurnMs));
        }

        /// A frame's `turns` took `ms` of its `frameMs`.
        public void Took(int turns, double ms, double frameMs)
        {
            if (turns <= 0 || !(ms > 0)) return;
            FrameMs = FrameMs <= 0 ? frameMs : FrameMs + (frameMs - FrameMs) * Weight;
            double mean = ms / turns;
            TurnMs = TurnMs <= 0 ? mean : TurnMs + (mean - TurnMs) * Weight;
        }
    }
}
