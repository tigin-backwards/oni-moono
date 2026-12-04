#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OniMoono.Host.Sandbox
{
    /// What the Linux launcher finds before it starts the game (SandboxLinux): the folders, the
    /// environment the game's desktop sockets come from, and the policy's folders.
    internal sealed record SandboxLinuxInputs(SandboxLevel Level, string PlayerDir, string GameDir, string? Workshop, string GameFolder,
        string GameCache, string GameTemp, string Broker, string Home, Func<string, string?> Env, IReadOnlyList<PolicyFolder> PolicyFolders,
        IReadOnlyList<(string Path, bool Write, string Why)> Extra, Func<string, bool> Exists, Func<string, string?> ProgramIn,
        IReadOnlyList<string> Resolvers, string? DotnetRoot, string? SteamRoot);

    /// The Linux sandbox's rules (docs/SANDBOX.md, "Linux"), as lines of "KIND VALUE" for the
    /// native side (sandbox_linux.c), and what the launcher's log says of them. Plain .NET: the
    /// tests check it.
    ///  - `ro` (read), `rw` (read and write), `dev` (a device: read, write and its ioctls): Landlock.
    ///  - `unix`, `abstract`: the sockets the game may connect to (the display, the sound server,
    ///    the launcher's broker); `dns` the name servers relaxed may reach on the local network.
    ///  - `level`, `broker`: the level, the broker's socket (for the watcher's block records).
    internal sealed class SandboxLinuxPlan
    {
        public readonly List<string> Rules = new();
        public readonly List<string> Log = new();
        /// The folders the game may write (Steam's downloads go only there: SteamFileCalls).
        public readonly List<string> Writable = new();
        /// Everything it may read, for Steam's uploads.
        public readonly List<string> Readable = new();

        /// The system's read-only folders: libraries, configuration, drivers, the kernel's views.
        /// None of them holds the user's own files. (`/etc` is the system's; the user's secrets
        /// are in their home, which the sandbox doesn't read.)
        public static readonly string[] SystemFolders =
        [
            "/usr", "/lib", "/lib64", "/lib32", "/bin", "/sbin", "/etc", "/opt", "/sys", "/proc", "/nix/store", "/gnu/store",
            "/run/host", "/run/pressure-vessel", "/var/pressure-vessel", "/run/opengl-driver", "/run/opengl-driver-32", "/run/current-system", "/run/udev",
            "/run/systemd/resolve", "/var/cache/fontconfig", "/var/cache/libx11", "/var/lib/alsa", "/var/lib/dbus/machine-id",
        ];

        /// The devices: the null and random ones, the GPU (DRM, NVIDIA's, WSL's /dev/dxg, Mesa's
        /// udmabuf), sound (ALSA) and game controllers (evdev, hidraw: joysticks have the user's
        /// access, keyboards don't).
        public static readonly string[] Devices =
        [
            "/dev/null", "/dev/zero", "/dev/full", "/dev/random", "/dev/urandom", "/dev/dri", "/dev/dxg", "/dev/udmabuf",
            "/dev/nvidiactl", "/dev/nvidia-modeset", "/dev/nvidia-uvm", "/dev/nvidia-uvm-tools", "/dev/nvidia-caps",
            "/dev/nvidia0", "/dev/nvidia1", "/dev/nvidia2", "/dev/nvidia3", "/dev/snd", "/dev/input",
        ];

        /// The user's own files the game's libraries read, each read only (the game can't change
        /// them, so a mod can't use one to reach another program): the X server's key and
        /// settings, the compose table, the sound server's key and client settings, ALSA's and
        /// Mesa's settings, Vulkan's layers and drivers (how the Steam overlay's and MangoHud's
        /// layers load), MangoHud's settings, NVIDIA's application profiles, and cursor themes.
        public static readonly string[] HomeFiles =
        [
            ".Xauthority", ".Xdefaults", ".Xresources", ".XCompose", ".compose-cache", ".drirc", ".asoundrc", ".config/alsa",
            ".config/pulse", ".pulse-cookie", ".config/vulkan", ".local/share/vulkan", ".config/MangoHud",
            ".nv/nvidia-application-profiles-rc", ".nv/nvidia-application-profiles-rc.d", ".icons", ".local/share/icons",
        ];

        void Add(string kind, string path, string why)
        {
            if (path.Contains('\n') || path.Length == 0) return;
            Rules.Add(kind + " " + path);
            if (why.Length > 0) Log.Add($"sandbox: {kind switch { "ro" => "read", "rw" => "read and write", "dev" => "device", _ => kind }} {path} ({why})");
        }

        public static SandboxLinuxPlan Make(SandboxLinuxInputs i)
        {
            var p = new SandboxLinuxPlan();
            p.Rules.Add("level " + SandboxLevels.Name(i.Level));
            p.Rules.Add("broker " + i.Broker);
            foreach (var folder in SystemFolders) if (i.Exists(folder)) p.Rules.Add("ro " + folder);
            // Thread names (/proc/self/task/N/comm): the game's own process only.
            p.Rules.Add("rw /proc/self");
            foreach (var device in Devices) if (i.Exists(device)) p.Rules.Add("dev " + device);
            p.Add("rw", "/dev/shm", "shared memory: Steam's connection, the sound server's, the runtime's");
            p.Add("ro", i.PlayerDir, "Moono's player");
            p.Readable.Add(i.PlayerDir);
            p.Add("ro", i.GameDir, "the game's files");
            p.Readable.Add(i.GameDir);
            if (i.Workshop != null) { p.Add("ro", i.Workshop, "the Workshop's downloads"); p.Readable.Add(i.Workshop); }
            if (i.DotnetRoot != null) p.Add("ro", i.DotnetRoot, "the .NET runtime this player uses");
            p.Add("rw", i.GameFolder, "saves, mods, settings, Player.log");
            p.Add("rw", i.GameCache, "the game's cache: the shader caches (XDG_CACHE_HOME)");
            p.Add("rw", i.GameTemp, "the game's temporary files (TMPDIR)");
            p.Writable.AddRange([i.GameFolder, i.GameCache, i.GameTemp]);
            foreach (var file in HomeFiles)
            {
                var path = Path.Combine(i.Home, file);
                if (i.Exists(path)) p.Rules.Add("ro " + path);
            }
            if (i.Env("XAUTHORITY") is { Length: > 0 } xauthority && i.Exists(xauthority)) p.Rules.Add("ro " + xauthority);
            // Cursor themes named elsewhere, MangoHud's own settings file.
            foreach (var folder in (i.Env("XCURSOR_PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
                if (folder.StartsWith('/') && i.Exists(folder)) p.Rules.Add("ro " + folder);
            if (i.Env("MANGOHUD_CONFIGFILE") is { Length: > 0 } mangohud && mangohud.StartsWith('/') && i.Exists(mangohud)) p.Rules.Add("ro " + mangohud);
            // Libraries Steam (its overlay) or the player preloads in every process, and the
            // folders the libraries come from (Steam's runtime for native games, LD_LIBRARY_PATH).
            foreach (var preload in (i.Env("LD_PRELOAD") ?? "").Split([' ', ':'], StringSplitOptions.RemoveEmptyEntries))
                if (preload.StartsWith('/') && i.Exists(preload)) p.Add("ro", preload, "LD_PRELOAD");
            foreach (var folder in (i.Env("LD_LIBRARY_PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal))
                if (folder.StartsWith('/') && i.Exists(folder) && !SystemFolders.Any(f => folder == f || folder.StartsWith(f + "/", StringComparison.Ordinal)))
                    p.Add("ro", folder, "LD_LIBRARY_PATH");
            // Steam: its client library, its process id and the overlay's libraries. Its
            // configuration, logins and logs stay out.
            if (i.SteamRoot != null)
            {
                foreach (var part in new[] { "linux64", "linux32", "ubuntu12_64", "ubuntu12_32" })
                    if (i.Exists(Path.Combine(i.SteamRoot, part))) p.Rules.Add("ro " + Path.Combine(i.SteamRoot, part));
                p.Log.Add($"sandbox: read Steam's client libraries in {i.SteamRoot} (linux64, ubuntu12_64 and their 32-bit twins)");
            }
            foreach (var file in new[] { ".steam/steam.pid", ".steam/registry.vdf", ".steam/sdk64", ".steam/sdk32", ".steam/bin64", ".steam/bin32" })
                if (i.Exists(Path.Combine(i.Home, file))) p.Rules.Add("ro " + Path.Combine(i.Home, file));
            foreach (var (path, write, why) in i.Extra)
            {
                p.Add(write ? "rw" : "ro", path, why);
                if (write) p.Writable.Add(path);
            }
            foreach (var folder in i.PolicyFolders)
            {
                if (!SandboxPolicy.IsUnixFullPath(folder.Path))
                {
                    p.Log.Add($"sandbox: refused: the policy's folder {folder.Path} is not a full Linux path");
                    continue;
                }
                bool write = folder.Write;
                if (write && i.ProgramIn(folder.Path) is { } program)
                {
                    write = false;
                    p.Log.Add($"sandbox: the policy's {folder.Path} is shared to read only: it holds a program ({program}), which a mod could change for you to run");
                }
                p.Add(write ? "rw" : "ro", folder.Path, "the policy's");
                if (write) p.Writable.Add(folder.Path);
            }
            p.Readable.AddRange(p.Writable);

            // The display: X11 (its socket and Linux's abstract one) and Wayland.
            if (DisplayNumber(i.Env("DISPLAY")) is { } display)
            {
                p.Add("unix", $"/tmp/.X11-unix/X{display}", "the X display");
                p.Rules.Add($"abstract /tmp/.X11-unix/X{display}");
            }
            if (i.Env("WAYLAND_DISPLAY") is { Length: > 0 } wayland)
            {
                var socket = wayland.StartsWith('/') ? wayland : i.Env("XDG_RUNTIME_DIR") is { Length: > 0 } run ? Path.Combine(run, wayland) : null;
                if (socket != null) p.Add("unix", socket, "the Wayland display");
            }
            // The sound server: PulseAudio's (or PipeWire's for it), named or in the runtime folder.
            foreach (var server in (i.Env("PULSE_SERVER") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (server.StartsWith("unix:/", StringComparison.Ordinal)) p.Add("unix", server[5..], "the sound server (PULSE_SERVER)");
            if (i.Env("XDG_RUNTIME_DIR") is { Length: > 0 } runtime)
            {
                p.Add("unix", Path.Combine(runtime, "pulse", "native"), "the sound server");
                p.Rules.Add("unix " + Path.Combine(runtime, "pipewire-0"));
            }
            p.Add("unix", i.Broker, "the launcher");
            if (i.Level == SandboxLevel.Relaxed)
            {
                // Names: the C library asks nscd or systemd-resolved over their sockets, or the
                // name servers (often on the local machine or network) directly.
                foreach (var socket in new[] { "/var/run/nscd/socket", "/run/nscd/socket", "/run/systemd/resolve/io.systemd.Resolve" }) p.Rules.Add("unix " + socket);
                foreach (var resolver in i.Resolvers) p.Rules.Add("dns " + resolver);
                if (i.Resolvers.Count > 0) p.Log.Add($"sandbox: relaxed: the name servers {string.Join(", ", i.Resolvers)} on port 53");
            }
            return p;
        }

        /// X11's display number from DISPLAY (":0", ":1.0", "unix:2"); null for a remote one.
        public static int? DisplayNumber(string? display)
        {
            if (string.IsNullOrEmpty(display)) return null;
            int colon = display.LastIndexOf(':');
            if (colon < 0) return null;
            var host = display[..colon];
            if (host.Length > 0 && host != "unix") return null;
            var number = display[(colon + 1)..].Split('.')[0];
            return int.TryParse(number, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : null;
        }

        /// The name servers resolv.conf names.
        public static List<string> Resolvers(string? resolvConf)
        {
            var list = new List<string>();
            foreach (var line in (resolvConf ?? "").Split('\n'))
            {
                var words = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (words.Length >= 2 && words[0] == "nameserver" && System.Net.IPAddress.TryParse(words[1].Split('%')[0], out var ip)) list.Add(ip.ToString());
            }
            return list;
        }

        /// The rules as the environment variable's value.
        public string Text => string.Join("\n", Rules) + "\n";
    }

    /// A folder holding a program the player may run (Linux): an executable file, a script, a
    /// desktop entry, a library or a Windows program, in its first 20,000 files.
    internal static class LinuxPrograms
    {
        static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".sh", ".bash", ".desktop", ".so", ".appimage", ".py", ".pl", ".run", ".bin", ".exe", ".dll", ".bat", ".cmd", ".jar" };

        public static string? FirstIn(string folder, int most = 20000)
        {
            try
            {
                int seen = 0;
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
                {
                    if (Extensions.Contains(file.Extension) || (file.UnixFileMode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
                        return file.FullName;
                    if (++seen >= most) return $"more than {most} files, not all checked";
                }
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
