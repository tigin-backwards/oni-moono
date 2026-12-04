using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using HarmonyLib;
using OniMoono.Engine;

namespace OniMoono.Host
{
    /// ARCHITECTURE §7, "Native crashes". A crash in native code (the GPU driver, SimDLL, a mod's
    /// library) has no managed exception, so the log just stops. Our executable starts a watcher
    /// process before the runtime (Windows: OniMoono.exe, src/OniMoono.NativeHost/crash.c, a second
    /// process; Linux: OniMoono, crash_linux.c, the parent of the game; macOS: crash_mac.c, the
    /// parent of the game it starts again), which writes to Player.log,
    /// once the game has ended without its own exit, the fault the game noted (code or signal,
    /// module+offset, thread, a native stack), the runtime's text and how the process ended, with
    /// a dump beside the log, and then shows the crash window (crash_dialog.cpp,
    /// crash_window_linux.c). This gives it the log's path, the main thread and the personal
    /// folders to hide, what the window shows (Describe), and tells it about the player's own exits.
    internal static unsafe class NativeCrashes
    {
        static delegate* unmanaged<char*, uint, int, char*, int> install;
        static delegate* unmanaged<uint, void> exiting;
        static delegate* unmanaged<char*, int> test;
        static delegate* unmanaged<char*, char*, void> describe;
        /// crash.c's hang_slot_t (Windows; crash_mac.c's on macOS): episodes, state, frame,
        /// reserved, then the line (UTF-8).
        static int* hangSlot;
        static int hangEpisodes;

        /// The crash window, from --crash-dialog: on unless the option says off, or the run has a
        /// run home of its own (a test run) and the option does not say on.
        public static string Dialog(string? option, string? runHome) => option ?? (runHome != null ? "off" : "on");

        /// Called on the main thread once the log is open; returns the log line saying what is
        /// recorded. `scrubber`: the log's (null with --log-paths full). `version`: this build's
        /// release or commit, `dialog`: on or off (Dialog), for the crash window. `testRun`: a run
        /// home of its own, whose watcher removes the helper's registry value it added (Wer).
        public static string Install(string logPath, string dumps, LogScrubber? scrubber, string version, string dialog, bool testRun = false)
        {
            var forced = Environment.GetEnvironmentVariable("ONI_CRASH_DUMPS");
            if (forced is "on" or "off" or "full") dumps = forced;
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
                return "native crashes: recorded on Windows, Linux and macOS only";
            var exe = NativeLibrary.GetMainProgramHandle();
            if (!NativeLibrary.TryGetExport(exe, "moono_crash_install", out var installAt)
                || !NativeLibrary.TryGetExport(exe, "moono_crash_exiting", out var exitingAt)
                || !NativeLibrary.TryGetExport(exe, "moono_crash_test", out var testAt))
            {
                if (OperatingSystem.IsWindows()) return "native crashes: not recorded (this OniMoono.exe is the .NET SDK's apphost)";
                return Environment.GetEnvironmentVariable("DOTNET_DbgEnableMiniDump") == "1"
                    ? $"native crashes: not recorded (this OniMoono is the .NET SDK's apphost); the runtime writes a dump (DOTNET_DbgEnableMiniDump; DOTNET_DbgMiniDumpName {Environment.GetEnvironmentVariable("DOTNET_DbgMiniDumpName") ?? "unset: /tmp"})"
                    : OperatingSystem.IsMacOS() ? "native crashes: not recorded (this OniMoono is the .NET SDK's apphost)"
                    : "native crashes: not recorded (this OniMoono is the .NET SDK's apphost: build.sh found no C compiler)";
            }
            install = (delegate* unmanaged<char*, uint, int, char*, int>)installAt;
            exiting = (delegate* unmanaged<uint, void>)exitingAt;
            test = (delegate* unmanaged<char*, int>)testAt;
            if (NativeLibrary.TryGetExport(exe, "moono_crash_describe", out var describeAt))
                describe = (delegate* unmanaged<char*, char*, void>)describeAt;
            if (NativeLibrary.TryGetExport(exe, "moono_crash_hang_slot", out var hangAt))
                hangSlot = ((delegate* unmanaged<int*>)hangAt)();
            var prefixes = new StringBuilder();
            if (scrubber != null)
                foreach (var (path, replacement) in HiddenFolders())
                    prefixes.Append(path).Append('\0').Append(replacement).Append('\0');
            prefixes.Append('\0');
            int watching;
            fixed (char* log = Path.GetFullPath(logPath), hidden = prefixes.ToString())
                watching = install(log, CurrentThread(), dumps switch { "full" => 2, "off" => 0, _ => 1 }, hidden);
            Describe("version", version);
            Describe("dialog", dialog);
            // Main's return and Environment.Exit; Player.ProcessExit says so itself.
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Exiting(Environment.ExitCode);
            if (Environment.GetEnvironmentVariable("ONI_MOONO_CRASH_WATCH") == "off") return "native crashes: not recorded (ONI_MOONO_CRASH_WATCH=off)";
            if (watching == 0) return "native crashes: not recorded (the watcher process did not start)";
            // Linux: the runtime's createdump writes the dump, as the launcher set it up; macOS: the
            // watcher runs createdump on the game; bit 2, the user's own DOTNET_DbgEnableMiniDump
            // settings.
            var dumpPart = (watching & 2) != 0 ? ", with the dump DOTNET_DbgEnableMiniDump in the environment asks for"
                : dumps switch
                {
                    "full" => ", with a dump of the process's memory beside it (--crash-dumps full)",
                    "off" => OperatingSystem.IsWindows() ? " (no minidump: --crash-dumps off)" : " (no dump: --crash-dumps off; the runtime's crash report only)",
                    _ => OperatingSystem.IsWindows() ? ", with a minidump beside it"
                        : OperatingSystem.IsMacOS() ? ", with a dump beside it (the game's own core)"
                        : ", with a dump beside it (the runtime's createdump)",
                };
            return "native crashes: recorded in this log by a watcher process" + dumpPart
                   + (dumps != "off" ? Wer(exe, testRun) : "")
                   + NoWindow(dialog, Environment.GetEnvironmentVariable("ONI_MOONO_CRASH_DIALOG"));
        }

        /// The start-up line's part on the crash window: why there is none, or nothing when it
        /// shows. ONI_MOONO_CRASH_DIALOG (on, off, inactive) wins over `dialog`, as the watcher's
        /// dialog_wanted has it.
        internal static string NoWindow(string dialog, string? forced) => forced switch
        {
            "off" => "; no crash window (ONI_MOONO_CRASH_DIALOG=off)",
            "on" or "inactive" => "",
            _ => dialog == "off" ? "; no crash window (--crash-dialog off, or a run home of its own; ONI_MOONO_CRASH_DIALOG=on shows it)" : "",
        };

        /// Windows: registers Windows Error Reporting's helper (OniMoonoWer.dll beside the player,
        /// moono_crash_wer in crash.c), through which a fast fail still gets the watcher's dump; a
        /// failure only costs that, and is said in the log line.
        static string Wer(nint exe, bool testRun)
        {
            if (!OperatingSystem.IsWindows() || !NativeLibrary.TryGetExport(exe, "moono_crash_wer", out var werAt)) return "";
            var reason = new char[256];
            int registered;
            fixed (char* folder = AppContext.BaseDirectory, why = reason)
                registered = ((delegate* unmanaged<char*, int, char*, int, int>)werAt)(folder, testRun ? 1 : 0, why, reason.Length);
            return registered != 0 ? "; fast fails too, through Windows Error Reporting"
                : $"; no dump for a fast fail ({new string(reason, 0, Math.Max(0, Array.IndexOf(reason, '\0')))})";
        }

        /// What LogScrubber hides, for the watcher's lines (crash_scrub in crash_common.c): its
        /// folders, and the user name as a path segment (a run whose HOME is not the user's, a
        /// profile on another drive), as a "path" with no slash.
        internal static IEnumerable<(string Path, string Replacement)> HiddenFolders()
        {
            var hidden = new List<(string, string)>(Folders());
            if (LogScrubber.HiddenUserName(Environment.UserName) is { } user) hidden.Add((user, LogScrubber.UserText));
            return hidden;
        }

        static IEnumerable<(string Path, string Replacement)> Folders()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!OperatingSystem.IsWindows())
                return profile.Length > 1 ? [(profile.TrimEnd('/'), LogScrubber.HomeText)] : [];
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var folders = new List<(string, string)>();
            if (documents.Length > 0 && !documents.StartsWith(profile + "\\", StringComparison.OrdinalIgnoreCase))
                folders.Add((documents, LogScrubber.DocumentsText));
            if (profile.Length > 0) folders.Add((profile, LogScrubber.ProfileText));
            // The temp folder can name the profile by its short form (C:\Users\ADMINI~1).
            const string tempTail = @"\AppData\Local\Temp\";
            string temp = Path.GetTempPath();
            if (temp.EndsWith(tempTail, StringComparison.OrdinalIgnoreCase) && !temp.StartsWith(profile + "\\", StringComparison.OrdinalIgnoreCase))
                folders.Add((temp[..^tempTail.Length], LogScrubber.ProfileText));
            return folders;
        }

        /// A fact for the crash window (moono_crash_describe in crash.c): version, build, language,
        /// mods, gpu, window, dialog, save. Nothing without the watcher.
        public static void Describe(string key, string value)
        {
            if (describe == null) return;
            fixed (char* k = key, v = value) describe(k, v);
        }

        /// What the crash window says of the game, once its main menu is up (the language and the
        /// mods are known by then; a change of language restarts the game): the game's build, its
        /// language's code and the number of enabled mods. Read by reflection, as the host has no
        /// reference to the game's assemblies; anything missing is left out. Also the save the
        /// crash zip takes: the file SaveLoader.Load reads (before it reads it, so a crash while
        /// loading has it) and the file SaveLoader.Save writes (after), as the game's own
        /// KCrashReporter.MOST_RECENT_SAVEFILE.
        public static void DescribeGame()
        {
            if (describe == null) return;
            var harmony = new Harmony("OniMoono.Host.NativeCrashes");
            var mainMenu = AccessTools.TypeByName("MainMenu");
            var spawn = mainMenu != null ? AccessTools.Method(mainMenu, "OnPrefabInit") : null;
            if (spawn != null) harmony.Patch(spawn, postfix: new HarmonyMethod(typeof(NativeCrashes), nameof(GameDescribed)));
            var saveLoader = AccessTools.TypeByName("SaveLoader");
            var load = saveLoader != null ? AccessTools.Method(saveLoader, "Load", [typeof(string)]) : null;
            var save = saveLoader != null ? AccessTools.Method(saveLoader, "Save", [typeof(string), typeof(bool), typeof(bool)]) : null;
            if (load != null) harmony.Patch(load, prefix: new HarmonyMethod(typeof(NativeCrashes), nameof(SaveUsed)));
            if (save != null) harmony.Patch(save, postfix: new HarmonyMethod(typeof(NativeCrashes), nameof(SaveUsed)));
        }

        static void SaveUsed(string filename)
        {
            try
            {
                if (!string.IsNullOrEmpty(filename)) Describe("save", Path.GetFullPath(filename));
            }
            catch (Exception e)
            {
                EngineLog.Engine($"native crashes: the save's path for the crash zip could not be given: {e.GetType().Name}: {e.Message}");
            }
        }

        static void GameDescribed()
        {
            try
            {
                if (AccessTools.TypeByName("KleiVersion")?.GetField("ChangeList")?.GetValue(null) is { } build)
                    Describe("build", Convert.ToString(build, System.Globalization.CultureInfo.InvariantCulture) ?? "");
                var locale = AccessTools.Method(AccessTools.TypeByName("Localization"), "GetLocale")?.Invoke(null, null);
                var code = locale != null ? AccessTools.Property(locale.GetType(), "Code")?.GetValue(locale) as string : null;
                Describe("language", string.IsNullOrEmpty(code) ? "en" : code);
                var global = AccessTools.Property(AccessTools.TypeByName("Global"), "Instance")?.GetValue(null);
                var manager = global != null ? AccessTools.Field(global.GetType(), "modManager")?.GetValue(global) : null;
                if (manager != null && AccessTools.Field(manager.GetType(), "mods")?.GetValue(manager) is System.Collections.IEnumerable mods)
                {
                    int enabled = 0;
                    foreach (var mod in mods)
                        if (AccessTools.Method(mod.GetType(), "IsEnabledForActiveDlc")?.Invoke(mod, null) is true) enabled++;
                    Describe("mods", enabled.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            catch (Exception e)
            {
                EngineLog.Engine($"native crashes: the game's facts for the crash window could not be read: {e.GetType().Name}: {e.Message}");
            }
        }

        /// Once a frame, after it (Player.Run): the frame for the watcher's hang record, and the
        /// watcher's line once a hang it saw is over (ARCHITECTURE §7, "Hangs"). The watcher may
        /// not write the log while the game runs, so the game does. One store and one load.
        public static void Frame(int frame)
        {
            if (hangSlot == null) return;
            Volatile.Write(ref hangSlot[2], frame);
            if (Volatile.Read(ref hangSlot[0]) != hangEpisodes) LogHang();
        }

        static void LogHang()
        {
            hangEpisodes = Volatile.Read(ref hangSlot[0]);
            EngineLog.Engine(Marshal.PtrToStringUTF8((nint)(hangSlot + 4)) ?? "hang: (no record)");
        }

        /// The player's own exit, with its exit code: not reported as a crash.
        public static void Exiting(int code)
        {
            if (exiting != null) exiting((uint)code);
        }

        /// --test-native-crash WHERE, once the log is open: a crash on purpose, for the checks
        /// (scripts/check-native-crash.sh). `main` and `worker` fault in native code called from
        /// managed code (the main thread; a managed thread), `thread` and `stack-overflow` on a
        /// native thread (`thread-async` without waiting for it: the main thread goes on), `main-stack-overflow` a native recursion called from the main thread, `sim` a fault inside SimDLL (SimFault), `fastfail`, `heap`, `gs`, `abort` and `terminate` as named
        /// (`fastfail-reported`, `gs` and `abort` with Windows Error Reporting on, as in play), `earlier-fault` a
        /// stack overflow a native thread handles, then TerminateProcess with 0xC0000005,
        /// `failfast` is Environment.FailFast; `managed-null` is a null reference the runtime turns
        /// into a NullReferenceException that is caught, and the run goes on; `managed-av` a write
        /// from managed code to a page with no access above the first 64 KB, an
        /// AccessViolationException the runtime ends the process for ("Fatal error.", as in
        /// oni-moono-crashes#4), its thread and address logged first; `blocked` is the
        /// FileLoadException .NET throws when Windows' application control (Smart App Control)
        /// refuses a player assembly (#135), uncaught, as the crash window tells apart. On Linux and macOS `main` and
        /// `worker` fault in libc (strlen of address 1), `heap` is a double free glibc finds, and
        /// `exit` (_exit(3) in native code) and `kill9` (SIGKILL) are Linux's and macOS's; on
        /// macOS `fastfail` is a trap instruction (SIGTRAP), `heap` a double free libmalloc finds,
        /// and `hang`, `hang-recover` and `hang-later` stop the main run loop as below, ended by
        /// SIGKILL as Force Quit ends a game that does not answer; `fastfail`, `gs`,
        /// `terminate`, `hang` (a window that stops answering, then an end with 0xCFFFFFFF, as
        /// Windows' "Close the program"), `hang-recover` (a window that stops answering for
        /// 9 s and goes on) and `hang-later` (that, then an end with 0xCFFFFFFF 12 s later) are Windows'.
        public static void Test(string what)
        {
            EngineLog.Engine($"test native crash: {what}");
            if (SetAside() is { Length: > 0 } aside) EngineLog.Engine($"test native crash: crash filters set aside, ours first: {aside}");
            // The save the crash zip takes, as SaveLoader would give it (no save loads in a test).
            if (Environment.GetEnvironmentVariable("ONI_MOONO_TEST_SAVE") is { Length: > 0 } testSave) Describe("save", Path.GetFullPath(testSave));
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
                    EngineLog.Engine($"test native crash: managed-av on thread {CurrentThread()} at 0x{page:X}");
                    Write((int*)page);
                    return;
                case "blocked":
                    throw new System.IO.FileLoadException($"Could not load file or assembly '{System.IO.Path.Combine(AppContext.BaseDirectory, "Brutal.Vulkan.dll")}'. "
                        + "An Application Control policy has blocked this file. (0x800711C7)");
                case "main":
                    Fault("access-violation");
                    return;
                case "main-stack-overflow":
                    Fault("recursion");
                    return;
                case "hang-recover":
                    Fault(what);
                    if (hangSlot != null && Volatile.Read(ref hangSlot[0]) != hangEpisodes) LogHang();
                    else EngineLog.Engine("test native crash: the watcher ended no hang episode");
                    return;
                case "sim":
                    SimFault();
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
            if (test == null)
            {
                EngineLog.Engine($"test native crash: {(OperatingSystem.IsWindows() ? "OniMoono.exe" : "OniMoono")} has no moono_crash_test");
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
            if (!OperatingSystem.IsWindows() || !NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "moono_crash_set_aside", out var at)) return "";
            var text = new char[1024];
            fixed (char* p = text) ((delegate* unmanaged<char*, int, int>)at)(p, text.Length);
            return new string(text, 0, Math.Max(0, Array.IndexOf(text, '\0')));
        }

        static uint CurrentThread()
        {
            if (OperatingSystem.IsWindows()) return GetCurrentThreadId();
            if (!OperatingSystem.IsMacOS()) return (uint)gettid();
            // As crash_mac.c and createdump name threads: pthread_threadid_np's.
            ulong id = 0;
            pthread_threadid_np(0, &id);
            return (uint)id;
        }

        [DllImport("libc")]
        static extern int gettid();

        [DllImport("libc")]
        static extern int pthread_threadid_np(nint thread, ulong* id);

        [DllImport("libc", EntryPoint = "strlen")]
        static extern nint Strlen(nint text);

        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();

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
