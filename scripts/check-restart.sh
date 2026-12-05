#!/usr/bin/env bash
# The game's App.Restart (ARCHITECTURE, "The host directory carries a Restarter"), in two
# layouts made from the build output under a temporary folder:
# - versioned: a versioned install (docs/INSTALL-MODES.md): the entry point, player/VERSION/ with
#   a mod_info.yaml, state/current, and no Steam (an empty ONI_MOONO_STEAM_ROOTS); on Linux both
#   entry points, the shell script and Moono's own executable;
# - player: a player folder started directly, as Steam's launch options start one.
# Each is started as Steam starts it, `OPTIONS -- GAME_EXE GAME_ARGS`, the game's executable under
# a "Program Files (x86)" path (a link to the game) and game arguments with a space, a quote and a
# trailing backslash, with ONI_TEST_APP_RESTART, which calls the game's own App.Restart once
# App.instance exists. Checked from both runs' logs: the first recorded exactly those arguments,
# App.Restart's Restarter started the entry point (versioned) or the player (player) again, and
# the second run had the same arguments and game arguments, chose its version again (versioned)
# and ended by itself (--frames). Windows also: Restarter.exe went in beside the entry point.
# The player layout also checks the single-instance check (SingleInstance), turned on under a
# name of the check's own (ONI_MOONO_SINGLE_INSTANCE): App.Restart called 3 times in a row
# (ONI_TEST_APP_RESTART=FRAMEx3, as ONI Together asks once per Steam mod installed) starts
# exactly one game after the first exits, which passes the check; and a second start while a
# game runs ends at once (exit 0, "Moono is already running"), leaving the running one's log.
#   scripts/check-restart.sh linux     the Linux build (out/bin/OniMoono.Host/debug), headless
#   scripts/check-restart.sh windows   out/win/host (scripts/build-windows.sh) on the frozen
#                                      build in E:\oni-builds (ONI_WIN_GAME_DIR names another)
#   scripts/check-restart.sh mac       on a Mac (Homebrew's bash): MAC_PLAYER, a player folder
#                                      with Moono's OniMoono and its app bundle OniMoono.app
#                                      (default out/bin/OniMoono.Host/debug), on MAC_GAME, the
#                                      folder holding OxygenNotIncluded.app, headless; MAC_STEAM
#                                      the Steam double, when given. The game's App.Restart starts
#                                      the Restarter beside the process's executable, the
#                                      bundle's (ARCHITECTURE §2, "The macOS app bundle")
# Run it through runq: scripts/runq run --kind linux-player|windows -- scripts/check-restart.sh ...
# Nothing of the user's install (%LOCALAPPDATA%\oni-moono), game data or Steam is read or
# written. The Windows player is muted, windowed on monitor 2 without the focus.
# SC2015: `TEST && pass || fail` is an if/else here, as pass always succeeds.
# shellcheck disable=SC2015
set -euo pipefail
source "$(dirname "$0")/env.sh"
which="${1:?usage: check-restart.sh linux|windows|mac}"
[ -n "${ONI_CONTAINED:-}" ] || [ "$which" = mac ] || exec "$root/scripts/contain.sh" "$0" "$@"
ok=0; bad=0
pass() { echo "ok   $1"; ok=$((ok + 1)); }
fail() { echo "FAIL $1"; bad=$((bad + 1)); }
expect() { # expect NAME FILE TEXT: a line of FILE holds TEXT
    if grep -Fq -- "$3" "$2" 2> /dev/null; then pass "$1"; else fail "$1: no line with $3"; fi
}
refuse() { # refuse NAME FILE TEXT: no line of FILE holds TEXT
    if grep -Fq -- "$3" "$2" 2> /dev/null; then fail "$1: $(grep -Fm1 -- "$3" "$2")"; else pass "$1"; fi
}
line_of() { grep -Fm1 -- "$2" "$1" 2> /dev/null | sed 's/^[^]]*\] //'; }
same_line() { # same_line NAME FIRST SECOND TEXT: the line with TEXT is in both, the same
    local a b; a=$(line_of "$2" "$4"); b=$(line_of "$3" "$4")
    if [ -n "$a" ] && [ "$a" = "$b" ]; then pass "$1"; else fail "$1: first: ${a:-none}; second: ${b:-none}"; fi
}
# recorded NAME LOG ARG...: the log's restart line records exactly ARG... (its JSON array).
recorded() {
    local name="$1" log="$2"; shift 2
    local out; out=$(python3 -I - "$log" "$@" <<'PY'
import json, sys
line = next((l for l in open(sys.argv[1], encoding='utf-8', errors='replace') if 'restart: starts ' in l), None)
if line is None: print('no restart line'); sys.exit()
got = json.loads(line[line.index(', arguments ') + 12:].strip())
want = sys.argv[2:]
print('ok %d arguments' % len(got) if got == want else 'recorded %s, not %s' % (json.dumps(got), json.dumps(want)))
PY
)
    [ "${out%% *}" = ok ] && pass "$name: $out" || fail "$name: $out"
}
# The Linux entry point: PlayerFiles.EntryScript as the C# raw string literal gives it (its lines
# less the closing quotes' indentation).
entry_script() {
    python3 -I - "$root/src/OniMoono.Host/Install/PlayerFiles.cs" <<'PY'
import re, sys
s = open(sys.argv[1], encoding='utf-8').read()
m = re.search(r'EntryScript = """\n(.*?)\n( *)""";', s, re.S)
print('\n'.join(l[len(m.group(2)):] for l in m.group(1).split('\n')))
PY
}
mod_info() { printf 'minimumSupportedBuild: 0\nAPIVersion: 2\nversion: "%s"\n' "$1"; }
version=2026.11.17.01-restart
frames=600
# Game arguments as a player may give them in Steam: a space, a quote, a trailing backslash.
game_args=("a b c" 'x"y' "tr\\")
# wait_runs DIR: until the second run's log (Player.log, the first's now Player-prev.log) ends.
wait_runs() {
    for _ in $(seq 600); do
        grep -q 'OnApplicationQuit' "$1/Player.log" 2> /dev/null && grep -q 'Moono starting' "$1/Player-prev.log" 2> /dev/null && break
        sleep 0.5
    done
    sleep 3
}
# checks NAME FIRST SECOND MODE START RESTARTER_DIR ARG...: what both layouts share.
checks() {
    local name="$1" first="$2" second="$3" mode="$4" start="$5" rdir="$6"; shift 6
    expect "$name first: App.Restart called" "$first" 'ONI_TEST_APP_RESTART: App.Restart'
    expect "$name first: the Restarter's folder" "$first" "dir ($rdir)"
    refuse "$name first: the Restarter started" "$first" 'Win32Exception'
    expect "$name first: restart starts $mode" "$first" "restart: starts $mode"
    recorded "$name first: the arguments as started" "$first" "$@"
    expect "$name second: started" "$second" 'Moono starting:'
    expect "$name second: from $start" "$second" "exe=$start"
    same_line "$name second: the same arguments" "$first" "$second" 'restart: starts '
    same_line "$name second: the same game arguments" "$first" "$second" 'game arguments: '
    refuse "$name second: no second restart" "$second" 'ONI_TEST_APP_RESTART'
    expect "$name second: quit by itself" "$second" 'OnApplicationQuit'
}

# once NAME FIRST SECOND STARTS: App.Restart called 3 times started one game, which the
# single-instance check let through: STARTS holds the first's process id and one more.
once() {
    local name="$1" first="$2" second="$3" starts="$4"
    expect "$name first: App.Restart 3 times" "$first" ', 3 times'
    expect "$name first: the later calls only quit" "$first" 'restart once: App.Restart again'
    expect "$name first: the single-instance check held" "$first" 'single instance: this is the only Moono game running'
    expect "$name second: the single-instance check passed" "$second" 'single instance: this is the only Moono game running'
    local n; n=$(grep -c . "$starts" 2> /dev/null || true)
    [ "${n:-0}" -eq 2 ] && pass "$name: one game started again ($(tr '\n' ' ' < "$starts"))" \
        || fail "$name: ${n:-0} starts, not 2 ($(tr '\n' ' ' < "$starts" 2> /dev/null))"
}
# second NAME LOG FIRST_PID OUT COMMAND...: once the game FIRST_PID logged the check it holds, a
# second start (COMMAND, its output in OUT) ends by itself, with exit 0 and its message, while the
# game runs on and its log stays its own.
second() {
    local name="$1" log="$2" first="$3" out="$4"; shift 4
    for _ in $(seq 600); do grep -q 'single instance: this is the only' "$log" 2> /dev/null && break; sleep 0.5; done
    expect "$name second start: the game holds the check" "$log" 'single instance: this is the only Moono game running'
    local status=0 began=$SECONDS
    (cd "$tmp" && "$@" > "$out" 2>&1) || status=$?
    local took=$((SECONDS - began))
    [ $status -eq 0 ] && pass "$name second start: exit 0 in $took s" || fail "$name second start: exit $status ($(tail -3 "$out" | tr -d '\r' | tr '\n' ' '))"
    [ $took -le 5 ] && pass "$name second start: at once (the game is not quitting)" || fail "$name second start: took $took s"
    expect "$name second start: told why" "$out" 'Moono is already running'
    kill -0 "$first" 2> /dev/null && pass "$name second start: the game runs on" || fail "$name second start: the game ended"
    local n; n=$(grep -c 'Moono starting' "$log" 2> /dev/null || true)
    [ "${n:-0}" -eq 1 ] && pass "$name second start: the game's log is its own" || fail "$name second start: the game's log has ${n:-0} starts"
}

# quitting NAME TMP PLAYER EXE: a game that ends by itself and then takes 8 s more to quit
# (ONI_TEST_QUIT_DELAY_MS); a second start once it marked itself quitting waits for it to exit
# and plays on, as the game.
quitting() {
    local name="$1" base="$2" player="$3" exe="$4" a="$2/home-quit-a" b="$2/home-quit-b"
    mkdir -p "$a/config" "$a/cache" "$b/config" "$b/cache"
    local la="$a/config/unity3d/Klei/Oxygen Not Included" lb="$b/config/unity3d/Klei/Oxygen Not Included"
    local quit_env=(ONI_UPDATE_RELEASES_URL=none ONI_MOONO_CRASH_DIALOG=off ONI_MOONO_STEAM_ROOTS="$base/steam" ONI_MOONO_SINGLE_INSTANCE="check-quit-$$")
    (cd "$base" && timeout 600 env "${quit_env[@]}" XDG_CONFIG_HOME="$a/config" XDG_CACHE_HOME="$a/cache" ONI_TEST_QUIT_DELAY_MS=8000 \
        "$player" --game-tweak none --splash none --log-paths full --headless --frames 300 -- "$exe" > "$a/out" 2>&1; echo "exit $?" >> "$a/out") &
    local first=$!
    for _ in $(seq 600); do grep -q 'single instance: quitting' "$la/Player.log" 2> /dev/null && break; sleep 0.5; done
    expect "$name slow quit: the game marked itself quitting" "$la/Player.log" 'single instance: quitting'
    local status=0
    (cd "$base" && timeout 600 env "${quit_env[@]}" XDG_CONFIG_HOME="$b/config" XDG_CACHE_HOME="$b/cache" \
        "$player" --game-tweak none --splash none --log-paths full --headless --frames 300 -- "$exe" > "$b/out" 2>&1) || status=$?
    wait "$first" 2> /dev/null || true
    [ $status -eq 0 ] && pass "$name slow quit: the second start exit 0" || fail "$name slow quit: the second start exit $status ($(tail -3 "$b/out" | tr '\n' ' '))"
    refuse "$name slow quit: the second start did not end at once" "$b/out" 'Moono is already running'
    expect "$name slow quit: the second start waited, then played" "$lb/Player.log" 'for the one before to quit'
    expect "$name slow quit: and quit by itself" "$lb/Player.log" 'OnApplicationQuit'
    expect "$name slow quit: the first ended by itself" "$a/out" 'exit 0'
}

if [ "$which" = linux ]; then
    tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
    common="$tmp/Program Files (x86)/Steam/steamapps/common"
    mkdir -p "$common" "$tmp/steam"
    ln -s "$(cd "$game" && pwd)" "$common/OxygenNotIncluded"
    exe="$common/OxygenNotIncluded/OxygenNotIncluded"
    run() { # run LAYOUT START: from a run home of its own; its logs' folder in $logs
        local home="$tmp/home-$1"
        mkdir -p "$home/config" "$home/cache"
        logs="$home/config/unity3d/Klei/Oxygen Not Included"
        args=(--game-tweak none --splash none --log-paths full --headless --frames "$frames" -- "$exe" "${game_args[@]}")
        local status=0
        (cd "$tmp" && XDG_CONFIG_HOME="$home/config" XDG_CACHE_HOME="$home/cache" ONI_UPDATE_RELEASES_URL=none ONI_MOONO_CRASH_DIALOG=off \
            ONI_MOONO_STEAM_ROOTS="$tmp/steam" ONI_TEST_APP_RESTART="${restart:-1}" ONI_MOONO_SINGLE_INSTANCE="${single:-}" \
            ONI_TEST_APP_RESTART_STARTS="$home/starts" timeout 600 "$2" "${args[@]}" > "$home/first.out" 2>&1) || status=$?
        [ $status -eq 0 ] && pass "linux $1: first run exit 0" || fail "linux $1: first run exit $status ($(tail -3 "$home/first.out" | tr '\n' ' '))"
        wait_runs "$logs"
    }
    # Hard links: the player never writes to its folder.
    vroot="$tmp/versioned"
    mkdir -p "$vroot/player" "$vroot/state"
    cp -al "$root/out/bin/OniMoono.Host/debug" "$vroot/player/$version"
    mod_info "$version" > "$vroot/player/$version/mod_info.yaml"
    echo "$version" > "$vroot/state/current"
    entry_script > "$vroot/OniMoono"; chmod +x "$vroot/OniMoono"
    run versioned "$vroot/OniMoono"
    checks "linux versioned" "$logs/Player-prev.log" "$logs/Player.log" "the entry point $vroot/OniMoono" "$vroot/player/$version/OniMoono" \
        "$vroot/player/$version" "${args[@]}"
    expect "linux versioned second: chose its version" "$logs/Player.log" "playing version $version"
    # The entry point as the install puts it with Moono's own executable (PlayerFiles.
    # InstallLinuxEntry): that executable, which picks the version itself.
    if grep -q moono_crash_install "$vroot/player/$version/OniMoono"; then
        rm "$vroot/OniMoono"; cp "$vroot/player/$version/OniMoono" "$vroot/OniMoono"
        run versioned-native "$vroot/OniMoono"
        checks "linux versioned (native entry point)" "$logs/Player-prev.log" "$logs/Player.log" "the entry point $vroot/OniMoono" \
            "$vroot/player/$version/OniMoono" "$vroot/player/$version" "${args[@]}"
        expect "linux versioned (native entry point) second: chose its version" "$logs/Player.log" "playing version $version"
    else
        echo "linux versioned (native entry point): skipped, the build's OniMoono is the SDK's apphost"
    fi
    cp -al "$root/out/bin/OniMoono.Host/debug" "$tmp/player"
    restart=1x3 single="check-restart-$$" run player "$tmp/player/OniMoono"
    checks "linux player" "$logs/Player-prev.log" "$logs/Player.log" "this executable" "$tmp/player/OniMoono" "$tmp/player" "${args[@]}"
    once "linux player" "$logs/Player-prev.log" "$logs/Player.log" "$tmp/home-player/starts"
    # A second start while the game runs.
    home="$tmp/home-second"; mkdir -p "$home/config" "$home/cache"
    logs="$home/config/unity3d/Klei/Oxygen Not Included"
    (cd "$tmp" && XDG_CONFIG_HOME="$home/config" XDG_CACHE_HOME="$home/cache" ONI_UPDATE_RELEASES_URL=none ONI_MOONO_CRASH_DIALOG=off \
        ONI_MOONO_STEAM_ROOTS="$tmp/steam" ONI_MOONO_SINGLE_INSTANCE="check-second-$$" \
        timeout 600 "$tmp/player/OniMoono" --game-tweak none --splash none --log-paths full --headless --frames 3000 -- "$exe" > "$home/first.out" 2>&1) &
    first=$!
    second "linux" "$logs/Player.log" "$first" "$home/second.out" \
        timeout 120 env XDG_CONFIG_HOME="$home/config" XDG_CACHE_HOME="$home/cache" ONI_UPDATE_RELEASES_URL=none ONI_MOONO_CRASH_DIALOG=off \
        ONI_MOONO_STEAM_ROOTS="$tmp/steam" ONI_MOONO_SINGLE_INSTANCE="check-second-$$" \
        "$tmp/player/OniMoono" --game-tweak none --splash none --log-paths full --headless --frames 3000 -- "$exe"
    wait "$first" 2> /dev/null || true
    # A second start while the game quits slowly (a restart through Steam, as the DLC screen's):
    # it waits for the game to exit, then plays.
    quitting "linux" "$tmp" "$tmp/player/OniMoono" "$exe"
fi

if [ "$which" = windows ]; then
    host="$root/out/win/host"
    [ -f "$host/OniMoono.exe" ] && [ -f "$host/Restarter.dll" ] || { echo "windows: no out/win/host (scripts/build-windows.sh)"; exit 1; }
    # The frozen Windows build of the Linux game this branch tests (~/projects/oni-linux is U59's).
    build="$(basename "$game" | sed -n 's/^oni-linux-\([0-9]*\)$/\1/p')"
    wgame="${ONI_WIN_GAME_DIR:-E:\\oni-builds\\oni-win-${build:-744825}}"
    wtemp="$(win_echo TEMP)"
    [ -n "$wtemp" ] || { echo "windows: no %TEMP% from cmd.exe"; exit 1; }
    wtmp="$wtemp\\oni-moono-restart-check-$$"
    tmp="$(wslpath "$wtmp")"
    wcommon="$wtmp\\Program Files (x86)\\Steam\\steamapps\\common"
    # The junction goes first, so nothing removes the game's files through it.
    trap '(cd /mnt/c && cmd.exe /c rmdir "$wcommon\\OxygenNotIncluded" > /dev/null 2>&1); rm -rf "$tmp"' EXIT
    mkdir -p "$(wslpath "$wcommon")" "$tmp/steam" "$tmp/stub"
    (cd /mnt/c && cmd.exe /c mklink /J "$wcommon\\OxygenNotIncluded" "$wgame" > /dev/null) || { echo "windows: no junction to $wgame"; exit 1; }
    exe="$wcommon\\OxygenNotIncluded\\OxygenNotIncluded.exe"
    python3 -I "$root/tools/SteamStub/gen.py" "$root/src/ThirdParty/Steamworks.NET/Runtime/autogen/NativeMethods.cs" "$tmp/stub/steam_api64.dll" > /dev/null
    export ONI_MOONO_STEAM_ROOTS="$wtmp\\steam" ONI_TEST_APP_RESTART=1 ONI_HOST_NO_DIALOG=1 ONI_UPDATE_RELEASES_URL=none
    export WSLENV="${WSLENV:+$WSLENV:}ONI_MOONO_STEAM_ROOTS:ONI_TEST_APP_RESTART:ONI_HOST_NO_DIALOG:ONI_UPDATE_RELEASES_URL:ONI_MOONO_SINGLE_INSTANCE:ONI_TEST_APP_RESTART_STARTS"
    # winrun EXE OUT ARG...: EXE started with exactly these arguments, as Windows splits the
    # command line back (the C runtime's rules, as Steam's and .NET's quoting give them), without
    # a shell; until it exits, with its exit code.
    winrun() {
        local exe="$1" out="$2"; shift 2
        local line; line=$(python3 -I -c '
import sys
def q(a):
    if a and not any(c in a for c in " \t\"\\"): return a
    out, bs = "\"", 0
    for c in a:
        if c == "\\": bs += 1; continue
        out += "\\" * (bs * 2 + 1 if c == "\"" else bs) + c; bs = 0
    return out + "\\" * (bs * 2) + "\""
print(" ".join(q(a) for a in sys.argv[1:]).replace("'"'"'", "'"''"'"))' "$@")
        (cd /mnt/c && timeout 600 powershell.exe -NoProfile -Command "
            \$psi = New-Object System.Diagnostics.ProcessStartInfo
            \$psi.FileName = '$exe'
            \$psi.Arguments = '$line'
            \$psi.UseShellExecute = \$false
            \$p = [System.Diagnostics.Process]::Start(\$psi)
            \$p.WaitForExit(); exit \$p.ExitCode" > "$out" 2>&1)
    }
    run() { # run LAYOUT START: from a run home of its own; its logs' folder in $logs
        local whome="$wtmp\\home-$1"
        mkdir -p "$(wslpath "$whome")"
        python3 -I "$root/scripts/runqlib/winenv.py" mute "$(wslpath "$whome")" 2> /dev/null || true
        logs="$(wslpath "$whome")/AppData/LocalLow/Klei/Oxygen Not Included"
        export ONI_TEST_APP_RESTART="${restart:-1}" ONI_MOONO_SINGLE_INSTANCE="${single:-}" ONI_TEST_APP_RESTART_STARTS="$whome\\starts"
        args=(--run-home "$whome" --audio-wav "$whome" --game-tweak none --splash none --log-paths full
            --native-override "steam_api64=$wtmp\\stub\\steam_api64.dll" --no-focus --frames "$frames"
            -- "$exe" -screen-fullscreen 0 -monitor 2 "${game_args[@]}")
        local status=0
        winrun "$2" "$tmp/first-$1.out" "${args[@]}" || status=$?
        [ $status -eq 0 ] && pass "windows $1: first run exit 0" || fail "windows $1: first run exit $status ($(tail -3 "$tmp/first-$1.out" | tr -d '\r' | tr '\n' ' '))"
        wait_runs "$logs"
    }
    vroot="$tmp/versioned"; wroot="$wtmp\\versioned"
    mkdir -p "$vroot/player" "$vroot/state"
    cp -r "$host" "$vroot/player/$version"
    mod_info "$version" > "$vroot/player/$version/mod_info.yaml"
    printf '%s\n' "$version" > "$vroot/state/current"
    # The entry point: the stub and the native host it loads (stub.c).
    cp "$host/OniMoono.exe" "$host/OniMoonoHost.dll" "$vroot/"
    run versioned "$wroot\\OniMoono.exe"
    checks "windows versioned" "$logs/Player-prev.log" "$logs/Player.log" "the entry point $wroot\\OniMoono.exe" "$wroot\\OniMoono.exe" "$wroot" "${args[@]}"
    expect "windows versioned second: chose its version" "$logs/Player.log" "playing version $version"
    cmp -s "$vroot/Restarter.exe" "$host/OniMoono.exe" && pass "windows versioned: Restarter.exe beside the entry point is the native host" \
        || fail "windows versioned: no Restarter.exe beside the entry point ($(ls "$vroot" | tr '\n' ' '))"
    cp -r "$host" "$tmp/player"
    restart=1x3 single="check-restart-$$" run player "$wtmp\\player\\OniMoono.exe"
    checks "windows player" "$logs/Player-prev.log" "$logs/Player.log" "this executable" "$wtmp\\player\\OniMoono.exe" "$wtmp\\player" "${args[@]}"
    once "windows player" "$logs/Player-prev.log" "$logs/Player.log" "$tmp/home-player/starts"
    # A second start while the game runs (--no-focus: it leaves the game's window as it is).
    whome="$wtmp\\home-second"; mkdir -p "$(wslpath "$whome")"
    python3 -I "$root/scripts/runqlib/winenv.py" mute "$(wslpath "$whome")" 2> /dev/null || true
    logs="$(wslpath "$whome")/AppData/LocalLow/Klei/Oxygen Not Included"
    export ONI_TEST_APP_RESTART='' ONI_MOONO_SINGLE_INSTANCE="check-second-$$" ONI_TEST_APP_RESTART_STARTS=''
    args=(--run-home "$whome" --audio-wav "$whome" --game-tweak none --splash none --log-paths full
        --native-override "steam_api64=$wtmp\\stub\\steam_api64.dll" --no-focus --frames 3000 -- "$exe" -screen-fullscreen 0 -monitor 2)
    winrun "$wtmp\\player\\OniMoono.exe" "$tmp/first-second.out" "${args[@]}" &
    first=$!
    second "windows" "$logs/Player.log" "$first" "$tmp/second.out" winrun "$wtmp\\player\\OniMoono.exe" "$tmp/second.out" "${args[@]}"
    wait "$first" 2> /dev/null || true
fi

if [ "$which" = mac ]; then
    player_src="${MAC_PLAYER:-$root/out/bin/OniMoono.Host/debug}"
    bundle_src="$player_src/OniMoono.app/Contents/MacOS"
    [ -x "$bundle_src/OniMoono" ] || { echo "mac: no app bundle in $player_src (scripts/build-native-host-mac.sh)"; exit 1; }
    tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
    tmp="$(cd "$tmp" && pwd -P)"
    common="$tmp/Program Files (x86)/Steam/steamapps/common"
    mkdir -p "$common" "$tmp/steam"
    ln -s "$(cd "${MAC_GAME:?MAC_GAME: the folder holding OxygenNotIncluded.app}" && pwd)" "$common/OxygenNotIncluded"
    exe="$common/OxygenNotIncluded/OxygenNotIncluded.app/Contents/MacOS/Oxygen Not Included"
    steam=(); [ -n "${MAC_STEAM:-}" ] && steam=(--native-override "steam_api=$MAC_STEAM")
    run() { # run LAYOUT START: from a run home of its own; its logs' folder in $logs
        local home="$tmp/home-$1"
        mkdir -p "$home"
        logs="$home/Library/Logs/Klei/Oxygen Not Included"
        args=(--run-home "$home" ${steam[@]+"${steam[@]}"} --game-tweak none --splash none --log-paths full --headless --frames "$frames" -- "$exe" "${game_args[@]}")
        local status=0
        (cd "$tmp" && ONI_UPDATE_RELEASES_URL=none ONI_MOONO_CRASH_DIALOG=off ONI_HOST_NO_DIALOG=1 ONI_MOONO_STEAM_ROOTS="$tmp/steam" ONI_TEST_APP_RESTART=1 \
            perl -e 'alarm 600; exec @ARGV' "$2" "${args[@]}" > "$home/first.out" 2>&1) || status=$?
        [ $status -eq 0 ] && pass "mac $1: first run exit 0" || fail "mac $1: first run exit $status ($(tail -3 "$home/first.out" | tr '\n' ' '))"
        wait_runs "$logs"
    }
    vroot="$tmp/versioned"
    mkdir -p "$vroot/player" "$vroot/state"
    cp -R "$player_src" "$vroot/player/$version"
    mod_info "$version" > "$vroot/player/$version/mod_info.yaml"
    echo "$version" > "$vroot/state/current"
    cp "$vroot/player/$version/OniMoono" "$vroot/OniMoono"
    vbundle="$vroot/player/$version/OniMoono.app/Contents/MacOS"
    run versioned "$vroot/OniMoono"
    checks "mac versioned" "$logs/Player-prev.log" "$logs/Player.log" "the entry point $vroot/OniMoono" "$vbundle/OniMoono" "$vbundle" "${args[@]}"
    expect "mac versioned second: chose its version" "$logs/Player.log" "playing version $version"
    cp -R "$player_src" "$tmp/player"
    run player "$tmp/player/OniMoono"
    pbundle="$tmp/player/OniMoono.app/Contents/MacOS"
    checks "mac player" "$logs/Player-prev.log" "$logs/Player.log" "this executable" "$pbundle/OniMoono" "$pbundle" "${args[@]}"
fi

echo "check-restart $which: $ok ok, $bad failed"
[ $bad -eq 0 ]
