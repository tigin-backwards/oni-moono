namespace OniMoono.GameTweaks
{
    /// Which of a paused game's frames call the sim (PausedSim), without the game types: the first
    /// `FlowWindow` after a frame with time and the first `Settle` after a message to the sim or
    /// input, then one every `Refresh` seconds of real time. The sim totals each cell's flow (the
    /// hover card's rate) over a window of calls, with time or without, so the total goes to 0
    /// within a window of the last frame with time. What a message does comes back with the second call after it, and
    /// what the game then does about it (debris from a dug tile) sends messages itself, which
    /// start the count again.
    internal struct PausedSimCore
    {
        public const int Settle = 3;
        /// The flow's 3 seconds of 0.2 s steps, and two calls for the result to come back.
        public const int FlowWindow = 17;
        public const float Refresh = 0.2f;

        int left, sent;
        float last;
        bool skipped;

        /// A frame with game time (or another colony): the next paused frames call the sim again.
        /// Returns whether paused frames were left out since the last call; the sim is then
        /// called first, as the original's last paused frame did.
        public bool Resume()
        {
            bool owed = skipped;
            left = FlowWindow;
            skipped = false;
            return owed;
        }

        /// Whether this paused frame calls the sim. `sent`: the messages sent so far; `now`: real
        /// time in seconds.
        public bool Call(int sent, bool input, float now)
        {
            if ((sent != this.sent || input) && left < Settle) left = Settle;
            this.sent = sent;
            if (left > 0) left--;
            else if (now - last < Refresh && now >= last)
            {
                skipped = true;
                return false;
            }
            last = now;
            skipped = false;
            return true;
        }
    }
}
