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
# the drag's pointer moving each frame. Output in $RUNQ_OUT (runq's job folder).
#   SAVE=NAME [FPS=15] [VIDEO=1] [NOSANDBOX=1] scripts/smooth-camera-pans.sh
#   scripts/smooth-camera-pans.sh --summary Player.log...   (the summary of earlier runs)
set -euo pipefail
summary() {
    python3 -I - "$@" <<'PY'
import re, sys, statistics
def med(v): return statistics.median(v) if v else float("nan")
for path in sys.argv[1:]:
    t = open(path, errors="replace").read()
    cov, late, snap, glide = [], [], [], []
    for l in t.splitlines():
        if "smooth camera: motion, last" in l:
            m = re.search(r"moving ([0-9.]+) s, refreshes (\d+), missed (\d+), coverage ([0-9.]+) %", l)
            if m and float(m.group(1)) > 4:
                cov.append(float(m.group(4)))
                snap.append(float(re.search(r"snap max ([0-9.]+)", l).group(1)))
                g = re.search(r"glide max ([0-9.]+)", l)
                glide.append(float(g.group(1)) if g else 0)
        elif "smooth camera: native display, last" in l:
            m, mv = re.search(r"(\d+) moved pictures a refresh late", l), re.search(r"(\d+) pictures, (\d+) moved", l)
            if m and mv and int(mv.group(2)) > 200: late.append(int(m.group(1)))
    speed = re.findall(r"game speed \(over.*?\): speed (\d)", t)
    print(f"{path}: speed {speed[-1] if speed else '?'}, {len(cov)} windows of motion; "
          f"coverage median {med(cov):.1f} % [{min(cov, default=0):.1f}-{max(cov, default=0):.1f}]; "
          f"late pictures per 5 s median {med(late)} [{min(late, default=0)}-{max(late, default=0)}]; "
          f"worst snap {max(snap, default=0):.1f} px; glides up to {max(glide, default=0):.0f} px")
PY
}
if [ "${1:-}" = --summary ]; then shift; summary "$@"; exit; fi
root="$(cd "$(dirname "$0")/.." && pwd)"
source "$root/scripts/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind windows --label "smooth-camera-pans" --env SAVE --env FPS --env VIDEO --env NOSANDBOX -- "$root/scripts/smooth-camera-pans.sh" "$@"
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
export ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_UPLOAD=off ONI_MOONO_SANDBOX_NO_OPEN=1
export WSLENV="${WSLENV:+$WSLENV:}ONI_HOST_NO_DIALOG:ONI_MOONO_CRASH_UPLOAD:ONI_MOONO_SANDBOX_NO_OPEN"
cat > "$out/pans.ps1" <<'PS'
param([string]$RunHome, [string]$Video, [string]$Scripted)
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
$r = New-Object W+RECT; [void][W]::GetWindowRect($target, [ref]$r)
$cx = [int](($r.R - $r.L) / 2); $cy = [int](($r.B - $r.T) / 2)
$pos = [IntPtr](($cy -shl 16) -bor ($cx -band 0xFFFF))
[void][W]::PostMessageW($target, 0x200, [IntPtr]0, $pos); Start-Sleep -Milliseconds 300
[void][W]::PostMessageW($target, 0x201, [IntPtr]1, $pos); Start-Sleep -Milliseconds 80
[void][W]::PostMessageW($target, 0x202, [IntPtr]0, $pos); "$(Now) click"; Start-Sleep -Milliseconds 500
$ffJob = $null
if ($Video) {
  $vw = [int](($r.R - $r.L) / 2) * 2; $vh = [int](($r.B - $r.T) / 2) * 2
  $grab = "ddagrab=output_idx=1:framerate=60:draw_mouse=0:video_size=${vw}x${vh}:offset_x=$($r.L - 2560):offset_y=$($r.T)"
  $ffArgs = @("-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", $grab, "-t", "9", "-vf", "hwdownload,format=bgra", "-c:v", "h264_nvenc", "-cq", "23", "-pix_fmt", "yuv420p", $Video)
  $ffJob = Start-Job -ScriptBlock { param($a) Start-Sleep -Seconds 9; & "E:\oni-tools\ffmpeg\ffmpeg.exe" @a 2>&1 } -ArgumentList (,$ffArgs)
}
$keys = @(@(0x57,0x11,'w'), @(0x41,0x1E,'a'), @(0x53,0x1F,'s'), @(0x44,0x20,'d'))
# Outside the sandbox the game's input script plays the cycle (the window's input is ignored).
$end = if ($Scripted) { (Get-Date) } else { (Get-Date).AddSeconds(40) }
if ($Scripted) { Start-Sleep -Seconds 40 }
while ((Get-Date) -lt $end) {
  foreach ($k in $keys) {
    [void][W]::PostMessageW($target, 0x100, [IntPtr]$k[0], [IntPtr](1 -bor ($k[1] -shl 16))); "$(Now) key $($k[2]) down"
    if ($k[2] -eq 'd') {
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
sandbox=(--sandbox standard); scripted=(); scripted_flag=""
if [ "${NOSANDBOX:-0}" = 1 ]; then
    # The cycle of the posted input, by frames at the cap: each key held 0.7 s then 0.45 s up;
    # with A a right drag of 160 px from 0.25 s, with D a right click; from frame 700.
    sandbox=(); scripted_flag=1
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
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$(wslpath -w "$out")\\pans.ps1" -RunHome "$home_win" -Video "$video" -Scripted "$scripted_flag" > "$out/pans.txt" 2>&1 &
pans=$!
# Unpaused at speed 3 (a fixture loads paused): Space at frame 620; "input f650" marks it.
set +e
timeout 900 "$stage/host/OniMoono.exe" "${sandbox[@]}" --game "$game" --run-home "$home_win" --audio-wav "$home_win" --game-tweak none --splash none --log-paths full \
    --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 1 -monitor 2 --no-focus --frame-stats \
    --smooth-camera on --max-frame-rate "$fps" --frames 20000 --input 600:key:Escape --input 620:key:Space --input 630:key:KeypadPlus --input 650:gc "${scripted[@]}" \
    > "$out/game.out" 2>&1
echo "exit $?"
set -e
wait "$pans" || true
tr -d '\r' < "$out/pans.txt" > "$out/pans.log"; rm -f "$out/pans.txt"
cp "$log" "$out/Player.log"
summary "$out/Player.log"
