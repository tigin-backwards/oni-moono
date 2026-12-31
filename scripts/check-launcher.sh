#!/usr/bin/env bash
# The Moono launcher's window on Linux (under a private Xvfb) or macOS (docs/LAUNCHER.md,
# "Testing"), in a run home of its own: its pages drawn, dark and light (ONI_LAUNCHER_CAPTURE), and a script of clicks
# (ONI_LAUNCHER_SCRIPT) whose writes are checked: a tweak's switch into settings.json, the
# sandbox's level, an allowed website and allowed folders into the policy file, a mod's check box
# into mods.json;
# and without Steam (an Epic copy's state) the Mods page leaves the Workshop's parts out; then
# the same by the keyboard alone (Tab, the arrows, Enter, Space, Escape); the Load picker; and the
# pages in German, Japanese, Korean, Chinese and Russian (every string translated, no button label cut).
#   scripts/check-launcher.sh [OUT]       (OUT: where the PNGs go; default out/check-launcher)
# Linux: needs Xvfb and a built host (ONI_CONFIG, default debug); queues itself as a linux-player
# job. macOS (the runner, .github/workflows/macos-launcher.yml): PLAYER and ONI_GAME_DIR name the
# published player and the game.
set -euo pipefail
source "$(dirname "$0")/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind linux-player --label "check-launcher" --env PLAYER -- "$root/scripts/check-launcher.sh" "$@"
out="${1:-$root/out/check-launcher}"
rm -rf "$out"; mkdir -p "$out"
out="$(cd "$out" && pwd)"
home="$out/home"
mac=; [ "$(uname -s)" = Darwin ] && mac=1
if [ -n "$mac" ]; then
    # --run-home on macOS: its Library, as MacUserFolders and the sandbox's launcher place them.
    gs="$home/Library/Application Support/unity.Klei.Oxygen Not Included"
    sb="$home/Library/Application Support/oni-moono/sandbox"
else
    gs="$home/config/unity3d/Klei/Oxygen Not Included"
    sb="$home/data/oni-moono/sandbox"
fi
mkdir -p "$gs/mods/Local/MyLocalMod" "$gs/mods/Local/RichMod" "$sb"
# (RichMod: a title in TextMeshPro's rich text, as the game's Mods screen draws it.)
cat > "$gs/mods/mods.json" <<'JSON'
{"version":1,"mods":[{"label":{"distribution_platform":0,"id":"MyLocalMod","title":"My Local Mod","version":1},"status":1,"enabled":false,"enabledForDlc":["","EXPANSION1_ID"],"crash_count":0,"reinstall_path":null,"staticID":"me.local"},
 {"label":{"distribution_platform":1,"id":"3468585385","title":"Blueprints Expanded","version":1},"status":1,"enabled":false,"enabledForDlc":[""],"crash_count":0,"reinstall_path":null,"staticID":"be"},
 {"label":{"distribution_platform":0,"id":"RichMod","title":"<color=#C7ADFF>Universal Electrolyzer</color> <b>Plus</b>","version":1},"status":1,"enabled":true,"enabledForDlc":["","EXPANSION1_ID"],"crash_count":0,"reinstall_path":null,"staticID":"me.rich"}]}
JSON
printf 'title: My Local Mod\ndescription: A mod of its own.\n' > "$gs/mods/Local/MyLocalMod/mod.yaml"
printf "title: '<color=#C7ADFF>Universal Electrolyzer</color> <b>Plus</b>'\ndescription: 'Splits <color=#FF6060>any</color> liquid, <i>fast</i>.'\n" > "$gs/mods/Local/RichMod/mod.yaml"
printf 'version: 0.3.1\n' > "$gs/mods/Local/MyLocalMod/mod_info.yaml"
printf '{"kind":"network","target":"updates.example.net","mod":"Mod Updater","time":"%s"}\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > "$sb/blocked.jsonl"
# A file refused an hour before (the second row): Allow shares its folder. The folders typed in
# (shared holds a program: Read and write says it is shared to read).
mkdir -p "$home/docs" "$home/shared" "$home/kb"
: > "$home/shared/run.sh"
printf '{"kind":"file","target":"%s","mod":"Notes Mod","time":"%s"}\n' "$home/docs/notes.txt" \
    "$(python3 -c 'import datetime; print((datetime.datetime.now(datetime.timezone.utc) - datetime.timedelta(hours=1)).strftime("%Y-%m-%dT%H:%M:%SZ"))')" >> "$sb/blocked.jsonl"
# ONI_LAUNCHER_NO_GAME: a game another job runs doesn't stop the mods from changing here.
# Each launcher run ends after 120 s (coreutils' timeout; on macOS, which lacks it, a wait here):
# a run that hangs is a FAIL and the checks go on. Its log is kept in logs/ (the launcher writes
# launcher.log anew each start). ended STATUS: the run's status, a timeout reported.
runs=0
ended() {
    case $1 in
        124 | 142) echo "FAIL a launcher run ended after 120 s (logs/$runs.log)"; fail=1; return 0 ;;
        *) return "$1" ;;
    esac
}
player="${PLAYER:-${ONI_PLAYER_DIR:-$root/out/bin/OniMoono.Host/${ONI_CONFIG:-debug}}/OniMoono}"
# A checkout that never built the screen-reader library: said now, not by the last checks failing.
if [ -z "$mac" ] && [ ! -f "$(dirname "$player")/libaccesskit.so" ]; then
    echo "check-launcher: nothing ran, no libaccesskit.so beside $player (scripts/build-accesskit.sh, then build src/OniMoono.Host)" >&2
    exit 2
fi
if [ -n "$mac" ]; then
    # (A run still going after 120 s: the screen and its threads' stacks (sample, its children's
    # too) kept beside its log before it is stopped.)
    launch() {
        env ONI_LAUNCHER_NO_GAME=1 ONI_LAUNCHER_STEAM=off ONI_ONIMAXXING=off ONI_LAUNCHER_OFFLINE=1 ONI_UPDATE_RELEASES_URL=none ONI_MOONO_ALLOW_MULTIPLE=1 "$@" \
            "$player" --game "$game" --run-home "$home" --launcher on >> "$out/stdout.txt" 2>&1 &
        local pid=$! tenths=0
        while kill -0 "$pid" 2> /dev/null && [ "$tenths" -lt 1200 ]; do sleep 0.1; tenths=$((tenths + 1)); done
        if kill -0 "$pid" 2> /dev/null; then
            mkdir -p "$out/logs"
            screencapture -x "$out/logs/$runs-hung.png" 2> /dev/null || true
            for p in "$pid" $(pgrep -P "$pid" || true); do sample "$p" 3 -file "$out/logs/$runs-hung-$p.txt" > /dev/null 2>&1 || true; done
            # (Its child first: the native host runs the launcher in one.)
            for p in $(pgrep -P "$pid" || true); do kill -KILL "$p" 2> /dev/null || true; done
            kill -ALRM "$pid" 2> /dev/null || true
        fi
        wait "$pid" || ended $?
    }
else
    disp=":$((240 + RANDOM % 40))"
    Xvfb "$disp" -screen 0 1400x900x24 -nolisten tcp >/dev/null 2>&1 &
    xvfb=$!
    trap 'kill $xvfb 2>/dev/null || true' EXIT
    sleep 1
    launch() {
        env DISPLAY="$disp" XDG_CONFIG_HOME="$home/config" XDG_DATA_HOME="$home/data" XDG_CACHE_HOME="$home/cache" \
            ONI_LAUNCHER_NO_GAME=1 ONI_LAUNCHER_STEAM=off ONI_ONIMAXXING=off ONI_LAUNCHER_OFFLINE=1 ONI_UPDATE_RELEASES_URL=none ONI_MOONO_ALLOW_MULTIPLE=1 "$@" \
            timeout 120 "$root/scripts/contain.sh" "$player" --game "$game" --launcher on >> "$out/stdout.txt" 2>&1 || ended $?
    }
fi
# run VAR=VALUE...: the launcher with those variables, its log then kept.
run() {
    runs=$((runs + 1))
    local rc=0
    launch "$@" || rc=$?
    mkdir -p "$out/logs"
    cp "$gs/oni-moono/launcher.log" "$out/logs/$runs.log" 2> /dev/null || true
    return "$rc"
}
fail=0
# check NAME COMMAND...: the command's success as a pass.
check() { local name=$1; shift; if "$@"; then echo "ok   $name"; else echo "FAIL $name"; fail=1; fi; }
# shellcheck disable=SC2329  # (called through check)
pages() { [ "$(find "$out/pages" -name '*.png' | wc -l)" -ge 10 ]; }
# shellcheck disable=SC2329  # (called through check)
pages_light() { [ "$(find "$out/pages-light" -name '*.png' | wc -l)" -ge 10 ]; }
# (Off for the DLC the game's Mods screen shows: the base game's, or Spaced Out's where the copy has it.)
# shellcheck disable=SC2329  # (called through check)
base_off() { python3 -c 'import json, sys; m = json.load(open(sys.argv[1]))["mods"][0]; sys.exit(0 if len(m["enabledForDlc"]) == 1 else 1)' "$1"; }
# access PATH ACCESS: the policy shares PATH so (ACCESS none: not at all).
# shellcheck disable=SC2329  # (called through check)
access() { python3 -c 'import json, sys; f = {e["path"]: e["access"] for e in json.load(open(sys.argv[1])).get("folders", [])}; sys.exit(0 if f.get(sys.argv[2], "none") == sys.argv[3] else 1)' "$sb/policy.json" "$1" "$2"; }
run ONI_LAUNCHER_CAPTURE="$out/pages" ONI_LAUNCHER_THEME=dark
check "every page drawn (dark)" pages
run ONI_LAUNCHER_CAPTURE="$out/pages-light" ONI_LAUNCHER_THEME=light
check "every page drawn (light)" pages_light
# (The allowed column scrolled before the typed folder's row is clicked: in a smaller window,
# as macOS's, the row is drawn below the column's end, where a click doesn't reach it.)
run ONI_LAUNCHER_SCRIPT="page:group:SIMULATION;click:switch:fast-jobs;page:sandbox;click:level:Strict;click:site;type:example.org;key:enter;click:allow:0;click:allow:1;\
click:folder;type:$home/shared;key:enter;wait:3;hover:access:$home/docs/0;wheel:-5;wait:3;click:access:$home/shared/1;wait:20;has:sel:folder-program:$home/shared;click:folder;type:/;wait:3;has:sel:sandbox-folder-typed-warning;capture:$out/folders.png;page:mods;click:modon:0:MyLocalMod;has:filter:all;has:filter:outdated;has:check-updates;has:updates-mode/0;click:mod:1:3468585385;has:workshop-page;has:all-notes;capture:$out/after.png;quit"
settings="$gs/oni-moono/settings.json"
check "a switch writes settings.json" grep -q '"fast-jobs": false' "$settings"
check "the sandbox needs the launcher: on in settings.json" grep -q '"launcher": true' "$settings"
check "the level goes into the policy file" grep -q '"level": "strict"' "$sb/policy.json"
check "a typed website is allowed" grep -q '"example.org"' "$sb/policy.json"
check "Allow adds a refused website" grep -q '"updates.example.net"' "$sb/policy.json"
check "Allow adds a refused file's folder, to read" access "$home/docs" read
check "a typed folder is switched to read and write" access "$home/shared" read-write
check "a folder holding a program says so" grep -q "has sel:folder-program:$home/shared: yes" "$gs/oni-moono/launcher.log"
check "a typed broad folder is warned of" grep -q "has sel:sandbox-folder-typed-warning: yes" "$gs/oni-moono/launcher.log"
rm -rf "$home/docs"
check "a check box turns a mod off for the DLC shown" base_off "$gs/mods/mods.json"
log="$gs/oni-moono/launcher.log"
check "the launcher's log" grep -q "launcher: Quit" "$log"
# No Steam (ONI_LAUNCHER_STEAM=off here; an Epic copy has none): the Workshop's parts are left out.
check "the filters without Steam: All" grep -q "has filter:all: yes" "$log"
for widget in filter:outdated check-updates updates-mode/0 workshop-page all-notes; do
    check "no $widget without Steam" grep -q "has $widget: no" "$log"
done
# The keyboard alone (docs/LAUNCHER.md, "Keyboard"): every page from the sidebar by the arrows and
# Enter, a widget on each reached by Tab, Space on a mod's row and a switch, Enter on a level
# card, What's new opened by Enter and closed by Escape.
: > "$log"
run ONI_LAUNCHER_SCRIPT="key:tab;focus:launcher-search;key:tab;focus:nav:play;key:enter;wait:3;tabto:play;tabto:whats-new;key:enter;wait:3;has:close-notes;focus:close-notes;tabto:close-notes;key:escape;wait:3;has:close-notes;focus:whats-new;\
tabto:nav:play;arrowto:nav:mods;key:enter;wait:5;tabto:mod-search;tabto:nav:play;key:ctrl+f;wait:2;focus:mod-search;tabto:mod:1:3468585385;arrowto:mod:0:MyLocalMod;key:space;wait:3;\
tabto:nav:play;arrowto:nav:sandbox;key:enter;wait:3;tabto:level:Off;key:right;key:right;focus:level:Standard;key:enter;wait:3;\
has:sel:folder-missing:$home/docs;tabto:folder;type:$home/kb;key:enter;wait:3;tabto:access:$home/docs/0;key:right;key:space;wait:3;tabto:remove-folder:$home/kb;key:enter;wait:3;\
tabto:nav:play;arrowto:nav:group:SIMULATION;key:enter;wait:3;tabto:switch:fast-jobs;key:space;wait:3;capture:$out/keyboard.png;quit"
for target in play whats-new close-notes mod-search mod:1:3468585385 mod:0:MyLocalMod level:Off folder "access:$home/docs/0" "remove-folder:$home/kb" switch:fast-jobs nav:mods nav:sandbox nav:group:SIMULATION; do
    check "the keyboard reaches $target" grep -qE "(tabto|arrowto) $target: reached" "$log"
done
check "a closed dialog gives the focus back" grep -q "focus whats-new: yes" "$log"
check "a dialog has the keyboard on its button" grep -q "focus close-notes: yes" "$log"
check "Ctrl+F goes to the search" grep -q "focus mod-search: yes" "$log"
check "Tab starts at the sidebar" grep -q "focus nav:play: yes" "$log"
check "the arrows move along the level cards" grep -q "focus level:Standard: yes" "$log"
check "Enter opens What's new, Escape closes it" grep -q "has close-notes: no" "$log"
check "Space turns a mod back on" python3 -c 'import json, sys; m = json.load(open(sys.argv[1]))["mods"][0]; sys.exit(0 if len(m["enabledForDlc"]) == 2 else 1)' "$gs/mods/mods.json"
check "Enter chooses a level" grep -q '"level": "standard"' "$sb/policy.json"
check "a folder no longer there says so" grep -q "has sel:folder-missing:$home/docs: yes" "$log"
check "Enter adds a typed folder" grep -q "launcher: allowed folder $home/kb (read)" "$log"
check "the arrows and Space switch a folder's access" access "$home/docs" read-write
check "Enter on Remove removes a folder" access "$home/kb" none
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "Space flips a switch" bash -c '! grep -q "\"fast-jobs\": false" "$1"' _ "$settings"
# Updates set to Before Play when an update fails (a sample Workshop whose Blueprints Expanded update
# fails once: ONI_LAUNCHER_SAMPLE_WORKSHOP, ONI_LAUNCHER_SAMPLE_FAIL): no game, the reason, Retry
# with the keyboard's focus (Enter retries, and the retry succeeds), Play without updating.
: > "$log"
run ONI_LAUNCHER_STEAM= ONI_LAUNCHER_SAMPLE_WORKSHOP=3468585385 ONI_LAUNCHER_SAMPLE_FAIL=3468585385 \
    ONI_LAUNCHER_SCRIPT="page:mods;wait:30;click:updates-mode/1;wait:5;page:play;wait:5;play;wait:600;has:play-retry;has:play-anyway;focus:play-retry;capture:$out/play-failed.png;key:enter;wait:600;quit" || true
# (Play only after Enter's retry succeeded: the sample's second try does.)
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "a failed update stops Play" python3 -c 'import sys; t = open(sys.argv[1]).read(); k, p = t.find("script key:enter"), t.find("launcher: Play\n"); sys.exit(0 if k >= 0 and (p < 0 or p > k) else 1)' "$log"
check "a failed update says why, with Retry" grep -q "has play-retry: yes" "$log"
check "Play without updating is there" grep -q "has play-anyway: yes" "$log"
check "Retry has the keyboard's focus" grep -q "focus play-retry: yes" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "Enter retries" bash -c '[ "$(grep -c "launcher: updating Blueprints Expanded" "$1")" -ge 2 ]' _ "$log"
# Updates (docs/LAUNCHER.md, "Paused mods and Manual"), with the sample Workshop's update waiting:
# Manual written to settings.json, the Play page's line and Review updates opening Out of date,
# leaving Manual asked first (Stay in Manual keeps it, Switch leaves), a row's pause button
# pausing the mod (pausedMods, its status Paused, the Paused tab) by the pointer, and resuming it
# by the keyboard.
: > "$log"
run ONI_LAUNCHER_STEAM= ONI_LAUNCHER_SAMPLE_WORKSHOP=3468585385 ONI_LAUNCHER_NO_GAME=1 \
    ONI_LAUNCHER_SCRIPT="page:mods;wait:30;click:updates-mode/2;wait:3;has:pause:1:3468585385;capture:$out/mods-manual.png;page:play;wait:3;has:review-updates;capture:$out/play-manual.png;\
click:review-updates;wait:3;has:filter:outdated;click:updates-mode/0;wait:3;has:leave-manual-yes;capture:$out/leave-manual.png;click:backdrop;wait:3;has:leave-manual-no;click:leave-manual-no;wait:3;\
click:updates-mode/0;wait:3;click:leave-manual-yes;wait:3;has:leave-manual-yes;click:filter:all;click:mod:1:3468585385;hover:pause:1:3468585385;wait:20;capture:$out/pause-tip.png;click:pause:1:3468585385;wait:3;\
has:filter:paused;has:sel:mods-updates-under;capture:$out/mods-paused.png;tabto:pause:1:3468585385;focus:pause:1:3468585385;key:space;wait:3;\
key:left;focus:mod:1:3468585385;key:right;focus:pause:1:3468585385;key:left;arrowto:mod:0:MyLocalMod;quit"
check "Manual is written to settings.json" grep -q "launcher: updates Manual, 0 paused" "$log"
check "Manual: no pause buttons" grep -q "has pause:1:3468585385: no" "$log"
check "Manual: the Play page's line and Review updates" grep -q "has review-updates: yes" "$log"
check "leaving Manual with an upload waiting asks first" grep -q "has leave-manual-yes: yes" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "and a click behind the question leaves it open" bash -c 'grep -q "has leave-manual-no: yes" "$1" && ! grep -q "no widget backdrop" "$1"' _ "$log"
check "Switch leaves Manual" grep -q "has leave-manual-yes: no" "$log"
check "a paused mod shows the Paused tab and its second line" grep -q "has sel:mods-updates-under: yes" "$log"
check "Left and Right go between a row and its pause button" grep -q "focus mod:1:3468585385: yes" "$log"
check "Down goes from row to row past the pause buttons" grep -qE "arrowto mod:0:MyLocalMod: reached" "$log"
check "the pause button is reached by Tab" grep -qE "tabto pause:1:3468585385: reached" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "Space on the pause button resumes the mod" bash -c '[ "$(grep "launcher: updates " "$1" | tail -1 | grep -c "InGame, 0 paused")" = 1 ]' _ "$log"
check "a pause is written to settings.json" grep -q "launcher: updates InGame, 1 paused" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "In game after Manual: no modUpdates in settings.json" bash -c '! grep -q "\"modUpdates\"" "$1"' _ "$settings"
# (The next runs update that mod: no pause left over, whatever happened above.)
python3 -c 'import json, sys; p = sys.argv[1]; d = json.load(open(p)); d.pop("pausedMods", None); d.pop("modUpdates", None); json.dump(d, open(p, "w"))' "$settings"
# A slow install (ONI_LAUNCHER_SAMPLE_SLOW_INSTALL: a large mod's copy takes seconds) is made off
# the window's thread: the window keeps drawing (the script's steps go on) while the update is
# Installing, and it ends Updated.
steps=
for _ in $(seq 20); do steps+="wait:60;has:update:1:3468585385;"; done
: > "$log"
run ONI_LAUNCHER_STEAM= ONI_LAUNCHER_SAMPLE_WORKSHOP=3468585385 ONI_LAUNCHER_SAMPLE_SLOW_INSTALL=5000 \
    ONI_LAUNCHER_SCRIPT="page:mods;wait:30;click:update:1:3468585385;${steps}quit" || true
check "a slow install ends Updated" grep -q "Blueprints Expanded (3468585385) updated to the upload" "$log"
# (Steps logged between the copy's start and its end.)
check "the window draws while a mod installs" python3 -c 'import sys; t = open(sys.argv[1]).read(); a, b = t.find("install is current"), t.find("(3468585385) updated to the upload"); sys.exit(0 if 0 <= a < b and t.count("script has", a, b) >= 2 else 1)' "$log"
# Files may be missing (docs/LAUNCHER.md): a made-up Steam (ONI_MOONO_STEAM_ROOTS) whose acf
# records Blueprints Expanded, with no game copy of it: the log says so, its row has Update
# though the sample Workshop has no update for it, and Update installs it again (then checks
# again: the sample's install writes nothing, so it still says so).
steam_root="$out/steam"
mkdir -p "$steam_root/steamapps/workshop/content/457140/3468585385"
printf 'title: Blueprints Expanded\n' > "$steam_root/steamapps/workshop/content/457140/3468585385/mod.yaml"
printf '"AppWorkshop"\n{\n\t"WorkshopItemsInstalled"\n\t{\n\t\t"3468585385"\n\t\t{\n\t\t\t"size"\t\t"27"\n\t\t\t"timeupdated"\t\t"1"\n\t\t\t"manifest"\t\t"1"\n\t\t}\n\t}\n}\n' \
    > "$steam_root/steamapps/workshop/appworkshop_457140.acf"
: > "$log"
run ONI_LAUNCHER_STEAM= ONI_LAUNCHER_SAMPLE_WORKSHOP=1 ONI_MOONO_STEAM_ROOTS="$steam_root" \
    ONI_LAUNCHER_SCRIPT="page:mods;wait:30;has:update:1:3468585385;capture:$out/files-missing.png;click:update:1:3468585385;wait:60;quit" || true
check "a mod without its game copy is logged" grep -q "mods: Blueprints Expanded (Workshop 3468585385): files may be missing: the game's copy of it is missing" "$log"
check "its row has Update" grep -q "has update:1:3468585385: yes" "$log"
check "Update installs it again" grep -q "Blueprints Expanded (3468585385) updated to the upload" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "and checks its files again" bash -c '[ "$(grep -c "(Workshop 3468585385): files may be missing" "$1")" -ge 2 ]' _ "$log"
# Selectable text: a double click selects a word of the mod panel's title, Ctrl+C copies it,
# Ctrl+A then the whole title.
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;click:mod:1:3468585385;wait:10;dblclick:sel:title;wait:3;key:ctrl+c;wait:2;clipboard;key:ctrl+a;wait:2;key:ctrl+c;wait:2;clipboard;capture:$out/selection.png;quit"
check "a double click selects a word, Ctrl+C copies it" grep -q "script clipboard: Blueprints$" "$log"
check "Ctrl+A selects the whole text" grep -q "script clipboard: Blueprints Expanded$" "$log"
# Programs that paste the copied text and close before the answer (Linux): X's error for it once
# ended the launcher.
if [ -z "$mac" ]; then
    : > "$log"
    while sleep 0.3; do python3 -I "$root/scripts/x11-paste-gone.py" "$disp" || true; done > "$out/paste-gone.txt" 2>&1 & pasting=$!
    run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;click:mod:1:3468585385;wait:10;dblclick:sel:title;wait:3;key:ctrl+c;wait:300;clipboard;quit" || true
    kill "$pasting"; wait "$pasting" 2> /dev/null || true
    check "a program that pastes and closes was answered" grep -q yes "$out/paste-gone.txt"
    check "and the launcher stays open" grep -q "script clipboard: Blueprints$" "$log"
fi
# A drag goes on from the title into the lines under it, up as well as down; Shift+click takes the
# selection there.
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;click:mod:1:3468585385;wait:10;press:sel:title@0;wait:2;move:sel:meta@2000;wait:3;release;wait:2;key:ctrl+c;wait:2;clipboard;capture:$out/selection-across.png;\
press:sel:meta@2000;wait:2;move:sel:title@0;wait:3;release;wait:2;key:ctrl+c;wait:2;clipboard;click:sel:title@0;wait:2;shiftclick:sel:meta@2000;wait:3;key:ctrl+c;wait:2;clipboard;quit"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "a selection goes on into the next text, dragged down or up or with Shift+click" bash -c '[ "$(grep -A1 "script clipboard: Blueprints Expanded$" "$1" | grep -c "3468585385$")" = 3 ]' _ "$log"
# From a double click the drag goes on by words, in read-only text and in a text box.
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;click:mod:1:3468585385;wait:10;dblpress:sel:title@4;wait:2;move:sel:title@130;wait:3;release;wait:2;key:ctrl+c;wait:2;clipboard;\
click:mod-search;type:alpha beta gamma;wait:2;dblpress:mod-search@40;wait:2;move:mod-search@75;wait:3;release;wait:2;key:ctrl+c;wait:2;clipboard;value:mod-search;quit"
check "a double click dragged on selects by words" grep -q "script clipboard: Blueprints Expanded$" "$log"
check "in a text box too" grep -q "script clipboard: alpha beta$" "$log"
# The right click's menu: on text (its paragraph, or what is selected), in a text box (cut, undone,
# pasted) and on a link; the Menu key and the arrows as well.
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;click:mod:1:3468585385;wait:10;rightclick:sel:title;wait:3;capture:$out/menu-text.png;click:menu:copy;wait:3;has:menu;clipboard;\
click:mod-search;type:electro;wait:2;key:ctrl+a;rightclick:mod-search@50;wait:3;capture:$out/menu-field.png;click:menu:cut;wait:3;clipboard;value:mod-search;\
rightclick:mod-search;wait:3;click:menu:undo;wait:3;value:mod-search;key:end;key:menu;wait:3;key:down;key:down;wait:2;key:enter;wait:3;value:mod-search;key:escape;\
rightclick:version;wait:3;click:menu:copy-link;wait:3;clipboard;rightclick:version;wait:3;key:escape;wait:3;has:menu:copy-link;quit"
check "right click, Copy copies a text" grep -q "script clipboard: Blueprints Expanded$" "$log"
check "Copy closes the menu" grep -q "has menu: no" "$log"
check "Cut in a text box" grep -q "script clipboard: electro$" "$log"
check "Cut empties it" grep -qF "value mod-search: [] " "$log"
check "Undo brings it back" grep -qF "value mod-search: [electro] " "$log"
check "the Menu key, the arrows and Enter paste" grep -qF "value mod-search: [electroelectro] " "$log"
check "Copy link copies a link's address" grep -q "script clipboard: https://github.com/tigin-backwards/oni-moono/releases" "$log"
check "Escape closes the menu" grep -q "has menu:copy-link: no" "$log"
# The sort's menu by the keyboard: the order in use has the focus, Enter chooses, the control has it back.
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;tabto:sort;key:enter;wait:3;focus:sort:NameAscending;key:down;key:enter;wait:3;has:sort:Added;focus:sort;key:enter;wait:3;focus:sort:NameDescending;key:up;key:enter;wait:3;click:sort;wait:3;has:sort:Updated;click:sort;wait:3;has:sort:Enabled;quit"
check "the sort menu takes the keyboard" grep -q "focus sort:NameAscending: yes" "$log"
check "Enter chooses an order and closes the menu" grep -q "has sort:Added: no" "$log"
check "its control has the keyboard back" grep -q "focus sort: yes" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "a click on the control opens the menu, another closes it" bash -c 'grep -q "has sort:Updated: yes" "$1" && grep -q "has sort:Enabled: no" "$1"' _ "$log"
check "the order chosen is the one in use" grep -q "focus sort:NameDescending: yes" "$log"
# Back and forward: the pages as they were left, a dialog closed first, a page's own way forward dropped.
: > "$log"
altleft="key:alt+left"
[ -z "$mac" ] || altleft=back
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;click:mod:0:RichMod;wait:5;click:add-mod;wait:5;click:nav:group:SIMULATION;wait:5;hover:switch:fast-jobs;wheel:-40;wait:10;visible:switch:fast-jobs;click:nav:sandbox;wait:5;$altleft;wait:5;visible:switch:fast-jobs;visible:switch:direct-rail-bridges;\
back;wait:5;has:add-choose;back;wait:5;has:mod-settings;has:open-folder;click:nav:play;wait:5;click:whats-new;wait:5;back;wait:5;has:close-notes;has:whats-new;forward;wait:5;has:whats-new;back;wait:5;has:mod-search;capture:$out/back.png;quit"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "Alt+Left goes back to a page scrolled as it was" bash -c 'grep -q "visible switch:fast-jobs: no" "$1" && grep -q "visible switch:direct-rail-bridges: yes" "$1"' _ "$log"
check "Back closes a dialog and stays on its page" grep -q "has close-notes: no" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "then goes to the page before" bash -c '[ "$(grep -c "has whats-new: yes" "$1")" = 2 ] && grep -q "has mod-search: yes" "$1"' _ "$log"
# Turn all off (Reset section) is its own Undo; Escape leaves a saved address as it is.
: > "$log"
cp "$settings" "$out/settings.kept"
run ONI_LAUNCHER_SCRIPT="page:group:SIMULATION;wait:3;click:section-action;wait:3;click:section-action;wait:3;page:group:OPTIONS_SYSTEM;wait:3;tabto:mirror;type:https://example.org/;key:escape;wait:3;value:mirror;quit"
check "Undo puts a section back" python3 -c 'import json, sys; a, b = (json.load(open(p)).get("gameTweaks", {}) for p in sys.argv[1:]); sys.exit(0 if a == b else 1)' "$out/settings.kept" "$settings"
check "Escape keeps the Download through address" grep -qF "value mirror: [https://example.org/]" "$log"
cp "$out/settings.kept" "$settings"
# A long list by Page Down, End and Home, and a page of settings scrolled by them.
cp "$gs/mods/mods.json" "$out/mods.json.kept"
python3 -c 'import json, sys
p = sys.argv[1]; d = json.load(open(p))
d["mods"] += [{**d["mods"][0], "label": {**d["mods"][0]["label"], "id": "Zz%02d" % i, "title": "Zz %02d" % i}, "staticID": "zz%02d" % i} for i in range(40)]
json.dump(d, open(p, "w"))' "$gs/mods/mods.json"
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;tabto:mod:1:3468585385;key:pagedown;wait:3;focus:paged;key:end;wait:3;focus:mod:0:Zz39;visible:mod:0:Zz39;key:pageup;wait:3;focus:paged-up;key:home;wait:3;focus:mod:1:3468585385;\
page:group:SIMULATION;wait:5;key:end;wait:3;visible:switch:fast-jobs;key:home;wait:3;visible:switch:fast-jobs;quit"
# The same list by typing a name (Space in it, too), and by a finger: a swipe scrolls and selects no
# mod, a tap selects one, a finger held on a text opens its menu.
cp "$log" "$out/paging.log"
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;tabto:mod:1:3468585385;key:z;key:z;key:space;key:2;wait:3;focus:mod:0:Zz20;visible:mod:0:Zz20;wait:90;key:b;wait:3;focus:mod:1:3468585385;quit"
check "typing goes to the mod of that name, in view" grep -q "visible mod:0:Zz20: yes" "$log"
check "with the keyboard's focus" grep -q "focus mod:0:Zz20: yes" "$log"
check "after a pause it starts over" grep -q "focus mod:1:3468585385: yes" "$log"
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;touch:mod:0:Zz03;wait:2;swipe:-60;wait:2;swipe:-60;wait:2;swipe:-60;wait:2;visible:mod:1:3468585385;wait:20;release;wait:3;has:sel:title;touch:mod:0:Zz04;wait:2;release;wait:10;\
dblclick:sel:title;wait:3;key:ctrl+a;wait:2;key:ctrl+c;wait:2;clipboard;touch:sel:title;wait:60;has:menu:copy;release;wait:3;has:menu:select-all;capture:$out/touch.png;quit"
cp "$out/mods.json.kept" "$gs/mods/mods.json"
check "a swipe scrolls the list" grep -q "has mod:1:3468585385: no\|visible mod:1:3468585385: no" "$log"
check "a tap selects a mod" grep -q "script clipboard: Zz 04$" "$log"
check "a finger held still opens the menu" grep -q "has menu:copy: yes" "$log"
check "which stays as it lifts" grep -q "has menu:select-all: yes" "$log"
cat "$out/paging.log" >> "$log"
check "Page Down goes a page down the list" grep -qE "focus paged: no \(mod:0:Zz0[4-9]|focus paged: no \(mod:0:Zz1" "$log"
check "End goes to the list's last row, in view" grep -q "focus mod:0:Zz39: yes" "$log"
check "the last row shows" grep -q "visible mod:0:Zz39: yes" "$log"
check "Page Up goes a page back" grep -qE "focus paged-up: no \(mod:0:Zz[23]" "$log"
check "Home goes to the first row" grep -q "focus mod:1:3468585385: yes" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "End and Home scroll a page" bash -c '[ "$(grep -o "visible switch:fast-jobs: .*" "$1" | tr "\n" " ")" = "visible switch:fast-jobs: no visible switch:fast-jobs: yes " ]' _ "$log"
if [ -z "$mac" ]; then
    # The window's place: a kept one from a monitor that is gone (and too large) comes back whole
    # on this one; a kept one that fits stays.
    place() { python3 -c 'import json, sys; w = json.load(open(sys.argv[1]))["window"]; print(w["x"], w["y"], round(w["w"]), round(w["h"]))' "$gs/oni-moono/launcher-state.json"; }
    keep() { python3 -c 'import json, sys; json.dump({"modSort": "NameAscending", "window": dict(zip("xywh", map(int, sys.argv[2:])))}, open(sys.argv[1], "w"))' "$gs/oni-moono/launcher-state.json" "$@"; }
    keep 60 90 1000 650
    run ONI_LAUNCHER_SCRIPT="wait:40;quit"
    check "the window opens where it was ($(place))" [ "$(place)" = "60 90 1000 650" ]
    keep 5000 90 2000 1500
    run ONI_LAUNCHER_SCRIPT="wait:40;quit"
    read -r wx wy ww wh <<< "$(place)"
    check "a window from a monitor that is gone fits this one ($wx $wy $ww $wh)" [ $((wx >= 0 && wy >= 0 && wx + ww <= 1400 && wy + wh <= 900)) = 1 ]
    keep 140 100 1120 700
fi
# Read-only text outside the panel too: the Play page's heading.
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:play;wait:10;dblclick:sel:play-heading;wait:3;key:ctrl+c;wait:2;clipboard;key:ctrl+a;wait:2;key:ctrl+c;wait:2;clipboard;quit"
check "a page's heading can be selected and copied" grep -q "script clipboard: Oxygen$" "$log"
check "Ctrl+A selects the whole heading" grep -q "script clipboard: Oxygen Not Included$" "$log"
# The FPS limit, a number typed (saved as it becomes one in its range), one out of it (said, not
# saved, and the saved one back when the field is left), then none.
fpsrow=number:max-frame-rate
run ONI_LAUNCHER_SCRIPT="page:group:OPTIONS_GRAPHICS;wait:3;click:$fpsrow;type:141;wait:3;capture:$out/fps-limit.png;click:$fpsrow;key:ctrl+a;type:12;wait:3;has:sel:number-wrong:max-frame-rate;capture:$out/fps-limit-range.png;tabto:nav:play;wait:3;value:$fpsrow;quit"
check "a typed FPS limit is saved" grep -q '"maxFrameRate": 141' "$settings"
log="$gs/oni-moono/launcher.log"
check "a number out of the FPS limit's range is said" grep -q "has sel:number-wrong:max-frame-rate: yes" "$log"
check "and leaving the field puts the saved one back" grep -qF "value $fpsrow: [141]" "$log"
run ONI_LAUNCHER_SCRIPT="page:group:OPTIONS_GRAPHICS;wait:3;click:$fpsrow;key:ctrl+a;key:backspace;wait:3;quit"
fpslimit=$(grep -c maxFrameRate "$settings" || true)
check "an empty FPS limit is none" [ "$fpslimit" = 0 ]
run ONI_LAUNCHER_SCRIPT="page:group:OPTIONS_GRAPHICS;wait:3;click:number:background-max-frame-rate;type:30;wait:3;capture:$out/fps-limit-background.png;quit"
check "a typed background FPS limit is saved" grep -q '"backgroundMaxFrameRate": 30' "$settings"
run ONI_LAUNCHER_SCRIPT="page:group:OPTIONS_GRAPHICS;wait:3;click:switch:background-draw-less;wait:3;capture:$out/draw-less.png;quit"
check "drawing less in the background is saved" grep -q '"backgroundDrawLess": true' "$settings"
run ONI_LAUNCHER_SCRIPT="page:group:OPTIONS_GRAPHICS;wait:3;click:switch:background-draw-less;wait:3;quit"
run ONI_LAUNCHER_SCRIPT="page:group:OPTIONS_GRAPHICS;wait:3;click:number:background-max-frame-rate;key:ctrl+a;key:backspace;wait:3;quit"

# A text field's editing (docs/LAUNCHER.md, "Keyboard, pointer and contrast"): the Sandbox page's
# site field typed into, then undo and redo (typing undone a word at a time), a word deleted,
# Shift with the word key selecting, cut, paste, a double click selecting a word, a triple click
# all of it, typing over the selection, a drag and a Shift+click selecting, and a text longer
# than the field scrolling to keep the caret in view.
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:sandbox;wait:5;click:site;type:hello\\s;type:world;wait:2;value:site;key:ctrl+z;wait:2;value:site;\
key:ctrl+shift+z;wait:2;value:site;key:word+backspace;wait:2;value:site;key:ctrl+z;wait:2;key:home;key:shift+word+right;wait:2;key:ctrl+x;wait:2;clipboard;value:site;\
key:ctrl+z;wait:2;value:site;key:end;key:ctrl+v;wait:2;value:site;dblclick:site@14;wait:2;value:site;tripleclick:site;wait:2;value:site;\
type:abc;wait:2;value:site;key:ctrl+z;wait:2;value:site;press:site@11;move:site@60;wait:2;release;wait:2;value:site;\
click:site@11;wait:2;shiftclick:site@60;wait:2;value:site;key:ctrl+a;key:ctrl+c;key:end;key:ctrl+v;key:ctrl+v;key:ctrl+v;key:ctrl+v;key:ctrl+v;key:ctrl+v;wait:2;value:site;\
key:home;wait:2;value:site;key:escape;wait:2;value:site;key:ctrl+z;wait:2;value:site;capture:$out/field.png;quit"
check "typing goes into the field" grep -q "value site: \[hello world\] selection 11-11" "$log"
check "Ctrl+Z undoes the last typed word" grep -q "value site: \[hello \] selection 6-6" "$log"
check "Ctrl+Shift+Z redoes it" python3 -c 'import sys; t = open(sys.argv[1]).read(); a = t.find("value site: [hello ] selection 6-6"); sys.exit(0 if a >= 0 and "value site: [hello world]" in t[a:a + 400] else 1)' "$log"
check "Ctrl+Shift+Right selects a word, Ctrl+X cuts it" grep -q "script clipboard: hello$" "$log"
check "the cut leaves the rest" grep -q "value site: \[ world\] selection 0-0" "$log"
check "Ctrl+Z puts the cut back, selected" grep -q "value site: \[hello world\] selection 0-5" "$log"
check "Ctrl+V pastes at the caret" grep -q "value site: \[hello worldhello\] selection 16-16" "$log"
check "a double click selects a word" grep -q "value site: \[hello worldhello\] selection 0-5 caret 5" "$log"
check "a triple click selects all" grep -q "value site: \[hello worldhello\] selection 0-16" "$log"
check "typing replaces the selection" grep -q "value site: \[abc\] selection 3-3" "$log"
check "a drag and a Shift+click select" python3 -c 'import re, sys; sys.exit(0 if len(re.findall(r"value site: \[hello worldhello\] selection 0-([1-9]|1[0-5]) caret ([1-9]|1[0-5]) ", open(sys.argv[1]).read())) >= 2 else 1)' "$log"
check "a long text scrolls to keep the caret in view" grep -qE "value site: \[(hello worldhello){7}\] selection 112-112 caret 112 scrolled yes" "$log"
check "Home scrolls back to the start" grep -qE "value site: \[(hello worldhello){7}\] selection 0-0 caret 0 scrolled no" "$log"
check "Escape clears the field, Ctrl+Z brings it back" python3 -c 'import sys; t = open(sys.argv[1]).read(); a = t.find("value site: [] "); sys.exit(0 if a >= 0 and "value site: [" + "hello worldhello" * 7 + "]" in t[a:] else 1)' "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "a typed but unsent site isn't allowed" bash -c '! grep -q "hello" "$1"' _ "$sb/policy.json"
# The sort's menu: a click on an order over the rows sorts the list (kept in launcher-state.json)
# and leaves the selected mod as it was (the rows under the open menu don't take the click).
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;click:mod:1:3468585385;wait:5;click:sort;wait:3;click:sort:Updated;wait:3;click:sort;wait:3;click:sort:Added;wait:5;dblclick:sel:title;wait:3;key:ctrl+a;wait:2;key:ctrl+c;wait:2;clipboard;capture:$out/sorted.png;quit"
check "a sort chosen from its menu is kept" grep -q '"modSort":"Added"' "$gs/oni-moono/launcher-state.json"
check "the rows under the open menu don't take its clicks" grep -q "script clipboard: Blueprints Expanded$" "$log"
# The Load picker (docs/LAUNCHER.md, "Continue and Load"): saves made here (their headers only,
# in the DLC this copy has), three colonies, one of them saved by a much older game. The search
# leaves the colonies whose name matches, Escape clears it and then closes the dialog; a click
# opens a colony and a click on one of its saves loads it (ONI_LAUNCHER_NO_GAME: what Play would
# start, no game); Right opens a colony and Left closes it, Enter on a save loads it.
python3 - "$gs/save_files" "$game" <<'PY'
import json, os, struct, sys, time
out, game = sys.argv[1], sys.argv[2]
# (The game's data: OxygenNotIncluded_Data on Linux, inside the app on macOS.)
data = os.path.join(game, 'OxygenNotIncluded.app', 'Contents', 'Resources', 'Data')
dlc = os.path.join(data if os.path.isdir(data) else os.path.join(game, 'OxygenNotIncluded_Data'), 'StreamingAssets', 'dlc')
ids = ['EXPANSION1_ID'] if os.path.isdir(os.path.join(dlc, 'expansion1')) else ['']
now = time.time()
for n, (name, files, major) in enumerate([('Alpha Base', ['Alpha Base.sav', 'auto_save/Alpha Base Cycle 5.sav', 'auto_save/Alpha Base Cycle 4.sav'], 7),
                                         ('Beta Colony', ['Beta Colony.sav'], 7), ('Gamma Old', ['Gamma Old.sav'], 6)]):
    for k, f in enumerate(files):
        path = os.path.join(out, name, f)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        j = json.dumps({'numberOfCycles': 9 - k, 'numberOfDuplicants': 3, 'baseName': name, 'isAutoSave': k > 0, 'saveMajorVersion': major,
                        'saveMinorVersion': 38, 'dlcId': None, 'dlcIds': ids}).encode()
        open(path, 'wb').write(struct.pack('<IiIi', 1, len(j), 1, 1) + j)
        t = now - 3600 * (10 * n + k)
        os.utime(path, (t, t))
PY
: > "$log"
run ONI_LAUNCHER_NO_GAME=1 ONI_LAUNCHER_SCRIPT="page:play;wait:20;click:load;wait:10;has:*Gamma Old;click:load-search;type:BETA;wait:3;has:*Beta Colony;has:*Alpha Base;\
capture:$out/load-search.png;key:escape;wait:3;has:*Alpha Base;key:escape;wait:3;has:load-close;click:load;wait:10;click:*Alpha Base;wait:20;has:*Alpha Base Cycle 4.sav;\
capture:$out/load-open.png;click:*Alpha Base Cycle 5.sav;wait:10;quit"
check "the search leaves the colonies it matches" grep -qE "has .*/Beta Colony: yes" "$log"
check "the search leaves out the others" grep -q "has \*Alpha Base: no" "$log"
check "Escape clears the search" grep -qE "has .*/Alpha Base: yes" "$log"
check "Escape then closes the picker" grep -q "has load-close: no" "$log"
check "a colony saved by a much older game is listed" grep -qE "has .*/Gamma Old: yes" "$log"
check "a click opens a colony" grep -qE "has .*Alpha Base Cycle 4.sav: yes" "$log"
check "a click on a save loads it" grep -qE "the game starts into .*/Alpha Base/auto_save/Alpha Base Cycle 5.sav" "$log"
# A click on the page behind a dialog (docs/LAUNCHER.md): closes one with nothing to lose, but not
# from a press inside it or a double click's second press.
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:play;wait:5;click:load;wait:10;click:backdrop;wait:3;has:load-close;click:whats-new;wait:5;press:sel:whatsnew-heading;wait:1;move:backdrop;release;wait:3;has:close-notes;\
press:backdrop;move:sel:whatsnew-heading;release;wait:3;has:close-notes;dblclick:backdrop;wait:3;has:close-notes;click:backdrop;wait:3;has:close-notes;quit"
check "a click behind the Load picker closes it" grep -q "has load-close: no" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "behind What's new too, only when pressed and released there" bash -c '[ "$(grep -o "has close-notes: [a-z]*" "$1" | cut -d" " -f3 | tr "\n" ,)" = yes,yes,yes,no, ]' _ "$log"
: > "$log"
run ONI_LAUNCHER_NO_GAME=1 ONI_LAUNCHER_SCRIPT="page:play;wait:20;tabto:load;key:enter;wait:10;tabto:*Alpha Base;key:right;wait:20;has:*Alpha Base Cycle 4.sav;key:left;wait:20;has:*Alpha Base Cycle 4.sav;\
key:enter;wait:20;arrowto:*Alpha Base Cycle 4.sav;key:left;wait:3;focus:*Alpha Base;key:right;wait:3;key:right;wait:3;focus:*Alpha Base.sav;arrowto:*Alpha Base Cycle 4.sav;key:enter;wait:10;quit"
check "the keyboard reaches a colony" grep -qE "tabto .*/Alpha Base: reached" "$log"
check "Right opens a colony" grep -qE "has .*Alpha Base Cycle 4.sav: yes" "$log"
check "Left closes it" grep -q "has \*Alpha Base Cycle 4.sav: no" "$log"
check "the arrows reach a save" grep -qE "arrowto .*Alpha Base Cycle 4.sav: reached" "$log"
check "Left on a save goes to its colony, Right to its first save" grep -qE "focus .*/Alpha Base/Alpha Base.sav: yes" "$log"
check "Enter on a save loads it" grep -qE "the game starts into .*/Alpha Base/auto_save/Alpha Base Cycle 4.sav" "$log"
# Add mod and Roll back (docs/LAUNCHER.md, "Adding a mod", "Kept versions and roll back"): a zip
# dropped on the window opens in Add mod's panel, and Install puts it in mods/Local, off in
# mods.json. A newer zip of it then replaces it, keeping the first copy, and Roll back (after its
# question) puts that one back.
modzip() {
    python3 - "$1" "$2" <<'PY'
import sys, zipfile
with zipfile.ZipFile(sys.argv[1], 'w') as z:
    z.writestr('AddedMod/mod.yaml', 'title: Added Mod\nstaticID: me.added\n')
    z.writestr('AddedMod/mod_info.yaml', 'version: %s\nminimumSupportedBuild: 1\n' % sys.argv[2])
PY
}
modzip "$out/AddedMod_1.0.2.zip" 1.0.2
modzip "$out/AddedMod_1.0.3.zip" 1.0.3
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;click:add-mod;wait:5;has:add-choose;has:add-find;drop:$out/AddedMod_1.0.2.zip;wait:60;has:add-install;capture:$out/add.png;\
click:add-install;wait:60;drop:$out/AddedMod_1.0.3.zip;wait:60;click:add-install;wait:60;click:mod:0:me.added;wait:10;has:roll-back:0;capture:$out/versions.png;\
hover:delete-kept:0;wait:20;capture:$out/delete-tip.png;click:delete-kept:0;wait:5;has:delete-kept-yes;capture:$out/delete-kept.png;click:delete-kept-no;wait:5;\
click:roll-back:0;wait:5;has:roll-back-yes;capture:$out/roll-back.png;click:roll-back-yes;wait:60;quit"
check "Add mod's panel" grep -q "has add-choose: yes" "$log"
check "a dropped zip opens in it" grep -q "has add-install: yes" "$log"
check "Install puts it in mods/Local" test -f "$gs/mods/Local/me.added/mod.yaml"
check "an added mod is in mods.json, off" python3 -c 'import json, sys; m = [e for e in json.load(open(sys.argv[1]))["mods"] if e["label"]["id"] == "me.added"]; sys.exit(0 if len(m) == 1 and not m[0]["enabled"] and m[0]["staticID"] == "me.added" else 1)' "$gs/mods/mods.json"
check "a replaced copy is kept" grep -q "has roll-back:0: yes" "$log"
check "Delete asks before a kept copy goes" grep -q "has delete-kept-yes: yes" "$log"
check "Roll back asks first" grep -q "has roll-back-yes: yes" "$log"
check "Roll back puts the kept copy back" grep -q "version: 1.0.2" "$gs/mods/Local/me.added/mod_info.yaml"
# Several dropped at once open together: both mods installed, of two versions the newer, and the file
# that is no zip named.
python3 - "$out/SecondMod.zip" <<'PY'
import sys, zipfile
with zipfile.ZipFile(sys.argv[1], 'w') as z:
    z.writestr('AddedMod/mod.yaml', 'title: Second Mod\nstaticID: me.second\n')
    z.writestr('AddedMod/mod_info.yaml', 'version: 2.0.0\nminimumSupportedBuild: 1\n')
PY
echo no zip > "$out/broken.zip"
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;drop:$out/AddedMod_1.0.3.zip|$out/broken.zip|$out/SecondMod.zip|$out/AddedMod_1.0.2.zip;wait:60;has:add-mod:2;has:add-mod:3;has:sel:add-problem;capture:$out/add-several.png;\
click:add-install;wait:60;has:mod:0:me.second;quit"
check "several zips dropped at once open together" grep -q "has add-mod:2: yes" "$log"
check "and no more than their mods" grep -q "has add-mod:3: no" "$log"
check "the one that can't be read is named" grep -q "has sel:add-problem: yes" "$log"
check "one Install adds them all" test -f "$gs/mods/Local/me.second/mod.yaml"
check "of two versions the newer" grep -q "version: 1.0.3" "$gs/mods/Local/me.added/mod_info.yaml"
rm -r "$gs/mods/Local/me.second"
python3 -c 'import json, sys
p = sys.argv[1]; d = json.load(open(p))
d["mods"] = [m for m in d["mods"] if m["label"]["id"] != "me.second"]
json.dump(d, open(p, "w"))' "$gs/mods/mods.json"
# Windows' text size: everything larger, and the pages still fit.
run ONI_LAUNCHER_TEXT_SIZE=150 ONI_LAUNCHER_SCRIPT="page:mods;wait:20;capture:$out/text-150.png;page:sandbox;wait:5;capture:$out/text-150-sandbox.png;quit"
check "Windows' text size makes the window larger" grep -q "text size is 150 %" "$log"
[ -n "$mac" ] || keep 140 100 1120 700
# Mod settings (docs/LAUNCHER.md, "Mod settings"): the sample PLib settings in the unit tests' DLL,
# changed by keyboard, saved with the file's other content kept, and Cancel writing nothing.
sample="$root/out/bin/OniMoono.UnityEngine.Tests/debug/OniMoono.UnityEngine.Tests.dll"
if [ -f "$sample" ]; then
    cp "$sample" "$gs/mods/Local/RichMod/Sample.dll"
    printf '{"Other":"kept","Count":3}' > "$gs/mods/Local/RichMod/Sample.json"
    : > "$log"
    run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;wait:90;click:mod:0:MyLocalMod;wait:30;has:mod-settings;click:mod:0:RichMod;wait:1;has:mod-settings;click:mod-settings;wait:5;capture:$out/mod-settings.png;\
click:backdrop;wait:3;has:ms:cancel;click:mod-settings;wait:5;click:ms:On;wait:3;click:backdrop;wait:3;has:ms:cancel;click:ms:cancel;wait:3;click:mod-settings;wait:5;tabto:ms:Count;key:ctrl+a;type:50;wait:3;capture:$out/mod-settings-range.png;click:ms:save;wait:3;has:ms:save;\
click:ms:Count;key:ctrl+a;type:6;wait:3;tabto:ms:save;key:enter;wait:5;has:ms:save;quit"
    check "a mod without PLib settings has no Settings button" grep -q "has mod-settings: no" "$log"
    check "a mod with them has it at once (every mod is read ahead)" grep -q "has mod-settings: yes" "$log"
    # shellcheck disable=SC2016  # (expanded by the inner bash)
    check "a click behind them closes them, but not with a change not saved" bash -c '[ "$(grep -o "has ms:cancel: [a-z]*" "$1" | tr "\n" ,)" = "has ms:cancel: no,has ms:cancel: yes," ]' _ "$log"
    # shellcheck disable=SC2016  # (expanded by the inner bash)
    check "a number out of range can't be saved, one in range can" bash -c '[ "$(grep -o "has ms:save: [a-z]*" "$1" | tr "\n" ,)" = "has ms:save: yes,has ms:save: no," ]' _ "$log"
    check "Save puts in only what changed" python3 -c 'import json, sys; sys.exit(0 if json.load(open(sys.argv[1])) == {"Other": "kept", "Count": 6} else 1)' "$gs/mods/Local/RichMod/Sample.json"
    # Nothing jumps when what a page waits for comes late (ONI_LAUNCHER_SLOW, ONI_LAUNCHER_MOVES):
    # the saves on Play, a mod's settings, its author from the catalog, a kept data folder's size.
    # (The verdict's text is aligned right: it moves by its own width.)
    printf '{"cols":{"id":["3468585385"],"title":["Blueprints Expanded"],"creatorName":["Some Author"],"creatorId":["76561190000000001"],"analysis":[{"level":1,"reviewed":true,"version":"1.0.0"}]}}' > "$out/catalog.json"
    datafolder="$(dirname "$sb")/data-folder.json"
    [ ! -f "$datafolder" ] || cp "$datafolder" "$out/data-folder.kept"
    mkdir -p "$out/old-data"
    head -c 3000000 /dev/zero > "$out/old-data/big.bin"
    printf '{"kept":[{"path":"%s","from":"%s","moved":"2026-12-01T00:00:00Z","kind":"moved"}]}' "$out/old-data" "$out/was" > "$datafolder"
    # still NAME LOGGED SCRIPT: the page's late part came (LOGGED in the log), and nothing moved.
    still() {
        : > "$log"
        run ONI_LAUNCHER_SLOW=400 ONI_LAUNCHER_MOVES=1 ONI_ONIMAXXING= ONI_ONIMAXXING_CATALOG="$out/catalog.json" ONI_LAUNCHER_SCRIPT="$3;quit"
        grep "launcher: moved: " "$log" | grep -v "moved: sel:mods-analysis-verdict " | sort | uniq -c | head -5 || true
        # shellcheck disable=SC2016  # (expanded by the inner bash)
        check "nothing moves: $1" bash -c 'grep -q "$2" "$1" && ! grep "launcher: moved: " "$1" | grep -qv "moved: sel:mods-analysis-verdict "' _ "$log" "$2"
    }
    still "Play, the saves read late" "the saves read" "page:play;wait:90"
    newest="$(find "$gs/save_files" -name '*.sav' -exec ls -t {} + | head -1)"
    cp "$(find "$out/pages" -name '*.png' | head -1)" "${newest%.sav}.png"
    still "Play, a colony's picture read late" "the saves read" "page:play;wait:90;capture:$out/play-picture.png"
    rm "${newest%.sav}.png"
    still "Mods, a mod's settings read late" "has mod-settings: yes" "page:mods;wait:3;click:mod:0:RichMod;wait:120;has:mod-settings"
    still "Mods, an author named late" "has author: yes" "page:mods;wait:3;click:mod:1:3468585385;wait:120;has:author"
    ONI_LAUNCHER_SLOW_PREVIEWS=400 still "Mods, a local mod without a picture" "has mod-settings: " "page:mods;wait:60;has:mod-settings"
    still "System, a kept folder sized late" "has data-delete:.*: yes" "page:group:OPTIONS_SYSTEM;wait:90;has:data-delete:$out/old-data"
    rm -r "$datafolder" "$out/old-data"
    [ ! -f "$out/data-folder.kept" ] || mv "$out/data-folder.kept" "$datafolder"
    rm "$gs/mods/Local/RichMod/Sample.dll" "$gs/mods/Local/RichMod/Sample.json"
else
    echo "skip mod settings: the unit tests aren't built ($sample)"
fi
# Rich text (docs/LAUNCHER.md, "Mods"): a title's tags drawn, not shown; the search, a copy and
# the log see its visible text.
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;click:mod-search;type:electrolyzer plus;wait:5;has:mod:0:RichMod;has:mod:0:MyLocalMod;key:escape;wait:3;\
click:mod:0:RichMod;wait:10;dblclick:sel:title;wait:3;key:ctrl+a;wait:2;key:ctrl+c;wait:2;clipboard;capture:$out/rich-title.png;click:modon:0:RichMod;wait:5;quit"
check "the search matches a title's visible text" grep -q "has mod:0:RichMod: yes" "$log"
check "the search leaves out the rest" grep -q "has mod:0:MyLocalMod: no" "$log"
check "a copy of a title is its visible text" grep -q "script clipboard: Universal Electrolyzer Plus$" "$log"
check "the log names a mod by its visible text" grep -qE "launcher: Universal Electrolyzer Plus (on|off)" "$log"
# The sidebar's search (docs/LAUNCHER.md, "Search"): a tweak's switch among the results writes the
# settings, Down goes to the first result, Enter opens it, a mod found is chosen on the Mods page,
# the × and Escape bring the page back, Back brings the search back.
rm -f "$settings"
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:sandbox;wait:3;key:ctrl+f;wait:2;focus:launcher-search;type:crowding critter;wait:5;has:switch:fast-crowding-checks;has:switch:fast-jobs;capture:$out/search.png;key:down;wait:3;key:space;wait:3;\
click:launcher-search:clear;wait:3;focus:launcher-search;has:level:Strict;has:launcher-search:clear;type:allowed folders;wait:3;key:enter;wait:3;has:folder;focus:folder;back;wait:3;has:go:allowed-folders;value:launcher-search;\
click:launcher-search;key:ctrl+a;type:electrolyzer;wait:5;click:mod:0:RichMod;wait:5;has:sel:title;focus:mod:0:RichMod;key:ctrl+f;wait:2;focus:mod-search;key:ctrl+f;wait:2;focus:launcher-search;\
type:qqqq;wait:3;has:sel:search-none;key:escape;wait:3;has:sel:mods-heading;quit"
check "Ctrl+F goes to the sidebar's search, and from a page's own to it" [ "$(grep -c "focus launcher-search: yes" "$log")" = 3 ]
check "a page's own search comes first" grep -q "focus mod-search: yes" "$log"
check "the search finds a tweak by its words in any order" grep -q "has switch:fast-crowding-checks: yes" "$log"
check "the search leaves out the other tweaks" grep -q "has switch:fast-jobs: no" "$log"
check "Down, then Space turns the first result off" grep -q '"fast-crowding-checks": false' "$settings"
check "the clear button brings the page back" grep -q "has level:Strict: yes" "$log"
check "no clear button without text" grep -q "has launcher-search:clear: no" "$log"
check "Enter opens the first result, at its place" grep -q "focus folder: yes" "$log"
check "Back brings the results back" grep -q "has go:allowed-folders: yes" "$log"
check "a mod found is chosen on the Mods page" grep -q "focus mod:0:RichMod: yes" "$log"
check "a search that finds nothing says so" grep -q "has sel:search-none: yes" "$log"
check "Escape brings the Mods page back" grep -q "has sel:mods-heading: yes" "$log"
# Formatted text (docs/LAUNCHER.md, "Formatted text"): a description's BBCode drawn, its link a
# link the keyboard reaches, the whole of it copied as one text.
cp "$gs/mods/Local/RichMod/mod.yaml" "$out/rich-mod.yaml"
printf 'title: Rich\ndescription: |\n  [h1]About[/h1]\n  A [b]bold[/b] [url=https://example.com/a]page[/url].\n  [list][*]one[*]two[/list]\n' > "$gs/mods/Local/RichMod/mod.yaml"
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:mods;wait:20;click:mod:0:RichMod;wait:10;dblclick:sel:description:0;wait:3;key:ctrl+c;wait:2;clipboard;key:ctrl+a;wait:2;key:ctrl+c;wait:2;clipboard;\
tabto:sel:description:link0;wait:3;capture:$out/formatted.png;quit"
mv "$out/rich-mod.yaml" "$gs/mods/Local/RichMod/mod.yaml"
check "a formatted description's word is selected" grep -q "script clipboard: About$" "$log"
check "its list's items copy with their markers" grep -q "^• two$" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "its tags are not in the copy" bash -c '! grep -qF "[b]" "$1"' _ "$log"
check "the keyboard reaches its link" grep -qE "tabto sel:description:link0: reached" "$log"
# Add mod's details and Install stay in sight under a long list (a sample GitHub link's 40 mods,
# ONI_LAUNCHER_SAMPLE_GITHUB), the list scrolled to its end; the keyboard reaches Install; a
# rich-text name installs and is logged by its visible text.
: > "$log"
run ONI_LAUNCHER_SAMPLE_GITHUB=40 ONI_LAUNCHER_SCRIPT="page:mods;wait:20;click:add-mod;wait:5;click:add-link;type:github.com/me/mods;key:enter;wait:30;\
click:add-search;type:universal;wait:5;click:add-item:entry:sample.mod00;wait:60;click:add-search;key:escape;wait:5;hover:add-item:entry:sample.mod05;wheel:-40;wait:10;\
has:add-install;visible:add-install;visible:sel:add-mod:0-title;visible:sel:add-mod:0-version;capture:$out/add-list.png;tabto:add-install;key:enter;wait:60;quit"
check "a long list leaves Install in sight" grep -q "visible add-install: yes" "$log"
check "and the details' title" grep -q "visible sel:add-mod:0-title: yes" "$log"
check "the keyboard reaches Install" grep -q "tabto add-install: reached" "$log"
check "a rich-text name installs, logged as its visible text" grep -q "launcher: Universal Electrolyzer 1.0.0 installed into" "$log"
# The Game data folder (docs/LAUNCHER.md, "The game data folder"): a Klei folder from the picker
# (its OxygenNotIncluded holds the data, none nested in it), moved by the keyboard (the saves
# there, the logs and Moono's settings left), the folder in use shown apart from the one chosen.
: > "$log"
rec="$(dirname "$sb")/data-folder.json"
mkdir -p "$gs/save_files/Base" && printf x > "$gs/save_files/Base/Base.sav"
mkdir -p "$home/elsewhere/Klei"
run ONI_LAUNCHER_SCRIPT="page:group:OPTIONS_SYSTEM;wait:3;pick:$home/elsewhere/Klei;wait:3;has:sel:data-now;has:sel:data-path;capture:$out/data-chosen.png;\
tabto:data-move;key:enter;wait:10;has:data-yes;tabto:data-yes;key:enter;wait:10;has:data-close;capture:$out/data-moved.png;key:escape;wait:3;quit"
check "Move files moves the game data" test -f "$home/elsewhere/Klei/OxygenNotIncluded/save_files/Base/Base.sav"
check "a Klei folder picked gets no second one inside" test ! -e "$home/elsewhere/Klei/Klei"
check "the move is recorded" grep -q "elsewhere/Klei/OxygenNotIncluded" "$rec"
check "Moono's settings stay" test -f "$gs/oni-moono/settings.json"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "the folder in use and the one chosen show apart" bash -c 'grep -q "has sel:data-now: yes" "$1" && grep -q "has sel:data-path: yes" "$1"' _ "$log"
# A run of the original game at Default meanwhile (its prefs, an older copy of the save): Default
# chosen again merges, the current save winning and the default's own kept as .replaced-DATE,
# listed with its date and origin, and deleted after a question.
printf 'strings: {}\n' > "$gs/kplayerprefs.yaml"
mkdir -p "$gs/save_files/Base" && printf older > "$gs/save_files/Base/Base.sav"
replaced="$gs.replaced-$(date +%Y-%m-%d)"
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:group:OPTIONS_SYSTEM;wait:3;tabto:data-choice/0;click:data-choice/0;wait:3;tabto:data-move;key:enter;wait:10;has:data-use-folder;\
capture:$out/data-merge-q.png;tabto:data-yes;key:enter;wait:10;has:data-close;capture:$out/data-merged.png;key:escape;wait:10;has:sel:data-kept-from:$replaced;\
capture:$out/data-rows.png;tabto:data-delete:$replaced;key:enter;wait:3;has:data-delete-yes;capture:$out/data-delete-q.png;tabto:data-delete-yes;key:enter;wait:10;quit"
check "back to Default merges into its game data" grep -q "a merge into the target's game data (0 identical skipped, 1 replaced" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "the current save wins" bash -c '[ "$(cat "$1")" = x ]' _ "$gs/save_files/Base/Base.sav"
check "the default's own files stay" grep -q 'strings: {}' "$gs/kplayerprefs.yaml"
check "the replaced files are listed with their origin" grep -q "has sel:data-kept-from:$replaced: yes" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "and kept until deleted after a question" bash -c 'grep -q "has data-delete-yes: yes" "$1" && test ! -e "$2"' _ "$log" "$replaced"
check "the custom folder is empty and gone" test ! -e "$home/elsewhere/Klei/OxygenNotIncluded"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "the default is recorded" bash -c 'test -f "$1" && ! grep -q folder "$1"' _ "$rec"
rm -f "$gs/kplayerprefs.yaml"
# The window closed during a copy (to another file system, Linux's /dev/shm): the move is canceled
# and undone, then the launcher closes; the data stays where it was. Then a copy that ends: the
# done dialog's Delete old folder deletes the kept one after a question; and back.
if [ -z "$mac" ] && [ -d /dev/shm ]; then
    shm="$(mktemp -d /dev/shm/check-launcher-XXXXXX)"
    head -c 400000000 /dev/zero > "$gs/save_files/Base/big.bin"
    : > "$log"
    run ONI_LAUNCHER_SCRIPT="page:group:OPTIONS_SYSTEM;wait:3;pick:$shm;wait:3;tabto:data-move;key:enter;wait:10;has:data-yes;tabto:data-yes;key:enter;close;wait:600"
    check "closing during the move cancels it first" grep -q "the window was closed during the move" "$log"
    check "and closes when it is undone" grep -q "the launcher closes as asked" "$log"
    check "the data stays" test -f "$gs/save_files/Base/big.bin"
    check "nothing is left of the copy" test ! -e "$shm/Klei"
    # shellcheck disable=SC2016  # (expanded by the inner bash)
    check "the record stays Default" bash -c '! grep -q folder "$1"' _ "$rec"
    rm -f "$gs/save_files/Base/big.bin"
    : > "$log"
    run ONI_LAUNCHER_SCRIPT="page:group:OPTIONS_SYSTEM;wait:3;pick:$shm;wait:3;tabto:data-move;key:enter;wait:10;has:data-yes;tabto:data-yes;key:enter;wait:20;\
has:data-delete-old;capture:$out/data-done.png;tabto:data-delete-old;key:enter;wait:3;has:data-delete-yes;tabto:data-delete-yes;key:enter;wait:10;quit"
    check "a copy's done dialog offers Delete old folder" grep -q "has data-delete-old: yes" "$log"
    # shellcheck disable=SC2016  # (expanded by the inner bash)
    check "which deletes the kept folder after a question" bash -c 'grep -q "has data-delete-yes: yes" "$1" && ! compgen -G "$2.moved-*" > /dev/null' _ "$log" "$gs"
    run ONI_LAUNCHER_SCRIPT="page:group:OPTIONS_SYSTEM;wait:3;tabto:data-choice/0;click:data-choice/0;wait:3;tabto:data-move;key:enter;wait:10;tabto:data-yes;key:enter;wait:20;key:escape;wait:3;quit"
    check "and back" test -f "$gs/save_files/Base/Base.sav"
    rm -rf "$shm" "$gs".moved-*
fi
# A recorded folder that isn't there (its drive unplugged): Play opens System, which says so, and
# Default is a switch, no move of nothing; no folder is made for the missing one.
printf '{"folder": "%s"}\n' "$home/gone/Klei/OxygenNotIncluded" > "$rec"
: > "$log"
run ONI_LAUNCHER_NO_GAME=1 ONI_LAUNCHER_SCRIPT="page:play;wait:3;click:play;wait:3;has:sel:data-missing;visible:sel:data-missing;tabto:data-choice/0;click:data-choice/0;wait:3;\
tabto:data-move;key:enter;wait:10;has:data-yes;capture:$out/data-switch-q.png;tabto:data-yes;key:enter;wait:10;key:escape;wait:3;quit"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "Play with the folder missing opens System, scrolled to why" bash -c 'grep -q "Play refused" "$1" && grep -q "visible sel:data-missing: yes" "$1"' _ "$log"
check "Default is a switch" grep -q "the current folder isn't there (a switch)" "$log"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "switched to Default" bash -c '! grep -q folder "$1"' _ "$rec"
check "no folder made for the missing one" test ! -e "$home/gone"
# The record damaged: Play opens System, which says so; Use this folder (on Default) writes a new
# record and keeps the damaged one aside.
printf '{ damaged' > "$rec"
: > "$log"
run ONI_LAUNCHER_NO_GAME=1 ONI_LAUNCHER_SCRIPT="page:play;wait:3;click:play;wait:3;has:sel:data-unreadable;visible:sel:data-unreadable;capture:$out/data-unreadable.png;tabto:data-use;key:enter;wait:3;\
has:data-yes;capture:$out/data-use-q.png;tabto:data-yes;key:enter;wait:10;key:escape;wait:3;quit"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "Play with the record unreadable opens System, scrolled to why" bash -c 'grep -q "Play refused" "$1" && grep -q "visible sel:data-unreadable: yes" "$1"' _ "$log"
check "Use this folder writes a readable record" python3 -c 'import json, sys; json.load(open(sys.argv[1]))' "$rec"
check "the damaged record is kept" grep -q damaged "$rec.unreadable"
rm -f "$rec.unreadable"
# A move cut short (its journal left): undone at the start, and the launcher says so once.
python3 -c 'import json, sys; json.dump({"source": sys.argv[1], "target": sys.argv[2], "mode": "copy", "phase": "moving", "targetExisted": False, "entries": [], "conversions": []}, open(sys.argv[3], "w"))' \
    "$gs" "$home/cut/Klei/OxygenNotIncluded" "$(dirname "$sb")/data-folder-move.json"
: > "$log"
run ONI_LAUNCHER_SCRIPT="wait:3;has:data-close;capture:$out/data-recovered.png;key:escape;wait:3;quit"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "a move cut short is told at the start" bash -c 'grep -q "telling of the move cut short (undone)" "$1" && grep -q "has data-close: yes" "$1"' _ "$log"
check "and once" test ! -e "$(dirname "$sb")/data-folder-recovered.json"
# (A local mod naming its GitHub updates: its row and panel in the languages below.)
printf '{"UpdateIndexName":"Mods by me","UpdateIndexURL":"https://github.com/me/mods/releases/download/all/_ReleaseVersionInfoData.json","RepoURL":"https://github.com/me/mods",}\n' > "$gs/mods/Local/MyLocalMod/LauncherMetadata.json"
# Other languages (docs/LAUNCHER.md, "Translations"): the game's choice in kplayerprefs.yaml, as
# the game writes it (Russian, which the game ships; the others from translation mods,
# whose strings.po names the language). Each page drawn, the Load picker open: every string has
# its translation, and no button's label is cut.
for lang in de ja ko zh; do
    mkdir -p "$gs/mods/Local/lang-$lang"
    printf 'msgid ""\nmsgstr ""\n"Language: %s\\n"\n' "$lang" > "$gs/mods/Local/lang-$lang/strings.po"
done
for lang in de ja ko zh ru; do
    case $lang in
        ru) prefs='  SelectedLanguageType: Preinstalled\n  SelectedLanguageCode: ru_klei' ;;
        *) prefs="  SelectedLanguageType: UGC\n  InstalledLanguage: lang-$lang" ;;
    esac
    printf 'strings:\n%b\nints:\n  ResolutionWidth: 1920\nfloats: {}\n' "$prefs" > "$gs/kplayerprefs.yaml"
    mkdir -p "$out/lang-$lang"
    : > "$log"
    run ONI_LAUNCHER_NO_GAME=1 ONI_LAUNCHER_THEME=dark ONI_LAUNCHER_SCRIPT="page:play;wait:20;capture:$out/lang-$lang/play.png;page:mods;wait:20;click:mod:0:MyLocalMod;wait:10;capture:$out/lang-$lang/mods.png;\
click:add-mod;wait:5;capture:$out/lang-$lang/add.png;\
page:sandbox;wait:5;capture:$out/lang-$lang/sandbox.png;page:group:OPTIONS_SYSTEM;wait:5;page:group:SIMULATION;wait:5;capture:$out/lang-$lang/tweaks.png;page:group:GRAPHICS;wait:5;page:group:OPTIONS_GRAPHICS;wait:5;\
page:play;wait:5;click:load;wait:10;click:*Alpha Base;wait:20;capture:$out/lang-$lang/load.png;key:escape;wait:3;key:escape;wait:3;click:whats-new;wait:10;capture:$out/lang-$lang/whats-new.png;quit"
    check "$lang: the launcher's language is the game's" grep -q "launcher: language $lang " "$log"
    # shellcheck disable=SC2016  # (expanded by the inner bash)
    check "$lang: every page drawn" bash -c '[ "$(find "$1" -name "*.png" | wc -l)" -ge 6 ]' _ "$out/lang-$lang"
    # shellcheck disable=SC2016  # (expanded by the inner bash)
    check "$lang: every string translated" bash -c '! grep "launcher: text: no " "$1"' _ "$log"
    # shellcheck disable=SC2016  # (expanded by the inner bash)
    check "$lang: every button's label fits" bash -c '! grep "label doesn.t fit" "$1"' _ "$log"
done
rm -f "$gs/kplayerprefs.yaml"
# Versions (docs/LAUNCHER.md, "Versions"), Linux: a GitHub install playing 2026.12.05.01
# (ONI_TEST_GITHUB_INSTALL), the releases list from a fixture and the releases from e2e's local
# server (scripts/e2e.py github_install, which has 2026.12.20.01 alone). By the pointer: the list,
# a switch to 2026.12.20.01 (downloaded, the one Play starts), the inline progress's end. By the
# keyboard: a version the server lacks fails inline with its reason and details (no Retry: it
# can't help), Back to latest unpins.
github_env=()
if [ -z "$mac" ]; then
    ghroot="$out/github-install"
    mkdir -p "$ghroot/state"
    python3 -I - "$root/scripts/e2e.py" "$out/github-server" > "$out/github-url" <<'PY' &
import importlib.util, sys, time
spec = importlib.util.spec_from_file_location('e2e', sys.argv[1]); e2e = importlib.util.module_from_spec(spec); spec.loader.exec_module(e2e)
print(e2e.github_install({'latest': '2026.12.20.01'}, sys.argv[2])['ONI_TEST_GITHUB_URL'], flush=True)
time.sleep(3600)
PY
    github_server=$!
    trap 'kill $xvfb $github_server 2>/dev/null || true' EXIT
    for _ in $(seq 50); do [ -s "$out/github-url" ] && break; sleep 0.1; done
    github_env=(ONI_TEST_GITHUB_INSTALL="$ghroot" ONI_TEST_GITHUB_URL="$(cat "$out/github-url")"
        ONI_UPDATE_RELEASES_URL="$root/tests/e2e/fixtures/github-releases.json" ONI_UPDATE_TAG=v2026.12.05.01)
    : > "$log"
    run ONI_LAUNCHER_NO_GAME=1 "${github_env[@]}" ONI_LAUNCHER_SCRIPT="page:play;wait:30;has:versions;click:versions;wait:5;has:version:2026.12.20.01;has:version:2026.12.04.01;\
has:versions-update;click:version:2026.12.20.01;wait:2;click:versions-use;wait:600;has:sel:versions-ready;capture:$out/versions.png;play"
    check "Versions lists the releases" grep -q "has version:2026.12.04.01: yes" "$log"
    check "Versions offers Update" grep -q "has versions-update: yes" "$log"
    check "Use this version installs it" test -f "$ghroot/player/2026.12.20.01/SHA256SUMS"
    check "Versions says the switch is ready" grep -q "has sel:versions-ready: yes" "$log"
    check "Play starts the version switched to" grep -q "launcher: Play starts the version switched to, through $ghroot/OniMoono" "$log"
    check "state/current names it" grep -qx 2026.12.20.01 "$ghroot/state/current"
    # A pin (a version the game's dialog chose); then, by the keyboard, a version the server lacks.
    echo 2026.12.04.01 > "$ghroot/state/pin"
    : > "$log"
    run ONI_LAUNCHER_NO_GAME=1 "${github_env[@]}" ONI_LAUNCHER_SCRIPT="page:play;wait:30;tabto:versions;key:enter;wait:5;focus:version:2026.12.05.01;\
arrowto:version:2026.12.04.01;key:enter;wait:2;tabto:versions-use;key:enter;wait:600;has:sel:versions-failed;has:sel:versions-details;capture:$out/versions-failed.png;\
tabto:versions-latest;key:enter;wait:600;has:sel:versions-ready;key:escape;wait:3;has:versions-close;quit"
    check "Versions opens with the playing version focused" grep -q "focus version:2026.12.05.01: yes" "$log"
    check "the arrows reach a version" grep -qE "arrowto version:2026.12.04.01: reached" "$log"
    check "a failed switch says why, inline" grep -q "has sel:versions-failed: yes" "$log"
    check "a failed switch has its details" grep -q "has sel:versions-details: yes" "$log"
    check "a failed switch changes nothing" test ! -d "$ghroot/player/2026.12.04.01"
    check "Back to latest unpins" test ! -e "$ghroot/state/pin"
    check "Back to latest ends ready" grep -q "has sel:versions-ready: yes" "$log"
    check "Escape closes Versions" grep -q "has versions-close: no" "$log"
    # A custom game data folder (#210): an installed version older than the setting
    # (v2026.12.15.02, the last release without it, DataFolderGate.LastWithout) is grayed and says
    # why, and Use this version stays off for it. Back to Default, it can be used.
    old="$ghroot/player/2026.12.15.02"
    mkdir -p "$old" "$home/custom/Klei/OxygenNotIncluded"
    printf 'minimumSupportedBuild: 763796\nAPIVersion: 2\nversion: "2026.12.15.02"\n' > "$old/mod_info.yaml"
    printf x > "$old/OniMoono"
    printf '{"folder": "%s"}\n' "$home/custom/Klei/OxygenNotIncluded" > "$home/data/oni-moono/data-folder.json"
    : > "$log"
    run ONI_LAUNCHER_NO_GAME=1 "${github_env[@]}" ONI_LAUNCHER_SCRIPT="page:play;wait:30;click:versions;wait:5;click:version:2026.12.15.02;wait:2;has:sel:version-data-folder;\
capture:$out/versions-data-folder.png;click:versions-use;wait:5;quit"
    check "a version older than the data folder setting says why" grep -q "has sel:version-data-folder: yes" "$log"
    # shellcheck disable=SC2016  # (expanded by the inner bash)
    check "and Use this version stays off" bash -c '! grep -q "launcher: Versions: use-version 2026.12.15.02" "$1"' _ "$log"
    printf '{}\n' > "$home/data/oni-moono/data-folder.json"
    : > "$log"
    run ONI_LAUNCHER_NO_GAME=1 "${github_env[@]}" ONI_LAUNCHER_SCRIPT="page:play;wait:30;click:versions;wait:5;click:version:2026.12.15.02;wait:2;has:sel:version-data-folder;quit"
    check "back to Default, it isn't held back" grep -q "has sel:version-data-folder: no" "$log"
    rm -rf "$old"
fi
# Screen readers (docs/LAUNCHER.md, "Screen readers"), Linux: the window read and driven through
# AT-SPI on a private session bus and accessibility bus, as Orca does (scripts/launcher-atspi.py):
# roles, names and states of the Play page, the Mods rows and their check boxes, the Sandbox site
# field's text and caret, a tweak's switch and the Load picker's tree, each acted on through the
# API. Then without any bus: the launcher starts as fast and builds no tree.
if [ -z "$mac" ] && command -v dbus-launch > /dev/null && [ -x /usr/libexec/at-spi-bus-launcher ] && python3 -c 'import dbus' 2> /dev/null; then
    : > "$log"
    (
        # at-spi's settings in memory: the IsEnabled set below never reaches the user's dconf
        # shellcheck disable=SC2030,SC2031  # (each subshell sets its own)
        export GSETTINGS_BACKEND=memory
        eval "$(dbus-launch --sh-syntax)"
        trap 'kill "$DBUS_SESSION_BUS_PID" 2> /dev/null || true' EXIT
        /usr/libexec/at-spi-bus-launcher --launch-immediately > "$out/atspi-bus.log" 2>&1 &
        for _ in $(seq 50); do gdbus introspect --session --dest org.a11y.Bus --object-path /org/a11y/bus > /dev/null 2>&1 && break; sleep 0.1; done
        gdbus call --session --dest org.a11y.Bus --object-path /org/a11y/bus --method org.freedesktop.DBus.Properties.Set org.a11y.Status IsEnabled '<true>' > /dev/null
        run ONI_LAUNCHER_NO_GAME=1 ONI_LAUNCHER_TRACE="${ONI_LAUNCHER_TRACE:-}" "${github_env[@]}" &
        launcher=$!
        rc=0
        python3 -I "$root/scripts/launcher-atspi.py" "$gs" --dump "$out/atspi" > "$out/atspi.txt" 2>&1 || rc=$?
        # (A save's action ends the run: a moment to do so, then the launcher under run's
        # subshell is stopped, timeout passing it on.)
        for _ in $(seq 100); do kill -0 "$launcher" 2> /dev/null || break; sleep 0.1; done
        pkill -TERM -P "$launcher" 2> /dev/null || true
        wait "$launcher" 2> /dev/null || true
        exit "$rc"
    ) && atspi=0 || atspi=1
    sed 's/^/  atspi: /' "$out/atspi.txt"
    check "the window read and driven through AT-SPI" test "$atspi" = 0
    check "a screen reader turns the tree on (logged)" grep -q "launcher: a screen reader is on" "$log"
    check "a save loaded through AT-SPI" grep -qE "the game starts into .*/Alpha Base/auto_save/Alpha Base Cycle 5.sav" "$log"
    # The Mods page's Updates with a sample Workshop mod: the modes and a row's pause button.
    (
        # shellcheck disable=SC2030,SC2031  # (each subshell sets its own)
        export GSETTINGS_BACKEND=memory
        eval "$(dbus-launch --sh-syntax)"
        trap 'kill "$DBUS_SESSION_BUS_PID" 2> /dev/null || true' EXIT
        /usr/libexec/at-spi-bus-launcher --launch-immediately >> "$out/atspi-bus.log" 2>&1 &
        for _ in $(seq 50); do gdbus introspect --session --dest org.a11y.Bus --object-path /org/a11y/bus > /dev/null 2>&1 && break; sleep 0.1; done
        gdbus call --session --dest org.a11y.Bus --object-path /org/a11y/bus --method org.freedesktop.DBus.Properties.Set org.a11y.Status IsEnabled '<true>' > /dev/null
        run ONI_LAUNCHER_NO_GAME=1 ONI_LAUNCHER_STEAM= ONI_LAUNCHER_SAMPLE_WORKSHOP=3468585385 &
        launcher=$!
        rc=0
        python3 -I "$root/scripts/launcher-atspi.py" "$gs" --updates --dump "$out/atspi" > "$out/atspi-updates-checks.txt" 2>&1 || rc=$?
        pkill -TERM -P "$launcher" 2> /dev/null || true
        wait "$launcher" 2> /dev/null || true
        exit "$rc"
    ) && atspi=0 || atspi=1
    sed 's/^/  atspi: /' "$out/atspi-updates-checks.txt"
    check "the Updates modes and a pause button read and driven through AT-SPI" test "$atspi" = 0
    python3 -c 'import json, sys; p = sys.argv[1]; d = json.load(open(p)); d.pop("pausedMods", None); json.dump(d, open(p, "w"))' "$settings"
    : > "$log"
    start=$(date +%s%N)
    run ONI_LAUNCHER_SCRIPT="quit" DBUS_SESSION_BUS_ADDRESS=unix:path=/nonexistent/oni-no-bus AT_SPI_BUS_ADDRESS=
    ms=$((($(date +%s%N) - start) / 1000000))
    echo "  without a bus: start to quit in $ms ms"
    check "no bus: the launcher runs" grep -q "launcher: Quit" "$log"
    # shellcheck disable=SC2016  # (expanded by the inner bash)
    check "no bus: no tree, nothing logged about it" bash -c '! grep -q "screen reader" "$1"' _ "$log"
    check "no bus: start-up not held up (under 20 s)" test "$ms" -lt 20000
fi
# A damaged sandbox policy: Play doesn't start the game, it opens the Sandbox page; a level chosen
# there makes a new policy and keeps the damaged one.
rm -f "$sb/policy.json"*
printf '{"version":1,"level":"str' > "$sb/policy.json"
: > "$log"
run ONI_LAUNCHER_SCRIPT="page:play;wait:20;click:play;wait:5;has:sel:sandbox-policy-problem;visible:sel:sandbox-policy-problem;capture:$out/policy-unreadable.png;click:level:Strict;wait:5;has:sel:sandbox-policy-problem;capture:$out/policy-new.png;quit"
# shellcheck disable=SC2016  # (expanded by the inner bash)
check "Play with a damaged sandbox policy opens the Sandbox page" bash -c 'grep -q "Play refused" "$1" && grep -q "visible sel:sandbox-policy-problem: yes" "$1"' _ "$log"
check "a level chosen makes a new policy" grep -q '"level": "strict"' "$sb/policy.json"
check "the damaged policy is kept" grep -q '"level":"str$' "$sb/policy.json.unreadable"
[ "$fail" = 0 ] || { echo "== launcher.log"; tail -30 "$gs/oni-moono/launcher.log"; }
exit $fail
