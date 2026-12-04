#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace OniMoono.Host.Sandbox.Steam
{
    /// A Workshop download the broker had Steam write into its own folder, moved into place for
    /// the game (docs/SANDBOX.md, "Steam"). Windows; the tests run it on its own.
    [SupportedOSPlatform("windows")]
    internal static unsafe class SteamDelivery
    {
        /// Moves `staged` (the broker's folder) to `target` through a handle on target's folder,
        /// opened without sharing its deletion (it can't be renamed or swapped for a link while
        /// open) and checked: a folder, no link, its final path under a folder shared for writing;
        /// the file renamed into it by that handle. Null when done, else why.
        public static string? Deliver(string staged, string target, IReadOnlyList<string> writable)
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

        [StructLayout(LayoutKind.Sequential)]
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
    }
}
