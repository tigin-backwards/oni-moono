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
        IReadOnlyList<string> Resolvers, string? DotnetRoot, IReadOnlyList<string>? Controllers = null, string? SoundFilter = null,
        IReadOnlyList<string>? Own = null);

    /// The Linux sandbox's rules (docs/SANDBOX.md, "Linux"), as lines of "KIND VALUE" for the
    /// native side (sandbox_linux.c), and what the launcher's log says of them. Plain .NET: the
    /// tests check it.
    ///  - `ro` (read), `rw` (read and write), `dev` (a device: read, write and its ioctls), `list`
    ///    (a folder's names, none of its files): Landlock.
    ///  - `unix`, `abstract`: the sockets the game may connect to (the display, the launcher's
    ///    broker and sound filter); `dns` the name servers relaxed may reach on the local network.
    ///  - `level`, `broker`: the level, the broker's socket (for the watcher's block records).
    ///  - `sysv`: System V IPC allowed (no sound server: ALSA's dmix needs it).
    internal sealed class SandboxLinuxPlan
    {
        public readonly List<string> Rules = new();
        public readonly List<string> Log = new();
        /// The PulseAudio server the game's sound goes to through the launcher's filter, if any.
        public string? SoundServer;
        /// The launcher's filter's socket, the game's PULSE_SERVER, when there is a server.
        public string? SoundFilter;
        /// The folders the game may write (Steam's downloads go only there: the broker's checks).
        public readonly List<string> Writable = new();
        /// Everything it may read (Steam uploads only from there).
        public readonly List<string> Readable = new();

        /// The system's read-only folders: libraries, configuration, drivers, the kernel's views.
        /// None of them holds the user's own files. (`/etc` is the system's; the user's secrets
        /// are in their home, which the sandbox doesn't read.) `/.host-etc` is the system's own
        /// `/etc` in NixOS's Steam environment, whose `/etc` links into it (the certificates, the
        /// name servers, the user list).
        public static readonly string[] SystemFolders =
        [
            "/usr", "/lib", "/lib64", "/lib32", "/bin", "/sbin", "/etc", "/.host-etc", "/opt", "/sys", "/proc", "/nix/store", "/gnu/store",
            "/run/host", "/run/pressure-vessel", "/var/pressure-vessel", "/run/opengl-driver", "/run/opengl-driver-32", "/run/current-system", "/run/udev",
            "/run/systemd/resolve", "/var/cache/fontconfig", "/var/cache/libx11", "/var/lib/alsa", "/var/lib/dbus/machine-id",
        ];

        /// The devices: the null and random ones, the GPU (DRM, NVIDIA's, WSL's /dev/dxg, Mesa's
        /// udmabuf) and sound (ALSA). Game controllers are /dev/input's joysticks and gamepads
        /// alone (InputDevices), never a keyboard or a mouse; hidraw isn't shared.
        public static readonly string[] Devices =
        [
            "/dev/null", "/dev/zero", "/dev/full", "/dev/random", "/dev/urandom", "/dev/dri", "/dev/dxg", "/dev/udmabuf",
            "/dev/nvidiactl", "/dev/nvidia-modeset", "/dev/nvidia-uvm", "/dev/nvidia-uvm-tools", "/dev/nvidia-caps",
            "/dev/nvidia0", "/dev/nvidia1", "/dev/nvidia2", "/dev/nvidia3", "/dev/snd",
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
            // Game controllers: /dev/input's names (to find them), and each controller's event
            // and joystick devices, read and write (rumble). A keyboard's or mouse's device written
            // to types and clicks into every program (Wayland's too), and read is a key logger:
            // never shared, whatever the user may open. A controller plugged in later is seen at
            // the next start (Landlock's rules are made once).
            if (i.Exists("/dev/input")) p.Rules.Add("list /dev/input");
            foreach (var controller in i.Controllers ?? []) p.Add("dev", controller, "a game controller");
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
            // Libraries the player preloads in every process (not Steam's overlay, which the
            // launcher leaves out: it has no Steam to talk to in the sandbox), and the folders the
            // libraries come from (Steam's runtime for native games, LD_LIBRARY_PATH).
            foreach (var preload in Preloads(i.Env("LD_PRELOAD")))
                if (preload.StartsWith('/') && i.Exists(preload)) p.Add("ro", preload, "LD_PRELOAD");
            foreach (var folder in (i.Env("LD_LIBRARY_PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal))
                if (folder.StartsWith('/') && i.Exists(folder) && !SystemFolders.Any(f => folder == f || folder.StartsWith(f + "/", StringComparison.Ordinal)))
                    p.Add("ro", folder, "LD_LIBRARY_PATH");
            // Nothing of Steam's: its client runs in the launcher's broker, outside the sandbox
            // (docs/SANDBOX.md, "Steam"), so no client library, shared memory or steam.pid here.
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
                // Moono's own folders are never written: Landlock's rules only allow, so no folder
                // below a shared one can be left out, and the whole folder is shared to read.
                if (write && OwnFolders.Overlap(folder.Path, i.Own ?? [], ignoreCase: false) is { } own)
                {
                    write = false;
                    p.Log.Add(OwnFolders.Line(folder.Path, own, carvedOut: false));
                }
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
            // The sound server: PulseAudio's (or PipeWire's for it), named or in the runtime
            // folder, through the launcher's filter (SandboxSoundFilter), never its own sockets:
            // any client of PulseAudio, pipewire-pulse or PipeWire can have the server load a
            // library it names. PipeWire's own (pipewire-0) isn't shared at all. A PULSE_SERVER
            // that is set is the only place looked, as PulseAudio's clients do: one naming no
            // server (the test players' mute) leaves the game without sound, not on the
            // runtime folder's server.
            var pulse = new List<string>();
            var named = (i.Env("PULSE_SERVER") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var server in named)
                if (server.StartsWith("unix:/", StringComparison.Ordinal)) pulse.Add(server[5..]);
            string? pipewire = null;
            if (i.Env("XDG_RUNTIME_DIR") is { Length: > 0 } runtime)
            {
                if (named.Length == 0) pulse.Add(Path.Combine(runtime, "pulse", "native"));
                pipewire = Path.Combine(runtime, "pipewire-0");
            }
            p.SoundServer = pulse.FirstOrDefault(i.Exists);
            if (p.SoundServer == null && named.Length > 0)
                p.Log.Add($"sandbox: sound: PULSE_SERVER ({string.Join(' ', named)}) names no server the game can reach, so the game has no sound");
            if (p.SoundServer != null && i.SoundFilter != null)
            {
                p.SoundFilter = i.SoundFilter;
                p.Add("unix", i.SoundFilter, $"the sound server {p.SoundServer}, through the launcher's filter: playback only");
                p.Log.Add($"sandbox: sound: the game plays through the launcher's filter to {p.SoundServer}; refused: loading modules, recording, the sample cache, the server's settings and other programs' streams");
            }
            else if (p.SoundServer == null && pipewire != null && i.Exists(pipewire))
                p.Log.Add($"sandbox: sound: no PulseAudio server (PulseAudio, or PipeWire's pipewire-pulse), so the game has no sound; PipeWire's own socket ({pipewire}) isn't shared, as a client can have PipeWire load a library");
            // System V IPC (shared memory, semaphores, message queues) reaches every object of the
            // user's programs whose ID the game finds (an X client's MIT-SHM image, ALSA dmix's
            // buffer and locks): refused (sandbox_linux.c), unless no sound server is there, when
            // the game's sound goes through ALSA, whose dmix shares its buffer that way.
            if (p.SoundServer == null && (pipewire == null || !i.Exists(pipewire)))
            {
                p.Rules.Add("sysv alsa");
                p.Log.Add("sandbox: System V IPC allowed: no sound server, so the game's sound goes through ALSA's dmix, which needs it");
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

        /// LD_PRELOAD's libraries but Steam's overlay (gameoverlayrenderer.so), for the game.
        public static List<string> Preloads(string? preload) =>
            (preload ?? "").Split([' ', ':'], StringSplitOptions.RemoveEmptyEntries)
                .Where(l => !Path.GetFileName(l).Equals("gameoverlayrenderer.so", StringComparison.Ordinal)).ToList();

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

    /// /dev/input's game controllers (Linux): an event device whose capabilities (sysfs) are a
    /// joystick's or gamepad's, and the joystick devices (joydev) of those. Never one with a
    /// keyboard's keys, a mouse's buttons or relative axes, or a touchpad's, tablet's or
    /// touchscreen's tools: those type and click into other programs when written to.
    internal static class InputDevices
    {
        public static List<string> Controllers(string sysInput = "/sys/class/input", string dev = "/dev/input")
        {
            var found = new List<string>();
            try
            {
                foreach (var entry in Directory.EnumerateDirectories(sysInput).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal))
                {
                    if (!entry.StartsWith("event", StringComparison.Ordinal) && !entry.StartsWith("js", StringComparison.Ordinal)) continue;
                    var caps = Path.Combine(sysInput, entry, "device", "capabilities");
                    string Read(string name)
                    {
                        try { return File.ReadAllText(Path.Combine(caps, name)); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
                    }
                    if (IsController(Read("key"), Read("abs"), Read("rel")) && File.Exists(Path.Combine(dev, entry))) found.Add(Path.Combine(dev, entry));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return found;
        }

        /// Whether capabilities `key`, `abs` and `rel` (sysfs bitmaps: hexadecimal words, the
        /// highest first) are a game controller's: a joystick's or gamepad's buttons (BTN_JOYSTICK
        /// 0x120 to BTN_GAMEPAD's 0x13f), or the X and Y axes; and nothing of a keyboard's (keys
        /// 1 to 0xff), a mouse's (0x110 to 0x11f, relative axes) or a pointer's tools (0x140 to
        /// 0x14f: pens, touch).
        public static bool IsController(string key, string abs, string rel)
        {
            var k = Bits(key);
            if (Bits(rel).Count > 0) return false;
            if (k.Any(b => b is >= 1 and <= 0xFF or >= 0x110 and <= 0x11F or >= 0x140 and <= 0x14F)) return false;
            var a = Bits(abs);
            return k.Any(b => b is >= 0x120 and <= 0x13F) || (a.Contains(0) && a.Contains(1));
        }

        static HashSet<int> Bits(string bitmap)
        {
            var set = new HashSet<int>();
            var words = bitmap.Split([' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
            for (int w = 0; w < words.Length; w++)
            {
                if (!ulong.TryParse(words[w], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value)) continue;
                int at = (words.Length - 1 - w) * 64;
                for (int b = 0; b < 64; b++) if ((value >> b & 1) != 0) set.Add(at + b);
            }
            return set;
        }
    }
}
