using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OniMoono.Engine;
using OniMoono.Engine.Platform;
using Xunit;

namespace OniMoono.Tests
{
    // Unity's Mac PlayerPrefs: the property-list values, the plist file a test run's home holds,
    // and (on macOS) the user defaults through CFPreferences.
    public class MacPrefsStoreTests : IDisposable
    {
        readonly string root = Path.Combine(Path.GetTempPath(), "macprefs-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        static (Dictionary<string, PrefsEntry> Entries, List<string> Order) Load(PrefsStore store)
        {
            var entries = new Dictionary<string, PrefsEntry>(StringComparer.Ordinal);
            var order = new List<string>();
            store.Load(entries, order);
            return (entries, order);
        }

        static void SaveAll(PrefsStore store, Dictionary<string, PrefsEntry> entries, List<string> order, HashSet<string> deleted = null, bool cleared = false)
            => store.Save(entries, order, new HashSet<string>(order), deleted ?? new HashSet<string>(), cleared);

        [Fact]
        public void PropertyListValuesMapToPrefs()
        {
            Assert.Equal(new PrefsEntry(PrefsKind.Int, 1280), MacPrefsValues.Decode(1280L));
            Assert.Equal(new PrefsEntry(PrefsKind.Float, 0.25f), MacPrefsValues.Decode(0.25));
            Assert.Equal(new PrefsEntry(PrefsKind.String, "ü"), MacPrefsValues.Decode("ü"));
            Assert.Equal(new PrefsEntry(PrefsKind.String, "ab"), MacPrefsValues.Decode(new byte[] { 0x61, 0x62 }));
            Assert.Equal(new PrefsEntry(PrefsKind.Int, 1), MacPrefsValues.Decode(true));
            Assert.Null(MacPrefsValues.Decode(DateTime.UnixEpoch));
            Assert.Equal(7L, MacPrefsValues.Encode(new PrefsEntry(PrefsKind.Int, 7)));
            // A 4-byte real, as the original's setFloat stores it (real32 in its binary plist).
            Assert.Equal(0.1f, Assert.IsType<float>(MacPrefsValues.Encode(new PrefsEntry(PrefsKind.Float, 0.1f))));
            Assert.Equal("x", MacPrefsValues.Encode(new PrefsEntry(PrefsKind.String, "x")));
        }

        [Fact]
        public void APlistFileRoundTrips()
        {
            var path = Path.Combine(root, "Library", "Preferences", "unity.Klei.Oxygen Not Included.plist");
            var store = new PlistPrefsStore(path);
            Assert.Empty(Load(store).Entries);
            var entries = new Dictionary<string, PrefsEntry>(StringComparer.Ordinal)
            {
                ["Screenmanager Resolution Width"] = new(PrefsKind.Int, 1920),
                ["Volume"] = new(PrefsKind.Float, 0.1f),
                ["Name <&>"] = new(PrefsKind.String, "Mé & you"),
            };
            SaveAll(store, entries, entries.Keys.ToList());
            var text = File.ReadAllText(path);
            Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist", text);
            Assert.Contains("\t<key>Screenmanager Resolution Width</key>\n\t<integer>1920</integer>\n", text);
            Assert.Contains("\t<key>Volume</key>\n\t<real>0.10000000149011612</real>\n", text);
            Assert.Contains("\t<key>Name &lt;&amp;&gt;</key>\n\t<string>Mé &amp; you</string>\n", text);
            var (back, order) = Load(store);
            Assert.Equal(new[] { "Screenmanager Resolution Width", "Volume", "Name <&>" }, order);
            Assert.Equal(1920, back["Screenmanager Resolution Width"].Value);
            Assert.Equal(0.1f, back["Volume"].Value);
            Assert.Equal("Mé & you", back["Name <&>"].Value);
        }

        [Fact]
        public void APlistKeepsWhatIsNotAPref()
        {
            var path = Path.Combine(root, "p.plist");
            Directory.CreateDirectory(root);
            File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\">\n<dict>\n"
                + "\t<key>dates</key>\n\t<array><date>2026-11-30T00:00:00Z</date></array>\n"
                + "\t<key>data</key>\n\t<data>\n\tYWI=\n\t</data>\n"
                + "\t<key>flag</key>\n\t<true/>\n"
                + "\t<key>n</key>\n\t<integer>3</integer>\n</dict>\n</plist>\n");
            var store = new PlistPrefsStore(path);
            var (entries, order) = Load(store);
            Assert.Null(entries["dates"].Value);
            Assert.Equal("ab", entries["data"].Value);
            Assert.Equal(1, entries["flag"].Value);
            entries["n"] = new PrefsEntry(PrefsKind.Int, 4);
            store.Save(entries, order, new HashSet<string> { "n" }, new HashSet<string>(), false);
            var text = File.ReadAllText(path);
            Assert.Contains("<key>dates</key>\n\t<array><date>2026-11-30T00:00:00Z</date></array>", text);
            Assert.Contains("<key>flag</key>\n\t<true />", text);
            Assert.Contains("<key>n</key>\n\t<integer>4</integer>", text);
            Assert.Equal("ab", Load(store).Entries["data"].Value);
        }

        [Fact]
        public void MacRunsChooseTheirStore()
        {
            var (key, domain, plist) = (EngineConfig.PlayerPrefsRegistryKey, EngineConfig.PlayerPrefsDomain, EngineConfig.PlayerPrefsPlist);
            try
            {
                EngineConfig.PlayerPrefsRegistryKey = null;
                EngineConfig.PlayerPrefsDomain = null;
                EngineConfig.PlayerPrefsPlist = Path.Combine(root, "x.plist");
                Assert.IsType<PlistPrefsStore>(PrefsStore.ForConfig());
                EngineConfig.PlayerPrefsDomain = "unity.Klei.Oxygen Not Included";
                if (OperatingSystem.IsMacOS()) Assert.IsType<CFPreferencesStore>(PrefsStore.ForConfig());
                else Assert.IsType<PlistPrefsStore>(PrefsStore.ForConfig());
            }
            finally
            {
                (EngineConfig.PlayerPrefsRegistryKey, EngineConfig.PlayerPrefsDomain, EngineConfig.PlayerPrefsPlist) = (key, domain, plist);
            }
        }

        // The user defaults, on macOS only, in a domain of this test's alone (removed after).
        [Fact]
        public void MacUserDefaultsRoundTrip()
        {
            if (!OperatingSystem.IsMacOS()) Assert.Skip("macOS only (CFPreferences)");
            var domain = "com.onimoono.tests.prefs-" + Guid.NewGuid().ToString("N");
            var store = new CFPreferencesStore(domain);
            try
            {
                var entries = new Dictionary<string, PrefsEntry>(StringComparer.Ordinal)
                {
                    ["i"] = new(PrefsKind.Int, -7), ["f"] = new(PrefsKind.Float, 0.1f), ["s"] = new(PrefsKind.String, "ü"),
                };
                SaveAll(store, entries, entries.Keys.ToList());
                var (back, order) = Load(new CFPreferencesStore(domain));
                Assert.Equal(new[] { "f", "i", "s" }, order);
                Assert.Equal(-7, back["i"].Value);
                Assert.Equal(0.1f, back["f"].Value);
                Assert.Equal("ü", back["s"].Value);
                // DeleteAll, then one key: only that one is left.
                var after = new Dictionary<string, PrefsEntry>(StringComparer.Ordinal) { ["after"] = new(PrefsKind.Int, 1) };
                store.Save(after, after.Keys.ToList(), new HashSet<string> { "after" }, new HashSet<string>(), cleared: true);
                Assert.Equal(new[] { "after" }, Load(new CFPreferencesStore(domain)).Order);
            }
            finally
            {
                var none = new Dictionary<string, PrefsEntry>(StringComparer.Ordinal);
                store.Save(none, new List<string>(), new HashSet<string>(), new HashSet<string>(), cleared: true);
                var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Preferences", domain + ".plist");
                if (File.Exists(file)) File.Delete(file);
            }
        }
    }
}
