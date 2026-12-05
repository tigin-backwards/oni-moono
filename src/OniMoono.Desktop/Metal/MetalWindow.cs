using System;
using System.Runtime.InteropServices;
using System.Threading;
using OniMoono.Engine;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// A covered window on Metal (macos-metal.md §16.4). While a window is fully covered or
    /// minimized, drawables presented earlier can wait for a vsync that does not come, and the
    /// layer's `nextDrawable` block up to its full second before it gives up (CAMetalLayer,
    /// nextDrawable and allowsNextDrawableTimeout; seen by wgpu, Dolphin's MoltenVK backend and
    /// Apple's D3DMetal, not on the runner's virtual display): a colony left running behind
    /// another window would run at about a fifth of its speed. As wgpu's Metal surface does (wgpu-hal/src/metal/surface.rs, issue
    /// gfx-rs/wgpu#8309), the device asks for no drawable while the window's `occlusionState`
    /// lacks NSWindowOcclusionStateVisible, once the window has been visible: the frame is still
    /// drawn and committed, and nothing is shown. With vsync a skipped frame is paced at 60 Hz in
    /// place of the display, as GLFW paces an occluded NSGL window's swap (src/nsgl_context.m,
    /// swapBuffersNSGL); without, not at all. GLFW sleeps to the clock's next 60 Hz tick; ours
    /// sleeps to a period after the last skipped frame's present (Pace). On the runner covered
    /// frames ran at 34 to 38 fps against 60 visible either way (macos-metal.md §16.14); game
    /// time follows the wall clock, so the colony's speed does not change. FramePacing gets an
    /// unpaced present, as DXGI's occluded presents give it (DxgiSwapChain.Present).
    ///
    /// The counters are for the runner's check (scripts/macos-input.py, the occlusion stage),
    /// read through E2eDriver.
    internal static class MetalOcclusion
    {
        /// NSWindowOcclusionStateVisible (NSWindow.h).
        public const ulong Visible = 1 << 1;
        /// The pace of skipped frames with vsync: GLFW's for an occluded window.
        public const double SkippedFramePeriod = 1.0 / 60;

        /// Frames whose drawable was skipped, drawables taken, frames whose drawable did not
        /// come in time (MetalDrawableFetch), the longest the device thread waited for one and
        /// the longest `nextDrawable` itself took, in ms, since the start (device thread writes;
        /// any thread reads).
        public static long Skipped, Drawables, LateDrawables;
        public static double LongestDrawableWaitMs, LongestFetchMs;
        /// Whether the last frame skipped its drawable.
        public static volatile bool Covered;
        /// Whether the App Nap activity is held.
        public static volatile bool ActivityHeld;
        /// Whether the display is kept awake (the power assertion below is held).
        public static volatile bool DisplayAwake;
        /// The power assertion Klei's player holds while it runs, as `pmset -g assertions` shows
        /// it: kIOPMAssertPreventUserIdleDisplaySleep, named "disable screen saver".
        public const string DisplayAssertionType = "PreventUserIdleDisplaySleep", DisplayAssertionName = "disable screen saver";
        /// ONI_METAL_NO_OCCLUSION=1: drawables asked for whatever the window's state (a diagnostic:
        /// what a covered window costs without the skipping, scripts/macos-input.py's occlusion stage).
        public static readonly bool Off = Environment.GetEnvironmentVariable("ONI_METAL_NO_OCCLUSION") == "1";

        /// Whether a frame skips its drawable: the window's occlusion state `state` lacks the
        /// visible flag, and the window has been visible before (`seenVisible`, updated here). A
        /// window not yet on screen reports itself occluded; its first frames still ask.
        public static bool Skip(ulong state, ref bool seenVisible)
        {
            if ((state & Visible) != 0)
            {
                seenVisible = true;
                return false;
            }
            return seenVisible;
        }

        /// The sleep before a skipped frame's present at `now`, `last` the previous one's present
        /// (0: none) and `period` the pace, all in one clock's ticks, and the present's time to
        /// pace the next from. A frame later than a period after the last goes at once and the
        /// pace starts again from it; never more than a period's sleep.
        public static (long Sleep, long Presented) Pace(long now, long last, long period)
        {
            long due = last + period;
            if (period <= 0 || last <= 0 || due <= now || due - now > period) return (0, now);
            return (due - now, due);
        }
    }

    internal sealed unsafe partial class MetalDevice
    {
        /// Selectors of the window, the layer and the process (here, apart from ObjC.S).
        static class W
        {
            public static readonly nint
                window = Sel("window"), occlusionState = Sel("occlusionState"), setOpaque = Sel("setOpaque:"), setColorspace = Sel("setColorspace:"),
                processInfo = Sel("processInfo"), beginActivityWithOptions = Sel("beginActivityWithOptions:reason:"), endActivity = Sel("endActivity:"),
                mainBundle = Sel("mainBundle"), bundleIdentifier = Sel("bundleIdentifier");
        }

        /// NSActivityUserInitiatedAllowingIdleSystemSleep (NSProcessInfo.h): App Nap off, timers
        /// at full rate, the system still free to sleep when idle.
        const ulong ActivityUserInitiatedAllowingIdleSystemSleep = 0x00FFFFFFUL & ~(1UL << 20);

        /// The window (NSWindow) of the layer's view, its NSProcessInfo activity, the scale last
        /// given to the layer, and whether the window has been visible (device thread).
        nint nsWindow, activity;
        float layerScale;
        bool seenVisible;

        /// The layer as Apple's game window guide makes it ("Managing your game window for Metal in
        /// macOS"): opaque, which lets a full-screen window go direct to the display, and its
        /// content tagged sRGB (kCGColorSpaceSRGB), so a wide-gamut display shows the game's colors
        /// as other windows' sRGB; nil, the default, leaves them unmatched. Klei's player names
        /// setOpaque:, setColorspace: and kCGColorSpaceSRGB. Main thread, as the layer is made.
        void SetUpLayer(nint view)
        {
            CallBool(layer, W.setOpaque, true);
            var srgb = SrgbColorSpace();
            if (srgb != 0)
            {
                Call(layer, W.setColorspace, srgb);
                CoreGraphics.Release(srgb);
            }
            layerScale = platform.ContentScale;
            nsWindow = Retain(Send(view, W.window));
            // App Nap would slow a covered game's timers: Klei's player names
            // beginActivityWithOptions:reason:; held while the game runs.
            var info = Send(Class("NSProcessInfo"), W.processInfo);
            activity = Retain(((delegate* unmanaged<nint, nint, ulong, nint, nint>)MsgSend)(info, W.beginActivityWithOptions, ActivityUserInitiatedAllowingIdleSystemSleep, NSString("Oxygen Not Included is running")));
            MetalOcclusion.ActivityHeld = activity != 0;
            KeepDisplayAwake();
            // What CFBundle reads of the executable's embedded Info.plist (src/OniMoono.NativeHost).
            var bundleId = ObjC.String(Send(Send(Class("NSBundle"), W.mainBundle), W.bundleIdentifier)) ?? "none";
            EngineLog.Engine($"metal: layer opaque, color space {(srgb != 0 ? "sRGB" : "none (kCGColorSpaceSRGB not found)")}, contents scale {layerScale}, App Nap activity {(activity != 0 ? "held" : "refused")}, display sleep {(displayAssertion != 0 ? "prevented" : "not prevented (IOPMAssertionCreateWithName failed)")}, main bundle identifier {bundleId}");
        }

        /// The activity ended and the window let go (main thread, at shutdown).
        void EndActivity()
        {
            ObjC.Release(ref nsWindow);
            if (displayAssertion != 0)
            {
                IOKit.Release(displayAssertion);
                displayAssertion = 0;
                MetalOcclusion.DisplayAwake = false;
            }
            if (activity == 0) return;
            Call(Send(Class("NSProcessInfo"), W.processInfo), W.endActivity, activity);
            ObjC.Release(ref activity);
            MetalOcclusion.ActivityHeld = false;
        }

        /// The IOPMAssertionID keeping the display awake, or 0.
        uint displayAssertion;

        /// The display kept awake while the game runs, as Klei's player keeps it: `pmset -g
        /// assertions` lists its PreventUserIdleDisplaySleep named "disable screen saver" from its
        /// start to its end, in the menu, paused, in the background, minimized and covered
        /// (macos-metal.md §23). The same type and name here. The system may still sleep when
        /// idle; the process's end releases the assertion too.
        void KeepDisplayAwake()
        {
            if (!IOKit.Load()) return;
            displayAssertion = IOKit.Create(NSString(MetalOcclusion.DisplayAssertionType), NSString(MetalOcclusion.DisplayAssertionName));
            MetalOcclusion.DisplayAwake = displayAssertion != 0;
        }

        /// IOKit's power assertion calls (macOS).
        internal static class IOKit
        {
            const string Path = "/System/Library/Frameworks/IOKit.framework/IOKit";
            /// kIOPMAssertionLevelOn.
            const uint LevelOn = 255;
            static nint lib;
            static bool tried;

            public static bool Load()
            {
                if (!tried)
                {
                    tried = true;
                    NativeLibrary.TryLoad(Path, out lib);
                }
                return lib != 0;
            }

            static nint Symbol(string name) => NativeLibrary.TryGetExport(lib, name, out var p) ? p : 0;

            /// IOPMAssertionCreateWithName(type, on, name): the assertion's id, or 0.
            public static uint Create(nint type, nint name)
            {
                var f = Symbol("IOPMAssertionCreateWithName");
                if (f == 0 || type == 0 || name == 0) return 0;
                uint id = 0;
                int result = ((delegate* unmanaged<nint, uint, nint, uint*, int>)f)(type, LevelOn, name, &id);
                return result == 0 ? id : 0;
            }

            public static void Release(uint id)
            {
                var f = Symbol("IOPMAssertionRelease");
                if (f != 0) ((delegate* unmanaged<uint, int>)f)(id);
            }
        }

        /// A +1 sRGB CGColorSpace, or 0.
        static nint SrgbColorSpace()
        {
            if (!CoreGraphics.Load()) return 0;
            var name = CoreGraphics.Symbol("kCGColorSpaceSRGB");
            return name == 0 ? 0 : CoreGraphics.CreateWithName(*(nint*)name);
        }

        /// The window's occlusion state (main thread: AppKit's); visible when there is no window.
        ulong WindowOcclusion() => nsWindow == 0 ? MetalOcclusion.Visible : SendU64(nsWindow, W.occlusionState);

        /// The layer's contentsScale follows the window's backing scale (a move to a screen of
        /// another scale): GLFW updates the layer it makes itself (viewDidChangeBackingProperties),
        /// not ours. Main thread, as AppKit changes it.
        void FollowContentScale()
        {
            if (layer == 0) return;
            float scale = platform.ContentScale;
            if (scale <= 0 || scale == layerScale) return;
            layerScale = scale;
            CallDouble(layer, S.setContentsScale, scale);
            EngineLog.Engine($"metal: contents scale {scale}");
        }

        /// Whether this frame skips its drawable (device thread), and the transitions logged.
        bool SkipDrawable(ulong occlusion)
        {
            bool skip = !MetalOcclusion.Off && MetalOcclusion.Skip(occlusion, ref seenVisible);
            if (skip != MetalOcclusion.Covered)
            {
                MetalOcclusion.Covered = skip;
                EngineLog.Engine(skip
                    ? "metal: the window is covered or minimized: frames go on without a drawable"
                    : $"metal: the window is visible again ({Interlocked.Read(ref MetalOcclusion.Skipped)} frames without a drawable so far)");
            }
            return skip;
        }

        /// When the last skipped frame was presented (Stopwatch ticks; device thread).
        long skippedPresented;

        /// A skipped frame's pace (device thread): with vsync, 60 Hz.
        void PaceSkipped(bool sync)
        {
            Interlocked.Increment(ref MetalOcclusion.Skipped);
            FramePacing.UnpacedPresent();
            if (!sync)
            {
                skippedPresented = 0;
                return;
            }
            long frequency = System.Diagnostics.Stopwatch.Frequency;
            var (sleep, presented) = MetalOcclusion.Pace(System.Diagnostics.Stopwatch.GetTimestamp(), skippedPresented, (long)(frequency * MetalOcclusion.SkippedFramePeriod));
            skippedPresented = presented;
            if (sleep * 2000 > frequency) Thread.Sleep(TimeSpan.FromSeconds(sleep / (double)frequency));
        }

        /// The layer's drawables, fetched off the device thread (MetalDrawableFetch).
        MetalDrawableFetch drawables;

        /// The longest the device thread waits for a drawable before the frame goes without a
        /// picture: a few refreshes at 60 Hz, so that waiting for a free drawable stays the pace
        /// it is (13 to 18 ms at most on the M2 at 120 Hz, §19.8), and a covered window costs a
        /// frame this long, not a second.
        static readonly TimeSpan DrawableWaitLimit = TimeSpan.FromMilliseconds(100);

        void StartDrawableFetch()
        {
            drawables = new MetalDrawableFetch(() =>
            {
                using var pool = Pool();
                return Retain(Send(layer, S.nextDrawable));
            }, d => ObjC.Release(ref d), "Metal drawables");
        }

        void StopDrawableFetch()
        {
            drawables?.Dispose();
            drawables = null;
        }

        /// The next drawable (+1) within DrawableWaitLimit, counted and timed for the occlusion
        /// check: Done false when the layer has not given one by then. The time is the wait's, a
        /// garbage collection's pause meanwhile left out (the runner's paused both the wait and
        /// the fetch for 100 to 200 ms past the limit).
        (bool Done, nint Drawable) TakeDrawable()
        {
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            var paused = GC.GetTotalPauseDuration();
            var taken = drawables.Take(DrawableWaitLimit);
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t) * 1000.0 / System.Diagnostics.Stopwatch.Frequency
                        - (GC.GetTotalPauseDuration() - paused).TotalMilliseconds;
            if (ms > MetalOcclusion.LongestDrawableWaitMs) MetalOcclusion.LongestDrawableWaitMs = ms;
            MetalOcclusion.LongestFetchMs = drawables.LongestFetchMs;
            if (taken.Done) Interlocked.Increment(ref MetalOcclusion.Drawables);
            else if (Interlocked.Increment(ref MetalOcclusion.LateDrawables) == 1)
                EngineLog.Engine($"metal: no drawable within {DrawableWaitLimit.TotalMilliseconds:0} ms: the frame goes without a picture, and the drawable is the next frame's");
            return taken;
        }

        /// CoreGraphics' color space calls (macOS).
        static class CoreGraphics
        {
            const string Path = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
            static nint lib;
            static bool tried;

            public static bool Load()
            {
                if (!tried)
                {
                    tried = true;
                    NativeLibrary.TryLoad(Path, out lib);
                }
                return lib != 0;
            }

            public static nint Symbol(string name) => NativeLibrary.TryGetExport(lib, name, out var p) ? p : 0;

            public static nint CreateWithName(nint name)
            {
                var f = Symbol("CGColorSpaceCreateWithName");
                return f == 0 ? 0 : ((delegate* unmanaged<nint, nint>)f)(name);
            }

            public static void Release(nint space)
            {
                var f = Symbol("CGColorSpaceRelease");
                if (f != 0) ((delegate* unmanaged<nint, void>)f)(space);
            }
        }
    }
}
