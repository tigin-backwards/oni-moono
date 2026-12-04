#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace OniMoono.Host.Sandbox
{
    /// TEST INFRASTRUCTURE (scripts/real-mac/prefs-sweep.sh), not part of the product: what the
    /// game sees of the user's preferences on macOS, logged as `prefs probe: NAME = VALUE` lines
    /// once the game runs, the same inside the sandbox and out, so a sweep compares the two
    /// (docs/SANDBOX-MACOS.md, "Preferences"). ONI_TEST_PREFS_PROBE=1 turns it on;
    /// ONI_TEST_PREFS_PROBE_SET=VALUE also stores VALUE in PlayerPrefs under MoonoPrefsProbe (and
    /// saves), which a later start reads back.
    [SupportedOSPlatform("macos")]
    internal static unsafe class TestPrefsProbeMac
    {
        const string ObjC = "/usr/lib/libobjc.A.dylib";
        const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";

        [DllImport(ObjC)] static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr argument);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern byte SendBool(IntPtr receiver, IntPtr selector);
        [DllImport(CoreFoundation)] static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string text, uint encoding);
        [DllImport(CoreFoundation)] static extern IntPtr CFPreferencesCopyAppValue(IntPtr key, IntPtr application);
        [DllImport(CoreFoundation)] static extern void CFRelease(IntPtr o);
        [DllImport(CoreFoundation)] static extern long CFArrayGetCount(IntPtr array);
        [DllImport(Carbon)] static extern IntPtr TISCopyCurrentKeyboardInputSource();
        [DllImport(Carbon)] static extern IntPtr TISGetInputSourceProperty(IntPtr source, IntPtr key);
        [DllImport(Carbon)] static extern IntPtr TISCreateInputSourceList(IntPtr properties, byte includeAllInstalled);

        public static void Start(Action<string> log)
        {
            if (Environment.GetEnvironmentVariable("ONI_TEST_PREFS_PROBE") != "1") return;
            var set = Environment.GetEnvironmentVariable("ONI_TEST_PREFS_PROBE_SET");
            Environment.SetEnvironmentVariable("ONI_TEST_PREFS_PROBE", null);
            Environment.SetEnvironmentVariable("ONI_TEST_PREFS_PROBE_SET", null);
            new Thread(() =>
            {
                Thread.Sleep(15_000);
                Run(log, set);
            }) { IsBackground = true, Name = "Prefs probe" }.Start();
        }

        static void Line(Action<string> log, string name, Func<string?> read)
        {
            string value;
            try { value = read() ?? "(none)"; }
            catch (Exception e) { value = $"(failed: {e.GetType().Name}: {e.Message})"; }
            log($"prefs probe: {name} = {value.Replace('\n', ' ')}");
        }

        static IntPtr Str(string s) => CFStringCreateWithCString(IntPtr.Zero, s, 0x08000100 /* UTF-8 */);

        static string? Describe(IntPtr o)
        {
            if (o == IntPtr.Zero) return null;
            var d = Send(o, sel_registerName("description"));
            return Marshal.PtrToStringUTF8(Send(d, sel_registerName("UTF8String")));
        }

        /// A preference as CFPreferences answers it for `domain` (the global domain:
        /// kCFPreferencesAnyApplication).
        static string? Pref(string domain, string key)
        {
            var k = Str(key);
            var d = Str(domain);
            var v = CFPreferencesCopyAppValue(k, d);
            CFRelease(k);
            CFRelease(d);
            if (v == IntPtr.Zero) return null;
            var text = Describe(v);
            CFRelease(v);
            return text;
        }

        static IntPtr Call(string cls, params string[] selectors)
        {
            var o = objc_getClass(cls);
            foreach (var s in selectors) o = o == IntPtr.Zero ? IntPtr.Zero : Send(o, sel_registerName(s));
            return o;
        }

        static void Run(Action<string> log, string? set)
        {
            const string Any = "kCFPreferencesAnyApplication";
            foreach (var key in new[] { "AppleLanguages", "AppleLocale", "AppleInterfaceStyle", "AppleAccentColor", "AppleHighlightColor", "AppleFontSmoothing", "AppleKeyboardUIMode" })
                Line(log, "global " + key, () => Pref(Any, key));
            foreach (var key in new[] { "reduceMotion", "increaseContrast", "reduceTransparency", "mouseDriverCursorSize", "differentiateWithoutColor" })
                Line(log, "universalaccess " + key, () => Pref("com.apple.universalaccess", key));
            Line(log, ".NET CurrentCulture", () => CultureInfo.CurrentCulture.Name);
            Line(log, ".NET CurrentUICulture", () => CultureInfo.CurrentUICulture.Name);
            Line(log, ".NET RegionInfo", () => RegionInfo.CurrentRegion.Name);
            Line(log, "Unity systemLanguage", () => UnityEngine.Application.systemLanguage.ToString());
            Line(log, "NSLocale current", () => Describe(Call("NSLocale", "currentLocale", "localeIdentifier")));
            Line(log, "NSLocale preferredLanguages", () => Describe(Call("NSLocale", "preferredLanguages")));
            Line(log, "NSApp effectiveAppearance", () => Describe(Call("NSApplication", "sharedApplication", "effectiveAppearance", "name")));
            Line(log, "NSColor controlAccentColor", () => Describe(Call("NSColor", "controlAccentColor")));
            var workspace = Call("NSWorkspace", "sharedWorkspace");
            foreach (var s in new[] { "accessibilityDisplayShouldReduceMotion", "accessibilityDisplayShouldIncreaseContrast", "accessibilityDisplayShouldReduceTransparency", "accessibilityDisplayShouldDifferentiateWithoutColor" })
                Line(log, "NSWorkspace " + s, () => SendBool(workspace, sel_registerName(s)) != 0 ? "yes" : "no");
            Line(log, "NSScreen colorSpace", () => Describe(Call("NSScreen", "mainScreen", "colorSpace", "localizedName")));
            Line(log, "input source current", () =>
            {
                var carbon = NativeLibrary.Load(Carbon);
                var idKey = *(IntPtr*)NativeLibrary.GetExport(carbon, "kTISPropertyInputSourceID");
                var source = TISCopyCurrentKeyboardInputSource();
                if (source == IntPtr.Zero) return null;
                var id = Describe(TISGetInputSourceProperty(source, idKey));
                CFRelease(source);
                return id;
            });
            Line(log, "input sources enabled", () =>
            {
                var list = TISCreateInputSourceList(IntPtr.Zero, 0);
                if (list == IntPtr.Zero) return null;
                var n = CFArrayGetCount(list);
                CFRelease(list);
                return n.ToString(CultureInfo.InvariantCulture);
            });
            Line(log, "PlayerPrefs MoonoPrefsProbe (before)", () => UnityEngine.PlayerPrefs.GetString("MoonoPrefsProbe", "(unset)"));
            if (set != null)
                Line(log, "PlayerPrefs MoonoPrefsProbe set", () =>
                {
                    UnityEngine.PlayerPrefs.SetString("MoonoPrefsProbe", set);
                    UnityEngine.PlayerPrefs.Save();
                    return set + " (saved)";
                });
            log("prefs probe: done");
        }
    }
}
