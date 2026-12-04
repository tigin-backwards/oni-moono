#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OniMoono.Host.Sandbox
{
    /// The sandbox's refusals that a mod's native code meets, on Windows (docs/SANDBOX.md, "The
    /// block log"): a mod's own P/Invoke of Windows, or a DLL it ships, refused by Windows with no
    /// exception for SandboxBlocks to see. OniMoono.exe's hooks (sandbox_blocks.c) see a few of those
    /// calls, refused, and call Seen; it tells the ones a mod made, through SandboxBlocks.Report
    /// (its limiter, its attribution, its record to the launcher).
    ///
    /// The hooks only look: the call goes to Windows unchanged, and its result and last error come
    /// back unchanged. Telling is best-effort (a mod in the process can go around it); the refusal
    /// is Windows'.
    [SupportedOSPlatform("windows")]
    internal static unsafe class NativeBlocks
    {
        /// sandbox_blocks.c's functions, by number: their name and the kind of refusal.
        internal static readonly (string Name, string Kind)[] Api =
        [
            ("CreateProcessW", "process"), ("CreateProcessA", "process"), ("WinExec", "process"), ("ShellExecuteExW", "process"), ("ShellExecuteW", "process"),
            ("CreateFileW", "file"), ("CreateFileA", "file"), ("connect", "network"), ("CoCreateInstance", "com"), ("RegOpenKeyExW", "registry"),
            ("RegCreateKeyExW", "registry"), ("WinHttpSendRequest", "network"), ("InternetOpenUrlW", "network"), ("HttpSendRequestW", "network"),
            ("socket", "network"), ("WSASocketW", "network"),
        ];

        /// What the hooks see, for the log line.
        internal const string Hooked = "CreateProcess, WinExec, ShellExecute(Ex), CreateFile, socket, WSASocket, connect, CoCreateInstance, RegOpenKeyEx, RegCreateKeyEx, WinHttpSendRequest, InternetOpenUrl, HttpSendRequest";

        /// Once the block reports are set up (SandboxChild.Install), before any mod loads. Returns
        /// the log line.
        public static string Install(string modsFolder, bool directNetwork)
        {
            var exe = NativeLibrary.GetMainProgramHandle();
            if (!NativeLibrary.TryGetExport(exe, "moono_sandbox_blocks_install", out var at))
                return "sandbox: refusals of mods' native code not told (this OniMoono.exe is the .NET SDK's apphost)";
            var timer = Stopwatch.StartNew();
            int hooked;
            fixed (char* mods = Path.GetFullPath(modsFolder))
                hooked = ((delegate* unmanaged<char*, int, delegate* unmanaged<int, char*, uint, char*, nuint, void>, int>)at)(mods, directNetwork ? 1 : 0, &Seen);
            if (hooked <= 0)
                return $"sandbox: refusals of mods' native code not told (the runtime's imports were not found: {hooked})";
            return $"sandbox: refusals of mods' native code told ({Hooked}; a mod's P/Invoke or a DLL from the mods folder), best-effort; {hooked} runtime imports in {timer.Elapsed.TotalMilliseconds:0.0} ms";
        }

        /// A string as the hooks give it, up to its end or `most` characters (sandbox_blocks.c's
        /// TARGET_MOST and PATH_MOST, its buffers' sizes).
        static string Text(char* s, int most)
        {
            if (s == null) return "";
            int n = 0;
            while (n < most && s[n] != '\0') n++;
            return new string(s, 0, n);
        }

        /// One refused call (sandbox_blocks.c's seen): `module` the mods-folder DLL that called, or
        /// null for a caller in no module, whose managed caller must be a mod's (frame 0).
        [UnmanagedCallersOnly]
        static void Seen(int api, char* target, uint error, char* module, nuint offset)
        {
            try
            {
                if (api < 0 || api >= Api.Length) return;
                var (name, kind) = Api[api];
                var text = Text(target, 1024);
                var errorText = kind == "com" ? $"0x{error:x8}" : $"error {error}: {Marshal.GetPInvokeErrorMessage((int)error)}";
                // An HTTP call's URL: its host is the target, as the broker's refusals name it.
                if ((name is "WinHttpSendRequest" or "InternetOpenUrlW" or "HttpSendRequestW") && Uri.TryCreate(text, UriKind.Absolute, out var url))
                    text = url.Host;
                if (module != null)
                {
                    var path = Text(module, 520);
                    var frame = new BlockFrame($"{Path.GetFileName(path)}+0x{offset:x}", Path.GetFileName(path), path);
                    SandboxBlocks.Report(kind, text, $"{name} from native code", frames: [frame], error: errorText);
                    return;
                }
                var frames = SandboxBlocks.CurrentFrames(0);
                // The runtime's stub for the P/Invoke, when it shows: the caller is the frame after it.
                while (frames.Count > 0 && frames[0].Method.StartsWith("ILStubClass.", StringComparison.Ordinal)) frames.RemoveAt(0);
                // A P/Invoke of a mod's own: its assembly's frame first. .NET's own calls (File,
                // Socket, RegistryKey) are told as their exceptions are thrown (SandboxBlocks).
                if (SandboxBlocks.FirstModFrame(frames, SandboxBlocks.ModsFolder, SandboxBlocks.OwnFolders) != 0) return;
                SandboxBlocks.Report(kind, text, $"{name} through a P/Invoke", frames: frames, error: errorText);
            }
            catch (Exception)
            {
                // Never into the native caller: telling must not change the call.
            }
        }
    }
}
