#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;

namespace OniMoono.Host.Sandbox.Steam
{
    /// Steam in the sandboxed game (docs/SANDBOX.md, "Steam"): Valve's steam_api and Steam's
    /// client never load here. The game's Steamworks.NET binds `steam_api64` (Windows) or
    /// `steam_api` (Linux, macOS) to the stand-in (moono_steam_api64.dll, libmoono_steam_api.so
    /// or libmoono_steam_api.dylib in Moono's player folder, every export a jump through a slot
    /// this fills with SteamStubs' entry points), and each call comes to Call:
    ///  - answered here (`local`): the pipe and user handles, the interfaces' tokens, the
    ///    callbacks and call results from the ring the broker fills, Steam Input's per-frame state
    ///    from its snapshot, received network messages, and Steam's state as the broker found it;
    ///  - sent to the broker (`forward`, `check`): the broker, outside the sandbox, checks it and
    ///    calls Valve's export;
    ///  - refused: zero, and a `steam` block naming the export and the mod.
    /// An interface token is an object whose vtable holds the same entry points in the
    /// interface's order (MSVC's or the Itanium ABI's, as this system's C++ lays it out), so a
    /// call through it ends where the export's does.
    internal static unsafe class SteamStandIn
    {
        /// The stand-in's file on this system.
        public static string LibraryFile => OperatingSystem.IsWindows() ? "moono_steam_api64.dll" : OperatingSystem.IsMacOS() ? "libmoono_steam_api.dylib" : "libmoono_steam_api.so";

        /// The name Steamworks.NET binds on this system (its NativeLibraryName).
        public static string BoundName => OperatingSystem.IsWindows() ? "steam_api64" : "steam_api";

        static ExportClass[] classes = new ExportClass[SteamExports.All.Length];
        static string[] why = new string[SteamExports.All.Length];
        static readonly delegate*<int, ulong*, SteamReturn*, void>[] locals = new delegate*<int, ulong*, SteamReturn*, void>[SteamExports.All.Length];
        static Action<string> log = _ => { };
        static volatile bool connected;
        static bool initialized;
        static uint appId;
        static string language = "english";
        static bool china, deck;
        static SteamShared? shared;
        /// The ring's section as the broker gave it (map read only), for the sandbox's probe.
        internal static nint RingSection;
        /// The ring as mapped here (read only), for the sandbox's probe on Linux and macOS.
        internal static byte* RingView;
        static readonly Dictionary<string, nint> tokens = new(StringComparer.Ordinal);
        static readonly Dictionary<nint, string> tokenClass = new();
        static nint clientToken;


        // ----- Start -----

        /// Before the game starts Steam: the broker's hand-over, the shared memory, the stand-in
        /// filled and bound for `steam_api64`. Lines for the log. With no broker, every export
        /// returns zero: Steam doesn't start, as when Steam isn't running.
        public static void Install(string playerDir, Action<string> logTo)
        {
            log = logTo;
            var path = Path.Combine(playerDir, LibraryFile);
            JsonObject hello;
            (nint Ring, nint Reader) fds = (-1, -1);
            try
            {
                (hello, fds) = BrokerClient.SteamHello(new JsonObject { ["op"] = "steam-hello" });
            }
            catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException or System.Net.Sockets.SocketException)
            {
                hello = new JsonObject { ["ok"] = false, ["message"] = e.Message };
            }
            if (hello["ok"]?.GetValue<bool>() == true)
            {
                classes = SteamTable.FromBytes(Convert.FromBase64String(hello["classes"]!.GetValue<string>()));
                var whys = hello["why"] as JsonArray ?? new JsonArray();
                for (int i = 0; i < why.Length && i < whys.Count; i++) why[i] = whys[i]?.GetValue<string>() ?? "";
                initialized = hello["init"]?.GetValue<bool>() == true;
                appId = hello["appId"]?.GetValue<uint>() ?? 457140;
                language = hello["language"]?.GetValue<string>() ?? "english";
                china = hello["china"]?.GetValue<bool>() == true;
                deck = hello["deck"]?.GetValue<bool>() == true;
                // The ring read-only, the reader page (its read position) writable.
                byte* view = null, reader = null;
                if (OperatingSystem.IsWindows())
                {
                    view = SteamMemory.MapSection(RingSection = (nint)(hello["section"]?.GetValue<long>() ?? 0), SteamShared.TotalBytes, write: false);
                    reader = SteamMemory.MapSection((nint)(hello["reader"]?.GetValue<long>() ?? 0), SteamShared.ReaderBytes, write: true);
                }
                else if (fds.Ring >= 0 && fds.Reader >= 0)
                {
                    try
                    {
                        view = SteamMemory.Map(fds.Ring, SteamShared.TotalBytes, write: false);
                        reader = SteamMemory.Map(fds.Reader, SteamShared.ReaderBytes, write: true);
                    }
                    catch (InvalidOperationException e) { log("sandbox: Steam: " + e.Message); }
                }
                RingView = view;
                if (view != null && reader != null && new SteamShared(view, reader).Valid) shared = new SteamShared(view, reader);
                connected = shared != null;
                foreach (var line in hello["log"] as JsonArray ?? new JsonArray()) log(line?.GetValue<string>() ?? "");
            }
            else
            {
                SteamMemory.Close(fds.Ring);
                SteamMemory.Close(fds.Reader);
                fds = (-1, -1);
                for (int i = 0; i < why.Length; i++) why[i] = "the broker is not reachable";
                SandboxBlocks.Report("steam", "the broker", "Steam is not shared with the sandbox, so the game runs without Steam: " + (hello["message"]?.GetValue<string>() ?? "?"), managed: false);
            }
            // The descriptor is closed before any mod loads: none can resize or map it again.
            SteamMemory.Close(fds.Ring);
            SteamMemory.Close(fds.Reader);
            if (!connected) Array.Fill(classes, ExportClass.Refuse);
            SetLocals();
            MakeTokens();
            var stub = NativeLibrary.Load(path);
            var slots = ((delegate* unmanaged<nint*>)NativeLibrary.GetExport(stub, "MoonoSteam_Slots"))();
            int count = ((delegate* unmanaged<int>)NativeLibrary.GetExport(stub, "MoonoSteam_Count"))();
            if (count != SteamExports.All.Length) throw new InvalidOperationException($"{LibraryFile} has {count} exports, the stand-in {SteamExports.All.Length}");
            var entries = SteamStubs.EntryPoints();
            for (int i = 0; i < count; i++) slots[i] = entries[i];
            AssemblyPolicy.NativeOverrides[BoundName] = path;
            log($"sandbox: Steam through the broker: the game's {BoundName} is Moono's stand-in ({LibraryFile}); Valve's {BoundName} and Steam's client stay outside the sandbox"
                + (connected ? $" (Steam {(initialized ? "started" : "did not start")} in the broker)" : " (no broker: the game runs without Steam)"));
        }

        static void MakeTokens()
        {
            var entries = SteamStubs.EntryPoints();
            nint zero = (nint)(delegate* unmanaged[Cdecl]<nint>)&Zero;
            foreach (var iface in SteamExports.Interfaces)
            {
                // An object whose first field is its vtable: the interface's methods in order.
                var order = iface.VTableHere;
                var vtable = (nint*)NativeMemory.AllocZeroed((nuint)Math.Max(1, order.Length), (nuint)sizeof(nint));
                for (int k = 0; k < order.Length; k++) vtable[k] = order[k] >= 0 ? entries[order[k]] : zero;
                var obj = (nint*)NativeMemory.AllocZeroed(64);
                obj[0] = (nint)vtable;
                tokens[iface.Class] = (nint)obj;
                tokenClass[(nint)obj] = iface.Class;
            }
            clientToken = tokens.GetValueOrDefault("ISteamClient");
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static nint Zero() => 0;

        // ----- Every call -----

        /// One export called by the game (SteamStubs): answered, forwarded or refused. Nothing
        /// thrown leaves it (a stub's caller is native).
        public static void Call(int export, ulong* a, SteamReturn* r)
        {
            try
            {
                switch (classes[export])
                {
                    case ExportClass.Local when locals[export] != null:
                        locals[export](export, a, r);
                        return;
                    case ExportClass.Forward:
                    case ExportClass.Check:
                        Forward(export, a, r);
                        return;
                    default:
                        r->Value = SteamExports.RefusedValue(export);
                        Refuse(export, why[export] ?? "not allowed");
                        return;
                }
            }
            catch (Exception e)
            {
                r->Value = 0;
                try { log($"sandbox: Steam: {SteamExports.All[export].Name} failed in the stand-in: {e.GetType().Name}: {e.Message}"); } catch { }
            }
        }

        static void Refuse(int export, string reason)
        {
            SandboxBlocks.Report("steam", SteamExports.All[export].Name.Replace("SteamAPI_", "", StringComparison.Ordinal), reason);
        }

        // ----- The broker's connections (one call at a time each; more for more threads) -----

        static readonly ConcurrentBag<Stream> idle = new();

        static Stream Connect()
        {
            if (idle.TryTake(out var pipe)) return pipe;
            pipe = BrokerClient.Open();
            BrokerProtocol.Write(pipe, new JsonObject { ["op"] = "steam" }, ReadOnlySpan<byte>.Empty);
            return pipe;
        }

        static byte[]? Ask(byte[] message)
        {
            if (!connected) return null;
            Stream? pipe = null;
            try
            {
                pipe = Connect();
                SteamWire.Send(pipe, message);
                var answer = SteamWire.Receive(pipe) ?? throw new EndOfStreamException("the broker closed the connection");
                idle.Add(pipe);
                return answer;
            }
            catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException or ObjectDisposedException or UnauthorizedAccessException
                                           or System.Net.Sockets.SocketException)
            {
                pipe?.Dispose();
                connected = false;
                SandboxBlocks.Report("steam", "the broker", "the broker can no longer be reached, so Steam calls return nothing from now on", error: e.Message, managed: false);
                return null;
            }
        }

        static void Forward(int export, ulong* a, SteamReturn* r)
        {
            var request = SteamWire.Request(export, a, out var cannot);
            if (request == null)
            {
                r->Value = SteamExports.RefusedValue(export);
                Refuse(export, cannot!);
                return;
            }
            var answer = Ask(request);
            if (answer == null)
            {
                r->Value = SteamExports.RefusedValue(export);
                return;
            }
            var reason = SteamWire.Answer(export, answer, a, r, out var status, out var text, out bool hasText);
            if (reason != null)
            {
                // Its "no", or a call handle whose result the broker made (a refused JoinLobby).
                if (status == SteamWire.Refused) Refuse(export, reason);
                else log($"sandbox: Steam: {SteamExports.All[export].Name}: the broker could not make the call: {reason}");
                return;
            }
            if (SteamExports.All[export].Ret == RetKind.String) r->Value = hasText ? (ulong)Intern(text!) : 0;
        }

        /// A control message to the broker (`op` and its value).
        static void Control(byte op, int value)
        {
            var w = new SteamWire.Writer();
            w.U16(SteamWire.Control);
            w.U8(op);
            w.U32((uint)value);
            Ask(w.ToArray());
        }

        /// Steam's strings, kept: Steamworks.NET reads each at once, but Steam's own stay valid,
        /// so these do too (each distinct string once).
        static readonly Dictionary<string, nint> strings = new(StringComparer.Ordinal);

        static nint Intern(byte[] bytes)
        {
            var key = Convert.ToBase64String(bytes);
            lock (strings)
            {
                if (strings.TryGetValue(key, out var at)) return at;
                if (strings.Count > 20_000) strings.Clear(); // a mod looping over many: the old ones leak
                var p = (byte*)NativeMemory.Alloc((nuint)bytes.Length + 1);
                bytes.CopyTo(new Span<byte>(p, bytes.Length));
                p[bytes.Length] = 0;
                return strings[key] = (nint)p;
            }
        }

        static nint Intern(string s) => Intern(Encoding.UTF8.GetBytes(s));

        // ----- What the ring brings -----

        sealed record Pending(int Id, byte[] Data, ulong Call, bool Failed, bool IsResult);

        static readonly Queue<Pending> callbacks = new();
        static readonly Dictionary<ulong, Pending> results = new();
        static readonly List<(uint Key, int By, byte[] Head, byte[] Data)> messages = new();
        static readonly Dictionary<int, Queue<(ulong Remote, byte[] Data)>> packets = new();
        static readonly HashSet<int> channels = new(), userChannels = new();
        static nint current;
        static readonly object ringSync = new();

        static void Drain()
        {
            if (shared == null) return;
            lock (ringSync)
            {
                while (shared.Take(out int kind, out var bytes))
                {
                    switch (kind)
                    {
                        case SteamShared.KindCallback when bytes.Length >= 4:
                            callbacks.Enqueue(new Pending(BitConverter.ToInt32(bytes, 0), bytes[4..], 0, false, false));
                            break;
                        case SteamShared.KindCallResult when bytes.Length >= 16:
                            callbacks.Enqueue(new Pending(BitConverter.ToInt32(bytes, 8), bytes[16..], BitConverter.ToUInt64(bytes, 0), BitConverter.ToInt32(bytes, 12) != 0, true));
                            break;
                        case SteamShared.KindNetMessage when bytes.Length >= NetHead:
                            messages.Add((BitConverter.ToUInt32(bytes, 0), BitConverter.ToInt32(bytes, 4), bytes[..NetHead], bytes[NetHead..]));
                            break;
                        case SteamShared.KindP2P when bytes.Length >= 12:
                        {
                            int channel = BitConverter.ToInt32(bytes, 0);
                            if (!packets.TryGetValue(channel, out var q)) packets[channel] = q = new();
                            q.Enqueue((BitConverter.ToUInt64(bytes, 4), bytes[12..]));
                            break;
                        }
                    }
                }
            }
        }

        /// A received message's head in the ring: key (u32), what the key is (u32: By*), connection
        /// (u32), channel (i32), flags (i32), lane (u16, pad), message number, user data of the
        /// connection, time received (i64 each), the peer (SteamNetworkingIdentity, 136 bytes).
        public const int NetHead = 24 + 24 + 136;

        /// What a received message's key is: its connection, its poll group, or the channel of
        /// ISteamNetworkingMessages it came on.
        public const int ByConnection = 0, ByGroup = 1, ByUserChannel = 2;

        // ----- The answers -----

        static ulong Arg(ulong* a, int k) => a[k];
        static string? Str(ulong* a, int k) => a[k] == 0 ? null : Marshal.PtrToStringUTF8((nint)a[k]);

        static void SetLocals()
        {
            void Set(string name, delegate*<int, ulong*, SteamReturn*, void> f)
            {
                int i = SteamExports.IndexOf(name);
                if (i >= 0) locals[i] = f;
            }
            Set("SteamAPI_Init", &Init);
            Set("SteamAPI_IsSteamRunning", &IsRunning);
            Set("SteamAPI_GetHSteamPipe", &Handle);
            Set("SteamAPI_GetHSteamUser", &Handle);
            Set("SteamAPI_RestartAppIfNecessary", &Nothing);
            foreach (var name in new[] { "SteamAPI_Shutdown", "SteamAPI_ReleaseCurrentThreadMemory", "SteamAPI_RunCallbacks", "SteamAPI_ManualDispatch_Init",
                         "SteamAPI_ISteamClient_SetWarningMessageHook", "SteamAPI_ISteamInput_RunFrame", "SteamAPI_ISteamNetworkingSockets_RunCallbacks" })
                Set(name, &Nothing);
            Set("SteamClient", &Client);
            Set("SteamInternal_CreateInterface", &CreateInterface);
            Set("SteamInternal_FindOrCreateUserInterface", &UserInterface);
            for (int i = 0; i < SteamExports.All.Length; i++)
                if (SteamExports.All[i].Name.StartsWith("SteamAPI_ISteamClient_GetISteam", StringComparison.Ordinal)) locals[i] = &GetInterface;
            Set("SteamAPI_ManualDispatch_RunFrame", &RunFrame);
            Set("SteamAPI_ManualDispatch_GetNextCallback", &NextCallback);
            Set("SteamAPI_ManualDispatch_FreeLastCallback", &FreeLastCallback);
            Set("SteamAPI_ManualDispatch_GetAPICallResult", &CallResult);
            Set("SteamAPI_ISteamUtils_GetAppID", &AppId);
            Set("SteamAPI_ISteamUtils_GetSteamUILanguage", &Language);
            Set("SteamAPI_ISteamUtils_IsOverlayEnabled", &Overlay);
            Set("SteamAPI_ISteamUtils_IsSteamChinaLauncher", &China);
            Set("SteamAPI_ISteamUtils_IsSteamRunningOnSteamDeck", &Deck);
            Set("SteamAPI_ISteamInput_GetConnectedControllers", &Controllers);
            Set("SteamAPI_ISteamInput_GetInputTypeForHandle", &InputType);
            Set("SteamAPI_ISteamInput_GetDigitalActionData", &Digital);
            Set("SteamAPI_ISteamInput_GetAnalogActionData", &Analog);
            Set("SteamAPI_ISteamNetworkingSockets_ReceiveMessagesOnConnection", &OnConnection);
            Set("SteamAPI_ISteamNetworkingSockets_ReceiveMessagesOnPollGroup", &OnPollGroup);
            Set("SteamAPI_SteamNetworkingMessage_t_Release", &ReleaseMessage);
            Set("SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel", &OnUserChannel);
            Set("SteamAPI_ISteamNetworking_IsP2PPacketAvailable", &P2PAvailable);
            Set("SteamAPI_ISteamNetworking_ReadP2PPacket", &P2PRead);
        }

        static void Nothing(int e, ulong* a, SteamReturn* r) => r->Value = 0;
        static void Init(int e, ulong* a, SteamReturn* r) => r->Value = initialized && connected ? 1u : 0u;
        static void IsRunning(int e, ulong* a, SteamReturn* r) => r->Value = initialized && connected ? 1u : 0u;
        static void Handle(int e, ulong* a, SteamReturn* r) => r->Value = initialized ? 1u : 0u;
        static void Client(int e, ulong* a, SteamReturn* r) => r->Value = (ulong)clientToken;
        static void AppId(int e, ulong* a, SteamReturn* r) => r->Value = appId;
        static void Language(int e, ulong* a, SteamReturn* r) => r->Value = (ulong)Intern(language);
        static void Overlay(int e, ulong* a, SteamReturn* r) => r->Value = shared?.Overlay == true ? 1u : 0u;
        static void China(int e, ulong* a, SteamReturn* r) => r->Value = china ? 1u : 0u;
        static void Deck(int e, ulong* a, SteamReturn* r) => r->Value = deck ? 1u : 0u;

        /// A version string that names no public interface (Steam's internal ones among them):
        /// null, and told.
        static nint Token(string? version, string? cls, string export)
        {
            if (version == SteamExports.ClientVersion && (cls == null || cls == "ISteamClient")) return clientToken;
            var iface = version == null ? null : SteamExports.InterfaceFor(version);
            if (iface != null && (cls == null || iface.Class == cls) && tokens.TryGetValue(iface.Class, out var token)) return token;
            SandboxBlocks.Report("steam", export.Replace("SteamAPI_", "", StringComparison.Ordinal), $"\"{version}\" is not a public Steam interface{(cls != null ? " of " + cls : "")}; the sandbox answers null");
            return 0;
        }

        static void CreateInterface(int e, ulong* a, SteamReturn* r) => r->Value = (ulong)Token(Str(a, 0), "ISteamClient", "SteamInternal_CreateInterface");
        static void UserInterface(int e, ulong* a, SteamReturn* r) => r->Value = (ulong)Token(Str(a, 1), null, "SteamInternal_FindOrCreateUserInterface");

        /// ISteamClient::GetISteamX(..., version): the version is the last parameter.
        static void GetInterface(int e, ulong* a, SteamReturn* r)
        {
            var d = SteamExports.All[e];
            var cls = "I" + d.Name["SteamAPI_ISteamClient_GetI".Length..];
            r->Value = (ulong)Token(Str(a, d.Params.Length - 1), cls, d.Name);
        }

        static void RunFrame(int e, ulong* a, SteamReturn* r)
        {
            Drain();
            r->Value = 0;
        }

        static void NextCallback(int e, ulong* a, SteamReturn* r)
        {
            r->Value = 0;
            var msg = (byte*)a[1];
            if (msg == null) return;
            Pending? next;
            lock (ringSync)
            {
                if (current != 0) return; // the last one not freed yet
                if (!callbacks.TryDequeue(out next)) return;
            }
            int id = next.Id;
            byte[] data = next.Data;
            if (next.IsResult)
            {
                // SteamAPICallCompleted_t: the call, its callback, its size; the result waits
                // for GetAPICallResult.
                lock (ringSync) results[next.Call] = next;
                data = new byte[16];
                BitConverter.TryWriteBytes(data.AsSpan(0), next.Call);
                BitConverter.TryWriteBytes(data.AsSpan(8), next.Id);
                BitConverter.TryWriteBytes(data.AsSpan(12), (uint)next.Data.Length);
                id = 703;
            }
            var param = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, data.Length));
            data.CopyTo(new Span<byte>(param, data.Length));
            current = (nint)param;
            // CallbackMsg_t: m_hSteamUser, m_iCallback, m_pubParam, m_cubParam.
            *(int*)(msg + OffsetOf("CallbackMsg_t", "m_hSteamUser")) = 1;
            *(int*)(msg + OffsetOf("CallbackMsg_t", "m_iCallback")) = id;
            *(nint*)(msg + OffsetOf("CallbackMsg_t", "m_pubParam")) = (nint)param;
            *(int*)(msg + OffsetOf("CallbackMsg_t", "m_cubParam")) = data.Length;
            r->Value = 1;
        }

        static void FreeLastCallback(int e, ulong* a, SteamReturn* r)
        {
            if (current != 0) NativeMemory.Free((void*)current);
            current = 0;
            r->Value = 0;
        }

        /// (pipe, call, buffer, size, expected callback, out failed).
        static void CallResult(int e, ulong* a, SteamReturn* r)
        {
            r->Value = 0;
            Pending? result;
            lock (ringSync)
            {
                if (!results.Remove(a[1], out result)) return;
            }
            if (result.Id != *(int*)(a + 4)) return;
            int size = Math.Min(*(int*)(a + 3), result.Data.Length);
            if (a[2] != 0 && size > 0) result.Data.AsSpan(0, size).CopyTo(new Span<byte>((void*)a[2], size));
            if (a[5] != 0) *(byte*)a[5] = result.Failed ? (byte)1 : (byte)0;
            r->Value = 1;
        }

        // Steam Input, from the broker's snapshot.

        static void Controllers(int e, ulong* a, SteamReturn* r)
        {
            r->Value = 0;
            if (shared == null || a[1] == 0) return;
            shared.ReadControllers(out var handles, out _, out _);
            for (int i = 0; i < handles.Length && i < 16; i++) ((ulong*)a[1])[i] = handles[i];
            r->Value = (ulong)Math.Min(handles.Length, 16);
        }

        static void InputType(int e, ulong* a, SteamReturn* r)
        {
            r->Value = 0;
            if (shared == null) return;
            shared.ReadControllers(out var handles, out var types, out _);
            int i = Array.IndexOf(handles, a[1]);
            if (i >= 0) r->Value = (uint)types[i];
        }

        static SteamShared.ActionState? Action(ulong controller, ulong action, bool analog)
        {
            if (shared == null) return null;
            shared.ReadControllers(out _, out _, out var actions);
            foreach (var s in actions)
                if (s.Controller == controller && s.Action == action && s.Analog == (analog ? 1 : 0)) return s;
            return null;
        }

        static void Digital(int e, ulong* a, SteamReturn* r)
        {
            r->Value = 0;
            if (Action(a[1], a[2], false) is { } s)
            {
                ((byte*)r)[0] = s.State;
                ((byte*)r)[1] = s.Active;
            }
        }

        static void Analog(int e, ulong* a, SteamReturn* r)
        {
            new Span<byte>(r, 16).Clear();
            if (Action(a[1], a[2], true) is { } s)
            {
                // InputAnalogActionData_t (packed 1): eMode, x, y, bActive.
                *(int*)r = s.Mode;
                *(float*)((byte*)r + 4) = s.X;
                *(float*)((byte*)r + 8) = s.Y;
                ((byte*)r)[12] = s.Active;
            }
        }

        // Networking: messages the broker received for the game's connections.

        static readonly HashSet<nint> ours = new();

        static void OnConnection(int e, ulong* a, SteamReturn* r) => Receive(*(uint*)(a + 1), ByConnection, (nint*)a[2], *(int*)(a + 3), r);
        static void OnPollGroup(int e, ulong* a, SteamReturn* r) => Receive(*(uint*)(a + 1), ByGroup, (nint*)a[2], *(int*)(a + 3), r);

        /// ISteamNetworkingMessages: the broker reads the channels the game asks about.
        static void OnUserChannel(int e, ulong* a, SteamReturn* r)
        {
            int channel = *(int*)(a + 1);
            bool fresh;
            lock (ringSync) fresh = userChannels.Count < SteamChecks.MostUserChannels && userChannels.Add(channel);
            if (fresh) Control(2, channel);
            Receive((uint)channel, ByUserChannel, (nint*)a[2], *(int*)(a + 3), r);
        }

        static void Receive(uint key, int by, nint* outMessages, int most, SteamReturn* r)
        {
            r->Value = 0;
            if (outMessages == null || most <= 0) return;
            Drain();
            int n = 0;
            lock (ringSync)
            {
                for (int i = 0; i < messages.Count && n < most;)
                {
                    var m = messages[i];
                    uint conn = BitConverter.ToUInt32(m.Head, 8);
                    bool match = by == ByConnection ? m.By != ByUserChannel && conn == key : m.By == by && m.Key == key;
                    if (!match) { i++; continue; }
                    messages.RemoveAt(i);
                    outMessages[n++] = Message(m.Head, m.Data);
                }
            }
            r->Value = (ulong)n;
        }

        /// A SteamNetworkingMessage_t of the stand-in's own (Steamworks.NET's layout), its data
        /// after it; released by SteamNetworkingMessage_t_Release or its m_pfnRelease.
        static nint Message(byte[] head, byte[] data)
        {
            int size = SteamExports.SizeOf("SteamNetworkingMessage_t");
            var m = (byte*)NativeMemory.AllocZeroed((nuint)(size + data.Length + 1));
            var d = m + size;
            data.CopyTo(new Span<byte>(d, data.Length));
            *(nint*)(m + OffsetOf("SteamNetworkingMessage_t", "m_pData")) = (nint)d;
            *(int*)(m + OffsetOf("SteamNetworkingMessage_t", "m_cbSize")) = data.Length;
            *(uint*)(m + OffsetOf("SteamNetworkingMessage_t", "m_conn")) = BitConverter.ToUInt32(head, 8);
            *(int*)(m + OffsetOf("SteamNetworkingMessage_t", "m_nChannel")) = BitConverter.ToInt32(head, 12);
            *(int*)(m + OffsetOf("SteamNetworkingMessage_t", "m_nFlags")) = BitConverter.ToInt32(head, 16);
            *(ushort*)(m + OffsetOf("SteamNetworkingMessage_t", "m_idxLane")) = BitConverter.ToUInt16(head, 20);
            *(long*)(m + OffsetOf("SteamNetworkingMessage_t", "m_nMessageNumber")) = BitConverter.ToInt64(head, 24);
            *(long*)(m + OffsetOf("SteamNetworkingMessage_t", "m_nConnUserData")) = BitConverter.ToInt64(head, 32);
            *(long*)(m + OffsetOf("SteamNetworkingMessage_t", "m_usecTimeReceived")) = BitConverter.ToInt64(head, 40);
            head.AsSpan(48, 136).CopyTo(new Span<byte>(m + OffsetOf("SteamNetworkingMessage_t", "m_identityPeer"), 136));
            *(nint*)(m + OffsetOf("SteamNetworkingMessage_t", "m_pfnRelease")) = (nint)(delegate* unmanaged[Cdecl]<nint, void>)&ReleaseThis;
            lock (ours) ours.Add((nint)m);
            return (nint)m;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void ReleaseThis(nint message) => Free(message);

        static void Free(nint message)
        {
            lock (ours)
                if (!ours.Remove(message)) return; // not ours: never freed here
            NativeMemory.Free((void*)message);
        }

        static void ReleaseMessage(int e, ulong* a, SteamReturn* r)
        {
            Free((nint)a[0]);
            r->Value = 0;
        }

        // Steam's peer-to-peer packets: the broker reads the channels the game asks about.

        static Queue<(ulong Remote, byte[] Data)>? Channel(int channel)
        {
            bool fresh;
            lock (ringSync) fresh = channels.Add(channel);
            if (fresh) Control(1, channel);
            Drain();
            lock (ringSync) return packets.TryGetValue(channel, out var q) && q.Count > 0 ? q : null;
        }

        /// (self, out size, channel).
        static void P2PAvailable(int e, ulong* a, SteamReturn* r)
        {
            r->Value = 0;
            var q = Channel(*(int*)(a + 2));
            if (q == null) return;
            lock (ringSync)
            {
                if (a[1] != 0) *(uint*)a[1] = (uint)q.Peek().Data.Length;
            }
            r->Value = 1;
        }

        /// (self, dest, size, out read, out remote, channel).
        static void P2PRead(int e, ulong* a, SteamReturn* r)
        {
            r->Value = 0;
            var q = Channel(*(int*)(a + 5));
            if (q == null) return;
            (ulong Remote, byte[] Data) packet;
            lock (ringSync) packet = q.Dequeue();
            int n = Math.Min(packet.Data.Length, (int)*(uint*)(a + 2));
            if (a[1] != 0 && n > 0) packet.Data.AsSpan(0, n).CopyTo(new Span<byte>((void*)a[1], n));
            if (a[3] != 0) *(uint*)a[3] = (uint)n;
            if (a[4] != 0) *(ulong*)a[4] = packet.Remote;
            r->Value = 1;
        }

        static int OffsetOf(string type, string field) => SteamChecks.OffsetOf(type, field);
    }
}
