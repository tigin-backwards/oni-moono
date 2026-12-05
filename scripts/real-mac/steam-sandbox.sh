#!/usr/bin/env bash
# The macOS sandbox with a signed-in Steam (docs/SANDBOX-MACOS.md, "Steam"), on the Mac in the
# logged-in user's session, once the user has signed in to Steam with "Remember me" (a quit and
# restart then keeps the session). Nothing asks for input. Each step writes OUT/report.txt lines
# PASS/FAIL/INFO; the sandbox's refusals (the kernel's reports) are kept per step.
#   direct         ours started directly (--sandbox standard, the Steam install's game, a run
#                  home), Steam running: the game's Steam start from the sandbox, the account, the
#                  Workshop's subscriptions and the first one's folder, Steam Input (Init; no
#                  controller attached), and Steam's download to the Desktop refused by the path
#                  check (nothing on the Desktop afterwards)
#   launch-option  at each of $LEVELS (standard strict): Steam quit, the game's launch option set
#                  to ours with the probe's variables (the old one kept and put back), Steam
#                  started again, the game started with steam://rungameid/457140, its fixture save
#                  outside save_files and cloud_save_files (the game moves a save there into Steam
#                  Cloud's folder): ours in the sandbox from Steam, Steam in the broker, an item
#                  subscribed ($SUBSCRIBE, else 1717463209: not subscribed yet), installed by
#                  Steam, its file moved into the game's folder by the broker and unsubscribed,
#                  Steam Input, Steam's files, pipe, shared memory and ports refused, no exception
#                  port of Steam's chain kept; then, from outside, each of our processes' lsof,
#                  lsmp, vmmap and launchctl procinfo (descriptors, Mach ports, the overlay's
#                  library, responsibility), every process's pipes and sockets, Shift+Tab captured
#                  on screen; Steam Cloud's log of the runs (nothing of the game's uploaded)
#   bash scripts/real-mac/steam-sandbox.sh PLAYER SAVE OUT [direct|launch-option|all]
# SC2015: `TEST && pass || fail` is an if/else here, as pass always succeeds.
# shellcheck disable=SC2015
# SC2024: sudo runs the readers (lsof, lsmp, vmmap, launchctl) only; their output is ours to write.
# shellcheck disable=SC2024
set -u
player=$1 save=$2 out=$3 which=${4:-all}
mkdir -p "$out"
out=$(cd "$out" && pwd -P)
steam_root="$HOME/Library/Application Support/Steam"
game="$steam_root/steamapps/common/OxygenNotIncluded/OxygenNotIncluded.app"
here=$(cd "$(dirname "$0")" && pwd -P)
macinput="$HOME/oni-real-mac/tools/macinput"
report="$out/report.txt"
: > "$report"
say() { echo "$*" | tee -a "$report"; }
pass() { say "PASS $1"; }
fail() { say "FAIL $1"; }
expect() { grep -qE "$3" "$2" 2> /dev/null && pass "$1" || fail "$1 (no /$3/ in $(basename "$2"))"; }
refuse() { if grep -qE "$3" "$2" 2> /dev/null; then fail "$1: $(grep -m1 -E "$3" "$2" | cut -c1-200)"; else pass "$1"; fi; }
# Signed in: Steam runs and its connection log's last logon state is "Logged On" (macOS's
# registry.vdf has no ActiveUser).
signed_in() {
    pgrep -x steam_osx > /dev/null || return 1
    grep -E '^\[[0-9 :-]+\] \[(Logged On|Logged Off|Logging On|Connecting)' "$steam_root/logs/connection_log.txt" 2> /dev/null | tail -1 | grep -q '\[Logged On,'
}
denials() { # NAME: start the kernel's reports for the game's processes
    /usr/bin/log stream --style compact --predicate 'eventMessage CONTAINS "Sandbox: OniMoono("' > "$out/$1-denials.txt" 2>&1 &
    stream=$!
}
group() { sed -E 's/^.*Sandbox: OniMoono\([0-9]+\) //; s/[0-9]{4,}/N/g' "$out/$1-denials.txt" | grep '^deny' | sort | uniq -c | sort -rn > "$out/$1-denials-grouped.txt"; }

signed_in || { fail "Steam isn't running signed in (registry.vdf's ActiveUser, steam_osx)"; exit 1; }
pass "Steam runs signed in"
[ -d "$game" ] || { fail "no game in Steam's library: $game"; exit 1; }
rm -f "$HOME/Desktop/moono-probe"

if [ "$which" = direct ] || [ "$which" = all ]; then
    home="$out/direct-home"
    rm -rf "$home"
    d="$home/Library/Application Support/unity.Klei.Oxygen Not Included"
    mkdir -p "$d/save_files"
    cp "$save" "$d/save_files/early-base.sav"
    printf 'strings:\n  AutoResumeSaveFile: %s\nfloats:\n  Volume_Master: 0\n' "'$d/save_files/early-base.sav'" > "$d/kplayerprefs.yaml"
    log="$home/Player.log"
    denials direct
    sleep 2
    ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_DIALOG=off ONI_UPDATE_RELEASES_URL=none ONI_MOONO_SANDBOX_NO_OPEN=1 ONI_TEST_SANDBOX_PROBE=1 ONI_TEST_SANDBOX_STEAM=1 \
        timeout 420 "$player" --sandbox standard --game "$game" --run-home "$home" --log "$log" --splash none --log-paths full --no-tweaks-menu \
        --frames 3600 -screen-width 1280 -screen-height 720 -screen-fullscreen 0 > "$out/direct.out" 2>&1 < /dev/null
    status=$?
    sleep 2
    kill "$stream" 2> /dev/null
    group direct
    say "INFO direct: exit $status"
    expect "direct: in the sandbox" "$log" "this game runs in Moono's sandbox \(a Seatbelt profile\)"
    expect "direct: Steam started in the broker" "$log" "sandbox: Steam started in the broker \\(outside the sandbox\\)"
    expect "direct: the game's Steam start" "$log" 'sandbox probe: steam signed in: the game.s Steam start: ALLOWED'
    expect "direct: a signed-in account" "$log" 'sandbox probe: steam signed in: the account: ALLOWED'
    expect "direct: the Workshop's subscriptions listed" "$log" 'sandbox probe: steam signed in: Workshop subscriptions: ALLOWED'
    expect "direct: Steam Input answered" "$log" 'sandbox probe: steam signed in: Steam Input: ALLOWED'
    expect "direct: Steam's write to the Desktop refused by the check" "$log" 'sandbox blocked: steam .*Desktop/moono-probe'
    [ ! -e "$HOME/Desktop/moono-probe" ] && pass "direct: nothing written on the Desktop" || fail "direct: $HOME/Desktop/moono-probe exists"
    other=$(grep 'sandbox blocked: steam' "$log" | grep -v 'moono-probe' | head -1)
    [ -z "$other" ] && pass "direct: no other Steam refusal" || fail "direct: another Steam refusal: ${other:0:200}"
    expect "direct: the save resumed" "$log" 'Loaded \['
    grep -E 'sandbox probe: steam signed in' "$log" | sed 's/^.*sandbox probe: /INFO /' | tee -a "$report"
    say "INFO direct: $(wc -l < "$out/direct-denials-grouped.txt") kinds of refusal (direct-denials-grouped.txt)"
fi

if [ "$which" = launch-option ] || [ "$which" = all ]; then
    config=$(ls "$steam_root"/userdata/*/config/localconfig.vdf | head -1)
    cp "$config" "$out/localconfig.vdf.before"
    old=$(python3 -I "$here/launch-option.py" get "$config")
    say "INFO launch option before: ${old:-(none)}"
    gamedir="$HOME/Library/Application Support/unity.Klei.Oxygen Not Included"
    logs="$HOME/Library/Logs/Klei/Oxygen Not Included"
    prefs="$gamedir/kplayerprefs.yaml"
    # The fixture outside save_files and cloud_save_files: the game moves a save in save_files
    # into Steam Cloud's folder, which Steam uploads (docs/SANDBOX-LINUX.md, "Testing").
    fixture="$gamedir/moono-fixture/early-base.sav"
    mkdir -p "$(dirname "$fixture")" "$logs"
    cp "$save" "$fixture"
    [ -f "$prefs" ] && cp "$prefs" "$out/kplayerprefs.yaml.before"
    cloud_log="$steam_root/logs/cloud_log.txt"
    cloud_size=$(wc -c < "$cloud_log" 2> /dev/null || echo 0)
    quit_steam() {
        osascript -e 'quit app "Steam"' > /dev/null 2>&1
        for _ in $(seq 1 60); do pgrep -x steam_osx > /dev/null || break; sleep 1; done
    }
    put_back() {
        quit_steam
        python3 -I "$here/launch-option.py" set "$config" "$old"
        say "INFO launch option put back: $(python3 -I "$here/launch-option.py" get "$config")"
        if [ -f "$out/kplayerprefs.yaml.before" ]; then cp "$out/kplayerprefs.yaml.before" "$prefs"; else rm -f "$prefs"; fi
        # moono-probe: the probe's planted app, which it can't list to remove (no app bundle is
        # readable in the sandbox)
        rm -rf "$gamedir/moono-fixture" "$gamedir/moono-probe" "$gamedir/moono-probe-steam-sockets.txt" "$gamedir/moono-probe-download.bin"
        open -a Steam
        for _ in $(seq 1 120); do signed_in && break; sleep 2; done
        tail -c +"$((cloud_size + 1))" "$cloud_log" > "$out/cloud_log-during.txt" 2> /dev/null
        say "INFO Steam Cloud's log during the runs: $(wc -l < "$out/cloud_log-during.txt") lines (cloud_log-during.txt)"
        grep -E 'AppID 457140' "$out/cloud_log-during.txt" | grep -iE 'upload' | grep -viE 'Skipping|0 files' | head -5 | sed 's/^/INFO cloud: /' | tee -a "$report"
    }
    trap put_back EXIT
    envprog="$out/env"
    printf '#include <stdlib.h>\n#include <string.h>\n#include <unistd.h>\nint main(int c, char **v) { int i = 1; for (; i < c && strchr(v[i], 61); i++) putenv(v[i]); if (i >= c) return 2; execv(v[i], v + i); return 127; }\n' > "$out/env.c"
    cc -o "$envprog" "$out/env.c" || { fail "the env program didn't build"; exit 1; }
    for level in ${LEVELS:-standard strict}; do
        printf "strings:\n  AutoResumeSaveFile: '%s'\nints:\n  FullScreen: 0\n  ResolutionWidth: 1280\n  ResolutionHeight: 720\nfloats:\n  Volume_Master: 0\n" "$fixture" > "$prefs"
        quit_steam
        pgrep -x steam_osx > /dev/null && { fail "Steam didn't quit"; exit 1; }
        # macOS's Steam runs the launch option itself, not through a shell: the variables go
        # through an env program (a VAR=value first word is taken for the program, "OS Error
        # 260"). Not /usr/bin/env: SIP drops the DYLD_* variables Steam sets (its overlay) at a
        # system program's start, which a player's launch option (ours first) keeps.
        python3 -I "$here/launch-option.py" set "$config" "$envprog ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_DIALOG=off ONI_TEST_SANDBOX_PROBE=1 ONI_TEST_SANDBOX_STEAM=1 ONI_TEST_SANDBOX_STEAM_SUBSCRIBE=${SUBSCRIBE:-1717463209} \"$player\" --sandbox $level -- %command%"
        say "INFO $level: launch option now: $(python3 -I "$here/launch-option.py" get "$config")"
        open -a Steam
        for _ in $(seq 1 120); do signed_in && break; sleep 2; done
        signed_in && pass "$level: Steam signed in again (Remember me)" || { fail "$level: Steam didn't sign in again"; exit 1; }
        sleep 20
        steam_pid=$(pgrep -x steam_osx | head -1)
        # Steam's IPC for the probe to try: its shared memory, local ports (Steam's own).
        { sudo -n lsof -p "$steam_pid" 2> /dev/null | awk '$5 == "PSXSHM" {print "shm/" $NF}' | sort -u | head -4
          sudo -n lsof -a -p "$steam_pid" -iTCP -sTCP:LISTEN -P -n 2> /dev/null | awk 'NR > 1 {sub(/.*:/, "", $9); print "tcp/" $9}' | sort -u; } > "$gamedir/moono-probe-steam-sockets.txt"
        say "INFO $level: Steam's IPC listed for the probe: $(tr '\n' ' ' < "$gamedir/moono-probe-steam-sockets.txt")"
        : > "$logs/Player.log"
        denials "$level"
        open "steam://rungameid/457140"
        started=$(wc -l < "$steam_root/logs/gameprocess_log.txt")
        for _ in $(seq 1 240); do
            grep -q 'sandbox probe: done' "$logs/Player.log" 2> /dev/null && break
            tail -n +"$((started + 1))" "$steam_root/logs/gameprocess_log.txt" | grep -q 'Failed running GameID 457140' && { fail "$level: Steam didn't start the launch option"; break; }
            sleep 2
        done
        sleep 5
        # Ours under Steam: its launcher, the watchers, the game.
        ours=()
        # (by the player's folder, which is this run's own: other runs' players aren't touched)
        # (by the command's first word, not anywhere in it, as this script's own command line has it)
        playerdir=$(dirname "$player")
        for p in $(ps -axo pid=,command= | awk -v d="$playerdir/" 'index($2, d) == 1 {print $1}'); do ours+=("$p"); done
        game_pid=""
        for p in "${ours[@]}"; do
            sudo -n launchctl procinfo "$p" > "$out/$level-procinfo-$p.txt" 2>&1
            sudo -n lsof -p "$p" > "$out/$level-lsof-$p.txt" 2>&1
            sudo -n lsmp -p "$p" > "$out/$level-lsmp-$p.txt" 2>&1
            sudo -n vmmap "$p" > "$out/$level-vmmap-$p.txt" 2>&1
            grep -q 'sandboxed = probably' "$out/$level-procinfo-$p.txt" && game_pid=$p
            say "INFO $level: process $p (parent $(ps -o ppid= -p "$p" | tr -d ' ')): $(ps -o command= -p "$p" | cut -c1-160)"
            say "INFO $level:   $(grep -cE 'gameoverlayrenderer' "$out/$level-vmmap-$p.txt") overlay regions; sandboxed: $(grep -m1 -E '^[[:space:]]*sandboxed =' "$out/$level-procinfo-$p.txt" | tr -d '\t'); $(grep -m1 'responsible path' "$out/$level-procinfo-$p.txt" | tr -d '\t')"
            say "INFO $level:   DYLD variables: $(grep -E '^[[:space:]]*(STEAM_)?DYLD_' "$out/$level-procinfo-$p.txt" | sed -E 's/^[[:space:]]+//; s/ => .*//' | tr '\n' ' ')"
            say "INFO $level:   task exception ports: $(awk '/exc_port_object +receiver_task/ {f = 1; next} f && NF == 0 {exit} f' "$out/$level-lsmp-$p.txt" | tr -s ' ' | tr '\n' ';')"
        done
        ps -axo pid,ppid,command | awk -v s="$steam_pid" 'NR == 1 || $2 == s || $1 == s' > "$out/$level-steam-children.txt"
        # Every process's pipes and sockets, to tell whose the game's other ends are.
        sudo -n lsof -n 2> /dev/null | awk '$5 == "PIPE" || $5 == "unix"' > "$out/$level-pipes.txt"
        cp "$logs/Player.log" "$out/$level-Player.log"
        log="$out/$level-Player.log"
        expect "$level: started from Steam's launch option" "$log" "launch: from Steam's launch options"
        expect "$level: in the sandbox" "$log" "this game runs in Moono's sandbox \(a Seatbelt profile\)"
        expect "$level: Steam started in the broker" "$log" "sandbox: Steam started in the broker \\(outside the sandbox\\)"
        expect "$level: no exception port of Steam's chain kept" "$log" 'sandbox probe: hold an exception port of the programs that started it: denied'
        expect "$level: the game's Steam start" "$log" 'steam signed in: the game.s Steam start: ALLOWED'
        expect "$level: a signed-in account" "$log" 'steam signed in: the account: ALLOWED'
        expect "$level: subscribed and installed by Steam" "$log" 'steam signed in: subscribe to [0-9]+ and wait for Steam.s download: ALLOWED'
        expect "$level: a Workshop file moved into the game's folder by the broker" "$log" 'steam signed in: a Workshop file downloaded into the game.s folder \(UGCDownloadToLocation\): ALLOWED'
        expect "$level: unsubscribed" "$log" 'steam signed in: unsubscribe again: ALLOWED'
        expect "$level: Steam Input answered" "$log" 'steam signed in: Steam Input: ALLOWED'
        refuse "$level: none of Steam's files, pipe, shared memory or ports reached" "$log" 'steam signed in: (read|list|open|connect).*: ALLOWED'
        expect "$level: the save resumed" "$log" 'Loaded \['
        launcher=${ours[0]:-}
        [ -n "$launcher" ] && grep -q gameoverlayrenderer "$out/$level-vmmap-$launcher.txt" && pass "$level: Steam's overlay is in the launcher (DYLD_INSERT_LIBRARIES kept)" \
            || fail "$level: Steam's overlay isn't in the launcher (process ${launcher:-?}): the start isn't a player's"
        [ -n "$game_pid" ] && refuse "$level: no DYLD variable in the sandboxed game" "$out/$level-procinfo-$game_pid.txt" '^[[:space:]]*(STEAM_)?DYLD_'
        [ -n "$game_pid" ] && ! grep -q gameoverlayrenderer "$out/$level-vmmap-$game_pid.txt" && pass "$level: Steam's overlay isn't in the sandboxed game" \
            || fail "$level: the overlay's library in the sandboxed game (process ${game_pid:-?})"
        grep -E 'sandbox probe: (steam signed in|Steam)' "$log" | sed 's/^.*sandbox probe: /INFO /' | cut -c1-400 | tee -a "$report"
        if [ -n "$game_pid" ]; then
            # Descriptors in the game but its own: anything but its files, the system's and the
            # broker's socket came from outside.
            awk 'NR > 1 {print $4, $5, $9, $10}' "$out/$level-lsof-$game_pid.txt" | grep -E '^[0-9]+[rwu]? ' > "$out/$level-game-fds.txt"
            say "INFO $level: the game's descriptors (lsof): $(wc -l < "$out/$level-game-fds.txt"), kinds: $(awk '{print $2}' "$out/$level-game-fds.txt" | sort | uniq -c | tr '\n' ' ')"
            # Mach rights to Steam's processes (lsmp names the process at a send right's other end).
            grep -iE 'steam|ipctool' "$out/$level-lsmp-$game_pid.txt" | head -5 | sed "s/^/INFO $level: game's port: /" | tee -a "$report"
            # The overlay: Shift+Tab to the game's window, captured before and after.
            screencapture -x "$out/$level-overlay-before.png"
            if [ -x "$macinput" ]; then
                printf 'activate %s\nflags 56 131072\nkey 48 1 131072\nkey 48 0 131072\nflags 56 0\n' "$game_pid" | "$macinput" > "$out/$level-macinput.txt" 2>&1
                sleep 3
                screencapture -x "$out/$level-overlay-after.png"
                printf 'activate %s\nflags 56 131072\nkey 48 1 131072\nkey 48 0 131072\nflags 56 0\n' "$game_pid" | "$macinput" > /dev/null 2>&1
            fi
        fi
        kill "$stream" 2> /dev/null
        group "$level"
        say "INFO $level: $(wc -l < "$out/$level-denials-grouped.txt") kinds of refusal ($level-denials-grouped.txt)"
        # The game ended: its launcher (the first of ours) and the rest by pid, never by name.
        [ ${#ours[@]} -gt 0 ] && kill "${ours[@]}" 2> /dev/null
        sleep 8
        [ ${#ours[@]} -gt 0 ] && kill -9 "${ours[@]}" 2> /dev/null
        grep -E 'AppID 457140' "$steam_root/logs/gameprocess_log.txt" | tail -12 > "$out/$level-gameprocess.txt"
    done
fi
echo "steam-sandbox: $(grep -c '^PASS' "$report") passed, $(grep -c '^FAIL' "$report") failed"
