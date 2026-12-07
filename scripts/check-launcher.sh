#!/usr/bin/env bash
# The Moono launcher's window on Linux (docs/LAUNCHER.md, "Testing"), under a private Xvfb in a
# run home of its own: its pages drawn (ONI_LAUNCHER_CAPTURE) and a script of clicks
# (ONI_LAUNCHER_SCRIPT) whose writes are checked: a tweak's switch into settings.json, the
# sandbox's level and an allowed website into the policy file, a mod's check box into mods.json;
# and without Steam (an Epic copy's state) the Mods page leaves the Workshop's parts out.
#   scripts/check-launcher.sh [OUT]       (OUT: where the PNGs go; default out/check-launcher)
# Needs Xvfb and a built host (ONI_CONFIG, default debug). Queues itself as a linux-player job.
set -euo pipefail
source "$(dirname "$0")/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind linux-player --label "check-launcher" -- "$root/scripts/check-launcher.sh" "$@"
out="$(realpath -m "${1:-$root/out/check-launcher}")"
rm -rf "$out"; mkdir -p "$out"
home="$out/home"
gs="$home/config/unity3d/Klei/Oxygen Not Included"
sb="$home/data/oni-moono/sandbox"
mkdir -p "$gs/mods/Local/MyLocalMod" "$sb"
cat > "$gs/mods/mods.json" <<'JSON'
{"version":1,"mods":[{"label":{"distribution_platform":0,"id":"MyLocalMod","title":"My Local Mod","version":1},"status":1,"enabled":false,"enabledForDlc":[""],"crash_count":0,"reinstall_path":null,"staticID":"me.local"},
 {"label":{"distribution_platform":1,"id":"3468585385","title":"Blueprints Expanded","version":1},"status":1,"enabled":false,"enabledForDlc":[""],"crash_count":0,"reinstall_path":null,"staticID":"be"}]}
JSON
printf 'title: My Local Mod\ndescription: A mod of its own.\n' > "$gs/mods/Local/MyLocalMod/mod.yaml"
printf 'version: 0.3.1\n' > "$gs/mods/Local/MyLocalMod/mod_info.yaml"
printf '{"kind":"network","target":"updates.example.net","mod":"Mod Updater","time":"%s"}\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > "$sb/blocked.jsonl"
disp=":$((240 + RANDOM % 40))"
Xvfb "$disp" -screen 0 1400x900x24 -nolisten tcp >/dev/null 2>&1 &
xvfb=$!
trap 'kill $xvfb 2>/dev/null || true' EXIT
sleep 1
player="${ONI_PLAYER_DIR:-$root/out/bin/OniMoono.Host/${ONI_CONFIG:-debug}}/OniMoono"
run() {
    env DISPLAY="$disp" XDG_CONFIG_HOME="$home/config" XDG_DATA_HOME="$home/data" XDG_CACHE_HOME="$home/cache" \
        ONI_LAUNCHER_STEAM=off ONI_ONIMAXXING=off ONI_LAUNCHER_OFFLINE=1 ONI_UPDATE_RELEASES_URL=none ONI_MOONO_ALLOW_MULTIPLE=1 "$@" \
        timeout 120 "$root/scripts/contain.sh" "$player" --game "$game" --launcher on >> "$out/stdout.txt" 2>&1
}
fail=0
# check NAME COMMAND...: the command's success as a pass.
check() { local name=$1; shift; if "$@"; then echo "ok   $name"; else echo "FAIL $name"; fail=1; fi; }
# shellcheck disable=SC2329  # (called through check)
pages() { [ "$(find "$out/pages" -name '*.png' | wc -l)" -ge 10 ]; }
# shellcheck disable=SC2329  # (called through check)
base_off() { python3 -c 'import json, sys; m = json.load(open(sys.argv[1]))["mods"][0]; sys.exit(0 if "" not in m["enabledForDlc"] else 1)' "$1"; }
run ONI_LAUNCHER_CAPTURE="$out/pages"
check "every page drawn" pages
run ONI_LAUNCHER_SCRIPT="page:group:SIMULATION;click:switch:fast-jobs;page:sandbox;click:level:Strict;click:site;type:example.org;key:enter;click:allow:0;page:mods;click:modon:0:MyLocalMod;has:filter:all;has:filter:outdated;has:check-updates;has:update-before-play;click:mod:1:3468585385;has:workshop-page;has:all-notes;capture:$out/after.png;quit"
settings="$gs/oni-moono/settings.json"
check "a switch writes settings.json" grep -q '"fast-jobs": false' "$settings"
check "the sandbox needs the launcher: on in settings.json" grep -q '"launcher": true' "$settings"
check "the level goes into the policy file" grep -q '"level": "strict"' "$sb/policy.json"
check "a typed website is allowed" grep -q '"example.org"' "$sb/policy.json"
check "Allow adds a refused website" grep -q '"updates.example.net"' "$sb/policy.json"
check "a check box turns a mod off for the base game" base_off "$gs/mods/mods.json"
log="$gs/oni-moono/launcher.log"
check "the launcher's log" grep -q "launcher: Quit" "$log"
# No Steam (ONI_LAUNCHER_STEAM=off here; an Epic copy has none): the Workshop's parts are left out.
check "the filters without Steam: All" grep -q "has filter:all: yes" "$log"
for widget in filter:outdated check-updates update-before-play workshop-page all-notes; do
    check "no $widget without Steam" grep -q "has $widget: no" "$log"
done
[ "$fail" = 0 ] || { echo "== launcher.log"; tail -30 "$gs/oni-moono/launcher.log"; }
exit $fail
