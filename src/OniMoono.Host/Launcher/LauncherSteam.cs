#nullable enable
using System;
using System.Collections.Generic;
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
    /// updated and its preview picture's address.
    internal sealed record WorkshopDetails(ulong Id, string Title, string Description, uint Updated, string? PreviewUrl);

    /// Steam for the launcher (docs/LAUNCHER.md, "Mods"): the game's own steam_api, started as the
    /// game (app 457140) in the launcher's process, outside the game and any sandbox, with its
    /// callbacks taken by manual dispatch as the sandbox's broker takes them (SteamBroker). It
    /// reads the subscribed items, their state and downloads, asks for their details, and
    /// downloads updates at high priority. All calls on the launcher's thread.
    internal sealed unsafe class LauncherSteam : IDisposable
    {
        nint ugc;
        int pipe;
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

        /// The account's subscribed items with their state and folder.
        public List<WorkshopItem> Subscribed()
        {
            var items = new List<WorkshopItem>();
            if (!Started) return items;
            uint count = ((delegate* unmanaged<nint, uint>)F("SteamAPI_ISteamUGC_GetNumSubscribedItems"))(ugc);
            if (count == 0) return items;
            var ids = new ulong[count];
            fixed (ulong* p = ids) count = ((delegate* unmanaged<nint, ulong*, uint, uint>)F("SteamAPI_ISteamUGC_GetSubscribedItems"))(ugc, p, count);
            for (int i = 0; i < count; i++) items.Add(Item(ids[i]));
            return items;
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

        /// Takes Steam's callbacks (they must be taken, manual dispatch, though none is used):
        /// called each frame of the launcher's.
        public void Pump(ulong waiting = 0, byte[]? result = null, int resultId = 0) => Drain(waiting, result, resultId);

        bool Drain(ulong waiting, byte[]? result, int resultId)
        {
            if (!Started) return false;
            bool got = false;
            ((delegate* unmanaged<int, void>)F("SteamAPI_ManualDispatch_RunFrame"))(pipe);
            var msg = stackalloc byte[32];
            while (((delegate* unmanaged<int, byte*, byte>)F("SteamAPI_ManualDispatch_GetNextCallback"))(pipe, msg) != 0)
            {
                int id = *(int*)(msg + 4);
                byte* param = (byte*)*(nint*)(msg + 8);
                if (id == 703 && waiting != 0 && result != null) // SteamAPICallCompleted_t
                {
                    ulong call = *(ulong*)param;
                    if (call == waiting)
                    {
                        byte failed = 0;
                        fixed (byte* r = result)
                            got = ((delegate* unmanaged<int, ulong, byte*, int, int, byte*, byte>)F("SteamAPI_ManualDispatch_GetAPICallResult"))(pipe, call, r, result.Length, resultId, &failed) != 0 && failed == 0;
                    }
                }
                ((delegate* unmanaged<int, void>)F("SteamAPI_ManualDispatch_FreeLastCallback"))(pipe);
            }
            return got;
        }

        /// The items' page details from Steam, waiting up to `timeout` (an empty list on none).
        public List<WorkshopDetails> Details(IReadOnlyList<ulong> ids, TimeSpan timeout)
        {
            var list = new List<WorkshopDetails>();
            if (!Started || ids.Count == 0) return list;
            for (int start = 0; start < ids.Count; start += 50)
            {
                var batch = new ulong[Math.Min(50, ids.Count - start)];
                for (int i = 0; i < batch.Length; i++) batch[i] = ids[start + i];
                ulong query;
                fixed (ulong* p = batch) query = ((delegate* unmanaged<nint, ulong*, uint, ulong>)F("SteamAPI_ISteamUGC_CreateQueryUGCDetailsRequest"))(ugc, p, (uint)batch.Length);
                if (query == ulong.MaxValue) continue;
                ((delegate* unmanaged<nint, ulong, byte, byte>)F("SteamAPI_ISteamUGC_SetReturnLongDescription"))(ugc, query, 1);
                ulong call = ((delegate* unmanaged<nint, ulong, ulong>)F("SteamAPI_ISteamUGC_SendQueryUGCRequest"))(ugc, query);
                // SteamUGCQueryCompleted_t (3401): handle, result, matching results, total, cached.
                var result = new byte[280];
                var until = DateTime.UtcNow + timeout;
                bool done = false;
                while (!done && DateTime.UtcNow < until)
                {
                    done = Drain(call, result, 3401);
                    if (!done) Thread.Sleep(20);
                }
                if (done)
                {
                    uint matching = BitConverter.ToUInt32(result, 12);
                    var details = new byte[10240];
                    for (uint i = 0; i < matching; i++)
                    {
                        byte ok;
                        fixed (byte* d = details) ok = ((delegate* unmanaged<nint, ulong, uint, byte*, byte>)F("SteamAPI_ISteamUGC_GetQueryUGCResult"))(ugc, query, i, d);
                        if (ok == 0) continue;
                        var url = new byte[1024];
                        byte hasUrl;
                        fixed (byte* u = url) hasUrl = ((delegate* unmanaged<nint, ulong, uint, byte*, uint, byte>)F("SteamAPI_ISteamUGC_GetQueryUGCPreviewURL"))(ugc, query, i, u, (uint)url.Length);
                        list.Add(Parse(details, hasUrl != 0 ? Text(url, 0, url.Length) : null));
                    }
                }
                ((delegate* unmanaged<nint, ulong, byte>)F("SteamAPI_ISteamUGC_ReleaseQueryUGCRequest"))(ugc, query);
            }
            return list;
        }

        /// SteamUGCDetails_t's fields the launcher reads, at their offsets for this packing.
        internal static WorkshopDetails Parse(byte[] d, string? previewUrl)
        {
            int Align(int at, int size) => (at + Math.Min(size, Pack) - 1) / Math.Min(size, Pack) * Math.Min(size, Pack);
            ulong id = BitConverter.ToUInt64(d, 0);
            const int title = 24, description = title + 129;
            int owner = Align(description + 8000, 8);
            int updated = owner + 8 + 4;
            return new WorkshopDetails(id, Text(d, title, 129), Text(d, description, 8000), BitConverter.ToUInt32(d, updated), string.IsNullOrEmpty(previewUrl) ? null : previewUrl);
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
