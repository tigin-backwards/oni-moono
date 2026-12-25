#!/usr/bin/env bash
# The check of our bindings of C libraries (OpenGL, Vulkan, GLFW, stb, shaderc, VMA, FreeType, SDL) against their official headers:
# tools/CHeaderCheckGen writes c_header_check.cpp from a built player's assemblies, and a C++17
# compiler checks it (nothing is run). Any difference from the headers fails the compile.
# The stand-ins that record the libraries' calls (tools/LibraryCallTrace) are compiled too.
#   scripts/c-header-check.sh [PLAYER_DIR]   (default: this checkout's debug build)
# The headers are pinned (tools/CHeaderCheckGen/headers.sh) and kept in ~/.cache/oni-moono/native-sources.
# The compiler is the Steam Runtime container's, as for scripts/build-native-host-linux.sh, or $CXX.
# Checks Linux x64's layouts: C's long, which only FreeType's declarations have, is 32 bits on Windows.
set -euo pipefail
source "$(dirname "$0")/env.sh"
player="${1:-$root/out/bin/OniMoono.Host/debug}"
image="$(sed -n 's/^image="\(.*\)"$/\1/p' "$root/scripts/build-native-host-linux.sh")"
source "$root/tools/CHeaderCheckGen/headers.sh"
if [ -z "${CXX:-}" ] && ! command -v docker > /dev/null; then
    echo "c-header-check skipped: no Docker and no CXX"
    exit 0
fi
stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
unpack_headers "$stage"
generated=$(dotnet run --project "$root/tools/CHeaderCheckGen" -c Release -v q -- "$player" "$stage/c_header_check.cpp" 2>&1) || { echo "$generated" >&2; exit 1; }
flags=(-std=c++17 -fsyntax-only -fmax-errors=40 -DGL_GLEXT_PROTOTYPES "${header_paths[@]}")
if [ -n "${CXX:-}" ]; then compile=("$CXX")
else compile=(docker run --rm --network none --user "$(id -u):$(id -g)" -v "$stage:/build" -w /build "$image" g++); fi
if ! log=$(cd "$stage" && "${compile[@]}" "${flags[@]}" c_header_check.cpp 2>&1); then
    grep -E 'error' <<< "$log" | head -40 || head -40 <<< "$log"
    echo "c-header-check: our bindings differ from the official headers" >&2
    exit 1
fi
cp "$root/tools/LibraryCallTrace/trace.cpp" "$stage/"
for library in STB SHADERC VMA GLFW; do
    (cd "$stage" && "${compile[@]}" -std=c++17 -Wall -Werror -fsyntax-only "${header_paths[@]}" "-D$library" '-DLIBRARY="checked"' trace.cpp)
done
echo "c-header-check: every declaration matches (${generated##*CHeaderCheckGen: })"
