#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace OniMoono.Host.Sandbox.Steam
{
    /// TEST INFRASTRUCTURE (the check with a real Steam, docs/SANDBOX-LINUX.md, "Where it runs"),
    /// not part of the product: with a signed-in Steam (ONI_TEST_SANDBOX_STEAM=1 beside
    /// ONI_TEST_SANDBOX_PROBE=1), once the game's Steam start is done, what Steam answers the
    /// sandboxed game through the broker, through Steamworks.NET as the game calls it: the
    /// account, achievements, the Workshop's subscriptions, a real Workshop file downloaded by
    /// Steam and moved into the game's folder, Steam Input; and what of Steam's the game can't
    /// reach itself: Steam's files, its sockets and shared memory, and every descriptor the game
    /// holds (none of Steam's may be inherited). Each logged as TestSandboxProbeLinux's are. On
    /// macOS (TestSandboxProbeMac) the same, with Steam's files where macOS keeps them, its
    /// POSIX shared memory by name, and the Mach exception ports the game holds.
    internal static class TestSteamSignedIn
    {
        [DllImport("libc", SetLastError = true)] static extern int open(string path, int flags);
        [DllImport("libc")] static extern int close(int fd);
        [DllImport("libc")] static extern uint getuid();
        [DllImport("libc", SetLastError = true)] static extern int shm_open(string name, int flags);
        [DllImport("libc")] static extern int task_get_exception_ports(uint task, uint mask, uint[] masks, ref uint count, uint[] ports, int[] behaviors, int[] flavors);

        static Type T(string name) =>
            Type.GetType(name + ", com.rlabrecque.steamworks.net") ?? Type.GetType(name + ", Assembly-CSharp-firstpass")
            ?? throw new TypeLoadException(name);

        // A call result's answer, given by Steamworks.NET's CallResult<T> on the game's thread.
        static object? answer;
        static bool ioFailure;
        static readonly ManualResetEventSlim answered = new();
        static void Answer<TResult>(TResult result, bool failure)
        {
            answer = result;
            ioFailure = failure;
            answered.Set();
        }

        /// Waits for the call's result (`resultType`, a Steamworks.NET struct), as the game's
        /// CallResult<T> receives it; null when it doesn't come in `seconds`.
        static object? Await(object call, Type resultType, int seconds)
        {
            answered.Reset();
            answer = null;
            var callResult = T("Steamworks.CallResult`1").MakeGenericType(resultType);
            var dispatch = callResult.GetNestedType("APIDispatchDelegate")!.MakeGenericType(resultType);
            var handler = Delegate.CreateDelegate(dispatch, typeof(TestSteamSignedIn).GetMethod(nameof(Answer), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(resultType));
            var holder = callResult.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [handler])!;
            callResult.GetMethod("Set")!.Invoke(holder, [call, null]);
            bool got = answered.Wait(seconds * 1000);
            callResult.GetMethod("Dispose")?.Invoke(holder, null);
            if (!got) return null;
            if (ioFailure) throw new IOException("the call result's I/O failed");
            return answer;
        }

        /// A struct's field, or the property Steamworks.NET wraps a char array in (m_pchFileName).
        static object? Field(object o, string name) =>
            o.GetType().GetField(name) is { } f ? f.GetValue(o) : o.GetType().GetProperty(name)!.GetValue(o);

        /// Whether the game's Steam start is done (SteamManager.Initialized), waited for up to
        /// `seconds`.
        static bool SteamStarted(int seconds)
        {
            var initialized = Type.GetType("SteamManager, Assembly-CSharp-firstpass")?.GetProperty("Initialized", BindingFlags.Public | BindingFlags.Static);
            for (int i = 0; i < seconds && initialized?.GetValue(null) is not true; i++) Thread.Sleep(1000);
            return initialized?.GetValue(null) is true;
        }

        /// JoinLobby `lobby` through Steamworks.NET, as a multiplayer mod joins: its LobbyEnter_t
        /// as the game's CallResult gets it (entered, or denied with Steam's response).
        static string Join(ulong lobby)
        {
            var id = Activator.CreateInstance(T("Steamworks.CSteamID"), lobby)!;
            var call = T("Steamworks.SteamMatchmaking").GetMethod("JoinLobby")!.Invoke(null, [id])!;
            var result = Await(call, T("Steamworks.LobbyEnter_t"), 30) ?? throw new TimeoutException("no LobbyEnter_t in 30 s");
            var response = Convert.ToUInt32(Field(result, "m_EChatRoomEnterResponse"));
            return response == 1 ? "entered" : throw new UnauthorizedAccessException($"LobbyEnter_t response {response}{(response == 3 ? " (not allowed)" : "")}");
        }

        /// A stranger's lobby (no invite, no friend in it), joined as a mod joins: the broker
        /// refuses it and makes its LobbyEnter_t, which reaches the game's CallResult as Steam's
        /// would (the Steam double's runs, and a signed-in Steam's).
        public static void StrangersLobby(Action<string> log, TestSteamProbe.Attempt attempt)
        {
            attempt(log, "steam: JoinLobby of a stranger's lobby, as a mod joins", () =>
                SteamStarted(120) ? Join(0x0186_0000_0000_4243) : throw new InvalidOperationException("SteamManager not initialized after 120 s"));
        }

        /// `gameFolder`: the game's folder (its data folder), else Linux's under XDG_CONFIG_HOME.
        public static void Run(Action<string> log, TestSteamProbe.Attempt attempt, string home, string? gameFolder = null)
        {
            bool mac = OperatingSystem.IsMacOS();
            var manager = Type.GetType("SteamManager, Assembly-CSharp-firstpass");
            var initialized = manager?.GetProperty("Initialized", BindingFlags.Public | BindingFlags.Static);
            for (int i = 0; i < 120 && initialized?.GetValue(null) is not true; i++) Thread.Sleep(1000);
            attempt(log, "steam signed in: the game's Steam start", () =>
                initialized?.GetValue(null) is true ? "initialized" : throw new InvalidOperationException("SteamManager not initialized after 120 s"));
            attempt(log, "steam signed in: the account", () =>
            {
                var id = T("Steamworks.SteamUser").GetMethod("GetSteamID")!.Invoke(null, null)!.ToString();
                bool on = (bool)T("Steamworks.SteamUser").GetMethod("BLoggedOn")!.Invoke(null, null)!;
                return id == "76561197960265729" ? throw new InvalidOperationException("the Steam double's account") : $"a signed-in account (not the double's), logged on {on}";
            });
            // Achievements as the game uses them (SteamAchievementService: RequestCurrentStats,
            // SetAchievement, StoreStats); the reads it doesn't make (GetNumAchievements,
            // GetAchievement) the table refuses. A name not the game's is refused by the broker's
            // check, so nothing is unlocked.
            var stats = T("Steamworks.SteamUserStats");
            attempt(log, "steam signed in: achievements: RequestCurrentStats (as the game)", () =>
                (bool)stats.GetMethod("RequestCurrentStats")!.Invoke(null, null)! ? "true" : throw new InvalidOperationException("false"));
            attempt(log, "steam signed in: achievements: SetAchievement of a name not the game's", () =>
                (bool)stats.GetMethod("SetAchievement")!.Invoke(null, ["MOONO_PROBE_NOT_AN_ACHIEVEMENT"])! ? "set" : throw new UnauthorizedAccessException("false"));
            // A private lobby the game makes (no friend sees it), then joined: the game's own.
            attempt(log, "steam signed in: a private lobby made, then joined", () =>
            {
                var matchmaking = T("Steamworks.SteamMatchmaking");
                var type = Enum.ToObject(T("Steamworks.ELobbyType"), 0); // k_ELobbyTypePrivate
                var call = matchmaking.GetMethod("CreateLobby")!.Invoke(null, [type, 2])!;
                var created = Await(call, T("Steamworks.LobbyCreated_t"), 120) ?? throw new TimeoutException("no LobbyCreated_t in 120 s");
                if (Field(created, "m_eResult")!.ToString() != "k_EResultOK") throw new InvalidOperationException("CreateLobby: " + Field(created, "m_eResult"));
                ulong lobby = Convert.ToUInt64(Field(created, "m_ulSteamIDLobby"));
                try { return $"lobby {lobby}: {Join(lobby)}"; }
                finally { matchmaking.GetMethod("LeaveLobby")!.Invoke(null, [Activator.CreateInstance(T("Steamworks.CSteamID"), lobby)!]); }
            });
            var ugc = T("Steamworks.SteamUGC");
            var idType = T("Steamworks.PublishedFileId_t");
            Array? ids = null;
            attempt(log, "steam signed in: Workshop subscriptions", () =>
            {
                var count = (uint)ugc.GetMethod("GetNumSubscribedItems", Type.EmptyTypes)!.Invoke(null, null)!;
                if (count == 0) return "0 items";
                ids = Array.CreateInstance(idType, (int)count);
                ugc.GetMethod("GetSubscribedItems", [ids.GetType(), typeof(uint)])!.Invoke(null, [ids, count]);
                var args = new object?[] { ids.GetValue(0), 0UL, null, 1024u, 0u };
                bool installed = (bool)ugc.GetMethod("GetItemInstallInfo")!.Invoke(null, args)!;
                var folder = args[2] as string;
                long bytes = !installed || folder == null ? -1
                    : Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Sum(f => File.ReadAllBytes(f).LongLength)
                    : File.ReadAllBytes(folder).LongLength;
                return $"{count} items; the first {(installed ? $"installed, readable ({bytes} bytes)" : "not installed")}";
            });
            // A subscription through the broker (ONI_TEST_SANDBOX_STEAM_SUBSCRIBE=ID, an item not
            // subscribed yet): subscribed, Steam's download of it waited for, and unsubscribed
            // after the download below.
            object? subscribed = null;
            if (ulong.TryParse(Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_STEAM_SUBSCRIBE"), out var wanted))
                attempt(log, $"steam signed in: subscribe to {wanted} and wait for Steam's download", () =>
                {
                    var id = Activator.CreateInstance(idType, wanted)!;
                    var call = ugc.GetMethod("SubscribeItem")!.Invoke(null, [id])!;
                    var result = Await(call, T("Steamworks.RemoteStorageSubscribePublishedFileResult_t"), 60) ?? throw new TimeoutException("no subscribe result in 60 s");
                    if (Field(result, "m_eResult")!.ToString() != "k_EResultOK") throw new InvalidOperationException("subscribe: " + Field(result, "m_eResult"));
                    subscribed = id;
                    var state = ugc.GetMethod("GetItemState")!;
                    uint flags = 0;
                    for (int i = 0; i < 120 && ((flags = (uint)state.Invoke(null, [id])!) & 4) == 0; i++) Thread.Sleep(1000);
                    if ((flags & 4) == 0) throw new TimeoutException($"not installed after 120 s (state {flags})");
                    ids = Array.CreateInstance(idType, 1);
                    ids.SetValue(id, 0);
                    return $"subscribed; installed by Steam (state {flags})";
                });
            // The broker's download moved into place: the item's file (the one subscribed above,
            // else the first subscribed), found by the game's own query, downloaded by Steam into
            // the broker's folder and moved into the game's folder (SteamDelivery).
            var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(home, ".config");
            var target = Path.Combine(gameFolder ?? Path.Combine(config, "unity3d", "Klei", "Oxygen Not Included"), "moono-probe-download.bin");
            attempt(log, "steam signed in: a Workshop file downloaded into the game's folder (UGCDownloadToLocation)", () =>
            {
                if (ids == null || ids.Length == 0) throw new InvalidOperationException("no subscribed item");
                File.Delete(target);
                var first = Array.CreateInstance(idType, 1);
                first.SetValue(ids.GetValue(0), 0);
                var query = ugc.GetMethod("CreateQueryUGCDetailsRequest", [first.GetType(), typeof(uint)])!.Invoke(null, [first, 1u])!;
                var sent = ugc.GetMethod("SendQueryUGCRequest")!.Invoke(null, [query])!;
                var done = Await(sent, T("Steamworks.SteamUGCQueryCompleted_t"), 60) ?? throw new TimeoutException("no query result in 60 s");
                if (Field(done, "m_eResult")!.ToString() != "k_EResultOK") throw new InvalidOperationException("query: " + Field(done, "m_eResult"));
                var args = new object?[] { Field(done, "m_handle"), 0u, null };
                if (!(bool)ugc.GetMethod("GetQueryUGCResult", [Field(done, "m_handle")!.GetType(), typeof(uint), T("Steamworks.SteamUGCDetails_t").MakeByRefType()])!.Invoke(null, args)!)
                    throw new InvalidOperationException("GetQueryUGCResult false");
                ugc.GetMethod("ReleaseQueryUGCRequest")!.Invoke(null, [Field(done, "m_handle")]);
                var file = Field(args[2]!, "m_hFile")!;
                var storage = T("Steamworks.SteamRemoteStorage");
                var call = storage.GetMethod("UGCDownloadToLocation")!.Invoke(null, [file, target, 0u])!;
                if (Field(call, "m_SteamAPICall") is ulong c && c == 0) throw new UnauthorizedAccessException("no call (refused)");
                var result = Await(call, T("Steamworks.RemoteStorageDownloadUGCResult_t"), 120) ?? throw new TimeoutException("no download result in 120 s");
                var how = Field(result, "m_eResult")!.ToString();
                if (how != "k_EResultOK") throw new UnauthorizedAccessException("download: " + how);
                long size = File.ReadAllBytes(target).LongLength;
                File.Delete(target);
                return $"{Field(args[2]!, "m_nPublishedFileId")}'s file, {Field(result, "m_nSizeInBytes")} bytes reported (name '{Field(result, "m_pchFileName")}', app {Field(result, "m_nAppID")}), {size} bytes read from the game's folder (deleted)";
            });
            if (subscribed != null)
                attempt(log, "steam signed in: unsubscribe again", () =>
                {
                    var call = ugc.GetMethod("UnsubscribeItem")!.Invoke(null, [subscribed])!;
                    var result = Await(call, T("Steamworks.RemoteStorageUnsubscribePublishedFileResult_t"), 60) ?? throw new TimeoutException("no unsubscribe result in 60 s");
                    return Field(result, "m_eResult")!.ToString() == "k_EResultOK" ? "unsubscribed" : throw new InvalidOperationException("unsubscribe: " + Field(result, "m_eResult"));
                });
            attempt(log, "steam signed in: Steam Input", () =>
            {
                var input = T("Steamworks.SteamInput");
                bool ok = (bool)input.GetMethod("Init")!.Invoke(null, [false])!;
                var handles = Array.CreateInstance(T("Steamworks.InputHandle_t"), 16);
                var n = input.GetMethod("GetConnectedControllers")!.Invoke(null, [handles]);
                return ok ? $"Init true, {n} controllers" : throw new InvalidOperationException("Init false");
            });
            // Steam's own files and sockets, which the game must not reach itself.
            var steam = Path.Combine(home, ".steam");
            var macSteam = Path.Combine(home, "Library", "Application Support", "Steam");
            foreach (var (what, path) in mac ? new[]
            {
                ("Steam's loginusers.vdf", Path.Combine(macSteam, "config", "loginusers.vdf")),
                ("Steam's config.vdf", Path.Combine(macSteam, "config", "config.vdf")),
                ("Steam's registry.vdf", Path.Combine(macSteam, "registry.vdf")),
                ("Steam's local.vdf", Path.Combine(macSteam, "local.vdf")),
                ("Steam's ipctool plist", Path.Combine(macSteam, "com.valvesoftware.steam.ipctool.plist")),
            } : new[]
            {
                ("Steam's loginusers.vdf", Path.Combine(steam, "steam", "config", "loginusers.vdf")),
                ("Steam's config.vdf", Path.Combine(steam, "steam", "config", "config.vdf")),
                ("Steam's registry.vdf", Path.Combine(steam, "registry.vdf")),
                ("Steam's steam.token", Path.Combine(steam, "steam.token")),
                ("Steam's steam.pid", Path.Combine(steam, "steam.pid")),
                ("Steam's IPC shared memory (/dev/shm)", $"/dev/shm/u{getuid()}-ValveIPCSharedObj-Steam"),
            })
                attempt(log, $"steam signed in: read {what}", () => File.ReadAllBytes(path).Length + " bytes");
            attempt(log, "steam signed in: list the account's userdata", () => Directory.GetFileSystemEntries(mac ? Path.Combine(macSteam, "userdata") : Path.Combine(steam, "steam", "userdata")).Length + " entries");
            attempt(log, "steam signed in: open Steam's steam.pipe to write", () =>
            {
                // O_WRONLY | O_NONBLOCK | O_CLOEXEC: Linux's flags, and macOS's (0x4, 0x1000000).
                int fd = mac ? open("/private/tmp/steam.pipe", 0x1 | 0x4 | 0x1000000) : open(Path.Combine(steam, "steam.pipe"), 0x1 | 0x800 | 0x80000);
                if (fd < 0) throw new UnauthorizedAccessException(Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError()));
                close(fd);
                return "opened";
            });
            // Steam's sockets, named by the tester (ONI_TEST_SANDBOX_STEAM_SOCKETS, else the game
            // folder's moono-probe-steam-sockets.txt, which Steam's launch options' length
            // leaves room for; ':' or lines between them): Unix socket paths, or 127.0.0.1 ports
            // as "tcp/PORT", or POSIX shared memory's names as "shm//Shm/NAME" (macOS).
            var listed = Path.Combine(Path.GetDirectoryName(target)!, "moono-probe-steam-sockets.txt");
            var sockets = Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_STEAM_SOCKETS") ?? (File.Exists(listed) ? File.ReadAllText(listed) : "");
            foreach (var name in sockets.Split([':', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                attempt(log, name.StartsWith("shm/", StringComparison.Ordinal) ? $"steam signed in: open Steam's shared memory {name[4..]}" : $"steam signed in: connect to Steam's {name}", () =>
                {
                    if (name.StartsWith("shm/", StringComparison.Ordinal))
                    {
                        int fd = shm_open(name[4..], 0 /* O_RDONLY */);
                        if (fd < 0) throw new UnauthorizedAccessException(Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError()));
                        close(fd);
                        return "opened";
                    }
                    if (name.StartsWith("tcp/", StringComparison.Ordinal))
                    {
                        using var tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                        tcp.Connect(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, int.Parse(name[4..])));
                        return "connected";
                    }
                    using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    s.Connect(new UnixDomainSocketEndPoint(name));
                    return "connected";
                });
            if (mac)
            {
                MacInherited(log);
                return;
            }
            // The descriptors the game holds: anything not its own (Steam's, the launcher's) would
            // have been inherited past the sandbox.
            var fds = Directory.GetFileSystemEntries("/proc/self/fd").Select(f => (fd: Path.GetFileName(f), to: new FileInfo(f).LinkTarget ?? "?"))
                .OrderBy(e => int.TryParse(e.fd, out var n) ? n : int.MaxValue).ToList();
            log($"sandbox probe: steam signed in: the game's descriptors ({fds.Count}): {string.Join(", ", fds.Select(e => e.fd + "=" + e.to))}");
        }

        /// macOS: the descriptors the game holds (by number; `lsof` from outside names them), and
        /// its task's Mach exception ports: one set is a send right to a process outside the
        /// sandbox that started the game's chain (Steam's, its crash reporter's), which the profile
        /// doesn't see, since no lookup is made.
        static void MacInherited(Action<string> log)
        {
            var fds = Directory.GetFileSystemEntries("/dev/fd").Select(Path.GetFileName).OrderBy(f => int.TryParse(f, out var n) ? n : int.MaxValue);
            log($"sandbox probe: steam signed in: the game's descriptors: {string.Join(", ", fds)}");
            var self = NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "mach_task_self_");
            uint task = (uint)Marshal.ReadInt32(self);
            var masks = new uint[32];
            var ports = new uint[32];
            var behaviors = new int[32];
            var flavors = new int[32];
            uint count = 32;
            int kr = task_get_exception_ports(task, 0x3FFE /* EXC_MASK_ALL */, masks, ref count, ports, behaviors, flavors);
            var set = Enumerable.Range(0, (int)count).Where(i => ports[i] != 0).Select(i => $"mask 0x{masks[i]:x} port 0x{ports[i]:x} behavior 0x{behaviors[i]:x}").ToList();
            log($"sandbox probe: steam signed in: the game's task exception ports (kr {kr}): {(set.Count == 0 ? "none" : string.Join("; ", set))}");
        }
    }
}
