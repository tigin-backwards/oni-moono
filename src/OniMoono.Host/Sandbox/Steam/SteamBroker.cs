#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;

namespace OniMoono.Host.Sandbox.Steam
{
    /// The Steam broker (docs/SANDBOX.md, "Steam"): in the launcher, outside the sandbox, Valve's
    /// steam_api64 (the game's own copy) loaded and started as the game (app 457140), its
    /// callbacks taken by manual dispatch, and the stand-in's calls answered over the launcher's
    /// pipe (SteamBrokerCore: the table and the checks). What the game asks every frame comes
    /// through shared memory the broker fills (SteamShared): callbacks and call results, the
    /// messages received on the game's connections, Steam Input's state. The game never holds a
    /// pointer, a handle or a path of Steam's: only the values the broker passes back.
    [SupportedOSPlatform("windows")]
    internal sealed unsafe class SteamBroker : IDisposable, ISteamLive
    {
        readonly nint[] fns = new nint[SteamExports.All.Length];
        readonly Dictionary<string, nint> interfaces = new(StringComparer.Ordinal);
        readonly Action<string> log;
        readonly nint section, readerSection;
        readonly SteamShared shared;
        readonly Thread? pump;
        readonly object pumping = new();
        volatile bool stopping;
        int pipe, user, gamePid;
        ulong me;
        public readonly bool Started;
        public readonly SteamBrokerCore Core;
        readonly List<string> hello = new();
        readonly string language = "english";
        readonly bool china, deck;

        /// Valve's library at `library` (the game's steam_api64, or a test run's double), the
        /// table (with the policy's choices and the installed bindings' changes), the checks'
        /// folders. Never throws: a broker that can't start Steam answers that it didn't.
        public SteamBroker(string library, SandboxPolicy policy, SteamChecks checks, IReadOnlyDictionary<string, string> changed, Action<string> log)
        {
            this.log = log;
            checks.Live = this;
            var missing = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                var lib = NativeLibrary.Load(library);
                for (int i = 0; i < fns.Length; i++)
                    if (NativeLibrary.TryGetExport(lib, SteamExports.All[i].Name, out var fn)) fns[i] = fn;
                    else missing.Add(SteamExports.All[i].Name);
                if (Environment.GetEnvironmentVariable("SteamAppId") == null) Environment.SetEnvironmentVariable("SteamAppId", "457140");
                if (Environment.GetEnvironmentVariable("SteamGameId") == null) Environment.SetEnvironmentVariable("SteamGameId", "457140");
                Started = Value("SteamAPI_Init") != 0;
                if (Started)
                {
                    Value("SteamAPI_ManualDispatch_Init");
                    pipe = (int)Value("SteamAPI_GetHSteamPipe");
                    user = (int)Value("SteamAPI_GetHSteamUser");
                    FindInterfaces();
                    me = Value("SteamAPI_ISteamUser_GetSteamID");
                    language = Text("SteamAPI_ISteamUtils_GetSteamUILanguage") ?? "english";
                    china = (byte)Value("SteamAPI_ISteamUtils_IsSteamChinaLauncher") != 0;
                    deck = (byte)Value("SteamAPI_ISteamUtils_IsSteamRunningOnSteamDeck") != 0;
                }
                hello.Add(Started
                    ? $"sandbox: Steam started in the broker (outside the sandbox) from {library}: {interfaces.Count} interfaces"
                    : $"sandbox blocked: steam SteamAPI_Init: Steam did not start in the broker (is Steam running and logged in?); the game runs without Steam");
            }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                hello.Add($"sandbox blocked: steam {library}: could not be loaded ({e.Message}); the game runs without Steam");
            }
            var table = SteamTable.Make(SteamTable.Embedded(), policy.SteamUnknownForward, changed, missing, SteamExports.Answers);
            Core = new SteamBrokerCore(table, checks, Invoke, cls => interfaces.GetValueOrDefault(cls)) { Log = log };
            checks.Log = log;
            hello.Add($"sandbox: Steam's table: {table.Count()} of {SteamExports.All.Length} exports{(policy.SteamUnknownForward ? " (steamUnknown: forward)" : "")}");
            foreach (var (name, why) in changed) hello.Add($"sandbox blocked: steam {name.Replace("SteamAPI_", "", StringComparison.Ordinal)}: signature changed since the broker was generated ({why}); refused");
            if (missing.Count > 0) hello.Add($"sandbox: the game's steam_api64 lacks {missing.Count} of the bindings ({string.Join(", ", missing.Take(6))}{(missing.Count > 6 ? ", …" : "")}); refused");
            // Two sections: the ring and Steam's state, which the game maps read-only, and the
            // reader page, the one value the game writes (SteamShared).
            section = CreateFileMappingW(-1, 0, 0x04 /* PAGE_READWRITE */, 0, SteamShared.TotalBytes, null);
            var view = section == 0 ? 0 : MapViewOfFile(section, 0x6, 0, 0, (nuint)SteamShared.TotalBytes);
            readerSection = CreateFileMappingW(-1, 0, 0x04 /* PAGE_READWRITE */, 0, SteamShared.ReaderBytes, null);
            var reader = readerSection == 0 ? 0 : MapViewOfFile(readerSection, 0x6, 0, 0, (nuint)SteamShared.ReaderBytes);
            if (view == 0 || reader == 0) throw new InvalidOperationException("the broker's shared memory could not be made: " + Marshal.GetLastPInvokeError());
            shared = new SteamShared((byte*)view, (byte*)reader);
            shared.Init();
            if (Started)
            {
                pump = new Thread(Pump) { IsBackground = true, Name = "Steam broker" };
                pump.Start();
            }
        }

        // ----- Calling Valve's library -----

        SteamReturn Invoke(SteamWire.Call call)
        {
            SteamReturn r = default;
            var fn = fns[call.Export];
            if (fn != 0) SteamStubs.Invoke(call.Export, fn, call.A, &r);
            return r;
        }

        /// Export `name` with `values` after its interface (the broker's own), `setup` giving
        /// its pointers buffers and `read` taking what it needs before they go.
        T Own<T>(string name, ulong[] values, Action<SteamWire.Call>? setup, Func<SteamWire.Call, SteamReturn, T> read)
        {
            int i = SteamExports.IndexOf(name);
            if (i < 0 || fns[i] == 0) return read(null!, default);
            var e = SteamExports.All[i];
            int self = e.Params.Length > 0 && e.Params[0].Kind == ParamKind.Self ? 1 : 0;
            var all = new ulong[values.Length + self];
            if (self == 1)
            {
                all[0] = (ulong)interfaces.GetValueOrDefault(e.Interface!);
                if (all[0] == 0) return read(null!, default);
            }
            values.CopyTo(all, self);
            using var call = SteamWire.Call.Own(i, all);
            setup?.Invoke(call);
            return read(call, Invoke(call));
        }

        ulong Value(string name, params ulong[] values) => Own(name, values, null, (_, r) => r.Value);

        string? Text(string name, params ulong[] values) => Own(name, values, null, (_, r) => r.Value == 0 ? null : Marshal.PtrToStringUTF8((nint)r.Value));

        /// The interfaces, as Steamworks.NET finds them: ISteamClient by its version, the others
        /// through it, the networking ones as user interfaces.
        void FindInterfaces()
        {
            var client = Own("SteamInternal_CreateInterface", [], c => Str(c, 0, SteamExports.ClientVersion), (_, r) => (nint)r.Value);
            if (client == 0) return;
            interfaces["ISteamClient"] = client;
            foreach (var iface in SteamExports.Interfaces)
            {
                if (iface.Class == "ISteamClient") continue;
                var getter = "SteamAPI_ISteamClient_GetI" + iface.Class[1..];
                int g = SteamExports.IndexOf(getter);
                nint p;
                if (g >= 0)
                {
                    var e = SteamExports.All[g];
                    // (client, [user,] pipe, version)
                    var values = e.Params.Length == 4 ? new ulong[] { (ulong)user, (ulong)pipe, 0 } : [(ulong)pipe, 0];
                    p = Own(getter, values, c => Str(c, e.Params.Length - 1, iface.Version), (_, r) => (nint)r.Value);
                }
                else p = Own("SteamInternal_FindOrCreateUserInterface", [(ulong)user, 0], c => Str(c, 1, iface.Version), (_, r) => (nint)r.Value);
                if (p != 0) interfaces[iface.Class] = p;
            }
        }

        static void Str(SteamWire.Call call, int k, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var b = call.Buffer(k, bytes.Length + 1);
            bytes.CopyTo(new Span<byte>(b, bytes.Length));
        }

        // ----- ISteamLive: the checks' questions -----

        public ulong Me => me;

        public IReadOnlyList<ulong> LobbyMembers(ulong lobby)
        {
            int n = (int)Value("SteamAPI_ISteamMatchmaking_GetNumLobbyMembers", lobby);
            var members = new List<ulong>();
            for (int i = 0; i < n && i < 512; i++) members.Add(Value("SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex", lobby, (ulong)i));
            return members;
        }

        public ulong LobbyOwner(ulong lobby) => Value("SteamAPI_ISteamMatchmaking_GetLobbyOwner", lobby);
        public bool IsFriend(ulong friend) => (byte)Value("SteamAPI_ISteamFriends_HasFriend", friend, 0x04 /* k_EFriendFlagImmediate */) != 0;
        public uint ItemState(ulong item) => (uint)Value("SteamAPI_ISteamUGC_GetItemState", item);

        public (uint Width, uint Height)? ImageSize(int image) =>
            Own("SteamAPI_ISteamUtils_GetImageSize", [(ulong)image, 0, 0], c => { c.Buffer(2, 4); c.Buffer(3, 4); },
                (c, r) => c != null && (byte)r.Value != 0 ? (*(uint*)c.Pointer(2), *(uint*)c.Pointer(3)) : ((uint, uint)?)null);

        public IReadOnlyCollection<string> Achievements()
        {
            uint n = (uint)Value("SteamAPI_ISteamUserStats_GetNumAchievements");
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (uint i = 0; i < n && i < 10_000; i++)
                if (Text("SteamAPI_ISteamUserStats_GetAchievementName", i) is { } name) names.Add(name);
            return names;
        }

        List<uint>? apps;

        public IReadOnlyCollection<uint> Apps()
        {
            if (apps != null) return apps;
            var list = new List<uint> { SteamChecks.OniApp };
            int n = (int)Value("SteamAPI_ISteamApps_GetDLCCount");
            for (int i = 0; i < n && i < 1000; i++)
            {
                uint app = Own("SteamAPI_ISteamApps_BGetDLCDataByIndex", [(ulong)i, 0, 0, 0, 128], c => { c.Buffer(2, 4); c.Buffer(3, 1); c.Buffer(4, 128); },
                    (c, r) => c != null && (byte)r.Value != 0 ? *(uint*)c.Pointer(2) : 0);
                if (app != 0) list.Add(app);
            }
            // Before Steam knows the app's DLCs (at start), asked again next time.
            if (list.Count > 1) apps = list;
            return list;
        }

        (ulong Peer, uint Socket) Connection(uint connection) =>
            Own("SteamAPI_ISteamNetworkingSockets_GetConnectionInfo", [connection, 0], c => c.Buffer(2, SteamExports.SizeOf("SteamNetConnectionInfo_t")), (c, r) =>
            {
                if (c == null || (byte)r.Value == 0) return (0UL, 0u);
                var info = c.Pointer(2);
                var identity = info + SteamChecks.OffsetOf("SteamNetConnectionInfo_t", "m_identityRemote");
                ulong peer = *(int*)identity == 16 ? *(ulong*)(identity + 8) : 0;
                return (peer, *(uint*)(info + SteamChecks.OffsetOf("SteamNetConnectionInfo_t", "m_hListenSocket")));
            });

        public ulong ConnectionPeer(uint connection) => Connection(connection).Peer;
        public uint ConnectionListenSocket(uint connection) => Connection(connection).Socket;

        // ----- The game's side: its hand-over and its calls -----

        /// The game process `child` (pid `pid`) asks for Steam: the shared memory (a handle put in
        /// it), the classes, Steam's state as found at start. A new game (a restart) starts
        /// clean: the earlier one's handles forgotten, the ring emptied.
        public JsonObject Hello(nint child, int pid)
        {
            if (pid != gamePid)
            {
                lock (pumping)
                {
                    Core.Forget();
                    shared.Init();
                }
                gamePid = pid;
            }
            if (!DuplicateHandle(GetCurrentProcess(), section, child, out nint handle, 0x4 /* SECTION_MAP_READ */, false, 0)) handle = 0;
            if (!DuplicateHandle(GetCurrentProcess(), readerSection, child, out nint reader, 0x6 /* SECTION_MAP_READ | SECTION_MAP_WRITE */, false, 0)) reader = 0;
            var table = Core.Table;
            return new JsonObject
            {
                ["ok"] = true,
                ["init"] = Started,
                ["appId"] = SteamChecks.OniApp,
                ["language"] = language,
                ["china"] = china,
                ["deck"] = deck,
                ["section"] = (long)handle,
                ["reader"] = (long)reader,
                ["classes"] = Convert.ToBase64String(table.ClassBytes()),
                ["why"] = new JsonArray(table.Why.Select(w => (JsonNode?)JsonValue.Create(w)).ToArray()),
                ["log"] = new JsonArray(hello.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()),
            };
        }

        /// One connection of the game's (after its `steam` request): calls until it closes.
        public void Serve(Stream stream)
        {
            while (!stopping)
            {
                var message = SteamWire.Receive(stream);
                if (message == null) return;
                byte[] answer;
                if (message.Length >= 3 && BitConverter.ToUInt16(message, 0) == SteamWire.Control) answer = Control(message);
                else answer = Core.Handle(message);
                SteamWire.Send(stream, answer);
            }
        }

        byte[] Control(byte[] message)
        {
            if (message[2] == 1 && message.Length >= 7)
            {
                int channel = BitConverter.ToInt32(message, 3);
                if (channel is >= 0 and <= SteamChecks.MostChannel) lock (Core.Sync) Core.Checks.P2PChannels.Add(channel);
            }
            return [SteamWire.Done];
        }

        // ----- The pump -----

        void Pump()
        {
            long frame = 0;
            while (!stopping)
            {
                try
                {
                    lock (pumping)
                    {
                        Callbacks();
                        Network();
                        if (frame % 3 == 0) Input();
                        if (frame % 50 == 0) shared.Overlay = (byte)Value("SteamAPI_ISteamUtils_IsOverlayEnabled") != 0;
                        shared.Beat = frame;
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    log($"sandbox: Steam broker: {e.GetType().Name}: {e.Message}");
                }
                frame++;
                Thread.Sleep(5);
            }
        }

        void Callbacks()
        {
            Value("SteamAPI_ManualDispatch_RunFrame", (ulong)pipe);
            int msgSize = SteamExports.SizeOf("CallbackMsg_t");
            for (int n = 0; n < 1000; n++)
            {
                bool more = Own("SteamAPI_ManualDispatch_GetNextCallback", [(ulong)pipe, 0], c => c.Buffer(1, msgSize), (c, r) =>
                {
                    if (c == null || (byte)r.Value == 0) return false;
                    var msg = c.Pointer(1);
                    int id = *(int*)(msg + SteamChecks.OffsetOf("CallbackMsg_t", "m_iCallback"));
                    var param = (byte*)*(nint*)(msg + SteamChecks.OffsetOf("CallbackMsg_t", "m_pubParam"));
                    int size = *(int*)(msg + SteamChecks.OffsetOf("CallbackMsg_t", "m_cubParam"));
                    try
                    {
                        if (id == 703 && param != null)
                        {
                            ulong call = *(ulong*)param;
                            int resultId = *(int*)(param + 8);
                            int resultSize = *(int*)(param + 12);
                            if (Core.IsGamesCall(call) && resultSize is >= 0 and <= 1 << 20)
                            {
                                var bytes = new byte[resultSize];
                                bool ok = Own("SteamAPI_ManualDispatch_GetAPICallResult", [(ulong)pipe, call, 0, (ulong)resultSize, (ulong)resultId, 0],
                                    c2 => { c2.Buffer(2, resultSize); c2.Buffer(5, 1); },
                                    (c2, r2) =>
                                    {
                                        if (c2 == null || (byte)r2.Value == 0) return false;
                                        new Span<byte>(c2.Pointer(2), resultSize).CopyTo(bytes);
                                        Core.CallResult(shared, call, resultId, *c2.Pointer(5) != 0, bytes);
                                        return true;
                                    });
                                if (!ok) Core.CallResult(shared, call, resultId, true, bytes);
                            }
                        }
                        else if (param != null && size is >= 0 and <= 1 << 20)
                            Core.Callback(shared, id, new Span<byte>(param, size).ToArray());
                    }
                    finally
                    {
                        Value("SteamAPI_ManualDispatch_FreeLastCallback", (ulong)pipe);
                    }
                    return true;
                });
                if (!more) break;
            }
        }

        void Network()
        {
            uint[] groups, single;
            int[] channels;
            lock (Core.Sync)
            {
                var c = Core.Checks;
                groups = c.PollGroups.ToArray();
                single = c.Connections.Where(x => !c.ConnectionGroup.ContainsKey(x)).ToArray();
                channels = c.P2PChannels.ToArray();
            }
            foreach (var g in groups) Receive("SteamAPI_ISteamNetworkingSockets_ReceiveMessagesOnPollGroup", g, true);
            foreach (var conn in single) Receive("SteamAPI_ISteamNetworkingSockets_ReceiveMessagesOnConnection", conn, false);
            foreach (var channel in channels)
                for (int n = 0; n < 256; n++)
                {
                    uint size = Own("SteamAPI_ISteamNetworking_IsP2PPacketAvailable", [0, (ulong)channel], c => c.Buffer(1, 4),
                        (c, r) => c != null && (byte)r.Value != 0 ? *(uint*)c.Pointer(1) : uint.MaxValue);
                    if (size == uint.MaxValue || size > SteamChecks.MostReliable) break;
                    bool read = Own("SteamAPI_ISteamNetworking_ReadP2PPacket", [0, size, 0, 0, (ulong)channel],
                        c => { c.Buffer(1, size); c.Buffer(3, 4); c.Buffer(4, 8); },
                        (c, r) =>
                        {
                            if (c == null || (byte)r.Value == 0) return false;
                            uint got = Math.Min(*(uint*)c.Pointer(3), size);
                            Span<byte> head = stackalloc byte[12];
                            BitConverter.TryWriteBytes(head, channel);
                            BitConverter.TryWriteBytes(head[4..], *(ulong*)c.Pointer(4));
                            shared.Put(SteamShared.KindP2P, head, new ReadOnlySpan<byte>(c.Pointer(1), (int)got));
                            return true;
                        });
                    if (!read) break;
                }
        }

        void Receive(string export, uint key, bool group)
        {
            const int Most = 64;
            var release = SteamExports.IndexOf("SteamAPI_SteamNetworkingMessage_t_Release");
            Own(export, [key, 0, Most], c => c.Buffer(2, Most * 8), (c, r) =>
            {
                if (c == null) return 0;
                int n = Math.Clamp((int)(uint)r.Value, 0, Most);
                var list = (nint*)c.Pointer(2);
                Span<byte> head = stackalloc byte[SteamStandIn.NetHead];
                for (int i = 0; i < n; i++)
                {
                    var m = (byte*)list[i];
                    if (m == null) continue;
                    int size = *(int*)(m + SteamChecks.OffsetOf("SteamNetworkingMessage_t", "m_cbSize"));
                    var data = (byte*)*(nint*)(m + SteamChecks.OffsetOf("SteamNetworkingMessage_t", "m_pData"));
                    head.Clear();
                    BitConverter.TryWriteBytes(head, key);
                    BitConverter.TryWriteBytes(head[4..], group ? 1 : 0);
                    BitConverter.TryWriteBytes(head[8..], *(uint*)(m + SteamChecks.OffsetOf("SteamNetworkingMessage_t", "m_conn")));
                    BitConverter.TryWriteBytes(head[12..], *(int*)(m + SteamChecks.OffsetOf("SteamNetworkingMessage_t", "m_nChannel")));
                    BitConverter.TryWriteBytes(head[16..], *(int*)(m + SteamChecks.OffsetOf("SteamNetworkingMessage_t", "m_nFlags")));
                    BitConverter.TryWriteBytes(head[20..], *(ushort*)(m + SteamChecks.OffsetOf("SteamNetworkingMessage_t", "m_idxLane")));
                    BitConverter.TryWriteBytes(head[24..], *(long*)(m + SteamChecks.OffsetOf("SteamNetworkingMessage_t", "m_nMessageNumber")));
                    BitConverter.TryWriteBytes(head[32..], *(long*)(m + SteamChecks.OffsetOf("SteamNetworkingMessage_t", "m_nConnUserData")));
                    BitConverter.TryWriteBytes(head[40..], *(long*)(m + SteamChecks.OffsetOf("SteamNetworkingMessage_t", "m_usecTimeReceived")));
                    new ReadOnlySpan<byte>(m + SteamChecks.OffsetOf("SteamNetworkingMessage_t", "m_identityPeer"), 136).CopyTo(head[48..]);
                    if (data != null && size is >= 0 and <= SteamChecks.MostReliable) shared.Put(SteamShared.KindNetMessage, head, new ReadOnlySpan<byte>(data, size));
                    if (release >= 0 && fns[release] != 0)
                    {
                        using var free = SteamWire.Call.Own(release, (ulong)(nint)m);
                        Invoke(free);
                    }
                }
                return n;
            });
        }

        void Input()
        {
            ulong[] digital, analog;
            lock (Core.Sync)
            {
                if (!Core.Checks.InputStarted) return;
                digital = Core.Checks.ActionHandles.ToArray();
                analog = Core.Checks.AnalogHandles.ToArray();
            }
            Value("SteamAPI_ISteamInput_RunFrame", 1);
            var handles = Own("SteamAPI_ISteamInput_GetConnectedControllers", [0], c => c.Buffer(1, 16 * 8), (c, r) =>
            {
                if (c == null) return Array.Empty<ulong>();
                int n = Math.Clamp((int)(uint)r.Value, 0, 16);
                return new ReadOnlySpan<ulong>(c.Pointer(1), n).ToArray();
            });
            var types = handles.Select(h => (int)Value("SteamAPI_ISteamInput_GetInputTypeForHandle", h)).ToArray();
            var states = new List<SteamShared.ActionState>();
            foreach (var h in handles)
            {
                foreach (var a in digital)
                {
                    if (states.Count >= SteamShared.MostActions) break;
                    var r = Own("SteamAPI_ISteamInput_GetDigitalActionData", [h, a], null, (_, ret) => ret.Value);
                    states.Add(new SteamShared.ActionState { Controller = h, Action = a, State = (byte)r, Active = (byte)(r >> 8) });
                }
                foreach (var a in analog)
                {
                    if (states.Count >= SteamShared.MostActions) break;
                    var s = Own("SteamAPI_ISteamInput_GetAnalogActionData", [h, a], null, (_, ret) => ret);
                    var p = (byte*)&s;
                    states.Add(new SteamShared.ActionState { Controller = h, Action = a, Analog = 1, Mode = *(int*)p, X = *(float*)(p + 4), Y = *(float*)(p + 8), Active = p[12] });
                }
            }
            shared.WriteControllers(handles, types, states.ToArray());
        }

        // ----- A finished download moved into place -----

        /// Moves `staged` (the broker's folder) to `target` through a handle on target's folder,
        /// opened without sharing its deletion (it can't be renamed or swapped for a link while
        /// open) and checked: a folder, no link, its final path under a folder shared for writing;
        /// the file renamed into it by that handle. Null when done, else why.
        public static string? Deliver(string staged, string target, IReadOnlyList<string> writable)
        {
            var folder = Path.GetDirectoryName(target);
            var leaf = Path.GetFileName(target);
            if (folder == null || string.IsNullOrEmpty(leaf)) return "not a file path";
            var dir = CreateFileW(folder, 0x100001 /* SYNCHRONIZE | FILE_LIST_DIRECTORY */, 0x3 /* READ | WRITE, not DELETE */, 0, 3 /* OPEN_EXISTING */,
                0x02000000 | 0x00200000 /* BACKUP_SEMANTICS | OPEN_REPARSE_POINT */, 0);
            if (dir == -1) return $"the folder could not be opened ({Marshal.GetLastPInvokeError()})";
            try
            {
                if (!GetFileInformationByHandle(dir, out var info) || (info.Attributes & 0x400 /* REPARSE_POINT */) != 0 || (info.Attributes & 0x10) == 0)
                    return "the folder is a link, or not a folder";
                var final = new char[1024];
                uint n = GetFinalPathNameByHandleW(dir, final, (uint)final.Length, 0);
                if (n == 0 || n >= final.Length) return "the folder's final path could not be read";
                var path = new string(final, 0, (int)n);
                if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return "a network folder";
                if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
                if (!writable.Any(root => GrantedPaths.Within(Path.TrimEndingDirectorySeparator(path), root))) return $"the folder is {path} now, outside the folders shared for writing";
                var file = CreateFileW(staged, 0x10000 | 0x100000 /* DELETE | SYNCHRONIZE */, 0, 0, 3, 0, 0);
                if (file == -1) return $"the download could not be opened ({Marshal.GetLastPInvokeError()})";
                try
                {
                    var name = Encoding.Unicode.GetBytes(leaf);
                    int size = 20 + name.Length + 2;
                    var info2 = (byte*)NativeMemory.AllocZeroed((nuint)size);
                    try
                    {
                        *(uint*)info2 = 1; // ReplaceIfExists
                        *(nint*)(info2 + 8) = dir; // RootDirectory: the folder's handle
                        *(uint*)(info2 + 16) = (uint)name.Length;
                        name.CopyTo(new Span<byte>(info2 + 20, name.Length));
                        if (!SetFileInformationByHandle(file, 3 /* FileRenameInfo */, info2, (uint)size))
                        {
                            int error = Marshal.GetLastPInvokeError();
                            return error == 17 ? "the folder is on another drive than the broker's downloads" : $"the download could not be moved ({error})";
                        }
                    }
                    finally
                    {
                        NativeMemory.Free(info2);
                    }
                }
                finally
                {
                    CloseHandle(file);
                }
                return null;
            }
            finally
            {
                CloseHandle(dir);
            }
        }

        public void Dispose()
        {
            stopping = true;
            pump?.Join(2000);
            if (Started) Value("SteamAPI_Shutdown");
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FileInfo
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern nint CreateFileMappingW(nint file, nint attributes, uint protect, uint high, uint low, string? name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern nint MapViewOfFile(nint section, uint access, uint high, uint low, nuint bytes);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DuplicateHandle(nint sourceProcess, nint source, nint targetProcess, out nint target, uint access, bool inherit, uint options);
        [DllImport("kernel32.dll")] static extern nint GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern nint CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandle(nint file, out FileInfo info);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern uint GetFinalPathNameByHandleW(nint file, [Out] char[] path, uint size, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetFileInformationByHandle(nint file, int infoClass, void* info, uint size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    }
}
