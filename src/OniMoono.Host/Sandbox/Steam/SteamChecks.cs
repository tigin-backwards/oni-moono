#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OniMoono.Host.Sandbox.Steam
{
    /// What the broker asks Valve's library to check a call (SteamBroker answers it from Steam;
    /// the tests from their own).
    internal interface ISteamLive
    {
        /// The player's Steam ID.
        ulong Me { get; }
        IReadOnlyList<ulong> LobbyMembers(ulong lobby);
        ulong LobbyOwner(ulong lobby);
        bool IsFriend(ulong user);
        /// ISteamUGC::GetItemState's flags (1: subscribed).
        uint ItemState(ulong item);
        /// An image's width and height, or null.
        (uint Width, uint Height)? ImageSize(int image);
        /// The app's achievements' API names (empty before the stats arrived).
        IReadOnlyCollection<string> Achievements();
        /// The app's own ID and its DLCs'.
        HashSet<uint> Apps();
        /// The Steam ID at the other end of a connection (0: not a Steam ID, or no connection).
        ulong ConnectionPeer(uint connection);
        /// The listen socket a connection came in on (0: one the game opened itself).
        uint ConnectionListenSocket(uint connection);
        /// Whether one of the player's Steam friends is in `lobby` now (their game's lobby).
        bool FriendInLobby(ulong lobby);
        /// What ISteamApps::GetLaunchCommandLine gives (a `steam://run` start's), or null.
        string? LaunchCommandLine();
    }

    /// The broker's checks (docs/SANDBOX.md, "Steam"), outside the sandbox where the game can't
    /// reach them: each `check` export of the table has a check before Valve's export is called
    /// (null: go on; else why it is refused), and some exports a note after (what the game now
    /// owns: query handles, lobbies, connections). The checks keep what they need to know: the
    /// handles the game made, the lobbies it is in, the files Steam downloaded for it.
    internal sealed unsafe class SteamChecks
    {
        public delegate string? Before(SteamChecks c, SteamWire.Call call);
        public delegate void After(SteamChecks c, SteamWire.Call call, ref SteamReturn ret);

        static readonly Dictionary<string, Before> before = new(StringComparer.Ordinal);
        static readonly Dictionary<string, After> after = new(StringComparer.Ordinal);

        public static bool Has(string export) => before.ContainsKey(export);
        public static IEnumerable<string> Checked => before.Keys;

        /// Steam's answers (the broker).
        public ISteamLive Live = null!;
        /// The folders Steam may write into for the game (shared with the sandbox for writing),
        /// and read from (shared with it at all).
        public IReadOnlyList<string> Writable = [], Readable = [];
        /// Where Steam installs the game's Workshop items.
        public IReadOnlyList<string> WorkshopRoots = [];
        /// The pages the game may open (the policy's openHosts).
        public Func<IEnumerable<string>> OpenEntries = () => [];
        /// The policy allows public lobbies, and joining any lobby (`"steamPublicLobbies": true`).
        public bool PublicLobbies { get; set; }
        /// The game's command line after its executable (Options.GameArguments): Steam starts
        /// a friend's game with `+connect_lobby ID` on it.
        public IReadOnlyList<string> LaunchArguments = [];
        public Action<string> Log = _ => { };
        public Func<DateTime> Now = () => DateTime.UtcNow;
        /// Where the broker has Steam download a file the game asked for (UGCDownloadToLocation),
        /// before it is moved into place: a folder the sandbox can't reach.
        public string? Staging;
        /// Moves a finished download into the game's folder (SteamBroker: through a handle on
        /// the folder, so a link swapped in meanwhile is not followed); null when done, else why.
        public Func<string, string, string?> Deliver = (from, to) =>
        {
            File.Move(from, to, overwrite: true);
            return null;
        };
        /// A struct field's offset (Steamworks.NET's layout).
        public static Func<string, string, int> OffsetOf = (_, _) => throw new InvalidOperationException("SteamChecks.OffsetOf is not set");

        // What the game made or was given, by kind.
        public readonly HashSet<ulong> Queries = new(), UgcFiles = new(), Downloaded = new(), Lobbies = new(), CallResults = new();
        public readonly HashSet<uint> ListenSockets = new(), PollGroups = new(), Connections = new();
        public readonly HashSet<ulong> ActionHandles = new(), AnalogHandles = new();
        /// The poll group each of the game's connections is in (the broker reads the others one by one).
        public readonly Dictionary<uint, uint> ConnectionGroup = new();
        /// The channels the game reads Steam's peer-to-peer packets on.
        public readonly HashSet<int> P2PChannels = new();
        /// The channels the game reads ISteamNetworkingMessages' messages on (any int; at most
        /// MostUserChannels of them).
        public readonly HashSet<int> UserChannels = new();
        /// The Workshop items the game subscribed to (allowed), for the question before a looser
        /// level (SandboxSubscriptions).
        public readonly List<ulong> Subscribed = new();
        /// The lobbies the game may join besides its friends' (docs/SANDBOX.md, "Steam"): the ones
        /// it made or entered, and those Steam handed it from the player's invites and joins.
        public readonly HashSet<ulong> Joinable = new();
        /// Steam Input started by the game (the broker then runs its frames).
        public bool InputStarted;
        /// Downloads to a location: the call -> (the staged file, where the game wants it).
        public readonly Dictionary<ulong, (string Staged, string Target)> Staged = new();
        readonly Dictionary<string, Queue<DateTime>> recent = new(StringComparer.Ordinal);
        bool markedCorrupt;
        int staged;


        public const int OniApp = 457140;
        public const int MostLobbyMembers = 250, MostQueryItems = 1000, MostChannel = 255, MostUnreliable = 1200, MostReliable = 1 << 20,
            MostMessage = 512 * 1024, MostLobbyKey = 255, MostLobbyValue = 8192, MostPresenceKey = 64, MostPresenceValue = 256, MostUserChannels = 64;

        /// The check before export `call.Def.Name`, or null when it has none (a `forward` export).
        public string? Check(SteamWire.Call call) => before.TryGetValue(call.Def.Name, out var check) ? check(this, call) : null;

        /// After Valve's export returned: what the game now owns.
        public void Note(SteamWire.Call call, ref SteamReturn ret)
        {
            if (call.Def.CallResult != null && ret.Value != 0) lock (CallResults) CallResults.Add(ret.Value);
            if (after.TryGetValue(call.Def.Name, out var note)) note(this, call, ref ret);
        }

        /// At most `count` in `seconds` of `what`; the rest refused.
        public string? Rate(string what, int count, int seconds)
        {
            var now = Now();
            if (!recent.TryGetValue(what, out var q)) recent[what] = q = new Queue<DateTime>();
            while (q.Count > 0 && now - q.Peek() > TimeSpan.FromSeconds(seconds)) q.Dequeue();
            if (q.Count >= count) return $"more than {count} in {seconds} s";
            q.Enqueue(now);
            return null;
        }

        static int Utf8Length(string? s) => s == null ? 0 : Encoding.UTF8.GetByteCount(s);

        bool Peer(ulong user)
        {
            if (user == 0 || user == Live.Me) return false;
            var lobbies = new ulong[Lobbies.Count];
            Lobbies.CopyTo(lobbies);
            foreach (var lobby in lobbies)
            {
                var members = Live.LobbyMembers(lobby);
                for (int i = 0; i < members.Count; i++)
                    if (members[i] == user) return true;
            }
            return false;
        }

        /// One of the game's connections, or one arriving on a listen socket the game opened (not
        /// yet accepted: the game reads its state, sets its poll group or closes it to refuse it).
        /// An unknown handle reads as socket 0, which the game never has.
        string? ConnectionOrIncoming(uint conn)
        {
            if (Connections.Contains(conn)) return null;
            uint socket = Live.ConnectionListenSocket(conn);
            return socket != 0 && ListenSockets.Contains(socket) ? null : "not one of the game's connections";
        }

        string? LobbyIn(ulong lobby) => Lobbies.Contains(lobby) ? null : "not a lobby the game is in";
        string? LobbyOwned(ulong lobby) => !Lobbies.Contains(lobby) ? "not a lobby the game is in" : Live.LobbyOwner(lobby) != Live.Me ? "not a lobby the game owns" : null;
        string? AppAllowed(uint app) => Live.Apps().Contains(app) ? null : $"app {app} is not the game or one of its DLCs";

        /// The lobby a command line or a rich presence "connect" names (`+connect_lobby ID`), or 0.
        internal static ulong ConnectLobby(IReadOnlyList<string> words)
        {
            bool next = false;
            for (int i = 0; i < words.Count; i++)
            {
                var word = words[i];
                if (next) return ulong.TryParse(word, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : 0;
                next = word == "+connect_lobby";
            }
            return 0;
        }

        internal static ulong ConnectLobby(string? line) => line == null ? 0 : ConnectLobby(line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        /// JoinLobby: a lobby the game made or entered, one Steam handed it from an invite or a
        /// join (GameLobbyJoinRequested_t, GameRichPresenceJoinRequested_t, `+connect_lobby` on
        /// the game's command line), or one a friend is in now. Any with the policy's
        /// `"steamPublicLobbies": true` (lobby browsers).
        string? MayJoin(ulong lobby)
        {
            if (PublicLobbies || lobby == 0) return null;
            lock (Joinable)
                if (Joinable.Contains(lobby)) return null;
            if (ConnectLobby(LaunchArguments) == lobby || ConnectLobby(Live.LaunchCommandLine()) == lobby || Live.FriendInLobby(lobby)) return null;
            return $"lobby {lobby} is not one a friend is in or invited the player to (the policy's \"steamPublicLobbies\": true allows any)";
        }

        /// The call result and callback a refused call still gets, so the game isn't left
        /// waiting: JoinLobby's LobbyEnter_t (504), its answer k_EChatRoomEnterResponseNotAllowed.
        public static (int Id, byte[] Data)? RefusedResult(SteamWire.Call call) =>
            call.Def.Name == "SteamAPI_ISteamMatchmaking_JoinLobby" ? (504, NotAllowed(call.Value(1))) : null;

        /// LobbyEnter_t for `lobby`: not allowed (3, k_EChatRoomEnterResponseNotAllowed).
        public static byte[] NotAllowed(ulong lobby)
        {
            var data = new byte[SteamExports.SizeOf("LobbyEnter_t")];
            BitConverter.TryWriteBytes(data.AsSpan(OffsetOf("LobbyEnter_t", "m_ulSteamIDLobby")), lobby);
            BitConverter.TryWriteBytes(data.AsSpan(OffsetOf("LobbyEnter_t", "m_EChatRoomEnterResponse")), 3u);
            return data;
        }

        /// A rich presence "connect" value the sandbox passes: none, or `+connect_lobby` and a
        /// lobby's id (digits).
        internal static bool LobbyConnect(string? value)
        {
            if (string.IsNullOrEmpty(value)) return true;
            const string Prefix = "+connect_lobby ";
            if (!value.StartsWith(Prefix, StringComparison.Ordinal) || value.Length == Prefix.Length || value.Length > Prefix.Length + 20) return false;
            foreach (var ch in value.AsSpan(Prefix.Length)) if (ch is < '0' or > '9') return false;
            return true;
        }

        /// A path Steam reads or writes for the game: plain, in one of `roots`, no link below.
        public static string? PathIn(string? path, IReadOnlyList<string> roots, bool writes)
        {
            if (path == null) return null;
            var (full, _, why) = GrantedPaths.Check(path, roots);
            return full != null ? null : $"{path}: Steam would {(writes ? "write" : "read")} it as you, and it is {why}";
        }

        // The struct a SteamNetworkingIdentity is: its type (16: a Steam ID) and the ID.
        static ulong IdentitySteamId(byte* identity) => identity != null && *(int*)identity == 16 ? *(ulong*)(identity + 8) : 0;

        /// Options allowed on a connection or listen socket: timeouts, buffers, rates, Nagle,
        /// packet size, symmetric connect, virtual port and user data; ints and floats only (no
        /// callbacks, no strings).
        static readonly HashSet<int> Options = [9, 10, 11, 12, 24, 25, 32, 37, 38, 40];

        static string? OptionsAllowed(SteamWire.Call call, int at, int countAt)
        {
            var p = call.Pointer(at);
            if (p == null) return null;
            int n = call.Int(countAt);
            for (int i = 0; i < n; i++)
            {
                int value = *(int*)(p + 16 * i), type = *(int*)(p + 16 * i + 4);
                if (!Options.Contains(value) || type is < 1 or > 3) return $"connection option {value} (type {type}) is not one the sandbox allows";
            }
            return null;
        }

        static void Add(string name, Before check, After? note = null)
        {
            before[name] = check;
            if (note != null) after[name] = note;
        }

        static void Note(string name, After note) => after[name] = note;

        static SteamChecks()
        {
            const string Ugc = "SteamAPI_ISteamUGC_", Storage = "SteamAPI_ISteamRemoteStorage_", Apps = "SteamAPI_ISteamApps_", Friends = "SteamAPI_ISteamFriends_",
                Lobby = "SteamAPI_ISteamMatchmaking_", P2P = "SteamAPI_ISteamNetworking_", Sockets = "SteamAPI_ISteamNetworkingSockets_";

            // ----- Workshop -----
            Add(Ugc + "CreateQueryUGCDetailsRequest", (c, x) => x.UInt(2) > MostQueryItems ? $"{x.UInt(2)} items in one query (at most {MostQueryItems})" : null,
                (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => { if (r.Value != ulong.MaxValue) c.Queries.Add(r.Value); });
            foreach (var name in new[] { "SendQueryUGCRequest", "SetReturnLongDescription", "SetReturnChildren", "GetQueryUGCChildren" })
                Add(Ugc + name, (c, x) => c.Queries.Contains(x.Value(1)) ? null : "not a query the game made");
            Add(Ugc + "SetLanguage", (c, x) => !c.Queries.Contains(x.Value(1)) ? "not a query the game made" : Utf8Length(x.String(2)) > 64 ? "a language name longer than 64 bytes" : null);
            Add(Ugc + "GetQueryUGCResult", (c, x) => c.Queries.Contains(x.Value(1)) ? null : "not a query the game made",
                (SteamChecks c, SteamWire.Call x, ref SteamReturn r) =>
                {
                    // The item's file and preview: the handles UGCDownload may then fetch.
                    if ((byte)r.Value == 0 || x.Pointer(3) == null) return;
                    c.UgcFiles.Add(*(ulong*)(x.Pointer(3) + OffsetOf("SteamUGCDetails_t", "m_hFile")));
                    c.UgcFiles.Add(*(ulong*)(x.Pointer(3) + OffsetOf("SteamUGCDetails_t", "m_hPreviewFile")));
                });
            Add(Ugc + "ReleaseQueryUGCRequest", (c, x) => c.Queries.Contains(x.Value(1)) ? null : "not a query the game made",
                (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => c.Queries.Remove(x.Value(1)));
            Add(Ugc + "GetSubscribedItems", (c, x) => x.UInt(2) > 100_000 ? "more than 100,000 items" : null);
            Add(Ugc + "DownloadItem", (c, x) => (c.Live.ItemState(x.Value(1)) & 1) != 0 ? null : $"item {x.Value(1)} is not one the player subscribed to");
            Add(Ugc + "SubscribeItem", (c, x) =>
            {
                var why = c.Rate("subscribe", 10, 60);
                c.Log(why == null ? $"sandbox: Steam: the game subscribes to Workshop item {x.Value(1)}" : $"sandbox: Steam: a Workshop subscription to {x.Value(1)} refused: {why}");
                if (why == null) lock (c.Subscribed) c.Subscribed.Add(x.Value(1));
                return why;
            });
            Add(Ugc + "UnsubscribeItem", (c, x) =>
            {
                var why = (c.Live.ItemState(x.Value(1)) & 1) == 0 ? "not an item the player subscribed to" : c.Rate("subscribe", 10, 60);
                c.Log(why == null ? $"sandbox: Steam: the game unsubscribes from Workshop item {x.Value(1)}" : $"sandbox: Steam: unsubscribing from {x.Value(1)} refused: {why}");
                return why;
            });
            Add(Ugc + "GetItemInstallInfo", (c, x) => null, (SteamChecks c, SteamWire.Call x, ref SteamReturn r) =>
            {
                // Steam's answer: the item's folder. One outside the Workshop's is not passed on.
                if ((byte)r.Value == 0 || x.Pointer(3) == null || c.WorkshopRoots.Count == 0) return;
                var folder = x.String(3) ?? "";
                if (c.WorkshopRoots.Any(root => GrantedPaths.Within(Path.TrimEndingDirectorySeparator(folder), root))) return;
                c.Log($"sandbox blocked: steam GetItemInstallInfo: item {x.Value(1)}'s folder {folder} is outside the Workshop's");
                r.Value = 0;
                new Span<byte>(x.Pointer(3), (int)x.Size(3)).Clear();
            });
            foreach (var name in new[] { "SetItemContent", "SetItemPreview" })
                Add(Ugc + name, (c, x) => PathIn(x.String(2), c.Readable, writes: false));
            Add(Ugc + "AddItemPreviewFile", (c, x) => PathIn(x.String(2), c.Readable, writes: false));
            Add(Ugc + "UpdateItemPreviewFile", (c, x) => PathIn(x.String(3), c.Readable, writes: false));
            Add("SteamAPI_ISteamScreenshots_AddScreenshotToLibrary", (c, x) => PathIn(x.String(1), c.Readable, false) ?? PathIn(x.String(2), c.Readable, false));
            Add("SteamAPI_ISteamScreenshots_AddVRScreenshotToLibrary", (c, x) => PathIn(x.String(2), c.Readable, false) ?? PathIn(x.String(3), c.Readable, false));
            // A file the game asked Steam to download may be read (the game reads a preview while
            // its download runs, and again until it is done).
            Add(Storage + "UGCDownload", (c, x) => c.UgcFiles.Contains(x.Value(1)) ? null : "not a file of an item the game looked up",
                (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => { if (r.Value != 0) c.Downloaded.Add(x.Value(1)); });
            Add(Storage + "UGCRead", (c, x) => c.Downloaded.Contains(x.Value(1)) ? null : "not a file the game had Steam download");
            Add(Storage + "UGCDownloadToLocation", (c, x) =>
            {
                var target = x.String(2);
                if (PathIn(target, c.Writable, writes: true) is { } why) return why;
                if (!c.UgcFiles.Contains(x.Value(1))) return "not a file of an item the game looked up";
                if (c.Staging == null) return "the broker has no folder to download into";
                // Steam writes into the broker's own folder; the file is moved once it is there.
                Directory.CreateDirectory(c.Staging);
                var staged = Path.Combine(c.Staging, $"{Environment.ProcessId}-{++c.staged}.download");
                var bytes = Encoding.UTF8.GetBytes(staged);
                var buffer = x.Buffer(2, bytes.Length + 1);
                bytes.CopyTo(new Span<byte>(buffer, bytes.Length));
                c.pendingStage = (staged, Path.GetFullPath(target!));
                return null;
            }, (SteamChecks c, SteamWire.Call x, ref SteamReturn r) =>
            {
                if (c.pendingStage is { } stage && r.Value != 0) c.Staged[r.Value] = stage;
                c.pendingStage = null;
            });

            // ----- Apps, user, stats -----
            foreach (var name in new[] { "InstallDLC", "UninstallDLC", "BIsSubscribedApp" })
                Add(Apps + name, (c, x) => c.AppAllowed(x.UInt(1)));
            Add("SteamAPI_ISteamUser_UserHasLicenseForApp", (c, x) => c.AppAllowed(x.UInt(2)));
            Add(Apps + "MarkContentCorrupt", (c, x) =>
            {
                if (c.markedCorrupt) return "at most once a session (Steam verifies the game's files at its next start)";
                c.markedCorrupt = true;
                return null;
            });
            Add("SteamAPI_ISteamUser_GetAuthSessionTicket", (c, x) =>
            {
                var why = c.Rate("ticket", 30, 60);
                c.Log(why == null ? "sandbox: Steam: the game asked for an authentication ticket" : "sandbox: Steam: an authentication ticket refused: " + why);
                return why;
            });
            Add("SteamAPI_ISteamUserStats_SetAchievement", (c, x) => c.Live.Achievements().Contains(x.String(1) ?? "") ? null : $"\"{x.String(1)}\" is not one of the game's achievements");

            // ----- Friends and the overlay -----
            Add(Friends + "ActivateGameOverlay", (c, x) => x.String(1) is "friends" or "community" or "players" or "settings" or "officialgamegroup" or "stats" or "achievements"
                ? null : $"overlay dialog \"{x.String(1)}\" is not one the sandbox allows");
            Add(Friends + "ActivateGameOverlayInviteDialog", (c, x) => c.LobbyIn(x.Value(1)));
            // Steam's browser gets the game's text, not .NET's reading of it: a browser drops tabs
            // and line breaks from a URL and reads `\` as `/`, where .NET keeps them in the path
            // (`/filedetails/.<tab>./` is under the Workshop's path to .NET, `/..` to the browser).
            Add(Friends + "ActivateGameOverlayToWebPage", (c, x) =>
                x.String(1) is { } page && !page.Any(ch => ch <= ' ' || ch == '\\' || ch == '\x7f')
                && Uri.TryCreate(page, UriKind.Absolute, out var url) && url.Scheme == "https" && Allowlist.Match(url, c.OpenEntries()) != null
                    ? null : $"{x.String(1)}: not a page the game may open");
            Add(Friends + "SetRichPresence", (c, x) =>
            {
                if (Utf8Length(x.String(1)) > MostPresenceKey || Utf8Length(x.String(2)) > MostPresenceValue) return "a rich presence key or value too long";
                // "connect" is what a friend's game starts with when they join from Steam: Steam
                // puts it after the game's executable. The game never sets it; only a lobby's
                // (`+connect_lobby` and the lobby's id) or clearing it passes.
                if (string.Equals(x.String(1)?.Trim(), "connect", StringComparison.OrdinalIgnoreCase) && !LobbyConnect(x.String(2)))
                    return $"rich presence \"connect\" \"{x.String(2)}\": friends' games start with it; only \"+connect_lobby\" and a lobby's id pass";
                return null;
            });

            // ----- Lobbies -----
            Add(Lobby + "CreateLobby", (c, x) =>
            {
                if (x.Int(2) is < 1 or > MostLobbyMembers) return $"{x.Int(2)} members (1 to {MostLobbyMembers})";
                c.Friendly(x, 1);
                return null;
            });
            Add(Lobby + "SetLobbyType", (c, x) =>
            {
                if (c.LobbyOwned(x.Value(1)) is { } why) return why;
                c.Friendly(x, 2);
                return null;
            });
            Add(Lobby + "SetLobbyData", (c, x) => c.LobbyIn(x.Value(1)) ?? c.KeyValue(x, 2, 3));
            Add(Lobby + "SetLobbyMemberData", (c, x) => c.LobbyIn(x.Value(1)) ?? c.KeyValue(x, 2, 3));
            Add(Lobby + "SetLobbyJoinable", (c, x) => c.LobbyOwned(x.Value(1)));
            Add(Lobby + "SetLobbyMemberLimit", (c, x) => c.LobbyOwned(x.Value(1)) ?? (x.Int(2) is < 1 or > MostLobbyMembers ? $"{x.Int(2)} members (1 to {MostLobbyMembers})" : null));
            Add(Lobby + "InviteUserToLobby", (c, x) => c.LobbyIn(x.Value(1)) ?? (c.Live.IsFriend(x.Value(2)) ? null : "the invitee is not a friend of the player's"));
            Add(Lobby + "JoinLobby", (c, x) => c.MayJoin(x.Value(1)));
            Note(Lobby + "LeaveLobby", (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => { lock (c.Lobbies) c.Lobbies.Remove(x.Value(1)); });

            // ----- Steam's peer-to-peer packets -----
            Add(P2P + "SendP2PPacket", (c, x) =>
            {
                if (!c.Peer(x.Value(1))) return "the peer is not a member of a lobby the game is in";
                int type = x.Int(4), channel = x.Int(5);
                uint size = x.UInt(3);
                if (channel is < 0 or > MostChannel) return $"channel {channel} (0 to {MostChannel})";
                if (type is 0 or 1 && size > MostUnreliable) return $"an unreliable packet of {size} bytes (at most {MostUnreliable})";
                return size > MostReliable ? $"a packet of {size} bytes (at most {MostReliable})" : null;
            });
            Add(P2P + "AcceptP2PSessionWithUser", (c, x) => c.Peer(x.Value(1)) ? null : "the peer is not a member of a lobby the game is in");
            Add(P2P + "AllowP2PPacketRelay", (c, x) => x.Bool(1) ? null : "turning the relay off would show the player's address to peers");

            // ----- Networking sockets -----
            Add(Sockets + "ConnectP2P", (c, x) =>
                !c.Peer(IdentitySteamId(x.Pointer(1))) ? "the peer is not a member of a lobby the game is in" : OptionsAllowed(x, 4, 3),
                (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => { if ((uint)r.Value != 0) lock (c.Connections) c.Connections.Add((uint)r.Value); });
            Add(Sockets + "CreateListenSocketP2P", (c, x) => OptionsAllowed(x, 3, 2),
                (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => { if ((uint)r.Value != 0) lock (c.ListenSockets) c.ListenSockets.Add((uint)r.Value); });
            Add(Sockets + "AcceptConnection", (c, x) =>
            {
                uint conn = x.UInt(1);
                if (!c.ListenSockets.Contains(c.Live.ConnectionListenSocket(conn))) return "not a connection to a socket the game opened";
                if (!c.Peer(c.Live.ConnectionPeer(conn))) return "the peer is not a member of a lobby the game is in";
                lock (c.Connections) c.Connections.Add(conn);
                return null;
            });
            Add(Sockets + "CloseConnection", (c, x) => c.ConnectionOrIncoming(x.UInt(1)) ?? (Utf8Length(x.String(3)) > 128 ? "a reason longer than 128 bytes" : null),
                (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => { c.Connections.Remove(x.UInt(1)); c.ConnectionGroup.Remove(x.UInt(1)); });
            Add(Sockets + "CloseListenSocket", (c, x) => c.ListenSockets.Contains(x.UInt(1)) ? null : "not one of the game's sockets",
                (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => { lock (c.ListenSockets) c.ListenSockets.Remove(x.UInt(1)); });
            Add(Sockets + "CreatePollGroup", (c, x) => null,
                (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => { if ((uint)r.Value != 0) lock (c.PollGroups) c.PollGroups.Add((uint)r.Value); });
            Add(Sockets + "DestroyPollGroup", (c, x) => c.PollGroups.Contains(x.UInt(1)) ? null : "not one of the game's poll groups",
                (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => { lock (c.PollGroups) c.PollGroups.Remove(x.UInt(1)); });
            Add(Sockets + "SetConnectionPollGroup", (c, x) => c.ConnectionOrIncoming(x.UInt(1))
                ?? (x.UInt(2) != 0 && !c.PollGroups.Contains(x.UInt(2)) ? "not one of the game's poll groups" : null),
                (SteamChecks c, SteamWire.Call x, ref SteamReturn r) =>
                {
                    if ((byte)r.Value == 0) return;
                    if (x.UInt(2) == 0) c.ConnectionGroup.Remove(x.UInt(1));
                    else c.ConnectionGroup[x.UInt(1)] = x.UInt(2);
                });
            // A host reads an incoming connection's state before it accepts it (ONI Together does).
            Add(Sockets + "GetConnectionInfo", (c, x) => c.ConnectionOrIncoming(x.UInt(1)));
            Add(Sockets + "GetConnectionRealTimeStatus", (c, x) => c.ConnectionOrIncoming(x.UInt(1)) ?? (x.Int(3) is < 0 or > 64 ? "more than 64 lanes" : null));
            Add(Sockets + "SendMessageToConnection", (c, x) => !c.Connections.Contains(x.UInt(1)) ? "not one of the game's connections"
                : x.UInt(3) > MostMessage ? $"a message of {x.UInt(3)} bytes (at most {MostMessage})" : null);

            // ----- Networking messages (sessions with a user, no connection handle) -----
            const string Messages = "SteamAPI_ISteamNetworkingMessages_";
            Add(Messages + "SendMessageToUser", (c, x) => !c.Peer(IdentitySteamId(x.Pointer(1))) ? "the peer is not a member of a lobby the game is in"
                : x.UInt(3) > MostMessage ? $"a message of {x.UInt(3)} bytes (at most {MostMessage})" : null);
            foreach (var name in new[] { "AcceptSessionWithUser", "GetSessionConnectionInfo" })
                Add(Messages + name, (c, x) => c.Peer(IdentitySteamId(x.Pointer(1))) ? null : "the peer is not a member of a lobby the game is in");

            // ----- Utilities -----
            Add("SteamAPI_ISteamUtils_GetImageRGBA", (c, x) =>
                c.Live.ImageSize(x.Int(1)) is { } size && (long)size.Width * size.Height * 4 == x.Int(3) ? null : "the buffer is not the image's size");
            Add("SteamAPI_ISteamUtils_GetEnteredGamepadTextInput", (c, x) => x.UInt(2) > SteamWire.MostString ? "a buffer larger than 64 KB" : null);
            Add("SteamAPI_ISteamUtils_ShowGamepadTextInput", (c, x) => Utf8Length(x.String(3)) > 1024 || x.UInt(4) > SteamWire.MostString ? "a description or text too long" : null);

            // Notes on forwarded exports: the action handles Steam Input's snapshot reads.
            Note("SteamAPI_ISteamInput_Init", (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => c.InputStarted |= (byte)r.Value != 0);
            Note("SteamAPI_ISteamInput_Shutdown", (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => c.InputStarted = false);
            Note("SteamAPI_ISteamInput_GetDigitalActionHandle", (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => { if (r.Value != 0) lock (c.ActionHandles) c.ActionHandles.Add(r.Value); });
            Note("SteamAPI_ISteamInput_GetAnalogActionHandle", (SteamChecks c, SteamWire.Call x, ref SteamReturn r) => { if (r.Value != 0) lock (c.AnalogHandles) c.AnalogHandles.Add(r.Value); });
        }

        (string, string)? pendingStage;

        /// A public lobby (type 2) made friends-only unless the policy allows public ones.
        void Friendly(SteamWire.Call x, int at)
        {
            if (x.Int(at) != 2 || PublicLobbies) return;
            *(int*)(x.A + at) = 1;
            Log("sandbox: Steam: a public lobby made friends-only (the policy's \"steamPublicLobbies\": true allows public lobbies and joining any)");
        }

        void InLobby(ulong lobby)
        {
            lock (Lobbies) Lobbies.Add(lobby);
            lock (Joinable) Joinable.Add(lobby);
        }

        string? KeyValue(SteamWire.Call x, int key, int value) =>
            Utf8Length(x.String(key)) > MostLobbyKey ? $"a key longer than {MostLobbyKey} bytes"
            : Utf8Length(x.String(value)) > MostLobbyValue ? $"a value longer than {MostLobbyValue} bytes" : null;

        // ----- Callbacks and call results, as the broker passes them on -----

        /// A callback or call result for the game: what it tells the checks (lobbies entered,
        /// connections to the game's sockets, files downloaded). False: not passed on.
        public bool Seen(int id, byte[] data, ulong call = 0)
        {
            fixed (byte* p = data)
            {
                switch (id)
                {
                    case 513: // LobbyCreated_t
                        if (*(int*)(p + OffsetOf("LobbyCreated_t", "m_eResult")) == 1) InLobby(*(ulong*)(p + OffsetOf("LobbyCreated_t", "m_ulSteamIDLobby")));
                        break;
                    case 504: // LobbyEnter_t
                        if (*(uint*)(p + OffsetOf("LobbyEnter_t", "m_EChatRoomEnterResponse")) == 1) InLobby(*(ulong*)(p + OffsetOf("LobbyEnter_t", "m_ulSteamIDLobby")));
                        break;
                    case 333: // GameLobbyJoinRequested_t: the player accepted an invite or joined a friend
                        lock (Joinable) Joinable.Add(*(ulong*)(p + OffsetOf("GameLobbyJoinRequested_t", "m_steamIDLobby")));
                        break;
                    case 337: // GameRichPresenceJoinRequested_t: the player joined a friend through rich presence
                    {
                        int at = OffsetOf("GameRichPresenceJoinRequested_t", "m_rgchConnect");
                        var connect = data.AsSpan(Math.Min(at, data.Length));
                        int end = connect.IndexOf((byte)0);
                        ulong lobby = ConnectLobby(Encoding.UTF8.GetString(end >= 0 ? connect[..end] : connect));
                        if (lobby != 0) lock (Joinable) Joinable.Add(lobby);
                        break;
                    }
                    case 512: // LobbyKicked_t
                        lock (Lobbies) Lobbies.Remove(*(ulong*)(p + OffsetOf("LobbyKicked_t", "m_ulSteamIDLobby")));
                        break;
                    case 1317: // RemoteStorageDownloadUGCResult_t
                    {
                        int result = *(int*)(p + OffsetOf("RemoteStorageDownloadUGCResult_t", "m_eResult"));
                        ulong file = *(ulong*)(p + OffsetOf("RemoteStorageDownloadUGCResult_t", "m_hFile"));
                        if (call != 0 && Staged.Remove(call, out var stage))
                        {
                            string? why = result != 1 ? null : PathIn(stage.Target, Writable, writes: true) ?? Deliver(stage.Staged, stage.Target);
                            if (why != null)
                            {
                                Log($"sandbox blocked: steam UGCDownloadToLocation: {stage.Target}: {why}");
                                *(int*)(p + OffsetOf("RemoteStorageDownloadUGCResult_t", "m_eResult")) = 15; // k_EResultAccessDenied
                            }
                            try { File.Delete(stage.Staged); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        }
                        else if (result == 1) lock (Downloaded) Downloaded.Add(file);
                        break;
                    }
                    case 1221: // SteamNetConnectionStatusChangedCallback_t: a connection to one of the game's sockets
                    {
                        uint conn = *(uint*)(p + OffsetOf("SteamNetConnectionStatusChangedCallback_t", "m_hConn"));
                        uint socket = *(uint*)(p + OffsetOf("SteamNetConnectionStatusChangedCallback_t", "m_info") + OffsetOf("SteamNetConnectionInfo_t", "m_hListenSocket"));
                        if (!Connections.Contains(conn) && !(socket != 0 && ListenSockets.Contains(socket))) return false;
                        break;
                    }
                }
            }
            return true;
        }
    }
}
