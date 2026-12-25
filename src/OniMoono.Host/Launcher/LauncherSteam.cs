#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OniMoono.Host.Launcher
{
    /// A Workshop item as Steam has it for this account (ISteamUGC).
    internal sealed record WorkshopItem(ulong Id, uint State, string? Folder, ulong SizeOnDisk, uint InstalledAt)
    {
        public const uint Subscribed = 1, Installed = 4, NeedsUpdate = 8, Downloading = 16, DownloadPending = 32;
        public bool Outdated => (State & NeedsUpdate) != 0;
        public bool Busy => (State & (Downloading | DownloadPending)) != 0;
    }

    /// A Workshop item's page details (ISteamUGC's query): title, description, when it was last
    /// updated and its preview picture's address. Result is Steam's EResult for the item: 1 (OK),
    /// else the item is gone from the Workshop or private (9 File Not Found, 15 Access Denied).
    /// File and FileSize: the upload's content handle (m_hFile, for
    /// ISteamRemoteStorage::UGCDownloadToLocation) and its size in bytes.
    internal sealed record WorkshopDetails(ulong Id, string Title, string Description, uint Updated, string? PreviewUrl, int Result = 1, ulong File = 0, long FileSize = 0, ulong Owner = 0)
    {
        public bool OnWorkshop => Result == 1;
    }

    /// A details query's answer: Steam's EResult (1 OK; 10 Busy, 25 Limit Exceeded: ask again
    /// later) and the items.
    internal sealed record DetailsAnswer(int Result, List<WorkshopDetails> Items);

    /// What the launcher's mod updates need of Steam (ModUpdates): LauncherSteam's, a sample's
    /// (ModsModel) or a test's.
    internal interface IWorkshop
    {
        /// Steam's connection to its servers (ISteamUser::BLoggedOn).
        bool LoggedOn { get; }
        WorkshopItem Item(ulong id);
        (ulong Done, ulong Total) Progress(ulong id);
        /// Asks Steam to download an item now (false: Steam didn't take the request).
        bool Download(ulong id);
        /// The DownloadItemResult_t callbacks since the last call: the item and its EResult.
        List<(ulong Id, int Result)> TakeDownloadResults();
        /// Sends a details query for up to 50 items, answered from Steam's cache when it is at most
        /// `maxAge` seconds old (0: the Workshop), with their full descriptions; the call (0: not sent).
        ulong QueryDetails(IReadOnlyList<ulong> ids, uint maxAge);
        /// A query's answer once it came (taken once), else null.
        DetailsAnswer? TakeDetails(ulong call);
        /// Starts downloading an upload's file (ISteamRemoteStorage::UGCDownloadToLocation, the
        /// legacy items' path) to `path` (false: Steam didn't take the request).
        bool DownloadFile(ulong file, string path);
        /// Bytes downloaded and expected of a DownloadFile.
        (ulong Done, ulong Total) FileProgress(ulong file);
        /// The finished DownloadFiles since the last call: the file handle and its EResult.
        List<(ulong File, int Result)> TakeFileResults();
    }

    /// Steam for the launcher (docs/LAUNCHER.md, "Mods"): the game's own steam_api, started as the
    /// game (app 457140) in the launcher's process, outside the game and any sandbox, with its
    /// callbacks taken by manual dispatch as the sandbox's broker takes them (SteamBroker). It
    /// reads the subscribed items, their state and downloads, asks for their details, and
    /// downloads updates at high priority. All calls on the launcher's thread.
    internal sealed unsafe class LauncherSteam : IDisposable, IWorkshop
    {
        nint ugc, user, storage, friends;
        readonly Dictionary<ulong, ulong> fileCalls = new();
        readonly List<(ulong File, int Result)> fileResults = new();
        int pipe;
        readonly List<(ulong Id, int Result)> downloadResults = new();
        public readonly bool Started;
        public readonly string? Problem;
        readonly nint lib;
        readonly Dictionary<string, nint> fns = new(StringComparer.Ordinal);
        /// The struct packing of Steam's callbacks and SteamUGCDetails_t: 8 on Windows, 4 elsewhere.
        static int Pack => OperatingSystem.IsWindows() ? 8 : 4;

        public LauncherSteam(string library, Action<string> log)
        {
            try
            {
                lib = NativeLibrary.Load(library);
                if (Environment.GetEnvironmentVariable("SteamAppId") == null) Environment.SetEnvironmentVariable("SteamAppId", "457140");
                if (Environment.GetEnvironmentVariable("SteamGameId") == null) Environment.SetEnvironmentVariable("SteamGameId", "457140");
                if (((delegate* unmanaged<byte>)F("SteamAPI_Init"))() == 0)
                {
                    Problem = "Steam isn't running";
                    log($"launcher: Steam did not start ({library}); mods show without their Workshop details");
                    return;
                }
                ((delegate* unmanaged<void>)F("SteamAPI_ManualDispatch_Init"))();
                pipe = ((delegate* unmanaged<int>)F("SteamAPI_GetHSteamPipe"))();
                foreach (var name in new[] { "SteamAPI_SteamUGC_v016", "SteamAPI_SteamUGC_v017", "SteamAPI_SteamUGC_v018", "SteamAPI_SteamUGC_v020", "SteamAPI_SteamUGC_v021" })
                    if (NativeLibrary.TryGetExport(lib, name, out var accessor)) { ugc = ((delegate* unmanaged<nint>)accessor)(); break; }
                foreach (var name in new[] { "SteamAPI_SteamUser_v023", "SteamAPI_SteamUser_v022", "SteamAPI_SteamUser_v021", "SteamAPI_SteamUser_v020", "SteamAPI_SteamUser_v019" })
                    if (NativeLibrary.TryGetExport(lib, name, out var accessor)) { user = ((delegate* unmanaged<nint>)accessor)(); break; }
                foreach (var name in new[] { "SteamAPI_SteamRemoteStorage_v016", "SteamAPI_SteamRemoteStorage_v014" })
                    if (NativeLibrary.TryGetExport(lib, name, out var accessor)) { storage = ((delegate* unmanaged<nint>)accessor)(); break; }
                foreach (var name in new[] { "SteamAPI_SteamFriends_v018", "SteamAPI_SteamFriends_v017" })
                    if (NativeLibrary.TryGetExport(lib, name, out var accessor)) { friends = ((delegate* unmanaged<nint>)accessor)(); break; }
                Started = ugc != 0;
                if (!Started) Problem = "this Steam API has no Workshop interface the launcher knows";
                log(Started ? $"launcher: Steam started from {library}" : $"launcher: Steam started, but {Problem}");
            }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                Problem = e.Message;
                log($"launcher: Steam could not be loaded ({e.Message})");
            }
        }

        nint F(string name)
        {
            if (!fns.TryGetValue(name, out var f)) fns[name] = f = NativeLibrary.GetExport(lib, name);
            return f;
        }

        /// The account's subscribed items (GetSubscribedItems: Steam's local list, no request).
        public HashSet<ulong> SubscribedIds()
        {
            var set = new HashSet<ulong>();
            if (!Started) return set;
            uint count = ((delegate* unmanaged<nint, uint>)F("SteamAPI_ISteamUGC_GetNumSubscribedItems"))(ugc);
            if (count == 0) return set;
            var ids = new ulong[count];
            fixed (ulong* p = ids) count = ((delegate* unmanaged<nint, ulong*, uint, uint>)F("SteamAPI_ISteamUGC_GetSubscribedItems"))(ugc, p, Math.Min(count, (uint)ids.Length));
            for (int i = 0; i < count; i++) set.Add(ids[i]);
            return set;
        }

        public WorkshopItem Item(ulong id)
        {
            uint state = ((delegate* unmanaged<nint, ulong, uint>)F("SteamAPI_ISteamUGC_GetItemState"))(ugc, id);
            ulong size = 0;
            uint stamp = 0;
            var folder = new byte[1024];
            byte ok;
            fixed (byte* f = folder) ok = ((delegate* unmanaged<nint, ulong, ulong*, byte*, uint, uint*, byte>)F("SteamAPI_ISteamUGC_GetItemInstallInfo"))(ugc, id, &size, f, (uint)folder.Length, &stamp);
            string? path = ok != 0 ? Encoding.UTF8.GetString(folder, 0, Math.Max(0, Array.IndexOf(folder, (byte)0))) : null;
            return new WorkshopItem(id, state, path, size, stamp);
        }

        /// Bytes downloaded and in all of an item's download (0, 0 when none runs).
        public (ulong Done, ulong Total) Progress(ulong id)
        {
            ulong done = 0, total = 0;
            if (Started) ((delegate* unmanaged<nint, ulong, ulong*, ulong*, byte>)F("SteamAPI_ISteamUGC_GetItemDownloadInfo"))(ugc, id, &done, &total);
            return (done, total);
        }

        /// Asks Steam to download an item now, before others.
        public bool Download(ulong id) => Started && ((delegate* unmanaged<nint, ulong, byte, byte>)F("SteamAPI_ISteamUGC_DownloadItem"))(ugc, id, 1) != 0;

        /// Steam's connection to its servers; true when this Steam API has no ISteamUser the
        /// launcher knows (a download then fails on its own).
        public bool LoggedOn => Started && (user == 0 || ((delegate* unmanaged<nint, byte>)F("SteamAPI_ISteamUser_BLoggedOn"))(user) != 0);

        public bool DownloadFile(ulong file, string path)
        {
            if (!Started || storage == 0 || file == 0) return false;
            var bytes = Encoding.UTF8.GetBytes(path + "\0");
            ulong call;
            fixed (byte* p = bytes) call = ((delegate* unmanaged<nint, ulong, byte*, uint, ulong>)F("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation"))(storage, file, p, 0);
            if (call == 0) return false;
            fileCalls[call] = file;
            return true;
        }

        public (ulong Done, ulong Total) FileProgress(ulong file)
        {
            int done = 0, total = 0;
            if (Started && storage != 0) ((delegate* unmanaged<nint, ulong, int*, int*, byte>)F("SteamAPI_ISteamRemoteStorage_GetUGCDownloadProgress"))(storage, file, &done, &total);
            return ((ulong)Math.Max(0, done), (ulong)Math.Max(0, total));
        }

        readonly Dictionary<ulong, uint> subscribedPage = new();
        readonly Dictionary<ulong, (int Result, int Returned, int Total, List<(ulong Id, uint Subscribed)> Items)> subscribedAnswers = new();

        /// One page (50) of the account's subscribed items with when each was subscribed
        /// (ISteamRemoteStorage::EnumerateUserSubscribedFiles: deprecated, still answered for
        /// legacy items); the call (0: not sent).
        public ulong EnumerateSubscribed(uint start)
        {
            if (!Started || storage == 0) return 0;
            ulong call = ((delegate* unmanaged<nint, uint, ulong>)F("SteamAPI_ISteamRemoteStorage_EnumerateUserSubscribedFiles"))(storage, start);
            if (call != 0) subscribedPage[call] = start;
            return call;
        }

        /// A page's answer once it came (taken once): EResult, returned, total, the items.
        public (int Result, int Returned, int Total, List<(ulong Id, uint Subscribed)> Items)? TakeSubscribed(ulong call)
        {
            Drain();
            return subscribedAnswers.Remove(call, out var a) ? a : null;
        }

        /// RemoteStorageEnumerateUserSubscribedFilesResult_t (1314): EResult, returned, total,
        /// 50 item ids (8-aligned on Windows), 50 subscription times.
        void AnswerSubscribed(ulong call)
        {
            int ids = Pack == 8 ? 16 : 12, times = ids + 50 * 8, size = times + 50 * 4;
            var buf = stackalloc byte[size];
            byte failed = 0;
            bool got = ((delegate* unmanaged<int, ulong, byte*, int, int, byte*, byte>)F("SteamAPI_ManualDispatch_GetAPICallResult"))(pipe, call, buf, size, 1314, &failed) != 0 && failed == 0;
            var items = new List<(ulong, uint)>();
            int result = got ? *(int*)buf : 2, returned = got ? *(int*)(buf + 4) : 0, total = got ? *(int*)(buf + 8) : 0;
            for (int i = 0; i < Math.Min(50, returned); i++) items.Add((*(ulong*)(buf + ids + i * 8), *(uint*)(buf + times + i * 4)));
            subscribedAnswers[call] = (result, returned, total, items);
        }

        public List<(ulong File, int Result)> TakeFileResults()
        {
            var list = new List<(ulong, int)>(fileResults);
            fileResults.Clear();
            return list;
        }

        /// RemoteStorageDownloadUGCResult_t's size (1317): EResult, the handle, the app, the size,
        /// the file name (260) and the owner.
        static int FileResultSize => Pack == 8 ? 296 : 288;

        public List<(ulong Id, int Result)> TakeDownloadResults()
        {
            var list = new List<(ulong, int)>(downloadResults);
            downloadResults.Clear();
            return list;
        }

        /// DownloadItemResult_t (3406): the app, the item, the EResult, at this packing's offsets
        /// (the item's 8 bytes at 8 on Windows, 4 elsewhere). Null for another app's.
        internal static (ulong Id, int Result)? DownloadResult(ReadOnlySpan<byte> p)
        {
            if (BitConverter.ToUInt32(p) != 457140) return null;
            int at = Pack == 8 ? 8 : 4;
            return (BitConverter.ToUInt64(p[at..]), BitConverter.ToInt32(p[(at + 8)..]));
        }
        /// A subscription change Steam posted: RemoteStoragePublishedFileSubscribed_t (1321) and
        /// …Unsubscribed_t (1322), the item then the app (the app's 4 bytes at 8 on either
        /// packing), and ItemInstalled_t (3405), the app then the item (as DownloadItemResult_t).
        /// Null for another app's.
        internal static ulong? SubscriptionChange(int callback, ReadOnlySpan<byte> p)
        {
            int item = callback == 3405 ? (Pack == 8 ? 8 : 4) : 0, app = callback == 3405 ? 0 : 8;
            if (p.Length < Math.Max(item + 8, app + 4) || BitConverter.ToUInt32(p[app..]) != 457140) return null;
            return BitConverter.ToUInt64(p[item..]);
        }

        readonly List<(int Callback, ulong Id)> subscriptionChanges = new();

        /// The subscription changes (1321, 1322, 3405 and the item) since the last call.
        public List<(int Callback, ulong Id)> TakeSubscriptionChanges()
        {
            var list = new List<(int, ulong)>(subscriptionChanges);
            subscriptionChanges.Clear();
            return list;
        }

        /// Takes Steam's callbacks (they must be taken, manual dispatch): called each frame of the
        /// launcher's.
        public void Pump() => Drain();

        /// Steam's overlay is open over the launcher's window (GameOverlayActivated_t, 331): it
        /// draws in the window's presents, so the window presents at the display's rate meanwhile.
        public bool OverlayActive { get; private set; }

        void Drain()
        {
            if (!Started) return;
            ((delegate* unmanaged<int, void>)F("SteamAPI_ManualDispatch_RunFrame"))(pipe);
            var msg = stackalloc byte[32];
            var fileBuf = stackalloc byte[296];
            while (((delegate* unmanaged<int, byte*, byte>)F("SteamAPI_ManualDispatch_GetNextCallback"))(pipe, msg) != 0)
            {
                int id = *(int*)(msg + 4);
                byte* param = (byte*)*(nint*)(msg + 8);
                int size = *(int*)(msg + 16);
                if (id == 331 && size >= 1) OverlayActive = param[0] != 0;
                if (id is 1321 or 1322 or 3405 && SubscriptionChange(id, new ReadOnlySpan<byte>(param, size)) is { } changed)
                    subscriptionChanges.Add((id, changed));
                if (id == 3406 && size >= (Pack == 8 ? 24 : 16) && DownloadResult(new ReadOnlySpan<byte>(param, size)) is { } download)
                    downloadResults.Add(download);
                if (id == 703 && fileCalls.Remove(*(ulong*)param, out var file))
                {
                    byte failed = 0;
                    bool fileGot = ((delegate* unmanaged<int, ulong, byte*, int, int, byte*, byte>)F("SteamAPI_ManualDispatch_GetAPICallResult"))(pipe, *(ulong*)param, fileBuf, FileResultSize, 1317, &failed) != 0;
                    fileResults.Add((file, fileGot && failed == 0 ? *(int*)fileBuf : 2));
                }
                else if (id == 703 && detailQueries.Remove(*(ulong*)param, out var query)) Answer(*(ulong*)param, query);
                else if (id == 703 && subscribedPage.Remove(*(ulong*)param)) AnswerSubscribed(*(ulong*)param);
                // PersonaStateChange_t: a user's name (asked for by RequestName) came.
                else if (id == 304 && size >= 8) namesCame.Add(*(ulong*)param);
                ((delegate* unmanaged<int, void>)F("SteamAPI_ManualDispatch_FreeLastCallback"))(pipe);
            }
        }

        // ----- Users' persona names (ISteamFriends), for the mods' authors -----

        readonly List<ulong> namesCame = new();

        /// Asks Steam for a user's persona name. True: it comes later (NamesCame); false: Steam
        /// has it now (Name), or can't ask.
        public bool RequestName(ulong steamId) =>
            Started && friends != 0 && ((delegate* unmanaged<nint, ulong, byte, byte>)F("SteamAPI_ISteamFriends_RequestUserInformation"))(friends, steamId, 1) != 0;

        /// A user's persona name as Steam has it (null: not known yet).
        public string? Name(ulong steamId)
        {
            if (!Started || friends == 0) return null;
            var p = ((delegate* unmanaged<nint, ulong, byte*>)F("SteamAPI_ISteamFriends_GetFriendPersonaName"))(friends, steamId);
            var name = p == null ? null : Marshal.PtrToStringUTF8((nint)p);
            return string.IsNullOrEmpty(name) || name == "[unknown]" ? null : name;
        }

        /// The users whose names came since the last call.
        public List<ulong> NamesCame()
        {
            Drain();
            var came = namesCame.ToList();
            namesCame.Clear();
            return came;
        }

        readonly Dictionary<ulong, ulong> detailQueries = new();
        readonly Dictionary<ulong, DetailsAnswer> detailAnswers = new();

        public ulong QueryDetails(IReadOnlyList<ulong> ids, uint maxAge)
        {
            if (!Started || ids.Count == 0) return 0;
            var batch = ids.ToArray();
            ulong query;
            fixed (ulong* p = batch) query = ((delegate* unmanaged<nint, ulong*, uint, ulong>)F("SteamAPI_ISteamUGC_CreateQueryUGCDetailsRequest"))(ugc, p, (uint)batch.Length);
            if (query == ulong.MaxValue) return 0;
            // (The short ones are cut at 255 characters, often inside their formatting.)
            ((delegate* unmanaged<nint, ulong, byte, byte>)F("SteamAPI_ISteamUGC_SetReturnLongDescription"))(ugc, query, 1);
            ((delegate* unmanaged<nint, ulong, uint, byte>)F("SteamAPI_ISteamUGC_SetAllowCachedResponse"))(ugc, query, maxAge);
            ulong call = ((delegate* unmanaged<nint, ulong, ulong>)F("SteamAPI_ISteamUGC_SendQueryUGCRequest"))(ugc, query);
            if (call == 0)
            {
                ((delegate* unmanaged<nint, ulong, byte>)F("SteamAPI_ISteamUGC_ReleaseQueryUGCRequest"))(ugc, query);
                return 0;
            }
            detailQueries[call] = query;
            return call;
        }

        public DetailsAnswer? TakeDetails(ulong call)
        {
            Drain();
            return detailAnswers.Remove(call, out var answer) ? answer : null;
        }

        /// A finished query's results (SteamUGCQueryCompleted_t, 3401: handle, EResult, results
        /// returned, total, cached), the query released.
        void Answer(ulong call, ulong query)
        {
            var result = new byte[280];
            byte failed = 0;
            bool got;
            fixed (byte* r = result)
                got = ((delegate* unmanaged<int, ulong, byte*, int, int, byte*, byte>)F("SteamAPI_ManualDispatch_GetAPICallResult"))(pipe, call, r, result.Length, 3401, &failed) != 0 && failed == 0;
            var list = new List<WorkshopDetails>();
            int code = got ? BitConverter.ToInt32(result, 8) : 2;
            if (got && code == 1)
            {
                uint returned = BitConverter.ToUInt32(result, 12);
                var details = new byte[10240];
                var url = new byte[1024];
                for (uint i = 0; i < returned; i++)
                {
                    byte ok;
                    fixed (byte* d = details) ok = ((delegate* unmanaged<nint, ulong, uint, byte*, byte>)F("SteamAPI_ISteamUGC_GetQueryUGCResult"))(ugc, query, i, d);
                    if (ok == 0) continue;
                    byte hasUrl;
                    Array.Clear(url);
                    fixed (byte* u = url) hasUrl = ((delegate* unmanaged<nint, ulong, uint, byte*, uint, byte>)F("SteamAPI_ISteamUGC_GetQueryUGCPreviewURL"))(ugc, query, i, u, (uint)url.Length);
                    list.Add(Parse(details, hasUrl != 0 ? Text(url, 0, url.Length) : null));
                }
            }
            ((delegate* unmanaged<nint, ulong, byte>)F("SteamAPI_ISteamUGC_ReleaseQueryUGCRequest"))(ugc, query);
            detailAnswers[call] = new DetailsAnswer(code, list);
        }

        /// SteamUGCDetails_t's fields the launcher reads, at their offsets for this packing.
        internal static WorkshopDetails Parse(byte[] d, string? previewUrl)
        {
            int Align(int at, int size) => (at + Math.Min(size, Pack) - 1) / Math.Min(size, Pack) * Math.Min(size, Pack);
            ulong id = BitConverter.ToUInt64(d, 0);
            const int title = 24, description = title + 129;
            int owner = Align(description + 8000, 8);
            int updated = owner + 8 + 4;
            // Then rtimeAddedToUserList, the visibility, three bools and the tags (1025), the file
            // handle, the preview's, the file name (260) and the file size.
            int file = Align(owner + 8 + 4 * 4 + 3 + 1025, 8);
            int fileSize = file + 8 + 8 + 260;
            return new WorkshopDetails(id, Text(d, title, 129), Text(d, description, 8000), BitConverter.ToUInt32(d, updated), string.IsNullOrEmpty(previewUrl) ? null : previewUrl,
                BitConverter.ToInt32(d, 8), BitConverter.ToUInt64(d, file), BitConverter.ToInt32(d, fileSize), BitConverter.ToUInt64(d, owner));
        }

        static string Text(byte[] b, int at, int most)
        {
            int end = Array.IndexOf(b, (byte)0, at, most);
            return Encoding.UTF8.GetString(b, at, (end < 0 ? at + most : end) - at);
        }

        /// Lets Steam go (before the game starts outside a sandbox, which starts its own).
        public void Dispose()
        {
            if (Started) ((delegate* unmanaged<void>)F("SteamAPI_Shutdown"))();
        }
    }
}
