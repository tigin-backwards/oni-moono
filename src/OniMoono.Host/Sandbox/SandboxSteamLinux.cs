#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OniMoono.Host.Sandbox
{
    /// Steam from the Linux sandbox (docs/SANDBOX.md, "Linux"). Steam's client library talks to
    /// Steam through shared memory (/dev/shm), which the sandbox shares, so it needs no help to
    /// connect. But Steam acts on paths the game hands it, as the user and outside the sandbox
    /// (UGCDownloadToLocation writes a Workshop file anywhere), so libsteam_api.so's exports that
    /// take a path (SteamFileCalls.All) are pointed at hooks that check them, in its ELF symbol
    /// table: what dlsym, and so the game's P/Invokes and any mod's, finds. Done before the game
    /// looks any of them up. When the library or a symbol isn't found, Steam is left out: its
    /// library isn't loaded, so the game runs without Steam (fail closed), and the log says why.
    [SupportedOSPlatform("linux")]
    internal static unsafe class SandboxSteamLinux
    {
        static IReadOnlyList<string> writable = [], readable = [];
        static readonly Dictionary<string, IntPtr> originals = new();

        /// Steam's library could not be checked: the game is refused it (GamePlugins.Refused).
        public static bool LeftOut;

        const int PROT_READ = 1, PROT_WRITE = 2, PROT_EXEC = 4;
        const int SHT_DYNSYM = 11;

        [DllImport("libc", SetLastError = true)] static extern int mprotect(IntPtr at, UIntPtr length, int protection);
        [DllImport("libc")] static extern IntPtr dlsym(IntPtr handle, string name);
        [DllImport("libc")] static extern int dladdr(IntPtr address, out DlInfo info);
        [StructLayout(LayoutKind.Sequential)] struct DlInfo { public IntPtr FileName, Base, SymbolName, SymbolAddress; }

        /// The game's libsteam_api.so (`library`: AssemblyPolicy.PluginPath, a test's double in a
        /// test run) loaded and its calls that take a path pointed at the checks. Lines for the log.
        public static void Prepare(string? library, string[] writableFolders, string[] readableFolders, Action<string> log)
        {
            writable = GrantedPaths.Normalize(writableFolders);
            readable = GrantedPaths.Normalize(readableFolders);
            if (library == null || !File.Exists(library)) return;
            try
            {
                var handle = NativeLibrary.Load(library);
                var any = dlsym(handle, SteamFileCalls.All[0].Name);
                if (any == IntPtr.Zero || dladdr(any, out var info) == 0) throw new InvalidDataException($"{SteamFileCalls.All[0].Name} was not found");
                int n = PatchSymbols(library, info.Base);
                if (n < SteamFileCalls.All.Length) throw new InvalidDataException($"only {n} of {SteamFileCalls.All.Length} Steam calls that take a path were found to check");
                // dlsym now answers the hooks.
                foreach (var (name, _) in SteamFileCalls.All)
                    if (dlsym(handle, name) != HookFor(name)) throw new InvalidDataException($"{name} still resolves to Steam's own");
                log($"sandbox: Steam's {n} calls that take a path are checked against the sandbox's folders ({Path.GetFileName(library)})");
            }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or InvalidDataException or IOException or EntryPointNotFoundException)
            {
                LeftOut = true;
                SandboxBlocks.Report("steam", library, $"Steam's calls that take a path could not be checked ({e.Message}), so Steam is left out", managed: false);
            }
        }

        /// Points the loaded library's dynamic symbols named in SteamFileCalls.All at their
        /// hooks; how many. The symbol table's place and size come from the file's section
        /// headers; its entries in memory are what dlsym reads (st_value: an offset from the load
        /// address, so any address can be named).
        static int PatchSymbols(string path, IntPtr baseAddress)
        {
            var file = File.ReadAllBytes(path);
            if (file.Length < 64 || file[0] != 0x7F || file[1] != 'E' || file[2] != 'L' || file[3] != 'F' || file[4] != 2) throw new InvalidDataException("not a 64-bit ELF file");
            ulong shoff = BitConverter.ToUInt64(file, 0x28);
            int shentsize = BitConverter.ToUInt16(file, 0x3A), shnum = BitConverter.ToUInt16(file, 0x3C);
            if (shoff == 0 || shnum == 0 || (long)shoff + (long)shentsize * shnum > file.Length) throw new InvalidDataException("no section headers");
            (ulong Addr, ulong Size, uint Link, ulong EntSize)? dynsym = null;
            var addresses = new ulong[shnum];
            for (int i = 0; i < shnum; i++)
            {
                int at = (int)shoff + i * shentsize;
                addresses[i] = BitConverter.ToUInt64(file, at + 0x10);
                if (BitConverter.ToUInt32(file, at + 4) == SHT_DYNSYM)
                    dynsym = (BitConverter.ToUInt64(file, at + 0x10), BitConverter.ToUInt64(file, at + 0x20), BitConverter.ToUInt32(file, at + 0x28), BitConverter.ToUInt64(file, at + 0x38));
            }
            if (dynsym is not { } d || d.EntSize != 24 || d.Link >= shnum) throw new InvalidDataException("no dynamic symbol table");
            byte* b = (byte*)baseAddress;
            byte* symbols = b + d.Addr;
            byte* strings = b + addresses[d.Link];
            var wanted = new HashSet<string>();
            foreach (var (name, _) in SteamFileCalls.All) wanted.Add(name);
            int n = 0;
            for (ulong k = 0; k < d.Size / 24; k++)
            {
                byte* symbol = symbols + k * 24;
                uint nameAt = *(uint*)symbol;
                var name = Marshal.PtrToStringAnsi((IntPtr)(strings + nameAt));
                ulong* value = (ulong*)(symbol + 8);
                if (name == null || !wanted.Contains(name) || *value == 0) continue;
                originals[name] = (IntPtr)(b + *value);
                long page = (long)value & ~0xFFFL;
                int protection = ProtectionOf(page);
                if (mprotect((IntPtr)page, (UIntPtr)0x1000, protection | PROT_WRITE) != 0) throw new IOException($"mprotect: {Marshal.GetLastPInvokeError()}");
                *value = unchecked((ulong)((long)HookFor(name) - (long)b));
                mprotect((IntPtr)page, (UIntPtr)0x1000, protection);
                wanted.Remove(name);
                n++;
            }
            return n;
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

        /// A mapped page's protection, from /proc/self/maps (read only when not found).
        static int ProtectionOf(long page)
        {
            foreach (var line in File.ReadLines("/proc/self/maps"))
            {
                int dash = line.IndexOf('-'), space = line.IndexOf(' ');
                if (dash < 0 || space < dash) continue;
                long from = Convert.ToInt64(line[..dash], 16), to = Convert.ToInt64(line[(dash + 1)..space], 16);
                if (page < from || page >= to) continue;
                var perms = line.AsSpan(space + 1, 4);
                return (perms[0] == 'r' ? PROT_READ : 0) | (perms[1] == 'w' ? PROT_WRITE : 0) | (perms[2] == 'x' ? PROT_EXEC : 0);
            }
            return PROT_READ;
        }
    }
}
