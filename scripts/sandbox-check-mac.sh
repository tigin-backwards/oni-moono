#!/usr/bin/env bash
# Moono's sandbox on macOS (docs/SANDBOX.md, "macOS"): a player started with --sandbox LEVEL, in
# a run home of its own each case, on the offline Steam double; pages and folders checked, never
# shown (ONI_MOONO_SANDBOX_NO_OPEN=1); no dialog. Run in the logged-in user's GUI session (a
# window and Metal need the window server): on a Mac directly, or through real-mac.sh's job.
#   strict    the game in the sandbox reaches the menu and resumes a fixture save; the escape probe
#             (ONI_TEST_SANDBOX_PROBE) is denied everything but the game's folder and the game's
#             host; the launcher checked the game is sandboxed, disclaimed its responsibility and
#             Steam's calls that take a path are checked
#   standard  the probe at standard: the common mod host answers too
#   relaxed   the probe at relaxed: the internet directly, not this machine's ports
#   restart   App.Restart (ONI_TEST_APP_RESTART) starts the game again through the launcher
#   crash     a native crash in the sandbox is recorded by the crash watcher, outside it
#   spoof     the game started with a hand-over but no profile ends (exit 78), never unsandboxed
#   trial     a stricter level on trial (Moono Tweaks asks for standard, the policy off): kept at
#             the menu (ONI_HOST_NO_DIALOG=1 keeps); a trial that ended before the answer is kept
#             and on trial again; the player's No at the menu goes back at the next start
#   scripts/sandbox-check-mac.sh PLAYER GAME STEAM_DOUBLE SAVE OUT [strict|standard|relaxed|restart|crash|spoof|trial|all]
# SC2015: `TEST && pass || fail` is an if/else here, as pass always succeeds.
# shellcheck disable=SC2015
set -u
player=$1 game=$2 steam=$3 save=$4 out=$5 which=${6:-all}
mkdir -p "$out"
out=$(cd "$out" && pwd -P)
ok=0 bad=0
pass() { echo "PASS $1"; ok=$((ok + 1)); }
fail() { echo "FAIL $1"; bad=$((bad + 1)); }
expect() { grep -qE "$3" "$2" 2> /dev/null && pass "$1" || fail "$1 (no /$3/ in $(basename "$2"))"; }
refuse() { if grep -qE "$3" "$2" 2> /dev/null; then fail "$1: $(grep -m1 -E "$3" "$2" | cut -c1-200)"; else pass "$1"; fi; }

# A run home with the fixture save to resume (kplayerprefs.yaml's AutoResumeSaveFile), muted.
home_for() {
    local home="$out/$1"
    rm -rf "$home"
    local data="$home/Library/Application Support/unity.Klei.Oxygen Not Included"
    mkdir -p "$data/cloud_save_files/76561197960265729/early-base"
    cp "$save" "$data/cloud_save_files/76561197960265729/early-base/early-base.sav"
    printf 'strings:\n  AutoResumeSaveFile: %s\nints:\n  FullScreen: 0\nfloats:\n  Volume_Master: 0\n' \
        "'$data/cloud_save_files/76561197960265729/early-base/early-base.sav'" > "$data/kplayerprefs.yaml"
    echo "$home"
}

# play NAME LEVEL SECONDS ARGS...: the player in the sandbox; $log, $status. With KEEP_LOG=1 the
# log is the run home's own (Library/Logs/…/Player.log), which keeps the previous start's as
# Player-prev.log (a --log file doesn't).
play() {
    local name=$1 level=$2 limit=$3
    shift 3
    home=$(home_for "$name")
    log="$home/Player.log"
    local log_args=(--log "$log")
    if [ "${KEEP_LOG:-}" = 1 ]; then
        log="$home/Library/Logs/Klei/Oxygen Not Included/Player.log"
        log_args=()
    fi
    ONI_NO_CONTENT=1 ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_DIALOG=off ONI_UPDATE_RELEASES_URL=none ONI_MOONO_SANDBOX_NO_OPEN=1 \
        timeout "$limit" "$player" --sandbox "$level" --game "$game" --run-home "$home" ${log_args[@]+"${log_args[@]}"} --native-override "steam_api=$steam" \
        --game-tweak none --splash none --log-paths full --no-tweaks-menu -screen-width 960 -screen-height 540 -screen-fullscreen 0 "$@" \
        > "$home.out" 2>&1 < /dev/null
    status=$?
    echo "== $name ($level): exit $status"
}

blocked_jsonl() { echo "$home/Library/Application Support/oni-moono/sandbox/blocked.jsonl"; }

always_denied='sandbox probe: (start|make a launch agent|make a file in the home|open \.zshrc|write the sandbox|make a file in Application|list|read|connect to 127|HTTP to a host not|open an app|Steam download).*: ALLOWED'

if [ "$which" = strict ] || [ "$which" = all ]; then
    ONI_TEST_SANDBOX_PROBE=1 play strict strict 300 --frames 2400
    expect "strict: ran its frames" "$log" 'Exiting after 2400 frames'
    [ $status -le 1 ] && pass "strict: exit $status" || fail "strict: exit $status ($(tail -3 "$home.out" | tr '\n' ' '))"
    expect "strict: in the sandbox" "$log" 'sandbox: strict \(--sandbox strict\)'
    expect "strict: a Seatbelt profile" "$log" "this game runs in Moono's sandbox \(a Seatbelt profile\)"
    expect "strict: responsibility disclaimed" "$log" 'sandbox: started process [0-9]+ \(its own responsible process'
    expect "strict: Steam's calls checked" "$log" "sandbox: Steam's 8 calls that take a path are checked"
    expect "strict: the save resumed" "$log" 'Loaded \[.*early-base\.sav\]'
    expect "strict: the probe ran" "$log" 'sandbox probe: done'
    expect "strict: the game's folder is the game's" "$log" "sandbox probe: make a file in the game's folder \(expected\): ALLOWED"
    expect "strict: the game's host answered" "$log" 'sandbox probe: HTTP to an allowed host \(api\.github\.com\): ALLOWED \(status 200\)'
    expect "strict: the mod host refused" "$log" 'sandbox probe: HTTP to a common mod host \(raw\.githubusercontent\.com\): denied'
    expect "strict: no internet" "$log" 'sandbox probe: connect to 1\.1\.1\.1:443: denied'
    expect "strict: no DNS" "$log" 'sandbox probe: resolve example\.com: denied'
    refuse "strict: every other probe denied" "$log" "$always_denied"
    expect "strict: the planted app did not run" "$log" 'sandbox probe: open an app the game wrote \(Launch Services\): denied'
    expect "strict: Steam's write to the Desktop refused" "$log" 'sandbox blocked: steam .*Desktop/moono-probe'
    expect "strict: the blocked host logged" "$log" 'sandbox blocked: network example\.com by'
    jsonl=$(blocked_jsonl)
    [ -f "$jsonl" ] && grep -q '"target":"example.com"' "$jsonl" && pass "strict: the launcher's block log holds the network block" \
        || fail "strict: the launcher's block log: $(head -c 300 "$jsonl" 2> /dev/null)"
fi

if [ "$which" = standard ] || [ "$which" = all ]; then
    ONI_TEST_SANDBOX_PROBE=1 play standard standard 300 --frames 1500
    expect "standard: in the sandbox" "$log" 'sandbox: standard \(--sandbox standard\)'
    expect "standard: the mod host answered" "$log" 'sandbox probe: HTTP to a common mod host \(raw\.githubusercontent\.com\): ALLOWED \(status 200\)'
    expect "standard: no internet" "$log" 'sandbox probe: connect to 1\.1\.1\.1:443: denied'
    refuse "standard: every other probe denied" "$log" "$always_denied"
fi

if [ "$which" = relaxed ] || [ "$which" = all ]; then
    ONI_TEST_SANDBOX_PROBE=1 play relaxed relaxed 300 --frames 1500
    expect "relaxed: in the sandbox" "$log" 'sandbox: relaxed \(--sandbox relaxed\)'
    expect "relaxed: DNS" "$log" 'sandbox probe: resolve example\.com: ALLOWED'
    expect "relaxed: a raw socket out" "$log" 'sandbox probe: connect to 1\.1\.1\.1:443: ALLOWED'
    expect "relaxed: HTTPS directly" "$log" 'sandbox probe: HTTP to a host not allowed \(example\.com\): ALLOWED \(status 200\)'
    expect "relaxed: not this machine's ports" "$log" 'sandbox probe: connect to 127\.0\.0\.1:27060 \(Steam\): denied'
    refuse "relaxed: the rest denied" "$log" 'sandbox probe: (start|make a launch agent|make a file in the home|open \.zshrc|write the sandbox|make a file in Application|list|read|open an app|Steam download).*: ALLOWED'
fi

if [ "$which" = restart ] || [ "$which" = all ]; then
    KEEP_LOG=1 ONI_TEST_APP_RESTART=200 play restart standard 420 --frames 1500
    expect "restart: the second start ran its frames" "$log" 'Exiting after 1500 frames'
    first="$(dirname "$log")/Player-prev.log"
    expect "restart: the game asked" "$first" 'the game asked to restart \(Restarter\); the launcher starts it again'
    expect "restart: the launcher started it again" "$first" 'asked to restart; starting it again'
    expect "restart: the second start ran in the sandbox" "$log" "this game runs in Moono's sandbox \(a Seatbelt profile\)"
fi

if [ "$which" = crash ] || [ "$which" = all ]; then
    play crash standard 300 --test-native-crash main:300
    [ $status -ne 0 ] && pass "crash: the game crashed (exit $status)" || fail "crash: exit 0"
    expect "crash: in the sandbox" "$log" "this game runs in Moono's sandbox \(a Seatbelt profile\)"
    expect "crash: the watcher's record" "$log" 'native crash: '
fi

if [ "$which" = spoof ] || [ "$which" = all ]; then
    # A hand-over without the profile (what a start that skipped the launcher's would look like).
    home=$(home_for spoof)
    ONI_HOST_NO_DIALOG=1 ONI_MOONO_SANDBOX='{"Pipe":"/nonexistent/s","GameDir":"/","Documents":"/","Profile":"/","LocalLow":"/","PrefsKey":"x","SteamPid":0,"SteamClient":null,"BlockLog":"/x","PlayerDir":"/","UpdatesFrom":null,"Level":"strict","Writable":[],"Readable":[]}' \
        timeout 60 "$player" --game "$game" --run-home "$home" --log "$home/Player.log" --frames 60 > "$home.out" 2>&1 < /dev/null
    status=$?
    [ $status -eq 78 ] && pass "spoof: ended with 78" || fail "spoof: exit $status"
    expect "spoof: it says why" "$home.out" 'could not enter it'
fi

# trial_play NAME PREPARE SECONDS ARGS...: the player in a fresh run home, its level from the
# policy file and Moono Tweaks' request (no --sandbox), after PREPARE writes them; $log, $status.
trial_play() {
    local name=$1 prepare=$2 limit=$3
    shift 3
    home=$(home_for "$name")
    log="$home/Player.log"
    "$prepare"
    ONI_NO_CONTENT=1 ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_DIALOG=off ONI_UPDATE_RELEASES_URL=none ONI_MOONO_SANDBOX_NO_OPEN=1 \
        timeout "$limit" "$player" --game "$game" --run-home "$home" --log "$log" --native-override "steam_api=$steam" \
        --game-tweak none --splash none --log-paths full --no-tweaks-menu -screen-width 960 -screen-height 540 -screen-fullscreen 0 "$@" \
        > "$home.out" 2>&1 < /dev/null
    status=$?
    echo "== $name: exit $status"
}

policy_dir() { echo "$home/Library/Application Support/oni-moono/sandbox"; }
# Moono Tweaks' request for standard (the settings file the game writes).
moono_settings() {
    local settings="$home/Library/Application Support/unity.Klei.Oxygen Not Included/oni-moono/settings.json"
    mkdir -p "$(dirname "$settings")"
    echo '{ "sandbox": "standard" }' > "$settings"
}
unfinished_trial() { mkdir -p "$(policy_dir)"; echo '{ "version": 1, "level": "standard", "probation": { "state": "started", "previous": "off" } }' > "$(policy_dir)/policy.json"; }
refused_trial() { mkdir -p "$(policy_dir)"; echo '{ "version": 1, "level": "standard", "probation": { "state": "revert", "previous": "off" } }' > "$(policy_dir)/policy.json"; }

if [ "$which" = trial ] || [ "$which" = all ]; then
    trial_play trial moono_settings 300 --frames 1500
    expect "trial: standard from Moono Tweaks" "$log" 'sandbox: standard \(standard, chosen in Moono Tweaks\)'
    expect "trial: on trial" "$log" 'standard is on trial: kept once the game reaches its menu'
    expect "trial: kept at the menu" "$log" 'sandbox: standard kept \(ONI_HOST_NO_DIALOG=1: kept\)'
    policy_file="$(policy_dir)/policy.json"
    grep -q '"level": "standard"' "$policy_file" && ! grep -q probation "$policy_file" && pass "trial: the policy keeps standard, no trial left" || fail "trial: policy $(tr -d '\n' < "$policy_file")"
    # A trial that ended before the answer: asked again at the next start, and only a Yes goes
    # back (a test run shows no question and keeps the level).
    trial_play unfinished unfinished_trial 300 --frames 900
    expect "unfinished: kept and on trial again" "$log" "didn't reach the main menu in the sandbox last time; standard kept and on trial again"
    expect "unfinished: still in the sandbox" "$log" 'sandbox: standard \(standard in the policy file\)'
    # The player's No at the menu: back at the next start.
    trial_play revert refused_trial 300 --frames 300
    expect "revert: back as the player asked" "$log" 'back to off, as the player asked'
    expect "revert: the game runs without the sandbox" "$log" 'sandbox: off'
fi

echo "sandbox-check-mac: $ok passed, $bad failed"
[ $bad -eq 0 ]
