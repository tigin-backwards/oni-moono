#nullable enable
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Sandbox
{
    /// Steam from the sandbox (docs/SANDBOX.md, "Steam"). Steam's client connects by opening
    /// steam.exe and pushing four of its handles into it (DuplicateHandle, which needs
    /// PROCESS_DUP_HANDLE on Steam: full control of Steam, which the sandbox never gets). So,
    /// in steam_api64 and Steam's client libraries, two imports are replaced:
    ///  - OpenProcess: steam_api64's PROCESS_QUERY_INFORMATION (which Steam's integrity label
    ///    refuses a low process) becomes PROCESS_QUERY_LIMITED_INFORMATION; a PROCESS_DUP_HANDLE
    ///    open of steam.exe becomes SYNCHRONIZE | QUERY_LIMITED (what the launcher granted).
    ///  - DuplicateHandle into that steam.exe handle: done by the launcher (`dup`), which holds
    ///    PROCESS_DUP_HANDLE on Steam and pushes only from this process, with the few access
    ///    masks Steam's client asks for.
    /// Nothing depends on a Steam build's addresses: imports by name. When Valve changes the
    /// handshake, Steam doesn't connect and the game runs without it.
    [SupportedOSPlatform("windows")]
    internal static unsafe class SandboxSteam
    {
        static int steamPid;
        static IntPtr steamHandle;
        static Action<string> log = _ => { };

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, int inherit, uint pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern int DuplicateHandle(IntPtr sp, IntPtr sh, IntPtr tp, IntPtr* th, uint access, int inherit, uint options);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern int GetProcessId(IntPtr process);
        [DllImport("kernel32.dll")] static extern void SetLastError(uint error);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll")] static extern int VirtualProtect(IntPtr at, UIntPtr size, uint protect, out uint old);

        /// Before the game's Steam start: steam_api64 (`steamApi`) and Steam's client
        /// (`steamClient`, from Steam's ActiveProcess key) loaded and their imports replaced.
        /// Lines for the log; none of it when the launcher found no Steam (`pid` 0).
        public static void Prepare(string steamApi, string? steamClient, int pid, Action<string> logTo)
        {
            log = logTo;
            steamPid = pid;
            if (pid == 0 || steamClient == null)
            {
                SandboxBlocks.Report("steam", "steam.exe", "Steam isn't running or the launcher could not reach it, so the game runs without Steam", managed: false, toLauncher: true);
                return;
            }
            try
            {
                int n = Patch(NativeLibrary.Load(steamApi), "steam_api64");
                var client = NativeLibrary.Load(steamClient);
                n += Patch(client, "steamclient64");
                n += Patch(GetModuleHandleW("tier0_s64.dll"), "tier0_s64");
                n += Patch(GetModuleHandleW("vstdlib_s64.dll"), "vstdlib_s64");
                log($"sandbox: Steam's client goes through the launcher ({n} imports of steam_api64 and Steam's client libraries replaced)");
            }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or AccessViolationException)
            {
                SandboxBlocks.Report("steam", steamClient, "Steam's client could not be prepared, so the game runs without Steam", managed: false, error: e.Message);
            }
        }

        [UnmanagedCallersOnly]
        static IntPtr HookOpenProcess(uint access, int inherit, uint pid)
        {
            uint use = access == 0x400 ? 0x1000u : access;
            bool steam = pid == (uint)steamPid && (access & 0x40) != 0;
            if (steam) use = SandboxPlan.SteamProcess;
            var handle = OpenProcess(use, inherit, pid);
            if (steam && handle != IntPtr.Zero) steamHandle = handle;
            return handle;
        }

        /// The access masks Steam's client duplicates its handles with (an event's all access,
        /// a pipe's read or write). The launcher allows these alone.
        public static readonly uint[] DupAccess = [0x1F0003, 0x80000000, 0x40000000];

        [UnmanagedCallersOnly]
        static int HookDuplicateHandle(IntPtr sourceProcess, IntPtr source, IntPtr targetProcess, IntPtr* target, uint access, int inherit, uint options)
        {
            if (targetProcess != steamHandle || steamHandle == IntPtr.Zero)
                return DuplicateHandle(sourceProcess, source, targetProcess, target, access, inherit, options);
            if (GetProcessId(sourceProcess) != Environment.ProcessId)
            {
                SetLastError(5);
                return 0;
            }
            try
            {
                var answer = BrokerClient.Call(new JsonObject
                {
                    ["op"] = "dup", ["handle"] = source.ToInt64(), ["access"] = access, ["options"] = options,
                });
                if (answer["ok"]?.GetValue<bool>() == true)
                {
                    *target = (IntPtr)answer["handle"]!.GetValue<long>();
                    return 1;
                }
                SandboxBlocks.Report("steam", "steam.exe", "the launcher refused a handle for Steam: " + (answer["message"]?.GetValue<string>() ?? "?"), managed: false);
                SetLastError((uint)(answer["error-code"]?.GetValue<int>() ?? 5));
                return 0;
            }
            catch (Exception e)
            {
                SandboxBlocks.Report("steam", "steam.exe", "the launcher could not be reached for Steam", managed: false, error: e.Message);
                SetLastError(5);
                return 0;
            }
        }

        /// Replaces the module's imports of OpenProcess and DuplicateHandle; how many.
        static int Patch(IntPtr module, string label)
        {
            if (module == IntPtr.Zero) return 0;
            byte* b = (byte*)module;
            int lfanew = *(int*)(b + 0x3c);
            byte* optional = b + lfanew + 24;
            uint imports = *(uint*)(optional + 112 + 8); // the import directory (PE32+)
            if (imports == 0) return 0;
            int n = 0;
            for (uint* d = (uint*)(b + imports); d[3] != 0; d += 5)
            {
                ulong* names = (ulong*)(b + (d[0] != 0 ? d[0] : d[4]));
                IntPtr* table = (IntPtr*)(b + d[4]);
                for (int k = 0; names[k] != 0; k++)
                {
                    if ((names[k] & 0x8000000000000000UL) != 0) continue;
                    var name = Marshal.PtrToStringAnsi((IntPtr)(b + (uint)names[k] + 2));
                    IntPtr hook = name switch
                    {
                        "OpenProcess" => (IntPtr)(delegate* unmanaged<uint, int, uint, IntPtr>)&HookOpenProcess,
                        "DuplicateHandle" => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr*, uint, int, uint, int>)&HookDuplicateHandle,
                        _ => IntPtr.Zero,
                    };
                    if (hook == IntPtr.Zero) continue;
                    VirtualProtect((IntPtr)(&table[k]), (UIntPtr)8, 0x04, out uint old);
                    table[k] = hook;
                    VirtualProtect((IntPtr)(&table[k]), (UIntPtr)8, old, out _);
                    n++;
                }
            }
            return n;
        }

        public static string PidText => steamPid.ToString(CultureInfo.InvariantCulture);
    }
}
