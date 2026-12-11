#!/usr/bin/env bash
# PROTOTYPE (docs/research/sandbox-overlay.md): on Linux, the sandboxed game with its pictures
# presented by the launcher (ONI_TEST_SANDBOX_PRESENT=launcher: Vulkan memory and semaphores the
# launcher exports, sent over its socket) against the sandboxed game presenting itself, on the
# fixture save, with vsync and without; on an Xvfb of its own, the all-DLC offline Steam double
# and the DLC content (scripts/sandbox-dlc-game.sh), muted.
# Screenshots of the display in each launcher run (the game's own window stays hidden there).
#   scripts/sandbox-present-proto-linux.sh [MODES...]   (launcher-vsync local-vsync launcher-free local-free)
set -uo pipefail
source "$(dirname "$0")/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind linux-player --label "sandbox-present-proto-linux.sh${*:+ $*}" --env SAVE --env FRAMES --env X_HELPER -- "$root/scripts/sandbox-present-proto-linux.sh" "$@"
[ -n "${ONI_CONTAINED:-}" ] || exec "$root/scripts/contain.sh" "$0" "$@"
modes=("$@"); [ ${#modes[@]} -gt 0 ] || modes=(launcher-vsync local-vsync launcher-free local-free)
player="$root/out/bin/OniMoono.Host/debug/OniMoono"
[ -x "$player" ] || { echo "no $player"; exit 1; }
main="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/.."
source "$root/scripts/sandbox-dlc-game.sh"
if [ -n "${ONI_STEAM_STUB:-}" ]; then stub=$ONI_STEAM_STUB; else sandbox_dlc_stub; fi
fixture="${SAVE:-early-base}"
save="$main/tests/e2e/fixtures/$fixture.sav"
out="${RUNQ_OUT:-$root/out/present-proto-linux}"; mkdir -p "$out"
work="$(mktemp -d "${TMPDIR:-/tmp}/oni-present-proto.XXXXXX")"
xvfb=""
trap 'if [ -n "$xvfb" ]; then kill "$xvfb" 2> /dev/null || true; fi; rm -rf "$work"' EXIT
for _ in $(seq 10); do
    n=$((600 + RANDOM % 300))
    [ -e "/tmp/.X$n-lock" ] && continue
    Xvfb ":$n" -screen 0 1600x900x24 -nolisten tcp > /dev/null 2>&1 & xvfb=$!
    for _ in $(seq 30); do [ -e "/tmp/.X$n-lock" ] && break; sleep 0.1; done
    if kill -0 "$xvfb" 2> /dev/null && [ "$(tr -d ' ' < "/tmp/.X$n-lock" 2> /dev/null)" = "$xvfb" ]; then display=":$n"; break; fi
    kill "$xvfb" 2> /dev/null || true; xvfb=""
done
[ -n "$xvfb" ] || { echo "Xvfb did not start"; exit 1; }
sandbox_dlc_game "$work" || exit 1
export DISPLAY="$display" ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_UPLOAD=off ONI_MOONO_CRASH_DIALOG=off ONI_MOONO_SANDBOX_NO_OPEN=1 ONI_UPDATE_RELEASES_URL=none
unset WAYLAND_DISPLAY XAUTHORITY
helper="${X_HELPER:-}"
for mode in "${modes[@]}"; do
    home="$work/$mode"
    d="$home/config/unity3d/Klei/Oxygen Not Included"
    mkdir -p "$d/cloud_save_files/76561197960265729/$fixture"
    cp "$save" "$d/cloud_save_files/76561197960265729/$fixture/$fixture.sav"
    printf 'strings:\n  AutoResumeSaveFile: %s\nints:\n  ResolutionWidth: 1280\n  ResolutionHeight: 720\n  FullScreen: 0\n  EXPANSION1_ID.ENABLED: 1\nfloats:\n  Volume_Master: 0\n  Volume_SFX: 0\n  Volume_Music: 0\n  Volume_Ambience: 0\n  Volume_UI: 0\n  Volume_VO: 0\n' \
        "'$d/cloud_save_files/76561197960265729/$fixture/$fixture.sav'" > "$d/kplayerprefs.yaml"
    log="$d/Player.log"
    extra=(); [[ $mode == *-free ]] && extra=(--vsync-count 0)
    if [[ $mode == launcher-* ]]; then unset ONI_TEST_SANDBOX_PRESENT; else export ONI_TEST_SANDBOX_PRESENT=game; fi
    echo "== $mode"
    timeout 600 "$player" --sandbox standard --game "$game" --run-home "$home" --game-tweak none --splash none --log-paths full \
        --native-override "steam_api=$stub" -screen-width 1280 -screen-height 720 --renderer vulkan --frames "${FRAMES:-3000}" --frame-stats "${extra[@]}" > "$out/$mode.out" 2>&1 &
    pid=$!
    if [ -n "$helper" ]; then
        for t in 60 120; do sleep 60; kill -0 $pid 2> /dev/null && python3 -I "$helper" shot "$out/$mode-$t.png" && echo "shot $mode-$t"; done
    fi
    wait $pid; echo "exit $?"
    cp "$log" "$out/$mode-Player.log" 2> /dev/null
    python3 -I - "$log" <<'PY' || true
import re, sys, statistics
text = open(sys.argv[1], errors="replace").read()
stats = [l for l in text.splitlines() if "frame stats (ms/frame over 60)" in l]
def col(name):
    vals = [float(m.group(1)) for l in stats[5:] if (m := re.search(name + r" ([0-9.]+)", l))]
    return statistics.median(vals) if vals else float("nan")
total = sum(col(n) for n in ["early\\+fixed", "update", "late", "post-late", "render", "gui", "end of frame", "present"])
print(f"frame time (sum of the phases' medians) {total:.2f} ms = {1000 / total:.1f} fps; blocks {len(stats)}")
dlcs = sum(1 for l in text.splitlines() if re.search(r"_ID loaded: True", l))
errors = sum(1 for l in text.splitlines() if re.search(r"\] \[ERROR\]|Exception: ", l))
print(f"DLCs loaded {dlcs}; error and exception lines {errors}")
for l in text.splitlines():
    if re.search(r"the launcher|present: |Exiting after|SaveGame Exception|failed|vulkan: (device|swapchain)|Vulkan.*unavailable|OpenGL instead", l): print(l[:300])
PY
done
