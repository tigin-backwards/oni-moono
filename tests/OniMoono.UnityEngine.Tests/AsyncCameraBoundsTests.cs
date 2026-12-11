using System;
using OniMoono.Engine.Rendering;
using OniMoono.GameTweaks;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// The limits the async camera's display keeps to (AsyncCameraBounds): the game's clamp
    /// from the world's bounds, and a clamp another mod changed, measured by probing it.
    public class AsyncCameraBoundsTests
    {
        const float Size = 12, Aspect = 16f / 9;

        /// U60's CameraController.ConstrainToWorld for an orthographic camera: the inner 34% of
        /// the view on each side within the world, ten percent above its top, nothing when the
        /// view is wider or taller than the world.
        static Vector2 GameClamp(Vector2 at, Vector2 min, Vector2 max, float size, float aspect)
        {
            float my = .34f * size, mx = my * aspect;
            if (2 * mx > max.x - min.x || 2 * my > max.y - min.y) return at;
            at.x = Math.Max(min.x, at.x - mx) + mx;
            at.y = Math.Max(min.y, at.y - my) + my;
            at.x = Math.Min(max.x, at.x + mx) - mx;
            at.y = Math.Min(max.y * 1.1f, at.y + my) - my;
            return at;
        }

        /// Where the display's trajectory keeps a camera at `at` under `limits`.
        static Vector2 Shown(Vector2 at, Vector4 limits)
        {
            var pose = new AsyncCamera.Pose(at.x, at.y, Size);
            var path = new CameraTrajectory(0, 0, pose, pose, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                new AsyncCamera.Area(limits.x, limits.y, limits.z, limits.w), Aspect);
            var shown = path.At(0);
            return new(shown.X, shown.Y);
        }

        static readonly Vector2[] Places = { new(-500, -500), new(0, 0), new(40, 60), new(120, 150), new(255, 384), new(900, 900), new(-30, 900) };

        static void Near(Vector2 expected, Vector2 actual)
        {
            Assert.InRange(actual.x, expected.x - .01f, expected.x + .01f);
            Assert.InRange(actual.y, expected.y - .01f, expected.y + .01f);
        }

        [Fact]
        public void TheGamesClampIsTheWorldsBounds()
        {
            Vector2 min = new(32, 64), max = new(288, 448);
            var limits = AsyncCameraBounds.World(min, max);
            foreach (var at in Places) Near(GameClamp(at, min, max, Size, Aspect), Shown(at, limits));
            // The probe of the game's clamp measures the same bounds.
            var probed = AsyncCameraBounds.Probe(p => GameClamp(p, min, max, Size, Aspect), new(100, 100), Size, Aspect);
            foreach (var at in Places) Near(GameClamp(at, min, max, Size, Aspect), Shown(at, probed));
        }

        [Fact]
        public void AChangedClampIsMeasured()
        {
            // A stand-in mod's clamp: its own box, after the game's, with a wider margin.
            Vector2 min = new(32, 64), max = new(288, 448);
            Vector2 Modded(Vector2 p)
            {
                p = GameClamp(p, min, max, Size, Aspect);
                return new(Math.Clamp(p.x, 70, 200), Math.Clamp(p.y, 90, 300));
            }
            var limits = AsyncCameraBounds.Probe(Modded, new(150, 150), Size, Aspect);
            foreach (var at in Places) Near(Modded(at), Shown(at, limits));
        }

        [Fact]
        public void AClampAModSkipsHasNoLimits()
        {
            var limits = AsyncCameraBounds.Probe(p => p, new(150, 150), Size, Aspect);
            Assert.Equal(default, limits);
            foreach (var at in Places) Near(at, Shown(at, limits));
        }
    }
}
