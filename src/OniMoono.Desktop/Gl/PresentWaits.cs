using System;
using System.Diagnostics;
using System.Threading;

namespace OniMoono.Desktop.Gl
{
    /// The log's account of long waits for the display (#238): with vsync a picture waits for the
    /// one before it to retire, at most about a refresh when all is well. When Samples pictures
    /// waited more than twice that on average, the next Samples are looked at one by one, and a
    /// line gives how their waits were spread and, from DXGI's frame statistics, how many
    /// refreshes apart they reached the screen. A line too for each change in how Windows shows
    /// them (composed with the desktop, or not), asked once in Samples pictures.
    /// The device's time for a frame goes with it, as a slow graphics card makes the same waits:
    /// they are the display's when the card was done long before. One a swap chain, on the thread
    /// that presents.
    internal sealed unsafe class PresentWaits(string device, Action<string> log)
    {
        public const int Samples = 60;
        const int MostReports = 12, MostModes = 20;

        void* media;
        bool asked;

        // The current pictures: their count, waits (Stopwatch ticks) and, by upper bound in
        // refreshes (1, 2, 4, 8, more), how many waited that long.
        int count;
        long waited, longest, budget;
        readonly int[] spread = new int[5];
        bool looking;

        // What the statistics gave while looking: the last picture shown and its refresh.
        uint lastPresent, lastRefresh;
        long shown, refreshes, mostApart;

        /// The graphics card's time for the last frame measured, in ms (-1: not measured: Direct3D
        /// 11, OpenGL, the sandbox's launcher). The device's thread sets it (VkFrames).
        public static double LastGpuMilliseconds { get => Volatile.Read(ref lastGpu); set => Volatile.Write(ref lastGpu, value); }
        static double lastGpu = -1;
        double gpu;
        int gpuFrames;

        int reports, modes;
        long mode = -1;

        /// A vsynced picture was presented to `swapChain` and waited `wait` ticks; `period` is the
        /// refresh in ticks (0: not known) and `interval` the refreshes it asked for.
        public void Presented(void* swapChain, long wait, long period, int interval)
        {
            if (period <= 0 || interval <= 0) return;
            if (looking || count == 0) ReadStatistics(swapChain);
            Add(wait, period * interval, LastGpuMilliseconds);
        }

        internal void Add(long wait, long refresh, double gpuMilliseconds)
        {
            if (gpuMilliseconds >= 0)
            {
                gpu += gpuMilliseconds;
                gpuFrames++;
            }
            count++;
            waited += wait;
            budget += refresh;
            longest = Math.Max(longest, wait);
            spread[wait <= refresh ? 0 : wait <= 2 * refresh ? 1 : wait <= 4 * refresh ? 2 : wait <= 8 * refresh ? 3 : 4]++;
            if (count < Samples) return;
            bool slow = waited > 2 * budget;
            if (looking && slow) Report();
            looking = slow && reports < MostReports;
            count = 0;
            waited = longest = budget = 0;
            (gpu, gpuFrames) = (0, 0);
            Array.Clear(spread);
            lastPresent = lastRefresh = 0;
            shown = refreshes = mostApart = 0;
        }

        void Report()
        {
            reports++;
            double ms = 1000.0 / Stopwatch.Frequency;
            log(FormattableString.Invariant($"{device}: long waits for the display: {count} pictures waited {waited * ms / count:F2} ms on average, {longest * ms:F2} at most, for a refresh of {budget * ms / count:F2} ms; ")
                + $"up to 1 refresh {spread[0]}, 2 {spread[1]}, 4 {spread[2]}, 8 {spread[3]}, more {spread[4]}; "
                + (shown > 0 ? FormattableString.Invariant($"they reached the screen {(double)refreshes / shown:F2} refreshes apart, {mostApart} at most") : "when they reached the screen is not known")
                + $"; {ModeName(mode)}; graphics card {(gpuFrames > 0 ? FormattableString.Invariant($"{gpu / gpuFrames:F2} ms a frame") : "not measured")}{(reports == MostReports ? " (not logged again)" : "")}");
        }

        void ReadStatistics(void* swapChain)
        {
            if (!asked)
            {
                asked = true;
                void* m = null;
                if (!Dxgi.Failed(Dxgi.QueryInterface(swapChain, Dxgi.IIDSwapChainMedia, &m))) media = m;
            }
            if (media == null) return;
            Dxgi.FrameStatisticsMedia s = default;
            if (Dxgi.Failed(Dxgi.GetFrameStatisticsMedia(media, &s))) return; // (disjoint: no figures this time)
            Shown(s.PresentCount, s.PresentRefreshCount, s.CompositionMode);
        }

        /// The statistics' latest picture on the screen, the refresh it came at and how. While
        /// Windows composes it brings them up to date only now and then (seen: the same picture
        /// for 60 presents), and then the report has no refreshes to give.
        internal void Shown(uint present, uint refresh, uint how)
        {
            if (how != mode)
            {
                mode = how;
                if (modes++ < MostModes) log($"{device}: Windows shows the game's pictures {ModeName(how)}");
            }
            if (lastPresent != 0 && present > lastPresent && refresh >= lastRefresh)
            {
                long apart = refresh - lastRefresh, pictures = present - lastPresent;
                shown += pictures;
                refreshes += apart;
                mostApart = Math.Max(mostApart, (apart + pictures - 1) / pictures);
            }
            (lastPresent, lastRefresh) = (present, refresh);
        }

        /// DXGI_FRAME_PRESENTATION_MODE (dxgi1_3.h).
        static string ModeName(long mode) => mode switch
        {
            0 => "composed with the desktop",
            1 => "on an overlay plane of the display",
            2 => "without composition or overlay (presentation mode NONE)",
            3 => "composed, as an overlay failed",
            _ => "in a way it doesn't tell",
        };

        /// Before the swap chain is released.
        public void Release()
        {
            Dxgi.Release(ref media);
            asked = true;
        }
    }
}
