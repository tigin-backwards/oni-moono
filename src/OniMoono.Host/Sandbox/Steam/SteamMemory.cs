#nullable enable
using System;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

namespace OniMoono.Host.Sandbox.Steam
{
    /// A block of memory the Steam broker shares with the game (SteamShared's ring, or its reader
    /// page), made by the broker and mapped by the game, on each system's terms:
    ///  - Windows: a named section with a DACL for the user alone (PrivateSection), its handle
    ///    duplicated into the game with the rights the game gets (read only for the ring), which
    ///    the game can't raise;
    ///  - Linux: a memfd, sealed against shrinking and growing, and for the ring against any
    ///    later writable mapping (F_SEAL_FUTURE_WRITE: the broker's own mapping stays writable);
    ///    its descriptor sent over the launcher's socket (SCM_RIGHTS);
    ///  - macOS: a file made in the launcher's private folder and deleted at once, the game sent a
    ///    descriptor opened read-only for the ring (POSIX shared memory's shm_open is variadic,
    ///    which .NET can't call on arm64; the file needs no rule in the game's profile, which never
    ///    sees its path).
    /// The game closes its descriptors once mapped, before any mod loads.
    internal sealed unsafe class SteamMemory
    {
        public readonly byte* View;
        /// The section's handle (Windows) or the broker's descriptor (Linux, macOS).
        public readonly nint Handle;
        /// What the game is sent: Linux and macOS its descriptor (macOS: a read-only one for the
        /// ring); Windows the section, duplicated with GameWrites' rights.
        public readonly nint GameHandle;
        /// Whether the game maps it writable (the reader page) or read only (the ring).
        public readonly bool GameWrites;
        readonly object? keep;

        SteamMemory(byte* view, nint handle, nint gameHandle, bool gameWrites, object? keep)
        {
            View = view;
            Handle = handle;
            GameHandle = gameHandle;
            GameWrites = gameWrites;
            this.keep = keep;
        }

        /// A block of `bytes`, zeroed, that the game maps writable when `gameWrites`, else read
        /// only. `privateFolder`: macOS's, where its file is made and deleted.
        public static SteamMemory Create(int bytes, bool gameWrites, string? privateFolder = null)
        {
            if (OperatingSystem.IsWindows())
            {
                var section = PrivateSection(bytes);
                var view = section == 0 ? 0 : MapViewOfFile(section, 0x6, 0, 0, (nuint)bytes);
                if (view == 0) throw new InvalidOperationException("the broker's shared memory could not be made: " + Marshal.GetLastPInvokeError());
                return new SteamMemory((byte*)view, section, section, gameWrites, null);
            }
            if (OperatingSystem.IsLinux())
            {
                int fd = memfd_create("oni-moono-steam", 0x1 /* MFD_CLOEXEC */ | 0x2 /* MFD_ALLOW_SEALING */);
                if (fd < 0) throw new InvalidOperationException("the broker's shared memory could not be made: memfd_create " + Marshal.GetLastPInvokeError());
                if (ftruncate(fd, bytes) != 0) throw new InvalidOperationException("the broker's shared memory could not be sized: " + Marshal.GetLastPInvokeError());
                var view = Map(fd, bytes, write: true);
                // Neither side may change its size (a shrink would end the broker with SIGBUS);
                // the ring may not be mapped writable again, the broker's mapping excepted.
                int seals = 0x0002 | 0x0004 | (gameWrites ? 0 : 0x0010) | 0x0001; // SHRINK | GROW | FUTURE_WRITE | SEAL
                if (fcntl(fd, 1033 /* F_ADD_SEALS */, seals) != 0) throw new InvalidOperationException("the broker's shared memory could not be sealed: " + Marshal.GetLastPInvokeError());
                return new SteamMemory(view, fd, fd, gameWrites, null);
            }
            var folder = privateFolder ?? throw new ArgumentNullException(nameof(privateFolder));
            var path = Path.Combine(folder, "steam-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)));
            var file = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.ReadWrite,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
            FileStream? forGame = null;
            try
            {
                file.SetLength(bytes);
                if (!gameWrites) forGame = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
            finally
            {
                File.Delete(path);
            }
            int descriptor = (int)file.SafeFileHandle.DangerousGetHandle();
            int gameDescriptor = forGame != null ? (int)forGame.SafeFileHandle.DangerousGetHandle() : descriptor;
            return new SteamMemory(Map(descriptor, bytes, write: true), descriptor, gameDescriptor, gameWrites, (file, forGame));
        }

        /// Windows: a section of `bytes` the game can't open with more access than the handle it
        /// is given: named (a random name; an unnamed section has no security descriptor, so any
        /// handle to it could be duplicated with write access) with a DACL for the user alone, no
        /// app container, so DuplicateHandle in the game can't add SECTION_MAP_WRITE.
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        static nint PrivateSection(int bytes)
        {
            var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW($"D:P(A;;GA;;;{user})(A;;GA;;;SY)", 1, out var sd, 0)) return 0;
            try
            {
                var attributes = stackalloc nint[3];
                ((int*)attributes)[0] = 3 * sizeof(nint); // SECURITY_ATTRIBUTES: nLength, lpSecurityDescriptor, bInheritHandle
                attributes[1] = sd;
                attributes[2] = 0;
                var name = @"Local\OniMoono.Steam." + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
                return CreateFileMappingW(-1, (nint)attributes, 0x04 /* PAGE_READWRITE */, 0, (uint)bytes, name);
            }
            finally { LocalFree(sd); }
        }

        /// The block a descriptor (Linux, macOS) names, mapped read and write or read only;
        /// throws when it can't be.
        public static byte* Map(nint fd, int bytes, bool write)
        {
            var at = mmap(0, (nuint)bytes, write ? 0x1 | 0x2 : 0x1 /* PROT_READ (| PROT_WRITE) */, 0x01 /* MAP_SHARED */, (int)fd, 0);
            if (at == -1) throw new InvalidOperationException("the shared memory could not be mapped: " + Marshal.GetLastPInvokeError());
            return (byte*)at;
        }

        /// The section `handle` (Windows, already the game's), mapped read and write or read
        /// only; null when it can't be.
        public static byte* MapSection(nint handle, int bytes, bool write) =>
            handle == 0 ? null : (byte*)MapViewOfFile(handle, write ? 0x6u /* FILE_MAP_READ | FILE_MAP_WRITE */ : 0x4u /* FILE_MAP_READ */, 0, 0, (nuint)bytes);

        public static void Close(nint fd)
        {
            if (fd >= 0) close((int)fd);
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern nint CreateFileMappingW(nint file, nint attributes, uint protect, uint high, uint low, string? name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern nint MapViewOfFile(nint section, uint access, uint high, uint low, nuint bytes);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, int revision, out nint sd, nint size);
        [DllImport("kernel32.dll")] static extern nint LocalFree(nint memory);
        [DllImport("libc", SetLastError = true)] static extern int memfd_create(string name, uint flags);
        [DllImport("libc", SetLastError = true)] static extern int ftruncate(int fd, long length);
        [DllImport("libc", SetLastError = true)] static extern int fcntl(int fd, int command, int value);
        [DllImport("libc", SetLastError = true)] static extern nint mmap(nint address, nuint length, int protection, int flags, int fd, long offset);
        [DllImport("libc", SetLastError = true)] static extern int close(int fd);
    }

    /// A file descriptor sent over a connected Unix socket (SCM_RIGHTS), with one byte: the Steam
    /// broker's shared memory, from the launcher to the game. Linux's and macOS's msghdr and
    /// cmsghdr differ in their field sizes; both are laid out here by hand.
    internal static unsafe class UnixDescriptors
    {
        const int SCM_RIGHTS = 1;
        static int SolSocket => OperatingSystem.IsMacOS() ? 0xFFFF : 1;
        // cmsghdr: Linux size_t len, int level, int type (data at 16); macOS u32 len, level, type (data at 12).
        static int Head => OperatingSystem.IsMacOS() ? 12 : 16;
        static int Space => OperatingSystem.IsMacOS() ? 16 : 24;

        /// msghdr: name, namelen, iov, iovlen, control, controllen, flags.
        static void Message(byte* msg, void* iov, byte* control, int controlLength)
        {
            new Span<byte>(msg, 64).Clear();
            *(nint*)(msg + 16) = (nint)iov;
            if (OperatingSystem.IsMacOS())
            {
                *(int*)(msg + 24) = 1;
                *(nint*)(msg + 32) = (nint)control;
                *(uint*)(msg + 40) = (uint)controlLength;
            }
            else
            {
                *(nuint*)(msg + 24) = 1;
                *(nint*)(msg + 32) = (nint)control;
                *(nuint*)(msg + 40) = (nuint)controlLength;
            }
        }

        public static void Send(Socket socket, nint fd)
        {
            byte one = 1;
            var iov = stackalloc nint[2];
            iov[0] = (nint)(&one);
            iov[1] = 1;
            var control = stackalloc byte[32];
            new Span<byte>(control, 32).Clear();
            if (OperatingSystem.IsMacOS()) *(uint*)control = (uint)(Head + 4);
            else *(nuint*)control = (nuint)(Head + 4);
            *(int*)(control + (OperatingSystem.IsMacOS() ? 4 : 8)) = SolSocket;
            *(int*)(control + (OperatingSystem.IsMacOS() ? 8 : 12)) = SCM_RIGHTS;
            *(int*)(control + Head) = (int)fd;
            var msg = stackalloc byte[64];
            Message(msg, iov, control, Space);
            nint sent;
            while ((sent = sendmsg((int)socket.Handle, msg, OperatingSystem.IsLinux() ? 0x4000 /* MSG_NOSIGNAL */ : 0)) < 0 && Marshal.GetLastPInvokeError() is 4 or 11 or 35)
                Thread.Sleep(1);
            if (sent != 1) throw new IOException("the descriptor could not be sent: " + Marshal.GetLastPInvokeError());
        }

        /// The descriptor sent with the next byte, or -1.
        public static nint Receive(Socket socket)
        {
            byte one = 0;
            var iov = stackalloc nint[2];
            iov[0] = (nint)(&one);
            iov[1] = 1;
            var control = stackalloc byte[64];
            new Span<byte>(control, 64).Clear();
            var msg = stackalloc byte[64];
            Message(msg, iov, control, 64);
            nint got;
            int flags = OperatingSystem.IsLinux() ? 0x40000000 /* MSG_CMSG_CLOEXEC */ : 0;
            while ((got = recvmsg((int)socket.Handle, msg, flags)) < 0 && Marshal.GetLastPInvokeError() is 4 or 11 or 35)
                Thread.Sleep(1);
            if (got != 1) return -1;
            long length = OperatingSystem.IsMacOS() ? *(uint*)control : (long)*(nuint*)control;
            int level = *(int*)(control + (OperatingSystem.IsMacOS() ? 4 : 8));
            int type = *(int*)(control + (OperatingSystem.IsMacOS() ? 8 : 12));
            if (length < Head + 4 || level != SolSocket || type != SCM_RIGHTS) return -1;
            return *(int*)(control + Head);
        }

        [DllImport("libc", SetLastError = true)] static extern nint sendmsg(int socket, byte* message, int flags);
        [DllImport("libc", SetLastError = true)] static extern nint recvmsg(int socket, byte* message, int flags);
    }
}
