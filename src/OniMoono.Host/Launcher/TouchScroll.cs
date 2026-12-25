#nullable enable
using System;

namespace OniMoono.Host.Launcher
{
    /// A finger on a scrolled view (Ui.Fingers): moved more up or down than across, the view goes
    /// with it and the press is none; lifted while moving, the view runs on and slows down. Held
    /// still for a moment, it asks for the right click's menu. Times are in seconds.
    internal sealed class TouchScroll
    {
        /// How far a finger may wander and still press what it is on.
        const float Slop = 8;
        const double Hold = 0.55;
        /// What the speed falls by: to a third in this time.
        const double Slowing = 0.33;
        const float Slowest = 24, Fastest = 6000;

        /// The view under the finger (or running on), if it scrolls.
        public string? View { get; private set; }
        public bool Running { get; private set; }

        enum Finger { Up, Down, Scrolling, Other }
        Finger finger;
        float startX, startY, lastY, pending, speed;
        double pressed, moved, stepped;

        /// A finger down over `view` (null: nothing that scrolls). True when it stopped a view
        /// that was running on: that is all it does.
        public bool Press(string? view, float x, float y, double now)
        {
            bool stopped = Running && view != null && view == View;
            Stop();
            (View, finger, startX, startY, lastY, pending, speed, pressed, moved) = (view, Finger.Down, x, y, y, 0, 0, now, now);
            return stopped;
        }

        /// The finger's place now; true while it scrolls.
        public bool Move(float x, float y, double now)
        {
            if (finger == Finger.Down && Math.Max(Math.Abs(x - startX), Math.Abs(y - startY)) > Slop)
                finger = View != null && Math.Abs(y - startY) > Math.Abs(x - startX) ? Finger.Scrolling : Finger.Other;
            if (finger != Finger.Scrolling) return false;
            float by = lastY - y;
            double took = now - moved;
            if (by != 0 && took > 0)
            {
                // The speed over the last few moves (a finger's reports are uneven).
                speed += ((float)(by / took) - speed) * (float)(1 - Math.Exp(-took / 0.04));
                (lastY, moved) = (y, now);
                pending += by;
            }
            return true;
        }

        /// Held where it went down for long enough: true once.
        public bool HeldStill(double now)
        {
            if (finger != Finger.Down || now - pressed < Hold) return false;
            finger = Finger.Other;
            return true;
        }

        public void Lift(double now, bool run)
        {
            // (Held still at the end: it stays there.)
            Running = run && finger == Finger.Scrolling && now - moved < 0.1 && Math.Abs(speed) > Slowest;
            speed = Math.Clamp(speed, -Fastest, Fastest);
            (finger, stepped) = (Finger.Up, now);
        }

        public void Stop() => (Running, pending) = (false, 0);

        /// How far the view goes this frame.
        public float Step(double now)
        {
            float by = pending;
            pending = 0;
            if (!Running) return by;
            double took = Math.Clamp(now - stepped, 0, 0.1);
            stepped = now;
            by += (float)(speed * Slowing * (1 - Math.Exp(-took / Slowing)));
            speed *= (float)Math.Exp(-took / Slowing);
            if (Math.Abs(speed) < Slowest) Running = false;
            return by;
        }
    }
}
