using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;

namespace OniMoono.Engine.Platform
{
    /// What a value of Unity's Mac PlayerPrefs is, as a property list holds it: ints as
    /// integers, floats as 4-byte reals, strings as strings (ASCII or UTF-16, as CoreFoundation
    /// stores any string). Unity's Mac player keeps them in the user defaults of the bundle
    /// identifier (~/Library/Preferences/unity.Klei.Oxygen Not Included.plist), through
    /// NSUserDefaults' setInteger, setFloat and setObject; the original's file on macOS 26 has
    /// those types, and each player reads the other's values exactly (docs/research/macos-metal.md
    /// §11). Read leniently: a string stored as data (UTF-8 bytes) and a boolean (1 or 0) are read
    /// too.
    internal static class MacPrefsValues
    {
        /// The entry for a property-list value: long, double, string, byte[] or bool; null for
        /// any other (a date, an array, a dictionary: not PlayerPrefs).
        public static PrefsEntry? Decode(object value) => value switch
        {
            long l when l is >= int.MinValue and <= int.MaxValue => new PrefsEntry(PrefsKind.Int, (int)l),
            long l => new PrefsEntry(PrefsKind.Float, (float)l),
            double d => new PrefsEntry(PrefsKind.Float, (float)d),
            string s => new PrefsEntry(PrefsKind.String, s),
            byte[] b => new PrefsEntry(PrefsKind.String, Encoding.UTF8.GetString(b)),
            bool b => new PrefsEntry(PrefsKind.Int, b ? 1 : 0),
            _ => null,
        };

        /// The property-list value an entry is written as: long, float (a 4-byte real, as
        /// NSUserDefaults' setFloat stores it) or string.
        public static object Encode(PrefsEntry entry) => entry.Kind switch
        {
            PrefsKind.Int => (long)(int)entry.Value,
            PrefsKind.Float => (float)entry.Value,
            _ => (string)entry.Value,
        };
    }

    /// PlayerPrefs in an XML property list file: the store of a test run's home on macOS
    /// (~/Library/Preferences/<bundle identifier>.plist under the run home), which must not reach
    /// the user's own defaults. The whole file is written at each save; values that are not
    /// PlayerPrefs are kept as read.
    internal sealed class PlistPrefsStore : PrefsStore
    {
        readonly string path;

        public PlistPrefsStore(string path) => this.path = path;

        public override void Load(Dictionary<string, PrefsEntry> entries, List<string> order)
        {
            if (!File.Exists(path)) return;
            try
            {
                var doc = new XmlDocument { XmlResolver = null };
                using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null }))
                    doc.Load(reader);
                var dict = doc.DocumentElement?["dict"];
                if (dict == null) return;
                string key = null;
                foreach (XmlNode node in dict.ChildNodes)
                {
                    if (node is not XmlElement element) continue;
                    if (element.Name == "key")
                    {
                        key = element.InnerText;
                        continue;
                    }
                    if (key == null) continue;
                    var entry = MacPrefsValues.Decode(Value(element)) ?? new PrefsEntry(PrefsKind.String, null);
                    if (!entries.ContainsKey(key)) order.Add(key);
                    entries[key] = entry with { Raw = element.OuterXml };
                    key = null;
                }
            }
            catch (XmlException e)
            {
                EngineLog.Engine($"PlayerPrefs: {path} could not be read ({e.Message}); starting empty");
            }
        }

        static object Value(XmlElement element)
        {
            var text = element.InnerText.Trim();
            switch (element.Name)
            {
                case "integer": return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l) ? l : null;
                case "real": return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;
                case "string": return element.InnerText;
                case "true": return true;
                case "false": return false;
                case "data":
                    try { return Convert.FromBase64String(string.Concat(text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))); }
                    catch (FormatException) { return null; }
                default: return null;
            }
        }

        /// One value's element: as read when it is unchanged (Raw), else as CFPreferences writes
        /// it (a double with the digits that read back the same).
        public static string Format(PrefsEntry entry)
        {
            if (entry.Raw != null) return entry.Raw;
            return MacPrefsValues.Encode(entry) switch
            {
                long l => $"<integer>{l.ToString(CultureInfo.InvariantCulture)}</integer>",
                float f => $"<real>{((double)f).ToString("R", CultureInfo.InvariantCulture)}</real>",
                var s => $"<string>{System.Security.SecurityElement.Escape((string)s)}</string>",
            };
        }

        public override void Save(Dictionary<string, PrefsEntry> entries, List<string> order, HashSet<string> changed, HashSet<string> deleted, bool cleared)
        {
            var text = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n")
                .Append("<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n")
                .Append("<plist version=\"1.0\">\n<dict>\n");
            foreach (var name in order)
            {
                var entry = entries[name];
                if (entry.Value == null && entry.Raw == null) continue;
                // A changed value is written anew, whatever was read.
                if (changed.Contains(name)) entry = entry with { Raw = null };
                text.Append("\t<key>").Append(System.Security.SecurityElement.Escape(name)).Append("</key>\n\t").Append(Format(entry)).Append('\n');
            }
            text.Append("</dict>\n</plist>\n");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
        }
    }

    /// Unity's Mac PlayerPrefs as the player keeps them: the user defaults of the bundle
    /// identifier, read and written through CFPreferences (the defaults daemon caches the
    /// file, so it is never written directly). A save writes only what changed, so values
    /// another process wrote in between stay.
    internal sealed class CFPreferencesStore : PrefsStore
    {
        readonly string domain;

        public CFPreferencesStore(string domain) => this.domain = domain;

        public string Describe() => $"user defaults {domain}";

        public override void Load(Dictionary<string, PrefsEntry> entries, List<string> order)
        {
            if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("PlayerPrefs: CFPreferences is macOS's");
            using var app = CF.String(domain);
            var keys = CF.CFPreferencesCopyKeyList(app.Handle, CF.CurrentUser, CF.AnyHost);
            if (keys == IntPtr.Zero) return;
            try
            {
                long count = CF.CFArrayGetCount(keys);
                var names = new List<string>();
                for (long i = 0; i < count; i++) names.Add(CF.ToString(CF.CFArrayGetValueAtIndex(keys, (nint)i)));
                names.Sort(StringComparer.Ordinal);
                foreach (var name in names)
                {
                    if (name == null) continue;
                    using var key = CF.String(name);
                    var value = CF.CFPreferencesCopyAppValue(key.Handle, app.Handle);
                    try
                    {
                        var entry = MacPrefsValues.Decode(CF.ToObject(value)) ?? new PrefsEntry(PrefsKind.String, null);
                        if (!entries.ContainsKey(name)) order.Add(name);
                        entries[name] = entry;
                    }
                    finally
                    {
                        if (value != IntPtr.Zero) CF.CFRelease(value);
                    }
                }
            }
            finally
            {
                CF.CFRelease(keys);
            }
        }

        public override void Save(Dictionary<string, PrefsEntry> entries, List<string> order, HashSet<string> changed, HashSet<string> deleted, bool cleared)
        {
            if (changed.Count == 0 && deleted.Count == 0 && !cleared) return;
            using var app = CF.String(domain);
            if (cleared)
            {
                var keys = CF.CFPreferencesCopyKeyList(app.Handle, CF.CurrentUser, CF.AnyHost);
                if (keys != IntPtr.Zero)
                {
                    try
                    {
                        long count = CF.CFArrayGetCount(keys);
                        for (long i = 0; i < count; i++)
                        {
                            var name = CF.ToString(CF.CFArrayGetValueAtIndex(keys, (nint)i));
                            if (name == null || entries.ContainsKey(name)) continue;
                            using var key = CF.String(name);
                            CF.CFPreferencesSetAppValue(key.Handle, IntPtr.Zero, app.Handle);
                        }
                    }
                    finally
                    {
                        CF.CFRelease(keys);
                    }
                }
            }
            foreach (var name in deleted)
            {
                using var key = CF.String(name);
                CF.CFPreferencesSetAppValue(key.Handle, IntPtr.Zero, app.Handle);
            }
            foreach (var name in changed)
            {
                if (!entries.TryGetValue(name, out var entry) || entry.Value == null) continue;
                using var key = CF.String(name);
                using var value = CF.FromObject(MacPrefsValues.Encode(entry));
                CF.CFPreferencesSetAppValue(key.Handle, value.Handle, app.Handle);
            }
            if (CF.CFPreferencesAppSynchronize(app.Handle) == 0) EngineLog.Engine($"PlayerPrefs: the user defaults {domain} could not be written");
        }

        /// The CoreFoundation calls the store makes.
        static class CF
        {
            const string Lib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
            const int NumberSInt64 = 4, NumberFloat32 = 5, NumberFloat64 = 6;

            [StructLayout(LayoutKind.Sequential)]
            struct Range
            {
                public nint Location, Length;
            }

            /// An owned CoreFoundation object, released at Dispose.
            public readonly struct Owned(IntPtr handle) : IDisposable
            {
                public IntPtr Handle { get; } = handle;
                public void Dispose()
                {
                    if (Handle != IntPtr.Zero) CFRelease(Handle);
                }
            }

            static IntPtr library;

            static IntPtr Constant(string name)
            {
                if (library == IntPtr.Zero) library = NativeLibrary.Load(Lib);
                return Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));
            }

            public static IntPtr CurrentUser => Constant("kCFPreferencesCurrentUser");
            public static IntPtr AnyHost => Constant("kCFPreferencesAnyHost");

            public static unsafe Owned String(string text)
            {
                fixed (char* p = text)
                    return new Owned(CFStringCreateWithCharacters(IntPtr.Zero, p, text.Length));
            }

            public static unsafe string ToString(IntPtr s)
            {
                if (s == IntPtr.Zero || CFGetTypeID(s) != CFStringGetTypeID()) return null;
                nint length = CFStringGetLength(s);
                var chars = new char[length];
                fixed (char* p = chars)
                    CFStringGetCharacters(s, new Range { Location = 0, Length = length }, p);
                return new string(chars);
            }

            /// A property-list value as long, double, string, byte[] or bool; null for others.
            public static unsafe object ToObject(IntPtr value)
            {
                if (value == IntPtr.Zero) return null;
                nuint type = CFGetTypeID(value);
                if (type == CFStringGetTypeID()) return ToString(value);
                if (type == CFBooleanGetTypeID()) return CFBooleanGetValue(value) != 0;
                if (type == CFNumberGetTypeID())
                {
                    if (CFNumberIsFloatType(value) != 0)
                    {
                        double d;
                        return CFNumberGetValue(value, NumberFloat64, &d) != 0 ? d : null;
                    }
                    long l;
                    return CFNumberGetValue(value, NumberSInt64, &l) != 0 ? l : null;
                }
                if (type == CFDataGetTypeID())
                {
                    var bytes = new byte[CFDataGetLength(value)];
                    Marshal.Copy(CFDataGetBytePtr(value), bytes, 0, bytes.Length);
                    return bytes;
                }
                return null;
            }

            public static unsafe Owned FromObject(object value)
            {
                switch (value)
                {
                    case long l:
                        return new Owned(CFNumberCreate(IntPtr.Zero, NumberSInt64, &l));
                    case float f:
                        return new Owned(CFNumberCreate(IntPtr.Zero, NumberFloat32, &f));
                    case double d:
                        return new Owned(CFNumberCreate(IntPtr.Zero, NumberFloat64, &d));
                    default:
                        return String((string)value);
                }
            }

            [DllImport(Lib)] public static extern void CFRelease(IntPtr cf);
            [DllImport(Lib)] static extern nuint CFGetTypeID(IntPtr cf);
            [DllImport(Lib)] static extern nuint CFStringGetTypeID();
            [DllImport(Lib)] static extern nuint CFNumberGetTypeID();
            [DllImport(Lib)] static extern nuint CFBooleanGetTypeID();
            [DllImport(Lib)] static extern nuint CFDataGetTypeID();
            [DllImport(Lib)] static extern unsafe IntPtr CFStringCreateWithCharacters(IntPtr allocator, char* chars, nint length);
            [DllImport(Lib)] static extern nint CFStringGetLength(IntPtr s);
            [DllImport(Lib)] static extern unsafe void CFStringGetCharacters(IntPtr s, Range range, char* buffer);
            [DllImport(Lib)] static extern byte CFBooleanGetValue(IntPtr b);
            [DllImport(Lib)] static extern byte CFNumberIsFloatType(IntPtr n);
            [DllImport(Lib)] static extern unsafe byte CFNumberGetValue(IntPtr n, nint type, void* value);
            [DllImport(Lib)] static extern unsafe IntPtr CFNumberCreate(IntPtr allocator, nint type, void* value);
            [DllImport(Lib)] static extern nint CFDataGetLength(IntPtr d);
            [DllImport(Lib)] static extern IntPtr CFDataGetBytePtr(IntPtr d);
            [DllImport(Lib)] public static extern nint CFArrayGetCount(IntPtr a);
            [DllImport(Lib)] public static extern IntPtr CFArrayGetValueAtIndex(IntPtr a, nint index);
            [DllImport(Lib)] public static extern IntPtr CFPreferencesCopyKeyList(IntPtr app, IntPtr user, IntPtr host);
            [DllImport(Lib)] public static extern IntPtr CFPreferencesCopyAppValue(IntPtr key, IntPtr app);
            [DllImport(Lib)] public static extern void CFPreferencesSetAppValue(IntPtr key, IntPtr value, IntPtr app);
            [DllImport(Lib)] public static extern byte CFPreferencesAppSynchronize(IntPtr app);
        }
    }
}
