using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using OniMoono.Engine;
using OniMoono.Host;

namespace OniMoono.TestHooks
{
    /// `--test-native-crash WHERE[:FRAME]`: crashes on purpose, for the native crash checks
    /// (scripts/check-native-crash.sh, check-native-crash-mac.sh), through the executable's
    /// moono_crash_test (src/OniMoono.NativeHost, which release builds leave out: MOONO_NO_TEST_HOOKS)
    /// and from managed code. The crash records themselves are the player's (NativeCrashes).
    internal static unsafe class NativeCrashTest
    {
        static delegate* unmanaged<char*, int> test;

        /// --test-native-crash WHERE, once the log is open: a crash on purpose, for the checks
        /// (scripts/check-native-crash.sh). `main` and `worker` fault in native code called from
        /// managed code (the main thread; a managed thread), `thread` and `stack-overflow` on a
        /// native thread (`thread-async` without waiting for it: the main thread goes on), `main-stack-overflow` a native recursion called from the main thread, `sim` a fault inside SimDLL (SimFault), `fastfail`, `heap`, `gs`, `abort` and `terminate` as named
        /// (`fastfail-reported`, `gs` and `abort` with Windows Error Reporting on, as in play), `raised-again` a
        /// fault native code catches and raises again, `earlier-fault` a
        /// stack overflow a native thread handles, then TerminateProcess with 0xC0000005,
        /// `failfast` is Environment.FailFast; `managed-null` is a null reference the runtime turns
        /// into a NullReferenceException that is caught, and the run goes on; `managed-av` a write
        /// from managed code to a page with no access above the first 64 KB, an
        /// AccessViolationException the runtime ends the process for ("Fatal error.", as in
        /// oni-moono-crashes#4), its thread and address logged first; `runtime-null` a read through a null
        /// method table in the runtime's own code, on another managed thread (RuntimeNull);
        /// `blocked` is the
        /// FileLoadException .NET throws when Windows' application control (Smart App Control)
        /// refuses a player assembly (#135), uncaught, as the crash window tells apart. On Linux and macOS `main` and
        /// `worker` fault in libc (strlen of address 1), `heap` is a double free glibc finds, and
        /// `exit` is _exit(3) in native code (ExitProcess(3) on Windows), `kill9` (SIGKILL) is Linux's and macOS's; on
        /// macOS `fastfail` is a trap instruction (SIGTRAP), `heap` a double free libmalloc finds,
        /// and `hang`, `hang-recover` and `hang-later` stop the main run loop as below, ended by
        /// SIGKILL as Force Quit ends a game that does not answer; `fastfail`, `gs`,
        /// `terminate`, `hang` (a window that stops answering, then an end with 0xCFFFFFFF, as
        /// Windows' "Close the program"), `hang-recover` (a window that stops answering for
        /// 9 s and goes on), `hang-file` (`hang` while it waits for a file, #241), `hang-twice` (that, then `hang`: the second gets no dump, #222), `hang-later` (that, then an end with 0xCFFFFFFF 12 s later) and `hang-load` (during a
        /// colony load: a window that stops answering for 9 s while the load moves, then one whose load
        /// stands still until the watcher's dump and an end with 0xCFFFFFFF) are Windows'; `hang-update` a
        /// script whose Update spins (HangingScript), Windows' and macOS's.
        public static void Test(string what)
        {
            EngineLog.Engine($"test native crash: {what}");
            if (SetAside() is { Length: > 0 } aside) EngineLog.Engine($"test native crash: crash filters set aside, ours first: {aside}");
            // The save the crash zip takes, as SaveLoader would give it (no save loads in a test).
            if (Environment.GetEnvironmentVariable("ONI_MOONO_TEST_SAVE") is { Length: > 0 } testSave) NativeCrashes.Describe("save", Path.GetFullPath(testSave));
            // No error dialog for the crash on purpose, and no Windows Error Reporting but for
            // fastfail-reported, gs and abort, whose record the watcher reads and whose dump
            // Windows Error Reporting's helper asks for.
            if (OperatingSystem.IsWindows() && what is not ("fastfail-reported" or "gs" or "abort")) SetErrorMode(SemFailCriticalErrors | SemNoGpFaultErrorBox);
            switch (what)
            {
                case "managed-null":
                    try { Touch(null!); }
                    catch (NullReferenceException) { EngineLog.Engine("test native crash: the null reference was caught"); }
                    return;
                case "failfast":
                    Environment.FailFast("test native crash");
                    return;
                case "managed-av":
                    nint page = OperatingSystem.IsWindows()
                        ? VirtualAlloc(0, 4096, MemReserve, PageNoAccess)
                        : mmap(0, 4096, 0 /* PROT_NONE */, OperatingSystem.IsMacOS() ? 0x1002 : 0x22 /* MAP_PRIVATE | MAP_ANONYMOUS */, -1, 0);
                    EngineLog.Engine($"test native crash: managed-av on thread {NativeCrashes.CurrentThread()} at 0x{page:X}");
                    Write((int*)page);
                    return;
                case "runtime-null":
                    RuntimeNull();
                    return;
                case "blocked":
                    throw new System.IO.FileLoadException($"Could not load file or assembly '{System.IO.Path.Combine(AppContext.BaseDirectory, "OniMoono.Desktop.dll")}'. "
                        + "An Application Control policy has blocked this file. (0x800711C7)");
                case "main":
                    Fault("access-violation");
                    return;
                case "main-stack-overflow":
                    Fault("recursion");
                    return;
                case "hang-recover":
                    Fault(what);
                    if (!NativeCrashes.HangEnded()) EngineLog.Engine("test native crash: the watcher ended no hang episode");
                    return;
                case "hang-twice":
                    // #222: a hang that goes on (its dump), then one that ends the game, which a
                    // session's second hang gets no dump for.
                    Fault("hang-recover");
                    if (!NativeCrashes.HangEnded()) EngineLog.Engine("test native crash: the watcher ended no hang episode");
                    Fault("hang");
                    return;
                case "hang-load":
                    // During a colony load: a hang while the load moves (no dump), then one
                    // whose load stands still (the dump, then the end).
                    Fault("hang-load-moving");
                    if (!NativeCrashes.HangEnded()) EngineLog.Engine("test native crash: the watcher ended no hang episode");
                    Fault(what);
                    return;
                case "sim":
                    SimFault();
                    return;
                case "hang-update":
                    HangingScript.Begin(what);
                    return;
                case "worker":
                    var worker = new Thread(() => Fault("access-violation")) { Name = "Test worker" };
                    worker.Start();
                    worker.Join();
                    return;
                default:
                    Fault(what);
                    return;
            }
        }

        sealed class Cloned
        {
            public object Copy() => MemberwiseClone();
        }

        static Cloned? corrupted;

        /// `runtime-null`: a fault in the runtime's own code on a thread other than the main one,
        /// which the runtime ends the process for from inside its vectored handler ("Fatal error.
        /// Internal CLR error. (0x80131506)"), as a background GC's read through an object whose
        /// method table is null did in play: an object whose method table pointer is zeroed,
        /// cloned on a new managed thread (the runtime's AllocateUninitializedClone reads the
        /// method table at address 0). A GC is no way to it: a Server GC thread's fault is no
        /// fatal error of the runtime's (our handler after it records it), and which thread
        /// marks the object is up to the GC.
        static void RuntimeNull()
        {
            var target = corrupted = new Cloned();
            nint at = *(nint*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref corrupted);
            var cloner = new Thread(() => target.Copy()) { Name = "Test clone" };
            EngineLog.Engine($"test native crash: runtime-null on thread {NativeCrashes.CurrentThread()} (the main thread), the object at 0x{at:X}");
            *(nint*)at = 0;
            cloner.Start();
            cloner.Join();
            EngineLog.Engine("test native crash: runtime-null: the clone did not fault");
        }

        /// `sim`: a fault inside SimDLL itself on the main thread, as a bad message would make one:
        /// SIM_HandleMessage with ModifyCell's id (SimMessages.ModifyCell) and its data at
        /// address 16. Windows only; SimDLL answers nothing until a save has loaded (no sim yet).
        static void SimFault()
        {
            nint simdll = OperatingSystem.IsWindows() ? GetModuleHandleW("SimDLL.dll") : 0;
            if (simdll == 0 || !NativeLibrary.TryGetExport(simdll, "SIM_HandleMessage", out var handle))
            {
                EngineLog.Engine("test native crash: sim: SimDLL is not loaded");
                return;
            }
            var result = ((delegate* unmanaged<int, int, byte*, nint>)handle)(-1252920804, 64, (byte*)16);
            EngineLog.Engine($"test native crash: sim: SIM_HandleMessage returned 0x{result:X} (no save loaded: no sim to fault in)");
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern nint GetModuleHandleW(string name);

        /// The native host's exports, as OniMoono.Host.NativeHost finds them: OniMoonoHost.dll on
        /// Windows (an OniMoono.exe from before the stub exports them itself), else the executable.
        static nint HostExports()
        {
            nint host = OperatingSystem.IsWindows() ? GetModuleHandleW("OniMoonoHost.dll") : 0;
            return host != 0 ? host : NativeLibrary.GetMainProgramHandle();
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static int Touch(int[] array) => array[0];

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void Write(int* at) => *at = 1;

        static void Fault(string what)
        {
            if (!OperatingSystem.IsWindows() && what == "access-violation")
            {
                Strlen(1);
                return;
            }
            if (test == null && NativeLibrary.TryGetExport(HostExports(), "moono_crash_test", out var at))
                test = (delegate* unmanaged<char*, int>)at;
            if (test == null)
            {
                EngineLog.Engine($"test native crash: {(OperatingSystem.IsWindows() ? "OniMoonoHost.dll" : "OniMoono")} has no moono_crash_test");
                return;
            }
            int known;
            fixed (char* name = what) known = test(name);
            if (known == 0) EngineLog.Engine($"test native crash: {what} is not this system's");
        }

        /// Windows: the modules whose unhandled-exception filter was set aside, ours staying first
        /// (crash.c, keep_ours: SimDLL on each SIM_Initialize, a replacement SimDLL), as
        /// "NAME COUNT, ..."; "" when none or not Windows.
        static string SetAside()
        {
            if (!OperatingSystem.IsWindows() || !NativeLibrary.TryGetExport(HostExports(), "moono_crash_set_aside", out var at)) return "";
            var text = new char[1024];
            fixed (char* p = text) ((delegate* unmanaged<char*, int, int>)at)(p, text.Length);
            return new string(text, 0, Math.Max(0, Array.IndexOf(text, '\0')));
        }

        [DllImport("libc", EntryPoint = "strlen")]
        static extern nint Strlen(nint text);

        const uint MemReserve = 0x2000, PageNoAccess = 0x01;

        [DllImport("kernel32.dll")]
        static extern nint VirtualAlloc(nint address, nuint size, uint type, uint protect);

        [DllImport("libc")]
        static extern nint mmap(nint address, nuint length, int protect, int flags, int fd, nint offset);

        const uint SemFailCriticalErrors = 1, SemNoGpFaultErrorBox = 2;

        [DllImport("kernel32.dll")]
        static extern uint SetErrorMode(uint mode);
    }
}
