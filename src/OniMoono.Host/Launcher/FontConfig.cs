#nullable enable
using System;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Launcher
{
    /// fontconfig, Linux's own lookup of the installed fonts. It knows where they are when
    /// /usr/share/fonts isn't the player's: in Steam's Linux container (the system's fonts are at
    /// /run/host/fonts there), on NixOS, and in the home folder.
    static unsafe class FontConfig
    {
        /// fontconfig's sans-serif font for a language (as it names them: zh-cn, ja, ko, ru), when
        /// that font has the language's letters; null otherwise, or without fontconfig. Face: the
        /// font's place in a collection.
        internal static (string Path, int Face)? Match(string language)
        {
            if (!NativeLibrary.TryLoad("libfontconfig.so.1", out nint fc)) return null;
            try
            {
                nint config = FcInitLoadConfigAndFonts();
                if (config == 0) return null;
                nint pattern = FcNameParse("sans-serif:lang=" + language), font = 0;
                try
                {
                    if (pattern == 0) return null;
                    FcConfigSubstitute(config, pattern, 0);
                    FcDefaultSubstitute(pattern);
                    font = FcFontMatch(config, pattern, out _);
                    // (Its best font may lack the language. The languages, the file: the font's own.)
                    if (font == 0 || FcPatternGetLangSet(font, "lang", 0, out nint languages) != 0 || FcLangSetHasLang(languages, language) > 1
                        || FcPatternGetBool(font, "scalable", 0, out int scalable) != 0 || scalable == 0
                        || FcPatternGetString(font, "file", 0, out nint file) != 0 || Marshal.PtrToStringUTF8(file) is not { } path) return null;
                    // (The high half: a variable font's named style.)
                    return (path, FcPatternGetInteger(font, "index", 0, out int index) == 0 ? index & 0xFFFF : 0);
                }
                finally
                {
                    if (font != 0) FcPatternDestroy(font);
                    if (pattern != 0) FcPatternDestroy(pattern);
                    FcConfigDestroy(config);
                }
            }
            catch (EntryPointNotFoundException) { return null; }
            finally { NativeLibrary.Free(fc); }
        }

        const string Lib = "libfontconfig.so.1";
        [DllImport(Lib)] static extern nint FcInitLoadConfigAndFonts();
        [DllImport(Lib)] static extern void FcConfigDestroy(nint config);
        [DllImport(Lib)] static extern nint FcNameParse([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(Lib)] static extern int FcConfigSubstitute(nint config, nint pattern, int kind);
        [DllImport(Lib)] static extern void FcDefaultSubstitute(nint pattern);
        [DllImport(Lib)] static extern nint FcFontMatch(nint config, nint pattern, out int result);
        [DllImport(Lib)] static extern void FcPatternDestroy(nint pattern);
        [DllImport(Lib)] static extern int FcPatternGetString(nint pattern, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int n, out nint value);
        [DllImport(Lib)] static extern int FcPatternGetInteger(nint pattern, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int n, out int value);
        [DllImport(Lib)] static extern int FcPatternGetBool(nint pattern, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int n, out int value);
        [DllImport(Lib)] static extern int FcPatternGetLangSet(nint pattern, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int n, out nint value);
        [DllImport(Lib)] static extern int FcLangSetHasLang(nint languages, [MarshalAs(UnmanagedType.LPUTF8Str)] string language);
    }
}
