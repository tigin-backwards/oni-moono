namespace OniMoono.GameTweaks
{
    /// The time a frame's held pan keys count over (AsyncCameraView.HeldByTime): from the last
    /// frame's time to this one's, in the sandbox when each frame took its input.
    public struct AsyncCameraHeldClock
    {
        double last;

        /// The frame at `end` (its frame time `dt`): from the last frame's time, or a frame
        /// time back without one.
        public (double Start, double End) Take(double end, float dt)
        {
            double start = last > 0 && last < end ? last : end - dt;
            last = end;
            return (start, end);
        }

        /// A frame landed where the display showed the view at `end` (AsyncCameraView.LandGrab,
        /// after a pan button's down or up): the pans before then are in it. Counted again by
        /// the next frame, a key held through a right click panned the view on by the landed
        /// frame's time too, and a key let go then put the game 25 to 35 world units ahead of
        /// the display at 1 to 2 fps (a 1,000 px glide back).
        public void Landed(double end) => last = end;

        public void Reset() => last = 0;
    }
}
