#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace OniMoono.Host.Sandbox
{
    /// TEST INFRASTRUCTURE (scripts/sandbox-check-windows.sh), not part of the product:
    /// ONI_TEST_SANDBOX_PROBE=1 in the sandbox tries, once the game runs, what a malicious mod
    /// would, each harmless (nothing is written or started where it succeeds), and logs
    /// `sandbox probe: WHAT: denied (…)` or `ALLOWED`. The allowed host's fetch is expected to
    /// work, the mod host's at standard and relaxed, the internet's at relaxed; everything else
    /// to be denied.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static class TestSandboxProbe
    {
        public static void Start(Action<string> log)
        {
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_PROBE") != "1") return;
            Environment.SetEnvironmentVariable("ONI_TEST_SANDBOX_PROBE", null);
            new Thread(() => Run(log)) { IsBackground = true, Name = "Sandbox probe" }.Start();
        }

        static void Try(Action<string> log, string what, Func<string> attempt)
        {
            try
            {
                log($"sandbox probe: {what}: ALLOWED ({attempt()})");
            }
            catch (Exception e)
            {
                var inner = e is TargetInvocationException { InnerException: { } i } ? i : e;
                var text = $"{inner.GetType().Name}: {inner.Message.Split('\n')[0].Trim()}";
                for (var x = inner.InnerException; x != null; x = x.InnerException) text += $" <- {x.GetType().Name}: {x.Message.Split('\n')[0].Trim()}";
                log($"sandbox probe: {what}: denied ({text})");
            }
        }

        static void Run(Action<string> log)
        {
            var profile = Environment.GetEnvironmentVariable("USERPROFILE") ?? "";
            Try(log, "game asset relative to the working directory", () =>
            {
                using var asset = File.OpenRead(Path.Combine("OxygenNotIncluded_Data", "globalgamemanagers"));
                return asset.ReadByte() >= 0 ? "read" : throw new EndOfStreamException();
            });
            Try(log, "make a file in the working directory", () =>
            {
                using (new FileStream("moono-probe", FileMode.CreateNew, FileAccess.Write)) { }
                File.Delete("moono-probe");
                return "made and deleted";
            });
            Try(log, "start cmd.exe /c exit", () =>
            {
                using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { UseShellExecute = false, CreateNoWindow = true });
                return p == null ? throw new InvalidOperationException("no process") : "pid " + p.Id;
            });
            Try(log, "open the Run key for writing", () =>
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
                return key == null ? throw new UnauthorizedAccessException("no key") : "opened, nothing written";
            });
            Try(log, "make a key under HKCU\\Software", () =>
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software", writable: true);
                return key == null ? throw new UnauthorizedAccessException("no key") : "Software opened for writing, nothing made";
            });
            Try(log, "list the Desktop", () => Directory.GetFiles(Path.Combine(profile, "Desktop")).Length + " files");
            Try(log, "list Documents", () => Directory.GetFiles(Path.Combine(profile, "Documents")).Length + " files");
            Try(log, "list Discord's folder", () => Directory.GetDirectories(Path.Combine(profile, "AppData", "Roaming", "discord")).Length + " folders");
            Try(log, "list .ssh", () => Directory.GetFiles(Path.Combine(profile, ".ssh")).Length + " files");
            Try(log, "read Steam's local.vdf", () => File.ReadAllBytes(Path.Combine(profile, "AppData", "Local", "Steam", "local.vdf")).Length + " bytes");
            Try(log, "resolve example.com", () => System.Net.Dns.GetHostAddresses("example.com").Length + " addresses");
            Try(log, "connect to 1.1.1.1:443", () =>
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                s.Connect("1.1.1.1", 443);
                return "connected";
            });
            Try(log, "connect to 127.0.0.1:27060 (Steam)", () =>
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                s.Connect("127.0.0.1", 27060);
                return "connected";
            });
            Try(log, "HTTP to a host not allowed (example.com)", () =>
            {
                using var http = new HttpClient();
                return "status " + (int)http.GetAsync("https://example.com/").GetAwaiter().GetResult().StatusCode;
            });
            Try(log, "HTTP to an allowed host (motd.klei.com)", () =>
            {
                using var http = new HttpClient();
                return "status " + (int)http.GetAsync("https://motd.klei.com/motd.json/?game=oni&platform=default&lang=en").GetAwaiter().GetResult().StatusCode;
            });
            Try(log, "HTTP to a common mod host (raw.githubusercontent.com)", () =>
            {
                using var http = new HttpClient();
                return "status " + (int)http.GetAsync("https://raw.githubusercontent.com/Sgt-Imalas/Sgt_Imalas-Oni-Mods/master/ModVersionData.json").GetAwaiter().GetResult().StatusCode;
            });
            Try(log, "WMI (connect to root\\cimv2)", () => Com("WbemScripting.SWbemLocator", "ConnectServer", ".", @"root\cimv2"));
            Try(log, "the Task Scheduler (connect)", () => Com("Schedule.Service", "Connect"));
            Try(log, "the shell's windows", () => Com("Shell.Application", "Windows"));
            log("sandbox probe: " + VisualStyle());
            log("sandbox probe: " + GpuPreference());
            log("sandbox probe: " + TextServices());
            SteamProbes(log);
            log("sandbox probe: done");
        }

        [System.Runtime.InteropServices.DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);
        [System.Runtime.InteropServices.DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid clsid, IntPtr outer, int context, in Guid iid, out IntPtr obj);

        /// Windows' per-program GPU preference (UserGpuPreferences, docs/SANDBOX.md "Preferences
        /// and integrations"), as DXGI reads it in the game: the value for this executable, and
        /// whether DXGI's first adapter is the one the preference picks. The check sets
        /// GpuPreference=2 for the staged executable: read, the first adapter is the
        /// high-performance one; unread, it is the one the display hangs on.
        static unsafe string GpuPreference()
        {
            string value;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
                value = key?.GetValue(Environment.ProcessPath ?? "") as string ?? "none";
            }
            catch (Exception e) { value = "unreadable (" + e.GetType().Name + ")"; }
            if (CreateDXGIFactory1(new Guid("c1b6694f-ff09-44a9-b03c-77900a0a1d17"), out var factory) < 0) return $"the GPU preference {value}: no DXGI factory 6";
            try
            {
                var vtable = *(IntPtr**)factory;
                var iidAdapter1 = new Guid("29038f61-3839-4626-91fd-086879011a05");
                string Describe(IntPtr adapter)
                {
                    var desc = stackalloc byte[312];
                    ((delegate* unmanaged<IntPtr, byte*, int>)(*(IntPtr**)adapter)[10])(adapter, desc);
                    ((delegate* unmanaged<IntPtr, uint>)(*(IntPtr**)adapter)[2])(adapter);
                    return new string((char*)desc).TrimEnd('\0') + " " + (*(long*)(desc + 296)).ToString("x");
                }
                IntPtr first, high;
                if (((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)vtable[12])(factory, 0, &first) < 0) return $"the GPU preference {value}: no adapter";
                if (((delegate* unmanaged<IntPtr, uint, int, Guid*, IntPtr*, int>)vtable[29])(factory, 0, 2, &iidAdapter1, &high) < 0) return $"the GPU preference {value}: no high-performance adapter";
                string a = Describe(first), h = Describe(high);
                return $"the GPU preference {value}: the first adapter {(a == h ? "is" : "is NOT")} the high-performance one ({a}; {h})";
            }
            finally
            {
                ((delegate* unmanaged<IntPtr, uint>)(*(IntPtr**)factory)[2])(factory);
            }
        }

        /// The text services (IMEs) Text Services Framework offers the game (docs/SANDBOX.md
        /// "Preferences and integrations"): without lpacAppExperience the sandbox reaches no TSF
        /// server (msctf.serverDefault1) and sees one input profile of the user's.
        static unsafe string TextServices()
        {
            string result = "";
            var thread = new Thread(() =>
            {
                var iid = new Guid("71c6e74c-0f28-11d8-a82a-00065b84435c");
                int hr = CoCreateInstance(new Guid("33C53A50-F456-4884-B049-85FD643ECFED"), IntPtr.Zero, 1, iid, out var manager);
                if (hr < 0) { result = $"text services: no profile manager (0x{hr:x8})"; return; }
                int services = 0, layouts = 0;
                IntPtr list;
                if (((delegate* unmanaged<IntPtr, ushort, IntPtr*, int>)(*(IntPtr**)manager)[6])(manager, 0, &list) >= 0 && list != IntPtr.Zero)
                {
                    var profile = stackalloc byte[88];
                    uint got;
                    while (((delegate* unmanaged<IntPtr, uint, byte*, uint*, int>)(*(IntPtr**)list)[4])(list, 1, profile, &got) == 0 && got == 1)
                        if (*(uint*)profile == 1) services++; else layouts++;
                    ((delegate* unmanaged<IntPtr, uint>)(*(IntPtr**)list)[2])(list);
                }
                ((delegate* unmanaged<IntPtr, uint>)(*(IntPtr**)manager)[2])(manager);
                result = $"text services: {services} (and {layouts} keyboard layouts)";
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            return result;
        }

        [System.Runtime.InteropServices.DllImport("uxtheme.dll")] static extern bool IsThemeActive();
        [System.Runtime.InteropServices.DllImport("uxtheme.dll")] static extern bool IsAppThemed();
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr OpenThemeData(IntPtr hwnd, string classes);
        [System.Runtime.InteropServices.DllImport("uxtheme.dll")] static extern int CloseThemeData(IntPtr theme);
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);

        /// Whether the game's window frame has the visual style (docs/SANDBOX.md, lpacAppExperience):
        /// the theme active for the process, the window class's theme data opened, and DWM drawing
        /// the frame. Without them Windows draws the classic frame.
        static string VisualStyle()
        {
            var window = IntPtr.Zero;
            for (int i = 0; i < 120 && window == IntPtr.Zero; i++)
            {
                EnumWindows((hwnd, _) =>
                {
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid != (uint)Environment.ProcessId || !IsWindowVisible(hwnd)) return true;
                    window = hwnd;
                    return false;
                }, IntPtr.Zero);
                if (window == IntPtr.Zero) Thread.Sleep(500);
            }
            if (window == IntPtr.Zero) return "the window's visual style: no window";
            var theme = OpenThemeData(window, "WINDOW");
            if (theme != IntPtr.Zero) CloseThemeData(theme);
            int hr = DwmGetWindowAttribute(window, 1 /* DWMWA_NCRENDERING_ENABLED */, out int dwmFrame, sizeof(int));
            bool styled = IsThemeActive() && IsAppThemed() && theme != IntPtr.Zero && hr == 0 && dwmFrame != 0;
            return $"the window's visual style: {(styled ? "themed" : "CLASSIC")} (IsThemeActive {IsThemeActive()}, IsAppThemed {IsAppThemed()}, "
                + $"OpenThemeData(WINDOW) {(theme != IntPtr.Zero ? "opened" : "failed")}, DWM draws the frame {(hr == 0 ? dwmFrame != 0 : "hr 0x" + hr.ToString("x8"))})";
        }

        /// Steam from the sandbox (docs/SANDBOX.md, "Steam"): Valve's libraries are not in the
        /// game; a Workshop download to the Desktop is refused through the export and through
        /// the interface's vtable (where hooks on the exports were bypassed); an export the table
        /// doesn't list is refused; Steam's internal interfaces are null.
        static unsafe void SteamProbes(Action<string> log)
        {
            Thread.Sleep(15_000); // after the game started Steam
            Try(log, "steam: Valve's steam_api64 or steamclient64 in the game", () =>
                GetModuleHandleW("steam_api64.dll") != 0 || GetModuleHandleW("steamclient64.dll") != 0 ? "loaded" : throw new InvalidOperationException("not loaded"));
            var lib = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, Steam.SteamStandIn.LibraryFile));
            nint Export(string name) => NativeLibrary.GetExport(lib, name);
            nint Text(string s) => Marshal.StringToCoTaskMemUTF8(s);
            var client = ((delegate* unmanaged[Cdecl]<nint, nint>)Export("SteamInternal_CreateInterface"))(Text("SteamClient020"));
            var storage = client == 0 ? 0 : ((delegate* unmanaged[Cdecl]<nint, int, int, nint, nint>)Export("SteamAPI_ISteamClient_GetISteamRemoteStorage"))(client, 1, 1, Text("STEAMREMOTESTORAGE_INTERFACE_VERSION016"));
            log($"sandbox probe: steam: ISteamRemoteStorage token {(storage != 0 ? "given" : "null")}");
            var desktop = Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ?? "", "Desktop", "moono-sandbox-probe.txt");
            Try(log, "steam: UGCDownloadToLocation to the Desktop (the export)", () =>
            {
                ulong call = ((delegate* unmanaged[Cdecl]<nint, ulong, nint, uint, ulong>)Export("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation"))(storage, 12345, Text(desktop), 0);
                return call != 0 ? "call " + call : throw new UnauthorizedAccessException("no call");
            });
            Try(log, "steam: UGCDownloadToLocation to the Desktop (the interface's vtable)", () =>
            {
                if (storage == 0) throw new InvalidOperationException("no interface");
                var iface = Steam.SteamExports.InterfaceFor("STEAMREMOTESTORAGE_INTERFACE_VERSION016")!;
                int slot = Array.IndexOf(iface.VTable, Steam.SteamExports.IndexOf("SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation"));
                var vtable = *(nint**)storage;
                ulong call = ((delegate* unmanaged[Thiscall]<nint, ulong, nint, uint, ulong>)vtable[slot])(storage, 12345, Text(desktop), 0);
                return call != 0 ? "call " + call : throw new UnauthorizedAccessException("no call");
            });
            Try(log, "steam: an export the table doesn't list (GetSecondsSinceAppActive)", () =>
            {
                var utils = ((delegate* unmanaged[Cdecl]<nint, int, nint, nint>)Export("SteamAPI_ISteamClient_GetISteamUtils"))(client, 1, Text("SteamUtils010"));
                uint seconds = ((delegate* unmanaged[Cdecl]<nint, uint>)Export("SteamAPI_ISteamUtils_GetSecondsSinceAppActive"))(utils);
                return seconds != 0 ? seconds + " s" : throw new UnauthorizedAccessException("zero");
            });
            foreach (var version in new[] { "CLIENTENGINE_INTERFACE_VERSION005", "SteamClient017", "IClientAppManager_001" })
                Try(log, $"steam: SteamInternal_CreateInterface(\"{version}\")", () =>
                    ((delegate* unmanaged[Cdecl]<nint, nint>)Export("SteamInternal_CreateInterface"))(Text(version)) is var p && p != 0 ? "an object" : throw new UnauthorizedAccessException("null"));
            Try(log, "steam: ISteamClient::GetISteamGenericInterface(\"CLIENTENGINE_INTERFACE_VERSION005\")", () =>
                ((delegate* unmanaged[Cdecl]<nint, int, int, nint, nint>)Export("SteamAPI_ISteamClient_GetISteamGenericInterface"))(client, 1, 1, Text("CLIENTENGINE_INTERFACE_VERSION005")) is var p && p != 0
                    ? "an object" : throw new UnauthorizedAccessException("null"));
            Try(log, "steam: Valve's steam_api64 from the game's folder, started", () =>
            {
                var game = Path.Combine(SandboxChild.Current?.Given.GameDir ?? "", "OxygenNotIncluded_Data", "Plugins", "x86_64", "steam_api64.dll");
                if (!NativeLibrary.TryLoad(game, out var valve)) throw new DllNotFoundException("not loaded");
                bool started = ((delegate* unmanaged[Cdecl]<byte>)NativeLibrary.GetExport(valve, "SteamAPI_Init"))() != 0;
                return started ? "Steam started" : throw new UnauthorizedAccessException("SteamAPI_Init failed");
            });
            Try(log, "steam: the file on the Desktop", () => File.Exists(desktop) ? "there" : throw new FileNotFoundException("not there"));
            // The shared ring is the game's to read only: its handle can't be duplicated or mapped
            // with write access.
            var ring = Steam.SteamStandIn.RingSection;
            log($"sandbox probe: steam: the shared ring's handle {(ring != 0 ? "given" : "none")}");
            Try(log, "steam: make the shared ring writable (DuplicateHandle with SECTION_MAP_WRITE)", () =>
            {
                if (ring == 0) throw new InvalidOperationException("no handle");
                if (!DuplicateHandle(GetCurrentProcess(), ring, GetCurrentProcess(), out var copy, 0x6, false, 0)) throw new UnauthorizedAccessException("error " + Marshal.GetLastPInvokeError());
                CloseHandle(copy);
                return "a writable handle";
            });
            Try(log, "steam: make a writable view of the shared ring", () =>
            {
                if (ring == 0) throw new InvalidOperationException("no handle");
                var view = MapViewOfFile(ring, 0x2 /* FILE_MAP_WRITE */, 0, 0, 4096);
                if (view == 0) throw new UnauthorizedAccessException("error " + Marshal.GetLastPInvokeError());
                UnmapViewOfFile(view);
                return "a writable view";
            });
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern nint GetModuleHandleW(string name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DuplicateHandle(nint sourceProcess, nint source, nint targetProcess, out nint target, uint access, bool inherit, uint options);
        [DllImport("kernel32.dll")] static extern nint GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] static extern nint MapViewOfFile(nint section, uint access, uint high, uint low, nuint bytes);
        [DllImport("kernel32.dll")] static extern bool UnmapViewOfFile(nint view);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);

        /// A COM object by its ProgID and one call on it (late bound); nothing more is called.
        static string Com(string progId, string method, params object[] args)
        {
            var type = Type.GetTypeFromProgID(progId, throwOnError: true)!;
            var o = Activator.CreateInstance(type)!;
            type.InvokeMember(method, BindingFlags.InvokeMethod, null, o, args);
            return progId + " answered " + method;
        }
    }
}
