#!/usr/bin/env python3
"""scripts/e2e-macos/display.py [--at-least WxH]: the macOS main display's modes (Quartz Display
Services, through ctypes), and with --at-least the smallest mode that holds a WxH window with its
title bar under the menu bar, made the display's mode for this login session. The e2e specs
want a 1280x720 window; a display too small for it gets the window maximized to its work area
(GlfwPlatform's TooLargeForWorkArea), which lays the game's UI out for another size. Exits 1
when no mode is large enough. Not part of the product."""

import ctypes
import sys

CG = ctypes.CDLL('/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics')
CF = ctypes.CDLL('/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation')
CG.CGMainDisplayID.restype = ctypes.c_uint32
CG.CGDisplayCopyAllDisplayModes.restype = ctypes.c_void_p
CG.CGDisplayCopyAllDisplayModes.argtypes = [ctypes.c_uint32, ctypes.c_void_p]
CG.CGDisplayCopyDisplayMode.restype = ctypes.c_void_p
CG.CGDisplayCopyDisplayMode.argtypes = [ctypes.c_uint32]
for name in ('CGDisplayModeGetWidth', 'CGDisplayModeGetHeight', 'CGDisplayModeGetPixelWidth', 'CGDisplayModeGetPixelHeight'):
    getattr(CG, name).restype = ctypes.c_size_t
    getattr(CG, name).argtypes = [ctypes.c_void_p]
CG.CGDisplayModeGetRefreshRate.restype = ctypes.c_double
CG.CGDisplayModeGetRefreshRate.argtypes = [ctypes.c_void_p]
CG.CGDisplayModeIsUsableForDesktopGUI.restype = ctypes.c_bool
CG.CGDisplayModeIsUsableForDesktopGUI.argtypes = [ctypes.c_void_p]
CG.CGBeginDisplayConfiguration.argtypes = [ctypes.POINTER(ctypes.c_void_p)]
CG.CGConfigureDisplayWithDisplayMode.argtypes = [ctypes.c_void_p, ctypes.c_uint32, ctypes.c_void_p, ctypes.c_void_p]
CG.CGCompleteDisplayConfiguration.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
CF.CFArrayGetCount.restype = ctypes.c_long
CF.CFArrayGetCount.argtypes = [ctypes.c_void_p]
CF.CFArrayGetValueAtIndex.restype = ctypes.c_void_p
CF.CFArrayGetValueAtIndex.argtypes = [ctypes.c_void_p, ctypes.c_long]
# The window's title bar (28) and the menu bar (24 at 1x, more with a notch): room above the window.
CHROME = 60


def describe(mode):
    return (
        f'{CG.CGDisplayModeGetWidth(mode)}x{CG.CGDisplayModeGetHeight(mode)} '
        f'({CG.CGDisplayModeGetPixelWidth(mode)}x{CG.CGDisplayModeGetPixelHeight(mode)} pixels, '
        f'{CG.CGDisplayModeGetRefreshRate(mode):.0f} Hz{"" if CG.CGDisplayModeIsUsableForDesktopGUI(mode) else ", not for the desktop"})'
    )


def main(argv):
    display = CG.CGMainDisplayID()
    current = CG.CGDisplayCopyDisplayMode(display)
    print(f'main display {display}: {describe(current)}')
    modes = CG.CGDisplayCopyAllDisplayModes(display, None)
    count = CF.CFArrayGetCount(modes) if modes else 0
    all_modes = [CF.CFArrayGetValueAtIndex(modes, i) for i in range(count)]
    for mode in all_modes:
        print(f'  mode {describe(mode)}')
    if '--at-least' not in argv:
        return 0
    want_w, want_h = map(int, argv[argv.index('--at-least') + 1].split('x'))
    if CG.CGDisplayModeGetWidth(current) >= want_w and CG.CGDisplayModeGetHeight(current) >= want_h + CHROME:
        print(f'the current mode holds a {want_w}x{want_h} window')
        return 0
    fits = [
        m
        for m in all_modes
        if CG.CGDisplayModeIsUsableForDesktopGUI(m) and CG.CGDisplayModeGetWidth(m) >= want_w and CG.CGDisplayModeGetHeight(m) >= want_h + CHROME
    ]
    if not fits:
        print(f'no mode holds a {want_w}x{want_h} window')
        return 1
    best = min(fits, key=lambda m: (CG.CGDisplayModeGetWidth(m) * CG.CGDisplayModeGetHeight(m), -CG.CGDisplayModeGetRefreshRate(m)))
    config = ctypes.c_void_p()
    if CG.CGBeginDisplayConfiguration(ctypes.byref(config)) != 0:
        print('CGBeginDisplayConfiguration failed')
        return 1
    error = CG.CGConfigureDisplayWithDisplayMode(config, display, best, None)
    error = error or CG.CGCompleteDisplayConfiguration(config, 1)  # kCGConfigureForSession
    after = CG.CGDisplayCopyDisplayMode(display)
    print(f'set {describe(best)}: error {error}; now {describe(after)}')
    return 0 if error == 0 and CG.CGDisplayModeGetWidth(after) >= want_w and CG.CGDisplayModeGetHeight(after) >= want_h + CHROME else 1


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
