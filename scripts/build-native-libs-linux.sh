#!/usr/bin/env bash
# Builds the Linux player's native libraries (GLFW, stb, FreeType, the Vulkan Memory Allocator,
# shaderc, SPIRV-Tools and the launcher's SDL 3 and SDL3_ttf) from the sources pinned in
# src/OniMoono.NativeLibs/sources.sh, in the Steam Runtime's sniper SDK container (Docker, the
# image pinned by its digest, as scripts/build-native-host-linux.sh): glibc 2.31, so they load on
# every system the game runs on. Copies them to DEST. They are kept in
# ~/.cache/oni-moono/native-libs/linux-KEY (KEY: a hash of the pins and the build files), which
# every checkout shares, so the next build copies them. The programs' builds run this
# (src/OniMoono.NativeLibs/NativeLibs.props).
#   scripts/build-native-libs-linux.sh DEST
# NATIVE_LIBS_JOBS=N: parallel jobs (default: one for each processor).
# ONI_NATIVE_LIBS=FOLDER: takes the files from FOLDER (a release's player folder) instead, for a
# machine without Docker.
set -euo pipefail
source "$(dirname "$0")/env.sh"
dest="$1"
files=(libglfw.so libstb.so libfreetype.so libvma.so libshaderc_shared.so libSPIRV-Tools-shared.so libSDL3.so.0 libSDL3_ttf.so.0)
# Each file that differs is replaced whole, for a program that has the old one open.
deliver() { # deliver FOLDER
    local f
    mkdir -p "$dest"
    for f in "${files[@]}"; do
        [ -f "$1/$f" ] || { echo "build-native-libs-linux: no $f in $1" >&2; exit 1; }
    done
    for f in "${files[@]}"; do
        cmp -s "$1/$f" "$dest/$f" && continue
        cp "$1/$f" "$dest/$f.$$"
        mv -f "$dest/$f.$$" "$dest/$f"
    done
}
if [ -n "${ONI_NATIVE_LIBS:-}" ]; then
    deliver "$ONI_NATIVE_LIBS"
    exit 0
fi
dir="$root/src/OniMoono.NativeLibs"
# shellcheck source=../src/OniMoono.NativeLibs/sources.sh
source "$dir/sources.sh"
image="$(sed -n 's/^image="\(.*\)"$/\1/p' "$root/scripts/build-native-host-linux.sh")"
key="$( (cat "$dir/sources.sh" "$dir/vma.cpp" "$dir/stb.c" "$dir/build-linux.sh"; echo "$image") | sha256sum | cut -c1-16)"
cache="$HOME/.cache/oni-moono/native-libs"
built="$cache/linux-$key"
mkdir -p "$cache"
# One build at a time: the solution's projects ask for the files side by side.
exec 9> "$cache/linux.lock"
flock 9
if ! [ -d "$built" ]; then
    command -v docker > /dev/null || { echo "build-native-libs-linux: the first build needs Docker; without it, set ONI_NATIVE_LIBS to the player folder of a Linux release" >&2; exit 3; }
    sources="${ONI_NATIVE_SOURCES:-$HOME/.cache/oni-moono/native-sources}"
    mkdir -p "$sources"
    stage="$(mktemp -d)"
    trap 'rm -rf "$stage"' EXIT
    for entry in "${native_sources[@]}" "${player_sources[@]}" "${sdl_sources[@]}"; do
        read -r name repo commit sha <<< "$entry"
        archive="$sources/$name-$commit.tar.gz"
        if ! [ -f "$archive" ] || ! echo "$sha  $archive" | sha256sum -c --quiet - 2> /dev/null; then
            part="$(mktemp "$archive.XXXXXX")" # its own: the Windows build shares the folder
            curl -fsSL --retry 3 -o "$part" "https://codeload.github.com/$repo/tar.gz/$commit"
            echo "$sha  $part" | sha256sum -c --quiet - || { rm -f "$part"; echo "build-native-libs-linux: $name: checksum mismatch for $repo@$commit" >&2; exit 1; }
            mv -f "$part" "$archive"
        fi
        case "$name" in
            glslang|spirv-tools|spirv-headers) to="$stage/shaderc/third_party/$name" ;;
            freetype|harfbuzz) to="$stage/sdl-ttf/external/$name" ;;
            *) to="$stage/$name" ;;
        esac
        mkdir -p "$to"
        tar -xzf "$archive" -C "$to" --strip-components=1
    done
    cp "$dir/vma.cpp" "$dir/stb.c" "$dir/build-linux.sh" "$stage/"
    docker run --rm --network none --user "$(id -u):$(id -g)" -v "$stage:/build" -w /build -e HOME=/tmp -e JOBS="${NATIVE_LIBS_JOBS:-}" "$image" sh ./build-linux.sh
    rm -rf "$built.part"
    mkdir -p "$built.part"
    cp "$stage/out/"* "$built.part/"
    mv "$built.part" "$built"
fi
deliver "$built"
