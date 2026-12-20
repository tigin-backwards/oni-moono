#nullable enable
using System;
using ObjC = OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Host.Launcher
{
    /// The launcher's title bar on macOS (docs/LAUNCHER.md, "Title bar"): SDL's NSWindow keeps its
    /// title bar and traffic lights, made transparent with the window's content under it
    /// (NSWindowStyleMaskFullSizeContentView) and its title hidden. The title bar's own view
    /// still takes the clicks there: it drags the window, and a double click does what the
    /// system's setting says, as any window's.
    internal static unsafe class MacTitleBar
    {
        const ulong FullSizeContentView = 1UL << 15, FullScreen = 1UL << 14;
        /// The title bar's height in points (a window without a toolbar, macOS 11 on).
        public const float Height = 28;
        /// The traffic lights' width from the window's left, with a gap after them.
        public const float Lights = 78;

        static nint window;

        /// The title bar made transparent over the content (before the window shows). False
        /// without SDL's NSWindow.
        public static bool Apply(nint nswindow)
        {
            if (nswindow == 0 || !OperatingSystem.IsMacOS()) return false;
            window = nswindow;
            using (ObjC.Pool())
            {
                Style();
                ObjC.CallBool(nswindow, ObjC.Sel("setTitlebarAppearsTransparent:"), true);
                ObjC.Call(nswindow, ObjC.Sel("setTitleVisibility:"), 1); // NSWindowTitleHidden
            }
            return true;
        }

        /// In full screen (the traffic lights are hidden with the menu bar).
        public static bool InFullScreen => window != 0 && (ObjC.SendU64(window, ObjC.Sel("styleMask")) & FullScreen) != 0;

        /// The content under the title bar again after SDL set the window's style back (it does
        /// on leaving full screen); each frame, a message when nothing changed.
        public static void Keep()
        {
            if (window == 0) return;
            ulong mask = ObjC.SendU64(window, ObjC.Sel("styleMask"));
            if ((mask & (FullSizeContentView | FullScreen)) != 0) return;
            using (ObjC.Pool()) Style();
        }

        static void Style()
        {
            // (Its content view's next responder is SDL's listener: setStyleMask: can change it,
            // so SDL's own style changes put it back, as this does.)
            var content = ObjC.Send(window, ObjC.Sel("contentView"));
            var next = content != 0 ? ObjC.Send(content, ObjC.Sel("nextResponder")) : 0;
            ulong mask = ObjC.SendU64(window, ObjC.Sel("styleMask"));
            ObjC.Call(window, ObjC.Sel("setStyleMask:"), (nint)(mask | FullSizeContentView));
            if (content != 0 && ObjC.Send(content, ObjC.Sel("nextResponder")) != next) ObjC.Call(content, ObjC.Sel("setNextResponder:"), next);
            // SDL takes the window's size and place from its content's rect, which is the whole
            // window now: its listener reads them again as after a resize.
            var center = ObjC.Send(ObjC.Class("NSNotificationCenter"), ObjC.Sel("defaultCenter"));
            ObjC.Call(center, ObjC.Sel("postNotificationName:object:"), ObjC.NSString("NSWindowDidResizeNotification"), window);
        }
    }
}
