namespace OniMoono.GameTweaks
{
    /// What a frame of AsyncCameraView.AccountForHeldPan lands on.
    public enum AsyncCameraLanding
    {
        /// ONI's own frame.
        None,
        /// The display's motion (ShownMotion).
        Motion,
        /// A released pan the display still shows (ShownRelease).
        Release,
    }

    public static class AsyncCameraLandings
    {
        /// The display's motion while the keys' times say what was held, or the same keys go on
        /// panning or zooming; with no key either side, a released pan the display still shows.
        /// The display drove that release to the end of the step under way and eased the pan out
        /// from there, while ONI drained its pan by its own frames (a long frame in one step; the
        /// frame that took the release landed with no pan left) and stopped short: the view
        /// glided back 170 to 310 px at 12 to 14 fps. Without a timestamp the game is the first
        /// to know about a changed key; a key pressed that ONI has yet to flag is no release (the
        /// next frame counts its held time). `continuing`: the last frame was a pan frame of the
        /// same world.
        public static AsyncCameraLanding For(bool continuing, bool timed, int keys, int previousKeys, bool panRemaining, bool zooming) =>
            !continuing ? AsyncCameraLanding.None
            : timed || keys == previousKeys && (panRemaining || zooming) ? AsyncCameraLanding.Motion
            : keys == 0 && previousKeys == 0 ? AsyncCameraLanding.Release
            : AsyncCameraLanding.None;
    }
}
