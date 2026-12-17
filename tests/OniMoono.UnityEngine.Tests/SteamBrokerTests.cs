using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using OniMoono.Host.Sandbox;
using OniMoono.Host.Sandbox.Steam;
using Xunit;

namespace OniMoono.Tests
{
    /// The sandbox's Steam broker (src/OniMoono.Host/Sandbox/Steam, its plain .NET parts compiled
    /// in here): the generated stand-in, the table and its defaults, the wire, the checks (paths
    /// with folders and links of their own, handles, lobbies), the callbacks' filter and the ring.
    public unsafe class SteamBrokerTests
    {
        static readonly string Repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        static string SteamDir => Path.Combine(Repo, "src", "OniMoono.Host", "Sandbox", "Steam");

        // Steamworks.NET's sizes and offsets on Windows (8-byte packing), for the structs the tests use.
        static readonly Dictionary<string, int> Sizes = new()
        {
            ["SteamUGCDetails_t"] = 9784, ["SteamNetworkingIdentity"] = 136, ["SteamNetConnectionInfo_t"] = 696, ["SteamNetworkingConfigValue_t"] = 16,
            ["FriendGameInfo_t"] = 24, ["CallbackMsg_t"] = 24, ["LobbyEnter_t"] = 24, ["SteamNetConnectionRealTimeStatus_t"] = 120, ["SteamNetConnectionRealTimeLaneStatus_t"] = 64,
        };
        static readonly Dictionary<(string, string), int> Offsets = new()
        {
            [("SteamUGCDetails_t", "m_hFile")] = 9744, [("SteamUGCDetails_t", "m_hPreviewFile")] = 9752,
            [("LobbyEnter_t", "m_ulSteamIDLobby")] = 0, [("LobbyEnter_t", "m_EChatRoomEnterResponse")] = 16,
            [("LobbyCreated_t", "m_eResult")] = 0, [("LobbyCreated_t", "m_ulSteamIDLobby")] = 8, [("LobbyKicked_t", "m_ulSteamIDLobby")] = 0,
            [("RemoteStorageDownloadUGCResult_t", "m_eResult")] = 0, [("RemoteStorageDownloadUGCResult_t", "m_hFile")] = 8,
            [("SteamNetConnectionStatusChangedCallback_t", "m_hConn")] = 0, [("SteamNetConnectionStatusChangedCallback_t", "m_info")] = 8,
            [("SteamNetConnectionInfo_t", "m_hListenSocket")] = 144,
            [("GameLobbyJoinRequested_t", "m_steamIDLobby")] = 0, [("GameRichPresenceJoinRequested_t", "m_rgchConnect")] = 8,
        };

        static SteamBrokerTests()
        {
            SteamExports.SizeOf = name => Sizes.TryGetValue(name, out var n) ? n : 8;
            SteamChecks.OffsetOf = (t, f) => Offsets[(t, f)];
        }

        static int Index(string name)
        {
            int i = SteamExports.IndexOf(name);
            Assert.True(i >= 0, name);
            return i;
        }

        // ----- The generator's output -----

        [Fact]
        public void TheStandInExportsEveryBindingOfTheGame()
        {
            Assert.Equal(930, SteamExports.All.Length);
            Assert.Equal(SteamExports.All.Length, SteamExports.All.Select(e => e.Name).Distinct().Count());
            var (exports, _) = SteamRecord.Library(Path.Combine(SteamDir, "moono_steam_api64.dll"));
            Assert.Equal(SteamExports.All.Select(e => e.Name).Append("MoonoSteam_Slots").Append("MoonoSteam_Count").Order(StringComparer.Ordinal), exports);
            var record = JsonNode.Parse(File.ReadAllText(Path.Combine(SteamDir, "steam-record.json")))!["bindings"]!.AsObject();
            Assert.Equal(record.Select(p => p.Key).Order(StringComparer.Ordinal), SteamExports.All.Select(e => e.Name).Order(StringComparer.Ordinal));
        }

        /// The Linux and macOS stand-ins (an ELF shared object, a Mach-O dylib for arm64) export
        /// the same names as the Windows one: every binding and the two of their own.
        [Theory]
        [InlineData("libmoono_steam_api.so")]
        [InlineData("libmoono_steam_api.dylib")]
        public void TheUnixStandInsExportEveryBinding(string file)
        {
            var (exports, _) = SteamRecord.Library(Path.Combine(SteamDir, file));
            Assert.Equal(SteamExports.All.Select(e => e.Name).Append("MoonoSteam_Slots").Append("MoonoSteam_Count").Order(StringComparer.Ordinal), exports);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
        static uint AppIdForTheTest(nint self) => 457140;

        /// Linux: the stand-in loads (dlopen, no dependencies), counts its exports, and an export
        /// jumps through its slot: zero while empty, the slot's function once filled.
        [Fact]
        public void TheLinuxStandInJumpsThroughItsSlots()
        {
            if (!OperatingSystem.IsLinux()) return;
            var copy = Path.Combine(Directory.CreateTempSubdirectory("moono-standin-").FullName, "libmoono_steam_api.so");
            File.Copy(Path.Combine(SteamDir, "libmoono_steam_api.so"), copy);
            var lib = NativeLibrary.Load(copy);
            Assert.Equal(SteamExports.All.Length, ((delegate* unmanaged<int>)NativeLibrary.GetExport(lib, "MoonoSteam_Count"))());
            var slots = ((delegate* unmanaged<nint*>)NativeLibrary.GetExport(lib, "MoonoSteam_Slots"))();
            var appId = (delegate* unmanaged<nint, uint>)NativeLibrary.GetExport(lib, "SteamAPI_ISteamUtils_GetAppID");
            Assert.Equal(0u, appId(0));
            slots[Index("SteamAPI_ISteamUtils_GetAppID")] = (nint)(delegate* unmanaged[Cdecl]<nint, uint>)&AppIdForTheTest;
            Assert.Equal(457140u, appId(0));
        }

        /// Every count names a value parameter; a forwarded export's pointers are all carried.
        [Fact]
        public void TheDescriptorsAreWhole()
        {
            foreach (var e in SteamExports.All)
                foreach (var p in e.Params.Where(p => p.Counted && p.Fixed == 0))
                {
                    Assert.InRange(p.Count, 0, e.Params.Length - 1);
                    Assert.Equal(ParamKind.Value, e.Params[p.Count].Kind);
                }
            var e1 = SteamExports.All[Index("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation")];
            Assert.Equal([ParamKind.Self, ParamKind.Value, ParamKind.InString, ParamKind.Value], e1.Params.Select(p => p.Kind));
            Assert.Equal("RemoteStorageDownloadUGCResult_t", e1.CallResult);
            var e2 = SteamExports.All[Index("SteamAPI_ISteamUGC_GetItemInstallInfo")];
            Assert.Equal(ParamKind.OutString, e2.Params[3].Kind);
            Assert.Equal(4, e2.Params[3].Count);
            // A delegate into the game never goes to the broker.
            Assert.False(SteamExports.All[Index("SteamAPI_ISteamClient_SetWarningMessageHook")].Carried);
        }

        /// The interfaces' vtables, in the SDK's order: a call through one lands on the export.
        [Fact]
        public void TheTokensVtablesFollowTheInterfaces()
        {
            var storage = SteamExports.InterfaceFor("STEAMREMOTESTORAGE_INTERFACE_VERSION016")!;
            Assert.Equal("ISteamRemoteStorage", storage.Class);
            Assert.Contains(Index("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation"), storage.VTable);
            Assert.Equal(Index("SteamAPI_ISteamRemoteStorage_FileWrite"), storage.VTable[0]);
            Assert.Equal(Index("SteamAPI_ISteamRemoteStorage_FileWrite"), storage.VTableItanium[0]);
            // Overloads: MSVC groups them in reverse, the Itanium ABI (Linux, macOS) keeps their order.
            var stats = SteamExports.InterfaceFor("STEAMUSERSTATS_INTERFACE_VERSION012")!;
            Assert.Equal([Index("SteamAPI_ISteamUserStats_GetStatFloat"), Index("SteamAPI_ISteamUserStats_GetStatInt32")], stats.VTable[1..3]);
            Assert.Equal([Index("SteamAPI_ISteamUserStats_GetStatInt32"), Index("SteamAPI_ISteamUserStats_GetStatFloat")], stats.VTableItanium[1..3]);
            Assert.Equal(stats.VTable.Order(), stats.VTableItanium.Order());
            Assert.Same(OperatingSystem.IsWindows() ? stats.VTable : stats.VTableItanium, stats.VTableHere);
            Assert.NotNull(SteamExports.InterfaceFor(SteamExports.ClientVersion));
            Assert.Null(SteamExports.InterfaceFor("CLIENTENGINE_INTERFACE_VERSION005"));
            Assert.Null(SteamExports.InterfaceFor("SteamGameServer014"));
        }

        // ----- The table -----

        static SteamTable Table(bool forward = false, Dictionary<string, string> changed = null, HashSet<string> missing = null) =>
            SteamTable.Make(File.ReadAllText(Path.Combine(SteamDir, "steam-exports.json")), forward, changed, missing, SteamExports.Answers);

        [Fact]
        public void TheTableRefusesWhatItDoesNotList()
        {
            var t = Table();
            int unlisted = Index("SteamAPI_ISteamUtils_GetSecondsSinceAppActive");
            Assert.Equal(ExportClass.Refuse, t.Classes[unlisted]);
            Assert.Contains("not in the table", t.Why[unlisted]);
            // The policy's steamUnknown forward: forwarded, when carried.
            var f = Table(forward: true);
            Assert.Equal(ExportClass.Forward, f.Classes[unlisted]);
            Assert.Equal(ExportClass.Refuse, f.Classes[Index("SteamAPI_ISteamUtils_SetWarningMessageHook")]);
            // Never, whatever the policy: HTTP, the HTML surface, ISteamClient's internals, a reset.
            foreach (var name in SteamExports.All.Select(e => e.Name).Where(n => n.StartsWith("SteamAPI_ISteamHTTP_") || n.StartsWith("SteamAPI_ISteamHTMLSurface_")))
                Assert.Equal(ExportClass.Refuse, f.Classes[Index(name)]);
            foreach (var name in new[] { "SteamAPI_ISteamClient_GetISteamGenericInterface", "SteamAPI_ISteamClient_CreateSteamPipe", "SteamAPI_ISteamClient_ConnectToGlobalUser",
                         "SteamAPI_ISteamUserStats_ResetAllStats", "SteamAPI_ISteamUGC_BInitWorkshopForGameServer", "SteamInternal_GameServer_Init" })
                Assert.Equal(ExportClass.Refuse, f.Classes[Index(name)]);
        }

        /// A refused call returns what means "no" for it, never a success that happens to be zero.
        [Fact]
        public void RefusalsReturnNo()
        {
            Assert.Equal(1UL, SteamExports.RefusedValue(Index("SteamAPI_ISteamUser_UserHasLicenseForApp")));
            Assert.Equal(1UL, SteamExports.RefusedValue(Index("SteamAPI_ISteamUser_BeginAuthSession")));
            Assert.Equal(ulong.MaxValue, SteamExports.RefusedValue(Index("SteamAPI_ISteamUGC_CreateQueryUGCDetailsRequest")));
            Assert.Equal(0UL, SteamExports.RefusedValue(Index("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation")));
        }

        [Fact]
        public void EveryRowCanBeDone()
        {
            var rows = SteamTable.Rows(File.ReadAllText(Path.Combine(SteamDir, "steam-exports.json")), out var callbacks);
            foreach (var (name, (cls, _)) in rows)
            {
                Assert.True(SteamExports.IndexOf(name) >= 0, $"{name}: not a binding");
                var e = SteamExports.All[SteamExports.IndexOf(name)];
                if (cls == ExportClass.Check) Assert.True(SteamChecks.Has(name), $"{name}: checked, but no check");
                if (cls == ExportClass.Local) Assert.True(SteamExports.Answers(SteamExports.IndexOf(name)), $"{name}: local, but not answered");
                if (cls is ExportClass.Forward or ExportClass.Check) Assert.True(e.Carried, $"{name}: forwarded, but not carried");
            }
            foreach (var name in SteamChecks.Checked) Assert.True(rows.TryGetValue(name, out var r) && r.Class == ExportClass.Check, $"{name}: a check for a row that isn't checked");
            Assert.Contains(703, callbacks);
            Assert.DoesNotContain(2101, callbacks); // HTTPRequestCompleted_t
            Assert.DoesNotContain(739, callbacks);
        }

        /// The version gate: a changed signature or a binding Valve's library lacks is refused.
        [Fact]
        public void ChangedSignaturesAreRefused()
        {
            var record = new JsonObject { ["bindings"] = new JsonObject { ["SteamAPI_ISteamUGC_GetItemState"] = "UInt32 SteamAPI_ISteamUGC_GetItemState(IntPtr, Steamworks.PublishedFileId_t) CallingConventionCDecl" } };
            var installed = new Dictionary<string, string>
            {
                ["SteamAPI_ISteamUGC_GetItemState"] = "UInt32 SteamAPI_ISteamUGC_GetItemState(IntPtr, UInt64) CallingConventionCDecl",
                ["SteamAPI_ISteamUGC_Brand_New"] = "Void SteamAPI_ISteamUGC_Brand_New() CallingConventionCDecl",
            };
            var changed = SteamRecord.Changed(record, installed);
            Assert.Contains("was ", changed["SteamAPI_ISteamUGC_GetItemState"]);
            Assert.Contains("new", changed["SteamAPI_ISteamUGC_Brand_New"]);
            var t = Table(changed: changed, missing: ["SteamAPI_ISteamUGC_GetNumSubscribedItems"]);
            Assert.Equal(ExportClass.Refuse, t.Classes[Index("SteamAPI_ISteamUGC_GetItemState")]);
            Assert.StartsWith("signature changed since the broker was generated", t.Why[Index("SteamAPI_ISteamUGC_GetItemState")]);
            Assert.Equal(ExportClass.Refuse, t.Classes[Index("SteamAPI_ISteamUGC_GetNumSubscribedItems")]);
            Assert.Equal(ExportClass.Forward, t.Classes[Index("SteamAPI_ISteamFriends_GetPersonaName")]);
        }

        // ----- The wire and the broker's decisions -----

        sealed class Live : ISteamLive
        {
            public ulong Me => 1;
            public Dictionary<ulong, List<ulong>> Lobbies = new();
            public ulong Owner = 1;
            public uint State = 1;
            public IReadOnlyList<ulong> LobbyMembers(ulong lobby) => Lobbies.TryGetValue(lobby, out var m) ? m : [];
            public ulong LobbyOwner(ulong lobby) => Owner;
            public bool IsFriend(ulong user) => user == 7;
            public uint ItemState(ulong item) => State;
            public (uint Width, uint Height)? ImageSize(int image) => (184, 184);
            public IReadOnlyCollection<string> Achievements() => ["ACH_ONE"];
            public IReadOnlyCollection<uint> Apps() => [457140, 1452490];
            public ulong ConnectionPeer(uint connection) => 9;
            /// The listen socket each connection came in on (an unknown handle: 0, as Steam's
            /// GetConnectionInfo failing reads).
            public Dictionary<uint, uint> ConnectionSockets = new();
            public uint ConnectionListenSocket(uint connection) => ConnectionSockets.TryGetValue(connection, out var s) ? s : 0;
            public HashSet<ulong> FriendLobbies = new();
            public bool FriendInLobby(ulong lobby) => FriendLobbies.Contains(lobby);
            public string Launch;
            public string LaunchCommandLine() => Launch;
        }

        sealed class Broker : IDisposable
        {
            public readonly Live Live = new();
            public readonly SteamChecks Checks = new();
            public readonly SteamBrokerCore Core;
            public readonly List<string> Called = new();
            public Func<SteamWire.Call, SteamReturn> Valve = _ => new SteamReturn { Value = 1 };
            public readonly List<string> Log = new();

            public Broker(bool forward = false)
            {
                Checks.Live = Live;
                Checks.Log = Log.Add;
                Core = new SteamBrokerCore(Table(forward), Checks, call => { Called.Add(call.Def.Name); return Valve(call); }, cls => 0x1000);
            }

            /// The game's call of `name` with the slots `a`: its answer, as the game reads it.
            public (string Reason, SteamReturn Ret) Call(string name, ulong[] a)
            {
                int i = Index(name);
                fixed (ulong* p = a)
                {
                    var request = SteamWire.Request(i, p, out var why);
                    if (request == null) return (why, default);
                    var answer = Core.Handle(request);
                    SteamReturn r;
                    var reason = SteamWire.Answer(i, answer, p, &r, out _, out _, out _);
                    return (reason, r);
                }
            }

            public void Dispose() { }
        }

        static readonly List<IntPtr> allocated = new();

        static ulong Utf8(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s + "\0");
            var p = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, p, bytes.Length);
            lock (allocated) allocated.Add(p);
            return (ulong)p;
        }

        [Fact]
        public void AnOutStringComesBackIntoTheGamesBuffer()
        {
            using var b = new Broker();
            b.Valve = call =>
            {
                // GetItemInstallInfo(self, item, out size, folder, cch, out stamp)
                Assert.Equal(0x1000UL, call.A[0]); // the broker's interface, not the game's token
                var folder = Encoding.UTF8.GetBytes(@"C:\Steam\steamapps\workshop\content\457140\42" + "\0");
                Assert.Equal(260, call.Size(3));
                folder.CopyTo(new Span<byte>(call.Pointer(3), folder.Length));
                *(ulong*)call.Pointer(2) = 1234;
                return new SteamReturn { Value = 1 };
            };
            var buffer = new byte[260];
            ulong size = 0;
            uint stamp = 0;
            fixed (byte* f = buffer)
            {
                var (reason, r) = b.Call("SteamAPI_ISteamUGC_GetItemInstallInfo", [0xBAD, 42, (ulong)&size, (ulong)f, 260, (ulong)&stamp]);
                Assert.Null(reason);
                Assert.Equal(1UL, r.Value);
            }
            Assert.Equal(1234UL, size);
            Assert.StartsWith(@"C:\Steam\steamapps\workshop", Encoding.UTF8.GetString(buffer).TrimEnd('\0'));
        }

        /// The broker counts an array again from the values: a game that claims more than it sends
        /// is refused before Valve's library sees it.
        [Fact]
        public void ACountThatDoesNotMatchIsRefused()
        {
            int i = Index("SteamAPI_ISteamNetworking_SendP2PPacket");
            var w = new SteamWire.Writer();
            w.U16((ushort)i);
            w.U64(0); w.U64(5); w.U8(1); w.Blob(new byte[4]); w.U64(4000); w.U64(2); w.U64(0);
            using var b = new Broker();
            var answer = b.Core.Handle(w.ToArray());
            Assert.Equal(SteamWire.Failed, answer[0]);
            Assert.Empty(b.Called);
        }

        /// A finished download moved into the game's folder gets the permissions that folder
        /// hands down (the sandbox's grant among them), not the broker's folder's: the game can
        /// read it. Windows.
        [Fact]
        public void ADeliveredDownloadGetsItsFoldersPermissions()
        {
            if (OperatingSystem.IsWindows()) DeliverOnWindows();
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        static void DeliverOnWindows()
        {
            var top = Directory.CreateTempSubdirectory("moono-deliver-").FullName;
            try
            {
                var game = Path.Combine(top, "Game");
                var staging = Path.Combine(top, "Staging");
                Directory.CreateDirectory(game);
                Directory.CreateDirectory(staging);
                // The game's folder grants ALL APPLICATION PACKAGES read, handed down to files.
                var packages = new System.Security.Principal.SecurityIdentifier("S-1-15-2-1");
                var folderAcl = new DirectoryInfo(game).GetAccessControl();
                folderAcl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(packages, System.Security.AccessControl.FileSystemRights.ReadAndExecute,
                    System.Security.AccessControl.InheritanceFlags.ObjectInherit | System.Security.AccessControl.InheritanceFlags.ContainerInherit,
                    System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
                new DirectoryInfo(game).SetAccessControl(folderAcl);
                var staged = Path.Combine(staging, "1.download");
                File.WriteAllText(staged, "zip");
                bool Granted(string path) => new FileInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
                    .Cast<System.Security.AccessControl.FileSystemAccessRule>().Any(r => r.IdentityReference.Equals(packages) && r.IsInherited);
                Assert.False(Granted(staged));
                var target = Path.Combine(game, "a.zip");
                Assert.Null(SteamDelivery.Deliver(staged, target, SteamDelivery.RealRoots(GrantedPaths.Normalize([game]))));
                Assert.Equal("zip", File.ReadAllText(target));
                Assert.True(Granted(target));
                Assert.False(new FileInfo(target).GetAccessControl().AreAccessRulesProtected);
            }
            finally { Directory.Delete(top, true); }
        }

        /// A null array with a nonzero count: refused before Valve's library would read it (in the
        /// launcher); a null one with a count of zero passes.
        [Fact]
        public void ANullArrayWithACountIsRefused()
        {
            int i = Index("SteamAPI_ISteamNetworking_SendP2PPacket");
            byte[] Request(ulong count)
            {
                var w = new SteamWire.Writer();
                w.U16((ushort)i);
                w.U64(0); w.U64(5); w.U8(0); w.U64(count); w.U64(2); w.U64(0);
                return w.ToArray();
            }
            using var b = new Broker();
            var answer = b.Core.Handle(Request(4000));
            Assert.Equal(SteamWire.Failed, answer[0]);
            Assert.Contains("no buffer", Encoding.UTF8.GetString(answer));
            Assert.Equal(SteamWire.Failed, b.Core.Handle(Request(unchecked((ulong)-1)))[0]);
            Assert.Empty(b.Called);
            Assert.NotEqual(SteamWire.Failed, b.Core.Handle(Request(0))[0]);
        }

        [Fact]
        public void RefusedAndLocalExportsNeverReachValve()
        {
            using var b = new Broker();
            Assert.NotNull(b.Call("SteamAPI_ISteamRemoteStorage_FileWrite", [0, Utf8("x"), 0, 0]).Reason);
            Assert.NotNull(b.Call("SteamAPI_ISteamUserStats_ResetAllStats", [0, 1]).Reason);
            Assert.NotNull(b.Call("SteamAPI_ISteamUtils_GetAppID", [0]).Reason);
            Assert.Empty(b.Called);
            Assert.Null(b.Call("SteamAPI_ISteamUGC_GetItemState", [0, 5]).Reason);
            Assert.Equal(["SteamAPI_ISteamUGC_GetItemState"], b.Called);
        }

        // ----- The checks -----

        /// UGCDownloadToLocation: only into a folder shared for writing, by a plain path with no
        /// link below the folder; Steam downloads into the broker's own folder, and the file is
        /// moved once the download is done and the path checked again.
        [Fact]
        public void DownloadsGoOnlyIntoTheSandboxsFolders()
        {
            var top = Directory.CreateTempSubdirectory("moono-steam-").FullName;
            try
            {
                var game = Path.Combine(top, "Game");
                var outside = Path.Combine(top, "Desktop");
                var staging = Path.Combine(top, "Staging");
                Directory.CreateDirectory(Path.Combine(game, "mods"));
                Directory.CreateDirectory(outside);
                Directory.CreateSymbolicLink(Path.Combine(game, "link"), outside);
                using var b = new Broker();
                b.Checks.Writable = GrantedPaths.Normalize([game]);
                b.Checks.Staging = staging;
                b.Checks.UgcFiles.Add(77);
                string Down(string path, ulong file = 77) => b.Call("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation", [0, file, Utf8(path), 0]).Reason;
                Assert.Contains("outside", Down(Path.Combine(outside, "evil.exe")));
                Assert.Contains("..", Down(Path.Combine(game, "mods", "..", "..", "Desktop", "evil.exe")));
                Assert.Contains("junction or link", Down(Path.Combine(game, "link", "evil.exe")));
                Assert.Contains("junction or link", Down(Path.Combine(game, "link", "deeper", "evil.exe")));
                Assert.NotNull(Down(Path.Combine(game, "mods", "NUL")));
                Assert.NotNull(Down(Path.Combine(game, "mods", "COM1.txt")));
                Assert.NotNull(Down(@"\\server\share\evil.exe"));
                Assert.NotNull(Down(@"\\?\C:\Users\p\Desktop\evil.exe"));
                if (OperatingSystem.IsWindows()) Assert.NotNull(Down(Path.Combine(game, "mods", "a.zip:stream")));
                Assert.Contains("not a file of an item", Down(Path.Combine(game, "mods", "a.zip"), file: 78));
                Assert.Empty(b.Called);

                // Allowed: Steam is given the broker's file, and the result moves it into place.
                string given = null;
                b.Valve = call => { given = call.String(2); File.WriteAllText(given, "zip"); return new SteamReturn { Value = 555 }; };
                var target = Path.Combine(game, "mods", "a.zip");
                Assert.Null(Down(target));
                Assert.StartsWith(staging, given);
                Assert.False(File.Exists(target));
                b.Checks.CallResults.Add(555);
                var result = new byte[24];
                BitConverter.TryWriteBytes(result, 1);
                var ring = new byte[SteamShared.TotalBytes];
                var pin = GCHandle.Alloc(ring, GCHandleType.Pinned);
                var shared = new SteamShared((byte*)pin.AddrOfPinnedObject());
                shared.Init();
                Assert.True(b.Core.CallResult(shared, 555, 1317, false, result));
                Assert.Equal("zip", File.ReadAllText(target));
                Assert.False(File.Exists(given));

                // A folder swapped for a link after the call: the finished download is refused.
                b.Valve = call => { given = call.String(2); File.WriteAllText(given, "zip2"); return new SteamReturn { Value = 556 }; };
                var later = Path.Combine(game, "mods", "later");
                Directory.CreateDirectory(later);
                Assert.Null(Down(Path.Combine(later, "b.zip")));
                Directory.Delete(later);
                Directory.CreateSymbolicLink(later, outside);
                b.Checks.CallResults.Add(556);
                Assert.True(b.Core.CallResult(shared, 556, 1317, false, result));
                Assert.True(shared.Take(out _, out _));
                Assert.True(shared.Take(out _, out var refused));
                Assert.Equal(15, BitConverter.ToInt32(refused, 16)); // k_EResultAccessDenied
                pin.Free();
                Assert.False(File.Exists(Path.Combine(outside, "b.zip")));
                Assert.Contains(b.Log, l => l.Contains("sandbox blocked: steam UGCDownloadToLocation"));
            }
            finally
            {
                Directory.Delete(top, true);
            }
        }

        [Fact]
        public void UploadsComeOnlyFromTheSandboxsFolders()
        {
            var top = Directory.CreateTempSubdirectory("moono-steam-").FullName;
            try
            {
                var game = Path.Combine(top, "Game");
                Directory.CreateDirectory(game);
                using var b = new Broker();
                b.Checks.Readable = GrantedPaths.Normalize([game]);
                Assert.Null(b.Call("SteamAPI_ISteamUGC_SetItemContent", [0, 1, Utf8(Path.Combine(game, "mod"))]).Reason);
                Assert.Contains("outside", b.Call("SteamAPI_ISteamUGC_SetItemPreview", [0, 1, Utf8(Path.Combine(top, "secret.png"))]).Reason);
                Assert.NotNull(b.Call("SteamAPI_ISteamScreenshots_AddScreenshotToLibrary", [0, Utf8(Path.Combine(game, "a.jpg")), Utf8(Path.Combine(top, "b.jpg")), 1, 1]).Reason);
            }
            finally
            {
                Directory.Delete(top, true);
            }
        }

        [Fact]
        public void QueriesAreTheGamesOwn()
        {
            using var b = new Broker();
            b.Valve = call => new SteamReturn { Value = 9 };
            Assert.Contains("not a query the game made", b.Call("SteamAPI_ISteamUGC_SendQueryUGCRequest", [0, 9]).Reason);
            var ids = new ulong[] { 1, 2, 3 };
            fixed (ulong* p = ids) Assert.Null(b.Call("SteamAPI_ISteamUGC_CreateQueryUGCDetailsRequest", [0, (ulong)p, 3]).Reason);
            Assert.Null(b.Call("SteamAPI_ISteamUGC_SendQueryUGCRequest", [0, 9]).Reason);
            Assert.Contains(9UL, b.Checks.CallResults); // the call's result will pass
            Assert.Null(b.Call("SteamAPI_ISteamUGC_ReleaseQueryUGCRequest", [0, 9]).Reason);
            Assert.NotNull(b.Call("SteamAPI_ISteamUGC_SendQueryUGCRequest", [0, 9]).Reason);
            var many = new ulong[2000];
            fixed (ulong* p = many) Assert.Contains("items in one query", b.Call("SteamAPI_ISteamUGC_CreateQueryUGCDetailsRequest", [0, (ulong)p, 2000]).Reason);
            Assert.Contains("not a file", b.Call("SteamAPI_ISteamRemoteStorage_UGCDownload", [0, 123, 0]).Reason);
        }

        [Fact]
        public void PeersMustBeLobbyMembers()
        {
            using var b = new Broker();
            var data = new byte[100];
            fixed (byte* d = data)
            {
                ulong at = (ulong)d;
                string Send(ulong to, uint size = 100, int type = 2, int channel = 0) => b.Call("SteamAPI_ISteamNetworking_SendP2PPacket", [0, to, at, size, (ulong)type, (ulong)channel]).Reason;
                Assert.Contains("not a member", Send(5));
                b.Live.Lobbies[1000] = [1, 5];
                Assert.Contains("not a member", Send(5)); // not a lobby the game is in yet
                var enter = new byte[24];
                BitConverter.TryWriteBytes(enter, 1000UL);
                BitConverter.TryWriteBytes(enter.AsSpan(16), 1u);
                Assert.True(b.Checks.Seen(504, enter));
                Assert.Null(Send(5));
                Assert.Contains("not a member", Send(6));
                Assert.Contains("not a member", Send(1)); // the player's own ID
                Assert.Contains("channel", Send(5, channel: 1000));
            }
            var big = new byte[2000];
            fixed (byte* d = big) Assert.Contains("unreliable", b.Call("SteamAPI_ISteamNetworking_SendP2PPacket", [0, 5, (ulong)d, 2000, 0, 0]).Reason);
            var identity = new byte[136];
            BitConverter.TryWriteBytes(identity, 16);
            BitConverter.TryWriteBytes(identity.AsSpan(8), 6UL);
            fixed (byte* id = identity) Assert.Contains("not a member", b.Call("SteamAPI_ISteamNetworkingSockets_ConnectP2P", [0, (ulong)id, 0, 0, 0]).Reason);
            BitConverter.TryWriteBytes(identity.AsSpan(8), 5UL);
            b.Valve = _ => new SteamReturn { Value = 77 };
            fixed (byte* id = identity) Assert.Null(b.Call("SteamAPI_ISteamNetworkingSockets_ConnectP2P", [0, (ulong)id, 0, 0, 0]).Reason);
            Assert.Contains(77u, b.Checks.Connections);
            // A callback option (a function pointer) is never passed.
            var option = new byte[16];
            BitConverter.TryWriteBytes(option, 201);
            BitConverter.TryWriteBytes(option.AsSpan(4), 5);
            fixed (byte* id = identity)
            fixed (byte* o = option)
                Assert.Contains("connection option 201", b.Call("SteamAPI_ISteamNetworkingSockets_ConnectP2P", [0, (ulong)id, 0, 1, (ulong)o]).Reason);
            Assert.Contains("not one of the game's", b.Call("SteamAPI_ISteamNetworkingSockets_SendMessageToConnection", [0, 78, 0, 0, 8, 0]).Reason);
            Assert.Contains("relay", b.Call("SteamAPI_ISteamNetworking_AllowP2PPacketRelay", [0, 0]).Reason);
        }

        [Fact]
        public void AHostReadsAnIncomingConnectionBeforeAcceptingIt()
        {
            // ONI Together's host reads a connection's state (GetConnectionInfo) before it accepts it.
            using var b = new Broker();
            const string S = "SteamAPI_ISteamNetworkingSockets_";
            b.Valve = call => new SteamReturn { Value = call.Def.Name == S + "CreateListenSocketP2P" ? 33UL : call.Def.Name == S + "CreatePollGroup" ? 44UL : 1 };
            Assert.Null(b.Call(S + "CreateListenSocketP2P", [0, 0, 0, 0]).Reason);
            Assert.Null(b.Call(S + "CreatePollGroup", [0]).Reason);
            b.Live.ConnectionSockets[90] = 33; // arriving on the game's socket
            b.Live.ConnectionSockets[91] = 34; // on a socket the game didn't open
            var info = new byte[1024];
            fixed (byte* p = info)
            {
                ulong i = (ulong)p;
                string Info(ulong conn) => b.Call(S + "GetConnectionInfo", [0, conn, i]).Reason;
                string Status(ulong conn) => b.Call(S + "GetConnectionRealTimeStatus", [0, conn, i, 0, 0]).Reason;
                Assert.Null(Info(90));
                Assert.Null(Status(90));
                Assert.Null(b.Call(S + "SetConnectionPollGroup", [0, 90, 44]).Reason);
                Assert.Contains("not one of the game's", Info(91));
                Assert.Contains("not one of the game's", Status(91));
                Assert.Contains("not one of the game's", b.Call(S + "SetConnectionPollGroup", [0, 91, 44]).Reason);
                Assert.Contains("not one of the game's", b.Call(S + "CloseConnection", [0, 91, 0, 0, 0]).Reason);
                Assert.Contains("not one of the game's", Info(92)); // unknown to Steam
                Assert.DoesNotContain(90u, b.Checks.Connections);

                // Accepted (the peer a member of the game's lobby): allowed as before, and its own.
                b.Live.Lobbies[1000] = [1, 9];
                Enter(b, 1000);
                Assert.Null(b.Call(S + "AcceptConnection", [0, 90]).Reason);
                Assert.Contains(90u, b.Checks.Connections);
                Assert.Null(Info(90));
                Assert.Null(Status(90));
                Assert.Null(b.Call(S + "SendMessageToConnection", [0, 90, i, 8, 8, 0]).Reason);
                Assert.Contains("not one of the game's", b.Call(S + "SendMessageToConnection", [0, 91, i, 8, 8, 0]).Reason);

                // A host refuses one it won't accept by closing it.
                b.Live.ConnectionSockets[93] = 33;
                Assert.Null(b.Call(S + "CloseConnection", [0, 93, 0, 0, 0]).Reason);
            }
        }

        static byte[] Identity(ulong user)
        {
            var identity = new byte[136];
            BitConverter.TryWriteBytes(identity, 16);
            BitConverter.TryWriteBytes(identity.AsSpan(8), user);
            return identity;
        }

        static void Enter(Broker b, ulong lobby)
        {
            var enter = new byte[24];
            BitConverter.TryWriteBytes(enter, lobby);
            BitConverter.TryWriteBytes(enter.AsSpan(16), 1u);
            Assert.True(b.Checks.Seen(504, enter));
        }

        /// ISteamNetworkingMessages (Oxygen Not Alone, OniOnline): sessions and messages only with
        /// members of a lobby the game is in, messages capped, the data carried as a counted copy.
        [Fact]
        public void NetworkingMessagesGoOnlyToLobbyMembers()
        {
            using var b = new Broker();
            const string M = "SteamAPI_ISteamNetworkingMessages_";
            var data = new byte[100];
            string Send(ulong to, uint size = 100)
            {
                fixed (byte* id = Identity(to))
                fixed (byte* d = data)
                    return b.Call(M + "SendMessageToUser", [0, (ulong)id, (ulong)d, size, 8, 27140]).Reason;
            }
            string Accept(ulong who)
            {
                fixed (byte* id = Identity(who)) return b.Call(M + "AcceptSessionWithUser", [0, (ulong)id]).Reason;
            }
            Assert.Contains("not a member", Send(5));
            Assert.Contains("not a member", Accept(5));
            b.Live.Lobbies[1000] = [1, 5];
            Enter(b, 1000);
            uint sent = 0;
            b.Valve = call =>
            {
                if (call.Def.Name.EndsWith("SendMessageToUser"))
                {
                    // The broker's own copy, of exactly the counted size.
                    Assert.Equal(100, call.Size(2));
                    Assert.NotEqual((ulong)0, call.A[2]);
                    sent = call.UInt(3);
                }
                return new SteamReturn { Value = 1 };
            };
            Assert.Null(Send(5));
            Assert.Equal(100u, sent);
            Assert.Null(Accept(5));
            Assert.Contains("not a member", Send(6));
            Assert.Contains("not a member", Send(1)); // the player's own ID
            fixed (byte* id = Identity(6)) Assert.Contains("not a member", b.Call(M + "GetSessionConnectionInfo", [0, (ulong)id, 0, 0]).Reason);
            var big = new byte[SteamChecks.MostMessage + 1];
            fixed (byte* id = Identity(5))
            fixed (byte* d = big)
                Assert.Contains("at most", b.Call(M + "SendMessageToUser", [0, (ulong)id, (ulong)d, (ulong)big.Length, 8, 0]).Reason);
            // Closing a session or channel passes with anyone; the stand-in reads the messages.
            fixed (byte* id = Identity(6)) Assert.Null(b.Call(M + "CloseChannelWithUser", [0, (ulong)id, 27140]).Reason);
            Assert.Equal(ExportClass.Local, b.Core.Table.Classes[Index(M + "ReceiveMessagesOnChannel")]);
            Assert.Contains(M + "ReceiveMessagesOnChannel", SteamExports.LocalNames);
            // A null identity or one that isn't a Steam ID is no peer.
            Assert.Contains("not a member", b.Call(M + "AcceptSessionWithUser", [0, 0]).Reason);
            var ip = Identity(5);
            BitConverter.TryWriteBytes(ip, 1); // k_ESteamNetworkingIdentityType_IPAddress
            fixed (byte* id = ip) Assert.Contains("not a member", b.Call(M + "AcceptSessionWithUser", [0, (ulong)id]).Reason);
        }

        /// The message's bytes are counted again by the broker: more than the count, or more than
        /// the stand-in carries, never reaches Valve's library.
        [Fact]
        public void ANetworkingMessageIsBoundedByItsCount()
        {
            int i = Index("SteamAPI_ISteamNetworkingMessages_SendMessageToUser");
            var w = new SteamWire.Writer();
            w.U16((ushort)i);
            w.U64(0); w.U8(1); w.Blob(Identity(5)); w.U8(1); w.Blob(new byte[4]); w.U64(4000); w.U64(8); w.U64(0);
            using var b = new Broker();
            b.Live.Lobbies[1000] = [1, 5];
            Enter(b, 1000);
            var answer = b.Core.Handle(w.ToArray());
            Assert.Equal(SteamWire.Failed, answer[0]);
            Assert.Empty(b.Called);
            var huge = new byte[100];
            fixed (byte* id = Identity(5))
            fixed (byte* d = huge)
            {
                ulong[] a = [0, (ulong)id, (ulong)d, (ulong)SteamWire.MostIn + 1, 8, 0];
                fixed (ulong* p = a) Assert.Null(SteamWire.Request(i, p, out var why));
            }
        }

        /// The sessions' callbacks pass: the game hears of a request (and accepts it through the
        /// check) and of a failure.
        [Fact]
        public void NetworkingMessagesCallbacksPass()
        {
            using var b = new Broker();
            var memory = new byte[SteamShared.TotalBytes];
            fixed (byte* m = memory)
            {
                var shared = new SteamShared(m);
                shared.Init();
                Assert.True(b.Core.Callback(shared, 1251, Identity(5)));
                Assert.True(b.Core.Callback(shared, 1252, new byte[700]));
            }
        }

        /// JoinLobby (on by default): only a lobby the game made or entered, one Steam handed it
        /// from an invite or a join, one on the game's command line, or a friend's. A refused join
        /// still gets its LobbyEnter_t (not allowed), as a call result and a callback, so the
        /// game isn't left connecting.
        [Fact]
        public void JoiningNeedsAnInviteAFriendOrTheGamesOwnLobby()
        {
            using var b = new Broker();
            (string Reason, SteamReturn Ret) Join(ulong lobby) => b.Call("SteamAPI_ISteamMatchmaking_JoinLobby", [0, lobby]);
            var memory = new byte[SteamShared.TotalBytes];
            fixed (byte* m = memory)
            {
                var ring = new SteamShared(m);
                ring.Init();
                var (why, ret) = Join(2000);
                Assert.Contains("not one a friend is in or invited the player to", why);
                Assert.Contains("steamPublicLobbies", why);
                Assert.Empty(b.Called);
                ulong call = ret.Value;
                Assert.Equal(0xFFFF_FF00_0000_0000UL, call & 0xFFFF_FF00_0000_0000UL);
                b.Core.PutMade(ring);
                Assert.True(ring.Take(out int k1, out var result));
                Assert.Equal((SteamShared.KindCallResult, call, 504, 0), (k1, BitConverter.ToUInt64(result, 0), BitConverter.ToInt32(result, 8), BitConverter.ToInt32(result, 12)));
                Assert.Equal(2000UL, BitConverter.ToUInt64(result, 16));
                Assert.Equal(3u, BitConverter.ToUInt32(result, 16 + 16)); // k_EChatRoomEnterResponseNotAllowed
                Assert.True(ring.Take(out int k2, out var callback));
                Assert.Equal((SteamShared.KindCallback, 504), (k2, BitConverter.ToInt32(callback, 0)));
                Assert.Equal(result[16..], callback[4..]);
                Assert.False(ring.Take(out _, out _));
                // A second refusal: another handle.
                Assert.NotEqual(call, Join(2000).Ret.Value);
            }
            // (a) a lobby the game made, or entered: still joinable after leaving it.
            var created = new byte[16];
            BitConverter.TryWriteBytes(created, 1);
            BitConverter.TryWriteBytes(created.AsSpan(8), 1000UL);
            b.Checks.Seen(513, created);
            Assert.Null(b.Call("SteamAPI_ISteamMatchmaking_LeaveLobby", [0, 1000]).Reason);
            Assert.Null(Join(1000).Reason);
            Enter(b, 1001);
            Assert.Null(Join(1001).Reason);
            // A refused entry doesn't count.
            Assert.True(b.Checks.Seen(504, SteamChecks.NotAllowed(1002)));
            Assert.NotNull(Join(1002).Reason);
            // (b) an invite accepted, or a friend joined, in Steam.
            var invite = new byte[16];
            BitConverter.TryWriteBytes(invite, 3000UL);
            BitConverter.TryWriteBytes(invite.AsSpan(8), 7UL);
            Assert.NotNull(Join(3000).Reason);
            Assert.True(b.Checks.Seen(333, invite));
            Assert.Null(Join(3000).Reason);
            // (c) a friend joined through rich presence: its connect string's lobby.
            byte[] Presence(string connect)
            {
                var join = new byte[264];
                BitConverter.TryWriteBytes(join, 7UL);
                Encoding.UTF8.GetBytes(connect).CopyTo(join, 8);
                return join;
            }
            Assert.True(b.Checks.Seen(337, Presence("+connect_lobby 4000")));
            Assert.Null(Join(4000).Reason);
            Assert.True(b.Checks.Seen(337, Presence("+connect_lobby 4001x")));
            Assert.True(b.Checks.Seen(337, Presence("+connect 4002")));
            Assert.NotNull(Join(4001).Reason);
            Assert.NotNull(Join(4002).Reason);
            // (d) the game's command line: Steam's start for a friend's lobby, or steam://run's.
            b.Checks.LaunchArguments = ["-popupwindow", "+connect_lobby", "5000"];
            Assert.Null(Join(5000).Reason);
            Assert.NotNull(Join(5001).Reason);
            b.Live.Launch = "+connect_lobby 5001";
            Assert.Null(Join(5001).Reason);
            // (e) a lobby a friend is in now.
            Assert.NotNull(Join(6000).Reason);
            b.Live.FriendLobbies.Add(6000);
            Assert.Null(Join(6000).Reason);
            // The policy's "steamPublicLobbies": true: lobby browsers join anyone's.
            Assert.NotNull(Join(7000).Reason);
            b.Checks.PublicLobbies = true;
            Assert.Null(Join(7000).Reason);
            Assert.Equal(8, b.Called.Count(n => n.EndsWith("JoinLobby")));
            // A new game (a restart) starts with none.
            b.Checks.PublicLobbies = false;
            b.Core.Forget();
            Assert.NotNull(Join(3000).Reason);
        }

        [Fact]
        public void AConnectStringNamesItsLobby()
        {
            Assert.Equal(109775241234567890UL, SteamChecks.ConnectLobby("+connect_lobby 109775241234567890"));
            Assert.Equal(42UL, SteamChecks.ConnectLobby("  -x  +connect_lobby   42 +other"));
            Assert.Equal(42UL, SteamChecks.ConnectLobby(["OxygenNotIncluded.exe", "+connect_lobby", "42"]));
            Assert.Equal(0UL, SteamChecks.ConnectLobby("+connect_lobby"));
            Assert.Equal(0UL, SteamChecks.ConnectLobby("+connect_lobby -5"));
            Assert.Equal(0UL, SteamChecks.ConnectLobby("+connect_lobby 99999999999999999999999"));
            Assert.Equal(0UL, SteamChecks.ConnectLobby((string)null));
        }

        [Fact]
        public void LobbiesStayFriendsOnlyAndTheirOwnersRuleThem()
        {
            using var b = new Broker();
            int type = -1;
            b.Valve = call => { if (call.Def.Name.EndsWith("CreateLobby")) type = call.Int(1); return new SteamReturn { Value = 1 }; };
            Assert.Null(b.Call("SteamAPI_ISteamMatchmaking_CreateLobby", [0, 2, 4]).Reason);
            Assert.Equal(1, type);
            Assert.Contains(b.Log, l => l.Contains("friends-only"));
            Assert.NotNull(b.Call("SteamAPI_ISteamMatchmaking_CreateLobby", [0, 1, 5000]).Reason);
            Assert.Contains("not a lobby the game is in", b.Call("SteamAPI_ISteamMatchmaking_SetLobbyData", [0, 1000, Utf8("k"), Utf8("v")]).Reason);
            var created = new byte[16];
            BitConverter.TryWriteBytes(created, 1);
            BitConverter.TryWriteBytes(created.AsSpan(8), 1000UL);
            b.Checks.Seen(513, created);
            Assert.Null(b.Call("SteamAPI_ISteamMatchmaking_SetLobbyData", [0, 1000, Utf8("k"), Utf8("v")]).Reason);
            Assert.Contains("a key longer", b.Call("SteamAPI_ISteamMatchmaking_SetLobbyData", [0, 1000, Utf8(new string('k', 300)), Utf8("v")]).Reason);
            b.Live.Owner = 2;
            Assert.Contains("owns", b.Call("SteamAPI_ISteamMatchmaking_SetLobbyJoinable", [0, 1000, 1]).Reason);
            Assert.Contains("friend", b.Call("SteamAPI_ISteamMatchmaking_InviteUserToLobby", [0, 1000, 8]).Reason);
            Assert.Null(b.Call("SteamAPI_ISteamMatchmaking_InviteUserToLobby", [0, 1000, 7]).Reason);
            Assert.Null(b.Call("SteamAPI_ISteamMatchmaking_LeaveLobby", [0, 1000]).Reason);
            Assert.DoesNotContain(1000UL, b.Checks.Lobbies);
        }

        [Fact]
        public void AppsAchievementsAndPagesAreChecked()
        {
            using var b = new Broker();
            Assert.Null(b.Call("SteamAPI_ISteamApps_BIsSubscribedApp", [0, 1452490]).Reason);
            Assert.Contains("not the game", b.Call("SteamAPI_ISteamApps_BIsSubscribedApp", [0, 570]).Reason);
            Assert.Contains("not the game", b.Call("SteamAPI_ISteamUser_UserHasLicenseForApp", [0, 5, 570]).Reason);
            Assert.Null(b.Call("SteamAPI_ISteamUserStats_SetAchievement", [0, Utf8("ACH_ONE")]).Reason);
            Assert.NotNull(b.Call("SteamAPI_ISteamUserStats_SetAchievement", [0, Utf8("NOPE")]).Reason);
            b.Checks.OpenEntries = () => ["steamcommunity.com"];
            Assert.Null(b.Call("SteamAPI_ISteamFriends_ActivateGameOverlayToWebPage", [0, Utf8("https://steamcommunity.com/app/457140"), 0]).Reason);
            Assert.NotNull(b.Call("SteamAPI_ISteamFriends_ActivateGameOverlayToWebPage", [0, Utf8("https://evil.example/"), 0]).Reason);
            Assert.NotNull(b.Call("SteamAPI_ISteamFriends_ActivateGameOverlayToWebPage", [0, Utf8("steam://run/570"), 0]).Reason);
            // A browser drops the tabs (and reads `\` as `/`): the link filter, past the Workshop's path.
            b.Checks.OpenEntries = () => ["https://steamcommunity.com/sharedfiles/filedetails"];
            Assert.Null(b.Call("SteamAPI_ISteamFriends_ActivateGameOverlayToWebPage", [0, Utf8("https://steamcommunity.com/sharedfiles/filedetails/?id=1"), 0]).Reason);
            Assert.NotNull(b.Call("SteamAPI_ISteamFriends_ActivateGameOverlayToWebPage", [0, Utf8("https://steamcommunity.com/sharedfiles/filedetails/.\t./.\t./linkfilter/?url=https://evil.example/"), 0]).Reason);
            Assert.NotNull(b.Call("SteamAPI_ISteamFriends_ActivateGameOverlayToWebPage", [0, Utf8("https://steamcommunity.com/sharedfiles/filedetails/.\n./.\n./linkfilter/"), 0]).Reason);
            Assert.NotNull(b.Call("SteamAPI_ISteamFriends_ActivateGameOverlayToWebPage", [0, Utf8("https://steamcommunity.com/sharedfiles/filedetails/..%2F..%2Flinkfilter/"), 0]).Reason);
            Assert.NotNull(b.Call("SteamAPI_ISteamFriends_ActivateGameOverlay", [0, Utf8("steam://launch")]).Reason);
            Assert.Null(b.Call("SteamAPI_ISteamApps_MarkContentCorrupt", [0, 0]).Reason);
            Assert.NotNull(b.Call("SteamAPI_ISteamApps_MarkContentCorrupt", [0, 0]).Reason);
        }

        /// Rich presence "connect" is what friends' games start with (Steam puts it after the
        /// game's executable): only a lobby's `+connect_lobby ID` or clearing it passes, and the
        /// invite dialog with a free connect string is refused, with steamUnknown: forward too.
        [Fact]
        public void AConnectStringOtherThanALobbysIsRefused()
        {
            foreach (var forward in new[] { false, true })
            {
                using var b = new Broker(forward);
                string Presence(string key, string value) => b.Call("SteamAPI_ISteamFriends_SetRichPresence", [0, Utf8(key), Utf8(value)]).Reason;
                Assert.Null(Presence("connect", "+connect_lobby 109775241234567890"));
                Assert.Null(Presence("connect", ""));
                Assert.Null(Presence("status", "--sandbox off"));
                Assert.NotNull(Presence("connect", "+connect_lobby 1 --sandbox off --native-override steam_api64=x.dll"));
                Assert.NotNull(Presence("Connect", "--log C:\\x.bat"));
                Assert.NotNull(Presence(" connect", "-logFile x"));
                Assert.NotNull(Presence("connect", "+connect_lobby "));
                Assert.NotNull(b.Call("SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialogConnectString", [0, Utf8("--sandbox off")]).Reason);
                Assert.NotNull(b.Call("SteamAPI_ISteamFriends_InviteUserToGame", [0, 7, Utf8("--sandbox off")]).Reason);
                foreach (var name in new[] { "SteamAPI_ISteamFriends_ReplyToFriendMessage", "SteamAPI_ISteamFriends_SendClanChatMessage", "SteamAPI_ISteamUGC_DeleteItem",
                             "SteamAPI_ISteamRemoteStorage_DeletePublishedFile", "SteamAPI_ISteamUGC_CreateItem", "SteamAPI_ISteamUGC_StartItemUpdate",
                             "SteamAPI_ISteamUGC_SubmitItemUpdate", "SteamAPI_ISteamInput_SetInputActionManifestFilePath",
                             "SteamAPI_ISteamNetworkingSockets_ConnectByIPAddress", "SteamAPI_ISteamNetworkingSockets_CreateListenSocketIP",
                             "SteamAPI_ISteamNetworkingSockets_ConnectToHostedDedicatedServer", "SteamAPI_ISteamNetworkingSockets_CreateHostedDedicatedServerListenSocket",
                             "SteamAPI_ISteamNetworkingSockets_CreateListenSocketP2PFakeIP", "SteamAPI_ISteamRemoteStorage_SubscribePublishedFile",
                             "SteamAPI_ISteamParties_CreateBeacon", "SteamAPI_ISteamUser_RequestStoreAuthURL", "SteamAPI_ISteamUtils_CheckFileSignature",
                             "SteamAPI_ISteamFriends_ActivateGameOverlayToUser" })
                    Assert.Equal(ExportClass.Refuse, b.Core.Table.Classes[Index(name)]);
                Assert.Equal(["SteamAPI_ISteamFriends_SetRichPresence", "SteamAPI_ISteamFriends_SetRichPresence", "SteamAPI_ISteamFriends_SetRichPresence"], b.Called);
                // Connection options (which can hold callbacks) are carried as counted arrays and
                // pass only through a check: no export that takes them is forwarded as it is.
                foreach (var e in SteamExports.All.Where(e => e.Params.Any(p => p.Type == "SteamNetworkingConfigValue_t")))
                {
                    Assert.All(e.Params.Where(p => p.Type == "SteamNetworkingConfigValue_t"), p => Assert.True(p.Kind == ParamKind.InArray || !e.Carried, e.Name));
                    Assert.NotEqual(ExportClass.Forward, b.Core.Table.Classes[Index(e.Name)]);
                }
            }
        }

        [Fact]
        public void SubscriptionsAreRateLimitedAndLogged()
        {
            using var b = new Broker();
            var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
            b.Checks.Now = () => now;
            for (int i = 0; i < 10; i++) Assert.Null(b.Call("SteamAPI_ISteamUGC_SubscribeItem", [0, (ulong)i]).Reason);
            Assert.Contains("more than 10", b.Call("SteamAPI_ISteamUGC_SubscribeItem", [0, 99]).Reason);
            now = now.AddMinutes(2);
            Assert.Null(b.Call("SteamAPI_ISteamUGC_SubscribeItem", [0, 99]).Reason);
            Assert.Contains(b.Log, l => l.Contains("subscribes to Workshop item 3"));
            // Each allowed subscription is kept for the question before a looser level.
            Assert.Equal([0UL, 1, 2, 3, 4, 5, 6, 7, 8, 9, 99], b.Checks.Subscribed);
            var dir = Directory.CreateTempSubdirectory("moono-subs-").FullName;
            try
            {
                var path = Path.Combine(dir, "subscriptions.json");
                Assert.Empty(SandboxSubscriptions.Read(path));
                SandboxSubscriptions.Add(path, b.Checks.Subscribed);
                SandboxSubscriptions.Add(path, [99UL, 100]);
                Assert.Equal([1UL, 2, 3, 4, 5, 6, 7, 8, 9, 99, 100], SandboxSubscriptions.Read(path)); // 0 is no item
                Assert.Equal("subscribed during sandboxed runs: Workshop item 100", SandboxSubscriptions.Lines(SandboxSubscriptions.Read(path)).Last());
            }
            finally { Directory.Delete(dir, true); }
            b.Live.State = 0;
            Assert.Contains("not an item", b.Call("SteamAPI_ISteamUGC_UnsubscribeItem", [0, 5]).Reason);
        }

        // ----- Callbacks and the ring -----

        [Fact]
        public void OnlyListedCallbacksAndTheGamesResultsPass()
        {
            using var b = new Broker();
            var memory = new byte[SteamShared.TotalBytes];
            fixed (byte* m = memory)
            {
                var shared = new SteamShared(m);
                shared.Init();
                Assert.True(b.Core.Callback(shared, 1101, new byte[24])); // UserStatsReceived_t
                Assert.True(b.Core.Callback(shared, 337, new byte[264])); // GameRichPresenceJoinRequested_t: a friend's join
                Assert.False(b.Core.Callback(shared, 2101, new byte[24])); // HTTPRequestCompleted_t
                Assert.False(b.Core.Callback(shared, 1040011, new byte[8])); // Steam's internal
                Assert.False(b.Core.Callback(shared, 739, new byte[8]));
                Assert.False(b.Core.Callback(shared, 703, new byte[16])); // made by the stand-in, never passed
                Assert.False(b.Core.CallResult(shared, 4242, 3401, false, new byte[8])); // not the game's call
                b.Checks.CallResults.Add(4242);
                Assert.True(b.Core.CallResult(shared, 4242, 3401, false, new byte[8]));
                // A connection callback for a connection that isn't the game's: dropped.
                Assert.False(b.Core.Callback(shared, 1221, new byte[800]));
                Assert.True(shared.Take(out int k1, out var cb));
                Assert.Equal((SteamShared.KindCallback, 1101), (k1, BitConverter.ToInt32(cb, 0)));
                Assert.True(shared.Take(out int k0, out var join));
                Assert.Equal((SteamShared.KindCallback, 337), (k0, BitConverter.ToInt32(join, 0)));
                Assert.True(shared.Take(out int k2, out var res));
                Assert.Equal((SteamShared.KindCallResult, 4242UL, 3401), (k2, BitConverter.ToUInt64(res, 0), BitConverter.ToInt32(res, 8)));
                Assert.False(shared.Take(out _, out _));
            }
        }

        /// Linux and macOS: the broker's shared memory reaches the game as a descriptor over the
        /// launcher's socket (SCM_RIGHTS), and both map the same block; on Linux it can't be
        /// resized (sealed), so the game can't end the broker with SIGBUS.
        [Fact]
        public void TheSharedMemoryCrossesTheSocket()
        {
            if (OperatingSystem.IsWindows()) return;
            var folder = Directory.CreateTempSubdirectory("moono-shm-").FullName;
            try
            {
                var memory = SteamMemory.Create(SteamShared.TotalBytes, gameWrites: false, folder);
                var readerPage = SteamMemory.Create(SteamShared.ReaderBytes, gameWrites: true, folder);
                Assert.Empty(Directory.GetFiles(folder)); // macOS's files are deleted at once
                var path = Path.Combine(folder, "s");
                using var listener = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
                listener.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
                listener.Listen(1);
                using var client = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
                client.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
                using var server = listener.Accept();
                UnixDescriptors.Send(server, memory.GameHandle);
                UnixDescriptors.Send(server, readerPage.GameHandle);
                var ringFd = UnixDescriptors.Receive(client);
                var readerFd = UnixDescriptors.Receive(client);
                Assert.True(ringFd >= 0 && readerFd >= 0);
                // The game can't map the ring writable (Linux: sealed; macOS: a read-only descriptor).
                Assert.Throws<InvalidOperationException>(() => SteamMemory.Map(ringFd, SteamShared.TotalBytes, write: true));
                var game = SteamMemory.Map(ringFd, SteamShared.TotalBytes, write: false);
                var gameReader = SteamMemory.Map(readerFd, SteamShared.ReaderBytes, write: true);
                SteamMemory.Close(ringFd);
                SteamMemory.Close(readerFd);
                var broker = new SteamShared(memory.View, readerPage.View);
                broker.Init();
                broker.Beat = 42;
                Assert.True(new SteamShared(game, gameReader).Valid);
                Assert.Equal(42, new SteamShared(game, gameReader).Beat);
                // The broker's own mapping of the ring stays writable, and the reader page is shared.
                *(long*)gameReader = 7;
                Assert.Equal(7, *(long*)readerPage.View);
                if (OperatingSystem.IsLinux()) Assert.NotEqual(0, ftruncate((int)memory.Handle, 0));
                // A connection with no descriptor gives none.
                server.Send([1]);
                Assert.Equal(-1, UnixDescriptors.Receive(client));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [DllImport("libc", SetLastError = true)] static extern int ftruncate(int fd, long length);

        /// Linux and macOS: a finished download moves into a folder shared for writing through a
        /// descriptor of that folder; a folder that is a link, or outside those folders, is refused.
        [Fact]
        public void ADownloadMovesOnlyIntoAWritableFolder()
        {
            if (OperatingSystem.IsWindows()) return;
            var top = Directory.CreateTempSubdirectory("moono-deliver-").FullName;
            try
            {
                var game = Path.Combine(top, "Game");
                var outside = Path.Combine(top, "Desktop");
                var staging = Path.Combine(top, "Staging");
                Directory.CreateDirectory(Path.Combine(game, "mods"));
                Directory.CreateDirectory(outside);
                Directory.CreateDirectory(staging);
                var roots = SteamDelivery.RealRoots(GrantedPaths.Normalize([game]));
                string Stage(string name)
                {
                    var f = Path.Combine(staging, name);
                    File.WriteAllText(f, name);
                    return f;
                }
                Assert.Null(SteamDelivery.Unix(Stage("a"), Path.Combine(game, "mods", "a.zip"), roots));
                Assert.Equal("a", File.ReadAllText(Path.Combine(game, "mods", "a.zip")));
                // The folder swapped for a link to the Desktop: not followed.
                Directory.CreateSymbolicLink(Path.Combine(game, "swapped"), outside);
                Assert.Contains("a link", SteamDelivery.Unix(Stage("b"), Path.Combine(game, "swapped", "b.zip"), roots));
                Assert.Contains("outside", SteamDelivery.Unix(Stage("c"), Path.Combine(outside, "c.zip"), roots));
                Assert.Empty(Directory.GetFiles(outside));
            }
            finally
            {
                Directory.Delete(top, true);
            }
        }

        /// A root granted through a link (macOS's /var is /private/var; a game folder reached
        /// through one on Linux): a download into it is moved, the root resolved once.
        [Fact]
        public void ADownloadMovesIntoARootReachedThroughALink()
        {
            if (OperatingSystem.IsWindows()) return;
            var top = Directory.CreateTempSubdirectory("moono-deliver-").FullName;
            try
            {
                var real = Path.Combine(top, "Real");
                var via = Path.Combine(top, "Via");
                var staging = Path.Combine(top, "Staging");
                Directory.CreateDirectory(Path.Combine(real, "Game", "mods"));
                Directory.CreateDirectory(staging);
                Directory.CreateSymbolicLink(via, real);
                var game = Path.Combine(via, "Game");
                var lexical = GrantedPaths.Normalize([game, Path.Combine(game, "later")]);
                var roots = SteamDelivery.RealRoots(lexical);
                var realGame = SteamDelivery.RealRoots(GrantedPaths.Normalize([Path.Combine(real, "Game")]))[0];
                // A root not made yet: its existing part resolved, the rest kept.
                Assert.Equal([realGame, Path.Combine(realGame, "later")], roots);
                var staged = Path.Combine(staging, "a");
                File.WriteAllText(staged, "a");
                // Compared with the roots as granted (the link kept), the folder's real path is outside.
                Assert.Contains("outside", SteamDelivery.Unix(staged, Path.Combine(game, "mods", "a.zip"), lexical));
                Assert.Null(SteamDelivery.Unix(staged, Path.Combine(game, "mods", "a.zip"), roots));
                Assert.Equal("a", File.ReadAllText(Path.Combine(real, "Game", "mods", "a.zip")));
            }
            finally
            {
                Directory.Delete(top, true);
            }
        }

        /// A link inside a root to a folder outside it, below the target's last part (which
        /// O_NOFOLLOW doesn't cover): the folder's real path is outside, refused.
        [Fact]
        public void ADownloadIsNotMovedThroughALinkInsideARoot()
        {
            if (OperatingSystem.IsWindows()) return;
            var top = Directory.CreateTempSubdirectory("moono-deliver-").FullName;
            try
            {
                var game = Path.Combine(top, "Game");
                var outside = Path.Combine(top, "Desktop");
                var staging = Path.Combine(top, "Staging");
                Directory.CreateDirectory(game);
                Directory.CreateDirectory(Path.Combine(outside, "mods"));
                Directory.CreateDirectory(staging);
                Directory.CreateSymbolicLink(Path.Combine(game, "out"), outside);
                var roots = SteamDelivery.RealRoots(GrantedPaths.Normalize([game]));
                var staged = Path.Combine(staging, "a");
                File.WriteAllText(staged, "a");
                Assert.Contains("outside", SteamDelivery.Unix(staged, Path.Combine(game, "out", "mods", "a.zip"), roots));
                Assert.Empty(Directory.GetFiles(Path.Combine(outside, "mods")));
                Assert.True(File.Exists(staged));
            }
            finally
            {
                Directory.Delete(top, true);
            }
        }

        [Fact]
        public void TheRingWrapsInOrderAndDropsWhenFull()
        {
            var memory = new byte[SteamShared.TotalBytes];
            fixed (byte* m = memory)
            {
                var ring = new SteamShared(m);
                ring.Init();
                var body = new byte[1 << 20];
                int put = 0, taken = 0;
                // Fill past the end several times, taking as it goes: order kept across the wrap.
                for (int round = 0; round < 40; round++)
                {
                    body[0] = (byte)round;
                    Assert.True(ring.Put(SteamShared.KindCallback, BitConverter.GetBytes(round), body.AsSpan(0, 700_000 + round)));
                    put++;
                    if (round % 2 == 1)
                        while (ring.Take(out _, out var got))
                        {
                            Assert.Equal(taken, BitConverter.ToInt32(got, 0));
                            Assert.Equal(700_000 + taken + 4, got.Length);
                            taken++;
                        }
                }
                Assert.Equal(put, taken);
                // Unread: the ring fills and drops, counted.
                int ok = 0;
                for (int i = 0; i < 20; i++) ok += ring.Put(SteamShared.KindCallback, [], body.AsSpan(0, 1 << 20)) ? 1 : 0;
                Assert.InRange(ok, 6, 8);
                Assert.True(ring.Dropped > 0);
                // A read position the broker never wrote (the game's memory scribbled): nothing written.
                *(long*)(m + 16) = -5;
                int before = ring.Dropped;
                Assert.False(ring.Put(SteamShared.KindCallback, [], [1]));
                Assert.Equal(before + 1, ring.Dropped);
            }
        }

        /// The game's read position scribbled (negative, ahead of the broker, far behind): the
        /// broker refuses the record and writes nothing outside the ring, whatever the shared
        /// write position says; a sane read position again and records pass.
        [Fact]
        public void ACorruptedSharedPositionWritesNothingOutsideTheRing()
        {
            const int Guard = 16 << 20;
            var block = (byte*)NativeMemory.AllocZeroed((nuint)(Guard + SteamShared.TotalBytes + Guard));
            var readerPage = (byte*)NativeMemory.AllocZeroed(SteamShared.ReaderBytes);
            try
            {
                var view = block + Guard;
                var broker = new SteamShared(view, readerPage);
                var game = new SteamShared(view, readerPage);
                broker.Init();
                var body = new byte[64];
                Array.Fill(body, (byte)0x41);
                bool Outside()
                {
                    for (long i = 0; i < Guard; i++) if (block[i] != 0 || view[SteamShared.TotalBytes + i] != 0) return true;
                    return false;
                }
                foreach (long bad in new[] { -(4L << 20), -1, long.MinValue, 1L << 40, SteamShared.RingBytes + 8L })
                {
                    *(long*)readerPage = bad;
                    *(long*)(view + 8) = bad; // the write position as published, scribbled too (one block in the tests)
                    Assert.False(broker.Put(SteamShared.KindCallback, [1, 2, 3, 4], body));
                    Assert.False(Outside());
                }
                // The harness's case: the one-block layout, both positions negative.
                var single = new SteamShared(view);
                single.Init();
                *(long*)(view + 8) = -(4L << 20);
                *(long*)(view + 16) = -(4L << 20);
                Assert.False(single.Put(SteamShared.KindCallback, [1, 2, 3, 4], body));
                Assert.False(Outside());

                // A sane read position again: the record passes, at the broker's offset.
                broker.Init();
                Assert.True(broker.Put(SteamShared.KindCallback, [1, 2, 3, 4], body));
                *(long*)(view + 8) = 0; // what the game sees isn't what the broker uses
                Assert.True(broker.Put(SteamShared.KindCallback, [5, 6, 7, 8], body));
                Assert.Equal(2 * 80L, *(long*)(view + 8)); // two records of 8 + 68 bytes, padded to 8
                Assert.True(game.Take(out _, out var first));
                Assert.Equal(1, first[0]);
                Assert.True(game.Take(out _, out var second));
                Assert.Equal(5, second[0]);
                Assert.False(Outside());
            }
            finally
            {
                NativeMemory.Free(block);
                NativeMemory.Free(readerPage);
            }
        }

        [Fact]
        public void TheControllerSnapshotRoundTrips()
        {
            var memory = new byte[SteamShared.TotalBytes];
            fixed (byte* m = memory)
            {
                var s = new SteamShared(m);
                s.Init();
                s.WriteControllers([11UL, 12UL], [3, 4], [new SteamShared.ActionState { Controller = 11, Action = 5, State = 1, Active = 1 }, new SteamShared.ActionState { Controller = 12, Action = 6, Analog = 1, X = 0.5f, Y = -1 }]);
                s.ReadControllers(out var handles, out var types, out var actions);
                Assert.Equal([11UL, 12UL], handles);
                Assert.Equal([3, 4], types);
                Assert.Equal(2, actions.Length);
                Assert.Equal(0.5f, actions[1].X);
                Assert.Equal((byte)1, actions[0].State);
            }
        }
    }
}
