using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using DisplayMode = OniMoono.Engine.Platform.DisplayMode;

namespace OniMoono.Desktop
{
    /// Screen.resolutions on macOS as Klei's Mac player lists them: every mode of the display in
    /// pixels, low-resolution duplicates and modes not offered for the desktop included, no larger
    /// than the desktop's pixels, each size once at the desktop's refresh rate, by width then
    /// height. Measured (macos-metal.md §19.7): on a 1x 1920x1080 display at 120 Hz, 640x480,
    /// 720x480, 720x576, 800x600, 1024x576 ... 1920x1080, all at 120; on a 2x display of 3840x2160
    /// pixels at 60 Hz, 640x480 ... 3840x2160 at 60. GLFW lists modes in points, usable for the
    /// desktop only and at every refresh rate.
    [RunsRarely("when the game lists resolutions")]
    internal static unsafe class MacDisplayModes
    {
        /// The list for the display `displayId` (a CGDirectDisplayID), or null when CoreGraphics
        /// gives none.
        public static DisplayMode[] Read(uint displayId, DisplayMode desktop)
        {
            if (!Load() || displayId == 0) return null;
            var sizes = new List<(int Width, int Height)>();
            nint options = DuplicatesOption();
            nint modes = copyAllDisplayModes(displayId, options);
            if (options != 0) cfRelease(options);
            if (modes == 0) return null;
            try
            {
                nint count = cfArrayGetCount(modes);
                for (nint i = 0; i < count; i++)
                {
                    nint mode = cfArrayGetValueAtIndex(modes, i);
                    sizes.Add(((int)modePixelWidth(mode), (int)modePixelHeight(mode)));
                }
            }
            finally
            {
                cfRelease(modes);
            }
            return List(sizes, desktop);
        }

        /// The sizes as the list: those that fit the desktop, once each, at its refresh rate.
        internal static DisplayMode[] List(IEnumerable<(int Width, int Height)> sizes, DisplayMode desktop)
            => sizes.Where(s => s.Width > 0 && s.Height > 0 && s.Width <= desktop.Width && s.Height <= desktop.Height)
                .Distinct()
                .OrderBy(s => s.Width).ThenBy(s => s.Height)
                .Select(s => desktop with { Width = s.Width, Height = s.Height })
                .ToArray();

        /// { kCGDisplayShowDuplicateLowResolutionModes: kCFBooleanTrue }, or 0.
        static nint DuplicatesOption()
        {
            nint key = *(nint*)NativeLibrary.GetExport(coreGraphics, "kCGDisplayShowDuplicateLowResolutionModes");
            nint yes = *(nint*)NativeLibrary.GetExport(coreFoundation, "kCFBooleanTrue");
            nint keyCallbacks = NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryKeyCallBacks");
            nint valueCallbacks = NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryValueCallBacks");
            return cfDictionaryCreate(0, &key, &yes, 1, keyCallbacks, valueCallbacks);
        }

        const string CoreGraphicsPath = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        const string CoreFoundationPath = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        static nint coreGraphics, coreFoundation;
        static bool tried, loaded;
        const string Why = "CoreGraphics and CoreFoundation (macOS), outside the Windows SDK headers the check compiles against";
        [OniMoono.Desktop.D3d11.NotNative(Why)]
        static delegate* unmanaged<uint, nint, nint> copyAllDisplayModes;
        [OniMoono.Desktop.D3d11.NotNative(Why)]
        static delegate* unmanaged<nint, nuint> modePixelWidth;
        [OniMoono.Desktop.D3d11.NotNative(Why)]
        static delegate* unmanaged<nint, nuint> modePixelHeight;
        [OniMoono.Desktop.D3d11.NotNative(Why)]
        static delegate* unmanaged<nint, nint> cfArrayGetCount;
        [OniMoono.Desktop.D3d11.NotNative(Why)]
        static delegate* unmanaged<nint, nint, nint> cfArrayGetValueAtIndex;
        [OniMoono.Desktop.D3d11.NotNative(Why)]
        static delegate* unmanaged<nint, nint*, nint*, nint, nint, nint, nint> cfDictionaryCreate;
        [OniMoono.Desktop.D3d11.NotNative(Why)]
        static delegate* unmanaged<nint, void> cfRelease;

        static bool Load()
        {
            if (tried) return loaded;
            tried = true;
            try
            {
                coreGraphics = NativeLibrary.Load(CoreGraphicsPath);
                coreFoundation = NativeLibrary.Load(CoreFoundationPath);
                copyAllDisplayModes = (delegate* unmanaged<uint, nint, nint>)NativeLibrary.GetExport(coreGraphics, "CGDisplayCopyAllDisplayModes");
                modePixelWidth = (delegate* unmanaged<nint, nuint>)NativeLibrary.GetExport(coreGraphics, "CGDisplayModeGetPixelWidth");
                modePixelHeight = (delegate* unmanaged<nint, nuint>)NativeLibrary.GetExport(coreGraphics, "CGDisplayModeGetPixelHeight");
                cfArrayGetCount = (delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(coreFoundation, "CFArrayGetCount");
                cfArrayGetValueAtIndex = (delegate* unmanaged<nint, nint, nint>)NativeLibrary.GetExport(coreFoundation, "CFArrayGetValueAtIndex");
                cfDictionaryCreate = (delegate* unmanaged<nint, nint*, nint*, nint, nint, nint, nint>)NativeLibrary.GetExport(coreFoundation, "CFDictionaryCreate");
                cfRelease = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(coreFoundation, "CFRelease");
                loaded = true;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                OniMoono.Engine.EngineLog.Engine($"display modes: CoreGraphics unavailable ({e.Message}); GLFW's list instead");
            }
            return loaded;
        }
    }
}
