#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Launcher
{
    /// ONI_LAUNCHER_TRACE=1 (diagnosis, docs/LAUNCHER.md): one log line per launcher frame, with
    /// what woke it (an event or the wait's timeout) and after how long, the events taken, the
    /// frame's build (everything before the present) and its present in ms, the bytes allocated
    /// on the launcher's thread, and the time from the first input event of the frame (SDL's
    /// timestamp) to the end of its present: the input's way to the screen, less the display's
    /// own scan-out.
    internal sealed unsafe class LauncherTrace
    {
        public static readonly LauncherTrace? On = Environment.GetEnvironmentVariable("ONI_LAUNCHER_TRACE") == "1" ? new() : null;

        /// ONI_LAUNCHER_SLOW=N (tests): each background read a page waits for (the saves, a mod's
        /// settings, the catalog, a kept folder's size) takes N ms longer.
        static readonly int slow = int.TryParse(Environment.GetEnvironmentVariable("ONI_LAUNCHER_SLOW"), out var ms) ? ms : 0;
        /// (The script doesn't wait for the catalog then: its steps see the page before it.)
        public static bool Slowed => slow > 0;
        public static void Slow() { if (slow > 0) System.Threading.Thread.Sleep(slow); }

        /// ONI_LAUNCHER_MOVES=1 (tests): a log line for each widget drawn somewhere else than in
        /// the frame before, on the same page with the same mod, dialog and window size: something
        /// that came late and pushed it.
        static readonly bool moves = Environment.GetEnvironmentVariable("ONI_LAUNCHER_MOVES") == "1";
        static (string? Page, string? Mod, bool Dialog, float W, float H) place;
        static System.Collections.Generic.Dictionary<string, Box> before = new();

        public static void Moves((string? Page, string? Mod, bool Dialog, float W, float H) at, System.Collections.Generic.Dictionary<string, Box> boxes, Action<string> log)
        {
            if (!moves) return;
            if (at == place)
                foreach (var (id, b) in boxes)
                    if (before.TryGetValue(id, out var was) && (Math.Abs(b.X - was.X) > 0.5f || Math.Abs(b.Y - was.Y) > 0.5f))
                        log($"launcher: moved: {id} by {b.X - was.X:0.#},{b.Y - was.Y:0.#} on {at.Page}");
            (place, before) = (at, new(boxes));
        }

        long waitStart, woke, buildStart, built;
        long allocStart;
        int events, frames;
        bool byEvent;
        ulong firstInput;
        delegate* unmanaged<ulong> ticksNs;

        public void BeforeWait() => waitStart = Stopwatch.GetTimestamp();

        public void Woke(bool got)
        {
            woke = Stopwatch.GetTimestamp();
            byEvent = got;
            events = 0;
            firstInput = 0;
        }

        /// Each event taken (its type and SDL's nanosecond timestamp, at offset 8).
        public void Event(Sdl.Event* e)
        {
            events++;
            uint type = e->Type;
            bool input = type is Sdl.EventMouseButtonDown or Sdl.EventMouseButtonUp or Sdl.EventMouseWheel or Sdl.EventMouseMotion or Sdl.EventKeyDown or Sdl.EventTextInput;
            ulong at = *(ulong*)((byte*)e + 8);
            if (input && at != 0 && (firstInput == 0 || at < firstInput)) firstInput = at;
        }

        int textsAtStart;

        public void BeginFrame(Gfx g)
        {
            textsAtStart = g.TextsMade;
            buildStart = Stopwatch.GetTimestamp();
            allocStart = GC.GetAllocatedBytesForCurrentThread();
        }

        public void Built() => built = Stopwatch.GetTimestamp();

        public void Presented(string page, Gfx g, Action<string> log)
        {
            long now = Stopwatch.GetTimestamp();
            long alloc = GC.GetAllocatedBytesForCurrentThread() - allocStart;
            static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
            string latency = "";
            if (firstInput != 0)
            {
                if (ticksNs == null)
                {
                    string name = OperatingSystem.IsWindows() ? "SDL3.dll" : OperatingSystem.IsMacOS() ? "libSDL3.0.dylib" : "libSDL3.so.0";
                    ticksNs = (delegate* unmanaged<ulong>)NativeLibrary.GetExport(NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, name)), "SDL_GetTicksNS");
                }
                latency = $"; input to present {(ticksNs() - firstInput) / 1e6:F2} ms";
            }
            log($"launcher: trace frame {++frames} {page}: woke by {(byEvent ? "event" : "timeout")} after {Ms(woke - waitStart):F1} ms, "
                + $"{events} events; build {Ms(built - buildStart):F2} ms, present {Ms(now - built):F2} ms; {alloc / 1000.0:F1} KB allocated, {g.TextsMade - textsAtStart} texts made{latency}");
        }
    }
}
