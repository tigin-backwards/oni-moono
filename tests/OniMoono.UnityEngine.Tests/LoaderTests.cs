#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using MoonoLoader;
using OniMoono.Host.Install;
using Xunit;

namespace OniMoono.Tests
{
    /// The Workshop item's loader mod (src/MoonoLoader): its Copy button's install, from a fake
    /// item laid out as scripts/workshop-item.py lays it out, is the one Moono's own installer
    /// reads (VersionedInstall); the install folder and the launch-option line are the ones
    /// Moono's installers use.
    public sealed class LoaderTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "oni-moono-loader-" + Guid.NewGuid().ToString("N"));
        string Item => Path.Combine(dir, "item");
        string Root => Path.Combine(dir, "versioned");

        public LoaderTests() => Directory.CreateDirectory(dir);
        public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

        /// The item's root: moono.json as workshop-item.py writes it, and the Linux player
        /// (the entry file, a library, a file in a folder) with its manifest; `name` another
        /// platform's player in its place (the Mac's, osx-arm64, with an arm64 Mach-O OniMoono).
        void FakeItem(string version = "2026.11.10.01-u60", string? tamper = null, string name = "linux-x64")
        {
            var platform = Path.Combine(Item, name);
            Directory.CreateDirectory(Path.Combine(platform, "player", "packages"));
            var manifest = $"oni-moono-{version}-{name}.SHA256SUMS";
            File.WriteAllText(Path.Combine(Item, "mod_info.yaml"), $"minimumSupportedBuild: 762230\nAPIVersion: 2\nversion: \"{version}\"\n");
            File.WriteAllText(Path.Combine(Item, "moono.json"), $$"""
                {
                  "workshopItem": "oni-moono",
                  "version": "{{version}}",
                  "tag": "v2026.11.10.01",
                  "branch": "u60",
                  "repository": "tigin-backwards/oni-moono",
                  "platforms": {
                    "windows-x64": {
                      "folder": "windows-x64",
                      "manifest": "oni-moono-{{version}}-windows-x64.SHA256SUMS",
                      "archive": "oni-moono-{{version}}-windows-x64.zip"
                    },
                    "{{name}}": {
                      "folder": "{{name}}",
                      "manifest": "{{manifest}}",
                      "archive": "oni-moono-{{version}}-{{name}}.tar.gz"
                    }
                  }
                }

                """);
            if (name.StartsWith("osx-", StringComparison.Ordinal))
            {
                byte[] host = [0xcf, 0xfa, 0xed, 0xfe, 0x0c, 0x00, 0x00, 0x01, .. System.Text.Encoding.ASCII.GetBytes(version)];
                File.WriteAllBytes(Path.Combine(platform, "player", "OniMoono"), host);
                // The app bundle the player hands over to, for Game Mode (build-native-host-mac.sh).
                var bundle = Path.Combine(platform, "player", "OniMoono.app", "Contents");
                Directory.CreateDirectory(Path.Combine(bundle, "MacOS"));
                File.WriteAllBytes(Path.Combine(bundle, "MacOS", "OniMoono"), host);
                File.WriteAllBytes(Path.Combine(bundle, "MacOS", "Restarter"), host);
                File.WriteAllText(Path.Combine(bundle, "Info.plist"), "<?xml version=\"1.0\"?>\n<plist/>\n");
                Directory.CreateDirectory(Path.Combine(bundle, "_CodeSignature"));
                File.WriteAllText(Path.Combine(bundle, "_CodeSignature", "CodeResources"), "<?xml version=\"1.0\"?>\n<plist/>\n");
            }
            else File.WriteAllText(Path.Combine(platform, "player", "OniMoono"), "#!/bin/sh\necho " + version + "\n");
            File.WriteAllText(Path.Combine(platform, "player", "OniMoono.dll"), "dll");
            File.WriteAllText(Path.Combine(platform, "player", "packages", "UnityEngine.UI.dll"), "ui");
            Directory.CreateDirectory(Path.Combine(platform, "player", "translations"));
            File.WriteAllText(Path.Combine(platform, "player", "translations", "zh.po"), "po");
            File.WriteAllText(Path.Combine(platform, "setup.sh"), "setup");
            var lines = Directory.GetFiles(platform, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(platform, f).Replace('\\', '/')).OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => $"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(platform, p))))}  {p}\n");
            File.WriteAllText(Path.Combine(Item, manifest), string.Concat(lines));
            if (tamper != null) File.WriteAllText(Path.Combine(platform, "player", tamper), "changed");
        }

        static Func<string, string?> Env(params (string Name, string Value)[] values) =>
            name => values.FirstOrDefault(v => v.Name == name).Value;

        [Fact]
        public void InstallFolderIsTheInstallersOne()
        {
            Assert.Equal("/set", ItemInstall.DefaultRoot("/any", false, Env(("ONI_MOONO_INSTALL_ROOT", "/set"), ("HOME", "/h")), ""));
            Assert.Equal(Path.Combine("C:\\Users\\a\\AppData\\Local", "oni-moono", "versioned"), ItemInstall.DefaultRoot("D:\\Steam\\item", true, Env(), "C:\\Users\\a\\AppData\\Local"));
            Assert.Equal("/h/.local/share/oni-moono/versioned", ItemInstall.DefaultRoot("/h/.local/share/Steam/steamapps/workshop/content/457140/1", false, Env(("HOME", "/h")), ""));
            Assert.Equal("/x/oni-moono/versioned", ItemInstall.DefaultRoot("/h/.steam/steam/item", false, Env(("HOME", "/h"), ("XDG_DATA_HOME", "/x")), ""));
            // A sandboxed Steam's own folder, as ci/workshop/OniMoono.sh picks it.
            Assert.Equal("/h/.var/app/com.valvesoftware.Steam/data/oni-moono/versioned",
                ItemInstall.DefaultRoot("/h/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/workshop/content/457140/1", false, Env(("HOME", "/h"), ("XDG_DATA_HOME", "/elsewhere")), ""));
            Assert.Equal("/h/snap/steam/common/oni-moono/versioned", ItemInstall.DefaultRoot("/h/snap/steam/common/.local/share/Steam/item", false, Env(("HOME", "/h")), ""));
        }

        [Fact]
        public void PlatformIsTheProcesssOwn()
        {
            Assert.Equal("osx-arm64", PlayerFiles.PlatformFolder(false, true, System.Runtime.InteropServices.Architecture.Arm64));
            Assert.Equal("osx-x64", PlayerFiles.PlatformFolder(false, true, System.Runtime.InteropServices.Architecture.X64));
            Assert.Equal("linux-x64", PlayerFiles.PlatformFolder(false, false, System.Runtime.InteropServices.Architecture.X64));
            Assert.Equal("windows-x64", PlayerFiles.PlatformFolder(true, false, System.Runtime.InteropServices.Architecture.X64));
            var expected = OperatingSystem.IsWindows() ? "windows-x64" : OperatingSystem.IsMacOS()
                ? (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "osx-arm64" : "osx-x64")
                : "linux-x64";
            Assert.Equal(expected, VersionedInstall.ThisPlatform);
            Assert.Equal("linux-x64", new ItemInstall(Item, Root, windows: false).Platform);
            Assert.Equal("windows-x64", new ItemInstall(Item, Root, windows: true).Platform);
        }

        [Fact]
        public void MacInstallFolderIsInApplicationSupport()
        {
            Assert.Equal("/Users/a/Library/Application Support/oni-moono/versioned",
                ItemInstall.DefaultRoot("/Users/a/Library/Application Support/Steam/steamapps/workshop/content/457140/1", false, Env(("HOME", "/Users/a")), "", mac: true));
            Assert.Equal("/set", ItemInstall.DefaultRoot("/any", false, Env(("ONI_MOONO_INSTALL_ROOT", "/set"), ("HOME", "/Users/a")), "", mac: true));
        }

        /// On a Mac the loader takes the item's osx-arm64 player: its Mach-O OniMoono and its app
        /// bundle's executable and Restarter made executable, the entry point the shell script (the SDK's apphost picks no version), and
        /// an item without a Mac player says so.
        [Fact]
        public void MacInstallTakesTheOsxArm64Player()
        {
            FakeItem(name: "osx-arm64");
            var executable = new List<string>();
            var install = new ItemInstall(Item, Root, windows: false, platform: "osx-arm64");
            Assert.Equal("Moono 2026.11.10.01-u60 installed in " + Root, install.Install(1, executable.Add));
            Assert.Contains(Path.Combine(Root, "player", ".incoming-2026.11.10.01-u60-1", "OniMoono"), executable);
            Assert.Equal(PlayerFiles.EntryScript, File.ReadAllText(Path.Combine(Root, "OniMoono")));
            Assert.True(PlayerFiles.IsExecutable(Path.Combine(Root, "player", "2026.11.10.01-u60", "OniMoono")));
            // The app bundle comes along, its executable and Restarter made executable (a Workshop
            // download need not keep their mode), its Info.plist and seal not.
            var incomingBundle = Path.Combine(Root, "player", ".incoming-2026.11.10.01-u60-1", "OniMoono.app", "Contents");
            Assert.Contains(Path.Combine(incomingBundle, "MacOS", "OniMoono"), executable);
            Assert.Contains(Path.Combine(incomingBundle, "MacOS", "Restarter"), executable);
            Assert.DoesNotContain(Path.Combine(incomingBundle, "Info.plist"), executable);
            Assert.DoesNotContain(Path.Combine(incomingBundle, "_CodeSignature", "CodeResources"), executable);
            var bundle = Path.Combine(Root, "player", "2026.11.10.01-u60", "OniMoono.app", "Contents");
            Assert.Equal(File.ReadAllBytes(Path.Combine(Root, "player", "2026.11.10.01-u60", "OniMoono")), File.ReadAllBytes(Path.Combine(bundle, "MacOS", "OniMoono")));
            Assert.True(File.Exists(Path.Combine(bundle, "Info.plist")));
            Assert.Empty(PlayerFiles.MissingFiles(Path.Combine(Root, "player", "2026.11.10.01-u60"))!);
            var linux = Assert.Throws<ItemInstall.Failure>(() => new ItemInstall(Item, Path.Combine(dir, "other"), windows: false).Install(2, null));
            Assert.Equal(ItemInstall.FailureKind.NoPlayer, linux.Kind);
        }

        /// The loader offers nothing where the version has no player: today's items on a Mac (no
        /// osx-arm64 folder), and a platform Moono builds none for; a damaged moono.json still
        /// shows the dialog, which says so.
        [Fact]
        public void NoPlayerForThePlatformOffersNothing()
        {
            FakeItem();
            Assert.True(ItemInstall.HasPlayerFor(Item, "linux-x64"));
            Assert.False(ItemInstall.HasPlayerFor(Item, "osx-arm64"));
            Assert.False(ItemInstall.HasPlayerFor(Item, "osx-x64"));
            Assert.False(ItemInstall.HasPlayerFor(Item, "linux-arm64"));
            File.WriteAllText(Path.Combine(Item, "moono.json"), "{");
            Assert.True(ItemInstall.HasPlayerFor(Item, "osx-arm64"));
            Directory.Delete(Item, true);
            FakeItem(name: "osx-arm64");
            Assert.True(ItemInstall.HasPlayerFor(Item, "osx-arm64"));
            Assert.False(ItemInstall.HasPlayerFor(Item, "linux-x64"));
        }

        /// Moono's own Mac executable (host_linux.c's macOS branches) is the entry point itself, as
        /// the Linux one is: a 64-bit Mach-O file exporting _moono_crash_install; the apphost isn't.
        [Fact]
        public void MacNativeHostIsTheEntryPoint()
        {
            var host = Path.Combine(dir, "host");
            File.WriteAllBytes(host, [0xcf, 0xfa, 0xed, 0xfe, 0x0c, 0x00, 0x00, 0x01, .. System.Text.Encoding.ASCII.GetBytes("\0_moono_crash_install\0")]);
            Assert.True(PlayerFiles.IsNativeLauncher(host));
            var apphost = Path.Combine(dir, "apphost");
            File.WriteAllBytes(apphost, [0xcf, 0xfa, 0xed, 0xfe, 0x0c, 0x00, 0x00, 0x01, 0, 0]);
            Assert.False(PlayerFiles.IsNativeLauncher(apphost));
            var version = Path.Combine(dir, "version");
            Directory.CreateDirectory(version);
            File.Copy(host, Path.Combine(version, "OniMoono"));
            Directory.CreateDirectory(Root);
            Assert.True(PlayerFiles.InstallLinuxEntry(Root, version, null));
            Assert.Equal(File.ReadAllBytes(host), File.ReadAllBytes(Path.Combine(Root, "OniMoono")));
        }

        /// The loader's install of a real item (scripts/workshop-item.py's layout of a release),
        /// as the game process on this machine makes it: ONI_MOONO_TEST_ITEM names the item and
        /// ONI_MOONO_TEST_ITEM_ROOT the install folder (.github/workflows/macos-package.yml, which
        /// then starts the entry point). Does nothing without them.
        [Fact]
        public void InstallsARealItem()
        {
            if (Environment.GetEnvironmentVariable("ONI_MOONO_TEST_ITEM") is not { Length: > 0 } item
                || Environment.GetEnvironmentVariable("ONI_MOONO_TEST_ITEM_ROOT") is not { Length: > 0 } root) return;
            bool windows = OperatingSystem.IsWindows();
            var install = new ItemInstall(item, root, windows, VersionedInstall.ThisPlatform);
            var done = install.Install(Environment.ProcessId, OperatingSystem.IsWindows() ? null : MakeExecutable);
            Assert.EndsWith(" in " + install.Root, done);
            Assert.True(File.Exists(install.EntryPath));
            Console.WriteLine($"loader install: {done}; launch option: {install.LaunchOption}");
        }

        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        static void MakeExecutable(string path) => File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101);

        [Fact]
        public void LaunchOptionStartsTheEntryPoint()
        {
            Assert.Equal($"\"{Root}/OniMoono\" -- %command%", new ItemInstall(Item, Root, windows: false).LaunchOption);
            Assert.EndsWith($"{Path.DirectorySeparatorChar}OniMoono.exe\" -- %command%", new ItemInstall(Item, Root, windows: true).LaunchOption);
        }

        [Fact]
        public void LongLinesAreShortenedInTheMiddle()
        {
            var line = "\"C:\\Users\\someone-with-a-long-name\\AppData\\Local\\oni-moono\\versioned\\OniMoono.exe\" -- %command%";
            Assert.Equal("\"…\\Local\\oni-moono\\versioned\\OniMoono.exe\" -- %command%", LoaderStrings.Shorten(line, 56));
            Assert.True(LoaderStrings.Shorten(line, 56).Length <= 56);
            Assert.Equal("\"/tmp/oni-moono/versioned/OniMoono\" -- %command%", LoaderStrings.Shorten("\"/tmp/oni-moono/versioned/OniMoono\" -- %command%", 56));
        }

        [Fact]
        public void StringsComeTranslatedWhenTheirPlaceholdersMatch()
        {
            var zh = new Dictionary<string, string>
            {
                [LoaderStrings.Prefix + LoaderStrings.Copy] = "安装并复制启动选项",
                [LoaderStrings.Prefix + LoaderStrings.Details] = "详细信息",
            };
            Assert.Equal("安装并复制启动选项", LoaderStrings.Text(zh, LoaderStrings.Copy));
            Assert.Equal("Installing…", LoaderStrings.Text(zh, LoaderStrings.Installing));
            Assert.Equal("Details: {0}", LoaderStrings.Text(zh, LoaderStrings.Details));
            Assert.Equal("Not now", LoaderStrings.Text(zh, LoaderStrings.NotNow));
            Assert.Equal("Play with Moono?", LoaderStrings.Text(null, LoaderStrings.Title));
        }

        [Fact]
        public void ItemRootOfAnArchivedVersion()
        {
            Assert.Equal(Item, ItemInstall.ItemRootOf(Item));
            Assert.Equal(Item, ItemInstall.ItemRootOf(Path.Combine(Item, "archived_versions", "u59")));
        }

        [Fact]
        public void ReadsMoonoJsonAsWorkshopItemPyWritesIt()
        {
            FakeItem();
            var info = ItemInstall.ReadInfo(Item, "linux-x64", out var problem);
            Assert.Null(problem);
            Assert.Equal("2026.11.10.01-u60", info!.Version);
            Assert.Equal("linux-x64", info.Folder);
            Assert.Equal("oni-moono-2026.11.10.01-u60-linux-x64.SHA256SUMS", info.Manifest);
            Assert.Null(ItemInstall.ReadInfo(Item, "osx-x64", out problem));
            Assert.Contains("no osx-x64 player", problem);
            File.WriteAllText(Path.Combine(Item, "moono.json"), "{\"version\": \"1\"}");
            Assert.Null(ItemInstall.ReadInfo(Item, "linux-x64", out problem));
        }

        [Fact]
        public void CopyInstallsWhatMoonosInstallerReads()
        {
            FakeItem();
            var install = new ItemInstall(Item, Root, windows: false);
            var executable = new List<string>();
            Assert.Equal($"Moono 2026.11.10.01-u60 installed in {Root}", install.Install(4242, executable.Add));
            var version = Path.Combine(Root, "player", "2026.11.10.01-u60");
            Assert.Equal("dll", File.ReadAllText(Path.Combine(version, "OniMoono.dll")));
            Assert.True(File.Exists(Path.Combine(version, "packages", "UnityEngine.UI.dll")));
            Assert.False(File.Exists(Path.Combine(version, "setup.sh")));
            // The release manifest is kept beside the player, as the installer keeps it, for its
            // missing-files check at each start.
            Assert.Equal(File.ReadAllText(Path.Combine(Item, "oni-moono-2026.11.10.01-u60-linux-x64.SHA256SUMS")),
                File.ReadAllText(Path.Combine(version, PlayerFiles.SavedManifestFile)));
            Assert.Empty(PlayerFiles.MissingFiles(version)!);
            Assert.Equal(PlayerFiles.EntryScript, File.ReadAllText(Path.Combine(Root, "OniMoono")));
            // Made executable as copied, in the folder moved in place after.
            Assert.Contains(Path.Combine(Root, "player", ".incoming-2026.11.10.01-u60-4242", "OniMoono"), executable);
            Assert.Equal(2, executable.Count);
            Assert.Contains(Path.Combine(Root, "OniMoono.new"), executable);
            Assert.Equal(Item + "\n", File.ReadAllText(Path.Combine(Root, "state", "source")));
            Assert.Equal("2026.11.10.01-u60\n", File.ReadAllText(Path.Combine(Root, "state", "current")));
            // Moono's own installer sees the version, the item as its source, and its game build's choice.
            var moono = new VersionedInstall(Root, "linux-x64", _ => { });
            Assert.Equal("2026.11.10.01-u60", moono.Choose(762230, new HashSet<string>())!.Name);
            Assert.Equal(Item, moono.ReadState("source"));
            Assert.Equal(VersionedInstall.SourceResult.AlreadyInstalled, moono.InstallFrom(Item, 762230, new HashSet<string>(), out _));
            // A second Copy leaves the version as it is.
            Assert.Equal($"Moono 2026.11.10.01-u60 is installed in {Root}", install.Install(4242, null));
        }

        /// The game runs the loader from its copy of the item, which only the original game
        /// refreshes: Copy from a copy older than the version Moono plays leaves that version
        /// current, installs nothing older, and leaves the recorded source (Steam's copy) alone.
        [Fact]
        public void CopyFromAStaleCopyKeepsTheNewerVersion()
        {
            const string newer = "2026.11.15.02-u60";
            FakeItem(newer);
            var steams = Path.Combine(dir, "steams");
            Directory.Move(Item, steams);
            new ItemInstall(steams, Root, windows: false).Install(1, null);
            Assert.Equal(steams + "\n", File.ReadAllText(Path.Combine(Root, "state", "source")));

            FakeItem();
            Assert.Equal($"Moono {newer} is installed in {Root}", new ItemInstall(Item, Root, windows: false).Install(2, null));
            Assert.Equal(newer + "\n", File.ReadAllText(Path.Combine(Root, "state", "current")));
            Assert.Equal(steams + "\n", File.ReadAllText(Path.Combine(Root, "state", "source")));
            Assert.Equal([Path.Combine(Root, "player", newer)], Directory.GetDirectories(Path.Combine(Root, "player")));

            // The recorded source gone, or older than this copy: this copy is the source.
            Directory.Delete(steams, true);
            new ItemInstall(Item, Root, windows: false).Install(3, null);
            Assert.Equal(Item + "\n", File.ReadAllText(Path.Combine(Root, "state", "source")));
            Assert.Equal(newer + "\n", File.ReadAllText(Path.Combine(Root, "state", "current")));
            // A newer copy than the current version installs and becomes current, as before.
            Directory.Delete(Item, true);
            FakeItem("2026.11.16.01-u60");
            Assert.Equal($"Moono 2026.11.16.01-u60 installed in {Root}", new ItemInstall(Item, Root, windows: false).Install(4, null));
            Assert.Equal("2026.11.16.01-u60\n", File.ReadAllText(Path.Combine(Root, "state", "current")));
        }

        [Fact]
        public void TamperedPlayerIsNotInstalled()
        {
            FakeItem(tamper: "OniMoono.dll");
            var e = Assert.Throws<ItemInstall.Failure>(() => new ItemInstall(Item, Root, windows: false).Install(4242, null));
            Assert.Contains("player/OniMoono.dll doesn't match the manifest", e.Message);
            Assert.Equal(ItemInstall.FailureKind.Damaged, e.Kind);
            Assert.Empty(Directory.GetDirectories(Path.Combine(Root, "player")));
            Assert.False(File.Exists(Path.Combine(Root, "OniMoono")));
        }

        [Fact]
        public void WindowsEntryPointIsTheVersionsExe()
        {
            FakeItem();
            var platform = Path.Combine(Item, "windows-x64");
            Directory.CreateDirectory(Path.Combine(platform, "player"));
            File.WriteAllText(Path.Combine(platform, "player", "OniMoono.exe"), "MZ new");
            var manifest = Path.Combine(Item, "oni-moono-2026.11.10.01-u60-windows-x64.SHA256SUMS");
            File.WriteAllText(manifest, $"{Convert.ToHexStringLower(SHA256.HashData("MZ new"u8.ToArray()))}  player/OniMoono.exe\n");
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "OniMoono.exe"), "MZ old");
            new ItemInstall(Item, Root, windows: true).Install(1, null);
            Assert.Equal("MZ new", File.ReadAllText(Path.Combine(Root, "OniMoono.exe")));
            Assert.Equal("MZ old", File.ReadAllText(Path.Combine(Root, "OniMoono.exe.old")));
            // App.Restart's Restarter.exe beside it: the same native host (PlayerFiles.InstallWindowsEntry).
            Assert.Equal("MZ new", File.ReadAllText(Path.Combine(Root, "Restarter.exe")));
        }

        /// A first install copies off the calling thread (the game's main thread): the run is
        /// unfinished while the copy goes on, a click meanwhile joins it rather than starting a
        /// second copy into the same incoming folder, and its outcome is there once it ends.
        [Fact]
        public void FirstInstallRunsOffTheCallingThread()
        {
            FakeItem();
            var install = new ItemInstall(Item, Root, windows: false);
            Assert.True(install.NeedsCopy());
            using var gate = new ManualResetEventSlim();
            int caller = Environment.CurrentManagedThreadId, ranOn = 0, runs = 0;
            var run = InstallRun.Join(null, install.NeedsCopy, () =>
            {
                ranOn = Environment.CurrentManagedThreadId;
                Interlocked.Increment(ref runs);
                gate.Wait();
                return install.Install(4242, null);
            });
            Assert.False(run.Finished);
            Assert.Null(run.Done);
            Assert.Same(run, InstallRun.Join(run, install.NeedsCopy, () => throw new InvalidOperationException("a second install")));
            gate.Set();
            Assert.True(SpinWait.SpinUntil(() => run.Finished, TimeSpan.FromSeconds(30)));
            Assert.NotEqual(caller, ranOn);
            Assert.Equal(1, runs);
            Assert.Equal($"Moono 2026.11.10.01-u60 installed in {Root}", run.Done);
            Assert.Null(run.Failure);

            // Installed: a later click runs on the calling thread and has finished on return.
            Assert.False(install.NeedsCopy());
            var again = InstallRun.Join(run, install.NeedsCopy, () => { ranOn = Environment.CurrentManagedThreadId; return install.Install(4242, null); });
            Assert.True(again.Finished);
            Assert.Equal(caller, ranOn);
            Assert.Equal($"Moono 2026.11.10.01-u60 is installed in {Root}", again.Done);
        }

        [Fact]
        public void FailedInstallSaysWhy()
        {
            FakeItem(tamper: "OniMoono.dll");
            var install = new ItemInstall(Item, Root, windows: false);
            var run = InstallRun.Join(null, install.NeedsCopy, () => install.Install(4242, null));
            Assert.True(SpinWait.SpinUntil(() => run.Finished, TimeSpan.FromSeconds(30)));
            Assert.Null(run.Done);
            Assert.Contains("player/OniMoono.dll doesn't match the manifest", run.Failure);
            Assert.Equal(ItemInstall.FailureKind.Damaged, run.FailureKind);
            // Not ItemInstall's own Failure: still an outcome, never an exception on the thread.
            var odd = InstallRun.Join(run, () => true, () => throw new UnauthorizedAccessException("denied"));
            Assert.True(SpinWait.SpinUntil(() => odd.Finished, TimeSpan.FromSeconds(30)));
            Assert.Equal("UnauthorizedAccessException: denied", odd.Failure);
            Assert.Equal(ItemInstall.FailureKind.Permission, odd.FailureKind);
            var other = InstallRun.Join(odd, () => false, () => throw new InvalidOperationException("odd"));
            Assert.Equal(ItemInstall.FailureKind.Other, other.FailureKind);
        }

        /// Each failure has the kind the dialog advises on: the item's files (missing, not
        /// matching, unreadable metadata) damaged; no player for the platform; the install
        /// folder not writable; a full disk; anything else.
        [Fact]
        public void FailuresSayWhatKindTheyAre()
        {
            ItemInstall.FailureKind KindOf(Action install) => Assert.Throws<ItemInstall.Failure>(install).Kind;

            FakeItem();
            File.Delete(Path.Combine(Item, "linux-x64", "player", "translations", "zh.po"));
            var install = new ItemInstall(Item, Root, windows: false);
            Assert.Equal(ItemInstall.FailureKind.Damaged, KindOf(() => install.Install(1, null)));
            Assert.Contains("player/translations/zh.po is missing", Assert.Throws<ItemInstall.Failure>(() => install.Install(1, null)).Message);
            File.Delete(Path.Combine(Item, "oni-moono-2026.11.10.01-u60-linux-x64.SHA256SUMS"));
            Assert.Equal(ItemInstall.FailureKind.Damaged, KindOf(() => install.Install(1, null)));
            File.WriteAllText(Path.Combine(Item, "moono.json"), "{");
            Assert.Equal(ItemInstall.FailureKind.Damaged, KindOf(() => install.Install(1, null)));
            Directory.Delete(Item, true);

            FakeItem();
            var json = Path.Combine(Item, "moono.json");
            File.WriteAllText(json, File.ReadAllText(json).Replace("\"linux-x64\": {", "\"osx-x64\": {"));
            Assert.Equal(ItemInstall.FailureKind.NoPlayer, KindOf(() => install.Install(1, null)));
            Directory.Delete(Item, true);
            FakeItem();

            // The install folder read-only (unless this runs as root, which writes anyway).
            if (!OperatingSystem.IsWindows()) ReadOnlyRootIsAPermissionFailure(install);


            Assert.Equal(ItemInstall.FailureKind.DiskFull, ItemInstall.KindOf(new IOException("Disk full", unchecked((int)0x80070070))));
            Assert.Equal(ItemInstall.FailureKind.DiskFull, ItemInstall.KindOf(new IOException("Disk full", unchecked((int)0x80070027))));
            Assert.Equal(ItemInstall.FailureKind.DiskFull, ItemInstall.KindOf(new IOException("No space left on device", 28)));
            Assert.Equal(ItemInstall.FailureKind.Other, ItemInstall.KindOf(new IOException("Sharing violation", unchecked((int)0x80070020))));
            Assert.Equal(ItemInstall.FailureKind.Other, ItemInstall.KindOf(null));
            // Windows' ERROR_VIRUS_INFECTED and ERROR_VIRUS_DELETED, whatever the exception's type.
            Assert.Equal(ItemInstall.FailureKind.Antivirus, ItemInstall.KindOf(new IOException("virus", unchecked((int)0x800700E1))));
            Assert.Equal(ItemInstall.FailureKind.Antivirus, ItemInstall.KindOf(new IOException("virus", unchecked((int)0x800700E2))));
            Assert.Equal(ItemInstall.FailureKind.Antivirus, ItemInstall.KindOf(new Denied(unchecked((int)0x800700E1))));
            Assert.Equal(ItemInstall.FailureKind.Permission, ItemInstall.KindOf(new Denied(unchecked((int)0x80070005))));
        }

        /// The details line: one plain sentence, whatever the failure's text; file lists in prose.
        [Fact]
        public void DetailsReadAsOneSentence()
        {
            Assert.Equal("player/OniMoono is missing.", ItemInstall.Plain("player/OniMoono is missing (the download is incomplete)"));
            Assert.Equal("The manifest can't be read: denied.", ItemInstall.Plain("its manifest can't be read (the download is incomplete?): denied"));
            Assert.Equal("The manifest oni.SHA256SUMS is malformed.", ItemInstall.Plain("its manifest oni.SHA256SUMS is malformed"));
            Assert.Equal("Version 1 has no linux-x64 player.", ItemInstall.Plain("version 1 has no linux-x64 player"));
            Assert.Equal("moono.json doesn't name a version of Moono.", ItemInstall.Plain("moono.json doesn't name a version of Moono"));
            Assert.Equal("Access to the path '/x' is denied.", ItemInstall.Plain("Access to the path '/x' is denied."));
            Assert.Equal("Your antivirus wrongly flagged player/OniMoono.dll and blocked it.", ItemInstall.Plain("Your antivirus wrongly flagged player/OniMoono.dll and blocked it"));
            Assert.Equal("a", ItemInstall.Names(["a"]));
            Assert.Equal("a and b", ItemInstall.Names(["a", "b"]));
            Assert.Equal("a, b and c", ItemInstall.Names(["a", "b", "c"]));
            Assert.Equal("a, b, c, d, e and 2 more", ItemInstall.Names(["a", "b", "c", "d", "e", "f", "g"]));
        }

        sealed class Denied : UnauthorizedAccessException
        {
            public Denied(int hresult) : base("denied") => HResult = hresult;
        }

        /// Program files alone missing or empty, with no Steam copy to compare: an antivirus. A
        /// program file only changed, or any data file bad too, is a damaged download.
        [Fact]
        public void ProgramFilesAloneGoneAreTheAntivirus()
        {
            ItemInstall.Failure Fails() => Assert.Throws<ItemInstall.Failure>(() => new ItemInstall(Item, Root, windows: false).Install(1, null));
            var player = Path.Combine(Item, "linux-x64", "player");

            FakeItem();
            File.Delete(Path.Combine(player, "OniMoono.dll"));
            var e = Fails();
            Assert.Equal(ItemInstall.FailureKind.Antivirus, e.Kind);
            Assert.Equal("player/OniMoono.dll is missing or empty", e.Message);
            File.WriteAllText(Path.Combine(player, "OniMoono.dll"), "");
            File.WriteAllText(Path.Combine(player, "packages", "UnityEngine.UI.dll"), "");
            e = Fails();
            Assert.Equal(ItemInstall.FailureKind.Antivirus, e.Kind);
            Assert.Equal("player/OniMoono.dll and player/packages/UnityEngine.UI.dll are missing or empty", e.Message);
            // A data file bad too: damaged.
            File.Delete(Path.Combine(player, "translations", "zh.po"));
            Assert.Equal(ItemInstall.FailureKind.Damaged, Fails().Kind);
            Directory.Delete(Item, true);

            // A program file changed, not gone: damaged.
            FakeItem(tamper: "OniMoono.dll");
            Assert.Equal(ItemInstall.FailureKind.Damaged, Fails().Kind);
            Assert.Empty(Directory.GetDirectories(Path.Combine(Root, "player")));
        }

        /// With Steam's copy of the item: a program file bad in the game's copy but whole in
        /// Steam's was taken after the download (an antivirus); bad in both, the download is.
        [Fact]
        public void SteamsCopyTellsAQuarantineFromABadDownload()
        {
            FakeItem();
            var steams = Path.Combine(dir, "steams");
            Directory.CreateDirectory(steams);
            foreach (var file in Directory.GetFiles(Item, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(steams, Path.GetRelativePath(Item, file));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(file, to);
            }
            var player = Path.Combine(Item, "linux-x64", "player");
            File.WriteAllText(Path.Combine(player, "OniMoono.dll"), "changed");
            var install = new ItemInstall(Item, Root, windows: false) { SteamCopy = steams };
            var e = Assert.Throws<ItemInstall.Failure>(() => install.Install(1, null));
            Assert.Equal(ItemInstall.FailureKind.Antivirus, e.Kind);
            Assert.Equal("player/OniMoono.dll was removed after download", e.Message);

            File.Delete(Path.Combine(steams, "linux-x64", "player", "OniMoono.dll"));
            Assert.Equal(ItemInstall.FailureKind.Damaged, Assert.Throws<ItemInstall.Failure>(() => install.Install(1, null)).Kind);
            // Steam's copy being the game's own folder, or gone, tells nothing: the file is changed, not gone.
            Assert.Equal(ItemInstall.FailureKind.Damaged, Assert.Throws<ItemInstall.Failure>(() => new ItemInstall(Item, Root, windows: false) { SteamCopy = Item }.Install(1, null)).Kind);
            Assert.Equal(ItemInstall.FailureKind.Damaged, Assert.Throws<ItemInstall.Failure>(() => new ItemInstall(Item, Root, windows: false) { SteamCopy = Path.Combine(dir, "none") }.Install(1, null)).Kind);
        }

        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        void ReadOnlyRootIsAPermissionFailure(ItemInstall install)
        {
            Directory.CreateDirectory(Root);
            File.SetUnixFileMode(Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                bool writable;
                try
                {
                    Directory.CreateDirectory(Path.Combine(Root, "probe"));
                    writable = true;
                }
                catch (UnauthorizedAccessException) { writable = false; }
                if (!writable) Assert.Equal(ItemInstall.FailureKind.Permission, Assert.Throws<ItemInstall.Failure>(() => install.Install(1, null)).Kind);
            }
            finally { File.SetUnixFileMode(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        }

        /// The test hook (MoonoDialog.TestFailureVariable) fails each way without touching the
        /// item or the install folder.
        [Fact]
        public void TestHookFailsEachWay()
        {
            FakeItem();
            var install = new ItemInstall(Item, Root, windows: false);
            foreach (var (name, kind) in new[]
            {
                ("damaged", ItemInstall.FailureKind.Damaged), ("no-player", ItemInstall.FailureKind.NoPlayer),
                ("permission", ItemInstall.FailureKind.Permission), ("disk-full", ItemInstall.FailureKind.DiskFull), ("antivirus", ItemInstall.FailureKind.Antivirus),
                ("other", ItemInstall.FailureKind.Other),
            })
                Assert.Equal(kind, Assert.Throws<ItemInstall.Failure>(() => install.Install(1, null, name)).Kind);
            Assert.False(Directory.Exists(Root));
            Assert.Equal($"Moono 2026.11.10.01-u60 installed in {Root}", install.Install(1, null, ""));
        }
    }
}
