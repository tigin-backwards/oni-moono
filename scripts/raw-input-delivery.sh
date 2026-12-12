#!/usr/bin/env bash
# Raw input steering leaves the game's own input as it was (docs/tweaks/smooth-camera.md, "Raw
# input outside the sandbox"): the game outside the sandbox, smooth camera on, runs twice, with
# --smooth-camera-raw-input off and on. Once the display thread runs (raw input's thread starts
# with it), the same window messages are posted to the game's window (no focus taken, no
# pointer moved): a pointer move, W down with two auto-repeats and its character, W up, a right
# click, a wheel turn each way, a left click. The window's callbacks log each event they get
# (ONI_TEST_INPUT_TRACE=1); the two logs' events must be the same. The game's window has no
# focus here, so the raw input report shows nothing taken in the background as well.
# Posted messages are not hardware input: this shows the raw input thread and its registration
# leave the window's messages alone, not what Windows does with a real keyboard's.
#   [SAVE=NAME] scripts/raw-input-delivery.sh
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
source "$root/scripts/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind windows --label "raw-input-delivery" --env SAVE -- "$root/scripts/raw-input-delivery.sh" "$@"
[ -f "$root/out/win/host/OniMoono.exe" ] || { echo "no out/win/host (scripts/build-windows.sh)"; exit 1; }
cd /mnt/c
win_temp="$(win_echo TEMP)"
stage_win="$win_temp\\oni-raw-input-delivery"
stage="$(wslpath "$stage_win")"
mkdir -p "$stage"; rm -rf "$stage/host" "$stage/steamstub"
cp -rL "$root/out/win/host" "$root/out/win/steamstub" "$stage/"
stub_dll="${ONI_STEAM_STUB:-$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../out/local-tools/steamstub-dlc-win/steam_api64.dll}"
[ -f "$stub_dll" ] && cp "$stub_dll" "$stage/steamstub/steam_api64.dll"
game="${ONI_WIN_GAME_DIR:-C:\\Program Files (x86)\\Steam\\steamapps\\common\\OxygenNotIncluded}"
fixture="${SAVE:-early-base}"
save="$root/tests/e2e/fixtures/$fixture.sav"
[ -f "$save" ] || save="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../tests/e2e/fixtures/$fixture.sav"
[ -f "$save" ] || { echo "no fixture $fixture"; exit 1; }
out="${RUNQ_OUT:-$root/out/raw-input-delivery}"; mkdir -p "$out"
export ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_UPLOAD=off ONI_MOONO_SANDBOX_NO_OPEN=1 ONI_TEST_INPUT_TRACE=1
export WSLENV="${WSLENV:+$WSLENV:}ONI_HOST_NO_DIALOG:ONI_MOONO_CRASH_UPLOAD:ONI_MOONO_SANDBOX_NO_OPEN:ONI_TEST_INPUT_TRACE"
cat > "$out/post.ps1" <<'PS'
param([string]$RunHome)
Add-Type @"
using System; using System.Runtime.InteropServices; using System.Text;
public static class W {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
}
"@
$log = Join-Path $RunHome "AppData\LocalLow\Klei\Oxygen Not Included\Player.log"
$deadline = (Get-Date).AddSeconds(600)
while ((Get-Date) -lt $deadline) { if ((Test-Path $log) -and (Select-String -Path $log -Pattern "native display, last" -Quiet)) { break }; Start-Sleep -Milliseconds 500 }
$target = [IntPtr]::Zero
$pids = @(Get-CimInstance Win32_Process -Filter "Name='OniMoono.exe'" | Where-Object { $_.CommandLine -like "*$RunHome*" } | ForEach-Object { [uint32]$_.ProcessId })
[W]::EnumWindows({ param($h, $l)
  $p = 0; [void][W]::GetWindowThreadProcessId($h, [ref]$p)
  if ($pids -contains $p -and [W]::IsWindowVisible($h)) { $sb = New-Object Text.StringBuilder 256; [void][W]::GetWindowTextW($h, $sb, 256); if ($sb.ToString() -like "Oxygen*") { $script:target = $h } }
  return $true }, [IntPtr]::Zero) | Out-Null
if ($target -eq [IntPtr]::Zero) { "post: no window"; exit 0 }
Start-Sleep -Seconds 3
$pos = [IntPtr]((300 -shl 16) -bor 400)
function P($m, $w, $l) { [void][W]::PostMessageW($target, $m, [IntPtr]$w, [IntPtr]$l); Start-Sleep -Milliseconds 120 }
P 0x200 0 $pos
P 0x100 0x57 (1 -bor (0x11 -shl 16))
P 0x102 0x77 (1 -bor (0x11 -shl 16))
P 0x100 0x57 ([int64]1 -bor (0x11 -shl 16) -bor (1 -shl 30))
P 0x100 0x57 ([int64]1 -bor (0x11 -shl 16) -bor (1 -shl 30))
P 0x101 0x57 ([int64]1 -bor (0x11 -shl 16) -bor (1 -shl 30) -bor ([int64]1 -shl 31))
P 0x204 2 $pos
P 0x205 0 $pos
P 0x20A (120 -shl 16) $pos
P 0x20A ([int64](-120 -band 0xFFFF) -shl 16) $pos
P 0x201 1 $pos
P 0x202 0 $pos
"posted"
Start-Sleep -Seconds 7
[void][W]::PostMessageW($target, 0x10, [IntPtr]0, [IntPtr]0)
PS
for mode in off on; do
    home_win="$win_temp\\oni-raw-input-delivery\\home-$mode"
    home="$(wslpath "$home_win")"
    mkdir -p "$(dirname "$home")"; rm -rf "$home"
    bash "$root/scripts/windows-run-home.sh" "$home" "$save"
    log="$home/AppData/LocalLow/Klei/Oxygen Not Included/Player.log"
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$(wslpath -w "$out")\\post.ps1" -RunHome "$home_win" > "$out/post-$mode.txt" 2>&1 &
    post=$!
    set +e
    timeout 600 "$stage/host/OniMoono.exe" --game "$game" --run-home "$home_win" --audio-wav "$home_win" --game-tweak none --splash none --log-paths full \
        --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 0 -monitor 2 --no-focus --frame-stats \
        --smooth-camera on --smooth-camera-raw-input "$mode" --frames 6000 > "$out/game-$mode.out" 2>&1
    echo "$mode: exit $?"
    set -e
    wait "$post" || true
    tr -d '\r' < "$out/post-$mode.txt"
    cp "$log" "$out/Player-$mode.log"
    grep -o "input trace: .*" "$out/Player-$mode.log" > "$out/trace-$mode.txt" || true
    grep -E "smooth camera: raw input" "$out/Player-$mode.log" | head -5 || true
done
echo "events: off $(wc -l < "$out/trace-off.txt"), on $(wc -l < "$out/trace-on.txt")"
if diff "$out/trace-off.txt" "$out/trace-on.txt"; then echo "the same window events with raw input off and on"; else echo "the window events differ"; exit 1; fi
[ -s "$out/trace-on.txt" ] || { echo "no window events logged"; exit 1; }
