#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Sandbox
{
    /// TEST INFRASTRUCTURE (tools/SandboxAudit, scripts/sandbox-audit-windows.sh), not part of
    /// the product: ONI_TEST_SANDBOX_AUDIT=DLL|OUT|DELAY loads the audit DLL into the game, first
    /// thing, in the sandbox and (with ONI_TEST_SANDBOX_AUDIT_OFF=1) outside it: it traces the
    /// game's refused opens and, DELAY seconds after the window shows, reads the preferences and
    /// integrations, all into OUT. The sandbox's launcher never loads it.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static unsafe class TestSandboxAudit
    {
        public static void Load(bool inSandbox)
        {
            var value = Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_AUDIT");
            if (string.IsNullOrEmpty(value) || !inSandbox && Environment.GetEnvironmentVariable("ONI_TEST_SANDBOX_AUDIT_OFF") != "1") return;
            var parts = value.Split('|');
            if (parts.Length < 2 || !File.Exists(parts[0])) return;
            int delay = parts.Length > 2 && int.TryParse(parts[2], out int d) ? d : 20;
            var start = (delegate* unmanaged<char*, int, void>)NativeLibrary.GetExport(NativeLibrary.Load(parts[0]), "AuditStart");
            fixed (char* p = parts[1] + "\0") start(p, delay);
        }
    }
}
