#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Sandbox
{
    /// Steam from the sandbox (docs/SANDBOX.md, "Steam"). Steam's client connects by opening
    /// steam.exe and pushing four of its handles into it (DuplicateHandle, which needs
    /// PROCESS_DUP_HANDLE on Steam: full control of Steam, which the sandbox never gets). So,
    /// in steam_api64 and Steam's client libraries, two imports are replaced:
    ///  - OpenProcess: steam_api64's PROCESS_QUERY_INFORMATION (which Steam's integrity label
    ///    refuses a low process) becomes PROCESS_QUERY_LIMITED_INFORMATION; a PROCESS_DUP_HANDLE
    ///    open of steam.exe becomes SYNCHRONIZE | QUERY_LIMITED (what the launcher granted).
    ///  - DuplicateHandle into that steam.exe handle: done by the launcher (`dup`), which holds
    ///    PROCESS_DUP_HANDLE on Steam and pushes only from this process, with the few access
    ///    masks Steam's client asks for.
    /// Nothing depends on a Steam build's addresses: imports by name. When Valve changes the
    /// handshake, Steam doesn't connect and the game runs without it.
    ///
    /// steam.exe acts on paths the game names with the user's rights, outside the sandbox. So
    /// steam_api64's exports that hand Steam a path (FileCalls) are replaced too, by name in its
    /// export table (what Steamworks.NET and any GetProcAddress caller find): a download Steam
    /// writes (UGCDownloadToLocation, BInitWorkshopForGameServer) only into a folder shared with
    /// the sandbox for writing, a file Steam uploads (a Workshop item's content and previews, a
    /// screenshot) only from one shared with it; anything else fails as the call fails (no call
    /// handle, false, no screenshot) and is told as a `steam` block.
    [SupportedOSPlatform("windows")]
    internal static unsafe class SandboxSteam
    {
        static int steamPid;
        static IntPtr steamHandle;
        static Action<string> log = _ => { };
        static IReadOnlyList<string> writable = [], readable = [];

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, int inherit, uint pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern int DuplicateHandle(IntPtr sp, IntPtr sh, IntPtr tp, IntPtr* th, uint access, int inherit, uint options);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern int GetProcessId(IntPtr process);
        [DllImport("kernel32.dll")] static extern void SetLastError(uint error);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll")] static extern int VirtualProtect(IntPtr at, UIntPtr size, uint protect, out uint old);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualAlloc(IntPtr at, UIntPtr size, uint type, uint protect);

        /// Before the game's Steam start: steam_api64 (`steamApi`) and Steam's client
        /// (`steamClient`, from Steam's ActiveProcess key) loaded and their imports replaced.
        /// Lines for the log; none of it when the launcher found no Steam (`pid` 0).
        public static void Prepare(string steamApi, string? steamClient, int pid, string[] writableFolders, string[] readableFolders, Action<string> logTo)
        {
            log = logTo;
            steamPid = pid;
            writable = GrantedPaths.Normalize(writableFolders);
            readable = GrantedPaths.Normalize(readableFolders);
            if (pid == 0 || steamClient == null)
            {
                SandboxBlocks.Report("steam", "steam.exe", "Steam isn't running or the launcher could not reach it, so the game runs without Steam", managed: false, toLauncher: true);
                return;
            }
            try
            {
                var api = NativeLibrary.Load(steamApi);
                int files = PatchExports(api);
                if (files < FileCalls.Length)
                    SandboxBlocks.Report("steam", "steam_api64", $"only {files} of {FileCalls.Length} Steam calls that take a path were found to check; Steam is left out", managed: false);
                if (files < FileCalls.Length) return;
                log($"sandbox: Steam's {files} calls that take a path are checked against the sandbox's folders");
                int n = Patch(api, "steam_api64");
                var client = NativeLibrary.Load(steamClient);
                n += Patch(client, "steamclient64");
                n += Patch(GetModuleHandleW("tier0_s64.dll"), "tier0_s64");
                n += Patch(GetModuleHandleW("vstdlib_s64.dll"), "vstdlib_s64");
                log($"sandbox: Steam's client goes through the launcher ({n} imports of steam_api64 and Steam's client libraries replaced)");
            }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or AccessViolationException)
            {
                SandboxBlocks.Report("steam", steamClient, "Steam's client could not be prepared, so the game runs without Steam", managed: false, error: e.Message);
            }
        }

        [UnmanagedCallersOnly]
        static IntPtr HookOpenProcess(uint access, int inherit, uint pid)
        {
            uint use = access == 0x400 ? 0x1000u : access;
            bool steam = pid == (uint)steamPid && (access & 0x40) != 0;
            if (steam) use = SandboxPlan.SteamProcess;
            var handle = OpenProcess(use, inherit, pid);
            if (steam && handle != IntPtr.Zero) steamHandle = handle;
            return handle;
        }

        /// The access masks Steam's client duplicates its handles with (an event's all access,
        /// a pipe's read or write). The launcher allows these alone.
        public static readonly uint[] DupAccess = [0x1F0003, 0x80000000, 0x40000000];

        [UnmanagedCallersOnly]
        static int HookDuplicateHandle(IntPtr sourceProcess, IntPtr source, IntPtr targetProcess, IntPtr* target, uint access, int inherit, uint options)
        {
            if (targetProcess != steamHandle || steamHandle == IntPtr.Zero)
                return DuplicateHandle(sourceProcess, source, targetProcess, target, access, inherit, options);
            if (GetProcessId(sourceProcess) != Environment.ProcessId)
            {
                SetLastError(5);
                return 0;
            }
            try
            {
                var answer = BrokerClient.Call(new JsonObject
                {
                    ["op"] = "dup", ["handle"] = source.ToInt64(), ["access"] = access, ["options"] = options,
                });
                if (answer["ok"]?.GetValue<bool>() == true)
                {
                    *target = (IntPtr)answer["handle"]!.GetValue<long>();
                    return 1;
                }
                SandboxBlocks.Report("steam", "steam.exe", "the launcher refused a handle for Steam: " + (answer["message"]?.GetValue<string>() ?? "?"), managed: false);
                SetLastError((uint)(answer["error-code"]?.GetValue<int>() ?? 5));
                return 0;
            }
            catch (Exception e)
            {
                SandboxBlocks.Report("steam", "steam.exe", "the launcher could not be reached for Steam", managed: false, error: e.Message);
                SetLastError(5);
                return 0;
            }
        }

        /// Replaces the module's imports of OpenProcess and DuplicateHandle; how many.
        static int Patch(IntPtr module, string label)
        {
            if (module == IntPtr.Zero) return 0;
            byte* b = (byte*)module;
            int lfanew = *(int*)(b + 0x3c);
            byte* optional = b + lfanew + 24;
            uint imports = *(uint*)(optional + 112 + 8); // the import directory (PE32+)
            if (imports == 0) return 0;
            int n = 0;
            for (uint* d = (uint*)(b + imports); d[3] != 0; d += 5)
            {
                ulong* names = (ulong*)(b + (d[0] != 0 ? d[0] : d[4]));
                IntPtr* table = (IntPtr*)(b + d[4]);
                for (int k = 0; names[k] != 0; k++)
                {
                    if ((names[k] & 0x8000000000000000UL) != 0) continue;
                    var name = Marshal.PtrToStringAnsi((IntPtr)(b + (uint)names[k] + 2));
                    IntPtr hook = name switch
                    {
                        "OpenProcess" => (IntPtr)(delegate* unmanaged<uint, int, uint, IntPtr>)&HookOpenProcess,
                        "DuplicateHandle" => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr*, uint, int, uint, int>)&HookDuplicateHandle,
                        _ => IntPtr.Zero,
                    };
                    if (hook == IntPtr.Zero) continue;
                    VirtualProtect((IntPtr)(&table[k]), (UIntPtr)8, 0x04, out uint old);
                    table[k] = hook;
                    VirtualProtect((IntPtr)(&table[k]), (UIntPtr)8, old, out _);
                    n++;
                }
            }
            return n;
        }

        // ----- Steam calls that take a path (steam.exe reads or writes it, as the user) -----

        /// The steam_api64 exports that hand Steam a path, and what each does with it.
        static readonly (string Name, bool Writes)[] FileCalls =
        [
            ("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation", true),
            ("SteamAPI_ISteamUGC_BInitWorkshopForGameServer", true),
            ("SteamAPI_ISteamUGC_SetItemContent", false),
            ("SteamAPI_ISteamUGC_SetItemPreview", false),
            ("SteamAPI_ISteamUGC_AddItemPreviewFile", false),
            ("SteamAPI_ISteamUGC_UpdateItemPreviewFile", false),
            ("SteamAPI_ISteamScreenshots_AddScreenshotToLibrary", false),
            ("SteamAPI_ISteamScreenshots_AddVRScreenshotToLibrary", false),
        ];

        static readonly Dictionary<string, IntPtr> originals = new();

        static IntPtr HookFor(string name) => name switch
        {
            "SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation" => (IntPtr)(delegate* unmanaged<IntPtr, ulong, byte*, uint, ulong>)&HookUgcDownloadToLocation,
            "SteamAPI_ISteamUGC_BInitWorkshopForGameServer" => (IntPtr)(delegate* unmanaged<IntPtr, uint, byte*, byte>)&HookInitWorkshopForGameServer,
            "SteamAPI_ISteamUGC_SetItemContent" => (IntPtr)(delegate* unmanaged<IntPtr, ulong, byte*, byte>)&HookSetItemContent,
            "SteamAPI_ISteamUGC_SetItemPreview" => (IntPtr)(delegate* unmanaged<IntPtr, ulong, byte*, byte>)&HookSetItemPreview,
            "SteamAPI_ISteamUGC_AddItemPreviewFile" => (IntPtr)(delegate* unmanaged<IntPtr, ulong, byte*, int, byte>)&HookAddItemPreviewFile,
            "SteamAPI_ISteamUGC_UpdateItemPreviewFile" => (IntPtr)(delegate* unmanaged<IntPtr, ulong, uint, byte*, byte>)&HookUpdateItemPreviewFile,
            "SteamAPI_ISteamScreenshots_AddScreenshotToLibrary" => (IntPtr)(delegate* unmanaged<IntPtr, byte*, byte*, int, int, uint>)&HookAddScreenshotToLibrary,
            "SteamAPI_ISteamScreenshots_AddVRScreenshotToLibrary" => (IntPtr)(delegate* unmanaged<IntPtr, int, byte*, byte*, uint>)&HookAddVRScreenshotToLibrary,
            _ => IntPtr.Zero,
        };

        /// The path the game hands Steam is in a folder shared with the sandbox (for writing when
        /// Steam writes it); else it is told and false. A null path is Steam's to refuse.
        static bool Allowed(string call, byte* path, bool writes)
        {
            if (path == null) return true;
            var text = Marshal.PtrToStringUTF8((IntPtr)path) ?? "";
            string? full, why;
            try { (full, _, why) = GrantedPaths.Check(text, writes ? writable : readable); }
            catch (Exception e) { (full, why) = (null, "not checkable: " + e.Message); }
            if (full != null) return true;
            SandboxBlocks.Report("steam", text, $"{call.Replace("SteamAPI_", "")}: Steam would {(writes ? "write" : "read")} it as you, and it is {why}"
                + (writes ? "; Steam writes only into the folders shared with the sandbox for writing" : "; Steam uploads only from the folders shared with the sandbox"));
            return false;
        }

        static IntPtr Original(string name) => originals[name];

        [UnmanagedCallersOnly]
        static ulong HookUgcDownloadToLocation(IntPtr self, ulong content, byte* location, uint priority) =>
            Allowed("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation", location, writes: true)
                ? ((delegate* unmanaged<IntPtr, ulong, byte*, uint, ulong>)Original("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation"))(self, content, location, priority)
                : 0; // k_uAPICallInvalid: no call result comes

        [UnmanagedCallersOnly]
        static byte HookInitWorkshopForGameServer(IntPtr self, uint depot, byte* folder) =>
            Allowed("SteamAPI_ISteamUGC_BInitWorkshopForGameServer", folder, writes: true)
                ? ((delegate* unmanaged<IntPtr, uint, byte*, byte>)Original("SteamAPI_ISteamUGC_BInitWorkshopForGameServer"))(self, depot, folder) : (byte)0;

        [UnmanagedCallersOnly]
        static byte HookSetItemContent(IntPtr self, ulong update, byte* folder) =>
            Allowed("SteamAPI_ISteamUGC_SetItemContent", folder, writes: false)
                ? ((delegate* unmanaged<IntPtr, ulong, byte*, byte>)Original("SteamAPI_ISteamUGC_SetItemContent"))(self, update, folder) : (byte)0;

        [UnmanagedCallersOnly]
        static byte HookSetItemPreview(IntPtr self, ulong update, byte* file) =>
            Allowed("SteamAPI_ISteamUGC_SetItemPreview", file, writes: false)
                ? ((delegate* unmanaged<IntPtr, ulong, byte*, byte>)Original("SteamAPI_ISteamUGC_SetItemPreview"))(self, update, file) : (byte)0;

        [UnmanagedCallersOnly]
        static byte HookAddItemPreviewFile(IntPtr self, ulong update, byte* file, int type) =>
            Allowed("SteamAPI_ISteamUGC_AddItemPreviewFile", file, writes: false)
                ? ((delegate* unmanaged<IntPtr, ulong, byte*, int, byte>)Original("SteamAPI_ISteamUGC_AddItemPreviewFile"))(self, update, file, type) : (byte)0;

        [UnmanagedCallersOnly]
        static byte HookUpdateItemPreviewFile(IntPtr self, ulong update, uint index, byte* file) =>
            Allowed("SteamAPI_ISteamUGC_UpdateItemPreviewFile", file, writes: false)
                ? ((delegate* unmanaged<IntPtr, ulong, uint, byte*, byte>)Original("SteamAPI_ISteamUGC_UpdateItemPreviewFile"))(self, update, index, file) : (byte)0;

        [UnmanagedCallersOnly]
        static uint HookAddScreenshotToLibrary(IntPtr self, byte* file, byte* thumbnail, int width, int height) =>
            Allowed("SteamAPI_ISteamScreenshots_AddScreenshotToLibrary", file, writes: false) && Allowed("SteamAPI_ISteamScreenshots_AddScreenshotToLibrary", thumbnail, writes: false)
                ? ((delegate* unmanaged<IntPtr, byte*, byte*, int, int, uint>)Original("SteamAPI_ISteamScreenshots_AddScreenshotToLibrary"))(self, file, thumbnail, width, height)
                : 0; // INVALID_SCREENSHOT_HANDLE

        [UnmanagedCallersOnly]
        static uint HookAddVRScreenshotToLibrary(IntPtr self, int type, byte* file, byte* vrFile) =>
            Allowed("SteamAPI_ISteamScreenshots_AddVRScreenshotToLibrary", file, writes: false) && Allowed("SteamAPI_ISteamScreenshots_AddVRScreenshotToLibrary", vrFile, writes: false)
                ? ((delegate* unmanaged<IntPtr, int, byte*, byte*, uint>)Original("SteamAPI_ISteamScreenshots_AddVRScreenshotToLibrary"))(self, type, file, vrFile)
                : 0;

        /// Points the module's exports named in FileCalls at their hooks (through jumps placed
        /// after the module: an export is a 32-bit offset from it); how many. Done before the
        /// game looks any of them up.
        static int PatchExports(IntPtr module)
        {
            if (module == IntPtr.Zero) return 0;
            byte* b = (byte*)module;
            int lfanew = *(int*)(b + 0x3c);
            byte* optional = b + lfanew + 24;
            uint sizeOfImage = *(uint*)(optional + 56);
            uint exportsAt = *(uint*)(optional + 112);
            if (exportsAt == 0) return 0;
            uint* dir = (uint*)(b + exportsAt);
            uint count = dir[6];
            uint* functions = (uint*)(b + dir[7]);
            uint* names = (uint*)(b + dir[8]);
            ushort* ordinals = (ushort*)(b + dir[9]);
            // The jumps: one page after the module, within reach of a 32-bit offset.
            byte* jumps = null;
            for (ulong at = ((ulong)b + sizeOfImage + 0xFFFF) & ~0xFFFFUL; at < (ulong)b + 0x7FFF0000UL && jumps == null; at += 0x10000)
                jumps = (byte*)VirtualAlloc((IntPtr)at, (UIntPtr)0x1000, 0x3000 /* COMMIT | RESERVE */, 0x04 /* READWRITE */);
            if (jumps == null) return 0;
            int n = 0;
            for (uint k = 0; k < count; k++)
            {
                var name = Marshal.PtrToStringAnsi((IntPtr)(b + names[k]));
                if (name == null || Array.FindIndex(FileCalls, f => f.Name == name) < 0) continue;
                uint* slot = &functions[ordinals[k]];
                originals[name] = (IntPtr)(b + *slot);
                byte* jump = jumps + n * 16;
                jump[0] = 0xFF; jump[1] = 0x25; *(uint*)(jump + 2) = 0; // jmp [rip+0]
                *(IntPtr*)(jump + 6) = HookFor(name);
                VirtualProtect((IntPtr)slot, (UIntPtr)4, 0x04, out uint old);
                *slot = (uint)(jump - b);
                VirtualProtect((IntPtr)slot, (UIntPtr)4, old, out _);
                n++;
            }
            VirtualProtect((IntPtr)jumps, (UIntPtr)0x1000, 0x20 /* EXECUTE_READ */, out _);
            return n;
        }

        public static string PidText => steamPid.ToString(CultureInfo.InvariantCulture);
    }
}
