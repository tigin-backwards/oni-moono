#!/usr/bin/env bash
# The native crash records (ARCHITECTURE §7, "Native crashes"): the player started with
# --test-native-crash WHERE for each kind of crash, its Player.log checked for the crash lines and
# its dump for the fault. Windows when out/win/host (scripts/build-windows.sh) and Windows are
# here: each case crashes before the window opens, so nothing shows on screen and nothing plays,
# started as Steam starts it (no standard streams), in its own run home under %TEMP%; but the
# `thread`, `thread-async` and `sim` cases after a save has loaded, windowed on the second monitor
# without the focus, silent, with the offline Steam double. Linux with
# the debug player's own executable (out/native/linux/OniMoono, scripts/build-native-host-linux.sh,
# copied over the apphost by the build): each case in its own run home, standard error
# redirected, headless; under the SDK's apphost only the runtime's own dump recipe. Both check
# the crash window: no case leaves one open (a run with --run-home shows none), and its drawing
# (--crash-dialog-render, nothing shown), zip and issue link are checked offscreen; on Linux
# also live under Xvfb, driven by key presses (XTest) and through AT-SPI (libatspi). The zip's
# upload (crash_upload.c) goes to a stub on 127.0.0.1 only, never to onimaxxing:
# ONI_MOONO_CRASH_UPLOAD=off for every player here.
# On macOS (the macos-native workflow) the Mac cases: the debug player with our executable
# (scripts/build-native-host-mac.sh), the same crashes, fast fails and hangs, and the crash
# window offscreen and live.
#   scripts/check-native-crash.sh [linux|windows|both|mac] (mac, the default on macOS)
# SC2015: `TEST && pass || fail` is an if/else here, as pass always succeeds.
# shellcheck disable=SC2015
set -euo pipefail
source "$(dirname "$0")/env.sh"
[ -n "${ONI_CONTAINED:-}" ] || [ "$(uname -s)" = Darwin ] || exec "$root/scripts/contain.sh" "$0" "$@"
if [ "$(uname -s)" = Darwin ]; then which="${1:-mac}"; else which="${1:-both}"; fi
ok=0; bad=0
# No upload from any player or window here; the renders that post turn it on for the stub.
export ONI_MOONO_CRASH_UPLOAD=off
export WSLENV="${WSLENV:+$WSLENV:}ONI_MOONO_CRASH_UPLOAD:ONI_MOONO_CRASH_UPLOAD_URL:ONI_MOONO_CRASH_UPLOAD_TIMEOUT"
pass() { echo "ok   $1"; ok=$((ok + 1)); }
fail() { echo "FAIL $1"; bad=$((bad + 1)); }
# A command that ends the script (set -e) says so, with its line, rather than stopping silently.
set -E; err=0
trap 'err=$?; [ "${BASHPID:-$$}" != "$$" ] || [[ $- != *e* ]] || { echo "FAIL line $LINENO: $BASH_COMMAND: exit $err (the check stops here)"; echo "check-native-crash: $ok ok, $((bad + 1)) failed"; }' ERR
now_ms() { python3 -I -c 'import time; print(int(time.time() * 1000))'; }
file_size() { wc -c < "$1" | tr -d ' '; }
# within SECONDS CMD...: CMD, ended after SECONDS (coreutils' timeout, which macOS lacks).
within() { perl -e 'alarm shift; exec @ARGV or exit 127' "$@"; }
expect() { # expect NAME FILE REGEX: a line of FILE matches
    if grep -Eq -- "$3" "$2"; then pass "$1"; else fail "$1: no line matching $3"; fi
}
refuse() { # refuse NAME FILE REGEX: no line of FILE matches
    if grep -Eq -- "$3" "$2"; then fail "$1: $(grep -Em1 -- "$3" "$2")"; else pass "$1"; fi
}

# The minidump's exception stream (MINIDUMP_EXCEPTION_STREAM, type 6): its code, or "none".
dump_exception() {
    python3 -I - "$1" <<'PY'
import struct, sys
d = open(sys.argv[1], 'rb').read()
if d[:4] != b'MDMP': print('not a minidump'); sys.exit()
count, rva = struct.unpack_from('<II', d, 8)
for i in range(count):
    kind, size, at = struct.unpack_from('<III', d, rva + 12 * i)
    if kind == 6:
        print('0x%08X' % struct.unpack_from('<I', d, at + 8)[0]); sys.exit()
print('none')
PY
}

# The minidump's exception stream as "CODE thread TID address ADDRESS" (the fault's second
# parameter, the address an access violation touched), "context at the fault" when the stream's
# context has the record's address as its instruction pointer; or "none".
dump_fault() {
    python3 -I - "$1" <<'PY'
import struct, sys
d = open(sys.argv[1], 'rb').read()
if d[:4] != b'MDMP': print('not a minidump'); sys.exit()
count, rva = struct.unpack_from('<II', d, 8)
for i in range(count):
    kind, size, at = struct.unpack_from('<III', d, rva + 12 * i)
    if kind == 6:
        thread, code = struct.unpack_from('<I4xI', d, at)
        where, params = struct.unpack_from('<QI', d, at + 24)
        touched = struct.unpack_from('<Q', d, at + 48)[0] if params >= 2 else 0
        csize, crva = struct.unpack_from('<II', d, at + 160)
        rip = struct.unpack_from('<Q', d, crva + 0xF8)[0] if csize >= 0x100 else None
        print('0x%08X thread %d address 0x%X%s' % (code, thread, touched, ', context at the fault' if rip == where else ', context elsewhere'))
        sys.exit()
print('none')
PY
}

# The minidump's comment stream (CommentStreamW, type 11), or "none".
dump_comment() {
    python3 -I - "$1" <<'PY'
import struct, sys
d = open(sys.argv[1], 'rb').read()
if d[:4] != b'MDMP': print('not a minidump'); sys.exit()
count, rva = struct.unpack_from('<II', d, 8)
for i in range(count):
    kind, size, at = struct.unpack_from('<III', d, rva + 12 * i)
    if kind == 11: print(d[at:at + size].decode('utf-16-le').rstrip('\0')); break
else: print('none')
PY
}

# A heap failure's dump (0xC0000374): its memory holds ntdll's record of the failure, which the
# exception's first parameter points at, and the damaged block the record names (its fourth
# word): "record and block", else what is missing.
dump_heap_record() {
    python3 -I - "$1" <<'PY'
import struct, sys
d = open(sys.argv[1], 'rb').read()
u32 = lambda o: struct.unpack_from('<I', d, o)[0]
u64 = lambda o: struct.unpack_from('<Q', d, o)[0]
streams = {}
for i in range(u32(8)):
    kind, size, at = struct.unpack_from('<III', d, u32(12) + 12 * i)
    streams.setdefault(kind, at)
mem = [(u64(streams[5] + 4 + 16 * i), u32(streams[5] + 12 + 16 * i), u32(streams[5] + 16 + 16 * i)) for i in range(u32(streams[5]))] if 5 in streams else []
def at(a):
    return next((r + a - s for s, z, r in mem if s <= a and a + 8 <= s + z), None)
record = at(u64(streams[6] + 40)) if 6 in streams else None
if record is None: print('no record'); sys.exit()
print('record and block' if at(u64(record + 24)) is not None else 'record without the block')
PY
}

# A small dump holds coreclr.dll's writable sections whole (.data with its zero-filled tail: the
# runtime's statics, the server GC's join state among them, #174): "coreclr data N KB in K
# sections", else what is missing. The sections' layout from the module's file (its path in the
# dump's module list, through wslpath).
dump_runtime_data() { # dump_runtime_data DUMP [CORECLR...]
    python3 -I - "$@" <<'PY'
import glob, struct, subprocess, sys
d = open(sys.argv[1], 'rb').read()
if d[:4] != b'MDMP': print('not a minidump'); sys.exit()
u32 = lambda o: struct.unpack_from('<I', d, o)[0]
u64 = lambda o: struct.unpack_from('<Q', d, o)[0]
streams = {}
for i in range(u32(8)):
    kind, size, at = struct.unpack_from('<III', d, u32(12) + 12 * i)
    streams.setdefault(kind, at)
if 4 not in streams or 5 not in streams: print('no module or memory list'); sys.exit()
base = path = None
for i in range(u32(streams[4])):
    m = streams[4] + 4 + 108 * i
    name = d[u32(m + 20) + 4:u32(m + 20) + 4 + u32(u32(m + 20))].decode('utf-16-le')
    if name.lower() == 'coreclr.dll' or name.lower().endswith('\\coreclr.dll'): base, path, stamp = u64(m), name, u32(m + 16)
if base is None: print('no coreclr.dll module'); sys.exit()
if '\\' in path: pe = open(subprocess.run(['wslpath', '-u', path], capture_output=True, text=True, check=True).stdout.strip(), 'rb').read()
else:
    # A triage dump names modules without their folders: the coreclr.dll here whose header
    # has the module's time stamp (the player's own, or an installed runtime's).
    pe = None
    for f in sys.argv[2:] + sorted(glob.glob('/mnt/c/Program Files/dotnet/shared/Microsoft.NETCore.App/*/coreclr.dll')):
        try: b = open(f, 'rb').read()
        except OSError: continue
        if struct.unpack_from('<I', b, struct.unpack_from('<I', b, 0x3C)[0] + 8)[0] == stamp: pe = b; break
    if pe is None: print('no coreclr.dll with the module\'s time stamp'); sys.exit()
nt = struct.unpack_from('<I', pe, 0x3C)[0]
count, optional = struct.unpack_from('<H12xH', pe, nt + 6)
mem = sorted((u64(streams[5] + 4 + 16 * i), u32(streams[5] + 12 + 16 * i)) for i in range(u32(streams[5])))
def held(a, end):
    for s, z in mem:
        if s <= a < s + z: a = s + z
    return a >= end
total = sections = 0
for i in range(count):
    sh = nt + 24 + optional + 40 * i
    vsize, va, raw = struct.unpack_from('<III', pe, sh + 8)
    if not struct.unpack_from('<I', pe, sh + 36)[0] & 0x80000000: continue
    size = vsize or raw
    if not held(base + va, base + va + size): print('missing %s (0x%X, %d bytes)' % (pe[sh:sh + 8].rstrip(b'\0').decode(), base + va, size)); sys.exit()
    total += size; sections += 1
print('coreclr data %d KB in %d sections' % ((total + 1023) // 1024, sections) if sections else 'no writable section')
PY
}

# The dump's handles (HandleDataStream, type 12) with their types and an event's state (#174,
# oni-moono-crashes#23: a GC join waiting on an event its restart had set): "N handles (T with
# a type), K events (E with their state)", else what is missing. Some have no type: dbghelp
# could not open them (access 0, no counts): 90 at start-up, 250 after a save has loaded.
dump_handles() {
    python3 -I - "$1" <<'PY'
import struct, sys
d = open(sys.argv[1], 'rb').read()
if d[:4] != b'MDMP': print('not a minidump'); sys.exit()
u32 = lambda o: struct.unpack_from('<I', d, o)[0]
streams = {}
for i in range(u32(8)):
    kind, size, at = struct.unpack_from('<III', d, u32(12) + 12 * i)
    streams.setdefault(kind, at)
if 12 not in streams: print('no handle data'); sys.exit()
h = streams[12]
header, each, count = struct.unpack_from('<III', d, h)
text = lambda rva: d[rva + 4:rva + 4 + u32(rva)].decode('utf-16-le') if rva else ''
events = states = typed = 0
for i in range(count):
    e = h + header + each * i
    kind = text(u32(e + 8))
    typed += bool(kind)
    if kind != 'Event': continue
    events += 1
    info = u32(e + 32) if each >= 40 else 0
    while info:
        if u32(info + 4) == 6: states += 1  # MiniEventInformation1: its kind and whether it is set
        info = u32(info)
print('%d handles (%d with a type), %d events (%d with their state)' % (count, typed, events, states) if count else 'no handles')
PY
}

if [ "$which" = linux ] || [ "$which" = both ]; then
    player="$root/out/bin/OniMoono.Host/debug/OniMoono"
    tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
    export ONI_UPDATE_RELEASES_URL=none
    # A game folder lacking files (an incomplete install, GameFiles): the message to verify the
    # game's files, exit 2, and no crash (no dump, no crash line), before the log even opens.
    broken="$tmp/broken-game"
    mkdir -p "$broken/OxygenNotIncluded_Data/Managed" "$tmp/broken-home"
    cp "$game/OxygenNotIncluded_Data/globalgamemanagers" "$game/OxygenNotIncluded_Data/ScriptingAssemblies.json" "$broken/OxygenNotIncluded_Data/"
    cp "$game/OxygenNotIncluded_Data/Managed/Assembly-CSharp.dll" "$broken/OxygenNotIncluded_Data/Managed/"
    status=0
    ONI_HOST_NO_DIALOG=1 within 60 "$player" --game "$broken" --run-home "$tmp/broken-home" --log "$tmp/broken-home/Player.log" --headless --frames 1 \
        > "$tmp/broken.out" 2> "$tmp/broken.err" < /dev/null || status=$?
    [ $status -eq 2 ] && pass "linux incomplete game: exit 2" || fail "linux incomplete game: exit $status, not 2"
    expect "linux incomplete game: the message" "$tmp/broken.err" 'Moono: Oxygen Not Included is missing files Moono needs'
    expect "linux incomplete game: names 0Harmony" "$tmp/broken.err" 'Missing: .*OxygenNotIncluded_Data/Managed/0Harmony\.dll'
    expect "linux incomplete game: Steam's verify" "$tmp/broken.err" 'Verify integrity of game files'
    refuse "linux incomplete game: no exception" "$tmp/broken.err" 'Exception|native crash'
    [ -z "$(find "$tmp/broken-home" -name 'crash-*' -print -quit)" ] && pass "linux incomplete game: no crash record" || fail "linux incomplete game: a crash record in $tmp/broken-home"
    if ! grep -q moono_crash_install "$player"; then
        echo "linux: the debug player is the SDK's apphost (no out/native/linux/OniMoono): the runtime's own dump recipe only"
        status=0
        "$player" --game "$game" --log "$tmp/null.log" --test-native-crash managed-null > /dev/null 2>&1 || status=$?
        [ $status -eq 0 ] && pass "linux managed-null: exit 0" || fail "linux managed-null: exit $status"
        refuse "linux managed-null: no crash line" "$tmp/null.log" '\[engine\] native crash:'
        # No core file, and the shell's "Segmentation fault" kept off the output.
        status=$( (ulimit -c 0; DOTNET_DbgEnableMiniDump=1 DOTNET_DbgMiniDumpType=1 DOTNET_EnableCrashReport=1 DOTNET_DbgMiniDumpName="$tmp/crash-%p.dmp" \
            "$player" --game "$game" --log "$tmp/main.log" --test-native-crash main > "$tmp/main.out" 2>&1; echo $?) 2> /dev/null)
        [ "$status" -eq 139 ] && pass "linux main: SIGSEGV" || fail "linux main: exit $status"
        report=$(ls "$tmp"/crash-*.dmp.crashreport.json 2>/dev/null | head -1)
        [ -n "$report" ] && grep -q 'libc' "$report" && pass "linux main: crash report names libc" || fail "linux main: no crash report naming libc ($(ls "$tmp"))"
    else
        linux_launcher=1
        # lrun CASE [ARGS...]: one headless player, in its own run home (NAME: $name, else the
        # case), its standard error to a file; the log's folder, the newest dump and crash report.
        lrun() {
            local c=$1 home; shift
            home="$tmp/${name:-$c}"
            mkdir -p "$home/log"
            lstatus=0
            "$player" --game "$game" --run-home "$home" --log "$home/log/Player.log" --headless --frames 300 --game-tweak none --splash none \
                --test-native-crash "$c" "$@" > "$home.out" 2> "$home.err" < /dev/null || lstatus=$?
            ldir="$home/log"; log="$ldir/Player.log"
            dump=$(ls -t "$ldir"/crash-*.dmp 2> /dev/null | head -1) || true
            report=$(ls -t "$ldir"/crash-*.crashreport.json 2> /dev/null | head -1) || true
        }
        lexit() { [ "$lstatus" -eq "$2" ] && pass "linux $1: exit $2" || fail "linux $1: exit $lstatus, not $2"; }
        ldumped() { # ldumped CASE: the dump line, an ELF core with its crash report beside it
            expect "linux $1: dump line" "$log" 'native crash dump: .*crash-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB\)'
            if [ -n "$dump" ] && [ "$(head -c 4 "$dump" | od -An -c | tr -d ' ')" = '177ELF' ] && [ -n "$report" ]; then
                pass "linux $1: dump an ELF core with its crash report ($(du -k "$dump" | cut -f1) KB)"
            else fail "linux $1: dump ${dump:-none}, crash report ${report:-none}"; fi
        }
        lcrashed() { # lcrashed CASE SIGNAL MEANING THREAD: the fault line, the stack, the end, the dump
            expect "linux $1: fault line" "$log" "native crash: $2 $3( \([^)]*\))? in [A-Za-z0-9_.+-]+\+0x[0-9A-F]+ \(build-id [0-9a-f]+, [^)]+\) on thread [0-9]+$4"
            expect "linux $1: stack" "$log" 'native crash stack: [A-Za-z0-9_.+-]+\+0x'
            expect "linux $1: end" "$log" "native crash: the process ended with $2"
            expect "linux $1: system commit" "$log" 'native crash: system commit [0-9]+\.[0-9] of [0-9]+\.[0-9] GB at the end$'
            ldumped "$1"
        }
        lrun managed-null; lexit managed-null 0
        expect "linux managed-null: caught" "$log" 'test native crash: the null reference was caught'
        refuse "linux managed-null: no crash line" "$log" '\[engine\] native crash:'
        lrun main; lexit main 139; lcrashed main SIGSEGV 'invalid memory access' ' \(main\)'
        expect "linux main: in libc, reading" "$log" 'native crash: SIGSEGV invalid memory access \(address not mapped, reading 0x1\) in libc\.so\.6\+0x'
        expect "linux main: managed frames from the crash report" "$log" 'native crash: managed: +at OniMoono\.TestHooks\.NativeCrashTest\.Fault'
        refuse "linux main: no home path (hidden as ~)" "$log" "$HOME/"
        lrun worker; lexit worker 139; lcrashed worker SIGSEGV 'invalid memory access' ' "Test worker"'
        lrun thread; lexit thread 139; lcrashed thread SIGSEGV 'invalid memory access' '$'
        expect "linux thread: in the launcher, writing" "$log" 'native crash: SIGSEGV invalid memory access \(address not mapped, writing 0x0\) in OniMoono\+0x'
        lrun stack-overflow; lexit stack-overflow 139; lcrashed stack-overflow SIGSEGV 'invalid memory access' '$'
        expect "linux stack-overflow: the recursion counted" "$log" 'native crash stack: .*\(x[0-9]{2,}\)'
        lrun main-stack-overflow; lexit main-stack-overflow 134
        expect "linux main-stack-overflow: runtime text" "$log" 'native crash: runtime: (Stack overflow\.|Fatal error\.)'
        expect "linux main-stack-overflow: end" "$log" 'native crash: the process ended with SIGABRT'; ldumped main-stack-overflow
        lrun abort; lexit abort 134; lcrashed abort SIGABRT abort ' \(main\)'
        lrun heap; lexit heap 134; lcrashed heap SIGABRT abort ' \(main\)'
        expect "linux heap: glibc's line kept" "$log" 'native crash: runtime: free\(\): double free detected'
        expect "linux heap: passed on" "$tmp/heap.err" '^free\(\): double free detected'
        # An access violation in managed code, which the runtime ends the process for ("Fatal
        # error.", oni-moono-crashes#4): its createdump core and crash report name the faulting thread.
        lrun managed-av; lexit managed-av 134
        expect "linux managed-av: runtime text" "$log" 'native crash: runtime: System\.AccessViolationException'
        expect "linux managed-av: end" "$log" 'native crash: the process ended with SIGABRT'; ldumped managed-av
        tid=$(sed -nE 's/.*test native crash: managed-av on thread ([0-9]+) at .*/\1/p' "$log" | head -1)
        crashed=$(python3 -I -c 'import json, sys; print(" ".join(str(int(t["native_thread_id"], 16)) for t in json.load(open(sys.argv[1]))["payload"]["threads"] if t.get("crashed") == "true"))' "$report" 2> /dev/null) || true
        [ -n "$tid" ] && [ "$crashed" = "$tid" ] && pass "linux managed-av: the crash report's crashed thread is the faulting one ($tid)" \
            || fail "linux managed-av: crashed thread ${crashed:-none}, the fault's ${tid:-unknown}"
        lrun failfast; lexit failfast 134
        expect "linux failfast: runtime text" "$log" 'native crash: runtime: Process terminated\.'
        expect "linux failfast: end" "$log" 'native crash: the process ended with SIGABRT'; ldumped failfast
        lrun exit; lexit exit 3
        expect "linux exit: end" "$log" "native crash: the process ended with 3 without the player's own exit"
        [ -z "$dump" ] && pass "linux exit: no dump" || fail "linux exit: a dump"
        lrun kill9; lexit kill9 137
        expect "linux kill9: end" "$log" 'native crash: the process ended with SIGKILL \(killed\); from outside'
        # A test run's crash with the window asked for (--crash-dialog on) and no display named,
        # as runq's jobs run (WSLg's wayland-0 still in XDG_RUNTIME_DIR): ONI_HOST_NO_DIALOG=1
        # keeps the window out, and without it the window gives up for want of a display; the
        # watcher ends with the game's code at once either way, not after 60 s.
        lquiet() { # lquiet NAME ENV...: an abort, ended after 60 s; its time in ms
            local n=$1 home start; shift
            home="$tmp/$n"; mkdir -p "$home/log"; lstatus=0; start=$(now_ms)
            env -u DISPLAY -u WAYLAND_DISPLAY -u ONI_MOONO_CRASH_DIALOG -u ONI_HOST_NO_DIALOG "$@" perl -e 'alarm shift; exec @ARGV or exit 127' 60 \
                "$player" --game "$game" --run-home "$home" --log "$home/log/Player.log" --headless --frames 300 --game-tweak none --splash none \
                --crash-dialog on --test-native-crash abort > "$home.out" 2> "$home.err" < /dev/null || lstatus=$?
            took=$(( $(now_ms) - start )); log="$home/log/Player.log"; err="$home.err"
        }
        lquiet no-dialog ONI_HOST_NO_DIALOG=1; lexit "abort with ONI_HOST_NO_DIALOG=1 (${took} ms)" 134
        expect "linux ONI_HOST_NO_DIALOG=1: the crash recorded" "$log" 'native crash: the process ended with SIGABRT'
        refuse "linux ONI_HOST_NO_DIALOG=1: no crash window" "$err" 'crash window'
        lquiet no-display; lexit "abort with --crash-dialog on and no display (${took} ms)" 134
        expect "linux no display: the crash recorded" "$log" 'native crash: the process ended with SIGABRT'
        expect "linux no display: the window gave up" "$err" 'the crash window could not open: no display'
        # --crash-dumps off: the crash report alone; full: a Heap dump, many times the Mini's size.
        small=$(du -k "$(ls "$tmp"/main/log/crash-*.dmp | head -1)" | cut -f1)
        name=off lrun main --crash-dumps off; lexit "main --crash-dumps off" 139
        [ -z "$dump" ] && [ -n "$report" ] && pass "linux --crash-dumps off: the crash report alone" || fail "linux --crash-dumps off: dump ${dump:-none}, report ${report:-none}"
        expect "linux --crash-dumps off: its stack" "$log" 'native crash stack: libc\.so\.6\+0x'
        name=full lrun main --crash-dumps full; lexit "main --crash-dumps full" 139
        full=$(du -k "$dump" 2> /dev/null | cut -f1)
        [ "${full:-0}" -gt $(( ${small:-0} * 3 )) ] && pass "linux --crash-dumps full: memory in the dump ($full KB, $small KB without)" \
            || fail "linux --crash-dumps full: $full KB, not much more than the $small KB without"
        # The two newest dumps kept, with their crash reports: three crashes in one run home after
        # an old dump, beside files not named as ours.
        pdir="$tmp/prune/log"; mkdir -p "$pdir"
        echo old > "$pdir/crash-20200101-000000.dmp"; echo old > "$pdir/crash-20200101-000000.crashreport.json"
        echo other > "$pdir/crash-old.dmp"; mkdir -p "$pdir/crash-20200102-000000.dmp"
        for c in main worker abort; do name=prune lrun $c; sleep 1; done
        left=$(cd "$pdir" && find . -maxdepth 1 -type f -printf '%f\n' | grep -cE '^crash-[0-9]{8}-[0-9]{6}\.dmp$')
        reports=$(cd "$pdir" && find . -maxdepth 1 -type f -printf '%f\n' | grep -cE '^crash-[0-9]{8}-[0-9]{6}\.crashreport\.json$')
        [ "$left" = 2 ] && [ "$reports" = 2 ] && [ ! -e "$pdir/crash-20200101-000000.dmp" ] && pass "linux prune: the two newest dumps and their reports kept" \
            || fail "linux prune: $(ls "$pdir" | tr '\n' ' ')"
        [ -f "$pdir/crash-old.dmp" ] && [ -d "$pdir/crash-20200102-000000.dmp" ] && pass "linux prune: other files and folders kept" || fail "linux prune: $(ls "$pdir" | tr '\n' ' ')"
        # Nothing left: each run has a run home of its own, which shows no window, so the watcher
        # ends with its game (the games' command lines name the run homes; the watchers' hide them).
        # shellcheck disable=SC2009  # ps and grep [x], not pgrep, which could match this script
        left=$(ps -eo pid,args | grep -F "$tmp/" | grep -v -e grep -e check-native-crash | awk '{print $1}' | xargs) || true
        [ -z "$left" ] && pass "linux: no game or watcher left running" || fail "linux: left running: $left"
    fi
fi

# The crash window drawn offscreen (--crash-dialog-render): the PNG's size at the scale and the
# palette's colors where the title bar, the body and the footer are; then the zip "Report on
# GitHub" writes (deflate, checked by Python's zipfile) and the issue link (under 7,500 characters
# with a long note, the error in its title).
png_check() { # png_check NAME FILE WIDTH CAPTION BODY FOOTER [X0,Y0,X1,Y1: a box drawn in, not the body's color] (colors as RRGGBB)
    local out; out=$(python3 -I - "$@" <<'PY'
import struct, sys, zlib
name, path, width, caption, body, footer = sys.argv[1:7]
drawn = [int(v) for v in sys.argv[7].split(',')] if len(sys.argv) > 7 else None
d = open(path, 'rb').read()
if d[:8] != b'\x89PNG\r\n\x1a\n': print('not a PNG'); sys.exit()
at, idat, w = 8, b'', 0
while at < len(d):
    n, kind = struct.unpack_from('>I4s', d, at)
    if kind == b'IHDR': w, h, depth, ctype = struct.unpack_from('>IIBB', d, at + 8)
    if kind == b'IDAT': idat += d[at + 8:at + 8 + n]
    at += 12 + n
bpp = {6: 4, 2: 3}.get(ctype)
if depth != 8 or not bpp: print('PNG of depth %d type %d' % (depth, ctype)); sys.exit()
raw, rows, prev, stride = zlib.decompress(idat), [], bytearray(w * bpp), w * bpp
for y in range(h):
    f, line = raw[y * (stride + 1)], bytearray(raw[y * (stride + 1) + 1:(y + 1) * (stride + 1)])
    for i in range(stride):
        a = line[i - bpp] if i >= bpp else 0; b = prev[i]; c = prev[i - bpp] if i >= bpp else 0
        p = a + b - c; pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
        line[i] = (line[i] + (0, a, b, (a + b) // 2, a if pa <= pb and pa <= pc else b if pb <= pc else c)[f]) & 255
    rows.append(line); prev = line
px = lambda x, y: '%02X%02X%02X' % tuple(rows[y][x * bpp:x * bpp + 3])
problems = []
if w != int(width): problems.append('width %d, not %s' % (w, width))
if not (w * 0.45 < h < w * 1.6): problems.append('height %d' % h)
for what, (x, y), want in (('title bar', (w // 2, 3), caption), ('body', (3, h // 3), body), ('footer', (3, h - 3), footer)):
    if px(x, y) != want: problems.append('%s %s, not %s' % (what, px(x, y), want))
ink = sum(1 for y in range(h // 8, h - h // 8) for x in range(0, w, 2) if abs(rows[y][x * bpp] - int(body[4:6], 16)) > 96)
if ink < w: problems.append('almost no text (%d)' % ink)
if drawn:
    x0, y0, x1, y1 = drawn
    if sum(1 for y in range(y0, y1) for x in range(x0, x1) if px(x, y) != body) < (x1 - x0) * (y1 - y0) // 8: problems.append('nothing drawn in %s' % sys.argv[7])
print('; '.join(problems) if problems else 'ok %dx%d' % (w, h))
PY
)
    [ "${out%% *}" = ok ] && pass "${platform:-windows} crash window $1: $out" || fail "${platform:-windows} crash window $1: $out"
}
# zip_input DIR: a 40 MB log (cut to its head and tail by the zip) and a dump of zeros and noise.
zip_input() {
    python3 -I - "$1" <<'PY'
import os, random, sys
os.makedirs(sys.argv[1], exist_ok=True); random.seed(7)
with open(os.path.join(sys.argv[1], 'Player.log'), 'wb') as f:
    for i in range(700000): f.write(b'[engine] line %d of the log, with some text that repeats %d\r\n' % (i, random.randrange(1000)))
with open(os.path.join(sys.argv[1], 'crash-20261107-141502.dmp'), 'wb') as f:
    f.write(b'MDMP' + bytes(1 << 20) + random.randbytes(1 << 19))
PY
}
# zip_checks DIR TITLE ERROR: DIR/crash.zip against DIR/zip-in, DIR/url.txt's link (its title and
# the start of its details).
zip_checks() {
    local zipped; zipped=$(python3 -I - "$1/crash.zip" "$1/zip-in" <<'PY'
import os, sys, zipfile
z = zipfile.ZipFile(sys.argv[1]); bad = z.testzip()
if bad: print('bad entry', bad); sys.exit()
log = open(os.path.join(sys.argv[2], 'Player.log'), 'rb').read(); got = z.read('Player.log')
dump = open(os.path.join(sys.argv[2], 'crash-20261107-141502.dmp'), 'rb').read()
if len(log) <= 32 << 20 and got != log: print('log differs')
elif len(log) > 32 << 20 and not (got[:4 << 20] == log[:4 << 20] and got[-(28 << 20):] == log[-(28 << 20):] and b'left out by the crash window' in got): print('log not cut to head and tail')
elif z.read('crash-20261107-141502.dmp') != dump: print('dump differs')
else: print('ok %d KB for %d KB' % (os.path.getsize(sys.argv[1]) // 1024, (len(log) + len(dump)) // 1024))
PY
)
    [ "${zipped%% *}" = ok ] && pass "${platform:-windows} crash window zip: $zipped" || fail "${platform:-windows} crash window zip: $zipped"
    local linked; linked=$(python3 -I - "$1/url.txt" "$2" "$3" <<'PY'
import sys, urllib.parse
u = open(sys.argv[1], encoding='utf-8').read(); q = urllib.parse.parse_qs(urllib.parse.urlsplit(u).query)
if not u.startswith('https://github.com/tigin-backwards/oni-moono/issues/new?template=crash.yml&'): print('not the crash form'); sys.exit()
if len(u) > 7500: print('%d characters' % len(u)); sys.exit()
if q.get('title') != [sys.argv[2]]: print('title', q.get('title')); sys.exit()
if sorted(q) != ['details', 'doing', 'template', 'title']: print('fields', sorted(q)); sys.exit()
details, doing = q['details'][0], q['doing'][0]
if not details.startswith(sys.argv[3] + '\n') or 'game build 762230' not in details: print('details: ' + details[:200]); sys.exit()
print('ok %d characters' % len(u) if doing.startswith('what I was doing') and doing.endswith('\u2026') else 'doing: ' + doing[:200])
PY
)
    [ "${linked%% *}" = ok ] && pass "${platform:-windows} crash window link: $linked" || fail "${platform:-windows} crash window link: $linked"
}
# hang_dump_cases RENDER WROOT STAGE SEP: the session's hang dumps in the crash zip (#136), as
# the watcher gives them (--hang-dump, oldest first), with RENDER's paths under WROOT (STAGE
# here): newest first after the crash's dump, at most 3, none gone or from another session (an
# older one beside them stays out), the crash's dump never twice; the zip for GitHub takes each
# only while it fits under 24 MB. The details' Files line names them in the zip's order.
hang_dump_cases() {
    local r=$1 w=$2 st=$3 sep=$4 out
    python3 -I - "$st/hd-in" <<'PY'
import os, random, sys
d = sys.argv[1]; os.makedirs(d, exist_ok=True); random.seed(11)
open(os.path.join(d, 'Player.log'), 'wb').write(b'[engine] hang: the window did not answer Windows for 14 s\r\n')
for n, size in (('20261129-100000', 1 << 16), ('20261130-203724', 1 << 17), ('20261130-204025', 3 << 16), ('20261130-204154', 1 << 18), ('20261130-204349', 5 << 16)):
    open(os.path.join(d, 'hang-%s.dmp' % n), 'wb').write(b'MDMP' + random.randbytes(size))
for n in ('20261130-210000', '20261130-210100', '20261130-210200'):
    open(os.path.join(d, 'big-hang-%s.dmp' % n), 'wb').write(b'MDMP' + random.randbytes(9 << 20))
PY
    local in="$w${sep}hd-in${sep}"
    # hang_zip NAME WANT...: NAME.zip's entries, in order, and the bytes of each dump; the link's Files line.
    hang_zip() {
        python3 -I - "$st/$1.zip" "$st/hd-in" "$st/$1-url.txt" "${@:2}" <<'PY'
import os, sys, urllib.parse, zipfile
z = zipfile.ZipFile(sys.argv[1]); want = sys.argv[4:]
if z.testzip(): print('bad entry'); sys.exit()
if z.namelist() != want: print('entries %s, not %s' % (z.namelist(), want)); sys.exit()
for n in want[1:]:
    if z.read(n) != open(os.path.join(sys.argv[2], n), 'rb').read(): print(n, 'differs'); sys.exit()
details = urllib.parse.parse_qs(urllib.parse.urlsplit(open(sys.argv[3], encoding='utf-8').read()).query)['details'][0]
line = 'Files: ' + ', '.join(want)
print('ok %s' % ', '.join(want[1:]) if line in details.split('\n') else 'no line %r in the details' % line)
PY
    }
    # Four this session (one more than the watcher writes) and one gone since; an older one beside them.
    $r "$w${sep}hd-session.png" --sample managed --dump none --zip "$w${sep}hd-session.zip" --log "${in}Player.log" --url "$w${sep}hd-session-url.txt" \
        --hang-dump "${in}hang-20261130-203724.dmp" --hang-dump "${in}hang-20261130-204025.dmp" --hang-dump "${in}hang-20261130-204154.dmp" \
        --hang-dump "${in}hang-20261130-204349.dmp" --hang-dump "${in}hang-20261130-204500.dmp" || true
    out=$(hang_zip hd-session Player.log hang-20261130-204349.dmp hang-20261130-204154.dmp hang-20261130-204025.dmp) || true
    [ "${out%% *}" = ok ] && pass "${platform:-windows} crash window: a session's hang dumps, newest 3 first, none older ($out)" \
        || fail "${platform:-windows} crash window: session hang dumps: ${out:-none}"
    # The end during the last episode: its dump is the crash's, then the earlier ones.
    $r "$w${sep}hd-primary.png" --sample managed --dump "${in}hang-20261130-204154.dmp" --zip "$w${sep}hd-primary.zip" --log "${in}Player.log" \
        --url "$w${sep}hd-primary-url.txt" --hang-dump "${in}hang-20261130-203724.dmp" --hang-dump "${in}hang-20261130-204025.dmp" \
        --hang-dump "${in}hang-20261130-204154.dmp" || true
    out=$(hang_zip hd-primary Player.log hang-20261130-204154.dmp hang-20261130-204025.dmp hang-20261130-203724.dmp) || true
    [ "${out%% *}" = ok ] && pass "${platform:-windows} crash window: the crash's hang dump once, then the earlier ones ($out)" \
        || fail "${platform:-windows} crash window: hang dump as the crash's: ${out:-none}"
    # The zip for GitHub (24 MB): three 9 MB dumps, the newest two fit.
    $r "$w${sep}hd-big.png" --sample managed --dump none --zip "$w${sep}hd-big.zip" --log "${in}Player.log" --url "$w${sep}hd-big-url.txt" \
        --hang-dump "${in}big-hang-20261130-210000.dmp" --hang-dump "${in}big-hang-20261130-210100.dmp" --hang-dump "${in}big-hang-20261130-210200.dmp" || true
    out=$(python3 -I -c "import sys, zipfile; print(','.join(zipfile.ZipFile(sys.argv[1]).namelist()))" "$st/hd-big.zip" 2> /dev/null) || true
    [ "$out" = "Player.log,big-hang-20261130-210200.dmp,big-hang-20261130-210100.dmp" ] && [ "$(file_size "$st/hd-big.zip")" -le $((24 << 20)) ] \
        && pass "${platform:-windows} crash window: the zip for GitHub takes the hang dumps that fit" || fail "${platform:-windows} crash window: zip for GitHub: ${out:-none}"
}
# start_xvfb [ARGS...]: an Xvfb on a display no other server holds (its lock file names this one),
# taking connections: $display and $xpid; 1 when none started. Not 300 + the lane: a check job
# has none, and the e2e lanes' Xvfbs are :300 and up.
start_xvfb() {
    local n
    for _ in $(seq 10); do
        n=$((600 + RANDOM % 300))
        [ -e "/tmp/.X$n-lock" ] && continue
        Xvfb ":$n" -screen 0 1280x800x24 -nolisten tcp "$@" > /dev/null 2>&1 & xpid=$!
        if [ "$(xvfb ":$n" ready)" = yes ] && kill -0 "$xpid" 2> /dev/null && [ "$(tr -d ' ' < "/tmp/.X$n-lock" 2> /dev/null)" = "$xpid" ]; then
            display=":$n"; return 0
        fi
        kill "$xpid" 2> /dev/null || true
    done
    xpid=""; return 1
}
# xvfb DISPLAY keys KEY... (X keysym names, ctrl+KEYSYM, text:WORDS) or xvfb DISPLAY shown FBDIR: XTest key
# presses, or whether Xvfb's frame buffer (its -fbdir XWD file) shows anything on its black root;
# or xvfb DISPLAY ready: yes once the server takes a connection (up to 5 s).
xvfb() {
    python3 -I - "$@" <<'PY'
import ctypes, struct, sys, time
display, what = sys.argv[1], sys.argv[2]
if what == 'shown':
    d = open(sys.argv[3] + '/Xvfb_screen0', 'rb').read()
    f = struct.unpack_from('>25I', d, 0)
    print('yes' if d[f[0] + f[19] * 12:].strip(b'\0') else 'no'); sys.exit()
x = ctypes.CDLL('libX11.so.6'); xt = ctypes.CDLL('libXtst.so.6')
x.XOpenDisplay.restype = ctypes.c_void_p; x.XStringToKeysym.restype = ctypes.c_ulong
if what == 'ready':
    x.XCloseDisplay.argtypes = [ctypes.c_void_p]
    for _ in range(50):
        dpy = x.XOpenDisplay(display.encode())
        if dpy: x.XCloseDisplay(dpy); print('yes'); sys.exit()
        time.sleep(0.1)
    print('no'); sys.exit()
x.XKeysymToKeycode.argtypes = [ctypes.c_void_p, ctypes.c_ulong]; x.XFlush.argtypes = [ctypes.c_void_p]
xt.XTestFakeKeyEvent.argtypes = [ctypes.c_void_p, ctypes.c_uint, ctypes.c_int, ctypes.c_ulong]
dpy = x.XOpenDisplay(display.encode())
if what == 'paste':
    # As a program that pastes and closes at once: asks the clipboard's owner for the text and
    # destroys the window the answer goes to. Prints whether there was an owner.
    U = ctypes.c_ulong; P = ctypes.c_void_p
    x.XInternAtom.restype = x.XDefaultRootWindow.restype = x.XCreateSimpleWindow.restype = x.XGetSelectionOwner.restype = U
    x.XInternAtom.argtypes = [P, ctypes.c_char_p, ctypes.c_int]; x.XDefaultRootWindow.argtypes = [P]
    x.XCreateSimpleWindow.argtypes = [P, U] + [ctypes.c_int] * 2 + [ctypes.c_uint] * 3 + [U, U]
    x.XGetSelectionOwner.argtypes = [P, U]; x.XConvertSelection.argtypes = [P] + [U] * 5; x.XDestroyWindow.argtypes = [P, U]
    clipboard = x.XInternAtom(dpy, b'CLIPBOARD', 0)
    window = x.XCreateSimpleWindow(dpy, x.XDefaultRootWindow(dpy), 0, 0, 1, 1, 0, 0, 0)
    print('yes' if x.XGetSelectionOwner(dpy, clipboard) else 'no')
    x.XConvertSelection(dpy, clipboard, x.XInternAtom(dpy, b'UTF8_STRING', 0), clipboard, window, 0)
    x.XDestroyWindow(dpy, window); x.XFlush(dpy); time.sleep(0.5); sys.exit()
shift = x.XKeysymToKeycode(dpy, x.XStringToKeysym(b'Shift_L'))
control = x.XKeysymToKeycode(dpy, x.XStringToKeysym(b'Control_L'))
def press(sym, shifted=False, held=None):
    code = x.XKeysymToKeycode(dpy, x.XStringToKeysym(sym.encode()))
    held = held or (shift if shifted else None)
    if held: xt.XTestFakeKeyEvent(dpy, held, 1, 0)
    xt.XTestFakeKeyEvent(dpy, code, 1, 0); xt.XTestFakeKeyEvent(dpy, code, 0, 0)
    if held: xt.XTestFakeKeyEvent(dpy, held, 0, 0)
    x.XFlush(dpy); time.sleep(0.03)
for name in sys.argv[3:]:
    if name.startswith('ctrl+'): press(name[5:], held=control)
    elif name.startswith('text:'):
        for c in name[5:]: press('space' if c == ' ' else c.lower() if c.isalpha() else c, c.isupper())
    else: press(name)
time.sleep(0.3)
PY
}
# The endpoints' stand-in (onimaxxing's /api/moono: crash-upload/start, the PUT, crash-upload/
# finish, crash-report), on 127.0.0.1 (Windows reaches it through WSL's localhost forwarding).
# The test URL is http://127.0.0.1:PORT/PLATFORM/CASE/api/moono; CASE picks the answers: ok (each
# a 200), start413, start503, notjson (start's 200 is HTML), hang (start answers nothing for
# 30 s), farput (start's PUT URL is off this machine), put403, finish400, badname (finish's name
# is not the ID's), report503; put403once and report503once fail the first PUT or crash-report
# of their tag only (a retry goes through); CASE-WORD answers as CASE. Each request is recorded
# in DIR/requests.jsonl, its body in DIR/body-N.bin.
stub_up() {
    [ -n "${stub_port:-}" ] && return
    stub_dir="$(mktemp -d)"
    python3 -I - "$stub_dir" > "$stub_dir/stub.log" 2>&1 <<'PY' &
import http.server, json, os, sys, threading, time
d = sys.argv[1]; lock = threading.Lock(); count = [0]; seen = {}
threading.Timer(1800, os._exit, [0]).start()   # never outlives the check
ID = '2026-11-29-1a2b3c4d'
class Stub(http.server.BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.1'
    def log_message(self, *args): pass
    def do_GET(self): self.answer()
    def do_POST(self): self.answer()
    def do_PUT(self): self.answer()
    def reply(self, status, body=b'', kind='application/json'):
        self.send_response(status); self.send_header('Content-Type', kind); self.send_header('Content-Length', str(len(body)))
        self.end_headers(); self.wfile.write(body)
    def answer(self):
        length = self.headers.get('Content-Length') or ''
        body = self.rfile.read(int(length)) if length.isdigit() else b''
        with lock:
            count[0] += 1; n = count[0]
            open(os.path.join(d, 'body-%d.bin' % n), 'wb').write(body)
            record = {'n': n, 'method': self.command, 'path': self.path, 'headers': [[k.lower(), v] for k, v in self.headers.items()], 'length': len(body)}
            with open(os.path.join(d, 'requests.jsonl'), 'a') as f: f.write(json.dumps(record) + '\n')
        parts = self.path.split('?')[0].split('/')
        if len(parts) < 4: return self.reply(404, b'{"error":"no such case"}')
        platform, tag, rest = parts[1], parts[2], '/'.join(parts[3:])
        case = tag.split('-', 1)[0]   # ok-save: ok's answers
        with lock:
            key = (platform, tag, rest.split('/')[0] if rest.startswith('put/') else rest); seen[key] = seen.get(key, 0) + 1; first = seen[key] == 1
        if case.endswith('once'): case = case[:-4] if first else 'ok'
        port = self.server.server_address[1]
        if rest == 'api/moono/crash-upload/start' and self.command == 'POST':
            if case == 'hang': time.sleep(30); return
            if case == 'start413': return self.reply(413, b'{"error":"zip too large"}')
            if case == 'start503': return self.reply(503, b'{"error":"not configured"}')
            if case == 'notjson': return self.reply(200, b'<html>not json</html>', 'text/html')
            put = 'https://example.com/put/%s' % ID if case == 'farput' else 'http://127.0.0.1:%d/%s/%s/put/%s?X-Amz-Signature=ab%%2Fcd&X-Amz-Expires=900' % (port, platform, tag, ID)
            return self.reply(200, json.dumps({'id': ID, 'putUrl': put, 'expires': '2026-11-29T12:15:00.000Z'}).encode())
        if rest == 'put/' + ID and self.command == 'PUT':
            return self.reply(403 if case == 'put403' else 200, b'')
        if rest == 'api/moono/crash-upload/finish' and self.command == 'POST':
            if case == 'finish400': return self.reply(400, b'{"error":"not a valid crash zip: Player.log is missing"}')
            name = 'OniMoono-crash-%s.zip' % ('2026-11-29-ffffffff' if case == 'badname' else ID)
            return self.reply(200, json.dumps({'id': ID, 'name': name, 'parts': 1}).encode())
        if rest == 'api/moono/crash-report' and self.command == 'POST':
            if case == 'report503': return self.reply(503, b'{"error":"report unavailable"}')
            return self.reply(200, b'{"issue":12,"duplicate":false}')
        self.reply(404, b'{"error":"no such endpoint"}')
server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Stub); server.daemon_threads = True
open(os.path.join(d, 'port.tmp'), 'w').write(str(server.server_address[1])); os.replace(os.path.join(d, 'port.tmp'), os.path.join(d, 'port'))
server.serve_forever()
PY
    stub_pid=$!
    for _ in $(seq 100); do [ -s "$stub_dir/port" ] && break; sleep 0.1; done
    stub_port=$(cat "$stub_dir/port" 2> /dev/null) || true
    [ -n "$stub_port" ] || fail "crash upload: the stub did not start ($(cat "$stub_dir/stub.log"))"
}
stub_requests() { [ -f "$stub_dir/requests.jsonl" ] && wc -l < "$stub_dir/requests.jsonl" || echo 0; }
# upload_input DIR: a small log ending in a crash record, a dump, and saves: a small one with an
# ASCII name, a 26 MB one with a name that isn't (over GitHub's 25 MB with it), and a file that
# isn't a save.
upload_input() {
    python3 -I - "$1" <<'PY'
import json, os, random, struct, sys
d = sys.argv[1]; os.makedirs(d, exist_ok=True); random.seed(11)
# The start-up line too (in the last 256 KB the details read, as in a short log), left out of them.
startup = b'[engine] native crashes: recorded in this log by a watcher process, with a minidump beside it\r\n'
record = (b'[engine] native crash: 0xC0000005 access violation (reading 0x0) in nvoglv64.dll+0x1a2b3c (31.0.15.5222, %SystemRoot%\\System32\\nvoglv64.dll) on thread 4242 (main)\r\n'
          b'[engine] native crash stack: nvoglv64.dll+0x1a2b3c, nvoglv64.dll+0x99, KERNEL32.DLL+0x17614\r\n')
open(os.path.join(d, 'Player.log'), 'wb').write(b''.join(b'[engine] line %d before the crash\r\n' % i for i in range(20000)) + startup + record)
open(os.path.join(d, 'crash-20261107-141502.dmp'), 'wb').write(b'MDMP' + random.randbytes(1 << 17))
def save(name, size):
    header = json.dumps({'numberOfCycles': 5, 'baseName': 'Moo'}).encode()
    data = struct.pack('<IiIi', 762230, len(header), 1, 1) + header
    open(os.path.join(d, name), 'wb').write(data + random.randbytes(size - len(data)))
save('Moo Colony (2).sav', 300000)
save('Kolonie Größe.sav', 26 * 1000 * 1000)
open(os.path.join(d, 'not-a-save.sav'), 'wb').write(b'not a save at all' * 100)
PY
}
# upload_verdict CASE ZIP URL TOOK [EXPECT...]: the stub's requests for CASE (PLATFORM/CASE in the
# path) against what the window should have sent. EXPECT: gamebuild=null, save=NAME (the
# uploaded zip holds that entry, with the bytes of up-in/FILE), nosave, fallback-nosave (the zip
# left for GitHub has no save), report=SIGNATURE (crash-report sent, the last of them checked),
# reports=N, starts=N, puts=N, finishes=N (the requests of each, else as the case has them),
# uploaded (an upload went through: the issue's zip field names the ID).
upload_verdict() {
    python3 -I - "$stub_dir" "${platform:-windows}" "$@" <<'PY'
import io, json, os, sys, urllib.parse, zipfile
d, platform, case, zip_path, url_path, took = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4], sys.argv[5], int(sys.argv[6])
expect = dict(e.split('=', 1) if '=' in e else (e, '') for e in sys.argv[7:])
up_in = os.path.join(os.path.dirname(zip_path), 'up-in')
records = [json.loads(l) for l in open(os.path.join(d, 'requests.jsonl'))] if os.path.exists(os.path.join(d, 'requests.jsonl')) else []
tag = expect.get('tag', case)
mine = [r for r in records if r['path'].startswith('/%s/%s/' % (platform, tag))]
def heads(r):
    h = {}
    for k, v in r['headers']: h.setdefault(k, []).append(v)
    return h
def body(r): return open(os.path.join(d, 'body-%d.bin' % r['n']), 'rb').read()
problems = []
for r in mine:
    h = heads(r)
    problems += ['%s: a %s header' % (r['path'].split('?')[0], k) for k in ('origin', 'cookie', 'referer', 'expect', 'transfer-encoding') if k in h]
by = lambda tail, method: [r for r in mine if r['path'].split('?')[0].endswith(tail) and r['method'] == method]
start, put, finish, report = by('/crash-upload/start', 'POST'), [r for r in mine if '/put/' in r['path']], by('/crash-upload/finish', 'POST'), by('/crash-report', 'POST')
want_put = case not in ('start413', 'start503', 'notjson', 'hang', 'farput')
want_finish = want_put and case != 'put403'
want = lambda key, n: int(expect.get(key, n))
if len(start) != want('starts', 1): problems.append('%d starts' % len(start))
if len(put) != want('puts', 1 if want_put else 0): problems.append('%d PUTs' % len(put))
if len(finish) != want('finishes', 1 if want_finish else 0): problems.append('%d finishes' % len(finish))
uploaded_ok = case in ('ok', 'report503') or 'uploaded' in expect
uploaded = None
if start:
    s = json.loads(body(start[0]))
    if heads(start[0]).get('content-type') != ['application/json']: problems.append('start content-type %s' % heads(start[0]).get('content-type'))
    want_build = None if expect.get('gamebuild') == 'null' else '762230'
    if sorted(s) != ['gameBuild', 'size', 'version'] or s['version'] != '2026.11.06.01' or s['gameBuild'] != want_build: problems.append('start body %s' % s)
if put:
    p = put[-1]; h = heads(p); uploaded = body(p)
    if not p['path'].endswith('?X-Amz-Signature=ab%2Fcd&X-Amz-Expires=900'): problems.append('PUT URL changed: ' + p['path'])
    if h.get('content-type') != ['application/zip']: problems.append('PUT content-type %s' % h.get('content-type'))
    if h.get('content-length') != [str(len(uploaded))] or (start and json.loads(body(start[0]))['size'] != len(uploaded)): problems.append('PUT length %s, start size %s' % (h.get('content-length'), start and json.loads(body(start[0]))['size']))
    if uploaded[:4] != b'PK\x03\x04': problems.append('PUT body not a zip')
if finish and json.loads(body(finish[0])) != {'id': '2026-11-29-1a2b3c4d'}: problems.append('finish body %s' % body(finish[0]))
kept = open(zip_path, 'rb').read()
if uploaded is not None and 'fallback-nosave' not in expect and uploaded != kept: problems.append('the PUT body is not the zip')
if uploaded is not None:
    z = zipfile.ZipFile(io.BytesIO(uploaded)); names = z.namelist()
    if z.testzip(): problems.append('uploaded zip: bad entry')
    if not all(32 <= ord(c) < 127 for n in names for c in n): problems.append('non-ASCII names %s' % names)
    if 'save' in expect:
        name, source = expect['save'].split(':', 1)
        if name not in names: problems.append('uploaded zip has %s, no %s' % (names, name))
        elif z.read(name) != open(os.path.join(up_in, source), 'rb').read(): problems.append('the save differs')
        elif z.getinfo(name).compress_type != 0: problems.append('the save is not stored')
    if 'nosave' in expect and any(n.endswith('.sav') for n in names): problems.append('a save in %s' % names)
if 'fallback-nosave' in expect:
    names = zipfile.ZipFile(zip_path).namelist()
    if any(n.endswith('.sav') for n in names) or 'Player.log' not in names or len(kept) > 24 << 20: problems.append('the zip for GitHub: %s, %d bytes' % (names, len(kept)))
u = open(url_path, encoding='utf-8').read(); q = urllib.parse.parse_qs(urllib.parse.urlsplit(u).query)
if not u.startswith('https://github.com/tigin-backwards/oni-moono/issues/new?template=crash.yml&'): problems.append('not the crash form')
if uploaded_ok:
    if sorted(q) != ['details', 'doing', 'template', 'title', 'zip']: problems.append('fields %s' % sorted(q))
    elif q['zip'] != ["Uploaded privately for Moono's maintainers (crash ID 2026-11-29-1a2b3c4d)"]: problems.append('zip field %s' % q['zip'])
    if '://' in u.split('://', 1)[1] or 'onimaxxing' in u: problems.append('a URL in the issue')
elif sorted(q) != ['details', 'doing', 'template', 'title']: problems.append('fields %s (a fallback has no zip field)' % sorted(q))
if 'native crashes:' in q.get('details', [''])[0]: problems.append('the start-up line in the issue\'s details')
if 'report' in expect:
    if len(report) != want('reports', 1): problems.append('%d reports' % len(report))
    else:
        f = json.loads(body(report[-1]))
        if sorted(f) != ['details', 'doing', 'id', 'signature', 'title']: problems.append('report fields %s' % sorted(f))
        elif f['id'] != '2026-11-29-1a2b3c4d' or f['doing'] != 'upload test': problems.append('report id/doing %s %s' % (f['id'], f['doing']))
        elif not f['title'].startswith('Crash: ') or len(f['title']) > 200: problems.append('report title ' + f['title'])
        elif f['signature'] != expect['report']: problems.append('signature %r' % f['signature'])
        elif len(f['details']) > 8000 or 'nvoglv64.dll+0x1a2b3c' not in f['details'] or not f['details'].startswith(f['title'][7:] + '\n'): problems.append('details %r' % f['details'][:300])
        elif 'native crashes:' in f['details']: problems.append('the start-up line in the report\'s details')
elif report: problems.append('%d reports, not asked for' % len(report))
if case == 'hang' and took > 12000: problems.append('gave up after %d ms' % took)
print('; '.join(problems) if problems else 'ok %s%s in %d ms' % ('%d bytes uploaded' % len(uploaded) if uploaded else 'nothing uploaded', '' if uploaded_ok else ', fallback', took))
PY
}
# upload_cases RENDER WDIR DIR SEP: the render's clicks (--upload: Report on GitHub, --send: Send
# without a GitHub account; Report's alone unless given) against each of the stub's answers, WDIR
# as the player names the folder (SEP its separator), DIR as this script reads it. Each: start's
# JSON, a PUT of the zip's exact bytes to the URL start gave (as it is), Content-Type and
# Content-Length, finish with the ID, no Origin; on success the issue's zip field names the ID (no
# URL), on anything else the link has no zip field and the zip is left for GitHub, without the save
# when it is over 25 MB with it. Then the report without a GitHub account (alone, after Report
# and before it, its failures and retries), the saves, the refusals (no render sends anywhere
# else) and the states drawn.
upload_cases() {
    local r=$1 w=$2 dir=$3 sep=$4 c start took before verdict out
    stub_up
    [ -n "$stub_port" ] || return
    local base="http://127.0.0.1:$stub_port/${platform:-windows}"
    # one: CASE TAG [RENDER ARGS...] -- [EXPECT...]: a render against the stub's CASE, its output
    # (the render's stdout) in $out.
    one() {
        local c=$1 tag=$2; shift 2
        local args=() expects=() clicks=(--upload) a
        while [ $# -gt 0 ] && [ "$1" != -- ]; do args+=("$1"); shift; done
        [ $# -gt 0 ] && shift
        expects=("$@")
        for a in "${args[@]}"; do [ "$a" = --upload ] || [ "$a" = --send ] && clicks=(); done
        local try
        for try in 1 2; do
            rm -f "$dir/up-$tag.zip"
            start=$(now_ms)
            out=$(render_retry=0 render_err="$dir/up-$tag.err" ONI_MOONO_CRASH_UPLOAD=on ONI_MOONO_CRASH_UPLOAD_URL="$base/$tag/api/moono" ONI_MOONO_CRASH_UPLOAD_TIMEOUT=3 \
                $r "$w${sep}up-$tag.png" --theme dark --scale 1 --sample gpu --zip "$w${sep}up-$tag.zip" --log "$w${sep}up-in${sep}Player.log" \
                --dump "$w${sep}up-in${sep}crash-20261107-141502.dmp" "${clicks[@]}" --url "$w${sep}up-$tag-url.txt" --note "upload test" "${args[@]}") && break
            # WSL's interop gave up on the start (wsl_interop_failed): once more under a new tag,
            # as the first start may have reached the stub, which counts each tag's requests.
            [ $try = 1 ] && wsl_interop_failed "$dir/up-$tag.err" || { fail "${platform:-windows} crash upload $tag: the render failed ($(head -c 300 "$dir/up-$tag.err" 2> /dev/null | tr '\r\n' '  '))"; return; }
            echo "crash upload $tag: WSL's interop did not start the render: again as $tag-again" >&2
            tag="$tag-again"
        done
        took=$(( $(now_ms) - start ))
        png_check "upload $tag, dark" "$dir/up-$tag.png" 440 100C0A 191512 1D1A17
        verdict=$(upload_verdict "$c" "$dir/up-$tag.zip" "$dir/up-$tag-url.txt" "$took" "tag=$tag" "${expects[@]}")
        [ "${verdict%% *}" = ok ] && pass "${platform:-windows} crash upload $tag: $verdict" || fail "${platform:-windows} crash upload $tag: $verdict ($out)"
    }
    for c in ok start413 start503 notjson hang farput put403 finish400 badname; do one "$c" "$c" -- nosave; done
    # The save (always in the uploaded zip): a small one by its own name; a 26 MB one with a name
    # that isn't ASCII as save.sav, and left out of the zip for GitHub when the upload fails; a file
    # that is no save left out.
    one ok ok-save --save "$w${sep}up-in${sep}Moo Colony (2).sav" -- "save=Moo Colony (2).sav:Moo Colony (2).sav"
    one ok ok-big --save "$w${sep}up-in${sep}Kolonie Größe.sav" -- "save=save.sav:Kolonie Größe.sav"
    one put403 put403-big --save "$w${sep}up-in${sep}Kolonie Größe.sav" -- "save=save.sav:Kolonie Größe.sav" fallback-nosave
    [[ "$out" == *"the zip for GitHub without the save"* ]] && pass "${platform:-windows} crash upload: the zip for GitHub drops a save over 25 MB" \
        || fail "${platform:-windows} crash upload: the zip for GitHub after a failed upload: $out"
    one ok ok-notsave --save "$w${sep}up-in${sep}not-a-save.sav" -- nosave
    # Before the main menu: no game build, sent as null.
    one ok ok-nobuild --game-build none -- nosave gamebuild=null
    # The report without a GitHub account: the fields, the signature from the log's record. After
    # Report's upload it reuses the crash ID; a 503 says it didn't go through.
    local sig="report=0xC0000005 nvoglv64.dll+0x1a2b3c"
    one ok ok-report --upload --send -- nosave "$sig"
    [[ "$out" == *"crash report: sent, issue 12"* ]] && pass "${platform:-windows} crash report: sent" || fail "${platform:-windows} crash report: $out"
    one report503 report503 --upload --send -- nosave "$sig"
    [[ "$out" == *"crash report: failed (crash-report: HTTP 503)"* ]] && pass "${platform:-windows} crash report: a 503 shows as not sent" || fail "${platform:-windows} crash report 503: $out"
    # On its own: the upload, then crash-report; Report after it reuses the crash ID (no second
    # upload). An upload that fails sends no report; a retry uploads again, or after a failed
    # report sends the report alone; Report after a failed send uploads again.
    one ok ok-send --send -- nosave uploaded "$sig"
    [[ "$out" == *"crash report: sent, issue 12"* ]] && pass "${platform:-windows} crash send: the upload and the report" || fail "${platform:-windows} crash send: $out"
    one ok ok-sendreport --send --upload -- nosave uploaded "$sig"
    [[ "$out" == *"crash upload: reused, crash ID 2026-11-29-1a2b3c4d"* ]] && pass "${platform:-windows} crash send: Report after it reuses the crash ID" || fail "${platform:-windows} crash send, then Report: $out"
    one put403 put403-send --send -- nosave
    [[ "$out" == *"crash report: failed (upload: PUT: HTTP 403)"* ]] && pass "${platform:-windows} crash send: a failed upload sends no report" || fail "${platform:-windows} crash send put403: $out"
    one put403once put403once-send --send --send -- nosave uploaded starts=2 puts=2 finishes=1 "$sig"
    [[ "$out" == *"crash report: failed (upload: PUT: HTTP 403)"*"crash report: sent, issue 12"* ]] && pass "${platform:-windows} crash send: a retry uploads again" || fail "${platform:-windows} crash send retry: $out"
    one report503once report503once-send --send --send -- nosave uploaded reports=2 "$sig"
    [[ "$out" == *"crash report: failed (crash-report: HTTP 503)"*"crash report: sent, issue 12"* ]] && pass "${platform:-windows} crash send: a retry after the report failed sends the report alone" \
        || fail "${platform:-windows} crash send report retry: $out"
    one put403once put403once-report --send --upload -- nosave uploaded starts=2 puts=2 finishes=1
    [[ "$out" == *"crash upload: uploaded, crash ID"* ]] && pass "${platform:-windows} crash send: Report after a failed send uploads again" || fail "${platform:-windows} crash send failed, then Report: $out"
    # Refusals: a render sends to this machine only, and never with the upload off.
    before=$(stub_requests)
    ONI_MOONO_CRASH_UPLOAD=on ONI_MOONO_CRASH_UPLOAD_URL='' $r "$w${sep}up-none.png" --zip "$w${sep}up-none.zip" --log "$w${sep}up-in${sep}Player.log" --upload \
        && fail "${platform:-windows} crash upload: a render without the test URL uploaded" || pass "${platform:-windows} crash upload: no render posts to the real endpoint"
    ONI_MOONO_CRASH_UPLOAD=on ONI_MOONO_CRASH_UPLOAD_URL="http://example.com:$stub_port/x/ok/api/moono" $r "$w${sep}up-far.png" --zip "$w${sep}up-far.zip" \
        --log "$w${sep}up-in${sep}Player.log" --upload && fail "${platform:-windows} crash upload: a test URL off this machine was taken" || pass "${platform:-windows} crash upload: a test URL off this machine is refused"
    ONI_MOONO_CRASH_UPLOAD=off ONI_MOONO_CRASH_UPLOAD_URL="$base/ok/api/moono" $r "$w${sep}up-off.png" --zip "$w${sep}up-off.zip" \
        --log "$w${sep}up-in${sep}Player.log" --upload && fail "${platform:-windows} crash upload: posted with ONI_MOONO_CRASH_UPLOAD=off" || pass "${platform:-windows} crash upload: off means no upload"
    # The one remote root the override takes is the staging deployment's (live staging checks,
    # docs/research/macos-metal.md §14), exactly: a look-alike host turns the upload off, and a
    # render refuses even staging (renders send to this machine only).
    render_err="$dir/up-lookalike.err" ONI_MOONO_CRASH_UPLOAD=on ONI_MOONO_CRASH_UPLOAD_URL="https://staging.onimaxxing.pages.dev.example.com/api/moono" \
        $r "$w${sep}up-lookalike.png" --zip "$w${sep}up-lookalike.zip" --log "$w${sep}up-in${sep}Player.log" --upload \
        && fail "${platform:-windows} crash upload: a look-alike of the staging root was taken"
    grep -q 'is not http://127.0.0.1, localhost or the staging endpoint' "$dir/up-lookalike.err" 2> /dev/null \
        && pass "${platform:-windows} crash upload: a look-alike of the staging root turns the upload off" \
        || fail "${platform:-windows} crash upload: a look-alike of the staging root: $(head -c 300 "$dir/up-lookalike.err" 2> /dev/null)"
    render_err="$dir/up-staging.err" ONI_MOONO_CRASH_UPLOAD=on ONI_MOONO_CRASH_UPLOAD_URL="https://staging.onimaxxing.pages.dev/api/moono/" \
        $r "$w${sep}up-staging.png" --zip "$w${sep}up-staging.zip" --log "$w${sep}up-in${sep}Player.log" --upload \
        && fail "${platform:-windows} crash upload: a render sent to the staging root"
    grep -q 'not to this machine' "$dir/up-staging.err" 2> /dev/null \
        && pass "${platform:-windows} crash upload: the staging root is taken, and a render still sends nowhere" \
        || fail "${platform:-windows} crash upload: the staging root: $(head -c 300 "$dir/up-staging.err" 2> /dev/null)"
    [ "$(stub_requests)" = "$before" ] && pass "${platform:-windows} crash upload: nothing sent by the refused renders" || fail "${platform:-windows} crash upload: the refused renders sent $(( $(stub_requests) - before ))"
    # No upload: the save in the zip for GitHub when it fits, never over 25 MB.
    $r "$w${sep}up-plain.png" --zip "$w${sep}up-plain.zip" --log "$w${sep}up-in${sep}Player.log" --save "$w${sep}up-in${sep}Moo Colony (2).sav" \
        && python3 -I -c "import sys, zipfile; sys.exit(sorted(zipfile.ZipFile(sys.argv[1]).namelist()) != ['Moo Colony (2).sav', 'Player.log'])" "$dir/up-plain.zip" \
        && pass "${platform:-windows} crash window zip: the save, without an upload" || fail "${platform:-windows} crash window zip: no save without an upload"
    $r "$w${sep}up-plainbig.png" --zip "$w${sep}up-plainbig.zip" --log "$w${sep}up-in${sep}Player.log" --save "$w${sep}up-in${sep}Kolonie Größe.sav" \
        && python3 -I -c "import sys, zipfile; sys.exit(zipfile.ZipFile(sys.argv[1]).namelist() != ['Player.log'])" "$dir/up-plainbig.zip" \
        && pass "${platform:-windows} crash window zip: no save over 25 MB, without an upload" || fail "${platform:-windows} crash window zip: a save over 25 MB without an upload"
    # Report's upload's states, drawn (Uploading…, uploaded with no zip shown, the failure line
    # over the zip), and Send's (Sending…, Sent, the failure).
    local state theme
    for state in uploading uploaded failed; do
        for theme in light dark; do
            $r "$w${sep}state-$state-$theme.png" --theme "$theme" --scale 1 --sample gpu --upload-state "$state" || { fail "${platform:-windows} crash upload: $state $theme render (${render_why:-})"; continue; }
            if [ "$theme" = light ]; then png_check "upload $state, light" "$dir/state-$state-$theme.png" 440 F7F4ED FFFCF6 F7F4ED
            else png_check "upload $state, dark" "$dir/state-$state-$theme.png" 440 100C0A 191512 1D1A17; fi
        done
    done
    for state in sending sent failed; do
        $r "$w${sep}send-$state.png" --theme dark --scale 1 --sample gpu --send-state "$state" && png_check "report $state, dark" "$dir/send-$state.png" 440 100C0A 191512 1D1A17 \
            || fail "${platform:-windows} crash report: $state render (${render_why:-})"
    done
}
# The Linux crash window: offscreen renders (as Windows'), the zip and the link; then live under
# Xvfb (no window manager, so the keys reach the window under the pointer, the screen's center,
# where it opens): a crash with the window on, a note typed, Enter (Report on GitHub: the zip, its
# copy in Downloads, the link opened, recorded through ONI_MOONO_CRASH_OPEN), Esc (the watcher
# ends with the game's status). Then again as a release (ONI_MOONO_CRASH_UPLOAD_VERSION, with the
# stub): Tab to Send without a GitHub account and Space (the upload and the report), Tab to
# Report and Enter (the issue with the crash ID, no second upload, no zip in Downloads).
# The crash window's languages besides English and Chinese (crash_window.c's cw_strings), each
# rendered on both platforms.
crash_languages="ko ru de pt ja fr es"
linux_crash_window() {
    local platform=linux lstage="$tmp/window"
    mkdir -p "$lstage"
    lrender() { timeout 60 "$player" --crash-dialog-render "$@" 2> "${render_err:-/dev/null}" < /dev/null; }
    # The Gassy Moo left of the headline, as on Windows: 88 x 56 DIPs under the 32-DIP title bar.
    lrender "$lstage/dark.png" --theme dark --scale 1.5 --sample gpu --details-open && png_check "dark, 150%, details" "$lstage/dark.png" 660 100C0A 191512 1D1A17 30,78,162,162 \
        || fail "linux crash window: dark render"
    lrender "$lstage/light.png" --theme light --scale 1.25 --sample managed --language zh --reported && png_check "light, 125%, Chinese" "$lstage/light.png" 550 F7F4ED FFFCF6 F7F4ED \
        || fail "linux crash window: light render"
    # The game's other languages, both pages (their glyphs from fontconfig's fonts for them).
    local lang
    for lang in $crash_languages; do
        lrender "$lstage/$lang.png" --theme dark --scale 1 --sample managed --language "$lang" --details-open \
            && png_check "dark, 100%, $lang, details" "$lstage/$lang.png" 440 100C0A 191512 1D1A17 || fail "linux crash window: $lang render"
        lrender "$lstage/blocked-$lang.png" --theme light --scale 1 --sample blocked --language "$lang" \
            && png_check "blocked file, light, $lang" "$lstage/blocked-$lang.png" 440 F7F4ED FFFCF6 F7F4ED 20,52,108,108 || fail "linux crash window: blocked $lang render"
    done
    # The failures Moono reports itself (cw_report.failure), in every language.
    local failure
    for failure in sandbox graphics write; do
        for lang in en zh $crash_languages; do
            lrender "$lstage/$failure-$lang.png" --theme dark --scale 1 --sample "$failure" --language "$lang" \
                && png_check "$failure failure, dark, $lang" "$lstage/$failure-$lang.png" 440 100C0A 191512 1D1A17 || fail "linux crash window: $failure $lang render"
        done
    done
    lrender "$lstage/text.png" --theme dark --scale 1 --text-size 2.25 --sample managed --details-open && png_check "dark, 100%, text size 225%" "$lstage/text.png" 715 100C0A 191512 1D1A17 \
        || fail "linux crash window: text size render"
    zip_input "$lstage/zip-in"
    lrender "$lstage/zip.png" --zip "$lstage/crash.zip" --log "$lstage/zip-in/Player.log" --dump "$lstage/zip-in/crash-20261107-141502.dmp" \
        --url "$lstage/url.txt" --note "$(printf 'what I was doing %.0s' $(seq 600))" || fail "linux crash window: zip and link"
    zip_checks "$lstage" 'Crash: SIGSEGV (invalid memory access) in libnvidia-glcore.so.580.95.05' 'SIGSEGV (invalid memory access) in libnvidia-glcore.so.580.95.05'
    hang_dump_cases lrender "$lstage" "$lstage" /
    # The page for a file Windows blocked lays out the same here (#135): the Gassy Moo, the README's link.
    lrender "$lstage/blocked.png" --theme light --scale 1 --sample blocked --url "$lstage/blocked-url.txt" \
        && png_check "blocked file, light" "$lstage/blocked.png" 440 F7F4ED FFFCF6 F7F4ED 20,52,108,108 || fail "linux crash window: blocked render"
    local link; link=$(cat "$lstage/blocked-url.txt" 2> /dev/null) || true
    [ "$link" = 'https://github.com/tigin-backwards/oni-moono#unsigned-releases' ] && pass "linux crash window: a blocked file's button opens the README, no issue" \
        || fail "linux crash window: a blocked file's link: ${link:-none}"
    upload_input "$lstage/up-in"
    upload_cases lrender "$lstage" "$lstage" /
    if ! command -v Xvfb > /dev/null; then echo "linux crash window live: skipped, no Xvfb"; return; fi
    local display xpid gpid status=0 shown=no
    mkdir -p "$lstage/fb" "$lstage/home/Downloads" "$lstage/live"
    start_xvfb -fbdir "$lstage/fb" || { fail "linux crash window live: Xvfb did not start"; return; }
    # The upload on, to the stub: the debug player is a commit build, no release, so nothing is
    # sent and the zip is offered as before. The save the game gave (ONI_MOONO_TEST_SAVE stands in
    # for SaveLoader) is in it.
    local sent; sent=$(stub_requests)
    DISPLAY="$display" HOME="$lstage/home" ONI_MOONO_CRASH_DIALOG=on ONI_MOONO_CRASH_OPEN="$lstage/opened.txt" \
        ONI_MOONO_CRASH_UPLOAD=on ONI_MOONO_CRASH_UPLOAD_URL="http://127.0.0.1:${stub_port:-9}/linux/ok/api/moono" \
        ONI_MOONO_TEST_SAVE="$lstage/up-in/Moo Colony (2).sav" \
        "$player" --game "$game" --run-home "$lstage/live" --log "$lstage/live/Player.log" --headless --frames 300 --game-tweak none --splash none \
        --test-native-crash main > /dev/null 2>&1 < /dev/null & gpid=$!
    # Until the window shows or the game has ended: a loaded machine takes its time.
    for _ in $(seq 600); do sleep 0.1; shown=$(xvfb "$display" shown "$lstage/fb"); [ "$shown" = yes ] && break; kill -0 $gpid 2> /dev/null || break; done
    [ "$shown" = yes ] && pass "linux crash window live: shown" || fail "linux crash window live: not shown"
    sleep 0.5
    # Ctrl+Backspace takes "two words" back off (#188), Backspace the space before them.
    xvfb "$display" keys "text:Checking the crash window two words" ctrl+BackSpace ctrl+BackSpace BackSpace ctrl+a ctrl+c; sleep 0.5
    # A program that pastes the copied text and closes before the answer: X's error for it once
    # ended the window with exit code 1.
    [ "$(xvfb "$display" paste)" = yes ] && kill -0 $gpid 2> /dev/null && pass "linux crash window live: open after a paste whose window has gone" \
        || fail "linux crash window live: nothing copied, or closed by a paste whose window has gone"
    xvfb "$display" keys Return; sleep 1.5
    xvfb "$display" keys Escape
    for _ in $(seq 100); do kill -0 $gpid 2> /dev/null || break; sleep 0.1; done
    kill -0 $gpid 2> /dev/null && { fail "linux crash window live: Esc did not close it"; kill $gpid; }
    wait $gpid || status=$?
    kill "$xpid" 2> /dev/null; wait "$xpid" 2> /dev/null || true
    [ $status -eq 139 ] && pass "linux crash window live: the watcher ends with the game's 139" || fail "linux crash window live: exit $status"
    local zip; zip=$(ls "$lstage"/live/OniMoono-crash-*.zip 2> /dev/null | head -1) || true
    if [ -n "$zip" ] && python3 -I -c "import sys, zipfile; z = zipfile.ZipFile(sys.argv[1]); sys.exit(z.testzip() is not None or sorted(n[:6] for n in z.namelist()) != ['Moo Co', 'Player', 'crash-'])" "$zip"; then
        pass "linux crash window live: the zip ($(du -k "$zip" | cut -f1) KB, the log, the dump and the save)"
    else fail "linux crash window live: zip ${zip:-none}"; fi
    [ -n "$zip" ] && cmp -s "$zip" "$lstage/home/Downloads/$(basename "$zip")" && pass "linux crash window live: a copy in Downloads" || fail "linux crash window live: no copy in Downloads"
    expect "linux crash window live: the issue opened" "$lstage/opened.txt" '^url https://github\.com/tigin-backwards/oni-moono/issues/new\?template=crash\.yml&title=Crash%3A%20SIGSEGV.*&doing=Checking%20the%20crash%20window$'
    [ "$(stub_requests)" = "$sent" ] && pass "linux crash window live: no upload from a commit build" || fail "linux crash window live: a commit build uploaded"
    [ -n "${stub_port:-}" ] || return
    # Its run home in a folder named as the user, with HOME elsewhere (as a test run's): the
    # watcher's lines hide the name as the log's own lines do (`<user>`), the dump's path too.
    local me live2; me=$(id -un); live2="$lstage/$me/live2"
    mkdir -p "$lstage/home2/Downloads" "$live2"
    start_xvfb -fbdir "$lstage/fb" || { fail "linux crash window live send: Xvfb did not start"; return; }
    status=0 shown=no
    DISPLAY="$display" HOME="$lstage/home2" ONI_MOONO_CRASH_DIALOG=on ONI_MOONO_CRASH_OPEN="$lstage/opened2.txt" \
        ONI_MOONO_CRASH_UPLOAD=on ONI_MOONO_CRASH_UPLOAD_URL="http://127.0.0.1:$stub_port/linux/ok-live/api/moono" ONI_MOONO_CRASH_UPLOAD_VERSION=v2026.11.06.01 \
        ONI_MOONO_TEST_SAVE="$lstage/up-in/Moo Colony (2).sav" \
        "$player" --game "$game" --run-home "$live2" --log "$live2/Player.log" --headless --frames 300 --game-tweak none --splash none \
        --test-native-crash main > /dev/null 2>&1 < /dev/null & gpid=$!
    # Until the window shows or the game has ended: a loaded machine takes its time.
    for _ in $(seq 600); do sleep 0.1; shown=$(xvfb "$display" shown "$lstage/fb"); [ "$shown" = yes ] && break; kill -0 $gpid 2> /dev/null || break; done
    [ "$shown" = yes ] && pass "linux crash window live send: shown" || fail "linux crash window live send: not shown"
    sleep 0.5
    # from the note: the dump's box, Close, Report, the link
    xvfb "$display" keys "text:Checking the crash window" Tab Tab Tab Tab space; sleep 2.5
    # Sending moved the focus to Close: Tab to Report
    xvfb "$display" keys Tab Return; sleep 1.5
    xvfb "$display" keys Escape
    for _ in $(seq 100); do kill -0 $gpid 2> /dev/null || break; sleep 0.1; done
    kill -0 $gpid 2> /dev/null && { fail "linux crash window live send: Esc did not close it"; kill $gpid; }
    wait $gpid || status=$?
    kill "$xpid" 2> /dev/null; wait "$xpid" 2> /dev/null || true
    local verdict; verdict=$(python3 -I - "$stub_dir" "$me" "$lstage/opened2.txt" <<'PY'
import json, os, sys, urllib.parse
d, me, opened = sys.argv[1], sys.argv[2], sys.argv[3]
mine = [r for r in (json.loads(l) for l in open(os.path.join(d, 'requests.jsonl'))) if r['path'].startswith('/linux/ok-live/')]
kinds = [('PUT' if '/put/' in r['path'] else r['path'].split('?')[0].rsplit('/', 1)[1]) for r in mine]
if kinds != ['start', 'PUT', 'finish', 'crash-report']: print('requests %s' % kinds); sys.exit()
f = json.loads(open(os.path.join(d, 'body-%d.bin' % mine[-1]['n']), 'rb').read())
if f['doing'] != 'Checking the crash window' or f['id'] != '2026-11-29-1a2b3c4d': print('report %s %s' % (f['id'], f['doing'])); sys.exit()
# The report's details: the dump line with the user name hidden (a name under 3 characters
# LogScrubber leaves alone), no start-up line; the issue form's (no record lines) neither.
dump = [l for l in f['details'].split('\n') if l.startswith('native crash dump: ')]
if not dump: print('report details: no dump line: %r' % f['details'][-400:]); sys.exit()
if len(me) >= 3 and '/<user>/live2/crash-' not in dump[0]: print('report details: %r' % dump[0]); sys.exit()
u = open(opened, encoding='utf-8').read()
issue = urllib.parse.parse_qs(urllib.parse.urlsplit(u[4:] if u.startswith('url ') else u).query).get('details', [''])[0]
for where, details in (('report', f['details']), ('issue', issue)):
    if len(me) >= 3 and '/%s/' % me in details: print('%s details name the user' % where); sys.exit()
    if 'native crashes:' in details: print('%s details: the start-up line' % where); sys.exit()
print('ok')
PY
)
    [ "$verdict" = ok ] && pass "linux crash window live send: one upload, then the report with the note, paths hidden" || fail "linux crash window live send: $verdict"
    if [ ${#me} -ge 3 ]; then
        refuse "linux crash window live send: the user name hidden in Player.log" "$live2/Player.log" "/$me/"
        expect "linux crash window live send: the dump line with <user>" "$live2/Player.log" '^\[engine\] native crash dump: .*/<user>/live2/crash-[0-9]{8}-[0-9]{6}\.dmp '
    fi
    expect "linux crash window live send: the start-up line" "$live2/Player.log" '^\[engine\] native crashes: recorded in this log by a watcher process'
    refuse "linux crash window live send: no 'no crash window' with ONI_MOONO_CRASH_DIALOG=on" "$live2/Player.log" 'native crashes: .*no crash window'
    expect "linux crash window live send: Report after it opens the issue with the crash ID" "$lstage/opened2.txt" \
        '^url https://github\.com/tigin-backwards/oni-moono/issues/new\?template=crash\.yml&title=Crash%3A%20SIGSEGV.*&doing=Checking%20the%20crash%20window&zip=Uploaded%20privately.*2026-11-29-1a2b3c4d'
    [ -z "$(ls "$lstage/home2/Downloads")" ] && pass "linux crash window live send: no zip offered after the upload" || fail "linux crash window live send: a zip in Downloads"
    [ $status -eq 139 ] && pass "linux crash window live send: the watcher ends with the game's 139" || fail "linux crash window live send: exit $status"
}
crash_window() {
    local exe="$stage/host/OniMoono.exe"
    # render ARGS...: the window drawn offscreen. Started again once when WSL's interop gave up on
    # its start (wsl_interop_failed), unless render_retry=0; $render_why: a failure's status and
    # standard error.
    render() {
        local err="${render_err:-$stage/render.err}" rc try
        for try in 1 2; do
            rc=0; (cd /mnt/c && timeout 60 "$exe" --crash-dialog-render "$@" 2> "$err") || rc=$?
            [ $rc -ne 0 ] && [ $try = 1 ] && [ "${render_retry:-1}" = 1 ] && wsl_interop_failed "$err" || break
            echo "render: WSL's interop did not start it ($(grep -am1 ERROR "$err" | tr -d '\r')): again" >&2
        done
        render_why="exit $rc: $(head -c 300 "$err" 2> /dev/null | tr '\r\n' '  ')"
        return $rc
    }
    # The Gassy Moo left of the headline: 88 x 56 DIPs under the 32-DIP title bar.
    render "$wstage\\dark.png" --theme dark --scale 1.5 --sample gpu --details-open && png_check "dark, 150%, details" "$stage/dark.png" 660 100C0A 191512 1D1A17 30,78,162,162 \
        || fail "windows crash window: dark render ($render_why)"
    render "$wstage\\light.png" --theme light --scale 1.25 --sample managed --language zh --reported && png_check "light, 125%, Chinese" "$stage/light.png" 550 F7F4ED FFFCF6 F7F4ED \
        || fail "windows crash window: light render ($render_why)"
    local lang
    for lang in $crash_languages; do
        render "$wstage\\$lang.png" --theme dark --scale 1 --sample managed --language "$lang" --details-open \
            && png_check "dark, 100%, $lang, details" "$stage/$lang.png" 440 100C0A 191512 1D1A17 || fail "windows crash window: $lang render ($render_why)"
        render "$wstage\\blocked-$lang.png" --theme light --scale 1 --sample blocked --language "$lang" \
            && png_check "blocked file, light, $lang" "$stage/blocked-$lang.png" 440 F7F4ED FFFCF6 F7F4ED 20,52,108,108 || fail "windows crash window: blocked $lang render ($render_why)"
    done
    # The failures Moono reports itself (cw_report.failure), in every language.
    local failure
    for failure in sandbox graphics write; do
        for lang in en zh $crash_languages; do
            render "$wstage\\$failure-$lang.png" --theme dark --scale 1 --sample "$failure" --language "$lang" \
                && png_check "$failure failure, dark, $lang" "$stage/$failure-$lang.png" 440 100C0A 191512 1D1A17 || fail "windows crash window: $failure $lang render ($render_why)"
        done
    done
    # Windows' text size at its largest: the window widens by half as much (440 x 1.625).
    render "$wstage\\text.png" --theme dark --scale 1 --text-size 2.25 --sample managed --details-open && png_check "dark, 100%, text size 225%" "$stage/text.png" 715 100C0A 191512 1D1A17 \
        || fail "windows crash window: text size render ($render_why)"
    # The zip: a 40 MB log (cut to its head and tail) and a dump of zeros and noise.
    zip_input "$stage/zip-in"
    render "$wstage\\zip.png" --zip "$wstage\\crash.zip" --log "$wstage\\zip-in\\Player.log" --dump "$wstage\\zip-in\\crash-20261107-141502.dmp" \
        --url "$wstage\\url.txt" --note "$(printf 'what I was doing %.0s' $(seq 600))" || fail "windows crash window: zip and link"
    zip_checks "$stage" 'Crash: 0xC0000005 (access violation) in nvoglv64.dll' '0xC0000005 (access violation) in nvoglv64.dll'
    # A file Windows' application control blocked (#135): a different page, with the Gassy Moo, and its
    # button the README's link, not an issue.
    render "$wstage\\blocked.png" --theme light --scale 1 --sample blocked --url "$wstage\\blocked-url.txt" \
        && png_check "blocked file, light" "$stage/blocked.png" 440 F7F4ED FFFCF6 F7F4ED 20,52,108,108 || fail "windows crash window: blocked render ($render_why)"
    render "$wstage\\blocked-dark.png" --theme dark --scale 2 --sample blocked --details-open \
        && png_check "blocked file, dark, 200%, details" "$stage/blocked-dark.png" 880 100C0A 191512 1D1A17 40,104,216,216 || fail "windows crash window: blocked dark render ($render_why)"
    # A hang Windows ended (#136): the window with the watcher's hang dump, which the zip holds.
    python3 -I - "$stage/hang-in" <<'PY'
import os, random, sys
os.makedirs(sys.argv[1], exist_ok=True); random.seed(9)
open(os.path.join(sys.argv[1], 'Player.log'), 'wb').write(b'[engine] native crash: the window stopped answering Windows 37 s before the end\r\n')
open(os.path.join(sys.argv[1], 'hang-20261107-141455.dmp'), 'wb').write(b'MDMP' + random.randbytes(1 << 18))
PY
    render "$wstage\\hang.png" --theme dark --scale 1 --sample hang --details-open --zip "$wstage\\hang.zip" --log "$wstage\\hang-in\\Player.log" \
        --dump "$wstage\\hang-in\\hang-20261107-141455.dmp" --url "$wstage\\hang-url.txt" \
        && png_check "hang, dark, 100%, details" "$stage/hang.png" 440 100C0A 191512 1D1A17 || fail "windows crash window: hang render ($render_why)"
    local hung; hung=$(python3 -I - "$stage/hang.zip" "$stage/hang-in" "$stage/hang-url.txt" <<'PY'
import os, sys, urllib.parse, zipfile
z = zipfile.ZipFile(sys.argv[1])
if z.read('hang-20261107-141455.dmp') != open(os.path.join(sys.argv[2], 'hang-20261107-141455.dmp'), 'rb').read(): print('dump differs'); sys.exit()
q = urllib.parse.parse_qs(urllib.parse.urlsplit(open(sys.argv[3], encoding='utf-8').read()).query)
title = 'Crash: 0xCFFFFFFF (ended by Windows as not responding (a hang))'
print('ok' if q.get('title') == [title] else 'title %s' % q.get('title'))
PY
) || true
    [ "${hung%% *}" = ok ] && pass "windows crash window: a hang's zip holds its hang dump, titled as a hang" || fail "windows crash window: hang zip: ${hung:-none}"
    hang_dump_cases render "$wstage" "$stage" "\\"
    local link; link=$(cat "$stage/blocked-url.txt" 2> /dev/null) || true
    [ "$link" = 'https://github.com/tigin-backwards/oni-moono#unsigned-releases' ] && pass "windows crash window: a blocked file's button opens the README, no issue" \
        || fail "windows crash window: a blocked file's link: ${link:-none}"
    upload_input "$stage/up-in"
    upload_cases render "$wstage" "$stage" "\\"
}

# The Linux crash window on the accessibility bus (crash_a11y_linux.c): a session bus and
# at-spi2-core's own of this check, the window shown while assistive technology is off (it must
# stay off the bus), then on (ScreenReaderEnabled, as Orca sets it), read and driven through
# libatspi, the library Orca uses: the tree, Show details pressed, the check box toggled, the
# note and a selection in it set, the focus events, Close pressed. Skipped without at-spi2-core or libatspi.
linux_crash_window_a11y() {
    local launcher=/usr/libexec/at-spi-bus-launcher
    [ -x "$launcher" ] || launcher=/usr/lib/at-spi2-core/at-spi-bus-launcher
    if ! command -v Xvfb > /dev/null || ! command -v dbus-daemon > /dev/null || ! command -v gdbus > /dev/null || [ ! -x "$launcher" ] \
        || ! python3 -I -c 'import ctypes; ctypes.CDLL("libatspi.so.0")' 2> /dev/null; then
        echo "linux crash window accessibility: skipped, no at-spi2-core"; return
    fi
    local lstage="$tmp/a11y" display xpid gpid bpid lpid mpid status=0 addr
    mkdir -p "$lstage/home/Downloads" "$lstage/live" "$lstage/run"
    chmod 700 "$lstage/run"
    # A session bus that starts nothing by activation: with the standard one, the GetAddress call
    # below could start a second at-spi-bus-launcher (the bus's service file) before this one owns
    # org.a11y.Bus, reading the user's dconf; won by it, assistive technology could be on from the
    # start, and the ScreenReaderEnabled set below written to the user's settings.
    printf '%s\n' '<busconfig><type>session</type>' "<listen>unix:dir=$lstage</listen><auth>EXTERNAL</auth>" \
        '<policy context="default"><allow send_destination="*" eavesdrop="true"/><allow eavesdrop="true"/><allow own="*"/></policy>' \
        '</busconfig>' > "$lstage/bus.conf"
    dbus-daemon --config-file="$lstage/bus.conf" --fork --nopidfile --print-address=3 --print-pid=4 3> "$lstage/bus.txt" 4> "$lstage/bus.pid" \
        || { fail "linux crash window accessibility: no session bus"; return; }
    bpid=$(cat "$lstage/bus.pid")
    (
        export DBUS_SESSION_BUS_ADDRESS; DBUS_SESSION_BUS_ADDRESS=$(head -1 "$lstage/bus.txt")
        # at-spi's settings in memory (never the user's dconf), its socket in a folder of the check's
        unset AT_SPI_BUS_ADDRESS
        export GSETTINGS_BACKEND=memory XDG_RUNTIME_DIR="$lstage/run"
        start_xvfb || { echo "FAIL Xvfb did not start"; exit; }
        "$launcher" --launch-immediately > /dev/null 2>&1 & lpid=$!
        for _ in $(seq 50); do addr=$(gdbus call --session -d org.a11y.Bus -o /org/a11y/bus -m org.a11y.Bus.GetAddress 2> /dev/null) && break; sleep 0.1; done
        addr=$(sed -E "s/^\('(.*)',\)$/\1/" <<< "$addr")
        dbus-monitor --address "$addr" "type='signal',interface='org.a11y.atspi.Event.Object'" > "$lstage/events.txt" 2>&1 & mpid=$!
        DISPLAY="$display" HOME="$lstage/home" ONI_MOONO_CRASH_DIALOG=on ONI_MOONO_CRASH_OPEN="$lstage/opened.txt" ONI_MOONO_CRASH_WINDOW_SECONDS=90 \
            "$player" --game "$game" --run-home "$lstage/live" --log "$lstage/live/Player.log" --headless --frames 300 --game-tweak none --splash none \
            --test-native-crash main > /dev/null 2> "$lstage/player.err" < /dev/null & gpid=$!
        AT_SPI_BUS_ADDRESS="$addr" DISPLAY="$display" python3 -I - "$gpid" "$DBUS_SESSION_BUS_ADDRESS" 2> /dev/null <<'PY'
import ctypes, os, subprocess, sys, time
gpid = int(sys.argv[1])
a = ctypes.CDLL('libatspi.so.0'); g = ctypes.CDLL('libglib-2.0.so.0')
P, I = ctypes.c_void_p, ctypes.c_int
class Rect(ctypes.Structure): _fields_ = [('x', I), ('y', I), ('w', I), ('h', I)]
def fn(name, res, *args):
    f = getattr(a, name); f.restype = res; f.argtypes = list(args); return f
desktop = fn('atspi_get_desktop', P, I); count = fn('atspi_accessible_get_child_count', I, P, P)
child = fn('atspi_accessible_get_child_at_index', P, P, I, P); name = fn('atspi_accessible_get_name', P, P, P)
role = fn('atspi_accessible_get_role_name', P, P, P); states = fn('atspi_accessible_get_state_set', P, P)
has = fn('atspi_state_set_contains', I, P, I); action = fn('atspi_accessible_get_action_iface', P, P)
act = fn('atspi_action_do_action', I, P, I, P); text = fn('atspi_accessible_get_text_iface', P, P)
chars = fn('atspi_text_get_character_count', I, P, P); get_text = fn('atspi_text_get_text', P, P, I, I, P)
edit = fn('atspi_accessible_get_editable_text_iface', P, P); set_text = fn('atspi_editable_text_set_text_contents', I, P, ctypes.c_char_p, P)
comp = fn('atspi_accessible_get_component_iface', P, P); extents = fn('atspi_component_get_extents', ctypes.POINTER(Rect), P, I, P)
clear = fn('atspi_accessible_clear_cache', None, P)
add_sel = fn('atspi_text_add_selection', I, P, I, I, P); n_sel = fn('atspi_text_get_n_selections', I, P, P)
g.g_free.argtypes = [P]
a.atspi_init()
def s(p):
    if not p: return ''
    v = ctypes.cast(p, ctypes.c_char_p).value.decode('utf-8', 'replace'); g.g_free(p); return v
def app():
    d = desktop(0)
    for i in range(count(d, None)):
        c = child(d, i, None)
        if c and s(name(c, None)) == 'Moono': return c
def kids():
    f = child(app(), 0, None); clear(f)
    out = []
    for i in range(count(f, None)):
        k = child(f, i, None); clear(k); st = states(k)
        t = text(k)
        out.append({'o': k, 'role': s(role(k, None)), 'name': s(name(k, None)), 'focused': has(st, 12), 'checked': has(st, 4),
                    'enabled': has(st, 8), 'text': s(get_text(t, 0, chars(t, None), None)) if t else None})
    return out
def find(role_, start):
    return next((k for k in kids() if k['role'] == role_ and k['name'].startswith(start)), None)
def check(ok, what): print(('ok   ' if ok else 'FAIL ') + what); sys.stdout.flush()
def wait_app(seconds):
    end = time.time() + seconds
    while time.time() < end:
        if app(): return True
        time.sleep(0.25)
    return False
# off: the window up (a second after the crash) and off the bus
time.sleep(4)
check(not app(), 'off the bus while assistive technology is off')
subprocess.run(['gdbus', 'call', '--session', '-d', 'org.a11y.Bus', '-o', '/org/a11y/bus', '-m', 'org.freedesktop.DBus.Properties.Set',
                'org.a11y.Status', 'ScreenReaderEnabled', '<true>'], stdout=subprocess.DEVNULL, env=dict(os.environ, DBUS_SESSION_BUS_ADDRESS=sys.argv[2]))
check(wait_app(20), 'on the bus once a screen reader is on')
if not app(): sys.exit()
f = child(app(), 0, None); r = extents(comp(f), 0, None)
check(s(role(f, None)) == 'frame' and r and r.contents.w > 300, 'a frame with its screen extents')
k = kids()
heading = next((x for x in k if x['role'] == 'heading'), None)
check(heading is not None and heading['text'] == 'The game closed unexpectedly', 'the headline, a heading with its text')
check(any(x['role'] == 'label' and 'SIGSEGV' in (x['text'] or '') for x in k), 'the error line, a label with its text')
check(all(find('push button', n) for n in ('Show details', 'Close', 'Report on GitHub')), 'Show details, Close and Report on GitHub, push buttons')
note = next((x for x in k if x['role'] == 'text'), None)
check(note is not None and note['focused'] and edit(note['o']), 'the note, an editable text with the focus')
b = find('push button', 'Show details')
check(b and act(action(b['o']), 0, None), 'Show details pressed')
time.sleep(0.5)
check(any(x['role'] == 'label' and 'Files:' in (x['text'] or '') for x in kids()), 'the details shown, a label with their text')
c = find('check box', '')
was = c and c['checked']
check(c and act(action(c['o']), 0, None), 'the check box pressed')
time.sleep(0.5)
c = find('check box', '')
check(c and c['checked'] != was and c['focused'], 'the check box toggled and focused')
note = next((x for x in kids() if x['role'] == 'text'), None)
check(note and set_text(edit(note['o']), b'Checking the crash window', None), 'the note set')
time.sleep(0.5)
note = next((x for x in kids() if x['role'] == 'text'), None)
check(note and note['text'] == 'Checking the crash window', 'the note read back')
check(note and add_sel(text(note['o']), 0, 8, None), 'a selection in the note set')
time.sleep(0.5)
note = next((x for x in kids() if x['role'] == 'text'), None)
check(note and n_sel(text(note['o']), None) == 1, 'the selection read back')
c = find('push button', 'Close')
check(c and act(action(c['o']), 0, None), 'Close pressed')
end = time.time() + 10
while time.time() < end:
    try: os.kill(gpid, 0)
    except OSError: break
    time.sleep(0.1)
PY
        wait $gpid || status=$?
        [ $status -eq 139 ] && echo "ok   the watcher ends with the game's 139" || echo "FAIL the watcher's exit $status"
        sleep 0.3
        grep -q 'string "focused"' "$lstage/events.txt" && grep -q 'string "checked"' "$lstage/events.txt" && grep -q 'string "insert"' "$lstage/events.txt" \
            && echo "ok   the focus, check and text events" || echo "FAIL the events: $(grep -c member= "$lstage/events.txt") signals"
        kill "$mpid" "$lpid" "$xpid" 2> /dev/null; wait "$xpid" 2> /dev/null || true
    ) > "$lstage/results.txt"
    kill "$bpid" 2> /dev/null || true
    local line
    while IFS= read -r line; do
        case "$line" in
            "ok   "*) pass "linux crash window accessibility: ${line#ok   }" ;;
            "FAIL "*) fail "linux crash window accessibility: ${line#FAIL }" ;;
        esac
    done < "$lstage/results.txt"
    grep -q . "$lstage/results.txt" || fail "linux crash window accessibility: no results"
}

[ -n "${linux_launcher:-}" ] && linux_crash_window
[ -n "${linux_launcher:-}" ] && linux_crash_window_a11y

[ "$which" = mac ] && source "$root/scripts/check-native-crash-mac.sh"

if [ "$which" = windows ] || [ "$which" = both ]; then
    host="$root/out/win/host/OniMoono.exe"
    if [ ! -f "$host" ] || ! command -v powershell.exe > /dev/null; then
        echo "windows skipped: no out/win/host/OniMoono.exe (scripts/build-windows.sh) or no Windows"
    else
        wtemp="$(win_echo TEMP)"
        [ -n "$wtemp" ] || { echo "FAIL windows: no %TEMP% from cmd.exe"; exit 1; }
        wstage="$wtemp\\oni-moono-crash-check-$$"
        stage="$(wslpath "$wstage")"
        rm -rf "$stage"; mkdir -p "$stage"
        cp -r "$root/out/win/host" "$stage/host"
        trap 'rm -rf "$stage"; [ -n "${tmp:-}" ] && rm -rf "$tmp"' EXIT
        wgame="${ONI_WIN_GAME_DIR:-C:\\Program Files (x86)\\Steam\\steamapps\\common\\OxygenNotIncluded}"
        profile="$(win_echo USERPROFILE)"
        # run CASE [redirect]: one player, in its own run home; with redirect, its standard error
        # to a file (as a terminal's 2> does), else no standard streams (as Steam starts it).
        run() {
            # shellcheck disable=SC2016  # PowerShell's $true, written literally
            local home="$wstage\\${name:-$1${2:+-$2}${extra:+-full}}" shell='$true' redirect='' env=''
            # shellcheck disable=SC2016  # PowerShell's $env, written literally
            [ -n "${wer_off:-}" ] && env="\$env:ONI_MOONO_WER_HELPER = 'off';"
            [ -n "${positional:-}" ] && env="$env \$env:ONI_TEST_WER_POSITIONAL = '1';"
            [ -n "${no_read:-}" ] && env="$env \$env:ONI_TEST_DUMP_NO_READ = '1';"
            [ -n "${add_ms:-}" ] && env="$env \$env:ONI_TEST_DUMP_ADD_MS = '$add_ms';"
            [ -n "${dac:-}" ] && env="$env \$env:ONI_MOONO_DUMP_DAC = '$dac';"
            # shellcheck disable=SC2016  # PowerShell's $false and $psi, written literally
            [ -n "${2:-}" ] && { shell='$false'; redirect="\$psi.RedirectStandardError = \$true;"; }
            local case="${name:-$1${2:+-$2}${extra:+-full}}" try
            dir="$stage/$case/AppData/LocalLow/Klei/Oxygen Not Included"
            log="$dir/Player.log"
            # Started again once when WSL's interop gave up on PowerShell's start and no game ran.
            for try in 1 2; do
            (cd /mnt/c && timeout 300 powershell.exe -NoProfile -Command "
                $env
                \$psi = New-Object System.Diagnostics.ProcessStartInfo
                \$psi.FileName = '$wstage\\${hostdir:-host}\\OniMoono.exe'
                \$psi.Arguments = '--game \"$wgame\" --run-home \"$home\" --test-native-crash $1 ${extra:-} ${play:-}'
                \$psi.UseShellExecute = $shell; $redirect
                \$p = [System.Diagnostics.Process]::Start(\$psi)
                if (-not \$psi.UseShellExecute) { Set-Content -Path '$home-stderr.txt' -Value \$p.StandardError.ReadToEnd() }
                \$p.WaitForExit()" > /dev/null 2> "$stage/$case.pserr") || true
            # The watcher writes once the game has gone.
            for _ in $(seq 50); do grep -q 'native crash: the process ended\|test native crash: the null\|\] hang: \|the watcher ended no hang' "$log" 2> /dev/null && break; sleep 0.2; done
            [ ! -f "$log" ] && [ $try = 1 ] && wsl_interop_failed "$stage/$case.pserr" || break
            echo "windows $1: WSL's interop did not start PowerShell ($(grep -am1 ERROR "$stage/$case.pserr" | tr -d '\r')): again" >&2
            done
            [ -f "$log" ] || { fail "windows $1: no Player.log ($(tail -c 300 "$stage/$case.pserr" 2> /dev/null | tr '\r\n' '  '))"; return 1; }
            dump=$(ls -td "$dir"/crash-*.dmp 2> /dev/null | head -1) || true
            hdump=$(ls -td "$dir"/hang-*.dmp 2> /dev/null | head -1) || true
        }
        crashed() { # crashed CASE CODE [THREAD]: the fault line, its stack, the end, the dump
            expect "windows $1: fault line" "$log" "native crash: $2 [a-z -]+ .* in [A-Za-z0-9_.]+\+0x[0-9A-F]+ \([0-9.]+, [^)]+\) on thread [0-9]+${3:-}"
            expect "windows $1: stack" "$log" 'native crash stack: [A-Za-z0-9_.]+\+0x'
            expect "windows $1: end" "$log" "native crash: the process ended with $2"
            expect "windows $1: system commit" "$log" 'native crash: system commit [0-9]+\.[0-9] of [0-9]+\.[0-9] GB, kernel pool [0-9]+\.[0-9] GB paged / [0-9]+\.[0-9] GB nonpaged, [0-9]{1,3}(,[0-9]{3})* handles at the end'
            dumped "$1" "$2"
        }
        dumped() { # dumped CASE CODE|none: the dump line, the file and its exception
            expect "windows $1: dump line" "$log" 'native crash dump: .*crash-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB\)'
            # the run home under %TEMP%, in the profile
            # shellcheck disable=SC1003  # a backslash in a regex, not a quote escape
            expect "windows $1: dump path hidden" "$log" 'native crash dump: %USERPROFILE%\\'
            if [ -n "$dump" ]; then
                local code; code=$(dump_exception "$dump")
                [ "$code" = "$2" ] && pass "windows $1: dump exception $code ($(du -k "$dump" | cut -f1) KB)" || fail "windows $1: dump exception $code, not $2"
                local handles; handles=$(dump_handles "$dump")
                [[ "$handles" =~ ^[0-9]+\ handles\ \([1-9][0-9]*\ with\ a\ type\),\ [1-9][0-9]*\ events\ \([1-9] ]] && pass "windows $1: dump holds the handles ($handles)" || fail "windows $1: dump: $handles"
            else fail "windows $1: no dump"; fi
        }
        # shellcheck disable=SC1003,SC2001  # backslashes in a regex, not quote escapes; sed escapes each one
        run main && { crashed main 0xC0000005 ' \(main\)'; expect "windows main: runtime text" "$log" 'native crash: runtime:    at OniMoono.TestHooks.NativeCrashTest.Fault'
            expect "windows main: paths hidden" "$log" 'in OniMoonoHost\.dll\+0x[0-9A-F]+ \([0-9.]+, %USERPROFILE%\\'
            refuse "windows main: no profile path" "$log" "$(sed 's/[\\.]/\\&/g' <<< "$profile")"
            [ -n "$dump" ] && { data=$(dump_runtime_data "$dump"); [[ "$data" == coreclr\ data* ]] && pass "windows main: dump holds the runtime's statics ($data)" || fail "windows main: dump: $data"; }; }
        run worker && { crashed worker 0xC0000005 ' "Test worker"'; expect "windows worker: runtime text" "$log" 'native crash: runtime: Fatal error\.'; }
        run thread && crashed thread 0xC0000005 '[[:space:]]*$'
        # After a save has loaded, SimDLL has asked for its own unhandled-exception filter (each
        # SIM_Initialize), which would park the faulting thread for good: set aside, ours stays
        # first, and a fault on a native thread (waited for or not) or inside SimDLL itself ends
        # the game with our record and dump. The save resumed from the menu (windows-run-home.sh),
        # windowed on the second monitor without the focus, with the offline Steam double that
        # owns the save's DLC (windows_steam_double: without it a Spaced Out save loads in
        # base-game mode, where SimDLL fast-fails).
        save="$root/tests/e2e/fixtures/early-base.sav"
        [ -f "$save" ] || save="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/../tests/e2e/fixtures/early-base.sav"
        if [ -f "$save" ] && [ -f "$root/out/win/steamstub/steam_api64.dll" ]; then
            cp -r "$root/out/win/steamstub" "$stage/steamstub"
            play="--native-override steam_api64=$wstage\\steamstub\\steam_api64.dll -screen-fullscreen 0 -monitor 2 --no-focus"
            for kind in thread thread-async sim; do
                bash "$root/scripts/windows-run-home.sh" "$stage/$kind-loaded" "$save" > /dev/null
                cp "$(windows_steam_double "$stage/$kind-loaded")" "$stage/steamstub/steam_api64.dll"
                name=$kind-loaded run "$kind:300" && {
                    expect "windows $kind (loaded): SimDLL's filter set aside" "$log" 'test native crash: crash filters set aside, ours first: SimDLL\.dll [0-9]+'
                    if [ "$kind" = sim ]; then
                        expect "windows sim (loaded): fault in SimDLL" "$log" 'native crash: 0xC0000005 [a-z -]+ .* in SimDLL\.dll\+0x[0-9A-F]+'
                        expect "windows sim (loaded): end" "$log" 'native crash: the process ended with 0xC0000005'
                        # A crash's breadcrumb has no time: it would count on while Windows
                        # Error Reporting holds the process, and read as a stall.
                        expect "windows sim (loaded): breadcrumb" "$log" 'native crash: breadcrumbs: the main thread was in [^;]+ when the game crashed'
                        refuse "windows sim (loaded): breadcrumb without a time" "$log" 'native crash: breadcrumbs: [^;]*for at least'
                        dumped "sim (loaded)" 0xC0000005
                    else crashed "$kind (loaded)" 0xC0000005 '[[:space:]]*$'; fi; }
            done
            # A hang inside a named callback: a script's Update spins in a loaded colony. The
            # watcher's hang line names the callback from the breadcrumbs, and its triage dump
            # gives `moono crash` the main thread's managed stack, down to the spinning method. A
            # framework-dependent player (out/win/host) has no runtime of its own beside it for
            # the watcher's data access library: the installed one's, registered with dbghelp.
            bash "$root/scripts/windows-run-home.sh" "$stage/hang-update" "$save" > /dev/null
            cp "$(windows_steam_double "$stage/hang-update")" "$stage/steamstub/steam_api64.dll"
            dac=$([ -f "$stage/host/coreclr.dll" ] || echo system) name=hang-update run hang-update:5 && {
                expect "windows hang-update: breadcrumb" "$log" 'native crash: hang: the main thread was in OniMoono\.TestHooks\.HangingScript\.Update for at least [0-9,]+ ms \(frame: Update\)'
                expect "windows hang-update: end" "$log" 'native crash: the process ended with 0xCFFFFFFF \(ended by Windows as not responding \(a hang\)\)'
                expect "windows hang-update: device thread" "$log" "native crash: breadcrumbs: .*the device thread's last operation started: device: "
                if [ -n "$hdump" ]; then
                    zip="$stage/hang-update.zip"
                    (cd "$dir" && python3 -I -c 'import sys, zipfile; z = zipfile.ZipFile(sys.argv[1], "w"); [z.write(f) for f in sys.argv[2:]]' "$zip" Player.log "${hdump##*/}")
                    read=$("$root/scripts/moono" crash --no-duplicates --symbols "$stage/host" "$zip" 2>&1) || true
                    grep -q 'OniMoono\.TestHooks\.HangingScript\.SpinUntilEnded' <<< "$read" \
                        && pass "windows hang-update: moono crash reads the managed stack from the triage dump ($(du -k "$hdump" | cut -f1) KB)" \
                        || fail "windows hang-update: moono crash: $(grep -a 'managed stack\|debugger skipped' <<< "$read" | head -3 | tr '\n' ' ')"
                else fail "windows hang-update: no hang dump"; fi; }
            unset play
        else fail "windows thread (loaded): no tests/e2e/fixtures/early-base.sav or out/win/steamstub"; fi
        run stack-overflow && crashed stack-overflow 0xC00000FD
        run heap && { crashed heap 0xC0000374
            [ -n "$dump" ] && { held=$(dump_heap_record "$dump"); [ "$held" = "record and block" ] && pass "windows heap: dump holds the heap failure's record and block" || fail "windows heap: dump: $held"; }; }
        # --crash-dumps full: the dump holds the heaps, many times the small one's size.
        small=$(du -k "$dump" 2> /dev/null | cut -f1)
        extra='--crash-dumps full' run heap && { crashed heap 0xC0000374
            full=$(du -k "$dump" 2> /dev/null | cut -f1)
            [ "${full:-0}" -gt $(( ${small:-0} * 3 )) ] && pass "windows heap full: memory in the dump ($full KB, $small KB without)" || fail "windows heap full: $full KB, not much more than the $small KB without"; }
        run main-stack-overflow && { expect "windows main-stack-overflow: runtime text" "$log" 'native crash: runtime: Stack overflow\.'
            expect "windows main-stack-overflow: end" "$log" 'native crash: the process ended with 0xC00000FD'; dumped main-stack-overflow 0xC00000FD; }
        # An access violation in managed code, which the runtime ends the process for with no
        # handler of ours after its own ("Fatal error.", oni-moono-crashes#4): the dump's exception
        # is that fault, on its thread, with its context (first_of_all).
        run managed-av && { expect "windows managed-av: runtime text" "$log" 'native crash: runtime: System\.AccessViolationException'
            expect "windows managed-av: end" "$log" 'native crash: the process ended with 0xC0000005'
            expect "windows managed-av: dump line" "$log" 'native crash dump: .*crash-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB\)'
            want=$(sed -nE 's/.*test native crash: managed-av on thread ([0-9]+) at (0x[0-9A-F]+).*/0xC0000005 thread \1 address \2, context at the fault/p' "$log" | head -1)
            got=$( [ -n "$dump" ] && dump_fault "$dump") || true
            [ -n "$want" ] && [ "$got" = "$want" ] && pass "windows managed-av: dump exception $got" || fail "windows managed-av: dump exception ${got:-no dump}, not ${want:-known}"; }
        # A null read in the runtime's own code on a thread other than the main one, which the
        # runtime ends the process for from inside its vectored handler ("Internal CLR error.", a
        # background GC's fault in play): the dump's exception is that fault, on its thread, at
        # an address in the first 64 KB, with its context, in coreclr.dll (first_of_all).
        run runtime-null && { expect "windows runtime-null: runtime text" "$log" 'native crash: runtime: Fatal error\.'
            expect "windows runtime-null: internal error" "$log" 'native crash: runtime: Internal CLR error\. \(0x80131506\)'
            expect "windows runtime-null: end" "$log" 'native crash: the process ended with 0xC0000005'
            main=$(sed -nE 's/.*test native crash: runtime-null on thread ([0-9]+) .*/\1/p' "$log" | head -1)
            got=$( [ -n "$dump" ] && dump_fault "$dump") || true
            module=$( [ -n "$dump" ] && python3 -I -c 'import sys; sys.path.insert(0, sys.argv[1]); from moono_cli import dumps; print(dumps.minidump_info(sys.argv[2]).get("exception_module", "none").split("+")[0])' "$root/scripts" "$dump") || true
            if [[ "$got" =~ ^0xC0000005\ thread\ ([0-9]+)\ address\ 0x([0-9A-F]+),\ context\ at\ the\ fault$ ]] && [ -n "$main" ] \
                && [ "${BASH_REMATCH[1]}" != "$main" ] && (( 16#${BASH_REMATCH[2]} < 0x10000 )) && [ "$module" = coreclr.dll ]; then
                pass "windows runtime-null: dump exception $got in $module (main thread $main)"
            else fail "windows runtime-null: dump exception ${got:-no dump} in ${module:-?} (main thread ${main:-unknown})"; fi; }
        # Windows Error Reporting off (SEM_NOGPFAULTERRORBOX): nothing sees a fast fail.
        run fastfail && { expect "windows fastfail: end" "$log" 'native crash: the process ended with 0xC0000409 \(fast fail'; [ -z "$dump" ] && pass "windows fastfail: no dump" || fail "windows fastfail: a dump"; }
        # With Windows Error Reporting on, as in play: its record names the module and offset, and
        # the fast fail's code; its helper (OniMoonoWer.dll, registered under HKCU) has the
        # watcher write the dump while the game still exists. A run home's watcher removes the
        # helper's registry value its game added.
        wer_key='HKCU\Software\Microsoft\Windows\Windows Error Reporting\RuntimeExceptionHelperModules'
        wer_value() { # wer_value [HOST]: the helper values naming this stage's HOST folder (host)
            (cd /mnt/c && reg.exe query "$wer_key" 2> /dev/null | tr -d '\r' | grep -iF "${wstage##*\\}\\${1:-host}\\" | grep -c REG_DWORD) || true
        }
        [ "$(wer_value)" = 0 ] && pass "windows: no helper value for this stage before the runs" || fail "windows: a helper value for this stage before the runs"
        reported() { # reported CASE FAST-FAIL-CODE NAME: the record from Windows Error Reporting and the helper's dump
            expect "windows $1: helper registered" "$log" 'native crashes: recorded in this log by a watcher process.*; fast fails too, through Windows Error Reporting'
            expect "windows $1: fault line" "$log" \
                "native crash: 0xC0000409 fast fail $2 \\($3\\) in [A-Za-z0-9_.]+\\+0x[0-9A-F]+ \\([0-9.]+, [^)]+\\), as Windows Error Reporting recorded it"
            expect "windows $1: end" "$log" 'native crash: the process ended with 0xC0000409 \(fast fail.*\); a fast fail skips every handler, so its dump came through Windows Error Reporting'
            expect "windows $1: dump line" "$log" 'native crash dump: .*crash-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB; through Windows Error Reporting\)'
            if [ -n "$dump" ]; then
                local code; code=$(dump_exception "$dump")
                [ "$code" = 0xC0000409 ] && pass "windows $1: dump exception $code ($(du -k "$dump" | cut -f1) KB)" || fail "windows $1: dump exception $code, not 0xC0000409"
            else fail "windows $1: no dump"; fi
            [ "$(wer_value)" = 0 ] && pass "windows $1: helper value removed at the end" || fail "windows $1: helper value left in the registry"
        }
        run fastfail-reported && reported fastfail-reported 7 'abort\(\) or a fatal app exit'
        run gs && reported gs 2 'a /GS stack cookie check'
        run abort && reported abort 7 'abort\(\) or a fatal app exit'
        # The helper off (ONI_MOONO_WER_HELPER=off) or missing: the record alone, as before it.
        unreported() { # unreported CASE REASON
            expect "windows $1: said" "$log" "native crashes: recorded in this log by a watcher process.*; no dump for a fast fail \\($2\\)"
            expect "windows $1: fault line" "$log" 'native crash: 0xC0000409 fast fail 7 .*, as Windows Error Reporting recorded it'
            expect "windows $1: end" "$log" 'native crash: the process ended with 0xC0000409 \(fast fail.*\); a fast fail skips every handler and leaves no dump'
            [ -z "$dump" ] && pass "windows $1: no dump" || fail "windows $1: a dump"
        }
        wer_off=1 name=wer-off run fastfail-reported && unreported "fastfail-reported (helper off)" 'ONI_MOONO_WER_HELPER=off'
        cp -r "$stage/host" "$stage/host-nower"; rm -f "$stage/host-nower/OniMoonoWer.dll"
        hostdir=host-nower name=wer-missing run fastfail-reported && unreported "fastfail-reported (helper missing)" 'no OniMoonoWer\.dll beside the player'
        [ "$(wer_value)$(wer_value host-nower)" = 00 ] && pass "windows: no helper value left for this stage" || fail "windows: a helper value left for this stage"
        # Windows 10's record leaves its values unnamed (#139): read by position, as the watcher
        # does when the names find nothing (ONI_TEST_WER_POSITIONAL skips them).
        name=fastfail-positional positional=1 run fastfail-reported && expect "windows fastfail-reported by position: fault line" "$log" \
            'native crash: 0xC0000409 fast fail 7 \(abort\(\) or a fatal app exit\) in OniMoonoHost\.dll\+0x[0-9A-F]+ \([0-9.]+, [^)]+\), as Windows Error Reporting recorded it'
        # TerminateProcess with 1, as taskkill /F ends a game (crash report #14), against
        # ExitProcess from native code: told apart by the host DLL's detach at the end.
        run terminate && expect "windows terminate: end" "$log" "native crash: the process ended with 1 without the player's own exit, by TerminateProcess: from outside"
        run exit && expect "windows exit: end" "$log" "native crash: the process ended with 3 without the player's own exit: ExitProcess from native code"
        # A fault noted at first chance (a stack overflow a native thread handles), then an end
        # with another code no handler saw (#117): the noted fault kept as an earlier one, the end
        # still unexplained; no dump, as the game was gone before anything asked for one.
        run earlier-fault && { expect "windows earlier-fault: earlier fault" "$log" 'native crash: an earlier fault, [0-9]+\.[0-9] s before the end \(native code may have handled it\):[[:space:]]*$'
            grep -A1 'native crash: an earlier fault' "$log" > "$stage/earlier-fault.txt" || true
            expect "windows earlier-fault: its fault line next" "$stage/earlier-fault.txt" 'native crash: 0xC00000FD stack overflow in OniMoonoHost\.dll\+0x[0-9A-F]+ \([0-9.]+, [^)]+\) on thread [0-9]+'
            expect "windows earlier-fault: its stack" "$log" 'native crash stack: .*OniMoonoHost\.dll\+0x[0-9A-F]+ \(x[0-9]{2,}\)'
            expect "windows earlier-fault: end" "$log" 'native crash: the process ended with 0xC0000005 \(access violation\); no handler saw it[[:space:]]*$'
            [ -z "$dump" ] && pass "windows earlier-fault: no dump" || fail "windows earlier-fault: a dump"; }
        run failfast && { expect "windows failfast: runtime text" "$log" 'native crash: runtime: Process terminated\.'
            expect "windows failfast: end" "$log" 'native crash: the process ended with 0x80131623'; dumped failfast none; }
        # Windows' application control refusing a player assembly (#135): the runtime's text, and
        # the record saying so plainly (the window shows its page for it: see crash_window).
        run blocked && { expect "windows blocked: runtime text" "$log" 'native crash: runtime: Unhandled exception\. System\.IO\.FileLoadException: .*OniMoono\.Desktop\.dll.*\(0x800711C7\)'
            expect "windows blocked: said plainly" "$log" 'native crash: Windows blocked OniMoono\.Desktop\.dll \(an application control policy'; }
        run managed-null && { expect "windows managed-null: caught" "$log" 'test native crash: the null reference was caught'
            refuse "windows managed-null: no crash line" "$log" '\[engine\] native crash:'; [ -z "$dump" ] && pass "windows managed-null: no dump" || fail "windows managed-null: a dump"; }
        # The watcher keeps the two newest dumps: three crashes in one run home after three old
        # dumps, the last a full one, leave the last two; files not named as ours stay.
        pdir="$stage/prune/AppData/LocalLow/Klei/Oxygen Not Included"
        mkdir -p "$pdir/crash-20200104-000000.dmp"; touch -d 2020-01-04 "$pdir/crash-20200104-000000.dmp"
        for d in 01 02 03; do echo old > "$pdir/crash-202001$d-000000.dmp"; touch -d "2020-01-$d" "$pdir/crash-202001$d-000000.dmp"; done
        for d in 01 02 03; do echo old > "$pdir/hang-202001$d-000000.dmp"; touch -d "2020-01-$d" "$pdir/hang-202001$d-000000.dmp"; done
        echo other > "$pdir/crash-old.dmp"; echo other > "$pdir/crash-20200101-000000.dmp.txt"
        touch -d 2020-01-01 "$pdir/crash-old.dmp" "$pdir/crash-20200101-000000.dmp.txt"
        kept=()
        for c in main worker heap; do
            [ $c = heap ] && extra='--crash-dumps full'
            name=prune run $c && kept+=("$(basename "$dump")")
            extra=''; sleep 1
        done
        left=$(cd "$pdir" && find . -maxdepth 1 -type f -regextype posix-extended -regex '.*/crash-[0-9]{8}-[0-9]{6}\.dmp' -printf '%f\n' | sort | tr '\n' ' ')
        [ "$left" = "$(printf '%s\n' "${kept[@]:1}" | sort | tr '\n' ' ')" ] && [ ${#kept[@]} -eq 3 ] \
            && pass "windows prune: the two newest dumps kept ($left)" || fail "windows prune: left $left after ${kept[*]}"
        [ -f "$pdir/crash-old.dmp" ] && [ -f "$pdir/crash-20200101-000000.dmp.txt" ] && [ -d "$pdir/crash-20200104-000000.dmp" ] \
            && pass "windows prune: other files and folders kept" || fail "windows prune: $(ls "$pdir")"
        [ -n "$dump" ] && { held=$(dump_heap_record "$dump"); [ "$held" = "record and block" ] \
            && pass "windows prune: the newest dump intact ($(du -k "$dump" | cut -f1) KB, full)" || fail "windows prune: newest dump: $held"; }
        # Hangs (#136): a window off every screen, never activated, whose thread stops taking its
        # messages. Windows calls it hung after 5 s; the watcher writes one small dump then. `hang`
        # ends as Windows ends a hung game ("Close the program": 0xCFFFFFFF), and the crash's
        # record and window use the hang dump; `hang-recover` goes on after 9 s, and the game
        # logs the hang itself.
        hang_dump_checks() { # hang_dump_checks CASE: the hang dump is a minidump, no exception, its comment
            if [ -n "$hdump" ]; then
                local code comment; code=$(dump_exception "$hdump"); comment=$(dump_comment "$hdump")
                [ "$code" = none ] && pass "windows $1: hang dump, no exception ($(du -k "$hdump" | cut -f1) KB)" || fail "windows $1: hang dump exception $code"
                [[ "$comment" =~ ^hang:\ the\ window\ has\ not\ answered\ Windows\ for\ 5\ s\;\ main\ thread\ [0-9]+ ]] \
                    && pass "windows $1: hang dump comment" || fail "windows $1: hang dump comment: $comment"
                local data; data=$(dump_runtime_data "$hdump" "$stage/host/coreclr.dll")
                [[ "$data" == coreclr\ data* ]] && pass "windows $1: hang dump holds the runtime's statics ($data)" || fail "windows $1: hang dump: $data"
                local handles; handles=$(dump_handles "$hdump")
                [[ "$handles" =~ ^[0-9]+\ handles\ \([1-9][0-9]*\ with\ a\ type\),\ [1-9][0-9]*\ events\ \([1-9] ]] && pass "windows $1: hang dump holds the handles ($handles)" || fail "windows $1: hang dump: $handles"
            else fail "windows $1: no hang dump"; fi
        }
        run hang && { expect "windows hang: record" "$log" 'native crash: the window stopped answering Windows [0-9]+ s before the end \(main thread [0-9]+, before the first frame\); a dump was written [0-9]+ s in \([0-9]+ KB; the game paused [0-9]+ ms for it\)'
            expect "windows hang: end" "$log" 'native crash: the process ended with 0xCFFFFFFF \(ended by Windows as not responding \(a hang\)\)'
            expect "windows hang: dump line" "$log" 'native crash dump: .*hang-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB\)'
            [ -z "$dump" ] && pass "windows hang: no crash dump" || fail "windows hang: a crash dump"
            # The dump came before the end: written N s in, the end M s in, N <= M.
            times=$(sed -nE 's/.*stopped answering Windows ([0-9]+) s before the end.*written ([0-9]+) s in.*/\2 \1/p' "$log" | head -1)
            [ -n "$times" ] && [ "${times% *}" -le "${times#* }" ] && pass "windows hang: dump before the end ($times)" || fail "windows hang: dump and end times: ${times:-none}"
            refuse "windows hang: the dump read the game's memory" "$log" "reading the game's memory failed|memory could not be read"
            refuse "windows hang: no stuck file" "$log" "the main thread was stuck"
            refuse "windows hang: the dump added all it named" "$log" "stopped adding the runtime's memory"
            hang_dump_checks hang; }
        # A hang dump that cannot read the game's memory (oni-moono-crashes#2's had no stacks):
        # ONI_TEST_DUMP_NO_READ writes it through a handle without PROCESS_VM_READ, and the record
        # says the main thread's stack could not be read (ERROR_ACCESS_DENIED).
        no_read=1 name=hang-noread run hang && { expect "windows hang (memory unreadable): record" "$log" 'native crash: the window stopped answering Windows [0-9]+ s before the end \(main thread [0-9]+, before the first frame\); a dump was written [0-9]+ s in \([0-9]+ KB; the game paused [0-9]+ ms for it\); the game.s memory could not be read \(the main thread.s stack: error 5\), so it holds no stacks'
            expect "windows hang (memory unreadable): end" "$log" 'native crash: the process ended with 0xCFFFFFFF \(ended by Windows as not responding \(a hang\)\)'
            [ -n "$hdump" ] && [ "$(dump_exception "$hdump")" = none ] && pass "windows hang (memory unreadable): a hang dump ($(du -k "$hdump" | cut -f1) KB)" || fail "windows hang (memory unreadable): no hang dump"; }
        # A hang dump past its limit (#192: 18.7 s paused): ONI_TEST_DUMP_ADD_MS=1 stops it adding
        # the runtime's memory at once; the dump is still written, with its threads.
        add_ms=1 name=hang-cut run hang && { expect "windows hang (cut short): record" "$log" 'a dump was written [0-9]+ s in \([0-9]+ KB; the game paused [0-9]+ ms for it\); it stopped adding the runtime.s memory after 3 s or 1024 failed reads, to keep the pause short'
            [ -n "$hdump" ] && [ "$(dump_exception "$hdump")" = none ] && pass "windows hang (cut short): a hang dump ($(du -k "$hdump" | cut -f1) KB)" || fail "windows hang (cut short): no hang dump"; }
        run hang-recover && { expect "windows hang-recover: logged" "$log" '\[engine\] hang: the window did not answer Windows for [0-9]+ s \(from [0-9]{2}:[0-9]{2}:[0-9]{2}, before the first frame\); a dump was written [0-9]+ s in: .*hang-[0-9]{8}-[0-9]{6}\.dmp \([0-9]+ KB; the game paused [0-9]+ ms for it\)'
            refuse "windows hang-recover: no crash record" "$log" '\[engine\] native crash:'
            hang_dump_checks hang-recover; }
        # #241: a main thread stuck on a file, which the record names (stuck_file), its personal
        # folder hidden; a plain hang names none (above).
        run hang-file && { expect "windows hang-file: the file named" "$log" 'native crash: the window stopped answering Windows [0-9]+ s before the end \(main thread [0-9]+, before the first frame\); the main thread was stuck locking %[A-Z]+%\\.*moono-hang-file\.txt; a dump was written'
            expect "windows hang-file: end" "$log" 'native crash: the process ended with 0xCFFFFFFF \(ended by Windows as not responding \(a hang\)\)'; }
        # #222: a session writes one hang dump. A hang that goes on gets it; the second, which
        # ends the game, is logged without one, and the record names the first's.
        run hang-twice && { expect "windows hang-twice: the first logged with its dump" "$log" '\[engine\] hang: the window did not answer Windows for [0-9]+ s \(from [0-9]{2}:[0-9]{2}:[0-9]{2}, before the first frame\); a dump was written [0-9]+ s in: .*hang-[0-9]{8}-[0-9]{6}\.dmp'
            expect "windows hang-twice: the second has no dump" "$log" 'native crash: the window stopped answering Windows [0-9]+ s before the end \(main thread [0-9]+, before the first frame\); no dump \(one already this session\)'
            expect "windows hang-twice: end" "$log" 'native crash: the process ended with 0xCFFFFFFF \(ended by Windows as not responding \(a hang\)\)'
            expect "windows hang-twice: the first's dump named" "$log" "native crash: earlier hang dumps this session: [^,]*${hdump##*/} \([0-9]+ KB\)[[:space:]]*\$"
            [ "$(ls "$dir"/hang-*.dmp 2> /dev/null | wc -l)" = 1 ] && pass "windows hang-twice: one hang dump" || fail "windows hang-twice: $(ls "$dir"/hang-*.dmp 2> /dev/null | wc -l) hang dumps"; }
        # During a colony load (the breadcrumbs' load count, as SaveLoader.Load sets it): a hang
        # whose load moves writes no dump, and the game logs it as the load's; one whose load
        # stands still gets its dump 15 s after the load's last move, then the end.
        run hang-load && { expect "windows hang-load: the moving load's hang logged" "$log" '\[engine\] hang: the window did not answer Windows for [0-9]+ s \(from [0-9]{2}:[0-9]{2}:[0-9]{2}, before the first frame\) during a colony load(; [^;]*)?; no dump \(the load went on\)'
            expect "windows hang-load: record" "$log" 'native crash: the window stopped answering Windows [0-9]+ s before the end \(main thread [0-9]+, before the first frame\) during a colony load; a dump was written [0-9]+ s in \([0-9]+ KB; the game paused [0-9]+ ms for it\)'
            expect "windows hang-load: end" "$log" 'native crash: the process ended with 0xCFFFFFFF \(ended by Windows as not responding \(a hang\)\)'
            in=$(sed -nE 's/.*during a colony load; a dump was written ([0-9]+) s in.*/\1/p' "$log" | head -1)
            [ -n "$in" ] && [ "$in" -ge 13 ] && pass "windows hang-load: the dump waited for the stalled load ($in s in)" || fail "windows hang-load: dump written ${in:-never} s in"
            if [ -n "$hdump" ]; then
                comment=$(dump_comment "$hdump")
                [[ "$comment" =~ ^hang:\ the\ window\ has\ not\ answered\ Windows\ for\ [0-9]+\ s,\ during\ a\ colony\ load\ that\ made\ no\ progress\ for\ 1[4-9]\ s\;\ main\ thread\ [0-9]+ ]] \
                    && pass "windows hang-load: hang dump comment" || fail "windows hang-load: hang dump comment: $comment"
            else fail "windows hang-load: no hang dump"; fi
            [ "$(ls "$dir"/hang-*.dmp 2> /dev/null | wc -l)" = 1 ] && pass "windows hang-load: one dump, the stalled load's" || fail "windows hang-load: $(ls "$dir"/hang-*.dmp 2> /dev/null | wc -l) hang dumps"; }
        # --crash-dumps off: the record, no dump.
        extra='--crash-dumps off' name=hang-off run hang && { expect "windows hang (dumps off): record" "$log" 'native crash: the window stopped answering Windows [0-9]+ s before the end \(main thread [0-9]+, before the first frame\); no dump \(--crash-dumps off\)'
            refuse "windows hang (dumps off): no dump line" "$log" 'native crash dump:'
            [ -z "$hdump$dump" ] && pass "windows hang (dumps off): no dump" || fail "windows hang (dumps off): a dump"; }
        # #136's: a hang with a dump, the game answering again, then an end with 0xCFFFFFFF 12 s
        # later that no episode explains. The record names the session's hang dump for the crash
        # window's zip; an older session's, beside it, is neither named nor pruned (the newest
        # older one stays).
        ldir="$stage/hang-later/AppData/LocalLow/Klei/Oxygen Not Included"
        mkdir -p "$ldir"
        for d in 01 02; do echo old > "$ldir/hang-202001$d-000000.dmp"; touch -d "2020-01-$d" "$ldir/hang-202001$d-000000.dmp"; done
        run hang-later && { refuse "windows hang-later: no episode in the record" "$log" 'native crash: the window (stopped|did not) answer'
            expect "windows hang-later: end" "$log" 'native crash: the process ended with 0xCFFFFFFF \(ended by Windows as not responding \(a hang\)\)'
            refuse "windows hang-later: no dump line" "$log" 'native crash dump:'
            expect "windows hang-later: the session's hang dump named" "$log" "native crash: earlier hang dumps this session: [^,]*${hdump##*/} \([0-9]+ KB\)[[:space:]]*\$"
            refuse "windows hang-later: no older session's dump named" "$log" 'hang-2020'
            [ "$(cd "$ldir" && ls hang-*.dmp | tr '\n' ' ')" = "hang-20200102-000000.dmp ${hdump##*/} " ] \
                && pass "windows hang-later: the session's dump and the newest older one kept" || fail "windows hang-later: hang dumps left $(cd "$ldir" && ls hang-*.dmp | tr '\n' ' ')"
            hang_dump_checks hang-later; }
        # Hang and crash dumps are pruned apart: the crashes above left the old hang dumps; a hang
        # there keeps the newest old one and its own, and the two crash dumps.
        hangs_left() { (cd "$pdir" && find . -maxdepth 1 -type f -regextype posix-extended -regex "./$1-[0-9]{8}-[0-9]{6}\.dmp" -printf '%f\n' | sort | tr '\n' ' '); }
        [ "$(hangs_left hang)" = "hang-20200101-000000.dmp hang-20200102-000000.dmp hang-20200103-000000.dmp " ] \
            && pass "windows prune: crash dumps leave hang dumps" || fail "windows prune: hang dumps after crashes: $(hangs_left hang)"
        name=prune run hang && { [ -n "$hdump" ] && [ "$(hangs_left hang)" = "hang-20200103-000000.dmp $(basename "$hdump") " ] \
                && pass "windows prune: the two newest hang dumps kept ($(hangs_left hang))" || fail "windows prune: hang dumps left $(hangs_left hang); the record: $(grep -a 'native crash: the window' "$log" | tr -d '\r' | head -2 | tr '\n' ' ' || true)"
            [ "$(hangs_left crash)" = "$left" ] && pass "windows prune: hang dumps leave crash dumps" || fail "windows prune: crash dumps after a hang: $(hangs_left crash), not $left"; }
        # Standard error redirected: still passed on, with the runtime's text kept.
        run main redirect && { expect "windows main (stderr redirected): runtime text" "$log" 'native crash: runtime: Fatal error\.'
            expect "windows main (stderr redirected): passed on" "$stage/main-redirect-stderr.txt" '^Fatal error\.'; }
        # A start-up failure after crash_start with standard error a pipe: the host's line reaches
        # that pipe through the copy crash_start kept, the original handle closed by its _dup2.
        mkdir -p "$stage/host-noapp"; cp "$stage/host/OniMoono.exe" "$stage/host/OniMoonoHost.dll" "$stage/host-noapp/"
        noapp=$(cd /mnt/c && timeout 120 powershell.exe -NoProfile -Command "
            \$env:ONI_HOST_NO_DIALOG = '1'
            \$psi = New-Object System.Diagnostics.ProcessStartInfo
            \$psi.FileName = '$wstage\\host-noapp\\OniMoono.exe'
            \$psi.Arguments = '--run-home \"$wstage\\noapp-home\"'
            \$psi.UseShellExecute = \$false; \$psi.RedirectStandardError = \$true
            \$p = [System.Diagnostics.Process]::Start(\$psi)
            \$err = \$p.StandardError.ReadToEnd(); \$p.WaitForExit()
            'exit ' + \$p.ExitCode; \$err" 2> /dev/null | tr -d '\r') || true
        [[ "$noapp" == "exit 1"*"Moono could not start: the player is incomplete; reinstall it"* ]] \
            && pass "windows start-up failure (stderr a pipe): the line reaches it" || fail "windows start-up failure (stderr a pipe): $(head -c 300 <<< "$noapp")"
        # The stub (stub.c) without its native host: no box (ONI_HOST_NO_DIALOG=1), its line on
        # standard error, exit code 1.
        mkdir -p "$stage/host-nodll"; cp "$stage/host/OniMoono.exe" "$stage/host-nodll/"
        nodll=$(cd /mnt/c && timeout 120 powershell.exe -NoProfile -Command "
            \$env:ONI_HOST_NO_DIALOG = '1'
            \$psi = New-Object System.Diagnostics.ProcessStartInfo
            \$psi.FileName = '$wstage\\host-nodll\\OniMoono.exe'
            \$psi.UseShellExecute = \$false; \$psi.RedirectStandardError = \$true
            \$p = [System.Diagnostics.Process]::Start(\$psi)
            \$err = \$p.StandardError.ReadToEnd(); \$p.WaitForExit()
            'exit ' + \$p.ExitCode; \$err" 2> /dev/null | tr -d '\r') || true
        [[ "$nodll" == "exit 1"*"Moono could not start: OniMoonoHost.dll is missing beside OniMoono.exe"* ]] \
            && pass "windows stub without OniMoonoHost.dll: its line, exit 1" || fail "windows stub without OniMoonoHost.dll: $(head -c 300 <<< "$nodll")"
        # No crash window waits: each run has a run home of its own, which shows none. A watcher
        # still there (a window) is ended by its process id and fails the check.
        sleep 2
        left=$(cd /mnt/c && powershell.exe -NoProfile -Command "Get-CimInstance Win32_Process | Where-Object { \$_.ExecutablePath -eq '$wstage\\host\\OniMoono.exe' } | ForEach-Object { Stop-Process -Id \$_.ProcessId -Force; \$_.ProcessId }" 2> /dev/null | tr -d '\r' | xargs) || true
        [ -z "$left" ] && pass "windows: no crash window left open" || fail "windows: crash watchers left running (ended): $left"
        crash_window
    fi
fi
[ -n "${stub_pid:-}" ] && { kill "$stub_pid" 2> /dev/null || true; rm -rf "$stub_dir"; }
echo "check-native-crash: $ok ok, $bad failed"
[ $bad -eq 0 ]
