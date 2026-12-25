#!/usr/bin/env bash
# The Moono launcher's screen-reader support on Windows (docs/LAUNCHER.md, "Screen readers"): the
# launcher started from out/win (scripts/build-windows.sh) on the second monitor without the
# focus, in the job's run home with mods and saves made here; its title bar checked
# (scripts/launcher-titlebar.ps1), then read and driven through UI Automation
# (scripts/launcher-uia.ps1): the Play page's buttons, the Mods rows and their check boxes, the
# Sandbox site field's value and selection, a tweak's switch, the Load picker's tree; and the
# taskbar button's progress set (held at 40 %).
# No key, no pointer, no focus taken; the launcher is found and ended by its run home alone.
#   scripts/check-launcher-windows.sh [OUT]     (OUT: the trees as read; default out/check-launcher-windows)
# Queues itself through runq as kind windows.
set -euo pipefail
source "$(dirname "$0")/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind windows --label "check-launcher-windows" -- "$root/scripts/check-launcher-windows.sh" "$@"
out="${1:-$root/out/check-launcher-windows}"
rm -rf "$out"; mkdir -p "$out"
out="$(cd "$out" && pwd)"
[ -f "$root/out/win/host/accesskit.dll" ] || { echo "no out/win/host/accesskit.dll: run scripts/build-windows.sh debug first" >&2; exit 2; }
win_temp="$(cmd.exe /c 'echo %TEMP%' 2>/dev/null | tr -d '\r')"
run_home="${ONI_RUN_HOME:-$win_temp\\oni-brutal\\launcher-a11y-home}"
home="$(wslpath "$run_home")"
gs="$home/Documents/Klei/OxygenNotIncluded"
gs_win="$run_home\\Documents\\Klei\\OxygenNotIncluded"
policy_win="$run_home\\AppData\\Local\\oni-moono\\sandbox\\policy.json"
mkdir -p "$gs/mods/Local/MyLocalMod" "$home/AppData/Local/oni-moono/sandbox"
cat > "$gs/mods/mods.json" <<'JSON'
{"version":1,"mods":[{"label":{"distribution_platform":0,"id":"MyLocalMod","title":"My Local Mod","version":1},"status":1,"enabled":false,"enabledForDlc":["","EXPANSION1_ID"],"crash_count":0,"reinstall_path":null,"staticID":"me.local"},
 {"label":{"distribution_platform":1,"id":"3468585385","title":"Blueprints Expanded","version":1},"status":1,"enabled":false,"enabledForDlc":[""],"crash_count":0,"reinstall_path":null,"staticID":"be"}]}
JSON
printf 'title: My Local Mod\ndescription: A mod of its own.\n' > "$gs/mods/Local/MyLocalMod/mod.yaml"
# Three colonies' saves (their headers only), as check-launcher.sh makes them.
python3 - "$gs/save_files" <<'PY'
import json, os, struct, sys, time
out = sys.argv[1]
now = time.time()
for n, (name, files) in enumerate([('Alpha Base', ['Alpha Base.sav', 'auto_save/Alpha Base Cycle 5.sav', 'auto_save/Alpha Base Cycle 4.sav']),
                                   ('Beta Colony', ['Beta Colony.sav']), ('Gamma Old', ['Gamma Old.sav'])]):
    for k, f in enumerate(files):
        path = os.path.join(out, name, f)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        j = json.dumps({'numberOfCycles': 9 - k, 'numberOfDuplicants': 3, 'baseName': name, 'isAutoSave': k > 0, 'saveMajorVersion': 7,
                        'saveMinorVersion': 38, 'dlcId': None, 'dlcIds': ['EXPANSION1_ID']}).encode()
        open(path, 'wb').write(struct.pack('<IiIi', 1, len(j), 1, 1) + j)
        t = now - 3600 * (10 * n + k)
        os.utime(path, (t, t))
PY
export ONI_RUN_HOME="$run_home" ONI_HOST_NO_DIALOG=1 ONI_LAUNCHER_STEAM=off ONI_ONIMAXXING=off ONI_LAUNCHER_OFFLINE=1 ONI_UPDATE_RELEASES_URL=none \
    ONI_MOONO_ALLOW_MULTIPLE=1 ONI_LAUNCHER_NO_GAME=1 ONI_LAUNCHER_TRACE="${ONI_LAUNCHER_TRACE:-}" ONI_LAUNCHER_PROGRESS=0.4
export WSLENV="${WSLENV:+$WSLENV:}ONI_HOST_NO_DIALOG:ONI_LAUNCHER_STEAM:ONI_ONIMAXXING:ONI_LAUNCHER_OFFLINE:ONI_UPDATE_RELEASES_URL:ONI_MOONO_ALLOW_MULTIPLE:ONI_LAUNCHER_NO_GAME:ONI_LAUNCHER_TRACE:ONI_LAUNCHER_PROGRESS"
"$root/scripts/run-windows.sh" --launcher on > "$out/stdout.txt" 2>&1 &
launcher=$!
# The launcher's processes ended by their run home (in their command lines), never by name.
end() {
    # shellcheck disable=SC2016  # (PowerShell's variables)
    RUN_HOME="$run_home" WSLENV="${WSLENV}:RUN_HOME" powershell.exe -NoProfile -Command \
        'Get-CimInstance Win32_Process | Where-Object { $_.Name -eq "OniMoono.exe" -and $_.CommandLine -and $_.CommandLine.Contains($env:RUN_HOME) } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }' \
        > /dev/null 2>&1 || true
}
trap end EXIT
set +e
# The title bar first (scripts/launcher-titlebar.ps1: hit tests, maximize and restore, its
# caption buttons; the window's pictures in OUT/titlebar), then the screen readers' checks.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(wslpath -w "$root/scripts/launcher-titlebar.ps1")" -RunHome "$run_home" \
    -Shots "$(wslpath -w "$out")\\titlebar" 2>&1 | tr -d '\r' | tee "$out/titlebar.txt"
title_rc=${PIPESTATUS[0]}
echo "launcher-titlebar.ps1: exit $title_rc"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(wslpath -w "$root/scripts/launcher-uia.ps1")" -RunHome "$run_home" -Settings "$gs_win" \
    -Policy "$policy_win" -Dump "$(wslpath -w "$out")\\uia" 2>&1 | tr -d '\r'
rc=${PIPESTATUS[0]}
[ "$title_rc" = 0 ] || rc=1
set -e
sleep 3
# (Beside settings.json, in the run home's persistent data folder.)
log="$(find "$home" -name launcher.log -print -quit)"
[ -n "$log" ] && grep -E "launcher: (a screen reader|the screen reader|no screen-reader|screen-reader tree)" "$log" || true
# The taskbar button's progress (ONI_LAUNCHER_PROGRESS holds it at 40 %) set through ITaskbarList3.
if [ -n "$log" ] && grep -q "launcher: progress on the taskbar (Normal)" "$log" && ! grep -q "launcher: no progress on the taskbar" "$log"; then echo "ok   the taskbar's progress"
else echo "FAIL the taskbar's progress"; [ -n "$log" ] && grep "progress on the taskbar" "$log"; rc=1; fi
if [ -n "$log" ] && grep -qE "the game starts into .*Alpha Base Cycle 5.sav" "$log"; then echo "ok   a save loaded through UI Automation"; else echo "FAIL a save loaded through UI Automation"; rc=1; fi
cp "$log" "$out/launcher.log" 2> /dev/null || true
end
wait "$launcher" 2> /dev/null || true
# The window opens where it was closed, start after start (docs/LAUNCHER.md, "The window's place"):
# the run above left it on the second monitor; two more without `-monitor` find it there.
state="$(find "$home" -name launcher-state.json -print -quit)"
place() { python3 -c 'import json, sys; w = json.load(open(sys.argv[1]))["window"]; print(w["x"], w["y"], round(w["w"]), round(w["h"]))' "$state"; }
if [ -n "$state" ] && first="$(place)"; then
    export ONI_LAUNCHER_SCRIPT="wait:60;quit" WSLENV="$WSLENV:ONI_LAUNCHER_SCRIPT"
    for n in 2 3; do
        ONI_WIN_MONITOR=0 timeout 120 "$root/scripts/run-windows.sh" --launcher on > "$out/stdout-$n.txt" 2>&1 || true
        cp "$(dirname "$state")/launcher.log" "$out/launcher-$n.log" 2> /dev/null || true
        if grep -q "launcher: Quit" "$out/launcher-$n.log" && [ "$(place)" = "$first" ]; then echo "ok   start $n opens where it was closed ($first)"
        else echo "FAIL start $n opens at $(place), closed at $first"; rc=1; fi
    done
else echo "FAIL the window's place was not kept"; rc=1; fi
exit "$rc"
