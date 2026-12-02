#!/usr/bin/env bash
# A rented bare-metal Mac (a Scaleway Mac mini M4, macOS, reached over SSH as its admin user)
# driven from this machine, so a 24-hour lease is spent on tests (docs/research/macos-metal.md
# §19, the runbook: the order, the hands-on checklist, the secrets policy).
#
#   scripts/real-mac/real-mac.sh [--config FILE] [--dry-run] [--date YYYY-MM-DD] PART [OPTIONS]
#
# The Mac: REAL_MAC_HOST and REAL_MAC_USER (Scaleway's admin user, `m1`), and optionally
# REAL_MAC_PORT (22) and REAL_MAC_KEY (an SSH identity file), from the environment or a
# config file of KEY=VALUE lines (--config, default out/real-mac.env); nothing else is read from
# it and nothing is hard-coded. REAL_MAC_CACHE (default ~/.cache/oni-real-mac) holds the private
# game content fetched here.
#
# Parts (each writes out/real-mac-results/DATE/PART/: the Mac's report.json, summary.md and the
# job's log; DATE is the session's, set by prepare, or --date):
#   check              SSH, the GUI session, sudo, what is installed (on-mac.sh status)
#   prepare [--autologin] [--fetch rsync|token] [--no-build]
#                      passwordless sudo for the lease (you type the Mac's password once, at its
#                      own sudo prompt); with --autologin, auto-login of the GUI session (the
#                      password typed at sysadminctl's prompt on the Mac); the repository's HEAD
#                      copied over; on-mac.sh setup; the game content (rsync: fetched here with
#                      your gh login and copied; token: a read-only token you paste, piped to the
#                      Mac's fetch and never written there); unpacked; ours built there
#   sync [--build]     HEAD copied over again (and rebuilt): a fix made during the lease
#   jpack              the Japanese Language Pack fetched on the Mac (SteamCMD, the mod gate), as
#                      prepare does; real-art also fetches it when it is missing
#   perf [--saves 2minnow,U57] [--windows 12] [--startup-launches 3] [--windowed] [--players P] [--player EXE]
#        [--size 1920x1080] [--frame-stats] [--display 2x] [--name perf] [--ours-env NAME=VALUE]
#                      ours against Klei's Mac player, back to back, 1920x1080 at speed 3;
#                      --display 2x on the BetterDisplay 2x display (retina's), --frame-stats
#                      ours' frame stats (and the GPU's time) in its log, --name the results folder
#   real-art           M12 items 2 and 6: menu, early and late colony at full textures, and
#                      zh/ja/ko/ru text, ours against the original (mac-original.py)
#   profile [--xctrace] [--xctrace-original] [--no-sampled] [--size WxH] [--minutes 6]
#           [--display 2x] [--name profile]
#                      frame stats, frame-split, pass traffic, sample and dotnet-trace; Metal
#                      System Traces of ours (passes labeled) and of Klei's player
#   qos                thread QoS A/B (when the build has ONI_THREAD_QOS) with powermetrics
#   occlusion          macos-input.py's occlusion checks, then App Nap in both players
#   retina [--display 2x|1x] [--players ours,original] [--modes windowed:960x540,...]
#                      a 2x virtual display (BetterDisplay), window sizes in both players; with
#                      --display 1x, the Mac's own display (results in retina-1x)
#   fullscreen [--players ours,original] [--player EXE]
#                      each window mode, the green button, Cmd+Ctrl+F and another app in front:
#                      AppKit's, the window server's and Accessibility's view, Game Mode's log
#   placement [--players ours,original] [--player EXE]
#                      where a window opens: first launch at three sizes, then moved and reopened
#   bundle [--crash]   the app bundle and Game Mode through each way of starting ours, and
#                      App.Restart from the bundle (scripts/real-mac/bundle.sh); --crash adds
#                      check-native-crash.sh mac with the debug player's bundle
#   memory [--save 2minnow] [--minutes 20]   the late colony's footprint, both players
#   dumps              createdump --normal through our watcher, DevToolsSecurity off and on
#   auto               perf, real-art, profile, qos, occlusion, memory, dumps, retina in order
#   attach PART        follow a running part's job again (after a dropped connection)
#   fetch PART         copy a part's results here again and summarize them
#   shell              an interactive SSH session on the Mac
#   vnc capture|watch|ocr|grant ...   the Mac's screen over VNC (vnc.py: read-only captures, and
#                      the privacy grants; the Mac user's password on standard input)
#   wipe [--force]     everything removed and undone on the Mac (after you sign out of Steam),
#                      then what is left, listed
# --dry-run prints every command (ssh, rsync, the Mac's) and runs none.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../.." && pwd)"

dry=0
config="$root/out/real-mac.env"
date_arg=""
while [ $# -gt 0 ]; do
    case "$1" in
        --config) config=$2; shift 2 ;;
        --dry-run) dry=1; shift ;;
        --date) date_arg=$2; shift 2 ;;
        -h|--help) sed -n '2,55p' "$0"; exit 0 ;;
        *) break ;;
    esac
done
[ "${REAL_MAC_DRY_RUN:-}" = 1 ] && dry=1
part="${1:-}"
[ -n "$part" ] || { sed -n '2,55p' "$0"; exit 2; }
shift

# KEY=VALUE lines, read (never sourced); the environment wins.
if [ -f "$config" ]; then
    while IFS='=' read -r key value; do
        case "$key" in
            REAL_MAC_HOST|REAL_MAC_USER|REAL_MAC_PORT|REAL_MAC_KEY|REAL_MAC_CACHE)
                [ -n "${!key:-}" ] || printf -v "$key" '%s' "$value" ;;
            ''|'#'*) ;;
            *) echo "real-mac: $config: ignored key $key" >&2 ;;
        esac
    done < "$config"
fi
host="${REAL_MAC_HOST:-}"
user="${REAL_MAC_USER:-}"
port="${REAL_MAC_PORT:-22}"
cache="${REAL_MAC_CACHE:-$HOME/.cache/oni-real-mac}"
[ -n "$host" ] && [ -n "$user" ] || { echo "real-mac: set REAL_MAC_HOST and REAL_MAC_USER (environment or $config)" >&2; exit 2; }
[[ "$host" =~ ^[A-Za-z0-9.:-]+$ ]] || { echo "real-mac: REAL_MAC_HOST is a host name or address" >&2; exit 2; }
[[ "$user" =~ ^[a-z_][a-z0-9_-]*$ ]] || { echo "real-mac: REAL_MAC_USER is a user name" >&2; exit 2; }
[[ "$port" =~ ^[0-9]+$ ]] || { echo "real-mac: REAL_MAC_PORT is a number" >&2; exit 2; }

results_root="$root/out/real-mac-results"
session_file="$results_root/session-date"
if [ -n "$date_arg" ]; then
    session="$date_arg"
elif [ -f "$session_file" ]; then
    session=$(cat "$session_file")
else
    session=$(date +%F)
fi
[[ "$session" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}[a-z]?$ ]] || { echo "real-mac: the date is YYYY-MM-DD, with a letter after it for another run that day" >&2; exit 2; }
results="$results_root/$session"

# On the Mac, relative to its home (SSH starts there) and, for jobs, to ~/oni-real-mac/src.
base=oni-real-mac
on_mac="$base/src/scripts/real-mac/on-mac.sh"
mac_results="$base/results/$session"
APP=../game/player/OxygenNotIncluded.app
PLAYER=../host/OniMoono
DRIVER=out/bin/E2eDriver/release
PROBE=out/bin/PerfProbe/release
STEAM=out/steamstub-dlc/libsteam_api.dylib
HELPER=../tools/macinput
FIXTURES=tests/e2e/fixtures
COMMON=(--app "$APP" --steam "$STEAM" --player "$PLAYER" --driver "$DRIVER" --probe "$PROBE" --helper "$HELPER")

ctl_dir="${XDG_RUNTIME_DIR:-/tmp}/real-mac-$UID"
ssh_opts=(-p "$port" -o ServerAliveInterval=30 -o ServerAliveCountMax=6 -o StrictHostKeyChecking=accept-new
          -o ControlMaster=auto -o "ControlPath=$ctl_dir/%C" -o ControlPersist=15m)
[ -n "${REAL_MAC_KEY:-}" ] && ssh_opts+=(-i "$REAL_MAC_KEY")
target="$user@$host"

say() { echo "real-mac: $*"; }
show() { { printf '+'; printf ' %q' "$@"; echo; } >&2; }
# run CMD...: CMD, or with --dry-run its line.
run() { if [ $dry = 1 ]; then show "$@"; else "$@"; fi; }
# mac CMD-STRING: one shell command line on the Mac.
mac() { run ssh "${ssh_opts[@]}" "$target" "$1"; }
mac_tty() { run ssh -t "${ssh_opts[@]}" "$target" "$1"; }
q() { printf '%q ' "$@"; }

if [ $dry = 0 ]; then mkdir -p "$ctl_dir"; chmod 700 "$ctl_dir"; fi

# job NAME CMD...: CMD as a job in the Mac's GUI session, followed until it ends, then fetched.
job() {
    local name=$1
    shift
    local dir="\$HOME/$mac_results/$name"
    mac "bash $on_mac job $name $dir -- $(q "$@")"
    follow "$name"
}

follow() {
    local name=$1 status=0
    mac "bash $on_mac follow $name \$HOME/$mac_results/$name" || status=$?
    fetch "$name"
    return $status
}

# fetch PART: the part's folder back here, without the saves, dumps, homes and game copies left
# on the Mac, then summarized.
fetch() {
    local name=$1
    run mkdir -p "$results/$name"
    run rsync -a -e "ssh $(q "${ssh_opts[@]}")" --exclude '*.sav' --exclude '*.dmp' --exclude '*.core' --exclude '*-home/' \
        --exclude 'soak-home/' --exclude '*.trace/' --exclude 'saves/' "$target:$mac_results/$name/" "$results/$name/"
    if [ $dry = 0 ] && [ -f "$results/$name/report.json" ]; then
        python3 -I "$here/results.py" summary "$results/$name" || true
    fi
}

push_source() {
    local stage commit
    commit=$(git -C "$root" rev-parse --short=12 HEAD)
    say "copying HEAD ($commit) to the Mac"
    if [ $dry = 1 ]; then
        show git -C "$root" archive HEAD
        show rsync -a --delete --exclude /out/ --exclude '/tests/e2e/fixtures/*.sav' STAGE/ "$target:$base/src/"
        return
    fi
    stage=$(mktemp -d)
    git -C "$root" archive HEAD | tar -x -C "$stage"
    echo "$commit" > "$stage/.commit"
    mac "mkdir -p $base/src"
    rsync -a --delete --exclude /out/ --exclude '/tests/e2e/fixtures/*.sav' -e "ssh $(q "${ssh_opts[@]}")" "$stage/" "$target:$base/src/"
    rm -rf "$stage"
}

# The private content: fetched here with the user's gh login, then copied over (rsync), or fetched
# on the Mac with a token piped through SSH's standard input (token), never written to disk there.
content() {
    local mode=$1
    if [ "$mode" = rsync ]; then
        run python3 -I "$here/content.py" fetch "$cache"
        run rsync -a --partial --info=progress2 -e "ssh $(q "${ssh_opts[@]}")" "$cache/" "$target:$base/content/"
        return
    fi
    say "token mode: paste a GitHub token that can read tigin-backwards/oni-moono-refs (a fine-grained one, Contents read-only, that repository only, expiring tomorrow); it goes to the Mac's fetch on standard input and is never stored"
    local token=""
    [ $dry = 1 ] || { read -rs -p "token: " token < /dev/tty; echo; }
    local fetch_cmd
    fetch_cmd="source $base/env.sh && cd $base/src && brew install -q gh zstd > /dev/null && IFS= read -r GH_TOKEN && export GH_TOKEN && mkdir -p ../content/fixtures \
&& \$PY -I scripts/fetch-game-refs.py ../content/refs --reuse && rm -rf ../game && \$PY -I scripts/fetch-game-content.py player ../game/player \
&& \$PY -I scripts/fetch-game-content.py banks ../game/banks && \$PY -I scripts/fetch-game-content.py game ../game/game --platform macos \
&& \$PY -I scripts/fetch-game-content.py saves early-base 2minnow U57 && cp tests/e2e/fixtures/{early-base,2minnow,U57}.sav ../content/fixtures/"
    if [ $dry = 1 ]; then
        show ssh "${ssh_opts[@]}" "$target" "$fetch_cmd" "<<< <token>"
    else
        # shellcheck disable=SC2029  # the command line is the Mac's, written here on purpose
        printf '%s\n' "$token" | ssh "${ssh_opts[@]}" "$target" "$fetch_cmd"
        token=""
    fi
}

grant_sudo() {
    say "passwordless sudo for the lease: the Mac's sudo asks for $user's password (Scaleway's console shows it) once"
    mac_tty "sudo -n true 2>/dev/null || sudo /bin/sh -c 'umask 337; f=/etc/sudoers.d/oni-real-mac; echo \"$user ALL=(ALL) NOPASSWD: ALL\" > \$f.tmp && visudo -cf \$f.tmp > /dev/null && mv \$f.tmp \$f'"
}

autologin() {
    say "auto-login: sysadminctl asks for $user's password at its own prompt on the Mac; macOS keeps it in /etc/kcpassword until wipe"
    mac_tty "sudo -n sysadminctl -autologin set -userName $user -password -"
    say "auto-login takes effect at the next start: reboot now with: $0 shell, then sudo reboot (wait 3 minutes)"
}

prepare() {
    local fetch_mode=rsync build=1 auto=0
    while [ $# -gt 0 ]; do
        case "$1" in
            --autologin) auto=1 ;;
            --fetch) fetch_mode=$2; shift ;;
            --no-build) build=0 ;;
            *) echo "real-mac: prepare: unknown option $1" >&2; exit 2 ;;
        esac
        shift
    done
    [ "$fetch_mode" = rsync ] || [ "$fetch_mode" = token ] || { echo "real-mac: --fetch rsync|token" >&2; exit 2; }
    run mkdir -p "$results/prepare"
    [ $dry = 1 ] || echo "$session" > "$session_file"
    mac "sw_vers; uname -m; echo console user: \$(stat -f%Su /dev/console)"
    grant_sudo
    [ $auto = 0 ] || autologin
    push_source
    mac "bash $on_mac setup" | run tee "$results/prepare/setup.txt"
    content "$fetch_mode"
    mac "bash $on_mac unpack"
    if [ $build = 1 ]; then
        mac "bash $on_mac build" | run tee "$results/prepare/build.txt"
    fi
    # The Japanese Language Pack for real-art, with SteamCMD and the mod gate on the Mac, as the
    # macos-real-art workflow fetches it (real-art skips Japanese without it).
    mac "bash $on_mac jpack" | run tee "$results/prepare/jpack.txt" || say "no Japanese Language Pack: real-art tries again, else skips Japanese"
    mac "source $base/env.sh && cd $base/src && \$PY -I scripts/real-mac/mac-runs.py machine --out \$HOME/$mac_results/prepare" | run tee "$results/prepare/machine.json"
    mac "bash $on_mac status" | run tee "$results/prepare/status.txt"
    mac "$base/tools/macinput <<< access" | run tee "$results/prepare/tcc.txt" || true
    say "ready. Console user must be $user for the drawn runs (status above); next: $0 auto"
}

saves_args() {
    local list=$1 names=() n found=()
    IFS=, read -r -a names <<< "$list"
    for n in "${names[@]}"; do found+=(--save "$FIXTURES/$n.sav"); done
    printf '%s\n' "${found[@]}"
}

part_perf() {
    local saves=2minnow,U57 extra=() display=1x name=perf
    while [ $# -gt 0 ]; do
        case "$1" in
            --saves) saves=$2; shift ;;
            --windows|--startup-launches|--size|--ours-env) extra+=("$1" "$2"); shift ;;
            --windowed|--frame-stats) extra+=("$1") ;;
            --players|--player) extra+=("$1" "$2"); shift ;;
            --display) display=$2; shift ;;
            --name) name=$2; shift ;;
            *) echo "real-mac: perf: unknown option $1" >&2; exit 2 ;;
        esac
        shift
    done
    case "$display" in 1x|2x) ;; *) echo "real-mac: perf: --display 2x|1x" >&2; exit 2 ;; esac
    local s=() status=0
    mapfile -t s < <(saves_args "$saves")
    if [ "$display" = 2x ]; then
        run mkdir -p "$results"
        mac "bash $on_mac retina-display create" | run tee "$results/$name-display.txt" || true
    fi
    job "$name" "\$PY" -I -u scripts/real-mac/mac-runs.py perf "${COMMON[@]}" "${s[@]}" --out "../results/$session/$name" "${extra[@]}" || status=$?
    [ "$display" = 2x ] && { mac "bash $on_mac retina-display remove" > /dev/null || true; }
    return $status
}

part_real_art() {
    local out="../results/$session/real-art" args=(--app "$APP" --steam "$STEAM" --driver "$DRIVER" --player "$PLAYER" --scratch-mac
        --quality 0 --content --save "$FIXTURES/early-base.sav" --ws out/ws)
    job real-art bash -c "set -u; s=0
\$PY -I -u scripts/mac-original.py run $(q "${args[@]}") --out $out --late-save $FIXTURES/2minnow.sav --stage captures || s=1
[ -d out/ws/928606476 ] || bash scripts/real-mac/on-mac.sh jpack || echo 'no Japanese Language Pack: mac-original.py skips Japanese'
for lang in zh ko ru ja; do
  \$PY -I -u scripts/mac-original.py run $(q "${args[@]}") --out $out --stage text --language \$lang --text-screens menu,colony || s=1
done
# Compare after the text stage, which captures the language screens again.
\$PY -I scripts/device-scenes-compare.py $out/original $out/ours --rgb --level 40 --fraction 0.06 | tee $out/captures-compare.txt || s=1
exit \$s"
}

part_profile() {
    local extra=() minutes=6 display=1x name=profile status=0
    while [ $# -gt 0 ]; do
        case "$1" in
            --xctrace|--xctrace-original|--no-sampled) extra+=("$1") ;;
            --size) extra+=("$1" "$2"); shift ;;
            --minutes) minutes=$2; shift ;;
            --display) display=$2; shift ;;
            --name) name=$2; shift ;;
            *) echo "real-mac: profile: unknown option $1" >&2; exit 2 ;;
        esac
        shift
    done
    case "$display" in 1x|2x) ;; *) echo "real-mac: profile: --display 2x|1x" >&2; exit 2 ;; esac
    if [ "$display" = 2x ]; then
        run mkdir -p "$results"
        mac "bash $on_mac retina-display create" | run tee "$results/$name-display.txt" || true
    fi
    job "$name" "\$PY" -I -u scripts/real-mac/mac-runs.py profile "${COMMON[@]}" --save "$FIXTURES/2minnow.sav" --minutes "$minutes" \
        --trace-tool ../tools/dotnet-trace --out "../results/$session/$name" "${extra[@]}" || status=$?
    [ "$display" = 2x ] && { mac "bash $on_mac retina-display remove" > /dev/null || true; }
    return $status
}

part_qos() {
    job qos "\$PY" -I -u scripts/real-mac/mac-runs.py qos "${COMMON[@]}" --save "$FIXTURES/2minnow.sav" --minutes 12 --out "../results/$session/qos"
}

part_occlusion() {
    local out="../results/$session/occlusion"
    job occlusion bash -c "set -u; s=0
\$PY -I -u scripts/macos-input.py --helper $HELPER occlusion --player $PLAYER --game $APP --steam $STEAM --driver $DRIVER --out $out/checks || s=1
\$PY -I -u scripts/real-mac/mac-runs.py appnap $(q "${COMMON[@]}") --covered 120 --out $out || s=1
exit \$s"
}

part_retina() {
    local display=2x name=retina extra=()
    while [ $# -gt 0 ]; do
        case "$1" in
            --display) display=$2; shift ;;
            --players|--modes) extra+=("$1" "$2"); shift ;;
            *) echo "real-mac: retina: unknown option $1" >&2; exit 2 ;;
        esac
        shift
    done
    case "$display" in
        2x) ;;
        1x) name=retina-1x ;;
        *) echo "real-mac: retina: --display 2x|1x" >&2; exit 2 ;;
    esac
    run mkdir -p "$results"
    [ "$display" = 2x ] && { mac "bash $on_mac retina-display create" | run tee "$results/retina-display.txt" || true; }
    local status=0
    job "$name" "\$PY" -I -u scripts/real-mac/mac-runs.py retina "${COMMON[@]}" --out "../results/$session/$name" "${extra[@]}" || status=$?
    [ "$display" = 2x ] && { mac "bash $on_mac retina-display remove" > /dev/null || true; }
    return $status
}

part_fullscreen() {
    local extra=()
    while [ $# -gt 0 ]; do
        case "$1" in
            --players|--player) extra+=("$1" "$2"); shift ;;
            *) echo "real-mac: fullscreen: unknown option $1" >&2; exit 2 ;;
        esac
        shift
    done
    job fullscreen "\$PY" -I -u scripts/real-mac/mac-runs.py fullscreen "${COMMON[@]}" --out "../results/$session/fullscreen" "${extra[@]}"
}

part_placement() {
    local extra=()
    while [ $# -gt 0 ]; do
        case "$1" in
            --players|--player) extra+=("$1" "$2"); shift ;;
            *) echo "real-mac: placement: unknown option $1" >&2; exit 2 ;;
        esac
        shift
    done
    job placement "\$PY" -I -u scripts/real-mac/mac-runs.py placement "${COMMON[@]}" --out "../results/$session/placement" "${extra[@]}"
}

part_bundle() {
    job bundle bash scripts/real-mac/bundle.sh "../results/$session/bundle" "$@"
}

part_memory() {
    local save=2minnow minutes=20
    while [ $# -gt 0 ]; do
        case "$1" in
            --save) save=$2; shift ;;
            --minutes) minutes=$2; shift ;;
            *) echo "real-mac: memory: unknown option $1" >&2; exit 2 ;;
        esac
        shift
    done
    job memory "\$PY" -I -u scripts/real-mac/mac-runs.py memory "${COMMON[@]}" --save "$FIXTURES/$save.sav" --minutes "$minutes" --out "../results/$session/memory"
}

part_dumps() {
    local out="../results/$session/dumps" r
    r="scripts/real-mac/mac-runs.py dumps $(q "${COMMON[@]}") --out $out"
    job dumps bash -c "set -u
bash scripts/real-mac/on-mac.sh devtools off
\$PY -I -u $r --save $FIXTURES/2minnow.sav --label devtools-off-2minnow
bash scripts/real-mac/on-mac.sh devtools on
\$PY -I -u $r --save $FIXTURES/early-base.sav --label devtools-on-early-base
\$PY -I -u $r --save $FIXTURES/2minnow.sav --label devtools-on-2minnow
ls -l $out/*/ 2> /dev/null | grep -c '\\.dmp' || true"
}

part_wipe() {
    local force=0
    [ "${1:-}" = --force ] && force=1
    if [ $force = 0 ] && [ $dry = 0 ]; then
        if mac "pgrep -x steam_osx > /dev/null"; then
            echo "real-mac: Steam is running: sign out (Steam > Sign Out...) and quit it over VNC first, or pass --force" >&2
            exit 1
        fi
        local answer=""
        read -r -p "Signed out of Steam on the Mac (so its login token is revoked, not just deleted)? [y/N] " answer < /dev/tty
        [ "$answer" = y ] || { echo "real-mac: wipe stopped" >&2; exit 1; }
    fi
    run mkdir -p "$results/wipe"
    mac "bash $on_mac wipe" | run tee "$results/wipe/left.txt"
    say "the Mac is wiped; delete the server in Scaleway's console (this script never does)"
}

case "$part" in
    check) mac "bash $on_mac status 2>/dev/null || { sw_vers; echo 'not prepared yet'; }" ;;
    prepare) prepare "$@" ;;
    sync)
        push_source
        if [ "${1:-}" = --build ]; then mac "bash $on_mac build"; fi ;;
    jpack) mac "bash $on_mac jpack" ;;
    perf) part_perf "$@" ;;
    real-art) part_real_art ;;
    profile) part_profile "$@" ;;
    qos) part_qos ;;
    occlusion) part_occlusion ;;
    retina) part_retina "$@" ;;
    fullscreen) part_fullscreen "$@" ;;
    placement) part_placement "$@" ;;
    bundle) part_bundle "$@" ;;
    memory) part_memory "$@" ;;
    dumps) part_dumps ;;
    auto)
        failed=()
        flags=(--config "$config" --date "$session")
        [ $dry = 1 ] && flags+=(--dry-run)
        for p in perf real-art profile qos occlusion memory dumps retina; do
            say "== $p"
            "$0" "${flags[@]}" "$p" || failed+=("$p")
        done
        [ ${#failed[@]} -eq 0 ] || { say "failed: ${failed[*]} (results in $results)"; exit 1; } ;;
    attach) follow "${1:?attach PART}" ;;
    fetch) fetch "${1:?fetch PART}" ;;
    vnc) REAL_MAC_HOST=$host REAL_MAC_USER=$user REAL_MAC_PORT=$port REAL_MAC_KEY=${REAL_MAC_KEY:-} \
             run "$root/out/vnc-venv/bin/python" -I "$here/vnc.py" "$@" ;;
    shell) mac_tty "cd $base 2>/dev/null; exec \$SHELL -l" ;;
    wipe) part_wipe "$@" ;;
    *) echo "real-mac: unknown part $part (--help)" >&2; exit 2 ;;
esac
