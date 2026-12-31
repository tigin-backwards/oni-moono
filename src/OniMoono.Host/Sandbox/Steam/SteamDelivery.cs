#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace OniMoono.Host.Sandbox.Steam
{
    /// A Workshop download the broker had Steam write into its own folder, moved into place for
    /// the game (docs/SANDBOX.md, "Steam"): Windows', Linux's and macOS's ways. The tests run it
    /// on its own.
    [RunsRarely("when Steam delivers a file")]
    internal static unsafe class SteamDelivery
    {
        /// Moves `staged` (the broker's folder) to `target`, the way of this system; null when
        /// done, else why. `writable`: RealRoots' (the folder's path is compared resolved).
        public static string? Deliver(string staged, string target, IReadOnlyList<string> writable) =>
            OperatingSystem.IsWindows() ? Windows(staged, target, writable) : Unix(staged, target, writable);

        /// The roots as Deliver sees the folder it checks (by its final or real path): every
        /// link in them resolved, so macOS's /var is /private/var and a game or Workshop folder
        /// granted through a link is where the link points. Made once, when the folders are
        /// granted. A root that doesn't exist yet: its deepest existing folder resolved, the rest
        /// kept; one that can't be resolved (a network folder) stays as it is.
        public static IReadOnlyList<string> RealRoots(IReadOnlyList<string> roots) =>
            roots.Select(root =>
            {
                var rest = "";
                for (var at = root; at != null; at = Path.GetDirectoryName(at))
                {
                    if (Real(at) is { } real) return Path.TrimEndingDirectorySeparator(rest.Length == 0 ? real : Path.Join(real, rest));
                    rest = rest.Length == 0 ? Path.GetFileName(at) : Path.Join(Path.GetFileName(at), rest);
                }
                return root;
            }).Distinct(StringComparer.FromComparison(GrantedPaths.Comparison)).ToList();

        /// `path` with every link resolved, or null when it doesn't exist or can't be resolved.
        static string? Real(string path)
        {
            if (OperatingSystem.IsWindows())
            {
                if (!Directory.Exists(path)) return null;
                var h = CreateFileW(path, 0x80 /* FILE_READ_ATTRIBUTES */, 0x7, 0, 3, 0x02000000 /* BACKUP_SEMANTICS */, 0);
                if (h == -1) return null;
                try
                {
                    var final = new char[32768];
                    uint n = GetFinalPathNameByHandleW(h, final, (uint)final.Length, 0);
                    if (n == 0 || n >= final.Length) return null;
                    var p = new string(final, 0, (int)n);
                    if (p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return null;
                    return p.StartsWith(@"\\?\", StringComparison.Ordinal) ? p[4..] : p;
                }
                finally
                {
                    CloseHandle(h);
                }
            }
            // realpath's own buffer (Linux's PATH_MAX is 4,096 bytes), freed here.
            var resolved = realpath(path, null);
            if (resolved == null) return null;
            try
            {
                return Marshal.PtrToStringUTF8((nint)resolved);
            }
            finally
            {
                free(resolved);
            }
        }

        /// Windows: moves `staged` (the broker's folder) to `target` through a handle on target's folder,
        /// opened without sharing its deletion (it can't be renamed or swapped for a link while
        /// open) and checked: a folder, no link, its final path under a folder shared for writing;
        /// the file renamed into it by that handle. Null when done, else why.
        static string? Windows(string staged, string target, IReadOnlyList<string> writable)
        {
            var folder = Path.GetDirectoryName(target);
            var leaf = Path.GetFileName(target);
            if (folder == null || string.IsNullOrEmpty(leaf)) return "not a file path";
            var dir = CreateFileW(folder, 0x120001 /* SYNCHRONIZE | READ_CONTROL | FILE_LIST_DIRECTORY */, 0x3 /* READ | WRITE, not DELETE */, 0, 3 /* OPEN_EXISTING */,
                0x02000000 | 0x00200000 /* BACKUP_SEMANTICS | OPEN_REPARSE_POINT */, 0);
            if (dir == -1) return $"the folder could not be opened ({Marshal.GetLastPInvokeError()})";
            try
            {
                if (!GetFileInformationByHandle(dir, out var info) || (info.Attributes & 0x400 /* REPARSE_POINT */) != 0 || (info.Attributes & 0x10) == 0)
                    return "the folder is a link, or not a folder";
                var final = new char[1024];
                uint n = GetFinalPathNameByHandleW(dir, final, (uint)final.Length, 0);
                if (n == 0 || n >= final.Length) return "the folder's final path could not be read";
                var path = new string(final, 0, (int)n);
                if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return "a network folder";
                if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
                if (!writable.Any(root => GrantedPaths.Within(Path.TrimEndingDirectorySeparator(path), root))) return $"the folder is {path} now, outside the folders shared for writing";
                var file = CreateFileW(staged, 0x10000 | 0x100000 | 0x40000 | 0x20000 /* DELETE | SYNCHRONIZE | WRITE_DAC | READ_CONTROL */, 0, 0, 3, 0, 0);
                if (file == -1) return $"the download could not be opened ({Marshal.GetLastPInvokeError()})";
                try
                {
                    var name = Encoding.Unicode.GetBytes(leaf);
                    int size = 20 + name.Length + 2;
                    var info2 = (byte*)NativeMemory.AllocZeroed((nuint)size);
                    try
                    {
                        *info2 = 1; // ReplaceIfExists (FILE_RENAME_INFORMATION)
                        *(nint*)(info2 + 8) = dir; // RootDirectory: the folder's handle
                        *(uint*)(info2 + 16) = (uint)name.Length;
                        name.CopyTo(new Span<byte>(info2 + 20, name.Length));
                        // NtSetInformationFile, not SetFileInformationByHandle: that one makes the
                        // name a full path from the current folder, which with RootDirectory is
                        // refused (ERROR_INVALID_PARAMETER).
                        long* io = stackalloc long[2];
                        int status = NtSetInformationFile(file, io, info2, (uint)size, 10 /* FileRenameInformation */);
                        if (status != 0)
                            return status == unchecked((int)0xC00000D4) /* STATUS_NOT_SAME_DEVICE */ ? "the folder is on another drive than the broker's downloads"
                                : $"the download could not be moved ({RtlNtStatusToDosError(status)})";
                        // A move keeps the file's permissions, the broker's folder's, which don't
                        // let the game read it: it gets those its new folder hands down, as a file
                        // made there would.
                        if (InheritFrom(dir, file) is { } why) return "the download was moved, but " + why;
                    }
                    finally
                    {
                        NativeMemory.Free(info2);
                    }
                }
                finally
                {
                    CloseHandle(file);
                }
                return null;
            }
            finally
            {
                CloseHandle(dir);
            }
        }

        /// Gives `file` the permissions `folder` hands down to a file made in it (its inheritable
        /// entries, as Windows computes them at a file's creation), replacing its own. By the two
        /// handles: no path is opened again. Null when done, else why.
        internal static string? InheritFrom(nint folder, nint file)
        {
            nint parentSd = 0, made = 0;
            try
            {
                int error = GetSecurityInfo(folder, 1 /* SE_FILE_OBJECT */, 0x4 /* DACL */, 0, 0, 0, 0, out parentSd);
                if (error != 0) return $"its folder's permissions could not be read ({error})";
                var mapping = new GenericMapping { Read = 0x120089, Write = 0x120116, Execute = 0x1200A0, All = 0x1F01FF };
                // SEF_DACL_AUTO_INHERIT | SEF_AVOID_OWNER_CHECK | SEF_AVOID_PRIVILEGE_CHECK: the
                // ACL as a new file's in the folder; owner and group stay the file's.
                if (!CreatePrivateObjectSecurityEx(parentSd, 0, out made, 0, false, 0x1 | 0x10 | 0x8, GetCurrentProcessToken(), ref mapping))
                    return $"the permissions its folder hands down could not be computed ({Marshal.GetLastPInvokeError()})";
                if (!GetSecurityDescriptorDacl(made, out bool present, out nint dacl, out _) || !present)
                    return "the permissions its folder hands down could not be read";
                // DACL | UNPROTECTED_DACL: the entries as inherited, the file following its folder.
                error = SetSecurityInfo(file, 1, 0x4 | 0x20000000, 0, 0, dacl, 0);
                return error == 0 ? null : $"its permissions could not be set ({error})";
            }
            finally
            {
                if (made != 0) DestroyPrivateObjectSecurity(ref made);
                if (parentSd != 0) LocalFree(parentSd);
            }
        }

        static nint GetCurrentProcessToken() => -4;

        [StructLayout(LayoutKind.Sequential)]
        struct GenericMapping
        {
            public uint Read, Write, Execute, All;
        }

        [DllImport("advapi32.dll")] static extern int GetSecurityInfo(nint handle, int type, uint info, nint owner, nint group, nint dacl, nint sacl, out nint sd);
        [DllImport("advapi32.dll")] static extern int SetSecurityInfo(nint handle, int type, uint info, nint owner, nint group, nint dacl, nint sacl);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool CreatePrivateObjectSecurityEx(nint parent, nint creator, out nint made, nint objectType, bool isContainer, uint flags, nint token, ref GenericMapping mapping);
        [DllImport("advapi32.dll")] static extern bool DestroyPrivateObjectSecurity(ref nint sd);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetSecurityDescriptorDacl(nint sd, out bool present, out nint dacl, out bool defaulted);
        [DllImport("kernel32.dll")] static extern nint LocalFree(nint memory);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct FileInfo
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern nint CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandle(nint file, out FileInfo info);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern uint GetFinalPathNameByHandleW(nint file, [Out] char[] path, uint size, uint flags);
        [DllImport("ntdll.dll")] static extern int NtSetInformationFile(nint file, long* io, void* info, uint size, int infoClass);
        [DllImport("ntdll.dll")] static extern int RtlNtStatusToDosError(int status);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);

        /// Linux and macOS: the target's folder opened (O_DIRECTORY | O_NOFOLLOW: a folder, not a
        /// link) and checked by that descriptor: its path (Linux: /proc/self/fd; macOS: its real
        /// path, the same file as the descriptor's by device and inode) under a folder shared for
        /// writing; the file renamed into that descriptor's folder (renameat), so a folder swapped
        /// for a link after the check is not followed. Null when done, else why.
        public static string? Unix(string staged, string target, IReadOnlyList<string> writable)
        {
            var folder = Path.GetDirectoryName(target);
            var leaf = Path.GetFileName(target);
            if (folder == null || string.IsNullOrEmpty(leaf)) return "not a file path";
            int dir = open(folder, OperatingSystem.IsMacOS() ? 0x100000 | 0x100 | 0x1000000 /* O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC */ : 0x10000 | 0x20000 | 0x80000);
            if (dir < 0) return $"the folder could not be opened as a folder ({Marshal.GetLastPInvokeError()}): a link, or not a folder";
            try
            {
                string? path;
                if (OperatingSystem.IsLinux()) path = new System.IO.FileInfo($"/proc/self/fd/{dir}").LinkTarget;
                else if (OperatingSystem.IsMacOS())
                {
                    var resolved = stackalloc byte[1024];
                    if (realpath(folder, resolved) == null) return $"the folder's path could not be read ({Marshal.GetLastPInvokeError()})";
                    path = Marshal.PtrToStringUTF8((nint)resolved);
                    if (path == null || !SameFile(dir, path)) return "the folder changed while it was checked";
                }
                else return "not on this system";
                if (path == null) return "the folder's path could not be read";
                if (!writable.Any(root => GrantedPaths.Within(Path.TrimEndingDirectorySeparator(path), root))) return $"the folder is {path} now, outside the folders shared for writing";
                if (renameat(-100 /* AT_FDCWD */, staged, dir, leaf) != 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    return error == 18 /* EXDEV */ ? "the folder is on another drive than the broker's downloads" : $"the download could not be moved ({error})";
                }
                return null;
            }
            finally
            {
                close(dir);
            }
        }

        /// macOS: whether descriptor `fd` and `path` are the same file (struct stat's st_dev at 0,
        /// a 32-bit value, and st_ino at 8).
        static bool SameFile(int fd, string path)
        {
            var a = stackalloc byte[256];
            var b = stackalloc byte[256];
            if (fstat(fd, a) != 0 || stat(path, b) != 0) return false;
            return *(int*)a == *(int*)b && *(ulong*)(a + 8) == *(ulong*)(b + 8);
        }

        [DllImport("libc", SetLastError = true)] static extern int open(string path, int flags);
        [DllImport("libc", SetLastError = true)] static extern int close(int fd);
        [DllImport("libc", SetLastError = true)] static extern int renameat(int fromDir, string from, int toDir, string to);
        [DllImport("libc", SetLastError = true)] static extern int fstat(int fd, byte* stat);
        [DllImport("libc", SetLastError = true)] static extern int stat(string path, byte* stat);
        [DllImport("libc", SetLastError = true)] static extern byte* realpath(string path, byte* resolved);
        [DllImport("libc")] static extern void free(void* memory);
    }
}
