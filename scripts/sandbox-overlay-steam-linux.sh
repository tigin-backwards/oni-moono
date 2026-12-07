#!/usr/bin/env bash
# PROTOTYPE (docs/research/sandbox-overlay.md): with the signed-in test Steam on Xvfb :97
# (HOME=~/steam-linux-test), whose ONI launch option runs out/player/OniMoono --sandbox standard
# with ONI_TEST_SANDBOX_PRESENT=probe: start ONI from Steam, then record which processes hold
# Steam's overlay, screenshot the display, press Shift+Tab in the launcher's probe window (XTEST
# on :97 only), screenshot, wait for the launcher's ActivateGameOverlay (50 s in), screenshot, and
# end. Refuses when the user's Windows Steam runs ONI (the same account would be kicked).
# WINDOW (default "launcher probe"): the name of the window to press Shift+Tab in; "Oxygen Not
# Included" with a launch option of --sandbox-present-launcher (the launcher's window then shows
# the game, the game has none of its own).
#   scripts/sandbox-overlay-steam-linux.sh X97_HELPER [WINDOW]
# SC2009: processes are found with ps | grep [x], never pgrep -f (a pattern pgrep's own command
# line would match).
# shellcheck disable=SC2009
set -uo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
helper=$1
window_name="${2:-launcher probe}"
out="${RUNQ_OUT:-$here/out/overlay-steam}"; mkdir -p "$out"
python3 -c "
import sys; sys.path.insert(0, '$here/scripts')
from runqlib import winenv
t = open(winenv.STEAM_LOG, errors='replace').read()
sys.exit(1 if winenv.steam_tracked(t) else 0)" || { echo "the user's Steam runs ONI: not started"; exit 3; }
XAUTHORITY=$(ls -d /tmp/xvfb-run.*/Xauthority | while read -r a; do DISPLAY=:97 XAUTHORITY=$a xwininfo -root > /dev/null 2>&1 && echo "$a" && break; done)
export HOME=/home/nigit/steam-linux-test DISPLAY=:97 XAUTHORITY
[ -n "$XAUTHORITY" ] || { echo "no Xvfb :97"; exit 1; }
unset WAYLAND_DISPLAY
shot() { python3 -I "$helper" shot "$out/$1.png"; echo "shot $1"; }
log="$HOME/.config/unity3d/Klei/Oxygen Not Included/Player.log"
started=$(date +%s)
/usr/games/steam -applaunch 457140 > "$out/applaunch.txt" 2>&1 &
launcher=
for _ in $(seq 120); do
    launcher=$(ps -eo pid,args | grep "[s]andbox-overlay/out/player/OniMoono --sandbox" | awk '{print $1}' | head -1)
    [ -n "$launcher" ] && break
    sleep 1
done
[ -n "$launcher" ] || { echo "no launcher after 120 s"; shot nolauncher; exit 1; }
echo "launcher pid $launcher after $(( $(date +%s) - started )) s"
sleep "${WAIT:-25}"
echo "== processes of the run"
ps -eo pid,ppid,args | grep "[O]niMoono" | cut -c1-200
for p in $(ps -eo pid,args | grep "[O]niMoono" | awk '{print $1}'); do
    echo "pid $p: overlay mapped: $(grep -c gameoverlayrenderer "/proc/$p/maps" 2>/dev/null), vulkan layer mapped: $(grep -c steamoverlayvulkanlayer "/proc/$p/maps" 2>/dev/null), LD_PRELOAD=$(tr '\0' '\n' < "/proc/$p/environ" 2>/dev/null | sed -n 's/^LD_PRELOAD=//p' | tr ':' '\n' | xargs -n1 basename 2>/dev/null | tr '\n' ' ')"
done
xwininfo -root -children | grep -E "Oxygen" | tee "$out/windows.txt"
shot t25
probe=$(grep "$window_name" "$out/windows.txt" | awk '{print $1}' | head -1)
if [ -n "$probe" ]; then
    python3 -I "$helper" keys "$probe" shift+Tab
    sleep 3; shot after-shift-tab
    python3 -I "$helper" keys "$probe" shift+Tab
    sleep 2; shot after-second-shift-tab
fi
# The launcher calls ActivateGameOverlay("Friends") 50 s after its window opened.
sleep 22; shot after-activate
sleep 5; shot after-activate-5s
python3 -I "$helper" keys "$probe" Escape 2>/dev/null; sleep 2; shot after-escape
for _ in $(seq 120); do kill -0 "$launcher" 2> /dev/null || break; sleep 1; done
kill -0 "$launcher" 2> /dev/null && { echo "still running after its frames: ended"; kill "$launcher"; sleep 5; }
cp "$log" "$out/Player.log" 2> /dev/null
grep -aE "the launcher|present: |Exiting after|sandbox: (standard|Steam)|broker" "$log" | cut -c1-300 | head -40
