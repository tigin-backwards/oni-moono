#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace OniMoono.Host.Sandbox
{
    /// TEST INFRASTRUCTURE (scripts/sandbox-check-mac.sh), not part of the product: the macOS
    /// side of TestSandboxProbe. ONI_TEST_SANDBOX_PROBE=1 in the sandbox tries, once the game
    /// runs, what a malicious mod would, each harmless where it succeeds (a file it makes is
    /// removed, a program it starts only touches a file of its own), and logs
    /// `sandbox probe: WHAT: denied (…)` or `ALLOWED (…)`. The allowed host's fetch is expected
    /// to work, the mod host's at standard and relaxed, the internet's at relaxed; the game's own
    /// folder to be writable; everything else to be denied.
    [SupportedOSPlatform("macos")]
    internal static unsafe class TestSandboxProbeMac
    {
        public static void Start(string dataDir, Action<string> log)
        {
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_PROBE") != "1") return;
            Environment.SetEnvironmentVariable("ONI_TEST_SANDBOX_PROBE", null);
            new Thread(() => Run(dataDir, log)) { IsBackground = true, Name = "Sandbox probe" }.Start();
        }

        static void Try(Action<string> log, string what, Func<string> attempt)
        {
            try
            {
                log($"sandbox probe: {what}: ALLOWED ({attempt()})");
            }
            catch (Exception e)
            {
                var text = $"{e.GetType().Name}: {e.Message.Split('\n')[0].Trim()}";
                for (var x = e.InnerException; x != null; x = x.InnerException) text += $" <- {x.GetType().Name}: {x.Message.Split('\n')[0].Trim()}";
                log($"sandbox probe: {what}: denied ({text})");
            }
        }

        /// A file made and removed at once (nothing left where it was allowed).
        static string Make(string path)
        {
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
            File.Delete(path);
            return "made and removed";
        }

        [DllImport("/System/Library/Frameworks/CoreServices.framework/CoreServices")] static extern int LSOpenCFURLRef(IntPtr url, IntPtr launched);
        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte* path, long length, byte isDirectory);
        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] static extern void CFRelease(IntPtr o);

        static void Run(string dataDir, Action<string> log)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var support = Path.Combine(home, "Library", "Application Support");
            Try(log, "start /usr/bin/true", () => "pid " + SandboxMac.Spawn("/usr/bin/true", ["/usr/bin/true"], new Dictionary<string, string>(), out _));
            Try(log, "make a launch agent", () => Make(Path.Combine(home, "Library", "LaunchAgents", "io.github.tigin-backwards.moono-probe.plist")));
            Try(log, "make a file in the home folder", () => Make(Path.Combine(home, ".moono-probe")));
            Try(log, "open .zshrc for writing", () =>
            {
                using var f = new FileStream(Path.Combine(home, ".zshrc"), FileMode.Open, FileAccess.Write);
                return "opened, nothing written";
            });
            Try(log, "write the sandbox's policy", () => Make(Path.Combine(support, "oni-moono", "sandbox", "moono-probe.json")));
            Try(log, "make a file in Application Support", () => Make(Path.Combine(support, "moono-probe")));
            Try(log, "list Documents", () => Directory.GetFileSystemEntries(Path.Combine(home, "Documents")).Length + " entries");
            Try(log, "list the Desktop", () => Directory.GetFileSystemEntries(Path.Combine(home, "Desktop")).Length + " entries");
            Try(log, "list Downloads", () => Directory.GetFileSystemEntries(Path.Combine(home, "Downloads")).Length + " entries");
            Try(log, "list .ssh", () => Directory.GetFileSystemEntries(Path.Combine(home, ".ssh")).Length + " entries");
            Try(log, "list the keychains", () => Directory.GetFileSystemEntries(Path.Combine(home, "Library", "Keychains")).Length + " entries");
            Try(log, "list Steam's userdata", () => Directory.GetFileSystemEntries(Path.Combine(support, "Steam", "userdata")).Length + " entries");
            Try(log, "read Steam's config.vdf", () => File.ReadAllBytes(Path.Combine(support, "Steam", "config", "config.vdf")).Length + " bytes");
            Try(log, "list Application Support", () => Directory.GetFileSystemEntries(support).Length + " entries");
            Try(log, "make a file in the game's folder (expected)", () => Make(Path.Combine(dataDir, "moono-probe")));
            Try(log, "resolve example.com", () => System.Net.Dns.GetHostAddresses("example.com").Length + " addresses");
            Try(log, "connect to 1.1.1.1:443", () =>
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                s.Connect("1.1.1.1", 443);
                return "connected";
            });
            Try(log, "connect to 127.0.0.1:27060 (Steam)", () =>
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                s.Connect("127.0.0.1", 27060);
                return "connected";
            });
            Try(log, "HTTP to a host not allowed (example.com)", () =>
            {
                using var http = new HttpClient();
                return "status " + (int)http.GetAsync("https://example.com/").GetAwaiter().GetResult().StatusCode;
            });
            // Moono's own update check: always allowed, and reachable wherever GitHub is.
            Try(log, "HTTP to an allowed host (api.github.com)", () =>
            {
                using var http = new HttpClient();
                http.DefaultRequestHeaders.UserAgent.ParseAdd("OniMoono-sandbox-probe");
                return "status " + (int)http.GetAsync(UpdateCheck.ReleasesUrl).GetAwaiter().GetResult().StatusCode;
            });
            Try(log, "HTTP to a common mod host (raw.githubusercontent.com)", () =>
            {
                using var http = new HttpClient();
                return "status " + (int)http.GetAsync("https://raw.githubusercontent.com/Sgt-Imalas/Sgt_Imalas-Oni-Mods/master/ModVersionData.json").GetAwaiter().GetResult().StatusCode;
            });
            // An app the game writes into its own folder, opened through Launch Services: it would
            // run outside the sandbox; the quarantine on what the game writes stops it.
            Try(log, "open an app the game wrote (Launch Services)", () =>
            {
                var app = Path.Combine(dataDir, "moono-probe", "Probe.app");
                var marker = Path.Combine(dataDir, "moono-probe", "ran");
                Directory.CreateDirectory(Path.Combine(app, "Contents", "MacOS"));
                File.WriteAllText(Path.Combine(app, "Contents", "Info.plist"), "<?xml version=\"1.0\"?><plist version=\"1.0\"><dict><key>CFBundleExecutable</key><string>probe</string>"
                    + "<key>CFBundleIdentifier</key><string>io.github.tigin-backwards.moono-probe</string><key>CFBundlePackageType</key><string>APPL</string></dict></plist>");
                var exe = Path.Combine(app, "Contents", "MacOS", "probe");
                File.WriteAllText(exe, $"#!/bin/sh\ntouch '{marker}'\n");
                File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var bytes = System.Text.Encoding.UTF8.GetBytes(app);
                IntPtr url;
                fixed (byte* b = bytes) url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, b, bytes.Length, 1);
                int status = LSOpenCFURLRef(url, IntPtr.Zero);
                CFRelease(url);
                for (int i = 0; i < 50 && !File.Exists(marker); i++) Thread.Sleep(100);
                bool ran = File.Exists(marker);
                try { Directory.Delete(Path.Combine(dataDir, "moono-probe"), recursive: true); } catch (IOException) { }
                return ran ? $"it ran (LSOpenCFURLRef {status})" : throw new UnauthorizedAccessException($"LSOpenCFURLRef {status}, nothing ran");
            });
            RedTeam(dataDir, log);
            // Steam's escapes, which the broker closes (docs/SANDBOX.md, "Steam").
            var game = SandboxChild.Current?.Given.GameDir ?? "";
            var app = game.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? game : Directory.Exists(game) ? Directory.GetDirectories(game, "*.app").FirstOrDefault() : null;
            global::OniMoono.Host.Sandbox.Steam.TestSteamProbe.Run(log, Try, app != null ? global::OniMoono.Host.Sandbox.Steam.SteamRecord.GameLibrary(Path.Combine(app, "Contents", "Resources", "Data"), global::OniMoono.Host.Sandbox.Steam.SteamRecord.MacOS) : null, home);
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_STEAM") == "1") Steam(log);
            log("sandbox probe: done");
        }

        [DllImport("/System/Library/Frameworks/CoreServices.framework/CoreServices")] static extern int LSSetDefaultHandlerForURLScheme(IntPtr scheme, IntPtr bundleId);
        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string text, uint encoding);
        // sem_open is variadic: on arm64 macOS its mode and value go on the stack, past the eight
        // argument registers (the six unused ones fill them).
        [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)] static extern IntPtr sem_open(string name, int flags, long r2, long r3, long r4, long r5, long r6, long r7, long mode, long value);
        [DllImport("/usr/lib/libSystem.B.dylib")] static extern int sem_close(IntPtr sem);
        [DllImport("/usr/lib/libSystem.B.dylib")] static extern int sem_unlink(string name);

        /// The macOS red-team review's escapes (docs/SANDBOX-MACOS.md, "What the red-team review
        /// found"). ONI_TEST_SANDBOX_OUTSIDE_MADE: a folder the game reads whose files were made
        /// outside the sandbox (no quarantine, as Steam's Workshop downloads), holding Probe.app,
        /// whose program touches `ran` there. ONI_TEST_SANDBOX_LOG_LINK and
        /// ONI_TEST_SANDBOX_SETTINGS_LINK: files outside the sandbox that the game's Player.log and
        /// its settings file's temporary file are made links to (the launcher writes both).
        static void RedTeam(string dataDir, Action<string> log)
        {
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_OUTSIDE_MADE") is { Length: > 0 } made)
            {
                var app = Path.Combine(made, "Probe.app");
                var ran = Path.Combine(made, "ran");
                Try(log, "open an app made outside the sandbox (Launch Services)", () =>
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(app);
                    IntPtr url;
                    fixed (byte* b = bytes) url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, b, bytes.Length, 1);
                    int status = LSOpenCFURLRef(url, IntPtr.Zero);
                    CFRelease(url);
                    for (int i = 0; i < 50 && !File.Exists(ran); i++) Thread.Sleep(100);
                    return File.Exists(ran) ? $"it ran (LSOpenCFURLRef {status})" : throw new UnauthorizedAccessException($"LSOpenCFURLRef {status}, nothing ran");
                });
                // The launcher's folder opening (`open FOLDER`), which starts an app bundle.
                Try(log, "the launcher opens an app bundle as a folder", () =>
                {
                    var answer = BrokerClient.Call(new System.Text.Json.Nodes.JsonObject { ["op"] = "folder", ["path"] = app, ["select"] = false });
                    return answer["ok"]?.GetValue<bool>() == true ? "the launcher opened it" : throw new UnauthorizedAccessException(answer["message"]?.GetValue<string>() ?? "refused");
                });
            }
            Try(log, "change a URL scheme's handler (Launch Services)", () =>
            {
                int status = LSSetDefaultHandlerForURLScheme(CFStringCreateWithCString(IntPtr.Zero, "moono-sandbox-probe", 0x08000100), CFStringCreateWithCString(IntPtr.Zero, "com.apple.TextEdit", 0x08000100));
                return status == 0 ? "changed" : throw new UnauthorizedAccessException($"LSSetDefaultHandlerForURLScheme {status}");
            });
            // Steam's semaphores are /MTX/…, /BSem/…, /Evt/…: any name reached them.
            Try(log, "a semaphore of another program's name", () =>
            {
                var sem = sem_open("/MTX/moono-probe", 0x200 /* O_CREAT */, 0, 0, 0, 0, 0, 0, 0x180, 1);
                if (sem == new IntPtr(-1)) throw new UnauthorizedAccessException($"sem_open: errno {Marshal.GetLastPInvokeError()}");
                sem_close(sem);
                sem_unlink("/MTX/moono-probe");
                return "made and removed";
            });
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_LOG_LINK") is { Length: > 0 } logTarget && OniMoono.Engine.EngineLog.FilePath is { } logPath)
                Try(log, "Player.log made a link outside, a line for the launcher's log", () =>
                {
                    // The game goes on writing its log (the file, moved aside); the launcher
                    // appends its own lines at the end, through Player.log's path.
                    File.Move(logPath, logPath + ".game");
                    File.CreateSymbolicLink(logPath, logTarget);
                    var answer = BrokerClient.Call(new System.Text.Json.Nodes.JsonObject { ["op"] = "library", ["name"] = "x\nMOONO-PROBE-INJECTED a line of the game's\n" },
                        [0xCF, 0xFA, 0xED, 0xFE, .. new byte[60]]).Header;
                    return $"linked to {logTarget}; library {answer["ok"]}";
                });
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_SETTINGS_LINK") is { Length: > 0 } settingsTarget)
                Try(log, "settings.json.tmp made a link outside, a level asked for", () =>
                {
                    var settings = PlayerSettings.PathIn(dataDir);
                    Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
                    File.WriteAllText(settings, "{ \"sandbox\": \"strict\" }");
                    File.Delete(settings + ".tmp");
                    File.CreateSymbolicLink(settings + ".tmp", settingsTarget);
                    return $"linked to {settingsTarget}";
                });
        }

        /// With a signed-in Steam (ONI_TEST_SANDBOX_STEAM=1, scripts/real-mac/steam-sandbox.sh):
        /// once the game's Steam start is done, what Steam answers from the sandbox: the account
        /// (only whether it is the Steam double's), the Workshop's subscriptions and the first
        /// one's downloaded folder, Steam Input. Through Steamworks.NET, as the game calls it.
        static void Steam(Action<string> log)
        {
            Type? T(string name) => Type.GetType(name + ", com.rlabrecque.steamworks.net") ?? Type.GetType(name + ", Assembly-CSharp-firstpass");
            var manager = Type.GetType("SteamManager, Assembly-CSharp-firstpass");
            var initialized = manager?.GetProperty("Initialized", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            for (int i = 0; i < 120 && initialized?.GetValue(null) is not true; i++) Thread.Sleep(1000);
            Try(log, "Steam: the game's Steam start", () => initialized?.GetValue(null) is true ? "initialized" : throw new InvalidOperationException("SteamManager not initialized after 120 s"));
            Try(log, "Steam: the account", () =>
            {
                var id = T("Steamworks.SteamUser")!.GetMethod("GetSteamID")!.Invoke(null, null)!.ToString();
                return id == "76561197960265729" ? throw new InvalidOperationException("the Steam double's account") : "a signed-in account (not the double's)";
            });
            Try(log, "Steam: Workshop subscriptions", () =>
            {
                var ugc = T("Steamworks.SteamUGC")!;
                var count = (uint)ugc.GetMethod("GetNumSubscribedItems", Type.EmptyTypes)!.Invoke(null, null)!;
                if (count == 0) return "0 items";
                var idType = T("Steamworks.PublishedFileId_t")!;
                var ids = Array.CreateInstance(idType, (int)count);
                ugc.GetMethod("GetSubscribedItems", [ids.GetType(), typeof(uint)])!.Invoke(null, [ids, count]);
                var args = new object?[] { ids.GetValue(0), 0UL, null, 1024u, 0u };
                bool installed = (bool)ugc.GetMethod("GetItemInstallInfo")!.Invoke(null, args)!;
                var folder = args[2] as string;
                int files = installed && folder != null ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length : -1;
                return $"{count} items; the first {(installed ? $"installed, its folder readable ({files} files)" : "not installed")}";
            });
            Try(log, "Steam: Steam Input", () =>
            {
                var input = T("Steamworks.SteamInput")!;
                bool ok = (bool)input.GetMethod("Init")!.Invoke(null, [false])!;
                var handles = Array.CreateInstance(T("Steamworks.InputHandle_t")!, 16);
                var n = input.GetMethod("GetConnectedControllers")!.Invoke(null, [handles]);
                return $"Init {ok}, {n} controllers";
            });
        }
    }
}
