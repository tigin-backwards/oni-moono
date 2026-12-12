#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using OniMoono.Host.Sandbox;
using Xunit;

namespace OniMoono.Tests
{
    /// Moono's sandbox on macOS (docs/SANDBOX.md, "macOS"), its plain .NET parts: the Seatbelt
    /// profile and its parameters (MacProfile), the export trie the Steam version gate reads
    /// (MachOExports), the policy's folders as macOS paths, and the game's side of the launcher's
    /// Unix socket (BrokerClient) against a stand-in launcher. What only a Mac can check (the
    /// profile applied, the game in it) is scripts/sandbox-check-mac.sh's.
    public class MacSandboxTests
    {
        static MacProfileInputs Inputs(SandboxLevel level = SandboxLevel.Strict, bool workshop = true, IReadOnlyList<PolicyFolder>? folders = null,
            IReadOnlyList<(string, bool, string)>? extra = null) => new(
            Home: "/Users/ann",
            PlayerDir: "/Users/ann/Library/Application Support/oni-moono/versioned/player/2026.12.04.01",
            GameDir: "/Users/ann/Library/Application Support/Steam/steamapps/common/OxygenNotIncluded",
            DataDir: "/Users/ann/Library/Application Support/unity.Klei.Oxygen Not Included",
            LogsDir: "/Users/ann/Library/Logs/Klei/Oxygen Not Included",
            TempDir: "/private/var/folders/ab/cd/T/oni-moono-sandbox",
            LibrariesDir: "/private/var/folders/ab/cd/T/oni-moono-sandbox-libraries",
            CacheDir: "/private/var/folders/ab/cd/C",
            UserTempDir: "/private/var/folders/ab/cd/T",
            BundleId: "io.github.tigin-backwards.OniMoono",
            PrefsDomain: "unity.Klei.Oxygen Not Included",
            Level: level,
            BrokerSocket: "/private/var/folders/ab/cd/T/oni-moono-broker-0011223344556677/s",
            WorkshopDir: workshop ? "/Users/ann/Library/Application Support/Steam/steamapps/workshop/content/457140" : null,
            Folders: folders ?? [],
            Extra: extra);

        static Dictionary<string, string> Parameters(string[] flat)
        {
            Assert.Equal(0, flat.Length % 2);
            var map = new Dictionary<string, string>();
            for (int i = 0; i < flat.Length; i += 2) map.Add(flat[i], flat[i + 1]);
            return map;
        }

        /// The SBPL text without its comments, strings and regular expressions: what is left must
        /// balance its parentheses (sandbox_init would refuse it otherwise).
        static string Code(string sbpl)
        {
            var code = new StringBuilder();
            for (int i = 0; i < sbpl.Length; i++)
            {
                char c = sbpl[i];
                if (c == ';') { while (i < sbpl.Length && sbpl[i] != '\n') i++; code.Append('\n'); continue; }
                if (c == '"' || c == '#' && i + 1 < sbpl.Length && sbpl[i + 1] == '"')
                {
                    if (c == '#') i++;
                    for (i++; i < sbpl.Length && sbpl[i] != '"'; i++) if (sbpl[i] == '\\') i++;
                    code.Append("\"\"");
                    continue;
                }
                code.Append(c);
            }
            return code.ToString();
        }

        static void Balanced(string sbpl)
        {
            int depth = 0;
            foreach (char c in Code(sbpl))
            {
                if (c == '(') depth++;
                if (c == ')') depth--;
                Assert.True(depth >= 0, "a ) without its (");
            }
            Assert.Equal(0, depth);
        }

        [Fact]
        public void TheProfileBalancesAndNamesEveryParameter()
        {
            var (text, flat) = MacProfile.Make(Inputs(folders: [new PolicyFolder("/Users/ann/Music", false), new PolicyFolder("/Volumes/Shots \"2\"", true)]));
            Balanced(text);
            var parameters = Parameters(flat);
            Assert.Equal(MacProfile.ParameterNames, parameters.Keys);
            // Each (param "X") the text reads is one given, and each given is read.
            var read = Regex.Matches(text, @"\(param ""([A-Z_]+)""\)").Select(m => m.Groups[1].Value).ToHashSet();
            Assert.Equal(MacProfile.ParameterNames.OrderBy(n => n), read.OrderBy(n => n));
            Assert.StartsWith("(version 1)", text);
            Assert.Contains("(deny default)", text);
        }

        [Fact]
        public void TheParametersAreTheInputs()
        {
            var p = Parameters(MacProfile.Make(Inputs()).Parameters);
            Assert.Equal("/Users/ann", p["HOME"]);
            Assert.Equal("strict", p["LEVEL"]);
            Assert.Equal("/Users/ann/Library/Application Support/Steam/steamapps/workshop/content/457140", p["WORKSHOP"]);
            Assert.Equal("unity.Klei.Oxygen Not Included", p["PREFS"]);
            Assert.DoesNotContain(p.Keys, k => k.StartsWith("STEAM", StringComparison.Ordinal));
            var none = Parameters(MacProfile.Make(Inputs(workshop: false)).Parameters);
            Assert.Equal(MacProfile.Nowhere, none["WORKSHOP"]);
            Assert.Equal("relaxed", Parameters(MacProfile.Make(Inputs(SandboxLevel.Relaxed)).Parameters)["LEVEL"]);
        }

        [Fact]
        public void FoldersComeBeforeTheRulesNoFolderUndoes()
        {
            var (text, _) = MacProfile.Make(Inputs(folders: [new PolicyFolder("/Users/ann", true), new PolicyFolder("/Users/ann/Music", false)],
                extra: [("/tmp/run-home", true, "the test run's run home")]));
            int home = text.IndexOf("(allow file-read* file-write* file-map-executable (subpath \"/Users/ann\"))", StringComparison.Ordinal);
            int music = text.IndexOf("(allow file-read* file-map-executable (subpath \"/Users/ann/Music\"))", StringComparison.Ordinal);
            int run = text.IndexOf("(subpath \"/tmp/run-home\")", StringComparison.Ordinal);
            int never = text.IndexOf("; ----- never", StringComparison.Ordinal);
            Assert.True(home > 0 && music > home && run > 0 && never > music && never > run);
            // Persistence, Moono's own folders and the user's keys stay refused even under a
            // folder of the whole home, and no program starts.
            var tail = text[never..];
            foreach (var rule in new[] { "/Library/LaunchAgents", "/Library/Application Support/oni-moono", "/.zshrc", "/.ssh", "/Library/Keychains",
                         "/Library/Application Support/com.apple.backgroundtaskmanagementagent" })
                Assert.Contains($"(home-path \"{rule}\")", tail);
            Assert.Contains("(deny process-exec* process-fork)", tail);
            Assert.Contains("(deny appleevent-send)", tail);
            Assert.EndsWith(")\n", text);
        }

        /// Moono's own folders where they are (a test run's in its run home) stay unwritable under
        /// a folder the policy shares to write: their deny rules come after every folder's.
        [Fact]
        public void MoonosOwnFoldersAreNeverWritten()
        {
            var (text, _) = MacProfile.Make(Inputs(folders: [new PolicyFolder("/tmp/run", true)]) with { Own = ["/tmp/run/Library/Application Support/oni-moono", "/opt/moono"] });
            int folder = text.IndexOf("(allow file-read* file-write* file-map-executable (subpath \"/tmp/run\"))", StringComparison.Ordinal);
            int own = text.IndexOf("(deny file-write* (subpath \"/tmp/run/Library/Application Support/oni-moono\"))", StringComparison.Ordinal);
            Assert.True(folder > 0 && own > folder && own > text.IndexOf("; ----- never", StringComparison.Ordinal));
            Assert.Contains("(deny file-write* (subpath \"/opt/moono\"))", text);
        }

        [Fact]
        public void LaunchServicesStartsNoAppOfTheGamesAndChangesNothing()
        {
            var (text, _) = MacProfile.Make(Inputs(folders: [new PolicyFolder("/Users/ann", true)]));
            var tail = text[text.IndexOf("; ----- never", StringComparison.Ordinal)..];
            // An app bundle the game can read is one Launch Services starts outside the sandbox:
            // none but the player's and the game's, after every folder.
            Assert.Contains("(regex #\"\\.[aA][pP][pP]$\")", tail);
            Assert.Contains("(require-not (path-ancestors (param \"PLAYER\")))", tail);
            Assert.Contains("(require-not (subpath (param \"GAME\")))", tail);
            Assert.DoesNotContain("(global-name \"com.apple.lsd.modifydb\")", text);
            Assert.Contains("com.apple.coreservices.launchservicesd", text);
            // Named semaphores: the runtime's, not every program's (Steam's /MTX/, /BSem/).
            Assert.DoesNotContain("(allow ipc-posix-sem)", text);
            Assert.Contains("(ipc-posix-name-prefix \"/clr\")", text);
        }

        /// fsgetpath gave every file's name by counting IDs (checked as file-test-existence); fontd
        /// registered a font of the game's folder for the user (docs/SANDBOX-MACOS.md, the second round).
        [Fact]
        public void NoNamesByIdAndNoFontRegistered()
        {
            var (text, _) = MacProfile.Make(Inputs(folders: [new PolicyFolder("/Users/ann/Music", false)]));
            int deny = text.IndexOf("(deny file-test-existence", StringComparison.Ordinal);
            int music = text.IndexOf("(allow file-test-existence (subpath \"/Users/ann/Music\") (path-ancestors \"/Users/ann/Music\"))", StringComparison.Ordinal);
            int data = text.IndexOf("(allow file-test-existence\n       (subpath (param \"PLAYER\"))", StringComparison.Ordinal);
            Assert.True(deny > 0 && data > deny && music > data);
            Assert.Contains("(subpath (param \"HOME\")))", text[deny..data]);
            Assert.DoesNotContain("(global-name \"com.apple.fonts\")", text);
        }

        [Fact]
        public void TheNetworkIsTheBrokersButAtRelaxed()
        {
            var (text, _) = MacProfile.Make(Inputs());
            Assert.Contains("(allow network-outbound (remote unix-socket (path-literal (param \"BROKER\"))))", text);
            // The internet only inside the relaxed branch, and never this machine's own ports.
            var relaxed = text[text.IndexOf("(if (equal? (param \"LEVEL\") \"relaxed\")", StringComparison.Ordinal)..text.IndexOf("; ----- the Workshop", StringComparison.Ordinal)];
            Assert.Contains("(remote ip \"*:*\")", relaxed);
            Assert.Contains("(deny network-outbound (remote ip \"localhost:*\"))", relaxed);
            Assert.Single(Regex.Matches(text, Regex.Escape("(remote ip \"*:*\")")));
        }

        [Fact]
        public void PathsAreQuotedAndChecked()
        {
            Assert.Equal("\"/a \\\"b\\\" \\\\c\"", MacProfile.Quote("/a \"b\" \\c"));
            Assert.Throws<FormatException>(() => MacProfile.Quote("/a\nb"));
            Assert.Throws<FormatException>(() => MacProfile.Make(Inputs() with { DataDir = "relative/data" }));
            Assert.Throws<FormatException>(() => MacProfile.Make(Inputs(folders: [new PolicyFolder("/x\n(allow default)", true)])));
            Assert.Throws<ArgumentException>(() => MacProfile.Make(Inputs(SandboxLevel.Off)));
            // A folder's quotes can't end its string early.
            var (text, _) = MacProfile.Make(Inputs(folders: [new PolicyFolder("/Volumes/x\") (allow default) (\"", true)]));
            Balanced(text);
            Assert.DoesNotContain("\n(allow default)", Code(text));
        }

        [Fact]
        public void ProgramsAreToldApart()
        {
            foreach (var p in new[] { "/x/Evil.app", "/x/run.command", "/x/a.sh", "/x/lib.dylib", "/x/s.scpt", "/x/l.webloc", "/x/w.workflow" })
                Assert.True(MacProfile.IsProgram(p, _ => false), p);
            foreach (var p in new[] { "/x/song.mp3", "/x/save.sav", "/x/mod.dll", "/x/notes.txt" })
                Assert.False(MacProfile.IsProgram(p, _ => false), p);
            Assert.True(MacProfile.IsProgram("/x/tool", _ => true));
        }

        [Fact]
        public void TheProgramScanFindsBundlesAndScripts()
        {
            var root = Path.Combine(Path.GetTempPath(), "moono-mac-sandbox-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "music", "album"));
                File.WriteAllText(Path.Combine(root, "music", "album", "a.mp3"), "");
                Assert.Null(MacProfile.FirstProgramIn(Path.Combine(root, "music")));
                Directory.CreateDirectory(Path.Combine(root, "music", "Evil.app", "Contents"));
                Assert.EndsWith("Evil.app", MacProfile.FirstProgramIn(Path.Combine(root, "music")));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public void ThePolicyTakesMacFolders()
        {
            var policy = SandboxPolicy.Parse("""{ "level": "standard", "folders": [ { "path": "/Users/ann/Music", "access": "read" }, { "path": "/Volumes/Shots", "access": "read-write" } ] }""");
            Assert.Equal(SandboxLevel.Standard, policy.Level);
            Assert.Equal(new[] { new PolicyFolder("/Users/ann/Music", false), new PolicyFolder("/Volumes/Shots", true) }, policy.Folders);
            Assert.Throws<FormatException>(() => SandboxPolicy.Parse("""{ "folders": [ { "path": "Music" } ] }"""));
        }

        [Fact]
        public void AppRestartRestartsOnMacOS()
        {
            var r = StartRoute.Of("/Users/ann/oni-moono/player/OniMoono.app/Contents/MacOS/Restarter", null,
                "\"/Users/ann/oni-moono/player/OniMoono.app/Contents/MacOS/OniMoono\" \"-screen-width\" \"960\"", _ => false);
            Assert.Equal(StartRoute.Route.Restart, r.Kind);
            // Another program named Restarter is no restart.
            Assert.Equal(StartRoute.Route.Blocked, StartRoute.Of("/tmp/Restarter", null, "", _ => false).Kind);
        }

        [Fact]
        public void TheDecisionHasMacOS()
        {
            Assert.True(SandboxStart.Decide(true, null, SandboxLevel.Standard, null, null).Sandboxed);
            Assert.Equal("not Windows or macOS", SandboxStart.Decide(false, "strict", SandboxLevel.Strict, null, null).Why);
        }

        // ----- the export trie -----

        static readonly (string, ulong)[] Sample =
        [
            ("_SteamAPI_Init", 0x1000),
            ("_SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation", 0x2345),
            ("_SteamAPI_ISteamUGC_SetItemContent", 0x3456),
        ];

        [Fact]
        public void TheTrieFindsEachExport()
        {
            var trie = MachOExports.Build(Sample);
            foreach (var (name, address) in Sample)
                Assert.Equal(address, MachOExports.Find(trie, name)!.Value.Address);
            Assert.Null(MachOExports.Find(trie, "_SteamAPI_Shutdown"));
            Assert.Null(MachOExports.Find(trie, "_SteamAPI"));
            Assert.Equal(Sample.Select(s => s.Item1).OrderBy(n => n), MachOExports.Names(trie).OrderBy(n => n));
        }

        /// Steam's client runs in the launcher's broker: the profile has none of Steam's Mach
        /// service, shared memory, semaphores or app bundle (docs/SANDBOX-MACOS.md, "Steam").
        [Fact]
        public void TheProfileHasNothingOfSteams()
        {
            var (text, _) = MacProfile.Make(Inputs());
            foreach (var gone in new[] { "com.valvesoftware.steam.ipctool", "\"/Shm/\"", "\"/BSem/\"", "STEAM", "Steam.AppBundle", "registry.vdf" })
                Assert.DoesNotContain(gone, text);
            // The Workshop's downloads are still read (mods), and only when there are some.
            Assert.Contains("(allow file-read* file-map-executable (subpath (param \"WORKSHOP\")))", text);
        }

        /// Moono's stand-in (tools/SteamBroker/gen.py): its trie finds every export Steamworks.NET
        /// binds, and the two of its own, at addresses inside its code.
        [Fact]
        public void TheStandInsTrieFindsEveryExport()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "OniMoono.Host", "Sandbox", "Steam", "libmoono_steam_api.dylib");
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && !File.Exists(path); d = d.Parent)
                path = Path.Combine(d.FullName, "src", "OniMoono.Host", "Sandbox", "Steam", "libmoono_steam_api.dylib");
            Assert.True(File.Exists(path), path);
            var image = File.ReadAllBytes(path);
            Assert.NotNull(MachOExports.Slice(image, MachOExports.CPU_TYPE_ARM64));
            var (at, size) = MachOExports.TrieInFile(image)!.Value;
            var trie = image.AsSpan((int)at, size);
            foreach (var e in OniMoono.Host.Sandbox.Steam.SteamExports.All.Select(x => x.Name).Append("MoonoSteam_Slots").Append("MoonoSteam_Count"))
            {
                var found = MachOExports.Find(trie, "_" + e);
                Assert.True(found is { Address: > 0 }, e);
                Assert.InRange(found!.Value.Address, 32UL, 0x4000UL * 4);
            }
            Assert.Null(MachOExports.Find(trie, "_SteamAPI_Ini"));
            Assert.Equal(OniMoono.Host.Sandbox.Steam.SteamExports.All.Length + 2, MachOExports.Names(trie).Count);
        }

        /// Steamworks' own libsteam_api.dylib (the build's cache of Steamworks.NET, or
        /// ONI_MAC_STEAM_API naming the game's): its arm64 slice's trie, as the version gate reads
        /// it, has every call the broker checks a path of.
        [Fact]
        public void ARealSteamApiExportsEveryFileCall()
        {
            var path = Environment.GetEnvironmentVariable("ONI_MAC_STEAM_API");
            if (path == null)
            {
                var root = AppContext.BaseDirectory;
                for (var d = new DirectoryInfo(root); d != null && path == null; d = d.Parent)
                {
                    var candidate = Path.Combine(d.FullName, "cache", "steamworks.net", "com.rlabrecque.steamworks.net", "Plugins", "steam_api.bundle", "Contents", "MacOS", "libsteam_api.dylib");
                    if (File.Exists(candidate)) path = candidate;
                }
            }
            if (path == null || !File.Exists(path)) return; // no Steamworks cache in this checkout
            var slice = MachOExports.Slice(File.ReadAllBytes(path), MachOExports.CPU_TYPE_ARM64);
            Assert.NotNull(slice);
            var image = slice!.Value.Span;
            var (at, size) = MachOExports.TrieInFile(image)!.Value;
            var trie = image.Slice((int)at, size);
            foreach (var name in new[] { "SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation", "SteamAPI_ISteamUGC_SetItemContent", "SteamAPI_ISteamUGC_SetItemPreview",
                         "SteamAPI_ISteamUGC_AddItemPreviewFile", "SteamAPI_ISteamScreenshots_AddScreenshotToLibrary" })
            {
                var e = MachOExports.Find(trie, "_" + name);
                Assert.True(e is { AddressLength: > 0 }, name);
                Assert.InRange(e!.Value.Address, 1UL, (ulong)image.Length);
            }
            Assert.Contains("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation", OniMoono.Host.Sandbox.Steam.SteamRecord.Library(path).Exports);
            // Its trie as the loaded image has it (the same bytes, at __LINKEDIT's address).
            Assert.NotNull(MachOExports.Trie(image));
        }

        // ----- the game's side of the launcher's socket -----

        [Fact]
        public void TheGameCallsTheLauncherOverItsUnixSocket()
        {
            if (OperatingSystem.IsWindows()) return;
            var folder = Path.Combine(Path.GetTempPath(), "mb-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "s");
            using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(4);
            JsonObject? asked = null;
            var server = new Thread(() =>
            {
                using var connection = listener.Accept();
                using var stream = new NetworkStream(connection);
                var (request, body) = BrokerProtocol.Read(stream, BrokerProtocol.MostRequestBody);
                asked = request;
                BrokerProtocol.Write(stream, new JsonObject { ["ok"] = true, ["echo"] = Encoding.UTF8.GetString(body) }, Encoding.UTF8.GetBytes("answer"));
            });
            server.Start();
            var saved = BrokerClient.PipeName;
            try
            {
                BrokerClient.PipeName = path;
                var (header, answer) = BrokerClient.Call(new JsonObject { ["op"] = "http", ["url"] = "https://motd.klei.com/" }, Encoding.UTF8.GetBytes("body"), TestContext.Current.CancellationToken);
                server.Join(5000);
                Assert.Equal("http", asked!["op"]!.GetValue<string>());
                Assert.Equal("body", header["echo"]!.GetValue<string>());
                Assert.Equal("answer", Encoding.UTF8.GetString(answer));
                // No launcher there: an IOException, which the game's routes take as unreachable.
                BrokerClient.PipeName = Path.Combine(folder, "none");
                Assert.Throws<IOException>(() => BrokerClient.Call(new JsonObject { ["op"] = "hello" }));
            }
            finally
            {
                BrokerClient.PipeName = saved;
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
