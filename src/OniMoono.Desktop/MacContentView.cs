using System;
using System.Runtime.InteropServices;
using OniMoono.Desktop.Metal;

namespace OniMoono.Desktop
{
    /// GLFW's content view on macOS (GLFWContentView), with some of its methods run through ours
    /// first: what Unity's Mac player does that GLFW's Cocoa backend does not
    /// (docs/research/macos-metal.md §20). The class's methods are replaced once, for the
    /// process (the player has one window); each replacement calls GLFW's own where GLFW's part
    /// still applies.
    internal static unsafe class MacContentView
    {
        const string LibObjc = "/usr/lib/libobjc.A.dylib";

        /// Where the hooks report: the window that installed them.
        internal interface ISink
        {
            /// Whether keys go through the input method now (ImeInput.WantedNow): a focused text
            /// field. Otherwise they type their own characters, as with Unity's player.
            bool Wanted();
            /// The text an input method is composing (NSTextInputClient's marked text), "" when
            /// the composition ended.
            void Composed(string text);
            /// Where the input method's candidate window goes: the field's caret, in the view's
            /// points from its bottom left.
            (double x, double y, double height) Caret();
            void Failed(Exception e);
        }

        static ISink sink;
        static nint setMarked, unmark, insert, firstRect, interpret, scrollWheel;

        /// Whether the scroll event GLFW reports now has precise (pixel) deltas: a trackpad's or a
        /// Magic Mouse's. Set by the view's scrollWheel: before GLFW's runs.
        public static bool ScrollPrecise { get; private set; }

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

        /// The hooks installed on VIEW's class, reporting to SINK: scrollWheel: always, the text
        /// input methods when TEXT. Once for the process.
        public static void Install(nint view, ISink to, bool text)
        {
            sink = to;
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
            if (!text) return;
            setMarked = Swap("setMarkedText:selectedRange:replacementRange:", (nint)(delegate* unmanaged<nint, nint, nint, NSRange, NSRange, void>)&SetMarkedText);
            unmark = Swap("unmarkText", (nint)(delegate* unmanaged<nint, nint, void>)&UnmarkText);
            insert = Swap("insertText:replacementRange:", (nint)(delegate* unmanaged<nint, nint, nint, NSRange, void>)&InsertText);
            firstRect = Swap("firstRectForCharacterRange:actualRange:", (nint)(delegate* unmanaged<nint, nint, NSRange, NSRange*, NSRect>)&FirstRect);
            interpret = Swap("interpretKeyEvents:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&InterpretKeyEvents);
        }

        /// The scroll offset Unity's Mac player reports for GLFW's: GLFW scales a precise event's
        /// pixels by 0.1, Unity's player by 0.05 (measured: 3 pixels give 0.15, a wheel line 1).
        internal static (double x, double y) UnityScroll(double x, double y, bool precise) => precise ? (x * 0.5, y * 0.5) : (x, y);

        [UnmanagedCallersOnly]
        static void ScrollWheel(nint self, nint cmd, nint evt)
        {
            try { ScrollPrecise = evt != 0 && ObjC.SendBool(evt, ObjC.Sel("hasPreciseScrollingDeltas")); }
            catch (Exception e) { sink?.Failed(e); }
            ((delegate* unmanaged<nint, nint, nint, void>)scrollWheel)(self, cmd, evt);
            ScrollPrecise = false;
        }

        /// Keys through the input method only while a text field wants it: otherwise, as Unity's
        /// player does (measured with Korean 2-Set outside a field: G and K type "gk", no
        /// composition), each key types its own characters, and a composition left is dropped.
        [UnmanagedCallersOnly]
        static void InterpretKeyEvents(nint self, nint cmd, nint events)
        {
            bool wanted = true;
            try { wanted = sink?.Wanted() ?? true; }
            catch (Exception e) { sink?.Failed(e); }
            if (wanted)
            {
                ((delegate* unmanaged<nint, nint, nint, void>)interpret)(self, cmd, events);
                return;
            }
            try
            {
                if (ObjC.SendBool(self, ObjC.Sel("hasMarkedText")))
                {
                    nint context = ObjC.Send(self, ObjC.Sel("inputContext"));
                    if (context != 0) ObjC.Call(context, ObjC.Sel("discardMarkedText"));
                    ObjC.Call(self, ObjC.Sel("unmarkText"));
                }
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
            catch (Exception e) { sink?.Failed(e); }
        }

        /// Input.compositionCursorPos (rendered pixels, y down from the top) in the content view's
        /// points (y up from its bottom), kept inside the view: the field's caret, or the view's
        /// top left corner when no field has set it (Unity leaves it at 1.2e29).
        internal static (double x, double y) CaretInView((int x, int y) pixels, Brutal.Numerics.int2 rendering, Brutal.Numerics.int2 view)
        {
            if (rendering.X <= 0 || rendering.Y <= 0) return (0, view.Y);
            double x = Math.Clamp(pixels.x * (double)view.X / rendering.X, 0, view.X);
            double y = Math.Clamp(pixels.y * (double)view.Y / rendering.Y, 0, view.Y);
            return (x, view.Y - y);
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
            try { sink?.Composed(Text(text)); }
            catch (Exception e) { sink?.Failed(e); }
        }

        [UnmanagedCallersOnly]
        static void UnmarkText(nint self, nint cmd)
        {
            ((delegate* unmanaged<nint, nint, void>)unmark)(self, cmd);
            try { sink?.Composed(""); }
            catch (Exception e) { sink?.Failed(e); }
        }

        [UnmanagedCallersOnly]
        static void InsertText(nint self, nint cmd, nint text, NSRange replacement)
        {
            // The composition ends before its text is typed, as in Unity's player.
            try { sink?.Composed(""); }
            catch (Exception e) { sink?.Failed(e); }
            ((delegate* unmanaged<nint, nint, nint, NSRange, void>)insert)(self, cmd, text, replacement);
        }

        /// The rectangle, in screen coordinates, the input method puts its candidate window at:
        /// the field's caret (GLFW's is the window's bottom left corner).
        [UnmanagedCallersOnly]
        static NSRect FirstRect(nint self, nint cmd, NSRange range, NSRange* actual)
        {
            var glfw = ((delegate* unmanaged<nint, nint, NSRange, NSRange*, NSRect>)firstRect)(self, cmd, range, actual);
            try
            {
                if (sink == null) return glfw;
                var (x, y, height) = sink.Caret();
                var inView = new NSRect { X = x, Y = y, Width = 0, Height = height };
                nint window = ObjC.Send(self, ObjC.Sel("window"));
                var inWindow = ((delegate* unmanaged<nint, nint, NSRect, nint, NSRect>)ObjC.MsgSend)(self, ObjC.Sel("convertRect:toView:"), inView, 0);
                return ((delegate* unmanaged<nint, nint, NSRect, NSRect>)ObjC.MsgSend)(window, ObjC.Sel("convertRectToScreen:"), inWindow);
            }
            catch (Exception e)
            {
                sink?.Failed(e);
                return glfw;
            }
        }
    }
}
