#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace OniMoono.Host.Sandbox
{
    /// The environment the game starts with in the sandbox (docs/SANDBOX.md, "The launcher";
    /// docs/SANDBOX-MACOS.md; docs/SANDBOX-LINUX.md): the launcher's, but only what the system, the
    /// runtime, Steam and Moono's own settings need. A token, key or password the player's shell
    /// holds (GH_TOKEN, AWS_*, ...) stays out of the sandbox. Plain .NET.
    internal static class SandboxEnvironment
    {
        /// Windows' own variables, which programs and the runtime read.
        static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
        {
            "ALLUSERSPROFILE", "APPDATA", "CommonProgramFiles", "CommonProgramFiles(x86)", "CommonProgramW6432", "COMPUTERNAME", "ComSpec",
            "DriverData", "HOMEDRIVE", "HOMEPATH", "LOCALAPPDATA", "NUMBER_OF_PROCESSORS", "OS", "Path", "PATHEXT",
            "PROCESSOR_ARCHITECTURE", "PROCESSOR_IDENTIFIER", "PROCESSOR_LEVEL", "PROCESSOR_REVISION", "ProgramData", "ProgramFiles",
            "ProgramFiles(x86)", "ProgramW6432", "PUBLIC", "SystemDrive", "SystemRoot", "TEMP", "TMP", "USERDOMAIN", "USERNAME",
            "USERPROFILE", "windir",
        };

        /// Moono's and the game's settings (ONI_*), the runtime's (DOTNET_, COMPlus_), Steam's for a
        /// game it starts (SteamAppId, SteamGameId, ...), and the graphics drivers' and layers'.
        static readonly string[] Prefixes = ["ONI_", "DOTNET_", "COMPlus_", "Steam", "SDL_", "VK_", "DXVK_", "MESA_", "__GL_", "UNITY_"];

        /// Steam's variables that name the account: left out too.
        static readonly HashSet<string> Left = new(StringComparer.OrdinalIgnoreCase) { "SteamUser", "SteamAppUser" };

        public static bool Passes(string name) =>
            !Left.Contains(name) && (Names.Contains(name) || Prefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)));

        /// Linux's: the session's, the locale's, the display's and the sound server's, the C
        /// library's and the runtime's (LD_LIBRARY_PATH: Steam's runtime; LD_PRELOAD: its
        /// overlay), Steam's and pressure-vessel's, the graphics drivers' and layers' (MangoHud's
        /// among them), the input method's (XMODIFIERS), and where the system's certificates are
        /// (SSL_CERT_*: NixOS may have none where OpenSSL looks by default, and HTTPS then fails).
        /// Not the session bus's, ssh-agent's or the keyring's addresses, which the sandbox doesn't share.
        static readonly HashSet<string> LinuxNames = new(StringComparer.Ordinal)
        {
            "HOME", "USER", "LOGNAME", "PATH", "SHELL", "LANG", "LANGUAGE", "TZ", "TERM", "DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY",
            "XMODIFIERS", "PULSE_SERVER", "PULSE_COOKIE", "PULSE_SINK", "LD_LIBRARY_PATH", "LD_PRELOAD", "DRI_PRIME", "MANGOHUD",
            "MANGOHUD_CONFIG", "MANGOHUD_CONFIGFILE", "ENABLE_VKBASALT", "container",
            "SSL_CERT_FILE", "SSL_CERT_DIR", "NIX_SSL_CERT_FILE",
        };

        static readonly string[] LinuxPrefixes =
        [
            "ONI_", "DOTNET_", "COMPlus_", "Steam", "STEAM_", "SDL_", "VK_", "DXVK_", "MESA_", "__GL_", "__GLX_", "__NV_", "__EGL_", "UNITY_",
            "LC_", "XDG_", "XCURSOR_", "PIPEWIRE_", "PRESSURE_VESSEL_", "SRT_", "LIBGL_", "GALLIUM_", "RADV_", "AMD_", "ANV_", "NVK_",
        ];

        public static bool PassesOnLinux(string name) =>
            !Left.Contains(name) && (LinuxNames.Contains(name) || LinuxPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)));

        public static Dictionary<string, string> ForLinux(IEnumerable<(string Name, string? Value)> launcher)
        {
            var env = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, value) in launcher)
                if (value != null && PassesOnLinux(name)) env[name] = value;
            return env;
        }

        /// macOS's own variables that programs, Cocoa and the runtime read (the runtime's culture
        /// from LANG and LC_*).
        static readonly HashSet<string> MacNames = new(StringComparer.Ordinal)
        {
            "HOME", "USER", "LOGNAME", "SHELL", "PATH", "TMPDIR", "LANG", "TZ", "__CF_USER_TEXT_ENCODING",
        };

        /// As Prefixes, and the locale's LC_ variables, the overlay's Vulkan layer switch and Metal's own (MTL_HUD_ENABLED).
        static readonly string[] MacPrefixes = ["LC_", "ENABLE_VK_LAYER_VALVE_", "MTL_"];

        /// No library injection: DYLD_*, nor Steam's copy of it (STEAM_DYLD_INSERT_LIBRARIES, its
        /// overlay and loader, set for a game it starts), which the Steam prefix would pass.
        public static bool PassesOnMac(string name) =>
            !Left.Contains(name) && !name.Contains("DYLD_", StringComparison.Ordinal) && (MacNames.Contains(name) || MacPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal))
                                     || Prefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)));

        /// The game's environment on macOS: the launcher's, filtered by PassesOnMac.
        public static Dictionary<string, string> ForMac(IEnumerable<(string Name, string? Value)> launcher)
        {
            var env = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, value) in launcher)
                if (value != null && PassesOnMac(name)) env[name] = value;
            return env;
        }

        public static Dictionary<string, string> For(IEnumerable<(string Name, string? Value)> launcher)
        {
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in launcher)
                if (value != null && Passes(name)) env[name] = value;
            return env;
        }
    }
}
