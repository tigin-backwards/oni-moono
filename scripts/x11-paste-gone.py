#!/usr/bin/env python3
"""As a program that pastes and closes at once: asks DISPLAY's clipboard owner for the text, and
destroys the window the answer goes to. Prints whether there was an owner (yes, no).

    python3 -I scripts/x11-paste-gone.py DISPLAY"""

import ctypes
import sys
import time

x = ctypes.CDLL('libX11.so.6')
ID, DPY = ctypes.c_ulong, ctypes.c_void_p
x.XOpenDisplay.restype = DPY
x.XInternAtom.restype = x.XDefaultRootWindow.restype = x.XCreateSimpleWindow.restype = x.XGetSelectionOwner.restype = ID
x.XInternAtom.argtypes = [DPY, ctypes.c_char_p, ctypes.c_int]
x.XDefaultRootWindow.argtypes = x.XFlush.argtypes = [DPY]
x.XCreateSimpleWindow.argtypes = [DPY, ID, *[ctypes.c_int] * 2, *[ctypes.c_uint] * 3, ID, ID]
x.XGetSelectionOwner.argtypes = x.XDestroyWindow.argtypes = [DPY, ID]
x.XConvertSelection.argtypes = [DPY, *[ID] * 5]

display = x.XOpenDisplay(sys.argv[1].encode())
if not display:
    sys.exit(f'no display {sys.argv[1]}')
clipboard = x.XInternAtom(display, b'CLIPBOARD', 0)
window = x.XCreateSimpleWindow(display, x.XDefaultRootWindow(display), 0, 0, 1, 1, 0, 0, 0)
print('yes' if x.XGetSelectionOwner(display, clipboard) else 'no')
x.XConvertSelection(display, clipboard, x.XInternAtom(display, b'UTF8_STRING', 0), clipboard, window, 0)
x.XDestroyWindow(display, window)
x.XFlush(display)
time.sleep(0.5)
