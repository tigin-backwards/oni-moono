using System;
using System.Runtime.InteropServices;
using OniMoono.Desktop.Metal;

namespace OniMoono.Desktop
{
    /// GLFW's content view on macOS (GLFWContentView), with some of its methods run through ours
    /// first, for what Klei's Mac player does that GLFW's Cocoa backend does not
    /// (docs/research/macos-metal.md §25, measured against the original on the runner and on an
    /// M2 Mac):
    ///
    /// - scrollWheel: notes whether the event has precise (pixel) deltas, for which Unity's player
    ///   reports half GLFW's offset.
    /// - Keys and the input method, as Unity's player: while a text field asks for it
    ///   (Input.imeCompositionMode On, ImeInput.WantedNow), keys go to the input method. Its
    ///   marked text is Input.compositionString (the field shows it underlined), committed text
    ///   is typed, and its candidate window goes to Input.compositionCursorPos, the field's
    ///   caret (GLFW keeps the marked text to itself and puts the window at the view's bottom
    ///   left). Every key is a key down (Input.GetKeyDown); an editing key pressed while the
    ///   input method composes (Backspace, Return, Escape, the arrows...) has no IMGUI event, so
    ///   the field does not also act on it, and Escape drops the composition. Outside a text
    ///   field the input method never sees the keys: each types its event's characters (Korean
    ///   2-Set's G key types ㅎ, Option+U nothing and the U after it "u"), and a composition
    ///   left when the field lets go is dropped (its candidate window stays on screen, as in
    ///   Unity's player).
    ///
    /// The class's methods are replaced once, for the process (the player has one window).
    internal static unsafe class MacContentView
    {
        const string LibObjc = "/usr/lib/libobjc.A.dylib";

        /// What the hooks read and report: the platform's, or a test's.
        internal interface ISink
        {
            /// Whether keys go to the input method now (a text field asks for it).
            bool Wanted { get; }
            /// The text the input method composes; "" when the composition ended.
            void Composed(string text);
            /// Where the candidate window goes: the caret, in the view's points from its bottom left.
            (double x, double y) Caret(nint view);
            void Failed(Exception e);
        }

        static ISink sink;
        static nint interpret, scrollWheel, keyDown, setMarked, unmark, insert, firstRect;
        /// The view whose hooks run (the window's content view).
        static nint view;
        /// While our keyDown: runs GLFW's for Escape ending a composition: GLFW's
        /// interpretKeyEvents: call is skipped.
        static bool skipInterpret;
        const ushort Escape = 0x35;

        /// Whether the key GLFW reports now is one the input method took: a key down for
        /// Input.GetKey, no IMGUI event. Read in GLFW's key callback.
        public static bool KeyTakenByInputMethod { get; private set; }

        /// Whether the scroll event GLFW reports now has precise (pixel) deltas: a trackpad's or a
        /// Magic Mouse's. Set by the view's scrollWheel: around GLFW's.
        public static bool ScrollPrecise { get; private set; }

        /// The composition the input method has (what `Composed` was last told).
        static string composition = "";

        [StructLayout(LayoutKind.Sequential)]
        internal struct NSRange
        {
            public nuint Location, Length;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NSRect
        {
            public double X, Y, Width, Height;
        }

        /// The hooks installed on VIEW's class: scrollWheel: always, the keys' and the input
        /// method's when SINK is given. Once for the process.
        public static void Install(nint view, ISink keys, Action<Exception> failed)
        {
            sink = keys ?? new NoKeys(failed);
            if (scrollWheel != 0 || view == 0) return;
            MacContentView.view = view;
            var lib = NativeLibrary.Load(LibObjc);
            var getMethod = (delegate* unmanaged<nint, nint, nint>)NativeLibrary.GetExport(lib, "class_getInstanceMethod");
            var getImp = (delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(lib, "method_getImplementation");
            var types = (delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(lib, "method_getTypeEncoding");
            var addMethod = (delegate* unmanaged<nint, nint, nint, nint, byte>)NativeLibrary.GetExport(lib, "class_addMethod");
            var setImp = (delegate* unmanaged<nint, nint, nint>)NativeLibrary.GetExport(lib, "method_setImplementation");
            nint cls = ObjC.ClassOf(view);
            // GLFW's method replaced; one GLFW's view inherits (NSResponder's interpretKeyEvents:)
            // overridden in GLFW's class only, the inherited one called from ours.
            nint Swap(string selector, nint ours)
            {
                nint sel = ObjC.Sel(selector);
                nint method = getMethod(cls, sel);
                if (method == 0) return 0;
                nint inherited = getImp(method);
                return addMethod(cls, sel, ours, types(method)) != 0 ? inherited : setImp(method, ours);
            }
            scrollWheel = Swap("scrollWheel:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScrollWheel);
            if (keys == null) return;
            keyDown = Swap("keyDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&KeyDown);
            interpret = Swap("interpretKeyEvents:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&InterpretKeyEvents);
            setMarked = Swap("setMarkedText:selectedRange:replacementRange:", (nint)(delegate* unmanaged<nint, nint, nint, NSRange, NSRange, void>)&SetMarkedText);
            unmark = Swap("unmarkText", (nint)(delegate* unmanaged<nint, nint, void>)&UnmarkText);
            insert = Swap("insertText:replacementRange:", (nint)(delegate* unmanaged<nint, nint, nint, NSRange, void>)&InsertText);
            firstRect = Swap("firstRectForCharacterRange:actualRange:", (nint)(delegate* unmanaged<nint, nint, NSRange, NSRange*, NSRect>)&FirstRect);
        }

        /// Once a frame, before the events are read: a composition left when the field let go
        /// (the mode no longer On) is dropped, its candidate window closed.
        public static void Apply()
        {
            if (view == 0 || composition.Length == 0 || sink == null || sink.Wanted) return;
            try { Discard(view); }
            catch (Exception e) { sink.Failed(e); }
        }

        static void Discard(nint self)
        {
            nint context = ObjC.Send(self, ObjC.Sel("inputContext"));
            if (context != 0) ObjC.Call(context, ObjC.Sel("discardMarkedText"));
            if (unmark != 0) ((delegate* unmanaged<nint, nint, void>)unmark)(self, ObjC.Sel("unmarkText"));
            Compose("");
        }

        static void Compose(string text)
        {
            if (composition == text) return;
            composition = text;
            sink?.Composed(text);
        }

        /// The scroll offset Unity's Mac player reports for GLFW's: GLFW scales a precise event's
        /// pixels by 0.1, Unity's player by 0.05 (measured: 3 pixels give 0.15, a wheel line 1).
        internal static (double x, double y) UnityScroll(double x, double y, bool precise) => precise ? (x * 0.5, y * 0.5) : (x, y);

        /// Whether a key (its virtual key code) is an editing key, the input method's while it
        /// composes: Return, Tab, Backspace, Escape, Forward Delete, Home, End, Page Up and Down,
        /// the arrows, the keypad's Enter.
        internal static bool EditingKey(ushort keyCode) => keyCode is 0x24 or 0x30 or 0x33 or 0x35 or 0x4C or 0x73 or 0x74 or 0x75 or 0x77 or 0x79 or 0x7B or 0x7C or 0x7D or 0x7E;

        /// Input.compositionCursorPos (rendered pixels, y down from the top) in the content view's
        /// points (y up from its bottom), kept inside the view: the field's caret, or the view's
        /// top left corner when no field has set it (Unity leaves it at 1.2e29).
        internal static (double x, double y) CaretInView((int x, int y) pixels, (int w, int h) rendering, (double w, double h) view)
        {
            if (rendering.w <= 0 || rendering.h <= 0) return (0, view.h);
            double x = Math.Clamp(pixels.x * view.w / rendering.w, 0, view.w);
            double y = Math.Clamp(pixels.y * view.h / rendering.h, 0, view.h);
            return (x, view.h - y);
        }

        [UnmanagedCallersOnly]
        static void ScrollWheel(nint self, nint cmd, nint evt)
        {
            try { ScrollPrecise = evt != 0 && ObjC.SendBool(evt, ObjC.Sel("hasPreciseScrollingDeltas")); }
            catch (Exception e) { sink?.Failed(e); }
            ((delegate* unmanaged<nint, nint, nint, void>)scrollWheel)(self, cmd, evt);
            ScrollPrecise = false;
        }

        /// GLFW's keyDown: reports the key, then interprets it. An editing key pressed while the
        /// input method composes is the input method's: a key down without IMGUI events (the
        /// field would act on it too), and Escape drops the composition without the input method.
        [UnmanagedCallersOnly]
        static void KeyDown(nint self, nint cmd, nint evt)
        {
            try
            {
                ushort keyCode = (ushort)ObjC.SendU(evt, ObjC.Sel("keyCode"));
                if (composition.Length > 0 && EditingKey(keyCode) && sink.Wanted)
                {
                    KeyTakenByInputMethod = true;
                    if (keyCode == Escape)
                    {
                        Discard(self);
                        skipInterpret = true;
                    }
                }
            }
            catch (Exception e) { sink.Failed(e); }
            try { ((delegate* unmanaged<nint, nint, nint, void>)keyDown)(self, cmd, evt); }
            finally
            {
                skipInterpret = false;
                KeyTakenByInputMethod = false;
            }
        }

        /// The input method's when a text field wants it; else each key event's characters
        /// typed through GLFW's insertText: (which drops control and function-key characters,
        /// and all with Command held), the input method never seeing the keys.
        [UnmanagedCallersOnly]
        static void InterpretKeyEvents(nint self, nint cmd, nint events)
        {
            if (skipInterpret) return;
            try
            {
                if (sink.Wanted)
                {
                    ((delegate* unmanaged<nint, nint, nint, void>)interpret)(self, cmd, events);
                    return;
                }
                if (composition.Length > 0) Discard(self);
                var none = new NSRange { Location = (nuint)nint.MaxValue, Length = 0 };
                nuint count = ObjC.SendU(events, ObjC.Sel("count"));
                for (nuint i = 0; i < count; i++)
                {
                    nint evt = ObjC.Index(events, (int)i);
                    nint characters = ObjC.Send(evt, ObjC.Sel("characters"));
                    if (characters == 0 || ObjC.SendU(characters, ObjC.Sel("length")) == 0) continue;
                    ((delegate* unmanaged<nint, nint, nint, NSRange, void>)ObjC.MsgSend)(self, ObjC.Sel("insertText:replacementRange:"), characters, none);
                }
            }
            catch (Exception e) { sink.Failed(e); }
        }

        /// An NSString's or NSAttributedString's characters.
        static string Text(nint text)
        {
            if (text == 0) return "";
            if (ObjC.SendBool(text, ObjC.Sel("isKindOfClass:"), ObjC.Class("NSAttributedString"))) text = ObjC.Send(text, ObjC.Sel("string"));
            return ObjC.String(text) ?? "";
        }

        [UnmanagedCallersOnly]
        static void SetMarkedText(nint self, nint cmd, nint text, NSRange selected, NSRange replacement)
        {
            ((delegate* unmanaged<nint, nint, nint, NSRange, NSRange, void>)setMarked)(self, cmd, text, selected, replacement);
            try { Compose(Text(text)); }
            catch (Exception e) { sink.Failed(e); }
        }

        [UnmanagedCallersOnly]
        static void UnmarkText(nint self, nint cmd)
        {
            ((delegate* unmanaged<nint, nint, void>)unmark)(self, cmd);
            try { Compose(""); }
            catch (Exception e) { sink.Failed(e); }
        }

        [UnmanagedCallersOnly]
        static void InsertText(nint self, nint cmd, nint text, NSRange replacement)
        {
            // The composition ends before its text is typed.
            try { Compose(""); }
            catch (Exception e) { sink.Failed(e); }
            ((delegate* unmanaged<nint, nint, nint, NSRange, void>)insert)(self, cmd, text, replacement);
        }

        /// The rectangle, in screen coordinates, the input method puts its candidate window at:
        /// the field's caret (GLFW's is the view's bottom left corner).
        [UnmanagedCallersOnly]
        static NSRect FirstRect(nint self, nint cmd, NSRange range, NSRange* actual)
        {
            var glfw = ((delegate* unmanaged<nint, nint, NSRange, NSRange*, NSRect>)firstRect)(self, cmd, range, actual);
            try
            {
                var (x, y) = sink.Caret(self);
                var inView = new NSRect { X = x, Y = y };
                nint window = ObjC.Send(self, ObjC.Sel("window"));
                if (window == 0) return glfw;
                var inWindow = ((delegate* unmanaged<nint, nint, NSRect, nint, NSRect>)ObjC.MsgSend)(self, ObjC.Sel("convertRect:toView:"), inView, 0);
                return ((delegate* unmanaged<nint, nint, NSRect, NSRect>)ObjC.MsgSend)(window, ObjC.Sel("convertRectToScreen:"), inWindow);
            }
            catch (Exception e)
            {
                sink.Failed(e);
                return glfw;
            }
        }

        /// The view's bounds size, in points.
        internal static (double w, double h) BoundsSize(nint self)
        {
            var bounds = ((delegate* unmanaged<nint, nint, NSRect>)ObjC.MsgSend)(self, ObjC.Sel("bounds"));
            return (bounds.Width, bounds.Height);
        }

        /// GLFW's own text input (ONI_MAC_GLFW_TEXT_INPUT=1): only the scroll hook.
        sealed class NoKeys(Action<Exception> failed) : ISink
        {
            public bool Wanted => true;
            public void Composed(string text) { }
            public (double x, double y) Caret(nint view) => (0, 0);
            public void Failed(Exception e) => failed?.Invoke(e);
        }
    }

    /// A key's name in the current ASCII-capable keyboard layout (UCKeyTranslate on
    /// TISCopyCurrentASCIICapableKeyboardLayoutInputSource's: the selected layout, or with an
    /// input method selected the layout it types its letters with), which Unity's Mac player
    /// reports key codes by: Korean 2-Set's G key is KeyCode.G (its own layout gives ㅎ).
    internal static unsafe class MacKeyboardLayout
    {
        const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
        const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

        const ushort KeyActionDown = 0;
        const uint NoDeadKeys = 1; // kUCKeyTranslateNoDeadKeysMask

        const string NotInSdk = "Carbon and CoreFoundation (macOS), outside the Windows SDK headers the check compiles against";

        /// What KEYCODE types alone, a dead key's accent itself: the key's name.
        public static string Name(ushort keyCode)
        {
            nint source = TISCopyCurrentASCIICapableKeyboardLayoutInputSource();
            if (source == 0) return "";
            try
            {
                nint data = TISGetInputSourceProperty(source, UnicodeKeyLayoutData);
                if (data == 0) return "";
                char* chars = stackalloc char[8];
                nuint length = 0;
                uint state = 0;
                int status = UCKeyTranslate(CFDataGetBytePtr(data), keyCode, KeyActionDown, 0, LMGetKbdType(), NoDeadKeys, &state, 8, &length, chars);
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
