#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OniMoono.Host.Sandbox
{
    /// Steam's calls that take a path, on macOS (docs/SANDBOX.md, "Steam"): steam_osx acts on the
    /// path the game hands it, as the user and outside the sandbox (UGCDownloadToLocation writes
    /// a Workshop file there; the uploads read one). As Windows did before its Steam broker, steam_api's
    /// exports of those calls (SteamFileCalls.All) point at checks that pass only paths in the
    /// sandbox's own folders (GrantedPaths): here by rewriting their addresses in the image's
    /// export trie in memory (what dlsym walks; MachOExports), each to a jump placed after the
    /// image. Done before anything looks them up, and checked through dlsym itself after; when
    /// any of it fails Steam is left out (GamePlugins then refuses steam_api: the game says
    /// Steam could not be loaded and ends, as it does without Steam), never a Steam that writes
    /// anywhere.
    [SupportedOSPlatform("macos")]
    internal static unsafe class SandboxSteamMac
    {
        /// Steam could not be prepared: steam_api is refused.
        public static volatile bool LeftOut;
        static IReadOnlyList<string> writable = [], readable = [];
        static readonly Dictionary<string, IntPtr> originals = new();

        const string LibSystem = "/usr/lib/libSystem.B.dylib";
        [DllImport(LibSystem)] static extern int dladdr(IntPtr address, DlInfo* info);
        [DllImport(LibSystem)] static extern IntPtr mmap(IntPtr address, nuint length, int protection, int flags, int fd, long offset);
        [DllImport(LibSystem)] static extern int munmap(IntPtr address, nuint length);
        [DllImport(LibSystem)] static extern int mach_vm_protect(uint task, ulong address, ulong size, int setMaximum, int protection);
        [DllImport(LibSystem)] static extern int mprotect(IntPtr address, nuint length, int protection);
        [DllImport(LibSystem)] static extern void sys_icache_invalidate(IntPtr start, nuint length);
        [StructLayout(LayoutKind.Sequential)] struct DlInfo { public IntPtr FileName, Base, SymbolName, Symbol; }

        /// Before the game's Steam start: `steamApi` (the game's steam_api, or a test's double)
        /// loaded and its calls that take a path pointed at the checks. Lines for the log.
        public static void Prepare(string? steamApi, string[] writableFolders, string[] readableFolders, Action<string> log)
        {
            writable = GrantedPaths.Normalize(writableFolders);
            readable = GrantedPaths.Normalize(readableFolders);
            if (steamApi == null) return;
            string? why;
            try { why = Patch(steamApi); }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or FormatException or IndexOutOfRangeException or ArgumentException)
            {
                why = e.Message;
            }
            if (why == null)
            {
                log($"sandbox: Steam's {SteamFileCalls.All.Length} calls that take a path are checked against the sandbox's folders");
                return;
            }
            LeftOut = true;
            SandboxBlocks.Report("steam", steamApi, $"Steam's calls that take a path could not be checked ({why}), so Steam is left out", managed: false);
        }

        static string? Patch(string path)
        {
            if (RuntimeInformation.ProcessArchitecture != Architecture.Arm64) return "not an arm64 process";
            var lib = NativeLibrary.Load(path);
            if (!NativeLibrary.TryGetExport(lib, SteamFileCalls.All[0].Name, out var any)) return $"{SteamFileCalls.All[0].Name} is not exported";
            DlInfo info;
            if (dladdr(any, &info) == 0 || info.Base == IntPtr.Zero) return "dladdr found no image";
            byte* image = (byte*)info.Base;
            var header = new ReadOnlySpan<byte>(image, 32 + (int)*(uint*)(image + 20));
            if (MachOExports.Trie(header) is not { } trie) return "no export trie";
            var bytes = new Span<byte>(image + trie.At, trie.Size);
            var found = new List<(string Name, MachOExports.Export Export)>();
            foreach (var (name, _) in SteamFileCalls.All)
            {
                if (MachOExports.Find(bytes, "_" + name) is not { AddressLength: > 0 } e) return $"{name}: not a plain export";
                found.Add((name, e));
                originals[name] = (IntPtr)(image + (long)e.Address);
            }
            // The jumps: one page after the image, within reach of each address's ULEB128.
            ulong reach = ulong.MaxValue;
            foreach (var (_, e) in found) reach = Math.Min(reach, MachOExports.MostFor(e.AddressLength));
            byte* jumps = null;
            const int page = 16384;
            for (ulong at = ((ulong)image + (ulong)trie.At + (ulong)trie.Size + page) & ~(ulong)(page - 1); at + page - (ulong)image < reach && jumps == null; at += page)
            {
                // Not MAP_JIT: its writes need pthread_jit_write_protect_np(0), which takes the
                // execute right off every JIT page for this thread, the runtime's code with it
                // (measured: SIGBUS in the caller). A plain page written, then made read and
                // execute, is allowed to a process without the hardened runtime, as ours is.
                var p = mmap((IntPtr)(long)at, page, 0x1 | 0x2 /* READ, WRITE */, 0x0002 | 0x1000 /* PRIVATE, ANON */, -1, 0);
                if (p == (IntPtr)(-1)) continue;
                if ((ulong)p > (ulong)image && (ulong)p + page - (ulong)image < reach) jumps = (byte*)p;
                else munmap(p, page);
            }
            if (jumps == null) return $"no memory within {reach:N0} bytes after the image for the jumps";
            for (int k = 0; k < found.Count; k++)
            {
                uint* jump = (uint*)(jumps + k * 16);
                jump[0] = 0x58000050; // ldr x16, #8
                jump[1] = 0xD61F0200; // br x16
                *(IntPtr*)(jump + 2) = HookFor(found[k].Name);
            }
            if (mprotect((IntPtr)jumps, page, 0x1 | 0x4 /* READ, EXEC */) != 0) return "the jumps' page could not be made executable";
            sys_icache_invalidate((IntPtr)jumps, (nuint)(found.Count * 16));
            // The trie's page made private and writable (VM_PROT_COPY), rewritten, then read only.
            uint task = *(uint*)NativeLibrary.GetExport(NativeLibrary.Load(LibSystem), "mach_task_self_");
            ulong start = ((ulong)image + (ulong)trie.At) & ~(ulong)(page - 1), end = ((ulong)image + (ulong)trie.At + (ulong)trie.Size + page - 1) & ~(ulong)(page - 1);
            int kr = mach_vm_protect(task, start, end - start, 0, 0x1 | 0x2 | 0x10 /* READ, WRITE, COPY */);
            if (kr != 0) return $"mach_vm_protect: {kr}";
            for (int k = 0; k < found.Count; k++)
                if (!MachOExports.WriteUleb(bytes.Slice(found[k].Export.AddressAt, found[k].Export.AddressLength), (ulong)(jumps + k * 16 - image)))
                    return $"{found[k].Name}: its jump is out of reach";
            mach_vm_protect(task, start, end - start, 0, 0x1);
            // dlsym must now find the checks.
            foreach (var (name, _) in found)
                if (!NativeLibrary.TryGetExport(lib, name, out var now) || (ulong)now < (ulong)jumps || (ulong)now >= (ulong)jumps + page)
                    return $"dlsym still finds {name} where it was";
            return null;
        }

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
            _ => throw new ArgumentException("no check for " + name),
        };

        static bool Allowed(string call, byte* path, bool writes) =>
            SteamFileCalls.Allowed(call, path == null ? null : Marshal.PtrToStringUTF8((IntPtr)path) ?? "", writes ? writable : readable, writes);

        static IntPtr Original(string name) => originals[name];

        [UnmanagedCallersOnly]
        static ulong HookUgcDownloadToLocation(IntPtr self, ulong content, byte* location, uint priority) =>
            Allowed("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation", location, writes: true)
                ? ((delegate* unmanaged<IntPtr, ulong, byte*, uint, ulong>)Original("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation"))(self, content, location, priority)
                : 0;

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
                : 0;

        [UnmanagedCallersOnly]
        static uint HookAddVRScreenshotToLibrary(IntPtr self, int type, byte* file, byte* vrFile) =>
            Allowed("SteamAPI_ISteamScreenshots_AddVRScreenshotToLibrary", file, writes: false) && Allowed("SteamAPI_ISteamScreenshots_AddVRScreenshotToLibrary", vrFile, writes: false)
                ? ((delegate* unmanaged<IntPtr, int, byte*, byte*, uint>)Original("SteamAPI_ISteamScreenshots_AddVRScreenshotToLibrary"))(self, type, file, vrFile)
                : 0;
    }
}
