# shellcheck shell=bash
# shellcheck disable=SC2154,SC2015,SC2034,SC2010  # root, game, pass, fail and the rest are check-native-crash.sh's; `TEST && pass || fail` is an if/else (pass always succeeds); platform is read by its functions
# The macOS cases of scripts/check-native-crash.sh, sourced by it on a Mac (the macos-native
# workflow): the debug player with our executable (scripts/build-native-host-mac.sh, copied over
# the apphost), each case headless in its own run home with standard error redirected. The record
# (ARCHITECTURE §7, "On macOS"): the fault line with the image's UUID, the stack, the end, the
# dump (a Mach-O core, MH_CORE, from createdump) with its crash report; fast fails (a trap),
# aborts, libmalloc's double free; hangs (the main run loop not taking events for 5 s) with their
# dumps; then the crash window offscreen (as Linux's checks) and live (shown, drawn, closed).
mplayer="$root/out/bin/OniMoono.Host/debug/OniMoono"
mtmp="$(mktemp -d)"
trap 'rm -rf "$mtmp"' EXIT
export ONI_UPDATE_RELEASES_URL=none
# mcore FILE: "core", or what the file is instead (a Mach-O core: magic feedfacf, file type 4).
mcore() {
    python3 -I -c 'import struct, sys
d = open(sys.argv[1], "rb").read(16)
print("core" if len(d) == 16 and struct.unpack_from("<I", d, 0)[0] == 0xfeedfacf and struct.unpack_from("<I", d, 12)[0] == 4 else "not a core: %s" % d[:16].hex())' "$1" 2> /dev/null || echo "unreadable"
}
if ! grep -q moono_crash_install "$mplayer" 2> /dev/null; then
    fail "mac: the debug player is the SDK's apphost (scripts/build-native-host-mac.sh not run)"
else
    # mrun CASE [ARGS...]: one headless player in its own run home (NAME: $name, else the case),
    # its standard error to a file; the log, the newest dump, crash report and hang dump.
    mrun() {
        local c=$1 home; shift
        home="$mtmp/${name:-$c}"
        mkdir -p "$home/log"
        mstatus=0
        within 240 "$mplayer" --game "$game" --run-home "$home" --log "$home/log/Player.log" --headless --frames 300 \
            --game-tweak none --splash none --test-native-crash "$c" "$@" > "$home.out" 2> "$home.err" < /dev/null || mstatus=$?
        mdir="$home/log"; log="$mdir/Player.log"
        dump=$(ls -t "$mdir"/crash-*.dmp 2> /dev/null | head -1) || true
        report=$(ls -t "$mdir"/crash-*.crashreport.json 2> /dev/null | head -1) || true
        hdump=$(ls -t "$mdir"/hang-*.dmp 2> /dev/null | head -1) || true
        # What the run wrote, for a failure's reading: the record and standard error's end.
        if [ -n "${MAC_CRASH_VERBOSE:-}" ]; then
            echo "---- mac $c (exit $mstatus)"; grep -E '\[engine\] (native crash|hang|test native|native crashes)' "$log" 2> /dev/null | cut -c1-400 | sed 's/^/    /'
            { grep -F '[crash-watch]' "$home.err"; tail -4 "$home.err"; } | cut -c1-300 | sed 's/^/    err: /'
        fi
    }
    mexit() { [ "$mstatus" -eq "$2" ] && pass "mac $1: exit $2" || fail "mac $1: exit $mstatus, not $2"; }
    mdumped() { # mdumped CASE: the dump line, a Mach-O core (createdump's, with its crash report, or the game's own)
        expect "mac $1: dump line" "$log" 'native crash dump: .*crash-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB\)'
        local what; what=$([ -n "$dump" ] && mcore "$dump") || true
        if [ "$what" = core ]; then pass "mac $1: dump a Mach-O core ($(du -k "$dump" | cut -f1) KB, $([ -n "$report" ] && echo "createdump's, with its crash report" || echo "the game's own"))"
        else fail "mac $1: dump ${dump:-none} (${what:-})"; fi
    }
    mcrashed() { # mcrashed CASE SIGNAL MEANING THREAD: the fault line, the stack, the end, the dump
        expect "mac $1: fault line" "$log" "native crash: $2 $3( \([^)]*\))? in [A-Za-z0-9_.+-]+\+0x[0-9A-F]+ \(uuid [0-9A-F-]+, [^)]+\) on thread [0-9]+$4"
        expect "mac $1: stack" "$log" 'native crash stack( \(frame pointers\))?: [A-Za-z0-9_.+-]+\+0x'
        expect "mac $1: end" "$log" "native crash: the process ended with $2"
        mdumped "$1"
    }
    # Below the minimum macOS (build-mac.sh's MOONO_MACOS_MIN), as a stand-in version: the message
    # on standard error and exit 1 before anything loads; the alert shown (closed by its timeout).
    # The executable itself is built for macOS 11.0, so that it starts there to say so.
    mkdir -p "$mtmp/old"
    ostatus=0
    ONI_MOONO_TEST_MACOS_VERSION=14.7.1 ONI_HOST_NO_DIALOG=1 within 30 "$mplayer" --game "$game" --run-home "$mtmp/old" --headless --frames 1 \
        > /dev/null 2> "$mtmp/old.err" < /dev/null || ostatus=$?
    [ "$ostatus" = 1 ] && grep -q 'Moono could not start: this version of macOS is too old: it needs macOS 15\.0 or later, and this Mac runs macOS 14\.7\.1' "$mtmp/old.err" \
        && pass "mac below the minimum: exit 1 with its message" || fail "mac below the minimum: exit $ostatus, $(head -c 300 "$mtmp/old.err")"
    [ ! -e "$mtmp/old/log" ] && pass "mac below the minimum: nothing started" || fail "mac below the minimum: the player went on"
    ostatus=0
    ONI_MOONO_TEST_MACOS_VERSION=14.7.1 ONI_HOST_NO_DIALOG=0 ONI_MOONO_TEST_ALERT_SECONDS=3 within 30 "$mplayer" --headless \
        > /dev/null 2> "$mtmp/old-alert.err" < /dev/null || ostatus=$?
    grep -q '^\[OniMoono\] alert: shown' "$mtmp/old-alert.err" && [ "$ostatus" = 1 ] && pass "mac below the minimum: the alert shown" \
        || fail "mac below the minimum: alert: exit $ostatus, $(head -c 300 "$mtmp/old-alert.err")"
    ostatus=0
    mkdir -p "$mtmp/new/log"
    ONI_MOONO_TEST_MACOS_VERSION=15.0 ONI_HOST_NO_DIALOG=1 within 240 "$mplayer" --game "$game" --run-home "$mtmp/new" --log "$mtmp/new/log/Player.log" \
        --headless --frames 300 --game-tweak none --splash none --test-native-crash managed-null > /dev/null 2> "$mtmp/new.err" < /dev/null || ostatus=$?
    [ "$ostatus" = 0 ] && [ -s "$mtmp/new/log/Player.log" ] && pass "mac at the minimum (15.0): starts and ends with 0" \
        || fail "mac at the minimum (15.0): exit $ostatus, $(head -c 300 "$mtmp/new.err")"
    minos=$(otool -l "$mplayer" | awk '/LC_BUILD_VERSION/ { b = 1 } b && $1 == "minos" { print $2; exit }')
    [ "$minos" = 11.0 ] && pass "mac: the executable is built for macOS 11.0" || fail "mac: the executable is built for macOS ${minos:-?}"
    mrun managed-null; mexit managed-null 0
    expect "mac managed-null: caught" "$log" 'test native crash: the null reference was caught'
    refuse "mac managed-null: no crash line" "$log" '\[engine\] native crash:'
    expect "mac: the start-up line" "$log" 'native crashes: recorded in this log by a watcher process, with a dump beside it'
    mrun main; mexit main 139; mcrashed main SIGSEGV 'invalid memory access' ' \(main\)'
    expect "mac main: in libSystem's strlen, reading" "$log" 'native crash: SIGSEGV invalid memory access \((address not mapped|no access), reading 0x[01]\) in libsystem_[a-z]+\.dylib\+0x'
    if [ -n "$report" ]; then expect "mac main: managed frames from the crash report" "$log" 'native crash: managed: +at OniMoono\.TestHooks\.NativeCrashTest\.Fault'
    else echo "mac main: no crash report (createdump may not read the game here), so no managed frames"; fi
    refuse "mac main: no home path (hidden as ~)" "$log" "$HOME/"
    # The core is one lldb reads: the crashed thread first, in libSystem's strlen, the images from
    # their files.
    if [ -n "$dump" ] && command -v lldb > /dev/null; then
        within 180 lldb --batch --core "$dump" -o 'thread list' -o 'bt 6' -o 'image list -b' > "$mtmp/lldb.txt" 2>&1 || true
        if grep -q 'frame #0: .*libsystem_platform\.dylib' "$mtmp/lldb.txt" && grep -q 'OniMoono' "$mtmp/lldb.txt"; then
            pass "mac main: lldb reads the core ($(grep -c '^  thread #' "$mtmp/lldb.txt") threads, $(grep -cE '^\[ *[0-9]+\]' "$mtmp/lldb.txt") images)"
        else fail "mac main: lldb on the core: $(head -c 600 "$mtmp/lldb.txt" | tr '\n' ' ')"; fi
    fi
    # createdump is not used unless ONI_MOONO_CRASH_CREATEDUMP=1 asks for it (crash_mac.c): on a
    # real Mac it never finished, and it may raise a password prompt. By default no createdump
    # starts and the dump is the game's own core. Asked for, the watcher first evaluates its access
    # with no interaction allowed (createdump_may_read): refused, still no createdump; granted
    # (the runner), createdump starts (it then waits until the watcher ends it, there as on a
    # real Mac, and the game's own core is written).
    name=default ONI_MOONO_CRASH_DEBUG=1 mrun main; mexit "main (createdump not asked for)" 139
    spawned=$(grep -cE '^\[crash-watch\] createdump [0-9]+ ' "$mtmp/default.err") || true
    grep -q "^\[crash-watch\] createdump is not used on macOS" "$mtmp/default.err" && [ "$spawned" = 0 ] \
        && pass "mac: createdump not used by default" || fail "mac: createdump by default: started $spawned time(s)"
    mdumped "main (the game's own core)"
    [ -z "$report" ] && pass "mac: the game's own core by default, no crash report" || fail "mac: a crash report $report by default"
    name=access ONI_MOONO_CRASH_DEBUG=1 ONI_MOONO_CRASH_CREATEDUMP=1 mrun main; mexit "main (createdump asked for)" 139
    access=$(sed -n "s/^\[crash-watch\] createdump's access to the game (system\.privilege\.taskport, no interaction): \(-\{0,1\}[0-9]\{1,\}\)$/\1/p" "$mtmp/access.err" | head -1)
    spawned=$(grep -cE '^\[crash-watch\] createdump [0-9]+ ' "$mtmp/access.err") || true
    if [ -z "$access" ]; then fail "mac createdump's access: not asked before the dump"
    elif [ "$access" = 0 ]; then [ "$spawned" -ge 1 ] && pass "mac createdump's access: granted, createdump ran" || fail "mac createdump's access: granted, but createdump did not run"
    else
        [ "$spawned" = 0 ] && pass "mac createdump's access: refused ($access), createdump not started" || fail "mac createdump's access: refused ($access), but createdump started $spawned time(s)"
        mdumped "main (createdump refused)"
    fi
    mrun worker; mexit worker 139; mcrashed worker SIGSEGV 'invalid memory access' ' "Test worker"'
    mrun thread; mexit thread 139; mcrashed thread SIGSEGV 'invalid memory access' '$'
    expect "mac thread: in the launcher, writing" "$log" 'native crash: SIGSEGV invalid memory access \((address not mapped|no access), writing 0x0\) in OniMoono\+0x'
    mrun stack-overflow; mcrashed stack-overflow 'SIG(SEGV|BUS)' '(invalid memory access|bus error)' '$'
    expect "mac stack-overflow: the recursion counted" "$log" 'native crash stack( \(frame pointers\))?: .*\(x[0-9]{2,}\)'
    mrun main-stack-overflow
    [ "$mstatus" -eq 134 ] || [ "$mstatus" -eq 139 ] || [ "$mstatus" -eq 138 ] && pass "mac main-stack-overflow: exit $mstatus" || fail "mac main-stack-overflow: exit $mstatus"
    expect "mac main-stack-overflow: end" "$log" 'native crash: the process ended with SIG(ABRT|SEGV|BUS)'; mdumped main-stack-overflow
    mrun abort; mexit abort 134; mcrashed abort SIGABRT abort ' \(main\)'
    mrun heap; mexit heap 134; mcrashed heap SIGABRT abort ' \(main\)'
    expect "mac heap: libmalloc's reason" "$log" 'native crash: reason \(libsystem_malloc\.dylib\): .*(pointer being freed was not allocated|double free|freed)'
    mrun fastfail; mexit fastfail 133; mcrashed fastfail SIGTRAP 'trap \(a fast fail\)' ' \(main\)'
    expect "mac fastfail: in the launcher" "$log" 'native crash: SIGTRAP trap \(a fast fail\) in OniMoono\+0x'
    mrun failfast; mexit failfast 134
    expect "mac failfast: runtime text" "$log" 'native crash: runtime: Process terminated\.'
    expect "mac failfast: end" "$log" 'native crash: the process ended with SIGABRT'; mdumped failfast
    mrun exit; mexit exit 3
    expect "mac exit: end" "$log" "native crash: the process ended with 3 without the player's own exit"
    [ -z "$dump" ] && pass "mac exit: no dump" || fail "mac exit: a dump"
    mrun kill9; mexit kill9 137
    expect "mac kill9: end" "$log" 'native crash: the process ended with SIGKILL \(killed\); from outside'
    # A test run's ONI_HOST_NO_DIALOG=1 keeps the window out even with --crash-dialog on: the
    # watcher records the crash and ends with the game's code (an open window would hold it).
    ONI_HOST_NO_DIALOG=1 name=no-dialog mrun abort --crash-dialog on; mexit "abort with ONI_HOST_NO_DIALOG=1" 134
    expect "mac ONI_HOST_NO_DIALOG=1: the crash recorded" "$log" 'native crash: the process ended with SIGABRT'
    refuse "mac ONI_HOST_NO_DIALOG=1: no crash window" "$mtmp/no-dialog.err" 'crash window'
    # --crash-dumps off: the crash report alone; full: with the heap, many times the normal size.
    small=$(du -k "$(ls "$mtmp"/main/log/crash-*.dmp | head -1)" | cut -f1)
    name=off mrun main --crash-dumps off; mexit "main --crash-dumps off" 139
    [ -z "$dump" ] && pass "mac --crash-dumps off: no dump (createdump's crash report: ${report:-none})" || fail "mac --crash-dumps off: dump ${dump:-none}"
    name=full mrun main --crash-dumps full; mexit "main --crash-dumps full" 139
    full=$(du -k "$dump" 2> /dev/null | cut -f1)
    [ "${full:-0}" -gt $(( ${small:-0} * 3 / 2 )) ] && pass "mac --crash-dumps full: the heap in the dump ($full KB, $small KB without)" \
        || fail "mac --crash-dumps full: $full KB, not much more than the $small KB without"
    # The two newest dumps kept, with their crash reports, beside files not named as ours.
    pdir="$mtmp/prune/log"; mkdir -p "$pdir"
    echo old > "$pdir/crash-20200101-000000.dmp"; echo old > "$pdir/crash-20200101-000000.dmp.crashreport.json"
    echo other > "$pdir/crash-old.dmp"; mkdir -p "$pdir/crash-20200102-000000.dmp"
    for d in 01 02 03; do echo old > "$pdir/hang-202001$d-000000.dmp"; done
    for c in main worker abort; do name=prune mrun $c; sleep 1; done
    # (names only: ls -p marks folders)
    left=$(ls -p "$pdir" | grep -cE '^crash-[0-9]{8}-[0-9]{6}\.dmp$') || true
    reports=$(ls -p "$pdir" | grep -cE '^crash-[0-9]{8}-[0-9]{6}\.dmp\.crashreport\.json$') || true
    [ "$left" = 2 ] && { [ "$reports" = 2 ] || [ "$reports" = 0 ]; } && [ ! -e "$pdir/crash-20200101-000000.dmp" ] && pass "mac prune: the two newest dumps and their reports kept" \
        || fail "mac prune: $(ls "$pdir" | tr '\n' ' ')"
    [ -f "$pdir/crash-old.dmp" ] && [ -d "$pdir/crash-20200102-000000.dmp" ] && pass "mac prune: other files and folders kept" || fail "mac prune: $(ls "$pdir" | tr '\n' ' ')"
    hangs_left() { ls -p "$pdir" | grep -E "^$1-[0-9]{8}-[0-9]{6}\.dmp$" | tr '\n' ' '; }
    [ "$(hangs_left hang)" = "hang-20200101-000000.dmp hang-20200102-000000.dmp hang-20200103-000000.dmp " ] \
        && pass "mac prune: crash dumps leave hang dumps" || fail "mac prune: hang dumps after crashes: $(hangs_left hang)"

    # Hangs: the test pumps the main run loop for 1 s, then stops taking events. The watcher
    # calls it hung after 5 s and writes one normal dump; `hang` is then ended with SIGKILL as
    # Force Quit ends it, and the record and window use the hang dump; `hang-recover` goes on
    # after 9 s, and the game logs the hang itself.
    mhang_dump() { # mhang_dump CASE: the hang dump is a Mach-O core
        local what; what=$([ -n "$hdump" ] && mcore "$hdump") || true
        [ "$what" = core ] && pass "mac $1: hang dump, a Mach-O core ($(du -k "$hdump" | cut -f1) KB)" || fail "mac $1: hang dump ${hdump:-none} (${what:-})"
    }
    mrun hang; mexit hang 137
    expect "mac hang: record" "$log" "native crash: the game stopped taking macOS's events [0-9]+ s before the end \(main thread [0-9]+, before the first frame\); a dump was written [0-9]+ s in \([0-9]+ KB; the game paused [0-9]+ ms for it\)"
    expect "mac hang: end" "$log" 'native crash: the process ended with SIGKILL \(killed\); Force Quit, or the system, ended it while it did not answer'
    expect "mac hang: dump line" "$log" 'native crash dump: .*hang-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB\)'
    [ -z "$dump" ] && pass "mac hang: no crash dump" || fail "mac hang: a crash dump"
    mhang_dump hang
    mrun hang-recover; mexit hang-recover 0
    expect "mac hang-recover: logged" "$log" "\[engine\] hang: the game did not take macOS's events for [0-9]+ s \(from [0-9]{2}:[0-9]{2}:[0-9]{2}, before the first frame\); a dump was written [0-9]+ s in: .*hang-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB; the game paused [0-9]+ ms for it\)"
    refuse "mac hang-recover: no crash record" "$log" '\[engine\] native crash:'
    mhang_dump hang-recover
    name=hang-off mrun hang --crash-dumps off
    expect "mac hang (dumps off): record" "$log" "native crash: the game stopped taking macOS's events [0-9]+ s before the end \(main thread [0-9]+, before the first frame\); no dump \(--crash-dumps off\)"
    refuse "mac hang (dumps off): no dump line" "$log" 'native crash dump:'
    [ -z "$hdump$dump" ] && pass "mac hang (dumps off): no dump" || fail "mac hang (dumps off): a dump"
    # A hang with a dump, the game taking its events again, then a SIGKILL 12 s later that no
    # episode explains: the record names the session's hang dump; pruning keeps it and the
    # newest older one.
    mkdir -p "$mtmp/hang-later/log"
    for d in 01 02; do echo old > "$mtmp/hang-later/log/hang-202001$d-000000.dmp"; done
    mrun hang-later; mexit hang-later 137
    refuse "mac hang-later: no episode in the record" "$log" "native crash: the game (stopped|did not) take"
    expect "mac hang-later: the session's hang dump named" "$log" "native crash: earlier hang dumps this session: [^,]*${hdump##*/} \([0-9]+ KB\)[[:space:]]*\$"
    refuse "mac hang-later: no older session's dump named" "$log" 'hang-2020'
    [ "$(cd "$mdir" && ls hang-*.dmp | tr '\n' ' ')" = "hang-20200102-000000.dmp ${hdump##*/} " ] \
        && pass "mac hang-later: the session's dump and the newest older one kept" || fail "mac hang-later: hang dumps left $(cd "$mdir" && ls hang-*.dmp | tr '\n' ' ')"
    mhang_dump hang-later
    # shellcheck disable=SC2009  # ps and grep [x], not pgrep, which could match this script
    left=$(ps -eo pid,args | grep -F "$mtmp/" | grep -v -e grep -e check-native-crash | awk '{print $1}' | xargs) || true
    [ -z "$left" ] && pass "mac: no game or watcher left running" || fail "mac: left running: $left"

    # The crash window offscreen, as Linux's (crash_window_linux.c through SDL's Cocoa backend).
    platform=mac
    mstage="$mtmp/window"; mkdir -p "$mstage"
    mrender() { within 60 "$mplayer" --crash-dialog-render "$@" 2> "${render_err:-/dev/null}" < /dev/null; }
    mrender "$mstage/dark.png" --theme dark --scale 1.5 --sample gpu --details-open && png_check "dark, 150%, details" "$mstage/dark.png" 660 100C0A 191512 1D1A17 30,78,162,162 \
        || fail "mac crash window: dark render"
    mrender "$mstage/light.png" --theme light --scale 1.25 --sample managed --language zh --reported && png_check "light, 125%, Chinese" "$mstage/light.png" 550 F7F4ED FFFCF6 F7F4ED \
        || fail "mac crash window: light render"
    for lang in $crash_languages; do
        mrender "$mstage/$lang.png" --theme dark --scale 1 --sample managed --language "$lang" --details-open \
            && png_check "dark, 100%, $lang, details" "$mstage/$lang.png" 440 100C0A 191512 1D1A17 || fail "mac crash window: $lang render"
        mrender "$mstage/blocked-$lang.png" --theme light --scale 1 --sample blocked --language "$lang" \
            && png_check "blocked file, light, $lang" "$mstage/blocked-$lang.png" 440 F7F4ED FFFCF6 F7F4ED 20,52,108,108 || fail "mac crash window: blocked $lang render"
    done
    # Each language in its own glyphs, not English for want of a font: the renders differ.
    distinct=$(cd "$mstage" && for lang in en $crash_languages; do [ -f "$lang.png" ] && shasum "$lang.png" | cut -d' ' -f1; done | sort -u | wc -l | tr -d ' ')
    [ "$distinct" -ge 7 ] && pass "mac crash window: the languages' renders all differ ($distinct)" || fail "mac crash window: only $distinct distinct language renders"
    mrender "$mstage/text.png" --theme dark --scale 1 --text-size 2.25 --sample managed --details-open && png_check "dark, 100%, text size 225%" "$mstage/text.png" 715 100C0A 191512 1D1A17 \
        || fail "mac crash window: text size render"
    zip_input "$mstage/zip-in"
    mrender "$mstage/zip.png" --zip "$mstage/crash.zip" --log "$mstage/zip-in/Player.log" --dump "$mstage/zip-in/crash-20261107-141502.dmp" \
        --url "$mstage/url.txt" --note "$(printf 'what I was doing %.0s' $(seq 600))" || fail "mac crash window: zip and link"
    zip_checks "$mstage" 'Crash: SIGSEGV (invalid memory access) in libnvidia-glcore.so.580.95.05' 'SIGSEGV (invalid memory access) in libnvidia-glcore.so.580.95.05'
    hang_dump_cases mrender "$mstage" "$mstage" /
    mrender "$mstage/blocked.png" --theme light --scale 1 --sample blocked --url "$mstage/blocked-url.txt" \
        && png_check "blocked file, light" "$mstage/blocked.png" 440 F7F4ED FFFCF6 F7F4ED 20,52,108,108 || fail "mac crash window: blocked render"
    link=$(cat "$mstage/blocked-url.txt" 2> /dev/null) || true
    [ "$link" = 'https://github.com/tigin-backwards/oni-moono#unsigned-releases' ] && pass "mac crash window: a blocked file's button opens the README, no issue" \
        || fail "mac crash window: a blocked file's link: ${link:-none}"
    upload_input "$mstage/up-in"
    upload_cases mrender "$mstage" "$mstage" /

    # Live: a crash with the window on (inactive: it takes no focus), at a known place in the dark
    # palette. Shown: the watcher became the window and stays; drawn: the screen there in the
    # palette's colors (screencapture, when the runner lets it read the screen); then SIGTERM
    # closes it (SDL's quit) and the watcher ends with the game's status.
    mkdir -p "$mstage/live" "$mstage/home/Downloads"
    gstatus=0
    HOME="$mstage/home" ONI_MOONO_CRASH_DIALOG=inactive ONI_MOONO_CRASH_THEME=dark ONI_MOONO_CRASH_WINDOW_AT=120,120 ONI_MOONO_CRASH_OPEN="$mstage/opened.txt" \
        ONI_MOONO_TEST_SAVE="$mstage/up-in/Moo Colony (2).sav" \
        "$mplayer" --game "$game" --run-home "$mstage/live" --log "$mstage/live/Player.log" --headless --frames 300 --game-tweak none --splash none \
        --test-native-crash main > /dev/null 2> "$mstage/live.err" < /dev/null & gpid=$!
    shown=no
    for _ in $(seq 300); do
        sleep 0.1
        # shellcheck disable=SC2009
        if ps -o args= -p "$gpid" 2> /dev/null | grep -q -- '--crash-window'; then shown=yes; break; fi
        kill -0 "$gpid" 2> /dev/null || break
    done
    [ "$shown" = yes ] && pass "mac crash window live: the watcher shows the window" || fail "mac crash window live: no window ($(tail -3 "$mstage/live.err" | tr '\n' ' '))"
    sleep 4
    kill -0 "$gpid" 2> /dev/null && pass "mac crash window live: still open after 4 s" || fail "mac crash window live: it closed by itself ($(tail -3 "$mstage/live.err" | tr '\n' ' '))"
    refuse "mac crash window live: SDL opened it" "$mstage/live.err" 'the crash window (could not open|needs SDL)'
    if screencapture -x -R 120,120,440,200 "$mstage/live.png" 2> /dev/null && [ -s "$mstage/live.png" ]; then
        colors=$(python3 -I - "$mstage/live.png" <<'PY'
import struct, sys, zlib
d = open(sys.argv[1], 'rb').read(); at, idat = 8, b''
while at < len(d):
    n, kind = struct.unpack_from('>I4s', d, at)
    if kind == b'IHDR': w, h, depth, ctype = struct.unpack_from('>IIBB', d, at + 8)
    if kind == b'IDAT': idat += d[at + 8:at + 8 + n]
    at += 12 + n
bpp = {6: 4, 2: 3}[ctype]; raw = zlib.decompress(idat); stride = w * bpp; prev = bytearray(stride); seen = set()
for y in range(h):
    f, line = raw[y * (stride + 1)], bytearray(raw[y * (stride + 1) + 1:(y + 1) * (stride + 1)])
    for i in range(stride):
        a = line[i - bpp] if i >= bpp else 0; b = prev[i]; c = prev[i - bpp] if i >= bpp else 0
        p = a + b - c; pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
        line[i] = (line[i] + (0, a, b, (a + b) // 2, a if pa <= pb and pa <= pc else b if pb <= pc else c)[f]) & 255
    prev = line
    for x in range(0, w, 4): seen.add('%02X%02X%02X' % tuple(line[x * bpp:x * bpp + 3]))
print('yes' if seen & {'191512', '100C0A', '1D1A17'} else 'no (%d colors)' % len(seen))
PY
)
        [ "$colors" = yes ] && pass "mac crash window live: drawn in the dark palette" || fail "mac crash window live: not seen on the screen: $colors"
    else echo "mac crash window live: no screen capture here (screencapture refused), not checked"; fi
    kill -TERM "$gpid" 2> /dev/null || true
    for _ in $(seq 100); do kill -0 "$gpid" 2> /dev/null || break; sleep 0.1; done
    kill -0 "$gpid" 2> /dev/null && { fail "mac crash window live: SIGTERM did not close it"; kill -KILL "$gpid"; }
    wait "$gpid" || gstatus=$?
    [ "$gstatus" -eq 139 ] && pass "mac crash window live: the watcher ends with the game's 139" || fail "mac crash window live: exit $gstatus"
fi
# MAC_CRASH_KEEP=DIR: the window's renders kept there (drawn from samples, no game content).
if [ -n "${MAC_CRASH_KEEP:-}" ] && [ -d "${mstage:-}" ]; then mkdir -p "$MAC_CRASH_KEEP"; cp "$mstage"/*.png "$MAC_CRASH_KEEP/" 2> /dev/null || true; fi
