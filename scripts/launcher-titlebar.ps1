# The Moono launcher's title bar on Windows (docs/LAUNCHER.md, "Title bar";
# scripts/check-launcher-windows.sh runs it before launcher-uia.ps1): the window found by its
# process (the one whose command line names RunHome, never by name); its native frame kept and
# its caption given to the client area; WM_NCHITTEST answered at known points (the edges, the
# strip, the three caption buttons, the page); the caption buttons read through UI Automation.
# The pointer is never moved and no key is sent. -Maximize also maximizes it through the system
# menu's command (SC_MAXIMIZE), checks its client area is the monitor's work area, and restores
# it (SC_RESTORE). Off by default: both ask Windows to activate the window, and one such run
# (2026-12-20) changed the foreground window, so only with the user's word and while they don't
# use the desktop. Prints "ok   CHECK" or "FAIL CHECK" for each check; exits 1 on a failure.
# -Shots DIR: the window as PNG (PrintWindow), normal and maximized.
#   powershell -File launcher-titlebar.ps1 -RunHome DIR [-Shots DIR] [-Maximize]
param(
    [Parameter(Mandatory = $true)][string]$RunHome,
    [string]$Shots = '',
    [switch]$Maximize
)
$ErrorActionPreference = 'Stop'
# (An error says where, on stdout: the caller reads only that.)
trap { Write-Host "FAIL $($_.Exception.Message) $($_.InvocationInfo.PositionMessage)"; exit 1 }
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
$AE = [System.Windows.Automation.AutomationElement]
$CT = [System.Windows.Automation.ControlType]
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TB {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int Size; public RECT Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] public static extern IntPtr SendMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern int GetWindowLongW(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint f);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFO i);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    public static int Hit(IntPtr h, int x, int y) { return (int)SendMessageW(h, 0x84, IntPtr.Zero, (IntPtr)((y << 16) | (x & 0xFFFF))); }
}
'@
$script:failed = 0

function Check([string]$name, [bool]$ok, [string]$detail = '') {
    if ($ok) { Write-Host "ok   $name" } else { Write-Host ("FAIL $name" + $(if ($detail) { " ($detail)" } else { '' })); $script:failed++ }
}

function Wait([scriptblock]$cond, [int]$seconds = 10) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) {
        try { if (& $cond) { return $true } } catch { }
        Start-Sleep -Milliseconds 200
    }
    return $false
}

function FindWindow {
    $end = (Get-Date).AddSeconds(60)
    $pattern = '*' + $RunHome + '*'
    while ((Get-Date) -lt $end) {
        $procs = Get-CimInstance Win32_Process -Filter "Name = 'OniMoono.exe'" | Where-Object { $_.CommandLine -like $pattern }
        foreach ($p in $procs) {
            $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, [int]$p.ProcessId)
            $w = $AE::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
            if ($w -and $w.Current.Name -eq 'Moono') { return $w }
        }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

# Client point (pixels) to the screen's, for WM_NCHITTEST.
function Hit($x, $y) {
    $p = New-Object TB+POINT
    $p.X = [int]$x; $p.Y = [int]$y
    [void][TB]::ClientToScreen($script:hwnd, [ref]$p)
    return [TB]::Hit($script:hwnd, $p.X, $p.Y)
}

function Shot([string]$name) {
    if (-not $Shots) { return }
    $r = New-Object TB+RECT
    [void][TB]::GetWindowRect($script:hwnd, [ref]$r)
    $bmp = New-Object System.Drawing.Bitmap ($r.Right - $r.Left), ($r.Bottom - $r.Top)
    $gfx = [System.Drawing.Graphics]::FromImage($bmp)
    $dc = $gfx.GetHdc()
    # PW_RENDERFULLCONTENT: the swap chain's picture too.
    $ok = [TB]::PrintWindow($script:hwnd, $dc, 2)
    $gfx.ReleaseHdc($dc)
    $gfx.Dispose()
    $bmp.Save((Join-Path $Shots "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host "     shot $name.png ($ok)"
}

$window = FindWindow
Check 'the launcher window' ($null -ne $window)
if (-not $window) { exit 1 }
$script:hwnd = [IntPtr]$window.Current.NativeWindowHandle
if ($Shots) { New-Item -ItemType Directory -Force -Path $Shots | Out-Null }
# Its first frames drawn.
Start-Sleep -Seconds 3
$foreground = [TB]::GetForegroundWindow()

# The native frame: WS_CAPTION and WS_THICKFRAME kept; no caption above the client area.
$style = [TB]::GetWindowLongW($hwnd, -16)
Check 'the window keeps its native frame (WS_CAPTION, WS_THICKFRAME, WS_MAXIMIZEBOX)' ((($style -band 0x00C00000) -eq 0x00C00000) -and (($style -band 0x00040000) -ne 0) -and (($style -band 0x00010000) -ne 0)) ('style 0x{0:X8}' -f $style)
$wr = New-Object TB+RECT; [void][TB]::GetWindowRect($hwnd, [ref]$wr)
$cr = New-Object TB+RECT; [void][TB]::GetClientRect($hwnd, [ref]$cr)
$origin = New-Object TB+POINT; [void][TB]::ClientToScreen($hwnd, [ref]$origin)
Check 'the client area starts at the window''s top (the caption is the launcher''s)' ($origin.Y -eq $wr.Top) "client top $($origin.Y), window top $($wr.Top)"
Check 'the frame''s left, right and bottom edges are Windows''' (($origin.X -gt $wr.Left) -and ($origin.X + $cr.Right -lt $wr.Right) -and ($origin.Y + $cr.Bottom -lt $wr.Bottom)) "window $($wr.Left),$($wr.Top)-$($wr.Right),$($wr.Bottom) client $($origin.X),$($origin.Y) $($cr.Right)x$($cr.Bottom)"

$s = [TB]::GetDpiForWindow($hwnd) / 96.0
$w = $cr.Right; $h = $cr.Bottom; $w0 = $w; $h0 = $h
Write-Host "     client ${w}x${h} at scale $s"
$codes = @{ 1 = 'HTCLIENT'; 2 = 'HTCAPTION'; 8 = 'HTMINBUTTON'; 9 = 'HTMAXBUTTON'; 10 = 'HTLEFT'; 11 = 'HTRIGHT'; 12 = 'HTTOP'; 13 = 'HTTOPLEFT'; 14 = 'HTTOPRIGHT'; 15 = 'HTBOTTOM'; 17 = 'HTBOTTOMRIGHT'; 20 = 'HTCLOSE' }
function HitCheck([string]$what, $x, $y, [int]$want) {
    $got = Hit $x $y
    Check "WM_NCHITTEST $what is $($codes[$want])" ($got -eq $want) "got $got ($($codes[$got])) at $([int]$x),$([int]$y)"
}
HitCheck 'on the top edge' ($w / 2) 1 12
HitCheck 'at the top-left corner' 2 1 13
HitCheck 'at the top-right corner' ($w - 2) 1 14
HitCheck 'on the strip' ($w / 2) (16 * $s) 2
HitCheck 'on the strip above the sidebar' (120 * $s) (20 * $s) 2
HitCheck 'on Minimize' ($w - 115 * $s) (16 * $s) 8
HitCheck 'on Maximize' ($w - 69 * $s) (16 * $s) 9
HitCheck 'on Close' ($w - 23 * $s) (16 * $s) 20
HitCheck 'left of Minimize' ($w - 140 * $s) (16 * $s) 2
HitCheck 'below the strip' ($w / 2) (40 * $s) 1
HitCheck 'below Close' ($w - 23 * $s) (40 * $s) 1
HitCheck 'on the left edge' (-3) ($h / 2) 10
HitCheck 'on the right edge' ($w + 3) ($h / 2) 11
HitCheck 'on the bottom edge' ($w / 2) ($h + 3) 15
Shot 'window'

# The caption buttons through UI Automation (AccessKit's nodes).
$buttons = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Button)
foreach ($name in 'Minimize', 'Maximize', 'Close') {
    $script:found = @()
    [void](Wait { $script:found = @($window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttons) | Where-Object { $_.Current.Name -eq $name }); $script:found.Count -gt 0 } 10)
    # (The caption's: at the window's top. A dialog's Close button is lower.)
    $top = @($script:found | Where-Object { $_.Current.BoundingRectangle.Y - $origin.Y -lt 8 })
    $invoke = $null
    $hasInvoke = $top.Count -gt 0 -and $top[0].TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$invoke)
    Check "UI Automation: one $name button at the window's top, with Invoke" (($top.Count -eq 1) -and $hasInvoke) "$($top.Count) found"
    if ($top.Count -gt 0) {
        $b = $top[0].Current.BoundingRectangle
        Write-Host "     $name at $([int]($b.X - $origin.X)),$([int]($b.Y - $origin.Y)) $([int]$b.Width)x$([int]$b.Height)"
    }
}

# Maximized and restored through the system menu's commands.
if (-not $Maximize) {
    Write-Host "skip maximize and restore (-Maximize: they ask Windows to activate the window)"
}
else {
    [void][TB]::PostMessageW($hwnd, 0x112, [IntPtr]0xF030, [IntPtr]0)
    Check 'SC_MAXIMIZE maximizes' (Wait { [TB]::IsZoomed($hwnd) } 5)
    Start-Sleep -Seconds 1
    $mi = New-Object TB+MONITORINFO; $mi.Size = 40
    [void][TB]::GetMonitorInfoW([TB]::MonitorFromWindow($hwnd, 2), [ref]$mi)
    $cr = New-Object TB+RECT; [void][TB]::GetClientRect($hwnd, [ref]$cr)
    $origin = New-Object TB+POINT; [void][TB]::ClientToScreen($hwnd, [ref]$origin)
    $work = $mi.Work
    Check 'maximized, the client area is the work area (nothing off the screen, the taskbar shows)' (($origin.X -eq $work.Left) -and ($origin.Y -eq $work.Top) -and ($cr.Right -eq $work.Right - $work.Left) -and ($cr.Bottom -eq $work.Bottom - $work.Top)) "client $($origin.X),$($origin.Y) $($cr.Right)x$($cr.Bottom), work $($work.Left),$($work.Top)-$($work.Right),$($work.Bottom)"
    $w = $cr.Right
    HitCheck 'maximized, at the screen''s top' ($w / 2) 0 2
    HitCheck 'maximized, on Close at the screen''s corner' ($w - 1) 0 20
    HitCheck 'maximized, on Maximize (Restore)' ($w - 69 * $s) (16 * $s) 9
    Start-Sleep -Milliseconds 500
    Shot 'maximized'
    [void][TB]::PostMessageW($hwnd, 0x112, [IntPtr]0xF120, [IntPtr]0)
    Check 'SC_RESTORE restores' (Wait { -not [TB]::IsZoomed($hwnd) } 5)
    $cr = New-Object TB+RECT; [void][TB]::GetClientRect($hwnd, [ref]$cr)
    Check 'restored, the client area is its size again' (($cr.Right -eq $w0) -and ($cr.Bottom -eq $h0)) "$($cr.Right)x$($cr.Bottom), was ${w0}x${h0}"
    $now = [TB]::GetForegroundWindow()
    Check 'the foreground window is the one before (no focus taken)' ($now -eq $foreground) "the launcher's window has it: $($now -eq $hwnd)"
}
exit $(if ($script:failed -gt 0) { 1 } else { 0 })
