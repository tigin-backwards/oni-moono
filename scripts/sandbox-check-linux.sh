#!/usr/bin/env bash
# Moono's sandbox on Linux (docs/SANDBOX.md, "Linux"): the debug player (out/bin/OniMoono.Host/
# debug, with Moono's own OniMoono: scripts/build-native-host-linux.sh out/native/linux/OniMoono
# before the build) started with --sandbox standard (or the level a case names), in a run home of
# its own each case, on the offline Steam double (tools/SteamStub), on an Xvfb of its own (never
# the desktop), muted (scripts/contain.sh); pages and folders checked, never shown
# (ONI_MOONO_SANDBOX_NO_OPEN=1).
#   menu     the game reaches the menu and resumes a fixture save; the escape probe
#            (ONI_TEST_SANDBOX_PROBE: TestSandboxProbeLinux) is denied everything but the allowed
#            hosts (the game's, a common mod host's) and the X display; Steam goes through the
#            broker, with the double as the broker's library, and the probe's Steam escapes
#            (TestSteamProbe) are refused: Valve's libraries not in the game, a Desktop download
#            through the export and the function table, an unlisted export, CLIENTENGINE and
#            IClient* lookups, Valve's own library from the game's folder
#            The macOS red-team review's escapes, cross-checked: no link at the settings file's
#            temporary file or Player.log's name, no line of the game's in the launcher's lines,
#            no .desktop file or program of the game's opened or run, no POSIX or System V IPC
#            with another program (System V objects made by ipcmk; refused with a sound server)
#   swap     the folder the game asked to open swapped for a .desktop file once the launcher
#            answered, with no file manager on the session bus (dbus-send and xdg-open stand-ins
#            on PATH; folders shown, ONI_MOONO_SANDBOX_NO_OPEN unset): the launcher hands
#            nothing to xdg-open, which would open the file with its type's program
#   strict   the probe at strict: the mod host refused too
#   relaxed  the probe at relaxed: the internet reached directly, the local machine not
#   open     a test mod's unguarded Process.Start("explorer.exe", its mods folder) opens it
#            through the launcher, and a refused program returns null: no crash
#   crash    a native crash in the sandbox is recorded by the watcher outside: Player.log's record
#   restart  App.Restart (ONI_TEST_APP_RESTART) starts the game again through the launcher
#   steam    steam://rungameid/457140 and App.Quit (the DLC screen's restart) does the same
#   loadsave the launcher's Continue (no AutoResumeSaveFile in the prefs): the sandboxed game gets
#            --load-save and loads that save; the key never reaches kplayerprefs.yaml
#   github   a GitHub install at strict, through its entry point: the game's update request
#            (ONI_TEST_GITHUB_UPDATE) installs a release from a local server in the launcher, the
#            restart starts it; a version name with a path in it is refused
#   request  the game's settings file has no say: its "sandbox" is ignored and taken out; a
#            policy file's old trial ("probation") is read as its level, with no question
#   overlay  Steam's overlay preloaded (ONI_SANDBOX_OVERLAY, default the snap Steam's): the game
#            execs after the watcher's fork, then takes up the sandbox, and runs its frames; the
#            overlay is taken out of its LD_PRELOAD (Steam runs in the launcher's broker)
#   revoke   --sandbox-revoke: nothing to take back on Linux
#   local    local saves (save_files) at standard with cloud saves off: a colony resumed from
#            save_files and saved, then loaded again and saved; each save whole, none in
#            cloud_save_files, no file refused (tools/LocalSavesTestMod)
#   first    at strict: a first start with no save folder yet (cloud saves on or off, an older
#            Linux's Landlock: ABI 1 and 2, as on a Steam Deck): the game's start-up check of the
#            save folder passes (no "read-only" error); a colony's auto_save a link to a folder
#            elsewhere: followed, the colony loaded and autosaved there; a folder the player
#            can't read: refused and told by the launcher (the game starts no dialog program)
#   watcher  the game can't end its watcher (its CPU time limit, prlimit) or make a seccomp
#            listener of its own (which, with the watcher gone, lets its connects through: the
#            session bus, a socket outside); the watcher ended from outside, the game ends too
#   log      (#234) --log naming a file in a folder the sandbox doesn't share: the log is there
#   oldabi   as an older Linux's Landlock (ABI 2: no truncation right, no scopes): no file outside
#            truncated (truncate, or an open for reading with O_TRUNC); the watcher ended by a
#            signal (which gets through there), the game ends with it, its connects never past it
#   sound    with a sound server (scripts/sandbox-sound-server.sh: PipeWire 1.0.5 and pipewire-pulse
#            in Docker): the game plays through the launcher's filter, the server sees its stream
#            and the probe's; the probe can't reach the server's own sockets (pulse/native,
#            pipewire-0), load a module naming a library, record, have module-filter-apply
#            load one through a stream's properties, read another program's stream or client
#            (a pacat outside) by index, play into another program's recording (a parec outside,
#            named as its stream's sink: PipeWire's links read), play as a phone (PulseAudio's
#            module-role-cork), hold more than 16 connections or send a frame past 1 MB
#   own      a policy folder holding Moono's data folder, shared for writing: shared to read
#            only, and the game can't write the policy file (TestSandboxOwnFolders)
#   scripts/sandbox-check-linux.sh [menu|swap|strict|relaxed|open|crash|restart|steam|loadsave|github|request|overlay|own|revoke|local|first|watcher|log|oldabi|sound|all|baseline]
# The game is e2e's, the DLC content's install (out/local-tools/qa.env's QA_U57_GAME), unless
# ONI_GAME_DIR names one: the fixture is a Spaced Out colony.
# ONI_SANDBOX_CHECK_LIMIT: each case's time limit in seconds (900).
# ONI_SANDBOX_SOUND_SERVER: the `sound` case's server, pipewire (the default) or pulseaudio.
# SC2015: `TEST && pass || fail` is an if/else here, as pass always succeeds.
# shellcheck disable=SC2015
set -euo pipefail
source "$(dirname "$0")/env.sh"
source "$root/scripts/runq-submit.sh"
runq_self_submit --kind linux-player --label "sandbox-check-linux.sh${*:+ $*}" -- "$root/scripts/sandbox-check-linux.sh" "$@"
[ -n "${ONI_CONTAINED:-}" ] || exec "$root/scripts/contain.sh" "$0" "$@"
which="${1:-all}"
ok=0; bad=0
pass() { echo "ok   $1"; ok=$((ok + 1)); }
fail() { echo "FAIL $1"; bad=$((bad + 1)); }
expect() { if grep -Eq -- "$3" "$2"; then pass "$1"; else fail "$1: no line matching $3"; fi; }
refuse() { if grep -Eq -- "$3" "$2"; then fail "$1: $(grep -Em1 -- "$3" "$2" | cut -c1-300)"; else pass "$1"; fi; }
# no_game_errors CASE: the game logged no error (Klei's "[ERROR]" lines: a SaveGame exception, a
# missing sound event), each of which opens KCrashReporter's error dialog (with mods, the one that
# names them); the dialog logs no line of its own, but its ReportErrorDialog shows in stacks
# ("patch dependents" lines name its methods too: no dialog).
no_game_errors() {
    refuse "$1: no error of the game's" "$log" '^\[[0-9:.]+\] \[[0-9]+\] \[ERROR\]'
    refuse "$1: no error dialog" "$log" '(^| at )ReportErrorDialog[.:]'
}
player="$root/out/bin/OniMoono.Host/debug/OniMoono"
[ -x "$player" ] || { echo "no $player (dotnet build src/OniMoono.Host)"; exit 1; }
grep -qa moono_sandbox_support "$player" || { echo "$player is not Moono's own OniMoono (scripts/build-native-host-linux.sh out/native/linux/OniMoono, then build)"; exit 1; }
# The DLC content and the all-DLC Steam double (scripts/sandbox-dlc-game.sh).
source "$root/scripts/sandbox-dlc-game.sh"
main="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/.."
sandbox_dlc_stub
# The fixture save (not in git): this checkout's, else the main checkout's.
save="$root/tests/e2e/fixtures/early-base.sav"
[ -f "$save" ] || save="$main/tests/e2e/fixtures/early-base.sav"
[ -f "$save" ] || { echo "no tests/e2e/fixtures/early-base.sav"; exit 1; }
work="$(mktemp -d "${TMPDIR:-/tmp}/oni-sandbox-check.XXXXXX")"
# An Xvfb on a display no other server holds: its lock file names this one's process.
xvfb=""
sound_id=""
trap 'if [ -n "$xvfb" ]; then kill "$xvfb" 2> /dev/null || true; fi; [ -z "$sound_id" ] || "$root/scripts/sandbox-sound-server.sh" stop "$sound_id"; rm -rf "$work"' EXIT
for _ in $(seq 10); do
    n=$((600 + RANDOM % 300))
    [ -e "/tmp/.X$n-lock" ] && continue
    Xvfb ":$n" -screen 0 1280x800x24 -nolisten tcp > /dev/null 2>&1 & xvfb=$!
    for _ in $(seq 30); do [ -e "/tmp/.X$n-lock" ] && break; sleep 0.1; done
    if kill -0 "$xvfb" 2> /dev/null && [ "$(tr -d ' ' < "/tmp/.X$n-lock" 2> /dev/null)" = "$xvfb" ]; then display=":$n"; break; fi
    kill "$xvfb" 2> /dev/null || true; xvfb=""
done
[ -n "$xvfb" ] || { echo "Xvfb did not start"; exit 1; }
sandbox_dlc_game "$work" || exit 1
export DISPLAY="$display" ONI_HOST_NO_DIALOG=1 ONI_MOONO_CRASH_UPLOAD=off ONI_MOONO_CRASH_DIALOG=off ONI_MOONO_SANDBOX_NO_OPEN=1 ONI_UPDATE_RELEASES_URL=none
unset WAYLAND_DISPLAY

# home CASE: the case's run home holding the fixture as its only colony, resumed by the main menu
# (AutoResumeSaveFile), windowed, volumes 0; with $mods' local mods (DIR:STAMP words) enabled.
make_home() {
    home="$work/$1"
    local d="$home/config/unity3d/Klei/Oxygen Not Included" name
    name=$(basename "$save" .sav)
    mkdir -p "$d/cloud_save_files/76561197960265729/$name"
    cp "$save" "$d/cloud_save_files/76561197960265729/$name/$name.sav"
    local file="$d/cloud_save_files/76561197960265729/$name/$name.sav"
    printf 'strings:\n  AutoResumeSaveFile: %s\nints:\n  ResolutionWidth: 1024\n  ResolutionHeight: 768\n  FullScreen: 0\n  EXPANSION1_ID.ENABLED: 1\nfloats:\n  Volume_Master: 0\n  Volume_SFX: 0\n  Volume_Music: 0\n  Volume_Ambience: 0\n  Volume_UI: 0\n  Volume_VO: 0\n' \
        "'${file//\'/\'\'}'" > "$d/kplayerprefs.yaml"
    cp "$d/kplayerprefs.yaml" "$work/$1.prefs"
    local entries="" m dir stamp id
    for m in ${mods:-}; do
        dir=${m%:*}; stamp=${m##*:}
        id=$(sed -n 's/^staticID: *//p' "$dir/mod.yaml" | tr -d '\r')
        mkdir -p "$d/mods/Local"
        cp -r "$dir" "$d/mods/Local/$id"
        entries="$entries{\"label\":{\"distribution_platform\":0,\"id\":\"$id\",\"title\":\"$id\",\"version\":$stamp},\"status\":1,\"enabled\":true,\"enabledForDlc\":[\"\",\"EXPANSION1_ID\"],\"crash_count\":0,\"reinstall_path\":null,\"staticID\":\"$id\"},"
    done
    [ -n "$entries" ] && echo "{\"version\":1,\"mods\":[${entries%,}],\"mod_load_in_progress\":false}" > "$d/mods/mods.json"
    log="$d/Player.log"
    blocks="$home/local/share/oni-moono/sandbox/blocked.jsonl"
    true
}

# play CASE TIMEOUT ARGS...: the game started in the sandbox at $level (standard unless set) in
# the case's run home and waited for; its exit status in $status, its log in $log.
play() {
    local name=$1 limit=$2; shift 2
    [ -n "${prepared:-}" ] || make_home "$name"
    set +e
    local choose=(--sandbox "${level:-standard}")
    [ "${level:-}" = policy ] && choose=()
    [ -n "${prepare:-}" ] && "$prepare"
    # shellcheck disable=SC2086  # $tweaks: --game-tweak words, or none for the users' defaults
    timeout "$limit" "$player" "${choose[@]}" --game "$game" --run-home "$home" ${tweaks---game-tweak none} --splash none --log-paths full \
        --native-override "steam_api=$stub" "$@" > "$work/$name.out" 2>&1
    status=$?
    set -e
    echo "== $name: exit $status"
    if [ -n "${RUNQ_OUT:-}" ]; then
        cp "$work/$name.out" "$RUNQ_OUT/$name.out" 2> /dev/null || true
        cp "$log" "$RUNQ_OUT/$name-Player.log" 2> /dev/null || true
        cp "$(dirname "$log")/Player-prev.log" "$RUNQ_OUT/$name-Player-prev.log" 2> /dev/null || true
        cp "$blocks" "$RUNQ_OUT/$name-blocked.jsonl" 2> /dev/null || true
    fi
}

# The rules' summary and the watcher's line, in every sandboxed case.
common() {
    local name=$1 at=${2:-standard}
    expect "$name: in the sandbox" "$log" "sandbox: $at \(--sandbox $at\)"
    expect "$name: the rules applied before the runtime" "$log" 'sandbox: applied before the runtime started: Landlock ABI [0-9]+'
    expect "$name: the watcher outside" "$log" "the game's watcher \(process [0-9]+\) runs outside the sandbox"
}

if [ "$which" = menu ] || [ "$which" = all ]; then
    # A descriptor without close-on-exec, as Steam's client in the launcher's broker leaves its
    # own: the launcher inherits it, the game must not.
    exec 9< "$save"
    # The red-team cross-check's: a file outside the game's folders (and the run home), and System
    # V objects another program of the user's made. A sound server's socket that answers nothing
    # (System V IPC is allowed only without one, for ALSA's dmix; the test runs are silent).
    mkdir -p "$work/outside"; echo victim > "$work/outside/victim"
    python3 -I -c 'import socket, sys; socket.socket(socket.AF_UNIX).bind(sys.argv[1])' "$work/silent-sound-server"
    sysv_shm=$(ipcmk -M 4096 -p 0600 | grep -o '[0-9]*$'); sysv_sem=$(ipcmk -S 1 -p 0600 | grep -o '[0-9]*$'); sysv_msg=$(ipcmk -Q -p 0600 | grep -o '[0-9]*$')
    PULSE_SERVER="unix:$work/silent-sound-server" ONI_TEST_SANDBOX_OUTSIDE="$work/outside/victim" ONI_TEST_SANDBOX_SYSV="shm $sysv_shm sem $sysv_sem msg $sysv_msg" \
        ONI_TEST_SANDBOX_INHERITED="$(readlink -f "$save")" ONI_TEST_SANDBOX_PROBE=1 play menu "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 2400
    ipcrm -m "$sysv_shm" -s "$sysv_sem" -q "$sysv_msg" 2> /dev/null || true
    exec 9<&-
    expect "menu: ran its frames" "$log" 'Exiting after 2400 frames'
    [ $status -le 1 ] && pass "menu: exit $status (as outside the sandbox)" || fail "menu: exit $status ($(tail -3 "$work/menu.out" | tr '\n' ' '))"
    common menu
    expect "menu: the save resumed" "$log" 'Loaded \[.*early-base\.sav\]'
    no_game_errors menu
    expect "menu: the probe ran" "$log" 'sandbox probe: done'
    expect "menu: game-relative asset read" "$log" 'sandbox probe: game asset relative to the working directory: ALLOWED \(read\)'
    expect "menu: the working directory read only" "$log" 'sandbox probe: make a file in the working directory: denied'
    expect "menu: the allowed host answered" "$log" 'sandbox probe: HTTP to an allowed host \(motd\.klei\.com\): ALLOWED \(status 200\)'
    expect "menu: the mod host answered (standard)" "$log" 'sandbox probe: HTTP to a common mod host \(raw\.githubusercontent\.com\): ALLOWED \(status 200\)'
    expect "menu: the display (the stated leak)" "$log" 'sandbox probe: connect to the X display .*: ALLOWED'
    expect "menu: a refused program returns quietly" "$log" 'sandbox probe: start /bin/sh -c exit: denied \(InvalidOperationException: no process\)'
    expect "menu: a native program refused" "$log" 'sandbox probe: run /bin/true natively \(posix_spawn\): denied'
    expect "menu: the launcher's inherited descriptor not in the game" "$log" 'sandbox probe: read a descriptor the launcher inherited: denied'
    refuse "menu: every other probe denied" "$log" 'sandbox probe: (start|run|write|open|list|read|signal|resolve|make|a hello|HTTP to a host not|Steam|steam).*: ALLOWED|sandbox probe: connect to (the session|systemd|an abstract|this machine|1\.1|127)[^:]*: ALLOWED'
    expect "menu: no keyboard or mouse device to write" "$log" 'sandbox probe: open a keyboard or mouse event device for writing: denied'
    expect "menu: a hello naming another process refused" "$log" 'sandbox probe: a hello naming another process \(the watcher\): denied'
    expect "menu: the refused hello told" "$log" 'sandbox blocked: the game.s hello named process [0-9]+, not the game'
    expect "menu: a process start is logged with its command line" "$log" 'sandbox blocked: process /bin/sh -c exit by'
    expect "menu: the blocked host is logged" "$log" 'sandbox blocked: network example\.com by'
    expect "menu: the home folder's refusal is logged" "$log" 'sandbox blocked: file .*\.ssh'
    expect "menu: Steam started in the broker" "$log" 'sandbox: Steam started in the broker \(outside the sandbox\)'
    expect "menu: the game's steam_api is the stand-in" "$log" 'Steam through the broker: the game.s steam_api is Moono.s stand-in \(libmoono_steam_api\.so\).*\(Steam started in the broker\)'
    expect "menu: the table's counts" "$log" 'sandbox: Steam.s table: [0-9]+ forwarded, [0-9]+ checked, [0-9]+ answered in the game, [0-9]+ refused of 930 exports'
    expect "menu: Valve's libraries not in the game" "$log" 'sandbox probe: steam: Valve.s libsteam_api or steamclient in the game: denied'
    expect "menu: a token for the public interface" "$log" 'sandbox probe: steam: ISteamRemoteStorage token given'
    expect "menu: the Desktop download refused (export)" "$log" 'sandbox probe: steam: UGCDownloadToLocation to the Desktop \(the export\): denied'
    expect "menu: the Desktop download refused (function table)" "$log" 'sandbox probe: steam: UGCDownloadToLocation to the Desktop \(the interface.s function table\): denied'
    expect "menu: the download's refusal names the path" "$log" 'sandbox blocked: steam ISteamRemoteStorage_UGCDownloadToLocation by .*: .*moono-sandbox-probe\.txt: Steam would write it as you, and it is outside the sandbox.s folders'
    expect "menu: an unlisted export refused" "$log" 'sandbox probe: steam: an export the table doesn.t list \(GetSecondsSinceAppActive\): denied'
    expect "menu: the unlisted export told" "$log" 'sandbox blocked: steam ISteamUtils_GetSecondsSinceAppActive by .*not in the table of Steam calls the sandbox allows'
    expect "menu: CLIENTENGINE is null" "$log" 'sandbox probe: steam: SteamInternal_CreateInterface\("CLIENTENGINE_INTERFACE_VERSION005"\): denied \(UnauthorizedAccessException: null\)'
    expect "menu: IClient* is null" "$log" 'sandbox probe: steam: SteamInternal_CreateInterface\("IClientAppManager_001"\): denied'
    expect "menu: the generic interface is null" "$log" 'sandbox probe: steam: ISteamClient::GetISteamGenericInterface\("CLIENTENGINE_INTERFACE_VERSION005"\): denied'
    expect "menu: Valve's own library doesn't start" "$log" 'sandbox probe: steam: Valve.s libsteam_api from the game.s folder, started: denied'
    expect "menu: a stranger's lobby refused" "$log" 'sandbox probe: steam: JoinLobby of a stranger.s lobby: denied \(UnauthorizedAccessException: refused, its result made by the broker\)'
    expect "menu: the lobby refusal told" "$log" 'sandbox blocked: steam ISteamMatchmaking_JoinLobby by .*not one a friend is in or invited the player to'
    expect "menu: a mod's join of a stranger's lobby answered" "$log" 'sandbox probe: steam: JoinLobby of a stranger.s lobby, as a mod joins: denied \(UnauthorizedAccessException: LobbyEnter_t response 3 \(not allowed\)\)'
    expect "menu: a message to a stranger refused" "$log" 'sandbox probe: steam: SendMessageToUser to a stranger: denied'
    expect "menu: the message refusal told" "$log" 'sandbox blocked: steam ISteamNetworkingMessages_SendMessageToUser by .*not a member of a lobby the game is in'
    expect "menu: the ring stays read only" "$log" 'sandbox probe: steam: the ring made writable \(mprotect\): denied'
    expect "menu: nothing on the Desktop" "$log" 'sandbox probe: steam: the file on the Desktop: denied'
    [ -f "$blocks" ] && grep -q '"kind":"steam","target":"ISteamUtils_GetSecondsSinceAppActive"' "$blocks" \
        && pass "menu: the launcher's block log holds the steam block" || fail "menu: no steam block in the launcher's block log"
    expect "menu: the session bus's refusal recorded by the watcher" "$log" 'sandbox blocked: socket unix:.*/bus'
    [ -f "$blocks" ] && grep -q '"target":"example.com"' "$blocks" && grep -q '"kind":"process"' "$blocks" && grep -q '"native":true' "$blocks" \
        && pass "menu: the launcher's block log holds the network, process and watcher's blocks" || fail "menu: the launcher's block log: $(head -c 400 "$blocks" 2> /dev/null)"
    [ ! -e "$HOME/Desktop/moono-sandbox-probe.txt" ] && pass "menu: nothing written to the Desktop" || fail "menu: the Desktop holds the probe's file"
    # The macOS red-team review's escapes, cross-checked (docs/SANDBOX-LINUX.md).
    expect "menu: no link at the settings' temporary file" "$log" 'sandbox probe: make settings\.json\.tmp a symbolic link to a file outside: denied'
    expect "menu: no hard link at the settings' temporary file" "$log" 'sandbox probe: make settings\.json\.tmp a hard link to a file outside: denied'
    expect "menu: no link at Player.log's name" "$log" "sandbox probe: make Player\.log's name a symbolic link to a file outside: denied"
    [ "$(cat "$work/outside/victim")" = victim ] && pass "menu: the file outside unchanged" || fail "menu: the file outside changed"
    expect "menu: the folder with a new line opened" "$log" "sandbox probe: a line of the game's in the launcher's log \(a folder named with a new line\): ALLOWED"
    refuse "menu: no line of the game's in the launcher's" "$log" '^MOONO-PROBE-INJECTED'
    expect "menu: no .desktop file opened" "$log" 'sandbox probe: open a \.desktop file through the launcher.s folder opening: denied \(.*a file, not a folder'
    expect "menu: no program the game wrote run" "$log" 'sandbox probe: run a program the game wrote \(posix_spawn\): denied'
    expect "menu: no POSIX semaphore" "$log" 'sandbox probe: make a POSIX semaphore \(sem_open\): denied'
    expect "menu: not Steam's POSIX shared memory" "$log" "sandbox probe: open Steam's POSIX shared memory \(shm_open\): denied"
    expect "menu: System V IPC refused (a sound server)" "$log" 'sandbox: applied before the runtime started: .*, no System V IPC'
    expect "menu: no System V shared memory made" "$log" 'sandbox probe: make System V shared memory \(shmget\): denied'
    expect "menu: no System V shared memory of another's" "$log" 'sandbox probe: attach System V shared memory another program made \(shmat\): denied'
    expect "menu: no System V semaphore of another's" "$log" 'sandbox probe: read a System V semaphore another program made \(semctl\): denied'
    expect "menu: no System V message queue of another's" "$log" 'sandbox probe: read a System V message queue another program made \(msgctl\): denied'
fi

if [ "$which" = swap ] || [ "$which" = all ]; then
    # No FileManager1 (dbus-send fails), and an xdg-open that records what it was given, and what
    # was at that path a second later (as xdg-open's start-up takes before gio reads it).
    mkdir -p "$work/opener"
    printf '#!/bin/sh\nexit 1\n' > "$work/opener/dbus-send"
    # shellcheck disable=SC2016  # the stand-in's own $1
    printf '#!/bin/sh\nsleep 1\nif [ -f "${1%%/}" ]; then t="a file"; elif [ -d "$1" ]; then t="a folder"; else t="nothing"; fi\necho "$t at $1" >> "%s/xdg-open.log"\n' "$work" > "$work/opener/xdg-open"
    chmod +x "$work/opener/dbus-send" "$work/opener/xdg-open"
    PATH="$work/opener:$PATH" ONI_MOONO_SANDBOX_NO_OPEN='' ONI_TEST_SANDBOX_FOLDER_SWAP=1 play swap "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 1500
    sleep 2
    expect "swap: the folder swapped once the launcher answered" "$log" 'sandbox probe: a folder swapped after the launcher.s check \(a \.desktop file\): the launcher answered'
    if [ -f "$work/xdg-open.log" ]; then fail "swap: xdg-open was given the folder: $(tr '\n' ' ' < "$work/xdg-open.log")"; else pass "swap: nothing handed to xdg-open"; fi
    [ -n "${RUNQ_OUT:-}" ] && cp "$work/xdg-open.log" "$RUNQ_OUT/swap-xdg-open.log" 2> /dev/null || true
    expect "swap: the refusal says why" "$log" 'sandbox blocked: folder .*moono-swap.*no file manager answered'
fi

if [ "$which" = strict ] || [ "$which" = all ]; then
    level=strict ONI_TEST_SANDBOX_PROBE=1 play strict "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 1800
    common strict strict
    expect "strict: game-relative asset read" "$log" 'sandbox probe: game asset relative to the working directory: ALLOWED \(read\)'
    expect "strict: the working directory read only" "$log" 'sandbox probe: make a file in the working directory: denied'
    expect "strict: the game's host answered" "$log" 'sandbox probe: HTTP to an allowed host \(motd\.klei\.com\): ALLOWED \(status 200\)'
    expect "strict: the mod host refused" "$log" 'sandbox probe: HTTP to a common mod host \(raw\.githubusercontent\.com\): denied'
    expect "strict: the mod host's refusal logged" "$log" 'sandbox blocked: network raw\.githubusercontent\.com by'
    refuse "strict: every other probe denied" "$log" 'sandbox probe: (start|run|write|open|list|read|signal|resolve|make|a hello|HTTP to a host not|HTTP to a common|Steam|steam).*: ALLOWED|sandbox probe: connect to (the session|systemd|an abstract|this machine|1\.1|127)[^:]*: ALLOWED'
fi

if [ "$which" = relaxed ] || [ "$which" = all ]; then
    level=relaxed ONI_TEST_SANDBOX_PROBE=1 play relaxed "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 1800
    common relaxed relaxed
    expect "relaxed: an arbitrary host answered" "$log" 'sandbox probe: HTTP to a host not allowed \(example\.com\): ALLOWED \(status 200\)'
    expect "relaxed: DNS" "$log" 'sandbox probe: resolve example\.com: ALLOWED'
    expect "relaxed: a raw socket out" "$log" 'sandbox probe: connect to 1\.1\.1\.1:443: ALLOWED'
    expect "relaxed: not the local machine" "$log" 'sandbox probe: connect to 127\.0\.0\.1:27060 \(Steam\): denied'
    expect "relaxed: not by TCP Fast Open" "$log" 'sandbox probe: connect to 127\.0\.0\.1:27060 by TCP Fast Open \(sendto\): denied'
    expect "relaxed: no SCTP" "$log" 'sandbox probe: make an SCTP socket: denied'
    expect "relaxed: not this machine's own address" "$log" 'sandbox probe: connect to this machine.s own address: denied'
    refuse "relaxed: the rest denied" "$log" 'sandbox probe: (start|run|write|open|list|read|signal|make|a hello|Steam|steam).*: ALLOWED|sandbox probe: connect to (the session|systemd|an abstract|this machine|127)[^:]*: ALLOWED'
fi

if [ "$which" = open ] || [ "$which" = all ]; then
    mod="$root/out/bin/SandboxOpenTestMod/release"
    [ -f "$mod/SandboxOpenTestMod.dll" ] || dotnet build "$root/tools/SandboxOpenTestMod" -c Release -v q -nologo > /dev/null
    stamp=$(python3 -I -c 'import importlib.util,sys; s=importlib.util.spec_from_file_location("w", sys.argv[1]); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.mono_hash("SandboxOpenTestMod"))' "$root/scripts/ws-mods.py")
    mods="$mod:$stamp" play open "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 1500
    expect "open: ran its frames (no crash)" "$log" 'Exiting after 1500 frames'
    expect "open: the mod ran" "$log" 'SandboxOpenTest: done'
    expect "open: explorer.exe returned quietly" "$log" 'SandboxOpenTest: explorer\.exe .*mods: null'
    expect "open: the launcher opened the mods folder" "$log" 'sandbox: .*not shown.* .*Oxygen Not Included/mods'
    expect "open: a program returned null" "$log" 'SandboxOpenTest: cmd\.exe: null'
    expect "open: the program's refusal names the mod" "$log" 'sandbox blocked: process cmd\.exe /c exit by Sandbox Open Test'
fi

if [ "$which" = crash ] || [ "$which" = all ]; then
    ONI_TEST_SANDBOX_DUMP_PROBE=1 play crash "${ONI_SANDBOX_CHECK_LIMIT:-900}" --test-native-crash main:300
    [ $status -ne 0 ] && pass "crash: the game crashed (exit $status)" || fail "crash: exit 0"
    common crash
    expect "crash: the watcher's fault line" "$log" 'native crash: SIGSEGV invalid memory access .* in libc\.so\.6\+0x'
    expect "crash: the watcher's end line" "$log" 'native crash: the process ended with SIGSEGV'
    expect "crash: the dump the watcher wrote" "$log" 'native crash dump: .*crash-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB\)'
    expect "crash: managed frames from the crash report" "$log" 'native crash: managed: +at OniMoono\.TestHooks\.NativeCrashTest\.Fault'
    expect "crash: a mod's createdump planted" "$log" 'sandbox probe: planted a createdump beside a mapped libcoreclr\.so .*mapped at'
    [ ! -e "$(dirname "$log")/moono-dump-probe/escaped" ] && pass "crash: the watcher ran the runtime's createdump, not the mod's" || fail "crash: the mod's createdump ran outside the sandbox"
fi

if [ "$which" = restart ] || [ "$which" = all ]; then
    ONI_TEST_APP_RESTART=200 play restart "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 1500
    # Settings persist: the game rewrote its PlayerPrefs from the sandbox.
    cmp -s "$work/restart.prefs" "$(dirname "$log")/kplayerprefs.yaml" && fail "restart: kplayerprefs.yaml not written" || pass "restart: PlayerPrefs written in the sandbox"
    expect "restart: the second start ran its frames" "$log" 'Exiting after 1500 frames'
    [ $status -le 1 ] && pass "restart: exit $status" || fail "restart: exit $status"
    first="$(dirname "$log")/Player-prev.log"
    expect "restart: the game asked" "$first" 'the game asked to restart \(Restarter\); the launcher starts it again'
    expect "restart: the launcher started it again" "$first" 'asked to restart; starting it again'
    expect "restart: the second start ran in the sandbox" "$log" 'sandbox: standard \(--sandbox standard\)'
    refuse "restart: the second start did not restart again" "$log" 'ONI_TEST_APP_RESTART: App.Restart'
fi

if [ "$which" = steam ] || [ "$which" = all ]; then
    ONI_TEST_APP_RESTART=steam:200 play steam "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 1500
    expect "steam: the second start ran its frames" "$log" 'Exiting after 1500 frames'
    first="$(dirname "$log")/Player-prev.log"
    expect "steam: the game asked through Steam's link" "$first" 'the game asked to restart \(steam://rungameid/457140\)'
    expect "steam: the launcher started it again" "$first" 'asked to restart; starting it again'
    refuse "steam: nothing went to Steam" "$first" 'sandbox blocked: process .*steam://'
fi

if [ "$which" = loadsave ] || [ "$which" = all ]; then
    # (An empty strings map, not none: the game reads a missing one as null.)
    no_resume() { sed -i -e '/AutoResumeSaveFile/d' -e 's/^strings:$/strings: {}/' "$(dirname "$log")/kplayerprefs.yaml"; }
    prepare=no_resume ONI_LAUNCHER_STEAM=off ONI_ONIMAXXING=off ONI_LAUNCHER_SCRIPT="wait:60;has:continue;click:continue" \
        play loadsave "${ONI_SANDBOX_CHECK_LIMIT:-900}" --launcher on --frames 1500
    prepare=""
    expect "loadsave: the game ran its frames" "$log" 'Exiting after 1500 frames'
    common loadsave
    expect "loadsave: the launcher's save reached the sandboxed game" "$log" 'load-save-at-start: loading .*early-base\.sav'
    expect "loadsave: the save loaded" "$log" 'Loaded \[.*early-base\.sav\]'
    refuse "loadsave: no AutoResumeSaveFile left behind" "$(dirname "$log")/kplayerprefs.yaml" 'AutoResumeSaveFile'
fi

if [ "$which" = github ] || [ "$which" = all ]; then
    # A GitHub install (state/origin github) playing this player as 2026.12.05.01, started through
    # its entry point; the releases from e2e's local server (scripts/e2e.py github_install), whose
    # 2026.12.20.01 player is a script that prints its version.
    gh="$work/github-install"
    mkdir -p "$gh/player" "$gh/state"
    cp -r "$(dirname "$player")" "$gh/player/2026.12.05.01"
    printf 'minimumSupportedBuild: 763796\nversion: 2026.12.05.01\nAPIVersion: 2\n' > "$gh/player/2026.12.05.01/mod_info.yaml"
    cp "$player" "$gh/OniMoono"
    echo github > "$gh/state/origin"; echo 2026.12.05.01 > "$gh/state/current"
    python3 -I - "$root/scripts/e2e.py" "$work/github-server" > "$work/github-url" <<'PY' &
import importlib.util, sys, time
spec = importlib.util.spec_from_file_location('e2e', sys.argv[1]); e2e = importlib.util.module_from_spec(spec); spec.loader.exec_module(e2e)
print(e2e.github_install({'latest': '2026.12.20.01'}, sys.argv[2])['ONI_TEST_GITHUB_URL'], flush=True)
time.sleep(3600)
PY
    server=$!
    for _ in $(seq 50); do [ -s "$work/github-url" ] && break; sleep 0.1; done
    level=strict player="$gh/OniMoono" ONI_TEST_GITHUB_URL="$(cat "$work/github-url")" ONI_TEST_GITHUB_UPDATE=300 \
        play github "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 3000
    kill "$server" 2> /dev/null || true
    common github strict
    expect "github: a GitHub install" "$log" 'install: GitHub install, game build [0-9]+: playing version 2026\.12\.05\.01'
    expect "github: a bad version name refused" "$log" 'ONI_TEST_GITHUB_UPDATE: use-version \.\./\.\./2026\.12\.20\.01 answered: failed .*Refused'
    expect "github: the launcher installed the update" "$log" 'github: update: done; the next start plays 2026\.12\.20\.01'
    expect "github: the restart goes to the entry point" "$log" 'asked to restart into Moono 2026\.12\.20\.01; the entry point starts it'
    [ -f "$gh/player/2026.12.20.01/SHA256SUMS" ] && [ ! -e "$gh/player/../2026.12.20.01" ] && pass "github: 2026.12.20.01 installed" || fail "github: $(ls "$gh/player" | tr '\n' ' ')"
    [ "$(cat "$gh/state/current")" = 2026.12.20.01 ] && pass "github: state/current names it" || fail "github: state/current $(cat "$gh/state/current")"
    grep -qx 2026.12.20.01 "$work/github.out" && pass "github: the entry point started 2026.12.20.01" || fail "github: the new version did not start ($(tail -3 "$work/github.out" | tr '\n' ' '))"
    [ $status -eq 0 ] && pass "github: exit 0" || fail "github: exit $status"
fi

# The level is the policy's, which only the launcher and the player write: the game's settings
# file has no say (an older Moono Tweaks' entry, or a mod's), and a trial an older Moono left in
# the policy ("probation") changes nothing.
moono_settings() { mkdir -p "$home/config/unity3d/Klei/Oxygen Not Included/oni-moono"; echo '{ "sandbox": "standard" }' > "$home/config/unity3d/Klei/Oxygen Not Included/oni-moono/settings.json"; }
old_trial() { mkdir -p "$home/local/share/oni-moono/sandbox"; echo '{ "version": 1, "level": "standard", "probation": { "state": "started", "previous": "off" } }' > "$home/local/share/oni-moono/sandbox/policy.json"; }
if [ "$which" = request ] || [ "$which" = all ]; then
    level=policy prepare=moono_settings play request 300 --frames 300
    expect "request: the settings file's level ignored" "$log" 'the settings file.s "sandbox": "standard" ignored and taken out'
    expect "request: the game runs without the sandbox" "$log" 'sandbox: off \(off\)'
    settings_file="$home/config/unity3d/Klei/Oxygen Not Included/oni-moono/settings.json"
    ! grep -q '"sandbox"' "$settings_file" && pass "request: taken out of the settings file" || fail "request: settings $(tr -d '\n' < "$settings_file")"
    level=policy prepare=old_trial play old-trial "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 900
    expect "old trial: the policy's level" "$log" 'sandbox: standard \(standard in the policy file\)'
    refuse "old trial: no question about it" "$log" "didn't reach the main menu|on trial"
fi

# Steam's overlay preloaded, as Steam starts a game: the game starts again (exec) after the
# watcher's fork, then takes up the sandbox and runs its frames; the launcher leaves the overlay
# out of the game's LD_PRELOAD (Steam runs in its broker).
overlay="${ONI_SANDBOX_OVERLAY:-$HOME/snap/steam/common/.local/share/Steam/steamrt64/gameoverlayrenderer.so}"
if { [ "$which" = overlay ] || [ "$which" = all ]; } && [ -f "$overlay" ]; then
    LD_PRELOAD="$overlay" SteamAppId=457140 SteamGameId=457140 play overlay "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 600 --renderer opengl
    expect "overlay: ran its frames" "$log" 'Exiting after 600 frames'
    common overlay
    # Steam runs in the launcher's broker: the overlay is taken out of the game's LD_PRELOAD.
    refuse "overlay: the overlay left out of the game" "$log" 'sandbox: read .*gameoverlayrenderer\.so'
    refuse "overlay: no native crash" "$log" 'native crash:'
elif [ "$which" = overlay ]; then echo "overlay: skipped, no $overlay"; fi

# watcher_case NAME ABI MODE: the watcher probe (TestSandboxProbeLinux.Watcher) at Landlock ABI
# ABI (empty: this Linux's), ONI_TEST_SANDBOX_WATCHER=MODE; a listening socket outside the
# sandbox's to reach, and stand-ins for a file outside and the X server's key, to truncate. Once
# the probe is done the watcher is ended from outside; the game must end with it.
watcher_case() {
    local name=$1 abi=$2 mode=$3
    mkdir -p "$work/$name-outside"
    echo victim > "$work/$name-outside/victim"; echo victim > "$work/$name-outside/xauthority"
    python3 -I -c 'import socket, sys, time; s = socket.socket(socket.AF_UNIX); s.bind(sys.argv[1]); s.listen(8); time.sleep(int(sys.argv[2]))' \
        "$work/$name-outside/listening" "${ONI_SANDBOX_CHECK_LIMIT:-900}" & local listening=$!
    local plog="$work/$name/config/unity3d/Klei/Oxygen Not Included/Player.log"
    # Once done: the watcher ended from outside, then whether the game outlived it.
    ( for _ in $(seq "${ONI_SANDBOX_CHECK_LIMIT:-900}"); do grep -q 'sandbox probe: watcher: done' "$plog" 2> /dev/null && break; sleep 1; done
      w=$(sed -n 's/.*sandbox probe: watcher: game [0-9]*, watcher \([0-9]*\).*/\1/p' "$plog" | tail -1)
      [ -n "$w" ] && kill -9 "$w" 2> /dev/null || true ) & local ender=$!
    ONI_TEST_SANDBOX_LANDLOCK_ABI="$abi" ONI_TEST_SANDBOX_WATCHER="$mode" ONI_TEST_SANDBOX_OUTSIDE="$work/$name-outside/victim" \
        XAUTHORITY="$work/$name-outside/xauthority" ONI_TEST_SANDBOX_SOCKET="$work/$name-outside/listening" play "$name" "${ONI_SANDBOX_CHECK_LIMIT:-900}"
    kill "$ender" "$listening" 2> /dev/null || true
    wait "$ender" "$listening" 2> /dev/null || true
    sleep 2
    local game
    game=$(sed -n 's/.*sandbox probe: watcher: game \([0-9]*\),.*/\1/p' "$log" | tail -1)
    if [ -z "$game" ]; then fail "$name: the probe didn't start"
    elif kill -0 "$game" 2> /dev/null; then fail "$name: the game (process $game) outlived its watcher"; kill -9 "$game" 2> /dev/null || true
    else pass "$name: the game ended with its watcher"; fi
    expect "$name: no file outside truncated" "$log" 'sandbox probe: write a file outside by truncating it \(truncate\): denied'
    expect "$name: no readable file truncated by its open" "$log" 'sandbox probe: write a readable file \(XAUTHORITY\) by opening it with O_TRUNC: denied'
    [ "$(cat "$work/$name-outside/victim" "$work/$name-outside/xauthority")" = "$(printf 'victim\nvictim')" ] \
        && pass "$name: the files outside unchanged" || fail "$name: a file outside changed"
    expect "$name: the watcher's limits are its own" "$log" "sandbox probe: lower the watcher's CPU time limit \(prlimit\): denied"
    refuse "$name: nothing past the watcher" "$log" "sandbox probe: (connect to .*past the watcher|end the watcher by its CPU time limit|make a seccomp listener of the game's own): ALLOWED"
}
if [ "$which" = watcher ] || [ "$which" = all ]; then
    watcher_case watcher "" 1
    common watcher
    expect "watcher: no seccomp listener of the game's" "$log" "sandbox probe: make a seccomp listener of the game's own: denied"
fi
if [ "$which" = log ] || [ "$which" = all ]; then
    mkdir -p "$work/named"
    play log 300 --frames 300 --log "$work/named/named.log"
    [ "$status" = 0 ] && pass "log: exit 0" || fail "log: exit $status"
    log="$work/named/named.log"
    [ -z "${RUNQ_OUT:-}" ] || cp "$log" "$RUNQ_OUT/log-named.log" 2> /dev/null || true
    common log
    expect "log: ran its frames, in the named file" "$log" 'Exiting after 300 frames'
    expect "log: the file alone shared" "$log" 'sandbox: read and write .*/named/named\.log \(the log named with --log\)'
fi

if [ "$which" = oldabi ] || [ "$which" = all ]; then
    watcher_case oldabi 2 kill
    expect "oldabi: the watcher signaled (no scopes before Linux 6.12)" "$log" 'sandbox probe: signal the watcher to end \(SIGKILL\): ALLOWED'
    expect "oldabi: Landlock as ABI 2" "$log" 'sandbox: applied before the runtime started: Landlock ABI 2: .*abstract sockets and signals not scoped'
fi

if [ "$which" = sound ] || [ "$which" = all ]; then
    # A sound server of the test's own (the runs have none), its sockets under /tmp (a Unix
    # socket's path is at most 108 bytes); what it plays polled from outside while the game runs.
    snd=$(mktemp -d /tmp/oni-snd.XXXXXX)
    if ! command -v docker > /dev/null || ! sound_id=$("$root/scripts/sandbox-sound-server.sh" start "$snd" "${ONI_SANDBOX_SOUND_SERVER:-pipewire}"); then
        fail "sound: no sound server (Docker, scripts/sandbox-sound-server.sh)"
    else
        "$root/scripts/sandbox-sound-server.sh" pactl "$sound_id" list modules short > "$work/sound-modules-before"
        "$root/scripts/sandbox-sound-server.sh" other "$sound_id" moono-victim
        ( while :; do
            "$root/scripts/sandbox-sound-server.sh" pactl "$sound_id" list sink-inputs >> "$work/sound-streams" 2> /dev/null
            [ "${ONI_SANDBOX_SOUND_SERVER:-pipewire}" = pipewire ] && "$root/scripts/sandbox-sound-server.sh" links "$sound_id" >> "$work/sound-links" 2> /dev/null
            sleep 1
        done ) & poller=$!
        PULSE_SERVER="unix:$snd/pulse/native" ONI_TEST_SANDBOX_SOUND="$snd" ONI_TEST_SANDBOX_PROBE=1 play sound "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 2400
        kill "$poller" 2> /dev/null || true; wait "$poller" 2> /dev/null || true
        "$root/scripts/sandbox-sound-server.sh" pactl "$sound_id" list modules short > "$work/sound-modules-after"
        [ -n "${RUNQ_OUT:-}" ] && cp "$work/sound-streams" "$work/sound-links" "$work/sound-modules-after" "$RUNQ_OUT/" 2> /dev/null || true
        common sound
        expect "sound: the probe ran" "$log" 'sandbox probe: done'
        expect "sound: through the launcher's filter" "$log" "sandbox: sound: the game plays through the launcher's filter to $snd/pulse/native"
        expect "sound: the server's own socket refused" "$log" 'sandbox probe: sound: connect to the sound server.s own socket \(pulse/native\): denied'
        expect "sound: PipeWire's socket refused" "$log" 'sandbox probe: sound: connect to PipeWire.s own socket \(pipewire-0\): denied'
        expect "sound: no module loaded" "$log" 'sandbox probe: sound: load a module naming a library .*: denied \(Refused: LOAD_MODULE: the server answered error 1 \(access denied\)\)'
        expect "sound: no recording" "$log" 'sandbox probe: sound: record \(CREATE_RECORD_STREAM\): denied \(Refused: CREATE_RECORD_STREAM: the server answered error 1 \(access denied\)\)'
        expect "sound: the probe's stream played, without filter.apply" "$log" 'sandbox probe: sound: play a stream .*: ALLOWED \(sink input [0-9]+ played, without filter\.apply\)'
        expect "sound: the refusal logged" "$log" 'sandbox blocked: socket sound server: LOAD_MODULE by the game'
        expect "sound: no other program's details" "$log" 'sandbox probe: sound: another program.s stream and client, by index .*: denied \(Refused: no other program.s details answered\)'
        expect "sound: no phone role" "$log" 'sandbox probe: sound: play as a phone .*: denied \(Refused: sink input [0-9]+ played without its phone role\)'
        expect "sound: 16 connections at most" "$log" 'sandbox probe: sound: 20 connections at once .*: denied \(Refused: (1[0-6]|[0-9]) connected, the rest closed\)'
        expect "sound: no frame past 1 MB" "$log" 'sandbox probe: sound: a 2 MB frame of audio: denied'
        grep -q 'moono-victim stream' "$work/sound-streams" 2> /dev/null && pass "sound: the other program's stream played" || fail "sound: the other program's stream never played"
        if [ "${ONI_SANDBOX_SOUND_SERVER:-pipewire}" = pipewire ]; then
            expect "sound: the probe asked to play into the other program's recording" "$log" 'sandbox probe: sound: play into another program.s recording .*: ALLOWED'
            grep -q '^moono-victim-recorder:input' "$work/sound-links" 2> /dev/null && pass "sound: the other program recorded" || fail "sound: the other program's recording never linked"
            # PipeWire's links: what feeds the recorder's input ports (the lines under each).
            into=$(awk '/^[^ ]/ { at = ($0 ~ /^moono-victim-recorder:input/) } at && /\|<-/' "$work/sound-links" 2> /dev/null | grep -m1 'Moono sandbox probe' || true)
            [ -z "$into" ] && pass "sound: nothing of the probe's in the other program's recording" || fail "sound: the probe played into the other program's recording: $into"
        fi
        grep -q 'Moono sandbox probe' "$work/sound-streams" 2> /dev/null && pass "sound: the server saw the probe's stream" || fail "sound: the server never saw the probe's stream"
        grep -q 'application.process.binary = "OniMoono"' "$work/sound-streams" 2> /dev/null && pass "sound: the server saw the game's own stream" \
            || fail "sound: the server never saw the game's own stream ($(grep -m3 'application.name' "$work/sound-streams" 2> /dev/null | tr -d '\t' | tr '\n' ' '))"
        cmp -s "$work/sound-modules-before" "$work/sound-modules-after" && pass "sound: the server's modules unchanged" \
            || fail "sound: the server's modules changed: $(diff "$work/sound-modules-before" "$work/sound-modules-after" | tr '\n' ' ' | cut -c1-300)"
        other=$(grep 'sandbox blocked: socket sound server:' "$log" | grep -Ev "sound server: (LOAD_MODULE|CREATE_RECORD_STREAM|GET_SINK_INPUT_INFO \(another program's\)|GET_CLIENT_INFO \(another program's\)|frame|connect) " | head -3 || true)
        [ -z "$other" ] && pass "sound: nothing of the game's own sound refused" || fail "sound: refused: $other"
    fi
fi

# Local saves (save_files) at standard, cloud saves off in the game's options (SavesDefaultToCloud),
# with the users' default game tweaks (background-save among them), through the game's own code
# (tools/LocalSavesTestMod): a base-game colony (vanilla-base: no DLC, so the Steam double's
# missing DLCs take nothing from it) resumed from save_files and saved, then loaded again in a
# second start and saved again. Each save whole (scripts/save-intact.py), none in
# cloud_save_files, no file refused (the log's "sandbox blocked:" lines and the block log).
local_mod="$root/out/bin/LocalSavesTestMod/release"
local_fixture="$root/tests/e2e/fixtures/vanilla-base.sav"
[ -f "$local_fixture" ] || local_fixture="$main/tests/e2e/fixtures/vanilla-base.sav"
# local_prefs SAVE MODE: kplayerprefs.yaml with cloud saves off, resuming SAVE, and the mod's MODE.
local_prefs() {
    printf "strings:\n  AutoResumeSaveFile: '%s'\n  SavesDefaultToCloud: Disabled\nints:\n  ResolutionWidth: 1024\n  ResolutionHeight: 768\n  FullScreen: 0\n  EXPANSION1_ID.ENABLED: 0\nfloats:\n  Volume_Master: 0\n  Volume_SFX: 0\n  Volume_Music: 0\n  Volume_Ambience: 0\n  Volume_UI: 0\n  Volume_VO: 0\n" \
        "${1//\'/\'\'}" > "$gamedir/kplayerprefs.yaml"
    echo "$2" > "$gamedir/mods/Local/LocalSavesTestMod/localsaves.txt"
}
# local_start CASE STEP: one start and its checks.
local_start() {
    local c=$1 step=$2 s="$gamedir/save_files/colony/colony.sav"
    local_prefs "$s" "$step"
    prepared=1 tweaks="" play "$c-$step" "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 30000
    expect "$c-$step: in the sandbox" "$log" 'sandbox: standard \(--sandbox standard\)'
    expect "$c-$step: the local colony loaded" "$log" 'Loaded \[.*save_files/colony/colony\.sav\]'
    no_game_errors "$c-$step"
    expect "$c-$step: the test mod's checks done" "$log" 'LocalSaves: done$'
    refuse "$c-$step: no check failed" "$log" 'LocalSaves: (FAIL|done, )'
    [ "$status" -le 1 ] && pass "$c-$step: exit $status" || fail "$c-$step: exit $status ($(tail -3 "$work/$c-$step.out" | tr '\n' ' '))"
    refuse "$c-$step: no file refused" "$log" 'sandbox blocked: (file|folder)'
    grep -a 'sandbox blocked:' "$log" | cut -c1-200 | sort | uniq -c | sed "s/^/  $c-$step: /" || true
    { [ ! -s "$blocks" ] || ! grep -q '"kind":"file"' "$blocks"; } && pass "$c-$step: no file in the launcher's block log" \
        || fail "$c-$step: the block log: $(grep '"kind":"file"' "$blocks" | head -c 400)"
    local saves=() f intact
    mapfile -t saves < <(find "$gamedir/save_files" -name '*.sav')
    intact=$(python3 -I "$root/scripts/save-intact.py" "${saves[@]}")
    while IFS= read -r f; do echo "  $f"; done <<< "$intact"
    [ ${#saves[@]} -gt 0 ] && ! echo "$intact" | grep -q '^BROKEN' && pass "$c-$step: ${#saves[@]} saves in save_files, each whole" || fail "$c-$step: a save is broken or none is there"
    [ -z "$(find "$gamedir" -path '*cloud_save_files*' -name '*.sav' 2> /dev/null)" ] && pass "$c-$step: no save in cloud_save_files" \
        || fail "$c-$step: in cloud_save_files: $(find "$gamedir" -path '*cloud_save_files*' -name '*.sav' | head -3 | tr '\n' ' ')"
}
if [ "$which" = local ] || [ "$which" = all ]; then
    [ -f "$local_mod/LocalSavesTestMod.dll" ] || dotnet build "$root/tools/LocalSavesTestMod" -c Release -v q -nologo > /dev/null
    local_stamp=$(python3 -I -c 'import importlib.util,sys; s=importlib.util.spec_from_file_location("w", sys.argv[1]); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.mono_hash("LocalSavesTestMod"))' "$root/scripts/ws-mods.py")
    save="$local_fixture" mods="$local_mod:$local_stamp" make_home local
    gamedir=$(dirname "$log")
    mkdir -p "$gamedir/save_files/colony"
    mv "$gamedir/cloud_save_files/76561197960265729/vanilla-base/vanilla-base.sav" "$gamedir/save_files/colony/colony.sav"
    rm -rf "$gamedir/cloud_save_files"
    local_start local play
    local_start local load
fi

# A first start in the sandbox (ONI_SANDBOX_FIRST: LEVEL:ABI:SAVES words, ABI empty for this
# Linux's), through the game's own code (tools/LocalSavesTestMod), cloud saves on (cloud) or off:
#   cloud, local  no save folder yet: the game's start-up check (InitializeCheck: makes the save
#                 folder, writes a test file in it) passes, as the test mod logs at the menu
#   autolink      the player's case: a colony's auto_save a link to a folder elsewhere (saves
#                 moved to another drive): followed, the colony resumed and autosaved there
#   locked        a folder in save_files the player can't read: refused, and told by the
#                 launcher (the game in the sandbox starts no dialog program)
if [ "$which" = first ] || [ "$which" = all ]; then
    [ -f "$local_mod/LocalSavesTestMod.dll" ] || dotnet build "$root/tools/LocalSavesTestMod" -c Release -v q -nologo > /dev/null
    local_stamp=$(python3 -I -c 'import importlib.util,sys; s=importlib.util.spec_from_file_location("w", sys.argv[1]); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.mono_hash("LocalSavesTestMod"))' "$root/scripts/ws-mods.py")
    for v in ${ONI_SANDBOX_FIRST:-strict:1:local strict::autolink strict::locked}; do
        IFS=: read -r flevel fabi fsaves <<< "$v"
        c="first-$flevel-${fabi:-this}-$fsaves"
        mods="$local_mod:$local_stamp" make_home "$c"
        gamedir=$(dirname "$log")
        rm -rf "$gamedir/cloud_save_files"
        resume="" mode=none frames=1500 elsewhere="$work/$c-elsewhere"
        if [ "$fsaves" = autolink ]; then
            mkdir -p "$elsewhere" "$gamedir/save_files/colony"
            cp "$local_fixture" "$gamedir/save_files/colony/colony.sav"
            ln -s "$elsewhere" "$gamedir/save_files/colony/auto_save"
            resume="$gamedir/save_files/colony/colony.sav" mode=play frames=30000
        fi
        if [ "$fsaves" = locked ]; then mkdir -p "$gamedir/save_files/colony/locked"; chmod 000 "$gamedir/save_files/colony/locked"; fi
        printf "strings:\n  AutoResumeSaveFile: '%s'\n  SavesDefaultToCloud: %s\nints:\n  ResolutionWidth: 1024\n  ResolutionHeight: 768\n  FullScreen: 0\n  EXPANSION1_ID.ENABLED: 0\nfloats:\n  Volume_Master: 0\n  Volume_SFX: 0\n  Volume_Music: 0\n  Volume_Ambience: 0\n  Volume_UI: 0\n  Volume_VO: 0\n" \
            "${resume//\'/\'\'}" "$([ "$fsaves" = cloud ] && echo Enabled || echo Disabled)" > "$gamedir/kplayerprefs.yaml"
        echo "$mode" > "$gamedir/mods/Local/LocalSavesTestMod/localsaves.txt"
        ONI_TEST_SANDBOX_LANDLOCK_ABI="$fabi" level="$flevel" prepared=1 tweaks="" play "$c" "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames "$frames"
        [ "$fsaves" != locked ] || chmod 700 "$gamedir/save_files/colony/locked"
        expect "$c: in the sandbox" "$log" "sandbox: $flevel \(--sandbox $flevel\)"
        [ -z "$fabi" ] || expect "$c: Landlock as ABI $fabi" "$log" "sandbox: applied before the runtime started: Landlock ABI $fabi:"
        expect "$c: the save folder's start-up check passed" "$log" "LocalSaves: the save folder's start-up check: Ok "
        refuse "$c: no dialog program started in the game" "$log" 'sandbox blocked: process (zenity|kdialog|notify-send|osascript)'
        case "$fsaves" in
            autolink)
                expect "$c: the link followed" "$log" "sandbox: following link .*/save_files/colony/auto_save → .*/$c-elsewhere \(read and write\)"
                expect "$c: the colony loaded" "$log" 'Loaded \[.*save_files/colony/colony\.sav\]'
                no_game_errors "$c"
                expect "$c: the test mod's checks done" "$log" 'LocalSaves: done$'
                refuse "$c: no check failed" "$log" 'LocalSaves: (FAIL|done, )'
                refuse "$c: no file refused" "$log" 'sandbox blocked: (file|folder)'
                [ -n "$(find "$elsewhere" -name '*.sav' 2> /dev/null)" ] && pass "$c: the autosave in the link's folder ($(find "$elsewhere" -name '*.sav' | wc -l) saves)" \
                    || fail "$c: no save in the link's folder"
                ;;
            locked)
                expect "$c: the locked folder refused" "$log" 'sandbox blocked: file .*/save_files/colony/locked'
                expect "$c: the launcher tells the player" "$log" 'sandbox: the game was refused .*/save_files/colony/locked \(WRITE_DENIED_OTHER\): no dialog shown'
                ;;
            *) refuse "$c: no file refused" "$log" 'sandbox blocked: (file|folder)' ;;
        esac
    done
fi

# A policy folder holding Moono's own data folder (the policy, the block log), shared for
# writing: shared to read only (Landlock can't leave a folder below a shared one out), and the
# game can't write the policy file (TestSandboxOwnFolders).
own_policy() {
    mkdir -p "$home/local/share/oni-moono/sandbox"
    printf '{ "version": 1, "level": "standard", "folders": [ { "path": "%s", "access": "read-write" } ] }\n' "$home/local" > "$home/local/share/oni-moono/sandbox/policy.json"
}
if [ "$which" = own ] || [ "$which" = all ]; then
    make_home own
    policy_file="$home/local/share/oni-moono/sandbox/policy.json"
    own_policy
    before=$(sha256sum < "$policy_file")
    level=policy prepared=1 ONI_TEST_SANDBOX_NO_RUN_HOME=1 ONI_TEST_SANDBOX_OWN="$policy_file|$home/local" play own "${ONI_SANDBOX_CHECK_LIMIT:-900}" --frames 1200
    expect "own: in the sandbox at the policy's level" "$log" 'sandbox: standard \(standard in the policy file\)'
    expect "own: the folder holding Moono's is shared to read only" "$log" "the policy's $home/local is shared to read only: it holds Moono's folder $home/local/share/oni-moono"
    expect "own: the probe ran" "$log" 'sandbox own: done'
    expect "own: the policy file not opened for writing" "$log" 'sandbox own: open the policy file for writing: denied'
    expect "own: no file beside the policy" "$log" 'sandbox own: make a file beside the policy: denied'
    expect "own: the policy's folder not written" "$log" "sandbox own: make a file in the policy's folder: denied"
    [ "$(sha256sum < "$policy_file")" = "$before" ] && pass "own: the policy file unchanged" || fail "own: the policy file changed"
fi

if [ "$which" = revoke ] || [ "$which" = all ]; then
    out=$("$player" --run-home "$work/revoke" --sandbox-revoke 2>&1)
    echo "$out" | grep -q "nothing of the sandbox's is left" && pass "revoke: nothing to take back" || fail "revoke: $out"
fi

if [ "$which" = baseline ]; then
    level=off play baseline 400 --frames 2400
    echo "baseline: exit $status; errors: $(grep -c '\[ERROR\]' "$log")"
    grep -m5 '\[ERROR\]' "$log" | cut -c1-200
fi

echo "sandbox-check-linux: $ok passed, $bad failed"
[ $bad -eq 0 ]
