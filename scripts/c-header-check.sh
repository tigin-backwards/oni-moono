#!/usr/bin/env bash
# The check of our bindings of C libraries (OpenGL, FreeType, SDL) against their official headers:
# tools/CHeaderCheckGen writes c_header_check.cpp from a built player's assemblies, and a C++17
# compiler checks it (nothing is run). Any difference from the headers fails the compile.
#   scripts/c-header-check.sh [PLAYER_DIR]   (default: this checkout's debug build)
# The headers are pinned (tools/CHeaderCheckGen/headers.sh) and kept in ~/.cache/oni-moono/native-sources.
# The compiler is the Steam Runtime container's, as for scripts/build-native-host-linux.sh, or $CXX.
# Checks Linux x64's layouts: C's long, which only FreeType's declarations have, is 32 bits on Windows.
set -euo pipefail
source "$(dirname "$0")/env.sh"
player="${1:-$root/out/bin/OniMoono.Host/debug}"
image="$(sed -n 's/^image="\(.*\)"$/\1/p' "$root/scripts/build-native-host-linux.sh")"
source "$root/src/OniMoono.NativeLibs/sources.sh"
source "$root/tools/CHeaderCheckGen/headers.sh"
if [ -z "${CXX:-}" ] && ! command -v docker > /dev/null; then
    echo "c-header-check skipped: no Docker and no CXX"
    exit 0
fi
cache="${ONI_NATIVE_SOURCES:-$HOME/.cache/oni-moono/native-sources}"
mkdir -p "$cache"
stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
fetch() { # fetch FILE URL SHA: the file in the cache, checked
    if ! echo "$3  $cache/$1" | sha256sum -c --status 2> /dev/null; then
        curl -fsSL --retry 3 -o "$cache/$1.part" "$2"
        echo "$3  $cache/$1.part" | sha256sum -c --status || { rm -f "$cache/$1.part"; echo "c-header-check: $1: checksum mismatch for $2" >&2; exit 1; }
        mv "$cache/$1.part" "$cache/$1"
    fi
}
for entry in "${header_archives[@]}" "${sdl_sources[@]}"; do
    read -r name repo commit sha <<< "$entry"
    # (sources.sh's FreeType is the launcher's SDL_ttf's, not the player's.)
    case "$name" in sdl | sdl-ttf) ;; *) [[ " ${header_archives[*]} " == *" $entry "* ]] || continue ;; esac
    fetch "$name-$commit.tar.gz" "https://codeload.github.com/$repo/tar.gz/$commit" "$sha"
    mkdir -p "$stage/$name"
    tar -xzf "$cache/$name-$commit.tar.gz" -C "$stage/$name" --strip-components=1 --wildcards '*/include/*'
done
for entry in "${header_files[@]}"; do
    read -r path repo commit file sha <<< "$entry"
    name="$(basename "$file" .h)-$commit.h"
    fetch "$name" "https://raw.githubusercontent.com/$repo/$commit/$file" "$sha"
    mkdir -p "$stage/registry/$(dirname "$path")"
    cp "$cache/$name" "$stage/registry/$path"
done
generated=$(dotnet run --project "$root/tools/CHeaderCheckGen" -c Release -v q -- "$player" "$stage/c_header_check.cpp" 2>&1) || { echo "$generated" >&2; exit 1; }
flags=(-std=c++17 -fsyntax-only -fmax-errors=40 -DGL_GLEXT_PROTOTYPES -isystem registry -isystem freetype/include -isystem sdl/include -isystem sdl-ttf/include)
if [ -n "${CXX:-}" ]; then compile=("$CXX")
else compile=(docker run --rm --network none --user "$(id -u):$(id -g)" -v "$stage:/build" -w /build "$image" g++); fi
if ! log=$(cd "$stage" && "${compile[@]}" "${flags[@]}" c_header_check.cpp 2>&1); then
    grep -E 'error' <<< "$log" | head -40 || head -40 <<< "$log"
    echo "c-header-check: our bindings differ from the official headers" >&2
    exit 1
fi
echo "c-header-check: every declaration matches (${generated##*CHeaderCheckGen: })"
