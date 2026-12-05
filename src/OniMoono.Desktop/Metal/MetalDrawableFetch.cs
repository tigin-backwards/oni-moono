using System;
using System.Diagnostics;
using System.Threading;

namespace OniMoono.Desktop.Metal
{
    /// The layer's next drawable, asked for on a thread of its own so that the device thread waits
    /// for it at most `wait` (macos-metal.md §19.8). On a real Mac (an M2, macOS 27) the frame
    /// that covers the window waited out `nextDrawable`'s one-second timeout: the window was still
    /// visible by its occlusionState when the frame was handed over, and the display had already
    /// stopped taking its pictures. Here the device thread asks, waits up to `wait`, and when no
    /// drawable has come by then the frame is committed without a picture, as a covered one is;
    /// the request stays open, and the drawable it brings is the next frame's, with no wait.
    /// Nothing is fetched ahead of a request: a drawable held early would be a frame of latency.
    ///
    /// `acquire` runs on the fetch thread and returns the drawable retained (+1), or 0 when the
    /// layer gave none; `release` lets go of one nobody took. Device thread for Take.
    internal sealed class MetalDrawableFetch : IDisposable
    {
        readonly Func<nint> acquire;
        readonly Action<nint> release;
        readonly object gate = new();
        readonly Thread thread;
        bool requested, ready, stopping;
        nint result;

        /// Fetches finished, and the longest one in ms (`nextDrawable` itself).
        public long Fetches;
        public double LongestFetchMs;

        public MetalDrawableFetch(Func<nint> acquire, Action<nint> release, string name)
        {
            this.acquire = acquire;
            this.release = release;
            thread = new Thread(Run) { IsBackground = true, Name = name };
            thread.Start();
        }

        /// The drawable asked for (asking when nothing is asked yet), waiting at most `wait`:
        /// Done with the drawable (+1, the caller's to release) or 0 when the layer gave none;
        /// not Done while the layer has not answered yet.
        public (bool Done, nint Drawable) Take(TimeSpan wait)
        {
            lock (gate)
            {
                if (!requested && !ready)
                {
                    requested = true;
                    Monitor.PulseAll(gate);
                }
                long deadline = Stopwatch.GetTimestamp() + (long)(wait.TotalSeconds * Stopwatch.Frequency);
                while (!ready)
                {
                    long left = deadline - Stopwatch.GetTimestamp();
                    if (left <= 0) return (false, 0);
                    Monitor.Wait(gate, TimeSpan.FromSeconds(left / (double)Stopwatch.Frequency));
                }
                ready = false;
                var d = result;
                result = 0;
                return (true, d);
            }
        }

        void Run()
        {
            while (true)
            {
                lock (gate)
                {
                    while (!requested && !stopping) Monitor.Wait(gate);
                    if (stopping) return;
                }
                long t = Stopwatch.GetTimestamp();
                var paused = GC.GetTotalPauseDuration();
                var d = acquire();
                // A garbage collection's pause meanwhile left out: the return from nextDrawable
                // waits it out, which is not the layer's time.
                double ms = (Stopwatch.GetTimestamp() - t) * 1000.0 / Stopwatch.Frequency - (GC.GetTotalPauseDuration() - paused).TotalMilliseconds;
                lock (gate)
                {
                    Fetches++;
                    if (ms > LongestFetchMs) LongestFetchMs = ms;
                    requested = false;
                    if (stopping)
                    {
                        if (d != 0) release(d);
                        return;
                    }
                    result = d;
                    ready = true;
                    Monitor.PulseAll(gate);
                }
            }
        }

        /// Stops the thread (waiting out a fetch in progress, at most `nextDrawable`'s second) and
        /// lets go of a drawable nobody took.
        public void Dispose()
        {
            lock (gate)
            {
                stopping = true;
                Monitor.PulseAll(gate);
            }
            thread.Join(TimeSpan.FromMilliseconds(1200));
            lock (gate)
            {
                if (ready && result != 0) release(result);
                result = 0;
                ready = false;
            }
        }
    }
}
