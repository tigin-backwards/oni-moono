#!/usr/bin/env bash
# Raw input steering on Linux (docs/tweaks/smooth-camera.md, "Raw input outside the sandbox"):
# the game outside the sandbox on an Xvfb of its own, smooth camera on (the display thread on
# lavapipe, ONI_ASYNC_CAMERA_THREAD=1), runs twice, with --smooth-camera-raw-input on and off.
# Once the display thread runs, the same real input comes through XTEST, which makes raw events
# as a keyboard and a mouse do: W, A, S and D each held 0.7 s (with X's auto-repeat), a wheel
# turn each way during A, a right drag during D, for 30 s; last W held while the window loses
# the focus. The game's thread sleeps 800 ms every 5 frames (the test hooks' ONI_TEST_STALLS), so
# keys come and go while it is stopped.
# - The window's callbacks log each event they get (ONI_TEST_INPUT_TRACE=1): the two runs' events,
#   auto-repeats folded, must be the same (raw input leaves the game's own input alone).
# - The summary has each run's raw input lines (alive, the 5 s counts) and the display thread's
#   5 s lines: with raw input the view moves through the stalls ("moved pictures in it",
#   "stalled steers"). Lavapipe: judge what moves and when, not smoothness.
# Output in $RUNQ_OUT (runq's job folder).
#   [SAVE=NAME] scripts/raw-input-linux.sh
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
source "$root/scripts/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind linux-player --label "raw-input-linux" --env SAVE -- "$root/scripts/raw-input-linux.sh" "$@"
fixture="${SAVE:-early-base}"
save="$root/tests/e2e/fixtures/$fixture.sav"
[ -f "$save" ] || save="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../tests/e2e/fixtures/$fixture.sav"
[ -f "$save" ] || { echo "no fixture $fixture"; exit 1; }
out="${RUNQ_OUT:-$root/out/raw-input-linux}"; mkdir -p "$out"
lane="${RUNQ_LANES:-1}"; lane="${lane%%,*}"
display=":$(( ${E2E_DISPLAY_BASE:-300} + lane ))"
Xvfb "$display" -screen 0 1280x720x24 -nolisten tcp > "$out/xvfb.log" 2>&1 &
xvfb=$!
trap 'kill $xvfb 2> /dev/null || true' EXIT
sleep 1
export DISPLAY="$display" ONI_ASYNC_CAMERA_THREAD=1 ONI_TEST_INPUT_TRACE=1
unset XAUTHORITY WAYLAND_DISPLAY
# The stalls come from the test hooks: a script's --input would take the window's input away.
export ONI_TEST_STALLS=5:800

cat > "$out/drive.py" <<'PY'
# XTEST input to the player's window once its display thread runs (argv: the log, then the
# driver's own log). Xvfb has no window manager: the window gets the focus from here.
import ctypes, sys, time
log, out = sys.argv[1], open(sys.argv[2], 'w', buffering=1)
X = ctypes.CDLL('libX11.so.6'); T = ctypes.CDLL('libXtst.so.6')
X.XOpenDisplay.restype = ctypes.c_void_p; X.XOpenDisplay.argtypes = [ctypes.c_char_p]
X.XDefaultRootWindow.restype = ctypes.c_ulong; X.XDefaultRootWindow.argtypes = [ctypes.c_void_p]
X.XQueryTree.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p]
X.XGetGeometry.argtypes = [ctypes.c_void_p, ctypes.c_ulong] + [ctypes.c_void_p] * 7
X.XSetInputFocus.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_ulong]
X.XStringToKeysym.restype = ctypes.c_ulong; X.XStringToKeysym.argtypes = [ctypes.c_char_p]
X.XKeysymToKeycode.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
X.XFlush.argtypes = [ctypes.c_void_p]
T.XTestFakeKeyEvent.argtypes = [ctypes.c_void_p, ctypes.c_uint, ctypes.c_int, ctypes.c_ulong]
T.XTestFakeButtonEvent.argtypes = [ctypes.c_void_p, ctypes.c_uint, ctypes.c_int, ctypes.c_ulong]
T.XTestFakeMotionEvent.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_ulong]
d = X.XOpenDisplay(None)
start = time.monotonic()
while 'smooth camera: native display thread' not in open(log, errors='replace').read():
    if time.monotonic() - start > 400: sys.exit('no display thread')
    time.sleep(1)
time.sleep(5)
root = X.XDefaultRootWindow(d)
r, p, kids, n = ctypes.c_ulong(), ctypes.c_ulong(), ctypes.POINTER(ctypes.c_ulong)(), ctypes.c_uint()
X.XQueryTree(d, root, ctypes.byref(r), ctypes.byref(p), ctypes.byref(kids), ctypes.byref(n))
best = None
for i in range(n.value):
    g = [ctypes.c_uint() for _ in range(7)]
    rr = ctypes.c_ulong(); xi = ctypes.c_int(); yi = ctypes.c_int()
    if X.XGetGeometry(d, kids[i], ctypes.byref(rr), ctypes.byref(xi), ctypes.byref(yi), *[ctypes.byref(v) for v in g[:4]]):
        area = g[0].value * g[1].value
        if best is None or area > best[0]: best = (area, kids[i], xi.value, yi.value, g[0].value, g[1].value)
_, win, wx, wy, ww, wh = best
cx, cy = wx + ww // 2, wy + wh // 2
def say(what): print(f'{time.monotonic():.3f} {what}', file=out)
def flush(): X.XFlush(d)
def key(name, down):
    T.XTestFakeKeyEvent(d, X.XKeysymToKeycode(d, X.XStringToKeysym(name.encode())), 1 if down else 0, 0); flush(); say(f'{name} {"down" if down else "up"}')
def button(b, down): T.XTestFakeButtonEvent(d, b, 1 if down else 0, 0); flush(); say(f'button {b} {"down" if down else "up"}')
def move(x, y): T.XTestFakeMotionEvent(d, -1, x, y, 0); flush()
X.XSetInputFocus(d, win, 2, 0); move(cx, cy); flush(); say(f'window {win:#x} {ww}x{wh} focused')
time.sleep(1)
end = time.monotonic() + 30
while time.monotonic() < end:
    for k in 'wasd':
        key(k, True)
        if k == 'a':
            time.sleep(.25); button(4, True); button(4, False); time.sleep(.2); button(5, True); button(5, False); time.sleep(.25)
        elif k == 'd':
            time.sleep(.1); button(3, True)
            for i in range(20): time.sleep(.015); move(cx + 5 * i, cy + 2 * i)
            button(3, False); move(cx, cy); time.sleep(.3)
        else: time.sleep(.7)
        key(k, False); time.sleep(.45)
# The focus leaves with W held: the keys held go up with it.
key('w', True); time.sleep(.5)
X.XSetInputFocus(d, root, 2, 0); flush(); say('focus to the root window')
time.sleep(.5); key('w', False); time.sleep(2)
say('done')
PY

for mode in on off; do
    mkdir -p "$out/$mode"
    rm -rf "${out:?}/${mode:?}/home"
    ONI_RUN_HOME="$out/$mode/home" "$root/scripts/run-offline.sh" --load-save "$save" --log "$out/$mode/Player.log" \
        --renderer vulkan --smooth-camera on --smooth-camera-raw-input "$mode" --frame-stats -screen-width 960 -screen-height 540 -screen-fullscreen 0 \
        --frames 100000 > "$out/$mode/game.out" 2>&1 &
    player=$!
    touch "$out/$mode/Player.log"
    set +e
    timeout 500 python3 -I "$out/drive.py" "$out/$mode/Player.log" "$out/$mode/drive.log"
    echo "$mode: driver exit $?"
    kill -TERM "$player" 2> /dev/null; timeout 60 tail --pid="$player" -f /dev/null; kill -KILL "$player" 2> /dev/null
    wait "$player" 2> /dev/null
    set -e
    grep -a 'input trace: ' "$out/$mode/Player.log" | sed 's/.*input trace: //' | grep -v ' action 2 ' | uniq > "$out/$mode/trace.txt" || true
done

echo "== the window's events, auto-repeats folded: on $(wc -l < "$out/on/trace.txt"), off $(wc -l < "$out/off/trace.txt")"
if diff "$out/on/trace.txt" "$out/off/trace.txt" > "$out/trace.diff"; then echo "the same"; else echo "DIFFERENT (trace.diff)"; head -20 "$out/trace.diff"; fi
for mode in on off; do
    echo "== raw input $mode"
    grep -a -E 'smooth camera: (raw input|native display)|smooth camera: motion, ' "$out/$mode/Player.log" | sed 's/^[^]]*\] *//' | head -60 || true
done
