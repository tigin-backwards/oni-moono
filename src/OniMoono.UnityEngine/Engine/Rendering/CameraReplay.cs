using System;

namespace OniMoono.Engine.Rendering
{
    /// The game's camera, shown one frame late: the poses of its frames played back at the times
    /// the game took them, for a display that moves the last picture between two frames (Metal).
    /// The view only ever lies where a frame was drawn, so the last frames' pictures cover it,
    /// and it does not overshoot when a key is let go. Its clock runs at the game's rate and
    /// steers slowly to the delay it needs, so a frame that comes early or late does not show.
    internal sealed class CameraReplay
    {
        // A frame may take this much longer than usual before the view has to wait for it.
        const double Slack = 1.15;
        const int Kept = 8;
        readonly (double Time, AsyncCamera.Pose Pose)[] frames = new (double, AsyncCamera.Pose)[Kept];
        readonly double[] steps = new double[5];
        int count, stepCount, version = -1, number = -1;
        /// The clock at `anchor`, and how fast it runs from there.
        double anchor, shown, rate = 1;

        public AsyncCamera.Pose Newest => frames[0].Pose;

        /// A frame of the game, on its way to the screen at `now` and visible `delay` seconds
        /// later. True when the view cuts to it: another world, a jump, a long stop.
        public bool Add(int generation, int frame, AsyncCamera.Pose pose, double time, double now, double delay)
        {
            if (generation == version && frame == number) return false;
            double step = time - frames[0].Time;
            var last = frames[0].Pose;
            bool cut = count == 0 || generation != version || !(step > 0) || step > .5 ||
                Math.Abs(pose.X - last.X) > pose.Size || Math.Abs(pose.Y - last.Y) > pose.Size ||
                pose.Size > 1.5f * last.Size || last.Size > 1.5f * pose.Size;
            (version, number) = (generation, frame);
            double at = cut ? time : Clock(now);
            if (cut) count = stepCount = 0;
            else steps[stepCount++ % steps.Length] = step;
            Array.Copy(frames, 0, frames, 1, Kept - 1);
            frames[0] = (time, pose);
            count = Math.Min(count + 1, Kept);
            (anchor, shown, rate) = (now, at, 1);
            if (cut) return true;
            Usual = Median();
            double wanted = delay + Slack * Usual;
            rate = Math.Clamp(1 + .25 * (time - at - wanted) / wanted, .5, 2);
            return false;
        }

        /// The last frames' usual time.
        public double Usual { get; private set; }

        double Median()
        {
            int n = Math.Min(stepCount, steps.Length);
            Span<double> sorted = stackalloc double[n];
            steps.AsSpan(0, n).CopyTo(sorted);
            sorted.Sort();
            return sorted[n / 2];
        }

        double Clock(double now) => Math.Min(frames[0].Time, shown + Math.Max(0, now - anchor) * rate);

        /// When the view reaches the newest frame's.
        public double End => anchor + Math.Max(0, frames[0].Time - shown) / rate;

        /// The view differs from the newest frame's at `now`, or will.
        public bool Moving(double now)
        {
            double clock = Clock(now);
            for (int i = 1; i < count && frames[i - 1].Time > clock; i++)
                if (frames[i].Pose != frames[0].Pose) return true;
            return false;
        }

        public AsyncCamera.Pose At(double now)
        {
            double clock = Clock(now);
            int i = 1;
            while (i < count && frames[i].Time > clock) i++;
            if (i >= count) return frames[Math.Max(0, count - 1)].Pose;
            var (from, a) = frames[i];
            var (to, b) = frames[i - 1];
            float t = (float)Math.Clamp((clock - from) / (to - from), 0, 1);
            return new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Size + (b.Size - a.Size) * t);
        }
    }
}
