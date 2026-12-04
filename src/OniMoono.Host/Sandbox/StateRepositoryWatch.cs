#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace OniMoono.Host.Sandbox
{
    /// A backstop for what `lpacAppExperience` lets the sandboxed game write in Windows' State
    /// Repository (docs/SANDBOX.md, "The State Repository"): an app execution alias of the user's
    /// (`AppExecutionAliasUser`, a command name that starts an installed app) or a secondary tile
    /// (`SecondaryTile`, a pinned Start tile that starts an app with its arguments). The launcher
    /// records both tables before the game starts and again after it ended; a row added
    /// meanwhile is deleted where the State Repository lets the user (aliases; not tiles), one
    /// changed or removed is logged (it can't be put back). Through the
    /// State Repository's internal Windows Runtime classes, as the game reaches them: each
    /// interface is checked by its ID first, and on a Windows build whose interfaces differ
    /// nothing is called and the log says so.
    internal static unsafe class StateRepositoryWatch
    {
        public sealed record Alias(long Id, long User, long App, string Name, int Status);
        public sealed record Tile(long Id, string TileId, string Arguments);

        /// The two tables as read, or why they couldn't be.
        public sealed record Snapshot(IReadOnlyDictionary<long, Alias> Aliases, IReadOnlyDictionary<long, Tile> Tiles, string? Why)
        {
            public static Snapshot Failed(string why) => new(new Dictionary<long, Alias>(), new Dictionary<long, Tile>(), why);
        }

        const string Prefix = "Windows.Internal.StateRepository.";
        // The interfaces as Windows 11 25H2 (build 26200) has them; the vtable slots below are theirs.
        static readonly Guid AliasStatics = new("0f1a9b14-fcc1-4f65-85eb-59aac6afaa4a"), AliasRow = new("25e7da82-5a07-42b3-8e5e-9d3b990f2164");
        static readonly Guid TileStatics = new("f67846f1-20b6-430e-84e3-41c8082ee174"), TileRow = new("041096b8-a38a-4fd3-989a-1105de36097e");
        static readonly Guid IInspectable = new("af86e2e0-b12d-4c6a-9c5a-d7aa65101e90");

        /// Both tables now (on a thread of its own, at most 10 s).
        [SupportedOSPlatform("windows")]
        public static Snapshot Take() => OnThread(() =>
        {
            var aliases = new Dictionary<long, Alias>();
            var tiles = new Dictionary<long, Tile>();
            using var a = Statics("AppExecutionAliasUser", AliasStatics);
            using var t = Statics("SecondaryTile", TileStatics);
            if (a.Pointer == 0 || t.Pointer == 0) return Snapshot.Failed("the State Repository's interfaces differ on this Windows build, so it is not checked");
            foreach (var row in Rows(a.Pointer, 19 /* Find */, AliasRow))
                using (row)
                    aliases[I64(row.Pointer, 6)] = new Alias(I64(row.Pointer, 6), I64(row.Pointer, 10), I64(row.Pointer, 14), Str(row.Pointer, 18), I32(row.Pointer, 22));
            foreach (var row in Rows(t.Pointer, 12 /* Find */, TileRow))
                using (row)
                    tiles[I64(row.Pointer, 6)] = new Tile(I64(row.Pointer, 6), Str(row.Pointer, 22), Str(row.Pointer, 26));
            return new Snapshot(aliases, tiles, null);
        }) ?? Snapshot.Failed("the State Repository didn't answer");

        /// After the game: the rows added since `before` deleted, the ones changed or removed
        /// logged. Lines for the log.
        [SupportedOSPlatform("windows")]
        public static List<string> Check(Snapshot before)
        {
            var lines = new List<string>();
            if (before.Why != null) { lines.Add("sandbox: State Repository: " + before.Why); return lines; }
            var after = Take();
            if (after.Why != null) { lines.Add("sandbox: State Repository: " + after.Why); return lines; }
            var (added, changed, removed) = Compare(before, after);
            if (added.Aliases.Count + added.Tiles.Count + changed.Count + removed.Count == 0)
            {
                lines.Add($"sandbox: State Repository: {after.Aliases.Count} app execution aliases and {after.Tiles.Count} secondary tiles, none added or changed while the game ran");
                return lines;
            }
            foreach (var line in changed.Concat(removed)) lines.Add("sandbox: State Repository: while the game ran, " + line + " (not put back: check it)");
            lines.AddRange(OnThread(() => Delete(added)) ?? ["sandbox: State Repository: the rows added while the game ran could not be deleted: it didn't answer"]);
            return lines;
        }

        /// What changed from `before` to `after`: the rows added, and lines for the changed and
        /// removed ones. Plain .NET (the tests check it).
        public static ((List<Alias> Aliases, List<Tile> Tiles) Added, List<string> Changed, List<string> Removed) Compare(Snapshot before, Snapshot after)
        {
            var addedAliases = new List<Alias>();
            var addedTiles = new List<Tile>();
            var changed = new List<string>();
            var removed = new List<string>();
            // An alias is known by its name and user: an app's update registers it again (a new
            // row), which is no change.
            var known = before.Aliases.Values.ToLookup(a => (a.Name.ToLowerInvariant(), a.User));
            foreach (var a in after.Aliases.Values.OrderBy(a => a.Id))
            {
                var was = known[(a.Name.ToLowerInvariant(), a.User)].ToList();
                if (was.Count == 0) addedAliases.Add(a);
                else if (!was.Any(w => w.App == a.App && w.Status == a.Status)) changed.Add($"app execution alias {Text(a.Name)} changed (app {was[0].App} → {a.App}, status {was[0].Status} → {a.Status})");
            }
            var nowNames = after.Aliases.Values.Select(a => (a.Name.ToLowerInvariant(), a.User)).ToHashSet();
            foreach (var a in before.Aliases.Values.Where(a => !nowNames.Contains((a.Name.ToLowerInvariant(), a.User))).OrderBy(a => a.Id))
                removed.Add($"app execution alias {Text(a.Name)} removed");
            foreach (var t in after.Tiles.Values.OrderBy(t => t.Id))
            {
                if (!before.Tiles.TryGetValue(t.Id, out var was)) addedTiles.Add(t);
                else if (was.TileId != t.TileId || was.Arguments != t.Arguments)
                    changed.Add($"secondary tile {Text(t.TileId)} changed (arguments \"{Text(was.Arguments)}\" → \"{Text(t.Arguments)}\")");
            }
            foreach (var t in before.Tiles.Values.Where(t => !after.Tiles.ContainsKey(t.Id)).OrderBy(t => t.Id))
                removed.Add($"secondary tile {Text(t.TileId)} removed");
            return ((addedAliases, addedTiles), changed, removed);
        }

        static string Text(string s) => ModsManifest.Clean(s, 160);

        [SupportedOSPlatform("windows")]
        static List<string> Delete((List<Alias> Aliases, List<Tile> Tiles) added)
        {
            var lines = new List<string>();
            if (added.Aliases.Count > 0)
            {
                using var statics = Statics("AppExecutionAliasUser", AliasStatics);
                var ids = added.Aliases.Select(a => a.Id).ToHashSet();
                foreach (var row in Rows(statics.Pointer, 19, AliasRow))
                    using (row)
                    {
                        if (!ids.Contains(I64(row.Pointer, 6))) continue;
                        var a = added.Aliases.First(x => x.Id == I64(row.Pointer, 6));
                        int hr = Call(statics.Pointer, 8 /* Delete */, row.Pointer);
                        lines.Add($"sandbox: State Repository: app execution alias {Text(a.Name)} (app {a.App}) added while the game ran: {(hr == 0 ? "deleted" : $"could not be deleted (0x{hr:x8})")}");
                    }
            }
            if (added.Tiles.Count > 0)
            {
                using var statics = Statics("SecondaryTile", TileStatics);
                var ids = added.Tiles.Select(t => t.Id).ToHashSet();
                foreach (var row in Rows(statics.Pointer, 12, TileRow))
                    using (row)
                    {
                        if (!ids.Contains(I64(row.Pointer, 6))) continue;
                        var t = added.Tiles.First(x => x.Id == I64(row.Pointer, 6));
                        int hr = Call(statics.Pointer, 8 /* Delete */, row.Pointer);
                        lines.Add($"sandbox: State Repository: secondary tile {Text(t.TileId)} (arguments \"{Text(t.Arguments)}\") added while the game ran: "
                                  + (hr == 0 ? "deleted" : $"could not be deleted (0x{hr:x8}; the State Repository keeps it from the user too): check Start's tiles"));
                    }
            }
            return lines;
        }

        // ----- The Windows Runtime by hand -----

        /// A reference released on Dispose.
        readonly struct Ref(nint pointer) : IDisposable
        {
            public readonly nint Pointer = pointer;
            public void Dispose() { if (Pointer != 0) Release(Pointer); }
        }

        static void** VT(nint o) => *(void***)o;
        static void Release(nint o) => ((delegate* unmanaged[Stdcall]<nint, uint>)VT(o)[2])(o);

        static nint Query(nint o, Guid iid)
        {
            nint q = 0;
            return ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)VT(o)[0])(o, &iid, &q) == 0 ? q : 0;
        }

        /// The class's statics as interface `iid`, or none when the class or the interface isn't there.
        static Ref Statics(string cls, Guid iid)
        {
            var name = Prefix + cls;
            if (WindowsCreateString(name, name.Length, out var h) != 0) return default;
            try
            {
                var inspectable = IInspectable;
                if (RoGetActivationFactory(h, ref inspectable, out var factory) != 0 || factory == 0) return default;
                var q = Query(factory, iid);
                Release(factory);
                return new Ref(q);
            }
            finally { WindowsDeleteString(h); }
        }

        /// The rows a statics' Find (slot) gives, each as interface `row`.
        static List<Ref> Rows(nint statics, int slot, Guid row)
        {
            var rows = new List<Ref>();
            nint vector = 0;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)VT(statics)[slot])(statics, &vector) != 0 || vector == 0) return rows;
            try
            {
                uint n = 0;
                ((delegate* unmanaged[Stdcall]<nint, uint*, int>)VT(vector)[7])(vector, &n); // IVectorView.Size
                for (uint i = 0; i < n && i < 100_000; i++)
                {
                    nint item = 0;
                    if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)VT(vector)[6])(vector, i, &item) != 0 || item == 0) continue; // GetAt
                    var q = Query(item, row);
                    Release(item);
                    if (q != 0) rows.Add(new Ref(q));
                }
            }
            finally { Release(vector); }
            return rows;
        }

        static long I64(nint o, int slot) { long v = 0; ((delegate* unmanaged[Stdcall]<nint, long*, int>)VT(o)[slot])(o, &v); return v; }
        static int I32(nint o, int slot) { int v = 0; ((delegate* unmanaged[Stdcall]<nint, int*, int>)VT(o)[slot])(o, &v); return v; }

        static string Str(nint o, int slot)
        {
            nint h = 0;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)VT(o)[slot])(o, &h) != 0 || h == 0) return "";
            try
            {
                var buffer = WindowsGetStringRawBuffer(h, out uint length);
                return buffer == 0 ? "" : new string((char*)buffer, 0, (int)Math.Min(length, 32_768));
            }
            finally { WindowsDeleteString(h); }
        }

        static int Call(nint o, int slot, nint argument) => ((delegate* unmanaged[Stdcall]<nint, nint, int>)VT(o)[slot])(o, argument);

        /// `work` on a multithreaded-apartment thread of its own; null when it took more than 10 s
        /// or failed.
        [SupportedOSPlatform("windows")]
        static T? OnThread<T>(Func<T> work) where T : class
        {
            T? result = null;
            var thread = new Thread(() =>
            {
                bool initialized = RoInitialize(1 /* RO_INIT_MULTITHREADED */) >= 0;
                try { result = work(); }
                catch (Exception e) when (e is not OutOfMemoryException) { result = null; }
                finally { if (initialized) RoUninitialize(); }
            })
            { IsBackground = true, Name = "Sandbox State Repository" };
            thread.Start();
            return thread.Join(10_000) ? result : null;
        }

        [DllImport("combase.dll")] static extern int RoInitialize(int type);
        [DllImport("combase.dll")] static extern void RoUninitialize();
        [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int length, out nint h);
        [DllImport("combase.dll")] static extern int WindowsDeleteString(nint h);
        [DllImport("combase.dll")] static extern nint WindowsGetStringRawBuffer(nint h, out uint length);
        [DllImport("combase.dll")] static extern int RoGetActivationFactory(nint cls, ref Guid iid, out nint factory);
    }
}
