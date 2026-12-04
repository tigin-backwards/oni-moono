#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace OniMoono.Host.Sandbox
{
    /// The game's side of the Linux sandbox, beyond SandboxChild's: what the native side applied
    /// (sandbox_linux.c), and which Steam library to check.
    [SupportedOSPlatform("linux")]
    internal static unsafe class SandboxLinuxChild
    {
        /// The rules the game applied before its runtime started, as the native side tells them.
        public static string Applied()
        {
            if (!NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "moono_sandbox_applied", out var applied))
                return "the sandbox's rules: unknown (this OniMoono has no moono_sandbox_applied)";
            var text = new byte[2048];
            int any;
            fixed (byte* t = text) any = ((delegate* unmanaged<byte*, int, int>)applied)(t, text.Length);
            return any != 0 ? "applied before the runtime started: " + Encoding.UTF8.GetString(text, 0, Math.Max(0, Array.IndexOf(text, (byte)0)))
                : "the sandbox's rules were NOT applied in this process";
        }

        /// The rules are in place, else this process ends: a game handed the sandbox's hand-over
        /// never runs without them (its OniMoono not Moono's own, or the rules lost on the way).
        public static void Enforce()
        {
            if (!NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "moono_sandbox_applied", out var applied) || !AppliedHere(applied))
            {
                Console.Error.WriteLine("[OniMoono] sandbox: the launcher started this game for its sandbox, but the sandbox's rules are not in place; the game does not start without them");
                Environment.Exit(SandboxLinux.FailedStatus);
            }
        }

        static bool AppliedHere(IntPtr applied)
        {
            byte one;
            return ((delegate* unmanaged<byte*, int, int>)applied)(&one, 1) != 0;
        }

        /// The game's libsteam_api.so: a test run's --native-override, else the game's plugin.
        public static string? SteamLibrary(string dataDir)
        {
            if (AssemblyPolicy.NativeOverrides.TryGetValue("steam_api", out var overridden)) return overridden;
            foreach (var candidate in new[] { Path.Combine(dataDir, "Plugins", "x86_64", "libsteam_api.so"), Path.Combine(dataDir, "Plugins", "libsteam_api.so") })
                if (File.Exists(candidate)) return candidate;
            return null;
        }
    }
}
