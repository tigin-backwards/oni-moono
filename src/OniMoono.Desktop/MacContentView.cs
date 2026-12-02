using System;
using System.Runtime.InteropServices;
using OniMoono.Desktop.Metal;

namespace OniMoono.Desktop
{
    /// GLFW's content view on macOS (GLFWContentView), with two of its methods run through ours
    /// first, for what Klei's Mac player does that GLFW's Cocoa backend does not
    /// (docs/research/macos-metal.md §22, measured against the original on the runner):
    ///
    /// - scrollWheel: notes whether the event has precise (pixel) deltas, for which Unity's player
    ///   reports half GLFW's offset.
    /// - interpretKeyEvents: skips the input method. Unity's Mac player takes no input method
    ///   input: with Korean 2-Set or Pinyin selected, in a text field or not, keys type the
    ///   characters of the ASCII-capable keyboard layout ("gksrmf", "nihao") and nothing is
    ///   composed. Ours types the same characters (UCKeyTranslate on that layout, dead keys
    ///   included) through GLFW's insertText:, and KeyboardLayout names keys by it.
    ///
    /// The class's methods are replaced once, for the process (the player has one window).
    internal static unsafe class MacContentView
    {
        const string LibObjc = "/usr/lib/libobjc.A.dylib";

        static Action<Exception> failed;
        static nint interpret, scrollWheel;

        /// Whether the scroll event GLFW reports now has precise (pixel) deltas: a trackpad's or a
        /// Magic Mouse's. Set by the view's scrollWheel: around GLFW's.
        public static bool ScrollPrecise { get; private set; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NSRange
        {
            public nuint Location, Length;
        }

        /// The hooks installed on VIEW's class: scrollWheel: always, interpretKeyEvents: when
        /// KEYS. What a hook throws goes to FAILED. Once for the process.
        public static void Install(nint view, bool keys, Action<Exception> failed)
        {
            MacContentView.failed = failed;
            if (scrollWheel != 0 || view == 0) return;
            var lib = NativeLibrary.Load(LibObjc);
            var getMethod = (delegate* unmanaged<nint, nint, nint>)NativeLibrary.GetExport(lib, "class_getInstanceMethod");
            var setImp = (delegate* unmanaged<nint, nint, nint>)NativeLibrary.GetExport(lib, "method_setImplementation");
            nint cls = ObjC.ClassOf(view);
            nint Swap(string selector, nint ours)
            {
                nint method = getMethod(cls, ObjC.Sel(selector));
                return method == 0 ? 0 : setImp(method, ours);
            }
            scrollWheel = Swap("scrollWheel:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScrollWheel);
            if (keys) interpret = Swap("interpretKeyEvents:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&InterpretKeyEvents);
        }

        /// The scroll offset Unity's Mac player reports for GLFW's: GLFW scales a precise event's
        /// pixels by 0.1, Unity's player by 0.05 (measured: 3 pixels give 0.15, a wheel line 1).
        internal static (double x, double y) UnityScroll(double x, double y, bool precise) => precise ? (x * 0.5, y * 0.5) : (x, y);

        [UnmanagedCallersOnly]
        static void ScrollWheel(nint self, nint cmd, nint evt)
        {
            try { ScrollPrecise = evt != 0 && ObjC.SendBool(evt, ObjC.Sel("hasPreciseScrollingDeltas")); }
            catch (Exception e) { failed?.Invoke(e); }
            ((delegate* unmanaged<nint, nint, nint, void>)scrollWheel)(self, cmd, evt);
            ScrollPrecise = false;
        }

        /// Each key event's characters from the keyboard layout, typed through GLFW's
        /// insertText: (which drops control and function-key characters, and all with Command
        /// held); the input method never sees the keys.
        [UnmanagedCallersOnly]
        static void InterpretKeyEvents(nint self, nint cmd, nint events)
        {
            try
            {
                var none = new NSRange { Location = (nuint)nint.MaxValue, Length = 0 };
                nuint count = ObjC.SendU(events, ObjC.Sel("count"));
                for (nuint i = 0; i < count; i++)
                {
                    nint evt = ObjC.Index(events, (int)i);
                    ushort keyCode = (ushort)ObjC.SendU(evt, ObjC.Sel("keyCode"));
                    ulong flags = ObjC.SendU64(evt, ObjC.Sel("modifierFlags"));
                    string text = MacKeyboardLayout.Type(keyCode, flags);
                    if (string.IsNullOrEmpty(text)) continue;
                    using var pool = ObjC.Pool();
                    ((delegate* unmanaged<nint, nint, nint, NSRange, void>)ObjC.MsgSend)(self, ObjC.Sel("insertText:replacementRange:"), ObjC.NSString(text), none);
                }
            }
            catch (Exception e) { failed?.Invoke(e); }
        }
    }

    /// What a key types in the current ASCII-capable keyboard layout (UCKeyTranslate on
    /// TISCopyCurrentASCIICapableKeyboardLayoutInputSource's: the selected layout, or with an
    /// input method selected the layout it types its letters with; Korean 2-Set's own layout
    /// gives jamo), a dead key's state kept for the next key.
    internal static unsafe class MacKeyboardLayout
    {
        const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
        const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

        // NSEventModifierFlags.
        internal const ulong CapsLock = 1 << 16, Shift = 1 << 17, Control = 1 << 18, Option = 1 << 19, Command = 1 << 20;
        // Carbon's modifier bits (Events.h), shifted right by 8 as UCKeyTranslate takes them.
        const uint CmdKey = 1 << 8, ShiftKey = 1 << 9, AlphaLock = 1 << 10, OptionKey = 1 << 11, ControlKey = 1 << 12;
        const ushort KeyActionDown = 0;
        const uint NoDeadKeys = 1; // kUCKeyTranslateNoDeadKeysMask

        const string NotInSdk = "Carbon and CoreFoundation (macOS), outside the Windows SDK headers the check compiles against";

        static uint deadKeyState;
        static nint lastLayout;

        /// UCKeyTranslate's modifierKeyState for an NSEvent's modifierFlags.
        internal static uint ModifierState(ulong flags)
        {
            uint carbon = 0;
            if ((flags & Shift) != 0) carbon |= ShiftKey;
            if ((flags & CapsLock) != 0) carbon |= AlphaLock;
            if ((flags & Option) != 0) carbon |= OptionKey;
            if ((flags & Control) != 0) carbon |= ControlKey;
            if ((flags & Command) != 0) carbon |= CmdKey;
            return (carbon >> 8) & 0xFF;
        }

        /// The characters KEYCODE types with FLAGS held; "" for a dead key (its accent waits for
        /// the next key) or none.
        public static string Type(ushort keyCode, ulong flags) => Translate(keyCode, ModifierState(flags), name: false);

        /// What KEYCODE types alone, a dead key's accent itself, without touching the dead-key state
        /// of the keys typed: the key's name.
        public static string Name(ushort keyCode) => Translate(keyCode, 0, name: true);

        static string Translate(ushort keyCode, uint modifiers, bool name)
        {
            nint source = TISCopyCurrentASCIICapableKeyboardLayoutInputSource();
            if (source == 0) return "";
            try
            {
                nint data = TISGetInputSourceProperty(source, UnicodeKeyLayoutData);
                if (data == 0) return "";
                nint layout = CFDataGetBytePtr(data);
                if (!name && layout != lastLayout)
                {
                    deadKeyState = 0;
                    lastLayout = layout;
                }
                char* chars = stackalloc char[8];
                nuint length = 0;
                uint state = name ? 0 : deadKeyState;
                int status = UCKeyTranslate(layout, keyCode, KeyActionDown, modifiers, LMGetKbdType(), name ? NoDeadKeys : 0, &state, 8, &length, chars);
                if (!name) deadKeyState = state;
                return status == 0 ? new string(chars, 0, (int)length) : "";
            }
            finally { CFRelease(source); }
        }

        static nint unicodeKeyLayoutData;

        static nint UnicodeKeyLayoutData
        {
            get
            {
                if (unicodeKeyLayoutData == 0)
                    unicodeKeyLayoutData = *(nint*)NativeLibrary.GetExport(NativeLibrary.Load(Carbon), "kTISPropertyUnicodeKeyLayoutData");
                return unicodeKeyLayoutData;
            }
        }

        [D3d11.NotNative(NotInSdk)]
        [DllImport(Carbon)]
        static extern nint TISCopyCurrentASCIICapableKeyboardLayoutInputSource();

        [D3d11.NotNative(NotInSdk)]
        [DllImport(Carbon)]
        static extern nint TISGetInputSourceProperty(nint source, nint key);

        [D3d11.NotNative(NotInSdk)]
        [DllImport(Carbon)]
        static extern byte LMGetKbdType();

        [D3d11.NotNative(NotInSdk)]
        [DllImport(Carbon)]
        static extern int UCKeyTranslate(nint layout, ushort keyCode, ushort action, uint modifierState, uint keyboardType, uint options, uint* deadKeyState, nuint maxLength, nuint* length, char* chars);

        [D3d11.NotNative(NotInSdk)]
        [DllImport(CoreFoundation)]
        static extern nint CFDataGetBytePtr(nint data);

        [D3d11.NotNative(NotInSdk)]
        [DllImport(CoreFoundation)]
        static extern void CFRelease(nint o);
    }
}
