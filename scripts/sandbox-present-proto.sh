#!/usr/bin/env bash
# PROTOTYPE (docs/research/sandbox-overlay.md): the sandboxed game with its pictures presented by
# the launcher (ONI_TEST_SANDBOX_PRESENT=launcher) against the sandboxed game presenting itself,
# on the fixture save, with vsync and without. Windowed 1600x900 on monitor 2 without the focus;
# muted; no dialog; the offline Steam double. In the launcher's run, F12 is posted to the
# launcher's window every 500 ms (PostMessage: no focus, no pointer) and the game logs when each
# reached its poll; a screenshot of the launcher's window rectangle is taken.
#   scripts/sandbox-present-proto.sh [MODES...]   (local-vsync launcher-vsync local-free launcher-free;
#   also launcher-resize launcher-hang launcher-d3d11 launcher-opengl launcher-giveup)
set -euo pipefail
source "$(dirname "$0")/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind windows --label "sandbox-present-proto.sh${*:+ $*}" --env SAVE -- "$root/scripts/sandbox-present-proto.sh" "$@"
[ -f "$root/out/win/host/OniMoono.exe" ] || { echo "no out/win/host"; exit 1; }
modes=("$@"); [ ${#modes[@]} -gt 0 ] || modes=(local-vsync launcher-vsync local-free launcher-free)
cd /mnt/c
win_temp="$(win_echo TEMP)"
stage_win="${ONI_WIN_STAGE:-$win_temp\\oni-present-proto}"
stage="$(wslpath "$stage_win")"
mkdir -p "$stage"; rm -rf "$stage/host" "$stage/steamstub"
cp -rL "$root/out/win/host" "$root/out/win/steamstub" "$stage/"
# The Steam double: ONI_STEAM_STUB, else the local one that owns the DLCs (the default owns none,
# and a DLC save then fails to load).
stub_dll="${ONI_STEAM_STUB:-$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../out/local-tools/steamstub-dlc-win/steam_api64.dll}"
[ -f "$stub_dll" ] && cp "$stub_dll" "$stage/steamstub/steam_api64.dll"
homes_win="${ONI_RUN_HOME:-$win_temp\\oni-present-proto\\homes}"
game="${ONI_WIN_GAME_DIR:-C:\\Program Files (x86)\\Steam\\steamapps\\common\\OxygenNotIncluded}"
fixture="${SAVE:-early-base}"
save="$root/tests/e2e/fixtures/$fixture.sav"
[ -f "$save" ] || save="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../tests/e2e/fixtures/$fixture.sav"
out="${RUNQ_OUT:-$root/out/present-proto}"; mkdir -p "$out"
export ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_UPLOAD=off ONI_MOONO_SANDBOX_NO_OPEN=1
export WSLENV="${WSLENV:+$WSLENV:}ONI_HOST_NO_DIALOG:ONI_MOONO_CRASH_UPLOAD:ONI_MOONO_SANDBOX_NO_OPEN:ONI_TEST_SANDBOX_PRESENT:ONI_TEST_SANDBOX_PRESENT_PROBE:ONI_TEST_HANG"
ps1="$(wslpath -w "$out")\\poke.ps1"
cat > "$out/poke.ps1" <<'PS'
param([string]$RunHome, [string]$Shot, [string]$Mode)
Add-Type @"
using System; using System.Runtime.InteropServices; using System.Text;
public static class W {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
}
"@
$deadline = (Get-Date).AddSeconds(240)
$target = [IntPtr]::Zero
while ((Get-Date) -lt $deadline -and $target -eq [IntPtr]::Zero) {
  $pids = @(Get-CimInstance Win32_Process -Filter "Name='OniMoono.exe'" | Where-Object { $_.CommandLine -like "*$RunHome*" } | ForEach-Object { [uint32]$_.ProcessId })
  [W]::EnumWindows({ param($h, $l)
    $p = 0; [void][W]::GetWindowThreadProcessId($h, [ref]$p)
    if ($pids -contains $p -and [W]::IsWindowVisible($h)) { $sb = New-Object Text.StringBuilder 256; [void][W]::GetWindowTextW($h, $sb, 256); if ($sb.ToString() -like "Oxygen*") { $script:target = $h; $script:owner = $p } }
    return $true }, [IntPtr]::Zero) | Out-Null
  if ($target -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 500 }
}
if ($target -eq [IntPtr]::Zero) { "poke: no visible window"; exit 0 }
$pids = @(Get-CimInstance Win32_Process -Filter "Name='OniMoono.exe'" | Where-Object { $_.CommandLine -like "*$RunHome*" } | ForEach-Object { [uint32]$_.ProcessId })
$all = @(Get-CimInstance Win32_Process -Filter "Name='OniMoono.exe'" | Where-Object { $_.CommandLine -like "*$RunHome*" } | ForEach-Object { "$($_.ProcessId)(parent $($_.ParentProcessId))" }) -join ", "
"poke: visible window 0x{0:X} of pid {1}; the run's processes: {2}" -f [int64]$target, $owner, $all
$last = ""
for ($t = 0; $t -lt 70; $t++) {
  $r = New-Object W+RECT
  if (-not [W]::GetWindowRect($target, [ref]$r)) { "poke: t=$t window gone"; break }
  # WS_EX_TOPMOST (0x8): the launcher's window over the monitor must not be, or it stays over
  # the window Alt+Tab switches to.
  $top = ([int64][W]::GetWindowLongPtrW($target, -20) -band 0x8) -ne 0
  $now = "$($r.L),$($r.T) - $($r.R),$($r.B)$(if ($top) { ' TOPMOST' })"
  if ($now -ne $last) { "poke: t=$t window rect $now"; $last = $now }
  # One window for the game: the sandboxed process keeps its own hidden (GlfwPlatform.RestoreWindow).
  $script:extras = @()
  [W]::EnumWindows({ param($h, $l)
    $p = 0; [void][W]::GetWindowThreadProcessId($h, [ref]$p)
    if ($h -ne $target -and $pids -contains $p -and [W]::IsWindowVisible($h)) { $sb = New-Object Text.StringBuilder 256; [void][W]::GetWindowTextW($h, $sb, 256); if ($sb.ToString() -like "Oxygen*") { $script:extras += ("0x{0:X} of pid {1}" -f [int64]$h, $p) } }
    return $true }, [IntPtr]::Zero) | Out-Null
  if ($extras.Count -gt 0) { "poke: FAIL t=$t a second visible window: $($extras -join ', ')" }
  if ($t -eq 40 -and $Shot) {
    try {
      Add-Type -AssemblyName System.Drawing
      $bmp = New-Object Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
      $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size); $bmp.Save($Shot); "poke: screenshot $Shot"
    } catch { "poke: no screenshot: $_" }
  }
  if ($Mode -eq "input" -and $t -ge 45 -and $t -lt 55) {
    [void][W]::PostMessageW($target, 0x100, [IntPtr]0x7B, [IntPtr](1 -bor (0x58 -shl 16)))
    Start-Sleep -Milliseconds 60
    [void][W]::PostMessageW($target, 0x101, [IntPtr]0x7B, [IntPtr]([int64]1 -bor (0x58 -shl 16) -bor (1 -shl 30) -bor ([int64]1 -shl 31)))
    Start-Sleep -Milliseconds 440
    [void][W]::PostMessageW($target, 0x100, [IntPtr]0x7B, [IntPtr](1 -bor (0x58 -shl 16)))
    Start-Sleep -Milliseconds 60
    [void][W]::PostMessageW($target, 0x101, [IntPtr]0x7B, [IntPtr]([int64]1 -bor (0x58 -shl 16) -bor (1 -shl 30) -bor ([int64]1 -shl 31)))
    Start-Sleep -Milliseconds 440
    continue
  }
  if ($Mode -eq "hang" -and $t -eq 50) { [void][W]::PostMessageW($target, 0x10, [IntPtr]0, [IntPtr]0); "poke: t=$t WM_CLOSE posted" }
  Start-Sleep -Seconds 1
}
PS
failed=0
for mode in "${modes[@]}"; do
    hn="proto-$mode"; home_win="$homes_win\\$hn"; home="$(wslpath "$homes_win")/$hn"
    mkdir -p "$(dirname "$home")"
    # shellcheck disable=SC2086  # ONI_PROTO_MODS: local mods, MOD_DIR:STAMP words
    bash "$root/scripts/windows-run-home.sh" "$home" "$save" ${ONI_PROTO_MODS:-}
    log="$home/AppData/LocalLow/Klei/Oxygen Not Included/Player.log"
    extra=(); poke_mode=input
    [[ $mode == *-free ]] && extra=(--vsync-count 0)
    # resize: the game's own SetResolution (scripted, so the window's input is ignored then).
    # shellcheck disable=SC2054  # the commas are the resize action's own
    [[ $mode == *-resize ]] && { extra=(--input 1500:resize:1280,720 --input 1800:resize:1600,900,borderless --input 2100:resize:1600,900,maximized --input 2400:resize:1600,900 --input 2700:resize:1600,900,exclusive --input 3000:resize:1600,900); poke_mode=resize; }
    # hang: the main thread blocks after frame 1500; the launcher's close button then ends the game.
    if [[ $mode == *-hang ]]; then export ONI_TEST_HANG=1500:wait; poke_mode=hang; else unset ONI_TEST_HANG; fi
    # The launcher presents by default; local-* turn it off (the game presents itself).
    if [[ $mode == launcher-* ]]; then unset ONI_TEST_SANDBOX_PRESENT; export ONI_TEST_SANDBOX_PRESENT_PROBE=1; else export ONI_TEST_SANDBOX_PRESENT=game; unset ONI_TEST_SANDBOX_PRESENT_PROBE; fi
    # d3d11: the Direct3D 11 device into the launcher's texture; opengl: the launcher leaves it to
    # the game; giveup: Vulkan's import of the launcher's texture fails, the game presents itself.
    [[ $mode == *-d3d11 ]] && extra=(--renderer d3d11)
    [[ $mode == *-opengl ]] && extra=(--renderer opengl)
    [[ $mode == *-giveup ]] && extra=(--dxgi-fault import)
    poke_pid=
    if [[ $mode == launcher-* ]]; then
        powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$ps1" -RunHome "$home_win" -Mode "$poke_mode" -Shot "$(wslpath -w "$out")\\$mode.png" > "$out/$mode.poke.txt" 2>&1 &
        poke_pid=$!
    fi
    echo "== $mode"
    set +e
    timeout 300 "$stage/host/OniMoono.exe" --sandbox standard --game "$game" --run-home "$home_win" --audio-wav "$home_win" --game-tweak none --splash none --log-paths full \
        --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 0 -screen-width 1600 -screen-height 900 -monitor 2 --no-focus \
        --frames 4800 --frame-stats "${extra[@]}" > "$out/$mode.out" 2>&1
    echo "exit $?"
    set -e
    [ -z "$poke_pid" ] || { wait "$poke_pid" || true; tr -d '\r' < "$out/$mode.poke.txt"; }
    ! grep -q 'poke: FAIL' "$out/$mode.poke.txt" 2>/dev/null || failed=1
    cp "$log" "$out/$mode-Player.log" 2>/dev/null || true
    python3 -I - "$log" <<'PY' || true
import re, sys, statistics
text = open(sys.argv[1], errors="replace").read()
stats = [l for l in text.splitlines() if "frame stats (ms/frame over 60)" in l]
def col(name):
    vals = [float(m.group(1)) for l in stats[5:] if (m := re.search(name + r" ([0-9.]+)", l))]
    return statistics.median(vals) if vals else float("nan")
probes = [float(m.group(1)) for m in re.finditer(r"F12 reached the game's poll ([0-9.]+) ms", text)]
total = sum(col(n) for n in ["early\\+fixed", "update", "late", "post-late", "render", "gui", "end of frame", "present"])
print(f"frame time (sum of the phases' medians) {total:.2f} ms = {1000 / total:.1f} fps")
print(f"frame-stats blocks {len(stats)}; medians after the first 5: update {col('update'):.2f} late {col('late'):.2f} render {col('render'):.2f} present {col('present'):.2f} gpu {col('gpu'):.2f} ms")
for l in text.splitlines():
    if re.search(r"sandbox: (pictures|present|the launcher|closed|the game)|Exiting after|present: DXGI on|SaveGame Exception|failed|hang:|ONI_TEST_HANG|window: (hidden|resized|SetResolution)|exited with", l): print(l[:300])
if probes: print(f"input probes {len(probes)}: median {statistics.median(probes):.2f} ms, max {max(probes):.2f} ms")
PY
done
exit "$failed"
