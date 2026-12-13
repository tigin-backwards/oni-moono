namespace OniMoono.GameTweaks
{
    /// Whether the display thread follows the pointer for a game frame (AsyncCameraView.Read):
    /// ONI's camera pans with a pan button. A press that a screen took never pans it, so even
    /// a drag restarted in the release's poll (restartedDrag) is followed only while it does;
    /// else the view would follow the pointer and snap back on the release.
    public static class AsyncCameraDrag
    {
        public static bool Follows(bool cameraPanning, bool restarted, bool canDrag) => cameraPanning && (restarted || canDrag);
    }
}
