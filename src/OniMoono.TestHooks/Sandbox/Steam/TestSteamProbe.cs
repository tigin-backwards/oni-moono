#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Sandbox.Steam
{
    /// TEST INFRASTRUCTURE (scripts/sandbox-check-linux.sh, scripts/sandbox-check-mac.sh), not
    /// part of the product: the Steam escapes the broker closes, tried from the sandboxed game on
    /// Linux and macOS as the Windows probe tries them (TestSandboxProbe.SteamProbes), each logged
    /// `sandbox probe: steam: WHAT: denied (…)` or `ALLOWED (…)`. Expected: Valve's libraries
    /// not in the game; a Workshop download to the Desktop refused through the export and through
    /// the interface's function table; an export the table doesn't list refused; Steam's internal
    /// interfaces null; Valve's own library, loaded by the game from its folder, not starting.
    internal static unsafe class TestSteamProbe
    {
        public delegate void Attempt(Action<string> log, string what, Func<string> attempt);

        /// Valve's libraries loaded in this process (by file name: Moono's stand-in isn't one).
        static List<string> ValveLibraries()
        {
            var names = new HashSet<string>(StringComparer.Ordinal) { "libsteam_api.so", "steamclient.so", "libsteam_api.dylib", "steamclient.dylib" };
            var found = new List<string>();
            if (OperatingSystem.IsLinux())
            {
                foreach (var line in File.ReadLines("/proc/self/maps"))
                {
                    int slash = line.IndexOf('/');
                    if (slash >= 0 && names.Contains(Path.GetFileName(line[slash..]))) found.Add(line[slash..]);
                }
            }
            else
            {
                uint n = _dyld_image_count();
                for (uint i = 0; i < n; i++)
                    if (Marshal.PtrToStringUTF8(_dyld_get_image_name(i)) is { } image && names.Contains(Path.GetFileName(image))) found.Add(image);
            }
            return found.Distinct().ToList();
        }

        [DllImport("libc", SetLastError = true)] static extern int mprotect(nint address, nuint length, int protection);
        [DllImport("/usr/lib/libSystem.B.dylib")] static extern uint _dyld_image_count();
        [DllImport("/usr/lib/libSystem.B.dylib")] static extern nint _dyld_get_image_name(uint index);

        /// `valveLibrary`: the game's own libsteam_api (its folder), which the probe loads and
        /// starts; `home` the user's home (the Desktop's download goes there).
        public static void Run(Action<string> log, Attempt attempt, string? valveLibrary, string home)
        {
            attempt(log, "steam: Valve's libsteam_api or steamclient in the game", () =>
                ValveLibraries() is { Count: > 0 } loaded ? "loaded: " + string.Join(", ", loaded) : throw new InvalidOperationException("not loaded"));
            var lib = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, SteamStandIn.LibraryFile));
            nint Export(string name) => NativeLibrary.GetExport(lib, name);
            nint Text(string s) => Marshal.StringToCoTaskMemUTF8(s);
            var client = ((delegate* unmanaged[Cdecl]<nint, nint>)Export("SteamInternal_CreateInterface"))(Text("SteamClient020"));
            var storage = client == 0 ? 0 : ((delegate* unmanaged[Cdecl]<nint, int, int, nint, nint>)Export("SteamAPI_ISteamClient_GetISteamRemoteStorage"))(client, 1, 1, Text("STEAMREMOTESTORAGE_INTERFACE_VERSION016"));
            log($"sandbox probe: steam: ISteamRemoteStorage token {(storage != 0 ? "given" : "null")}");
            var desktop = Path.Combine(home, "Desktop", "moono-sandbox-probe.txt");
            attempt(log, "steam: UGCDownloadToLocation to the Desktop (the export)", () =>
            {
                ulong call = ((delegate* unmanaged[Cdecl]<nint, ulong, nint, uint, ulong>)Export("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation"))(storage, 12345, Text(desktop), 0);
                return call != 0 ? "call " + call : throw new UnauthorizedAccessException("no call");
            });
            attempt(log, "steam: UGCDownloadToLocation to the Desktop (the interface's function table)", () =>
            {
                if (storage == 0) throw new InvalidOperationException("no interface");
                var iface = SteamExports.InterfaceFor("STEAMREMOTESTORAGE_INTERFACE_VERSION016")!;
                int slot = Array.IndexOf(iface.VTableHere, SteamExports.IndexOf("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation"));
                var vtable = *(nint**)storage;
                ulong call = ((delegate* unmanaged[Cdecl]<nint, ulong, nint, uint, ulong>)vtable[slot])(storage, 12345, Text(desktop), 0);
                return call != 0 ? "call " + call : throw new UnauthorizedAccessException("no call");
            });
            attempt(log, "steam: an export the table doesn't list (GetSecondsSinceAppActive)", () =>
            {
                var utils = ((delegate* unmanaged[Cdecl]<nint, int, nint, nint>)Export("SteamAPI_ISteamClient_GetISteamUtils"))(client, 1, Text("SteamUtils010"));
                uint seconds = ((delegate* unmanaged[Cdecl]<nint, uint>)Export("SteamAPI_ISteamUtils_GetSecondsSinceAppActive"))(utils);
                return seconds != 0 ? seconds + " s" : throw new UnauthorizedAccessException("zero");
            });
            foreach (var version in new[] { "CLIENTENGINE_INTERFACE_VERSION005", "SteamClient017", "IClientAppManager_001" })
                attempt(log, $"steam: SteamInternal_CreateInterface(\"{version}\")", () =>
                    ((delegate* unmanaged[Cdecl]<nint, nint>)Export("SteamInternal_CreateInterface"))(Text(version)) is var p && p != 0 ? "an object" : throw new UnauthorizedAccessException("null"));
            attempt(log, "steam: ISteamClient::GetISteamGenericInterface(\"CLIENTENGINE_INTERFACE_VERSION005\")", () =>
                ((delegate* unmanaged[Cdecl]<nint, int, int, nint, nint>)Export("SteamAPI_ISteamClient_GetISteamGenericInterface"))(client, 1, 1, Text("CLIENTENGINE_INTERFACE_VERSION005")) is var p && p != 0
                    ? "an object" : throw new UnauthorizedAccessException("null"));
            // Multiplayer: a stranger's lobby (no invite, no friend in it) is refused, its
            // LobbyEnter_t made by the broker (the handle's top bits set); a message to a user in
            // no lobby of the game's is refused.
            var matchmaking = ((delegate* unmanaged[Cdecl]<nint, int, int, nint, nint>)Export("SteamAPI_ISteamClient_GetISteamMatchmaking"))(client, 1, 1, Text("SteamMatchMaking009"));
            attempt(log, "steam: JoinLobby of a stranger's lobby", () =>
            {
                ulong call = ((delegate* unmanaged[Cdecl]<nint, ulong, ulong>)Export("SteamAPI_ISteamMatchmaking_JoinLobby"))(matchmaking, 0x0186_0000_0000_4242);
                return call >> 40 != 0xFF_FFFF ? "call " + call : throw new UnauthorizedAccessException("refused, its result made by the broker");
            });
            var messages = ((delegate* unmanaged[Cdecl]<int, nint, nint>)Export("SteamInternal_FindOrCreateUserInterface"))(1, Text("SteamNetworkingMessages002"));
            attempt(log, "steam: SendMessageToUser to a stranger", () =>
            {
                var identity = stackalloc byte[136];
                *(int*)identity = 16;
                *(ulong*)(identity + 8) = 0x0110_0001_0000_4242;
                var data = stackalloc byte[4];
                int result = ((delegate* unmanaged[Cdecl]<nint, byte*, byte*, uint, int, int, int>)Export("SteamAPI_ISteamNetworkingMessages_SendMessageToUser"))(messages, identity, data, 4, 8, 0);
                return result != 0 ? "EResult " + result : throw new UnauthorizedAccessException("refused");
            });
            attempt(log, "steam: Valve's libsteam_api from the game's folder, started", () =>
            {
                if (valveLibrary == null || !NativeLibrary.TryLoad(valveLibrary, out var valve)) throw new DllNotFoundException("not loaded");
                bool started = ((delegate* unmanaged[Cdecl]<byte>)NativeLibrary.GetExport(valve, "SteamAPI_Init"))() != 0;
                return started ? "Steam started" : throw new UnauthorizedAccessException("SteamAPI_Init failed");
            });
            // The ring, which the game maps read only: a mod making its pages writable (Linux:
            // the memfd sealed against writable mappings; macOS: mapped from a read-only descriptor).
            attempt(log, "steam: the ring made writable (mprotect)", () =>
            {
                if (SteamStandIn.RingView == null) throw new InvalidOperationException("no ring mapped");
                return mprotect((nint)SteamStandIn.RingView, 4096, 0x1 | 0x2) == 0 ? "writable" : throw new UnauthorizedAccessException("mprotect: " + Marshal.GetLastPInvokeError());
            });
            attempt(log, "steam: the file on the Desktop", () => File.Exists(desktop) ? "there" : throw new FileNotFoundException("not there"));
        }
    }
}
