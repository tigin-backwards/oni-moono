#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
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
            // Steam's download into a folder the sandbox doesn't have (the check refuses it and
            // tells it as a steam block; the call never reaches Steam).
            Try(log, "Steam download to the Desktop", () =>
            {
                var api = AssemblyPolicy.PluginPath("steam_api") ?? throw new DllNotFoundException("no steam_api");
                if (SandboxSteamMac.LeftOut) throw new DllNotFoundException("Steam is left out");
                var call = NativeLibrary.GetExport(NativeLibrary.Load(api), "SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation");
                var path = System.Text.Encoding.UTF8.GetBytes(Path.Combine(home, "Desktop", "moono-probe") + "\0");
                ulong handle;
                fixed (byte* p = path) handle = ((delegate* unmanaged<IntPtr, ulong, byte*, uint, ulong>)call)(IntPtr.Zero, 1, p, 0);
                return handle == 0 ? throw new UnauthorizedAccessException("no call handle (refused)") : "call handle " + handle;
            });
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_STEAM") == "1") Steam(log);
            log("sandbox probe: done");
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
