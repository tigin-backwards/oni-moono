#!/usr/bin/env bash
# The smooth camera's smoothness on Windows (docs/tweaks/smooth-camera.md, "Smoothness while
# moving"): the sandboxed game, full screen 2560x1440 on monitor 2 without the focus, muted, no
# dialog, the offline Steam double, the save SAVE (a fixture name; use a late-game colony) unpaused
# at speed 3 with the game capped at FPS (15 by default). The launcher's window is sent, by posted
# messages (no focus, no pointer move), 40 s of pan keys W, A, S, D (each held 0.7 s with a
# keyboard's auto-repeat), a left click, right clicks, and right drags of 160 px whose pointer
# moves every 8 ms as a real mouse's do. Then a summary of the 5 s motion windows: coverage, late
# pictures, worst snap and glide. VIDEO=1 records 9 s of the window from 9 s into the pans
# (ffmpeg's ddagrab, E:\oni-tools\ffmpeg; Desktop Duplication makes DWM compose the pictures
# while it runs). NOSANDBOX=1: the game outside the sandbox, which ignores input posted to its
# window, so the same cycle comes from the game's input script (--input) at frame boundaries,
# the drag's pointer moving each frame, with --smooth-camera-raw-input off. RAW=1: outside the
# sandbox with raw input steering; the test hooks play pan keys and wheel turns between frames
# as WM_INPUT's records, through the same decoding, with the game's window counted as the
# foreground one (ONI_TEST_CAMERA_INPUT), no pointer buttons. Every run writes the camera trace
# (ONI_TEST_CAMERA_TRACE) and ends with scripts/camera-smoothness.py's report: the view's error
# against an ideal path, jitter, held refreshes, jank and key latency at each display refresh.
# Output in $RUNQ_OUT (runq's job folder).
# STALLS=1: a blocking collection every 5 s of the cycle.
# CASES=1 (the sandbox only): in place of the cycle, odd cases one after another, named in pans.log
# (a steady pan, a long one into the world's edge and back, changing speed and pausing during a
# pan, a pan started paused, zooming during a pan, switching asteroids, the camera's Home key, the
# pause menu opened and closed with a key held, last the window losing the focus with a key held); the
# summary then has a row per case.
# FLY=X,Y,SIZE: the camera flies there before the pans (the --input fly), to pan over a place of the
# colony (lights, say) in place of where the save left it. KEYS=ad: the cycle is A and D alone, each
# held 0.5 s, without the pointer's clicks and drags, so the view stays around there.
# OVERLAY=KEY: the overlay that key opens (F6 liquid, F7 gas, F9 germs, shift+F2 automation, shift+F3
# conveyor) before the pans.
# POINTER=0: the display thread reads the system's pointer, as a player's does. By default, in the
# sandbox, it reads the pointer and buttons the launcher's window took from the posted messages
# (ONI_TEST_CAMERA_POINTER), so it follows a posted drag between game frames as it follows a real
# one; with the system's, which never moves or presses, it saw no drag at all.
# A loaded machine's uneven timing (the test hooks' TestCameraLoad; each SEED:MIN-MAX[:SPIKE%[:SMIN-SMAX[:FROM[:HITCH%:HMIN-HMAX]]]]
# in ms, seeded so a run repeats): JITTER= each game frame lasts a time drawn from it (e.g.
# 7:45-85:3:150-300:640, with FPS=0: 12 to 22 fps and a spike of 150-300 ms in 3 % of frames;
# with FPS=60, 21:0-0:3:30-80:700:0.2:150-250: 60 fps with a 30-80 ms frame in 3 % of frames and a
# 150-250 ms hitch in 0.2 %);
# HANDOVER_DELAY= each picture reaches the launcher that much after its pose was read (e.g.
# 7:0-25:5:40-120); INPUT_DELAY= the launcher's window thread takes a key, button or wheel event that late (e.g.
# 7:0-30:5:50-150). BURN=N: N busy loops at normal priority (separate PowerShell jobs of this run)
# during the cycle, a real CPU load.
# FPS=0: no cap (the game's own pacing, vsync by default). SMOOTH=off: the smooth camera off, for
# a comparison (the summary then has the frame rate only). MARGIN=off|normal|wide: the smooth
# camera's margin (--smooth-camera-margin; normal by default).
#   SAVE=NAME [FPS=15] [SMOOTH=off] [VIDEO=1] [POINTER=0] [FLY=X,Y,SIZE] [OVERLAY=KEY] [NOSANDBOX=1 | RAW=1] [STALLS=1] [CASES=1] [JITTER=SPEC] [HANDOVER_DELAY=SPEC] [INPUT_DELAY=SPEC] [BURN=N] [MARGIN=off|normal|wide] scripts/smooth-camera-pans.sh
#   scripts/smooth-camera-pans.sh --summary Player.log...   (the summary of earlier runs)
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
summary() {
    python3 -I - "$@" <<'PY'
import os, re, sys, statistics
def med(v): return statistics.median(v) if v else float("nan")
def num(line, name, default=0.0):
    m = re.search(name + r" (-?[0-9.]+)", line)
    return float(m.group(1)) if m else default
for path in sys.argv[1:]:
    t = open(path, errors="replace").read()
    cov, late, snap, glide, steps, jolts, rev = [], [], [], [], [], [], []
    bursts = []
    for l in t.splitlines():
        if "smooth camera: motion, last" in l:
            m = re.search(r"moving ([0-9.]+) s, refreshes (\d+), missed (\d+), coverage ([0-9.]+) %", l)
            if m and float(m.group(1)) > 1:
                cov.append(float(m.group(4)))
                snap.append(num(l, "snap max"))
                glide.append(num(l, "glide max"))
                steps.append(num(l, "speed step max"))
                jolts.append(num(l, "jolts"))
                rev.append(num(l, "reversals"))
        elif "smooth camera: motion burst:" in l and " from " in l:
            bursts.append(l)
        elif "smooth camera: native display, last" in l:
            m, mv = re.search(r"(\d+) moved pictures a refresh late", l), re.search(r"(\d+) pictures, (\d+) moved", l)
            if m and mv and int(mv.group(2)) > 200: late.append(int(m.group(1)))
    speed = re.findall(r"game speed \(over.*?\): speed (\d)", t)
    rates = [int(a) / float(b) for a, b in re.findall(r"game speed \(over (\d+) frames, ([0-9.]+) s\)", t)][1:]
    flips = len(re.findall(r"the wait for queued frames turned", t))
    print(f"{path}: speed {speed[-1] if speed else '?'}, {len(cov)} windows of motion; "
          f"coverage median {med(cov):.1f} % [{min(cov, default=0):.1f}-{max(cov, default=0):.1f}]; "
          f"late pictures per 5 s median {med(late)} [{min(late, default=0)}-{max(late, default=0)}]; "
          f"worst snap {max(snap, default=0):.1f} px; glides up to {max(glide, default=0):.0f} px; "
          f"speed steps up to {max(steps, default=0):.1f} px, jolts {sum(jolts):.0f}, reversals {sum(rev):.0f}; "
          f"game fps {', '.join(f'{r:.0f}' for r in rates) or '?'}; queued-frame wait flips {flips}")
    # With CASES=1, the bursts that started in each case of pans.log (QPC seconds, as the bursts').
    pans = os.path.join(os.path.dirname(path), "pans.log")
    if not os.path.exists(pans): continue
    cases, current = [], None
    for l in open(pans, errors="replace"):
        m = re.match(r"([0-9.]+) case (\S+)", l)
        if not m: continue
        if m.group(2) == "end" and current: cases.append((current[0], current[1], float(m.group(1)) + 1.5)); current = None
        elif m.group(2) != "end": current = (m.group(2), float(m.group(1)))
    if not cases: continue
    print(f"  {'case':12} bursts coverage  snap max  glides (max)  step mean/max  jolts  reversals  steer max")
    for name, a, b in cases:
        mine = [l for l in bursts if a <= num(l, "from") < b]
        if not mine: print(f"  {name:12} none"); continue
        ref = sum(num(l, "refreshes") for l in mine); miss = sum(num(l, "missed") for l in mine)
        n = sum(num(l, "speed steps", 0) or 0 for l in mine)
        print(f"  {name:12} {len(mine):6} {100 * (ref - miss) / max(ref, 1):7.1f} % {max(num(l, 'snap max') for l in mine):7.1f} px "
              f"{sum(num(l, 'glides') for l in mine):5.0f} ({max(num(l, 'glide max') for l in mine):5.0f} px) "
              f"{med([num(l, 'speed step mean') for l in mine]):6.2f}/{max(num(l, 'speed step max') for l in mine):5.1f} px "
              f"{sum(num(l, 'jolts') for l in mine):6.0f} {sum(num(l, 'reversals') for l in mine):10.0f} "
              f"{max(num(l, 'steer max') for l in mine):7.1f} ms")
PY
    # The camera trace's smoothness at each refresh (scripts/camera-smoothness.py), when the run left one.
    local log dir
    for log in "$@"; do
        dir="$(dirname "$log")"
        [ -f "$dir/camera-trace.txt" ] || grep -q 'camera trace: G' "$log" || continue
        python3 "$here/camera-smoothness.py" --trace "$dir/camera-trace.txt" --log "$log" \
            ${dir:+--pans "$dir/pans.log"} || true
    done
}
if [ "${1:-}" = --summary ]; then shift; summary "$@"; exit; fi
root="$(cd "$(dirname "$0")/.." && pwd)"
source "$root/scripts/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind windows --label "smooth-camera-pans" --env SAVE --env FPS --env SMOOTH --env VIDEO --env NOSANDBOX --env RAW --env STALLS --env CASES --env FLY --env KEYS --env POINTER --env OVERLAY --env JITTER --env HANDOVER_DELAY --env INPUT_DELAY --env BURN --env MARGIN -- "$root/scripts/smooth-camera-pans.sh" "$@"
[ -f "$root/out/win/host/OniMoono.exe" ] || { echo "no out/win/host (scripts/build-windows.sh)"; exit 1; }
cd /mnt/c
win_temp="$(win_echo TEMP)"
stage_win="${ONI_WIN_STAGE:-$win_temp\\oni-smooth-camera-pans}"
stage="$(wslpath "$stage_win")"
mkdir -p "$stage"; rm -rf "$stage/host" "$stage/steamstub"
cp -rL "$root/out/win/host" "$root/out/win/steamstub" "$stage/"
stub_dll="${ONI_STEAM_STUB:-$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../out/local-tools/steamstub-dlc-win/steam_api64.dll}"
[ -f "$stub_dll" ] && cp "$stub_dll" "$stage/steamstub/steam_api64.dll"
home_win="${ONI_RUN_HOME:-$win_temp\\oni-smooth-camera-pans\\home}"
home="$(wslpath "$home_win")"
game="${ONI_WIN_GAME_DIR:-C:\\Program Files (x86)\\Steam\\steamapps\\common\\OxygenNotIncluded}"
fixture="${SAVE:-early-base}"
save="$root/tests/e2e/fixtures/$fixture.sav"
[ -f "$save" ] || save="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../tests/e2e/fixtures/$fixture.sav"
[ -f "$save" ] || { echo "no fixture $fixture"; exit 1; }
out="${RUNQ_OUT:-$root/out/smooth-camera-pans}"; mkdir -p "$out"
# The camera trace (scripts/camera-smoothness.py): the display thread's pictures in the stage
# folder, the game's frames in Player.log.
rm -f "$stage/camera-trace.txt"
export ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_UPLOAD=off ONI_MOONO_SANDBOX_NO_OPEN=1 ONI_TEST_CAMERA_TRACE="$stage_win\\camera-trace.txt"
export WSLENV="${WSLENV:+$WSLENV:}ONI_HOST_NO_DIALOG:ONI_MOONO_CRASH_UPLOAD:ONI_MOONO_SANDBOX_NO_OPEN:ONI_TEST_CAMERA_TRACE"
cat > "$out/pans.ps1" <<'PS'
param([string]$RunHome, [string]$Video, [string]$Scripted, [string]$Cases, [string]$KeySet, [int]$Burn)
Add-Type @"
using System; using System.Runtime.InteropServices; using System.Text;
public static class W {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
}
"@
# The launcher's visible window, among this run home's processes.
$deadline = (Get-Date).AddSeconds(600)
$target = [IntPtr]::Zero
while ((Get-Date) -lt $deadline -and $target -eq [IntPtr]::Zero) {
  $pids = @(Get-CimInstance Win32_Process -Filter "Name='OniMoono.exe'" | Where-Object { $_.CommandLine -like "*$RunHome*" } | ForEach-Object { [uint32]$_.ProcessId })
  [W]::EnumWindows({ param($h, $l)
    $p = 0; [void][W]::GetWindowThreadProcessId($h, [ref]$p)
    if ($pids -contains $p -and [W]::IsWindowVisible($h)) { $sb = New-Object Text.StringBuilder 256; [void][W]::GetWindowTextW($h, $sb, 256); if ($sb.ToString() -like "Oxygen*") { $script:target = $h } }
    return $true }, [IntPtr]::Zero) | Out-Null
  if ($target -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 500 }
}
if ($target -eq [IntPtr]::Zero) { "pans: no visible window"; exit 0 }
# Times on the QPC clock (the game's Stopwatch and the display thread's).
$f = [Diagnostics.Stopwatch]::Frequency
function Now { "{0:0.0000}" -f ([Diagnostics.Stopwatch]::GetTimestamp() / $f) }
$log = Join-Path $RunHome "AppData\LocalLow\Klei\Oxygen Not Included\Player.log"
$deadline = (Get-Date).AddSeconds(600)
while ((Get-Date) -lt $deadline) { if ((Test-Path $log) -and (Select-String -Path $log -Pattern "input f650 gc" -Quiet)) { break }; Start-Sleep -Milliseconds 500 }
"$(Now) unpaused"
# BURN=N: busy loops of this run's own (PowerShell jobs, normal priority), stopped at the end.
$burners = @()
for ($b = 0; $b -lt $Burn; $b++) { $burners += Start-Job -ScriptBlock { $x = 0; while ($true) { $x++ } } }
if ($Burn) { "$(Now) burn $Burn" }
$r = New-Object W+RECT; [void][W]::GetWindowRect($target, [ref]$r)
$cx = [int](($r.R - $r.L) / 2); $cy = [int](($r.B - $r.T) / 2)
$pos = [IntPtr](($cy -shl 16) -bor ($cx -band 0xFFFF))
[void][W]::PostMessageW($target, 0x200, [IntPtr]0, $pos); Start-Sleep -Milliseconds 300
[void][W]::PostMessageW($target, 0x201, [IntPtr]1, $pos); Start-Sleep -Milliseconds 80
[void][W]::PostMessageW($target, 0x202, [IntPtr]0, $pos); "$(Now) click"; Start-Sleep -Milliseconds 500
# The click gives the game the focus (its keys pan only then) and selects what is under it (a click
# on the world always selects a building or a cell). An Escape takes the selection off for the
# cases, so the pause menu case's first Escape opens the menu (RootMenu.OnKeyDown).
if ($Cases) {
  [void][W]::PostMessageW($target, 0x100, [IntPtr]0x1B, [IntPtr](1 -bor (0x01 -shl 16))); Start-Sleep -Milliseconds 60
  [void][W]::PostMessageW($target, 0x101, [IntPtr]0x1B, [IntPtr]([int64]1 -bor (0x01 -shl 16) -bor (1 -shl 30) -bor ([int64]1 -shl 31))); "$(Now) deselect"; Start-Sleep -Milliseconds 500
}
$ffJob = $null
if ($Video) {
  $vw = [int](($r.R - $r.L) / 2) * 2; $vh = [int](($r.B - $r.T) / 2) * 2
  $grab = "ddagrab=output_idx=1:framerate=60:draw_mouse=0:video_size=${vw}x${vh}:offset_x=$($r.L - 2560):offset_y=$($r.T)"
  $ffArgs = @("-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", $grab, "-t", "9", "-vf", "hwdownload,format=bgra", "-c:v", "h264_nvenc", "-cq", "23", "-pix_fmt", "yuv420p", $Video)
  $ffJob = Start-Job -ScriptBlock { param($a) Start-Sleep -Seconds 9; & "E:\oni-tools\ffmpeg\ffmpeg.exe" @a 2>&1 } -ArgumentList (,$ffArgs)
}
$keys = @(@(0x57,0x11,'w'), @(0x41,0x1E,'a'), @(0x53,0x1F,'s'), @(0x44,0x20,'d'))
if ($KeySet -eq 'ad') { $keys = @(@(0x41,0x1E,'a'), @(0x44,0x20,'d')) }
if ($Cases) {
  # Odd cases, each named in pans.log ("case NAME" .. "case end"), 2 s apart.
  function Down($k) { [void][W]::PostMessageW($target, 0x100, [IntPtr]$k[0], [IntPtr](1 -bor ($k[1] -shl 16))) }
  function Up($k) { [void][W]::PostMessageW($target, 0x101, [IntPtr]$k[0], [IntPtr]([int64]1 -bor ($k[1] -shl 16) -bor (1 -shl 30) -bor ([int64]1 -shl 31))) }
  function Tap($k) { Down $k; Start-Sleep -Milliseconds 60; Up $k }
  # Held for `ms` with a keyboard's auto-repeat every 33 ms.
  function Hold($k, $ms) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $ms) { Start-Sleep -Milliseconds 33; [void][W]::PostMessageW($target, 0x100, [IntPtr]$k[0], [IntPtr]([int64]1 -bor ($k[1] -shl 16) -bor (1 -shl 30))) }
  }
  function Wheel($notches) {
    $sx = $r.L + $cx; $sy = $r.T + $cy
    [void][W]::PostMessageW($target, 0x20A, [IntPtr]([int64](120 * $notches) -shl 16), [IntPtr]((($sy -band 0xFFFF) -shl 16) -bor ($sx -band 0xFFFF)))
  }
  function Case($name) { "$(Now) case $name" }
  function CaseEnd { "$(Now) case end"; Start-Sleep -Seconds 2 }
  $w = $keys[0]; $a = $keys[1]; $s = $keys[2]; $d = $keys[3]
  $one = @(0x31,0x02,'1'); $two = @(0x32,0x03,'2'); $three = @(0x33,0x04,'3'); $space = @(0x20,0x39,'space')
  $esc = @(0x1B,0x01,'escape'); $homeKey = @(0x48,0x23,'h'); $tick = @(0xC0,0x29,'backtick')
  Case 'steady'; Down $d; Hold $d 3000; Up $d; CaseEnd
  Case 'edge'; Down $s; Hold $s 9000; Up $s; CaseEnd
  Case 'long'; Down $w; Hold $w 9000; Up $w; CaseEnd
  Case 'speed'; Down $d; Hold $d 400; Tap $one; Hold $d 500; Tap $three; Hold $d 500; Tap $space; Hold $d 700; Tap $space; Hold $d 600; Up $d; CaseEnd
  Case 'pause-start'; Tap $space; Start-Sleep -Milliseconds 500; Down $a; Hold $a 1200; Up $a; Start-Sleep -Milliseconds 700; Tap $space; CaseEnd
  Case 'zoom'; Down $a; Hold $a 300; Wheel 1; Hold $a 100; Wheel 1; Hold $a 100; Wheel 1; Hold $a 500; Wheel -1; Hold $a 100; Wheel -1; Hold $a 500; Up $a; CaseEnd
  Case 'world'; Down $d; Hold $d 400; Down $tick; Tap $two; Up $tick; Hold $d 1000; Down $tick; Tap $one; Up $tick; Hold $d 800; Up $d; CaseEnd
  Case 'home'; Down $s; Hold $s 500; Tap $homeKey; Hold $s 1200; Up $s; CaseEnd
  Case 'dialog'; Down $s; Hold $s 500; Tap $esc; Hold $s 800; Up $s; Start-Sleep -Milliseconds 500; Down $d; Hold $d 300; Tap $esc; Hold $d 800; Up $d; CaseEnd
  Case 'steady'; Down $a; Hold $a 3000; Up $a; CaseEnd
  # Losing the focus (WM_KILLFOCUS, as an alt-tab sends; the window never had it, and keys posted after
  # it no longer move the view, so it comes last).
  # Shortcuts on pan keys with a modifier the pan's binding lacks (Shift+D: the Disconnect tool; Alt+S
  # twice: the HUD off and on): the camera must not move, in either order of the two keys' ups.
  $shift = @(0x10,0x2A,'shift'); $alt = @(0x12,0x38,'alt')
  function SysDown($k) { [void][W]::PostMessageW($target, 0x104, [IntPtr]$k[0], [IntPtr](1 -bor ($k[1] -shl 16) -bor (1 -shl 29))) }
  function SysUp($k) { [void][W]::PostMessageW($target, 0x105, [IntPtr]$k[0], [IntPtr]([int64]1 -bor ($k[1] -shl 16) -bor (1 -shl 29) -bor (1 -shl 30) -bor ([int64]1 -shl 31))) }
  Case 'shortcut'; Down $shift; Start-Sleep -Milliseconds 80; Down $d; Hold $d 600; Up $d; Start-Sleep -Milliseconds 80; Up $shift
  Start-Sleep -Milliseconds 500; Down $shift; Start-Sleep -Milliseconds 80; Down $d; Hold $d 400; Up $shift; Hold $d 400; Up $d
  Start-Sleep -Milliseconds 500; SysDown $alt; Start-Sleep -Milliseconds 80; SysDown $s; Start-Sleep -Milliseconds 300; SysUp $s; SysUp $alt
  Start-Sleep -Milliseconds 500; SysDown $alt; Start-Sleep -Milliseconds 80; SysDown $s; Start-Sleep -Milliseconds 300; SysUp $alt; Start-Sleep -Milliseconds 200; Up $s
  Start-Sleep -Milliseconds 300; Tap $esc; CaseEnd
  Case 'focus'; Down $w; Hold $w 500; [void][W]::PostMessageW($target, 0x0008, [IntPtr]0, [IntPtr]0); Start-Sleep -Milliseconds 1000; Up $w; CaseEnd
}
# Outside the sandbox the game's input script plays the cycle (the window's input is ignored).
$end = if ($Scripted -or $Cases) { (Get-Date) } else { (Get-Date).AddSeconds(40) }
if ($Scripted) { Start-Sleep -Seconds 40 }
while ((Get-Date) -lt $end) {
  foreach ($k in $keys) {
    [void][W]::PostMessageW($target, 0x100, [IntPtr]$k[0], [IntPtr](1 -bor ($k[1] -shl 16))); "$(Now) key $($k[2]) down"
    if ($KeySet -eq 'ad') { Start-Sleep -Milliseconds 300 }
    elseif ($k[2] -eq 'd') {
      Start-Sleep -Milliseconds 250
      [void][W]::PostMessageW($target, 0x204, [IntPtr]2, $pos); "$(Now) rclick down"; Start-Sleep -Milliseconds 120
      [void][W]::PostMessageW($target, 0x205, [IntPtr]0, $pos); "$(Now) rclick up"; Start-Sleep -Milliseconds 130
    } elseif ($k[2] -eq 'a') {
      Start-Sleep -Milliseconds 250
      [void][W]::PostMessageW($target, 0x204, [IntPtr]2, $pos); "$(Now) rdrag down"
      # A move every 8 ms (125 Hz), timed by a spin: Start-Sleep's ticks are 15.6 ms.
      $sw = [Diagnostics.Stopwatch]::StartNew()
      for ($m = 1; $m -le 16; $m++) { while ($sw.Elapsed.TotalMilliseconds -lt 8 * $m) { }; [void][W]::PostMessageW($target, 0x200, [IntPtr]2, [IntPtr](($cy -shl 16) -bor (($cx + 10 * $m) -band 0xFFFF))) }
      while ($sw.Elapsed.TotalMilliseconds -lt 136) { }
      [void][W]::PostMessageW($target, 0x205, [IntPtr]0, [IntPtr](($cy -shl 16) -bor (($cx + 160) -band 0xFFFF))); "$(Now) rdrag up"
      [void][W]::PostMessageW($target, 0x200, [IntPtr]0, $pos)
      Start-Sleep -Milliseconds 100
    } else { Start-Sleep -Milliseconds 500 }
    # A keyboard's auto-repeat: WM_KEYDOWN with the previous-state bit every 33 ms.
    for ($i = 0; $i -lt 6; $i++) { [void][W]::PostMessageW($target, 0x100, [IntPtr]$k[0], [IntPtr]([int64]1 -bor ($k[1] -shl 16) -bor (1 -shl 30))); Start-Sleep -Milliseconds 33 }
    [void][W]::PostMessageW($target, 0x101, [IntPtr]$k[0], [IntPtr]([int64]1 -bor ($k[1] -shl 16) -bor (1 -shl 30) -bor ([int64]1 -shl 31))); "$(Now) key $($k[2]) up"
    Start-Sleep -Milliseconds 450
  }
}
if ($burners) { $burners | Stop-Job; $burners | Remove-Job -Force; "$(Now) burn end" }
if ($ffJob) { Wait-Job $ffJob -Timeout 30 | Out-Null; "video: $((Receive-Job $ffJob) -join ' ')" }
Start-Sleep -Seconds 8; "$(Now) closing"
[void][W]::PostMessageW($target, 0x10, [IntPtr]0, [IntPtr]0)
PS
mkdir -p "$(dirname "$home")"; rm -rf "$home"
bash "$root/scripts/windows-run-home.sh" "$home" "$save"
kp="$(find "$home" -name kplayerprefs.yaml | head -1)"
sed -i -e "s/ResolutionWidth: 1024/ResolutionWidth: 2560/" -e "s/ResolutionHeight: 768/ResolutionHeight: 1440/" -e "s/FullScreen: 0/FullScreen: 1/" "$kp"
log="$home/AppData/LocalLow/Klei/Oxygen Not Included/Player.log"
video=""; [ "${VIDEO:-0}" = 1 ] && video="$(wslpath -w "$out")\\pans.mp4"
fps="${FPS:-15}"
cap=(--max-frame-rate "$fps"); [ "$fps" = 0 ] && { cap=(); fps=60; }
sandbox=(--sandbox standard); scripted=(); scripted_flag=""
raw=()
if [ "${RAW:-0}" != 1 ] && [ "${NOSANDBOX:-0}" != 1 ] && [ "${POINTER:-1}" = 1 ]; then
    export ONI_TEST_CAMERA_POINTER=1
    export WSLENV="$WSLENV:ONI_TEST_CAMERA_POINTER"
fi
for pair in JITTER:ONI_TEST_CAMERA_FRAMES HANDOVER_DELAY:ONI_TEST_CAMERA_HANDOVER_DELAY INPUT_DELAY:ONI_TEST_CAMERA_INPUT_DELAY; do
    name="${pair%%:*}" variable="${pair#*:}"
    [ -n "${!name:-}" ] || continue
    export "$variable=${!name}"
    export WSLENV="$WSLENV:$variable"
done
if [ "${RAW:-0}" = 1 ]; then
    # Raw input outside the sandbox (--smooth-camera-raw-input): the test hooks play the keys and
    # wheel turns between frames as a raw input source would see them (ONI_TEST_CAMERA_INPUT).
    sandbox=(); scripted_flag=1
    scripted+=(--input "650:press:1280,720" --input "651:release:1280,720")
    export ONI_TEST_CAMERA_INPUT=700:40
    export WSLENV="$WSLENV:ONI_TEST_CAMERA_INPUT"
elif [ "${NOSANDBOX:-0}" = 1 ]; then
    # The cycle of the posted input, by frames at the cap: each key held 0.7 s then 0.45 s up;
    # with A a right drag of 160 px from 0.25 s, with D a right click; from frame 700.
    sandbox=(); scripted_flag=1; raw=(--smooth-camera-raw-input off)
    f=700; hold=$(( fps * 7 / 10 )); gap=$(( fps * 45 / 100 )); quarter=$(( fps / 4 > 1 ? fps / 4 : 1 ))
    scripted+=(--input "650:press:1280,720" --input "651:release:1280,720")
    while [ "$f" -lt $(( 700 + 40 * fps )) ]; do
        for key in W A S D; do
            scripted+=(--input "$f:keydown:$key")
            if [ "$key" = A ]; then
                scripted+=(--input "$(( f + quarter )):press:1280,720,1")
                for m in 1 2 3 4; do scripted+=(--input "$(( f + quarter + m )):move:$(( 1280 + 40 * m )),720"); done
                scripted+=(--input "$(( f + quarter + 5 )):release:1440,720,1")
            elif [ "$key" = D ]; then
                scripted+=(--input "$(( f + quarter )):press:1280,720,1" --input "$(( f + quarter + 2 )):release:1280,720,1")
            fi
            scripted+=(--input "$(( f + hold )):keyup:$key")
            f=$(( f + hold + gap ))
        done
    done
fi
# STALLS=1: a full blocking collection every 5 s of the cycle (--input F:gc), to see the view
# keep moving through the game's stops.
if [ "${STALLS:-0}" = 1 ]; then
    for (( g = 700 + 3 * fps; g < 700 + 40 * fps; g += 5 * fps )); do scripted+=(--input "$g:gc"); done
fi
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$(wslpath -w "$out")\\pans.ps1" -RunHome "$home_win" -Video "$video" -Scripted "$scripted_flag" -Cases "${CASES:-}" -KeySet "${KEYS:-}" -Burn "${BURN:-0}" > "$out/pans.txt" 2>&1 &
pans=$!
# After the zoom in at frame 630, which would take the fly's size back.
[ -n "${FLY:-}" ] && scripted+=(--input "640:fly:$FLY")
# EXTRA_INPUT="F:ACTION[:ARG] ...": more --input steps (a mid-run resize, say).
for e in ${EXTRA_INPUT:-}; do scripted+=(--input "$e"); done
# OVERLAY=KEY (F6, or shift+F3): the overlay its key opens, at frame 660, before the pans.
if [ -n "${OVERLAY:-}" ]; then
    case "$OVERLAY" in
        shift+*) scripted+=(--input "658:keydown:LeftShift" --input "660:key:${OVERLAY#shift+}" --input "662:keyup:LeftShift") ;;
        *) scripted+=(--input "660:key:$OVERLAY") ;;
    esac
fi
# Unpaused at speed 3 (a fixture loads paused): Space at frame 620; "input f650" marks it.
set +e
timeout 900 "$stage/host/OniMoono.exe" "${sandbox[@]}" --game "$game" --run-home "$home_win" --audio-wav "$home_win" --game-tweak none --splash none --log-paths full \
    --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 1 -monitor "${ONI_WIN_MONITOR:-2}" --no-focus --frame-stats \
    --smooth-camera "${SMOOTH:-on}" --smooth-camera-margin "${MARGIN:-normal}" "${cap[@]}" --frames 20000 --input 600:key:Escape --input 620:key:Space --input 630:key:KeypadPlus --input 650:gc "${scripted[@]}" "${raw[@]}" \
    > "$out/game.out" 2>&1
echo "exit $?"
set -e
wait "$pans" || true
tr -d '\r' < "$out/pans.txt" > "$out/pans.log"; rm -f "$out/pans.txt"
cp "$log" "$out/Player.log"
[ -f "$stage/camera-trace.txt" ] && cp "$stage/camera-trace.txt" "$out/"
summary "$out/Player.log"
