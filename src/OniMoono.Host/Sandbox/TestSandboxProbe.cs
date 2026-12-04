#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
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
            log("sandbox probe: done");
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
