#!/usr/bin/env bash
# The project's verification gate (ARCHITECTURE §9): build everything, the linters, the unit and
# script tests, the macOS publishes and their shader and native checks, the API conformance
# summary, and the host's checks against the game (types on the debug and release builds, the
# game tweaks, assets, binding, natives, the Windows host's PE file, native crash records), the
# COM declarations against the Windows SDK headers, with this project's UI packages.
# Only the steps the changed files need (scripts/check-plan.py, docs/DEVELOPMENT.md "Testing"):
#   scripts/check.sh           the steps for the changes since origin/master, committed or not
#   scripts/check.sh --full    every step (also CHECK_FULL=1); releases and qa.sh run this
#   scripts/check.sh --base REF   the changes since REF's merge base instead (origin/u60)
set -euo pipefail
source "$(dirname "$0")/env.sh"
# CHECK_FULL=1 becomes --full, which reaches the runq job (runq keeps no CHECK_* variable).
if [ "${CHECK_FULL:-0}" != 0 ] && [[ " $* " != *" --full "* ]]; then set -- --full "$@"; fi
plan_args=()
for ((i = 1; i <= $#; i++)); do
    case "${!i}" in
        --full) plan_args+=(--full) ;;
        --base) i=$((i + 1)); plan_args+=(--base "${!i:-}") ;;
        *) echo "check.sh: unknown argument ${!i} (--full, --base REF)" >&2; exit 2 ;;
    esac
done
# The steps to run, and the skipped ones with why.
plan=$(python3 -I "$root/scripts/check-plan.py" ${plan_args[@]+"${plan_args[@]}"})
run_steps=" $(sed -n 's/^run //p' <<< "$plan" | paste -sd' ') "
# A plan with no step but the README check (docs alone) runs here at once: no queue, no slice.
if [ -n "$(tr -d ' ' <<< "${run_steps/ lint-docs / }")" ]; then
    # Queues itself through runq as kind check (docs/RUNQ.md): never beside a perf run.
    source "$root/scripts/runq-submit.sh"
    runq_self_submit --kind check --label "check.sh${*:+ $*}" -- "$root/scripts/check.sh" "$@"
    # Its builds and tests run in the memory-capped test slice (scripts/contain.sh).
    [ -n "${ONI_CONTAINED:-}" ] || exec "$root/scripts/contain.sh" "$root/scripts/check.sh" "$@"
fi
# Each step's time ("[time] STEP: N s" as it ends), and at exit, failed or not, all of them
# slowest first with the total. A step ends where the next one starts.
timings=() step_name='' step_start=0
step() { step_end; step_name=$1; step_start=$SECONDS; }
step_end() {
    [ -n "$step_name" ] || return 0
    timings+=("$((SECONDS - step_start)) $step_name${1:+ ($1)}"); echo "[time] ${timings[-1]#* }: $((SECONDS - step_start)) s"; step_name=
}
timing_summary() {
    step_end "${1:-}"; echo "[time] slowest first:"
    [ ${#timings[@]} -eq 0 ] || printf '%s\n' "${timings[@]}" | sort -rn | awk '{ n = $1; $1 = ""; printf "  %5d s %s\n", n, $0 }'
    printf '  %5d s  total\n' "$SECONDS"
    [ "${plan_skipped:-0}" = 0 ] || echo "[time] $plan_skipped steps skipped: no changed file needs them"
}
on_exit() {
    local rc=$?
    timing_summary "$([ $rc -eq 0 ] || echo "exit $rc")"; [ -z "${reports:-}" ] || rm -rf "$reports"
}
trap on_exit EXIT
grep -v '^run ' <<< "$plan"
plan_skipped=$(grep -c '^skipping ' <<< "$plan" || true)
want() { [[ "$run_steps" == *" $1 "* ]]; }
native_failed=
failed=()
mkdir -p "$root/out"
if want build-native-host-linux; then
step build-native-host-linux
# The Linux player's own executable (scripts/build-native-host-linux.sh, in Docker, its ELF file
# checked), which the host's build then puts over the debug and release builds' apphost.
if command -v docker > /dev/null; then
    "$root/scripts/build-native-host-linux.sh" "$root/out/native/linux/OniMoono" > "$root/out/build-native-host-linux.log" 2>&1 || native_failed=1
    echo "build-native-host-linux: $(tail -1 "$root/out/build-native-host-linux.log")"
    # The launcher's AccessKit in the same container (built once per pin, then copied), which the
    # host's build puts beside the player as it does OniMoono.
    "$root/scripts/build-accesskit.sh" linux "$root/out/native/accesskit/linux" > "$root/out/build-accesskit.log" 2>&1 || native_failed=1
    echo "build-accesskit: $(tail -1 "$root/out/build-accesskit.log")"
else
    echo "build-native-host-linux skipped: no Docker (the Linux player stays the SDK's apphost)"
fi
fi
if want dotnet-build; then
    step "dotnet build"
    dotnet build "$root/OniMoono.slnx" -v q -nologo
fi
# Every suite runs and reports; the gate fails at the end if any of them failed, or skipped a
# test for want of the game (scripts/test-skips.py): this machine has it, as CI does not.
[ -z "$native_failed" ] || failed+=(build-native-host-linux)
reports=$(mktemp -d)
tests() { # tests NAME: run a test binary, print its totals and failures
    local out status=0
    want "$1" || return 0
    step "$1"
    out=$("$root/out/bin/$1/debug/$1" -result-xml "$reports/$1.xml" 2>&1) || status=$?
    grep -E 'Total:|\[FAIL\]' <<< "$out" || true
    [ $status -eq 0 ] || failed+=("$1")
    [ ! -f "$reports/$1.xml" ] || python3 -I "$root/scripts/test-skips.py" --fail-on-game "$reports/$1.xml" || failed+=("$1 (game skips)")
}
# The linters (scripts/lint.sh), whose binaries scripts/fetch-lint-tools.sh fetches.
if want lint; then
    step lint
    "$root/scripts/lint.sh" || failed+=(lint)
elif want lint-docs; then
    step "lint readme-translations"
    "$root/scripts/check-readme-translations.sh" || failed+=(lint-docs)
fi
tests OniMoono.UnityEngine.Tests
tests OniMoono.Assets.Tests
tests ModTriage.Tests
if want scripts-tests; then
    step "scripts unittest"
    scripts_log=$(python3 -m unittest discover -s "$root/tests/scripts" 2>&1) || failed+=(scripts)
    echo "scripts: $(tail -1 <<< "$scripts_log")"
    grep -A12 -E '^(FAIL|ERROR): ' <<< "$scripts_log" | sed 's/^/  /' || true
fi
# Each publish carries what the host's build adds to its output: the UI packages, the game
# tweaks, the engine facades (as many as the debug build's), the Restarter, NOTICE.txt and the
# Moono Tweaks screen's translations; and the test hooks unless the publish is a release's
# (MoonoTestHooks=false: none, checked by scripts/check-release-clean.py). An earlier publish's
# are removed first, so they cannot stand in.
host_files() {
    local f facades
    if [ "${2:-}" = release ]; then
        python3 -I "$root/scripts/check-release-clean.py" "$1" > /dev/null || { python3 -I "$root/scripts/check-release-clean.py" "$1"; return 1; }
    else
        [ -f "$1/OniMoono.TestHooks.dll" ] || { echo "$1/OniMoono.TestHooks.dll missing"; return 1; }
    fi
    for f in packages/UnityEngine.UI.dll packages/Unity.TextMeshPro.dll packages/Unity.Timeline.dll \
             OniMoono.GameTweaks.dll engine/UnityEngine.CoreModule.dll Restarter NOTICE.txt \
             translations/{zh,ko,ru,de,pt,ja,fr,es}.po; do
        [ -f "$1/$f" ] || { echo "$1/$f missing"; return 1; }
    done
    facades=$(ls "$root/out/bin/OniMoono.Host/debug/engine" | wc -l)
    [ "$(ls "$1/engine" | wc -l)" = "$facades" ] || { echo "$1/engine: $(ls "$1/engine" | wc -l) files, the build has $facades"; return 1; }
}
clean_publish() { rm -rf "$1/packages" "$1/engine" "$1/OniMoono.GameTweaks."* "$1/OniMoono.TestHooks."* "$1/Restarter" "$1/NOTICE.txt" "$1/translations"; }
# The host cross-published for macOS (x86_64, run under Rosetta on Apple Silicon): it must build,
# and its apphost must be an x86_64 Mach-O executable (magic feedfacf, CPU type 0x01000007). Built
# as a release's player is (MoonoTestHooks=false), it must hold none of the test hooks.
if want publish-osx; then
step "publish osx-x64"
osx="$root/out/publish/osx-x64"; clean_publish "$osx"
if dotnet publish "$root/src/OniMoono.Host" -c Release -r osx-x64 --self-contained -p:MoonoTestHooks=false -o "$osx" -v q -nologo > "$root/out/publish-osx-x64.log" 2>&1 \
    && [ "$(od -An -tx4 -N8 "$osx/OniMoono" | tr -s ' ')" = " feedfacf 01000007" ] && host_files "$osx" release; then
    echo "osx-x64 publish: $(ls "$osx" | wc -l) files, x86_64 Mach-O apphost, the host's files, no test hooks"
else
    failed+=(osx-x64-publish); echo "osx-x64 publish failed: out/publish-osx-x64.log"
fi
# The primary Mac build, native on Apple Silicon: arm64 apphost (CPU type 0x0100000c), with
# BRUTAL's osx-arm64 dylibs beside it. Klei's SimDLL is universal since U60, so the game's own
# arm64 slice serves (docs/research/macos-metal.md §1.2).
step "publish osx-arm64"
osx_arm="$root/out/publish/osx-arm64"; clean_publish "$osx_arm"
if dotnet publish "$root/src/OniMoono.Host" -c Release -r osx-arm64 --self-contained -o "$osx_arm" -v q -nologo > "$root/out/publish-osx-arm64.log" 2>&1 \
    && [ "$(od -An -tx4 -N8 "$osx_arm/OniMoono" | tr -s ' ')" = " feedfacf 0100000c" ] && host_files "$osx_arm"; then
    echo "osx-arm64 publish: $(ls "$osx_arm" | wc -l) files, arm64 Mach-O apphost, the host's files"
else
    failed+=(osx-arm64-publish); echo "osx-arm64 publish failed: out/publish-osx-arm64.log"
fi
fi
# The macOS build's shaders (docs/research/macos-metal.md §2), when its data is here: Metal
# reflection against the MSL, every Metal program's parameters against GLCore's, and the natives.
# The frozen copy of the 764961 Mac build (E:\oni-builds\oni-mac-764961), read only; CI checks
# the same build's shader pack and stripped bundle on a Mac (.github/workflows/macos.yml).
mac_app="${ONI_MAC_APP:-/mnt/e/oni-builds/oni-mac-764961/OxygenNotIncluded.app}"
mac_data="$mac_app/Contents/Resources/Data"
if want mac-checks; then
if [ -d "$mac_data" ]; then
    survey=("$root/out/bin/ShaderSurvey/debug/ShaderSurvey")
    step check-metal
    "${survey[@]}" check-metal "$mac_data" | tail -1 || failed+=(check-metal)
    step compare-metal
    compare=$("${survey[@]}" compare-metal "$mac_data") || failed+=(compare-metal)
    echo "compare-metal: $(head -1 <<< "$compare"); $(tail -1 <<< "$compare")"
    grep -A20 UNEXPLAINED <<< "$compare" | head -40 || true
    # The host's P/Invokes against the Mac bundle's plugins (their Mach-O exports), for the
    # x86_64 build (Klei's x86_64 slices) and the arm64 build (the arm64 slices, and BRUTAL's
    # dylibs in the publish folder with what they link).
    natives_summary() { echo "$(grep -E '^  (SimDLL|fmodstudio|steam_api|glfw|freetype|stb): [0-9]+ of ' <<< "$1" | sed -E 's/^  ([^:]+): ([0-9]+ of [0-9]+).*/\1 \2/' | paste -sd, -); $(tail -1 <<< "$1")"; }
    step "check-natives mac x86_64"
    natives=$("$root/out/bin/OniMoono.Host/debug/OniMoono" --game "$mac_app" --check-natives --native-arch x86_64 --log "$root/out/check-natives-mac.log") || failed+=(check-natives-mac)
    echo "check-natives (macOS x86_64): $(natives_summary "$natives")"
    grep -E 'MISSING|NO PLUGIN|NO LIBRARY| CODE in' <<< "$natives" || true
    step "check-natives mac arm64"
    natives=$("$root/out/bin/OniMoono.Host/debug/OniMoono" --game "$mac_app" --check-natives --native-arch arm64 --native-dir "$osx_arm" --log "$root/out/check-natives-mac-arm64.log") || failed+=(check-natives-mac-arm64)
    echo "check-natives (macOS arm64): $(natives_summary "$natives")"
    grep -E 'MISSING|NO PLUGIN|NO LIBRARY| CODE in' <<< "$natives" || true
else
    echo "macOS data not found: its shader and native checks skipped (set ONI_MAC_APP)"
fi
fi
if want build-engine; then
    step build-engine
    "$root/scripts/build-engine.sh" >/dev/null
fi
# ApiCheck's counts are a summary here: it exits 1 while any member is missing (13 are known),
# and scripts/qa.sh's unit stage gates the count. A run that printed no count has crashed.
if want apicheck; then
    step apicheck
    "$root/scripts/apicheck.sh" > "$root/out/apicheck-summary.txt" || true; head -2 "$root/out/apicheck-summary.txt"
    grep -qE 'missing members: [0-9]+' "$root/out/apicheck-summary.txt" || { failed+=(apicheck); echo "apicheck printed no counts: out/apicheck-summary.txt"; }
fi
# compact-nav-links' check applies the four reviewed transpilers of the methods that touch nav
# links when their mods are at hand (the Workshop copies, ONI_WS, and Fast Track's local build).
if want check-types; then
step check-types
if [ -z "${ONI_NAVLINKS_MODS:-}" ]; then
    ws="${ONI_WS:-$HOME/projects/oni-brutal/out/ws}"
    for f in "$ws/3818353735/HazardPathing.dll" "$ws/3510927460/TransitTubeOverlay.dll" "$ws/3430960564/TravelTubesExpanded.dll" \
             "$HOME/projects/oni-brutal/out/slowsave/mods-template/Local/FastTrack/FastTrack.dll"; do
        if [ -f "$f" ]; then ONI_NAVLINKS_MODS="${ONI_NAVLINKS_MODS:+$ONI_NAVLINKS_MODS:}$f"; fi
    done
    export ONI_NAVLINKS_MODS
fi
"$root/out/bin/OniMoono.Host/debug/OniMoono" --game "$game" --check-types --log "$root/out/check-types.log" | grep -vE '^(ok   [A-Za-z0-9.-]+ +[0-9]+ types|from )'
# Again on the release build, which releases ship: the host's code is compiled optimized
# there, as the game's is, and not in the debug build.
step "dotnet build Release"
dotnet build "$root/src/OniMoono.Host" -c Release -v q -nologo "-clp:ErrorsOnly;NoSummary"
step "check-types release"
types=$("$root/out/bin/OniMoono.Host/release/OniMoono" --game "$game" --check-types --log "$root/out/check-types-release.log") || failed+=(check-types-release)
echo "check-types (release build): $(grep -c '^ok ' <<< "$types") ok, $(grep -c '^FAIL ' <<< "$types") failed"
grep -A8 '^FAIL ' <<< "$types" || true
fi
# The game tweaks against the frozen game builds of this branch's game update (their files, and
# on each build every tweak's install), skipped with a note when none are here.
if want check-tweaks; then
    step check-tweaks
    tweaks=$("$root/scripts/check-tweaks.sh") || failed+=(check-tweaks)
    grep -E '^check-tweaks .*(installs|tweaks pass|Tweaks menu|skipped:|failed)|^  ' <<< "$tweaks" | grep -v ', skipped, this Moono build is for' || true
fi
# The Steamworks version gate: every frozen Windows, Linux and macOS build against its system's
# record of the sandbox's Steam stand-ins, and the stand-ins against their generator.
if want check-steam; then
    step check-steam
    steamcheck=$("$root/scripts/check-steam.sh" 2>&1) || failed+=(check-steam)
    grep -vE '^check-steam oni-(win|linux|mac)-[0-9a-z-]+: Steamworks matches' <<< "$steamcheck" || true
fi
if want check-assets; then
    step check-assets
    "$root/out/bin/OniMoono.Host/debug/OniMoono" --game "$game" --check-assets --log "$root/out/check-assets.log" | grep -v '^\[engine\]'
fi
if want check-bind; then
    step check-bind
    "$root/out/bin/OniMoono.Host/debug/OniMoono" --game "$game" --check-bind --log "$root/out/check-bind.log" | grep -v '^\[engine\]'
fi
if want check-natives; then
    step check-natives
    natives=$("$root/out/bin/OniMoono.Host/debug/OniMoono" --game "$game" --check-natives --log "$root/out/check-natives.log") || failed+=(check-natives)
    echo "check-natives: $(tail -1 <<< "$natives")"; grep -E 'MISSING|NO PLUGIN' <<< "$natives" || true
fi
# OniMoono.exe, the Windows player's stub, stays the same file between releases: its sources as
# src/OniMoono.NativeHost/stub.lock records them (scripts/stub-lock.py --update on purpose).
if want stub-lock; then
    step stub-lock
    stublock=$(python3 -I "$root/scripts/stub-lock.py") || failed+=(stub-lock)
    echo "$stublock"
fi
# The Windows player's stub and native host (src/OniMoono.NativeHost), when a Windows build is here:
# building them needs Windows, checking them only their PE files (the GPU exports, icon, manifest,
# version; OniMoonoHost.dll's exports and resources).
if want check-windows-host; then
    step check-windows-host
    if [ -f "$root/out/win/host/OniMoono.exe" ]; then
        winhost=$(python3 -I "$root/scripts/check-windows-host.py" "$root/out/win/host/OniMoono.exe") || { failed+=(check-windows-host); echo "$winhost"; }
        echo "check-windows-host: $(grep -c '^ok ' <<< "$winhost") ok, $(grep -c '^FAIL ' <<< "$winhost") failed"
    else
        echo "check-windows-host skipped: no out/win/host/OniMoono.exe (scripts/build-windows.sh)"
    fi
fi
# The player's COM, struct, enum and DLL declarations against the Windows SDK headers
# (scripts/com-check.sh): compiled with MSVC when the Windows side is here, else only generated.
if want com-check; then
    step com-check
    comcheck=$("$root/scripts/com-check.sh" 2>&1) || { failed+=(com-check); head -n -1 <<< "$comcheck"; }
    tail -1 <<< "$comcheck"
fi
# Our bindings of C libraries (OpenGL, stb, shaderc, VMA, FreeType, SDL) against their official headers
# (scripts/c-header-check.sh), in the container the Linux host is built in.
if want c-header-check; then
    step c-header-check
    cheaders=$("$root/scripts/c-header-check.sh" 2>&1) || { failed+=(c-header-check); head -n -1 <<< "$cheaders"; }
    tail -1 <<< "$cheaders"
fi
# The native crash records (scripts/check-native-crash.sh): Linux always, Windows with a Windows build.
if want check-native-crash; then
    step check-native-crash
    crashes=$("$root/scripts/check-native-crash.sh") || { failed+=(check-native-crash); grep -E '^FAIL' <<< "$crashes"; }
    tail -1 <<< "$crashes"
fi
if want build-packages; then
    step build-packages
    "$root/scripts/build-packages.sh" >/dev/null; echo "packages: $(sed -n 2p "$root/out/apicheck-packages.txt")"
fi
step_end
[ ${#failed[@]} -eq 0 ] || { echo "test suites failed: ${failed[*]}"; exit 1; }
