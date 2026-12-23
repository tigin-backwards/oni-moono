#!/usr/bin/env bash
# An update of a versioned install on Windows (docs/INSTALL-MODES.md): two real versions, the
# built player (scripts/build-windows.sh) under two names, in the job's own folder. The first
# start switches from the older to the newer one, and leaves the older one whole while its
# process waits; the second deletes it. The launcher shows on the second monitor without the
# focus and quits by itself; the offline Steam double stands in for Steam. The Linux one is
# scripts/check-workshop-install.py. Queues itself through runq as kind windows.
set -euo pipefail
source "$(dirname "$0")/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind windows --label "check-update-windows" -- "$root/scripts/check-update-windows.sh" "$@"
stage_win="${ONI_WIN_STAGE:?a runq job (docs/RUNQ.md) sets it}"
stage="$(wslpath "$stage_win")"
install="$stage/versioned"
old=2090.01.01.01 new=2090.01.02.01
mkdir -p "$stage/home" "$install/state"
cp -rL "$root/out/win/steamstub" "$stage/"
for v in "$old" "$new"; do
    mkdir -p "$install/player/$v"
    cp -rL "$root/out/win/host/." "$install/player/$v/"
    printf 'minimumSupportedBuild: 763796\nversion: "%s"\nAPIVersion: 2\n' "$v" > "$install/player/$v/mod_info.yaml"
    printf '{"workshopItem":"moono","version":"%s"}\n' "$v" > "$install/player/$v/moono.json"
done
printf github > "$install/state/origin"
printf '%s' "$old" > "$install/state/current"
cp "$install/player/$old/OniMoono.exe" "$install/player/$old/OniMoonoHost.dll" "$install/"
export ONI_HOST_NO_DIALOG=1 ONI_LAUNCHER_STEAM=off ONI_ONIMAXXING=off ONI_LAUNCHER_OFFLINE=1 ONI_UPDATE_RELEASES_URL=none \
    ONI_MOONO_ALLOW_MULTIPLE=1 ONI_LAUNCHER_NO_GAME=1 ONI_LAUNCHER_SCRIPT="wait:200;quit"
export WSLENV="${WSLENV:+$WSLENV:}ONI_HOST_NO_DIALOG:ONI_LAUNCHER_STEAM:ONI_ONIMAXXING:ONI_LAUNCHER_OFFLINE:ONI_UPDATE_RELEASES_URL:ONI_MOONO_ALLOW_MULTIPLE:ONI_LAUNCHER_NO_GAME:ONI_LAUNCHER_SCRIPT"
files() { find "$install/player/$1" -type f ! -name .in-use 2> /dev/null | wc -l; }
fail=0
check() {
    local what=$1
    shift
    if "$@"; then echo "ok   $what"; else echo "FAIL $what"; fail=1; fi
}
start() {
    local rc=0
    timeout 120 "$install/OniMoono.exe" --game "${ONI_WIN_GAME_DIR:-E:\\oni-builds\\oni-win-766861}" --run-home "$stage_win\\home" --launcher on \
        --native-override "steam_api64=$stage_win\\steamstub\\steam_api64.dll" -screen-fullscreen 0 -monitor "${ONI_WIN_MONITOR:-2}" --no-focus \
        > "$stage/start.txt" 2>&1 || rc=$?
    log="$stage/home/AppData/LocalLow/Klei/Oxygen Not Included/oni-moono/launcher.log"
    grep -h "install:" "$stage/start.txt" "$log" || true
    check "$1: started and quit" [ "$rc" = 0 ]
    check "$1: plays $new" grep -q "launcher: player folder $new" "$log"
}
whole=$(files "$old")
start "the update"
check "the older version is left whole while in use" [ "$(files "$old")" = "$whole" ]
start "the next start"
check "the older version is deleted" [ ! -e "$install/player/$old" ]
check "the newer one is alone" [ "$(find "$install/player" -mindepth 1 -maxdepth 1 | wc -l)" = 1 ]
exit "$fail"
