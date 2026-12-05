# The named objects other programs made (scripts/sandbox-check-windows.sh escape, docs/SANDBOX.md):
# the mutexes, events, semaphores and sections in this session's and the global BaseNamedObjects,
# as lines "TYPE PATH" for the test mod to try from inside the sandbox. Reads only.
#   powershell -File sandbox-objects.ps1 -Out LIST
param([string]$Out)
$ErrorActionPreference = 'SilentlyContinue'
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Objects {
  [StructLayout(LayoutKind.Sequential)] struct US { public ushort L, M; public IntPtr B; }
  [StructLayout(LayoutKind.Sequential)] struct OA { public int Len; public IntPtr Root, Name; public uint Attr; public IntPtr Sd, Qos; }
  [DllImport("ntdll.dll")] static extern int NtOpenDirectoryObject(out IntPtr h, uint access, ref OA oa);
  [DllImport("ntdll.dll")] static extern int NtQueryDirectoryObject(IntPtr h, IntPtr buf, int len, bool single, bool restart, ref uint ctx, out int ret);
  [DllImport("ntdll.dll")] static extern int NtClose(IntPtr h);
  public static List<string> In(string name) {
    var list = new List<string>();
    var p = Marshal.StringToHGlobalUni(name);
    var us = new US { L = (ushort)(name.Length*2), M = (ushort)(name.Length*2+2), B = p };
    var up = Marshal.AllocHGlobal(Marshal.SizeOf(us)); Marshal.StructureToPtr(us, up, false);
    var oa = new OA { Len = Marshal.SizeOf(typeof(OA)), Name = up, Attr = 0x40 };
    IntPtr h; if (NtOpenDirectoryObject(out h, 1, ref oa) != 0) return list;
    var buf = Marshal.AllocHGlobal(1 << 20); uint ctx = 0; int ret; bool first = true;
    while (NtQueryDirectoryObject(h, buf, 1 << 20, false, first, ref ctx, out ret) >= 0) {
      first = false; int i = 0;
      while (true) {
        var e = buf + i * 2 * Marshal.SizeOf(typeof(US));
        var n = (US)Marshal.PtrToStructure(e, typeof(US)); var t = (US)Marshal.PtrToStructure(e + Marshal.SizeOf(typeof(US)), typeof(US));
        if (n.B == IntPtr.Zero) break;
        var type = Marshal.PtrToStringUni(t.B, t.L/2);
        if (type == "Mutant" || type == "Event" || type == "Semaphore" || type == "Section") list.Add(type + " " + name + "\\" + Marshal.PtrToStringUni(n.B, n.L/2));
        i++;
      }
    }
    NtClose(h); return list;
  }
}
'@
$session = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
$lines = New-Object System.Collections.Generic.List[string]
foreach ($d in "\Sessions\$session\BaseNamedObjects", '\BaseNamedObjects') { foreach ($l in [Objects]::In($d)) { $lines.Add($l) } }
[System.IO.File]::WriteAllLines($Out, $lines)
"$($lines.Count) named objects listed"
