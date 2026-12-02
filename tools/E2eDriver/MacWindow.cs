using System;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;

namespace E2eDriver
{
    /// mac.window: the player's NSWindows as AppKit has them (macOS only), for comparing ours with
    /// Klei's Mac player from inside each (docs/research/macos-metal.md §19.9): each window's
    /// style mask, collection behavior, level, frame and content layout rect (points, Cocoa's
    /// bottom-left origin), whether it is visible, key, zoomed and in a full-screen Space; the
    /// application's presentation options and menu bar (each item's key equivalent and action);
    /// the main screen's frame and visible frame.
    static class MacWindow
    {
        const string ObjC = "/usr/lib/libobjc.A.dylib";

        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public double X, Y, W, H; }

        [DllImport(ObjC)] static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr receiver, IntPtr selector, long index);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern long SendLong(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern byte SendBool(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern Rect SendRect(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC)] static extern IntPtr object_getClassName(IntPtr obj);
        [DllImport(ObjC)] static extern IntPtr sel_getName(IntPtr selector);

        static IntPtr S(string name) => sel_registerName(name);
        static string Text(IntPtr nsString) => nsString == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Send(nsString, S("UTF8String")));
        static JObject Json(Rect r) => new JObject { ["x"] = r.X, ["y"] = r.Y, ["w"] = r.W, ["h"] = r.H };

        public static JToken Read()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) throw new DriverError("mac.window is macOS only");
            var app = Send(objc_getClass("NSApplication"), S("sharedApplication"));
            var windows = Send(app, S("windows"));
            long count = SendLong(windows, S("count"));
            var list = new JArray();
            for (long i = 0; i < count; i++)
            {
                var w = Send(windows, S("objectAtIndex:"), i);
                ulong style = (ulong)SendLong(w, S("styleMask"));
                var frame = SendRect(w, S("frame"));
                var content = SendRect(w, S("contentLayoutRect"));
                list.Add(new JObject
                {
                    ["class"] = Marshal.PtrToStringUTF8(object_getClassName(w)),
                    ["number"] = SendLong(w, S("windowNumber")),
                    ["title"] = Text(Send(w, S("title"))),
                    ["styleMask"] = style,
                    ["fullScreen"] = (style & (1UL << 14)) != 0,
                    ["titled"] = (style & 1UL) != 0,
                    ["collectionBehavior"] = (ulong)SendLong(w, S("collectionBehavior")),
                    ["level"] = SendLong(w, S("level")),
                    ["frame"] = Json(frame),
                    ["contentLayout"] = Json(content),
                    ["titlebarHeight"] = frame.H - content.H,
                    ["visible"] = SendBool(w, S("isVisible")) != 0,
                    ["key"] = SendBool(w, S("isKeyWindow")) != 0,
                    ["zoomed"] = SendBool(w, S("isZoomed")) != 0,
                    ["miniaturized"] = SendBool(w, S("isMiniaturized")) != 0,
                    ["tabbingMode"] = SendLong(w, S("tabbingMode")),
                });
            }
            var menus = new JArray();
            var mainMenu = Send(app, S("mainMenu"));
            long top = mainMenu == IntPtr.Zero ? 0 : SendLong(mainMenu, S("numberOfItems"));
            for (long i = 0; i < top; i++)
            {
                var item = Send(mainMenu, S("itemAtIndex:"), i);
                var sub = Send(item, S("submenu"));
                var items = new JArray();
                long n = sub == IntPtr.Zero ? 0 : SendLong(sub, S("numberOfItems"));
                for (long j = 0; j < n; j++)
                {
                    var it = Send(sub, S("itemAtIndex:"), j);
                    if (SendBool(it, S("isSeparatorItem")) != 0) continue;
                    var action = Send(it, S("action"));
                    items.Add(new JObject
                    {
                        ["title"] = Text(Send(it, S("title"))),
                        ["key"] = Text(Send(it, S("keyEquivalent"))),
                        ["modifiers"] = SendLong(it, S("keyEquivalentModifierMask")),
                        ["action"] = action == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(sel_getName(action)),
                    });
                }
                menus.Add(new JObject { ["title"] = Text(Send(sub == IntPtr.Zero ? item : sub, S("title"))), ["items"] = items });
            }
            var screen = Send(objc_getClass("NSScreen"), S("mainScreen"));
            return new JObject
            {
                ["windows"] = list,
                ["presentationOptions"] = (ulong)SendLong(app, S("presentationOptions")),
                ["currentSystemPresentationOptions"] = (ulong)SendLong(app, S("currentSystemPresentationOptions")),
                ["active"] = SendBool(app, S("isActive")) != 0,
                ["menu"] = menus,
                ["screen"] = screen == IntPtr.Zero ? null : new JObject
                {
                    ["frame"] = Json(SendRect(screen, S("frame"))),
                    ["visibleFrame"] = Json(SendRect(screen, S("visibleFrame"))),
                },
            };
        }
    }
}
