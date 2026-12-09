#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using OniMoono.Host.Launch;
using Xunit;

namespace OniMoono.Tests
{
    /// The game's files checked at start (GameFiles): a complete install passes, one that lacks
    /// the data folder, an assembly start-up loads or one ScriptingAssemblies.json lists gets the
    /// message to verify the game's files in Steam, on the Windows and Linux layout and the
    /// macOS bundle.
    public sealed class GameFilesTests : IDisposable
    {
        readonly string game = Path.Combine(Path.GetTempPath(), "oni-game-files-" + Guid.NewGuid().ToString("N"));

        public GameFilesTests()
        {
            Directory.CreateDirectory(game);
            StartText.Use(null);
        }

        public void Dispose()
        {
            StartText.Use(null);
            Directory.Delete(game, true);
        }

        static readonly string[] listed = ["Assembly-CSharp-firstpass.dll", "Assembly-CSharp.dll", "Ionic.Zip.dll", "0Harmony.dll", "UnityEngine.CoreModule.dll"];

        /// A complete install's data folder under `dataDir`, its assemblies one byte each.
        static void Complete(string dataDir)
        {
            Directory.CreateDirectory(Path.Combine(dataDir, "Managed"));
            File.WriteAllText(Path.Combine(dataDir, "globalgamemanagers"), "x");
            File.WriteAllText(Path.Combine(dataDir, "ScriptingAssemblies.json"),
                "{\"names\":[" + string.Join(",", listed.Select(n => $"\"{n}\"")) + "],\"types\":[16,16,16,16,2]}");
            foreach (var name in listed) File.WriteAllText(Path.Combine(dataDir, "Managed", name), "x");
        }

        string Data => Path.Combine(game, "OxygenNotIncluded_Data");

        static string Managed(string name) => Path.Combine("OxygenNotIncluded_Data", "Managed", name);

        [Fact]
        public void ACompleteInstallPasses()
        {
            Complete(Data);
            Assert.Empty(GameFiles.Missing(game, mac: false));
            Assert.Null(GameFiles.Message(game, []));
        }

        /// The field crash: Managed/ without 0Harmony and Assembly-CSharp (the build the
        /// versioned install reads), which the host loaded later and crashed on.
        [Fact]
        public void MissingAssembliesAreNamed()
        {
            Complete(Data);
            File.Delete(Path.Combine(Data, "Managed", "0Harmony.dll"));
            File.Delete(Path.Combine(Data, "Managed", "Assembly-CSharp.dll"));
            Assert.Equal([Managed("Assembly-CSharp.dll"), Managed("0Harmony.dll")], GameFiles.Missing(game, mac: false));
        }

        /// One the listing names that Moono itself doesn't, and an empty file (a cut-off copy).
        [Fact]
        public void ListedAndEmptyAssembliesCount()
        {
            Complete(Data);
            File.Delete(Path.Combine(Data, "Managed", "Ionic.Zip.dll"));
            File.WriteAllText(Path.Combine(Data, "Managed", "Assembly-CSharp-firstpass.dll"), "");
            Assert.Equal([Managed("Assembly-CSharp-firstpass.dll"), Managed("Ionic.Zip.dll")], GameFiles.Missing(game, mac: false));
        }

        /// crashes#30: an assembly that exists but can't be opened to read (its permissions) is
        /// named, with the message, rather than a .NET exception as it loads. (Unix permissions
        /// here; the same exception on Windows.)
        [Fact]
        public void AssembliesThatCantBeReadAreNamed()
        {
            Complete(Data);
            Assert.Empty(GameFiles.Unreadable(game));
            if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
            var firstpass = Path.Combine(Data, "Managed", "Assembly-CSharp-firstpass.dll");
            File.SetUnixFileMode(firstpass, UnixFileMode.None);
            try
            {
                Assert.Equal([Managed("Assembly-CSharp-firstpass.dll")], GameFiles.Unreadable(game));
                Assert.Empty(GameFiles.Missing(game, mac: false));
                var message = GameFiles.UnreadableMessage(game, GameFiles.Unreadable(game))!;
                Assert.Contains(game, message);
                Assert.Contains(Managed("Assembly-CSharp-firstpass.dll"), message);
            }
            finally
            {
                File.SetUnixFileMode(firstpass, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }

        [Fact]
        public void NoListingOrAnUnreadableOneIsMissing()
        {
            Complete(Data);
            File.WriteAllText(Path.Combine(Data, "ScriptingAssemblies.json"), "{\"names\":");
            Assert.Equal([Path.Combine("OxygenNotIncluded_Data", "ScriptingAssemblies.json")], GameFiles.Missing(game, mac: false));
            File.Delete(Path.Combine(Data, "ScriptingAssemblies.json"));
            Assert.Equal([Path.Combine("OxygenNotIncluded_Data", "ScriptingAssemblies.json")], GameFiles.Missing(game, mac: false));
        }

        [Fact]
        public void NoDataFolderIsMissing()
        {
            Assert.Equal(["OxygenNotIncluded_Data"], GameFiles.Missing(game, mac: false));
            Assert.Equal(["OxygenNotIncluded.app"], GameFiles.Missing(game, mac: true));
        }

        /// Steam's Mac install: the folder holding OxygenNotIncluded.app, its data in Contents/Resources/Data.
        [Fact]
        public void TheMacBundleIsChecked()
        {
            var contents = Path.Combine(game, "OxygenNotIncluded.app", "Contents");
            Directory.CreateDirectory(contents);
            File.WriteAllText(Path.Combine(contents, "Info.plist"),
                "<?xml version=\"1.0\"?><plist version=\"1.0\"><dict><key>CFBundleIdentifier</key><string>unity.Klei.Oxygen Not Included</string></dict></plist>");
            var data = Path.Combine(contents, "Resources", "Data");
            Complete(data);
            Assert.Empty(GameFiles.Missing(game, mac: true));
            File.Delete(Path.Combine(data, "Managed", "0Harmony.dll"));
            Assert.Equal([Path.Combine("OxygenNotIncluded.app", "Contents", "Resources", "Data", "Managed", "0Harmony.dll")], GameFiles.Missing(game, mac: true));
        }

        [Fact]
        public void TheMessageNamesTheFolderTheFilesAndSteamsVerify()
        {
            var text = GameFiles.Message(game, [Managed("0Harmony.dll")])!;
            Assert.StartsWith($"Oxygen Not Included is missing files Moono needs. The game's folder:\n{game}\n\nMissing: {Managed("0Harmony.dll")}\n\n", text);
            Assert.Contains("right-click Oxygen Not Included → Properties → Installed Files → Verify integrity of game files.", text);
            Assert.Contains("--game", text);
            var many = Enumerable.Range(1, 7).Select(i => $"f{i}.dll").ToList();
            Assert.Contains("Missing: f1.dll, f2.dll, f3.dll, f4.dll, f5.dll, …\n", GameFiles.Message(game, many));
        }

        /// Every language the player ships has the message, with the folder and the files in it.
        [Fact]
        public void EveryTranslationHasTheMessage()
        {
            var po = Directory.GetFiles(Translations(), "*.po");
            Assert.NotEmpty(po);
            foreach (var path in po)
            {
                var strings = PoStrings.Read(File.ReadAllText(path));
                var text = StartText.Text(strings, StartText.GameFilesMissing, "GAMEDIR", "FILES");
                Assert.True(strings.ContainsKey(StartText.Prefix + StartText.GameFilesMissing), $"{Path.GetFileName(path)} lacks it");
                Assert.DoesNotContain("Oxygen Not Included is missing files", text);
                Assert.Contains("GAMEDIR", text);
                Assert.Contains("FILES", text);
                Assert.Contains("--game", text);
            }
        }

        static string Translations([CallerFilePath] string here = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "translations"));
    }
}
