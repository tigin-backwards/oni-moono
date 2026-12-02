using System;
using System.Runtime.InteropServices;
using System.Threading;
using OniMoono.Engine;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// A covered window on Metal (macos-metal.md §16.4). While a window is fully covered or
    /// minimized, drawables presented earlier wait for a vsync that does not come, and the layer's
    /// `nextDrawable` blocks for its full second before it gives up (CAMetalLayer, nextDrawable and
    /// allowsNextDrawableTimeout): a colony left running behind another window would run at about a
    /// fifth of its speed. As wgpu's Metal surface does (wgpu-hal/src/metal/surface.rs, issue
    /// gfx-rs/wgpu#8309), the device asks for no drawable while the window's `occlusionState`
    /// lacks NSWindowOcclusionStateVisible, once the window has been visible: the frame is still
    /// drawn and committed, and nothing is shown. A skipped frame is paced as GLFW paces an
    /// occluded NSGL window's swap (src/nsgl_context.m, swapBuffersNSGL): with vsync, a sleep to the
    /// next 60 Hz tick of the clock in place of the display's; without, none. FramePacing gets an
    /// unpaced present, as DXGI's occluded presents give it (DxgiSwapChain.Present).
    ///
    /// The counters are for the runner's check (scripts/macos-input.py, the occlusion stage),
    /// read through E2eDriver.
    internal static class MetalOcclusion
    {
        /// NSWindowOcclusionStateVisible (NSWindow.h).
        public const ulong Visible = 1 << 1;
        /// The pace of a skipped frame with vsync: GLFW's for an occluded window.
        public const double SkippedFramePeriod = 1.0 / 60;

        /// Frames whose drawable was skipped, `nextDrawable` calls, and the longest of them in
        /// ms, since the start (device thread writes; any thread reads).
        public static long Skipped, Drawables;
        public static double LongestDrawableWaitMs;
        /// Whether the last frame skipped its drawable.
        public static volatile bool Covered;
        /// Whether the App Nap activity is held.
        public static volatile bool ActivityHeld;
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

        /// Seconds from `now` (seconds on a steady clock) to the next whole multiple of `period`,
        /// GLFW's `period - fmod(elapsed, period)`: never more than a period.
        public static double Delay(double now, double period)
        {
            if (period <= 0) return 0;
            double into = now % period;
            if (into < 0) into += period;
            return period - into;
        }
    }

    internal sealed unsafe partial class MetalDevice
    {
        /// Selectors of the window, the layer and the process (here, apart from ObjC.S).
        static class W
        {
            public static readonly nint
                window = Sel("window"), occlusionState = Sel("occlusionState"), setOpaque = Sel("setOpaque:"), setColorspace = Sel("setColorspace:"),
                processInfo = Sel("processInfo"), beginActivityWithOptions = Sel("beginActivityWithOptions:reason:"), endActivity = Sel("endActivity:");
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
            EngineLog.Engine($"metal: layer opaque, color space {(srgb != 0 ? "sRGB" : "none (kCGColorSpaceSRGB not found)")}, contents scale {layerScale}, App Nap activity {(activity != 0 ? "held" : "refused")}");
        }

        /// The activity ended and the window let go (main thread, at shutdown).
        void EndActivity()
        {
            ObjC.Release(ref nsWindow);
            if (activity == 0) return;
            Call(Send(Class("NSProcessInfo"), W.processInfo), W.endActivity, activity);
            ObjC.Release(ref activity);
            MetalOcclusion.ActivityHeld = false;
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

        /// A skipped frame's pace (device thread): with vsync, to the next 60 Hz tick.
        static void PaceSkipped(bool sync)
        {
            Interlocked.Increment(ref MetalOcclusion.Skipped);
            FramePacing.UnpacedPresent();
            if (!sync) return;
            double now = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
            double delay = MetalOcclusion.Delay(now, MetalOcclusion.SkippedFramePeriod);
            if (delay > 0.0005) Thread.Sleep(TimeSpan.FromSeconds(delay));
        }

        /// `nextDrawable`, counted and timed for the occlusion check.
        nint NextDrawable()
        {
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            var drawable = Send(layer, S.nextDrawable);
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            Interlocked.Increment(ref MetalOcclusion.Drawables);
            if (ms > MetalOcclusion.LongestDrawableWaitMs) MetalOcclusion.LongestDrawableWaitMs = ms;
            return drawable;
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
