using System;
using System.Runtime.InteropServices;
using OniMoono.Desktop.Metal;

namespace OniMoono.Desktop
{
    /// macOS full screen as Klei's Mac player makes it (measured in docs/research/macos-metal.md
    /// §19.9): every fullscreen mode is the window in a full-screen Space of its own (NSWindow
    /// toggleFullScreen:, at window level 0), which the system counts as full screen (Game Mode
    /// needs it). FullScreenWindow and ExclusiveFullScreen hide the menu bar and the Dock for good
    /// (presentation options FullScreen | HideDock | HideMenuBar, through the window delegate's
    /// window:willUseFullScreenPresentationOptions:); MaximizedWindow, and a Space the user enters
    /// with the green button, keep the system's own (both shown when the pointer reaches them). The
    /// window is a titled one with FullScreenPrimary as its only collection behavior, so the green
    /// button enters full screen; the Window menu is the original's (SetUpWindowMenu).
    /// GLFW's fullscreen (glfwSetWindowMonitor) is a borderless window over the menu bar at level
    /// 25 instead, which the system does not take for full screen. Main thread only (AppKit's).
    internal static unsafe class MacFullScreen
    {
        /// NSWindowStyleMaskFullScreen (NSWindow.h).
        const ulong StyleMaskFullScreen = 1UL << 14;
        /// NSWindowCollectionBehaviorManaged, FullScreenPrimary, FullScreenAuxiliary, FullScreenNone.
        const ulong Managed = 1UL << 2, FullScreenPrimary = 1UL << 7, FullScreenAuxiliary = 1UL << 8, FullScreenNone = 1UL << 9;
        /// NSApplicationPresentationOptions: AutoHideDock, HideDock, AutoHideMenuBar, HideMenuBar, FullScreen.
        const ulong AutoHideDock = 1, HideDock = 2, AutoHideMenuBar = 4, HideMenuBar = 8, PresentationFullScreen = 1024;

        /// Whether the Space entered next (or the one the window is in) hides the menu bar and the
        /// Dock for good.
        static bool hideAll;

        /// Window > Fullscreen (Cmd+F) was chosen since the last poll (main thread).
        static bool toggleChosen;

        /// Whether Window > Fullscreen was chosen since the last call.
        public static bool TakeToggle()
        {
            bool chosen = toggleChosen;
            toggleChosen = false;
            return chosen;
        }

        [UnmanagedCallersOnly]
        static void ToggleFullscreenChosen(nint self, nint sel, nint sender) => toggleChosen = true;

        /// The Window menu as the original's: Minimize (Cmd+M), Fullscreen (Cmd+F: the game's
        /// fullscreen toggle), Bring All to Front and the window. GLFW's Zoom goes, and so do the
        /// Enter Full Screen items AppKit adds (Cmd+Ctrl+F and Fn+F), which the original lacks.
        /// The menu item's action goes to the window's delegate (GLFW's), given the method here.
        public static void SetUpWindowMenu(nint window)
        {
            if (window == 0) return;
            using var pool = ObjC.Pool();
            var app = ObjC.Send(ObjC.Class("NSApplication"), ObjC.Sel("sharedApplication"));
            var menu = ObjC.Send(app, ObjC.Sel("windowsMenu"));
            var delegateObject = ObjC.Send(window, ObjC.Sel("delegate"));
            if (menu == 0 || delegateObject == 0) return;
            var toggle = ObjC.Sel("oniToggleFullscreen:");
            delegate* unmanaged<nint, nint, nint, void> chosen = &ToggleFullscreenChosen;
            classAddMethod(ObjC.ClassOf(delegateObject), toggle, (nint)chosen, "v@:@");
            RemoveItems(menu);
            nint count = (nint)ObjC.SendU64(menu, ObjC.Sel("numberOfItems"));
            for (nint i = 0; i < count; i++)
                if (ObjC.Send(ObjC.Send(menu, ObjC.Sel("itemAtIndex:"), i), ObjC.Sel("action")) == toggle) return;
            var item = ObjC.Send(ObjC.Send(ObjC.Class("NSMenuItem"), ObjC.Sel("alloc")), ObjC.Sel("initWithTitle:action:keyEquivalent:"), ObjC.NSString("Fullscreen"), toggle, ObjC.NSString("f"));
            ObjC.Call(menu, ObjC.Sel("insertItem:atIndex:"), item, count > 0 ? 1 : 0);
            ObjC.Release(ref item);
            itemsSeen = -1;
        }

        /// The Window menu's item count after RemoveItems last looked.
        static nint itemsSeen = -1;

        /// GLFW's Zoom and AppKit's Enter Full Screen items out of the Window menu. AppKit may add
        /// the latter again as it updates the menu: each poll calls this, which reads the item
        /// count alone unless it changed.
        public static void RemoveItems(nint menu)
        {
            if (menu == 0) return;
            nint count = (nint)ObjC.SendU64(menu, ObjC.Sel("numberOfItems"));
            if (count == itemsSeen) return;
            nint zoom = ObjC.Sel("performZoom:"), enter = ObjC.Sel("toggleFullScreen:");
            for (nint i = (nint)ObjC.SendU64(menu, ObjC.Sel("numberOfItems")) - 1; i >= 0; i--)
            {
                var action = ObjC.Send(ObjC.Send(menu, ObjC.Sel("itemAtIndex:"), i), ObjC.Sel("action"));
                if (action == zoom || action == enter) ObjC.Call(menu, ObjC.Sel("removeItemAtIndex:"), i);
            }
            itemsSeen = (nint)ObjC.SendU64(menu, ObjC.Sel("numberOfItems"));
        }

        /// The application's Window menu, or 0.
        public static nint WindowsMenu() => ObjC.Send(ObjC.Send(ObjC.Class("NSApplication"), ObjC.Sel("sharedApplication")), ObjC.Sel("windowsMenu"));

        /// The NSWindow of a GLFW window's content view, or 0.
        public static nint Window(nint view) => view == 0 ? 0 : ObjC.Send(view, ObjC.Sel("window"));

        /// Whether the window is in a full-screen Space (from the start of the animation into one
        /// to the start of the one out of it).
        public static bool IsFullScreen(nint window) => window != 0 && (ObjC.SendU64(window, ObjC.Sel("styleMask")) & StyleMaskFullScreen) != 0;

        /// The window set up as the original's: FullScreenPrimary its collection behavior, and its
        /// delegate (GLFW's) answering for the presentation options of a Space.
        public static void SetUp(nint window)
        {
            if (window == 0) return;
            ulong behavior = ObjC.SendU64(window, ObjC.Sel("collectionBehavior"));
            ulong wanted = Behavior(behavior);
            if (wanted != behavior) ObjC.Call(window, ObjC.Sel("setCollectionBehavior:"), (nint)wanted);
            var delegateObject = ObjC.Send(window, ObjC.Sel("delegate"));
            if (delegateObject == 0) return;
            delegate* unmanaged<nint, nint, nint, nuint, nuint> options = &WillUseFullScreenPresentationOptions;
            bool added = classAddMethod(ObjC.ClassOf(delegateObject), ObjC.Sel("window:willUseFullScreenPresentationOptions:"), (nint)options, "Q@:@Q") != 0;
            if (!added) OniMoono.Engine.EngineLog.Engine("window: the window delegate has its own full-screen presentation options; the menu bar and Dock follow the system's");
        }

        /// The collection behavior Klei's window has: FullScreenPrimary alone (GLFW's resizable
        /// window adds Managed, which a normal-level window has anyway).
        internal static ulong Behavior(ulong behavior) => behavior & ~(Managed | FullScreenAuxiliary | FullScreenNone) | FullScreenPrimary;

        /// The presentation options of a Space: the proposal (the system's, FullScreen with the
        /// Dock and menu bar hidden until the pointer reaches them), or with HIDE both hidden for good.
        internal static ulong Presentation(ulong proposed, bool hide)
            => hide ? proposed & ~(AutoHideDock | AutoHideMenuBar) | HideDock | HideMenuBar | PresentationFullScreen : proposed;

        [UnmanagedCallersOnly]
        static nuint WillUseFullScreenPresentationOptions(nint self, nint sel, nint window, nuint proposed) => (nuint)Presentation(proposed, hideAll);

        /// Into a Space (HIDE: the menu bar and Dock hidden for good), or out of one (false), as
        /// asked; a window already in one changes its presentation options in place. AppKit
        /// animates the change after this returns; the window's size changes come as GLFW events.
        public static void Set(nint window, bool fullScreen, bool hide = false)
        {
            if (window == 0) return;
            bool inSpace = IsFullScreen(window);
            hideAll = fullScreen && hide;
            if (inSpace && fullScreen)
            {
                var app = ObjC.Send(ObjC.Class("NSApplication"), ObjC.Sel("sharedApplication"));
                ulong now = ObjC.SendU64(app, ObjC.Sel("presentationOptions"));
                ulong wanted = Presentation(now & ~(HideDock | HideMenuBar) | AutoHideDock | AutoHideMenuBar, hide);
                if (wanted != now) ObjC.Call(app, ObjC.Sel("setPresentationOptions:"), (nint)wanted);
                return;
            }
            if (inSpace != fullScreen) ObjC.Call(window, ObjC.Sel("toggleFullScreen:"), 0);
        }

        /// The Space the user enters next (the green button) keeps the system's presentation options.
        public static void SystemOptions() => hideAll = false;

        [OniMoono.Desktop.D3d11.NotNative("the Objective-C runtime (macOS), outside the Windows SDK headers the check compiles against")]
        static readonly delegate* unmanaged<nint, nint, nint, byte*, byte> classAddMethodPtr = OperatingSystem.IsMacOS()
            ? (delegate* unmanaged<nint, nint, nint, byte*, byte>)NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libobjc.A.dylib"), "class_addMethod")
            : null;

        static byte classAddMethod(nint cls, nint sel, nint imp, string types)
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(types + "\0");
            fixed (byte* p = bytes) return classAddMethodPtr(cls, sel, imp, p);
        }
    }
}
