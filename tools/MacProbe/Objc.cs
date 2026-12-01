using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

// Objective-C messaging and the Metal structs passed by value, shared by tools/MacProbe and
// tools/MetalCheck (which links this file).
namespace MacProbe
{
    /// Objective-C messaging through objc_msgSend function pointers, as a Metal device in the
    /// player would do it (no bindings package).
    internal static unsafe class Objc
    {
        private const string LibObjc = "/usr/lib/libobjc.A.dylib";

        [DllImport(LibObjc)]
        private static extern IntPtr objc_getClass(string name);

        [DllImport(LibObjc)]
        private static extern IntPtr sel_registerName(string name);

        [DllImport(LibObjc)]
        internal static extern IntPtr objc_autoreleasePoolPush();

        [DllImport(LibObjc)]
        internal static extern void objc_autoreleasePoolPop(IntPtr pool);

        internal static readonly IntPtr Send = NativeLibrary.GetExport(NativeLibrary.Load(LibObjc), "objc_msgSend");
        private static readonly ConcurrentDictionary<string, IntPtr> selectors = new();

        internal static IntPtr Sel(string name) => selectors.GetOrAdd(name, static n => sel_registerName(n));

        internal static IntPtr Class(string name) => objc_getClass(name);
        internal static IntPtr Get(IntPtr o, string sel) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr>)Send)(o, Sel(sel));
        internal static IntPtr Get(IntPtr o, string sel, IntPtr a) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr>)Send)(o, Sel(sel), a);
        internal static IntPtr Get(IntPtr o, string sel, IntPtr a, IntPtr b) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr>)Send)(o, Sel(sel), a, b);
        internal static IntPtr Get(IntPtr o, string sel, IntPtr a, IntPtr b, IntPtr c) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr>)Send)(o, Sel(sel), a, b, c);
        internal static nuint U(IntPtr o, string sel) => ((delegate* unmanaged<IntPtr, IntPtr, nuint>)Send)(o, Sel(sel));
        internal static double D(IntPtr o, string sel) => ((delegate* unmanaged<IntPtr, IntPtr, double>)Send)(o, Sel(sel));
        internal static bool B(IntPtr o, string sel) => ((delegate* unmanaged<IntPtr, IntPtr, byte>)Send)(o, Sel(sel)) != 0;
        internal static bool B(IntPtr o, string sel, IntPtr a) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, byte>)Send)(o, Sel(sel), a) != 0;
        internal static void Set(IntPtr o, string sel, IntPtr a) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)Send)(o, Sel(sel), a);
        internal static void Set(IntPtr o, string sel, IntPtr a, IntPtr b) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, void>)Send)(o, Sel(sel), a, b);
        internal static void Set(IntPtr o, string sel, IntPtr a, IntPtr b, IntPtr c) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)Send)(o, Sel(sel), a, b, c);
        internal static void SetBool(IntPtr o, string sel, bool value) => ((delegate* unmanaged<IntPtr, IntPtr, byte, void>)Send)(o, Sel(sel), value ? (byte)1 : (byte)0);
        internal static void SetDouble(IntPtr o, string sel, double value) => ((delegate* unmanaged<IntPtr, IntPtr, double, void>)Send)(o, Sel(sel), value);
        internal static bool Responds(IntPtr o, string sel) => B(o, "respondsToSelector:", Sel(sel));
        internal static string Str(IntPtr nsString) => nsString == 0 ? "(nil)" : Marshal.PtrToStringUTF8(Get(nsString, "UTF8String")) ?? "";

        internal static IntPtr NSString(string s)
        {
            var utf8 = Marshal.StringToCoTaskMemUTF8(s);
            try { return Get(Class("NSString"), "stringWithUTF8String:", utf8); }
            finally { Marshal.FreeCoTaskMem(utf8); }
        }

        internal static string Error(IntPtr error) => error == 0 ? "(no NSError)" : Str(Get(error, "localizedDescription"));
        internal static IntPtr New(string cls) => Get(Class(cls), "new");
        internal static IntPtr Index(IntPtr array, int i) => Get(array, "objectAtIndexedSubscript:", i);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLOrigin
    {
        public nuint X, Y, Z;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLSize
    {
        public nuint Width, Height, Depth;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLRegion
    {
        public MTLOrigin Origin;
        public MTLSize Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLClearColor
    {
        public double R, G, B, A;
    }
}
