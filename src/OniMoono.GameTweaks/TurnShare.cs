using System;

namespace OniMoono.GameTweaks
{
    /// The share of a brain group's turns CritterNeedsFirst may ask for, over all its needs
    /// together: a credit that grows by one for every TurnsPerAsk of the group's turns and never
    /// holds more than a frame's (one at least), so asks take at most one in TurnsPerAsk (one of the game's 5 a
    /// frame), however many critters wait; the rest are the round robin's and the game's own calls
    /// (a grooming station's, a critter's whose errand ended). The needs take the asks in rotation, so one with
    /// thousands waiting leaves the others theirs. Plain .NET: the unit tests compile it in.
    public sealed class TurnShare
    {
        public const float TurnsPerAsk = 5f;

        float credit;
        int first;

        /// One frame: `turns` is the group's turns this frame. Each of `needs` asks for the turn
        /// of one critter that waits, or returns false when none does. Returns the asks made.
        public int Serve(int turns, Func<bool>[] needs)
        {
            float earned = turns / TurnsPerAsk;
            credit = Math.Min(credit + earned, Math.Max(1f, earned));
            int asks = 0;
            for (int none = 0; credit >= 1f && none < needs.Length;)
            {
                int need = first;
                first = (first + 1) % needs.Length;
                if (!needs[need]()) { none++; continue; }
                none = 0;
                credit -= 1f;
                asks++;
            }
            return asks;
        }

        public void Clear()
        {
            credit = 0f;
            first = 0;
        }
    }
}
