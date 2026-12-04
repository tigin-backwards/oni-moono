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
#   launch-option  Steam quit, the game's launch option set to ours with --sandbox standard
#                  (the old one kept and put back), Steam started again, the game started with
#                  steam://rungameid/457140: ours in the sandbox from Steam, the overlay's library
#                  loaded in the sandboxed game, Shift+Tab captured on screen, then the game ended
#                  and the launch option put back with Steam closed
#   bash scripts/real-mac/steam-sandbox.sh PLAYER SAVE OUT [direct|launch-option|all]
# SC2015: `TEST && pass || fail` is an if/else here, as pass always succeeds.
# shellcheck disable=SC2015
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
signed_in() { grep -qE '"ActiveUser"[[:space:]]+"[1-9]' "$steam_root/registry.vdf" 2> /dev/null && pgrep -x steam_osx > /dev/null; }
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
    expect "direct: Steam's path calls checked (the game's own steam_api)" "$log" "sandbox: Steam's 8 calls that take a path are checked"
    expect "direct: the game's Steam start" "$log" 'sandbox probe: Steam: the game.s Steam start: ALLOWED'
    expect "direct: a signed-in account" "$log" 'sandbox probe: Steam: the account: ALLOWED'
    expect "direct: the Workshop's subscriptions listed" "$log" 'sandbox probe: Steam: Workshop subscriptions: ALLOWED'
    expect "direct: Steam Input answered" "$log" 'sandbox probe: Steam: Steam Input: ALLOWED'
    expect "direct: Steam's write to the Desktop refused by the check" "$log" 'sandbox blocked: steam .*Desktop/moono-probe'
    [ ! -e "$HOME/Desktop/moono-probe" ] && pass "direct: nothing written on the Desktop" || fail "direct: $HOME/Desktop/moono-probe exists"
    other=$(grep 'sandbox blocked: steam' "$log" | grep -v 'moono-probe' | head -1)
    [ -z "$other" ] && pass "direct: no other Steam refusal" || fail "direct: another Steam refusal: ${other:0:200}"
    expect "direct: the save resumed" "$log" 'Loaded \['
    grep -E 'sandbox probe: Steam' "$log" | sed 's/^.*sandbox probe: /INFO /' | tee -a "$report"
    say "INFO direct: $(wc -l < "$out/direct-denials-grouped.txt") kinds of refusal (direct-denials-grouped.txt)"
fi

if [ "$which" = launch-option ] || [ "$which" = all ]; then
    config=$(ls "$steam_root"/userdata/*/config/localconfig.vdf | head -1)
    cp "$config" "$out/localconfig.vdf.before"
    old=$(python3 -I "$here/launch-option.py" get "$config")
    say "INFO launch option before: ${old:-(none)}"
    osascript -e 'quit app "Steam"' > /dev/null 2>&1
    for _ in $(seq 1 60); do pgrep -x steam_osx > /dev/null || break; sleep 1; done
    pgrep -x steam_osx > /dev/null && { fail "Steam didn't quit"; exit 1; }
    python3 -I "$here/launch-option.py" set "$config" "\"$player\" --sandbox standard -- %command%"
    say "INFO launch option now: $(python3 -I "$here/launch-option.py" get "$config")"
    put_back() {
        osascript -e 'quit app "Steam"' > /dev/null 2>&1
        for _ in $(seq 1 60); do pgrep -x steam_osx > /dev/null || break; sleep 1; done
        python3 -I "$here/launch-option.py" set "$config" "$old"
        say "INFO launch option put back: $(python3 -I "$here/launch-option.py" get "$config")"
        open -a Steam
    }
    trap put_back EXIT
    open -a Steam
    for _ in $(seq 1 120); do signed_in && break; sleep 2; done
    signed_in && pass "launch-option: Steam signed in again (Remember me)" || { fail "launch-option: Steam didn't sign in again"; exit 1; }
    sleep 10
    logs="$HOME/Library/Logs/Klei/Oxygen Not Included"
    mkdir -p "$logs"
    : > "$logs/Player.log"
    denials launch
    open "steam://rungameid/457140"
    game_pid=""
    for _ in $(seq 1 90); do
        game_pid=$(pgrep -n -f 'OniMoono.app/Contents/MacOS/OniMoono')
        [ -n "$game_pid" ] && [ "$(pgrep -f 'OniMoono.app/Contents/MacOS/OniMoono' | wc -l)" -ge 2 ] && grep -q 'Loaded scene' "$logs/Player.log" 2> /dev/null && break
        sleep 2
    done
    sleep 20
    cp "$logs/Player.log" "$out/launch-Player.log"
    log="$out/launch-Player.log"
    expect "launch-option: started from Steam's launch option" "$log" "launch: from Steam's launch options"
    expect "launch-option: in the sandbox" "$log" "this game runs in Moono's sandbox \(a Seatbelt profile\)"
    expect "launch-option: Steam's path calls checked" "$log" "sandbox: Steam's 8 calls that take a path are checked"
    expect "launch-option: the game's Steam login" "$log" 'Logged into Steam'
    refuse "launch-option: no Steam refusal" "$log" 'sandbox blocked: steam'
    # The sandboxed game: the newest process of our bundle that runs in a sandbox.
    for p in $(pgrep -f 'OniMoono.app/Contents/MacOS/OniMoono'); do
        sudo -n launchctl procinfo "$p" 2> /dev/null | grep -q 'sandboxed = probably' && game_pid=$p
    done
    say "INFO launch-option: the sandboxed game is process ${game_pid:-?}"
    sudo -n launchctl procinfo "$game_pid" 2> /dev/null | grep -E 'responsible path|sandboxed' | sed 's/^/INFO /' | tee -a "$report"
    vmmap "$game_pid" 2> /dev/null | grep -q gameoverlayrenderer && pass "launch-option: the overlay's library is loaded in the sandboxed game" \
        || fail "launch-option: the overlay's library isn't loaded in the sandboxed game"
    # The overlay: Shift+Tab to the game's window, captured before and after.
    screencapture -x "$out/overlay-before.png"
    if [ -x "$macinput" ]; then
        printf 'activate %s\nflags 56 131072\nkey 48 1 131072\nkey 48 0 131072\nflags 56 0\n' "$game_pid" | "$macinput" > "$out/macinput.txt" 2>&1
        sleep 3
        screencapture -x "$out/overlay-after.png"
        say "INFO launch-option: the overlay's captures: overlay-before.png, overlay-after.png (to look at)"
        printf 'activate %s\nflags 56 131072\nkey 48 1 131072\nkey 48 0 131072\nflags 56 0\n' "$game_pid" | "$macinput" > /dev/null 2>&1
    fi
    kill "$stream" 2> /dev/null
    group launch
    say "INFO launch-option: $(wc -l < "$out/launch-denials-grouped.txt") kinds of refusal (launch-denials-grouped.txt)"
    # The game ended (its launcher and their watchers), then the launch option put back.
    pkill -f 'OniMoono.app/Contents/MacOS/OniMoono'
    sleep 5
    pkill -9 -f 'OniMoono.app/Contents/MacOS/OniMoono' 2> /dev/null
fi
echo "steam-sandbox: $(grep -c '^PASS' "$report") passed, $(grep -c '^FAIL' "$report") failed"
