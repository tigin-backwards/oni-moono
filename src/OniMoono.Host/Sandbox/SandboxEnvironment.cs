#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace OniMoono.Host.Sandbox
{
    /// The environment the game starts with in the sandbox (docs/SANDBOX.md, "The launcher"):
    /// the launcher's, but only what Windows, the runtime, Steam and Moono's own settings need. A
    /// token, key or password the player's shell holds (GH_TOKEN, AWS_*, ...) stays out of the
    /// sandbox. Plain .NET.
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

        public static Dictionary<string, string> For(IEnumerable<(string Name, string? Value)> launcher)
        {
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in launcher)
                if (value != null && Passes(name)) env[name] = value;
            return env;
        }
    }
}
