#!/usr/bin/env bash
# What Gatekeeper does with Moono's macOS archive (docs/research/macos-metal.md §6), on a Mac
# (.github/workflows/macos-package.yml runs it on macos-latest): the archive given the
# com.apple.quarantine attribute a browser download gets, extracted by tar (bsdtar), unzip,
# ditto, Archive Utility and Python's zipfile; then spctl's assessment, a direct exec and `open` of the player,
# setup.sh on a quarantined extraction, small ad-hoc-signed and unsigned arm64 programs with and
# without quarantine, and which writers carry the attribute on (cp, ditto, a plain process's
# writes). Prints one Markdown table per part (also to $GITHUB_STEP_SUMMARY when set); exits 0
# whatever it finds, as it records rather than checks. Not part of the product.
#   scripts/macos-gatekeeper.sh ARCHIVE WORK
set -uo pipefail
[ "$(uname -s)" = Darwin ] || { echo "macos-gatekeeper: macOS only" >&2; exit 1; }
archive=$(cd "$(dirname "$1")" && pwd)/$(basename "$1")
mkdir -p "$2"
work=$(cd "$2" && pwd)
summary="${GITHUB_STEP_SUMMARY:-/dev/null}"
probe_arg=--moono-gatekeeper-probe

out() { printf '%s\n' "$*" | tee -a "$summary"; }
# A browser download's value: flags 0083 (Safari; Chrome writes 0081), the time in hex, the
# agent, an event UUID (Launch Services' QuarantineEventsV2 key).
qtn_value() { printf '%s;%08x;%s;%s' "${2:-0083}" "$(date +%s)" "${1:-Safari}" "$(uuidgen)"; }
# quarantine FILE [AGENT FLAGS]
quarantine() { local file=$1; shift; xattr -w com.apple.quarantine "$(qtn_value "$@")" "$file"; }
attr() { xattr -p com.apple.quarantine "$1" 2>/dev/null || echo "none"; }
# with_timeout SECONDS CMD...: the command, killed after SECONDS (macOS has no timeout(1)).
with_timeout() { perl -e 'alarm shift; exec @ARGV or exit 127' "$@"; }
# How many of DIR's files carry the attribute, of how many.
counted() {
    local all q
    all=$(find "$1" -type f | wc -l | tr -d ' ')
    q=$(find "$1" -type f -exec sh -c 'xattr -p com.apple.quarantine "$1" > /dev/null 2>&1 && echo q' _ {} \; | wc -l | tr -d ' ')
    echo "$q of $all"
}
oneline() { tr '\n' ' ' | sed -e 's/|/\//g' -e 's/  */ /g' | cut -c1-"${1:-220}"; }
assess() { spctl --assess --type execute -vv "$1" 2>&1 | oneline; }
# run EXE ARGS: a direct exec's exit status and first output, 45 s at most. The output goes to a
# file and the program runs in its own process group, killed whole on the timeout: Moono's host
# leaves a watcher holding a pipe, and an exec Gatekeeper holds for a decision never returns.
run() {
    local log pid status=0 waited=0 state
    log=$(mktemp)
    perl -e 'setpgrp(0, 0); exec @ARGV or exit 127' "$@" > "$log" 2>&1 < /dev/null &
    pid=$!
    while kill -0 "$pid" 2> /dev/null && [ $waited -lt 45 ]; do sleep 1; waited=$((waited + 1)); done
    if kill -0 "$pid" 2> /dev/null; then
        state=$(ps -o stat=,wchan=,comm= -p "$pid" 2> /dev/null | oneline 80)
        kill -9 -- "-$pid" 2> /dev/null; kill -9 "$pid" 2> /dev/null
        wait "$pid" 2> /dev/null
        printf 'still running after 45 s (ps: %s), killed: %s' "$state" "$(oneline 160 < "$log")"
    else
        wait "$pid"; status=$?
        printf 'exit %s%s: %s' "$status" "$([ "$status" -gt 128 ] && echo " (signal $((status - 128)))")" "$(oneline 160 < "$log")"
    fi
    rm -f "$log"
}
# syspolicyd's and the exec policy's decisions since MARK (paths are <private> in the log, so
# the lines are picked by what they say, not by file).
policy_log() {
    with_timeout 120 log show --start "$1" --style compact \
        --predicate 'process == "syspolicyd" OR subsystem == "com.apple.syspolicy.exec" OR process == "CoreServicesUIAgent"' 2>/dev/null \
        | grep -iE 'prompt|reject|denied|deny|allow|GK |gatekeeper|evaluat|notar|quarantin|translocat' | grep -viE 'getattrlist' \
        | tail -4 | sed -E 's/^[0-9-]+ [0-9:.]+ +[A-Za-z]+ +//' | oneline 600
}
mark() { date '+%Y-%m-%d %H:%M:%S'; }

out "### The runner"
out ""
out "| | |"
out "|---|---|"
out "| macOS | $(sw_vers -productVersion) ($(sw_vers -buildVersion)), $(uname -m) |"
out "| SIP | $(csrutil status 2>&1 | oneline) |"
out "| Boot arguments (AMFI) | $(nvram boot-args 2>&1 | oneline) |"
before=$(spctl --status 2>&1 | oneline)
if [ "$before" != "assessments enabled " ]; then
    sudo spctl --global-enable 2> /dev/null || sudo spctl --master-enable 2> /dev/null
fi
out "| Gatekeeper | before: $before; now: $(spctl --status 2>&1 | oneline) |"
out "| Archive | $(basename "$archive"), $(du -h "$archive" | cut -f1) |"
out ""

# The download: the archive with a browser's quarantine.
dl="$work/download"
rm -rf "$dl"; mkdir -p "$dl"
cp "$archive" "$dl/moono.zip"
quarantine "$dl/moono.zip"
out "### Extraction of the quarantined archive (\`$(attr "$dl/moono.zip")\`)"
out ""
out "| Extracted by | Files quarantined | player/OniMoono's attribute |"
out "|---|---|---|"
# tar (macOS's bsdtar reads zips, the Unix modes included)
mkdir -p "$work/tar"
tar -xf "$dl/moono.zip" -C "$work/tar"
out "| tar -xf (bsdtar $(tar --version | head -1 | cut -d' ' -f2)) | $(counted "$work/tar") | \`$(attr "$work/tar/oni-moono/player/OniMoono")\` |"
mkdir -p "$work/unzip"
unzip -q "$dl/moono.zip" -d "$work/unzip"
out "| unzip | $(counted "$work/unzip") | \`$(attr "$work/unzip/oni-moono/player/OniMoono")\` |"
# Python's zipfile: a writer that knows nothing of quarantine (the modes restored by hand, as
# zipfile drops them).
mkdir -p "$work/python"
python3 -I -c '
import os, sys, zipfile
with zipfile.ZipFile(sys.argv[1]) as z:
    for i in z.infolist():
        z.extract(i, sys.argv[2])
        if i.create_system == 3 and (i.external_attr >> 16) & 0o111: os.chmod(os.path.join(sys.argv[2], i.filename), 0o755)
' "$dl/moono.zip" "$work/python"
out "| Python zipfile | $(counted "$work/python") | \`$(attr "$work/python/oni-moono/player/OniMoono")\` |"
# ditto (Archive Utility's engine)
mkdir -p "$work/ditto"
ditto -x -k "$dl/moono.zip" "$work/ditto"
out "| ditto -x -k | $(counted "$work/ditto") | \`$(attr "$work/ditto/oni-moono/player/OniMoono")\` |"
# Archive Utility itself, as a double-click in Finder opens it: it extracts beside the archive.
mkdir -p "$work/au"
cp "$dl/moono.zip" "$work/au/moono.zip"
quarantine "$work/au/moono.zip"
open -g -a "Archive Utility" "$work/au/moono.zip" 2> /dev/null
for _ in $(seq 1 90); do [ -x "$work/au/oni-moono/player/OniMoono" ] && [ -f "$work/au/oni-moono/setup.sh" ] && break; sleep 1; done
sleep 3
osascript -e 'quit app "Archive Utility"' > /dev/null 2>&1
if [ -d "$work/au/oni-moono" ]; then
    out "| Archive Utility (open -a) | $(counted "$work/au/oni-moono") | \`$(attr "$work/au/oni-moono/player/OniMoono")\` |"
else
    out "| Archive Utility (open -a) | nothing extracted in 90 s | |"
fi
out ""

# Launching the player of each extraction.
out "### Starting player/OniMoono (Moono's own executable, ad-hoc signed; \`$probe_arg\`: the runtime starts and says it doesn't know the option)"
out ""
out "| Extraction | Signature | spctl --assess | Direct exec | open (Launch Services) |"
out "|---|---|---|---|---|"
for name in tar unzip ditto au python; do
    p="$work/$name/oni-moono/player/OniMoono"
    [ -x "$p" ] || continue
    sig=$(codesign -dv "$p" 2>&1 | grep -E '^Signature=|^TeamIdentifier=' | oneline)
    a=$(assess "$p")
    m=$(mark); r=$(run "$p" "$probe_arg"); rl=$(policy_log "$m" OniMoono)
    m=$(mark)
    with_timeout 30 open "$p" --args "$probe_arg" > "$work/open-$name.txt" 2>&1 < /dev/null; os=$?
    sleep 8
    started=$(pgrep -f -- "$p --moono" | wc -l | tr -d " ")
    pkill -9 -f "$p" 2> /dev/null
    ol=$(policy_log "$m" OniMoono)
    pkill -x Terminal 2> /dev/null
    out "| $name | $sig | $a | $r${rl:+ — log: $rl} | open exit $os $(oneline 120 < "$work/open-$name.txt"); player processes 8 s later: $started${ol:+ — log: $ol} |"
done
out ""

# setup.sh on the quarantined bsdtar extraction, with a made-up Steam and game folder.
out "### setup.sh on the quarantined extraction (tar)"
out ""
home="$work/home"
rm -rf "$home"; lib="$home/lib"
mkdir -p "$home/Library/Application Support/Steam/steamapps" "$lib/steamapps/common/OxygenNotIncluded/OxygenNotIncluded.app/Contents/Resources/Data/Managed"
printf '"libraryfolders"\n{\n\t"0"\n\t{\n\t\t"path"\t\t"%s"\n\t}\n}\n' "$lib" > "$home/Library/Application Support/Steam/steamapps/libraryfolders.vdf"
cp -R "$work/tar" "$work/setup"
s="$work/setup/oni-moono"
m=$(mark); direct=$(HOME="$home" run "$s/setup.sh"); dl_log=$(policy_log "$m" setup.sh)
out "| | |"
out "|---|---|"
out "| ./setup.sh, quarantined (direct exec of the script) | $direct${dl_log:+ — log: $dl_log} |"
cp -R "$work/tar" "$work/setup2"
s="$work/setup2/oni-moono"
before=$(counted "$s")
said=$(HOME="$home" bash "$s/setup.sh" --no-menu < /dev/null 2>&1 | grep -iE 'quarantine|launch options|setup:' | oneline 300)
out "| bash setup.sh: files quarantined before, after | $before; $(counted "$s") |"
out "| What it said | $said |"
out "| player/OniMoono after it | spctl: $(assess "$s/player/OniMoono"); exec: $(run "$s/player/OniMoono" "$probe_arg") |"
out ""

# Small arm64 programs: ad-hoc signed (the linker's signature) and unsigned, with and without
# quarantine, and a quarantined ad-hoc dylib loaded by a clean program.
out "### Small arm64 programs"
out ""
c="$work/c"
rm -rf "$c"; mkdir -p "$c"
printf '#include <stdio.h>\nint main(void) { puts("hello"); return 0; }\n' > "$c/hello.c"
printf 'int moono_probe(void) { return 42; }\n' > "$c/lib.c"
printf '#include <dlfcn.h>\n#include <stdio.h>\nint main(int c, char **v) { void *h = dlopen(v[1], RTLD_NOW); if (!h) { printf("dlopen: %%s\\n", dlerror()); return 1; } int (*f)(void) = (int (*)(void))dlsym(h, "moono_probe"); printf("loaded: %%d\\n", f()); return 0; }\n' > "$c/load.c"
clang -arch arm64 -o "$c/adhoc" "$c/hello.c"
cp "$c/adhoc" "$c/unsigned"; codesign --remove-signature "$c/unsigned"
cp "$c/adhoc" "$c/adhoc-q"; quarantine "$c/adhoc-q"
cp "$c/unsigned" "$c/unsigned-q"; quarantine "$c/unsigned-q"
cp "$c/adhoc" "$c/adhoc-q-chrome"; quarantine "$c/adhoc-q-chrome" "Google Chrome" 0081
clang -arch arm64 -dynamiclib -o "$c/libprobe.dylib" "$c/lib.c"
cp "$c/libprobe.dylib" "$c/libprobe-q.dylib"; quarantine "$c/libprobe-q.dylib"
clang -arch arm64 -o "$c/load" "$c/load.c"
out "| Program | Signature | Quarantine | spctl --assess | Direct exec |"
out "|---|---|---|---|---|"
for p in adhoc adhoc-q adhoc-q-chrome unsigned unsigned-q; do
    sig=$(codesign -dv "$c/$p" 2>&1 | grep -E '^Signature=' | oneline)
    [ -n "$sig" ] || sig=$(codesign -dv "$c/$p" 2>&1 | oneline 80)
    m=$(mark); r=$(run "$c/$p"); l=$(policy_log "$m" "$p")
    out "| $p | $sig | \`$(attr "$c/$p")\` | $(assess "$c/$p") | $r${l:+ — log: $l} |"
done
for p in libprobe.dylib libprobe-q.dylib; do
    m=$(mark); r=$(run "$c/load" "$c/$p"); l=$(policy_log "$m" "libprobe")
    out "| dlopen of $p by a clean program | ad-hoc | \`$(attr "$c/$p")\` | | $r${l:+ — log: $l} |"
done
out ""

# Which writers carry the attribute on to what they write.
out "### Writers"
out ""
out "| Writer | Copy of a quarantined file |"
out "|---|---|"
w="$work/writers"
rm -rf "$w"; mkdir -p "$w"
cp "$c/adhoc-q" "$w/cp"
out "| cp | \`$(attr "$w/cp")\` |"
cp -R "$work/tar/oni-moono/player" "$w/cp-R"
out "| cp -R of the player folder (the Workshop item's OniMoono.sh) | $(counted "$w/cp-R") |"
ditto "$c/adhoc-q" "$w/ditto"
out "| ditto | \`$(attr "$w/ditto")\` |"
python3 -I -c 'import sys; open(sys.argv[2], "wb").write(open(sys.argv[1], "rb").read())' "$c/adhoc-q" "$w/python"
out "| a process reading and writing the bytes (Python; as PlayerFiles.Copy does in Moono's installer and the loader mod) | \`$(attr "$w/python")\` |"
python3 -I -c 'import shutil, sys; shutil.copy2(sys.argv[1], sys.argv[2])' "$c/adhoc-q" "$w/copy2"
out "| Python shutil.copy2 (copyfile(3) with metadata; as Mono's File.Copy) | \`$(attr "$w/copy2")\` |"
out ""

# Steam's Mac client as Homebrew installs it (its bootstrapper; the client proper downloads
# itself on the first start, which needs a signed-in Steam): whether files it writes would be
# quarantined (LSFileQuarantineEnabled, the App Sandbox).
out "### Steam.app (Homebrew's steam cask, not started)"
out ""
if with_timeout 600 brew install --cask steam > "$work/brew-steam.txt" 2>&1 && [ -d /Applications/Steam.app ]; then
    plist=/Applications/Steam.app/Contents/Info.plist
    out "| | |"
    out "|---|---|"
    out "| Version | $(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$plist" 2>&1 | oneline) |"
    out "| LSFileQuarantineEnabled | $(/usr/libexec/PlistBuddy -c 'Print :LSFileQuarantineEnabled' "$plist" 2>&1 | oneline) |"
    out "| Signature | $(codesign -dv /Applications/Steam.app 2>&1 | grep -E '^(Authority|TeamIdentifier|Runtime Version)=' | head -3 | oneline 200) |"
    entitlements=$(codesign -d --entitlements - --xml /Applications/Steam.app 2>/dev/null | plutil -convert json -o - - 2>/dev/null)
    out "| App Sandbox | $(printf '%s' "$entitlements" | grep -q 'com.apple.security.app-sandbox' && echo yes || echo "no (com.apple.security.app-sandbox absent)") |"
    out "| Entitlements | $(printf '%s' "$entitlements" | oneline 1200) |"
    out "| Executables in the bundle | $(find /Applications/Steam.app/Contents/MacOS -type f | sed 's|.*/||' | oneline 200) |"
else
    out "Homebrew's steam cask did not install: $(tail -3 "$work/brew-steam.txt" | oneline 300)"
fi
out ""
exit 0
