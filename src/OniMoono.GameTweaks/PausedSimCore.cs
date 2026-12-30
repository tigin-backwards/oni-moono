namespace OniMoono.GameTweaks
{
    /// Which of a paused game's frames call the sim (PausedSim), without the game types: the first
    /// `Settle` after a frame with time, a message to the sim or input, then one every `Refresh`
    /// seconds of real time. What a message does comes back with the second call after it, and
    /// what the game then does about it (debris from a dug tile) sends messages itself, which
    /// start the count again.
    internal struct PausedSimCore
    {
        public const int Settle = 3;
        public const float Refresh = 0.2f;

        int calls, sent;
        float last;
        bool skipped;

        /// A frame with game time (or another colony): the next paused frames call the sim again.
        /// Returns whether paused frames were left out since the last call; the sim is then
        /// called first, as the original's last paused frame did.
        public bool Resume()
        {
            bool owed = skipped;
            calls = 0;
            skipped = false;
            return owed;
        }

        /// Whether this paused frame calls the sim. `sent`: the messages sent so far; `now`: real
        /// time in seconds.
        public bool Call(int sent, bool input, float now)
        {
            if (sent != this.sent || input) calls = 0;
            this.sent = sent;
            if (calls < Settle) calls++;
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
