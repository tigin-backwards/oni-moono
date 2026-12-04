#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace OniMoono.Host
{
    /// One Moono game at a time, as the original's player allows one: the game's PlayerSettings
    /// have forceSingleInstance on (U60-766087, Windows and Linux builds alike). Unity's players:
    /// - Windows: a named mutex (Local\, so per session) for the player's executable; a second
    ///   start finds the first one's window (a registered message it answers), restores it when
    ///   minimized, brings it to the front and ends. When it cannot, it ends with a fatal error
    ///   ("Another instance is already running").
    /// - Linux: a write lock (fcntl) on unity.lock beside the executable, which holds the first
    ///   one's process id; a second start ends at once ("Player is already running").
    /// - macOS: no such check of the player's (Launch Services brings a running app bundle to
    ///   the front when it is started again from the Finder or Steam).
    /// Ours, on Windows and Linux, for the user and session: a mutex `Local\OniMoono.Running`
    /// on Windows, a lock on oni-moono.lock in the user's runtime folder on Linux. A second start
    /// brings the running game's window to the front (Windows, as the original's) and ends with
    /// exit code 0, before its log opens, so the running game's log stays as it is.
    /// The check belongs to the game: the process the player starts takes it, and so does the
    /// sandbox's launcher for the game it runs, which then skips it (SandboxChild). The crash
    /// watcher and the crash window are the native host's (crash.c) and never get here. A
    /// restart (App.Restart) starts the game again only once this process has exited
    /// (Restarter), and the system lets go of the mutex or the lock at exit.
    /// Test and tool runs run several players at once, so they skip it: a run home, a process of
    /// scripts/contain.sh or of runq, made-up Steam installs, headless, a check or dump, a run
    /// that ends by itself (--frames), and --allow-multiple or ONI_MOONO_ALLOW_MULTIPLE=1 for any
    /// start. ONI_MOONO_SINGLE_INSTANCE=NAME turns it on in a test run, as a check of its own
    /// named NAME, which never meets the player's game (scripts/check-restart.sh).
    internal static class SingleInstance
    {
        public const string AllowVariable = "ONI_MOONO_ALLOW_MULTIPLE";
        public const string TestVariable = "ONI_MOONO_SINGLE_INSTANCE";

        /// The mutex or lock this process holds, for as long as it runs.
        static IDisposable? held;

        /// Why this start skips the check (null: it makes it). `testName` is
        /// ONI_MOONO_SINGLE_INSTANCE's name, which wins over the test signals but not over an
        /// explicit --allow-multiple or ONI_MOONO_ALLOW_MULTIPLE.
        internal static string? WhyOff(Options o, bool sandboxChild, Func<string, string?> env, bool windows, bool linux)
        {
            if (sandboxChild) return "the game in the sandbox (its launcher made the check)";
            if (!windows && !linux) return "macOS (the original's player makes no such check there)";
            if (o.AllowMultiple) return "--allow-multiple";
            if (env(AllowVariable) == "1") return AllowVariable + "=1";
            if (env(TestVariable) is { Length: > 0 }) return null;
            if (o.RunHome != null) return "a test run: --run-home";
            if (env("ONI_CONTAINED") is { Length: > 0 }) return "a test run: scripts/contain.sh";
            if (env("RUNQ_JOB") is { Length: > 0 }) return "a test run: runq";
            if (env(Launch.SteamLibrary.RootsVariable) != null) return "a test run: " + Launch.SteamLibrary.RootsVariable;
            if (o.Headless || o.BatchMode) return "a headless run";
            if (o.Frames >= 0) return "a run that ends by itself (--frames)";
            if (o.CheckTypes || o.CheckTweaks != null || o.CheckAssets || o.CheckBind || o.CheckShaders || o.CheckNatives
                || o.DumpShader != null || o.DumpScript != null || o.DeviceScenes != null || o.TestNativeCrash != null)
                return "a check run";
            return null;
        }

        /// The check's name: Moono's, or for a test a name of its own (ONI_MOONO_SINGLE_INSTANCE),
        /// made of letters and digits only, as both systems take them.
        internal static string Name(string? testName)
        {
            if (string.IsNullOrEmpty(testName)) return "OniMoono.Running";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(testName)))[..16];
            return "OniMoono.Running.Test." + hash;
        }

        /// The Linux lock's file: in the user's runtime folder (XDG_RUNTIME_DIR, the session's),
        /// else the temporary folder with the user's name in it.
        internal static string LockPath(string name, Func<string, string?> env)
        {
            var runtime = env("XDG_RUNTIME_DIR");
            if (!string.IsNullOrEmpty(runtime) && Directory.Exists(runtime)) return Path.Combine(runtime, name + ".lock");
            return Path.Combine(Path.GetTempPath(), $"{name}.{Environment.UserName}.lock");
        }

        /// Makes the check: null to go on (this process holds it from now on, or skips it), else
        /// the exit code for this start, which ends (another game runs). Lines go to `log` (the
        /// launch step's, written once the log opens) and, for a start that ends, to stderr.
        public static int? Take(Options o, bool sandboxChild, List<string> log)
        {
            Func<string, string?> env = Environment.GetEnvironmentVariable;
            if (WhyOff(o, sandboxChild, env, OperatingSystem.IsWindows(), OperatingSystem.IsLinux()) is { } why)
            {
                log.Add($"single instance: not checked ({why})");
                return null;
            }
            var name = Name(env(TestVariable));
            try
            {
                var (taken, other) = OperatingSystem.IsWindows() ? TakeWindows(name) : TakeLinux(LockPath(name, env));
                if (taken != null)
                {
                    held = taken;
                    log.Add($"single instance: this is the only Moono game running ({name}); --allow-multiple starts another");
                    return null;
                }
                var focus = OperatingSystem.IsWindows() && other > 0 ? (o.NoFocus ? "its window left as it is (--no-focus)" : FocusWindowOf(other)) : "";
                Console.Error.WriteLine($"Moono is already running{(other > 0 ? $" (process {other})" : "")}{(focus.Length > 0 ? "; " + focus : "")}. This start ends; --allow-multiple starts another.");
                return 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                // Better a second game than none: the check is a safeguard.
                log.Add($"single instance: not checked ({e.GetType().Name}: {e.Message})");
                return null;
            }
        }

        /// Windows: the mutex owned by this process, and beside it the owner's process id in a
        /// named mapping, for a second start to find its window: what this process holds from
        /// now on, else the running one's process id (0 when unknown).
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        static (IDisposable? Taken, int Other) TakeWindows(string name)
        {
            var mutex = new Mutex(false, @"Local\" + name);
            bool owned;
            try { owned = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { owned = true; }
            if (owned)
            {
                var owner = MemoryMappedFile.CreateOrOpen(@"Local\" + name + ".Owner", 4);
                using (var view = owner.CreateViewAccessor(0, 4)) view.Write(0, Environment.ProcessId);
                return (new Held(mutex, owner), 0);
            }
            mutex.Dispose();
            try
            {
                using var owner = MemoryMappedFile.OpenExisting(@"Local\" + name + ".Owner", MemoryMappedFileRights.Read);
                using var view = owner.CreateViewAccessor(0, 4, MemoryMappedFileAccess.Read);
                return (null, view.ReadInt32(0));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (null, 0);
            }
        }

        /// Linux: the lock on `path` (.NET's FileShare.None takes flock's exclusive lock, which
        /// ends with the process), with this process's id in the file, as Unity's unity.lock: the
        /// file this process holds from now on, else (null, 0).
        internal static (IDisposable? Taken, int Other) TakeLinux(string path)
        {
            FileStream file;
            try
            {
                file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Its id can't be read back: .NET's read takes flock's shared lock, refused too.
                return (null, 0);
            }
            file.SetLength(0);
            var bytes = Encoding.ASCII.GetBytes(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
            file.Write(bytes);
            file.Flush();
            return (file, 0);
        }

        /// Brings the running game's window to the front, as the original's second start does:
        /// a visible top-level window of that process, or of a process it started (the game in
        /// Moono's sandbox, whose launcher holds the check), restored when minimized. What was
        /// done, for the message.
        static string FocusWindowOf(int pid)
        {
            var family = new HashSet<uint> { (uint)pid };
            foreach (var (child, parent) in Processes())
                if (parent == (uint)pid) family.Add(child);
            IntPtr found = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
                GetWindowThreadProcessId(hwnd, out uint owner);
                if (!family.Contains(owner)) return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            if (found == IntPtr.Zero) return "no window of it to bring to the front";
            if (IsIconic(found)) ShowWindow(found, 9 /* SW_RESTORE */);
            return SetForegroundWindow(found) ? "its window brought to the front" : "Windows did not let this start bring its window to the front";
        }

        /// Each process's id and its parent's (a Toolhelp snapshot).
        static IEnumerable<(uint Pid, uint Parent)> Processes()
        {
            var snapshot = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
            if (snapshot == new IntPtr(-1)) yield break;
            try
            {
                var entry = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
                for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                    yield return (entry.th32ProcessID, entry.th32ParentProcessID);
            }
            finally
            {
                CloseHandle(snapshot);
            }
        }

        sealed class Held(Mutex mutex, MemoryMappedFile owner) : IDisposable
        {
            public void Dispose()
            {
                owner.Dispose();
                mutex.Dispose();
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ProcessEntry32
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    }
}
