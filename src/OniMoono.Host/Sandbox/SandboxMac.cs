#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace OniMoono.Host.Sandbox
{
    /// macOS's side of the sandbox (docs/SANDBOX.md, "macOS"): the Seatbelt calls Chrome uses
    /// for its helpers (sandbox_init_with_parameters, an SBPL profile with parameters, applied
    /// by the process to itself and kept across exec; sandbox_check, which tells whether a process
    /// runs in one), and the process calls the launcher needs (posix_spawn with the child's
    /// responsibility disclaimed, a socket's peer, a process's parent). The Seatbelt calls are
    /// libSystem's exports, private but stable since macOS 10.5 (sandbox.h declares
    /// sandbox_init; the rest are what Chromium's sandbox/mac/seatbelt.cc declares).
    [SupportedOSPlatform("macos")]
    internal static unsafe class SandboxMac
    {
        const string LibSystem = "/usr/lib/libSystem.B.dylib";

        [DllImport(LibSystem)] static extern int sandbox_init_with_parameters(byte* profile, ulong flags, byte** parameters, byte** error);
        [DllImport(LibSystem)] static extern void sandbox_free_error(byte* error);
        // Variadic in C; with no variadic argument passed, its arm64 call is this one.
        [DllImport(LibSystem, EntryPoint = "sandbox_check")] static extern int sandbox_check_none(int pid, byte* operation, int type);
        [DllImport(LibSystem)] static extern int proc_pidinfo(int pid, int flavor, ulong arg, byte* buffer, int size);
        [DllImport(LibSystem)] static extern int proc_listchildpids(int pid, int* buffer, int size);
        [DllImport(LibSystem)] static extern int proc_pidpath(int pid, byte* buffer, uint size);
        [DllImport(LibSystem)] static extern nuint confstr(int name, byte* buffer, nuint size);
        [DllImport(LibSystem, SetLastError = true)] static extern byte* realpath(byte* path, byte* resolved);
        [DllImport(LibSystem)] static extern int posix_spawnattr_init(IntPtr* attr);
        [DllImport(LibSystem)] static extern int posix_spawnattr_destroy(IntPtr* attr);
        [DllImport(LibSystem)] static extern int posix_spawnattr_setflags(IntPtr* attr, short flags);
        [DllImport(LibSystem)] static extern int posix_spawnattr_setsigdefault(IntPtr* attr, uint* signals);
        [DllImport(LibSystem)] static extern int posix_spawnattr_setsigmask(IntPtr* attr, uint* signals);
        [DllImport(LibSystem)] static extern int posix_spawn_file_actions_init(IntPtr* actions);
        [DllImport(LibSystem)] static extern int posix_spawn_file_actions_destroy(IntPtr* actions);
        [DllImport(LibSystem)] static extern int posix_spawn_file_actions_addinherit_np(IntPtr* actions, int fd);
        [DllImport(LibSystem)] static extern int posix_spawn(int* pid, byte* path, IntPtr* actions, IntPtr* attr, byte** argv, byte** envp);
        [DllImport(LibSystem, SetLastError = true)] static extern int waitpid(int pid, int* status, int options);
        [DllImport(LibSystem, SetLastError = true)] static extern int kill(int pid, int signal);

        public const int SIGKILL = 9, SIGTERM = 15;

        /// The profile applied to this process, for good (no way back, kept across exec and by
        /// every child): null, or why it could not be.
        public static string? Apply(string profile, IReadOnlyList<string> parameters)
        {
            var strings = new List<IntPtr>();
            try
            {
                IntPtr Utf8(string s)
                {
                    var p = Marshal.StringToCoTaskMemUTF8(s);
                    strings.Add(p);
                    return p;
                }
                var list = new IntPtr[parameters.Count + 1];
                for (int i = 0; i < parameters.Count; i++) list[i] = Utf8(parameters[i]);
                var text = Utf8(profile);
                byte* error = null;
                int result;
                fixed (IntPtr* p = list) result = sandbox_init_with_parameters((byte*)text, 0, (byte**)p, &error);
                if (result == 0) return null;
                var why = error != null ? Marshal.PtrToStringUTF8((IntPtr)error) ?? "?" : $"error {result}";
                if (error != null) sandbox_free_error(error);
                return why;
            }
            finally
            {
                foreach (var p in strings) Marshal.FreeCoTaskMem(p);
            }
        }

        /// Quarantine on everything this process writes from now on (libquarantine's
        /// qtn_proc_apply_to_self, what macOS applies to an App-Sandboxed app; flags 0x86 as
        /// measured on its files): Launch Services then refuses to start an app or a script the
        /// game wrote (measured: a planted .app opened through LSOpenCFURLRef ran outside the
        /// sandbox without it, and was refused with it). Before the profile: null, or why not.
        public static string? QuarantineWrites(string identifier)
        {
            if (!NativeLibrary.TryLoad("/usr/lib/system/libquarantine.dylib", out var lib)) return "libquarantine.dylib could not be loaded";
            if (!NativeLibrary.TryGetExport(lib, "_qtn_proc_alloc", out var alloc) || !NativeLibrary.TryGetExport(lib, "_qtn_proc_set_flags", out var setFlags)
                || !NativeLibrary.TryGetExport(lib, "_qtn_proc_apply_to_self", out var apply))
                return "libquarantine.dylib lacks _qtn_proc_alloc, _qtn_proc_set_flags or _qtn_proc_apply_to_self";
            var proc = ((delegate* unmanaged<IntPtr>)alloc)();
            if (proc == IntPtr.Zero) return "_qtn_proc_alloc failed";
            try
            {
                int r = ((delegate* unmanaged<IntPtr, uint, int>)setFlags)(proc, 0x86);
                if (r != 0) return $"_qtn_proc_set_flags: {r}";
                if (NativeLibrary.TryGetExport(lib, "_qtn_proc_set_identifier", out var setIdentifier))
                {
                    var id = Marshal.StringToCoTaskMemUTF8(identifier);
                    try { ((delegate* unmanaged<IntPtr, IntPtr, int>)setIdentifier)(proc, id); }
                    finally { Marshal.FreeCoTaskMem(id); }
                }
                r = ((delegate* unmanaged<IntPtr, int>)apply)(proc);
                return r == 0 ? null : $"_qtn_proc_apply_to_self: {r}";
            }
            finally
            {
                if (NativeLibrary.TryGetExport(lib, "_qtn_proc_free", out var free)) ((delegate* unmanaged<IntPtr, void>)free)(proc);
            }
        }

        [DllImport(LibSystem)] static extern int task_set_exception_ports(uint task, uint mask, uint port, int behavior, int flavor);

        /// Every task exception port but the system's crash reporting (EXC_RESOURCE and
        /// EXC_CORPSE_NOTIFY, launchd's) set to none: exception ports are inherited by spawn and
        /// exec, and a game started by Steam held a send right to a handler of Steam's chain's
        /// (EXC_BAD_ACCESS and EXC_BAD_INSTRUCTION, measured), a Mach port outside the sandbox
        /// that the profile never sees, as no lookup is made for it. Before the profile: null, or
        /// why not.
        public static string? DropExceptionPorts()
        {
            uint task = (uint)Marshal.ReadInt32(NativeLibrary.GetExport(NativeLibrary.Load(LibSystem), "mach_task_self_"));
            // EXC_MASK_ALL (0x3FFE) less EXC_MASK_RESOURCE (0x800) and EXC_MASK_CORPSE_NOTIFY (0x2000).
            int kr = task_set_exception_ports(task, 0x17FE, 0 /* MACH_PORT_NULL */, 1 /* EXCEPTION_DEFAULT */, 0 /* THREAD_STATE_NONE */);
            return kr == 0 ? null : $"task_set_exception_ports: {kr}";
        }

        /// The process runs in a sandbox (any profile): sandbox_check with no operation.
        public static bool IsSandboxed(int pid) => sandbox_check_none(pid, null, 0) == 1;

        /// The process's parent (proc_pidinfo PROC_PIDTBSDINFO: pbi_ppid), or 0.
        public static int ParentOf(int pid)
        {
            byte* info = stackalloc byte[136]; // struct proc_bsdinfo
            return proc_pidinfo(pid, 3 /* PROC_PIDTBSDINFO */, 0, info, 136) == 136 ? *(int*)(info + 16) : 0;
        }

        /// The process's children.
        public static int[] ChildrenOf(int pid)
        {
            var buffer = new int[256];
            int n;
            fixed (int* b = buffer) n = proc_listchildpids(pid, b, buffer.Length * 4);
            // libproc answers a count of processes here (not bytes, as for its other lists).
            return n <= 0 ? [] : buffer.AsSpan(0, Math.Min(n, buffer.Length)).ToArray();
        }

        /// The process and its descendants.
        public static List<int> TreeOf(int pid)
        {
            var all = new List<int> { pid };
            for (int i = 0; i < all.Count && all.Count < 1000; i++)
                foreach (var c in ChildrenOf(all[i])) if (c > 0 && !all.Contains(c)) all.Add(c);
            return all;
        }

        /// The process's executable (proc_pidpath), or null.
        public static string? PathOf(int pid)
        {
            byte* buffer = stackalloc byte[4096];
            int n = proc_pidpath(pid, buffer, 4096);
            return n > 0 ? Encoding.UTF8.GetString(buffer, n) : null;
        }

        /// The peer of a connected local socket (getsockopt SOL_LOCAL, LOCAL_PEERPID), or 0.
        public static int PeerPid(Socket socket)
        {
            Span<byte> value = stackalloc byte[4];
            try
            {
                return socket.GetRawSocketOption(0 /* SOL_LOCAL */, 2 /* LOCAL_PEERPID */, value) == 4 ? BitConverter.ToInt32(value) : 0;
            }
            catch (SocketException)
            {
                return 0;
            }
        }

        /// The user's cache folder (confstr _CS_DARWIN_USER_CACHE_DIR, /var/folders/…/C/), where
        /// Metal keeps its compiled shaders.
        public static string UserCacheDir()
        {
            byte* buffer = stackalloc byte[1024];
            var n = confstr(65538 /* _CS_DARWIN_USER_CACHE_DIR */, buffer, 1024);
            return n > 0 ? Marshal.PtrToStringUTF8((IntPtr)buffer)! : throw new InvalidOperationException("no user cache folder");
        }

        /// The user's temporary folder as AppKit finds it (confstr _CS_DARWIN_USER_TEMP_DIR,
        /// /var/folders/…/T/), whatever TMPDIR says: its saved window state goes there.
        public static string UserTempDir()
        {
            byte* buffer = stackalloc byte[1024];
            var n = confstr(65537 /* _CS_DARWIN_USER_TEMP_DIR */, buffer, 1024);
            return n > 0 ? Marshal.PtrToStringUTF8((IntPtr)buffer)! : throw new InvalidOperationException("no user temporary folder");
        }

        /// The path with every link resolved (/var to /private/var, /tmp to /private/tmp): what
        /// the sandbox's rules match. The path must exist.
        public static string RealPath(string path)
        {
            byte* resolved = stackalloc byte[1024];
            var p = Marshal.StringToCoTaskMemUTF8(path);
            try
            {
                if (realpath((byte*)p, resolved) == null) throw new Win32Exception(Marshal.GetLastPInvokeError(), $"{path}: realpath failed");
                return Marshal.PtrToStringUTF8((IntPtr)resolved)!;
            }
            finally
            {
                Marshal.FreeCoTaskMem(p);
            }
        }

        /// Starts `path` with `argv` and `environment`, inheriting only standard input, output and
        /// error (POSIX_SPAWN_CLOEXEC_DEFAULT), an empty signal mask, and its
        /// responsibility disclaimed (responsibility_spawnattrs_setdisclaim, macOS 10.14+, as
        /// Chromium's LaunchOptions.disclaim_responsibility): macOS's privacy checks (TCC) then
        /// take the child for itself, not for the app that started Moono (Steam), so the game
        /// gets none of Steam's grants. `disclaimed` says whether that call was there.
        public static int Spawn(string path, IReadOnlyList<string> argv, IReadOnlyDictionary<string, string> environment, out bool disclaimed)
        {
            var strings = new List<IntPtr>();
            IntPtr attr = IntPtr.Zero, actions = IntPtr.Zero;
            try
            {
                IntPtr Utf8(string s)
                {
                    var p = Marshal.StringToCoTaskMemUTF8(s);
                    strings.Add(p);
                    return p;
                }
                var args = new IntPtr[argv.Count + 1];
                for (int i = 0; i < argv.Count; i++) args[i] = Utf8(argv[i]);
                var env = new IntPtr[environment.Count + 1];
                int k = 0;
                foreach (var (name, value) in environment) env[k++] = Utf8(name + "=" + value);
                Check(posix_spawnattr_init(&attr), "posix_spawnattr_init");
                Check(posix_spawn_file_actions_init(&actions), "posix_spawn_file_actions_init");
                // POSIX_SPAWN_SETSIGDEF | POSIX_SPAWN_SETSIGMASK | POSIX_SPAWN_CLOEXEC_DEFAULT
                Check(posix_spawnattr_setflags(&attr, 0x4 | 0x8 | 0x4000), "posix_spawnattr_setflags");
                // SIGINT, SIGQUIT and SIGPIPE back to their defaults, as crash_mac.c's spawn of the
                // game does (the runtime keeps its handlers off signals ignored at its start).
                uint defaults = (1u << 1) | (1u << 2) | (1u << 12), none = 0;
                Check(posix_spawnattr_setsigdefault(&attr, &defaults), "posix_spawnattr_setsigdefault");
                Check(posix_spawnattr_setsigmask(&attr, &none), "posix_spawnattr_setsigmask");
                for (int fd = 0; fd <= 2; fd++) Check(posix_spawn_file_actions_addinherit_np(&actions, fd), "posix_spawn_file_actions_addinherit_np");
                disclaimed = false;
                if (NativeLibrary.TryLoad(LibSystem, out var system) && NativeLibrary.TryGetExport(system, "responsibility_spawnattrs_setdisclaim", out var setDisclaim))
                    disclaimed = ((delegate* unmanaged<IntPtr*, int, int>)setDisclaim)(&attr, 1) == 0;
                int pid;
                var file = Utf8(path);
                int result;
                fixed (IntPtr* a = args)
                fixed (IntPtr* e = env)
                    result = posix_spawn(&pid, (byte*)file, &actions, &attr, (byte**)a, (byte**)e);
                Check(result, "posix_spawn " + path);
                return pid;
            }
            finally
            {
                if (actions != IntPtr.Zero) posix_spawn_file_actions_destroy(&actions);
                if (attr != IntPtr.Zero) posix_spawnattr_destroy(&attr);
                foreach (var p in strings) Marshal.FreeCoTaskMem(p);
            }
        }

        static void Check(int error, string what)
        {
            if (error != 0) throw new Win32Exception(error, $"{what}: {new Win32Exception(error).Message}");
        }

        /// The child's end: its exit code (128 + the signal for one a signal ended), waiting at
        /// most `milliseconds` (-1: as long as it takes); null while it runs.
        public static int? Wait(int pid, int milliseconds)
        {
            var until = milliseconds < 0 ? long.MaxValue : Environment.TickCount64 + milliseconds;
            while (true)
            {
                int status;
                int r = waitpid(pid, &status, 1 /* WNOHANG */);
                if (r == pid)
                {
                    int signal = status & 0x7f;
                    return signal == 0 ? (status >> 8) & 0xff : 128 + signal;
                }
                if (r < 0 && Marshal.GetLastPInvokeError() != 4 /* EINTR */) return -1;
                if (Environment.TickCount64 >= until) return null;
                System.Threading.Thread.Sleep(50);
            }
        }

        public static bool Signal(int pid, int signal) => kill(pid, signal) == 0;
    }
}
