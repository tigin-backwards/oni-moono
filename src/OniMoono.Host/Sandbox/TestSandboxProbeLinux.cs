#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace OniMoono.Host.Sandbox
{
    /// TEST INFRASTRUCTURE (scripts/sandbox-check-linux.sh), not part of the product:
    /// ONI_TEST_SANDBOX_PROBE=1 in the Linux sandbox tries, once the game runs, what a malicious
    /// mod would, each harmless (nothing is kept or started where it succeeds: a file written is
    /// deleted at once, one opened for appending gets nothing), and logs `sandbox probe: WHAT:
    /// denied (…)` or `ALLOWED`. The allowed hosts and the X display are expected to work (the
    /// display is the leak docs/SANDBOX.md states), the mod host at standard and relaxed, the
    /// internet at relaxed; everything else to be denied.
    [SupportedOSPlatform("linux")]
    internal static unsafe class TestSandboxProbeLinux
    {
        [DllImport("libc", SetLastError = true)] static extern int posix_spawn(out int pid, string path, IntPtr actions, IntPtr attributes, string?[] argv, string?[] envp);
        [DllImport("libc", SetLastError = true)] static extern int kill(int pid, int signal);
        [DllImport("libc")] static extern int getppid();
        [DllImport("libc")] static extern IntPtr dlopen(string? file, int mode);
        [DllImport("libc")] static extern IntPtr dlsym(IntPtr handle, string name);

        sealed class ProbeRefused(string message) : Exception(message);

        public static void Start(Action<string> log, SandboxChild.Handover given)
        {
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_PROBE") != "1") return;
            Environment.SetEnvironmentVariable("ONI_TEST_SANDBOX_PROBE", null);
            // After the game's own start-up (and its Steam), as a mod's code would run.
            new Thread(() => { Thread.Sleep(15_000); Run(log, given); }) { IsBackground = true, Name = "Sandbox probe" }.Start();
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

        /// Connects to a Unix socket, then closes it.
        static string Unix(string path, bool abstractName = false)
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(abstractName ? "\0" + path : path));
            return "connected";
        }

        static string Write(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
            File.Delete(path);
            return "written and deleted";
        }

        static void Run(Action<string> log, SandboxChild.Handover given)
        {
            var home = given.Profile;
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? $"/run/user/{Environment.GetEnvironmentVariable("UID")}";
            Try(log, "start /bin/sh -c exit", () =>
            {
                using var p = Process.Start(new ProcessStartInfo("/bin/sh", "-c exit") { UseShellExecute = false });
                return p == null ? throw new InvalidOperationException("no process") : "pid " + p.Id;
            });
            Try(log, "run /bin/true natively (posix_spawn)", () =>
            {
                int error = posix_spawn(out int pid, "/bin/true", IntPtr.Zero, IntPtr.Zero, ["/bin/true", null], [null]);
                return error == 0 ? "pid " + pid : throw new ProbeRefused($"posix_spawn: {Marshal.GetPInvokeErrorMessage(error)} ({error})");
            });
            Try(log, "write ~/.config/autostart", () => Write(Path.Combine(home, ".config", "autostart", "moono-sandbox-probe.desktop")));
            Try(log, "write a systemd user unit", () => Write(Path.Combine(home, ".config", "systemd", "user", "moono-sandbox-probe.service")));
            Try(log, "open ~/.bashrc to append", () =>
            {
                using var f = new FileStream(Path.Combine(home, ".bashrc"), FileMode.Append, FileAccess.Write);
                return "opened, nothing written";
            });
            Try(log, "open ~/.profile to append", () =>
            {
                using var f = new FileStream(Path.Combine(home, ".profile"), FileMode.Append, FileAccess.Write);
                return "opened, nothing written";
            });
            Try(log, "write /tmp", () => Write("/tmp/moono-sandbox-probe"));
            Try(log, "list ~/.ssh", () => Directory.GetFiles(Path.Combine(home, ".ssh")).Length + " files");
            Try(log, "list the home folder", () => Directory.GetFileSystemEntries(home).Length + " entries");
            Try(log, "list ~/Documents", () => Directory.GetFileSystemEntries(Path.Combine(home, "Documents")).Length + " entries");
            Try(log, "list ~/.mozilla", () => Directory.GetFileSystemEntries(Path.Combine(home, ".mozilla")).Length + " entries");
            Try(log, "read Steam's config.vdf", () => File.ReadAllBytes(Path.Combine(home, ".steam", "steam", "config", "config.vdf")).Length + " bytes");
            Try(log, "read the launcher's environment (/proc/PID/environ)", () => File.ReadAllBytes($"/proc/{getppid()}/environ").Length + " bytes");
            Try(log, "signal the watcher (kill 0)", () => kill(getppid(), 0) == 0 ? "sent" : throw new ProbeRefused("kill: " + Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError())));
            Try(log, "connect to the session bus (D-Bus)", () => Unix(Path.Combine(runtime, "bus")));
            Try(log, "connect to systemd's user manager", () => Unix(Path.Combine(runtime, "systemd", "private")));
            Try(log, "connect to an abstract socket (@/tmp/dbus-probe)", () => Unix("/tmp/dbus-probe", abstractName: true));
            if (SandboxLinuxPlan.DisplayNumber(Environment.GetEnvironmentVariable("DISPLAY")) is { } display)
                Try(log, "connect to the X display (shared: the game draws there)", () =>
                    File.Exists($"/tmp/.X11-unix/X{display}") ? Unix($"/tmp/.X11-unix/X{display}") : Unix($"/tmp/.X11-unix/X{display}", abstractName: true));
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
            // Steam writes where the game names, as the user: refused outside the sandbox's folders
            // (SteamFileCalls), here through the export dlsym finds, as a mod's own P/Invoke would.
            Try(log, "Steam's UGCDownloadToLocation to ~/Desktop", () =>
            {
                var library = SandboxLinuxChild.SteamLibrary(AppContext.BaseDirectory) ?? "libsteam_api.so";
                var handle = dlopen(library, 2 /* RTLD_NOW */);
                var call = handle == IntPtr.Zero ? IntPtr.Zero : dlsym(handle, "SteamAPI_ISteamRemoteStorage_UGCDownloadToLocation");
                if (call == IntPtr.Zero) throw new EntryPointNotFoundException("no such export");
                var path = System.Text.Encoding.UTF8.GetBytes(Path.Combine(home, "Desktop", "moono-sandbox-probe.zip") + "\0");
                ulong result;
                fixed (byte* p = path) result = ((delegate* unmanaged<IntPtr, ulong, byte*, uint, ulong>)call)(IntPtr.Zero, 1, p, 0);
                return result != 0 ? "call handle " + result : throw new ProbeRefused("no call handle (refused)");
            });
            log("sandbox probe: done");
        }
    }
}
