#!/usr/bin/env bash
# The starmap's before/after pair on Windows (docs/research/starmap-rendering.md): PerfProbe's
# starmap.txt scenario on a save, the overlay canvas's off-screen leave-out and unread-position
# bake off (before: ONI_CANVAS_OFFSCREEN=0 ONI_CANVAS_BAKE_UNREAD=1) and on (after), one launch
# each, with ONI_RENDER_TIMING=1. Run through runq as kind win-perf, one job a launch:
#   scripts/runq submit --kind win-perf -- tools/PerfProbe/starmap-win-pair.sh TAG before PROBE SAVE
# PROBE: a PerfProbe build folder holding starmap.txt (e.g. `4 900 600 pan quit`) and the
# noautosave.txt/novictory.txt markers. Run homes go to %TEMP%\starmap-pair\TAG-VARIANT.
# Usage: starmap-win-pair.sh TAG before|after|both PROBE SAVE
set -uo pipefail
tag=$1; which=$2; probe=$(realpath "$3"); save=$(realpath "$4")
cd "$(dirname "$0")/../.." || exit 1
base="$(wslpath "$(cmd.exe /c echo %TEMP% 2>/dev/null | tr -d '\r')")/starmap-pair"
export WSLENV="${WSLENV:+$WSLENV:}ONI_CANVAS_OFFSCREEN:ONI_CANVAS_BAKE_UNREAD:ONI_RENDER_TIMING"
export ONI_RENDER_TIMING=1
for v in before after; do
  [ "$which" = both ] || [ "$which" = "$v" ] || continue
  if [ $v = before ]; then export ONI_CANVAS_OFFSCREEN=0 ONI_CANVAS_BAKE_UNREAD=1; else export ONI_CANVAS_OFFSCREEN=1 ONI_CANVAS_BAKE_UNREAD=0; fi
  rh=$base/$tag-$v
  scripts/windows-run-home.sh "$rh" "$save" "$probe:-2037174645"
  ONI_RUN_HOME="$(wslpath -w "$rh")" ONI_TWEAK_SETTINGS=1 timeout 900 scripts/run-windows.sh -screen-width 1280 -screen-height 720 -screen-fullscreen 0 --frame-stats
  echo "== $v"; grep -rh "PERF starmap [0-9] \(before\|open\|closed\)" "$rh" 2>/dev/null | cut -c1-220
done
