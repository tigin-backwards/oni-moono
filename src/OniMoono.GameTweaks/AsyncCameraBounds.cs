using System;
using OniMoono.Tweaks;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    /// The limits the async camera's display keeps the camera in, as the trajectory takes them
    /// (left, bottom, width, height of the world in meters; CameraTrajectory.At applies
    /// ConstrainToWorld's margins: 34% of the view's half size, ten percent over the top).
    /// AsyncCameraView.Read sends one of these each game frame.
    [MirrorsGame("System.Void CameraController::ConstrainToWorld()")]
    public static class AsyncCameraBounds
    {
        public const float Margin = .34f, Top = 1.1f;
        /// How far past each edge a probe puts the camera (meters).
        public const float Far = 100_000f;

        /// The game's own clamp: the active world's bounds that frame.
        public static Vector4 World(Vector2 minimum, Vector2 maximum) =>
            new(minimum.x, minimum.y, maximum.x - minimum.x, maximum.y - minimum.y);

        /// A clamp another mod changed, measured: `clamp` puts the camera at a position and
        /// returns where the patched ConstrainToWorld leaves it. One probe past the bottom left
        /// and one past the top right give the camera's range at this size, turned into the
        /// bounds that range has under the game's margins. A clamp that leaves both probes
        /// where they were has no limits (default).
        public static Vector4 Probe(Func<Vector2, Vector2> clamp, Vector2 at, float size, float aspect)
        {
            Vector2 lowAt = at - new Vector2(Far, Far), highAt = at + new Vector2(Far, Far);
            Vector2 low = clamp(lowAt), high = clamp(highAt);
            if (low == lowAt && high == highAt) return default;
            float my = Margin * size, mx = my * aspect;
            float left = low.x - mx, bottom = low.y - my;
            return new(left, bottom, high.x + mx - left, (high.y + my) / Top - bottom);
        }
    }
}
