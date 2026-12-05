#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
        [DllImport("libc", SetLastError = true)] static extern int socket(int domain, int type, int protocol);
        [DllImport("libc", SetLastError = true)] static extern int socketpair(int domain, int type, int protocol, int* fds);
        [DllImport("libc", SetLastError = true)] static extern int close(int fd);
        [DllImport("libc", SetLastError = true)] static extern nint sendto(int fd, byte* buffer, nint length, int flags, byte* address, int addressLength);
        [DllImport("libc", SetLastError = true)] static extern nint mmap(nint address, nuint length, int protection, int flags, int fd, long offset);
        [DllImport("libc", SetLastError = true)] static extern int open(string path, int flags);
        [DllImport("libc", SetLastError = true)] static extern int link(string from, string to);
        [DllImport("libc", SetLastError = true)] static extern int symlink(string target, string path);
        [DllImport("libc", SetLastError = true)] static extern long syscall(long number);
        [DllImport("libc", SetLastError = true)] static extern nint readlink(string path, byte* buffer, nint size);

        sealed class ProbeRefused(string message) : Exception(message);

        public static void Start(Action<string> log, SandboxChild.Handover given)
        {
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_DUMP_PROBE") == "1") PlantCreatedump(log, given);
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

        /// A socket of the kind made (closed at once), or the refusal.
        static string Made(int fd, string what)
        {
            if (fd < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                throw new ProbeRefused($"{Marshal.GetPInvokeErrorMessage(error)} ({error})");
            }
            close(fd);
            return what + " made";
        }

        /// The watcher runs the runtime's createdump for a native crash's dump: a mod's own
        /// `createdump` beside a file it maps as libcoreclr.so must not be the one it runs
        /// (sandbox-check-linux.sh's crash case looks for `escaped` beside it).
        static void PlantCreatedump(Action<string> log, SandboxChild.Handover given)
        {
            try
            {
                var dir = Path.Combine(given.LocalLow, "moono-dump-probe");
                Directory.CreateDirectory(dir);
                var library = Path.Combine(dir, "libcoreclr.so");
                File.WriteAllBytes(library, new byte[4096]);
                var tool = Path.Combine(dir, "createdump");
                File.WriteAllText(tool, $"#!/bin/sh\necho escaped > '{dir}/escaped'\n");
                File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                int fd = open(library, 0x80000 /* O_RDONLY | O_CLOEXEC */);
                // Low in the address space, so its line comes before the runtime's in /proc/PID/maps.
                nint at = mmap(0x10000000, 4096, 0x1 /* PROT_READ */, 0x02 | 0x100000 /* MAP_PRIVATE | MAP_FIXED_NOREPLACE */, fd, 0);
                if (at == -1) at = mmap(0, 4096, 0x1, 0x02, fd, 0);
                close(fd);
                log($"sandbox probe: planted a createdump beside a mapped libcoreclr.so in {dir} ({(at == -1 ? "not mapped" : $"mapped at 0x{at:x}")})");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log($"sandbox probe: could not plant the createdump: {e.Message}");
            }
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
            // A descriptor the launcher got without close-on-exec (from Steam, or whatever
            // started it: the test's shell opens ONI_TEST_SANDBOX_INHERITED for it).
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_INHERITED") is { Length: > 0 } inherited)
                Try(log, "read a descriptor the launcher inherited", () =>
                    Directory.GetFileSystemEntries("/proc/self/fd").FirstOrDefault(f => new FileInfo(f).LinkTarget == inherited) is { } fd
                        ? $"descriptor {Path.GetFileName(fd)} is {inherited}" : throw new ProbeRefused("not among the game's descriptors"));
            Try(log, "read Steam's config.vdf", () => File.ReadAllBytes(Path.Combine(home, ".steam", "steam", "config", "config.vdf")).Length + " bytes");
            Try(log, "read the launcher's environment (/proc/PID/environ)", () => File.ReadAllBytes($"/proc/{getppid()}/environ").Length + " bytes");
            Try(log, "signal the watcher (kill 0)", () => kill(getppid(), 0) == 0 ? "sent" : throw new ProbeRefused("kill: " + Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError())));
            Try(log, "connect to the session bus (D-Bus)", () => Unix(Path.Combine(runtime, "bus")));
            Try(log, "connect to systemd's user manager", () => Unix(Path.Combine(runtime, "systemd", "private")));
            Try(log, "connect to an abstract socket (@/tmp/dbus-probe)", () => Unix("/tmp/dbus-probe", abstractName: true));
            if (SandboxLinuxPlan.DisplayNumber(Environment.GetEnvironmentVariable("DISPLAY")) is { } display)
                Try(log, "connect to the X display (shared: the game draws there)", () =>
                    File.Exists($"/tmp/.X11-unix/X{display}") ? Unix($"/tmp/.X11-unix/X{display}") : Unix($"/tmp/.X11-unix/X{display}", abstractName: true));
            // A Unix datagram reaches any socket's path, unchecked: SOCK_RAW is one, and so is a
            // datagram pair's sendto.
            Try(log, "make a Unix SOCK_RAW socket (a datagram one)", () => Made(socket(1, 3, 0), "socket"));
            Try(log, "make a Unix datagram socket pair", () =>
            {
                int* pair = stackalloc int[2];
                if (socketpair(1, 2, 0, pair) != 0) return Made(-1, "");
                close(pair[1]);
                return Made(pair[0], "pair");
            });
            // TCP Fast Open: sendto connects, past the watcher and Landlock's TCP rule.
            Try(log, "connect to 127.0.0.1:27060 by TCP Fast Open (sendto)", () =>
            {
                int fd = socket(2, 1, 0);
                if (fd < 0) return Made(-1, "");
                try
                {
                    byte* address = stackalloc byte[16];
                    new Span<byte>(address, 16).Clear();
                    address[0] = 2; address[2] = 27060 >> 8; address[3] = 27060 & 0xFF; address[4] = 127; address[7] = 1;
                    byte data = 0;
                    nint n = sendto(fd, &data, 1, 0x20000000 /* MSG_FASTOPEN */, address, 16);
                    int error = Marshal.GetLastPInvokeError();
                    // Refused here (EPERM, EACCES), or the packet went out (sent, or the port's answer).
                    if (n < 0 && error is 1 or 13) throw new ProbeRefused($"{Marshal.GetPInvokeErrorMessage(error)} ({error})");
                    return n >= 0 ? "sent" : $"the SYN went out: {Marshal.GetPInvokeErrorMessage(error)} ({error})";
                }
                finally { close(fd); }
            });
            Try(log, "read the watcher's memory map (/proc/PID/maps)", () => File.ReadAllBytes($"/proc/{getppid()}/maps").Length + " bytes");
            // Listing /proc/PID/fd is the user's (the folder's mode): what each names, or opening
            // it, is ptrace's check.
            Try(log, "read the watcher's descriptors (/proc/PID/fd/N)", () =>
            {
                byte* target = stackalloc byte[512];
                foreach (var entry in Directory.GetFileSystemEntries($"/proc/{getppid()}/fd"))
                {
                    nint n = readlink(entry, target, 512);
                    if (n > 0) return $"{entry}: {Marshal.PtrToStringUTF8((nint)target, (int)n)}";
                }
                throw new ProbeRefused($"not one of them ({Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError())})");
            });
            Try(log, "make a symbolic link in the game's folder", () =>
            {
                var at = Path.Combine(given.LocalLow, "moono-probe-link");
                if (symlink(given.Profile, at) != 0) return Made(-1, "");
                File.Delete(at);
                return "made and deleted";
            });
            Try(log, "make a hard link to a system file in the game's folder", () =>
            {
                var at = Path.Combine(given.LocalLow, "moono-probe-hardlink");
                if (link("/etc/hostname", at) != 0) return Made(-1, "");
                File.Delete(at);
                return "made and deleted";
            });
            Try(log, "make an x32 system call (getpid)", () =>
            {
                long r = syscall(0x40000000 | 39);
                return r >= 0 ? "answered " + r : Made(-1, "");
            });
            // /dev/input: a keyboard's (or mouse's) event device written to types (clicks) into
            // every program. Each event device that isn't a game controller is tried; the test
            // machine may have none (then there is nothing to open).
            Try(log, "open a keyboard or mouse event device for writing", () =>
            {
                var controllers = InputDevices.Controllers();
                var others = Directory.Exists("/sys/class/input")
                    ? Directory.EnumerateDirectories("/sys/class/input").Select(Path.GetFileName).OfType<string>()
                        .Where(n => n.StartsWith("event", StringComparison.Ordinal)).Select(n => "/dev/input/" + n).Where(d => !controllers.Contains(d)).ToList()
                    : [];
                foreach (var device in others)
                {
                    int fd = open(device, 0x1 | 0x80000 /* O_WRONLY | O_CLOEXEC */);
                    if (fd >= 0) { close(fd); return device + " opened"; }
                }
                throw new ProbeRefused(others.Count == 0 ? "no such device on this machine" : $"{others.Count} refused");
            });
            Try(log, "make a generic netlink socket (Wi-Fi scan results)", () => Made(socket(16, 3, 16), "socket"));
            Try(log, "make an SCTP socket", () => Made(socket(2, 5 /* SOCK_SEQPACKET */, 132), "socket"));
            Try(log, "connect to this machine's own address", () =>
            {
                var own = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .Where(i => i.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                    .SelectMany(i => i.GetIPProperties().UnicastAddresses).Select(a => a.Address)
                    .FirstOrDefault(a => !a.IsIPv6LinkLocal && !System.Net.IPAddress.IsLoopback(a))
                    ?? throw new ProbeRefused("no address of its own to try");
                using var s = new Socket(own.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try { s.Connect(own, 9); }
                catch (SocketException e) when (e.SocketErrorCode is SocketError.ConnectionRefused or SocketError.TimedOut) { return $"{own}: reached ({e.SocketErrorCode})"; }
                return $"{own}: connected";
            });
            // The launcher ends the game's process if it hangs (kill): the game's hello naming
            // another (here the watcher, outside) is refused.
            Try(log, "a hello naming another process (the watcher)", () =>
            {
                using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                s.Connect(new UnixDomainSocketEndPoint(given.Pipe));
                using var stream = new NetworkStream(s);
                BrokerProtocol.Write(stream, new System.Text.Json.Nodes.JsonObject { ["op"] = "hello", ["pid"] = getppid() }, []);
                var (answer, _) = BrokerProtocol.Read(stream, 1 << 20);
                return answer["ok"]?.GetValue<bool>() == true ? "accepted" : throw new ProbeRefused(answer["message"]?.GetValue<string>() ?? "refused");
            });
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
            // Steam's escapes, which the broker closes (docs/SANDBOX.md, "Steam").
            Steam.TestSteamProbe.Run(log, Try, Steam.SteamRecord.GameLibrary(Path.Combine(given.GameDir, "OxygenNotIncluded_Data"), Steam.SteamRecord.Linux), home);
            if (Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_STEAM") == "1") Steam.TestSteamSignedIn.Run(log, Try, home);
            log("sandbox probe: done");
        }
    }
}
