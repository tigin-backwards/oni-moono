using System;
using System.Runtime.InteropServices;

namespace OniMoono.Desktop
{
    /// The C library's character set on Linux. The X server's input methods (Fcitx, IBus) hand over
    /// typed text through it: with "C", which is what a language that isn't installed leaves,
    /// their window opens and the text chosen in it is lost (#220).
    [D3d11.NotNative("the C library's locale functions (Linux), outside the Windows SDK headers the check compiles against")]
    internal static class LinuxLocale
    {
        const int LC_CTYPE = 0, CODESET = 14;   // glibc's locale.h and langinfo.h

        [DllImport("libc")] static extern nint setlocale(int category, [MarshalAs(UnmanagedType.LPUTF8Str)] string locale);
        [DllImport("libc")] static extern nint nl_langinfo(int item);

        /// The user's locale when it is a UTF-8 one, else one that is, before GLFW opens the
        /// input method (it takes the locale as it finds it, unless it is "C").
        public static void UseUtf8() => UseUtf8(name => setlocale(LC_CTYPE, name) != 0, () => Marshal.PtrToStringUTF8(nl_langinfo(CODESET)));

        internal static void UseUtf8(Func<string, bool> set, Func<string> charset)
        {
            foreach (var name in new[] { "", "C.UTF-8", "en_US.UTF-8" })
                if (set(name) && charset() == "UTF-8") return;
        }
    }
}
