# What Moono's sandbox could reach outside itself (scripts/sandbox-check-windows.sh survey,
# docs/SANDBOX.md): the named pipes, the \RPC Control ALPC ports, the COM classes run out of
# process whose launch and access permissions let the LPAC container in (ALL RESTRICTED APPLICATION
# PACKAGES, or a capability SID it holds), and the Windows Runtime classes served by a service.
# Writes the list the test mod tries from inside ("pipe NAME", "alpc NAME", "com CLSID", "winrt
# CLASS"; COM and WinRT only those a service serves, so trying them starts no program) to -Out, and
# the permissions found to -Report. Reads only.
#   powershell -File sandbox-survey.ps1 -Out LIST -Report REPORT
param([string]$Out, [string]$Report)
$ErrorActionPreference = 'SilentlyContinue'
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Survey {
  [StructLayout(LayoutKind.Sequential)] struct US { public ushort L, M; public IntPtr B; }
  [StructLayout(LayoutKind.Sequential)] struct OA { public int Len; public IntPtr Root, Name; public uint Attr; public IntPtr Sd, Qos; }
  [DllImport("ntdll.dll")] static extern int NtOpenDirectoryObject(out IntPtr h, uint access, ref OA oa);
  [DllImport("ntdll.dll")] static extern int NtQueryDirectoryObject(IntPtr h, IntPtr buf, int len, bool single, bool restart, ref uint ctx, out int ret);
  [DllImport("ntdll.dll")] static extern int NtClose(IntPtr h);
  [DllImport("kernelbase.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool DeriveCapabilitySidsFromName(string n, out IntPtr g, out int gc, out IntPtr c, out int cc);
  [DllImport("advapi32.dll", CharSet=CharSet.Unicode)] static extern bool ConvertSidToStringSidW(IntPtr sid, out IntPtr s);
  public static List<string> Ports() {
    var list = new List<string>();
    var name = @"\RPC Control"; var p = Marshal.StringToHGlobalUni(name);
    var us = new US { L = (ushort)(name.Length*2), M = (ushort)(name.Length*2+2), B = p };
    var up = Marshal.AllocHGlobal(Marshal.SizeOf(us)); Marshal.StructureToPtr(us, up, false);
    var oa = new OA { Len = Marshal.SizeOf(typeof(OA)), Name = up, Attr = 0x40 };
    IntPtr h; if (NtOpenDirectoryObject(out h, 1, ref oa) != 0) return list;
    var buf = Marshal.AllocHGlobal(1 << 20); uint ctx = 0; int ret;
    bool first = true;
    while (NtQueryDirectoryObject(h, buf, 1 << 20, false, first, ref ctx, out ret) >= 0) {
      first = false; int i = 0;
      while (true) {
        var e = buf + i * 2 * Marshal.SizeOf(typeof(US));
        var n = (US)Marshal.PtrToStructure(e, typeof(US)); var t = (US)Marshal.PtrToStructure(e + Marshal.SizeOf(typeof(US)), typeof(US));
        if (n.B == IntPtr.Zero) break;
        if (Marshal.PtrToStringUni(t.B, t.L/2) == "ALPC Port") list.Add(Marshal.PtrToStringUni(n.B, n.L/2));
        i++;
      }
    }
    NtClose(h); return list;
  }
  public static string Cap(string name) {
    IntPtr g, c; int gc, cc;
    if (!DeriveCapabilitySidsFromName(name, out g, out gc, out c, out cc) || cc < 1) return null;
    IntPtr s; ConvertSidToStringSidW(Marshal.ReadIntPtr(c), out s); return Marshal.PtrToStringUni(s);
  }
}
'@
$lines = New-Object System.Collections.Generic.List[string]
$found = New-Object System.Collections.Generic.List[string]
foreach ($p in [System.IO.Directory]::GetFiles('\\.\pipe\')) { $lines.Add('pipe ' + $p.Substring(9)) }
foreach ($a in [Survey]::Ports()) { $lines.Add('alpc ' + $a) }
# The SIDs the container's token holds (besides its own package SID): ALL RESTRICTED APPLICATION
# PACKAGES and the capabilities of every level.
$sids = @{ 'S-1-15-2-2' = 'ALL RESTRICTED APPLICATION PACKAGES' }
foreach ($c in 'registryRead','lpacCom','lpacMedia','lpacServicesManagement','lpacAppExperience','internetClient','lpacIdentityServices') { $s = [Survey]::Cap($c); if ($s) { $sids[$s] = $c } }
function Grants($bytes) {
  if (-not $bytes) { return $null }
  $sd = New-Object System.Security.AccessControl.RawSecurityDescriptor ([byte[]]$bytes), 0
  $hit = @()
  foreach ($ace in $sd.DiscretionaryAcl) { if ($ace.AceType -eq 'AccessAllowed' -and $sids.ContainsKey($ace.SecurityIdentifier.Value)) { $hit += ($sids[$ace.SecurityIdentifier.Value] + ' 0x' + $ace.AccessMask.ToString('x')) } }
  return ,$hit
}
$ole = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Ole'
$defLaunch = Grants $ole.DefaultLaunchPermission; $defAccess = Grants $ole.DefaultAccessPermission
$found.Add("machine default launch: " + ($defLaunch -join ', ') + "; default access: " + ($defAccess -join ', '))
$found.Add("machine limits: launch " + ((Grants $ole.MachineLaunchRestriction) -join ', ') + "; access " + ((Grants $ole.MachineAccessRestriction) -join ', '))
$appids = @{}
foreach ($k in Get-ChildItem 'Registry::HKEY_CLASSES_ROOT\AppID') {
  $v = Get-ItemProperty $k.PSPath
  $l = if ($v.LaunchPermission) { Grants $v.LaunchPermission } else { $defLaunch }
  $x = if ($v.AccessPermission) { Grants $v.AccessPermission } else { $defAccess }
  if ($l.Count -gt 0 -and $x.Count -gt 0) { $appids[$k.PSChildName.ToUpper()] = @{ Launch = $l; Access = $x; Service = $v.LocalService; RunAs = $v.RunAs } }
}
foreach ($k in Get-ChildItem 'Registry::HKEY_CLASSES_ROOT\CLSID') {
  $app = (Get-ItemProperty $k.PSPath).AppID
  if (-not $app) { continue }
  $a = $appids[$app.ToUpper()]
  if (-not $a) { continue }
  $server = (Get-ItemProperty ($k.PSPath + '\LocalServer32')).'(default)'
  if (-not $a.Service -and -not $server) { continue }
  $name = (Get-ItemProperty $k.PSPath).'(default)'
  $found.Add("com " + $k.PSChildName + " '" + $name + "' appid " + $app + $(if ($a.Service) { " service " + $a.Service } else { " server " + $server }) + $(if ($a.RunAs) { " runas " + $a.RunAs } else { "" }) + " launch [" + ($a.Launch -join ', ') + "] access [" + ($a.Access -join ', ') + "]")
  if ($a.Service) { $lines.Add('com ' + $k.PSChildName) }
}
# WinRT: out-of-process activatable classes and their servers' permissions.
$servers = @{}
foreach ($k in Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\WindowsRuntime\Server') {
  $v = Get-ItemProperty $k.PSPath
  if ($v.Permissions) { $sdl = (New-Object System.Security.AccessControl.RawSecurityDescriptor ([byte[]]$v.Permissions), 0).GetSddlForm('Access'); if ($sdl -match 'S-1-15-2-2|AC\)') { $found.Add('winrt-server ' + $k.PSChildName + ' ' + $sdl) } }
  $servers[$k.PSChildName] = @{ Exe = $v.ExePath; Service = $v.ServiceName; Identity = $v.Identity; IdentityType = $v.IdentityType; Grants = (Grants $v.Permissions) }
}
foreach ($k in Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\WindowsRuntime\ActivatableClassId') {
  $v = Get-ItemProperty $k.PSPath
  if ($v.ActivationType -ne 1) { continue }
  $srv = $servers[$v.Server]
  $g = if ($v.Permissions) { Grants $v.Permissions } elseif ($srv) { $srv.Grants } else { $null }
  if ($srv.Service) { $lines.Add('winrt ' + $k.PSChildName) }
  if (-not $g -or $g.Count -eq 0) { continue }
  $found.Add("winrt " + $k.PSChildName + " server " + $v.Server + $(if ($srv.Service) { " service " + $srv.Service } else { " exe " + $srv.Exe }) + " identity " + $srv.IdentityType + " grants [" + ($g -join ', ') + "]")
}
[System.IO.File]::WriteAllLines($Out, $lines)
[System.IO.File]::WriteAllLines($Report, $found)
"survey: " + $lines.Count + " entries"
