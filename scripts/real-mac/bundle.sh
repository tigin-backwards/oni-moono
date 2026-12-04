#!/usr/bin/env bash
# real-mac.sh's `bundle` part, on the Mac in ~/oni-real-mac/src (docs/research/macos-metal.md
# §19.9): Moono's app bundle and Game Mode through every way of starting the player that can be
# tried without Steam, each with scripts/mac-bundle-check.py (the game's process in the bundle,
# Launch Services' record, gamepolicyd's "Found game" and Game Mode on in a full-screen Space):
# - direct: ../host/OniMoono (the publish with our executable and its bundle, on-mac.sh build);
# - launch-option: the same with the game's executable after --, run by /bin/sh -c as Steam runs
#   a launch option;
# - setup: a release's layout (oni-moono/setup.sh, player/) set up by setup.sh against a made-up
#   Steam, and started by the launch option it printed;
# - entry-point: a versioned install (ROOT/OniMoono, player/VERSION, state/current), as the
#   loader mod or the installer lays it out, by its launch option;
# - bundle-executable: OniMoono.app/Contents/MacOS/OniMoono itself;
# then the crash watcher's crash window from the bundle, a start after that crash, and
# App.Restart (scripts/check-restart.sh mac) from a player folder and a versioned install;
# with --crash also the native crash records, hangs and the crash window run from the bundle
# (scripts/check-native-crash.sh mac on the debug player with the bundle beside it, as the
# macos-native workflow runs it).
#   bash scripts/real-mac/bundle.sh OUT [--crash]
set -u
out="$1"
mkdir -p "$out"
out="$(cd "$out" && pwd)"
# shellcheck source=/dev/null  # written by on-mac.sh setup
source "$HOME/oni-real-mac/env.sh"
host="$(cd ../host && pwd)"
game="$(cd ../game/player && pwd)"
steam="$(pwd)/out/steamstub-dlc/libsteam_api.dylib"
status=0
check() { "$PY" -I -u scripts/mac-bundle-check.py "$@" || status=1; }
common=(--game "$game" --steam "$steam" --out "$out" --expect-game-mode)

bash scripts/real-mac/on-mac.sh quiet
check structure "$host"
# --game naming the game's bundle, as the perf runs do: AppKit must not take it for a document.
check launch --player "$host/OniMoono" "${common[@]}" --game "$game/OxygenNotIncluded.app" --fullscreen --name direct
check launch --player "$host/OniMoono" "${common[@]}" --launch-option --via-shell --fullscreen --name launch-option

# A release's layout, set up by setup.sh with a home of its own (its Steam one account).
work="$out/work"
rm -rf "$work"
mkdir -p "$work/oni-moono" "$work/home/Library/Application Support/Steam/userdata/22202/config"
cp setup.sh README.md NOTICE.txt "$work/oni-moono/"
cp -R "$host" "$work/oni-moono/player"
printf '"UserLocalConfigStore"\n{\n}\n' > "$work/home/Library/Application Support/Steam/userdata/22202/config/localconfig.vdf"
HOME="$work/home" bash "$work/oni-moono/setup.sh" "$game" < /dev/null > "$out/setup.txt" 2>&1 || status=1
if grep -qF "\"$work/oni-moono/player/OniMoono\" -- %command%" "$out/setup.txt"; then
    echo "PASS setup: the launch option names player/OniMoono"
else
    echo "FAIL setup: no launch option for player/OniMoono"; cat "$out/setup.txt"; status=1
fi
check launch --player "$work/oni-moono/player/OniMoono" "${common[@]}" --launch-option --via-shell --fullscreen --name setup

# The versioned install (docs/INSTALL-MODES.md): the entry point is the version's OniMoono.
root="$work/versioned"
version=2026.12.02.01-bundle
mkdir -p "$root/player" "$root/state"
cp -R "$host" "$root/player/$version"
printf 'minimumSupportedBuild: 0\nAPIVersion: 2\nversion: "%s"\n' "$version" > "$root/player/$version/mod_info.yaml"
echo "$version" > "$root/state/current"
cp "$host/OniMoono" "$root/OniMoono"
check launch --player "$root/OniMoono" "${common[@]}" --launch-option --via-shell --fullscreen --name entry-point
check launch --player "$host/OniMoono.app/Contents/MacOS/OniMoono" "${common[@]}" --name bundle-executable

# The crash watcher and its crash window from the bundle: a native crash in the game, the window
# on (inactive), shown by the watcher become the window (the bundle's executable, SDL from the
# player's folder), closed by SIGTERM, the watcher ending with the game's 139.
mkdir -p "$work/crash/log"
ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_DIALOG=inactive ONI_MOONO_CRASH_WINDOW_AT=120,120 ONI_MOONO_CRASH_UPLOAD=off ONI_UPDATE_RELEASES_URL=none ONI_NO_CONTENT=1 \
    "$host/OniMoono" --game "$game" --run-home "$work/crash" --log "$work/crash/log/Player.log" --headless --frames 300 --game-tweak none \
    --splash none --native-override "steam_api=$steam" --test-native-crash main > /dev/null 2> "$out/crash-window.err" < /dev/null &
watcher=$!
shown=no
for _ in $(seq 300); do
    sleep 0.1
    if ps -o args= -p "$watcher" 2> /dev/null | grep -q -- '--crash-window'; then shown=yes; break; fi
    kill -0 "$watcher" 2> /dev/null || break
done
sleep 3
path=$("$PY" -I -c 'import ctypes, sys; b = ctypes.create_string_buffer(4096); ctypes.CDLL("/usr/lib/libproc.dylib").proc_pidpath(int(sys.argv[1]), b, 4096); print(b.value.decode())' "$watcher")
if [ "$shown" = yes ] && [ "${path%/OniMoono.app/Contents/MacOS/OniMoono}" != "$path" ] && kill -0 "$watcher" 2> /dev/null \
    && ! grep -qE 'the crash window (could not open|needs SDL)' "$out/crash-window.err"; then
    echo "PASS crash window: shown by the watcher from the bundle ($path), SDL loaded"
else
    echo "FAIL crash window: shown $shown, from ${path:-?}: $(tail -3 "$out/crash-window.err" | tr '\n' ' ')"; status=1
fi
if grep -q 'native crash: SIGSEGV' "$work/crash/log/Player.log"; then echo "PASS crash window: the crash recorded in Player.log"
else echo "FAIL crash window: no crash line in Player.log"; status=1; fi
kill -TERM "$watcher" 2> /dev/null
wstatus=0
wait "$watcher" || wstatus=$?
if [ "$wstatus" -eq 139 ]; then echo "PASS crash window: closed by SIGTERM, the watcher ends with 139"; else echo "FAIL crash window: exit $wstatus"; status=1; fi
# Started again after that crash: AppKit must not hold the launch in its "reopen windows?" alert.
check launch --player "$host/OniMoono" "${common[@]}" --game "$game/OxygenNotIncluded.app" --fullscreen --name after-crash

MAC_PLAYER="$host" MAC_GAME="$game" MAC_STEAM="$steam" /opt/homebrew/bin/bash scripts/check-restart.sh mac 2>&1 | tee "$out/restart.txt"
grep -q 'check-restart mac: [0-9]* ok, 0 failed' "$out/restart.txt" || status=1
if [ "${2:-}" = --crash ]; then
    dotnet build src/OniMoono.Host -c Debug -v q -nologo -clp:ErrorsOnly || status=1
    scripts/build-native-host-mac.sh out/native/mac/OniMoono || status=1
    cp out/native/mac/OniMoono out/bin/OniMoono.Host/debug/OniMoono
    rm -rf out/bin/OniMoono.Host/debug/OniMoono.app && cp -R out/native/mac/OniMoono.app out/bin/OniMoono.Host/debug/
    ONI_GAME_DIR="$game" MAC_CRASH_VERBOSE=1 ONI_MOONO_CRASH_DEBUG=1 /opt/homebrew/bin/bash scripts/check-native-crash.sh mac 2>&1 | tee "$out/crash.txt"
    grep -q '^check-native-crash: [0-9]* ok, 0 failed$' "$out/crash.txt" || status=1
fi
rm -rf "$work"
echo "bundle: exit $status"
exit $status
