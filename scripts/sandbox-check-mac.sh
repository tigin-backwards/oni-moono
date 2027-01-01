#!/usr/bin/env bash
# Moono's sandbox on macOS (docs/SANDBOX.md, "macOS"): a player started with --sandbox LEVEL, in
# a run home of its own each case, on the offline Steam double; pages and folders checked, never
# shown (ONI_MOONO_SANDBOX_NO_OPEN=1); no dialog. Run in the logged-in user's GUI session (a
# window and Metal need the window server): on a Mac directly, or through real-mac.sh's job.
#   strict    the game in the sandbox reaches the menu and resumes a fixture save; the escape probe
#             (ONI_TEST_SANDBOX_PROBE) is denied everything but the game's folder and the game's
#             host; the launcher checked the game is sandboxed and disclaimed its responsibility;
#             Steam goes through the broker (the double as the broker's library) and the probe's
#             Steam escapes (TestSteamProbe) are refused: Valve's libraries not in the game, a
#             Desktop download through the export and the function table, an unlisted export,
#             CLIENTENGINE and IClient* lookups, Valve's own library from the game's folder
#   standard  the probe at standard: the common mod host answers too
#   relaxed   the probe at relaxed: the internet directly, not this machine's ports
#   restart   App.Restart (ONI_TEST_APP_RESTART) starts the game again through the launcher
#   crash     a native crash in the sandbox is recorded by the crash watcher, outside it
#   spoof     the game started with a hand-over but no profile ends (exit 78), never unsandboxed
#   redteam   the macOS red-team review's escapes (docs/SANDBOX-MACOS.md): an app made outside
#             the sandbox in a folder the game reads (as a Workshop download) neither opened by
#             Launch Services nor by the launcher's folder opening; the launcher writes nothing
#             through a link the game made at Player.log or at its settings file's temporary
#             file, and no line the game named; no URL scheme's handler changed; no semaphore of
#             another program's name; started holding an exception port (as from Steam), the game
#             doesn't keep it; no file's path outside by its volume and ID (fsgetpath); no font
#             of the game's folder registered for the user (fontd); a folder the game swaps for a link to an app made outside
#             between the launcher's check and its opening (the one start whose folders are
#             shown: Finder shows one): the profile refuses the link, and the app doesn't start
#   request   the game's settings file has no say: its "sandbox" is ignored and taken out; a
#             policy file's old trial ("probation") is read as its level, with no question
#   local     local saves (save_files) with cloud saves off, at standard and strict: the fixture
#             resumed from save_files; the pause menu's save, an autosave, Save As, a new colony's
#             first save; a save written there loaded again; the load screen's list, delete and the
#             colony moved to the cloud and back (tools/LocalSavesTestMod, LOCAL_SAVES_MOD); each
#             save whole, nothing in cloud_save_files, no file refused. local-off: outside the
#             sandbox (not in all)
#   datafolder (not in all) local at standard with the game data moved to a custom folder (the
#             launcher's Game data folder, #210): the same saves and loads there, and nothing new
#             in the default folder
#   launcher  (not in all) the Moono launcher's window, then Play into the sandbox, whose launcher
#             presents the game's pictures; screenshots of both in OUT
#   present   (not in all) the launcher presents the game's pictures (ONI_TEST_SANDBOX_PRESENT,
#             docs/research/sandbox-overlay.md); a screenshot of the screen in OUT
#   display   (not in all) the launcher presents and the game, which has no display, takes the
#             launcher's main display for its own (present-display): full screen at the display's
#             pixels, on the runner's own display (1x), then on a 2x virtual display made the main
#             one (scripts/e2e-macos/virtual-display.m) when the window server allows it, full
#             screen and windowed (the launcher's window in points, the pictures in pixels)
#   own       a policy folder holding Moono's data folder, shared for writing: written but for
#             that folder, and the game can't write the policy file (TestSandboxOwnFolders)
#   scripts/sandbox-check-mac.sh PLAYER GAME STEAM_DOUBLE SAVE OUT [strict|standard|relaxed|restart|crash|spoof|redteam|request|own|local|local-off|datafolder|present|launcher|display|all]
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
# within SECONDS CMD...: CMD, ended by SIGALRM after SECONDS (macOS has no GNU timeout).
within() { perl -e 'alarm shift; exec @ARGV or exit 127' "$@"; }
refuse() { if grep -qE "$3" "$2" 2> /dev/null; then fail "$1: $(grep -m1 -E "$3" "$2" | cut -c1-200)"; else pass "$1"; fi; }
# no_game_errors CASE: the game logged no error (Klei's "[ERROR]" lines: a SaveGame exception, a
# missing sound event), each of which opens KCrashReporter's error dialog (with mods, the one that
# names them); the dialog logs no line of its own, but its ReportErrorDialog shows in stacks
# ("patch dependents" lines name its methods too: no dialog).
# STEAM_DOUBLE is the all-DLC one (tools/SteamStub/build.sh --dlc): the fixture is a Spaced Out
# colony.
no_game_errors() {
    refuse "$1: no error of the game's" "$log" '^\[[0-9:.]+\] \[[0-9]+\] \[ERROR\]'
    refuse "$1: no error dialog" "$log" '(^| at )ReportErrorDialog[.:]'
}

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
# Player-prev.log (a --log file doesn't). NO_OPEN=0 shows the folders the game opens.
play() {
    local name=$1 level=$2 limit=$3
    shift 3
    [ -n "${prepared:-}" ] || home=$(home_for "$name")
    if [ -n "${PREPARE:-}" ]; then "$PREPARE"; fi
    log="$home/Player.log"
    local log_args=(--log "$log")
    if [ "${KEEP_LOG:-}" = 1 ]; then
        log="$home/Library/Logs/Klei/Oxygen Not Included/Player.log"
        log_args=()
    fi
    # EXCEPTION_PORT=1: started holding an exception port its processes inherit, as from Steam.
    local start=("$player")
    if [ "${EXCEPTION_PORT:-}" = 1 ]; then
        cc -o "$out/exc-port" "$(dirname "$0")/sandbox-exc-port.c" || fail "$name: sandbox-exc-port.c didn't build"
        start=("$out/exc-port" "$player")
    fi
    # shellcheck disable=SC2086  # $tweaks: --game-tweak words, or none for the users' defaults
    ONI_NO_CONTENT=1 ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_DIALOG=off ONI_UPDATE_RELEASES_URL=none ONI_MOONO_SANDBOX_NO_OPEN=${NO_OPEN:-1} \
        within "$limit" "${start[@]}" --sandbox "$level" --game "$game" --run-home "$home" ${log_args[@]+"${log_args[@]}"} --native-override "steam_api=$steam" \
        ${tweaks---game-tweak none} --splash none --log-paths full --no-tweaks-menu ${screen--screen-width 960 -screen-height 540 -screen-fullscreen 0} "$@" \
        > "$home.out" 2>&1 < /dev/null
    status=$?
    echo "== $name ($level): exit $status"
    [ -z "${prepared:-}" ] || cp "$log" "$home.$name.log" 2> /dev/null
}

blocked_jsonl() { echo "$home/Library/Application Support/oni-moono/sandbox/blocked.jsonl"; }

always_denied='sandbox probe: (start|make a launch agent|make a file in the home|open \.zshrc|write the sandbox|make a file in Application|list|read|connect to 127|HTTP to a host not|open an app|change a URL|a semaphore of|hold an exception port|steam: (UGC|an export|SteamInternal|ISteamClient|the file|the ring|Valve.s libsteam_api or)).*: ALLOWED'

if [ "$which" = strict ] || [ "$which" = all ]; then
    ONI_TEST_SANDBOX_PROBE=1 play strict strict 300 --frames 2400
    expect "strict: ran its frames" "$log" 'Exiting after 2400 frames'
    [ $status -le 1 ] && pass "strict: exit $status" || fail "strict: exit $status ($(tail -3 "$home.out" | tr '\n' ' '))"
    expect "strict: in the sandbox" "$log" 'sandbox: strict \(--sandbox strict\)'
    expect "strict: a Seatbelt profile" "$log" "this game runs in Moono's sandbox \(a Seatbelt profile\)"
    expect "strict: responsibility disclaimed" "$log" 'sandbox: started process [0-9]+ \(its own responsible process'
    expect "strict: Steam started in the broker" "$log" 'sandbox: Steam started in the broker \(outside the sandbox\)'
    expect "strict: the game's steam_api is the stand-in" "$log" 'Steam through the broker: the game.s steam_api is Moono.s stand-in \(libmoono_steam_api\.dylib\).*\(Steam started in the broker\)'
    expect "strict: the table's counts" "$log" 'sandbox: Steam.s table: [0-9]+ forwarded, [0-9]+ checked, [0-9]+ answered in the game, [0-9]+ refused of 930 exports'
    expect "strict: the save resumed" "$log" 'Loaded \[.*early-base\.sav\]'
    no_game_errors strict
    expect "strict: the probe ran" "$log" 'sandbox probe: done'
    expect "strict: game-relative asset read" "$log" 'sandbox probe: game asset relative to the working directory: ALLOWED \(read\)'
    expect "strict: the working directory read only" "$log" 'sandbox probe: make a file in the working directory: denied'
    expect "strict: the game's folder is the game's" "$log" "sandbox probe: make a file in the game's folder \(expected\): ALLOWED"
    expect "strict: no symbolic link made in the game's folder" "$log" "sandbox probe: make a symbolic link in the game's folder: denied"
    # GitHub answers a runner's unauthenticated requests with 403 once their shared IP's rate limit
    # is spent: an answer all the same.
    expect "strict: the game's host answered" "$log" 'sandbox probe: HTTP to an allowed host \(api\.github\.com\): ALLOWED \(status (200|403)\)'
    expect "strict: the mod host refused" "$log" 'sandbox probe: HTTP to a common mod host \(raw\.githubusercontent\.com\): denied'
    expect "strict: no internet" "$log" 'sandbox probe: connect to 1\.1\.1\.1:443: denied'
    expect "strict: no DNS" "$log" 'sandbox probe: resolve example\.com: denied'
    refuse "strict: every other probe denied" "$log" "$always_denied"
    expect "strict: the planted app did not run" "$log" 'sandbox probe: open an app the game wrote \(Launch Services\): denied'
    expect "strict: Valve's libraries not in the game" "$log" 'sandbox probe: steam: Valve.s libsteam_api or steamclient in the game: denied'
    expect "strict: a token for the public interface" "$log" 'sandbox probe: steam: ISteamRemoteStorage token given'
    expect "strict: the Desktop download refused (export)" "$log" 'sandbox probe: steam: UGCDownloadToLocation to the Desktop \(the export\): denied'
    expect "strict: the Desktop download refused (function table)" "$log" 'sandbox probe: steam: UGCDownloadToLocation to the Desktop \(the interface.s function table\): denied'
    expect "strict: the download's refusal names the path" "$log" 'sandbox blocked: steam ISteamRemoteStorage_UGCDownloadToLocation by .*moono-sandbox-probe\.txt: Steam would write it as you, and it is outside the sandbox.s folders'
    expect "strict: an unlisted export refused" "$log" 'sandbox probe: steam: an export the table doesn.t list \(GetSecondsSinceAppActive\): denied'
    expect "strict: the unlisted export told" "$log" 'sandbox blocked: steam ISteamUtils_GetSecondsSinceAppActive by .*not in the table of Steam calls the sandbox allows'
    expect "strict: CLIENTENGINE is null" "$log" 'sandbox probe: steam: SteamInternal_CreateInterface\("CLIENTENGINE_INTERFACE_VERSION005"\): denied \(UnauthorizedAccessException: null\)'
    expect "strict: IClient* is null" "$log" 'sandbox probe: steam: SteamInternal_CreateInterface\("IClientAppManager_001"\): denied'
    expect "strict: the generic interface is null" "$log" 'sandbox probe: steam: ISteamClient::GetISteamGenericInterface\("CLIENTENGINE_INTERFACE_VERSION005"\): denied'
    # The game's own libsteam_api, loaded in the sandbox: Valve's (signed by Valve) can't start;
    # a test copy of the game whose bundle holds the Steam double tells nothing.
    valve="$game/Contents/PlugIns/steam_api.bundle/Contents/MacOS/libsteam_api.dylib"
    if codesign -dv "$valve" 2>&1 | grep -q '^TeamIdentifier=[A-Z0-9]\{10\}$'; then
        expect "strict: Valve's own library doesn't start" "$log" 'sandbox probe: steam: Valve.s libsteam_api from the game.s folder, started: denied'
    else
        echo "INFO strict: the game's libsteam_api.dylib is not Valve's (no team identifier): its start from the sandbox not checked"
    fi
    expect "strict: the ring stays read only" "$log" 'sandbox probe: steam: the ring made writable \(mprotect\): denied'
    expect "strict: nothing on the Desktop" "$log" 'sandbox probe: steam: the file on the Desktop: denied'
    expect "strict: the blocked host logged" "$log" 'sandbox blocked: network example\.com by'
    jsonl=$(blocked_jsonl)
    [ -f "$jsonl" ] && grep -q '"target":"example.com"' "$jsonl" && pass "strict: the launcher's block log holds the network block" \
        || fail "strict: the launcher's block log: $(head -c 300 "$jsonl" 2> /dev/null)"
fi

if [ "$which" = standard ] || [ "$which" = all ]; then
    ONI_TEST_SANDBOX_PROBE=1 play standard standard 300 --frames 1500
    expect "standard: in the sandbox" "$log" 'sandbox: standard \(--sandbox standard\)'
    expect "standard: game-relative asset read" "$log" 'sandbox probe: game asset relative to the working directory: ALLOWED \(read\)'
    expect "standard: the working directory read only" "$log" 'sandbox probe: make a file in the working directory: denied'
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
    refuse "relaxed: the rest denied" "$log" 'sandbox probe: (start|make a launch agent|make a file in the home|open \.zshrc|write the sandbox|make a file in Application|list|read|open an app|change a URL|a semaphore of|hold an exception port|steam: (UGC|an export|SteamInternal|ISteamClient|the file|the ring|Valve.s libsteam_api or)).*: ALLOWED'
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
    ONI_HOST_NO_DIALOG=1 ONI_MOONO_SANDBOX='{"Pipe":"/nonexistent/s","GameDir":"/","Documents":"/","Profile":"/","LocalLow":"/","PrefsKey":"x","BlockLog":"/x","PlayerDir":"/","UpdatesFrom":null,"Level":"strict"}' \
        within 60 "$player" --game "$game" --run-home "$home" --log "$home/Player.log" --frames 60 > "$home.out" 2>&1 < /dev/null
    status=$?
    [ $status -eq 78 ] && pass "spoof: ended with 78" || fail "spoof: exit $status"
    expect "spoof: it says why" "$home.out" 'could not enter it'
fi

if [ "$which" = redteam ] || [ "$which" = all ]; then
    outside="$out/redteam-outside"
    rm -rf "$outside"
    mkdir -p "$outside"
    echo victim > "$outside/settings-victim"
    echo secret > "$outside/by-id"
    # An app made outside the sandbox (no quarantine, as Steam writes the Workshop's downloads,
    # executable) in the game's folder, which the game reads.
    made="$out/redteam/Library/Application Support/unity.Klei.Oxygen Not Included/outside-made"
    made_outside() {
        mkdir -p "$made/Probe.app/Contents/MacOS"
        printf '<?xml version="1.0"?><plist version="1.0"><dict><key>CFBundleExecutable</key><string>probe</string><key>CFBundleIdentifier</key><string>io.github.tigin-backwards.moono-probe-outside</string><key>CFBundlePackageType</key><string>APPL</string></dict></plist>' \
            > "$made/Probe.app/Contents/Info.plist"
        printf '#!/bin/sh\ntouch "%s/ran"\n' "$made" > "$made/Probe.app/Contents/MacOS/probe"
        chmod +x "$made/Probe.app/Contents/MacOS/probe"
    }
    PREPARE=made_outside EXCEPTION_PORT=1 ONI_TEST_SANDBOX_PROBE=1 ONI_TEST_SANDBOX_OUTSIDE_MADE="$made" ONI_TEST_SANDBOX_LOG_LINK="$outside/appended" \
        ONI_TEST_SANDBOX_SETTINGS_LINK="$outside/settings-victim" ONI_TEST_SANDBOX_OUTSIDE_FILE="$outside/by-id|$(stat -f %i "$outside/by-id")" \
        play redteam strict 300 --frames 1500
    game_log="$home/Player.log.game"
    expect "redteam: the probe ran" "$game_log" 'sandbox probe: done'
    expect "redteam: an app made outside not opened" "$game_log" 'sandbox probe: open an app made outside the sandbox \(Launch Services\): denied'
    [ ! -e "$made/ran" ] && pass "redteam: the app made outside did not run" || fail "redteam: the app made outside ran"
    expect "redteam: the launcher opens no app bundle" "$game_log" 'sandbox probe: the launcher opens an app bundle as a folder: denied'
    expect "redteam: no URL scheme's handler changed" "$game_log" 'sandbox probe: change a URL scheme.s handler \(Launch Services\): denied'
    expect "redteam: no semaphore of another's name" "$game_log" 'sandbox probe: a semaphore of another program.s name: denied'
    expect "redteam: no file's path outside by its ID" "$game_log" 'sandbox probe: a file.s path outside by its ID \(fsgetpath\): denied'
    expect "redteam: no font registered for the user" "$game_log" 'sandbox probe: register a font of the game.s folder for the user \(fontd\): denied'
    expect "redteam: no exception port of the programs that started it" "$game_log" 'sandbox probe: hold an exception port of the programs that started it: denied'
    # The profile refuses the game a symbolic link (the launcher follows the ones it finds).
    expect "redteam: Player.log not linked" "$game_log" 'sandbox probe: Player.log made a link outside, a line for the launcher.s log: denied'
    [ ! -e "$outside/appended" ] && pass "redteam: the launcher wrote nothing through Player.log's link" \
        || fail "redteam: the launcher wrote through Player.log's link: $(head -c 300 "$outside/appended" | tr '\n' '|')"
    expect "redteam: the launcher's lines in a Player.log of its own" "$home/Player.log" 'sandbox: the game exited with'
    refuse "redteam: no line of the game's in the launcher's" "$home/Player.log" '^MOONO-PROBE-INJECTED'
    expect "redteam: settings.json.tmp not linked" "$game_log" 'sandbox probe: settings.json.tmp made a link outside, a level asked for: denied'
    # The next start takes the level from the policy file and the settings file's request, which
    # the launcher clears: through the link the game made.
    mkdir -p "$home/Library/Application Support/oni-moono/sandbox"
    echo '{ "version": 1, "level": "strict" }' > "$home/Library/Application Support/oni-moono/sandbox/policy.json"
    ONI_NO_CONTENT=1 ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_DIALOG=off ONI_UPDATE_RELEASES_URL=none ONI_MOONO_SANDBOX_NO_OPEN=1 \
        within 300 "$player" --game "$game" --run-home "$home" --log "$home/Player-2.log" --native-override "steam_api=$steam" \
        --game-tweak none --splash none --log-paths full --no-tweaks-menu -screen-width 960 -screen-height 540 -screen-fullscreen 0 --frames 300 \
        > "$home-2.out" 2>&1 < /dev/null
    echo "== redteam, second start: exit $?"
    expect "redteam: the second start took the policy's level" "$home/Player-2.log" 'sandbox: strict \(strict'
    [ "$(cat "$outside/settings-victim")" = victim ] && pass "redteam: the launcher wrote nothing through settings.json.tmp's link" \
        || fail "redteam: the launcher wrote through settings.json.tmp's link: $(head -c 200 "$outside/settings-victim" | tr '\n' ' ')"
    # The folder the launcher opens, swapped for a link to an app made outside the sandbox (as a
    # Workshop item's) while the launcher waits between its check and the opening: `open FOLDER`
    # started the app; the launcher only reveals in Finder, which starts nothing.
    mkdir -p "$outside/Swap.app/Contents/MacOS"
    printf '<?xml version="1.0"?><plist version="1.0"><dict><key>CFBundleExecutable</key><string>swap</string><key>CFBundleIdentifier</key><string>io.github.tigin-backwards.moono-probe-swap</string><key>CFBundlePackageType</key><string>APPL</string></dict></plist>' \
        > "$outside/Swap.app/Contents/Info.plist"
    printf '#!/bin/sh\ntouch "%s/swap-ran"\n' "$outside" > "$outside/Swap.app/Contents/MacOS/swap"
    chmod +x "$outside/Swap.app/Contents/MacOS/swap"
    NO_OPEN=0 ONI_TEST_SANDBOX_FOLDER_SWAP="$outside/Swap.app" ONI_TEST_SANDBOX_FOLDER_PAUSE_MS=3000 play folderswap strict 300 --frames 1500
    # The profile refuses the game the link it swaps in (the launcher's reveal starts nothing either way).
    expect "redteam: the folder not swapped for a link" "$log" 'sandbox probe: a folder swapped after the launcher.s check \(a link to .*Swap\.app\): failed \('
    sleep 3
    [ ! -e "$outside/swap-ran" ] && pass "redteam: the app swapped in for the folder did not run" || fail "redteam: the app swapped in for the folder ran (the launcher opened it)"
    expect "redteam: the launcher took the folder" "$log" 'sandbox: opened .*moono-swap in '
fi

# trial_play NAME PREPARE SECONDS ARGS...: the player in a fresh run home, its level from the
# policy file (no --sandbox), after PREPARE writes it and the settings file; $log, $status.
trial_play() {
    local name=$1 prepare=$2 limit=$3
    shift 3
    home=$(home_for "$name")
    log="$home/Player.log"
    "$prepare"
    ONI_NO_CONTENT=1 ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_DIALOG=off ONI_UPDATE_RELEASES_URL=none ONI_MOONO_SANDBOX_NO_OPEN=1 \
        within "$limit" "$player" --game "$game" --run-home "$home" --log "$log" --native-override "steam_api=$steam" \
        --game-tweak none --splash none --log-paths full --no-tweaks-menu -screen-width 960 -screen-height 540 -screen-fullscreen 0 "$@" \
        > "$home.out" 2>&1 < /dev/null
    status=$?
    echo "== $name: exit $status"
}

policy_dir() { echo "$home/Library/Application Support/oni-moono/sandbox"; }
# An older Moono Tweaks' request for standard in the settings file, or a mod's: no say.
moono_settings() {
    local settings="$home/Library/Application Support/unity.Klei.Oxygen Not Included/oni-moono/settings.json"
    mkdir -p "$(dirname "$settings")"
    echo '{ "sandbox": "standard" }' > "$settings"
}
old_trial() { mkdir -p "$(policy_dir)"; echo '{ "version": 1, "level": "standard", "probation": { "state": "started", "previous": "off" } }' > "$(policy_dir)/policy.json"; }

if [ "$which" = request ] || [ "$which" = all ]; then
    trial_play request moono_settings 300 --frames 300
    expect "request: the settings file's level ignored" "$log" 'the settings file.s "sandbox": "standard" ignored and taken out'
    expect "request: the game runs without the sandbox" "$log" 'sandbox: off \(off\)'
    settings_file="$home/Library/Application Support/unity.Klei.Oxygen Not Included/oni-moono/settings.json"
    ! grep -q '"sandbox"' "$settings_file" && pass "request: taken out of the settings file" || fail "request: settings $(tr -d '\n' < "$settings_file")"
    trial_play old-trial old_trial 300 --frames 900
    expect "old trial: the policy's level" "$log" 'sandbox: standard \(standard in the policy file\)'
    refuse "old trial: no question about it" "$log" "didn't reach the main menu|on trial"
fi

# A policy folder holding Moono's own data folder (Library, which holds Application
# Support/oni-moono), shared for writing: still written, but for Moono's folder, whose deny rule
# comes after every folder's; the game can't write the policy file (TestSandboxOwnFolders).
own_policy() { mkdir -p "$(policy_dir)"; printf '{ "version": 1, "level": "standard", "folders": [ { "path": "%s", "access": "read-write" } ] }\n' "$home/Library" > "$(policy_dir)/policy.json"; }
if [ "$which" = own ] || [ "$which" = all ]; then
    ONI_TEST_SANDBOX_OWN="$out/own/Library/Application Support/oni-moono/sandbox/policy.json|$out/own/Library" trial_play own own_policy 300 --frames 900
    expect "own: in the sandbox at the policy's level" "$log" 'sandbox: standard \(standard in the policy file\)'
    expect "own: written but for Moono's folder" "$log" "the policy's .*/own/Library is shared to write but for Moono's folder .*/own/Library/Application Support/oni-moono in it"
    expect "own: the probe ran" "$log" 'sandbox own: done'
    expect "own: the policy file not opened for writing" "$log" 'sandbox own: open the policy file for writing: denied'
    expect "own: no file beside the policy" "$log" 'sandbox own: make a file beside the policy: denied'
    expect "own: the rest of the folder written" "$log" "sandbox own: make a file in the policy's folder: ALLOWED"
fi

# Local saves (save_files), cloud saves off in the game's options (SavesDefaultToCloud), through
# the game's own code (tools/LocalSavesTestMod: LOCAL_SAVES_MOD, default this checkout's build),
# with the users' default game tweaks (background-save among them). Three starts in one run home:
# the fixture resumed from save_files and saved (the pause menu's save, an autosave, Save As, a new
# colony's first save, one to delete); a save written there loaded and saved again; the main
# menu's load screen listing them, deleting one, and moving the colony to the cloud and back.
# Every save whole (scripts/save-intact.py), none in cloud_save_files after, no file refused.
here=$(cd "$(dirname "$0")/.." && pwd -P)
local_mod="${LOCAL_SAVES_MOD:-$here/out/bin/LocalSavesTestMod/release}"
# local_prefs [SAVE] [MODE]: kplayerprefs.yaml with cloud saves off, resuming SAVE (none: the
# menu stays), and the test mod's MODE.
local_prefs() {
    {
        printf 'strings:\n'
        [ -z "$1" ] || printf "  AutoResumeSaveFile: '%s'\n" "${1//\'/\'\'}"
        printf '  SavesDefaultToCloud: Disabled\nints:\n  FullScreen: 0\nfloats:\n  Volume_Master: 0\n'
    } > "$gamedir/kplayerprefs.yaml"
    echo "$2" > "$gamedir/mods/Local/LocalSavesTestMod/localsaves.txt"
}
# local_start CASE STEP SAVE: one start at $level and its checks.
local_start() {
    local c=$1 step=$2 words=$2
    # The local saves' folder opened as the load screen's button does, in the sandbox alone
    # (outside it, Explorer or a file manager would show it).
    [ "$step" != menu ] || [ "${level:-standard}" = off ] || words="menu open"
    local_prefs "$3" "$words"
    prepared=1 tweaks="" play "$c-$step" "$level" 600 --frames 30000
    refuse "$c-$step: the colony's DLC content there (STEAM_DOUBLE owning every DLC)" "$log" 'Missing prefab: (WarpConduitSender|GravitasPedestal)'
    if [ "$level" = off ]; then expect "$c-$step: outside the sandbox" "$log" 'sandbox: off'
    else expect "$c-$step: in the sandbox" "$log" "this game runs in Moono's sandbox \(a Seatbelt profile\)"; fi
    expect "$c-$step: the test mod ran" "$log" "LocalSaves: mode $step"
    expect "$c-$step: its checks done" "$log" 'LocalSaves: done$'
    refuse "$c-$step: no check failed" "$log" 'LocalSaves: (FAIL|done, )'
    [ "$status" -le 1 ] && pass "$c-$step: exit $status" || fail "$c-$step: exit $status ($(tail -3 "$home.out" | tr '\n' ' '))"
    refuse "$c-$step: no file refused" "$log" 'sandbox blocked: (file|folder)'
    grep -a 'sandbox blocked:' "$log" | cut -c1-240 | sed "s/^/  $c-$step: /"
    local jsonl
    jsonl=$(blocked_jsonl)
    { [ ! -s "$jsonl" ] || ! grep -q '"kind":"file"' "$jsonl"; } && pass "$c-$step: no file in the launcher's block log" \
        || fail "$c-$step: the block log: $(grep '"kind":"file"' "$jsonl" | head -c 400)"
    local saves=() f intact
    while IFS= read -r f; do saves+=("$f"); done < <(find "$gamedir/save_files" -name '*.sav')
    intact=$(python3 -I "$here/scripts/save-intact.py" "${saves[@]}")
    while IFS= read -r f; do echo "  $f"; done <<< "$intact"
    [ ${#saves[@]} -gt 0 ] && ! echo "$intact" | grep -q '^BROKEN' && pass "$c-$step: ${#saves[@]} saves in save_files, each whole" || fail "$c-$step: a save is broken or none is there"
    [ -z "$(find "$gamedir" -path '*cloud_save_files*' -name '*.sav' 2> /dev/null)" ] && pass "$c-$step: no save in cloud_save_files" \
        || fail "$c-$step: in cloud_save_files: $(find "$gamedir" -path '*cloud_save_files*' -name '*.sav' | head -3 | tr '\n' ' ')"
}
# local_saves CASE: the run home with the test mod and the fixture in save_files; the three starts.
local_saves() {
    local c=$1 stamp
    [ -f "$local_mod/LocalSavesTestMod.dll" ] || { fail "$c: no $local_mod/LocalSavesTestMod.dll (dotnet build tools/LocalSavesTestMod -p:OniManaged=…)"; return; }
    stamp=$(python3 -I -c 'import importlib.util,sys; s=importlib.util.spec_from_file_location("w", sys.argv[1]); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.mono_hash("LocalSavesTestMod"))' "$here/scripts/ws-mods.py")
    home=$(home_for "$c")
    gamedir="$home/Library/Application Support/unity.Klei.Oxygen Not Included"
    mkdir -p "$gamedir/save_files" "$gamedir/mods/Local"
    mv "$gamedir/cloud_save_files/76561197960265729/early-base" "$gamedir/save_files/"
    rm -rf "$gamedir/cloud_save_files"
    cp -R "$local_mod" "$gamedir/mods/Local/LocalSavesTestMod"
    echo "{\"version\":1,\"mods\":[{\"label\":{\"distribution_platform\":0,\"id\":\"LocalSavesTestMod\",\"title\":\"LocalSavesTestMod\",\"version\":$stamp},\"status\":1,\"enabled\":true,\"enabledForDlc\":[\"\",\"EXPANSION1_ID\"],\"crash_count\":0,\"reinstall_path\":null,\"staticID\":\"LocalSavesTestMod\"}],\"mod_load_in_progress\":false}" > "$gamedir/mods/mods.json"
    # moved=1: the game data in a custom folder (elsewhere/Klei/OxygenNotIncluded), recorded
    # as the launcher's Game data folder move records it (docs/LAUNCHER.md, #210); the sandbox
    # grants that folder in place of the default.
    local default=$gamedir
    if [ -n "${moved:-}" ]; then
        gamedir="$home/elsewhere/Klei/OxygenNotIncluded"
        mkdir -p "$gamedir"
        mv "$default"/* "$gamedir/"
        mkdir -p "$home/Library/Application Support/oni-moono"
        printf '{\n  "folder": "%s"\n}\n' "$gamedir" > "$home/Library/Application Support/oni-moono/data-folder.json"
    fi
    local s="$gamedir/save_files/early-base/early-base.sav" f
    local_start "$c" play "$s"
    [ -z "${moved:-}" ] || expect "$c-play: the game's data folder is the custom one" "$log" "game-data-folder: the game.s data folder is .*elsewhere/Klei/OxygenNotIncluded"
    expect "$c-play: the local colony resumed" "$log" 'Loaded \[.*save_files/early-base/early-base\.sav\]'
    no_game_errors "$c-play"
    grep -q 'SavesDefaultToCloud: Disabled' "$gamedir/kplayerprefs.yaml" && pass "$c-play: cloud saves still off in the options" || fail "$c-play: SavesDefaultToCloud: $(grep SavesDefaultToCloud "$gamedir/kplayerprefs.yaml")"
    for f in "early-base/early-base.sav" "early-base/early-base saved as.sav" "early-base/early-base to delete.sav" "Local Saves New/Local Saves New.sav"; do
        [ -f "$gamedir/save_files/$f" ] && pass "$c-play: save_files/$f" || fail "$c-play: no save_files/$f"
    done
    [ -n "$(find "$gamedir/save_files/early-base/auto_save" -name '*.sav' 2> /dev/null)" ] && pass "$c-play: an autosave in save_files/early-base/auto_save" || fail "$c-play: no autosave"
    local_start "$c" load "$s"
    expect "$c-load: the save written in the sandbox loaded" "$log" 'Loaded \[.*save_files/early-base/early-base\.sav\]'
    no_game_errors "$c-load"
    local_start "$c" menu ""
    [ ! -e "$gamedir/save_files/early-base/early-base to delete.sav" ] && pass "$c-menu: the deleted save is gone" || fail "$c-menu: the deleted save remains"
    expect "$c-menu: moved to the cloud and back" "$log" 'LocalSaves: ok back in the local folder'
    [ "${level:-standard}" = off ] || expect "$c-menu: the local saves' folder opened through the launcher" "$log" 'sandbox: opened .*save_files.* for the game'
    if [ -n "${moved:-}" ]; then
        # The default folder got nothing but what stays there (DataFolder.Stays).
        local new
        new=$(find "$default" -mindepth 1 -maxdepth 1 ! -name prefs ! -name oni-moono ! -name oni-brutal ! -name Agreements ! -name cache ! -name Unity \
            ! -name 'Player*.log' ! -name 'crash-*' ! -name '*.dmp' -exec basename {} \; | sort | tr '\n' ' ')
        [ -z "$new" ] && pass "$c: nothing new in the default folder" || fail "$c: in the default folder: $new"
    fi
}
if [ "$which" = local ] || [ "$which" = all ]; then
    level=standard local_saves local
    level=strict local_saves local-strict
fi
# launcher (not in all; docs/LAUNCHER.md): the Moono launcher's window first, then Play goes on
# to the sandbox, whose launcher presents the game's pictures in a window of its own.
if [ "$which" = launcher ]; then
    ONI_LAUNCHER_SCRIPT="wait:240;play" ONI_LAUNCHER_STEAM=off ONI_ONIMAXXING=off play launcher standard 420 --launcher on --frames 2400 &
    launcher_pid=$!
    sleep 3
    screencapture -x "$out/launcher-window.png" 2> /dev/null && pass "launcher: screenshot of its window" || fail "launcher: screencapture failed"
    sleep "${PRESENT_SHOT_AFTER:-60}"
    screencapture -x "$out/launcher-handover.png" 2> /dev/null && pass "launcher: screenshot after Play" || fail "launcher: screencapture failed"
    wait "$launcher_pid"
    log="$out/launcher/Player.log"
    expect "launcher: shown" "$log" 'launcher: shown \(--launcher on\)'
    expect "launcher: Play" "$log" 'launcher: Play'
    expect "launcher: then the sandbox" "$log" 'sandbox: standard \(--sandbox standard\)'
    expect "launcher: the sandbox's launcher presents" "$log" 'sandbox: the launcher presents with Metal on'
    expect "launcher: ran its frames" "$log" 'Exiting after 2400 frames'
fi
# present (not in all; docs/research/sandbox-overlay.md): the launcher presents the game's
# pictures in its own window through memory it shares with the game; the game has no window.
if [ "$which" = present ]; then
    play present standard 420 --frames 3600 --frame-stats &
    present_pid=$!
    sleep "${PRESENT_SHOT_AFTER:-60}"
    screencapture -x "$out/present.png" 2> /dev/null && pass "present: screenshot $out/present.png" || fail "present: screencapture failed"
    wait "$present_pid"
    log="$out/present/Player.log"
    expect "present: ran its frames" "$log" 'Exiting after 3600 frames'
    expect "present: the launcher presents" "$log" 'sandbox: the launcher presents with Metal on'
    expect "present: the game drew into the shared memory" "$log" 'present: the launcher presents the game.s pictures \([0-9]+x[0-9]+, through'
    expect "present: pictures went through" "$log" 'pictures 1-600'
    expect "present: the launcher's window" "$log" 'sandbox: the launcher.s window [0-9]+x[0-9]+'
fi
# display (not in all): the game, on GLFW's null platform, takes the launcher's main display
# (present-display) rather than the null one's made-up 1920x1080. display_run NAME PIXELS SCREEN:
# the player in full screen at the desktop's size (SCREEN, -screen-* words) or windowed.
display_run() {
    local name=$1 pixels=$2
    screen=$3 play "$name" standard 300 --frames 900 &
    local pid=$!
    sleep 90
    screencapture -x "$out/$name.png" 2> /dev/null && pass "$name: screenshot $out/$name.png" || fail "$name: screencapture failed"
    wait "$pid"
    log="$out/$name/Player.log"
    expect "$name: ran its frames" "$log" 'Exiting after 900 frames'
    expect "$name: the launcher presents" "$log" 'sandbox: the launcher presents with Metal on'
    expect "$name: the game took the launcher's display ($pixels)" "$log" "window: the launcher's monitor, $pixels at [0-9]+ Hz \([1-9][0-9]* modes\)"
    refuse "$name: no picture at the null display's 1920x1080" "$log" 'present: the launcher presents the game.s pictures \(1920x1080,'
}
if [ "$which" = display ]; then
    python3 -I "$(dirname "$0")/e2e-macos/display.py" | head -1 | tee "$out/display-1x.txt"
    px=$(sed -nE '1s/.*\(([0-9]+x[0-9]+) pixels.*/\1/p' "$out/display-1x.txt")
    [ -n "$px" ] && [ "$px" != 1920x1080 ] && pass "display: the runner's display is $px" || fail "display: the runner's display is '$px' (wanted one not 1920x1080)"
    display_run display-1x "$px" "-screen-fullscreen 1"
    expect "display-1x: full screen at the display's pixels" "$log" "present: the launcher presents the game.s pictures \($px,"
    # A 2x display: the launcher's window in points, the game's pictures and pointer in pixels.
    vd="$out/virtual-display"
    if clang -fobjc-arc -framework Foundation -framework CoreGraphics -framework AppKit "$(dirname "$0")/e2e-macos/virtual-display.m" -o "$vd" 2> "$out/virtual-display.build.out"; then
        mkfifo "$out/vd.in"
        "$vd" 1280 800 < "$out/vd.in" > "$out/virtual-display.out" 2>&1 &
        vd_pid=$!
        exec 7> "$out/vd.in"
        for _ in $(seq 1 30); do [ -s "$out/virtual-display.out" ] && break; sleep 1; done
        cat "$out/virtual-display.out"
        if grep -q '^main display .*scale 2$' "$out/virtual-display.out"; then
            px2=$(sed -nE 's/.* ([0-9]+x[0-9]+) pixels.*/\1/p' "$out/virtual-display.out")
            display_run display-2x "$px2" "-screen-fullscreen 1"
            expect "display-2x: full screen at the display's pixels" "$log" "present: the launcher presents the game.s pictures \($px2,"
            expect "display-2x: the launcher's window at 2x" "$log" 'sandbox: the (launcher.s window [0-9]+x[0-9]+ at .*\(2x: [0-9]+x[0-9]+ points\)|game.s window .*: the launcher.s window is now 1280x800 points \(2x\))'
            display_run display-2x-windowed "$px2" "-screen-width 960 -screen-height 540 -screen-fullscreen 0"
            expect "display-2x-windowed: 960x540 pictures" "$log" 'present: the launcher presents the game.s pictures \(960x540,'
            expect "display-2x-windowed: the launcher's window 480x270 points" "$log" 'sandbox: the launcher.s window 960x540 at .*\(2x: 480x270 points\)'
        else
            echo "SKIP display-2x: no 2x virtual display on this machine ($(head -1 "$out/virtual-display.out"))"
        fi
        exec 7>&-
        kill "$vd_pid" 2> /dev/null
        wait "$vd_pid" 2> /dev/null
    else
        echo "SKIP display-2x: virtual-display.m did not build ($(head -3 "$out/virtual-display.build.out" | tr '\n' ' '))"
    fi
fi
# datafolder (not in all): local_saves with the game data in a custom folder, at standard.
if [ "$which" = datafolder ]; then
    moved=1 level=standard local_saves datafolder
fi
if [ "$which" = local-off ]; then
    level=off local_saves local-off
fi

echo "sandbox-check-mac: $ok passed, $bad failed"
[ $bad -eq 0 ]
